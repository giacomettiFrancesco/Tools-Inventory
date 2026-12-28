using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.TestData;
using ToolsInventory.Web;
using Xunit;

namespace ToolsInventory.Tests.Security;

public partial class InstrumentHttpTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-002")]
    [Trait("Req", "FR-005")]
    public async Task An_instrument_is_created_shown_and_modified()
    {
        await using var site = await StartAsync();
        var created = await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", " CAL-1 "), ("Notes", "<b>nota</b>"), ("IntervalMonths", "24"), ("FirstDueDate", "2030-02-28")));
        Assert.Equal(HttpStatusCode.Redirect, created.Status);

        await using var db = site.Database.NewContext();
        var instrument = await db.Instruments.SingleAsync(i => i.Code == "CAL-1", Token);
        Assert.Equal((24, new DateOnly(2030, 2, 28), InstrumentCondition.InUse), (instrument.IntervalMonths, instrument.FirstDueDate, instrument.Condition));

        var page = await site.GetAsync("lettore", $"/strumenti/{instrument.Id}");
        Assert.All(["CAL-1", "Calibro di prova", "Tipo A", "Collaudo", "Armadio 1", "24 mesi", "28/02/2030", "Valido", "<b>nota</b>"],
            text => Assert.Contains(text, page.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("<b>nota</b>", page.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("/modifica", page.Body, StringComparison.Ordinal);

        var version = Version(await site.GetAsync("gestore", $"/strumenti/{instrument.Id}/modifica"));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", $"/strumenti/{instrument.Id}/modifica",
            Form(("Code", "CAL-1"), ("Description", "Calibro nuovo"), ("SubjectToCalibration", "false"), ("IntervalMonths", "24"), ("version", version)))).Status);
        var changed = await db.Instruments.SingleAsync(i => i.Code == "CAL-1", Token);
        Assert.Equal(("Calibro nuovo", false, null, null), (changed.Description, changed.SubjectToCalibration, changed.IntervalMonths, changed.FirstDueDate));
        Assert.Contains("Non soggetto", (await site.GetAsync("lettore", $"/strumenti/{instrument.Id}")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-002")]
    public async Task The_second_of_two_simultaneous_changes_is_warned_and_overwrites_nothing()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "CAL-2")));
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Select(i => i.Id).SingleAsync(Token);
        var address = $"/strumenti/{id}/modifica";
        var version = Version(await site.GetAsync("gestore", address)); // Both open the form now.

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, Form(("Code", "CAL-2"), ("Description", "Prima"), ("version", version)))).Status);
        var second = await site.PostAsync("gestore", address, Form(("Code", "CAL-2"), ("Description", "Seconda"), ("version", version)));

        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Contains("non sono state salvate", second.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"Seconda\"", second.Body, StringComparison.Ordinal); // Nothing typed is lost.
        Assert.Equal("Prima", await db.Instruments.Select(i => i.Description).SingleAsync(Token));
        // Saving again after the warning is a conscious choice.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, Form(("Code", "CAL-2"), ("Description", "Seconda"), ("version", Version(second))))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync("gestore", address, Form(("version", "x")))).Status);
    }

    [Theory]
    [Trait("Req", "FR-002")]
    [InlineData("Code", "", "Obbligatorio.")]
    [InlineData("Code", "usato", "già usato")]
    [InlineData("Description", " ", "Obbligatorio.")]
    [InlineData("TypeId", "", "Scegli una voce")]
    [InlineData("TypeId", "999", "Scegli una voce")]
    [InlineData("DepartmentId", "2", "Scegli una voce")]
    [InlineData("IntervalMonths", "0", "Da 1 a 120")]
    [InlineData("IntervalMonths", "121", "Da 1 a 120")]
    [InlineData("IntervalMonths", "dodici", "Valore non valido")]
    [InlineData("FirstDueDate", "2027-02-30", "Valore non valido")]
    public async Task A_wrong_field_is_reported_and_nothing_is_saved(string field, string value, string message)
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "USATO")));
        var response = await site.PostAsync("gestore", "/strumenti/nuovo", Form((field, value)));

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Contains(message, response.Body, StringComparison.Ordinal);
        Assert.Contains("is-invalid", response.Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        Assert.Equal(1, await db.Instruments.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task A_new_instrument_takes_the_interval_of_its_type_and_later_changes_do_not_touch_it()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "EREDITA"), ("IntervalMonths", "")));
        await using var db = site.Database.NewContext();
        Assert.Equal(12, await db.Instruments.Select(i => i.IntervalMonths).SingleAsync(Token));

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/elenchi/tipi", ("id", "1"), ("name", "Tipo A"), ("interval", "36"), ("active", "true"))).Status);
        Assert.Equal(12, await db.Instruments.Select(i => i.IntervalMonths).SingleAsync(Token));
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "DOPO"), ("IntervalMonths", "")));
        Assert.Equal(36, await db.Instruments.Where(i => i.Code == "DOPO").Select(i => i.IntervalMonths).SingleAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task An_item_switched_off_stays_on_its_instruments_and_cannot_be_chosen_again()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "VECCHIO")));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/elenchi/ubicazioni", ("id", "1"), ("name", "Armadio 1"))).Status);

        Assert.Contains("Scegli una voce", (await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "NUOVO")))).Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Select(i => i.Id).SingleAsync(Token);
        var form = await site.GetAsync("gestore", $"/strumenti/{id}/modifica");
        Assert.Contains("Armadio 1 (non più in uso)", form.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", $"/strumenti/{id}/modifica", Form(("Code", "VECCHIO"), ("version", Version(form))))).Status);

        foreach (var (path, fields) in ((string, (string, string)[])[])
            [("tipi", [("name", "")]), ("tipi", [("name", "tipo a")]), ("tipi", [("name", "X"), ("interval", "121")]), ("reparti", [("name", "X"), ("interval", "12")]), ("reparti", [("id", "99"), ("name", "X")])])
        {
            Assert.Contains("alert-danger", (await site.PostAsync("gestore", $"/elenchi/{path}", fields)).Body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [Trait("Req", "FR-004")]
    [InlineData("interval", "12.5")]
    [InlineData("interval", "abc")]
    [InlineData("id", "abc")]
    public async Task A_value_that_cannot_be_read_changes_nothing_in_the_lists(string field, string value)
    {
        await using var site = await StartAsync();
        var fields = new Dictionary<string, string> { ["id"] = "1", ["name"] = "Tipo A", ["interval"] = "12", ["active"] = "true" };
        fields[field] = value;
        var response = await site.PostAsync("gestore", "/elenchi/tipi", [.. fields.Select(f => (f.Key, f.Value))]);
        Assert.Contains("alert-danger", response.Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        Assert.Equal(12, await db.InstrumentTypes.Select(t => t.DefaultIntervalMonths).SingleAsync(Token));
    }

    [Fact]
    [Trait("Req", "SEC-04")]
    public async Task The_address_of_a_page_does_not_change_what_its_form_saves()
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/elenchi/tipi?id=1", ("name", "Livella"), ("active", "true"))).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/export?condiviso=true", ("titolo", "Mio"), ("azione", "salva"), ("modello", "Solo mio"))).Status);

        await using var db = site.Database.NewContext();
        Assert.Equal(["Livella", "Tipo A"], await db.InstrumentTypes.OrderBy(t => t.Name).Select(t => t.Name).ToListAsync(Token));
        Assert.False(await db.ExportTemplates.Select(t => t.IsShared).SingleAsync(Token));
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public void A_filter_repeated_in_the_address_counts_once()
    {
        var filter = new InstrumentFilterQuery { Tipo = [1, 1, null, 2], Stato = [.. Enumerable.Repeat<InstrumentStatus?>(InstrumentStatus.Expired, 1_000)] }.ToFilter();
        Assert.Equal([1, 2], filter.Types);
        Assert.Equal([InstrumentStatus.Expired], filter.Statuses);
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task The_interval_of_each_type_is_read_before_choosing_it()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/elenchi/tipi", ("name", "Livella"));
        await site.PostAsync("gestore", "/elenchi/tipi", ("name", "Peso"), ("interval", "1"));
        var form = await site.GetAsync("gestore", "/strumenti/nuovo");
        Assert.All(["Tipo A, ogni 12 mesi", "Livella, senza intervallo previsto", "Peso, ogni 1 mese<"], text => Assert.Contains(text, form.RawBody, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-001")]
    public async Task The_search_finds_parts_of_words_in_any_order_and_in_every_field_that_describes()
    {
        await using var site = await StartAsync();
        foreach (var fields in ((string, string)[][])
        [
            [("Code", "E-10"), ("Description", "Resistenza campione"), ("Range", "100 Ohm"), ("Manufacturer", "Alfa"), ("Model", ""), ("Serial", "")],
            [("Code", "M-20"), ("Description", "Posizionamento Capto C5"), ("Range", "0-100 mm"), ("Manufacturer", "Beta"), ("Model", "XZ_7"), ("Serial", "77[A]%")],
        ])
        {
            Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/nuovo", Form(fields))).Status);
        }

        foreach (var (text, expected) in ((string, string)[])
        [
            ("100 ohm", "E-10"), ("OHM 100", "E-10"), ("capto posiz", "M-20"), ("c*pto", "M-20"), ("%capto%", "M-20"), ("res camp alfa", "E-10"), ("100", "E-10 M-20"), ("tipo a", "E-10 M-20"),
            ("100 beta ohm", ""), ("xz_7", "M-20"), ("z_7", "M-20"), ("xzz7", ""), ("x_7", ""), ("77[a]", "M-20"), ("[a-z]", ""), ("*", "E-10 M-20"), ("a b c d e f g h i j", ""), (new string('_', 2_100), ""),
        ])
        {
            var page = await site.GetAsync("lettore", $"/strumenti?testo={Uri.EscapeDataString(text)}");
            Assert.Equal((text, expected), (text, string.Join(' ', ((string[])["E-10", "M-20"]).Where(code => page.RawBody.Contains($">{code}</a>", StringComparison.Ordinal)))));
        }
    }

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "SEC-06")]
    public async Task What_is_found_is_pointed_out_and_what_was_understood_is_said_without_trusting_any_text()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "CAL-007"), ("Description", "<i>Calibro</i> & asta")));

        var marked = await site.GetAsync("lettore", "/strumenti?testo=calibri");
        Assert.Equal("&lt;i&gt;<mark>Calibr</mark>o&lt;/i&gt; &amp; asta", Regex.Match(marked.RawBody, "CAL-007</a></td>\\s*<td>(.*?)\\s*</td>").Groups[1].Value);
        var corrected = await site.GetAsync("lettore", "/strumenti?testo=calbri");
        Assert.Contains("Nessuno strumento con calbri: cerco calibro.", Regex.Replace(corrected.Body, "</?strong>", ""), StringComparison.Ordinal);
        Assert.Contains(">CAL-007</a>", corrected.RawBody, StringComparison.Ordinal);
        Assert.Contains("stato scaduto", (await site.GetAsync("lettore", "/strumenti?testo=calibri+scaduti")).Body, StringComparison.Ordinal);

        // What was typed comes back in the page, never as part of it.
        foreach (var text in (string[])["<script>alert(1)</script> calibro", "\"><img src=x>", "calibro <mark onclick=x>"])
        {
            var page = await site.GetAsync("lettore", "/strumenti?testo=" + Uri.EscapeDataString(text));
            Assert.Equal(HttpStatusCode.OK, page.Status);
            Assert.All(["<script>alert", "<img src=x", "<mark onclick"], part => Assert.DoesNotContain(part, page.RawBody, StringComparison.Ordinal));
        }

        // The quick search of every page opens a code written in haste.
        Assert.Equal(HttpStatusCode.Redirect, (await site.GetAsync("lettore", "/cerca?testo=cal7")).Status);
    }

    [Fact]
    [Trait("Req", "FR-002")]
    public async Task The_menus_offer_only_what_can_be_chosen()
    {
        await using var site = await StartAsync();
        var page = (await site.GetAsync("gestore", "/strumenti/nuovo")).RawBody;
        Assert.Equal(3, Regex.Count(page, "<option value=\"\" selected disabled hidden>Scegli"));
        Assert.DoesNotMatch("<option[^>]*>\\s*</option>", page);
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "M-1")));
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Select(i => i.Id).SingleAsync(Token);
        Assert.DoesNotContain("Scegli", (await site.GetAsync("gestore", $"/strumenti/{id}/modifica")).RawBody.Split("<form method=\"post\"")[1], StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-003")]
    [Trait("Req", "FR-030")]
    public async Task An_instrument_on_loan_says_since_when_and_to_whom_and_stays_in_the_schedule()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "PRESTATO"), ("FirstDueDate", "2030-02-28")));
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "PRESENTE"), ("FirstDueDate", "2030-02-28")));
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Where(i => i.Code == "PRESTATO").Select(i => i.Id).SingleAsync(Token);
        var address = $"/strumenti/{id}?handler=Condition";

        Assert.Contains("futura", (await site.PostAsync("gestore", address, ("to", "OnLoan"), ("since", "2999-01-01"), ("reason", "x"))).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("to", "OnLoan"), ("since", "2026-10-05"), ("loanTo", "Cantiere Alfa"))).Status);
        Assert.Contains("La data non è valida", (await site.PostAsync("gestore", address, ("to", "OnLoan"), ("since", "ieri"), ("reason", "x"))).Body, StringComparison.Ordinal);
        Assert.Contains("già registrata", (await site.PostAsync("gestore", address, ("to", "OnLoan"), ("since", "2026-10-05"), ("loanTo", " Cantiere Alfa "))).Body, StringComparison.Ordinal);
        var tooEarly = await site.PostAsync("gestore", address, ("to", "Untraceable"), ("since", "2026-10-04"), ("reason", "x"));
        Assert.Contains("prima di quella della condizione attuale, 05/10/2026", tooEarly.Body, StringComparison.Ordinal);
        Assert.Matches("value=\"Untraceable\" selected", tooEarly.RawBody); // What was chosen stays chosen.
        // The same loan passes to somebody else.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("to", "OnLoan"), ("since", "2026-11-02"), ("loanTo", "Cantiere Beta"), ("reason", "Rientra a gennaio"))).Status);

        var card = await site.GetAsync("lettore", $"/strumenti/{id}");
        Assert.All(["In prestito dal 02/11/2026", "Cantiere Beta", "Rientra a gennaio", "A Cantiere Beta. Rientra a gennaio", "Da in uso a in prestito, dal 05/10/2026"], t => Assert.Contains(t, card.Body, StringComparison.Ordinal));
        foreach (var page in (string[])["/strumenti?condizione=OnLoan", "/scadenziario?mese=2030-02&condizione=OnLoan"])
        {
            var found = await site.GetAsync("lettore", page);
            Assert.Contains("PRESTATO", found.Body, StringComparison.Ordinal);
            Assert.Contains("In prestito dal 02/11/2026", found.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("PRESENTE", found.Body, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("PRESTATO", (await site.GetAsync("lettore", "/scadenziario?mese=2030-02&condizione=InUse")).Body, StringComparison.Ordinal);
        // Another order, page or month keeps every filter.
        foreach (var (list, link) in ((string, string)[])[("/strumenti", "ordine=DueDate"), ("/scadenziario", "mese=2030-02")])
        {
            var filtered = (await site.GetAsync("lettore", $"{list}?testo=PRE&tipo=1&reparto=1&ubicazione=1&responsabile=0&condizione=OnLoan")).RawBody;
            var href = System.Text.RegularExpressions.Regex.Matches(filtered, "href=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).First(h => h.Contains(link, StringComparison.Ordinal));
            Assert.All(["testo=PRE", "tipo=1", "reparto=1", "ubicazione=1", "responsabile=0", "condizione=OnLoan"], filter => Assert.Contains(filter, href, StringComparison.Ordinal));
        }

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("to", "InUse"), ("reason", "Rientrato"))).Status);
        Assert.DoesNotContain("In prestito dal 02/11/2026", (await site.GetAsync("lettore", "/strumenti")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-003")]
    [Trait("Req", "FR-060")]
    public async Task A_loan_that_should_be_back_is_seen_everywhere_until_it_is_back()
    {
        await using var site = await StartAsync();
        foreach (var code in (string[])["TARDI", "OGGI", "FERMO"])
        {
            await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", code), ("FirstDueDate", "2030-02-28")));
        }

        await using var db = site.Database.NewContext();
        var ids = await db.Instruments.ToDictionaryAsync(i => i.Code, i => i.Id, Token);
        var today = DateOnly.FromDateTime(RomeTime.FromUtc(DateTime.UtcNow));
        string Address(string code) => $"/strumenti/{ids[code]}?handler=Condition";
        static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        static string Shown(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        (string, string)[] Terms(string to, DateOnly back) => [("to", "OnLoan"), ("since", Iso(today.AddDays(-30))), ("loanTo", to), ("loanReturn", Iso(back))];

        // What a loan does not accept. What was typed stays.
        var refusals = new List<((string, string)[] Terms, string Expected)>
        {
            ([("to", "OnLoan"), ("reason", "x")], "scrivi a chi"),
            ([("to", "OnLoan"), ("loanTo", new string('a', 101))], "al massimo 100 caratteri"),
            ([("to", "OnLoan"), ("loanTo", "Cantiere Alfa"), ("loanReturn", "domani")], "La data del rientro non è valida"),
            ([("to", "OnLoan"), ("loanTo", "Cantiere Alfa"), ("since", Iso(today.AddDays(-5))), ("loanReturn", Iso(today.AddDays(-6)))], "prima dell'inizio del prestito"),
            ([("to", "OnLoan"), ("loanTo", "Cantiere Alfa"), ("loanReturn", "2999-01-01")], "Controlla l'anno del rientro"),
            ([("to", "OnLoan"), ("loanTo", "Cantiere Alfa"), ("reason", new string('n', 500))], "La nota è troppo lunga: per questo prestito non può superare 483 caratteri"),
        };
        foreach (var (terms, expected) in refusals)
        {
            var refused = await site.PostAsync("gestore", Address("TARDI"), terms);
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Contains(expected, refused.Body, StringComparison.Ordinal);
            Assert.Matches("value=\"OnLoan\" selected", refused.RawBody);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync("lettore", Address("TARDI"), Terms("Cantiere Alfa", today))).Status);
        Assert.Empty(await db.ConditionChanges.ToListAsync(Token));
        Assert.DoesNotContain("in ritardo", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", Address("TARDI"), Terms("Cantiere Alfa", today.AddDays(-1)))).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", Address("OGGI"), Terms("Cantiere Beta", today))).Status); // Today is still in time.

        var list = await site.GetAsync("lettore", "/strumenti");
        Assert.Contains($"In prestito oltre il {Shown(today.AddDays(-1))}", list.Body, StringComparison.Ordinal);
        Assert.Contains($"In prestito fino al {Shown(today)}", list.Body, StringComparison.Ordinal);
        Assert.Matches("ti-status-error ti-away\" title=\"A Cantiere Alfa\"", list.RawBody);
        var home = await site.GetAsync("lettore", "/");
        Assert.Contains("1 prestito in ritardo", home.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/strumenti?ritardo=true\"", home.RawBody, StringComparison.Ordinal);
        foreach (var page in (string[])["/strumenti?ritardo=true", "/scadenziario?mese=2030-02&ritardo=true"])
        {
            var late = await site.GetAsync("lettore", page);
            Assert.Contains("TARDI", late.Body, StringComparison.Ordinal);
            Assert.All(["OGGI", "FERMO"], code => Assert.DoesNotContain($">{code}</a>", late.RawBody, StringComparison.Ordinal));
            Assert.Contains("Prestito in ritardo", late.Body, StringComparison.Ordinal); // The filter in use, that can be taken away.
            Assert.Contains("<input type=\"hidden\" name=\"ritardo\" value=\"true\"", late.RawBody, StringComparison.Ordinal); // Filtering again keeps it.
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await site.GetAsync("lettore", "/strumenti?ritardo=forse")).Status);
        var card = await site.GetAsync("gestore", $"/strumenti/{ids["TARDI"]}");
        Assert.All(
            [$"In prestito oltre il {Shown(today.AddDays(-1))}", "In prestito a", $"A Cantiere Alfa, rientro previsto il {Shown(today.AddDays(-1))}"],
            text => Assert.Contains(text, card.Body, StringComparison.Ordinal));
        Assert.Contains($"<dt>In prestito dal</dt><dd>{Shown(today.AddDays(-30))}</dd>", card.RawBody, StringComparison.Ordinal);
        Assert.Matches("id=\"loanTo\"[^>]*value=\"Cantiere Alfa\"", card.RawBody); // To extend it there is only the date to change.

        var log = Regex.Replace(Regex.Replace((await site.GetAsync("amministratore", "/admin/audit")).Body, "<[^>]+>", " "), @"\s+", " ");
        Assert.All(["In prestito a: da (vuoto) a Cantiere Alfa", $"Rientro previsto: da (vuoto) a {Shown(today.AddDays(-1))}"], text => Assert.Contains(text, log, StringComparison.Ordinal));

        // Extended, then back: nothing of the loan is left, except in the history.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", Address("TARDI"), Terms("Cantiere Alfa", today.AddDays(10)))).Status);
        Assert.DoesNotContain("in ritardo", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", Address("TARDI"), ("to", "InUse"), ("reason", "Rientrato"), ("loanTo", "Cantiere Alfa"), ("loanReturn", "boh"))).Status);
        var back = await db.Instruments.AsNoTracking().SingleAsync(i => i.Code == "TARDI", Token);
        Assert.Equal((InstrumentCondition.InUse, "Rientrato", null, null), (back.Condition, back.ConditionNote, back.LoanTo, back.LoanReturn));
        Assert.Contains("A Cantiere Alfa, rientro previsto il", (await site.GetAsync("lettore", $"/strumenti/{ids["TARDI"]}")).Body, StringComparison.Ordinal);

        // The version before this one changes the condition and leaves the terms where they are.
        await db.Database.ExecuteSqlRawAsync("UPDATE app.Instrument SET Condition = 1, LoanTo = N'Avanzo', LoanReturn = '2020-01-01' WHERE Code = 'OGGI';", Token);
        Assert.DoesNotContain("in ritardo", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Avanzo", (await site.GetAsync("gestore", $"/strumenti/{ids["OGGI"]}")).RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-003")]
    public async Task The_condition_changes_only_with_a_reason_and_an_instrument_is_never_deleted()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "COND")));
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Select(i => i.Id).SingleAsync(Token);
        var address = $"/strumenti/{id}?handler=Condition";

        Assert.Contains("motivo è obbligatorio", (await site.PostAsync("gestore", address, ("to", "Retired"), ("reason", "  "))).Body, StringComparison.Ordinal);
        Assert.Contains("già in questa condizione", (await site.PostAsync("gestore", address, ("to", "InUse"), ("reason", "x"))).Body, StringComparison.Ordinal);
        Assert.Contains("Scegli una condizione", (await site.PostAsync("gestore", address, ("to", "Deleted"), ("reason", "x"))).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("to", "Retired"), ("reason", "Rotto"))).Status);
        // A mistake can be corrected, with its own reason (DEC-012).
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("to", "OutOfService"), ("reason", "Dismesso per errore"))).Status);

        var page = await site.GetAsync("lettore", $"/strumenti/{id}");
        Assert.Contains("Fuori servizio", page.Body, StringComparison.Ordinal);
        Assert.Contains("Da dismesso a fuori servizio", page.Body, StringComparison.Ordinal);
        Assert.Contains("Rotto", page.Body, StringComparison.Ordinal);
        Assert.Equal(2, await db.ConditionChanges.CountAsync(Token));
        // The code of a retired instrument cannot be used again.
        Assert.Contains("già usato", (await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "cond")))).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-060")]
    [Trait("Req", "SEC-02")]
    public async Task Readers_look_and_only_operators_change()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "RUOLI")));
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Select(i => i.Id).SingleAsync(Token);

        foreach (var user in (string[])["lettore", "operatore"])
        {
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync(user, "/strumenti")).Status);
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync(user, $"/strumenti/{id}")).Status);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("amministratore", "/strumenti")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("amministratore", $"/strumenti/{id}")).Status);
        foreach (var user in (string[])["lettore", "amministratore"])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, "/strumenti/nuovo")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, $"/strumenti/{id}/modifica")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, "/strumenti/nuovo", Form(("Code", "NO")))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, $"/strumenti/{id}/modifica", Form(("Code", "NO"), ("version", "AAAAAAAAB9E=")))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, $"/strumenti/{id}?handler=Condition", ("to", "Retired"), ("reason", "x"))).Status);
            foreach (var list in (string[])["tipi", "reparti", "ubicazioni"])
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, $"/elenchi/{list}", ("name", "NO"))).Status);
            }
        }

        Assert.Equal("RUOLI", await db.Instruments.Select(i => i.Code).SingleAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "SEC-05")]
    public async Task The_list_keeps_its_filters_in_the_address_and_refuses_invented_values()
    {
        await using var site = await Site.StartAsync(data: SyntheticInventory.Create(instruments: 300, calibrations: 1_000));
        var page = await site.GetAsync("lettore", "/strumenti?reparto=3&ordine=DueDate&inverso=true&testo=a");
        Assert.Contains("reparto=3", page.Body, StringComparison.Ordinal);
        Assert.Contains("testo=a", page.Body, StringComparison.Ordinal);
        Assert.Contains("aria-sort=\"descending\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("300 strumenti, pagina 1 di 6", (await site.GetAsync("lettore", "/strumenti")).Body, StringComparison.Ordinal);
        Assert.Contains("Nessuno strumento trovato", (await site.GetAsync("lettore", "/strumenti?testo=%27%3B%20DROP%20TABLE%20app.Instrument%3B%20--")).Body, StringComparison.Ordinal);
        foreach (var query in (string[])["ordine=Password", "ordine=99", "stato=x", "tipo=1%20OR%201%3D1"])
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await site.GetAsync("lettore", $"/strumenti?{query}")).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("lettore", "/strumenti/99999")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("gestore", "/elenchi/persone")).Status);
    }

    private static Task<Site> StartAsync() => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1), (2, N'Chiuso', 0);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        """);

    private static (string, string)[] Form(params (string Name, string Value)[] changes)
    {
        var form = new Dictionary<string, string>
        {
            ["Code"] = "NUOVO-1",
            ["Description"] = "Calibro di prova",
            ["TypeId"] = "1",
            ["DepartmentId"] = "1",
            ["LocationId"] = "1",
            ["SubjectToCalibration"] = "true",
            ["IntervalMonths"] = "12",
        };
        foreach (var (name, value) in changes)
        {
            form[name] = value;
        }

        return [.. form.Select(f => (f.Key, f.Value))];
    }

    private static string Version(Reply page) => VersionField().Match(page.Body).Groups[1].Value;

    [GeneratedRegex("name=\"version\" value=\"([^\"]+)\"")]
    private static partial Regex VersionField();
}
