using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Appearance;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

/// <param name="Version">Version of the program.</param>
/// <param name="ConnectionString">Database in use, or null.</param>
/// <param name="Host">Settings written by Setup, or null in development.</param>
/// <param name="LogsDirectory">Where the site writes its log files, or null in development.</param>
public sealed record OverviewOptions(string Version, string? ConnectionString, HostSettings? Host, string? LogsDirectory = null);

/// <summary>
/// Looks at every component when the page is opened, so a fault shows at once (FR-063). Each check has its own time
/// limit: a component that hangs is a component that does not work.
/// </summary>
public sealed class Overview(
    OverviewOptions options, IGroupDirectory directory, IInstallationMonitor monitor, IPanelSettings settings, IMailTransport transport, TimeProvider time) : IOverview
{
    private const int CertificateWarningDays = 30;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(6);

    // Jobs run every 15 minutes (DEC-009).
    private static readonly TimeSpan JobsWarning = TimeSpan.FromMinutes(35);
    public static readonly TimeSpan JobsError = TimeSpan.FromHours(2);

    /// <summary>A run that ends later than now was recorded with a wrong clock: counted, it would hide for years that the jobs have stopped.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(10);

    private const string MailServerName = "Server di posta";
    private const string MailQueueName = "Coda delle mail";
    private const string NoMailServer = "Non configurato.";
    private const string MailIsOff = "Le mail sono spente.";

    /// <summary>A message that has been waiting for so long is stuck.</summary>
    public static readonly TimeSpan MailError = TimeSpan.FromHours(2);

    public async Task<IReadOnlyList<ComponentHealth>> ExamineAsync(CancellationToken cancellationToken)
    {
        // Read once, now, for every check. A reading that has failed is only seconds old, and trying again would make everybody wait for the
        // same time-out: the row of the database says by itself whether it is back.
        if ((await monitor.GetAsync(cancellationToken)).DatabaseAvailable)
        {
            monitor.Invalidate();
        }

        var installation = monitor.GetAsync(cancellationToken);
        // What to do is written for whoever opens this page once a month. A check that knows better says it itself.
        // Those that read the database depend on it: without it, their own advice would send people to pages that do not open.
        (string Name, string? Page, string? Advice, bool NeedsDatabase, Func<CancellationToken, Task<Finding>> Check)[] checks =
        [
            ("Versione", null, null, false, _ => Task.FromResult(new Finding(HealthLevel.Good, options.Version))),
            ("Database", "/admin/connessione", "Avvisa chi gestisce SQL Server. Se il database è stato spostato su un altro server, indicalo nella pagina Database.", false, DatabaseAsync),
            ("Server attivo", null, "Fai usare l'altro server, oppure attiva questo con Setup.", true, _ => ActiveServerAsync(installation)),
            ("Processi pianificati", null, "Senza, non partono le mail e non si aggiornano i nomi delle persone. Sul server controlla che l'attività pianificata sia abilitata: manuale operativo, §8.", true, token => JobsAsync(installation, token)),
            ("Active Directory", null, "Avvisa chi gestisce il dominio. Intanto non si cercano persone e gruppi: il resto funziona.", false, DirectoryAsync),
            (MailServerName, "/admin/posta", "Controlla i dati del server e invia una mail di prova.", true, MailServerAsync),
            (MailQueueName, "/admin/invii", "Guarda il motivo accanto a ogni mail, poi rimettila in coda.", true, token => MailQueueAsync(installation, token)),
            ("Certificato del sito", null, "Fallo rinnovare: dopo la scadenza il browser blocca il sito a tutti. Manuale operativo, §10.", false, _ => Task.FromResult(Certificate())),
            ("File di log", null, "Il resto funziona, ma di un errore non resterebbe traccia. Sul server controlla lo spazio su disco e i permessi della cartella logs: manuale operativo, §8.", false, _ => Task.FromResult(Logs())),
            ("Eccezioni di sicurezza", null, null, false, _ => Task.FromResult(Exceptions())),
        ];
        var accepted = AcceptedAsync(installation, cancellationToken);
        var found = await Task.WhenAll(checks.Select(c => ExamineAsync(c.Name, c.Page, c.Advice, c.NeedsDatabase ? installation : null, c.Check, cancellationToken)));
        return [.. found.Zip(Enumerable.Repeat(await accepted, found.Length), WithAcceptance)];
    }

    /// <summary>Only the very warning that somebody has read and accepted: another exception, for example, has not been accepted by anybody.</summary>
    private static ComponentHealth WithAcceptance(ComponentHealth row, IReadOnlyList<AcceptedWarning> accepted) =>
        row.CanBeAccepted && accepted.FirstOrDefault(a => a.Component == row.Name && a.Detail == row.Detail) is { } acceptance
            ? new ComponentHealth(row.Name, HealthLevel.Good, row.Detail, Accepted: acceptance)
            : row;

    /// <summary>None when they cannot be read: the warnings are then all there.</summary>
    private async Task<IReadOnlyList<AcceptedWarning>> AcceptedAsync(Task<InstallationStatus> installation, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckTimeout);
        try
        {
            if (!(await installation).DatabaseAvailable)
            {
                return [];
            }

            await using var db = Open();
            return await PanelSettingsStore.AcceptedWarningsAsync(db, limit.Token).WaitAsync(CheckTimeout, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is SqlException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<MissingSetting>> ListMissingAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckTimeout);
        try
        {
            return !(await monitor.GetAsync(cancellationToken)).DatabaseAvailable ? [] : await ReadMissingAsync(limit.Token).WaitAsync(CheckTimeout, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is SqlException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            return []; // The table already says that the database does not answer.
        }
    }

    private async Task<IReadOnlyList<MissingSetting>> ReadMissingAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        var roles = await db.RoleMappings.Select(m => m.Role).ToListAsync(cancellationToken);
        var rules = await PanelSettingsStore.RulesAsync(db, cancellationToken);
        var hasMail = await db.Settings.AnyAsync(s => s.Section == PanelSettingsStore.MailServerSection, cancellationToken);
        // Who has decided to do without the mail is not asked for it every day.
        var accepted = await PanelSettingsStore.AcceptedWarningsAsync(db, cancellationToken);
        var (withoutServer, withoutMail) = (accepted.Any(a => (a.Component, a.Detail) == (MailServerName, NoMailServer)), accepted.Any(a => (a.Component, a.Detail) == (MailQueueName, MailIsOff)));
        var look = await new AppearanceStore(db, time).ReadPublishedAsync(cancellationToken);
        var original = AppearanceSnapshot.Original.Values;
        // Going back to the original appearance also publishes something, which sets nothing.
        var hasLook = look.Images.Count > 0
            || (look.Values.AppName, look.Values.PrimaryColor, look.Values.AccentColor, look.Values.HeaderColor) != (original.AppName, original.PrimaryColor, original.AccentColor, original.HeaderColor);
        (bool IsMissing, string Name, string Reason, string Page)[] all =
        [
            (!roles.Contains(AppRole.Manager), "Gruppo dei Gestori", "senza, nessuno può creare strumenti", "/admin/ruoli"),
            (!roles.Contains(AppRole.Operator), "Gruppo degli Operatori", "senza, solo i Gestori registrano tarature", "/admin/ruoli"),
            (!roles.Contains(AppRole.Reader), "Gruppo dei Lettori", "senza, chi deve solo consultare non entra", "/admin/ruoli"),
            (!hasLook, "Nome, logo e colori", "finché mancano restano quelli iniziali, anche nei documenti", "/admin/aspetto"),
            (!hasMail && !withoutServer, "Server di posta", "serve per promemoria e avvisi. Chiedi a chi gestisce la posta nome e porta del server", "/admin/posta"),
            (rules.ManagerAddresses.Count == 0 && !withoutMail, "Indirizzi dei gestori", "ricevono il riepilogo e gli avvisi che non hanno altri destinatari", "/admin/regole"),
            (!rules.MailOn && !withoutMail, "Invio delle mail", "accendilo per ultimo, dopo il server di posta e l'import dello storico", "/admin/regole"),
        ];
        return [.. all.Where(s => s.IsMissing).Select(s => new MissingSetting(s.Name, s.Reason, s.Page))];
    }

    /// <param name="name">Component.</param>
    /// <param name="page">Where it is put right.</param>
    /// <param name="advice">What to do.</param>
    /// <param name="installation">Only for a check that reads the database: says whether it answers.</param>
    /// <param name="check">The check.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private static async Task<ComponentHealth> ExamineAsync(
        string name, string? page, string? advice, Task<InstallationStatus>? installation, Func<CancellationToken, Task<Finding>> check, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckTimeout);
        try
        {
            if (installation is not null && !(await installation).DatabaseAvailable)
            {
                return Row(name, WithoutDatabase);
            }

            var found = await check(limit.Token).WaitAsync(CheckTimeout, cancellationToken);
            return found.Level == HealthLevel.Good
                ? new ComponentHealth(name, found.Level, found.Detail)
                : new ComponentHealth(name, found.Level, found.Detail, found.Advice ?? advice, found.Page ?? page, found.IsChoice);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is SqlException or InvalidOperationException or TimeoutException or OperationCanceledException or DirectoryUnavailableException)
        {
            // It may have stopped answering only now.
            return installation is not null && error is SqlException ? Row(name, WithoutDatabase) : new ComponentHealth(name, HealthLevel.Error, "Non risponde.", advice, page);
        }

        static ComponentHealth Row(string name, Finding found) => new(name, found.Level, found.Detail, found.Advice, found.Page);
    }

    private static readonly Finding WithoutDatabase = new(HealthLevel.Error, "Non verificabile senza database.") { Advice = "Risolvi prima la riga Database." };

    /// <summary>The scheduled work and the mail stop during maintenance, and start again by themselves: it is not a fault.</summary>
    private static Finding Stopped(string detail) => new(HealthLevel.Warning, detail) { Advice = "Quando finisce, tutto riparte da solo.", Page = "/admin/manutenzione" };

    private async Task<Finding> DatabaseAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        DatabaseSpace space;
        SchemaFit schema;
        string? excess = null;
        try
        {
            space = await DatabaseSpace.ReadAsync(db, cancellationToken);
            schema = InstallationScript.Fit([.. await db.Database.GetAppliedMigrationsAsync(cancellationToken)]);
            if (options.Host?.SqlLogins is not null)
            {
                // Rights can also be given after the installation, when nobody runs its checks any more.
                await db.Database.OpenConnectionAsync(cancellationToken);
                excess = await SqlSignIn.ExcessOfAsync((SqlConnection)db.Database.GetDbConnection(), SqlAccount.Web, (int)CheckTimeout.TotalSeconds, cancellationToken);
            }
        }
        catch (SqlException error) when (options.Host?.SqlLogins is not null && SqlSignIn.Explain(error.Number) is not null)
        {
            // Also after a copy of the files to another computer, where the password cannot be read.
            return (HealthLevel.Error, $"Il sito non entra: {SqlSignIn.Explain(error.Number)} Sul server: Setup, comando sql-passwords.");
        }

        var text = string.Create(CultureInfo.GetCultureInfo("it-IT"), $"Risponde, {space.UsedMb:N0} MB.{(options.Host?.SqlLogins is null ? "" : " Accesso con utente e password di SQL Server.")}");
        if (schema != SchemaFit.Good)
        {
            return schema == SchemaFit.Older
                ? new Finding(HealthLevel.Error, "Lo schema è più vecchio del programma: succede quando si ripristina una copia fatta prima di un aggiornamento.") { Advice = "Sul server esegui Setup, comando update." }
                : new Finding(HealthLevel.Error, "Una versione più recente del programma ha cambiato lo schema, e questa non può usarlo.") { Advice = "Installa quella versione anche su questo server, con Setup." };
        }

        if (excess is not null)
        {
            return (HealthLevel.Error, $"{text} L'utente ha troppi diritti, e potrebbe cambiare tarature e registro delle modifiche: {excess}. Li toglie chi gestisce SQL Server.");
        }
        return space.IsRunningOut
            ? new Finding(HealthLevel.Warning, text + $" L'edizione Express si ferma a {space.LimitMb / 1024} GB.") { Advice = "Prepara lo spostamento su un'altra edizione di SQL Server: manuale operativo, §11." }
            : (HealthLevel.Good, text);
    }

    private static async Task<Finding> ActiveServerAsync(Task<InstallationStatus> installation)
    {
        var status = await installation;
        return !status.IsActiveServer ? (HealthLevel.Error, "Questo server non è quello attivo: non può scrivere.")
            : status.MaintenanceOn ? new Finding(HealthLevel.Warning, $"{Environment.MachineName}, in manutenzione.")
            {
                Advice = SetMaintenance.AutomaticStart(status.MaintenanceMessage) is { } program ? $"L'ha avviata {program} e finisce da sola: aspetta." : "Gli utenti non possono entrare. Quando hai finito, terminala.",
                Page = "/admin/manutenzione",
            }
            : (HealthLevel.Good, Environment.MachineName);
    }

    private async Task<Finding> JobsAsync(Task<InstallationStatus> installation, CancellationToken cancellationToken)
    {
        if ((await installation).MaintenanceOn)
        {
            return Stopped("Fermi per la manutenzione.");
        }

        await using var db = Open();
        // The parts of a run have rows of their own: they say nothing about the run. Nor does one of the future.
        var future = time.GetUtcNow().UtcDateTime + ClockTolerance;
        var last = await db.JobRuns.Where(r => r.Command == "run" && r.Succeeded == true && r.EndedAt < future).MaxAsync(r => r.EndedAt, cancellationToken);
        if (last is null)
        {
            return (HealthLevel.Error, "Nessuna esecuzione completata.");
        }

        var age = time.GetUtcNow().UtcDateTime - last.Value;
        var text = $"Ultima esecuzione {Math.Max(0, (int)age.TotalMinutes)} minuti fa.";
        return age > JobsError ? (HealthLevel.Error, text) : age > JobsWarning ? (HealthLevel.Warning, text) : (HealthLevel.Good, text);
    }

    private async Task<Finding> DirectoryAsync(CancellationToken cancellationToken)
    {
        await directory.PingAsync(cancellationToken);
        return (HealthLevel.Good, "Risponde.");
    }

    private async Task<Finding> MailServerAsync(CancellationToken cancellationToken)
    {
        // Without the database the settings cannot be read, and the check fails. No other check may use these two services:
        // they share a database context, and the checks run together.
        if (!(await settings.ReadMailServerAsync(cancellationToken)).Value.IsConfigured())
        {
            return new Finding(HealthLevel.Warning, NoMailServer) { IsChoice = true, Advice = "Serve per promemoria e avvisi. Chiedi a chi gestisce la posta nome e porta del server." };
        }

        try
        {
            await using var session = await transport.OpenAsync(cancellationToken);
            return (HealthLevel.Good, "Risponde.");
        }
        catch (MailFailureException error)
        {
            return (HealthLevel.Error, error.Message);
        }
    }

    private async Task<Finding> MailQueueAsync(Task<InstallationStatus> installation, CancellationToken cancellationToken)
    {
        await using var db = Open();
        var queue = await Outbox.SummariseAsync(db, cancellationToken);
        int waiting = queue.ByState.GetValueOrDefault(MailState.Pending), failed = queue.ByState.GetValueOrDefault(MailState.Failed);
        var text = $"In attesa: {waiting}. Non inviate: {failed}.";
        return (await installation).MaintenanceOn ? Stopped($"Ferma per la manutenzione. {text}")
            : queue.OldestPending < time.GetUtcNow().UtcDateTime - MailError ? new Finding(HealthLevel.Error, text + " Alcune aspettano da più di due ore.") { Advice = "Di solito sono fermi i processi pianificati o il server di posta: guarda le loro righe qui sopra." }
            : failed > 0 ? (HealthLevel.Warning, text)
            : (await PanelSettingsStore.RulesAsync(db, cancellationToken)).MailOn ? (HealthLevel.Good, text)
            : new Finding(HealthLevel.Warning, MailIsOff) { IsChoice = true, Advice = "Si accendono dalla pagina Regole, per ultime: dopo il server di posta e l'import dello storico.", Page = "/admin/regole" };
    }

    private Finding Certificate()
    {
        if (options.Host is not { } host)
        {
            return (HealthLevel.Good, "In sviluppo non serve.");
        }

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        using var certificate = store.Certificates.Find(X509FindType.FindByThumbprint, host.CertificateThumbprint, validOnly: false).FirstOrDefault();
        if (certificate is null)
        {
            return new Finding(HealthLevel.Error, "Non è più nell'archivio del computer.") { Advice = "Senza, il sito non si apre: importalo di nuovo, con la chiave privata, nell'archivio Personale del computer." };
        }

        var left = certificate.NotAfter - time.GetLocalNow().DateTime;
        var text = string.Create(CultureInfo.InvariantCulture, $"{(left <= TimeSpan.Zero ? "Scaduto" : "Scade")} il {certificate.NotAfter:dd/MM/yyyy}.");
        return left <= TimeSpan.Zero ? new Finding(HealthLevel.Error, text) { Advice = "Il browser blocca il sito a tutti: fallo rinnovare subito. Manuale operativo, §10." } : left < TimeSpan.FromDays(CertificateWarningDays) ? (HealthLevel.Warning, text) : (HealthLevel.Good, text);
    }

    /// <summary>Tried for real: the program that writes them goes on in silence when it cannot, so that the site stays open.</summary>
    private Finding Logs()
    {
        if (options.LogsDirectory is not { } folder)
        {
            return (HealthLevel.Good, "In sviluppo non serve.");
        }

        try
        {
            using var file = new FileStream(Path.Combine(folder, $"{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            file.WriteByte(0);
            file.Flush();
            return (HealthLevel.Good, "Si scrivono.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (HealthLevel.Error, "Il sito non riesce a scriverli.");
        }
    }

    private Finding Exceptions()
    {
        var found = new List<string>();
        if (options.Host is null || options.Host.TestEnvironment)
        {
            found.Add("ambiente di prova, con account locali o simulati");
        }

        if (options.Host?.TrustSqlCertificate == true)
        {
            found.Add("certificato di SQL Server non verificato");
        }

        if (options.Host?.AllowUnencryptedMail == true)
        {
            found.Add("server di posta ammesso senza cifratura");
        }

        if (found.Count == 0)
        {
            return (HealthLevel.Good, "Nessuna.");
        }

        // Setup changes the last two in place. The first is decided once and for all when the application is installed.
        var advice = "Vanno bene in prova, non in produzione."
            + (options.Host?.TestEnvironment == true ? " Per uscire dall'ambiente di prova rimuovi l'installazione e ricollegala: manuale operativo, §13 e §16." : "")
            + (options.Host is { TrustSqlCertificate: true } or { AllowUnencryptedMail: true } ? " I certificati e la cifratura si cambiano con Setup, comando configure: manuale operativo, §10." : "");
        return new Finding(HealthLevel.Warning, "Attive: " + string.Join("; ", found) + ".") { IsChoice = true, Advice = advice };
    }

    /// <summary>What a check says. Without an advice or a page of its own, those of the component are shown.</summary>
    private sealed record Finding(HealthLevel Level, string Detail)
    {
        public string? Advice { get; init; }

        public string? Page { get; init; }

        /// <summary>
        /// The company may want it so, for good. Never what gets worse by waiting (certificate, space, messages not sent) nor what ends
        /// by itself (maintenance): accepted, it would be noticed too late.
        /// </summary>
        public bool IsChoice { get; init; }

        public static implicit operator Finding((HealthLevel Level, string Detail) found) => new(found.Level, found.Detail);
    }

    private InventoryDbContext Open()
    {
        var connection = options.ConnectionString ?? throw new InvalidOperationException("The database is not configured.");
        return new InventoryDbContext(InventoryDbContext.OptionsFor(
            new SqlConnectionStringBuilder(connection) { ConnectTimeout = 3 }.ConnectionString));
    }
}
