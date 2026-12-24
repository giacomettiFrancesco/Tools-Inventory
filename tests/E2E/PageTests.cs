using System.Text.RegularExpressions;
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
        var status = page.Locator("#export [data-download-status]");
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
        await Assertions.Expect(status).ToHaveTextAsync($"File scaricato: {download.SuggestedFilename}");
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
        var alert = page.Locator("#export [data-download-status] [role=alert]");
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

        // The pages that the site really shows: another structure would leave their reason and their reference unread. Only a real
        // error has a reference. The first one comes with another status, because the script has words of its own for a 400.
        foreach (var (path, status, shown, expected) in ((string, int, int, string)[])
        [
            ("/strumenti?tipo=abc", 400, 500, @"^\S.+\. \S.+\. Codice di riferimento: (?!nessuno)\S+$"),
            ("/inesistente", 404, 404, @"^Pagina non trovata\. L'indirizzo non esiste o non è più valido\.$"),
        ])
        {
            var real = await context.APIRequest.GetAsync(path);
            Assert.Equal(status, real.Status);
            await page.RouteAsync(Generate, async route => await route.FulfillAsync(new() { Status = shown, ContentType = "text/html", Body = await real.TextAsync() }));
            await csv.ClickAsync();
            await Assertions.Expect(alert).ToHaveTextAsync(new Regex(expected));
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
        await Assertions.Expect(alert).ToBeEmptyAsync();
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
            await Assertions.Expect(page.Locator(".ti-download")).ToContainTextAsync("File scaricato:");
            // The bar has not moved: the button is again under the mouse, and its colours are the ones to look at.
            await page.WaitForFunctionAsync("() => document.querySelector('button[value=Csv]').matches(':hover')");
            Assert.Empty(await BrowserTests.ViolationsAsync(page));
        }

        foreach (var path in (string[])["/export", "/export/modelli"])
        {
            await page.GotoAsync(path);
            var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Scarica \"Due reparti\" in Excel" }).ClickAsync());
            Assert.EndsWith(".xlsx", download.SuggestedFilename, StringComparison.Ordinal);
            await Assertions.Expect(page.Locator("main")).ToContainTextAsync("File scaricato:");
        }
    }

    [Theory]
    [Trait("Req", "FR-041")]
    [Trait("Req", "NFR-08")]
    [InlineData("/strumenti?testo=metro")]
    [InlineData("/scadenziario")]
    public async Task The_export_bar_stays_where_it_is_and_the_message_has_a_line_of_its_own(string path)
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        var bar = page.GetByRole(AriaRole.Form, new() { Name = "Esporta questo elenco" });
        var before = await BoxAsync(bar);
        // A screen reader says what changes in a place that it already knows: the two are there before there is anything to say.
        var status = await page.Locator("[data-download-status] [role=status]").ElementHandleAsync();
        Assert.Equal(1, await page.Locator("[data-download-status] [role=alert]").CountAsync());
        var download = await page.RunAndWaitForDownloadAsync(() => bar.GetByRole(AriaRole.Button, new() { Name = "CSV" }).ClickAsync());
        await Assertions.Expect(page.Locator("[data-download-status]")).ToHaveTextAsync($"File scaricato: {download.SuggestedFilename}");
        Assert.Equal($"File scaricato: {download.SuggestedFilename}", await status.TextContentAsync()); // The same element.
        Assert.Equal(before, await BoxAsync(bar));
        var message = await BoxAsync(page.Locator("[data-download-status]"));
        Assert.True(message.Y >= before.Y + before.Height, "The message is beside the buttons.");
        const string look = "e => getComputedStyle(e).fontSize + getComputedStyle(e).color";
        Assert.Equal(await page.Locator("body").EvaluateAsync<string>(look), await page.Locator("[data-download-status] [role=status]").EvaluateAsync<string>(look));

        static async Task<(float X, float Y, float Width, float Height)> BoxAsync(ILocator locator) => await locator.BoundingBoxAsync() is { } box ? (box.X, box.Y, box.Width, box.Height) : default;
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task A_condition_just_added_is_not_a_mistake_until_the_preview_is_asked_for()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export");
        await page.SelectOptionAsync("#aggiungi", "department");
        await page.ClickAsync("button[value=aggiungi]");
        var condition = page.Locator("[data-condition]");
        await Assertions.Expect(condition).ToContainTextAsync("Non conta ancora: spunta almeno una voce.");
        await Assertions.Expect(condition.Locator(".ti-status-warning")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("200 strumenti"); // It is ignored, as it says.
        await page.ClickAsync("text=Aggiorna l'anteprima");
        await Assertions.Expect(condition.Locator(".ti-status-warning")).ToContainTextAsync("Da completare o correggere");
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task Rows_chosen_by_hand_do_not_outlive_the_conditions_they_were_found_with()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export?f0=status&o0=AnyOf&v0=Valid");
        var said = page.Locator("[data-chosen-text]");
        var boxes = page.Locator("[data-selection] tbody input[type=checkbox]");
        await boxes.Nth(0).CheckAsync();
        await boxes.Nth(1).CheckAsync();
        await Assertions.Expect(said).ToHaveTextAsync("Solo le 2 righe scelte");
        await page.SelectOptionAsync("#ordine", "Description"); // Not a condition: the same rows, in another order.
        await Assertions.Expect(said).ToHaveTextAsync("Solo le 2 righe scelte");

        await page.GetByLabel("Valido", new() { Exact = true }).UncheckAsync();
        await page.GetByLabel("Scaduto", new() { Exact = true }).CheckAsync();
        await Assertions.Expect(said).ToContainTextAsync("le righe scelte a mano non valgono più");
        Assert.Equal(0, await page.Locator("[data-selection] tbody input:checked").CountAsync());
        Assert.Equal("", await page.InputValueAsync("[data-chosen-rows]"));
        Assert.False(await page.IsVisibleAsync("[data-chosen-clear]"));
        // The file has all of them, and there is one.
        var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("button[value=Csv]"));
        Assert.True((await File.ReadAllLinesAsync(await download.PathAsync(), TestContext.Current.CancellationToken)).Count(l => l.StartsWith("STR-", StringComparison.Ordinal)) > 2);

        // With a button that changes them too, after the page has come back.
        await page.GotoAsync("/export?f0=status&o0=AnyOf&v0=Valid");
        await boxes.Nth(0).CheckAsync();
        await page.ClickAsync("button[value=togli-0]");
        await Assertions.Expect(said).ToContainTextAsync("non valgono più");
        await page.ReloadAsync();
        await Assertions.Expect(said).ToHaveTextAsync(""); // Said once.
    }

    [Fact]
    [Trait("Req", "FR-044")]
    [Trait("Req", "NFR-08")]
    public async Task The_page_says_once_that_it_is_old_and_hides_the_columns_when_they_do_not_count()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/export");
        await page.EvaluateAsync("window.said = 0; new MutationObserver(() => window.said++).observe(document.querySelector('[data-stale]'), { childList: true, characterData: true, subtree: true });");
        await page.UncheckAsync("#col-serial");
        await page.UncheckAsync("#col-type");
        await page.CheckAsync("#inverso");
        await Assertions.Expect(page.Locator("[data-stale]")).ToContainTextAsync("Hai cambiato qualcosa");
        Assert.Equal(1, await page.EvaluateAsync<int>("window.said"));

        await page.SelectOptionAsync("#contenuto-file", "History");
        Assert.False(await page.IsVisibleAsync("[data-columns]"));
        await Assertions.Expect(page.GetByText("Lo storico ha sempre le stesse colonne: Codice; Descrizione; Numero")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Il file ha una riga per ogni taratura, con colonne fisse")).ToBeVisibleAsync();
        await page.SelectOptionAsync("#contenuto-file", "InstrumentsAndHistory");
        Assert.True(await page.IsVisibleAsync("[data-columns]"));
        Assert.False(await page.IsCheckedAsync("#col-serial")); // The choice is still the one that was made.
        Assert.Empty(await BrowserTests.ViolationsAsync(page));
    }

    [Fact]
    [Trait("Req", "NFR-08")]
    public async Task Each_icon_is_a_drawing_of_the_file_and_stays_visible_with_the_colours_of_windows()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti");
        // The style sheet says how many drawings there are, one beside the other: a wrong number would cut all of them.
        var problems = await page.EvaluateAsync<string[]>(
            """
            async () => {
              const css = await (await fetch(document.querySelector('link[href*="site.css"]').href)).text();
              const count = Number(/icons\.svg"\) .*? \/ (\d+)em/.exec(css)[1]);
              const file = new DOMParser().parseFromString(await (await fetch("/img/icons.svg")).text(), "image/svg+xml").documentElement;
              const used = [...css.matchAll(/--ti-icon: (\d+)/g)].map((m) => Number(m[1]));
              return [
                file.getAttribute("viewBox") === `0 0 ${count * 24} 24` && file.children.length === count ? "" : "The file has another number of drawings.",
                Math.max(...used) < count ? "" : "There is no drawing with that number.",
              ].filter((p) => p);
            }
            """);
        Assert.Empty(problems);

        await page.EmulateMediaAsync(new() { ForcedColors = ForcedColors.Active });
        foreach (var part in (string[])[".nav-link", ".ti-status", ".btn-primary[href]"])
        {
            Assert.True(await page.Locator(part).First.EvaluateAsync<bool>("e => { const [sign, behind] = [getComputedStyle(e, '::before').backgroundColor, getComputedStyle(document.body).backgroundColor]; return sign !== behind && !sign.startsWith('rgba'); }"), $"The icon of {part} cannot be seen.");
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

    [Theory]
    [Trait("Req", "FR-068")]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task The_preview_shows_the_logo_of_each_theme_whatever_the_theme_of_the_page(ColorScheme scheme)
    {
        await using var context = await running.SignInAsync("amministratore", scheme);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/aspetto");
        var picture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        await page.SetInputFilesAsync("#Logo", new FilePayload { Name = "a.png", MimeType = "image/png", Buffer = picture });
        await page.SetInputFilesAsync("#DarkLogo", new FilePayload { Name = "b.png", MimeType = "image/png", Buffer = picture });
        await page.ClickAsync("text=Salva la bozza e mostra l'anteprima"); // A draft: only this person sees it.
        await page.WaitForURLAsync("**/anteprima");
        foreach (var (theme, shown, hidden) in new[] { ("light", ".ti-logo-light", ".ti-logo-dark"), ("dark", ".ti-logo-dark", ".ti-logo-light") })
        {
            var sample = page.Locator($".ti-preview[data-bs-theme={theme}]").First;
            Assert.NotEqual("none", await sample.Locator(shown).First.EvaluateAsync<string>("e => getComputedStyle(e).display"));
            Assert.Equal("none", await sample.Locator(hidden).First.EvaluateAsync<string>("e => getComputedStyle(e).display"));
        }
    }
}
