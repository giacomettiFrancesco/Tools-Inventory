using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup;

public enum CheckStatus
{
    Passed = 1,
    Warning,
    Failed,
}

/// <param name="Id">Stable identifier.</param>
/// <param name="Name">What has been checked.</param>
/// <param name="Status">Result.</param>
/// <param name="Detail">What was found and, if something is wrong, how to fix it.</param>
public sealed record CheckResult(string Id, string Name, CheckStatus Status, string Detail);

/// <summary>
/// The final verification (FR-075). It looks at the server as it is now, not at what Setup believes it has done.
/// </summary>
public sealed class Verification(SetupContext context)
{
    private const int CertificateWarningDays = 30;
    private static readonly TimeSpan SiteTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan JobTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan JobPatience = TimeSpan.FromSeconds(5);
    private readonly SetupAnswers _answers = context.Answers;

    /// <summary>How long a site may take to start.</summary>
    public TimeSpan StartTimeout { get; init; } = DefaultStartTimeout;

    public static TimeSpan DefaultStartTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="except">Checks left out. For the tests: a run of the jobs takes seconds and most faults have nothing to do with it.</param>
    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken, params string[] except)
    {
        // Two checks need a run of the jobs: one is enough for both.
        var jobs = new Lazy<Task<(CheckStatus, string)>>(() => JobsAsync(cancellationToken));
        (string Id, string Name, Func<CancellationToken, Task<(CheckStatus, string)>> Check)[] checks =
        [
            ("files", "File del programma integri", _ => Task.FromResult(Files())),
            ("permissions", "Programma e impostazioni non modificabili dagli account di servizio", _ => Task.FromResult(WritePermissions())),
            ("certificate", "Certificato del sito", _ => Task.FromResult(Certificate())),
            ("site", "Sito in HTTPS, accesso anonimo rifiutato", SiteAsync),
            ("redirect", "HTTP reindirizzato a HTTPS", RedirectAsync),
            ("signin", "Accesso Windows solo con Kerberos", _ => Task.FromResult(SignIn())),
            ("group", "Gruppo degli amministratori", GroupAsync),
            ("database", "Il sito raggiunge il database", DatabaseFromSiteAsync),
            ("schema", "Database, schema e ruoli degli account", SchemaAsync),
            ("sqltls", "Connessione cifrata a SQL Server", SqlEncryptionAsync),
            ("sqlsignin", _answers.UseSqlLogins ? "Accesso a SQL Server con utente e password" : "Accesso a SQL Server con Kerberos", token => SqlSignInAsync(jobs.Value, token)),
            ("jobs", "L'attività pianificata lavora sul database", _ => jobs.Value),
            ("events", "Eventi di sicurezza nel Registro eventi", _ => Task.FromResult(Events())),
            ("mail", "Il sito raggiunge il server di posta", MailAsync),
            ("restart", "Il sito riparte da solo", _ => Task.FromResult(Restart())),
        ];

        await WaitForSiteAsync(cancellationToken);
        // They only look, and do not depend on each other.
        return await Task.WhenAll(checks.Where(c => !except.Contains(c.Id)).Select(c => Task.Run(() => RunAsync(c.Id, c.Name, c.Check, cancellationToken), cancellationToken)));
    }

    private static async Task<CheckResult> RunAsync(
        string id, string name, Func<CancellationToken, Task<(CheckStatus, string)>> check, CancellationToken cancellationToken)
    {
        try
        {
            var (status, detail) = await check(cancellationToken);
            return new CheckResult(id, name, status, detail);
        }
#pragma warning disable CA1031 // A check that breaks is a failed check: the others must still run.
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return new CheckResult(id, name, CheckStatus.Failed, error.Message);
        }
    }

    /// <summary>
    /// IIS needs a moment to bring a new site on line, and the application one to start. If it never does, the checks
    /// that follow say why.
    /// </summary>
    public async Task WaitForSiteAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpsPort);
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < StartTimeout)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(AnswerTimeout);
            try
            {
                using var response = await client.GetAsync(new Uri(context.SiteUrl + "/health/live"), patience.Token);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError)
            {
                return; // It answers, with the wrong certificate: waiting changes nothing and its check will say so.
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // It accepts and does not answer: a frozen site must not stop Setup, which is there to repair it.
            }

            await Task.Delay(250, cancellationToken);
        }
    }

    public static string Report(IReadOnlyList<CheckResult> results, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(results);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Tools Inventory, verifica del {now:dd/MM/yyyy HH:mm:ss zzz}");
        foreach (var result in results)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"[{Label(result.Status),-10}] {result.Name}: {result.Detail}");
        }

        return text.ToString();
    }

    public static string Label(CheckStatus status) => status switch
    {
        CheckStatus.Passed => "OK",
        CheckStatus.Warning => "ATTENZIONE",
        _ => "ERRORE",
    };

    private (CheckStatus, string) Files()
    {
        if (!Directory.Exists(context.ReleaseDirectory))
        {
            return (CheckStatus.Failed, $"{context.ReleaseDirectory} non esiste. Esegui di nuovo Setup.");
        }

        var differences = context.Payload.Differences(context.ReleaseDirectory);
        return differences.Count == 0
            ? (CheckStatus.Passed, $"versione {context.Payload.Version}.")
            : (CheckStatus.Failed, $"{differences.Count} differenze, per esempio {differences[0]}. Scopri chi le ha fatte, poi reinstalla.");
    }

    private (CheckStatus, string) WritePermissions()
    {
        // The data folder counts as much as the file: whoever controls it can replace host.json.
        var data = new DirectoryInfo(_answers.DataDirectory);
        var writers = Permissions.WritersOf(new DirectoryInfo(_answers.InstallDirectory))
            .Concat(Permissions.WritersOf(data, recursive: false))
            .Concat(Permissions.WritersOf(new FileInfo(context.Files.HostFile)))
            .Concat(Permissions.WritersOf(new DirectoryInfo(context.Files.ImportDirectory), recursive: false))
            .Concat(_answers.UseSqlLogins ? Permissions.WritersOf(new DirectoryInfo(context.Files.SqlDirectory)) : [])
            .Concat(Permissions.WritersOf(new DirectoryInfo(Path.GetDirectoryName(context.JournalPath)!))).Distinct().ToList();
        if (writers.Count > 0)
        {
            return (CheckStatus.Failed, $"possono scrivere: {string.Join(", ", writers)}. Togli i loro diritti.");
        }

        // Each account may read only its own password of SQL Server.
        var readers = !_answers.UseSqlLogins ? [] : Permissions.ReadersOf(new DirectoryInfo(context.Files.SqlDirectory))
            .Concat(ReadersOf(SqlAccount.Web, context.WebLogin)).Concat(ReadersOf(SqlAccount.Jobs, context.JobsLogin)).Distinct().ToList();
        return readers.Count == 0
            ? (CheckStatus.Passed, "possono solo il sistema e gli amministratori.")
            : (CheckStatus.Failed, $"possono leggere password di SQL Server non loro, in {context.Files.SqlDirectory}: {string.Join(", ", readers)}. Esegui configure, poi sql-passwords.");

        IReadOnlyList<string> ReadersOf(SqlAccount account, string login) =>
            new FileInfo(context.Files.PasswordOf(account).Path) is { Exists: true } file ? Permissions.ReadersOf(file, SetupContext.SidOf(login)) : [];
    }

    private (CheckStatus, string) Certificate()
    {
        using var certificate = SetupContext.FindCertificate(_answers.CertificateThumbprint);
        if (certificate is null || !certificate.HasPrivateKey)
        {
            return (CheckStatus.Failed, "non è nell'archivio del computer con la chiave privata. Importalo di nuovo.");
        }

        if (!certificate.MatchesHostname(_answers.SiteHost))
        {
            return (CheckStatus.Failed, $"non è per {_answers.SiteHost}.");
        }

        var days = (certificate.NotAfter - DateTime.Now).Days;
        var expiry = string.Create(CultureInfo.InvariantCulture, $"scade il {certificate.NotAfter:dd/MM/yyyy}.");
        return certificate.NotAfter < DateTime.Now ? (CheckStatus.Failed, expiry + " Rinnovalo.")
            : days < CertificateWarningDays ? (CheckStatus.Warning, expiry + " Rinnovalo presto.")
            : (CheckStatus.Passed, expiry);
    }

    private async Task<(CheckStatus, string)> SiteAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpsPort);
        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/"), cancellationToken);
        var schemes = response.Headers.WwwAuthenticate.Select(h => h.Scheme).ToList();
        return response.StatusCode != HttpStatusCode.Unauthorized
            ? (CheckStatus.Failed, $"ha risposto {(int)response.StatusCode} invece di 401. Controlla l'autenticazione in IIS e i log in {context.Files.LogsDirectory}.")
            : schemes.Contains("NTLM", StringComparer.OrdinalIgnoreCase) || !schemes.Contains("Negotiate", StringComparer.OrdinalIgnoreCase)
                ? (CheckStatus.Failed, $"propone {string.Join(", ", schemes)}. È previsto solo Negotiate.")
                : (CheckStatus.Passed, context.SiteUrl);
    }

    private async Task<(CheckStatus, string)> RedirectAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpPort);
        var port = _answers.HttpPort == 80 ? "" : $":{_answers.HttpPort}";
        using var response = await client.GetAsync(new Uri($"http://{_answers.SiteHost}{port}/x"), cancellationToken);
        return response.StatusCode == HttpStatusCode.MovedPermanently && response.Headers.Location is { Scheme: "https" } location
            ? (CheckStatus.Passed, $"verso {location}.")
            : (CheckStatus.Failed, $"ha risposto {(int)response.StatusCode}. Controlla il sito {context.RedirectSiteName} in IIS.");
    }

    private (CheckStatus, string) SignIn()
    {
        var (_, configuration) = SystemTool.Try(SystemTool.AppCmd, "list", "config", _answers.SiteName, $"{Iis.Authentication}windowsAuthentication");
        if (!configuration.Contains("tokenChecking=\"Require\"", StringComparison.OrdinalIgnoreCase))
        {
            return (CheckStatus.Failed, "la Protezione estesa non è obbligatoria. Impostala su Obbligatoria in IIS.");
        }

        // From this server nobody can tell that the users are refused: only the setting shows it.
        if (!configuration.Contains("useKernelMode=\"false\"", StringComparison.OrdinalIgnoreCase))
        {
            return (CheckStatus.Failed, "è accesa l'autenticazione in modalità kernel: con il solo Kerberos IIS rifiuta gli utenti. Esegui configure senza file di risposte.");
        }

        if (_answers.TestEnvironment)
        {
            return (CheckStatus.Warning, "ambiente di prova: sono accettati account locali. Mai in produzione.");
        }

        return configuration.Contains("value=\"Negotiate:Kerberos\"", StringComparison.OrdinalIgnoreCase)
            && !configuration.Contains("value=\"Negotiate\"", StringComparison.OrdinalIgnoreCase)
            && !configuration.Contains("value=\"NTLM\"", StringComparison.OrdinalIgnoreCase)
            ? (CheckStatus.Passed, "prova anche dal PC di un utente: il nome di servizio (SPN) si verifica solo da lì.")
            : (CheckStatus.Failed, "sono attivi altri provider. Lascia solo Negotiate:Kerberos.");
    }

    private async Task<(CheckStatus, string)> GroupAsync(CancellationToken cancellationToken)
    {
        var sid = context.Files.ReadHost().AdministratorsGroupSid;
        if (sid != SetupContext.SidOf(_answers.AdministratorsGroup).Value)
        {
            return (CheckStatus.Failed, $"host.json indica {sid}, le risposte {_answers.AdministratorsGroup}. Scopri chi l'ha cambiato.");
        }

        // The file is right: the site must also be using it.
        using var client = NewClient(_answers.HttpsPort);
        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/health/settings"), cancellationToken);
        return response.IsSuccessStatusCode
            ? (CheckStatus.Passed, $"{_answers.AdministratorsGroup} ({sid}).")
            : (CheckStatus.Failed, $"host.json è giusto, ma il sito ne usa una versione precedente. Riavvia il pool di applicazioni {_answers.SiteName}.");
    }

    private async Task<(CheckStatus, string)> DatabaseFromSiteAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpsPort);
        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/health/ready"), cancellationToken);
        return response.IsSuccessStatusCode
            ? (CheckStatus.Passed, $"con {(_answers.UseSqlLogins ? "l'utente di SQL Server" : "l'account")} {context.WebSqlLogin}.")
            : (CheckStatus.Failed, $"ha risposto {(int)response.StatusCode}. Il motivo è in {context.Files.LogsDirectory}. "
                + "Cause frequenti: accesso dell'account, nome di servizio (SPN) o certificato di SQL Server. "
                + $"Se nei log non c'è nulla di recente, riavvia il pool di applicazioni {_answers.SiteName}.");
    }

    private async Task<(CheckStatus, string)> MailAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpsPort);
        using (var database = await client.GetAsync(new Uri(context.SiteUrl + "/health/ready"), cancellationToken))
        {
            if (!database.IsSuccessStatusCode)
            {
                return (CheckStatus.Warning, "non verificabile finché il sito non raggiunge il database.");
            }
        }

        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/health/mail"), cancellationToken);
        return response.IsSuccessStatusCode
            ? (CheckStatus.Passed, "risponde, oppure non è ancora configurato: si fa dal pannello, pagina Posta.")
            : (CheckStatus.Failed, $"non risponde, oppure ci sono mail ferme. Il motivo è in {context.SiteUrl}/admin.");
    }

    private async Task<(CheckStatus, string)> SchemaAsync(CancellationToken cancellationToken)
    {
        var host = context.Files.ReadHost();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        await using var command = new SqlCommand(
            """
            SELECT
                (SELECT COUNT(*) FROM ops.Installation WHERE InstallationId = @id AND RetiredAt IS NULL),
                (SELECT STRING_AGG(MigrationId, ',') FROM ops.MigrationHistory),
                (SELECT COUNT(*) FROM sys.database_role_members m
                    JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                    JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
                    WHERE (r.name = 'ti_web' AND u.sid = SUSER_SID(@web)) OR (r.name = 'ti_jobs' AND u.sid = SUSER_SID(@jobs))),
                (SELECT COUNT(*) FROM sys.database_permissions p
                    JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id
                    WHERE p.class = 1 AND p.minor_id = 0 AND p.state = 'D' AND p.permission_name IN ('UPDATE', 'DELETE') AND r.name IN ('ti_web', 'ti_jobs')
                        AND p.major_id IN (OBJECT_ID('audit.Entry'), OBJECT_ID('app.Calibration'), OBJECT_ID('app.CalibrationVoid'),
                            OBJECT_ID('app.CalibrationDocument'), OBJECT_ID('app.InstrumentConditionChange'))),
                (SELECT COUNT(*) FROM sys.database_permissions p
                    WHERE p.class = 1 AND p.minor_id > 0 AND p.state IN ('G', 'W') AND p.permission_name = 'UPDATE'
                        AND p.major_id IN (OBJECT_ID('audit.Entry'), OBJECT_ID('app.Calibration'), OBJECT_ID('app.CalibrationVoid'),
                            OBJECT_ID('app.CalibrationDocument'), OBJECT_ID('app.InstrumentConditionChange'))),
                (SELECT COUNT(*) FROM sys.database_role_members m
                    JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                    JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
                    WHERE (u.sid = SUSER_SID(@web) AND r.name <> 'ti_web') OR (u.sid = SUSER_SID(@jobs) AND r.name <> 'ti_jobs'))
                + (SELECT COUNT(*) FROM sys.server_role_members m
                    JOIN sys.server_principals u ON u.principal_id = m.member_principal_id
                    WHERE u.sid IN (SUSER_SID(@web), SUSER_SID(@jobs))),
                (SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()),
                (SELECT is_auto_close_on FROM sys.databases WHERE database_id = DB_ID());
            """, connection);
        command.Parameters.AddWithValue("@id", host.InstallationId);
        command.Parameters.AddWithValue("@web", context.WebSqlLogin);
        command.Parameters.AddWithValue("@jobs", context.JobsSqlLogin);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        var applied = (reader.IsDBNull(1) ? "" : reader.GetString(1)).Split(',');
        var problems = new List<string>();
        if (reader.GetInt32(0) != 1)
        {
            problems.Add("il database è di un'altra installazione, oppure è stato ritirato");
        }

        var inactive = await InactiveAsync(cancellationToken);
        var isWaiting = inactive is not null && host.ActivationEpoch == 0;
        var isOlder = context.Payload.Migrations.Except(applied).Any();
        if (isOlder && !isWaiting)
        {
            problems.Add("lo schema è più vecchio del programma: esegui update");
        }

        if (inactive is not null && !isWaiting)
        {
            problems.Add(inactive.TrimEnd('.'));
        }

        if (reader.GetInt32(2) != 2)
        {
            problems.Add($"{context.WebSqlLogin} e {context.JobsSqlLogin} devono stare nei ruoli ti_web e ti_jobs");
        }

        if (!reader.GetBoolean(6))
        {
            problems.Add("READ_COMMITTED_SNAPSHOT non è attivo: chi legge aspetterebbe chi scrive");
        }

        if (reader.GetBoolean(7))
        {
            problems.Add("AUTO_CLOSE è attivo: dopo ogni pausa il database va riaperto");
        }

        if (reader.GetInt32(5) > 0)
        {
            problems.Add($"{context.WebSqlLogin} o {context.JobsSqlLogin} stanno anche in altri ruoli di SQL Server: toglili");
        }

        // Five tables, two operations, two accounts.
        if (reader.GetInt32(3) != 20 || reader.GetInt32(4) > 0)
        {
            problems.Add("gli account dell'applicativo possono modificare audit o tarature");
        }

        if (problems.Count == 0 && isWaiting)
        {
            return (CheckStatus.Warning, inactive + (isOlder ? " Lo schema è più vecchio del programma: si aggiorna con l'attivazione, fino ad allora le pagine possono dare errore." : ""));
        }

        return problems.Count == 0
            ? (CheckStatus.Passed, $"{context.Files.ReadConnection().Current.Database} su {context.Files.ReadConnection().Current.Server}.")
            : (CheckStatus.Failed, string.Join("; ", problems) + ". I rimedi sono nel manuale operativo, §5.");
    }

    private async Task<(CheckStatus, string)> SqlEncryptionAsync(CancellationToken cancellationToken)
    {
        var host = context.Files.ReadHost();
        if (host.TrustSqlCertificate)
        {
            return (CheckStatus.Warning, "cifrata, ma il certificato di SQL Server non è verificato, per tua scelta. Installane uno della CA aziendale.");
        }

        // Without the exception the connection opens only if the certificate is good.
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        return (CheckStatus.Passed, "con certificato verificato.");
    }

    private async Task<(CheckStatus, string)> SqlSignInAsync(Task run, CancellationToken cancellationToken)
    {
        if (_answers.UseSqlLogins && await SqlLoginProblemsAsync(cancellationToken) is { Count: > 0 } problems)
        {
            return (CheckStatus.Failed, string.Join(" ", problems));
        }

        await run; // Whatever its result: its own check tells it.
        using var client = NewClient(_answers.HttpsPort);
        var site = await client.GetStringAsync(new Uri(context.SiteUrl + "/health/sql-signin"), cancellationToken) == "Healthy";
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        await using var command = new SqlCommand(
            "SELECT TOP (1) JSON_VALUE(Counters, '$.signIn') FROM ops.JobRun WHERE Succeeded = 1 AND Command = 'run' ORDER BY Id DESC", connection);
        // On a server that is not active the last run is of another one.
        var jobs = await command.ExecuteScalarAsync(cancellationToken) as string == SqlSignIn.Expected(context.Files.ReadHost()) || await InactiveAsync(cancellationToken) is not null;
        var wrong = string.Join(" e ", new[] { site ? null : context.WebSqlLogin, jobs ? null : context.JobsSqlLogin }.Where(a => a is not null));
        return wrong.Length == 0 ? (CheckStatus.Passed, _answers.UseSqlLogins ? $"{context.WebSqlLogin} per il sito, {context.JobsSqlLogin} per i processi, con i soli diritti necessari." : "per il sito e per i processi.")
            : _answers.UseSqlLogins ? (CheckStatus.Failed, $"non entrano con la password salvata: {wrong}. Riavvia il pool di applicazioni {_answers.SiteName} e ripeti la verifica.")
            : _answers.TestEnvironment ? (CheckStatus.Warning, $"ambiente di prova: {wrong} non usano Kerberos. Mai in produzione.")
            : (CheckStatus.Failed, $"senza Kerberos: {wrong}. Registra il nome di servizio (SPN) dell'istanza SQL Server.");
    }

    /// <summary>Tries what the site and the jobs would do: the passwords are those kept on this server.</summary>
    private async Task<IReadOnlyList<string>> SqlLoginProblemsAsync(CancellationToken cancellationToken)
    {
        var database = InstallationDatabase.InUse(context);
        return new DataFolderStep(context).ReadPasswords(database.Target.Server) is { } passwords
            ? await SqlAccounts.ProblemsAsync(context, database, passwords, cancellationToken)
            : [$"in {context.Files.SqlDirectory} non ci sono password valide per {database.Target.Server} su questo computer. Esegui sql-passwords."];
    }

    /// <summary>Null when this server is the active one, otherwise why its jobs do nothing.</summary>
    private async Task<string?> InactiveAsync(CancellationToken cancellationToken)
    {
        var host = context.Files.ReadHost();
        var facts = await InstallationDatabase.InUse(context).ReadAsync(cancellationToken);
        return facts is null || (string.Equals(facts.ActiveHost, Environment.MachineName, StringComparison.OrdinalIgnoreCase) && facts.Epoch == host.ActivationEpoch) ? null
            : host.ActivationEpoch == 0 ? $"questo server è in attesa di attivazione. Quello attivo è {facts.ActiveHost}."
            : $"questo server non è più quello attivo, che ora è {facts.ActiveHost}.";
    }

    private async Task<(CheckStatus, string)> JobsAsync(CancellationToken cancellationToken)
    {
        var (found, definition) = SystemTool.Try(SystemTool.TaskScheduler, "/Query", "/TN", context.TaskName, "/XML");
        if (found != 0)
        {
            return (CheckStatus.Failed, $"l'attività {context.TaskName} non esiste. Esegui di nuovo Setup.");
        }

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        if (XDocument.Parse(definition).Root?.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value == "false")
        {
            return (CheckStatus.Failed, $"l'attività {context.TaskName} è disattivata. Attivala nell'Utilità di pianificazione.");
        }

        if (await InactiveAsync(cancellationToken) is { } reason)
        {
            return (CheckStatus.Warning, $"non provata: {reason}");
        }

        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var before = await LastRunAsync(connection, cancellationToken);
        var (exitCode, output) = SystemTool.Try(SystemTool.TaskScheduler, "/Run", "/TN", context.TaskName);
        if (exitCode != 0)
        {
            return (CheckStatus.Failed, $"l'attività {context.TaskName} non si avvia: {output}");
        }

        var (limit, asked) = (Stopwatch.StartNew(), Stopwatch.StartNew());
        while (limit.Elapsed < JobTimeout)
        {
            var last = await LastRunAsync(connection, cancellationToken);
            if (last > before)
            {
                return (CheckStatus.Passed, $"con l'account {context.JobsLogin}.");
            }

            if (asked.Elapsed > JobPatience)
            {
                // Windows ignores a start, and does not say so, while the run before is still ending. If ours is at work it ignores this one.
                SystemTool.Try(SystemTool.TaskScheduler, "/Run", "/TN", context.TaskName);
                asked.Restart();
            }

            await Task.Delay(200, cancellationToken);
        }

        return (CheckStatus.Failed, $"nessuna esecuzione completata in {JobTimeout.TotalSeconds:0} secondi. "
            + $"Guarda la cronologia di {context.TaskName} e il diritto di {context.JobsLogin} di accedere come processo batch.");
    }

    /// <summary>Everything that brings the site back after a restart of Windows, a crash or a freeze.</summary>
    private (CheckStatus, string) Restart()
    {
        var pool = SystemTool.Try(SystemTool.AppCmd, "list", "apppool", $"/name:{_answers.SiteName}", "/config:*").Output;
        var site = SystemTool.Try(SystemTool.AppCmd, "list", "app", $"/app.name:{_answers.SiteName}/", "/config:*").Output;
        var watch = context.TaskNameOf(SetupContext.WatchCommand);
        var (found, definition) = SystemTool.Try(SystemTool.TaskScheduler, "/Query", "/TN", watch, "/XML");
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        List<string> missing =
        [
            .. WindowsFeaturesStep.Missing(),
            .. pool.Contains("startMode=\"AlwaysRunning\"", StringComparison.Ordinal) ? Array.Empty<string>() : ["avvio del pool con Windows"],
            .. pool.Contains("rapidFailProtection=\"false\"", StringComparison.Ordinal) ? Array.Empty<string>() : ["pool sempre riavviato dopo un arresto"],
            .. site.Contains("preloadEnabled=\"true\"", StringComparison.Ordinal) ? Array.Empty<string>() : ["avvio dell'applicazione prima del primo utente"],
            .. found == 0 && XDocument.Parse(definition).Root?.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value != "false" ? Array.Empty<string>() : [$"attività {watch}"],
            .. WebServiceRecoveryStep.IsSet ? Array.Empty<string>() : ["ripartenza automatica del servizio W3SVC"],
        ];
        return missing.Count == 0
            ? (CheckStatus.Passed, "dopo un riavvio, un arresto o un blocco.")
            : (CheckStatus.Failed, $"manca: {string.Join(", ", missing)}. Esegui configure senza file di risposte.");
    }

    private (CheckStatus, string) Events() => EventLog.SourceExists(_answers.SiteName)
        ? (CheckStatus.Passed, $"registro Applicazione, origine {_answers.SiteName}.")
        : (CheckStatus.Failed, $"l'origine {_answers.SiteName} non esiste. Esegui di nuovo Setup.");

    private static async Task<int> LastRunAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("SELECT ISNULL(MAX(Id), 0) FROM ops.JobRun WHERE Succeeded = 1 AND Command = 'run'", connection);
        return (int)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The one in use, which the panel may have changed since the installation.</summary>
    private Task<SqlConnection> OpenDatabaseAsync(CancellationToken cancellationToken) => InstallationDatabase.InUse(context).OpenAsync(master: false, cancellationToken);

    /// <summary>
    /// Reaches the site from this machine without the DNS, which may still point to another server. The certificate must
    /// be exactly the configured one: whether the PCs trust its issuer cannot be told from here.
    /// </summary>
    private HttpClient NewClient(int port)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(LocalAddress.Of(_answers), port), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    string.Equals(certificate?.GetCertHashString(), _answers.CertificateThumbprint, StringComparison.OrdinalIgnoreCase),
            },
        };
        return new HttpClient(handler) { Timeout = SiteTimeout };
    }
}
