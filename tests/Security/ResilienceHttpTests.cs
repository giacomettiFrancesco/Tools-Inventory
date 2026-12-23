using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>The database that goes away for a moment, seen by who is working.</summary>
public class ResilienceHttpTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-005")]
    public async Task When_every_connection_is_cut_whoever_opens_a_page_does_not_notice()
    {
        await using var site = await Site.StartAsync("SELECT 1;");
        foreach (var page in (string[])["/strumenti", "/", "/scadenziario", "/export"])
        {
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", page)).Status);
            await CutConnectionsAsync(site);
            Assert.Equal((page, HttpStatusCode.OK), (page, (await site.GetAsync("lettore", page)).Status));
        }
    }

    [Fact]
    [Trait("Req", "FR-005")]
    public async Task While_the_database_is_away_the_page_says_so_and_then_works_again()
    {
        await using var site = await Site.StartAsync("SELECT 1;");
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/strumenti")).Status);
        await SetAsync(site, "OFFLINE");
        for (var visit = 0; visit < 4; visit++)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await site.GetAsync("lettore", "/strumenti")).Status);
        }

        await SetAsync(site, "ONLINE");
        // At once, however many times it has failed.
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/strumenti")).Status);
    }

    /// <summary>As a restart of SQL Server does: the connections kept ready are broken, and nobody has told the site.</summary>
    private static async Task CutConnectionsAsync(Site site)
    {
        await using var connection = await OpenMasterAsync(site);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            DECLARE @kill nvarchar(max) = N'';
            SELECT @kill += N'KILL ' + CAST(session_id AS nvarchar(10)) + N';' FROM sys.dm_exec_sessions WHERE database_id = DB_ID(@database) AND session_id <> @@SPID;
            EXEC (@kill);
            """;
        command.Parameters.AddWithValue("@database", NameOf(site));
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task SetAsync(Site site, string state)
    {
        await using var connection = await OpenMasterAsync(site);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Both texts come from this file and from the name made by the tests.
        command.CommandText = $"ALTER DATABASE [{NameOf(site)}] SET {state} WITH ROLLBACK IMMEDIATE;";
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token);
    }

    private static string NameOf(Site site) => new SqlConnectionStringBuilder(site.Database.ConnectionString).InitialCatalog;

    private static async Task<SqlConnection> OpenMasterAsync(Site site)
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(site.Database.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        await connection.OpenAsync(Token);
        return connection;
    }
}
