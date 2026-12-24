using System.Collections.Concurrent;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using ToolsInventory.DevAuth;
using ToolsInventory.Domain.Appearance;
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
        Database = await InventoryDatabase.CreateAsync(TestData.SyntheticInventory.Create(instruments: 200, calibrations: 1_000), CancellationToken.None);
        await Database.AddResponsibleAsync(20, CancellationToken.None);
        if (!OperatingSystem.IsWindows())
        {
            // People have Windows (brief §7), whose font is narrower than what another system puts in its place: measures of the pages
            // are taken with the one that the application carries with it.
            await using var db = Database.NewContext();
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme)
                VALUES (1, 'S-1-5-18', N'x', SYSUTCDATETIME(), N'Tools Inventory', '#2F5D8C', '#6B7F93', '#FFFFFF', {(int)FontChoice.SourceSans}, {(int)ThemeMode.System});
                """);
        }

        _app = DevHost.Build(
            ["--environment", "Development", "--urls", "http://127.0.0.1:0", "--contentRoot", Path.Combine(RepositoryRoot(), "src", "ToolsInventory.Web"),
                "--ConnectionStrings:Inventory", Database.ConnectionString],
            b => b.Logging.ClearProviders());
        await _app.StartAsync();
        Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _playwright = await Playwright.CreateAsync();
        Browser = await LaunchAsync();
    }

    internal Task<IBrowser> LaunchAsync(string[]? withoutDefaults = null) => _playwright!.Chromium.LaunchAsync(new()
    {
        Channel = OperatingSystem.IsWindows() ? "msedge" : "chrome",
        IgnoreDefaultArgs = withoutDefaults,
    });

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

    internal Task<IBrowserContext> SignInAsync(string user, ColorScheme scheme = ColorScheme.Light, IBrowser? browser = null) => (browser ?? Browser).NewContextAsync(new()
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
        ("lettore", "/strumenti"), ("lettore", "/strumenti?stato=Expired&ordine=DueDate"), ("lettore", "/strumenti?testo=nessuno"), ("lettore", "/strumenti/7"), ("lettore", "/strumenti/7?salvato=Taratura"),
        ("gestore", "/"), ("gestore", "/strumenti/7"), ("gestore", "/strumenti/nuovo"), ("gestore", "/strumenti/7/modifica"),
        ("gestore", "/strumenti/7/responsabile?persona=prova"), ("gestore", "/riassegna"), ("gestore", "/riassegna?da=2&persona=prova"),
        ("gestore", "/riassegna?da=2&a=S-1-5-21-1000000001-1000000002-1000000003-1002"),
        ("operatore", "/strumenti/7/taratura"), ("gestore", "/tarature/1/annulla"),
        ("gestore", "/elenchi/tipi"), ("gestore", "/elenchi/reparti"), ("gestore", "/elenchi/ubicazioni"),
        ("amministratore", "/admin"), ("amministratore", "/admin/connessione"), ("amministratore", "/admin/ruoli?role=Reader&text=TI-"),
        ("amministratore", "/admin/aspetto"), ("amministratore", "/admin/aspetto/anteprima"),
        ("amministratore", "/admin/manutenzione"), ("amministratore", "/admin/audit"),
        ("amministratore", "/admin/regole"), ("amministratore", "/admin/posta"), ("amministratore", "/admin/invii"),
        ("amministratore", "/admin/documenti"), ("lettore", "/export"), ("gestore", "/export?f0=status&o0=AnyOf&v0=Valid&f1=dueDate&o1=NextDays&f2=interval&o2=Between&v2=1&w2=20&contenuto=InstrumentsAndHistory"),
        ("gestore", "/export/modelli"),
        ("lettore", "/scadenziario"), ("gestore", "/scadenziario?mese=2027-04"),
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
                IF NOT EXISTS (SELECT 1 FROM audit.Entry WHERE RequestId = N'r1')
                BEGIN
                    -- Person 2 is the simulated manager, with a disabled account: the home page has a table and a warning.
                    UPDATE app.Person SET Sid = 'S-1-5-21-1000000001-1000000002-1000000003-1003', AccountState = 2 WHERE Id = 2;
                    INSERT INTO app.InstrumentConditionChange (Id, InstrumentId, [From], [To], Since, Reason, ChangedBy, ChangedAt)
                    VALUES (1, 7, 1, 2, SYSUTCDATETIME(), N'Revisione', N'SIM\gestore', SYSUTCDATETIME());
                    INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, After, RequestId)
                    VALUES (NEXT VALUE FOR audit.EntryIds, SYSUTCDATETIME(), 'S-1', N'SIM\gestore', 'ManageInstruments', 'Department', N'1', N'Collaudo', N'r1');
                END;
                """, Token);
        }

        // One window for each user, all together.
        var problems = new ConcurrentQueue<string>();
        await Task.WhenAll(Pages.GroupBy(p => p.User).Select(async group =>
        {
            await using var context = await running.SignInAsync(group.Key, scheme);
            var page = await context.NewPageAsync();
            page.Console += (_, message) =>
            {
                // A refused page is written to the console by the browser itself: only the other errors matter.
                if (message.Type == "error" && !message.Text.Contains("status of 40", StringComparison.Ordinal))
                {
                    problems.Enqueue($"{page.Url}: {message.Text}");
                }
            };
            foreach (var (_, path) in group)
            {
                await page.GotoAsync(path);
                Assert.Equal(scheme == ColorScheme.Dark ? "dark" : "light", await page.Locator("html").GetAttributeAsync("data-bs-theme"));
                foreach (var violation in await ViolationsAsync(page))
                {
                    problems.Enqueue(violation);
                }

                // No horizontal scrolling at the smallest supported size (brief §7).
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= Math.round(document.documentElement.getBoundingClientRect().width)"), $"{path} is wider than the window.");
            }

            if (Environment.GetEnvironmentVariable("TI_SCREENSHOTS") is { Length: > 0 } folder && group.Key is "gestore" or "amministratore")
            {
                foreach (var (path, name) in group.Key == "amministratore" ? [("/admin/regole", "regole"), ("/admin/posta", "posta"), ("/admin/invii", "invii"), ("/admin", "admin")] : new[] { ("/strumenti", "elenco"), ("/strumenti/7", "scheda"), ("/strumenti/7/modifica", "modifica"), ("/elenchi/tipi", "tipi"), ("/", "miei"), ("/strumenti/7/taratura", "taratura"), ("/riassegna?da=2&persona=prova", "riassegna"), ("/scadenziario", "scadenziario"), ("/export?f0=status&o0=AnyOf&v0=Valid&f1=dueDate&o1=NextDays&n1=90", "export"), ("/export/modelli", "modelli") })
                {
                    await page.GotoAsync(path);
                    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{name}-{scheme}.png"), FullPage = true });
                }
            }
        }));

        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems));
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
            Assert.Contains("Salvato", await page.InnerTextAsync("main [role=status]"), StringComparison.Ordinal);
        }

        await using var second = await running.SignInAsync("operatore", ColorScheme.Light);
        var other = await second.NewPageAsync();
        await other.GotoAsync("/");
        Assert.Equal("dark", await other.Locator("html").GetAttributeAsync("data-bs-theme"));

        // The site is shared by the tests of this class, which run in any order: the choice does not outlive this one.
        await other.GotoAsync("/preferenze");
        await other.CheckAsync("#theme-System");
        await other.ClickAsync("text=Salva");
        await other.WaitForSelectorAsync("html[data-bs-theme=light]", new() { State = WaitForSelectorState.Attached });
    }

    [Theory]
    [Trait("Req", "FR-041")]
    [Trait("Req", "FR-042")]
    [InlineData("/strumenti?ordine=DueDate", "Excel", ".xlsx")]
    [InlineData("/strumenti", "PDF", ".pdf")]
    [InlineData("/scadenziario", "CSV", ".csv")]
    [InlineData("/strumenti/7", "Scheda in PDF", ".pdf")]
    public async Task The_buttons_of_the_pages_really_give_a_file(string path, string button, string extension)
    {
        await using var context = await running.SignInAsync("operatore");
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync());
        Assert.EndsWith(extension, download.SuggestedFilename, StringComparison.Ordinal);
        Assert.True(new FileInfo(await download.PathAsync()).Length > 1_000);
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task A_value_no_longer_in_its_list_is_not_lost_and_the_file_agrees_with_the_preview()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export?f0=responsible&o0=AnyOf&v0=999");
        Assert.True(await page.IsVisibleAsync("text=Nessuno strumento corrisponde"));
        await page.ClickAsync("text=Aggiorna l'anteprima");
        await page.WaitForURLAsync("**v0=999*");
        await page.ClickAsync("button[value=Csv]");
        await Assertions.Expect(page.Locator("#export [data-download-status] [role=alert]")).ToContainTextAsync("non c'è nulla da esportare");

        // With a condition to be completed nothing is exported either: it would be more than what the page announces.
        await page.GotoAsync("/export?f0=code&o0=Is");
        await page.ClickAsync("button[value=Csv]");
        await Assertions.Expect(page.Locator("#export [data-download-status] [role=alert]")).ToContainTextAsync("C'è una condizione da completare");
        await page.GotoAsync("/export");
        Assert.NotNull(await page.GetByLabel("Contenuto").GetAttributeAsync("name"));
    }

    [Fact]
    [Trait("Req", "FR-044")]
    [Trait("Req", "FR-043")]
    public async Task An_export_is_built_step_by_step_and_keeps_the_rows_chosen_on_every_page()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export");
        await page.SelectOptionAsync("#aggiungi", "interval");
        await page.ClickAsync("button[value=aggiungi]");
        Assert.True(await page.IsVisibleAsync("text=Non conta ancora: scrivi un valore")); // Not a mistake yet.
        await page.SelectOptionAsync("#o0", "Greater");
        Assert.False(await page.IsVisibleAsync("#w0")); // Only "between" has a second value.
        await page.FillAsync("#v0", "3");
        await page.ClickAsync("text=Aggiorna l'anteprima");
        await page.WaitForURLAsync("**v0=3*");

        // One row here, one on the next page, then only those two in the file.
        await page.CheckAsync("tbody tr:nth-child(1) input");
        var first = await page.Locator("tbody tr:nth-child(1) td:nth-child(2)").InnerTextAsync();
        await page.ClickAsync("text=Successiva");
        await page.WaitForURLAsync("**pagina=2*");
        await page.CheckAsync("tbody tr:nth-child(2) input");
        var second = await page.Locator("tbody tr:nth-child(2) td:nth-child(2)").InnerTextAsync();
        Assert.Equal("Solo le 2 righe scelte", await page.InnerTextAsync("[data-chosen-text]"));

        // Another content is still about the same rows.
        await page.SelectOptionAsync("#contenuto-file", "InstrumentsAndHistory");
        await page.ClickAsync("text=Aggiorna l'anteprima");
        await page.WaitForURLAsync("**contenuto=InstrumentsAndHistory*");
        Assert.Equal("Solo le 2 righe scelte", await page.InnerTextAsync("[data-chosen-text]"));
        await page.SelectOptionAsync("#contenuto-file", "Instruments");

        // The code goes after the description, without reloading.
        await page.ClickAsync("button[value=giu-code]");
        var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("button[value=Csv]"));
        Assert.EndsWith(".csv", download.SuggestedFilename, StringComparison.Ordinal);
        var lines = (await File.ReadAllLinesAsync(await download.PathAsync(), Token)).SkipWhile(l => l.Length > 0).Skip(1).ToList();
        Assert.StartsWith("Descrizione;Codice;", lines[0], StringComparison.Ordinal);
        Assert.Equal([first, second], lines.Skip(1).Select(l => l.Split(';')[1]));

        await page.FillAsync("#modello", "Intervalli lunghi");
        await page.ClickAsync("button[value=salva]");
        await page.WaitForURLAsync("**salvato=true*");
        await page.GotoAsync("/export/modelli");
        await page.ClickAsync("text=Intervalli lunghi");
        Assert.Equal("3", await page.InputValueAsync("#v0"));
    }

    [Theory]
    [Trait("Req", "FR-001")]
    [Trait("Req", "FR-030")]
    [InlineData("/strumenti")]
    [InlineData("/scadenziario")]
    public async Task The_filters_work_with_the_lists_left_on_all(string path)
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        await page.SelectOptionAsync("#reparto", new SelectOptionValue { Index = 1 });
        await page.ClickAsync("text=Filtra");
        await page.WaitForURLAsync("**reparto=*");
        var chosen = await page.Locator("#reparto option:checked").InnerTextAsync();
        Assert.All(await page.Locator("tbody tr td:nth-child(4)").AllInnerTextsAsync(), text => Assert.Contains(text, (string[])[chosen, ""]));
        Assert.True(await page.IsVisibleAsync("h1"));
        Assert.Equal(path == "/strumenti" ? "Strumenti" : "Scadenziario", await page.InnerTextAsync("h1"));
    }

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "FR-030")]
    public async Task Filtering_again_keeps_the_month_and_the_card_leads_back_to_the_same_list()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/scadenziario");
        await page.Locator(".ti-months td a").First.ClickAsync();
        await page.WaitForURLAsync("**mese=*");
        var month = await page.InnerTextAsync("main h2 >> nth=1");
        await page.FillAsync("#testo", "STR");
        await page.ClickAsync("text=Filtra");
        await page.WaitForURLAsync("**testo=STR*");
        Assert.Equal(month, await page.InnerTextAsync("main h2 >> nth=1"));

        var list = page.Url;
        await page.Locator("tbody a[href^='/strumenti/']").First.ClickAsync();
        await page.WaitForURLAsync("**/strumenti/*");
        await page.ClickAsync("text=Torna all'elenco");
        await page.WaitForURLAsync(list);
    }

    [Fact]
    [Trait("Req", "FR-002")]
    public async Task A_box_that_is_not_ticked_is_saved_as_no()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/9/modifica");
        foreach (var (ticked, expected) in new[] { (true, "12 mesi"), (false, "Non soggetto a taratura"), (true, "12 mesi") })
        {
            await page.GotoAsync("/strumenti/9/modifica");
            await page.SetCheckedAsync("#SubjectToCalibration", ticked);
            await page.FillAsync("#IntervalMonths", "12");
            await page.ClickAsync("main button[type=submit]");
            await page.WaitForURLAsync("**/strumenti/9?salvato=Dati");
            Assert.Equal(expected, await page.Locator(".ti-facts div", new() { HasText = "Intervallo di taratura" }).Locator("dd").InnerTextAsync());
        }
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-023")]
    public async Task A_calibration_is_recorded_and_voided_in_the_browser()
    {
        var pdf = new FilePayload { Name = "certificato.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%%EOF"u8.ToArray() };
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/11/taratura");
        await page.FillAsync("#Date", "2026-12-01");
        await page.CheckAsync("#InTolerance-False");
        Assert.False(await page.IsVisibleAsync("#Confirmed"));
        await page.CheckAsync("#Suitable-True");
        await page.CheckAsync("#Confirmed"); // It appears only for a contradiction.
        await page.SetInputFilesAsync("#Document", pdf);
        await page.ClickAsync("main button[type=submit]");
        // The missing notes are asked before sending, so the PDF does not have to be chosen again.
        Assert.True(await page.EvaluateAsync<bool>("document.activeElement.id === 'Notes' && document.getElementById('Document').files.length === 1"));
        await page.FillAsync("#Notes", "Usato solo oltre 10 mm");

        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "grande.pdf", MimeType = "application/pdf", Buffer = new byte[26 * 1024 * 1024] });
        await page.ClickAsync("main button[type=submit]");
        Assert.Contains("superano il limite", await page.InnerTextAsync("#Document-error"), StringComparison.Ordinal);

        // The files already chosen stay, and each one can be taken away.
        await page.GetByRole(AriaRole.Button, new() { Name = "Togli grande.pdf" }).ClickAsync();
        Assert.Equal("", await page.InnerTextAsync("#Document-error"));
        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "rapporto.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%2\n%%EOF"u8.ToArray() });
        Assert.Equal(["certificato.pdf, 1 KB", "rapporto.pdf, 1 KB"], await page.Locator("[data-chosen] li span").AllInnerTextsAsync());
        Assert.Empty(await ViolationsAsync(page));
        await page.GetByRole(AriaRole.Button, new() { Name = "Togli rapporto.pdf" }).HoverAsync();
        Assert.Empty(await ViolationsAsync(page));
        await page.ClickAsync("main button[type=submit]");
        await page.WaitForURLAsync("**/strumenti/11?salvato=Taratura");
        Assert.Matches("^Taratura n\\. \\d+ registrata\\. Lo strumento è", await page.InnerTextAsync("main [role=status]"));
        var row = page.Locator("tr", new() { HasText = "Usato solo oltre 10 mm" });
        Assert.Contains("Fuori tolleranza", await row.InnerTextAsync(), StringComparison.Ordinal);
        Assert.Equal(2, await row.GetByRole(AriaRole.Link, new() { Name = "Scarica" }).CountAsync());

        await row.GetByRole(AriaRole.Link, new() { Name = "Annulla taratura" }).ClickAsync();
        await page.FillAsync("#reason", "Prova");
        await page.ClickAsync("main button[type=submit]");
        await page.WaitForURLAsync("**/strumenti/11?salvato=Annullo");
        Assert.Contains("Taratura annullata.", await page.InnerTextAsync("main [role=status]"), StringComparison.Ordinal);
        Assert.Contains("Annullata", await row.InnerTextAsync(), StringComparison.Ordinal);
        Assert.Empty(await ViolationsAsync(page));
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task Going_back_after_a_calibration_gives_a_fresh_form()
    {
        // Playwright switches off the back/forward cache that people's browsers have on.
        await using var browser = await running.LaunchAsync(["--disable-back-forward-cache"]);
        await using var context = await running.SignInAsync("gestore", browser: browser);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/12/taratura");
        var used = await page.InputValueAsync("input[name=RequestId]");
        await page.FillAsync("#Date", "2026-12-01");
        await page.CheckAsync("#InTolerance-True");
        await page.CheckAsync("#Suitable-True");
        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "grande.pdf", MimeType = "application/pdf", Buffer = new byte[26 * 1024 * 1024] });
        await page.ClickAsync("main button[type=submit]");
        Assert.Contains("supera il limite", await page.InnerTextAsync("#Document-error"), StringComparison.Ordinal);
        await page.GetByRole(AriaRole.Button, new() { Name = "Togli grande.pdf" }).ClickAsync();
        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "certificato.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%%EOF"u8.ToArray() });
        Assert.DoesNotContain("supera il limite", await page.InnerTextAsync("#Document-error"), StringComparison.Ordinal);
        await page.ClickAsync("main button[type=submit]");
        await page.WaitForURLAsync("**/strumenti/12?salvato=Taratura");

        await page.EvaluateAsync("history.back()");
        await page.WaitForFunctionAsync("used => document.querySelector('input[name=RequestId]') && document.querySelector('input[name=RequestId]').value !== used", used);
        Assert.False(await page.IsCheckedAsync("#Suitable-True"));
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-001")]
    public async Task From_a_list_the_calibrations_are_recorded_one_after_the_other()
    {
        await using var context = await running.SignInAsync("operatore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti");
        // First, last and near pages, above and below the table.
        var pages = page.GetByRole(AriaRole.Navigation, new() { Name = "Pagine", Exact = true });
        await pages.GetByRole(AriaRole.Link, new() { Name = "Pagina 2", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("nav[aria-label=Pagine] [aria-current=page]")).ToHaveTextAsync("Pagina 2");
        Assert.Equal(2, await page.Locator("ul.pagination").CountAsync());
        Assert.Empty(await ViolationsAsync(page));

        var rows = page.Locator("tr[data-instrument]");
        var (first, second) = (await rows.Nth(0).GetAttributeAsync("data-code"), await rows.Nth(1).GetAttributeAsync("data-code"));
        await rows.Nth(0).GetByRole(AriaRole.Link).First.ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Registra taratura" }).ClickAsync();
        await page.CheckAsync("#InTolerance-True");
        await page.CheckAsync("#Suitable-True");
        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "certificato.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%%EOF"u8.ToArray() });
        Assert.Empty(await ViolationsAsync(page));
        await page.GetByRole(AriaRole.Button, new() { Name = $"Registra e passa a {second}" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync($"Taratura di {second}");
        await Assertions.Expect(page.Locator("main > [role=status]")).ToContainTextAsync($"di {first} registrata");

        // The ordinary button leads to the card, as always.
        await page.CheckAsync("#InTolerance-True");
        await page.CheckAsync("#Suitable-True");
        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "certificato.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%2\n%%EOF"u8.ToArray() });
        await page.GetByRole(AriaRole.Button, new() { Name = "Registra", Exact = true }).ClickAsync();
        await page.WaitForURLAsync("**?salvato=Taratura");
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task Chosen_files_are_never_lost_without_notice()
    {
        await using var context = await running.SignInAsync("gestore"); // Without the back/forward cache, which would start the page afresh.
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/12/taratura");
        var names = page.Locator("[data-chosen] li span");

        // Same name and size, other content: both stay. The same content again does not, and the page says so.
        await page.SetInputFilesAsync("#Document", Pdf("certificato.pdf", 'a'));
        await page.SetInputFilesAsync("#Document", Pdf("certificato.pdf", 'b'));
        await page.SetInputFilesAsync("#Document", Pdf("copia.pdf", 'a'));
        await Assertions.Expect(page.Locator("#Document-error")).ToContainTextAsync("Già scelto, non aggiunto di nuovo: copia.pdf");
        await Assertions.Expect(names).ToHaveTextAsync(["certificato.pdf, 1 KB", "certificato.pdf, 1 KB"]);

        // Coming back, the browser puts the files of the disk back in the field: the list must show them, and others can be added.
        var folder = Directory.CreateTempSubdirectory("ti-pdf-").FullName;
        try
        {
            string[] files = [Path.Combine(folder, "uno.pdf"), Path.Combine(folder, "due.pdf"), Path.Combine(folder, "tre.pdf")];
            foreach (var file in files)
            {
                await File.WriteAllTextAsync(file, "%PDF-1.4 " + file, TestContext.Current.CancellationToken);
            }

            await page.GotoAsync("/strumenti/13/taratura");
            await page.SetInputFilesAsync("#Document", files[..2]);
            await page.GotoAsync("/strumenti/13");
            await page.GoBackAsync();
            await Assertions.Expect(names).ToHaveTextAsync(["uno.pdf, 1 KB", "due.pdf, 1 KB"]);
            await page.SetInputFilesAsync("#Document", files[2]);
            await Assertions.Expect(names).ToHaveCountAsync(3);
            Assert.Equal(3, await page.EvaluateAsync<int>("document.getElementById('Document').files.length"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static FilePayload Pdf(string name, char content) => new() { Name = name, MimeType = "application/pdf", Buffer = System.Text.Encoding.ASCII.GetBytes($"%PDF-1.4\n%{content}\n%%EOF") };
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task After_an_error_nothing_has_to_be_typed_or_chosen_again()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/14/taratura");
        var names = page.Locator("[data-chosen] li span");
        var alert = page.Locator("main > .alert-danger");
        var record = page.GetByRole(AriaRole.Button, new() { Name = "Registra", Exact = true });
        await page.CheckAsync("#InTolerance-True");
        await page.CheckAsync("#Suitable-True");
        await page.FillAsync("#Notes", "Da non perdere");

        // Only the server looks inside: the message is beside the field, and the good file is still there.
        await page.SetInputFilesAsync("#Document", Pdf("buono.pdf", "%PDF-1.4 a"));
        await page.SetInputFilesAsync("#Document", Pdf("finto.pdf", "testo"));
        await record.ClickAsync();
        await Assertions.Expect(page.Locator("#Document-error")).ToContainTextAsync("\"finto.pdf\" non è un PDF");
        await Assertions.Expect(alert).ToHaveTextAsync("Non è stato salvato nulla. Correggi i campi segnalati.");
        await Assertions.Expect(names).ToHaveCountAsync(2);
        Assert.Equal("Da non perdere", await page.InputValueAsync("#Notes"));
        Assert.Empty(await ViolationsAsync(page));
        await page.GetByRole(AriaRole.Button, new() { Name = "Togli finto.pdf" }).ClickAsync();

        // Below date and notes the advice gives way to the mistake, and comes back.
        await page.FillAsync("#Date", "0202-03-04");
        await record.ClickAsync();
        await Assertions.Expect(page.Locator("#Date-help")).ToHaveTextAsync("Controlla l'anno.");
        await page.FillAsync("#Date", "2026-12-02");

        // Without a connection.
        await context.SetOfflineAsync(true);
        await record.ClickAsync();
        await Assertions.Expect(alert).ToContainTextAsync("L'invio si è interrotto");
        await Assertions.Expect(names).ToHaveTextAsync(["buono.pdf, 1 KB"]);
        await context.SetOfflineAsync(false);

        // The same instrument in another window has used the number: it may be written in the PDFs, which are to be chosen again.
        var other = await context.NewPageAsync();
        await other.GotoAsync("/strumenti/14/taratura");
        var number = await page.InnerTextAsync("[data-number]");
        Assert.Equal(number, await other.InnerTextAsync("[data-number]"));
        await other.CheckAsync("#InTolerance-True");
        await other.CheckAsync("#Suitable-True");
        await other.SetInputFilesAsync("#Document", Pdf("altro.pdf", "%PDF-1.4 b"));
        await other.GetByRole(AriaRole.Button, new() { Name = "Registra", Exact = true }).ClickAsync();
        await other.WaitForURLAsync("**?salvato=Taratura");
        await record.ClickAsync();
        await Assertions.Expect(alert).ToContainTextAsync($"il numero {number} è stato assegnato");
        await Assertions.Expect(page.Locator("[data-number]")).Not.ToHaveTextAsync(number);
        await Assertions.Expect(names).ToHaveCountAsync(0);
        Assert.Equal("Da non perdere", await page.InputValueAsync("#Notes"));

        await page.SetInputFilesAsync("#Document", Pdf("buono.pdf", "%PDF-1.4 a"));
        await record.ClickAsync();
        await page.WaitForURLAsync("**?salvato=Taratura");

        static FilePayload Pdf(string name, string content) => new() { Name = name, MimeType = "application/pdf", Buffer = System.Text.Encoding.ASCII.GetBytes(content) };
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task What_the_server_answers_is_never_misunderstood()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        var record = page.GetByRole(AriaRole.Button, new() { Name = "Registra", Exact = true });
        var alert = page.Locator("main > .alert-danger");
        await FillAsync();

        // Refused before being saved: the reason, the code to report, and everything is still there.
        foreach (var (status, body, expected) in ((int, string, string)[])
        [
            (500, "<main><h1>Errore imprevisto</h1><p>Comunica il codice qui sotto.</p><p>Codice: <code>abc-1</code></p></main>", "Errore imprevisto. Comunica il codice qui sotto. I dati e i PDF scelti sono ancora qui. Codice di riferimento: abc-1"),
            (413, "", "Togline qualcuno e riprova"), (400, "<main><h1>Richiesta non valida</h1><p>Ricaricala e riprova.</p></main>", "ricarica la pagina e scegli di nuovo i PDF"), (502, "", "Invio non riuscito"),
        ])
        {
            await page.RouteAsync("**/strumenti/13/taratura", route => route.Request.Method == "POST" ? route.FulfillAsync(new() { Status = status, ContentType = "text/html", Body = body }) : route.ContinueAsync());
            await record.ClickAsync();
            await Assertions.Expect(alert).ToContainTextAsync(expected);
            await Assertions.Expect(page.Locator("[data-chosen] li")).ToHaveCountAsync(1);
            await page.UnrouteAsync("**/strumenti/13/taratura");
        }

        // Saved, but the page that follows cannot be shown: it must not look like a calibration to record again.
        await page.EvaluateAsync("document.querySelector('[data-calibration-form]').elements.prossimo.value = '999999'");
        await page.EvaluateAsync("document.querySelector('[data-calibration-form]').requestSubmit()");
        await page.WaitForURLAsync("**/strumenti/999999/taratura?dopo=13*");
        await page.GotoAsync("/strumenti/13");
        Assert.Contains("Una volta sola", await page.InnerTextAsync("main"), StringComparison.Ordinal);

        async Task FillAsync()
        {
            await page.GotoAsync("/strumenti/13/taratura");
            await page.CheckAsync("#InTolerance-True");
            await page.CheckAsync("#Suitable-True");
            await page.FillAsync("#Notes", "Una volta sola");
            await page.SetInputFilesAsync("#Document", new FilePayload { Name = "c.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%%EOF"u8.ToArray() });
        }
    }

    [Theory]
    [Trait("Req", "FR-001")]
    [Trait("Req", "NFR-08")]
    [InlineData(1400, 8)]
    [InlineData(1100, 7)]
    [InlineData(800, 5)]
    public async Task In_a_narrow_window_status_and_responsible_person_stay_in_sight(int width, int columns)
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, 900);
        foreach (var path in (string[])["/strumenti", "/scadenziario"])
        {
            await page.GotoAsync(path);
            var table = page.Locator("table.ti-instruments");
            Assert.Equal(columns, await table.Locator("thead th:visible").CountAsync());
            Assert.Equal(columns, await table.Locator("tbody tr").First.Locator("td:visible").CountAsync());
            Assert.True(await table.EvaluateAsync<bool>("t => t.parentElement.scrollWidth <= t.parentElement.clientWidth"), $"{path} at {width} has to be scrolled.");
            Assert.True(await table.Locator("thead th").Last.IsVisibleAsync());
            await page.EmulateMediaAsync(new() { Media = Media.Print });
            Assert.Equal(8, await table.Locator("thead th:visible").CountAsync()); // Paper has all of them.
            await page.EmulateMediaAsync(new() { Media = Media.Screen });
        }
    }

    internal static async Task<List<string>> ViolationsAsync(IPage page)
    {
        // What people read is the colour at the end of a transition, not one in the middle of it.
        await page.EvaluateAsync("() => Promise.all(document.getAnimations().map(a => a.finished.catch(() => {})))");
        var result = await page.RunAxe();
        return [.. result.Violations.Select(v => $"{page.Url} {v.Id} ({v.Impact}): {string.Join(" | ", v.Nodes.Take(3).Select(n => n.Html))}")];
    }
}

/// <summary>A class of its own, so it runs beside the others on a site of its own.</summary>
public class PaletteTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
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
            var violations = await BrowserTests.ViolationsAsync(page);
            Assert.True(violations.Count == 0, $"{primary} {accent} {header}: {string.Join("; ", violations)}");
        }
    }
}
