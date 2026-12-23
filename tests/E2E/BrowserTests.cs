using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using ToolsInventory.DevAuth;
using ToolsInventory.Tests.Integration;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>The real site in a real browser: Edge on Windows, Chrome elsewhere, as installed on the machine (NFR-09).</summary>
public sealed class RunningBrowser : IAsyncLifetime
{
    private IPlaywright? _playwright;
    private WebApplication? _app;

    internal InventoryDatabase Database { get; private set; } = null!;
    internal IBrowser Browser { get; private set; } = null!;
    internal string Address { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        Database = await InventoryDatabase.CreateAsync(null, CancellationToken.None);
        _app = DevHost.Build(
            ["--environment", "Development", "--urls", "http://127.0.0.1:0", "--contentRoot", Path.Combine(RepositoryRoot(), "src", "ToolsInventory.Web"),
                "--ConnectionStrings:Inventory", Database.ConnectionString],
            b => b.Logging.ClearProviders());
        await _app.StartAsync();
        Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new() { Channel = OperatingSystem.IsWindows() ? "msedge" : "chrome" });
    }

    public async ValueTask DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        await Database.DisposeAsync();
    }

    internal Task<IBrowserContext> SignInAsync(string user, ColorScheme scheme = ColorScheme.Light) => Browser.NewContextAsync(new()
    {
        BaseURL = Address,
        ColorScheme = scheme,
        Locale = "it-IT",
        ViewportSize = new() { Width = 1366, Height = 768 },
        ExtraHTTPHeaders = [KeyValuePair.Create(SimulatedAuthenticationHandler.HeaderName, user)],
    });

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "ToolsInventory.slnx")))
        {
            directory = directory.Parent;
        }

        return directory.FullName;
    }
}

public class BrowserTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    /// <summary>Every page with the user that can open it. A new page must be added here.</summary>
    private static readonly (string User, string Path)[] Pages =
    [
        ("lettore", "/"), ("lettore", "/preferenze"), ("lettore", "/inesistente"), ("lettore", "/admin"),
        ("gestore", "/elenchi/reparti"),
        ("amministratore", "/admin"), ("amministratore", "/admin/connessione"), ("amministratore", "/admin/ruoli?role=Reader&text=TI-"),
        ("amministratore", "/admin/aspetto"), ("amministratore", "/admin/aspetto/anteprima"),
        ("amministratore", "/admin/manutenzione"), ("amministratore", "/admin/audit"),
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "NFR-08")]
    [Trait("Req", "SEC-06")]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task Every_page_is_accessible_and_respects_the_content_policy(ColorScheme scheme)
    {
        await using (var db = running.Database.NewContext())
        {
            // Something to show in lists and log.
            await db.Database.ExecuteSqlRawAsync(
                """
                IF NOT EXISTS (SELECT 1 FROM app.Department)
                BEGIN
                    INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1), (2, N'Officina', 1);
                    INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, After, RequestId)
                    VALUES (NEXT VALUE FOR audit.EntryIds, SYSUTCDATETIME(), 'S-1', N'SIM\gestore', 'ManageInstruments', 'Department', N'1', N'Collaudo', N'r1');
                END;
                """, Token);
        }

        var problems = new List<string>();
        foreach (var group in Pages.GroupBy(p => p.User))
        {
            await using var context = await running.SignInAsync(group.Key, scheme);
            var page = await context.NewPageAsync();
            page.Console += (_, message) =>
            {
                // A refused page is written to the console by the browser itself: only the other errors matter.
                if (message.Type == "error" && !message.Text.Contains("status of 40", StringComparison.Ordinal))
                {
                    problems.Add($"{page.Url}: {message.Text}");
                }
            };
            foreach (var (_, path) in group)
            {
                await page.GotoAsync(path);
                Assert.Equal(scheme == ColorScheme.Dark ? "dark" : "light", await page.Locator("html").GetAttributeAsync("data-bs-theme"));
                problems.AddRange(await ViolationsAsync(page));
                // No horizontal scrolling at the smallest supported size (brief §7).
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), $"{path} is wider than the window.");
            }

            if (Environment.GetEnvironmentVariable("TI_SCREENSHOTS") is { Length: > 0 } folder && group.Key == "amministratore")
            {
                foreach (var (path, name) in new[] { ("/admin", "panoramica"), ("/admin/aspetto", "aspetto"), ("/admin/aspetto/anteprima", "anteprima") })
                {
                    await page.GotoAsync(path);
                    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{name}-{scheme}.png"), FullPage = true });
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "FR-068")]
    [Trait("Req", "NFR-08")]
    public async Task Twenty_generated_palettes_have_no_contrast_violation_in_either_theme()
    {
        await using var context = await running.SignInAsync("amministratore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/aspetto");
#pragma warning disable CA5394 // Reproducible on purpose.
        var random = new Random(2027);
        string Any() => $"#{random.Next(0x1000000):X6}";
#pragma warning restore CA5394
        for (var i = 0; i < 20; i++)
        {
            var (primary, accent, header) = (Any(), Any(), Any());
            await page.GotoAsync("/admin/aspetto");
            await page.FillAsync("#PrimaryColor", primary);
            await page.FillAsync("#AccentColor", accent);
            await page.FillAsync("#HeaderColor", header);
            await page.ClickAsync("text=Salva la bozza e mostra l'anteprima");
            await page.WaitForURLAsync("**/anteprima");
            // The preview shows the two themes side by side.
            var violations = await ViolationsAsync(page);
            Assert.True(violations.Count == 0, $"{primary} {accent} {header}: {string.Join("; ", violations)}");
        }
    }

    [Fact]
    [Trait("Req", "FR-069")]
    public async Task The_chosen_theme_follows_the_person_on_another_pc()
    {
        await using (var first = await running.SignInAsync("operatore"))
        {
            var page = await first.NewPageAsync();
            await page.GotoAsync("/preferenze");
            await page.CheckAsync("#theme-Dark");
            await page.ClickAsync("text=Salva");
            await page.WaitForSelectorAsync("html[data-bs-theme=dark]", new() { State = WaitForSelectorState.Attached });
        }

        await using var second = await running.SignInAsync("operatore", ColorScheme.Light);
        var other = await second.NewPageAsync();
        await other.GotoAsync("/");
        Assert.Equal("dark", await other.Locator("html").GetAttributeAsync("data-bs-theme"));
    }

    private static async Task<List<string>> ViolationsAsync(IPage page)
    {
        var result = await page.RunAxe();
        return [.. result.Violations.Select(v => $"{page.Url} {v.Id} ({v.Impact}): {string.Join(" | ", v.Nodes.Take(3).Select(n => n.Html))}")];
    }
}
