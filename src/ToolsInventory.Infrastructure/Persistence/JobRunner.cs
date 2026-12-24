using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;

namespace ToolsInventory.Infrastructure.Persistence;

public enum JobOutcome
{
    Completed = 1,

    /// <summary>Another run is in progress: not an error.</summary>
    AlreadyRunning,

    /// <summary>Maintenance, or this server is not the active one: not an error.</summary>
    NotAllowed,
}

/// <summary>
/// Runs a scheduled command once at a time and records start, end and result (brief §4, resilience).
/// </summary>
public sealed class JobRunner(InventoryDbContext db, ServerIdentity server, TimeProvider time)
{
    public async Task<JobOutcome> RunAsync(string command, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        // The application lock belongs to the session, so the connection stays open for the whole run.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            if (!await TryLockAsync(cancellationToken))
            {
                return JobOutcome.AlreadyRunning;
            }

            return await RecordAsync(command, work, cancellationToken);
        }
        finally
        {
            // Closing the connection would only return it to the pool, still holding the lock.
            await db.Database.ExecuteSqlRawAsync(
                "IF APPLOCK_MODE('public', 'ToolsInventory.Jobs', 'Session') <> 'NoLock' EXEC sp_releaseapplock 'ToolsInventory.Jobs', 'Session';",
                CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>A part of a run that is due once a day, recorded with its own name. To be called during a run.</summary>
    public async Task<bool> OnceADayAsync(string command, DateOnly today, TimeZoneInfo zone, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        var start = TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(default), zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(today.AddDays(1).ToDateTime(default), zone);
        // Not "from today on": a run made while the clock was ahead would leave the work undone until that day.
        if (await db.JobRuns.AnyAsync(r => r.Command == command && r.Succeeded == true && r.StartedAt >= start && r.StartedAt < end, cancellationToken))
        {
            return false;
        }

        await RecordAsync(command, work, cancellationToken);
        return true;
    }

    private async Task<JobOutcome> RecordAsync(string command, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        int id;
        try
        {
            id = await StartAsync(command, cancellationToken);
        }
        catch (WriteRefusedException)
        {
            return JobOutcome.NotAllowed;
        }

        var succeeded = false;
        try
        {
            await work(cancellationToken);
            succeeded = true;
        }
        finally
        {
            // Recorded also when the work was cancelled.
            var now = time.GetUtcNow().UtcDateTime;
            await db.Database.ExecuteSqlAsync(
                $"UPDATE ops.JobRun SET EndedAt = {now}, Succeeded = {succeeded} WHERE Id = {id};", CancellationToken.None);
        }

        return JobOutcome.Completed;
    }

    private async Task<bool> TryLockAsync(CancellationToken cancellationToken)
    {
        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await db.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock 'ToolsInventory.Jobs', 'Exclusive', 'Session', 0;", [result], cancellationToken);
        return (int)result.Value >= 0;
    }

    private async Task<int> StartAsync(string command, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await WriteGuard.EnterAsync(db, server, allowedDuringMaintenance: false, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        var id = await db.Database.SqlQuery<int>($"SELECT CAST(NEXT VALUE FOR app.Ids AS int) AS Value").ToListAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $$"""
            INSERT INTO ops.JobRun (Id, Command, StartedAt, Counters)
            VALUES ({{id[0]}}, {{command}}, {{now}}, CONCAT(N'{"signIn":"', CAST(CONNECTIONPROPERTY('auth_scheme') AS nvarchar(40)), N'"}'));
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return id[0];
    }
}
