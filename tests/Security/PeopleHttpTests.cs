using System.Net;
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
    public async Task Only_managers_can_search_people_and_assign()
    {
        await using var site = await StartAsync();
        foreach (var user in (string[])["lettore", "operatore", "amministratore"])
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

    private static Task<Site> StartAsync() => Site.StartAsync(data: SyntheticInventory.Create(instruments: 9, calibrations: 20));
}
