using System.Net;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.DevAuth;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure;
using ToolsInventory.Tests.Integration;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>The archive shown in a demonstration goes through the real import, so it must be a good one on any day.</summary>
public class DemoTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-052")]
    public async Task The_demonstration_is_imported_without_a_single_remark_and_only_once()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        var report = await DemoData.LoadAsync(database.ConnectionString, Token);

        Assert.NotNull(report);
        Assert.Empty(report.Problems);
        Assert.All(report.Reconciliation, r => Assert.True(r.Matches, r.ToString()));
        Assert.Null(await DemoData.LoadAsync(database.ConnectionString, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DemoData.DeleteAsync(database.ConnectionString, Token)); // It is not the one of the demonstration.

        // Something to see on every page: both the good and the bad news, and somebody who answers for them.
        await using var db = database.NewContext();
        Assert.Equal(320, await db.Instruments.CountAsync(Token));
        Assert.Equal(InstrumentConditions.All.Order(), await db.Instruments.Select(i => i.Condition).Distinct().OrderBy(c => c).ToListAsync(Token));
        Assert.True(await db.Calibrations.AnyAsync(c => c.Suitable == false, Token));
        Assert.Equal(("Officine Esempio", true), await db.Appearances.Where(a => a.PublishedAt != null).Select(a => new ValueTuple<string?, bool>(a.CompanyName, a.LogoId != null)).SingleAsync(Token));

        // Somebody else before, and never two at the same time.
        var periods = (await db.Assignments.AsNoTracking().ToListAsync(Token)).GroupBy(a => a.InstrumentId).Select(g => g.OrderBy(a => a.StartedAt).ToList()).ToList();
        Assert.Contains(periods, p => p.Count == 3);
        Assert.All(periods, p => Assert.Null(p[^1].EndedAt));
        Assert.All(periods.SelectMany(p => p.Zip(p.Skip(1))), pair => Assert.Equal(pair.First.EndedAt, pair.Second.StartedAt));
        Assert.Equal(12, (await db.InstrumentTypes.SingleAsync(t => t.Name == "Calibro", Token)).DefaultIntervalMonths);
        Assert.True(await db.Assignments.Where(a => a.PersonNameSnapshot == "Gestore Di Prova").CountAsync(Token) > 5);
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task In_a_demonstration_the_scheduled_work_really_runs()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var work = DemoData.WorkAsync(database.ConnectionString, closing.Token);
        await using var db = database.NewContext();
        while (!await db.JobRuns.AnyAsync(r => r.Command == "run" && r.Succeeded == true, Token))
        {
            Assert.False(work.IsCompleted);
            await Task.Delay(100, Token);
        }

        await closing.CancelAsync();
        await work; // It ends with the site, without errors.
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public void The_files_for_a_trial_server_name_nobody_and_hold_true_pdfs()
    {
        var folder = Directory.CreateTempSubdirectory("ti-demo-").FullName;
        try
        {
            // The last day of a long month, where adding months goes wrong most easily.
            DemoHistory.Write(folder, new DateOnly(2028, 1, 31), withPeople: false);
            var lines = File.ReadAllLines(Path.Combine(folder, "instruments.csv")).Select(l => l.Split(';')).ToList();
            var login = Array.IndexOf(lines[0], "responsible_login");
            Assert.All(lines.Skip(1), l => Assert.Equal("", l[login]));

            var files = Directory.GetFiles(Path.Combine(folder, "files"), "*.pdf", SearchOption.AllDirectories);
            Assert.Equal(File.ReadAllLines(Path.Combine(folder, "documents.csv")).Length - 1, files.Length);
            Assert.All(files, file =>
            {
                // The table at the end says where each object begins: a reader that trusts it must find them.
                var text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
                var table = text.LastIndexOf("xref\n0 7\n", StringComparison.Ordinal);
                Assert.Contains($"startxref\n{table}\n", text, StringComparison.Ordinal);
                var second = int.Parse(text.AsSpan(table + 9 + 40, 10), System.Globalization.CultureInfo.InvariantCulture);
                Assert.Equal("2 0 obj", text.Substring(second, 7));
                Assert.Contains("DOCUMENTO DIMOSTRATIVO", text, StringComparison.Ordinal);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public void The_dates_follow_the_day_of_the_demonstration()
    {
        var today = new RomeClock(TimeProvider.System).Today;
        var folder = Directory.CreateTempSubdirectory("ti-demo-").FullName;
        try
        {
            DemoHistory.Write(folder, today, withPeople: false);
            var dates = File.ReadAllLines(Path.Combine(folder, "calibrations.csv")).Skip(1).Select(l => DateOnly.ParseExact(l.Split(';')[3], "yyyy-MM-dd", null)).ToList();
            Assert.Equal(dates.Order(), dates); // Like the numbers.
            Assert.InRange(dates[^1], today.AddDays(-30), today);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "FR-060")]
    public async Task Each_role_has_its_own_address_and_an_invented_name_none()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var app = RunningApp.Build(database.ConnectionString);
        await app.StartAsync(Token);
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, await OpenAsync("http://amministratore.localhost/admin"));
        Assert.Equal(HttpStatusCode.Forbidden, await OpenAsync("http://lettore.localhost/admin"));
        Assert.Equal(HttpStatusCode.OK, await OpenAsync("http://lettore.localhost/strumenti"));
        Assert.NotEqual(HttpStatusCode.OK, await OpenAsync("http://nessuno.localhost/strumenti"));
        Assert.NotEqual(HttpStatusCode.OK, await OpenAsync("http://gestore.localhost.example.invalid/strumenti"));

        async Task<HttpStatusCode> OpenAsync(string address)
        {
            using var response = await client.GetAsync(new Uri(address), Token);
            return response.StatusCode;
        }
    }
}
