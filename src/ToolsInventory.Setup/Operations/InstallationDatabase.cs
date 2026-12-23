using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Setup.Operations;

/// <summary>What the database says about the installation it belongs to.</summary>
/// <param name="InstallationId">Identifier.</param>
/// <param name="IsTestCopy">A test environment.</param>
/// <param name="ActiveHost">The server that may write.</param>
/// <param name="Epoch">Grows at every activation.</param>
/// <param name="MaintenanceOn">Nobody writes.</param>
/// <param name="MaintenanceMessage">Its reason.</param>
/// <param name="RetiredAt">Moved elsewhere: no server may use it again.</param>
/// <param name="Settings">The answers of the server that was installed last, to propose them to another one.</param>
/// <param name="Applied">Migrations of the schema.</param>
public sealed record InstallationFacts(
    Guid InstallationId, bool IsTestCopy, string ActiveHost, int Epoch, bool MaintenanceOn, string? MaintenanceMessage, DateTime? RetiredAt, SetupAnswers? Settings,
    IReadOnlyList<string> Applied);

public sealed record DatabaseRights(bool Owner, bool Backup, bool Maintain);

/// <summary>
/// What Setup does in the database of an installation, with the identity of whoever runs it. It never deletes a database,
/// and only <see cref="RestoreAsync"/> replaces data: with the copy made a moment before, while nobody could write.
/// </summary>
public sealed class InstallationDatabase(SqlTarget target, bool trustCertificate)
{
    /// <summary>Shown to the users. It also tells the maintenance started by Setup from that of an administrator.</summary>
    public const string MaintenanceMessage = "Intervento sul server in corso. Riprova tra qualche minuto.";
    private const int LongTimeoutSeconds = 3 * 60 * 60;

    public SqlTarget Target { get; } = target;

    public async Task<SqlConnection> OpenAsync(bool master, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(
            new SqlConnectionStringBuilder(InstallationFiles.ConnectionString(master ? Target with { Database = "master" } : Target, trustCertificate))
            {
                Pooling = false,
                ConnectTimeout = 10,
            }.ConnectionString);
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
            SELECT InstallationId, IsTestCopy, ActiveHost, ActivationEpoch, MaintenanceOn, MaintenanceMessage, RetiredAt, {settings},
                (SELECT STRING_AGG(CAST(MigrationId AS nvarchar(max)), ',') FROM ops.MigrationHistory) FROM ops.Installation
            """, connection);
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return !await reader.ReadAsync(cancellationToken) ? null : new InstallationFacts(
            reader.GetGuid(0), reader.GetBoolean(1), reader.GetString(2), reader.GetInt32(3), reader.GetBoolean(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetDateTime(6), reader.IsDBNull(7) ? null : SettingsOf(reader.GetString(7)), reader.IsDBNull(8) ? [] : reader.GetString(8).Split(','));
    }

    public async Task<DatabaseRights> RightsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        var owner = await ScalarAsync<int>(connection, "SELECT ISNULL(IS_ROLEMEMBER('db_owner'), 0)", cancellationToken) == 1;
        return new DatabaseRights(
            owner,
            await ScalarAsync<int>(connection, "SELECT ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'BACKUP DATABASE'), 0)", cancellationToken) == 1,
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

    public Task RetireAsync(bool retired, CancellationToken cancellationToken) => ExecuteAsync(
        "UPDATE ops.Installation SET RetiredAt = CASE WHEN @p0 = 1 THEN SYSUTCDATETIME() END", cancellationToken, retired);

    public Task SaveSettingsAsync(SetupAnswers answers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return ExecuteAsync("UPDATE ops.Installation SET ServerSettings = @p0", cancellationToken, answers.ToJson());
    }

    /// <summary>Runs one of the scripts of Setup, which choose their database by themselves.</summary>
    public async Task RunAsync(string script, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        await InstallationScript.RunAsync(connection, script, cancellationToken);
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
        BACKUP DATABASE [{Checked(database)}] TO DISK = @p0 WITH COPY_ONLY, CHECKSUM, NOINIT;
        RESTORE VERIFYONLY FROM DISK = @p0 WITH CHECKSUM;
        """;

    /// <summary>Puts back the copy made before an update that must be undone.</summary>
    public async Task RestoreAsync(string file, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: true, cancellationToken);
        var name = Checked(Target.Database);
        await ExecuteAsync(connection, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;", cancellationToken);
        try
        {
            await ExecuteAsync(connection, $"RESTORE DATABASE [{name}] FROM DISK = @p0 WITH REPLACE, CHECKSUM, RECOVERY;", cancellationToken, file);
        }
        finally
        {
            await ExecuteAsync(connection, $"IF DATABASEPROPERTYEX(N'{name}', 'Status') = 'ONLINE' ALTER DATABASE [{name}] SET MULTI_USER;", CancellationToken.None);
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
    /// Rows and content of every table, as one line each: two databases with the same lines have the same data. Large values
    /// count with their hash. Documents are also compared with the hash stored beside them.
    /// </summary>
    public async Task<IReadOnlyList<string>> FingerprintAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(master: false, cancellationToken);
        var tables = new List<(string Name, string Columns)>();
        await using (var command = new SqlCommand(
            """
            SELECT CONCAT(QUOTENAME(s.name), '.', QUOTENAME(t.name)),
                STRING_AGG(CAST(CASE WHEN c.max_length = -1 THEN CONCAT('HASHBYTES(''SHA2_256'', ', QUOTENAME(c.name), ')') ELSE QUOTENAME(c.name) END AS nvarchar(max)), ', ')
                    WITHIN GROUP (ORDER BY c.column_id)
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.columns c ON c.object_id = t.object_id
            WHERE t.is_ms_shipped = 0 GROUP BY s.name, t.name ORDER BY 1
            """, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                tables.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var lines = new List<string>();
        foreach (var (name, columns) in tables)
        {
            lines.Add($"{name}: {await ScalarAsync<string>(connection, $"SELECT CONCAT(COUNT_BIG(*), ' righe, ', ISNULL(CHECKSUM_AGG(BINARY_CHECKSUM({columns})), 0)) FROM {name}", cancellationToken)}");
        }

        lines.Add($"documenti alterati: {await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM app.CalibrationDocument WHERE HASHBYTES('SHA2_256', Content) <> Sha256", cancellationToken)}");
        return lines;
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

/// <summary>The scripts for the administrator of SQL Server, when whoever runs Setup has no rights there.</summary>
public static class DatabaseScripts
{
    public static string StartMaintenance(string database) => With(database,
        $"UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'{InstallationDatabase.MaintenanceMessage}' WHERE MaintenanceOn = 0;");

    public static string MoveSource(string database, string file) => new StringBuilder()
        .AppendLine("-- 1 di 2. Sull'istanza di ORIGINE: ferma le scritture e crea la copia. Non modifica i dati.")
        .Append(StartMaintenance(database))
        .AppendLine(CultureInfo.InvariantCulture, $"DECLARE @p0 nvarchar(400) = N'{file.Replace("'", "''", StringComparison.Ordinal)}';")
        .AppendLine(InstallationDatabase.BackupScript(database)).AppendLine("GO").ToString();

    public static string MoveTarget(string database, string file, string accounts) => new StringBuilder()
        .AppendLine("-- 2 di 2. Sull'istanza di DESTINAZIONE: crea il database dalla copia e gli accessi. Non sostituisce un database esistente.")
        .AppendLine(CultureInfo.InvariantCulture, $"DECLARE @p0 nvarchar(400) = N'{file.Replace("'", "''", StringComparison.Ordinal)}';")
        .AppendLine(InstallationDatabase.CreateFromScript(database)).AppendLine("GO").Append(accounts).ToString();

    private static string With(string database, string statement) => $"USE [{database}];{Environment.NewLine}GO{Environment.NewLine}{statement}{Environment.NewLine}GO{Environment.NewLine}";
}
