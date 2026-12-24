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

    private static InventoryDbContext Site(InventoryDatabase database) =>
        new(InventoryDbContext.OptionsFor(new SqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = Nobody }.ConnectionString, readsAgain: true));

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
            await kill.ExecuteNonQueryAsync(Token);
        }
    }
}
