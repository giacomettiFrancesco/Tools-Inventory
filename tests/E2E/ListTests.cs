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
    [InlineData("/strumenti", 384, 8)]
    [InlineData("/strumenti?reparto=1&reparto=2&reparto=3&reparto=4&condizione=InUse", 384, 7)]
    [InlineData("/scadenziario?mese=2027-05", 560, 3)]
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
            var hidden = await page.EvaluateAsync<string>(
                """
                () => {
                  const [link, header] = [document.activeElement.getBoundingClientRect(), document.querySelector('table.ti-instruments thead th').getBoundingClientRect()];
                  return link.top < header.bottom && link.bottom > header.top ? `${document.activeElement.textContent}: ${link.top} under ${header.bottom}` : '';
                }
                """);
            Assert.Equal("", hidden);
        }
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
                "UPDATE app.Instrument SET Code = REPLICATE(N'W', 50), Description = REPLICATE(N'x', 200), Serial = REPLICATE(N'9', 100), Condition = 6, ConditionSince = '2026-10-05' WHERE Id = 200;", Token);
        }

        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, 768);
        foreach (var path in (string[])["/strumenti?testo=WWWW", "/strumenti?testo=" + new string('w', 90)])
        {
            await page.GotoAsync(path);
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), $"{path} at {width} is wider than the window.");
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
        await page.ClickAsync("text=Filtra");
        await page.WaitForURLAsync("**reparto=*");
        var active = page.GetByRole(AriaRole.List, new() { Name = "Filtri attivi" });
        await Assertions.Expect(active.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(2);
        await active.GetByRole(AriaRole.Link, new() { Name = "Togli Cerca: calibro" }).ClickAsync();
        await page.WaitForURLAsync(url => !url.Contains("testo=", StringComparison.Ordinal));
        await Assertions.Expect(active.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(1);
        Assert.Equal("", await page.InputValueAsync("#testo"));
        Assert.NotEqual("", await page.InputValueAsync("#reparto"));
    }
}
