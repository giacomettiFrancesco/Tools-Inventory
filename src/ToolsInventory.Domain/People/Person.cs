namespace ToolsInventory.Domain.People;

public enum AccountState
{
    Enabled = 1,
    Disabled = 2,

    /// <summary>No longer found in the directory.</summary>
    Missing = 3,
}

public enum ThemePreference
{
    System = 1,
    Light = 2,
    Dark = 3,
}

/// <summary>A person copied from the directory: only these attributes are read and stored (brief §5.5, DEC-003).</summary>
public sealed class Person
{
    public int Id { get; init; }
    public Guid ObjectGuid { get; init; }
    public required string Sid { get; set; }
    public required string DisplayName { get; set; }
    public string? Mail { get; set; }
    public string? Department { get; set; }
    public AccountState AccountState { get; set; }
    public ThemePreference? ThemePreference { get; set; }
    public DateTime SyncedAt { get; set; }
}

/// <summary>A period in which a person is responsible for an instrument. Open while <see cref="EndedAt"/> is null.</summary>
public sealed class Assignment
{
    public int Id { get; init; }
    public int InstrumentId { get; init; }
    public int PersonId { get; init; }

    /// <summary>The name at that time: the history does not change if the person is renamed.</summary>
    public required string PersonNameSnapshot { get; init; }
    public DateTime StartedAt { get; init; }
    public DateTime? EndedAt { get; set; }
    public required string AssignedBy { get; init; }
}
