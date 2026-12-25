using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>What the pages say: true, once, and in words that whoever opens them for the first time understands.</summary>
public class WordsTests
{
    private const string Reader = "S-1-5-21-1000000001-1000000002-1000000003-1001";
    private const string Operator = "S-1-5-21-1000000001-1000000002-1000000003-1002";
    private static readonly DateOnly Today = new RomeClock(TimeProvider.System).Today;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-013")]
    [Trait("Req", "FR-022")]
    public async Task The_home_page_counts_the_whole_company_and_each_department()
    {
        await using var site = await StartAsync(
            $"""
            INSERT INTO app.Department (Id, Name, IsActive) VALUES (2, N'Officina', 1), (3, N'Vuoto', 1);
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition, FirstDueDate) VALUES
                (11, N'S-1', N'x', 1, 1, 1, 1, 12, 1, '2020-01-01'), (12, N'S-2', N'x', 1, 2, 1, 1, 12, 1, '2020-01-01'), (13, N'V-1', N'x', 1, 2, 1, 1, 12, 1, '2199-01-01'), (14, N'D-1', N'x', 1, 2, 1, 1, 12, 3, NULL);
            """);
        var home = await site.GetAsync("lettore", "/");
        Assert.Matches("Tutti gli strumenti</a>: 5<", home.RawBody);
        Assert.Equal(["1 Valido", "0 In scadenza", "2 Scaduti", "0 Non idonei", "1 Da tarare"], Counters(home));
        // The retired one is in the total and in no counter: the page says so, and where it is.
        Assert.Matches("Compresi <a href=\"/strumenti\\?stato=Retired&stato=OutOfService&stato=NotSubject\">1</a>", home.Body);

        var rows = Regex.Matches(home.RawBody, "<th scope=\"row\">(.*?)</th>(.*?)</tr>", RegexOptions.Singleline)
            .Select(r => r.Groups[1].Value + ":" + string.Concat(Regex.Matches(r.Groups[2].Value, ">(\\d+)<").Select(n => " " + n.Groups[1].Value)));
        Assert.Equal(["Collaudo: 2 0 0 1 0 1", "Officina: 3 1 0 1 0 0"], rows);
        Assert.Contains("href=\"/strumenti?reparto=2&stato=Expired&ordine=DueDate\" aria-label=\"1 scaduto, Officina\"", home.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("reparto=1&stato=Valid", home.RawBody, StringComparison.Ordinal); // Nothing to open behind a zero.
        Assert.Contains("1 strumento, pagina", (await site.GetAsync("lettore", "/strumenti?reparto=2&stato=Expired&ordine=DueDate")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-013")]
    public async Task The_own_instruments_come_first_and_only_the_most_urgent_ones()
    {
        await using var site = await StartAsync();
        var without = (await site.GetAsync("lettore", "/")).Body;
        Assert.DoesNotContain("I miei strumenti", without, StringComparison.Ordinal);
        Assert.True(without.IndexOf("Nessuno strumento è assegnato a te", StringComparison.Ordinal) > without.IndexOf("Tutti gli strumenti", StringComparison.Ordinal));

        await site.ExecuteAsync(
            $"""
            INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, AccountState) VALUES (7, NEWID(), '{Reader}', N'Rossi', 1);
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition, FirstDueDate)
            SELECT 20 + n, CONCAT(N'M-', n), N'x', 1, 1, 1, 1, 12, 1, DATEADD(day, n, '2020-01-01') FROM (VALUES (1), (2), (3), (4), (5), (6), (7)) numbers (n);
            INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy) SELECT Id, Id, 7, N'Rossi', SYSUTCDATETIME(), N'x' FROM app.Instrument WHERE Id > 20;
            """);
        var own = await site.GetAsync("lettore", "/");
        Assert.InRange(own.Body.IndexOf("I miei strumenti: 7", StringComparison.Ordinal), 1, own.Body.IndexOf("Tutti gli strumenti", StringComparison.Ordinal));
        Assert.Equal(["M-1", "M-2", "M-3", "M-4", "M-5"], Regex.Matches(own.RawBody, "data-code=\"(.*?)\"").Select(m => m.Groups[1].Value));
        var all = Regex.Match(own.RawBody, "I 5 più urgenti\\. <a href=\"(.*?)\"|I 5 pi&#xF9; urgenti\\. <a href=\"(.*?)\"");
        var address = all.Groups[1].Value + all.Groups[2].Value;
        var list = await site.GetAsync("lettore", address);
        Assert.Contains("7 strumenti, pagina 1 di 1, in ordine di urgenza", list.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Nessuno strumento è assegnato a te", own.Body, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-003")]
    [Trait("Req", "FR-005")]
    [InlineData("'2026-11-28'", "warning", "Lo strumento è scaduto il 28/11/2026.", "Scaduto il 28/11/2026")]
    [InlineData("'2199-11-28'", "success", "Lo strumento è valido: scade il 28/11/2199.", "Scadenza 28/11/2199")]
    [InlineData("NULL", "warning", "Lo strumento è da tarare.", "Da tarare")]
    public async Task After_an_action_the_page_says_what_has_been_done_and_how_the_instrument_is(string firstDue, string box, string state, string heading)
    {
        await using var site = await StartAsync($"UPDATE app.Instrument SET FirstDueDate = {firstDue};");
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/1?handler=Condition", ("to", "OnLoan"), ("since", "2026-12-01"), ("loanTo", "Cantiere"))).Status);
        var card = await site.GetAsync("gestore", "/strumenti/1?salvato=Condizione");
        Assert.Equal((box, $"CAL-1 è in prestito dal 01/12/2026. {state}"), Message(card));
        Assert.Contains(heading, card.Body[..card.Body.IndexOf("alert-", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.DoesNotContain("prossima scadenza", card.Body, StringComparison.Ordinal);
        Assert.Null(Message(await site.GetAsync("gestore", "/strumenti/1")).Text);
    }

    [Theory]
    [Trait("Req", "FR-003")]
    [InlineData("Untraceable", "CAL-1 non è rintracciabile dal 01/12/2026. Lo strumento è da tarare.")]
    [InlineData("InCalibration", "CAL-1 è in taratura dal 01/12/2026. Lo strumento è da tarare.")]
    [InlineData("Retired", "CAL-1 è dismesso dal 01/12/2026.")] // Said once.
    [InlineData("OutOfService", "CAL-1 è fuori servizio dal 01/12/2026.")]
    public async Task Each_condition_is_said_as_a_sentence(string condition, string expected)
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/1?handler=Condition", ("to", condition), ("since", "2026-12-01"), ("reason", "x"));
        Assert.StartsWith(expected, Message(await site.GetAsync("gestore", "/strumenti/1?salvato=Condizione")).Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-010")]
    public async Task After_a_change_of_responsible_the_page_names_the_new_one()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Reader));
        Assert.StartsWith("Ora il responsabile di CAL-1 è Lettore Di Prova.", Message(await site.GetAsync("gestore", "/strumenti/1?salvato=Responsabile")).Text, StringComparison.Ordinal);
        await site.PostAsync("gestore", "/strumenti/1/responsabile");
        Assert.StartsWith("Ora CAL-1 non ha un responsabile.", Message(await site.GetAsync("gestore", "/strumenti/1?salvato=Responsabile")).Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-023")]
    public async Task A_calibration_in_force_is_the_last_one_and_who_may_not_void_it_reads_who_can()
    {
        const string Hint = "Una taratura sbagliata la annulla il Gestore";
        await using var site = await StartAsync();
        Assert.DoesNotContain(Hint, (await site.GetAsync("operatore", "/strumenti/1")).Body, StringComparison.Ordinal); // Nothing to void yet.
        await site.ExecuteAsync(
            """
            INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, InTolerance, Suitable, Origin, CreatedAt) VALUES (1, 1, 1, '2025-03-10', 0, 0, 2, '2025-03-10'), (2, 1, 2, '2025-06-10', 1, 1, 2, '2025-06-10');
            INSERT INTO app.CalibrationVoid (CalibrationId, Reason, VoidedBy, VoidedAt) VALUES (2, N'Prova', N'x', '2025-06-11');
            """);
        var card = await site.GetAsync("operatore", "/strumenti/1");
        Assert.Matches("10/03/2025\\s+<strong>Ultima</strong>", card.RawBody);
        Assert.DoesNotContain("Ultima valida", card.Body, StringComparison.Ordinal);
        Assert.Contains(Hint, card.Body, StringComparison.Ordinal);
        Assert.All(["lettore", "gestore"], user => Assert.DoesNotContain(Hint, site.GetAsync(user, "/strumenti/1").GetAwaiter().GetResult().Body, StringComparison.Ordinal));
        Assert.Contains(">Annulla taratura<span class=\"visually-hidden\"> del 10/03/2025</span></a>", (await site.GetAsync("gestore", "/strumenti/1")).RawBody, StringComparison.Ordinal);
        // The box is always there: without scripts it must make sense also when there is nothing to confirm.
        Assert.Contains("data-when-shown=\"Esito e decisione sono in contrasto: confermo, e spiego il motivo nelle note.\">Se esito e decisione sono in contrasto:", (await site.GetAsync("operatore", "/strumenti/1/taratura")).RawBody, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-002")]
    [InlineData("/strumenti/nuovo")]
    [InlineData("/strumenti/1/modifica")]
    [InlineData("/elenchi/tipi?modifica=1")]
    public async Task To_void_and_to_leave_are_two_words(string path)
    {
        await using var site = await StartAsync();
        var form = await site.GetAsync("gestore", path);
        Assert.Contains(">Esci senza salvare</a>", form.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Annulla", form.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-012")]
    public async Task A_reassignment_starts_from_the_person_of_the_list_and_ends_with_a_link()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Reader));
        await using var db = site.Database.NewContext();
        var from = await db.People.Select(p => p.Id).SingleAsync(Token);
        Assert.Contains($"href=\"/riassegna?da={from}\"", (await site.GetAsync("gestore", $"/strumenti?responsabile={from}")).RawBody, StringComparison.Ordinal);
        // Nobody, or several people: there is nobody to start from.
        Assert.All(["/strumenti", "/strumenti?responsabile=0", "/strumenti?responsabile=-1", $"/strumenti?responsabile={from}&responsabile=0"],
            path => Assert.Contains("href=\"/riassegna\"", site.GetAsync("gestore", path).GetAwaiter().GetResult().RawBody, StringComparison.Ordinal));

        var location = await LocationAsync(site, "/riassegna", ("da", $"{from}"), ("sid", Operator), ("attesi", "1"));
        var to = await db.People.Where(p => p.Sid == Operator).Select(p => p.Id).SingleAsync(Token);
        var done = await site.GetAsync("gestore", location);
        Assert.StartsWith("1 strumento passato da Lettore Di Prova a Operatore Di Prova.", Message(done).Text, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/strumenti?responsabile={to}\">Vedi tutti gli strumenti di Operatore Di Prova</a>", done.RawBody, StringComparison.Ordinal);
        Assert.Null(Message(await site.GetAsync("gestore", $"/riassegna?fatti=3&prima=999&nuovo={to}")).Text); // Nobody of whom to say it.
    }

    [Fact]
    [Trait("Req", "FR-067")]
    [Trait("Req", "FR-068")]
    public async Task The_panel_confirms_a_publication_and_the_end_of_a_maintenance()
    {
        await using var site = await Site.StartAsync();
        await site.PostAsync("amministratore", "/admin/aspetto?handler=Save", ("AppName", "Registro"), ("PrimaryColor", "#AA0055"), ("AccentColor", "#6B7F93"), ("HeaderColor", "#FFFFFF"), ("Font", "System"), ("DefaultTheme", "System"));
        Assert.Equal("Aspetto pubblicato: lo vedono tutti.", Message(await site.GetAsync("amministratore", await LocationAsync(site, "/admin/aspetto?handler=Publish"))).Text);
        Assert.Equal("Aspetto ripristinato: lo vedono tutti.", Message(await site.GetAsync("amministratore", await LocationAsync(site, "/admin/aspetto?handler=Restore", ("version", "0")))).Text);

        var on = await site.GetAsync("amministratore", await LocationAsync(site, "/admin/manutenzione", ("on", "true")));
        Assert.DoesNotContain("di nuovo aperto", on.Body, StringComparison.Ordinal);
        var off = await LocationAsync(site, "/admin/manutenzione", ("on", "false"));
        Assert.Equal("Il sito è di nuovo aperto.", Message(await site.GetAsync("amministratore", off)).Text);
        // Never said while it is not true.
        await site.PostAsync("amministratore", "/admin/manutenzione", ("on", "true"));
        Assert.DoesNotContain("di nuovo aperto", (await site.GetAsync("amministratore", off)).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task The_overview_says_each_thing_once_and_gives_only_advice_that_applies()
    {
        await using var site = await Site.StartAsync();
        var page = await site.GetAsync("amministratore", "/admin");
        var overview = page.Body[page.Body.IndexOf("Da completare", StringComparison.Ordinal)..]; // After the menu.
        Assert.All(["href=\"/admin/posta\"", "Chiedi a chi gestisce la posta"], text => Assert.Equal((text, 1), (text, Regex.Count(overview, Regex.Escape(text)))));
        Assert.DoesNotContain("Si accendono dalla pagina Regole", page.Body, StringComparison.Ordinal);
        Assert.Contains("Non configurato.", page.Body, StringComparison.Ordinal); // The table still says how it is.
        Assert.DoesNotContain("Fallo rinnovare", page.Body, StringComparison.Ordinal); // There is no certificate here.

        // Only the server is set: what remains to be done about the sending is still in the list, and only there.
        await site.ExecuteAsync("INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES (N'mail', N'{\"Server\":\"127.0.0.1\",\"Port\":1}', N'x', SYSUTCDATETIME());");
        var broken = await site.GetAsync("amministratore", "/admin");
        Assert.Contains("Controlla i dati del server e invia una mail di prova.", broken.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(">Server di posta</a>", broken.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-063")]
    [Trait("Req", "FR-068")]
    public async Task Going_back_to_the_original_appearance_leaves_it_to_be_set()
    {
        await using var site = await Site.StartAsync("INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme) VALUES (1, 'S-1', N'x', SYSUTCDATETIME(), N'Prova', '#005A9C', '#005A9C', '#005A9C', 1, 1);");
        Assert.DoesNotContain("Nome, logo e colori", (await site.GetAsync("amministratore", "/admin")).Body, StringComparison.Ordinal);
        await site.PostAsync("amministratore", "/admin/aspetto?handler=Restore", ("version", "0"));
        Assert.Contains("Nome, logo e colori", (await site.GetAsync("amministratore", "/admin")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task During_maintenance_the_page_of_the_users_has_no_menu_and_opens_again_by_itself()
    {
        await using var site = await StartAsync();
        await site.PostAsync("amministratore", "/admin/manutenzione", ("on", "true"));
        var closed = await site.GetAsync("gestore", "/strumenti?testo=a%26b&tipo=1");
        Assert.All(["<nav", "action=\"/cerca\"", "/preferenze", "href=\"/\"", "<code>", "Codice di riferimento"], text => Assert.DoesNotContain(text, closed.RawBody, StringComparison.Ordinal));
        Assert.Contains("si riapre da sola", closed.Body, StringComparison.Ordinal);
        // The page that was wanted, with its filters. Without scripts the browser goes there by itself.
        Assert.Contains("data-reopen=\"/strumenti?testo=a%26b&amp;tipo=1\"", closed.RawBody, StringComparison.Ordinal);
        Assert.Contains("<noscript><meta http-equiv=\"refresh\" content=\"30;url=/strumenti?testo=a%26b&amp;tipo=1\" /></noscript>", closed.RawBody, StringComparison.Ordinal);
        Assert.Contains("/js/reopen.js", closed.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("/admin", closed.RawBody, StringComparison.Ordinal);

        // A form must not be sent again by itself, and an administrator still finds the way to the panel.
        Assert.Contains("data-reopen=\"/\"", (await site.PostAsync("gestore", "/strumenti/nuovo", ("Code", "X"))).RawBody, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/manutenzione\"", (await site.GetAsync("amministratore", "/preferenze")).RawBody, StringComparison.Ordinal);
        // An address that a browser would read as another site is not one of the pages to go back to.
        Assert.Contains("data-reopen=\"/\"", (await site.GetAsync("gestore", "http://localhost//example.invalid/x")).RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-040")]
    public async Task Each_entry_of_the_menu_opens_a_page_with_the_same_name()
    {
        await using var site = await Site.StartAsync();
        var home = (await site.GetAsync("gestore", "/")).RawBody;
        var entries = Regex.Matches(home, "<a class=\"nav-link[^\"]*\"[^>]*href=\"(/(?!preferenze)[a-z/]+)\"[^>]*>([^<]+)</a>"); // Not the name of the person.
        Assert.Equal(4, entries.Count);
        foreach (Match entry in entries)
        {
            Assert.Matches($"<h1[^>]*>{Regex.Escape(entry.Groups[2].Value.Trim())}</h1>", (await site.GetAsync("gestore", entry.Groups[1].Value)).RawBody);
        }
    }

    [Theory]
    [Trait("Req", "SEC-02")]
    [InlineData("esterno", "/", "non è abilitato a entrare", false)] // In no group: every page is closed, also the home page.
    [InlineData("lettore", "/elenchi/tipi", "non è abilitato a questa pagina", true)]
    public async Task Who_may_not_enter_reads_with_which_account_and_whom_to_call(string user, string path, string reason, bool withHome)
    {
        await using var site = await Site.StartAsync();
        var page = await site.GetAsync(user, path);
        Assert.Equal(HttpStatusCode.Forbidden, page.Status);
        Assert.Contains(reason, page.Body, StringComparison.Ordinal);
        Assert.Contains("contatta l'amministratore di sistema", page.Body, StringComparison.Ordinal);
        Assert.Contains($"<strong>SIM\\{user}</strong>", page.RawBody, StringComparison.Ordinal);
        Assert.Contains("finestra in incognito", page.Body, StringComparison.Ordinal);
        Assert.Equal(withHome, page.Body.Contains("Torna alla pagina iniziale", StringComparison.Ordinal)); // It would show this same page again.

        // Not where it says nothing useful.
        Assert.DoesNotContain("incognito", (await site.GetAsync("lettore", "/inesistente")).Body, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-13")]
    [InlineData("lettore", "/inesistente", HttpStatusCode.NotFound, false)]
    [InlineData("lettore", "/elenchi/tipi", HttpStatusCode.Forbidden, false)]
    [InlineData("lettore", "/strumenti?tipo=abc", HttpStatusCode.BadRequest, true)]
    public async Task Only_a_real_error_has_a_code_to_report(string user, string path, HttpStatusCode status, bool withCode)
    {
        await using var site = await Site.StartAsync();
        var page = await site.GetAsync(user, path);
        Assert.Equal((status, withCode), (page.Status, page.Body.Contains("Codice di riferimento", StringComparison.Ordinal)));
        Assert.Contains("Torna alla pagina iniziale", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-002")]
    [Trait("Req", "FR-004")]
    public async Task The_form_of_an_instrument_explains_what_is_wrong_in_it()
    {
        await using var site = await StartAsync("INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (2, N'Livella', 1);");
        const string New = "/strumenti/nuovo";
        Assert.Contains("scrivilo, oppure scegli un tipo che ne ha già uno.", (await site.PostAsync("gestore", New, Form(("TypeId", "")))).Body, StringComparison.Ordinal);
        Assert.Contains("il tipo scelto non ne ha uno predefinito.", (await site.PostAsync("gestore", New, Form(("TypeId", "2")))).Body, StringComparison.Ordinal);
        // Here the interval of the type is not used, so it is not named.
        var version = Regex.Match((await site.GetAsync("gestore", "/strumenti/1/modifica")).RawBody, "name=\"version\" value=\"(.*?)\"").Groups[1].Value;
        Assert.Contains(">Obbligatorio per uno strumento soggetto a taratura.<", (await site.PostAsync("gestore", "/strumenti/1/modifica", Form(("version", version)))).Body, StringComparison.Ordinal);

        // By which one the code is used, and where to see it.
        var used = await site.PostAsync("gestore", New, Form(("Code", " cal-1 "), ("IntervalMonths", "6")));
        Assert.Contains(">Codice già usato da \"Calibro\".<", used.Body, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/strumenti/1\" target=\"_blank\" rel=\"noopener\">Apri la sua scheda</a>", used.RawBody, StringComparison.Ordinal);
        await site.ExecuteAsync("UPDATE app.Instrument SET Condition = 3;");
        Assert.Contains("Codice già usato da \"Calibro\", dismesso. I codici non si riutilizzano.", (await site.PostAsync("gestore", New, Form(("Code", "CAL-1"), ("IntervalMonths", "6")))).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-002")]
    public async Task The_last_code_of_each_type_is_advice_for_the_next_one()
    {
        await using var site = await StartAsync(
            """
            INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (2, N'Livella', 1);
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition) VALUES (2, N'CAL-9', N'x', 1, 1, 1, 1, 12, 1), (3, N'CAL-10', N'x', 1, 1, 1, 1, 12, 3), (4, N'ZETA', N'x', 1, 1, 1, 1, 12, 1);
            """);
        var form = (await site.GetAsync("gestore", "/strumenti/nuovo")).Body;
        Assert.Contains("data-note=\"Ultimo codice usato: CAL-10\">Tipo A", form, StringComparison.Ordinal);
        Assert.Contains("data-note=\"\">Livella", form, StringComparison.Ordinal);
        Assert.DoesNotContain("Ultimo codice usato", (await site.GetAsync("gestore", "/strumenti/1/modifica")).Body, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-002")]
    [InlineData("CAL-062", "CAL-001", "CAL-062", "CAL-OLD", "CX-900")]
    [InlineData("cal-10", "CAL-9", "cal-10", "CAL-2")]
    [InlineData("A00000000000000000000000000000000000000000000012", "A00000000000000000000000000000000000000000000012", "A00000000000000000000000000000000000000000000009")]
    [InlineData("10", "9", "10")]
    [InlineData(null, "CAL-1", "MIC-1")] // One of each: they follow no order.
    [InlineData(null, "ALFA", "BETA")]
    [InlineData(null)]
    public void The_last_code_is_the_highest_number_among_those_that_begin_alike(string? expected, params string[] codes) =>
        Assert.Equal(expected, SuggestCodes.LastOf(codes));

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "FR-004")]
    [Trait("Req", "FR-061")]
    public async Task One_thing_has_one_name_in_every_page()
    {
        await using var site = await StartAsync(
            """
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId) VALUES
                (1, '2027-03-14', 'S-1', N'x', 'Administer', 'AppearanceRow', N'1', N'{"AccentColor":"#000000","DefaultTheme":"Dark"}', N'{"AccentColor":"#FFFFFF","DefaultTheme":"System"}', N'r1');
            """);
        var menu = await site.GetAsync("gestore", "/strumenti");
        Assert.Contains(">Esporta</a>", menu.RawBody, StringComparison.Ordinal);
        Assert.Contains("href=\"/elenchi/tipi\">Tipi, reparti, ubicazioni</a>", menu.RawBody, StringComparison.Ordinal);
        Assert.Contains(">Nessuno, o persona non più attiva</option>", menu.Body, StringComparison.Ordinal);
        foreach (var (path, label) in ((string, string)[])[("tipi", "Nuovo tipo"), ("reparti", "Nuovo reparto"), ("ubicazioni", "Nuova ubicazione")])
        {
            Assert.Contains($"for=\"new-name\">{label}</label>", (await site.GetAsync("gestore", $"/elenchi/{path}")).Body, StringComparison.Ordinal);
        }

        Assert.Contains(">Cerca un collega</label>", (await site.GetAsync("gestore", "/strumenti/1/responsabile")).Body, StringComparison.Ordinal);
        Assert.Contains("Colore d'accento", (await site.GetAsync("amministratore", "/admin/aspetto")).Body, StringComparison.Ordinal);
        var log = (await site.GetAsync("amministratore", "/admin/audit")).Body;
        Assert.All(["Colore d'accento", "come il sistema"], text => Assert.Contains(text, log, StringComparison.Ordinal));
        const string NotSaved = "Non è stato salvato nulla. Correggi i campi segnalati";
        Assert.Contains(NotSaved, (await site.PostAsync("gestore", "/strumenti/nuovo", Form(("Code", "")))).Body, StringComparison.Ordinal);
        var number = await CalibrationHttpTests.OpenAsync(site, "gestore", "/strumenti/1/taratura");
        Assert.Contains(NotSaved, (await site.PostAsync("gestore", "/strumenti/1/taratura", ("RequestId", Guid.NewGuid().ToString()), ("Number", number))).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-023")]
    public async Task Before_voiding_the_certificates_can_be_opened()
    {
        await using var site = await StartAsync();
        var number = await CalibrationHttpTests.OpenAsync(site, "operatore", "/strumenti/1/taratura");
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in ((string, string)[])[("RequestId", Guid.NewGuid().ToString()), ("Number", number), ("Date", Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("InTolerance", "true"), ("Suitable", "true")])
        {
            form.Add(new StringContent(value), name);
        }

        form.Add(new ByteArrayContent("%PDF-1.4\n%%EOF"u8.ToArray()), "Document", "prova.pdf");
        Assert.Equal(HttpStatusCode.Redirect, (await site.SendFormAsync("operatore", "/strumenti/1/taratura", form)).Status);
        await using var db = site.Database.NewContext();
        var id = await db.Calibrations.Select(c => c.Id).SingleAsync(Token);
        Assert.Contains($"<a class=\"ti-file\" href=\"/tarature/{id}/documenti/1\" target=\"_blank\" rel=\"noopener\">prova.pdf</a>", (await site.GetAsync("gestore", $"/tarature/{id}/annulla")).RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-068")]
    public async Task A_wrong_colour_does_not_hide_how_the_others_are_used()
    {
        await using var site = await Site.StartAsync();
        var page = (await site.PostAsync("amministratore", "/admin/aspetto?handler=Save", ("AppName", "x"), ("PrimaryColor", "rosso"), ("AccentColor", "#6B7F93"), ("HeaderColor", "#123456"), ("Font", "System"), ("DefaultTheme", "System"))).Body;
        Assert.Equal(1, Regex.Count(page, "Scrivi il colore come"));
        Assert.Equal(2, Regex.Count(page, "Applicato: chiaro #[0-9A-F]{6}"));
        Assert.Contains("Applicato: chiaro #123456, scuro #123456", page, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-063")]
    [Trait("Req", "FR-064")]
    public async Task Without_the_database_the_overview_points_only_to_it()
    {
        await using var app = RunningApp.Build("Server=127.0.0.1,1;Database=x;Integrated Security=true;Connect Timeout=1");
        await app.StartAsync(Token);
        await using var site = new Site(null, app, []);
        await using var scope = app.Services.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token);
        Assert.Equal(
            ["Server attivo", "Processi pianificati", "Server di posta", "Coda delle mail"],
            all.Where(c => c is { Level: HealthLevel.Error, Detail: "Non verificabile senza database.", Advice: "Risolvi prima la riga Database.", Page: null }).Select(c => c.Name));
        Assert.Equal("/admin/connessione", all.Single(c => c.Name == "Database").Page);

        // Only the last known value is left: it must not look like the present one.
        var maintenance = await site.GetAsync("amministratore", "/admin/manutenzione");
        Assert.Contains("non si può sapere se la manutenzione è attiva", maintenance.Body, StringComparison.Ordinal);
        Assert.All(["Ora è", "<button"], text => Assert.DoesNotContain(text, Content(maintenance), StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-063")]
    [Trait("Req", "FR-064")]
    public async Task What_is_still_to_be_set_does_not_keep_the_overview_waiting()
    {
        await using var site = await Site.StartAsync();
        await using var scope = site.App.Services.CreateAsyncScope();
        // A database that accepts the connection and then does not answer.
        await using var db = site.Database.NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync(Token);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE app.RoleMapping ADD Attesa int NULL;", Token);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IOverview>().ListMissingAsync(Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"{watch.Elapsed}");
    }

    [Fact]
    [Trait("Req", "FR-063")]
    [Trait("Req", "FR-067")]
    public async Task During_maintenance_what_is_stopped_on_purpose_is_not_an_error()
    {
        await using var site = await Site.StartAsync(
            """
            INSERT INTO ops.JobRun (Id, Command, StartedAt, EndedAt, Succeeded) VALUES (1, 'run', '2026-01-01', '2026-01-01', 1);
            UPDATE ops.Installation SET MaintenanceOn = 1;
            """);
        await using var scope = site.App.Services.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token);
        Assert.All(["Processi pianificati", "Coda delle mail"], name =>
        {
            var row = all.Single(c => c.Name == name);
            Assert.Equal((HealthLevel.Warning, "/admin/manutenzione"), (row.Level, row.Page));
            Assert.Contains("per la manutenzione.", row.Detail, StringComparison.Ordinal);
        });
        await site.ExecuteAsync("UPDATE ops.Installation SET MaintenanceOn = 0;");
        all = await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token);
        Assert.Equal(HealthLevel.Error, all.Single(c => c.Name == "Processi pianificati").Level);
    }

    [Theory]
    [Trait("Req", "FR-063")]
    [Trait("Req", "SEC-12")]
    [InlineData(true, false, "rimuovi l'installazione e ricollegala", "comando configure")]
    [InlineData(false, true, "comando configure", "rimuovi l'installazione")]
    public async Task What_to_do_about_certificate_and_exceptions_is_what_setup_can_do(bool isTest, bool clearMail, string advice, string other)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The certificate is in the store of Windows.");
        await using var site = await Site.StartAsync();
        await using var scope = site.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var host = new HostSettings
        {
            InstallationId = Guid.NewGuid(),
            ActivationEpoch = 1,
            AdministratorsGroupSid = "S-1",
            SiteHost = "x",
            EventSource = "x",
            SqlServer = "x",
            CertificateThumbprint = new string('0', 40),
            TestEnvironment = isTest,
            AllowUnencryptedMail = clearMail,
        };
        var overview = new Overview(
            new OverviewOptions("1", site.Database.ConnectionString, host, Path.Combine(Path.GetTempPath(), "ti-test-not-there")), services.GetRequiredService<IGroupDirectory>(), services.GetRequiredService<IInstallationMonitor>(),
            services.GetRequiredService<IPanelSettings>(), services.GetRequiredService<IMailTransport>(), TimeProvider.System);
        var all = await overview.ExamineAsync(Token);
        var exceptions = all.Single(c => c.Name == "Eccezioni di sicurezza").Advice;
        Assert.Contains(advice, exceptions, StringComparison.Ordinal);
        Assert.DoesNotContain(other, exceptions, StringComparison.Ordinal);
        Assert.Equal(HealthLevel.Error, all.Single(c => c.Name == "File di log").Level); // The folder is not there: nothing can be written.
        // Not in the store: there is nothing to renew.
        Assert.Contains("importalo di nuovo", all.Single(c => c.Name == "Certificato del sito").Advice, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task The_trial_of_the_log_files_leaves_nothing_behind()
    {
        await using var site = await Site.StartAsync();
        await using var scope = site.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var folder = Directory.CreateTempSubdirectory("TI-Test-");
        try
        {
            var overview = new Overview(
                new OverviewOptions("1", site.Database.ConnectionString, null, folder.FullName), services.GetRequiredService<IGroupDirectory>(), services.GetRequiredService<IInstallationMonitor>(),
                services.GetRequiredService<IPanelSettings>(), services.GetRequiredService<IMailTransport>(), TimeProvider.System);
            Assert.Equal(HealthLevel.Good, (await overview.ExamineAsync(Token)).Single(c => c.Name == "File di log").Level);
            Assert.Empty(folder.GetFileSystemInfos());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [Trait("Req", "FR-067")]
    [InlineData(SetMaintenance.SetupMessage, "Setup")]
    [InlineData(ChangeConnection.MaintenanceMessage, "il cambio del database")]
    public async Task A_maintenance_started_by_a_program_is_not_attributed_to_anybody_nor_to_be_ended(string message, string program)
    {
        await using var site = await Site.StartAsync(
            $"""
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId) VALUES (1, '2026-01-01', 'S-1', N'SIM\estraneo', 'Administer', 'Installation', N'1', N'r1');
            UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'{message}';
            """);
        var page = await site.GetAsync("amministratore", "/admin/manutenzione");
        Assert.Contains($"L'ha avviata {program} e finisce da sola", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("estraneo", page.Body, StringComparison.Ordinal);
        var overview = await site.GetAsync("amministratore", "/admin");
        Assert.Contains($"L'ha avviata {program} e finisce da sola: aspetta.", overview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("terminala", overview.Body, StringComparison.Ordinal);

        // One started by a person still says by whom.
        await site.ExecuteAsync("UPDATE ops.Installation SET MaintenanceMessage = N'Torniamo alle 14';");
        site.App.Services.GetRequiredService<IInstallationMonitor>().Invalidate();
        Assert.Contains("estraneo", (await site.GetAsync("amministratore", "/admin/manutenzione")).Body, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-061")]
    [Trait("Req", "NFR-01")]
    [InlineData("/admin/ruoli")]
    [InlineData("/admin/manutenzione")]
    public async Task The_last_change_is_found_without_reading_the_whole_log(string page)
    {
        await using var site = await Site.StartAsync(
            """
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, After, RequestId)
            SELECT n, DATEADD(second, n, '2026-01-01'), 'S-1', N'x', 'ManageInstruments', 'Instrument', CAST(n AS nvarchar(10)), REPLICATE(N'x', 200), N'r'
            FROM (SELECT TOP 20000 CAST(ROW_NUMBER() OVER (ORDER BY a.object_id) AS int) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) numbers;
            """);
        await site.GetAsync("amministratore", page);
        await using var db = site.Database.NewContext();
        var reads = await db.Database.SqlQuery<long>(
            $"""
            SELECT ISNULL(MAX(s.max_logical_reads), 0) AS Value FROM sys.dm_exec_query_stats s CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t
            CROSS APPLY sys.dm_exec_plan_attributes(s.plan_handle) a
            WHERE a.attribute = 'dbid' AND CAST(a.value AS int) = DB_ID() AND t.text LIKE '%SELECT TOP(1)%audit%Entry%' AND t.text NOT LIKE '%dm_exec%'
            """).SingleAsync(Token);
        Assert.InRange(reads, 1, 50);
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task Two_people_on_the_same_item_do_not_undo_each_other()
    {
        await using var site = await StartAsync();
        const string Page = "/elenchi/tipi";
        var opened = await site.GetAsync("gestore", Page + "?modifica=1");
        (string, string)[] seen = [.. Regex.Matches(opened.RawBody, "name=\"(was\\w+)\" value=\"(.*?)\"").Select(m => (m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)))];
        Assert.Equal([("wasName", "Tipo A"), ("wasInterval", "12"), ("wasActive", "true")], seen);

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", Page, [("id", "1"), ("name", "Tipo A"), ("interval", "24"), ("active", "true"), .. seen])).Status);
        var second = await site.PostAsync("gestore", Page, [("id", "1"), ("name", "Tipo B"), ("interval", "12"), ("active", "true"), .. seen]);
        Assert.Contains("Qualcun altro ha appena cambiato questa voce: ora è \"Tipo A\", 24 mesi, utilizzabile.", second.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"Tipo B\"", second.RawBody, StringComparison.Ordinal); // Nothing typed is lost.
        await using var db = site.Database.NewContext();
        Assert.Equal(("Tipo A", 24), await db.InstrumentTypes.Select(t => new ValueTuple<string, int?>(t.Name, t.DefaultIntervalMonths)).SingleAsync(Token));

        // Saving again after the warning is a conscious choice.
        Assert.Contains("name=\"wasInterval\" value=\"24\"", second.RawBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", Page, ("id", "1"), ("name", "Tipo B"), ("interval", "12"), ("active", "true"), ("wasName", "Tipo A"), ("wasInterval", "24"), ("wasActive", "true"))).Status);

        // A refusal for another reason does not forget what had been seen.
        await site.ExecuteAsync("INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (2, N'Livella', 1);");
        var refused = await site.PostAsync("gestore", Page, ("id", "1"), ("name", "Livella"), ("interval", "12"), ("active", "true"), ("wasName", "Tipo B"), ("wasInterval", "12"), ("wasActive", "true"));
        Assert.Contains("Esiste già una voce", refused.Body, StringComparison.Ordinal);
        Assert.Contains("name=\"wasName\" value=\"Tipo B\"", refused.RawBody, StringComparison.Ordinal);
    }

    private static (string? Box, string? Text) Message(Reply page) =>
        Regex.Match(Content(page), "<p class=\"alert[^\"]* alert-(success|warning)[^\"]*\" role=\"status\">(.*?)</p>", RegexOptions.Singleline) is { Success: true } found
            ? (found.Groups[1].Value, Regex.Replace(Regex.Replace(found.Groups[2].Value, "<[^>]+>", ""), "\\s+", " ").Trim())
            : (null, null);

    private static string Content(Reply page) => page.Body[page.Body.IndexOf("<main", StringComparison.Ordinal)..page.Body.IndexOf("</main>", StringComparison.Ordinal)];

    private static IEnumerable<string> Counters(Reply page) =>
        Regex.Matches(page.Body, "ti-counter-number\">(.*?)</span>\\s*<span[^>]*>(.*?)</span>").Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}");

    /// <summary>Sends a form and returns where the answer leads.</summary>
    private static async Task<string> LocationAsync(Site site, string path, params (string Name, string Value)[] fields)
    {
        var user = path.StartsWith("/admin", StringComparison.Ordinal) ? "amministratore" : "gestore";
        var (cookie, token) = await Forgery.IssueAsync(site.App.Services, user);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent([.. fields.Select(f => KeyValuePair.Create(f.Name, f.Value)), KeyValuePair.Create("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private static (string Name, string Value)[] Form(params (string Name, string Value)[] changes)
    {
        var fields = new Dictionary<string, string>
        {
            ["Code"] = "NUOVO",
            ["Description"] = "Prova",
            ["TypeId"] = "1",
            ["DepartmentId"] = "1",
            ["LocationId"] = "1",
            ["SubjectToCalibration"] = "true",
            ["IntervalMonths"] = "",
        };
        foreach (var (name, value) in changes)
        {
            fields[name] = value;
        }

        return [.. fields.Select(f => (f.Key, f.Value))];
    }

    private static Task<Site> StartAsync(string? more = null) => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1);
        """ + more);
}
