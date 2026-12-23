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
/// <param name="ExpectedDueDate">Due date in the files, if they have it.</param>
/// <param name="DueDate">Due date worked out here.</param>
/// <param name="Note">Why it differs, when it is known.</param>
public sealed record Reconciliation(
    string Code, string LegacyId, int ExpectedCalibrations, int Calibrations, DateOnly? ExpectedLastDate, DateOnly? LastDate, DateOnly? ExpectedDueDate, DateOnly? DueDate, string? Note)
{
    public bool Matches => ExpectedCalibrations == Calibrations && ExpectedLastDate == LastDate && (ExpectedDueDate is null || ExpectedDueDate == DueDate);
}

/// <param name="Name">What is counted.</param>
/// <param name="InFiles">Valid rows in the files.</param>
/// <param name="AlreadyHere">Already imported before.</param>
/// <param name="Added">Added now. In a trial, those that would be added.</param>
public sealed record ImportCount(string Name, int InFiles, int AlreadyHere, int Added);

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
    private const long BytesTogether = 100L * 1024 * 1024;

    public async Task<ImportReport> ExecuteAsync(bool trial, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ImportHistory);
        var facts = await store.ReadFactsAsync(cancellationToken);
        var plan = await new ImportAnalysis(source, directory, clock.Today).RunAsync(facts, cancellationToken);
        if ((await settings.ReadRulesAsync(cancellationToken)).Value.MailOn)
        {
            // Brief §8.6: only after the import, or people receive reminders about half of the data.
            plan = plan with { Problems = [.. plan.Problems, new ImportProblem("", null, null, false, "Le mail sono accese: spegnile in Amministrazione, Regole, finché l'import non è approvato.")] };
        }

        LegacyInstrument[] instruments = [.. plan.Instruments.Where(i => !facts.Instruments.ContainsKey(i.LegacyId))];
        LegacyCalibration[] calibrations = [.. plan.Calibrations.Where(c => !facts.Calibrations.ContainsKey(c.LegacyId))];
        LegacyDocument[] attachments = [.. plan.Documents.Where(d => !facts.Calibrations.TryGetValue(d.CalibrationLegacyId, out var c) || !c.HasDocument)];
        ImportCount[] counts =
        [
            new("Strumenti", plan.Instruments.Count, plan.Instruments.Count - instruments.Length, instruments.Length),
            new("Tarature", plan.Calibrations.Count, plan.Calibrations.Count - calibrations.Length, calibrations.Length),
            new("Documenti", plan.Documents.Count, plan.Documents.Count - attachments.Length, attachments.Length),
        ];
        if (trial || plan.IsBlocked)
        {
            return new ImportReport(trial, false, counts, plan.Problems, Compare(plan, Forecast(plan)));
        }

        await WriteAsync(instruments, calibrations, attachments, plan.People, cancellationToken);
        return new ImportReport(false, true, counts, plan.Problems, Compare(plan, await store.ReadOutcomeAsync(cancellationToken)));
    }

    /// <summary>In pieces, each in its own transaction: an interruption loses at most one, and the next import does the rest.</summary>
    private async Task WriteAsync(
        LegacyInstrument[] instruments, LegacyCalibration[] calibrations, LegacyDocument[] attachments, IReadOnlyDictionary<string, DirectoryPerson> people,
        CancellationToken cancellationToken)
    {
        foreach (var some in instruments.Chunk(InstrumentsTogether))
        {
            await unitOfWork.RunAsync(Operation.ImportHistory, token => store.AddInstrumentsAsync(some, people, caller.Name, Now, token), cancellationToken);
        }

        var facts = await store.ReadFactsAsync(cancellationToken);
        var byCalibration = attachments.ToDictionary(d => d.CalibrationLegacyId, StringComparer.OrdinalIgnoreCase);
        foreach (var some in Pieces(calibrations, c => byCalibration.TryGetValue(c.LegacyId, out var document) ? document.Size : 0))
        {
            await unitOfWork.RunAsync(
                Operation.ImportHistory,
                async token =>
                {
                    var ids = await store.AddCalibrationsAsync([.. some.Select(c => (c, facts.Instruments[c.InstrumentLegacyId].Id))], Now, token);
                    foreach (var (calibration, id) in some.Zip(ids))
                    {
                        if (byCalibration.Remove(calibration.LegacyId, out var document))
                        {
                            await AttachAsync(document, id, token);
                        }
                    }
                },
                cancellationToken);
        }

        // What is left belongs to calibrations imported before, when their document was not there yet.
        foreach (var document in byCalibration.Values)
        {
            await unitOfWork.RunAsync(
                Operation.ImportHistory, token => AttachAsync(document, facts.Calibrations[document.CalibrationLegacyId].Id, token), cancellationToken);
        }
    }

    /// <summary>Few enough, and light enough: a transaction with gigabytes of documents would hold the log of the database.</summary>
    private static IEnumerable<List<LegacyCalibration>> Pieces(LegacyCalibration[] calibrations, Func<LegacyCalibration, long> sizeOf)
    {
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

    private async Task AttachAsync(LegacyDocument document, int calibrationId, CancellationToken cancellationToken)
    {
        await using (var content = source.Open(document.Path))
        {
            await documents.AddAsync(
                new CalibrationDocument
                {
                    CalibrationId = calibrationId,
                    FileName = document.FileName,
                    ContentType = document.ContentType,
                    Size = document.Size,
                    Sha256 = document.Sha256,
                },
                content, cancellationToken);
        }

        if (!await store.IsIntactAsync(calibrationId, cancellationToken))
        {
            // Changed after the analysis, or damaged on the way: the whole piece is undone.
            throw new InvalidDataException($"The document {document.Path} is not the one that was examined.");
        }
    }

    /// <summary>What the archive will say, worked out from the files with the same rule as the application.</summary>
    private static Dictionary<string, ArchivedInstrument> Forecast(ImportPlan plan)
    {
        var history = plan.Calibrations.ToLookup(c => c.InstrumentLegacyId, StringComparer.OrdinalIgnoreCase);
        return plan.Instruments.ToDictionary(
            i => i.LegacyId,
            i =>
            {
                var last = LastOf(history[i.LegacyId]);
                var facts = new CalibrationFacts
                {
                    Condition = i.Condition,
                    SubjectToCalibration = i.IntervalMonths is not null,
                    IntervalMonths = i.IntervalMonths,
                    LastDate = last?.Date,
                    LastSuitable = last?.Suitable,
                };
                return new ArchivedInstrument(history[i.LegacyId].Count(), last?.Date, StatusRule.DueDateOf(facts));
            },
            StringComparer.OrdinalIgnoreCase);
    }

    private static List<Reconciliation> Compare(ImportPlan plan, IReadOnlyDictionary<string, ArchivedInstrument> archive)
    {
        var history = plan.Calibrations.ToLookup(c => c.InstrumentLegacyId, StringComparer.OrdinalIgnoreCase);
        return
        [
            .. plan.Instruments.OrderBy(i => i.Code, StringComparer.OrdinalIgnoreCase).Select(i =>
            {
                var last = LastOf(history[i.LegacyId]);
                var here = archive.GetValueOrDefault(i.LegacyId) ?? new ArchivedInstrument(0, null, null);
                return new Reconciliation(i.Code, i.LegacyId, history[i.LegacyId].Count(), here.Calibrations, last?.Date, here.LastDate, last?.DueDate, here.DueDate, Explain(i, last, here));
            }),
        ];
    }

    private static string? Explain(LegacyInstrument instrument, LegacyCalibration? last, ArchivedInstrument here) =>
        here.LastDate != last?.Date ? "Dopo l'import, qui è stata registrata o annullata una taratura."
        : last?.DueDate is null || last.DueDate == here.DueDate ? null
        : last.Suitable == false ? "L'ultima taratura ha decisione \"Non idoneo\": qui non c'è una scadenza finché non se ne registra una nuova."
        : instrument.IntervalMonths is null ? "Senza intervallo lo strumento non è soggetto a taratura."
        : $"Qui la scadenza è la data dell'ultima taratura più {instrument.IntervalMonths} mesi.";

    /// <summary>The most recent; on the same day the last one written, as in the application.</summary>
    private static LegacyCalibration? LastOf(IEnumerable<LegacyCalibration> history) => history.OrderByDescending(c => c.Date).ThenByDescending(c => c.Line).FirstOrDefault();
}
