namespace ToolsInventory.Domain.Instruments;

/// <summary>What people decide about the instrument.</summary>
public enum InstrumentCondition
{
    InUse = 1,
    OutOfService = 2,
    Retired = 3,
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
