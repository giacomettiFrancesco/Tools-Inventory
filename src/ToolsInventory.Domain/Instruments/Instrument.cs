namespace ToolsInventory.Domain.Instruments;

public sealed class Instrument
{
    public int Id { get; init; }
    public required string Code { get; init; }
    public required string Description { get; init; }
    public string? Serial { get; init; }
    public int TypeId { get; init; }
    public int DepartmentId { get; init; }
    public int LocationId { get; init; }
    public bool SubjectToCalibration { get; init; }
    public int? IntervalMonths { get; init; }
    public DateOnly? FirstDueDate { get; init; }
    public InstrumentCondition Condition { get; init; }
}

public sealed class InstrumentType
{
    public int Id { get; init; }
    public required string Name { get; init; }
}

public sealed class Department
{
    public int Id { get; init; }
    public required string Name { get; init; }
}

public sealed class Location
{
    public int Id { get; init; }
    public required string Name { get; init; }
}
