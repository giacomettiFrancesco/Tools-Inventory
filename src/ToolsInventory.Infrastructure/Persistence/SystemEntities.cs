using ToolsInventory.Application.Security;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>The single row that says which installation this is and which server may write (DEC-004).</summary>
public sealed class Installation
{
    public byte Id { get; init; } = 1;
    public Guid InstallationId { get; init; }
    public bool IsTestCopy { get; init; }
    public required string ActiveHost { get; set; }
    public int ActivationEpoch { get; set; }
    public bool MaintenanceOn { get; set; }
    public string? MaintenanceMessage { get; set; }
    public DateTime? RetiredAt { get; set; }

    /// <summary>JSON with the answers of the server that was installed last: Setup proposes them to a new one (FR-072). No secrets.</summary>
    public string? ServerSettings { get; set; }
}

public sealed class JobRun
{
    public int Id { get; init; }
    public required string Command { get; init; }
    public DateTime StartedAt { get; init; }
    public DateTime? EndedAt { get; set; }
    public bool? Succeeded { get; set; }

    /// <summary>JSON counters, for example how many messages were sent.</summary>
    public string? Counters { get; set; }
}

/// <summary>One section of the settings, as validated JSON.</summary>
public sealed class Setting
{
    public required string Section { get; init; }
    public required string Value { get; set; }

    /// <summary>The password of the mail server, encrypted. Never part of <see cref="Value"/>, which goes into the audit.</summary>
    public byte[]? Secret { get; set; }
    public required string ChangedBy { get; set; }
    public DateTime ChangedAt { get; set; }
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>The directory group of a role. The administrators group is not here: only Setup can change it.</summary>
public sealed class RoleMapping
{
    public AppRole Role { get; init; }
    public required string GroupSid { get; set; }
    public required string GroupName { get; set; }
}

/// <summary>One change to one row. Append only: the application accounts cannot update or delete it (SEC-10).</summary>
public sealed class AuditEntry
{
    public long Id { get; init; }
    public DateTime At { get; init; }
    public required string ActorSid { get; init; }
    public required string ActorName { get; init; }
    public required string Operation { get; init; }
    public required string Entity { get; init; }
    public required string EntityId { get; init; }

    /// <summary>JSON with the previous values. Null when the row is new.</summary>
    public string? Before { get; init; }

    /// <summary>JSON with the new values. Null when the row was deleted.</summary>
    public string? After { get; init; }
    public required string RequestId { get; init; }
}

/// <summary>A number kept for a calibration that somebody is recording. It goes away once the calibration has it.</summary>
public sealed class CalibrationNumber
{
    public int Number { get; init; }
    public required string PersonSid { get; init; }
    public int InstrumentId { get; init; }
    public DateTime ReservedUntil { get; init; }
}
