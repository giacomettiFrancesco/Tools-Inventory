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
public sealed record SetupOptions(bool Plan = false, bool Confirm = false, bool BackupDone = false, bool TestCopy = false);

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
    private static readonly string[] Fixed = ["siteName", "installDirectory", "dataDirectory", "webAccount", "jobsAccount", "testEnvironment"];
    private static readonly string[] OfDatabase = ["sqlServer", "database"];
    private static readonly string[] OfMove = ["sqlServer", "database", "backupDirectory", "allowUntrustedSqlCertificate"];

    public ServerMover Mover { get; init; } = new(log);

    /// <summary>False only in the tests: leaves the server as a power failure would.</summary>
    public bool UndoOnFailure { get; init; } = true;

    /// <summary>FR-071: maintenance, copy of the database, new version beside the old one, schema, switch, verification.</summary>
    public async Task<SetupOutcome> UpdateAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        var comparison = Payload.Number(requested.Payload.Version).CompareTo(Payload.Number(journal.Version!));
        if (comparison == 0)
        {
            await EndForgottenMaintenanceAsync(used, cancellationToken);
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

        List<string> plan = [$"Versione da {journal.Version} a {to.Payload.Version}", .. PlanOf(state!)];
        if (Planned(plan))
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
                change = change with { Backup = await PrepareDatabaseAsync(database, to, state, copy => journal.Begin(change with { Backup = copy }), cancellationToken) };
            }

            Mover.Prepare(to);
            Mover.Move(used, to, database.Target, used.ActivationEpoch);
            await RequireNoNewFaultAsync(to, before, cancellationToken);
            await FinishAsync(to, database, $"aggiornato dalla versione {used.Payload.Version} alla {to.Payload.Version}", cancellationToken);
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
        if (state?.Facts.Applied.Except(to.Payload.Migrations).Where(InstallationScript.IsBreaking).ToList() is { Count: > 0 } breaking)
        {
            problems.Add($"la versione {version} non può usare lo schema attuale del database ({string.Join(", ", breaking)}). Serve ripristinare la copia fatta prima dell'aggiornamento: "
                + "i dati inseriti dopo andrebbero persi, quindi Setup non lo fa. Rivolgiti a chi gestisce SQL Server.");
        }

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
                await database.StartMaintenanceAsync(cancellationToken);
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

        var target = used.Files.ReadConnection().Current;
        return await ChangeAsync(used, new ServerChange { Kind = ChangeKind.Configure, Answers = to.Answers, Version = to.Payload.Version, Database = target }, async before =>
        {
            Mover.Move(used, to, target, used.ActivationEpoch);
            await RequireNoNewFaultAsync(to, before, cancellationToken);
            await FinishAsync(to, DatabaseOf(to), different.Count == 0 ? "installazione riparata" : $"modificato: {string.Join(", ", different)}", cancellationToken, needsDatabase: false);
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
        var database = DatabaseOf(used);
        var problems = new List<string>();
        var state = await ExamineAsync(database, used, problems, cancellationToken);
        if (state is { IsActive: true })
        {
            await database.EndMaintenanceAsync(cancellationToken);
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

        if (Planned([$"Attivazione di {Environment.MachineName}: {state!.Facts.ActiveHost} smette subito di scrivere e di inviare mail", .. PlanOf(state, onlySchema: true)]))
        {
            return SetupOutcome.Planned;
        }

        if (state.Pending.Count > 0)
        {
            await PrepareDatabaseAsync(database, used, state, _ => { }, cancellationToken);
        }

        log.WriteLine("[eseguo] Impostazioni di questo server");
        new DataFolderStep(used).Ensure(database.Target, state.Facts.Epoch + 1);
        ServerMover.Restart(used);
        await new Verification(used).WaitForSiteAsync(cancellationToken);
        log.WriteLine("[eseguo] Attivazione");
        if (!await database.ActivateAsync(used.InstallationId, state.Facts.Epoch, cancellationToken))
        {
            return Refuse(["nel frattempo è stato attivato un altro server, oppure il database è stato ritirato. Controlla e ripeti."]);
        }

        await database.SaveSettingsAsync(used.Answers, cancellationToken);
        await database.EndMaintenanceAsync(cancellationToken);
        Record(used, $"server attivato al posto di {state.Facts.ActiveHost}");
        log.WriteLine($"Ora punta il nome {used.Answers.SiteHost} su questo server nel DNS.");
        return SetupOutcome.Completed;
    }

    /// <summary>FR-073: copy, restore, comparison, and only then the switch. The old database stays, retired.</summary>
    public async Task<SetupOutcome> MoveDatabaseAsync(CancellationToken cancellationToken)
    {
        if (Unavailable() is { } reason)
        {
            return Refuse([reason]);
        }

        var used = InUse();
        var to = Same(used, requested.Answers, used.Payload);
        var source = DatabaseOf(used);
        var target = new InstallationDatabase(to.Answers.Sql, to.Answers.AllowUntrustedSqlCertificate);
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

        var state = problems.Count > 0 ? null : await ExamineAsync(source, used, problems, cancellationToken, needsSchema: false);
        if (state is { IsActive: false })
        {
            problems.Add("questo server non è quello attivo: lo spostamento si fa dal server attivo.");
        }

        var exists = problems.Count == 0 && await CheckTargetAsync(source, target, to, state!, problems, cancellationToken);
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
            await source.StartMaintenanceAsync(cancellationToken);
            Mover.Stage?.Invoke("maintenance");
            if (!exists)
            {
                log.WriteLine($"[eseguo] Copia di {Text(source)}");
                var file = await source.BackupAsync(Empty(to.Answers.BackupDirectory), cancellationToken);
                log.WriteLine($"[eseguo] Ripristino in {Text(target)}");
                await target.CreateFromAsync(file, cancellationToken);
                await target.RunAsync(AccountsScript(to), cancellationToken);
                log.WriteLine($"La copia resta in {file}: contiene tutti i dati, eliminala quando non serve più.");
            }

            log.WriteLine("[eseguo] Confronto dei dati e dei documenti");
            var fingerprints = await Task.WhenAll(source.FingerprintAsync(cancellationToken), target.FingerprintAsync(cancellationToken));
            if (fingerprints[0].Except(fingerprints[1]).Concat(fingerprints[1].Except(fingerprints[0])).ToList() is { Count: > 0 } wrong)
            {
                throw new InvalidOperationException($"i due database non sono uguali: {string.Join("; ", wrong)}. Resta in uso quello di prima; elimina la copia in {Text(target)} prima di riprovare.");
            }

            Mover.Stage?.Invoke("compared");
            await source.RetireAsync(true, cancellationToken);
            Mover.Stage?.Invoke("retired");
            Mover.Move(used, to, target.Target, used.ActivationEpoch);
            await RequireNoNewFaultAsync(to, before, cancellationToken);
            await FinishAsync(to, target, $"database spostato da {Text(source)} a {Text(target)}", cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Before a removal: an interrupted change may have left parts that the answers in use do not name.</summary>
    public SetupOutcome ForgetInterrupted()
    {
        if (journal.Change is { Kind: ChangeKind.MoveDatabase })
        {
            return Refuse(["lo spostamento del database si è interrotto: esegui prima rollback, altrimenti il database di prima può restare ritirato."]);
        }

        if (journal.Change is { } change)
        {
            ServerMover.Remove(TargetOf(change));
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
        _ => "uno spostamento del database",
    };

    /// <summary>What the context of another version or other answers has in common with the installation.</summary>
    private SetupContext Same(SetupContext used, SetupAnswers answers, Payload payload) => new(answers, payload)
    {
        InstallationId = used.InstallationId,
        ActivationEpoch = used.ActivationEpoch,
        SchemaScript = requested.SchemaScript,
    };

    private SetupContext InUse()
    {
        var host = requested.Files.ReadHost();
        var used = new SetupContext(journal.Recorded!, requested.Payload);
        return new SetupContext(journal.Recorded!, PayloadOf(used, journal.Version!))
        {
            InstallationId = host.InstallationId,
            ActivationEpoch = host.ActivationEpoch,
            SchemaScript = requested.SchemaScript,
        };
    }

    private Payload PayloadOf(SetupContext context, string version) =>
        version == requested.Payload.Version ? requested.Payload : Payload.FromInstalled(context.ReleaseDirectoryOf(version));

    /// <summary>What a change wanted to create. Only its names are needed, to remove it.</summary>
    private static SetupContext TargetOf(ServerChange change) => new(change.Answers, Payload.Named(change.Version));

    private static InstallationDatabase DatabaseOf(SetupContext context) =>
        new(context.Files.ReadConnection().Current, context.Files.ReadHost().TrustSqlCertificate);

    private IReadOnlyList<string> Different(params string[] except) => [.. requested.Answers.DifferencesFrom(journal.Recorded!).Except(except)];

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

    private static IEnumerable<string> PlanOf(DatabaseState state, bool onlySchema = false)
    {
        if (state.Pending.Count > 0)
        {
            yield return "Modifica dello schema del database";
            if (state.Pending.Any(InstallationScript.IsBreaking))
            {
                yield return "ATTENZIONE: dopo, la versione di prima non potrà più usare questo database. Per tornare indietro servirà la copia";
            }
        }

        if (state.IsActive || state.Pending.Count > 0)
        {
            yield return state.CanBackup ? "Manutenzione e copia del database" : "Manutenzione. La copia del database esiste già, come hai confermato";
        }
        else if (!onlySchema)
        {
            yield return "Questo server non è quello attivo: gli utenti non se ne accorgono";
        }
    }

    /// <summary>Reads the database and says everything that would prevent the change. Without rights it leaves a script for who has them.</summary>
    private async Task<DatabaseState?> ExamineAsync(
        InstallationDatabase database, SetupContext to, List<string> problems, CancellationToken cancellationToken, bool needsSchema = true)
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

        if (facts is null || facts.InstallationId != to.InstallationId)
        {
            problems.Add($"{Text(database)} non appartiene a questa installazione.");
            return null;
        }

        if (facts.RetiredAt is not null)
        {
            problems.Add($"{Text(database)} è stato ritirato: i dati sono stati spostati altrove.");
            return null;
        }

        var pending = needsSchema ? to.Payload.Migrations.Except(facts.Applied).ToList() : [];
        var state = new DatabaseState(facts, IsThisServer(facts.ActiveHost) && facts.Epoch == to.ActivationEpoch, pending, rights.Backup);
        if (pending.Count > 0 && !rights.Owner)
        {
            var file = Path.Combine(scriptDirectory, UpdateScript);
            await File.WriteAllTextAsync(file, DatabaseScripts.StartMaintenance(database.Target.Database) + SchemaScript(to, WindowsIdentity.GetCurrent().Name), cancellationToken);
            problems.Add($"il tuo utente non può modificare lo schema. Chiedi a chi gestisce SQL Server di fare una copia del database e poi di eseguire {file}: da quel momento gli utenti "
                + "vedono la manutenzione. Poi riavvia Setup con --backup-done.");
        }
        else if (!rights.Maintain)
        {
            problems.Add("il tuo utente non può mettere in manutenzione né attivare server. Chiedi a chi gestisce SQL Server di aggiungerlo al ruolo ti_setup del database.");
        }
        else if (needsSchema && (state.IsActive || pending.Count > 0) && !rights.Backup && !options.BackupDone)
        {
            problems.Add("il tuo utente non può creare la copia del database. Fatti confermare che ne esiste una di oggi, poi ripeti con --backup-done.");
        }

        return state;
    }

    /// <summary>True when the target already exists and is the copy prepared with the scripts.</summary>
    private async Task<bool> CheckTargetAsync(
        InstallationDatabase source, InstallationDatabase target, SetupContext to, DatabaseState state, List<string> problems, CancellationToken cancellationToken)
    {
        try
        {
            if (await target.ProductVersionAsync(cancellationToken) < await source.ProductVersionAsync(cancellationToken))
            {
                problems.Add("la destinazione è una versione di SQL Server più vecchia: non può aprire il database.");
                return false;
            }

            if (await target.ExistsAsync(cancellationToken))
            {
                var found = await target.ReadAsync(cancellationToken);
                if (found?.InstallationId != state.Facts.InstallationId || found.RetiredAt is not null || !found.MaintenanceOn || found.MaintenanceMessage != InstallationDatabase.MaintenanceMessage)
                {
                    problems.Add($"{Text(target)} esiste già e non è una copia preparata per lo spostamento. Scegli un altro nome: Setup non sostituisce mai un database.");
                }
                else if (!await target.KnowsAccountsAsync(to.WebLogin, to.JobsLogin, cancellationToken))
                {
                    problems.Add($"in {Text(target)} mancano gli accessi: esegui tutto lo script {MoveTargetScript}.");
                }

                return true;
            }

            var isSameInstance = string.Equals(source.Target.Server, target.Target.Server, StringComparison.OrdinalIgnoreCase);
            if (!isSameInstance && Empty(to.Answers.BackupDirectory) is null)
            {
                problems.Add("backupDirectory: indica una cartella che tutte e due le istanze possono usare, per esempio una condivisione di rete.");
            }
            else if (!state.CanBackup || !await target.CanCreateAsync(cancellationToken))
            {
                var file = $"{(Empty(to.Answers.BackupDirectory) ?? @"C:\DA-COMPLETARE").TrimEnd('\\')}\\{source.Target.Database}-spostamento.bak";
                await File.WriteAllTextAsync(Path.Combine(scriptDirectory, MoveSourceScript), DatabaseScripts.MoveSource(source.Target.Database, file), cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(scriptDirectory, MoveTargetScript), DatabaseScripts.MoveTarget(target.Target.Database, file, AccountsScript(to)), cancellationToken);
                problems.Add($"il tuo utente non ha i diritti per copiare o creare il database. Chiedi a chi gestisce SQL Server di eseguire {MoveSourceScript} e poi {MoveTargetScript}, "
                    + $"in {scriptDirectory}, poi riavvia Setup. Dal primo script gli utenti vedono la manutenzione.");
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

    /// <summary>Maintenance, copy and schema. Returns the file of the copy, which <paramref name="copied"/> records before the schema changes.</summary>
    private async Task<string?> PrepareDatabaseAsync(
        InstallationDatabase database, SetupContext to, DatabaseState state, Action<string> copied, CancellationToken cancellationToken)
    {
        log.WriteLine("[eseguo] Manutenzione");
        await database.StartMaintenanceAsync(cancellationToken);
        Mover.Stage?.Invoke("maintenance");
        string? file = null;
        if (state.CanBackup)
        {
            log.WriteLine($"[eseguo] Copia di {Text(database)}");
            file = await database.BackupAsync(Empty(requested.Answers.BackupDirectory), cancellationToken);
            copied(file);
            log.WriteLine($"Copia in {file}");
        }

        Mover.Stage?.Invoke("copied");
        if (state.Pending.Count > 0)
        {
            log.WriteLine("[eseguo] Schema del database");
            await database.RunAsync(SchemaScript(to, null), cancellationToken);
        }

        Mover.Stage?.Invoke("schema");
        return file;
    }

    private static string SchemaScript(SetupContext to, string? setupLogin)
    {
        var database = to.Files.ReadConnection().Current.Database;
        return InstallationScript.Build(new InstallationScriptOptions(
            database, to.WebLogin, to.JobsLogin, to.InstallationId, Environment.MachineName, to.Answers.TestEnvironment, setupLogin)) + to.SchemaScript;
    }

    private static string AccountsScript(SetupContext to) => InstallationScript.Build(new InstallationScriptOptions(
        to.Answers.Database, to.WebLogin, to.JobsLogin, to.InstallationId, Environment.MachineName, to.Answers.TestEnvironment, Existing: true));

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
                log.WriteLine("L'intervento era già concluso: resta da terminare la manutenzione, dal pannello o ripetendo il comando.");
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
            var database = new InstallationDatabase(change.Database ?? used.Files.ReadConnection().Current, used.Answers.AllowUntrustedSqlCertificate);
            if (change.Kind == ChangeKind.MoveDatabase)
            {
                await database.RetireAsync(false, cancellationToken);
            }
            else if (change.Kind == ChangeKind.Update)
            {
                await RestoreAsync(database, change, cancellationToken);
            }

            Mover.Move(TargetOf(change), used, database.Target, used.ActivationEpoch);
            if (change.Kind != ChangeKind.Configure)
            {
                await database.EndMaintenanceAsync(cancellationToken);
            }

            if (change.IsNewVersion)
            {
                Folder.Delete(used.ReleaseDirectoryOf(change.Version));
            }

            journal.Abandon();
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

    private async Task RestoreAsync(InstallationDatabase database, ServerChange change, CancellationToken cancellationToken)
    {
        var facts = await database.ReadAsync(cancellationToken) ?? throw new InvalidOperationException($"{Text(database)} non è leggibile.");
        if (!facts.Applied.Except(change.Schema).Any(InstallationScript.IsBreaking))
        {
            return; // Whatever has been added does not disturb the old version.
        }

        if (change.Backup is not { } file)
        {
            throw new InvalidOperationException("La versione di prima non può usare il nuovo schema: chi gestisce SQL Server deve ripristinare la copia fatta prima dell'aggiornamento. Poi esegui rollback.");
        }

        if (!facts.MaintenanceOn || facts.MaintenanceMessage != InstallationDatabase.MaintenanceMessage)
        {
            // Somebody has reopened the site: there may be new data, and the copy does not have it.
            throw new InvalidOperationException($"La manutenzione è stata terminata a mano: nel database ci possono essere dati nuovi, che la copia {file} non ha. Setup non la ripristina.");
        }

        log.WriteLine($"[annullo] Database dalla copia {file}");
        ServerMover.Stop(TargetOf(change));
        SqlConnection.ClearAllPools();
        await database.RestoreAsync(file, cancellationToken);
    }

    /// <summary>The change has succeeded: it is recorded, the versions too old go away and the users can work again.</summary>
    private async Task FinishAsync(SetupContext to, InstallationDatabase database, string what, CancellationToken cancellationToken, bool needsDatabase = true)
    {
        try
        {
            await database.SaveSettingsAsync(to.Answers, cancellationToken);
        }
        catch (SqlException error) when (!needsDatabase)
        {
            log.WriteLine($"[attenzione] La copia delle impostazioni nel database non è aggiornata: {error.Message}");
        }

        foreach (var version in journal.Finish())
        {
            Folder.Delete(to.ReleaseDirectoryOf(version));
        }

        Mover.Stage?.Invoke("finished");
        if (needsDatabase)
        {
            await database.EndMaintenanceAsync(cancellationToken);
        }

        Record(to, what);
    }

    /// <summary>Setup stopped after the end of a change and before reopening the site.</summary>
    private static async Task EndForgottenMaintenanceAsync(SetupContext used, CancellationToken cancellationToken)
    {
        try
        {
            await DatabaseOf(used).EndMaintenanceAsync(cancellationToken);
        }
        catch (SqlException)
        {
            // The verification that follows says what is wrong with the database.
        }
    }

    private static async Task<IReadOnlyList<string>> FaultsAsync(SetupContext context, CancellationToken cancellationToken) =>
        [.. (await new Verification(context).RunAsync(cancellationToken, NotDuringChange)).Where(r => r.Status == CheckStatus.Failed).Select(r => r.Id)];

    /// <summary>A fault that was there before does not prevent a change, which may be made to repair it.</summary>
    private static async Task RequireNoNewFaultAsync(SetupContext to, IReadOnlyList<string> before, CancellationToken cancellationToken)
    {
        var failed = (await new Verification(to).RunAsync(cancellationToken, NotDuringChange)).Where(r => r.Status == CheckStatus.Failed && !before.Contains(r.Id)).ToList();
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

    private sealed record DatabaseState(InstallationFacts Facts, bool IsActive, IReadOnlyList<string> Pending, bool CanBackup);
}
