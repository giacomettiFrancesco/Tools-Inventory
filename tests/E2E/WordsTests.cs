using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using ToolsInventory.DevAuth;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>What is seen of the home page, of the forms and of the messages, on a site of their own.</summary>
public class WordsTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "FR-013")]
    [Trait("Req", "NFR-08")]
    [InlineData(1366, 768, ColorScheme.Light)]
    [InlineData(1024, 768, ColorScheme.Dark)]
    public async Task The_whole_company_is_on_the_first_screen_of_the_home_page(int width, int height, ColorScheme scheme)
    {
        await using var context = await running.SignInAsync("lettore", scheme);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, height);
        await page.GotoAsync("/");
        var rows = page.Locator(".ti-departments tbody tr");
        await Assertions.Expect(rows).ToHaveCountAsync(12);
        await Assertions.Expect(rows.Last).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.Equal(5, await page.Locator(".ti-counter").CountAsync());
        Assert.Single((await page.Locator(".ti-counter").EvaluateAllAsync<double[]>("all => all.map(c => c.getBoundingClientRect().top)")).Distinct()); // One line.
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        // What a number says is what it opens.
        var number = page.Locator(".ti-departments tbody a").Nth(1);
        var expected = await number.InnerTextAsync();
        await number.ClickAsync();
        await Assertions.Expect(page.Locator(".ti-bar p[role=status]")).ToContainTextAsync(new Regex($"^{expected} strument[oi], "));
    }

    [Fact]
    [Trait("Req", "NFR-08")]
    public async Task The_whole_menu_of_a_manager_is_on_one_line()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(1024, 768);
        await page.GotoAsync("/preferenze");
        Assert.InRange((await page.Locator(".ti-header").BoundingBoxAsync())!.Height, 1, 70); // Also the name of the user.
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task A_calibration_after_another_fits_one_screen_also_with_something_to_confirm()
    {
        await using var context = await running.SignInAsync("operatore");
        var page = await context.NewPageAsync();
        await using (var db = running.Database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE app.Instrument SET Condition = 1, ConditionSince = NULL, ConditionNote = NULL WHERE Id IN (30, 31);", Token);
        }

        // The number of any calibration already recorded: the page says it only if it is true.
        int number;
        await using (var db = running.Database.NewContext())
        {
            number = await db.Calibrations.Where(c => c.InstrumentId == 30 && c.Number != null).Select(c => c.Number!.Value).FirstAsync(Token);
        }

        await page.GotoAsync($"/strumenti/31/taratura?dopo=30&numero={number}");
        await Assertions.Expect(page.Locator("main > [role=status]")).ToContainTextAsync("registrata");
        await Assertions.Expect(page.Locator("#InTolerance-about")).ToHaveTextAsync("Che cosa dice il certificato");
        await Assertions.Expect(page.Locator("#Suitable-about")).ToHaveTextAsync("Se lo strumento si può usare");
        await page.CheckAsync("#InTolerance-False");
        await page.CheckAsync("#Suitable-True");
        await Assertions.Expect(page.GetByLabel("Esito e decisione sono in contrasto: confermo, e spiego il motivo nelle note.", new() { Exact = true })).ToBeVisibleAsync();
        foreach (var part in (string[])["h1", "main > [role=status]", "#Confirmed", "#Notes", "#Document", "main button[type=submit] >> nth=0"])
        {
            await Assertions.Expect(page.Locator(part)).ToBeInViewportAsync(new() { Ratio = 1 });
        }

        Assert.Empty(await BrowserTests.ViolationsAsync(page));
    }

    [Fact]
    [Trait("Req", "FR-002")]
    [Trait("Req", "NFR-08")]
    public async Task The_fields_of_an_instrument_stay_on_their_lines_and_the_lists_keep_their_arrow()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/nuovo");
        var (box, field) = (await BoxAsync("#SubjectToCalibration"), await BoxAsync("#IntervalMonths"));
        Assert.InRange(Math.Abs(box.Y + (box.Height / 2) - field.Y - (field.Height / 2)), 0, 2);
        // The second row of columns is that of the first ones, and the people beside the place.
        Assert.Equal((await BoxAsync("#Resolution")).X, box.X, 1f);
        Assert.Equal((await BoxAsync("#DepartmentId")).X, field.X, 1f);
        Assert.Equal((await BoxAsync("#LocationId")).Y, (await BoxAsync("#Responsible")).Y, 1f);
        Assert.Equal((await BoxAsync("#LocationId")).X, (await BoxAsync("#FirstDueDate")).X, 1f);
        Assert.Equal((await BoxAsync("#LocationId")).Width, (await BoxAsync("#FirstDueDate")).Width, 1f);

        // After the type, the last code used for it.
        var note = page.Locator("[data-note-of=TypeId]");
        await Assertions.Expect(note).ToHaveTextAsync("");
        await page.SelectOptionAsync("#TypeId", "1");
        await Assertions.Expect(note).ToContainTextAsync("Ultimo codice usato: STR-00");

        await page.ClickAsync("main button[type=submit]");
        await Assertions.Expect(page.Locator("#DepartmentId.is-invalid")).ToBeVisibleAsync();
        Assert.Contains("chevron", await page.EvaluateAsync<string>("getComputedStyle(document.getElementById('DepartmentId')).backgroundImage"), StringComparison.Ordinal);
        await Assertions.Expect(note).ToContainTextAsync("Ultimo codice usato: STR-00");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        async Task<LocatorBoundingBoxResult> BoxAsync(string part) => (await page.Locator(part).BoundingBoxAsync())!;
    }

    [Fact]
    [Trait("Req", "FR-030")]
    [Trait("Req", "NFR-08")]
    public async Task The_months_are_equally_wide_and_the_chosen_one_is_a_filled_cell()
    {
        foreach (var scheme in (ColorScheme[])[ColorScheme.Light, ColorScheme.Dark])
        {
            await using var context = await running.SignInAsync("lettore", scheme);
            var page = await context.NewPageAsync();
            await page.GotoAsync("/scadenziario");
            await page.Locator(".ti-months td a").First.ClickAsync();
            var chosen = page.Locator(".ti-months td:has(a[aria-current])");
            await Assertions.Expect(chosen).ToHaveCountAsync(1);
            var widths = await page.Locator(".ti-months thead th").EvaluateAllAsync<double[]>("all => all.slice(1, 13).map(c => c.getBoundingClientRect().width)");
            Assert.InRange(widths.Max() - widths.Min(), 0, 1);
            const string Background = "c => getComputedStyle(c).backgroundColor";
            Assert.NotEqual(await page.Locator(".ti-months td").Last.EvaluateAsync<string>(Background), await chosen.EvaluateAsync<string>(Background));
            Assert.Contains("◀", await chosen.Locator("a").EvaluateAsync<string>("a => getComputedStyle(a, '::after').content"), StringComparison.Ordinal);
            Assert.Empty(await BrowserTests.ViolationsAsync(page));
        }
    }

    [Fact]
    [Trait("Req", "NFR-08")]
    public async Task A_page_that_scrolls_is_not_shifted_sideways()
    {
        await using var browser = await running.LaunchAsync(["--hide-scrollbars"]);
        await using var context = await running.SignInAsync("gestore", browser: browser);
        var page = await context.NewPageAsync();
        var positions = new List<double>();
        foreach (var path in (string[])["/strumenti", "/preferenze"])
        {
            await page.GotoAsync(path);
            positions.Add(await page.EvaluateAsync<double>("document.querySelector('header .nav-link[href=\"/preferenze\"]').getBoundingClientRect().right"));
        }

        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollHeight <= window.innerHeight"), "The second page should be a short one.");
        Assert.Equal(positions[0], positions[1], 0.5);
    }

    [Fact]
    [Trait("Req", "FR-005")]
    public async Task The_result_of_a_calibration_stays_on_one_line()
    {
        await using (var db = running.Database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE app.Calibration SET Notes = REPLICATE(N'Una nota lunga che prende molto posto. ', 8) WHERE InstrumentId = 7;", Token);
        }

        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(1024, 768);
        await page.GotoAsync("/strumenti/7");
        var cells = page.Locator(".ti-calibrations tbody td:nth-child(3), .ti-calibrations tbody td:nth-child(4), .ti-calibrations tbody td:last-child");
        Assert.True(await cells.CountAsync() > 0);
        await page.EvaluateAsync("document.querySelectorAll('.visually-hidden').forEach(e => e.remove())"); // Its box is one pixel wide, its text is not.
        Assert.Equal("", await cells.EvaluateAllAsync<string>("all => all.filter(c => { const text = document.createRange(); text.selectNodeContents(c); return new Set([...text.getClientRects()].filter(r => r.width > 1).map(r => Math.round(r.top))).size > 1; }).map(c => c.outerHTML).join()"));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= Math.round(document.documentElement.getBoundingClientRect().width)"));
    }

    [Fact]
    [Trait("Req", "FR-004")]
    [Trait("Req", "NFR-08")]
    public async Task In_a_long_list_the_reason_and_the_saved_row_are_where_one_is_looking()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/elenchi/ubicazioni?modifica=38");
        var name = page.GetByLabel("Nome di Armadio 38");
        await name.FillAsync("Armadio 01");
        await page.Keyboard.PressAsync("Enter");
        var reason = page.Locator("#name-error");
        await Assertions.Expect(reason).ToContainTextAsync("Esiste già");
        await Assertions.Expect(reason).ToBeInViewportAsync(new() { Ratio = 1 });
        await Assertions.Expect(name).ToBeFocusedAsync();
        await Assertions.Expect(name).ToHaveAttributeAsync("aria-invalid", "true");
        await Assertions.Expect(name).ToHaveAttributeAsync("aria-describedby", "name-error");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        await name.FillAsync("Armadio 38 bis");
        await page.Keyboard.PressAsync("Enter");
        var again = page.GetByRole(AriaRole.Link, new() { Name = "Modifica Armadio 38 bis" });
        await Assertions.Expect(again).ToBeFocusedAsync();
        await Assertions.Expect(again).ToBeInViewportAsync(new() { Ratio = 1 });
        await Assertions.Expect(page.Locator("tr", new() { HasText = "Armadio 38 bis" })).ToContainTextAsync("Salvato");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));
        // The buttons of the rows are at the end of their line.
        foreach (var path in (string[])["/elenchi/ubicazioni", "/riassegna"])
        {
            await page.GotoAsync(path);
            Assert.True(await page.Locator("tbody td:last-child .btn").First.EvaluateAsync<bool>("b => b.closest('table').getBoundingClientRect().right - b.getBoundingClientRect().right < 20"), path);
        }
    }

    [Theory]
    [Trait("Req", "NFR-08")]
    [InlineData("amministratore", "/admin")]
    [InlineData("amministratore", "/admin/ruoli")]
    [InlineData("amministratore", "/admin/manutenzione")]
    [InlineData("gestore", "/riassegna")]
    [InlineData("gestore", "/")]
    [InlineData("gestore", "/elenchi/ubicazioni?modifica=5")]
    public async Task At_four_times_the_size_no_page_is_wider_than_the_window(string user, string path)
    {
        await using var context = await running.SignInAsync(user);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(320, 640);
        await page.GotoAsync(path);
        Assert.Equal(0, await page.EvaluateAsync<int>("document.documentElement.scrollWidth - Math.round(document.documentElement.getBoundingClientRect().width)"));
    }

    [Fact]
    [Trait("Req", "FR-067")]
    [Trait("Req", "NFR-08")]
    public async Task After_a_maintenance_the_page_that_was_wanted_opens_by_itself()
    {
        await using var administrator = await running.SignInAsync("amministratore");
        var panel = await administrator.NewPageAsync();
        await panel.GotoAsync("/admin/manutenzione");
        await panel.ClickAsync("text=Attiva la manutenzione");
        await Assertions.Expect(panel.Locator("main")).ToContainTextAsync("attiva");
        try
        {
            await using var context = await running.SignInAsync("lettore");
            var page = await context.NewPageAsync();
            await page.Clock.InstallAsync();
            await page.GotoAsync("/strumenti?stato=Expired");
            var heading = page.Locator("h1");
            await Assertions.Expect(heading).ToHaveTextAsync("Manutenzione in corso");
            Assert.Equal(0, await page.Locator("header a[href]").CountAsync());
            Assert.Empty(await BrowserTests.ViolationsAsync(page));
            await page.RunAndWaitForResponseAsync(() => page.Clock.RunForAsync(10_000), "**/preferenze"); // Still closed.
            await Assertions.Expect(heading).ToHaveTextAsync("Manutenzione in corso");

            // Without scripts the browser does it, after half a minute: here after one second.
            await using var plain = await running.Browser.NewContextAsync(new()
            {
                BaseURL = running.Address,
                JavaScriptEnabled = false,
                ExtraHTTPHeaders = [KeyValuePair.Create(SimulatedAuthenticationHandler.HeaderName, "lettore")],
            });
            var still = await plain.NewPageAsync();
            await still.RouteAsync("**/scadenziario**", async route =>
            {
                var response = await route.FetchAsync();
                await route.FulfillAsync(new() { Response = response, Body = (await response.TextAsync()).Replace("content=\"30;", "content=\"1;", StringComparison.Ordinal) });
            });
            await still.GotoAsync("/scadenziario?vista=Scaduti");
            await Assertions.Expect(still.Locator("h1")).ToHaveTextAsync("Manutenzione in corso");

            await panel.ClickAsync("text=Termina la manutenzione");
            await Assertions.Expect(panel.Locator("main .alert-success")).ToHaveTextAsync("Il sito è di nuovo aperto.");
            await page.Clock.RunForAsync(10_000);
            await Assertions.Expect(heading).ToHaveTextAsync("Strumenti");
            Assert.EndsWith("/strumenti?stato=Expired", page.Url, StringComparison.Ordinal);
            await Assertions.Expect(still.Locator("h1")).ToHaveTextAsync("Scadenziario");
            Assert.EndsWith("/scadenziario?vista=Scaduti", still.Url, StringComparison.Ordinal);
        }
        finally
        {
            await using var db = running.Database.NewContext();
            await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET MaintenanceOn = 0, MaintenanceMessage = NULL;", CancellationToken.None);
        }
    }
}
