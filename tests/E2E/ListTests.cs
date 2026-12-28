using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>What people see of the lists without scrolling, at the smallest supported size (brief §7). A class of its own, so it runs beside the others.</summary>
public class ListTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    private const string Header = "table.ti-instruments thead th";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "FR-001")]
    [Trait("Req", "FR-030")]
    [InlineData("/strumenti", 320, 10)]
    [InlineData("/strumenti?reparto=1&reparto=2&reparto=3&reparto=4&condizione=InUse", 360, 9)]
    [InlineData("/scadenziario?mese=2027-05", 560, 5)]
    public async Task The_list_starts_on_the_first_screen(string path, int top, int rows)
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        var start = await page.Locator("table.ti-instruments").EvaluateAsync<double>("t => t.getBoundingClientRect().top");
        Assert.True(start < top, $"{path} starts at {start}.");
        var visible = await page.Locator("table.ti-instruments tbody tr").EvaluateAllAsync<int>("rows => rows.filter(r => r.getBoundingClientRect().bottom <= window.innerHeight).length");
        Assert.True(visible >= rows, $"{path} shows {visible} rows.");
        // One line for each instrument, two only for those that are away or whose responsible person has a problem.
        Assert.Equal(0, await page.Locator("table.ti-instruments tbody tr:not(:has(.ti-away))").EvaluateAllAsync<int>("rows => rows.filter(r => r.getBoundingClientRect().height > 40).length"));
        Assert.Empty(await BrowserTests.ViolationsAsync(page));
    }

    [Fact]
    [Trait("Req", "NFR-08")]
    [Trait("Req", "FR-001")]
    public async Task The_names_of_the_columns_stay_in_sight_and_never_cover_what_has_the_focus()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti");
        await page.Locator("table.ti-instruments tbody tr").Nth(30).ScrollIntoViewIfNeededAsync();
        Assert.True(await page.EvaluateAsync<bool>("window.scrollY > 300"));
        Assert.InRange(await page.Locator(Header).First.EvaluateAsync<double>("h => h.getBoundingClientRect().top"), -1, 1);

        // Going back with the keyboard each code comes into sight below the header, not under it.
        await page.Locator("table.ti-instruments tbody a").Nth(40).FocusAsync();
        for (var i = 39; i >= 0; i--)
        {
            await page.Keyboard.PressAsync("Shift+Tab");
            // The browser may need a moment to scroll.
            await page.WaitForFunctionAsync(
                """
                () => {
                  const [link, header] = [document.activeElement.getBoundingClientRect(), document.querySelector('table.ti-instruments thead th').getBoundingClientRect()];
                  return link.top >= header.bottom || link.bottom <= header.top;
                }
                """,
                null, new() { Timeout = 3_000 });
        }
    }

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "NFR-08")]
    public async Task A_code_reached_with_the_keyboard_leaves_the_header_also_when_the_browser_does_not_scroll()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti");
        // Beyond the link that leads to the content: when it leaves, the page moves.
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Tab");
        // Half of the code is under the header, and the focus arrives without the scroll of the browser, that at times skips it.
        const string HalfCovered =
            """
            const link = document.querySelectorAll('table.ti-instruments tbody a')[20];
            const header = document.querySelector('table.ti-instruments thead th');
            const place = () => link.getBoundingClientRect().top - header.getBoundingClientRect().bottom;
            window.scrollTo({ top: window.scrollY + link.getBoundingClientRect().top - header.offsetHeight + 8, behavior: 'instant' });
            """;
        var (before, after) = (
            await page.EvaluateAsync<double>($"() => {{ {HalfCovered} return place(); }}"),
            await page.EvaluateAsync<double>($"() => {{ {HalfCovered} link.focus({{ preventScroll: true }}); return place(); }}"));
        Assert.InRange(before, -9, -7);
        Assert.InRange(after, 0, 100);

        // Not with the mouse: the row would move away between the press and the release, and the click would be lost.
        await page.EvaluateAsync("() => document.activeElement.blur()");
        var point = await page.EvaluateAsync<double[]>($"() => {{ {HalfCovered} const box = link.getBoundingClientRect(); return [box.left + 5, box.bottom - 3]; }}");
        await page.Mouse.ClickAsync((float)point[0], (float)point[1], new() { Delay = 200 });
        await page.WaitForURLAsync("**/strumenti/*");
    }

    [Theory]
    [Trait("Req", "NFR-08")]
    [Trait("Req", "FR-001")]
    [InlineData(1366)]
    [InlineData(1200)]
    [InlineData(800)]
    public async Task A_very_long_text_does_not_make_the_page_wider(int width)
    {
        await using (var db = running.Database.NewContext())
        {
            // The longest code and texts there can be, without a space where to break them.
            await db.Database.ExecuteSqlRawAsync(
                """
                IF NOT EXISTS (SELECT 1 FROM app.Location WHERE Id = 900)
                BEGIN
                    INSERT INTO app.Location (Id, Name, IsActive) VALUES (900, REPLICATE(N'L', 100), 1);
                    INSERT INTO app.Department (Id, Name, IsActive) VALUES (900, REPLICATE(N'D', 100), 1);
                    INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (900, REPLICATE(N'T', 100), 1);
                    -- Last in the list and never in the schedule: one row like these makes the columns of all the others narrower.
                    INSERT INTO app.Instrument (Id, Code, Description, Serial, TypeId, DepartmentId, LocationId, SubjectToCalibration, Condition, ConditionSince)
                    VALUES (901, REPLICATE(N'W', 50), REPLICATE(N'x', 200), REPLICATE(N'9', 100), 1, 1, 1, 0, 6, '2026-10-05'),
                           (902, N'WLUNGO-1', N'Calibro', NULL, 900, 900, 900, 0, 1, NULL);
                END;
                """, Token);
        }

        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, 768);
        foreach (var path in (string[])["/strumenti?testo=WWWW", "/strumenti?testo=" + new string('w', 90), "/strumenti?testo=WLUNGO"])
        {
            await page.GotoAsync(path);
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= Math.round(document.documentElement.getBoundingClientRect().width)"), $"{path} at {width} is wider than the window.");
        }
    }

    [Fact]
    [Trait("Req", "FR-001")]
    public async Task From_any_page_a_code_opens_the_card_and_a_filter_is_taken_away_with_a_click()
    {
        await using var context = await running.SignInAsync("operatore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/preferenze");
        var search = page.GetByRole(AriaRole.Search, new() { Name = "Ricerca rapida" });
        var box = search.GetByRole(AriaRole.Searchbox, new() { Name = "Codice dello strumento, o parole da cercare" });
        await box.FillAsync("str-00012");
        await box.PressAsync("Enter"); // What a scanner of labels sends too.
        await page.WaitForURLAsync("**/strumenti/12");

        await box.FillAsync("calibro");
        await search.GetByRole(AriaRole.Button, new() { Name = "Cerca" }).ClickAsync();
        await page.WaitForURLAsync("**/strumenti?testo=calibro");
        Assert.Equal("calibro", await page.InputValueAsync("#testo"));

        await page.SelectOptionAsync("#reparto", new SelectOptionValue { Index = 2 });
        await page.WaitForURLAsync("**reparto=*");
        var active = page.GetByRole(AriaRole.List, new() { Name = "Filtri attivi" });
        await Assertions.Expect(active.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(2);
        await active.GetByRole(AriaRole.Link, new() { Name = "Togli Cerca: calibro" }).ClickAsync();
        await page.WaitForURLAsync(url => !url.Contains("testo=", StringComparison.Ordinal));
        await Assertions.Expect(active.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(1);
        Assert.Equal("", await page.InputValueAsync("#testo"));
        Assert.NotEqual("", await page.InputValueAsync("#reparto"));
    }

    [Theory]
    [Trait("Req", "FR-001")]
    [Trait("Req", "FR-030")]
    [Trait("Req", "NFR-08")]
    [InlineData("/strumenti")]
    [InlineData("/scadenziario")]
    public async Task The_list_follows_what_is_typed_and_the_focus_stays_in_the_field(string path)
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        await Assertions.Expect(page.Locator("text=Filtra >> visible=true")).ToHaveCountAsync(0);
        await page.EvaluateAsync("window.same = true");
        await page.Locator("#testo").PressSequentiallyAsync("calbri", new() { Delay = 30 });
        await Assertions.Expect(page.Locator(".ti-reading")).ToContainTextAsync("Nessuno strumento con calbri");
        await Assertions.Expect(page.Locator("tbody mark").First).ToBeVisibleAsync();
        Assert.EndsWith("testo=calbri", page.Url, StringComparison.Ordinal);
        Assert.True(await page.EvaluateAsync<bool>("window.same && document.activeElement.id === 'testo'")); // The same page, ready for the next letter.
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        await page.Locator("#testo").FillAsync("calibro pippo");
        await page.GetByRole(AriaRole.Link, new() { Name = "senza \"pippo\"" }).ClickAsync();
        await page.WaitForURLAsync("**testo=calibro");
        Assert.Equal("calibro", await page.InputValueAsync("#testo"));
    }

    [Fact]
    [Trait("Req", "FR-001")]
    public async Task Without_scripts_the_list_is_filtered_with_the_button()
    {
        await using var context = await running.Browser.NewContextAsync(new()
        {
            BaseURL = running.Address,
            JavaScriptEnabled = false,
            ExtraHTTPHeaders = [KeyValuePair.Create(ToolsInventory.DevAuth.SimulatedAuthenticationHandler.HeaderName, "lettore")],
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti");
        await page.FillAsync("#testo", "calibri");
        await page.ClickAsync("text=Filtra");
        await page.WaitForURLAsync("**testo=calibri*");
        await Assertions.Expect(page.Locator("tbody mark").First).ToBeVisibleAsync();
    }
}
