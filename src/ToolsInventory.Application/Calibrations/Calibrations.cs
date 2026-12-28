using System.Security.Cryptography;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Calibrations;

public sealed record DocumentInfo(int Number, string FileName, string ContentType, long Size);

public sealed record VoidInfo(string Reason, string VoidedBy, DateTime VoidedAt);

public sealed record CalibrationItem
{
    public required int Id { get; init; }
    public required int InstrumentId { get; init; }
    public required int? Number { get; init; }
    public required DateOnly Date { get; init; }
    public required bool? InTolerance { get; init; }
    public required bool? Suitable { get; init; }
    public required string? Notes { get; init; }
    public required string? Operator { get; init; }
    public required CalibrationOrigin Origin { get; init; }
    public required DateTime CreatedAt { get; init; }

    /// <summary>In the order in which they were chosen. None only in the imported history.</summary>
    public required IReadOnlyList<DocumentInfo> Documents { get; init; }
    public required VoidInfo? Void { get; init; }
}

/// <summary>The fields of the form, as typed. Result and decision have no preset value: both must be chosen.</summary>
public sealed record CalibrationInput
{
    /// <summary>The one proposed by the page. People may have already written it in the PDF.</summary>
    public int? Number { get; init; }
    public DateOnly? Date { get; init; }
    public bool? InTolerance { get; init; }
    public bool? Suitable { get; init; }
    public string? Notes { get; init; }

    /// <summary>The operator has confirmed a result and a decision that contradict each other.</summary>
    public bool Confirmed { get; init; }
    public Guid RequestId { get; init; }
}

/// <summary>Everything that makes two sendings of a form the same one.</summary>
public sealed record SentContent(int InstrumentId, DateOnly Date, bool? InTolerance, bool? Suitable, string? Notes, string? OperatorSid, string Documents)
{
    /// <summary>The same files are the same documents, in any order.</summary>
    public static string Of(IEnumerable<byte[]> hashes) => string.Join(' ', hashes.Select(Convert.ToHexStringLower).Order(StringComparer.Ordinal));
}

public sealed record SentCalibration(int Id, SentContent Content);

/// <param name="FileName">Name on the PC of the user.</param>
/// <param name="Content">Must support going back to the beginning: it is read twice.</param>
public sealed record UploadedDocument(string FileName, Stream Content);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface ICalibrationStore
{
    /// <summary>From the most recent, voided ones included.</summary>
    Task<IReadOnlyList<CalibrationItem>> ListAsync(int instrumentId, CancellationToken cancellationToken);

    Task<CalibrationItem?> ReadAsync(int id, CancellationToken cancellationToken);

    /// <summary>What a form already received has recorded, or null.</summary>
    Task<SentCalibration?> FindRequestAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>
    /// Keeps a number for whoever is filling in the form of an instrument, and gives back the same one if they open it again.
    /// It is one that somebody has let expire without using it, or one more than the highest, voided and imported ones included.
    /// </summary>
    /// <param name="instrumentId">Instrument.</param>
    /// <param name="wanted">The one that the form already shows: kept again if nobody else has it.</param>
    /// <param name="personSid">Person.</param>
    /// <param name="now">Now, in UTC.</param>
    /// <param name="until">After this, and if it has not been used, it may go to somebody else.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> ReserveNumberAsync(int instrumentId, int? wanted, string personSid, DateTime now, DateTime until, CancellationToken cancellationToken);

    /// <summary>The number is kept for this person and this instrument, and nobody has used it.</summary>
    Task<bool> HoldsNumberAsync(int number, int instrumentId, string personSid, CancellationToken cancellationToken);

    Task<InstrumentCondition?> ConditionOfAsync(int instrumentId, CancellationToken cancellationToken);

    /// <summary>Saves the row at once, because the documents refer to it. Returns its identifier.</summary>
    Task<int> AddAsync(Calibration calibration, CancellationToken cancellationToken);

    /// <summary>Saves the row at once: from here on the status of the instrument is the new one.</summary>
    Task AddAsync(CalibrationVoid voiding, CancellationToken cancellationToken);
}

public sealed class ReadCalibrations(ICaller caller, ICalibrationStore store)
{
    public Task<IReadOnlyList<CalibrationItem>> OfInstrumentAsync(int instrumentId, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.ListAsync(instrumentId, cancellationToken);
    }

    public Task<CalibrationItem?> OneAsync(int id, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.ReadAsync(id, cancellationToken);
    }
}

/// <summary>Records a calibration with its documents: everything or nothing (FR-020).</summary>
public sealed class RecordCalibration(
    ICaller caller, IUnitOfWork unitOfWork, ICalibrationStore store, IDocumentStore documents, NotSuitableNotice notice, IPanelSettings settings,
    IClock clock, TimeProvider time)
{
    public const string DocumentField = "Document";
    public const int MaximumDocuments = 10;

    /// <summary>A working day. Then whoever opens a form may get the number, if it has not been used.</summary>
    public static readonly TimeSpan Reservation = TimeSpan.FromHours(12);

    /// <summary>For each person: opening forms cannot take the numbers of everybody else further and further.</summary>
    public const int MaximumReservations = 100;
    public const string Retired = "Lo strumento è dismesso: per registrare una taratura cambia prima la sua condizione.";
    private static readonly DateOnly Oldest = new(1970, 1, 1);
    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();

    /// <summary>
    /// For the page that shows the form: the number that this calibration will have. It is kept for the person, who may write it
    /// in the PDF and take their time, while others record theirs (DEC-087).
    /// </summary>
    /// <param name="instrumentId">Instrument.</param>
    /// <param name="shown">The number that the form already shows. Another one comes back only if somebody else has it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<int> ReserveNumberAsync(int instrumentId, int? shown, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.RecordCalibration);
        var number = 0;
        var now = time.GetUtcNow().UtcDateTime;
        await unitOfWork.RunAsync(
            Operation.RecordCalibration,
            async token =>
            {
                await EnsureMayBeCalibratedAsync(instrumentId, token);
                number = await store.ReserveNumberAsync(instrumentId, shown, caller.Sid, now, now + Reservation, token);
            },
            cancellationToken);
        return number;
    }

    private async Task EnsureMayBeCalibratedAsync(int instrumentId, CancellationToken cancellationToken)
    {
        var condition = await store.ConditionOfAsync(instrumentId, cancellationToken) ?? throw new BusinessRuleException("Lo strumento non esiste.");
        if (condition == InstrumentCondition.Retired)
        {
            throw new BusinessRuleException(Retired);
        }
    }

    /// <summary>Returns the identifier of the calibration. The same form sent twice returns the same one.</summary>
    public async Task<int> ExecuteAsync(int instrumentId, CalibrationInput input, IReadOnlyList<UploadedDocument> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(files);
        caller.Demand(Operation.RecordCalibration);
        if (input.RequestId == Guid.Empty || input.Number is null)
        {
            throw new BusinessRuleException("La pagina non è valida. Ricaricala e riprova.");
        }

        // A browser counts a line break as one character and sends two.
        var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.ReplaceLineEndings("\n").Trim();
        var problems = Problems(input, notes);
        var megabytes = (await settings.ReadRulesAsync(cancellationToken)).Value.MaximumDocumentMegabytes;
        // The hashes are worked out before the transaction, because a stored document can never be updated.
        var hashes = new List<byte[]>();
        if (await ProblemOfAsync(files, megabytes, hashes, cancellationToken) is { } wrongDocument)
        {
            problems[DocumentField] = wrongDocument;
        }

        if (problems.Count > 0)
        {
            throw new InvalidFieldsException(problems);
        }

        var content = new SentContent(
            instrumentId, input.Date!.Value, input.InTolerance, input.Suitable, notes, caller.Sid, SentContent.Of(hashes));
        if (await AlreadyRecordedAsync(input.RequestId, content, cancellationToken) is { } already)
        {
            return already;
        }

        // Kept again before the documents start, which may take long: meanwhile nobody else must be shown this number.
        if (await ReserveNumberAsync(instrumentId, input.Number, cancellationToken) != input.Number)
        {
            // It may have been used a moment ago by this same form.
            return await AlreadyRecordedAsync(input.RequestId, content, cancellationToken) ?? throw new BusinessRuleException(NumberTaken(input.Number.Value));
        }

        var id = 0;
        try
        {
            await unitOfWork.RunAsync(
                Operation.RecordCalibration,
                async token =>
                {
                    await EnsureMayBeCalibratedAsync(instrumentId, token);
                    if (!await store.HoldsNumberAsync(input.Number.Value, instrumentId, caller.Sid, token))
                    {
                        // It may have been used a moment ago by this same form.
                        if (await AlreadyRecordedAsync(input.RequestId, content, token) is { } same)
                        {
                            id = same;
                            return;
                        }

                        throw new BusinessRuleException(NumberTaken(input.Number.Value));
                    }

                    id = await store.AddAsync(
                        new Calibration
                        {
                            InstrumentId = instrumentId,
                            Number = input.Number,
                            Date = content.Date,
                            InTolerance = input.InTolerance,
                            Suitable = input.Suitable,
                            Notes = notes,
                            OperatorSid = caller.Sid,
                            OperatorName = caller.Name,
                            Origin = CalibrationOrigin.Application,
                            RequestId = input.RequestId,
                            CreatedAt = time.GetUtcNow().UtcDateTime,
                        },
                        token);
                    foreach (var (index, file) in files.Index())
                    {
                        file.Content.Position = 0;
                        await documents.AddAsync(
                            new CalibrationDocument
                            {
                                CalibrationId = id,
                                Number = index + 1,
                                FileName = CleanName(file.FileName),
                                ContentType = CalibrationDocument.Pdf,
                                Size = file.Content.Length,
                                Sha256 = hashes[index],
                            },
                            file.Content, token);
                    }

                    // An older one does not decide the status: there is nothing new to announce.
                    if (input.Suitable == false && (await store.ListAsync(instrumentId, token)).First(c => c.Void is null).Id == id)
                    {
                        await notice.PrepareAsync(instrumentId, $"calibration:{id}", token);
                    }
                },
                cancellationToken);
            return id;
        }
        catch (DuplicateValueException)
        {
            // The same form arrived twice at the same moment, or somebody else has taken the number.
            return await AlreadyRecordedAsync(input.RequestId, content, cancellationToken)
                ?? throw new BusinessRuleException(NumberTaken(input.Number.Value));
        }
    }

    /// <summary>
    /// The identifier of the calibration if this is the same sending as before. With other data it is another
    /// calibration, sent from an old page: it must never be taken for a repetition and lost.
    /// </summary>
    private async Task<int?> AlreadyRecordedAsync(Guid requestId, SentContent content, CancellationToken cancellationToken) =>
        await store.FindRequestAsync(requestId, cancellationToken) is not { } sent ? null
        : sent.Content == content ? sent.Id
        : throw new BusinessRuleException(
            "Questi dati NON sono stati salvati: da questa pagina era già stata registrata una taratura con altri dati. Controlla la scheda; se devi registrarne un'altra, scegli di nuovo i PDF e premi Registra.");

    /// <summary>Never changed in silence: the number may already be printed in the PDF.</summary>
    public static string NumberTaken(int number) =>
        $"Questi dati NON sono stati salvati: nel frattempo il numero {number} è stato assegnato a un'altra taratura. Il nuovo numero è qui sotto: se compare nei PDF correggili, poi sceglili di nuovo e premi Registra.";

    private Dictionary<string, string> Problems(CalibrationInput input, string? notes)
    {
        var problems = new Dictionary<string, string>();
        if (input.Date is null)
        {
            problems[nameof(input.Date)] = "Obbligatoria.";
        }
        else if (input.Date > clock.Today)
        {
            problems[nameof(input.Date)] = "La data non può essere futura.";
        }
        else if (input.Date < Oldest)
        {
            problems[nameof(input.Date)] = "Controlla l'anno.";
        }

        if (input.InTolerance is null)
        {
            problems[nameof(input.InTolerance)] = "Scegli l'esito.";
        }

        if (input.Suitable is null)
        {
            problems[nameof(input.Suitable)] = "Scegli la decisione.";
        }

        if (notes?.Length > Calibration.NotesMaximumLength)
        {
            problems[nameof(input.Notes)] = $"Al massimo {Calibration.NotesMaximumLength} caratteri.";
        }

        if (input is { InTolerance: { } inTolerance, Suitable: { } suitable } && Calibration.IsContradictory(inTolerance, suitable))
        {
            if (notes is null)
            {
                problems[nameof(input.Notes)] = "Esito e decisione sono in contrasto: spiega il motivo.";
            }

            if (!input.Confirmed)
            {
                problems[nameof(input.Confirmed)] = "Conferma che esito e decisione sono proprio questi.";
            }
        }

        return problems;
    }

    /// <summary>
    /// Number, size, extension and first bytes. The content is never opened or interpreted (SEC-07). The limit is for all of them
    /// together, as the one of the request. Fills <paramref name="hashes"/>, in the same order.
    /// </summary>
    private static async Task<string?> ProblemOfAsync(IReadOnlyList<UploadedDocument> files, int megabytes, List<byte[]> hashes, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return "Il PDF è obbligatorio.";
        }

        if (files.Count > MaximumDocuments)
        {
            return $"Al massimo {MaximumDocuments} file.";
        }

        if (files.Sum(f => f.Content.Length) > megabytes * 1024L * 1024)
        {
            return files.Count == 1 ? $"Il file supera {megabytes} MB." : $"I file insieme superano {megabytes} MB.";
        }

        foreach (var file in files)
        {
            var name = CleanName(file.FileName);
            var subject = files.Count == 1 ? "Il file" : $"\"{name}\"";
            if (file.Content.Length == 0)
            {
                return $"{subject} è vuoto.";
            }

            var start = new byte[PdfSignature.Length];
            file.Content.Position = 0;
            var read = await file.Content.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || read < start.Length || !start.AsSpan().SequenceEqual(PdfSignature))
            {
                return $"{subject} non è un PDF.";
            }

            file.Content.Position = 0;
            var hash = await SHA256.HashDataAsync(file.Content, cancellationToken);
            if (hashes.FindIndex(h => h.AsSpan().SequenceEqual(hash)) is >= 0 and var same)
            {
                return $"\"{name}\" e \"{CleanName(files[same].FileName)}\" sono lo stesso documento: togline uno.";
            }

            hashes.Add(hash);
        }

        return null;
    }
    /// <summary>Only the name, without folders and control characters. Long names lose the middle, never the extension.</summary>
    private static string CleanName(string fileName)
    {
        var name = new string([.. fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..].Where(c => !char.IsControl(c))]).Trim();
        const int maximum = CalibrationDocument.FileNameMaximumLength;
        return name.Length <= maximum ? name : string.Concat(name.AsSpan(0, maximum - 20), name.AsSpan(name.Length - 20));
    }
}

/// <summary>A mistake is voided with a reason and stays visible (FR-023).</summary>
public sealed class VoidCalibration(ICaller caller, IUnitOfWork unitOfWork, ICalibrationStore store, NotSuitableNotice notice, ISecurityEvents events, TimeProvider time)
{
    private const string AlreadyVoided = "Questa taratura è già annullata.";

    /// <summary>For the page that shows the form.</summary>
    public void EnsureAllowed() => caller.Demand(Operation.VoidCalibration);

    /// <summary>Returns the identifier of the instrument.</summary>
    public async Task<int> ExecuteAsync(int calibrationId, string? reason, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.VoidCalibration);
        var clean = reason?.Trim() ?? "";
        if (clean.Length is 0 or > CalibrationVoid.ReasonMaximumLength)
        {
            throw new BusinessRuleException($"Il motivo è obbligatorio e non può superare {CalibrationVoid.ReasonMaximumLength} caratteri.");
        }

        var instrumentId = 0;
        try
        {
            await unitOfWork.RunAsync(
                Operation.VoidCalibration,
                async token =>
                {
                    var calibration = await store.ReadAsync(calibrationId, token) ?? throw new BusinessRuleException("La taratura non esiste.");
                    if (calibration.Void is not null)
                    {
                        throw new BusinessRuleException(AlreadyVoided);
                    }

                    instrumentId = calibration.InstrumentId;
                    var already = await notice.IsNotSuitableAsync(instrumentId, token);
                    await store.AddAsync(
                        new CalibrationVoid
                        {
                            CalibrationId = calibrationId,
                            Reason = clean,
                            VoidedBy = caller.Name,
                            VoidedAt = time.GetUtcNow().UtcDateTime,
                        },
                        token);
                    if (!already)
                    {
                        // Without this calibration an older one counts again, and it may be a bad one.
                        await notice.PrepareAsync(instrumentId, $"void:{calibrationId}", token);
                    }
                },
                cancellationToken);
            events.CalibrationVoided(calibrationId, instrumentId);
            return instrumentId;
        }
        catch (DuplicateValueException)
        {
            throw new BusinessRuleException(AlreadyVoided);
        }
    }
}
