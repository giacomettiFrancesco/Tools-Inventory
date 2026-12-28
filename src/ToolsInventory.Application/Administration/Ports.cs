using ToolsInventory.Application.Security;

namespace ToolsInventory.Application.Administration;

/// <summary>A group of the directory, for the role mapping (FR-066).</summary>
public sealed record DirectoryGroup(string Sid, string Name)
{
    public string Name { get; init; } = DirectorySearch.Shorten(Name);
}

public interface IGroupDirectory
{
    /// <summary>Same limits as the search for people: see <see cref="DirectorySearch"/>.</summary>
    /// <exception cref="DirectoryUnavailableException">The directory does not answer.</exception>
    Task<IReadOnlyList<DirectoryGroup>> SearchGroupsAsync(string text, CancellationToken cancellationToken);

    Task<DirectoryGroup?> FindGroupAsync(string sid, CancellationToken cancellationToken);

    /// <summary>Fails if the directory does not answer.</summary>
    Task PingAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Critical changes, for the Windows event log and the SIEM (SEC-15). They are written before the change and also when
/// the database is down, so they do not replace the audit log and are not replaced by it.
/// </summary>
public interface ISecurityEvents
{
    /// <param name="setting">What changes.</param>
    /// <param name="detail">New value. Never a secret.</param>
    void SettingChanged(string setting, string detail);

    /// <summary>After it has been voided. The reason stays in the audit log: it is free text.</summary>
    void CalibrationVoided(int calibrationId, int instrumentId);
}

public sealed record RoleGroup(AppRole Role, DirectoryGroup? Group);

/// <summary>Settings that live in the database.</summary>
public interface ISettingsStore
{
    Task<IReadOnlyList<RoleGroup>> ListRolesAsync(CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work. A null group removes the mapping.</summary>
    Task SetRoleAsync(AppRole role, DirectoryGroup? group, CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work.</summary>
    Task SetMaintenanceAsync(bool enabled, string? message, CancellationToken cancellationToken);
}

/// <summary>What the site knows about its installation, refreshed every few seconds.</summary>
/// <param name="DatabaseAvailable">False if the last reading failed: the other values are then the last known.</param>
/// <param name="IsActiveServer">False when another server has been activated.</param>
/// <param name="MaintenanceOn">Only the administration panel is available.</param>
/// <param name="MaintenanceMessage">Text for the users.</param>
/// <param name="Roles">Groups of the roles, administrators included.</param>
/// <param name="IsTestCopy">A test environment: every page says so.</param>
public sealed record InstallationStatus(
    bool DatabaseAvailable, bool IsActiveServer, bool MaintenanceOn, string? MaintenanceMessage, RoleMap Roles, bool IsTestCopy = false);

public interface IInstallationMonitor
{
    Task<InstallationStatus> GetAsync(CancellationToken cancellationToken);

    /// <summary>The next reading goes to the database: called after a change made from here.</summary>
    void Invalidate();
}

public enum HealthLevel
{
    Good = 1,
    Warning,
    Error,
}

/// <param name="Name">Component, in Italian.</param>
/// <param name="Level">How it is.</param>
/// <param name="Detail">What has been found.</param>
/// <param name="Advice">What to do about it. Null when all is well.</param>
/// <param name="Page">Page of the panel where it is done, when there is one.</param>
/// <param name="CanBeAccepted">A warning about something that the company has chosen, not about something that is getting worse.</param>
/// <param name="Accepted">Who has accepted the warning, if anybody: the component then counts as good.</param>
public sealed record ComponentHealth(
    string Name, HealthLevel Level, string Detail, string? Advice = null, string? Page = null, bool CanBeAccepted = false, AcceptedWarning? Accepted = null);

/// <param name="Component">Name of the component.</param>
/// <param name="Detail">What the warning said: if it ever says something else, nobody has accepted that.</param>
/// <param name="By">Who has accepted it.</param>
/// <param name="At">When, in UTC.</param>
public sealed record AcceptedWarning(string Component, string Detail, string By, DateTime At);

/// <summary>A section of the settings, like the rules.</summary>
public sealed record AcceptedWarnings
{
    public IReadOnlyList<AcceptedWarning> Warnings { get; init; } = [];
}

public interface IOverview
{
    /// <summary>Examines every component now. It must also work without the database.</summary>
    Task<IReadOnlyList<ComponentHealth>> ExamineAsync(CancellationToken cancellationToken);

    /// <summary>What is still to be set after the installation, in the order in which it is best done. Empty without the database.</summary>
    Task<IReadOnlyList<MissingSetting>> ListMissingAsync(CancellationToken cancellationToken);
}

/// <param name="Name">What is missing.</param>
/// <param name="Reason">What does not work without it, or what it is needed for.</param>
/// <param name="Page">Where it is set.</param>
public sealed record MissingSetting(string Name, string Reason, string Page);

public sealed record DatabaseTarget(string Server, string Database);

/// <summary>What a database says about itself, to compare the current one with the new one (DEC-005).</summary>
public sealed record DatabaseFacts(int ActivationEpoch, DateTime? LastAuditEntry, int Instruments, int Calibrations);

/// <param name="Problems">Reasons to refuse the target. Empty means that it can be used.</param>
/// <param name="Warnings">What the administrator must know before confirming.</param>
/// <param name="Target">Facts of the tested database, when it could be read.</param>
/// <param name="Current">Facts of the database in use, when it answers.</param>
public sealed record ConnectionTest(
    IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings, DatabaseFacts? Target, DatabaseFacts? Current)
{
    public bool Accepted => Problems.Count == 0;
}

public interface IConnectionManager
{
    DatabaseTarget Current { get; }

    Task<ConnectionTest> TestAsync(DatabaseTarget target, CancellationToken cancellationToken);

    /// <summary>
    /// Writes in the new database who has moved the application there and from where, and ends the maintenance that the
    /// change itself had started.
    /// </summary>
    Task RecordAsync(DatabaseTarget target, ICaller caller, CancellationToken cancellationToken);

    /// <summary>Writes the new connection as "to be confirmed" and restarts the application.</summary>
    void Switch(DatabaseTarget target);
}

public sealed record PageOf<T>(IReadOnlyList<T> Items, int Total, int Number, int Size)
{
    public int Count => Math.Max(1, (Total + Size - 1) / Size);
}
