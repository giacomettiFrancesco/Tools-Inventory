using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Setup.Operations;

/// <summary>What the database says about the installation it belongs to.</summary>
/// <param name="InstallationId">Identifier.</param>
/// <param name="ActiveHost">The server that may write.</param>
/// <param name="Epoch">Grows at every activation.</param>
/// <param name="MaintenanceOn">Nobody writes.</param>
/// <param name="MaintenanceMessage">Its reason.</param>
/// <param name="RetiredAt">Moved elsewhere: no server may use it again.</param>
/// <param name="Settings">The answers of the server that was installed last, to propose them to another one.</param>
/// <param name="Applied">Migrations of the schema.</param>
public sealed record InstallationFacts(
    Guid InstallationId, string ActiveHost, int Epoch, bool MaintenanceOn, string? MaintenanceMessage, DateTime? RetiredAt, SetupAnswers? Settings,
    IReadOnlyList<string> Applied);

/// <param name="Owner">May change the schema and read everything.</param>
/// <param name="Backup">May make a copy, check it and put it back.</param>
/// <param name="Maintain">May stop the writes and activate a server.</param>
public sealed record DatabaseRights(bool Owner, bool Backup, bool Maintain);

/// <summary>
/// What Setup does in the database of an installation, with the identity of whoever runs it. It never deletes a database,
/// and only <see cref="RestoreAsync"/> replaces data: with the copy made a moment before, while nobody could write.
/// </summary>
/// <remarks>
/// Every connection of Setup is opened here, and only towards a server chosen by an administrator. The file with the connection in
/// use can be written by the site: whoever has taken the site could have the installer sign in to a server of theirs (SEC-16).
/// </remarks>
public sealed class InstallationDatabase
{
    private readonly bool _trustCertificate;
    private readonly SqlLogin? _login;

    private InstallationDatabase(SqlTarget target, bool trustCertificate, SqlLogin? login) => (Target, _trustCertificate, _login) = (target, trustCertificate, login);

    /// <summary>The database written in the answers: by whoever runs Setup now, or in the journal, that only administrators can write.</summary>
    public static InstallationDatabase Chosen(SetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new InstallationDatabase(context.Answers.Sql, context.Answers.AllowUntrustedSqlCertificate, context.SetupLogin);
    }

    /// <summary>
    /// The database that the site uses now. With a password only the server chosen with Setup is good; with Windows accounts, that
    /// give away nothing, also those that Setup lets the panel choose.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file names another server. Nothing has been sent to it.</exception>
    public static InstallationDatabase InUse(SetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (current, host) = (context.Files.ReadConnection().Current, context.Files.ReadHost());
        if (!(context.SetupLogin is null ? ConnectionManager.IsAllowed(current.Server, host) : string.Equals(current.Server, host.SqlServer, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(ConnectionManager.IsAllowed(current.Server, host)
                ? $"il sito usa ora {current.Server}, scelto dal pannello. Con un utente di SQL Server Setup entra solo in {host.SqlServer}: esegui prima configure con il tuo account di Windows, che lo conferma."
                : $"{context.Files.ConnectionFile} indica il server {current.Server}, che questa installazione non ammette. Setup non lo ha contattato. Scopri chi ha cambiato il file, poi riscrivi {host.SqlServer}.");
        }

        return new InstallationDatabase(current, host.TrustSqlCertificate, context.SetupLogin);
    }

    /// <summary>The database that was in use when a change began: the journal has kept it.</summary>
    public static InstallationDatabase Before(SetupContext used, ServerChange change)
    {
        ArgumentNullException.ThrowIfNull(used);
        ArgumentNullException.ThrowIfNull(change);
        return change.Database is { } database ? new InstallationDatabase(database, used.Answers.AllowUntrustedSqlCertificate, used.SetupLogin) : InUse(used);
    }

    /// <summary>The same database for another login: the site or the jobs, to try what they would do.</summary>
    internal InstallationDatabase As(SqlLogin login) => new(Target, _trustCertificate, login);

    /// <summary>Shown to the users. It also tells the maintenance started by Setup from that of an administrator.</summary>
    public const string MaintenanceMessage = SetMaintenance.SetupMessage;
    private const int LongTimeoutSeconds = 3 * 60 * 60;

    public SqlTarget Target { get; }

    private string ConnectionString(bool master) =>
        new SqlConnectionStringBuilder(InstallationFiles.ConnectionString(master ? Target with { Database = "master" } : Target, _trustCertificate, _login))
        {
            Pooling = false,
            ConnectTimeout = 10,
        }.ConnectionString;

    /// <summary>
    /// A login changes its own password: no right is needed, only the old one. The driver does it while signing in, without a
    /// statement that a trace could record.
    /// </summary>
    public Task ChangeOwnPasswordAsync(string next) => Task.Run(() => SqlConnection.ChangePassword(ConnectionString(master: true), next));

    /// <summary>
    /// Ends the sessions of some logins. A session lasts as long as whoever has opened it wants, whatever happens to the password.
    /// False if some are left, or if whoever runs Setup may not see or end them.
    /// </summary>
    public async Task<bool> CloseSessionsAsync(IReadOnlyList<string> logins, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(logins);
        const string open = "SELECT STRING_AGG(CAST(session_id AS varchar(max)), ',') FROM sys.dm_exec_sessions WHERE original_login_name = @p0";
        await using var connection = await OpenAsync(master: true, cancellationToken);
        if (await ScalarAsync<int>(connection, "SELECT HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE') * HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY CONNECTION')", cancellationToken) != 1)
        {
            return false;
        }

        foreach (var login in logins)
        {
            foreach (var session in (await ScalarAsync<object?>(connection, open, cancellationToken, login) as string)?.Split(',') ?? [])
            {
                try
                {
                    await ExecuteAsync(connection, $"KILL {int.Parse(session, CultureInfo.InvariantCulture)}", cancellationToken);
                }
                catch (SqlException)
                {
                    // It has just ended by itself.
                }
            }
        }

        return true;
    }
    /// <summary>The same for the same instance, by whatever name it is reached, until it is restarted.</summary>
    public async Task<string> InstanceAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        return await ScalarAsync<string>(connection, "SELECT CONCAT(@@SERVERNAME, '|', CONVERT(varchar(30), create_date, 126)) FROM sys.databases WHERE name = 'tempdb'", cancellationToken);
    }

    public async Task<SqlConnection> OpenAsync(bool master, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(ConnectionString(master));
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task<bool> ExistsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        return await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM sys.databases WHERE name = @p0", cancellationToken, Target.Database) == 1;
    }

    /// <summary>Null when the database is not of this application.</summary>
    public async Task<InstallationFacts?> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        if (await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM sys.tables WHERE object_id IN (OBJECT_ID('ops.Installation'), OBJECT_ID('ops.MigrationHistory'))", cancellationToken) != 2)
        {
            return null;
        }

        // A column that an older version did not have must not prevent its update.
        var settings = await ScalarAsync<object?>(connection, "SELECT COL_LENGTH('ops.Installation', 'ServerSettings')", cancellationToken) is null or DBNull ? "NULL" : "ServerSettings";
#pragma warning disable CA2100 // One of two constants.
        await using var command = new SqlCommand(
            $"""
            SELECT InstallationId, ActiveHost, ActivationEpoch, MaintenanceOn, MaintenanceMessage, RetiredAt, {settings},
                (SELECT STRING_AGG(CAST(MigrationId AS nvarchar(max)), ',') FROM ops.MigrationHistory) FROM ops.Installation
            """, connection);
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return !await reader.ReadAsync(cancellationToken) ? null : new InstallationFacts(
            reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetDateTime(5), reader.IsDBNull(6) ? null : SettingsOf(reader.GetString(6)), reader.IsDBNull(7) ? [] : reader.GetString(7).Split(','));
    }

    /// <summary>
    /// 1 when the copy could also be put back. Of a database that exists only its owner may do it, or who can create databases as a
    /// member of a server role: belonging to db_owner is not enough. Found out half way, the database would stay off line.
    /// </summary>
    public const string MayRestoreQuery =
        """
        SELECT CASE WHEN HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'BACKUP DATABASE') = 1 AND HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE') = 1
            AND (IS_SRVROLEMEMBER('sysadmin') = 1 OR IS_SRVROLEMEMBER('dbcreator') = 1 OR (SELECT owner_sid FROM sys.databases WHERE database_id = DB_ID()) = SUSER_SID())
            THEN 1 ELSE 0 END
        """;

    public async Task<DatabaseRights> RightsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        var owner = await ScalarAsync<int>(connection, "SELECT ISNULL(IS_ROLEMEMBER('db_owner'), 0)", cancellationToken) == 1;
        return new DatabaseRights(
            owner,
            await ScalarAsync<int>(connection, MayRestoreQuery, cancellationToken) == 1,
            owner || await ScalarAsync<int>(connection, "SELECT ISNULL(HAS_PERMS_BY_NAME('ops.Installation', 'OBJECT', 'UPDATE', 'ActivationEpoch', 'COLUMN'), 0)", cancellationToken) == 1);
    }

    /// <summary>Waits for the writes in progress. The maintenance of an administrator is left as it is.</summary>
    public Task StartMaintenanceAsync(CancellationToken cancellationToken) => ExecuteAsync(
        "UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = @p0 WHERE MaintenanceOn = 0", cancellationToken, MaintenanceMessage);

    public Task EndMaintenanceAsync(CancellationToken cancellationToken) => ExecuteAsync(
        "UPDATE ops.Installation SET MaintenanceOn = 0, MaintenanceMessage = NULL WHERE MaintenanceOn = 1 AND MaintenanceMessage = @p0", cancellationToken, MaintenanceMessage);

    /// <summary>Makes this server the active one, only if nobody else has done it meanwhile.</summary>
    public async Task<bool> ActivateAsync(Guid installation, int expectedEpoch, CancellationToken cancellationToken) => await ExecuteAsync(
        """
        UPDATE ops.Installation SET ActiveHost = @p0, ActivationEpoch = @p1 + 1
        WHERE InstallationId = @p2 AND ActivationEpoch = @p1 AND RetiredAt IS NULL
        """, cancellationToken, Environment.MachineName, expectedEpoch, installation) == 1;

    /// <summary>
    /// Closes the database to every write, also to those of an administrator who ends the maintenance: whatever is copied
    /// afterwards is complete. False if meanwhile somebody has reopened it or activated another server.
    /// </summary>
    public async Task<bool> RetireAsync(int epoch, CancellationToken cancellationToken) => await ExecuteAsync(
        "UPDATE ops.Installation SET RetiredAt = SYSUTCDATETIME() WHERE MaintenanceOn = 1 AND RetiredAt IS NULL AND ActiveHost = @p0 AND ActivationEpoch = @p1",
        cancellationToken, Environment.MachineName, epoch) == 1;

    public Task ReinstateAsync(CancellationToken cancellationToken) => ExecuteAsync("UPDATE ops.Installation SET RetiredAt = NULL WHERE RetiredAt IS NOT NULL", cancellationToken);

    /// <summary>Every change of the data leaves an entry: the same number means that nobody has written since.</summary>
    public async Task<long> CountAuditAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        return await ScalarAsync<long>(connection, "SELECT COUNT_BIG(*) FROM audit.Entry", cancellationToken);
    }

    public Task SaveSettingsAsync(SetupAnswers answers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return ExecuteAsync("UPDATE ops.Installation SET ServerSettings = @p0", cancellationToken, answers.ToJson());
    }

    /// <summary>Runs one of the scripts of Setup, which choose their database by themselves.</summary>
    /// <param name="script">The script.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="passwords">Of the logins of site and jobs, if the script makes them.</param>
    public async Task RunAsync(string script, CancellationToken cancellationToken, (string Web, string Jobs)? passwords = null)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        await InstallationScript.RunAsync(connection, script, cancellationToken, passwords);
    }

    public async Task<bool> AcceptsOnlyWindowsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        return await ScalarAsync<int>(connection, "SELECT CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int)", cancellationToken) == 1;
    }

    /// <summary>A copy that does not disturb the backups of the instance, read again to be sure that it is good.</summary>
    /// <param name="directory">As SQL Server sees it. Null for its default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<string> BackupAsync(string? directory, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        directory ??= await ScalarAsync<string>(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))", cancellationToken);
        var file = string.Create(CultureInfo.InvariantCulture, $"{directory.TrimEnd('\\')}\\{Target.Database}-{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        await ExecuteAsync(connection, BackupScript(Target.Database), cancellationToken, file);
        return file;
    }

    public static string BackupScript(string database) =>
        $"""
        BACKUP DATABASE [{Checked(database)}] TO DISK = @p0 WITH COPY_ONLY, CHECKSUM, FORMAT, INIT;
        RESTORE VERIFYONLY FROM DISK = @p0 WITH CHECKSUM;
        """;

    /// <summary>
    /// Puts back the copy made before a change that must be undone. The database is taken off line first, so nobody can get in
    /// between. It can be repeated: a restore that stopped half way leaves a database that only another restore can open.
    /// </summary>
    /// <param name="file">The copy, as SQL Server sees it.</param>
    /// <param name="closed">Called when nobody can use the database any more.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task RestoreAsync(string file, Action? closed, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        var name = Checked(Target.Database);
        await ExecuteAsync(connection, "RESTORE VERIFYONLY FROM DISK = @p0 WITH CHECKSUM;", cancellationToken, file);
        await ExecuteAsync(connection, $"IF DATABASEPROPERTYEX(N'{name}', 'Status') = 'ONLINE' ALTER DATABASE [{name}] SET OFFLINE WITH ROLLBACK IMMEDIATE;", cancellationToken);
        closed?.Invoke();
        try
        {
            await ExecuteAsync(connection, $"RESTORE DATABASE [{name}] FROM DISK = @p0 WITH REPLACE, CHECKSUM, RECOVERY;", cancellationToken, file);
        }
        catch (SqlException)
        {
            try
            {
                await ExecuteAsync(connection, $"IF DATABASEPROPERTYEX(N'{name}', 'Status') = 'OFFLINE' ALTER DATABASE [{name}] SET ONLINE;", CancellationToken.None);
            }
            catch (Exception error) when (error is SqlException or InvalidOperationException)
            {
                // What counts is why the copy has not come back.
            }

            throw;
        }
    }

    /// <summary>Creates this database from the copy of another one. It fails if the name is already used.</summary>
    public async Task CreateFromAsync(string file, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        await ExecuteAsync(connection, CreateFromScript(Target.Database), cancellationToken, file);
    }

    /// <summary>The files get the name of the new database, in the default folders of its instance.</summary>
    public static string CreateFromScript(string database) =>
        $"""
        IF DB_ID(N'{Checked(database)}') IS NOT NULL THROW 50000, N'Il database esiste già.', 1;
        CREATE TABLE #files (LogicalName nvarchar(128), PhysicalName nvarchar(260), Type char(1), FileGroupName nvarchar(128) NULL, Size numeric(20,0), MaxSize numeric(20,0),
            FileId bigint, CreateLSN numeric(25,0), DropLSN numeric(25,0) NULL, UniqueId uniqueidentifier, ReadOnlyLSN numeric(25,0) NULL, ReadWriteLSN numeric(25,0) NULL,
            BackupSizeInBytes bigint, SourceBlockSize int, FileGroupId int, LogGroupGUID uniqueidentifier NULL, DifferentialBaseLSN numeric(25,0) NULL,
            DifferentialBaseGUID uniqueidentifier NULL, IsReadOnly bit, IsPresent bit, TDEThumbprint varbinary(32) NULL, SnapshotUrl nvarchar(360) NULL);
        DECLARE @list nvarchar(max) = N'RESTORE FILELISTONLY FROM DISK = N''' + REPLACE(@p0, N'''', N'''''') + N'''';
        INSERT INTO #files EXEC (@list);
        DECLARE @data nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400)), @log nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(400));
        DECLARE @restore nvarchar(max) = N'RESTORE DATABASE [{Checked(database)}] FROM DISK = N''' + REPLACE(@p0, N'''', N'''''') + N''' WITH CHECKSUM, RECOVERY';
        SELECT @restore += N', MOVE N''' + REPLACE(LogicalName, N'''', N'''''') + N''' TO N''' + CASE Type WHEN 'L' THEN @log ELSE @data END
            + CASE WHEN RIGHT(CASE Type WHEN 'L' THEN @log ELSE @data END, 1) = N'\' THEN N'' ELSE N'\' END
            + N'{Checked(database)}' + CASE WHEN FileId > 2 THEN CAST(FileId AS nvarchar(10)) ELSE N'' END + CASE Type WHEN 'L' THEN N'.ldf' ELSE N'.mdf' END + N'''' FROM #files;
        EXEC (@restore);
        """;

    /// <summary>
    /// Leaves in @print the rows and the content of every table, one line each: two databases with the same lines have the
    /// same data. Large values count with their hash; documents are also compared with the hash stored beside them. The row of
    /// the installation is left out, because the move itself changes it.
    /// </summary>
    public const string FingerprintScript =
        """
        SET NOCOUNT ON;
        DECLARE @tables nvarchar(max), @print nvarchar(max);
        SELECT @tables = STRING_AGG(CAST(CONCAT(N'SELECT N''', name, N''' AS T, CONCAT(COUNT_BIG(*), N'' righe, '', ISNULL(CHECKSUM_AGG(BINARY_CHECKSUM(', columns, N')), 0)) AS V FROM ', name) AS nvarchar(max)), N' UNION ALL ')
        FROM (SELECT CONCAT(QUOTENAME(s.name), N'.', QUOTENAME(t.name)) AS name,
                STRING_AGG(CAST(CASE WHEN c.max_length = -1 THEN CONCAT(N'HASHBYTES(''SHA2_256'', ', QUOTENAME(c.name), N')') ELSE QUOTENAME(c.name) END AS nvarchar(max)), N', ')
                    WITHIN GROUP (ORDER BY c.column_id) AS columns
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.columns c ON c.object_id = t.object_id
            WHERE t.is_ms_shipped = 0 AND NOT (s.name = N'ops' AND t.name = N'Installation') GROUP BY s.name, t.name) list;
        SET @tables = CONCAT(N'SELECT @out = STRING_AGG(CAST(CONCAT(T, N'': '', V) AS nvarchar(max)), NCHAR(10)) WITHIN GROUP (ORDER BY T) FROM (', @tables,
            N' UNION ALL SELECT N''documenti alterati'', CONCAT(COUNT(*), N'''') FROM app.CalibrationDocument WHERE HASHBYTES(''SHA2_256'', Content) <> Sha256) x');
        EXEC sp_executesql @tables, N'@out nvarchar(max) OUTPUT', @print OUTPUT;
        """;

    /// <summary>Property of the database with the fingerprint taken when it was closed for the move.</summary>
    public const string FingerprintProperty = "ToolsInventory.Impronta";

    /// <summary>Property left in the copy by the script that has compared it.</summary>
    public const string ComparedProperty = "ToolsInventory.Confrontato";

    public async Task<IReadOnlyList<string>> FingerprintAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        return (await ScalarAsync<string>(connection, FingerprintScript + Environment.NewLine + "SELECT @print;", cancellationToken)).Split('\n');
    }

    /// <summary>Null when the property is not there.</summary>
    public async Task<string?> ReadPropertyAsync(string name, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        return await ScalarAsync<object?>(connection, "SELECT CAST(value AS nvarchar(max)) FROM sys.extended_properties WHERE class = 0 AND name = @p0", cancellationToken, name) as string;
    }

    /// <summary>When the database was restored, if nobody has worked in it since. Null otherwise, and when it cannot be known.</summary>
    public async Task<DateTime?> UntouchedCopySinceAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        try
        {
            return await ScalarAsync<object?>(connection,
                """
                DECLARE @restored datetime = (SELECT MAX(restore_date) FROM msdb.dbo.restorehistory WHERE destination_database_name = DB_NAME());
                DECLARE @utc datetime2 = DATEADD(minute, DATEDIFF(minute, GETDATE(), GETUTCDATE()), @restored);
                SELECT CASE WHEN EXISTS (SELECT 1 FROM ops.JobRun WHERE StartedAt > @utc) OR EXISTS (SELECT 1 FROM audit.Entry WHERE At > @utc) THEN NULL ELSE @restored END
                """, cancellationToken) as DateTime?;
        }
        catch (SqlException)
        {
            return null; // Without the right to read msdb nothing proves that it is a copy.
        }
    }

    /// <summary>A new identity, no mail, this server active: what is done here never concerns the original (Allegato C.3).</summary>
    public Task BecomeTestCopyAsync(Guid installation, CancellationToken cancellationToken) => ExecuteAsync(
        $"""
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;
        UPDATE app.Setting SET Value = JSON_MODIFY(Value, '$.MailOn', CAST(0 AS bit)) WHERE Section = N'rules';
        UPDATE ops.OutboxMail SET State = {(int)MailState.Suppressed} WHERE State = {(int)MailState.Pending};
        UPDATE ops.Installation SET InstallationId = @p0, IsTestCopy = 1, ActiveHost = @p1, ActivationEpoch = 1, MaintenanceOn = 0, MaintenanceMessage = NULL, RetiredAt = NULL;
        COMMIT;
        """, cancellationToken, installation, Environment.MachineName);

    public async Task<int> ProductVersionAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        return await ScalarAsync<int>(connection, "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)", cancellationToken);
    }

    public async Task<bool> CanCreateLoginsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        return await ScalarAsync<int>(connection, "SELECT ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY LOGIN'), 0)", cancellationToken) == 1;
    }

    public async Task<bool> CanCreateAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        return await ScalarAsync<int>(connection,
            "SELECT ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY LOGIN'), 0) * ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE'), 0)", cancellationToken) == 1;
    }

    /// <summary>Size of the data in MB.</summary>
    public async Task<long> SizeAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        return await ScalarAsync<long>(connection, "SELECT SUM(CAST(size AS bigint)) / 128 FROM sys.database_files", cancellationToken);
    }

    /// <summary>Free MB on the disk of the data of the instance, or null when this account may not know.</summary>
    public async Task<long?> FreeSpaceAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        try
        {
            return await ScalarAsync<object?>(connection, "SELECT available_bytes / 1048576 FROM sys.dm_os_volume_stats(DB_ID('model'), 1)", cancellationToken) as long?;
        }
        catch (SqlException)
        {
            return null;
        }
    }

    /// <summary>The accounts of the server have their roles in the database.</summary>
    public async Task<bool> KnowsAccountsAsync(string web, string jobs, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        return await ScalarAsync<int>(connection,
            """
            SELECT COUNT(*) FROM sys.database_role_members m JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
            JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
            WHERE (r.name = 'ti_web' AND u.sid = SUSER_SID(@p0)) OR (r.name = 'ti_jobs' AND u.sid = SUSER_SID(@p1))
            """, cancellationToken, web, jobs) == 2;
    }

    private static SetupAnswers? SettingsOf(string json)
    {
        try
        {
            return SetupAnswers.Parse(json);
        }
        catch (JsonException)
        {
            return null; // Written by another version: the values are only proposals.
        }
    }

    private static string Checked(string database) => InstallationScript.IsValidDatabaseName(database) ? database : throw new ArgumentException("The database name is not valid.", nameof(database));

    private async Task<int> ExecuteAsync(string statement, CancellationToken cancellationToken, params object[] values)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        return await ExecuteAsync(connection, statement, cancellationToken, values);
    }

    private static async Task<int> ExecuteAsync(SqlConnection connection, string statement, CancellationToken cancellationToken, params object[] values)
    {
        await using var command = Command(connection, statement, values);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(SqlConnection connection, string statement, CancellationToken cancellationToken, params object[] values)
    {
        await using var command = Command(connection, statement, values);
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static SqlCommand Command(SqlConnection connection, string statement, object[] values)
    {
#pragma warning disable CA2100 // Constants of this file and names checked above; the values are parameters.
        var command = new SqlCommand(statement, connection) { CommandTimeout = LongTimeoutSeconds };
#pragma warning restore CA2100
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters.AddWithValue(string.Create(CultureInfo.InvariantCulture, $"@p{i}"), values[i]);
        }

        return command;
    }
}

/// <summary>
/// The scripts for the administrator of SQL Server, when whoever runs Setup has no rights there. Each one can be repeated,
/// and does by itself everything that needs those rights: afterwards Setup only checks.
/// </summary>
public static class DatabaseScripts
{
    public static string StartMaintenance(string database) => On(database,
        $"UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'{InstallationDatabase.MaintenanceMessage}' WHERE MaintenanceOn = 0;");

    /// <param name="database">Name of the database.</param>
    /// <param name="directory">Where to put the copy. Null for the default folder of the instance.</param>
    /// <param name="schema">Changes of the schema, accounts and permissions.</param>
    /// <param name="isBreaking">The version in use will not be able to work with the new schema.</param>
    public static string Update(string database, string? directory, string schema, bool isBreaking) => new StringBuilder()
        .AppendLine("-- Tools Inventory: aggiornamento del database. Ferma le scritture, fa una copia, poi cambia lo schema.")
        .AppendLine("-- Gli utenti vedono la manutenzione finché l'operatore non ha rieseguito Setup.")
        .AppendLine(isBreaking
            ? "-- ATTENZIONE: dopo, la versione in uso non può più lavorare con questo database. Per rinunciare va ripristinata la copia fatta qui."
            : "-- La versione in uso può lavorare anche con il nuovo schema.")
        .Append(StartMaintenance(database))
        .AppendLine(CultureInfo.InvariantCulture, $"DECLARE @p0 nvarchar(400) = {(directory is null ? "CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))" : Quoted(directory.TrimEnd('\\')))};")
        .AppendLine("SET @p0 += CASE WHEN RIGHT(@p0, 1) = N'\\' THEN N'' ELSE N'\\' END + "
            + $"N'{database}-aggiornamento-' + REPLACE(REPLACE(REPLACE(CONVERT(nvarchar(19), GETDATE(), 120), N'-', N''), N':', N''), N' ', N'-') + N'.bak';")
        .AppendLine(InstallationDatabase.BackupScript(database)).AppendLine("PRINT N'Copia in ' + @p0;").AppendLine("GO").Append(schema).ToString();

    public static string MoveSource(string database, string file) => new StringBuilder()
        .AppendLine("-- 1 di 2. Sull'istanza di ORIGINE: chiude il database a ogni scrittura e ne fa una copia. Non modifica i dati.")
        .AppendLine("-- Per rinunciare allo spostamento e riaprire il database:")
        .AppendLine(CultureInfo.InvariantCulture, $"--   UPDATE [{database}].ops.Installation SET RetiredAt = NULL, MaintenanceOn = 0, MaintenanceMessage = NULL;")
        .Append(StartMaintenance(database))
        .AppendLine("UPDATE ops.Installation SET RetiredAt = SYSUTCDATETIME() WHERE RetiredAt IS NULL;").AppendLine("GO")
        .AppendLine(InstallationDatabase.FingerprintScript)
        .Append(Forget(InstallationDatabase.ComparedProperty)).Append(Forget(InstallationDatabase.FingerprintProperty))
        .AppendLine("DECLARE @value nvarchar(3750) = @print;")
        .AppendLine(CultureInfo.InvariantCulture, $"EXEC sys.sp_addextendedproperty N'{InstallationDatabase.FingerprintProperty}', @value;").AppendLine("GO")
        .AppendLine(CultureInfo.InvariantCulture, $"DECLARE @p0 nvarchar(400) = {Quoted(file)};")
        .AppendLine(InstallationDatabase.BackupScript(database)).AppendLine("GO").ToString();

    public static string MoveTarget(string database, string file, string accounts) => new StringBuilder()
        .AppendLine("-- 2 di 2. Sull'istanza di DESTINAZIONE: crea il database dalla copia e gli accessi, poi confronta i dati.")
        .AppendLine("-- Non sostituisce un database esistente. Se si ferma sul confronto, elimina questo database e ripeti i due script.")
        .AppendLine(CultureInfo.InvariantCulture, $"IF DB_ID({Quoted(database)}) IS NULL").AppendLine("BEGIN")
        .AppendLine(CultureInfo.InvariantCulture, $"DECLARE @p0 nvarchar(400) = {Quoted(file)};")
        .AppendLine(InstallationDatabase.CreateFromScript(database)).AppendLine("END;").AppendLine("GO").Append(accounts)
        .Append(On(database,
            $"""
            {InstallationDatabase.FingerprintScript}
            IF @print <> (SELECT CAST(value AS nvarchar(max)) FROM sys.extended_properties WHERE class = 0 AND name = N'{InstallationDatabase.FingerprintProperty}')
                THROW 50001, N'I dati della copia non sono uguali a quelli di origine.', 1;
            {Forget(InstallationDatabase.ComparedProperty)}
            EXEC sys.sp_addextendedproperty N'{InstallationDatabase.ComparedProperty}', N'sì';
            """)).ToString();

    private static string Forget(string property) =>
        $"IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 0 AND name = N'{property}') EXEC sys.sp_dropextendedproperty N'{property}';{Environment.NewLine}";

    private static string Quoted(string value) => $"N'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string On(string database, string statement) => $"USE [{database}];{Environment.NewLine}GO{Environment.NewLine}{statement}{Environment.NewLine}GO{Environment.NewLine}";
}
