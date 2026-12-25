namespace ToolsInventory.Domain.Instruments;

public sealed class Instrument
{
    public const int CodeMaximumLength = 50;
    public const int DescriptionMaximumLength = 200;
    public const int NameMaximumLength = 100;
    public const int NotesMaximumLength = 4_000;
    public const int ConditionNoteMaximumLength = 500;
    public const int MinimumInterval = 1;
    public const int MaximumInterval = 120;

    public int Id { get; init; }
    public required string Code { get; set; }
    public required string Description { get; set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public string? Range { get; set; }
    public string? Resolution { get; set; }
    public string? Notes { get; set; }
    public int TypeId { get; set; }
    public int DepartmentId { get; set; }
    public int LocationId { get; set; }
    public bool SubjectToCalibration { get; set; }
    public int? IntervalMonths { get; set; }
    public DateOnly? FirstDueDate { get; set; }
    public InstrumentCondition Condition { get; set; }

    /// <summary>Since when. Null if the condition has never changed.</summary>
    public DateOnly? ConditionSince { get; set; }

    /// <summary>Reason of the last change.</summary>
    public string? ConditionNote { get; set; }

    /// <summary>To whom it is lent. To be read through <see cref="Loan"/>.</summary>
    public string? LoanTo { get; set; }

    /// <summary>When it should be back. To be read through <see cref="Loan"/>.</summary>
    public DateOnly? LoanReturn { get; set; }

    /// <summary>Identifier in the previous application, for instruments that were imported.</summary>
    public string? LegacyId { get; init; }

    /// <summary>Changes at every update: it reveals that somebody else has modified the instrument meanwhile.</summary>
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>A change of condition with its reason. Never modified.</summary>
public sealed class InstrumentConditionChange
{
    public int Id { get; init; }
    public int InstrumentId { get; init; }
    public InstrumentCondition From { get; init; }
    public InstrumentCondition To { get; init; }
    public DateOnly Since { get; init; }
    public required string Reason { get; init; }
    public required string ChangedBy { get; init; }
    public DateTime ChangedAt { get; init; }
}

public sealed class InstrumentType
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public int? DefaultIntervalMonths { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Department
{
    public const int NameMaximumLength = 100;

    public int Id { get; init; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Location
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
}
