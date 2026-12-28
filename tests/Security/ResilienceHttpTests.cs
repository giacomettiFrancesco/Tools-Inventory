using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Web.Security;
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
        // Soon, however many times it has failed.
        var watch = Stopwatch.StartNew();
        while ((await site.GetAsync("lettore", "/strumenti")).Status != HttpStatusCode.OK)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The site still says that the database is away.");
            await Task.Delay(200, Token);
        }
    }

    [Fact]
    [Trait("Req", "FR-005")]
    public async Task With_sql_server_stopped_a_page_is_refused_without_asking_the_database()
    {
        // Otherwise the time-outs of many people together would add up: the driver opens its connections one after the other.
        var opened = new List<string>();
        var middleware = new AvailabilityMiddleware(context => { opened.Add(context.Request.Path); return Task.CompletedTask; }, new Away());
        await Assert.ThrowsAsync<DatabaseUnavailableException>(() => middleware.InvokeAsync(Request("/strumenti", AppRole.Reader)));
        await Assert.ThrowsAsync<DatabaseUnavailableException>(() => middleware.InvokeAsync(Request("/", AppRole.Operator)));
        Assert.Empty(opened);

        // Whoever has to repair it gets in.
        await middleware.InvokeAsync(Request("/", AppRole.Administrator));
        await middleware.InvokeAsync(Request("/admin/connessione", AppRole.Administrator));
        await middleware.InvokeAsync(Request("/health/live", AppRole.Reader));
        Assert.Equal(["/", "/admin/connessione", "/health/live"], opened);

        static HttpContext Request(string path, AppRole role)
        {
            var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(AppClaims.Role, role.ToString())], "test")) };
            context.Request.Path = path;
            return context;
        }
    }

    /// <summary>What the monitor says when the database, known until a moment ago, no longer answers.</summary>
    private sealed class Away : IInstallationMonitor
    {
        public Task<InstallationStatus> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new InstallationStatus(
            false, true, false, null, new RoleMap(new Dictionary<AppRole, string> { [AppRole.Administrator] = "S-1-5-32-544" })));

        public void Invalidate()
        {
        }
    }

    /// <summary>As a restart of SQL Server does: the connections kept ready are broken, and nobody has told the site.</summary>
    private static async Task CutConnectionsAsync(Site site)
    {
        await using var connection = await OpenMasterAsync(site);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            DECLARE @kill nvarchar(max) = N'';
            -- 6106: it has ended by itself in the meantime.
            SELECT @kill += N'BEGIN TRY KILL ' + CAST(session_id AS nvarchar(10)) + N'; END TRY BEGIN CATCH IF ERROR_NUMBER() <> 6106 THROW; END CATCH; ' FROM sys.dm_exec_sessions WHERE database_id = DB_ID(@database) AND session_id <> @@SPID AND is_user_process = 1;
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
