using System.Net;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Tests.Integration;
using ToolsInventory.Web.Errors;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>What whoever runs the server relies on: monitoring, limits, maintenance, a full database.</summary>
public class OperationHttpTests
{
    private const string Lists =
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task The_monitoring_knows_when_the_jobs_have_stopped()
    {
        await using var site = await Site.StartAsync();
        Assert.Equal(503, await HealthAsync(site, "jobs"));

        await using var db = site.Database.NewContext();
        foreach (var (command, succeeded, minutes, expected) in ((string, bool, int, int)[])[("run", true, 121, 503), ("run", false, 1, 503), ("reminders", true, 1, 503), ("run", true, -600, 503), ("run", true, 118, 200)])
        {
            var ended = DateTime.UtcNow.AddMinutes(-minutes);
            await db.Database.ExecuteSqlAsync($"INSERT INTO ops.JobRun (Id, Command, StartedAt, EndedAt, Succeeded) SELECT COUNT(*) + 1, {command}, {ended}, {ended}, {succeeded} FROM ops.JobRun", Token);
            Assert.Equal(expected, await HealthAsync(site, "jobs"));
        }

        Assert.Equal(200, await HealthAsync(site, "space"));
    }

    [Theory]
    [Trait("Req", "FR-063")]
    [InlineData(4, 15, 7_168, false)]
    [InlineData(4, 16, 7_169, true)]
    [InlineData(4, 17, 35_840, false)] // From 2025 on Express has 50 GB.
    [InlineData(4, 17, 35_841, true)]
    [InlineData(3, 15, 500_000, false)]
    public void Only_express_can_run_out_of_space(int edition, int version, int used, bool runningOut) =>
        Assert.Equal(runningOut, new DatabaseSpace(used, DatabaseSpace.LimitOf(edition, version)).IsRunningOut);

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task Empty_room_inside_the_files_is_still_free()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            DECLARE @larger nvarchar(400);
            SELECT @larger = CONCAT(N'ALTER DATABASE CURRENT MODIFY FILE (NAME = ', QUOTENAME(name), N', SIZE = 300MB);') FROM sys.database_files WHERE type = 0;
            EXEC (@larger);
            CREATE USER test_web WITHOUT LOGIN; ALTER ROLE ti_web ADD MEMBER test_web;
            CREATE USER test_jobs WITHOUT LOGIN; ALTER ROLE ti_jobs ADD MEMBER test_jobs;
            """, Token);
        await db.Database.OpenConnectionAsync(Token);
        foreach (var impersonate in (string[])["EXECUTE AS USER = 'test_web';", "EXECUTE AS USER = 'test_jobs';"])
        {
            await db.Database.ExecuteSqlRawAsync(impersonate, Token);
            Assert.InRange((await DatabaseSpace.ReadAsync(db, Token)).UsedMb, 1, 100);
            await db.Database.ExecuteSqlRawAsync("REVERT;", Token);
        }
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public async Task A_request_lasts_at_most_a_minute()
    {
        await using var site = await Site.StartAsync();
        Assert.Equal(TimeSpan.FromSeconds(60), site.App.Services.GetRequiredService<IOptions<RequestTimeoutOptions>>().Value.DefaultPolicy?.Timeout);
    }

    [Fact]
    [Trait("Req", "NFR-07")]
    public async Task A_full_database_is_not_reported_as_one_that_does_not_answer()
    {
        await using var site = await Site.StartAsync();
        await using var db = site.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            DECLARE @limit nvarchar(400);
            SELECT @limit = CONCAT(N'ALTER DATABASE CURRENT MODIFY FILE (NAME = ', QUOTENAME(name), N', FILEGROWTH = 1MB); ALTER DATABASE CURRENT MODIFY FILE (NAME = ', QUOTENAME(name), N', MAXSIZE = ', size / 128 + 1, N'MB);') FROM sys.database_files WHERE type = 0;
            EXEC (@limit);
            """, Token);
        var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(
            "SELECT TOP 20000 CAST(REPLICATE('x', 4000) AS char(4000)) AS Filler INTO dbo.Filler FROM sys.all_objects a CROSS JOIN sys.all_objects b;", Token));

        var status = ErrorMapping.StatusCodeFor(new InvalidOperationException("Saving.", error));
        Assert.Equal((507, "Spazio esaurito"), (status, ErrorMapping.Describe(status, error).Title));
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/strumenti")).Status);
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task Maintenance_changed_twice_at_the_same_moment_is_not_an_error()
    {
        await using var site = await Site.StartAsync();
        for (var turn = 0; turn < 10; turn++)
        {
            var on = turn % 2 == 0 ? "true" : "false";
            var replies = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => site.PostAsync("amministratore", "/admin/manutenzione", ("on", on))));
            Assert.All(replies, r => Assert.Equal(HttpStatusCode.Redirect, r.Status));
        }
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task Maintenance_started_outside_the_site_is_seen_within_seconds()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        var time = new Stopwatch();
        using var monitor = new InstallationMonitor(
            new MonitorOptions(database.ConnectionString, "S-1-5-32-544", InventoryDatabase.Server), time, NullLogger<InstallationMonitor>.Instance);
        Assert.False((await monitor.GetAsync(Token)).MaintenanceOn);
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET MaintenanceOn = 1;", Token);

        time.Seconds = 9;
        Assert.False((await monitor.GetAsync(Token)).MaintenanceOn); // Not asked at every request.
        time.Seconds = 11;
        Assert.True((await monitor.GetAsync(Token)).MaintenanceOn);
    }

    [Fact]
    [Trait("Req", "FR-030")]
    public async Task A_month_of_the_schedule_ends_with_its_last_day()
    {
        await using var site = await Site.StartAsync(Lists +
            """
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition, FirstDueDate)
            VALUES (1, N'PRIMA', N'x', 1, 1, 1, 1, 12, 1, '2031-04-30'), (2, N'INIZIO', N'x', 1, 1, 1, 1, 12, 1, '2031-05-01'),
                (3, N'FINE', N'x', 1, 1, 1, 1, 12, 1, '2031-05-31'), (4, N'DOPO', N'x', 1, 1, 1, 1, 12, 1, '2031-06-01');
            """);
        var page = await site.GetAsync("lettore", "/scadenziario?mese=2031-05");
        Assert.All(["INIZIO", "FINE"], code => Assert.Contains($">{code}<", page.RawBody, StringComparison.Ordinal));
        Assert.All(["PRIMA", "DOPO"], code => Assert.DoesNotContain($">{code}<", page.RawBody, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-04")]
    public async Task The_history_counts_in_the_rows_of_a_pdf()
    {
        await using var site = await Site.StartAsync(Lists +
            """
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition) VALUES (1, N'CAL-1', N'x', 1, 1, 1, 1, 12, 1);
            INSERT INTO app.Calibration (Id, InstrumentId, Date, InTolerance, Suitable, Origin, CreatedAt)
            SELECT n, 1, '2026-01-01', 1, 1, 2, SYSUTCDATETIME() FROM (SELECT TOP 2000 ROW_NUMBER() OVER (ORDER BY a.object_id) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) x;
            """);
        var refused = await site.PostAsync("lettore", "/export/genera", ("formato", "Pdf"), ("contenuto", "InstrumentsAndHistory"));
        Assert.Contains("al massimo 2.000 righe, qui sono 2.001", refused.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync("lettore", "/export/genera", ("formato", "Pdf"), ("contenuto", "Instruments"))).Status);
    }

    private static async Task<int> HealthAsync(Site site, string name) => (await site.App.GetTestServer().SendAsync(c =>
    {
        c.Request.Path = $"/health/{name}";
        c.Connection.RemoteIpAddress = IPAddress.Loopback;
    }, Token)).Response.StatusCode;

    /// <summary>Seconds that pass only when the test says so.</summary>
    private sealed class Stopwatch : TimeProvider
    {
        public int Seconds { get; set; }

        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => Seconds;
    }
}
