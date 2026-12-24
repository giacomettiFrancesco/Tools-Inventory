using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

/// <param name="Version">Version of the program.</param>
/// <param name="ConnectionString">Database in use, or null.</param>
/// <param name="Host">Settings written by Setup, or null in development.</param>
public sealed record OverviewOptions(string Version, string? ConnectionString, HostSettings? Host);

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

    /// <summary>A message that has been waiting for so long is stuck.</summary>
    public static readonly TimeSpan MailError = TimeSpan.FromHours(2);

    public async Task<IReadOnlyList<ComponentHealth>> ExamineAsync(CancellationToken cancellationToken)
    {
        // What to do is written for whoever opens this page once a month. A check that knows better says it itself.
        (string Name, string? Page, string? Advice, Func<CancellationToken, Task<Finding>> Check)[] checks =
        [
            ("Versione", null, null, _ => Task.FromResult(new Finding(HealthLevel.Good, options.Version))),
            ("Database", "/admin/connessione", "Avvisa chi gestisce SQL Server. Se il database è stato spostato su un altro server, indicalo nella pagina Database.", DatabaseAsync),
            ("Server attivo", null, "Controlla prima il database. Se risponde, fai usare l'altro server, oppure attiva questo con Setup.", ActiveServerAsync),
            ("Processi pianificati", null, "Senza, non partono le mail e non si aggiornano i nomi delle persone. Sul server controlla che l'attività pianificata sia abilitata: manuale operativo, §8.", JobsAsync),
            ("Active Directory", null, "Avvisa chi gestisce il dominio. Intanto non si cercano persone e gruppi: il resto funziona.", DirectoryAsync),
            ("Server di posta", "/admin/posta", "Controlla i dati del server e invia una mail di prova.", MailServerAsync),
            ("Coda delle mail", "/admin/invii", "Guarda il motivo accanto a ogni mail, poi rimettila in coda.", MailQueueAsync),
            ("Certificato del sito", null, "Fallo rinnovare: scaduto, il browser blocca il sito a tutti. Manuale operativo, §10.", _ => Task.FromResult(Certificate())),
            ("Eccezioni di sicurezza", null, "Vanno bene in prova. In produzione si tolgono con Setup.", _ => Task.FromResult(Exceptions())),
        ];
        return await Task.WhenAll(checks.Select(c => ExamineAsync(c.Name, c.Page, c.Advice, c.Check, cancellationToken)));
    }

    public async Task<IReadOnlyList<MissingSetting>> ListMissingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var db = Open();
            var roles = await db.RoleMappings.Select(m => m.Role).ToListAsync(cancellationToken);
            var rules = await PanelSettingsStore.RulesAsync(db, cancellationToken);
            var hasMail = await db.Settings.AnyAsync(s => s.Section == PanelSettingsStore.MailServerSection, cancellationToken);
            var hasLook = await db.Appearances.AnyAsync(a => a.PublishedAt != null, cancellationToken);
            (bool IsMissing, string Text, string Page)[] all =
            [
                (!roles.Contains(AppRole.Manager), "Gruppo dei Gestori: senza, nessuno può creare strumenti", "/admin/ruoli"),
                (!roles.Contains(AppRole.Operator), "Gruppo degli Operatori: senza, solo i Gestori registrano tarature", "/admin/ruoli"),
                (!roles.Contains(AppRole.Reader), "Gruppo dei Lettori: senza, chi deve solo consultare non entra", "/admin/ruoli"),
                (!hasLook, "Nome, logo e colori: finché mancano restano quelli iniziali, anche nei documenti", "/admin/aspetto"),
                (!hasMail, "Server di posta", "/admin/posta"),
                (rules.ManagerAddresses.Count == 0, "Indirizzi dei gestori: ricevono il riepilogo e gli avvisi che non hanno altri destinatari", "/admin/regole"),
                (!rules.MailOn, "Invio delle mail: accendilo per ultimo, dopo l'import dello storico", "/admin/regole"),
            ];
            return [.. all.Where(s => s.IsMissing).Select(s => new MissingSetting(s.Text, s.Page))];
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
        {
            return []; // The table above already says that the database does not answer.
        }
    }

    private static async Task<ComponentHealth> ExamineAsync(
        string name, string? page, string? advice, Func<CancellationToken, Task<Finding>> check, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckTimeout);
        try
        {
            var found = await check(limit.Token).WaitAsync(CheckTimeout, cancellationToken);
            return found.Level == HealthLevel.Good
                ? new ComponentHealth(name, found.Level, found.Detail)
                : new ComponentHealth(name, found.Level, found.Detail, found.Advice ?? advice, found.Page ?? page);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is SqlException or InvalidOperationException or TimeoutException or OperationCanceledException or DirectoryUnavailableException)
        {
            return new ComponentHealth(name, HealthLevel.Error, "Non risponde.", advice, page);
        }
    }

    private async Task<Finding> DatabaseAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        DatabaseSpace space;
        string? excess = null;
        try
        {
            space = await DatabaseSpace.ReadAsync(db, cancellationToken);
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
        if (excess is not null)
        {
            return (HealthLevel.Error, $"{text} L'utente ha troppi diritti, e potrebbe cambiare tarature e registro delle modifiche: {excess}. Li toglie chi gestisce SQL Server.");
        }
        return space.IsRunningOut
            ? new Finding(HealthLevel.Warning, text + $" L'edizione Express si ferma a {space.LimitMb / 1024} GB.") { Advice = "Prepara lo spostamento su un'altra edizione di SQL Server: manuale operativo, §11." }
            : (HealthLevel.Good, text);
    }

    private async Task<Finding> ActiveServerAsync(CancellationToken cancellationToken)
    {
        monitor.Invalidate();
        var status = await monitor.GetAsync(cancellationToken);
        return !status.DatabaseAvailable ? (HealthLevel.Error, "Non verificabile senza database.")
            : !status.IsActiveServer ? (HealthLevel.Error, "Questo server non è quello attivo: non può scrivere.")
            : status.MaintenanceOn ? new Finding(HealthLevel.Warning, $"{Environment.MachineName}, in manutenzione.") { Advice = "Gli utenti non possono entrare. Quando hai finito, terminala.", Page = "/admin/manutenzione" }
            : (HealthLevel.Good, Environment.MachineName);
    }

    private async Task<Finding> JobsAsync(CancellationToken cancellationToken)
    {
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
            return new Finding(HealthLevel.Warning, "Non configurato.") { Advice = "Serve per promemoria e avvisi. Chiedi a chi gestisce la posta nome e porta del server." };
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

    private async Task<Finding> MailQueueAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        var queue = await Outbox.SummariseAsync(db, cancellationToken);
        int waiting = queue.ByState.GetValueOrDefault(MailState.Pending), failed = queue.ByState.GetValueOrDefault(MailState.Failed);
        var text = $"In attesa: {waiting}. Non inviate: {failed}.";
        return queue.OldestPending < time.GetUtcNow().UtcDateTime - MailError ? new Finding(HealthLevel.Error, text + " Alcune aspettano da più di due ore.") { Advice = "Di solito sono fermi i processi pianificati o il server di posta: guarda le loro righe qui sopra." }
            : failed > 0 ? (HealthLevel.Warning, text)
            : (await PanelSettingsStore.RulesAsync(db, cancellationToken)).MailOn ? (HealthLevel.Good, text)
            : new Finding(HealthLevel.Warning, "Le mail sono spente.") { Advice = "Si accendono dalla pagina Regole, per ultime: dopo il server di posta e l'import dello storico.", Page = "/admin/regole" };
    }

    private Finding Certificate()
    {
        if (options.Host is not { } host)
        {
            return (HealthLevel.Warning, "Nessun certificato in sviluppo.");
        }

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        using var certificate = store.Certificates.Find(X509FindType.FindByThumbprint, host.CertificateThumbprint, validOnly: false).FirstOrDefault();
        if (certificate is null)
        {
            return (HealthLevel.Error, "Non è più nell'archivio del computer.");
        }

        var left = certificate.NotAfter - time.GetLocalNow().DateTime;
        var text = string.Create(CultureInfo.InvariantCulture, $"Scade il {certificate.NotAfter:dd/MM/yyyy}.");
        return left <= TimeSpan.Zero ? (HealthLevel.Error, text) : left < TimeSpan.FromDays(CertificateWarningDays) ? (HealthLevel.Warning, text) : (HealthLevel.Good, text);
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

        return found.Count == 0 ? (HealthLevel.Good, "Nessuna.") : (HealthLevel.Warning, "Attive: " + string.Join("; ", found) + ".");
    }

    /// <summary>What a check says. Without an advice or a page of its own, those of the component are shown.</summary>
    private sealed record Finding(HealthLevel Level, string Detail)
    {
        public string? Advice { get; init; }

        public string? Page { get; init; }

        public static implicit operator Finding((HealthLevel Level, string Detail) found) => new(found.Level, found.Detail);
    }

    private InventoryDbContext Open()
    {
        var connection = options.ConnectionString ?? throw new InvalidOperationException("The database is not configured.");
        return new InventoryDbContext(InventoryDbContext.OptionsFor(
            new SqlConnectionStringBuilder(connection) { ConnectTimeout = 3 }.ConnectionString));
    }
}
