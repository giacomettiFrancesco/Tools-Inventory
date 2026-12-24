using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

/// <summary>
/// Tests and changes the database connection (FR-064). It only talks to destinations allowed by Setup, and its answers
/// say nothing about the network: the page must not become a scanner (SEC-16).
/// </summary>
public sealed partial class ConnectionManager(
    InstallationFiles files, HostSettings host, TimeProvider time, Action restart, ILogger<ConnectionManager> logger) : IConnectionManager
{
    private const string Section = "connection";

    private const int DefaultPort = 1433;
    private const int ConnectTimeoutSeconds = 5;
    private const string NotReachable = "Il database non è raggiungibile con l'account di questo sito, oppure il certificato del server non è attendibile. I dettagli sono nei log del server.";

    public DatabaseTarget Current
    {
        get
        {
            var current = files.ReadConnection().Current;
            return new DatabaseTarget(current.Server, current.Database);
        }
    }

    public async Task<ConnectionTest> TestAsync(DatabaseTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!IsAllowed(target.Server, host) || !InstallationScript.IsValidDatabaseName(target.Database))
        {
            return Refused(host.SqlLogins is null
                ? "Questa destinazione non è ammessa. Server e porte ammessi si stabiliscono con Setup."
                : "Questa destinazione non è ammessa. Con gli utenti di SQL Server da qui si cambia solo il nome del database: un altro server si sceglie con Setup, perché riceverebbe la password.");
        }

        var current = Current;
        if (string.Equals(current.Server, target.Server, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.Database, target.Database, StringComparison.OrdinalIgnoreCase))
        {
            return Refused("È già il database in uso.");
        }

        var tested = await ReadAsync(target, cancellationToken);
        if (tested.Facts is not { } facts)
        {
            return new ConnectionTest(tested.Problems, [], null, null);
        }

        var inUse = (await ReadAsync(current, cancellationToken)).Facts;
        var problems = new List<string>(tested.Problems);
        var warnings = new List<string>();
        if (inUse is null)
        {
            warnings.Add("Il database in uso non risponde: non si può sapere se quello nuovo ha tutti i dati più recenti.");
        }
        else if (facts.ActivationEpoch < inUse.ActivationEpoch || (facts.LastAuditEntry ?? DateTime.MinValue) < (inUse.LastAuditEntry ?? DateTime.MinValue))
        {
            // A restored copy has the same identifier: without this comparison recent data would be lost (DEC-005).
            problems.Add("Il database indicato è una copia più vecchia di quello in uso: i dati più recenti andrebbero persi.");
        }

        if (host.TrustSqlCertificate)
        {
            warnings.Add("Il certificato di SQL Server non viene verificato, per scelta fatta con Setup.");
        }

        return new ConnectionTest(problems, warnings, facts, inUse);
    }

    public async Task RecordAsync(DatabaseTarget target, ICaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(caller);
        var from = Current;
        await using var db = new InventoryDbContext(InventoryDbContext.OptionsFor(ProbeString(new SqlTarget(target.Server, target.Database), files, host)));
        await new UnitOfWork(db, caller, InstallationFiles.Identity(host), time).RunAsync(
            Operation.Administer,
            async token =>
            {
                var value = JsonSerializer.Serialize(new { target.Server, target.Database, From = $"{from.Server} / {from.Database}" });
                var setting = await db.Settings.AsTracking().SingleOrDefaultAsync(s => s.Section == Section, token);
                if (setting is null)
                {
                    setting = new Setting { Section = Section, Value = value, ChangedBy = caller.Name };
                    db.Settings.Add(setting);
                }

                (setting.Value, setting.ChangedBy, setting.ChangedAt) = (value, caller.Name, time.GetUtcNow().UtcDateTime);
                var installation = await db.Installations.AsTracking().SingleAsync(token);
                if (installation.MaintenanceMessage == ChangeConnection.MaintenanceMessage)
                {
                    (installation.MaintenanceOn, installation.MaintenanceMessage) = (false, null);
                }
            },
            cancellationToken);
    }

    public void Switch(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var current = files.ReadConnection().Current;
        files.Write(new ConnectionSettings(new SqlTarget(target.Server, target.Database), current, ConnectionState.Pending));
        restart();
    }

    /// <summary>
    /// At start-up: a connection still to be confirmed must prove itself within the given time, otherwise the previous
    /// one comes back by itself (Allegato C.1).
    /// </summary>
    public static async Task<ConnectionSettings> ConfirmAsync(
        InstallationFiles files, HostSettings host, TimeSpan limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var settings = files.ReadConnection();
        EnsureAllowed(settings, host);
        if (settings is not { State: ConnectionState.Pending, Previous: { } previous })
        {
            return settings;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        var confirmed = settings with { State = ConnectionState.Confirmed };
        try
        {
            while (true)
            {
                if (await AnswersAsync(settings.Current, files, host, timeout.Token))
                {
                    files.Write(confirmed);
                    return confirmed;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var restored = new ConnectionSettings(previous, null, ConnectionState.Confirmed);
            files.Write(restored);
            await ReopenAsync(previous, files, host);
            return restored;
        }
    }

    /// <summary>
    /// The site can write its connection file and the jobs read it: neither follows it to a server that Setup does not allow.
    /// </summary>
    /// <exception cref="InvalidOperationException">The server in use is not among the allowed ones.</exception>
    public static void EnsureAllowed(ConnectionSettings settings, HostSettings host)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!IsAllowed(settings.Current.Server, host))
        {
            throw new InvalidOperationException(
                $"The server {settings.Current.Server} in connection.json is not allowed by host.json: restore the connection chosen with Setup, or allow the server there.");
        }
    }

    /// <summary>
    /// The server set by Setup is always allowed; the others need a DNS name with a known suffix and an allowed port. With a password
    /// there are no others: whoever chose the server would receive it (SEC-16).
    /// </summary>
    public static bool IsAllowed(string? server, HostSettings host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (server is null)
        {
            return false;
        }

        if (string.Equals(server, host.SqlServer, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (host.SqlLogins is not null)
        {
            return false;
        }

        // Named instances need SQL Browser, which is not open: a fixed port is required (PROGETTAZIONE.md §6).
        var match = ServerPattern().Match(server);
        if (!match.Success || IPAddress.TryParse(match.Groups["name"].Value, out _))
        {
            return false;
        }

        var port = match.Groups["port"].Success ? int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture) : DefaultPort;
        return host.AllowedSqlPorts.Contains(port)
            && host.AllowedDnsSuffixes.Any(s => match.Groups["name"].Value.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The change has failed and the old database is in use again: ends the maintenance started by the change.</summary>
    private static async Task ReopenAsync(SqlTarget target, InstallationFiles files, HostSettings host)
    {
        try
        {
            await using var connection = new SqlConnection(ProbeString(target, files, host));
            await connection.OpenAsync();
            await using var command = new SqlCommand(
                "UPDATE ops.Installation SET MaintenanceOn = 0, MaintenanceMessage = NULL WHERE MaintenanceMessage = @message", connection);
            command.Parameters.AddWithValue("@message", ChangeConnection.MaintenanceMessage);
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // It does not answer either. The panel works all the same, and maintenance can be ended from there.
        }
    }

    private static ConnectionTest Refused(string problem) => new([problem], [], null, null);

    private static async Task<bool> AnswersAsync(SqlTarget target, InstallationFiles files, HostSettings host, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(ProbeString(target, files, host));
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand(
                "SELECT COUNT(*) FROM ops.Installation WHERE InstallationId = @id AND RetiredAt IS NULL", connection);
            command.Parameters.AddWithValue("@id", host.InstallationId);
            return (int)(await command.ExecuteScalarAsync(cancellationToken))! == 1;
        }
        catch (SqlException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    private async Task<(DatabaseFacts? Facts, IReadOnlyList<string> Problems)> ReadAsync(DatabaseTarget target, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(ProbeString(new SqlTarget(target.Server, target.Database), files, host));
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand(
                """
                IF OBJECT_ID('ops.Installation') IS NULL
                    SELECT 0;
                ELSE
                    EXEC (N'
                        SELECT 1, InstallationId, RetiredAt, ActivationEpoch,
                            -- The change of database writes in both: only the entries about the data tell which one is newer.
                            (SELECT MAX(At) FROM audit.Entry WHERE Entity NOT IN (''Installation'', ''Export'') AND NOT (Entity = ''Setting'' AND EntityId = N''connection'')),
                            (SELECT COUNT(*) FROM app.Instrument), (SELECT COUNT(*) FROM app.Calibration),
                            (SELECT STRING_AGG(MigrationId, '','') FROM ops.MigrationHistory),
                            CAST(CONNECTIONPROPERTY(''auth_scheme'') AS nvarchar(40)),
                            HAS_PERMS_BY_NAME(''app.Instrument'', ''OBJECT'', ''INSERT'') * HAS_PERMS_BY_NAME(''audit.Entry'', ''OBJECT'', ''INSERT'')
                        FROM ops.Installation');
                """, connection)
            { CommandTimeout = ConnectTimeoutSeconds };
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || reader.GetInt32(0) == 0 || reader.GetGuid(1) != host.InstallationId)
            {
                return (null, ["Il database non appartiene a questa installazione."]);
            }

            var problems = new List<string>();
            if (!await reader.IsDBNullAsync(2, cancellationToken))
            {
                problems.Add("Il database è stato ritirato: i dati sono stati spostati altrove.");
            }

            var applied = (await reader.IsDBNullAsync(7, cancellationToken) ? "" : reader.GetString(7)).Split(',');
            if (InstallationScript.Migrations().Except(applied).Any() || applied.Except(InstallationScript.Migrations()).Any(InstallationScript.IsBreaking))
            {
                problems.Add("Lo schema del database non corrisponde a questa versione dell'applicativo.");
            }

            if (host.SqlLogins is null && !host.TestEnvironment && reader.GetString(8) != SqlSignIn.Kerberos)
            {
                problems.Add("SQL Server non accetta Kerberos per l'account di questo sito. Controlla il nome di servizio (SPN) dell'istanza.");
            }

            if (reader.GetInt32(9) != 1)
            {
                problems.Add("L'account di questo sito non ha i permessi necessari sul database.");
            }

            var facts = new DatabaseFacts(
                reader.GetInt32(3), await reader.IsDBNullAsync(4, cancellationToken) ? null : reader.GetDateTime(4), reader.GetInt32(5), reader.GetInt32(6));
            await reader.CloseAsync();
            if (host.SqlLogins is not null)
            {
                await using var rights = new SqlCommand(SqlSignIn.TooPowerfulQuery, connection) { CommandTimeout = ConnectTimeoutSeconds };
                if ((int)(await rights.ExecuteScalarAsync(cancellationToken))! == 1)
                {
                    problems.Add("L'utente di SQL Server del sito ha troppi diritti su questo database: potrebbe cambiare tarature e registro delle modifiche. Deve avere solo il ruolo ti_web.");
                }
            }

            return (facts, problems);
        }
        catch (SqlException error)
        {
            LogProbeFailed(logger, target.Server, target.Database, error);
            return (null, [host.SqlLogins is not null && SqlSignIn.Explain(error.Number) is { } reason ? $"Il sito non entra nel database: {reason}" : NotReachable]);
        }
    }

    private static string ProbeString(SqlTarget target, InstallationFiles files, HostSettings host) =>
        new SqlConnectionStringBuilder(files.ConnectionString(target, host, SqlAccount.Web)) { ConnectTimeout = ConnectTimeoutSeconds, Pooling = false }.ConnectionString;

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+)(,(?<port>[0-9]{1,5}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ServerPattern();

    [LoggerMessage(LogLevel.Warning, "The test of {Server} / {Database} failed.")]
    private static partial void LogProbeFailed(ILogger logger, string server, string database, Exception error);
}
