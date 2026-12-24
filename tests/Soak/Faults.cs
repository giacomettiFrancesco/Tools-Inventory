using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Data.SqlClient;

namespace ToolsInventory.Soak;

/// <summary>What goes wrong, one thing at a time, only on the database and the processes of this trial.</summary>
internal sealed class Faults(string connectionString, Func<Task<bool>> works, Action<string> say)
{
    private readonly string _database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;

    /// <summary>How long the site has taken to work again after the end of each fault.</summary>
    public List<(string Fault, double Seconds)> Recoveries { get; } = [];

    /// <summary>True while a fault is in progress, or has just ended.</summary>
    public bool Busy { get; private set; }

    public async Task RunAsync(Random random, Func<bool> mayKill, Func<Task> restartSite, Func<Process?> site, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(random.Next(25, 70)), stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var seconds = TimeSpan.FromSeconds(random.Next(3, 20));
            var (name, fault) = random.Next(mayKill() ? 8 : 6) switch
            {
                0 => ("connections cut", (Func<Task>)CutAsync),
                1 => ("database offline", () => StateAsync("OFFLINE", "ONLINE", seconds)),
                2 => ("database read only", () => StateAsync("READ_ONLY", "READ_WRITE", seconds)),
                3 => ("database for one user", () => SingleUserAsync(seconds)),
                4 => ("table of the calibrations locked", () => LockAsync("SELECT TOP (1) 1 FROM app.Calibration WITH (TABLOCKX, HOLDLOCK)", seconds * 2)),
                5 => ("installation row locked", () => LockAsync("SELECT 1 FROM ops.Installation WITH (XLOCK, HOLDLOCK)", seconds)),
                6 => ("site frozen", () => FreezeAsync(site(), seconds)),
                _ => ("site killed", restartSite),
            };
            Busy = true;
            say($"fault: {name}");
            var start = Stopwatch.StartNew();
            try
            {
                await fault();
            }
            catch (Exception error)
            {
                say($"fault not completed: {name}: {error.Message}");
                await RepairAsync();
            }

            var ended = Stopwatch.StartNew();
            while (!await works())
            {
                if (ended.Elapsed > TimeSpan.FromMinutes(3))
                {
                    say($"STILL DOWN three minutes after: {name}");
                    break;
                }

                await Task.Delay(100, CancellationToken.None);
            }

            Recoveries.Add((name, ended.Elapsed.TotalSeconds));
            say(string.Create(CultureInfo.InvariantCulture, $"  over after {start.Elapsed.TotalSeconds:0.0} s, works again {ended.Elapsed.TotalSeconds:0.0} s after its end"));
            Busy = false;
        }
    }

    /// <summary>Whatever the last fault has left behind.</summary>
    public async Task RepairAsync()
    {
        foreach (var statement in (string[])[EverybodyAgain, $"ALTER DATABASE [{_database}] SET ONLINE;", $"ALTER DATABASE [{_database}] SET READ_WRITE WITH ROLLBACK IMMEDIATE;"])
        {
            try
            {
                await MasterAsync(statement);
            }
            catch (SqlException error)
            {
                say($"repair: {error.Message}");
            }
        }
    }

    /// <summary>
    /// The site takes the only place as soon as it is free, and SQL Server does not even let an administrator change the state:
    /// whoever has it is sent away first, until it succeeds.
    /// </summary>
    private string EverybodyAgain =>
        $"""
        SET DEADLOCK_PRIORITY HIGH;
        DECLARE @turn int = 0, @kill nvarchar(max);
        WHILE (SELECT user_access FROM sys.databases WHERE name = N'{_database}') <> 0 AND @turn < 500
        BEGIN
            SELECT @turn += 1, @kill = N'';
            SELECT @kill += N'KILL ' + CAST(session AS nvarchar(10)) + N'; ' FROM (
                SELECT DISTINCT request_session_id AS session FROM sys.dm_tran_locks
                WHERE resource_type = 'DATABASE' AND resource_database_id = DB_ID(N'{_database}') AND request_session_id <> @@SPID) sessions;
            BEGIN TRY EXEC (@kill); END TRY BEGIN CATCH END CATCH;
            BEGIN TRY ALTER DATABASE [{_database}] SET MULTI_USER WITH ROLLBACK IMMEDIATE; END TRY BEGIN CATCH END CATCH;
        END;
        """;

    private Task CutAsync() => MasterAsync(
        $"""
        DECLARE @kill nvarchar(max) = N'';
        SELECT @kill += N'BEGIN TRY KILL ' + CAST(session_id AS nvarchar(10)) + N'; END TRY BEGIN CATCH END CATCH; '
        FROM sys.dm_exec_sessions WHERE database_id = DB_ID(N'{_database}') AND session_id <> @@SPID;
        EXEC (@kill);
        """);

    private async Task StateAsync(string bad, string good, TimeSpan duration)
    {
        await MasterAsync($"ALTER DATABASE [{_database}] SET {bad} WITH ROLLBACK IMMEDIATE;");
        await Task.Delay(duration);
        await MasterAsync($"ALTER DATABASE [{_database}] SET {good} WITH ROLLBACK IMMEDIATE;");
    }

    /// <summary>As somebody who restores or repairs: the only connection allowed is this one.</summary>
    private async Task SingleUserAsync(TimeSpan duration)
    {
        await using var connection = await OpenAsync(_database);
        await ExecuteAsync(connection, $"SET DEADLOCK_PRIORITY HIGH; ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;");
        await Task.Delay(duration);
        await ExecuteAsync(connection, $"SET DEADLOCK_PRIORITY HIGH; ALTER DATABASE [{_database}] SET MULTI_USER;");
    }

    private async Task LockAsync(string statement, TimeSpan duration)
    {
        await using var connection = await OpenAsync(_database);
        await ExecuteAsync(connection, $"BEGIN TRANSACTION; {statement};");
        await Task.Delay(duration);
        await ExecuteAsync(connection, "ROLLBACK;");
    }

    private static async Task FreezeAsync(Process? process, TimeSpan duration)
    {
        if (process is null || NtSuspendProcess(process.Handle) != 0)
        {
            return;
        }

        await Task.Delay(duration);
        _ = NtResumeProcess(process.Handle);
    }

    private async Task MasterAsync(string statement)
    {
        await using var connection = await OpenAsync("master");
        await ExecuteAsync(connection, statement);
    }

    private async Task<SqlConnection> OpenAsync(string database)
    {
        // Its own name, so that it is never confused with those of the site, and outside the pool.
        var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = database, Pooling = false, ApplicationName = "Soak faults" }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(SqlConnection connection, string statement)
    {
        await using var command = new SqlCommand(statement, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSuspendProcess(IntPtr process);

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtResumeProcess(IntPtr process);
}
