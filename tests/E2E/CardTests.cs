using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using ToolsInventory.DevAuth;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>The card of an instrument and the forms opened from it, on a site of their own.</summary>
public class CardTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    [Fact]
    [Trait("Req", "FR-010")]
    [Trait("Req", "FR-002")]
    [Trait("Req", "NFR-08")]
    public async Task The_responsible_is_chosen_with_the_keyboard_while_the_name_is_typed()
    {
        await using var context = await running.SignInAsync("operatore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/15/modifica");
        var field = page.GetByRole(AriaRole.Combobox, new() { Name = "Responsabile" });
        await field.FillAsync("");
        await field.PressSequentiallyAsync("ferr", new() { Delay = 30 });
        var option = page.GetByRole(AriaRole.Option, new() { Name = "Giulia Ferri" });
        await Assertions.Expect(option).ToBeVisibleAsync();
        await field.PressAsync("ArrowDown");
        await Assertions.Expect(option).ToHaveAttributeAsync("aria-selected", "true");
        Assert.Empty(await BrowserTests.ViolationsAsync(page));
        await field.PressAsync("Enter"); // It chooses, and does not send the form.
        await Assertions.Expect(field).ToHaveValueAsync("Giulia Ferri");
        await Assertions.Expect(option).ToBeHiddenAsync();
        await page.ClickAsync("main button[type=submit]");
        await page.WaitForURLAsync("**/strumenti/15?salvato=Dati");
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("Giulia Ferri");

        // With the mouse; and a name changed after the choice is no longer that person.
        await page.GotoAsync("/strumenti/15/modifica");
        await field.FillAsync("conti");
        await page.GetByRole(AriaRole.Option, new() { Name = "Paolo Conti" }).ClickAsync();
        Assert.NotEqual("", await page.InputValueAsync("input[name=ResponsibleSid]"));
        await field.PressSequentiallyAsync("x");
        Assert.Equal("", await page.InputValueAsync("input[name=ResponsibleSid]"));
        await Assertions.Expect(page.Locator(".ti-people")).ToContainTextAsync("Nessuna persona trovata");
        await field.PressAsync("Escape");
        await page.ClickAsync("main button[type=submit]");
        await Assertions.Expect(page.Locator("#Responsible-help")).ToContainTextAsync("Nessuna persona con questo nome");
    }

    [Fact]
    [Trait("Req", "FR-065")]
    public async Task User_and_password_of_the_mail_server_appear_only_when_they_are_needed()
    {
        await using var context = await running.SignInAsync("amministratore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/admin/posta");
        await Assertions.Expect(page.Locator("#Password")).ToBeHiddenAsync();
        await page.CheckAsync("#WithPassword");
        await Assertions.Expect(page.Locator("#UserName")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#Password")).ToBeVisibleAsync();
        Assert.Empty(await BrowserTests.ViolationsAsync(page));
    }

    [Fact]
    [Trait("Req", "FR-005")]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-002")]
    public async Task On_the_smallest_screen_what_matters_is_in_sight_without_scrolling()
    {
        await using var context = await running.SignInAsync("gestore"); // 1366 x 768, as in the brief, with the notice of the test copy.
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/7");
        await Assertions.Expect(page.Locator("#tarature ~ .table-responsive tbody tr").First).ToBeInViewportAsync(new() { Ratio = 1 });

        // One click from the card to the form, another one to record it.
        await page.GetByRole(AriaRole.Link, new() { Name = "Registra taratura" }).ClickAsync();
        foreach (var part in (string[])["#Date", "#InTolerance-True", "#Suitable-True", "#Notes", "#Document", ".ti-recap", "main button[type=submit] >> nth=0"])
        {
            await Assertions.Expect(page.Locator(part)).ToBeInViewportAsync(new() { Ratio = 1 });
        }

        foreach (var path in (string[])["/strumenti/7/modifica", "/strumenti/nuovo"])
        {
            await page.GotoAsync(path);
            await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Salva" })).ToBeInViewportAsync(new() { Ratio = 1 });
        }
    }

    [Fact]
    [Trait("Req", "FR-005")]
    [Trait("Req", "FR-022")]
    [Trait("Req", "NFR-08")]
    public async Task The_scale_of_the_card_goes_up_to_the_due_date_and_only_draws_what_is_already_written()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        foreach (var status in (string[])["Valid", "Expired"])
        {
            await page.GotoAsync($"/strumenti?stato={status}");
            var due = await page.Locator("tbody .ti-day").First.InnerTextAsync();
            await page.Locator("tbody a[href^='/strumenti/']").First.ClickAsync();
            var scale = page.Locator("svg.ti-interval");
            await Assertions.Expect(scale).ToBeVisibleAsync();
            await Assertions.Expect(scale).ToHaveAttributeAsync("aria-hidden", "true"); // The date is beside it, as text.
            await Assertions.Expect(page.Locator(".ti-now-words")).ToContainTextAsync(due);
            Assert.Equal(due, await scale.Locator("text.ti-interval-due").TextContentAsync());

            // Today is before the due date, or after it when the instrument has expired; nothing goes beyond the end of the scale.
            var (limit, today, end) = (await RightAsync("line.ti-interval-due"), await RightAsync("svg path"), await RightAsync(".ti-interval-all"));
            Assert.Equal(status == "Expired", today > limit);
            Assert.InRange(limit, 0, end + 1);
            await page.EmulateMediaAsync(new() { Media = Media.Print });
            Assert.False(await scale.IsVisibleAsync());
            await page.EmulateMediaAsync(new() { Media = Media.Screen });

            Task<double> RightAsync(string part) => scale.Locator(part).EvaluateAsync<double>("e => { const box = e.getBoundingClientRect(); return e.matches('path') ? (box.left + box.right) / 2 : box.right; }");
        }
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-022")]
    public async Task The_new_due_date_follows_the_date_that_is_typed()
    {
        await using var context = await running.SignInAsync("operatore");
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti?stato=ToBeCalibrated");
        await page.Locator("tbody a[href^='/strumenti/']").First.ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Registra taratura" }).ClickAsync();
        var due = page.Locator("[data-new-due]");
        await Assertions.Expect(due).ToContainTextAsync("e decisione Idoneo");
        await page.FillAsync("#Date", "2026-12-01");
        await Assertions.Expect(due).ToContainTextAsync("con data 01/12/2026 e decisione Idoneo");

        // The first answer comes late and badly: the second one stays.
        var late = new TaskCompletionSource();
        await page.RouteAsync("**/*data=2026-12-03", async route =>
        {
            await late.Task;
            await route.AbortAsync();
        });
        await page.FillAsync("#Date", "2026-12-03");
        await page.FillAsync("#Date", "2026-12-04");
        await Assertions.Expect(due).ToContainTextAsync("con data 04/12/2026");
        var ended = new TaskCompletionSource();
        page.RequestFailed += (_, request) =>
        {
            if (request.Url.EndsWith("data=2026-12-03", StringComparison.Ordinal))
            {
                ended.TrySetResult();
            }
        };
        late.SetResult();
        await ended.Task;
        await Assertions.Expect(due).ToContainTextAsync("con data 04/12/2026");
        Assert.True(await page.EvaluateAsync<bool>("!!document.querySelector('[data-new-due]').closest('[aria-live=polite]') && !!(document.querySelector('[data-new-due]').compareDocumentPosition(document.querySelector('main button[type=submit]')) & Node.DOCUMENT_POSITION_FOLLOWING)"));

        // What was foreseen is what happens.
        var foreseen = (await due.InnerTextAsync())[..10];
        await page.CheckAsync("#InTolerance-True");
        await page.CheckAsync("#Suitable-True");
        await page.SetInputFilesAsync("#Document", new FilePayload { Name = "c.pdf", MimeType = "application/pdf", Buffer = "%PDF-1.4\n%%EOF"u8.ToArray() });
        await page.GetByRole(AriaRole.Button, new() { Name = "Registra", Exact = true }).ClickAsync();
        await page.WaitForURLAsync("**?salvato=Taratura");
        await Assertions.Expect(page.Locator("main > .alert-success")).ToContainTextAsync($"scade il {foreseen}.");
        await page.GetByRole(AriaRole.Link, new() { Name = "Registra taratura" }).ClickAsync();
        await page.WaitForURLAsync("**/taratura");

        // Without an answer the page does not keep the due date of another day.
        await context.SetOfflineAsync(true);
        await page.FillAsync("#Date", "2026-12-02");
        await Assertions.Expect(due).ToHaveTextAsync("");
    }

    [Theory]
    [Trait("Req", "FR-003")]
    [Trait("Req", "NFR-08")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_terms_of_a_loan_are_asked_only_for_a_loan(bool scripts)
    {
        var id = scripts ? 28 : 48;
        await using (var db = running.Database.NewContext())
        {
            await db.Database.ExecuteSqlAsync($"UPDATE app.Instrument SET Condition = 1, ConditionSince = NULL, ConditionNote = NULL, LoanTo = NULL, LoanReturn = NULL WHERE Id = {id};", TestContext.Current.CancellationToken);
        }

        await using var context = await running.Browser.NewContextAsync(new()
        {
            BaseURL = running.Address,
            JavaScriptEnabled = scripts,
            ExtraHTTPHeaders = [KeyValuePair.Create(SimulatedAuthenticationHandler.HeaderName, "gestore")],
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"/strumenti/{id}#to");
        await page.SelectOptionAsync("#to", "Untraceable");
        await Assertions.Expect(page.Locator("#loanTo")).ToBeHiddenAsync();
        await page.SelectOptionAsync("#to", "OnLoan");
        await Assertions.Expect(page.Locator("#loanTo")).ToBeVisibleAsync();

        // Without the borrower nothing is saved: the browser says it, or the server.
        await page.ClickAsync("text=Salva la condizione");
        await (scripts ? Assertions.Expect(page.Locator("#loanTo")).ToBeFocusedAsync() : Assertions.Expect(page.Locator("#condition-problem")).ToContainTextAsync("a chi"));
        await page.FillAsync("#loanTo", "Cantiere Alfa");
        await page.FillAsync("#since", "2026-01-10");
        await page.FillAsync("#loanReturn", "2026-01-20");
        await page.ClickAsync("text=Salva la condizione"); // Without a note.
        await page.WaitForURLAsync($"**/strumenti/{id}?salvato=Condizione");
        await Assertions.Expect(page.Locator(".ti-now-is")).ToContainTextAsync("In prestito oltre il 20/01/2026");
        if (scripts)
        {
            await page.GotoAsync($"/strumenti/{id}#to");
            var today = await page.InputValueAsync("#since");
            await page.SelectOptionAsync("#to", "OnLoan");
            await Assertions.Expect(page.Locator("#since")).ToHaveValueAsync("2026-01-10"); // Who extends it does not change when it began.
            Assert.Empty(await BrowserTests.ViolationsAsync(page));
            await page.SelectOptionAsync("#to", "InUse");
            await Assertions.Expect(page.Locator("#since")).ToHaveValueAsync(today);
            await page.GotoAsync("/strumenti?ritardo=true");
            Assert.Empty(await BrowserTests.ViolationsAsync(page));
            await page.GotoAsync("/");
            await page.ClickAsync(".ti-late > a");
            await page.WaitForURLAsync("**/strumenti?ritardo=true");
        }
    }

    [Fact]
    [Trait("Req", "FR-003")]
    [Trait("Req", "NFR-08")]
    public async Task The_condition_is_changed_without_scripts_and_a_refusal_is_in_sight()
    {
        await using var context = await running.Browser.NewContextAsync(new()
        {
            BaseURL = running.Address,
            JavaScriptEnabled = false,
            ViewportSize = new() { Width = 1366, Height = 768 },
            ExtraHTTPHeaders = [KeyValuePair.Create(SimulatedAuthenticationHandler.HeaderName, "gestore")],
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/strumenti/7");
        Assert.False(await page.IsVisibleAsync("#reason"));
        await page.GetByRole(AriaRole.Link, new() { Name = "Cambia condizione" }).ClickAsync();
        await Assertions.Expect(page.Locator("#to")).ToBeInViewportAsync();

        await page.SelectOptionAsync("#to", "Untraceable");
        await page.FillAsync("#since", "2020-01-01"); // Before the present condition.
        await page.FillAsync("#reason", "Non si trova");
        await page.ClickAsync("text=Salva la condizione");
        await Assertions.Expect(page.Locator("#condition-problem")).ToBeInViewportAsync();
        await Assertions.Expect(page.Locator("#reason")).ToHaveValueAsync("Non si trova");
        await Assertions.Expect(page.Locator("#reason")).ToBeFocusedAsync();

        // And one that is accepted, with the date proposed.
        await using (var db = running.Database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE app.Instrument SET Condition = 1, ConditionSince = NULL, ConditionNote = NULL WHERE Id = 8;", TestContext.Current.CancellationToken);
        }

        await page.GotoAsync("/strumenti/8#to");
        await page.SelectOptionAsync("#to", "Untraceable");
        await page.FillAsync("#reason", "Non si trova");
        await page.ClickAsync("text=Salva la condizione");
        await page.WaitForURLAsync("**/strumenti/8?salvato=Condizione");
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("Non rintracciabile dal");
        Assert.False(await page.IsVisibleAsync("#reason"));

        await using var checking = await running.SignInAsync("gestore", ColorScheme.Dark);
        var open = await checking.NewPageAsync();
        await open.GotoAsync("/strumenti/7#to");
        await Assertions.Expect(open.Locator("#to")).ToBeVisibleAsync();
        Assert.Empty(await BrowserTests.ViolationsAsync(open));
    }

    [Fact]
    [Trait("Req", "FR-005")]
    [Trait("Req", "NFR-08")]
    public async Task At_four_times_the_size_the_card_does_not_scroll_sideways()
    {
        await using (var db = running.Database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE app.Instrument SET Condition = 6, ConditionSince = '2026-10-05' WHERE Id = 21;", TestContext.Current.CancellationToken);
        }

        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(320, 640);
        await page.GotoAsync("/strumenti/21");
        Assert.Equal(0, await page.EvaluateAsync<int>("document.documentElement.scrollWidth - Math.round(document.documentElement.getBoundingClientRect().width)")); // Without the room kept for the scroll bar.
    }

    [Fact]
    [Trait("Req", "FR-002")]
    public async Task Leaving_an_instrument_with_unsaved_changes_is_asked_first()
    {
        await using var context = await running.SignInAsync("gestore");
        var page = await context.NewPageAsync();
        var asked = 0;
        page.Dialog += async (_, dialog) =>
        {
            Assert.Equal(DialogType.BeforeUnload, dialog.Type);
            asked++;
            await dialog.DismissAsync(); // Stay here.
        };
        var elsewhere = page.GetByRole(AriaRole.Link, new() { Name = "Scadenziario" });

        // Nothing changed, or changed and put back.
        await page.GotoAsync("/strumenti/9/modifica");
        await page.ClickAsync("#Description");
        await page.Keyboard.TypeAsync("x");
        await page.Keyboard.PressAsync("Backspace");
        await elsewhere.ClickAsync();
        await page.WaitForURLAsync("**/scadenziario");
        Assert.Equal(0, asked);

        await page.GotoAsync("/strumenti/9/modifica");
        await page.ClickAsync("#Description");
        await page.Keyboard.TypeAsync("Cambiata ");
        await elsewhere.ClickAsync();
        await WaitForQuestionAsync(1);
        Assert.EndsWith("/strumenti/9/modifica", page.Url, StringComparison.Ordinal);
        Assert.Contains("Cambiata ", await page.InputValueAsync("#Description"), StringComparison.Ordinal);

        // After a refusal of the server nothing is typed again, and still nothing has been saved.
        await page.FillAsync("#Code", "");
        await page.ClickAsync("main button[type=submit]");
        await Assertions.Expect(page.Locator("main .alert-danger")).ToBeVisibleAsync();
        await page.ClickAsync("#Description");
        await elsewhere.ClickAsync();
        await WaitForQuestionAsync(2);

        // A save that is stopped has saved nothing.
        await page.RouteAsync("**/strumenti/9/modifica", route => route.Request.Method == "POST" ? route.FulfillAsync(new() { Status = 204 }) : route.ContinueAsync()); // The page stays, as when it is stopped.
        await page.ClickAsync("main button[type=submit]");
        await page.Keyboard.PressAsync("Escape");
        await elsewhere.ClickAsync();
        await WaitForQuestionAsync(3);
        await page.UnrouteAsync("**/strumenti/9/modifica");

        // These two say by themselves what they do.
        await page.FillAsync("#Code", "STR-00009");
        await page.ClickAsync("main button[type=submit]");
        await page.WaitForURLAsync("**/strumenti/9?salvato=Dati");
        await page.GotoAsync("/strumenti/9/modifica");
        await page.FillAsync("#Description", "Da buttare");
        await page.GetByRole(AriaRole.Link, new() { Name = "Esci senza salvare", Exact = true }).ClickAsync();
        await page.WaitForURLAsync("**/strumenti/9");
        Assert.DoesNotContain("Da buttare", await page.InnerTextAsync("main"), StringComparison.Ordinal);
        Assert.Equal(3, asked);

        async Task WaitForQuestionAsync(int count)
        {
            for (var i = 0; asked < count && i < 100; i++)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.Equal(count, asked);
        }
    }
}
