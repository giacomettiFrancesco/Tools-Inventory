namespace ToolsInventory.Domain.Calibrations;

public enum CalibrationOrigin
{
    /// <summary>Recorded with this application: result, decision and document are always present.</summary>
    Application = 1,

    /// <summary>Imported from the previous application, where some values may not have been recorded.</summary>
    Imported = 2,
}

/// <summary>A recorded calibration. Never modified: a mistake is voided and recorded again (brief §5.2).</summary>
public sealed class Calibration
{
    public const int NotesMaximumLength = 2_000;

    /// <summary>Higher is a mistake, such as a date in the wrong column: the sequence would go on from there for ever.</summary>
    public const int MaximumNumber = 9_999_999;

    public int Id { get; init; }
    public int InstrumentId { get; init; }

    /// <summary>
    /// The number that people write on the certificate: one sequence for all the instruments, never used twice, not even after a
    /// voiding. Null only in the imported history.
    /// </summary>
    public int? Number { get; init; }
    public DateOnly Date { get; init; }

    /// <summary>The result: within tolerance or not. Independent from the decision.</summary>
    public bool? InTolerance { get; init; }

    /// <summary>The decision: the instrument may be used or not.</summary>
    public bool? Suitable { get; init; }
    public string? Notes { get; init; }
    public string? OperatorSid { get; init; }
    public string? OperatorName { get; init; }
    public CalibrationOrigin Origin { get; init; }

    /// <summary>Identifier in the previous application, for imported calibrations.</summary>
    public string? LegacyId { get; init; }

    /// <summary>Identifier of the form that was sent: the same form sent twice makes one calibration.</summary>
    public Guid? RequestId { get; init; }
    public DateTime CreatedAt { get; init; }
    public CalibrationVoid? Void { get; init; }

    /// <summary>Out of tolerance but suitable, or the opposite: allowed, with an explanation (brief §5.2).</summary>
    public static bool IsContradictory(bool inTolerance, bool suitable) => inTolerance != suitable;
}

/// <summary>The voiding of a calibration: an additional row, so the calibration itself stays untouched.</summary>
public sealed class CalibrationVoid
{
    public const int ReasonMaximumLength = 500;

    public int CalibrationId { get; init; }
    public required string Reason { get; init; }
    public required string VoidedBy { get; init; }
    public DateTime VoidedAt { get; init; }
}

/// <summary>Metadata of one of the documents attached to a calibration. The content is only ever streamed.</summary>
public sealed class CalibrationDocument
{
    public const string Pdf = "application/pdf";
    public const int MaximumBytes = 25 * 1024 * 1024;
    public const int FileNameMaximumLength = 260;

    public int CalibrationId { get; init; }

    /// <summary>From 1, in the order in which they were chosen. With the calibration it identifies the document.</summary>
    public int Number { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public long Size { get; init; }
    public required byte[] Sha256 { get; init; }
}
