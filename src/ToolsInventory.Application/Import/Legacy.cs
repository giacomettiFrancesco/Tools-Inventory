using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Import;

/// <summary>The canonical format of the history (brief §5.6), version 1. Described in docs/FORMATO-IMPORT.md.</summary>
public static class LegacyFormat
{
    public const int Version = 1;
    public const string InstrumentsFile = "instruments.csv";
    public const string CalibrationsFile = "calibrations.csv";
    public const string DocumentsFile = "documents.csv";
    public const string DocumentsFolder = "files";

    /// <summary>Generous, but their names must fit in a cell of Excel and they are stored together.</summary>
    public const int MaximumDocumentsOfCalibration = 100;

    public static IReadOnlyList<string> InstrumentColumns { get; } =
    [
        "legacy_id", "code", "description", "type", "manufacturer", "model", "serial", "range", "resolution", "department", "location", "interval_months",
        "condition", "condition_since", "condition_note", "loan_to", "loan_return", "responsible_login", "notes",
    ];

    public static IReadOnlyList<string> CalibrationColumns { get; } =
        ["legacy_id", "instrument_legacy_id", "number", "date", "in_tolerance", "suitable", "operator_name", "notes", "due_date"];

    /// <summary>Added later: a file without them is still good.</summary>
    public static IReadOnlyList<string> OptionalColumns { get; } = ["condition_since", "condition_note", "loan_to", "loan_return", "number"];

    public static IReadOnlyList<string> DocumentColumns { get; } = ["calibration_legacy_id", "relative_path", "original_name"];

    /// <summary>What the previous application may have stored beside the PDF. They are only ever downloaded (SEC-07).</summary>
    public static IReadOnlyDictionary<string, string> ContentTypes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".bmp"] = "image/bmp",
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".txt"] = "text/plain",
    };
}

/// <param name="Number">Line of the file where the row begins.</param>
/// <param name="Values">By name of the column, without the spaces around.</param>
public sealed record LegacyLine(int Number, IReadOnlyDictionary<string, string> Values);

public sealed record LegacyInstrument
{
    public required int Line { get; init; }
    public required string LegacyId { get; init; }
    public required string Code { get; init; }
    public required string Description { get; init; }
    public required string Type { get; init; }
    public required string? Manufacturer { get; init; }
    public required string? Model { get; init; }
    public required string? Serial { get; init; }
    public required string? Range { get; init; }
    public required string? Resolution { get; init; }
    public required string Department { get; init; }
    public required string Location { get; init; }

    /// <summary>Empty means that the instrument is not subject to calibration.</summary>
    public required int? IntervalMonths { get; init; }
    public required InstrumentCondition Condition { get; init; }
    public required DateOnly? ConditionSince { get; init; }
    public required string? ConditionNote { get; init; }
    public required string? LoanTo { get; init; }
    public required DateOnly? LoanReturn { get; init; }
    public required string? ResponsibleLogin { get; init; }
    public required string? Notes { get; init; }
}

public sealed record LegacyCalibration
{
    public required int Line { get; init; }
    public required string LegacyId { get; init; }
    public required string InstrumentLegacyId { get; init; }
    public required int? Number { get; init; }
    public required DateOnly Date { get; init; }
    public required bool? InTolerance { get; init; }
    public required bool? Suitable { get; init; }
    public required string? Operator { get; init; }
    public required string? Notes { get; init; }

    /// <summary>Only to compare: the due date is always calculated.</summary>
    public required DateOnly? DueDate { get; init; }
}

public sealed record LegacyDocument
{
    public required string CalibrationLegacyId { get; init; }
    public required string Path { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required long Size { get; init; }
    public required byte[] Sha256 { get; init; }
}

/// <param name="File">File of the folder.</param>
/// <param name="Line">Line, when it is about one.</param>
/// <param name="Column">Column, when it is about one.</param>
/// <param name="IsBlocking">With at least one of these nothing is imported.</param>
/// <param name="Message">What is wrong and what to do, in Italian.</param>
public sealed record ImportProblem(string File, int? Line, string? Column, bool IsBlocking, string Message);

public enum LegacyPathState
{
    Found = 1,
    Missing,

    /// <summary>Absolute, with "..", or through a link: it could lead outside the folder.</summary>
    Forbidden,
    TooLarge,

    /// <summary>There, but locked or without permission.</summary>
    Unreadable,
}

/// <param name="State">Whether the file can be used.</param>
/// <param name="Size">Bytes.</param>
/// <param name="Sha256">Hash of the content.</param>
/// <param name="StartsLikePdf">The first bytes are those of a PDF.</param>
public sealed record LegacyFile(LegacyPathState State, long Size = 0, byte[]? Sha256 = null, bool StartsLikePdf = false);

/// <summary>The folder prepared by the customer. It is only read.</summary>
public interface ILegacySource
{
    /// <summary>Null when the folder has no manifest: then it is version 1.</summary>
    int? ReadVersion(ICollection<ImportProblem> problems);

    /// <summary>
    /// The rows that can be read. The others, and a file that is missing or has other columns, become problems. The
    /// <see cref="LegacyFormat.OptionalColumns"/> may be there or not.
    /// </summary>
    IEnumerable<LegacyLine> Read(string file, IReadOnlyList<string> columns, ICollection<ImportProblem> problems);

    Task<LegacyFile> ExamineAsync(string relativePath, CancellationToken cancellationToken);

    /// <summary>Relative paths of every file in the folder of the documents. Links and folders that cannot be read become problems.</summary>
    IReadOnlyList<string> ListDocuments(ICollection<ImportProblem> problems);

    Stream Open(string relativePath);
}

/// <param name="SameText">
/// Compares as the columns of the archive do, which is not as .NET does: "Straße" and "Strasse", or an accent written in two
/// ways, are the same there. It knows the texts given to <see cref="IImportStore.ReadFactsAsync"/> and those of the archive.
/// </param>
/// <param name="Instruments">Identifier in the archive, by identifier in the previous application.</param>
/// <param name="Codes">Every code already used, with the identifier in the previous application if there is one.</param>
/// <param name="Calibrations">Those already imported, by identifier in the previous application.</param>
/// <param name="Numbers">Numbers of calibrations already used, by anyone.</param>
public sealed record ImportFacts(
    IEqualityComparer<string> SameText, IReadOnlyDictionary<string, int> Instruments, IReadOnlyDictionary<string, string?> Codes,
    IReadOnlyDictionary<string, ArchivedCalibration> Calibrations, IReadOnlySet<int> Numbers);

public sealed record ArchivedDocument(int Number, string FileName, byte[] Sha256);

/// <param name="Id">Identifier in the archive.</param>
/// <param name="Number">Its number.</param>
/// <param name="Documents">Its documents.</param>
public sealed record ArchivedCalibration(int Id, int? Number, IReadOnlyList<ArchivedDocument> Documents)
{
    public bool Has(byte[] sha256) => Documents.Any(d => d.Sha256.AsSpan().SequenceEqual(sha256));

    /// <summary>Same name and other content: a file changed after the import. What is in the archive is never replaced.</summary>
    public bool HasAnother(string fileName, byte[] sha256) =>
        !Has(sha256) && Documents.Any(d => string.Equals(d.FileName, fileName, StringComparison.OrdinalIgnoreCase));
}

/// <param name="Code">Code in the archive.</param>
/// <param name="Calibrations">Imported calibrations of the instrument.</param>
/// <param name="Facts">What decides its due date.</param>
public sealed record ArchivedInstrument(string Code, int Calibrations, CalibrationFacts Facts);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface IImportStore
{
    /// <param name="texts">Every text of the files that must be compared with others or with the archive.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ImportFacts> ReadFactsAsync(IEnumerable<string> texts, CancellationToken cancellationToken);

    /// <summary>Bytes that the database can still take, or null when its edition has no limit.</summary>
    Task<long?> ReadFreeSpaceAsync(CancellationToken cancellationToken);

    /// <summary>Adds the instruments, with the items of the lists that are missing and their responsible person. Returns their identifiers, in the same order.</summary>
    Task<IReadOnlyList<int>> AddInstrumentsAsync(
        IReadOnlyList<LegacyInstrument> instruments, IReadOnlyDictionary<string, DirectoryPerson> people, IEqualityComparer<string> sameText, string author, DateTime now,
        CancellationToken cancellationToken);

    /// <summary>Adds the calibrations and returns their identifiers, in the same order.</summary>
    Task<IReadOnlyList<int>> AddCalibrationsAsync(
        IReadOnlyList<(LegacyCalibration Calibration, int InstrumentId)> calibrations, DateTime now, CancellationToken cancellationToken);

    /// <summary>Reads the stored content again: its hash must be the one of the file.</summary>
    Task<bool> IsIntactAsync(int calibrationId, int number, CancellationToken cancellationToken);

    /// <summary>What the archive says now, by identifier in the previous application.</summary>
    Task<IReadOnlyDictionary<string, ArchivedInstrument>> ReadOutcomeAsync(IEqualityComparer<string> sameText, CancellationToken cancellationToken);
}
