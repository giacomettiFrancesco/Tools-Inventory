using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.DevAuth;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Security;

public class PeopleHttpTests
{
    private const string Reader = "S-1-5-21-1000000001-1000000002-1000000003-1001";
    private const string Operator = "S-1-5-21-1000000001-1000000002-1000000003-1002";
    private const string Disabled = "S-1-5-21-1000000001-1000000002-1000000003-1006";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-010")]
    [Trait("Req", "FR-011")]
    [Trait("Req", "FR-013")]
    public async Task A_responsible_is_searched_assigned_and_sees_only_their_own_instruments()
    {
        await using var site = await StartAsync();
        var search = await site.GetAsync("gestore", "/strumenti/1/responsabile?persona=prova");
        Assert.Contains("Lettore Di Prova", search.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Account Disabilitato", (await site.GetAsync("gestore", "/strumenti/1/responsabile?persona=disabilitato")).Body, StringComparison.Ordinal);
        Assert.Contains("almeno 3 caratteri", (await site.GetAsync("gestore", "/strumenti/1/responsabile?persona=pr")).Body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Reader))).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/2/responsabile", ("sid", Operator))).Status);
        Assert.Contains("account è disabilitato", (await site.PostAsync("gestore", "/strumenti/3/responsabile", ("sid", Disabled))).Body, StringComparison.Ordinal);

        var card = await site.GetAsync("lettore", "/strumenti/1");
        Assert.Contains("Lettore Di Prova", card.Body, StringComparison.Ordinal);
        Assert.Contains("a oggi", card.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/responsabile", card.Body, StringComparison.Ordinal);

        var own = await site.GetAsync("lettore", "/");
        Assert.Contains("STR-00001", own.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("STR-00002", own.Body, StringComparison.Ordinal);
        Assert.Contains("Nessuno strumento è assegnato a te", (await site.GetAsync("gestore", "/")).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("STR-", (await site.GetAsync("amministratore", "/")).Body, StringComparison.Ordinal);

        Assert.Contains("7 strumenti, pagina", (await site.GetAsync("lettore", "/strumenti?responsabile=0")).Body, StringComparison.Ordinal); // Nine, less the two assigned.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/1/responsabile")).Status);
        Assert.Contains("Nessuno strumento è assegnato a te", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("gestore", "/strumenti/999/responsabile")).Status);
    }

    [Fact]
    [Trait("Req", "FR-012")]
    public async Task All_the_instruments_of_a_person_pass_to_another_one()
    {
        await using var site = await StartAsync();
        foreach (var id in (int[])[1, 2, 3])
        {
            await site.PostAsync("gestore", $"/strumenti/{id}/responsabile", ("sid", Reader));
        }

        await using var db = site.Database.NewContext();
        var from = await db.People.Select(p => p.Id).SingleAsync(Token);
        Assert.Contains("Lettore Di Prova", (await site.GetAsync("gestore", "/riassegna")).Body, StringComparison.Ordinal);
        Assert.Contains("sono la stessa", (await site.PostAsync("gestore", "/riassegna", ("da", $"{from}"), ("sid", Reader), ("attesi", "3"))).Body, StringComparison.Ordinal);
        Assert.Contains("non esiste più", (await site.PostAsync("gestore", "/riassegna", ("da", $"{from}"))).Body, StringComparison.Ordinal);

        // First a page that says what is about to happen, and changes nothing. The person who has them now is not offered.
        var search = await site.GetAsync("gestore", $"/riassegna?da={from}&persona=prova");
        Assert.Contains($"name=\"a\" value=\"{Operator}\"", search.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain(Reader, search.RawBody, StringComparison.Ordinal);
        var confirm = await site.GetAsync("gestore", $"/riassegna?da={from}&a={Operator}");
        Assert.All(["3 strumenti", "Lettore Di Prova", "Operatore Di Prova", "name=\"attesi\" value=\"3\""], text => Assert.Contains(text, confirm.RawBody, StringComparison.Ordinal));
        Assert.Contains("sono la stessa", (await site.GetAsync("gestore", $"/riassegna?da={from}&a={Reader}")).Body, StringComparison.Ordinal);
        Assert.Contains("non esiste più", (await site.GetAsync("gestore", $"/riassegna?da={from}&a=S-1-5-21-0")).Body, StringComparison.Ordinal);
        Assert.Contains("è la persona di partenza", (await site.GetAsync("gestore", $"/riassegna?da={from}&persona=lettore")).Body, StringComparison.Ordinal);
        foreach (var fields in ((string, string)[][])[[("da", $"{from}"), ("sid", Operator), ("attesi", "2")], [("da", $"{from}"), ("sid", Operator)]])
        {
            // Another number, or a form without the confirmation: nothing moves, and the confirmation comes back with the number of now.
            var again = await site.PostAsync("gestore", "/riassegna", fields);
            Assert.Contains("sono diventati 3", again.Body, StringComparison.Ordinal);
            Assert.Contains("name=\"attesi\" value=\"3\"", again.RawBody, StringComparison.Ordinal);
        }

        Assert.Equal(3, await db.Assignments.CountAsync(a => a.PersonId == from && a.EndedAt == null, Token));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/riassegna", ("da", $"{from}"), ("sid", Operator), ("attesi", "3"))).Status);
        var to = await db.People.Where(p => p.Sid == Operator).Select(p => p.Id).SingleAsync(Token);
        Assert.Contains("3 strumenti passati da Lettore Di Prova a Operatore Di Prova", (await site.GetAsync("gestore", $"/riassegna?fatti=3&prima={from}&nuovo={to}")).Body, StringComparison.Ordinal);

        Assert.Contains("I miei strumenti: 3", (await site.GetAsync("operatore", "/")).Body, StringComparison.Ordinal);
        Assert.Contains("non ha strumenti", (await site.PostAsync("gestore", "/riassegna", ("da", $"{from}"), ("sid", Operator))).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-010")]
    public async Task When_the_directory_is_down_only_the_search_stops()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Reader));
        site.App.Services.GetRequiredService<SimulatedDirectory>().IsDown = true;

        Assert.Contains("Active Directory non risponde", (await site.GetAsync("gestore", "/strumenti/1/responsabile?persona=prova")).Body, StringComparison.Ordinal);
        Assert.Contains("Active Directory non risponde", (await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Operator))).Body, StringComparison.Ordinal);
        Assert.Contains("STR-00001", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);
        // Taking the responsibility away does not need the directory.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/1/responsabile")).Status);
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public async Task Searches_are_limited_and_assigning_many_instruments_is_not()
    {
        await using var site = await StartAsync();
        for (var i = 0; i < 27; i++)
        {
            var address = $"/strumenti/{1 + (i % 9)}/responsabile";
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("gestore", address)).Status);
            Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("sid", i % 2 == 0 ? Reader : Operator))).Status);
        }

        var searches = new List<HttpStatusCode>();
        for (var i = 0; i < 22; i++)
        {
            searches.Add((await site.GetAsync("gestore", "/riassegna?persona=prova")).Status);
        }

        Assert.Equal(2, searches.Count(s => s == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task A_disabled_responsible_is_reported_on_the_instrument()
    {
        await using var site = await StartAsync();
        await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Reader));
        await using var db = site.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE app.Person SET AccountState = 2;", Token);

        foreach (var page in (string[])["/strumenti/1", "/strumenti?testo=STR-00001", "/riassegna"])
        {
            Assert.Contains("account disabilitato", (await site.GetAsync("gestore", page)).Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "FR-060")]
    [Trait("Req", "SEC-02")]
    public async Task Only_operators_can_search_people_and_assign()
    {
        await using var site = await StartAsync();
        foreach (var user in (string[])["lettore", "amministratore"])
        {
            foreach (var page in (string[])["/strumenti/1/responsabile", "/strumenti/1/responsabile?persona=prova", "/riassegna", "/riassegna?persona=prova"])
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, page)).Status);
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, "/strumenti/1/responsabile", ("sid", Reader))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, "/riassegna", ("da", "1"), ("sid", Reader))).Status);
        }

        await using var db = site.Database.NewContext();
        Assert.False(await db.Assignments.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-002")]
    [Trait("Req", "FR-010")]
    [Trait("Req", "FR-011")]
    public async Task The_responsible_is_chosen_in_the_form_of_the_instrument()
    {
        await using var site = await StartAsync();
        // Only a name, as without scripts; then the person chosen among those offered.
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Responsible", "lettore"))).Status);
        Assert.Equal("Lettore Di Prova", await NowAsync(site, 1));
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 2, ("Responsible", "Operatore Di Prova"), ("ResponsibleSid", Operator))).Status);
        Assert.Equal("Operatore Di Prova", await NowAsync(site, 2));

        // A name of more than one is asked, with everything typed still there.
        var several = await SaveAsync(site, 3, ("Responsible", "prova"), ("Notes", "Da non perdere"));
        Assert.All(["Più persone corrispondono", "Lettore Di Prova", "Operatore Di Prova", "Da non perdere"], text => Assert.Contains(text, several.Body, StringComparison.Ordinal));
        Assert.Contains($"type=\"radio\" id=\"sid-{Reader}\"", several.RawBody, StringComparison.Ordinal);
        Assert.Contains("Nessuna persona con questo nome", (await SaveAsync(site, 3, ("Responsible", "Inesistente"))).Body, StringComparison.Ordinal);
        Assert.Contains("almeno 3 caratteri", (await SaveAsync(site, 3, ("Responsible", "pr"))).Body, StringComparison.Ordinal);
        Assert.Contains("account è disabilitato", (await SaveAsync(site, 3, ("Responsible", "x"), ("ResponsibleSid", Disabled))).Body, StringComparison.Ordinal);
        Assert.Contains("account è disabilitato", (await SaveAsync(site, 3, ("Responsible", "x"), ("ResponsibleSid", "S-1*)(cn=*"))).Body, StringComparison.Ordinal);
        Assert.Null(await NowAsync(site, 3));

        // Saved again without touching it: no new period, and the history does not grow.
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Notes", "Altro"))).Status);
        await using var db = site.Database.NewContext();
        Assert.Equal(1, await db.Assignments.CountAsync(a => a.InstrumentId == 1, Token));
        // Emptied, nobody answers for it any more.
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Responsible", ""))).Status);
        Assert.Null(await NowAsync(site, 1));

        // Also when it is created: all or nothing.
        (string, string)[] created = [("Code", "NUOVO-1"), ("Description", "Nuovo"), ("TypeId", "1"), ("DepartmentId", "1"), ("LocationId", "1"), ("SubjectToCalibration", "true"), ("IntervalMonths", "12")];
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync("operatore", "/strumenti/nuovo", [.. created, ("Responsible", "Inesistente")])).Status);
        Assert.False(await db.Instruments.AnyAsync(i => i.Code == "NUOVO-1", Token));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("operatore", "/strumenti/nuovo", [.. created, ("Responsible", "Lettore Di Prova")])).Status);
        Assert.Equal("Lettore Di Prova", await NowAsync(site, await db.Instruments.Where(i => i.Code == "NUOVO-1").Select(i => i.Id).SingleAsync(Token)));
    }

    [Fact]
    [Trait("Req", "FR-010")]
    [Trait("Req", "FR-011")]
    public async Task The_responsible_changed_by_somebody_else_is_not_overwritten()
    {
        await using var site = await StartAsync();
        var form = await FormAsync(site, 1); // Opened now, saved after the other one.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", Reader))).Status);
        form["Responsible"] = "Operatore Di Prova";
        form["Description"] = "Non salvata";
        var late = await site.PostAsync("operatore", "/strumenti/1/modifica", [.. form.Select(f => (f.Key, f.Value))]);
        Assert.Contains("ora è Lettore Di Prova", late.Body, StringComparison.Ordinal);
        Assert.Equal("Lettore Di Prova", await NowAsync(site, 1));
        await using var db = site.Database.NewContext();
        Assert.False(await db.Instruments.AnyAsync(i => i.Description == "Non salvata", Token));
    }

    [Fact]
    [Trait("Req", "FR-010")]
    public async Task With_the_directory_down_an_instrument_is_saved_as_long_as_its_responsible_stays()
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Responsible", "Lettore Di Prova"))).Status);
        site.App.Services.GetRequiredService<SimulatedDirectory>().IsDown = true;
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Notes", "Si salva"))).Status);
        Assert.Contains("Rimetti Lettore Di Prova e salva il resto", (await SaveAsync(site, 1, ("Responsible", "Operatore"))).Body, StringComparison.Ordinal);
        Assert.Contains("Lascia vuoto e salva il resto", (await SaveAsync(site, 2, ("Responsible", "Operatore"))).Body, StringComparison.Ordinal);
        Assert.Contains("Active Directory non risponde", (await site.GetAsync("operatore", "/persone?persona=prova")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Responsible", ""))).Status); // Taking it away does not need it.
    }

    [Fact]
    [Trait("Req", "SEC-02")]
    [Trait("Req", "SEC-14")]
    public async Task The_people_offered_while_typing_have_the_permission_and_the_limit_of_the_search()
    {
        await using var site = await StartAsync();
        Assert.All(["lettore", "amministratore", "esterno"], user => Assert.Equal(HttpStatusCode.Forbidden, site.GetAsync(user, "/persone?persona=prova").GetAwaiter().GetResult().Status));
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.GetAsync(null, "/persone?persona=prova")).Status);

        using var found = System.Text.Json.JsonDocument.Parse((await site.GetAsync("operatore", "/persone?persona=lettore")).RawBody);
        var person = Assert.Single(found.RootElement.GetProperty("people").EnumerateArray());
        Assert.Equal((Reader, "Lettore Di Prova"), (person.GetProperty("sid").GetString(), person.GetProperty("name").GetString()));
        Assert.Equal(["sid", "name", "detail"], person.EnumerateObject().Select(p => p.Name)); // Nothing else leaves the directory.
        Assert.Contains("almeno 3 caratteri", (await site.GetAsync("operatore", "/persone?persona=pr")).Body, StringComparison.Ordinal);
        Assert.Contains("almeno 3 caratteri", (await site.GetAsync("operatore", "/persone")).Body, StringComparison.Ordinal);

        var searches = new List<HttpStatusCode>();
        for (var i = 0; i < 20; i++)
        {
            searches.Add((await site.GetAsync("operatore", "/persone?persona=prova")).Status);
        }

        Assert.Equal(2, searches.Count(s => s == HttpStatusCode.TooManyRequests)); // Two have been made above.
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, 1, ("Responsible", "Lettore Di Prova"))).Status); // Work goes on.
    }

    private static async Task<string?> NowAsync(Site site, int id)
    {
        await using var db = site.Database.NewContext();
        return await db.Assignments.Where(a => a.InstrumentId == id && a.EndedAt == null).Select(a => a.PersonNameSnapshot).SingleOrDefaultAsync(Token);
    }

    /// <summary>What the browser would send without touching anything.</summary>
    private static async Task<Dictionary<string, string>> FormAsync(Site site, int id)
    {
        var page = (await site.GetAsync("operatore", $"/strumenti/{id}/modifica")).RawBody;
        await using var db = site.Database.NewContext();
        var instrument = await db.Instruments.SingleAsync(i => i.Id == id, Token);
        return new()
        {
            ["Code"] = instrument.Code,
            ["Description"] = instrument.Description,
            ["TypeId"] = $"{instrument.TypeId}",
            ["DepartmentId"] = $"{instrument.DepartmentId}",
            ["LocationId"] = $"{instrument.LocationId}",
            ["SubjectToCalibration"] = instrument.SubjectToCalibration ? "true" : "false",
            ["IntervalMonths"] = $"{instrument.IntervalMonths}",
            ["version"] = Value("version"),
            ["Responsible"] = Value("Responsible"),
            ["ResponsibleSeen"] = Value("ResponsibleSeen"),
        };

        string Value(string name) => WebUtility.HtmlDecode(Regex.Match(page, $"<input[^>]*name=\"{name}\"[^>]*?(?: value=\"([^\"]*)\")?[^>]*>").Value is var tag ? Regex.Match(tag, " value=\"([^\"]*)\"").Groups[1].Value : "");
    }

    private static async Task<Reply> SaveAsync(Site site, int id, params (string Name, string Value)[] changes)
    {
        var form = await FormAsync(site, id);
        foreach (var (name, value) in changes)
        {
            form[name] = value;
        }

        return await site.PostAsync("operatore", $"/strumenti/{id}/modifica", [.. form.Select(f => (f.Key, f.Value))]);
    }

    private static Task<Site> StartAsync() => Site.StartAsync(data: SyntheticInventory.Create(instruments: 9, calibrations: 20));
}
