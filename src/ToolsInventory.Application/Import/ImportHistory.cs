using System.Globalization;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Import;

/// <summary>One instrument, as the previous application had it and as the new one has it (FR-052).</summary>
/// <param name="Code">Code.</param>
/// <param name="LegacyId">Identifier in the previous application.</param>
/// <param name="ExpectedCalibrations">Calibrations in the files.</param>
/// <param name="Calibrations">Calibrations here.</param>
/// <param name="ExpectedLastDate">Last calibration in the files.</param>
/// <param name="LastDate">Last calibration here.</param>
/// <param name="ExpectedSuitable">Its decision in the files.</param>
/// <param name="Suitable">Its decision here.</param>
/// <param name="ExpectedDueDate">Due date in the files, if they have it.</param>
/// <param name="DueDate">Due date worked out here.</param>
/// <param name="Note">Why it differs, when it is known.</param>
public sealed record Reconciliation(
    string Code, string LegacyId, int ExpectedCalibrations, int Calibrations, DateOnly? ExpectedLastDate, DateOnly? LastDate, bool? ExpectedSuitable, bool? Suitable,
    DateOnly? ExpectedDueDate, DateOnly? DueDate, string? Note)
{
    public bool Matches => ExpectedCalibrations == Calibrations && ExpectedLastDate == LastDate && ExpectedSuitable == Suitable && (ExpectedDueDate is null || ExpectedDueDate == DueDate);
}

/// <param name="Name">What is counted.</param>
/// <param name="InFiles">Valid rows in the files.</param>
/// <param name="AlreadyHere">Already imported before.</param>
/// <param name="Added">Added now. In a trial, those that would be added.</param>
/// <param name="LeftOut">Neither here nor added: each one has a warning that says why.</param>
public sealed record ImportCount(string Name, int InFiles, int AlreadyHere, int Added, int LeftOut = 0);

public sealed record ImportReport(bool IsTrial, bool Written, IReadOnlyList<ImportCount> Counts, IReadOnlyList<ImportProblem> Problems, IReadOnlyList<Reconciliation> Reconciliation)
{
    public int Blocking => Problems.Count(p => p.IsBlocking);

    public int Differences => Reconciliation.Count(r => !r.Matches);
}

/// <summary>
/// Imports the history of the previous application (FR-050, FR-051, FR-052). The trial does everything but writing. The
/// real one first repeats the same analysis: with one blocking problem nothing is written. The identifiers of the previous
/// application make it repeatable: what is already here is left as it is, so an import that was interrupted goes on.
/// </summary>
public sealed class ImportHistory(
    ICaller caller, IUnitOfWork unitOfWork, IImportStore store, IDocumentStore documents, ILegacySource source, IPanelSettings settings,
    IClock clock, TimeProvider time, IPeopleDirectory? directory = null)
{
    private const int InstrumentsTogether = 500;
    private const int CalibrationsTogether = 200;
    private const long Megabyte = 1024 * 1024;
    private const long BytesTogether = 100 * Megabyte;

    public async Task<ImportReport> ExecuteAsync(bool trial, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ImportHistory);
        var plan = await new ImportAnalysis(source, store, directory, clock.Today).RunAsync(cancellationToken);
        var facts = plan.Facts;
        if ((await settings.ReadRulesAsync(cancellationToken)).Value.MailOn)
        {
            // Brief §8.6: only after the import, or people receive reminders about half of the data.
            plan = plan with { Problems = [.. plan.Problems, new ImportProblem("", null, null, false, "Le mail sono accese: spegnile in Amministrazione, Regole, finché l'import non è approvato.")] };
        }

        LegacyInstrument[] instruments = [.. plan.Instruments.Where(i => !facts.Instruments.ContainsKey(i.LegacyId))];
        LegacyCalibration[] calibrations = [.. plan.Calibrations.Where(c => !facts.Calibrations.ContainsKey(c.LegacyId))];
        LegacyDocument[] attachments = [.. plan.Documents.Where(d => !facts.Calibrations.TryGetValue(d.CalibrationLegacyId, out var c) || !c.Has(d.Sha256))];
        if (SpaceProblem(attachments.Sum(d => d.Size), await store.ReadFreeSpaceAsync(cancellationToken)) is { } full)
        {
            plan = plan with { Problems = [.. plan.Problems, full] };
        }

        ImportCount[] counts =
        [
            new("Strumenti", plan.Instruments.Count, plan.Instruments.Count - instruments.Length, instruments.Length),
            new("Tarature", plan.Calibrations.Count, plan.Calibrations.Count - calibrations.Length, calibrations.Length),
            new("Documenti", plan.Documents.Count + plan.DocumentsLeftOut, plan.Documents.Count - attachments.Length, attachments.Length, plan.DocumentsLeftOut),
        ];
        if (trial || plan.IsBlocked)
        {
            var now = await store.ReadOutcomeAsync(facts.SameText, cancellationToken);
            return new ImportReport(trial, false, counts, plan.Problems, Compare(plan, Forecast(plan, calibrations, now)));
        }

        await WriteAsync(plan, instruments, calibrations, attachments, cancellationToken);
        return new ImportReport(false, true, counts, plan.Problems, Compare(plan, await store.ReadOutcomeAsync(facts.SameText, cancellationToken)));
    }

    /// <summary>The documents are nearly all of the data. Better to know before than to stop half way, with a site where nobody can save any more.</summary>
    /// <param name="documents">Bytes of the documents to add.</param>
    /// <param name="free">Bytes that the database can still take, or null without a limit.</param>
    public static ImportProblem? SpaceProblem(long documents, long? free) => free is not { } room || documents + (documents / 20) <= room ? null
        : new ImportProblem("", null, null, true, string.Create(CultureInfo.GetCultureInfo("it-IT"),
            $"I documenti occupano {documents / Megabyte:N0} MB e nel database ne restano {room / Megabyte:N0}: SQL Server Express si ferma a 10 GB. Serve un'edizione senza questo limite."));

    /// <summary>In pieces, each in its own transaction: an interruption loses at most one, and the next import does the rest.</summary>
    private async Task WriteAsync(
        ImportPlan plan, LegacyInstrument[] instruments, LegacyCalibration[] calibrations, LegacyDocument[] attachments, CancellationToken cancellationToken)
    {
        var instrumentIds = new Dictionary<string, int>(plan.Facts.Instruments, plan.Facts.SameText);
        foreach (var some in instruments.Chunk(InstrumentsTogether))
        {
            IReadOnlyList<int> ids = [];
            await unitOfWork.RunAsync(
                Operation.ImportHistory,
                async token => ids = await store.AddInstrumentsAsync(some, plan.People, plan.Facts.SameText, caller.Name, Now, token),
                cancellationToken);
            foreach (var (instrument, id) in some.Zip(ids))
            {
                instrumentIds.Add(instrument.LegacyId, id);
            }
        }

        var byCalibration = attachments.GroupBy(d => d.CalibrationLegacyId, plan.Facts.SameText).ToDictionary(g => g.Key, g => g.ToArray(), plan.Facts.SameText);
        foreach (var some in Pieces(HighestNumberFirst(calibrations, plan.Facts.SameText), c => byCalibration.TryGetValue(c.LegacyId, out var some) ? some.Sum(d => d.Size) : 0))
        {
            await unitOfWork.RunAsync(
                Operation.ImportHistory,
                async token =>
                {
                    var ids = await store.AddCalibrationsAsync([.. some.Select(c => (c, instrumentIds[c.InstrumentLegacyId]))], Now, token);
                    foreach (var (calibration, id) in some.Zip(ids))
                    {
                        if (byCalibration.Remove(calibration.LegacyId, out var its))
                        {
                            await AttachAsync(its, id, 1, token);
                        }
                    }
                },
                cancellationToken);
        }

        // What is left belongs to calibrations imported before, when these documents were not there yet.
        foreach (var (legacyId, its) in byCalibration)
        {
            var archived = plan.Facts.Calibrations[legacyId];
            var first = archived.Documents.Select(d => d.Number).DefaultIfEmpty().Max() + 1;
            await unitOfWork.RunAsync(Operation.ImportHistory, token => AttachAsync(its, archived.Id, first, token), cancellationToken);
        }
    }

    /// <summary>
    /// The site stays open: from the first piece on it must propose numbers beyond those of the files, or a calibration recorded
    /// meanwhile would take one of them. Those of the same instrument and day come along, because their order matters.
    /// </summary>
    private static LegacyCalibration[] HighestNumberFirst(LegacyCalibration[] calibrations, IEqualityComparer<string> sameText)
    {
        if (calibrations.Where(c => c.Number is not null).MaxBy(c => c.Number) is not { } highest)
        {
            return calibrations;
        }

        bool Along(LegacyCalibration c) => c.Date == highest.Date && c.Line <= highest.Line && sameText.Equals(c.InstrumentLegacyId, highest.InstrumentLegacyId);
        return [.. calibrations.Where(Along), .. calibrations.Where(c => !Along(c))];
    }

    /// <summary>Few enough, and light enough: a transaction with gigabytes of documents would hold the log of the database.</summary>
    public static IEnumerable<List<LegacyCalibration>> Pieces(LegacyCalibration[] calibrations, Func<LegacyCalibration, long> sizeOf)
    {
        ArgumentNullException.ThrowIfNull(calibrations);
        ArgumentNullException.ThrowIfNull(sizeOf);
        var (piece, bytes) = (new List<LegacyCalibration>(), 0L);
        foreach (var calibration in calibrations)
        {
            var size = sizeOf(calibration);
            if (piece.Count == CalibrationsTogether || (piece.Count > 0 && bytes + size > BytesTogether))
            {
                yield return piece;
                (piece, bytes) = ([], 0);
            }

            piece.Add(calibration);
            bytes += size;
        }

        if (piece.Count > 0)
        {
            yield return piece;
        }
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private async Task AttachAsync(LegacyDocument[] some, int calibrationId, int firstNumber, CancellationToken cancellationToken)
    {
        foreach (var (index, document) in some.Index())
        {
            await using (var content = source.Open(document.Path))
            {
                await documents.AddAsync(
                    new CalibrationDocument
                    {
                        CalibrationId = calibrationId,
                        Number = firstNumber + index,
                        FileName = document.FileName,
                        ContentType = document.ContentType,
                        Size = document.Size,
                        Sha256 = document.Sha256,
                    },
                    content, cancellationToken);
            }

            if (!await store.IsIntactAsync(calibrationId, firstNumber + index, cancellationToken))
            {
                // Changed after the analysis, or damaged on the way: the whole piece is undone.
                throw new InvalidDataException($"The document {document.Path} is not the one that was examined.");
            }
        }
    }
    /// <summary>What the archive will say: what it says now, with the rows that would be added. Same rule as the application.</summary>
    private static Dictionary<string, ArchivedInstrument> Forecast(ImportPlan plan, LegacyCalibration[] calibrations, IReadOnlyDictionary<string, ArchivedInstrument> now)
    {
        var forecast = new Dictionary<string, ArchivedInstrument>(now, plan.Facts.SameText);
        foreach (var i in plan.Instruments.Where(i => !now.ContainsKey(i.LegacyId)))
        {
            forecast.Add(i.LegacyId, new ArchivedInstrument(i.Code, 0, new CalibrationFacts
            {
                Condition = i.Condition,
                SubjectToCalibration = i.IntervalMonths is not null,
                IntervalMonths = i.IntervalMonths,
            }));
        }

        foreach (var added in calibrations.GroupBy(c => c.InstrumentLegacyId, plan.Facts.SameText))
        {
            var before = forecast[added.Key];
            var last = LastOf(added)!;
            // On the same day the last one recorded counts, and these would be recorded now.
            var facts = before.Facts.LastDate > last.Date ? before.Facts : new CalibrationFacts
            {
                Condition = before.Facts.Condition,
                SubjectToCalibration = before.Facts.SubjectToCalibration,
                IntervalMonths = before.Facts.IntervalMonths,
                FirstDueDate = before.Facts.FirstDueDate,
                LastDate = last.Date,
                LastSuitable = last.Suitable,
            };
            forecast[added.Key] = new ArchivedInstrument(before.Code, before.Calibrations + added.Count(), facts);
        }

        return forecast;
    }

    /// <summary>Every instrument of the files, also those that are only named by a calibration.</summary>
    private static List<Reconciliation> Compare(ImportPlan plan, IReadOnlyDictionary<string, ArchivedInstrument> archive)
    {
        var history = plan.Calibrations.ToLookup(c => c.InstrumentLegacyId, plan.Facts.SameText);
        return
        [
            .. plan.Instruments.Select(i => i.LegacyId).Concat(history.Select(g => g.Key)).Distinct(plan.Facts.SameText)
                .Select(id => (Id: id, Here: archive[id], Last: LastOf(history[id]), Count: history[id].Count())).OrderBy(x => x.Here.Code, StringComparer.OrdinalIgnoreCase)
                .Select(x => new Reconciliation(
                    x.Here.Code, x.Id, x.Count, x.Here.Calibrations, x.Last?.Date, x.Here.Facts.LastDate, x.Last?.Suitable, x.Here.Facts.LastSuitable, x.Last?.DueDate,
                    StatusRule.DueDateOf(x.Here.Facts), Explain(x.Last, x.Count, x.Here))),
        ];
    }

    private static string? Explain(LegacyCalibration? last, int count, ArchivedInstrument here) =>
        here.Calibrations != count ? "Qui ci sono tarature importate in precedenza che nei file non ci sono più."
        : here.Facts.LastDate != last?.Date || here.Facts.LastSuitable != last?.Suitable
            ? "Qui l'ultima taratura valida è un'altra: ne è stata registrata o annullata una, oppure quelle dello stesso giorno sono arrivate con import diversi."
        : last?.DueDate is null || last.DueDate == StatusRule.DueDateOf(here.Facts) ? null
        : last.Suitable == false ? "L'ultima taratura ha decisione \"Non idoneo\": qui non c'è una scadenza finché non se ne registra una nuova."
        : !here.Facts.SubjectToCalibration ? "Qui lo strumento non è soggetto a taratura."
        : $"Qui la scadenza è la data dell'ultima taratura più {here.Facts.IntervalMonths} mesi.";

    /// <summary>The most recent; on the same day the last one written, as in the application.</summary>
    private static LegacyCalibration? LastOf(IEnumerable<LegacyCalibration> history) => history.OrderByDescending(c => c.Date).ThenByDescending(c => c.Line).FirstOrDefault();
}
