using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Principal;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Operations;

/// <param name="Plan">Only says what would be done.</param>
/// <param name="Confirm">The old server cannot be reached, and whoever runs Setup knows why.</param>
/// <param name="BackupDone">A recent copy of the database exists: whoever runs Setup may not make one.</param>
/// <param name="TestCopy">The database is a restored copy: make a separate test environment of it.</param>
/// <param name="Download">What is missing of Microsoft may be downloaded.</param>
public sealed record SetupOptions(bool Plan = false, bool Confirm = false, bool BackupDone = false, bool TestCopy = false, bool Download = false);

/// <summary>
/// The commands for a server where the application is already installed (Allegato C.2 and C.3). Each one checks everything
/// before touching anything, records in the journal what it is about to change, and puts it back if something goes wrong.
/// </summary>
public sealed class SetupCommands(SetupContext requested, SetupJournal journal, string scriptDirectory, TextWriter log, SetupOptions options)
{
    public const string UpdateScript = "update-database.sql";
    public const string MoveSourceScript = "move-1-origine.sql";
    public const string MoveTargetScript = "move-2-destinazione.sql";
    private const int EventId = 4010;

    /// <summary>These need a run of the jobs, which do not work during the maintenance, or depend on another server.</summary>
    private static readonly string[] NotDuringChange = ["jobs", "sqlsignin", "mail"];

    /// <summary>Fixed for the life of an installation on a server: something else on the server or in the database has their name.</summary>
    private static readonly string[] Fixed = ["siteName", "installDirectory", "dataDirectory", "webAccount", "jobsAccount", "testEnvironment", "useSqlLogins", "sqlWebLogin", "sqlJobsLogin"];

    /// <summary>Who runs Setup today: not a setting of the installation.</summary>
    private const string SetupLogin = "sqlSetupLogin";
    private static readonly string[] OfDatabase = ["sqlServer", "database"];
    private static readonly string[] OfMove = ["sqlServer", "database", "backupDirectory", "allowUntrustedSqlCertificate"];

    public ServerMover Mover { get; init; } = new(log);

    /// <summary>For the tests: whoever runs Setup may stop the writes and activate a server, and nothing else in SQL Server.</summary>
    public bool AssumeNoRights { get; init; }

    /// <summary>False only in the tests: leaves the server as a power failure would.</summary>
    public bool UndoOnFailure { get; init; } = true;

    /// <summary>How long the site may take to start. Shorter only in the tests of a version that never starts.</summary>
    public TimeSpan StartTimeout { get; init; } = Verification.DefaultStartTimeout;

    /// <summary>FR-071: maintenance, copy of the database, new version beside the old one, schema, switch, verification.</summary>
    public async Task<SetupOutcome> UpdateAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        await ReopenAsync(used, cancellationToken);
        var comparison = Payload.Number(requested.Payload.Version).CompareTo(Payload.Number(journal.Version!));
        if (comparison == 0 && !await IsSchemaOlderAsync(DatabaseOf(used), used, cancellationToken))
        {
            log.WriteLine($"La versione {journal.Version} è già in uso. Per riparare o modificare l'installazione usa configure.");
            return SetupOutcome.AlreadyInstalled;
        }

        var to = Same(used, requested.Answers, requested.Payload);
        var problems = new List<string>();
        if (comparison < 0)
        {
            problems.Add($"il pacchetto contiene la versione {requested.Payload.Version}, più vecchia di quella in uso ({journal.Version}). Per tornare indietro usa rollback.");
        }

        if (Different("backupDirectory") is { Count: > 0 } different)
        {
            problems.Add($"le risposte sono diverse da quelle in uso: {string.Join(", ", different)}. Prima l'aggiornamento, poi le modifiche con configure.");
        }

        problems.AddRange(new PrerequisitesStep(to, used.Answers).Check());
        problems.AddRange(new HostingBundleStep().Check());
        var database = DatabaseOf(used);
        var state = problems.Count > 0 ? null : await ExamineAsync(database, to, problems, cancellationToken);
        if (state is { IsActive: false, Pending.Count: > 0 })
        {
            problems.Add("questo server non è quello attivo e lo schema va aggiornato: aggiorna prima il server attivo, oppure attiva questo.");
        }

        if (problems.Count > 0)
        {
            return Refuse(problems);
        }

        // The same version with an older schema: the database has been restored from a copy made before the last update.
        var what = comparison == 0 ? $"Schema del database allineato alla versione {to.Payload.Version}" : $"Versione da {journal.Version} a {to.Payload.Version}";
        if (Planned([what, .. PlanOf(state!, used)]))
        {
            return SetupOutcome.Planned;
        }

        var change = new ServerChange
        {
            Kind = ChangeKind.Update,
            Answers = to.Answers,
            Version = to.Payload.Version,
            Schema = state!.Facts.Applied,
            Database = database.Target,
            IsNewVersion = !Directory.Exists(to.ReleaseDirectory),
        };
        return await ChangeAsync(used, change, async before =>
        {
            if (state.IsActive)
            {
                await PrepareDatabaseAsync(database, to, state, cancellationToken);
            }

            Mover.Prepare(to);
            Mover.Move(used, to, database.Target, used.ActivationEpoch);
            await RequireNoNewFaultAsync(to, before, cancellationToken);
            await FinishAsync(to, database, comparison == 0 ? $"schema del database allineato alla versione {to.Payload.Version}" : $"aggiornato dalla versione {used.Payload.Version} alla {to.Payload.Version}", cancellationToken);
        }, cancellationToken);
    }

    /// <summary>FR-071: ends in the opposite way a change that was interrupted; otherwise goes back to the previous version.</summary>
    public async Task<SetupOutcome> RollbackAsync(CancellationToken cancellationToken)
    {
        if (journal.Change is { } interrupted)
        {
            return Planned([$"Annullo di {Describe(interrupted.Kind)}, che si è interrotto: versione {journal.Version} e impostazioni di prima"]) ? SetupOutcome.Planned
                : await UndoAsync(cancellationToken) ? SetupOutcome.Completed : SetupOutcome.RollbackIncomplete;
        }

        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        if (await ReopenAsync(InUse(), cancellationToken))
        {
            return SetupOutcome.Completed; // The change had succeeded: only its maintenance was left to undo, not the change.
        }

        if (journal.Previous is not [.., var version])
        {
            return Refuse(["su questo server non c'è una versione precedente."]);
        }

        var used = InUse();
        var to = Same(used, used.Answers, PayloadOf(used, version));
        var problems = new List<string>();
        if (to.Payload.Differences(to.ReleaseDirectory) is { Count: > 0 } altered)
        {
            problems.Add($"la versione {version} non è integra, per esempio {altered[0]}: reinstallala con il suo pacchetto.");
        }

        var database = DatabaseOf(used);
        var state = await ExamineAsync(database, to, problems, cancellationToken, needsSchema: false);
        if (problems.Count > 0)
        {
            return Refuse(problems);
        }

        if (Planned([$"Ritorno dalla versione {journal.Version} alla {version}. I dati inseriti nel frattempo restano", .. state!.IsActive ? ["Manutenzione durante il cambio"] : Array.Empty<string>()]))
        {
            return SetupOutcome.Planned;
        }

        return await ChangeAsync(used, new ServerChange { Kind = ChangeKind.Rollback, Answers = to.Answers, Version = version, Schema = state.Facts.Applied, Database = database.Target }, async before =>
        {
            if (state.IsActive)
            {
                await StartMaintenanceAsync(database, state.Facts, cancellationToken);
            }

            Mover.Move(used, to, database.Target, used.ActivationEpoch);
            await RequireNoNewFaultAsync(to, before, cancellationToken);
            await FinishAsync(to, database, $"tornato dalla versione {used.Payload.Version} alla {version}", cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// Applies the answers that have changed, for example a new certificate, and puts back what somebody has altered: files,
    /// permissions, site, tasks. It does not need the database.
    /// </summary>
    public async Task<SetupOutcome> ConfigureAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        var to = Same(used, requested.Answers, used.Payload);
        var different = Different();
        var problems = different.Intersect(Fixed)
            .Select(name => $"{name}: non si può cambiare in un'installazione esistente. Rimuovila e collegala di nuovo (uninstall, poi attach): i dati restano nel database.").ToList();
        if (different.Intersect(OfDatabase).Any())
        {
            problems.Add("sqlServer e database si cambiano dal pannello, pagina Connessione, oppure con move-database se vanno spostati i dati.");
        }

        problems.AddRange(new PrerequisitesStep(to, used.Answers).Check());
        if (different.Any(d => d is "siteHost" or "httpsPort"))
        {
            // The new address may already be of another site: its certificate must not be taken away.
            problems.AddRange(new CertificateBindingStep(to).Check());
        }

        if (!used.Payload.CanExtract && Directory.Exists(used.ReleaseDirectory) && used.Payload.Differences(used.ReleaseDirectory) is { Count: > 0 } altered)
        {
            problems.Add($"il programma è stato modificato, per esempio {altered[0]}. Per ripararlo serve il pacchetto della versione {used.Payload.Version}.");
        }

        if (problems.Count > 0)
        {
            return Refuse(problems);
        }

        if (Planned([different.Count == 0 ? "Riparazione: file, permessi, sito e attività come devono essere" : $"Modifica di {string.Join(", ", different)}", "Il sito resta fermo per qualche secondo"]))
        {
            return SetupOutcome.Planned;
        }

        await ReopenAsync(used, cancellationToken);
        var target = DatabaseOf(used).Target;
        return await ChangeAsync(used, new ServerChange { Kind = ChangeKind.Configure, Answers = to.Answers, Version = to.Payload.Version, Database = target }, async before =>
        {
            Mover.Move(used, to, target, used.ActivationEpoch);
            await RequireNoNewFaultAsync(to, before, cancellationToken);
            await FinishAsync(to, DatabaseOf(to), different.Count == 0 ? "installazione riparata" : $"modificato: {string.Join(", ", different)}", cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// FR-074: from now on only this server writes. It takes the new number first, while the database still refuses it: the
    /// change in the database is one statement, and in that moment the old server stops and this one starts.
    /// </summary>
    public async Task<SetupOutcome> ActivateAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        await ReopenAsync(used, cancellationToken);
        var database = DatabaseOf(used);
        var problems = new List<string>();
        var state = await ExamineAsync(database, used, problems, cancellationToken);
        if (state is { IsActive: true })
        {
            if (state.Pending.Count > 0)
            {
                return Refuse(["questo server è già quello attivo, ma lo schema del database è più vecchio del programma. Esegui update."]);
            }

            log.WriteLine("Questo server è già quello attivo.");
            return SetupOutcome.AlreadyInstalled;
        }

        if (state?.Facts is { } facts && !options.Confirm && !IsThisServer(facts.ActiveHost) && !await AnswersAsync(facts.ActiveHost, used.Answers.HttpsPort, cancellationToken))
        {
            problems.Add($"il server attivo, {facts.ActiveHost}, non risponde. Se è spento o perso ripeti con --confirm: se dovesse riaccendersi, il database gli impedirà di scrivere e di inviare mail.");
        }

        if (problems.Count > 0)
        {
            return Refuse(problems);
        }

        if (Planned([$"Attivazione di {Environment.MachineName}: {state!.Facts.ActiveHost} smette subito di scrivere e di inviare mail", .. PlanOf(state, null)]))
        {
            return SetupOutcome.Planned;
        }

        return await ChangeAsync(
            used,
            new ServerChange
            {
                Kind = ChangeKind.Activate,
                Answers = used.Answers,
                Version = used.Payload.Version,
                Schema = state.Facts.Applied,
                Database = database.Target,
                Epochs = new ActivationEpochs(state.Facts.Epoch, used.ActivationEpoch),
            },
            async before =>
            {
                if (state.Pending.Count > 0)
                {
                    await PrepareDatabaseAsync(database, used, state, cancellationToken);
                }
                else if (IsOurMaintenance(state.Facts))
                {
                    await StartMaintenanceAsync(database, state.Facts, cancellationToken); // Left by the script for the administrator of SQL Server.
                }

                log.WriteLine("[eseguo] Impostazioni di questo server");
                new DataFolderStep(used).Ensure(database.Target, state.Facts.Epoch + 1);
                ServerMover.Restart(used);
                // A site that does not start must not take the place of one that works. For the database it is not active yet.
                await RequireNoNewFaultAsync(used, [.. before, "schema"], cancellationToken);
                Mover.Stage?.Invoke("ready");
                log.WriteLine("[eseguo] Attivazione");
                if (!await database.ActivateAsync(used.InstallationId, state.Facts.Epoch, cancellationToken))
                {
                    throw new InvalidOperationException("nel frattempo è stato attivato un altro server, oppure il database è stato ritirato. Controlla e ripeti.");
                }

                Mover.Stage?.Invoke("activated");
                await FinishAsync(used, database, $"server attivato al posto di {state.Facts.ActiveHost}", cancellationToken);
                log.WriteLine($"Ora punta il nome {used.Answers.SiteHost} su questo server nel DNS.");
            },
            cancellationToken);
    }

    /// <summary>FR-073: copy, restore, comparison, and only then the switch. The old database stays, retired.</summary>
    public async Task<SetupOutcome> MoveDatabaseAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        await ReopenAsync(used, cancellationToken);
        var to = Same(used, requested.Answers, used.Payload);
        var source = DatabaseOf(used);
        var target = InstallationDatabase.Chosen(to);
        if (source.Target == target.Target)
        {
            log.WriteLine("È già il database in uso.");
            return SetupOutcome.AlreadyInstalled;
        }

        var problems = new List<string>(to.Answers.Problems());
        if (Different(OfMove) is { Count: > 0 } different)
        {
            problems.Add($"con lo spostamento non si può cambiare altro: {string.Join(", ", different)}.");
        }

        var state = problems.Count > 0 ? null : await ExamineAsync(source, used, problems, cancellationToken, needsSchema: false, mayBeClosed: true);
        if (state is { IsActive: false })
        {
            problems.Add("questo server non è quello attivo: lo spostamento si fa dal server attivo.");
        }

        var (passwords, logins) = to.Answers.UseSqlLogins && problems.Count == 0 ? await PasswordsForAsync(used, to, source, target, problems, cancellationToken) : (null, LoginPasswords.None);
        var exists = problems.Count == 0 && await CheckTargetAsync(source, target, to, state!, passwords, problems, cancellationToken);
        if (problems.Count == 0 && !exists && state!.Facts.RetiredAt is not null)
        {
            problems.Add($"{Text(source)} è già chiuso, ma la copia non c'è: esegui anche {MoveTargetScript}, oppure riaprilo come spiegato all'inizio di {MoveSourceScript}.");
        }

        if (problems.Count > 0)
        {
            return Refuse(problems);
        }

        if (Planned(
        [
            "Manutenzione: gli utenti non possono lavorare fino alla fine",
            exists ? $"{Text(target)} esiste già, preparato con gli script: non viene ricreato" : $"Copia di {Text(source)} e ripristino in {Text(target)}",
            "Confronto di tutte le tabelle e di tutti i documenti", $"{Text(source)} resta intatto, ma ritirato: l'applicativo non lo userà più",
        ]))
        {
            return SetupOutcome.Planned;
        }

        return await ChangeAsync(used, new ServerChange { Kind = ChangeKind.MoveDatabase, Answers = to.Answers, Version = to.Payload.Version, Database = source.Target }, async before =>
        {
            // Closed before it is copied: what is written afterwards, by anybody, would be lost.
            await StartMaintenanceAsync(source, state!.Facts, cancellationToken);
            Mover.Stage?.Invoke("maintenance");
            if (state.Facts.RetiredAt is null && !await source.RetireAsync(used.ActivationEpoch, cancellationToken))
            {
                throw new InvalidOperationException("la manutenzione è stata terminata, oppure è stato attivato un altro server. Controlla e ripeti.");
            }

            Mover.Stage?.Invoke("retired");
            if (passwords is { } chosen)
            {
                // Before they are set there. Those of the server in use stay beside them: the way back needs them.
                new DataFolderStep(to).KeepPasswords(target.Target.Server, chosen);
            }

            if (!exists)
            {
                log.WriteLine($"[eseguo] Copia di {Text(source)}");
                var file = await source.BackupAsync(Empty(to.Answers.BackupDirectory), cancellationToken);
                log.WriteLine($"[eseguo] Ripristino in {Text(target)}");
                await target.CreateFromAsync(file, cancellationToken);
                await target.RunAsync(AccountsScript(to, null, logins), cancellationToken, passwords);
                log.WriteLine($"La copia resta in {file}: contiene tutti i dati, eliminala quando non serve più.");
            }

            if (state.IsOwner)
            {
                log.WriteLine("[eseguo] Confronto dei dati e dei documenti");
                var fingerprints = await Task.WhenAll(source.FingerprintAsync(cancellationToken), target.FingerprintAsync(cancellationToken));
                if (fingerprints[0].Except(fingerprints[1]).Concat(fingerprints[1].Except(fingerprints[0])).ToList() is { Count: > 0 } wrong)
                {
                    throw new InvalidOperationException($"i due database non sono uguali: {string.Join("; ", wrong)}. Resta in uso quello di prima; elimina la copia in {Text(target)} prima di riprovare.");
                }
            }

            Mover.Stage?.Invoke("compared");
            if (passwords is { } tried && await SqlAccounts.ProblemsAsync(to, target, tried, cancellationToken) is { Count: > 0 } refused)
            {
                throw new InvalidOperationException(string.Join(" ", refused));
            }

            await target.ReinstateAsync(cancellationToken);
            Mover.Move(used, to, target.Target, used.ActivationEpoch);
            // With the scripts the old database was already closed: its faults are not those of the new one.
            await RequireNoNewFaultAsync(to, [.. before.Except(["database", "schema"])], cancellationToken);
            await FinishAsync(to, target, $"database spostato da {Text(source)} a {Text(target)}", cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// The passwords for the database of a move, and what to do with the logins there. On the same instance they are the logins in use:
    /// changing them would stop the site before the move is decided. Another instance has passwords of its own.
    /// </summary>
    private static async Task<((string Web, string Jobs)? Passwords, LoginPasswords Logins)> PasswordsForAsync(
        SetupContext used, SetupContext to, InstallationDatabase source, InstallationDatabase target, List<string> problems, CancellationToken cancellationToken)
    {
        var folder = new DataFolderStep(used);
        try
        {
            if (await source.InstanceAsync(cancellationToken) != await target.InstanceAsync(cancellationToken))
            {
                return (to.Passwords.Application ?? folder.ReadPasswords(target.Target.Server) ?? (SqlPasswords.NewPassword(), SqlPasswords.NewPassword()), to.LoginPasswords);
            }
        }
        catch (SqlException error)
        {
            problems.Add($"{DatabaseStep.Explain(error)} ({error.Message})");
            return (null, LoginPasswords.None);
        }

        if (folder.ReadPasswords(source.Target.Server) is not { } current)
        {
            problems.Add("le password degli utenti di SQL Server non sono leggibili: prima esegui sql-passwords.");
            return (null, LoginPasswords.None);
        }

        return (current, LoginPasswords.None);
    }

    /// <summary>
    /// New passwords for the logins of site and jobs, whoever has made them. The site is stopped first: going on with the old ones it
    /// would have its login locked. Whoever runs Setup may set them with the right on the logins; without it each login changes its
    /// own. It has no entry in the journal: if it stops half way, it is enough to run it again.
    /// </summary>
    public async Task<SetupOutcome> ChangePasswordsAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        if (!used.Answers.UseSqlLogins)
        {
            return Refuse(["questa installazione entra in SQL Server con gli account di Windows: non ha password."]);
        }

        await ReopenAsync(used, cancellationToken);
        var database = DatabaseOf(used);
        var folder = new DataFolderStep(used);
        var given = used.Passwords.Application;
        var kept = folder.ReadPasswords(database.Target.Server);
        var next = folder.ReadPasswords(SqlPasswordFile.NextOf(database.Target.Server)); // Of a run that has stopped half way.
        (string? Web, string? Jobs) working;
        var maySet = !AssumeNoRights;
        try
        {
            if (await database.AcceptsOnlyWindowsAsync(cancellationToken))
            {
                return Refuse([SqlAccounts.OnlyWindows]); // No password would work, and the good ones would be thrown away.
            }

            maySet = maySet && await database.CanCreateLoginsAsync(cancellationToken);
            working = await WorkingAsync([kept, next, given]);
        }
        catch (SqlException error)
        {
            return Refuse([$"{DatabaseStep.Explain(error)} ({error.Message})"]);
        }

        var isAlreadyChanged = given is { } already && working == already;
        if (!isAlreadyChanged && SqlAccounts.TooShort(given) is { } tooShort)
        {
            return Refuse([tooShort]);
        }

        if (!maySet && (working.Web is null || working.Jobs is null))
        {
            return Refuse(
            [
                $"nessuna password conosciuta funziona più per {string.Join(" e ", new[] { working.Web is null ? used.WebSqlLogin : null, working.Jobs is null ? used.JobsSqlLogin : null }.OfType<string>())}, e il tuo utente non può darne una nuova. "
                    + $"Ferma il sito, chiedi a chi gestisce SQL Server di dare a quegli utenti una password nuova e di sbloccarli, poi ripeti con le password nelle variabili d'ambiente {SqlPasswords.WebVariable} e {SqlPasswords.JobsVariable}.",
            ]);
        }

        if (Planned([$"Password nuove per {used.WebSqlLogin} e {used.JobsSqlLogin}", "Il sito resta fermo per qualche secondo"]))
        {
            return SetupOutcome.Planned;
        }

        var wanted = given ?? (SqlPasswords.NewPassword(), SqlPasswords.NewPassword());
        var changed = false;
        try
        {
            log.WriteLine($"[eseguo] Arresto di {used.SiteUrl} e dei processi");
            Mover.Stage?.Invoke("stopping");
            ServerMover.Stop(used);
            folder.KeepPasswords(SqlPasswordFile.NextOf(database.Target.Server), wanted); // Before they are set: whatever happens, they are not lost.
            Mover.Stage?.Invoke("kept");
            log.WriteLine("[eseguo] Password in SQL Server");
            if (isAlreadyChanged)
            {
                log.WriteLine("Sono già quelle nuove.");
            }
            else if (maySet)
            {
                await database.RunAsync(
                    InstallationScript.LoginsScript(used.WebSqlLogin, used.JobsSqlLogin, used.LoginPasswords == LoginPasswords.Replaced ? LoginPasswords.Replaced : LoginPasswords.Changed), cancellationToken, wanted);
            }
            else
            {
                await ChangeOwnAsync(used.WebSqlLogin, working.Web!, wanted.Item1);
                Mover.Stage?.Invoke("half");
                await ChangeOwnAsync(used.JobsSqlLogin, working.Jobs!, wanted.Item2);
            }

            Mover.Stage?.Invoke("set");
            folder.KeepPasswords(database.Target.Server, wanted, onlyThese: true);
            changed = true;
        }
#pragma warning disable CA1031 // Whatever the reason, the site must start again.
        catch (Exception error) when (UndoOnFailure)
#pragma warning restore CA1031
        {
            log.WriteLine($"[errore] {error.Message}");
            changed = await KeepWhatWorksAsync();
        }

        if (changed && !await CloseSessionsAsync())
        {
            log.WriteLine("[attenzione] Il tuo utente non può vedere né chiudere le sessioni aperte con le password di prima. Se qualcun altro poteva conoscerle, fallo fare a chi gestisce SQL Server.");
        }

        Start(used);
        if (!changed)
        {
            log.WriteLine("Le password non sono cambiate, o non tutte. Risolvi la causa e ripeti il comando.");
            return SetupOutcome.RolledBack;
        }

        Record(used, "password degli utenti di SQL Server cambiate");
        return SetupOutcome.Completed;

        // Its rules may refuse a password that is already in use.
        Task ChangeOwnAsync(string login, string old, string next) => old == next ? Task.CompletedTask : database.As(new SqlLogin(login, old)).ChangeOwnPasswordAsync(next);

        async Task<(string? Web, string? Jobs)> WorkingAsync(IReadOnlyList<(string Web, string Jobs)?> candidates) => (
            await SqlAccounts.FirstGoodAsync(database, used.WebSqlLogin, candidates.Select(c => c?.Web), cancellationToken),
            await SqlAccounts.FirstGoodAsync(database, used.JobsSqlLogin, candidates.Select(c => c?.Jobs), cancellationToken));

        // Those of the site and of the jobs have ended with their processes. Others would be of somebody who knew the old passwords.
        async Task<bool> CloseSessionsAsync()
        {
            try
            {
                return await database.CloseSessionsAsync([used.WebSqlLogin, used.JobsSqlLogin], cancellationToken);
            }
#pragma warning disable CA1031 // The site must start again all the same.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log.WriteLine($"[errore] {error.Message}");
                return false;
            }
        }

        // An error does not say whether SQL Server has changed them: only signing in does. True if both are the new ones.
        async Task<bool> KeepWhatWorksAsync()
        {
            try
            {
                if (await WorkingAsync([wanted, kept, next]) is ({ } web, { } jobs))
                {
                    folder.KeepPasswords(database.Target.Server, (web, jobs), onlyThese: true);
                    return (web, jobs) == wanted;
                }
            }
#pragma warning disable CA1031 // As above: whatever the reason, the site must start again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log.WriteLine($"[errore] {error.Message}");
            }

            return false; // Both the old and the new ones stay on this server, for the next run.
        }
    }

    private void Start(SetupContext context)
    {
        log.WriteLine($"[eseguo] Avvio di {context.SiteUrl}");
        try
        {
            new StartSiteStep(context).Apply();
        }
        finally
        {
            // Each one whatever happens to the other: people can work without the jobs, and the jobs without the site.
            var tasks = new ScheduledTaskStep(context);
            tasks.Undo(); // Stopped, they are disabled: made again they work.
            tasks.Apply();
        }
    }

    /// <summary>Before a removal: an interrupted change may have left parts that the answers in use do not name.</summary>
    public SetupOutcome ForgetInterrupted()
    {
        if (journal.Change is { Kind: ChangeKind.MoveDatabase } or { Restoring: true })
        {
            return Refuse(["un intervento sul database si è interrotto: esegui prima rollback, altrimenti il database può restare chiuso."]);
        }

        if (journal.Change is { } change)
        {
            ServerMover.Remove(TargetOf(change));
            if (change.StartedMaintenance)
            {
                log.WriteLine("[attenzione] Nel database resta la manutenzione dell'intervento interrotto. La termina l'attivazione di un altro server, oppure chi gestisce SQL Server.");
            }

            journal.Abandon();
        }

        return SetupOutcome.Completed;
    }

    private static string? Empty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string Text(InstallationDatabase database) => $"{database.Target.Database} su {database.Target.Server}";

    private static bool IsThisServer(string host) => string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    private static string Describe(ChangeKind kind) => kind switch
    {
        ChangeKind.Update => "un aggiornamento",
        ChangeKind.Rollback => "un ritorno alla versione precedente",
        ChangeKind.Configure => "una modifica",
        ChangeKind.Activate => "un'attivazione",
        _ => "uno spostamento del database",
    };

    /// <summary>What the context of another version or other answers has in common with the installation.</summary>
    private SetupContext Same(SetupContext used, SetupAnswers answers, Payload payload)
    {
        var same = requested.With(answers, payload);
        (same.InstallationId, same.ActivationEpoch) = (used.InstallationId, used.ActivationEpoch);
        return same;
    }

    private SetupContext InUse()
    {
        var host = requested.Files.ReadHost();
        var used = requested.With(journal.Recorded!, PayloadOf(new SetupContext(journal.Recorded!, requested.Payload), journal.Version!));
        (used.InstallationId, used.ActivationEpoch) = (host.InstallationId, host.ActivationEpoch);
        return used;
    }

    private Payload PayloadOf(SetupContext context, string version) =>
        version == requested.Payload.Version ? requested.Payload : Payload.FromInstalled(context.ReleaseDirectoryOf(version));

    /// <summary>What a change wanted to create. Only its names are needed, to remove it.</summary>
    private static SetupContext TargetOf(ServerChange change) => new(change.Answers, Payload.Named(change.Version));

    /// <summary>The site can write its connection file: Setup, with more rights, does not follow it where the site itself may not go.</summary>
    private static InstallationDatabase DatabaseOf(SetupContext context)
    {
        return InstallationDatabase.InUse(context);
    }

    private IReadOnlyList<string> Different(params string[] except) => [.. requested.Answers.DifferencesFrom(journal.Recorded!).Except(except).Where(d => d != SetupLogin)];

    private string? Unavailable() =>
        !journal.IsComplete || journal.Recorded is null || journal.Version is null ? "su questo server non c'è un'installazione completa. Usa install o attach."
        : journal.Change is { } change ? $"{Describe(change.Kind)} si è interrotto. Esegui rollback per tornare allo stato di prima, poi riprova."
        : null;

    private SetupOutcome Refuse(IReadOnlyList<string> problems)
    {
        foreach (var problem in problems)
        {
            log.WriteLine($"[controllo] {problem}");
        }

        return SetupOutcome.ChecksFailed;
    }

    private bool Planned(IEnumerable<string> plan)
    {
        foreach (var line in plan)
        {
            log.WriteLine($"[previsto] {line}");
        }

        return options.Plan;
    }

    /// <param name="state">The database now.</param>
    /// <param name="used">The version to go back to, if it is on this server.</param>
    private static IEnumerable<string> PlanOf(DatabaseState state, SetupContext? used)
    {
        if (state.Pending.Count > 0)
        {
            yield return "Modifica dello schema del database";
        }

        // Also when the administrator of SQL Server has already changed the schema with the script.
        if (state.Pending.Concat(used is null ? [] : state.Facts.Applied.Except(used.Payload.Migrations)).Any(InstallationScript.IsBreaking))
        {
            yield return "ATTENZIONE: dopo, la versione di prima non può più usare questo database. Per tornare indietro serve la copia";
        }

        if (state.IsActive || state.Pending.Count > 0)
        {
            yield return state.MakesBackup ? "Manutenzione e copia del database" : "Manutenzione. La copia del database esiste già, come hai confermato";
        }
        else if (used is not null)
        {
            yield return "Questo server non è quello attivo: gli utenti non se ne accorgono";
        }
    }

    private static bool IsOurMaintenance(InstallationFacts facts) => facts is { MaintenanceOn: true, MaintenanceMessage: InstallationDatabase.MaintenanceMessage };

    private static async Task<bool> IsSchemaOlderAsync(InstallationDatabase database, SetupContext used, CancellationToken cancellationToken)
    {
        try
        {
            return await database.ReadAsync(cancellationToken) is { } facts && used.Payload.Migrations.Except(facts.Applied).Any();
        }
        catch (SqlException)
        {
            return false; // The verification that follows says what is wrong with the database.
        }
    }

    /// <summary>Reads the database and says everything that would prevent the change. Without rights it leaves a script for who has them.</summary>
    /// <param name="database">The database in use.</param>
    /// <param name="to">The version that will work with it.</param>
    /// <param name="problems">Where to add what is found.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="needsSchema">The change also brings the schema up to date, after a copy.</param>
    /// <param name="mayBeClosed">Already closed for a move, by the script.</param>
    private async Task<DatabaseState?> ExamineAsync(
        InstallationDatabase database, SetupContext to, List<string> problems, CancellationToken cancellationToken, bool needsSchema = true, bool mayBeClosed = false)
    {
        InstallationFacts? facts;
        DatabaseRights rights;
        try
        {
            facts = await database.ReadAsync(cancellationToken);
            rights = await database.RightsAsync(cancellationToken);
        }
        catch (SqlException error)
        {
            problems.Add($"{DatabaseStep.Explain(error)} ({error.Message})");
            return null;
        }

        if (AssumeNoRights)
        {
            rights = new DatabaseRights(false, false, rights.Maintain);
        }

        if (facts is null || facts.InstallationId != to.InstallationId)
        {
            problems.Add($"{Text(database)} non appartiene a questa installazione.");
            return null;
        }

        if (facts.RetiredAt is not null && !(mayBeClosed && facts.MaintenanceOn))
        {
            problems.Add($"{Text(database)} è stato ritirato: i dati sono stati spostati altrove.");
            return null;
        }

        if (facts.Applied.Except(to.Payload.Migrations).Where(InstallationScript.IsBreaking).ToList() is { Count: > 0 } breaking)
        {
            problems.Add($"la versione {to.Payload.Version} non può usare lo schema attuale del database ({string.Join(", ", breaking)}): serve una versione più recente. Per tornare allo schema di prima "
                + "andrebbe ripristinata una copia, e i dati inseriti dopo andrebbero persi: Setup non lo fa. Rivolgiti a chi gestisce SQL Server.");
        }

        var pending = needsSchema ? to.Payload.Migrations.Except(facts.Applied).ToList() : [];
        var state = new DatabaseState(facts, IsThisServer(facts.ActiveHost) && facts.Epoch == to.ActivationEpoch, pending, rights.Owner, rights.Backup, rights.Backup && !options.BackupDone);
        if (pending.Count > 0 && !rights.Owner)
        {
            var isBreaking = pending.Any(InstallationScript.IsBreaking);
            var file = Path.Combine(scriptDirectory, UpdateScript);
            await File.WriteAllTextAsync(
                file,
                DatabaseScripts.Update(database.Target.Database, Empty(requested.Answers.BackupDirectory), SchemaScript(to, to.SetupAccount), isBreaking), cancellationToken);
            problems.Add($"il tuo utente non può modificare lo schema. Chiedi a chi gestisce SQL Server di eseguire {file}: ferma gli utenti, fa una copia e cambia lo schema. Poi riavvia Setup con --backup-done."
                + (isBreaking ? " Attenzione: dopo quello script la versione in uso non può più lavorare con il database." : ""));
        }
        else if (!rights.Maintain)
        {
            problems.Add("il tuo utente non può mettere in manutenzione né attivare server. Chiedi a chi gestisce SQL Server di aggiungerlo al ruolo ti_setup del database.");
        }
        else if (needsSchema && (state.IsActive || pending.Count > 0) && !rights.Backup && !options.BackupDone)
        {
            problems.Add("il tuo utente non può creare e ripristinare copie del database. Fatti confermare che ne esiste una di oggi, poi ripeti con --backup-done.");
        }

        return state;
    }

    /// <summary>True when the target already exists and is the copy prepared with the scripts.</summary>
    private async Task<bool> CheckTargetAsync(
        InstallationDatabase source, InstallationDatabase target, SetupContext to, DatabaseState state, (string Web, string Jobs)? passwords, List<string> problems, CancellationToken cancellationToken)
    {
        try
        {
            if (to.Answers.UseSqlLogins && await target.AcceptsOnlyWindowsAsync(cancellationToken))
            {
                problems.Add($"destinazione: {SqlAccounts.OnlyWindows}");
                return false;
            }

            if (await target.ProductVersionAsync(cancellationToken) < await source.ProductVersionAsync(cancellationToken))
            {
                problems.Add("la destinazione è una versione di SQL Server più vecchia: non può aprire il database.");
                return false;
            }

            if (await target.ExistsAsync(cancellationToken))
            {
                var found = await target.ReadAsync(cancellationToken);
                // A copy made by the scripts was closed in the same moment as the database in use. Another one, such as the database of
                // an earlier move, may be of any time.
                if (found?.InstallationId != state.Facts.InstallationId || state.Facts.RetiredAt is null || found.RetiredAt != state.Facts.RetiredAt)
                {
                    problems.Add($"{Text(target)} esiste già e non è una copia preparata per lo spostamento. Scegli un altro nome: Setup non sostituisce mai un database.");
                }
                else if (!await target.KnowsAccountsAsync(to.WebSqlLogin, to.JobsSqlLogin, cancellationToken))
                {
                    problems.Add($"in {Text(target)} mancano gli accessi: esegui tutto lo script {MoveTargetScript}.");
                }
                else if (!state.IsOwner && (await target.ReadPropertyAsync(InstallationDatabase.ComparedProperty, cancellationToken) is null
                    || await target.ReadPropertyAsync(InstallationDatabase.FingerprintProperty, cancellationToken) is not { } copied
                    || await source.ReadPropertyAsync(InstallationDatabase.FingerprintProperty, cancellationToken) != copied || state.Facts.RetiredAt is null))
                {
                    // Who cannot read the data trusts the comparison of the scripts, which must be about this copy.
                    problems.Add($"{Text(target)} non risulta confrontato con il database in uso: esegui di nuovo {MoveSourceScript} e poi, dopo aver eliminato quella copia, {MoveTargetScript}.");
                }
                else if (passwords is { } used && await SqlAccounts.ProblemsAsync(to, target, used, cancellationToken) is { Count: > 0 } refused)
                {
                    problems.AddRange(refused);
                    problems.Add($"Se le password scritte in {MoveTargetScript} sono altre, mettile nelle variabili d'ambiente {SqlPasswords.WebVariable} e {SqlPasswords.JobsVariable} e ripeti.");
                }

                return true;
            }

            var isSameInstance = string.Equals(source.Target.Server, target.Target.Server, StringComparison.OrdinalIgnoreCase);
            if (!isSameInstance && Empty(to.Answers.BackupDirectory) is null)
            {
                problems.Add("backupDirectory: indica una cartella che tutte e due le istanze possono usare, per esempio una condivisione di rete.");
            }
            else if (!state.IsOwner || !state.CanBackup || !await target.CanCreateAsync(cancellationToken))
            {
                var file = $"{(Empty(to.Answers.BackupDirectory) ?? @"C:\DA-COMPLETARE").TrimEnd('\\')}\\{source.Target.Database}-spostamento.bak";
                await File.WriteAllTextAsync(Path.Combine(scriptDirectory, MoveSourceScript), DatabaseScripts.MoveSource(source.Target.Database, file), cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(scriptDirectory, MoveTargetScript), DatabaseScripts.MoveTarget(target.Target.Database, file, AccountsScript(to, to.SetupAccount, to.WrittenPasswords)), cancellationToken);
                problems.Add($"il tuo utente non ha i diritti per copiare o creare il database. Chiedi a chi gestisce SQL Server di eseguire {MoveSourceScript} e poi {MoveTargetScript}, "
                    + $"in {scriptDirectory}, poi riavvia Setup. Dal primo script gli utenti vedono la manutenzione."
                    + (to.Answers.UseSqlLogins ? $" Nel secondo deve scrivere due password: mettile nelle variabili d'ambiente {SqlPasswords.WebVariable} e {SqlPasswords.JobsVariable}." : ""));
            }
            else if (await target.FreeSpaceAsync(cancellationToken) is { } free && free < await source.SizeAsync(cancellationToken) * 11 / 10)
            {
                problems.Add($"sul disco della destinazione ci sono solo {free} MB liberi.");
            }
        }
        catch (SqlException error)
        {
            problems.Add($"destinazione: {DatabaseStep.Explain(error)} ({error.Message})");
        }

        return false;
    }

    /// <summary>Stops the writes. The change remembers whether the maintenance is its own, before starting it.</summary>
    private async Task StartMaintenanceAsync(InstallationDatabase database, InstallationFacts facts, CancellationToken cancellationToken)
    {
        log.WriteLine("[eseguo] Manutenzione");
        Note(c => c with { StartedMaintenance = !facts.MaintenanceOn || IsOurMaintenance(facts) });
        await database.StartMaintenanceAsync(cancellationToken);
    }

    /// <summary>Maintenance, copy and schema.</summary>
    private async Task PrepareDatabaseAsync(InstallationDatabase database, SetupContext to, DatabaseState state, CancellationToken cancellationToken)
    {
        await StartMaintenanceAsync(database, state.Facts, cancellationToken);
        Mover.Stage?.Invoke("maintenance");
        if (state.MakesBackup)
        {
            log.WriteLine($"[eseguo] Copia di {Text(database)}");
            var entries = await database.CountAuditAsync(cancellationToken);
            var file = await database.BackupAsync(Empty(requested.Answers.BackupDirectory), cancellationToken);
            Note(c => c with { Backup = file, AuditEntries = entries });
            log.WriteLine($"Copia in {file}");
        }

        Mover.Stage?.Invoke("copied");
        if (state.Pending.Count > 0)
        {
            log.WriteLine("[eseguo] Schema del database");
            await database.RunAsync(SchemaScript(to, null), cancellationToken);
        }

        Mover.Stage?.Invoke("schema");
    }

    private void Note(Func<ServerChange, ServerChange> more) => journal.Begin(more(journal.Change!));

    private static string SchemaScript(SetupContext to, string? setupLogin)
    {
        var database = to.Files.ReadConnection().Current.Database;
        return InstallationScript.Build(new InstallationScriptOptions(
            database, to.WebSqlLogin, to.JobsSqlLogin, to.InstallationId, Environment.MachineName, to.Answers.TestEnvironment, setupLogin, KeepsAccounts: true)) + to.SchemaScript;
    }

    private static string AccountsScript(SetupContext to, string? setupLogin, LoginPasswords passwords) => InstallationScript.Build(new InstallationScriptOptions(
        to.Answers.Database, to.WebSqlLogin, to.JobsSqlLogin, to.InstallationId, Environment.MachineName, to.Answers.TestEnvironment, setupLogin, Existing: true, Passwords: passwords));

    /// <summary>Records the change, makes it, and undoes it if anything fails.</summary>
    private async Task<SetupOutcome> ChangeAsync(SetupContext used, ServerChange change, Func<IReadOnlyList<string>, Task> work, CancellationToken cancellationToken)
    {
        var before = await FaultsAsync(used, cancellationToken);
        journal.Begin(change);
        try
        {
            await work(before);
            return SetupOutcome.Completed;
        }
#pragma warning disable CA1031 // Whatever the reason, the server must go back to its previous state.
        catch (Exception error) when (UndoOnFailure)
#pragma warning restore CA1031
        {
            log.WriteLine($"[errore] {error.Message}");
            if (journal.Change is null)
            {
                log.WriteLine("L'intervento era già concluso. Se gli utenti vedono ancora la manutenzione, ripeti il comando: la termina.");
                return SetupOutcome.RollbackIncomplete;
            }

            return await UndoAsync(CancellationToken.None) ? SetupOutcome.RolledBack : SetupOutcome.RollbackIncomplete;
        }
    }

    /// <summary>Puts back version, settings and, only if the old version could not use it any more, the database.</summary>
    private async Task<bool> UndoAsync(CancellationToken cancellationToken)
    {
        var change = journal.Change!;
        log.WriteLine($"[annullo] {Describe(change.Kind)}: torna la versione {journal.Version} con le impostazioni di prima");
        try
        {
            var used = InUse();
            var database = InstallationDatabase.Before(used, change);
            if (change is { Kind: ChangeKind.Activate, Epochs: { } epochs, Restoring: false }
                && await database.ReadAsync(cancellationToken) is { } now && IsThisServer(now.ActiveHost) && now.Epoch == epochs.Active + 1)
            {
                // The other server has already stopped, and people may have worked here: it can only be completed.
                log.WriteLine("L'attivazione era già avvenuta: la completo. Per tornare al server di prima esegui activate su quello.");
                await FinishAsync(used, database, "attivazione completata", cancellationToken);
                return true;
            }

            if (change.Kind == ChangeKind.MoveDatabase)
            {
                await database.ReinstateAsync(cancellationToken);
            }
            else if (change.Kind is ChangeKind.Update or ChangeKind.Activate)
            {
                await RestoreAsync(database, change, used, cancellationToken);
            }

            Mover.Move(TargetOf(change), used, database.Target, change.Epochs?.Own ?? used.ActivationEpoch);
            if (change.StartedMaintenance)
            {
                await database.EndMaintenanceAsync(cancellationToken);
            }

            journal.Abandon();
            if (change.IsNewVersion)
            {
                Discard(used.ReleaseDirectoryOf(change.Version));
            }

            Record(used, $"annullato: {Describe(change.Kind)}");
            return true;
        }
#pragma warning disable CA1031 // The journal still says what is left to undo: the next run goes on from there.
        catch (Exception error) when (UndoOnFailure)
#pragma warning restore CA1031
        {
            log.WriteLine($"[errore] {error.Message}");
            log.WriteLine("Il server non è ancora tornato allo stato di prima. Risolvi la causa ed esegui rollback.");
            return false;
        }
    }

    private async Task RestoreAsync(InstallationDatabase database, ServerChange change, SetupContext used, CancellationToken cancellationToken)
    {
        if (!change.Restoring)
        {
            var facts = await database.ReadAsync(cancellationToken) ?? throw new InvalidOperationException($"{Text(database)} non è leggibile.");
            // After an activation the version to go back to is on another server: what counts is the schema that was there.
            var known = change.Kind == ChangeKind.Activate ? change.Schema : used.Payload.Migrations;
            if (!facts.Applied.Except(known).Any(InstallationScript.IsBreaking))
            {
                return; // Whatever has been added does not disturb the old version.
            }

            if (change.Backup is null)
            {
                throw new InvalidOperationException("La versione di prima non può usare il nuovo schema: chi gestisce SQL Server deve ripristinare la copia fatta prima dell'aggiornamento. Poi esegui rollback.");
            }

            if (!facts.MaintenanceOn || await database.CountAuditAsync(cancellationToken) != change.AuditEntries)
            {
                throw new InvalidOperationException($"Dopo la copia {change.Backup} qualcuno ha riaperto il sito: nel database ci possono essere dati che la copia non ha. Setup non la ripristina.");
            }

            Note(c => c with { Restoring = true });
        }

        log.WriteLine($"[annullo] Database dalla copia {change.Backup}");
        ServerMover.Stop(TargetOf(change));
        SqlConnection.ClearAllPools();
        await database.RestoreAsync(change.Backup!, () => Mover.Stage?.Invoke("offline"), cancellationToken);
        Note(c => c with { Restoring = false });
    }

    /// <summary>
    /// The change has succeeded. From here it cannot be undone as an interrupted one, because people start to work again: if
    /// Setup stops before ending the maintenance, the journal says so and the next command ends it.
    /// </summary>
    private async Task FinishAsync(SetupContext to, InstallationDatabase database, string what, CancellationToken cancellationToken)
    {
        try
        {
            await database.SaveSettingsAsync(to.Answers, cancellationToken);
        }
        catch (SqlException error)
        {
            log.WriteLine($"[attenzione] La copia delle impostazioni nel database non è aggiornata: {error.Message}");
        }

        var unused = journal.Finish();
        Mover.Stage?.Invoke("finished");
        await ReopenAsync(to, cancellationToken);
        foreach (var version in unused)
        {
            Discard(to.ReleaseDirectoryOf(version));
        }

        Record(to, what);
    }

    /// <summary>Ends the maintenance of a change that has succeeded. True if there was one to end.</summary>
    private async Task<bool> ReopenAsync(SetupContext used, CancellationToken cancellationToken)
    {
        if (!journal.MustReopen || options.Plan)
        {
            return false;
        }

        await DatabaseOf(used).EndMaintenanceAsync(cancellationToken);
        journal.Reopened();
        log.WriteLine("Manutenzione terminata: gli utenti possono lavorare.");
        return true;
    }

    /// <summary>A file still open must not turn a finished change into a failed one.</summary>
    private void Discard(string folder)
    {
        try
        {
            Folder.Delete(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.WriteLine($"[attenzione] {folder} non serve più ma non si elimina: {error.Message}");
        }
    }

    private async Task<IReadOnlyList<string>> FaultsAsync(SetupContext context, CancellationToken cancellationToken) =>
        [.. (await new Verification(context) { StartTimeout = StartTimeout }.RunAsync(cancellationToken, NotDuringChange)).Where(r => r.Status == CheckStatus.Failed).Select(r => r.Id)];

    /// <summary>A fault that was there before does not prevent a change, which may be made to repair it.</summary>
    private async Task RequireNoNewFaultAsync(SetupContext to, IReadOnlyList<string> before, CancellationToken cancellationToken)
    {
        var failed = (await new Verification(to) { StartTimeout = StartTimeout }.RunAsync(cancellationToken, NotDuringChange)).Where(r => r.Status == CheckStatus.Failed && !before.Contains(r.Id)).ToList();
        if (failed.Count > 0)
        {
            throw new InvalidOperationException($"la verifica non è riuscita: {string.Join("; ", failed.Select(r => $"{r.Name}: {r.Detail}"))}");
        }
    }

    private static async Task<bool> AnswersAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await client.ConnectAsync(host, port, limit.Token);
            return true;
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>In the event log of Windows, and from there to the SIEM (SEC-15): the audit log of the database cannot tell what happens to the server.</summary>
    private void Record(SetupContext context, string what)
    {
        log.WriteLine($"Fatto: {what}.");
        try
        {
            EventLog.WriteEntry(context.Answers.SiteName, $"Setup. User: {WindowsIdentity.GetCurrent().Name}. {what}.", EventLogEntryType.Warning, EventId);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            log.WriteLine($"[attenzione] L'evento non è stato registrato: {error.Message}");
        }
    }

    /// <param name="Facts">What the database says.</param>
    /// <param name="IsActive">This server is the one that may write.</param>
    /// <param name="Pending">Changes of the schema still to be made.</param>
    /// <param name="IsOwner">Whoever runs Setup may read and change everything.</param>
    /// <param name="CanBackup">They may make a copy and put it back.</param>
    /// <param name="MakesBackup">Setup makes the copy: they have not said that there is already one.</param>
    private sealed record DatabaseState(InstallationFacts Facts, bool IsActive, IReadOnlyList<string> Pending, bool IsOwner, bool CanBackup, bool MakesBackup);
}
