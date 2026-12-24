using ToolsInventory.Application.Security;

namespace ToolsInventory.Application.Administration;

public sealed class GetOverview(ICaller caller, IOverview overview)
{
    public async Task<(IReadOnlyList<ComponentHealth> Components, IReadOnlyList<MissingSetting> Missing)> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        // Together: without the database each of them waits for its time limit.
        var (components, missing) = (overview.ExamineAsync(cancellationToken), overview.ListMissingAsync(cancellationToken));
        return (await components, await missing);
    }
}

public sealed class SetMaintenance(
    ICaller caller, IUnitOfWork unitOfWork, ISettingsStore settings, ISecurityEvents events, IInstallationMonitor monitor)
{
    public const int MessageMaximumLength = 500;

    /// <summary>Written by Setup, also by its scripts, while it works. Setup recognises its own maintenance by it, and ends it.</summary>
    public const string SetupMessage = "Intervento sul server in corso. Riprova tra qualche minuto.";

    /// <returns>The procedure that has started the maintenance and will end it by itself, or null when a person has.</returns>
    public static string? AutomaticStart(string? message) => message switch
    {
        SetupMessage => "Setup",
        ChangeConnection.MaintenanceMessage => "il cambio del database",
        _ => null,
    };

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

/// <summary>
/// Moves the application to another database (FR-064). Between the comparison of the two databases and the restart
/// nobody can write in the old one: what was saved there would be lost.
/// </summary>
public sealed class ChangeConnection(
    ICaller caller, IUnitOfWork unitOfWork, ISettingsStore settings, IConnectionManager connections, ISecurityEvents events, IInstallationMonitor monitor)
{
    /// <summary>Also recognises, later, the maintenance started by this change.</summary>
    public const string MaintenanceMessage = "Cambio del database in corso: riprova tra qualche minuto.";

    /// <summary>Tests again: what was true when the page was shown may not be any more.</summary>
    public async Task<ConnectionTest> ExecuteAsync(DatabaseTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        caller.Demand(Operation.Administer);
        var test = await connections.TestAsync(target, cancellationToken);
        if (!test.Accepted)
        {
            return test;
        }

        events.SettingChanged("Database connection", $"{target.Server} / {target.Database}");
        if (test.Current is null)
        {
            // The database in use does not answer: there is nothing to protect.
            await connections.RecordAsync(target, caller, cancellationToken);
            connections.Switch(target);
            return test;
        }

        try
        {
            await unitOfWork.RunAsync(
                Operation.Administer,
                async token =>
                {
                    // Waits for the writes in progress; the next ones wait for this transaction and then find the maintenance.
                    var status = await monitor.GetAsync(token);
                    await settings.SetMaintenanceAsync(true, status.MaintenanceOn ? status.MaintenanceMessage : MaintenanceMessage, token);
                    test = await connections.TestAsync(target, token);
                    if (test.Accepted && test.Current is null)
                    {
                        // It answered a moment ago: without the comparison recent data could be lost.
                        test = test with { Problems = ["Il database in uso ha smesso di rispondere durante il confronto. Riprova."] };
                    }

                    if (!test.Accepted)
                    {
                        throw new RefusedNow();
                    }

                    await connections.RecordAsync(target, caller, token);
                },
                cancellationToken);
        }
        catch (RefusedNow)
        {
            return test; // The transaction is undone: no maintenance.
        }

        monitor.Invalidate();
        connections.Switch(target);
        return test;
    }

    private sealed class RefusedNow : Exception;
}

/// <summary>Every section of the panel says who has changed it last (brief §9).</summary>
public sealed class ReadLastChange(ICaller caller, IAuditReader audit, IInstallationMonitor monitor)
{
    /// <param name="entity">Kind of object.</param>
    /// <param name="entityIds">All of them: without, a log that has none would be read from one end to the other.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// Null when it has never been changed. Also without the database, whose pages must work all the same, and during a maintenance
    /// started by a program, which leaves nothing in the log: the last person there has nothing to do with it.
    /// </returns>
    public async Task<LastChange?> ExecuteAsync(string entity, IReadOnlyList<string> entityIds, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var status = await monitor.GetAsync(cancellationToken);
        return !status.DatabaseAvailable || (entity == "Installation" && status.MaintenanceOn && SetMaintenance.AutomaticStart(status.MaintenanceMessage) is not null)
            ? null
            : await audit.LastChangeAsync(entity, entityIds, cancellationToken);
    }
}

public sealed class SearchAudit(ICaller caller, IAuditReader audit)
{
    public Task<PageOf<AuditRow>> ExecuteAsync(AuditFilter filter, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        caller.Demand(Operation.Administer);
        DateOnly first = new(2000, 1, 1), last = new(2199, 12, 31);
        if (filter.From < first || filter.To < first || filter.From > last || filter.To > last)
        {
            throw new BusinessRuleException("Controlla l'anno delle date.");
        }

        return filter.From > filter.To
            ? throw new BusinessRuleException("La data iniziale è successiva a quella finale.")
            : audit.SearchAsync(filter, Math.Max(1, page), cancellationToken);
    }
}
