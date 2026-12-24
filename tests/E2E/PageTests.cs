using Microsoft.Playwright;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>Export, lists, preferences and panel, as somebody who opens them once a month.</summary>
public class PageTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    private const string Generate = "**/export/genera";

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task While_a_file_is_prepared_the_page_says_so_and_a_second_click_does_nothing()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        var go = new TaskCompletionSource();
        var requests = 0;
        await page.RouteAsync(Generate, async route =>
        {
            requests++;
            await go.Task;
            await route.ContinueAsync();
        });
        await page.GotoAsync("/export");
        var excel = page.GetByRole(AriaRole.Button, new() { Name = "Scarica in Excel", Exact = true });
        var status = page.Locator("[data-download-status]");
        await excel.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(status).ToContainTextAsync("Preparo il file");
        await page.Keyboard.PressAsync("Enter"); // The focus is still on the button.
        await Assertions.Expect(excel).ToHaveAttributeAsync("aria-disabled", "true");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        var download = await page.RunAndWaitForDownloadAsync(() =>
        {
            go.SetResult();
            return Task.CompletedTask;
        });
        Assert.Matches("^Elenco-strumenti_.*\\.xlsx$", download.SuggestedFilename);
        Assert.True(new FileInfo(await download.PathAsync()).Length > 1_000);
        await Assertions.Expect(status).ToHaveTextAsync($"File pronto: {download.SuggestedFilename}");
        Assert.Equal(1, requests);
        Assert.Null(await excel.GetAttributeAsync("aria-disabled"));
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task When_there_is_no_file_the_reason_is_shown_and_what_was_chosen_stays()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export");
        var alert = page.Locator("[data-download-status] [role=alert]");
        var csv = page.Locator("button[value=Csv]");
        await page.FillAsync("#titolo", "Da non perdere");
        await page.SelectOptionAsync("#contenuto-file", "InstrumentsAndHistory");
        await csv.ClickAsync();
        await Assertions.Expect(alert).ToContainTextAsync("Un file CSV contiene una sola tabella");
        Assert.Equal("Da non perdere", await page.InputValueAsync("#titolo"));
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        foreach (var (status, body, expected) in ((int, string, string)[])
        [
            (429, "<main><h1>Troppe richieste</h1><p>Aspetta un minuto.</p><p>Codice: <code>abc-1</code></p></main>", "Troppe richieste. Aspetta un minuto. Codice di riferimento: abc-1"),
            (400, "<main><h1>Richiesta non valida</h1></main>", "La pagina è rimasta aperta troppo a lungo"), (502, "", "riprova tra poco"),
        ])
        {
            await page.RouteAsync(Generate, route => route.FulfillAsync(new() { Status = status, ContentType = "text/html", Body = body }));
            await csv.ClickAsync();
            await Assertions.Expect(alert).ToContainTextAsync(expected);
            await page.UnrouteAsync(Generate);
        }

        await context.SetOfflineAsync(true);
        await csv.ClickAsync();
        await Assertions.Expect(alert).ToContainTextAsync("controlla la connessione");
        await context.SetOfflineAsync(false);

        // And then it works again.
        await page.SelectOptionAsync("#contenuto-file", "Instruments");
        var download = await page.RunAndWaitForDownloadAsync(() => csv.ClickAsync());
        Assert.StartsWith("Da-non-perdere_", download.SuggestedFilename, StringComparison.Ordinal);
        await Assertions.Expect(alert).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Req", "FR-043")]
    [Trait("Req", "FR-044")]
    [Trait("Req", "NFR-08")]
    public async Task Values_are_ticked_the_page_says_when_it_is_old_and_the_template_gives_the_file_at_once()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export?f0=department&o0=AnyOf");
        var stale = page.Locator("[data-stale]");
        await Assertions.Expect(stale).ToHaveTextAsync("");
        await page.GetByLabel("Reparto 02", new() { Exact = true }).CheckAsync();
        await page.GetByLabel("Reparto 05", new() { Exact = true }).CheckAsync(); // An ordinary click: the first one is still there.
        await Assertions.Expect(stale).ToContainTextAsync("il file ne terrà conto");
        await page.ClickAsync("text=Aggiorna l'anteprima");
        await page.WaitForURLAsync("**v0=2&v0=5*");
        await Assertions.Expect(stale).ToHaveTextAsync("");
        await page.FillAsync("#modello", "Due reparti");
        await page.ClickAsync("button[value=salva]");
        await page.WaitForURLAsync("**salvato=true*");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        // The same words below the buttons of the lists.
        foreach (var path in (string[])["/strumenti", "/scadenziario"])
        {
            await page.GotoAsync(path);
            await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "CSV", Exact = true }).ClickAsync());
            await Assertions.Expect(page.Locator(".ti-download")).ToContainTextAsync("File pronto:");
            Assert.Empty(await BrowserTests.ViolationsAsync(page));
        }

        foreach (var path in (string[])["/export", "/export/modelli"])
        {
            await page.GotoAsync(path);
            var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Scarica \"Due reparti\" in Excel" }).ClickAsync());
            Assert.EndsWith(".xlsx", download.SuggestedFilename, StringComparison.Ordinal);
            await Assertions.Expect(page.Locator("main")).ToContainTextAsync("File pronto:");
        }
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task An_item_of_a_list_is_changed_in_its_own_row()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/elenchi/ubicazioni");
        Assert.Equal(1, await page.Locator("main input[type=text], main input:not([type])").CountAsync()); // Only the new item.
        await page.GetByRole(AriaRole.Link, new() { Name = "Modifica Armadio 39" }).ClickAsync();
        var name = page.GetByLabel("Nome di Armadio 39");
        await Assertions.Expect(name).ToBeFocusedAsync();
        await Assertions.Expect(name).ToBeInViewportAsync();
        await name.FillAsync("Armadio 40"); // It exists.
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("main [role=alert]")).ToContainTextAsync("Esiste già");
        Assert.Equal("Armadio 40", await name.InputValueAsync());
        await name.FillAsync("Armadio 39 bis");
        await page.GetByLabel("Armadio 39 si può scegliere").UncheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Salva" }).ClickAsync();
        await page.WaitForURLAsync("**/elenchi/ubicazioni?salvato=True&voce=39");
        var row = page.Locator("tr", new() { HasText = "Armadio 39 bis" });
        await Assertions.Expect(row).ToContainTextAsync("No");
        await row.GetByRole(AriaRole.Link).First.ClickAsync();
        await page.WaitForURLAsync("**/strumenti?ubicazione=39");
    }

    [Fact]
    [Trait("Req", "FR-068")]
    public async Task A_colour_is_chosen_by_eye_or_by_code()
    {
        await using var context = await running.SignInAsync("amministratore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/aspetto");
        var picker = page.GetByLabel("Scegli a occhio: colore principale");
        await page.FillAsync("#PrimaryColor", "#12ab34");
        Assert.Equal("#12ab34", await picker.InputValueAsync());
        await page.FillAsync("#PrimaryColor", "#12");
        Assert.Equal("#12ab34", await picker.InputValueAsync());
        await picker.FillAsync("#aa5500");
        Assert.Equal("#AA5500", await page.InputValueAsync("#PrimaryColor"));
    }

    [Theory]
    [Trait("Req", "NFR-08")]
    [InlineData(ColorScheme.Light, 1366)]
    [InlineData(ColorScheme.Dark, 1024)]
    public async Task The_pages_are_accessible_and_never_wider_than_the_window(ColorScheme scheme, int width)
    {
        foreach (var (user, paths) in ((string, string[])[])
        [
            ("gestore", ["/export", "/export?f0=location&o0=AnyOf&v0=3&f1=status&o1=NoneOf&f2=interval&o2=Between&v2=1", "/elenchi/tipi?modifica=2", "/elenchi/ubicazioni", "/riassegna", "/riassegna?da=3&persona=prova", "/preferenze"]),
            ("amministratore", ["/admin", "/admin/invii", "/admin/audit", "/admin/ruoli?role=Reader&text=TI-", "/admin/regole", "/admin/posta", "/admin/aspetto", "/admin/documenti", "/admin/manutenzione", "/admin/connessione"]),
        ])
        {
            await using var context = await running.SignInAsync(user, scheme);
            var page = await context.NewPageAsync();
            await page.SetViewportSizeAsync(width, 768);
            foreach (var path in paths)
            {
                await page.GotoAsync(path);
                Assert.Empty(await BrowserTests.ViolationsAsync(page));
                Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= Math.round(document.documentElement.getBoundingClientRect().width)"), $"{path} is wider than the window.");
            }
        }
    }
}
