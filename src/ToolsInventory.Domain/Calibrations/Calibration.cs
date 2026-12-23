namespace ToolsInventory.Domain.Calibrations;

/// <summary>A recorded calibration. Never modified: a mistake is voided and recorded again (brief §5.2).</summary>
public sealed class Calibration
{
    public int Id { get; init; }
    public int InstrumentId { get; init; }
    public DateOnly Date { get; init; }
    public bool? InTolerance { get; init; }
    public bool? Suitable { get; init; }
    public CalibrationVoid? Void { get; init; }
}

/// <summary>The voiding of a calibration: an additional row, so the calibration itself stays untouched.</summary>
public sealed class CalibrationVoid
{
    public int CalibrationId { get; init; }
    public required string Reason { get; init; }
}

/// <summary>Metadata of the document attached to a calibration. The content is only ever streamed.</summary>
public sealed class CalibrationDocument
{
    public int CalibrationId { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public long Size { get; init; }
    public required byte[] Sha256 { get; init; }
}
