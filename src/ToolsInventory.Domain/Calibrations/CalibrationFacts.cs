using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Domain.Calibrations;

/// <summary>Everything the status rule needs to know about one instrument.</summary>
public sealed class CalibrationFacts
{
    public InstrumentCondition Condition { get; init; }
    public bool SubjectToCalibration { get; init; }
    public int? IntervalMonths { get; init; }
    public DateOnly? FirstDueDate { get; init; }

    /// <summary>Date of the last calibration that has not been voided.</summary>
    public DateOnly? LastDate { get; init; }

    /// <summary>Decision of that calibration. Null also when imported without a recorded decision.</summary>
    public bool? LastSuitable { get; init; }
}
