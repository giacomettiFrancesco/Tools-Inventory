using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Infrastructure.Persistence;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>A connection that breaks in the very moment in which it is used, as when SQL Server restarts.</summary>
[Trait("Req", "FR-005")]
public class ReadAgainTests
{
    private const string Nobody = "ti-test-read-again";

    private const int NotActiveAnyMore = 6106;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Whoever_reads_does_not_notice()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var master = await OpenMasterAsync(database);
        // Without a second attempt most of these would fail: the driver has no time to notice.
        for (var cut = 0; cut < 25; cut++)
        {
            await using (var before = Site(database))
            {
                Assert.Equal(1, await before.Installations.CountAsync(Token));
            }

            await CutAsync(master);
            await using var after = Site(database);
            Assert.Equal(1, await after.Installations.CountAsync(Token));
        }
    }

    [Fact]
    public async Task Nor_when_it_breaks_in_the_middle_of_the_answer()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var master = await OpenMasterAsync(database);
        await using var db = Site(database);
        var reading = db.Database.SqlQueryRaw<int>("WAITFOR DELAY '00:00:01'; SELECT 7 AS Value").ToListAsync(Token);
        await Task.Delay(300, Token);
        await CutAsync(master);
        Assert.Equal([7], await reading);
    }

    [Fact]
    public async Task Nothing_is_repeated_where_the_first_part_would_be_lost()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var master = await OpenMasterAsync(database);
        await using (var writing = Site(database))
        {
            await writing.Database.BeginTransactionAsync(Token);
            await writing.Database.ExecuteSqlAsync($"UPDATE ops.Installation SET MaintenanceOn = 1;", Token);
            await CutAsync(master);
            await Assert.ThrowsAnyAsync<Exception>(() => writing.Installations.CountAsync(Token));
        }

        await using var look = database.NewContext();
        Assert.False(await look.Installations.Select(i => i.MaintenanceOn).SingleAsync(Token));

        // For example with a lock that belongs to the session.
        await using var held = Site(database);
        Assert.True(held.Database.CreateExecutionStrategy().RetriesOnFailure);
        await held.Database.OpenConnectionAsync(Token);
        Assert.False(held.Database.CreateExecutionStrategy().RetriesOnFailure);
    }

    [Fact]
    public async Task Nor_when_the_driver_has_tried_in_vain_to_connect_again()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var db = Site(database);
        var attempts = 0;
        var read = await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                if (++attempts > 1)
                {
                    return 7;
                }

                await db.Database.OpenConnectionAsync(token);
                await db.Database.CloseConnectionAsync();
                await Task.Delay(TimeSpan.FromSeconds(6), token); // It waits between one attempt and the next.
                await using var closed = new SqlConnection(database.ConnectionString);
                await using var command = new SqlCommand("SELECT 1", closed);
                await command.ExecuteReaderAsync(token); // What the driver says of a connection that has just been closed.
                return 0;
            },
            Token);
        Assert.Equal((7, 2), (read, attempts));
    }

    /// <summary>
    /// The driver ends it a moment later, on another thread: the same object, opened again, would be closed by that late end. Seen on
    /// Linux, one time out of seventy.
    /// </summary>
    [Fact]
    public async Task The_next_attempt_never_uses_the_connection_that_has_died()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var db = Site(database);
        var used = new List<System.Data.Common.DbConnection>();
        var read = await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                used.Add(db.Database.GetDbConnection());
                await db.Database.OpenConnectionAsync(token);
                if (used.Count == 1)
                {
                    await using var closed = new SqlConnection(database.ConnectionString);
                    await using var command = new SqlCommand("SELECT 1", closed);
                    await command.ExecuteReaderAsync(token); // Nobody has closed the other one.
                }

                await used[0].CloseAsync(); // The late end.
                return await db.Installations.CountAsync(token);
            },
            Token);
        Assert.Equal((1, 2), (read, used.Count));
        Assert.NotSame(used[0], used[1]);
        await db.Database.CloseConnectionAsync();
        Assert.Equal(1, await db.Installations.CountAsync(Token)); // The context goes on as before.
    }
    /// <summary>The driver uses the same exception: with everything busy, asking again would only make it worse.</summary>
    [Fact]
    public async Task Who_has_waited_for_a_free_connection_does_not_wait_again()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var busy = Site(database, waitSeconds: 3, connections: 1);
        await busy.Database.OpenConnectionAsync(Token);
        await using var db = Site(database, waitSeconds: 3, connections: 1);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Installations.CountAsync(Token));
        Assert.InRange(watch.Elapsed.TotalSeconds, 2, 5.5);
    }

    private static InventoryDbContext Site(InventoryDatabase database, int waitSeconds = 15, int connections = 100) =>
        new(InventoryDbContext.OptionsFor(
            new SqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = Nobody, ConnectTimeout = waitSeconds, MaxPoolSize = connections }.ConnectionString, readsAgain: true));

    private static async Task<SqlConnection> OpenMasterAsync(InventoryDatabase database)
    {
        var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    /// <summary>Only the sessions of these tests, in this database.</summary>
    private static async Task CutAsync(SqlConnection connection)
    {
        await using var find = new SqlCommand("SELECT session_id FROM sys.dm_exec_sessions WHERE program_name = @name AND database_id = DB_ID()", connection);
        find.Parameters.AddWithValue("@name", Nobody);
        var sessions = new List<short>();
        await using (var reader = await find.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                sessions.Add(reader.GetInt16(0));
            }
        }

        Assert.NotEmpty(sessions);
        foreach (var session in sessions)
        {
#pragma warning disable CA2100 // A number.
            await using var kill = new SqlCommand(string.Create(CultureInfo.InvariantCulture, $"KILL {session}"), connection);
#pragma warning restore CA2100
            try
            {
                await kill.ExecuteNonQueryAsync(Token);
            }
            catch (SqlException error) when (error.Number == NotActiveAnyMore)
            {
                // It has ended by itself since the list was read: it is cut all the same.
            }
        }
    }
}
