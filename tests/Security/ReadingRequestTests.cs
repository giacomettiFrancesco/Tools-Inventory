using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.DevAuth;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>What only reads: from where it may be asked, where it leads, how much it may ask for.</summary>
public class ReadingRequestTests
{
    private const string Form = "/strumenti/1/taratura";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "SEC-04")]
    [InlineData("cross-site", "no-cors", "image")]
    [InlineData("cross-site", "no-cors", "empty")]
    [InlineData("cross-site", "cors", "empty")]
    [InlineData("cross-site", "navigate", "iframe")]
    [InlineData("cross-site", "navigate", "object")]
    [InlineData("same-site", "no-cors", "script")]
    public async Task What_a_page_of_another_site_loads_inside_itself_is_refused(string from, string mode, string into)
    {
        await using var site = await StartAsync();
        foreach (var method in (HttpMethod[])[HttpMethod.Get, HttpMethod.Head])
        {
            Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(site, method, Form, from, mode, into));
        }

        await using var db = site.Database.NewContext();
        Assert.False(await db.CalibrationNumbers.AnyAsync(Token));
    }

    [Theory]
    [Trait("Req", "SEC-04")]
    [InlineData("cross-site", "navigate", "document")] // A link in a mail read in the browser, or in the intranet.
    [InlineData("same-site", "navigate", "document")]
    [InlineData("same-origin", "cors", "empty")]
    [InlineData("same-origin", "no-cors", "image")]
    [InlineData("none", "navigate", "document")]
    [InlineData(null, null, null)] // Not a browser, or an old one.
    public async Task Links_and_the_pages_of_the_site_itself_go_on_working(string? from, string? mode, string? into)
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, await AskAsync(site, HttpMethod.Get, Form, from, mode, into));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(site, HttpMethod.Get, "/js/theme.js", from, mode, into));
    }

    [Theory]
    [Trait("Req", "FR-067")]
    [Trait("Req", "SEC-04")]
    [InlineData("//example.invalid/a?b=1")]
    [InlineData("///example.invalid")]
    public async Task After_a_maintenance_the_page_opens_again_only_in_this_site(string path)
    {
        await using var site = await StartAsync();
        await site.PostAsync("amministratore", "/admin/manutenzione", ("on", "true"));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://localhost" + path));
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, "lettore");
        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        var page = await response.Content.ReadAsStringAsync(Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("data-reopen=\"/\"", page, StringComparison.Ordinal);
        Assert.Contains("content=\"30;url=/\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("example.invalid", page, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-14")]
    [InlineData("/strumenti")]
    [InlineData("/scadenziario")]
    public async Task The_values_of_the_filters_have_a_limit_that_no_page_reaches(string path)
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", $"{path}?{Values("tipo", 60)}&{Values("reparto", 40)}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await site.GetAsync("lettore", $"{path}?{Values("tipo", 60)}&{Values("reparto", 41)}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", $"{path}?{string.Join('&', Enumerable.Repeat("tipo=1", 200))}")).Status); // One value, repeated.

        static string Values(string name, int count) => string.Join('&', Enumerable.Range(1, count).Select(id => $"{name}={id}"));
    }

    private static async Task<HttpStatusCode> AskAsync(Site site, HttpMethod method, string path, string? from, string? mode, string? into)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, "operatore");
        foreach (var (name, value) in ((string, string?)[])[("Sec-Fetch-Site", from), ("Sec-Fetch-Mode", mode), ("Sec-Fetch-Dest", into)])
        {
            if (value is not null)
            {
                request.Headers.Add(name, value);
            }
        }

        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        return response.StatusCode;
    }

    private static Task<Site> StartAsync() => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Banco', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1);
        """);
}
