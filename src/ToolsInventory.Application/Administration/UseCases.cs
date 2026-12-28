using ToolsInventory.Application.Mail;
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

/// <summary>
/// An administrator says that a warning of the overview is a choice of the company, or takes it back. It hides nothing: the row stays,
/// with who has accepted it, and the warning comes back by itself as soon as it says something else.
/// </summary>
public sealed class AcceptWarning(
    ICaller caller, IUnitOfWork unitOfWork, IPanelSettings settings, IOverview overview, ISecurityEvents events, TimeProvider time)
{
    /// <param name="component">Name of the component.</param>
    /// <param name="detail">What the administrator has read.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(string? component, string? detail, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        // As it is now: an error, or a warning that has just changed, cannot be accepted by whoever sends the old page.
        var found = (await overview.ExamineAsync(cancellationToken)).FirstOrDefault(c => c.Name == component);
        if (found is not { CanBeAccepted: true } || found.Detail != detail)
        {
            throw new BusinessRuleException("Questa attenzione è cambiata, oppure non si può accettare. Rileggi la riga qui sotto.");
        }

        var stored = await settings.ReadAcceptedWarningsAsync(cancellationToken);
        events.SettingChanged("Accepted warning", $"{found.Name}: {found.Detail}");
        await SaveAsync([.. Others(stored, found.Name), new AcceptedWarning(found.Name, found.Detail, caller.Name, time.GetUtcNow().UtcDateTime)], stored.Version, cancellationToken);
    }

    public async Task WithdrawAsync(string? component, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var stored = await settings.ReadAcceptedWarningsAsync(cancellationToken);
        var others = Others(stored, component);
        if (others.Count == stored.Value.Warnings.Count)
        {
            return; // Somebody else has just done it.
        }

        events.SettingChanged("Accepted warning", $"{component}: no longer accepted");
        await SaveAsync(others, stored.Version, cancellationToken);
    }

    private static List<AcceptedWarning> Others(Stored<AcceptedWarnings> stored, string? component) => [.. stored.Value.Warnings.Where(w => w.Component != component)];

    private Task SaveAsync(IReadOnlyList<AcceptedWarning> warnings, string version, CancellationToken cancellationToken) =>
        PanelSettings.SaveAsync(unitOfWork, token => settings.SaveAsync(new AcceptedWarnings { Warnings = warnings }, version, token), cancellationToken);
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

        if (role == AppRole.Manager && sid is not null)
        {
            throw new BusinessRuleException("Il ruolo Gestore non esiste più: scegli Operatore, che ha gli stessi permessi.");
        }

        DirectoryGroup? group = null;
        if (sid is not null)
        {
            RefuseUnsuitable(sid);
            // Name and SID come from the directory, never from the browser: Windows reads more than one way of writing a SID.
            group = await directory.FindGroupAsync(sid, cancellationToken)
                ?? throw new BusinessRuleException("Il gruppo non esiste più in Active Directory. Cercalo di nuovo.");
            RefuseUnsuitable(group.Sid);
        }

        events.SettingChanged($"Role {role}", group is null ? "none" : $"{group.Name} ({group.Sid})");
        await unitOfWork.RunAsync(Operation.Administer, token => settings.SetRoleAsync(role, group, token), cancellationToken);
        monitor.Invalidate();
    }

    private static void RefuseUnsuitable(string sid)
    {
        if (WellKnownGroups.IsTooBroad(sid))
        {
            throw new BusinessRuleException("Questo gruppo contiene tutti gli utenti del dominio: scegli un gruppo specifico.");
        }

        if (WellKnownGroups.IsBuiltIn(sid))
        {
            throw new BusinessRuleException("È un gruppo predefinito di Windows: ogni computer ha il suo, con altri membri. Scegli un gruppo creato per l'applicativo.");
        }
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

        var before = await monitor.GetAsync(cancellationToken);
        try
        {
            await unitOfWork.RunAsync(
                Operation.Administer,
                async token =>
                {
                    // Waits for the writes in progress; the next ones wait for this transaction and then find the maintenance.
                    await settings.SetMaintenanceAsync(true, before.MaintenanceOn ? before.MaintenanceMessage : MaintenanceMessage, token);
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
        try
        {
            connections.Switch(target);
        }
        catch
        {
            // The site stays on this database and does not restart: nobody else would end the maintenance.
            await unitOfWork.RunAsync(Operation.Administer, token => settings.SetMaintenanceAsync(before.MaintenanceOn, before.MaintenanceMessage, token), CancellationToken.None);
            monitor.Invalidate();
            throw;
        }

        return test;
    }

    private sealed class RefusedNow : Exception;
}
