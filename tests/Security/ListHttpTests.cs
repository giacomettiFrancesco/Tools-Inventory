using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>What surrounds the lists: search in the header, filters in use, home page, months of the schedule.</summary>
public class ListHttpTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-001")]
    public async Task An_exact_code_opens_its_card_and_anything_else_the_list()
    {
        await using var site = await StartAsync();
        foreach (var (text, expected) in ((string, string)[])
        [
            ("CAL-1", "/strumenti/1"), ("  cal-1 ", "/strumenti/1"), ("CAL%_1", "/strumenti/2"), ("CAL-", "/strumenti?testo=CAL-"), ("CAL*1", "/strumenti?testo=CAL*1"), ("calibro 1", "/strumenti?testo=calibro%201"),
            ("", "/strumenti"), ("   ", "/strumenti"), ("//example.invalid", "/strumenti?testo=%2F%2Fexample.invalid"), (new string('x', 3_000), "/strumenti?testo=" + new string('x', 3_000)),
        ])
        {
            var (status, location) = await LocationAsync(site, "lettore", "/cerca?testo=" + Uri.EscapeDataString(text));
            Assert.Equal((HttpStatusCode.Redirect, text, expected), (status, text, location));
        }

        Assert.Equal("/strumenti", (await LocationAsync(site, "lettore", "/cerca")).Location);
    }

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "SEC-02")]
    public async Task The_search_in_the_header_is_for_who_may_consult_instruments()
    {
        await using var site = await StartAsync();
        foreach (var user in (string[])["amministratore", "esterno"])
        {
            // The same answer for a code that exists and one that does not.
            Assert.All(await Task.WhenAll(site.GetAsync(user, "/cerca?testo=CAL-1"), site.GetAsync(user, "/cerca?testo=NO")), r => Assert.Equal(HttpStatusCode.Forbidden, r.Status));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await site.GetAsync(null, "/cerca?testo=CAL-1")).Status);
        foreach (var path in (string[])["/", "/strumenti", "/strumenti/1", "/export", "/preferenze", "/inesistente"])
        {
            Assert.Contains("action=\"/cerca\"", (await site.GetAsync("lettore", path)).RawBody, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("action=\"/cerca\"", (await site.GetAsync("amministratore", "/admin")).RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-001")]
    [Trait("Req", "FR-030")]
    public async Task Each_filter_in_use_is_shown_and_taken_away_by_itself()
    {
        await using var site = await StartAsync();
        Assert.DoesNotContain("Filtri attivi", (await site.GetAsync("lettore", "/strumenti?ordine=DueDate&tipo=&stato=")).Body, StringComparison.Ordinal);

        var active = Active(await site.GetAsync(
            "lettore", "/strumenti?testo=a%26b&tipo=1&reparto=1&reparto=2&reparto=99&responsabile=0&responsabile=-1&responsabile=1&stato=Expired&condizione=OnLoan&ordine=DueDate&inverso=true&pagina=3"));
        Assert.Equal(
            ["Cerca: a&b", "Tipo: Tipo A", "Reparto: Collaudo", "Reparto: Officina", "Reparto: voce 99, non più in elenco", "Responsabile: nessuno", "Responsabile: nessuno, o persona non più attiva", "Responsabile: Rossi",
                "Stato: scaduto", "Condizione: in prestito"],
            active.Select(a => a.Label));
        string[] all = ["testo=a%26b", "tipo=1", "reparto=1", "reparto=2", "reparto=99", "responsabile=0", "responsabile=-1", "responsabile=1", "stato=Expired", "condizione=OnLoan"];
        for (var i = 0; i < all.Length; i++)
        {
            // Only that one goes. The order stays, the page does not: with fewer filters it would be another one.
            var parts = active[i].Address.Split('?');
            Assert.Equal("/strumenti", parts[0]);
            Assert.Equal([.. all.Where((_, other) => other != i), "inverso=true", "ordine=DueDate"], parts[1].Split('&').OrderBy(p => Array.IndexOf(all, p) is >= 0 and var at ? at : 99).ThenBy(p => p, StringComparer.Ordinal));
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", active[i].Address)).Status);
        }

        // The schedule keeps its month, and has no status to choose.
        var month = Active(await site.GetAsync("lettore", "/scadenziario?mese=2031-05&tipo=1&stato=Expired"));
        Assert.Equal([("Tipo: Tipo A", "/scadenziario?mese=2031-05")], month);
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    [Trait("Req", "FR-001")]
    public async Task A_hostile_text_stays_text_among_the_filters_in_use()
    {
        await using var site = await StartAsync();
        const string Text = "\"><img src=x onerror=alert(1)>";
        var page = await site.GetAsync("lettore", "/strumenti?tipo=1&testo=" + Uri.EscapeDataString(Text));
        Assert.DoesNotContain("<img src=x", page.RawBody, StringComparison.Ordinal);
        var active = Active(page);
        Assert.Equal("Cerca: " + Text, active[0].Label);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", active[1].Address)).Status);
    }

    [Fact]
    [Trait("Req", "FR-013")]
    [Trait("Req", "FR-063")]
    public async Task The_home_page_leaves_out_what_is_already_known()
    {
        await using var site = await StartAsync();
        var home = await site.GetAsync("lettore", "/");
        Assert.Contains(">CAL-1</a>", home.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Responsabile", home.Body, StringComparison.Ordinal); // It would be the same name on every row.
        Assert.Contains("Responsabile</a>", (await site.GetAsync("lettore", "/strumenti")).Body, StringComparison.Ordinal);

        // Who may only administer finds the panel, without a page in between.
        Assert.Equal((HttpStatusCode.Redirect, "/admin"), await LocationAsync(site, "amministratore", "/"));
    }

    [Fact]
    [Trait("Req", "FR-030")]
    [Trait("Req", "NFR-08")]
    public async Task The_schedule_says_which_months_are_past_and_which_is_the_current_one()
    {
        await using var site = await StartAsync();
        var today = new RomeClock(TimeProvider.System).Today;
        // The first day of this month and of those around it: whatever the day, the current month is neither past nor future.
        await site.ExecuteAsync(
            $"UPDATE app.Instrument SET FirstDueDate = DATEADD(month, Id - 2, '{today:yyyy-MM}-01') WHERE Id IN (1, 2, 3);");
        var page = (await site.GetAsync("lettore", "/scadenziario")).Body;
        var labels = Regex.Matches(page, "aria-label=\"(1, [^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, labels.Count);
        Assert.EndsWith(", mese passato", labels[0], StringComparison.Ordinal);
        Assert.EndsWith(", mese in corso", labels[1], StringComparison.Ordinal);
        Assert.Matches("^1, \\p{L}+ \\d{4}$", labels[2]);
        Assert.Single(Regex.Matches(page, "<td class=\"ti-past\">"));
        Assert.Single(Regex.Matches(page, "<td class=\"ti-now\">"));
    }

    private static IReadOnlyList<(string Label, string Address)> Active(Reply page)
    {
        var list = Regex.Match(page.RawBody, "<ul class=\"ti-chips\".*?</ul>", RegexOptions.Singleline).Value;
        return [.. Regex.Matches(list, "href=\"([^\"]*)\"[^>]*><span class=\"visually-hidden\">Togli </span>([^<]*)</a>").Select(m => (WebUtility.HtmlDecode(m.Groups[2].Value), WebUtility.HtmlDecode(m.Groups[1].Value)))];
    }

    private static async Task<(HttpStatusCode Status, string? Location)> LocationAsync(Site site, string user, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        return (response.StatusCode, response.Headers.Location?.OriginalString);
    }

    /// <summary>Three instruments; the first one belongs to the simulated reader, who is person 1.</summary>
    private static Task<Site> StartAsync() => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1), (2, N'Officina', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, FirstDueDate, Condition)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, '2031-05-10', 1), (2, N'CAL%_1', N'Micrometro', 1, 1, 1, 1, 12, '2031-05-11', 1), (3, N'CAL-10', N'Livella', 1, 2, 1, 1, 12, '2031-05-12', 1);
        INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, AccountState) VALUES (1, NEWID(), 'S-1-5-21-1000000001-1000000002-1000000003-1001', N'Rossi', 1);
        INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy) VALUES (1, 1, 1, N'Rossi', SYSUTCDATETIME(), N'x');
        """);
}
