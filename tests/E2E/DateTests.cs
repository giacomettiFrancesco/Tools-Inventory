using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using ToolsInventory.DevAuth;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>Dates are written as in Italy, also for whoever has a browser in another language.</summary>
[Trait("Req", "NFR-08")]
public class DateTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    private const string Shown = "#FirstDueDate-testo", Sent = "#FirstDueDate";

    [Theory]
    [Trait("Req", "FR-001")]
    [InlineData("en-US")]
    [InlineData("it-IT")]
    public async Task A_date_is_written_and_read_as_in_italy_whatever_the_language_of_the_browser(string language)
    {
        await using var context = await EnterAsync(language);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/nuovo");
        var date = page.GetByLabel("Prima scadenza", new() { Exact = true });
        Assert.Equal("gg/mm/aaaa", await date.GetAttributeAsync("placeholder"));
        await date.PressSequentiallyAsync("29122026"); // The bars come by themselves.
        await Assertions.Expect(date).ToHaveValueAsync("29/12/2026");
        await Assertions.Expect(page.Locator(Sent)).ToHaveValueAsync("2026-12-29");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));

        var code = $"DATA-{language}";
        await page.FillAsync("#Code", code);
        await page.FillAsync("#Description", "Prova delle date");
        foreach (var list in (string[])["#TypeId", "#DepartmentId", "#LocationId"])
        {
            await page.SelectOptionAsync(list, new SelectOptionValue { Index = 1 });
        }

        await page.FillAsync("#IntervalMonths", "12");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salva", Exact = true }).ClickAsync();
        await page.WaitForURLAsync("**?salvato=*");
        await using var db = running.Database.NewContext();
        Assert.Equal(new DateOnly(2026, 12, 29), await db.Instruments.Where(i => i.Code == code).Select(i => i.FirstDueDate).SingleAsync(TestContext.Current.CancellationToken));
        await page.GotoAsync(new Uri(page.Url).AbsolutePath + "/modifica");
        await Assertions.Expect(page.Locator(Shown)).ToHaveValueAsync("29/12/2026");
    }

    [Theory]
    [Trait("Req", "FR-001")]
    [InlineData("1/2/2026", "01/02/2026")]
    [InlineData("1.2.26", "01/02/2026")]
    [InlineData("01-02-2026", "01/02/2026")]
    [InlineData("2026-02-01", "01/02/2026")] // Copied from somewhere else.
    [InlineData("29/02/2028", "29/02/2028")]
    [InlineData("", "")]
    public async Task Other_ways_of_writing_a_date_are_understood(string typed, string shown)
    {
        await using var context = await EnterAsync("en-US");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/nuovo");
        await page.FillAsync(Shown, typed);
        await page.PressAsync(Shown, "Tab");
        await Assertions.Expect(page.Locator(Shown)).ToHaveValueAsync(shown);
        await Assertions.Expect(page.Locator(Sent)).ToHaveValueAsync(shown.Length == 0 ? "" : string.Join('-', shown.Split('/').Reverse()));
    }

    [Theory]
    [Trait("Req", "FR-001")]
    [InlineData("31/02/2026")]
    [InlineData("12/29/2026")] // As in America: guessing would record another day.
    [InlineData("domani")]
    public async Task What_is_not_a_date_is_never_sent_as_if_nothing_had_been_written(string typed)
    {
        await using var context = await EnterAsync("en-US");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/nuovo");
        var posted = false;
        page.Request += (_, request) => posted |= request.Method == "POST";
        await page.FillAsync("#Code", "DATA-NO");
        await page.FillAsync(Shown, typed);
        await page.GetByRole(AriaRole.Button, new() { Name = "Salva", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(Shown)).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator(Shown)).ToHaveValueAsync(typed);
        Assert.Contains("gg/mm/aaaa", await page.Locator(Shown).EvaluateAsync<string>("e => e.validationMessage"), StringComparison.Ordinal);
        Assert.False(posted);

        // Taken away, the form goes: the server says what is missing.
        await page.FillAsync(Shown, "");
        await page.GetByRole(AriaRole.Button, new() { Name = "Salva", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("main > .alert-danger, form .alert-danger, .alert-danger").First).ToBeVisibleAsync();
        Assert.True(posted);
    }

    [Fact]
    [Trait("Req", "FR-003")]
    [Trait("Req", "FR-020")]
    public async Task The_other_scripts_and_the_messages_of_the_server_follow_the_date_that_is_read()
    {
        await using var context = await EnterAsync("en-US");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/7/taratura");
        var shown = page.Locator("#Date-testo");
        await Assertions.Expect(shown).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^[0-9]{2}/[0-9]{2}/[0-9]{4}$")); // The day proposed.
        await shown.FillAsync("01/12/2026");
        await shown.PressAsync("Tab");
        await Assertions.Expect(page.Locator("[data-new-due]")).ToContainTextAsync("con data 01/12/2026");
        await page.EvaluateAsync("document.querySelector('#Date').classList.add('is-invalid')"); // As after an answer of the server.
        await Assertions.Expect(shown).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("is-invalid"));

        // The calendar opens on the field of the browser, which nobody reaches otherwise.
        await page.EvaluateAsync("() => { HTMLInputElement.prototype.showPicker = function () { this.dataset.opened = 'yes'; }; }");
        await page.GetByRole(AriaRole.Button, new() { Name = "Calendario: Data" }).ClickAsync();
        await Assertions.Expect(page.Locator("#Date")).ToHaveAttributeAsync("data-opened", "yes");
        await page.FillAsync("#Date", "2026-11-30"); // Chosen there.
        await Assertions.Expect(shown).ToHaveValueAsync("30/11/2026");

        // A limit of the page is said in the same way.
        await page.GotoAsync("/strumenti/7#to");
        await page.SelectOptionAsync("#to", "OnLoan");
        await page.FillAsync("#since-testo", "01/01/2999");
        Assert.StartsWith("Al massimo il ", await page.Locator("#since-testo").EvaluateAsync<string>("e => e.validationMessage"), StringComparison.Ordinal);
    }

    private Task<IBrowserContext> EnterAsync(string language) => running.Browser.NewContextAsync(new()
    {
        BaseURL = running.Address,
        Locale = language,
        ViewportSize = new() { Width = 1366, Height = 768 },
        ExtraHTTPHeaders = [KeyValuePair.Create(SimulatedAuthenticationHandler.HeaderName, "operatore")],
    });
}
