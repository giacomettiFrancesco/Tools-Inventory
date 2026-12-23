using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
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
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan JobTimeout = TimeSpan.FromSeconds(60);
    private readonly SetupAnswers _answers = context.Answers;

    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        (string Id, string Name, Func<CancellationToken, Task<(CheckStatus, string)>> Check)[] checks =
        [
            ("files", "Program files are the released ones", _ => Task.FromResult(Files())),
            ("permissions", "Service accounts cannot change programs and server settings", _ => Task.FromResult(WritePermissions())),
            ("certificate", "Certificate of the site", _ => Task.FromResult(Certificate())),
            ("site", "HTTPS site refuses anonymous access", SiteAsync),
            ("redirect", "HTTP is redirected to HTTPS", RedirectAsync),
            ("signin", "Windows sign-in accepts only Kerberos", _ => Task.FromResult(SignIn())),
            ("group", "Administrators group", _ => Task.FromResult(Group())),
            ("database", "The site reaches its database", DatabaseFromSiteAsync),
            ("schema", "Database, schema and roles of the accounts", SchemaAsync),
            ("sqltls", "Encrypted connection to SQL Server", _ => Task.FromResult(SqlEncryption())),
            ("jobs", "The scheduled task runs and writes to the database", JobsAsync),
            ("events", "Security events reach the Windows event log", _ => Task.FromResult(Events())),
        ];

        await WaitForSiteAsync(cancellationToken);
        // They only look, and do not depend on each other.
        return await Task.WhenAll(checks.Select(c => Task.Run(() => RunAsync(c.Id, c.Name, c.Check, cancellationToken), cancellationToken)));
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
            try
            {
                using var response = await client.GetAsync(new Uri(context.SiteUrl + "/health/live"), cancellationToken);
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

            await Task.Delay(250, cancellationToken);
        }
    }

    public static string Report(IReadOnlyList<CheckResult> results, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(results);
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Tools Inventory, verification of {now:yyyy-MM-dd HH:mm:ss zzz}");
        foreach (var result in results)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"[{result.Status.ToString().ToUpperInvariant(),-7}] {result.Name}: {result.Detail}");
        }

        return text.ToString();
    }

    private (CheckStatus, string) Files()
    {
        if (!Directory.Exists(context.ReleaseDirectory))
        {
            return (CheckStatus.Failed, $"{context.ReleaseDirectory} is missing. Run Setup again.");
        }

        var differences = context.Payload.Differences(context.ReleaseDirectory);
        return differences.Count == 0
            ? (CheckStatus.Passed, $"version {context.Payload.Version}.")
            : (CheckStatus.Failed, $"{differences.Count} differences, for example {differences[0]}. Find out who changed them, then install again.");
    }

    private (CheckStatus, string) WritePermissions()
    {
        var writers = Permissions.WritersOf(new DirectoryInfo(_answers.InstallDirectory))
            .Concat(Permissions.WritersOf(new FileInfo(context.Files.HostFile))).Distinct().ToList();
        return writers.Count == 0
            ? (CheckStatus.Passed, "only system and administrators can.")
            : (CheckStatus.Failed, $"these accounts can write: {string.Join(", ", writers)}. Remove their rights.");
    }

    private (CheckStatus, string) Certificate()
    {
        using var certificate = SetupContext.FindCertificate(_answers.CertificateThumbprint);
        if (certificate is null || !certificate.HasPrivateKey)
        {
            return (CheckStatus.Failed, "it is not in the computer store with its private key. Import it again.");
        }

        if (!certificate.MatchesHostname(_answers.SiteHost))
        {
            return (CheckStatus.Failed, $"it is not for {_answers.SiteHost}.");
        }

        var days = (certificate.NotAfter - DateTime.Now).Days;
        var expiry = string.Create(CultureInfo.InvariantCulture, $"it expires on {certificate.NotAfter:yyyy-MM-dd}.");
        return certificate.NotAfter < DateTime.Now ? (CheckStatus.Failed, expiry + " Renew it.")
            : days < CertificateWarningDays ? (CheckStatus.Warning, expiry + " Renew it soon.")
            : (CheckStatus.Passed, expiry);
    }

    private async Task<(CheckStatus, string)> SiteAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpsPort);
        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/"), cancellationToken);
        var schemes = response.Headers.WwwAuthenticate.Select(h => h.Scheme).ToList();
        return response.StatusCode != HttpStatusCode.Unauthorized
            ? (CheckStatus.Failed, $"it answered {(int)response.StatusCode} instead of 401. Check the authentication settings in IIS and the logs in {context.Files.LogsDirectory}.")
            : schemes.Contains("NTLM", StringComparer.OrdinalIgnoreCase) || !schemes.Contains("Negotiate", StringComparer.OrdinalIgnoreCase)
                ? (CheckStatus.Failed, $"it offers {string.Join(", ", schemes)}. Only Negotiate is expected.")
                : (CheckStatus.Passed, context.SiteUrl);
    }

    private async Task<(CheckStatus, string)> RedirectAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpPort);
        var port = _answers.HttpPort == 80 ? "" : $":{_answers.HttpPort}";
        using var response = await client.GetAsync(new Uri($"http://{_answers.SiteHost}{port}/x"), cancellationToken);
        return response.StatusCode == HttpStatusCode.MovedPermanently && response.Headers.Location is { Scheme: "https" } location
            ? (CheckStatus.Passed, $"to {location}.")
            : (CheckStatus.Failed, $"it answered {(int)response.StatusCode}. Check the site {context.RedirectSiteName} in IIS.");
    }

    private (CheckStatus, string) SignIn()
    {
        var (_, configuration) = SystemTool.Try(SystemTool.AppCmd, "list", "config", _answers.SiteName, $"{Iis.Authentication}windowsAuthentication");
        if (!configuration.Contains("tokenChecking=\"Require\"", StringComparison.OrdinalIgnoreCase))
        {
            return (CheckStatus.Failed, "Extended Protection is not required. Set it to Required in IIS.");
        }

        if (_answers.TestEnvironment)
        {
            return (CheckStatus.Warning, "test environment: local accounts are accepted. Never use it in production.");
        }

        return configuration.Contains("value=\"Negotiate:Kerberos\"", StringComparison.OrdinalIgnoreCase)
            && !configuration.Contains("value=\"Negotiate\"", StringComparison.OrdinalIgnoreCase)
            && !configuration.Contains("value=\"NTLM\"", StringComparison.OrdinalIgnoreCase)
            ? (CheckStatus.Passed, "try it from a user's PC too: the service name (SPN) can only be proved from there.")
            : (CheckStatus.Failed, "other providers are enabled. Leave only Negotiate:Kerberos.");
    }

    private (CheckStatus, string) Group()
    {
        var sid = context.Files.ReadHost().AdministratorsGroupSid;
        return sid == SetupContext.SidOf(_answers.AdministratorsGroup).Value
            ? (CheckStatus.Passed, $"{_answers.AdministratorsGroup} ({sid}).")
            : (CheckStatus.Failed, $"host.json names {sid}, the answers {_answers.AdministratorsGroup}. Find out who changed it.");
    }

    private async Task<(CheckStatus, string)> DatabaseFromSiteAsync(CancellationToken cancellationToken)
    {
        using var client = NewClient(_answers.HttpsPort);
        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/health/ready"), cancellationToken);
        return response.IsSuccessStatusCode
            ? (CheckStatus.Passed, $"as {context.WebLogin}.")
            : (CheckStatus.Failed, $"it answered {(int)response.StatusCode}. The reason is in {context.Files.LogsDirectory}. "
                + "Usual causes: login of the account, service name (SPN) or certificate of SQL Server.");
    }

    private async Task<(CheckStatus, string)> SchemaAsync(CancellationToken cancellationToken)
    {
        var host = context.Files.ReadHost();
        await using var connection = await OpenDatabaseAsync(host, cancellationToken);
        await using var command = new SqlCommand(
            """
            SELECT
                (SELECT COUNT(*) FROM ops.Installation WHERE InstallationId = @id AND ActiveHost = @host AND RetiredAt IS NULL),
                (SELECT STRING_AGG(MigrationId, ',') FROM ops.MigrationHistory),
                (SELECT COUNT(*) FROM sys.database_role_members m
                    JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                    JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
                    WHERE (r.name = 'ti_web' AND u.sid = SUSER_SID(@web)) OR (r.name = 'ti_jobs' AND u.sid = SUSER_SID(@jobs))),
                (SELECT COUNT(*) FROM sys.database_permissions p
                    JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id
                    WHERE p.major_id = OBJECT_ID('audit.Entry') AND p.state = 'D'
                        AND p.permission_name IN ('UPDATE', 'DELETE') AND r.name IN ('ti_web', 'ti_jobs')),
                (SELECT COUNT(*) FROM sys.database_permissions p
                    WHERE p.class = 1 AND p.minor_id > 0 AND p.state IN ('G', 'W') AND p.permission_name = 'UPDATE'
                        AND p.major_id IN (OBJECT_ID('audit.Entry'), OBJECT_ID('app.Calibration'), OBJECT_ID('app.CalibrationVoid'),
                            OBJECT_ID('app.CalibrationDocument'), OBJECT_ID('app.InstrumentConditionChange')));
            """, connection);
        command.Parameters.AddWithValue("@id", host.InstallationId);
        command.Parameters.AddWithValue("@host", Environment.MachineName);
        command.Parameters.AddWithValue("@web", context.WebLogin);
        command.Parameters.AddWithValue("@jobs", context.JobsLogin);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        var applied = (reader.IsDBNull(1) ? "" : reader.GetString(1)).Split(',');
        var problems = new List<string>();
        if (reader.GetInt32(0) != 1)
        {
            problems.Add("the database does not name this server as the active one");
        }

        if (InstallationScript.Migrations().Except(applied).Any())
        {
            problems.Add("the schema is older than the program");
        }

        if (reader.GetInt32(2) != 2)
        {
            problems.Add($"{context.WebLogin} and {context.JobsLogin} must belong to the roles ti_web and ti_jobs");
        }

        if (reader.GetInt32(3) != 4 || reader.GetInt32(4) > 0)
        {
            problems.Add("the audit log or the calibrations can be changed by the application accounts");
        }

        return problems.Count == 0
            ? (CheckStatus.Passed, $"{_answers.Database} on {_answers.SqlServer}.")
            : (CheckStatus.Failed, string.Join("; ", problems) + $". Run {DatabaseStep.ScriptName} again.");
    }

    private (CheckStatus, string) SqlEncryption() => context.Files.ReadHost().TrustSqlCertificate
        ? (CheckStatus.Warning, "encrypted, but the certificate of SQL Server is not verified, by your choice. Install one issued by the company CA.")
        : (CheckStatus.Passed, "with a verified certificate.");

    private async Task<(CheckStatus, string)> JobsAsync(CancellationToken cancellationToken)
    {
        var (found, definition) = SystemTool.Try(SystemTool.TaskScheduler, "/Query", "/TN", context.TaskName, "/XML");
        if (found != 0)
        {
            return (CheckStatus.Failed, $"the task {context.TaskName} does not exist. Run Setup again.");
        }

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        if (XDocument.Parse(definition).Root?.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value == "false")
        {
            return (CheckStatus.Failed, $"the task {context.TaskName} is disabled. Enable it in the Task Scheduler.");
        }

        await using var connection = await OpenDatabaseAsync(context.Files.ReadHost(), cancellationToken);
        var before = await LastRunAsync(connection, cancellationToken);
        var (exitCode, output) = SystemTool.Try(SystemTool.TaskScheduler, "/Run", "/TN", context.TaskName);
        if (exitCode != 0)
        {
            return (CheckStatus.Failed, $"the task {context.TaskName} cannot be started: {output}");
        }

        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < JobTimeout)
        {
            var last = await LastRunAsync(connection, cancellationToken);
            if (last > before)
            {
                return (CheckStatus.Passed, $"as {context.JobsLogin}.");
            }

            await Task.Delay(200, cancellationToken);
        }

        return (CheckStatus.Failed, $"no completed run within {JobTimeout.TotalSeconds:0} seconds. "
            + $"Look at the history of {context.TaskName} and at the rights of {context.JobsLogin} to log on as a batch job.");
    }

    private (CheckStatus, string) Events() => EventLog.SourceExists(_answers.SiteName)
        ? (CheckStatus.Passed, $"Application log, source {_answers.SiteName}.")
        : (CheckStatus.Failed, $"the source {_answers.SiteName} does not exist. Run Setup again.");

    private static async Task<int> LastRunAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("SELECT ISNULL(MAX(Id), 0) FROM ops.JobRun WHERE Succeeded = 1", connection);
        return (int)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task<SqlConnection> OpenDatabaseAsync(HostSettings host, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(InstallationFiles.ConnectionString(_answers.Sql, host) + ";Pooling=false");
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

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
