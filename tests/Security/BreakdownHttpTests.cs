using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Tests.Integration;
using ToolsInventory.Web.Errors;
using ToolsInventory.Web.Security;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>What happens when something breaks at the wrong moment, and people are working.</summary>
[Trait("Req", "NFR-06")]
public class BreakdownHttpTests
{
    private const string Instrument =
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition) VALUES (1, N'CAL-1', N'x', 1, 1, 1, 1, 12, 1);
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("empty")] // As a power cut leaves a file that Windows had not yet written.
    [InlineData("half")]
    [InlineData("held")]
    public async Task A_key_that_cannot_be_read_does_not_close_the_pages_with_a_form(string fault)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The keys are in files, with the encryption of Windows, only there.");
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        var folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;
        try
        {
            await using (var before = Host())
            {
                await before.StartAsync(Token);
                await Forgery.IssueAsync(before.Services, "gestore");
            }

            var key = Assert.Single(Directory.GetFiles(folder));
            var text = await File.ReadAllTextAsync(key, Token);
            await File.WriteAllTextAsync(key, fault switch { "empty" => "", "half" => text[..(text.Length / 2)], _ => text }, Token);
            await using var held = fault == "held" ? new FileStream(key, FileMode.Open, FileAccess.Read, FileShare.None) : null;

            await using var app = Host();
            await app.StartAsync(Token);
            foreach (var (user, page) in ((string, string)[])[("gestore", "/elenchi/reparti"), ("amministratore", "/admin/connessione")])
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, page);
                request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
                using var response = await app.GetTestClient().SendAsync(request, Token);
                Assert.Equal((page, HttpStatusCode.OK), (page, response.StatusCode));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        WebApplication Host() => DevHost.Build(
            ["--environment", "Development", "--ConnectionStrings:Inventory", database.ConnectionString, "--Keys:Directory", folder], b => b.WebHost.UseTestServer());
    }

    [Fact]
    public async Task Whoever_closes_the_browser_does_not_close_the_site_for_the_others()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        using var monitor = new InstallationMonitor(
            new MonitorOptions(database.ConnectionString, "S-1-5-32-544", InventoryDatabase.Server), TimeProvider.System, NullLogger<InstallationMonitor>.Instance);
        Assert.True((await monitor.GetAsync(Token)).DatabaseAvailable);
        monitor.Invalidate();
        await using var other = await OpenAsync(database.ConnectionString);
        // The reading waits for a moment, long enough to be given up.
        await ExecuteAsync(other, "BEGIN TRANSACTION; ALTER TABLE ops.Installation ADD Spare int NULL;");
        using var browser = new CancellationTokenSource(300);
        var closed = Record.ExceptionAsync(() => monitor.GetAsync(browser.Token));
        await Task.Delay(800, Token);
        await ExecuteAsync(other, "ROLLBACK;");
        await closed;
        Assert.True((await monitor.GetAsync(Token)).DatabaseAvailable);
    }

    [Fact]
    public async Task While_the_database_is_read_only_people_look_and_know_that_nothing_is_saved()
    {
        await using var site = await Site.StartAsync(Instrument);
        await site.ExecuteAsync("ALTER DATABASE CURRENT SET READ_ONLY WITH ROLLBACK IMMEDIATE;");
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/strumenti/1")).Status);
        var refused = await site.PostAsync("gestore", "/elenchi/reparti", ("name", "Nuovo"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.Status);
        Assert.Contains("si può solo consultare: non è stato salvato nulla", refused.Body, StringComparison.Ordinal);
        await site.ExecuteAsync("ALTER DATABASE CURRENT SET READ_WRITE WITH ROLLBACK IMMEDIATE;");
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/elenchi/reparti", ("name", "Nuovo"))).Status);
    }

    [Fact]
    public async Task Without_a_free_connection_and_after_a_deadlock_people_are_told_to_try_again()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        var single = new SqlConnectionStringBuilder(database.ConnectionString) { MaxPoolSize = 1, ConnectTimeout = 1 }.ConnectionString;
        await using var first = new InventoryDbContext(InventoryDbContext.OptionsFor(single));
        await using var second = new InventoryDbContext(InventoryDbContext.OptionsFor(single));
        await first.Database.OpenConnectionAsync(Token);
        AssertTryAgain(await Assert.ThrowsAsync<InvalidOperationException>(() => second.Installations.ToListAsync(Token)));

        await using var one = await OpenAsync(database.ConnectionString);
        await using var two = await OpenAsync(database.ConnectionString);
        await ExecuteAsync(one, "SET DEADLOCK_PRIORITY LOW; BEGIN TRANSACTION; UPDATE ops.Installation SET MaintenanceOn = 0;");
        await ExecuteAsync(two, "BEGIN TRANSACTION; UPDATE app.RoleMapping SET GroupName = GroupName;");
        var waiting = ExecuteAsync(two, "UPDATE ops.Installation SET MaintenanceOn = 0; ROLLBACK;");
        AssertTryAgain(await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(one, "UPDATE app.RoleMapping SET GroupName = GroupName;")));
        await waiting;

        static void AssertTryAgain(Exception error)
        {
            var status = ErrorMapping.StatusCodeFor(new DbUpdateException("Saving.", error));
            Assert.Equal((503, "Servizio non disponibile"), (status, ErrorMapping.Describe(status, error).Title));
        }
    }

    [Fact]
    [Trait("Req", "SEC-10")]
    public async Task With_the_event_log_of_windows_full_or_stopped_the_work_goes_on()
    {
        await using var site = await Site.StartAsync(Instrument +
            "INSERT INTO app.Calibration (Id, InstrumentId, Date, InTolerance, Suitable, Origin, CreatedAt) VALUES (7, 1, '2026-01-01', 1, 1, 2, SYSUTCDATETIME());",
            services: s => s.AddSingleton<ILoggerProvider, FullLog>());
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("lettore", "/admin")).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/tarature/7/annulla", ("reason", "Prova"))).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/manutenzione", ("on", "true"))).Status);
        Assert.Equal(3, site.Events.Count); // The log of the site has all of them.
    }

    /// <summary>As the one of Windows does when it cannot write.</summary>
    private sealed class FullLog : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => categoryName == SecurityEvents.Category ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            throw new System.ComponentModel.Win32Exception(1502, "The event log file is full.");

        public void Dispose()
        {
        }
    }

    /// <summary>The worst moment: the calibration is saved, and whoever has sent it does not know.</summary>
    [Theory]
    [Trait("Req", "FR-020")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_the_answer_to_a_commit_is_lost_the_same_form_sent_again_makes_one_calibration(bool saved)
    {
        var fault = new LostAnswer(saved);
        await using var site = await Site.StartAsync(Instrument, services: s => s.ConfigureDbContext<InventoryDbContext>(o => o.AddInterceptors(fault)));
        var page = await site.GetAsync("operatore", "/strumenti/1/taratura");
        var number = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"Number\" value=\"([0-9]+)\"").Groups[1].Value;
        var request = Guid.NewGuid();
        byte[] pdf = [.. "%PDF-1.7\n"u8, .. RandomNumberGenerator.GetBytes(100_000)];

        // The first commit keeps the number, the second one is the calibration.
        fault.After = 2;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync()).Status);
        await using var db = site.Database.NewContext();
        Assert.Equal(saved ? 1 : 0, await db.Calibrations.CountAsync(Token));

        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync()).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync()).Status);
        Assert.Equal((request, number), await db.Calibrations.Select(c => ValueTuple.Create(c.RequestId!.Value, c.Number!.Value.ToString(CultureInfo.InvariantCulture))).SingleAsync(Token));
        Assert.Equal(SHA256.HashData(pdf), await db.CalibrationDocuments.Select(d => d.Sha256).SingleAsync(Token));

        Task<Reply> SendAsync()
        {
            var form = new MultipartFormDataContent();
            foreach (var (name, value) in ((string, string)[])
                [("RequestId", request.ToString()), ("Number", number), ("Date", "2026-01-15"), ("InTolerance", "true"), ("Suitable", "true")])
            {
                form.Add(new StringContent(value), name);
            }

            form.Add(new ByteArrayContent(pdf), "Document", "certificato.pdf");
            return site.SendFormAsync("operatore", "/strumenti/1/taratura", form);
        }
    }

    /// <summary>The connection breaks while SQL Server is confirming, just before or just after.</summary>
    private sealed class LostAnswer(bool saved) : DbTransactionInterceptor
    {
        /// <summary>How many commits from now. Zero: never.</summary>
        public int After { get; set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (After == 0 || --After > 0)
            {
                return result;
            }

            if (saved)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            throw new Application.DatabaseUnavailableException("The connection has broken.");
        }
    }

    private static async Task<SqlConnection> OpenAsync(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    private static async Task ExecuteAsync(SqlConnection connection, string statement)
    {
#pragma warning disable CA2100 // All of them are written in this file.
        await using var command = new SqlCommand(statement, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token);
    }
}
