using ToolsInventory.Application.Security;

namespace ToolsInventory.Application.Administration;

public sealed class GetOverview(ICaller caller, IOverview overview)
{
    public Task<IReadOnlyList<ComponentHealth>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return overview.ExamineAsync(cancellationToken);
    }
}

public sealed class SetMaintenance(
    ICaller caller, IUnitOfWork unitOfWork, ISettingsStore settings, ISecurityEvents events, IInstallationMonitor monitor)
{
    public const int MessageMaximumLength = 500;

    public async Task ExecuteAsync(bool on, string? message, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var clean = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        if (clean?.Length > MessageMaximumLength)
        {
            throw new BusinessRuleException($"Il messaggio non può superare {MessageMaximumLength} caratteri.");
        }

        events.SettingChanged("Maintenance", on ? "on" : "off");
        await unitOfWork.RunAsync(Operation.Administer, token => settings.SetMaintenanceAsync(on, clean, token), cancellationToken);
        monitor.Invalidate();
    }
}

public sealed class ListRoleGroups(ICaller caller, ISettingsStore settings)
{
    public Task<IReadOnlyList<RoleGroup>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return settings.ListRolesAsync(cancellationToken);
    }
}

public sealed class SearchGroups(ICaller caller, IGroupDirectory directory)
{
    public Task<IReadOnlyList<DirectoryGroup>> ExecuteAsync(string? text, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var clean = text?.Trim() ?? "";
        return clean.Length < DirectorySearch.MinimumLength
            ? throw new BusinessRuleException($"Scrivi almeno {DirectorySearch.MinimumLength} caratteri.")
            : directory.SearchGroupsAsync(clean, cancellationToken);
    }
}

public sealed class SetRoleGroup(
    ICaller caller, IUnitOfWork unitOfWork, ISettingsStore settings, IGroupDirectory directory, ISecurityEvents events,
    IInstallationMonitor monitor)
{
    /// <param name="role">Any role but Administrator, which only Setup can change.</param>
    /// <param name="sid">Group chosen among the results of the search, or null to leave the role to nobody.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(AppRole role, string? sid, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        if (role is not (AppRole.Reader or AppRole.Operator or AppRole.Manager))
        {
            throw new BusinessRuleException("Il gruppo degli amministratori si cambia solo con Setup.");
        }

        DirectoryGroup? group = null;
        if (sid is not null)
        {
            // The name comes from the directory, never from the browser.
            group = await directory.FindGroupAsync(sid, cancellationToken)
                ?? throw new BusinessRuleException("Il gruppo non esiste più in Active Directory. Cercalo di nuovo.");
        }

        events.SettingChanged($"Role {role}", group is null ? "none" : $"{group.Name} ({group.Sid})");
        await unitOfWork.RunAsync(Operation.Administer, token => settings.SetRoleAsync(role, group, token), cancellationToken);
        monitor.Invalidate();
    }
}

public sealed class TestConnection(ICaller caller, IConnectionManager connections)
{
    public Task<ConnectionTest> ExecuteAsync(DatabaseTarget target, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        return connections.TestAsync(target, cancellationToken);
    }
}

public sealed class ChangeConnection(ICaller caller, IConnectionManager connections, ISecurityEvents events)
{
    /// <summary>Tests again: what was true when the page was shown may not be any more.</summary>
    public async Task<ConnectionTest> ExecuteAsync(DatabaseTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        caller.Demand(Operation.Administer);
        var test = await connections.TestAsync(target, cancellationToken);
        if (test.Accepted)
        {
            events.SettingChanged("Database connection", $"{target.Server} / {target.Database}");
            connections.Switch(target);
        }

        return test;
    }
}

public sealed class SearchAudit(ICaller caller, IAuditReader audit)
{
    public Task<PageOf<AuditRow>> ExecuteAsync(AuditFilter filter, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        caller.Demand(Operation.Administer);
        return filter.From > filter.To
            ? throw new BusinessRuleException("La data iniziale è successiva a quella finale.")
            : audit.SearchAsync(filter, Math.Max(1, page), cancellationToken);
    }
}
