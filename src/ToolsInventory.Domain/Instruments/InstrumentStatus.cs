namespace ToolsInventory.Domain.Instruments;

/// <summary>What people decide about the instrument.</summary>
public enum InstrumentCondition
{
    InUse = 1,
    OutOfService = 2,
    Retired = 3,

    /// <summary>Somebody has it for the calibration. As the two that follow, it stays in the schedule: the due date still counts.</summary>
    InCalibration = 4,
    OnLoan = 5,

    /// <summary>Nobody knows where it is.</summary>
    Untraceable = 6,
}

public static class InstrumentConditions
{
    /// <summary>In the order in which people read them.</summary>
    public static IReadOnlyList<InstrumentCondition> All { get; } =
    [
        InstrumentCondition.InUse, InstrumentCondition.InCalibration, InstrumentCondition.OnLoan, InstrumentCondition.Untraceable,
        InstrumentCondition.OutOfService, InstrumentCondition.Retired,
    ];

    /// <summary>In use, but not where it should be: whoever looks for it must be told.</summary>
    public static bool IsAway(this InstrumentCondition condition) =>
        condition is InstrumentCondition.InCalibration or InstrumentCondition.OnLoan or InstrumentCondition.Untraceable;
}

/// <summary>What the system derives (brief §5.3). Values follow the order in which the rule is applied.</summary>
public enum InstrumentStatus
{
    Retired = 1,
    OutOfService = 2,
    NotSubject = 3,
    NotSuitable = 4,
    ToBeCalibrated = 5,
    Expired = 6,
    DueSoon = 7,
    Valid = 8,
}
