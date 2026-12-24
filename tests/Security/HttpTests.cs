using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.DevAuth;
using ToolsInventory.Tests.Integration;
using ToolsInventory.Web.Security;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>The application on a real database, reached through HTTP like a browser would.</summary>
public sealed class RunningApp : IAsyncLifetime
{
    internal InventoryDatabase Database { get; private set; } = null!;
    internal WebApplication App { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Database = await InventoryDatabase.CreateAsync(null, CancellationToken.None);
        App = Build(Database.ConnectionString);
        await App.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await Database.DisposeAsync();
    }

    internal static WebApplication Build(string connection) => DevHost.Build(
        ["--environment", "Development", "--ConnectionStrings:Inventory", connection], b => b.WebHost.UseTestServer());
}

public partial class HttpTests(RunningApp running) : IClassFixture<RunningApp>
{
    private const string Page = "/elenchi/reparti";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "SEC-02")]
    [Trait("Req", "FR-060")]
    [InlineData("lettore")]
    [InlineData("operatore")]
    [InlineData("amministratore")]
    public async Task Direct_requests_without_the_permission_are_refused(string user)
    {
        // This user cannot open the page, so the token is issued directly: only the role is missing.
        var form = await IssueTokenAsync(user);
        using var read = await SendAsync(HttpMethod.Get, user);
        using var write = await PostAsync(form, user, "Abusivo");
        using var allowed = await PostAsync(await IssueTokenAsync("gestore"), "gestore", $"Permesso {user}");

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode); // The same way works for who has the role.
        Assert.False(await ExistsAsync("Abusivo"));
        Assert.Contains("Permesso mancante", await read.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-04")]
    public async Task A_write_needs_token_and_same_origin()
    {
        var form = await OpenFormAsync("gestore");

        using var withoutToken = await PostAsync(form with { Token = "" }, "gestore", "Senza token");
        using var otherSite = await PostAsync(form, "gestore", "Altro sito", ("Sec-Fetch-Site", "cross-site"));
        using var sameSite = await PostAsync(form, "gestore", "Stesso dominio", ("Sec-Fetch-Site", "same-site"));
        using var otherOrigin = await PostAsync(form, "gestore", "Altra origine", ("Origin", "https://example.invalid"));
        using var nullOrigin = await PostAsync(form, "gestore", "Origine nulla", ("Origin", "null"));
        using var valid = await PostAsync(form, "gestore", "Valido", ("Sec-Fetch-Site", "same-origin"), ("Origin", "http://localhost"));

        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        Assert.All([otherSite, sameSite, otherOrigin, nullOrigin], r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal(HttpStatusCode.Redirect, valid.StatusCode);
        await using var db = running.Database.NewContext();
        Assert.Equal(["Valido"], await db.Departments
            .Where(d => new[] { "Senza token", "Altro sito", "Stesso dominio", "Altra origine", "Origine nulla", "Valido" }.Contains(d.Name))
            .Select(d => d.Name).ToListAsync(Token));
    }

    [Theory]
    [Trait("Req", "SEC-05")]
    [Trait("Req", "SEC-06")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("\"><img src=x onerror=alert(1)>")]
    [InlineData("'; DROP TABLE app.Department; --")]
    [InlineData("%_[a-z]")]
    public async Task Hostile_text_is_stored_and_shown_as_text(string text)
    {
        var form = await OpenFormAsync("gestore");
        using var write = await PostAsync(form, "gestore", text);
        Assert.Equal(HttpStatusCode.Redirect, write.StatusCode);
        Assert.True(await ExistsAsync(text));

        await using var db = running.Database.NewContext();
        var id = await db.Departments.Where(d => d.Name == text).Select(d => d.Id).SingleAsync(Token);
        foreach (var (address, expected) in ((string, string)[])[(Page, $"<td>{text}</td>"), ($"{Page}?modifica={id}", $"value=\"{text}\"")])
        {
            using var page = await SendAsync(HttpMethod.Get, "gestore", address);
            var html = await page.Content.ReadAsStringAsync(Token);
            Assert.Contains(expected, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            // The page has its own script and images, never with this content.
            Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task A_refused_value_comes_back_with_its_message()
    {
        var form = await OpenFormAsync("gestore");
        (await PostAsync(form, "gestore", "Doppione")).Dispose();
        using var response = await PostAsync(form, "gestore", "doppione");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Esiste già una voce con il nome \"doppione\".", html, StringComparison.Ordinal);
        Assert.Contains("value=\"doppione\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("/", "gestore", HttpStatusCode.OK)]
    [InlineData("/", "esterno", HttpStatusCode.Forbidden)]
    [InlineData("/", null, HttpStatusCode.Unauthorized)]
    [InlineData("/inesistente", "gestore", HttpStatusCode.NotFound)]
    public async Task Every_response_has_the_security_headers(string path, string? user, HttpStatusCode expected)
    {
        using var response = await SendAsync(HttpMethod.Get, user, path);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(SecurityHeadersMiddleware.ContentSecurityPolicy, Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        Assert.False(response.Headers.Contains("Server"));
        Assert.DoesNotContain("unsafe", SecurityHeadersMiddleware.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-06")]
    [InlineData("/lib/bootstrap/bootstrap.min.css", true)]
    [InlineData("/js/calibration.js", true)]
    [InlineData("/tema/0.css", true)]
    [InlineData("/tema/caratteri/SourceSans3-Regular.ttf", true)]
    [InlineData("/", false)] // The size of a page must not depend on what it contains together with what comes from the address.
    [InlineData("/strumenti?testo=prova", false)]
    public async Task Only_what_is_the_same_for_everybody_is_compressed(string path, bool compressed)
    {
        using var plain = await SendAsync(HttpMethod.Get, "gestore", path);
        using var request = Request(HttpMethod.Get, "gestore", path);
        request.Headers.Add("Accept-Encoding", "gzip, br");
        using var response = await running.App.GetTestClient().SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(compressed ? ["br"] : [], response.Content.Headers.ContentEncoding);
        Assert.Equal(Header(plain, "Cache-Control"), Header(response, "Cache-Control"));
        if (compressed)
        {
            Assert.Equal("Accept-Encoding", Header(response, "Vary"));
            await using var content = new BrotliStream(await response.Content.ReadAsStreamAsync(Token), CompressionMode.Decompress);
            using var whole = new MemoryStream();
            await content.CopyToAsync(whole, Token);
            Assert.Equal(await plain.Content.ReadAsByteArrayAsync(Token), whole.ToArray());
        }
    }
    [Fact]
    [Trait("Req", "SEC-13")]
    public async Task Errors_show_a_reference_and_no_technical_detail()
    {
        await using var broken = RunningApp.Build("Server=127.0.0.1,1;Database=x;User ID=utente;Password=segreta;Connect Timeout=1");
        await broken.StartAsync(Token);
        using var request = Request(HttpMethod.Get, "gestore", Page);
        using var response = await broken.GetTestClient().SendAsync(request, Token);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Token));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("L'archivio dei dati non risponde", html, StringComparison.Ordinal);
        Assert.Matches("<code>.+</code>", html);
        Assert.All(["Exception", "127.0.0.1", "utente", "segreta", " at ", "SqlClient"],
            detail => Assert.DoesNotContain(detail, html, StringComparison.Ordinal));
        // Administrators are known without the database, and from the home page they reach the panel that repairs it.
        using var home = Request(HttpMethod.Get, "amministratore", "/");
        using var homeResponse = await broken.GetTestClient().SendAsync(home, Token);
        Assert.Equal((HttpStatusCode.Redirect, "/admin"), (homeResponse.StatusCode, homeResponse.Headers.Location?.OriginalString));
        using var panel = Request(HttpMethod.Get, "amministratore", "/admin");
        using var panelResponse = await broken.GetTestClient().SendAsync(panel, Token);
        Assert.Equal(HttpStatusCode.OK, panelResponse.StatusCode);
        Assert.Equal((503, "Unhealthy"), await HealthAsync(broken, "/health/ready", "127.0.0.1"));
        Assert.Equal((200, "Healthy"), await HealthAsync(broken, "/health/live", "127.0.0.1"));
    }

    [Fact]
    [Trait("Req", "SEC-13")]
    public async Task Health_checks_answer_only_to_this_machine()
    {
        Assert.Equal((200, "Healthy"), await HealthAsync(running.App, "/health/ready", "127.0.0.1"));
        Assert.Equal((200, "Healthy"), await HealthAsync(running.App, "/health/live", "::1"));
        Assert.Equal(404, (await HealthAsync(running.App, "/health/live", "192.0.2.10")).Status);
        Assert.Equal(404, (await HealthAsync(running.App, "/health/ready", null)).Status);
    }

    [Theory]
    [Trait("Req", "FR-063")]
    [InlineData("INSERT INTO ops.MigrationHistory VALUES (N'29990101000000_Future', N'99')", 200, "Healthy", "Risponde, ", null)]
    [InlineData("DELETE FROM ops.MigrationHistory WHERE MigrationId = (SELECT MAX(MigrationId) FROM ops.MigrationHistory)", 503, "Unhealthy", "Lo schema è più vecchio del programma", "comando update")]
    [InlineData("INSERT INTO ops.MigrationHistory VALUES (N'29990101000000_Future_Breaking', N'99')", 200, "Degraded", "Una versione più recente del programma ha cambiato lo schema", "Installa quella versione")]
    public async Task A_schema_that_is_not_the_one_of_the_program_is_noticed_with_what_to_do(string change, int status, string health, string detail, string? advice)
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var app = RunningApp.Build(database.ConnectionString);
        await app.StartAsync(Token);
        Assert.Equal((200, "Healthy"), await HealthAsync(app, "/health/ready", "127.0.0.1"));
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync(change, Token);

        Assert.Equal((status, health), await HealthAsync(app, "/health/ready", "127.0.0.1"));
        using var request = Request(HttpMethod.Get, "amministratore", "/admin");
        using var response = await app.GetTestClient().SendAsync(request, Token);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Token));
        Assert.Contains(detail, html, StringComparison.Ordinal);
        Assert.Contains(advice ?? detail, html, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task During_maintenance_the_message_reaches_the_user_and_nothing_is_written()
    {
        // Own database: maintenance would disturb the other tests.
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var app = RunningApp.Build(database.ConnectionString);
        await app.StartAsync(Token);
        var form = await OpenFormAsync("gestore", app);
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'Torniamo alle 14.';", Token);

        using var response = await PostAsync(form, "gestore", "In manutenzione", app);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Torniamo alle 14.", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.False(await db.Departments.AnyAsync(Token));
    }

    private async Task<Form> IssueTokenAsync(string user)
    {
        var (cookie, token) = await Forgery.IssueAsync(running.App.Services, user);
        return new Form(cookie, token);
    }

    private async Task<Form> OpenFormAsync(string user, WebApplication? app = null)
    {
        using var request = Request(HttpMethod.Get, user, Page);
        using var response = await (app ?? running.App).GetTestClient().SendAsync(request, Token);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(Token);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        return new Form(cookie.Split(';')[0], TokenField().Match(html).Groups[1].Value);
    }

    private Task<HttpResponseMessage> PostAsync(Form form, string user, string name, params (string Name, string Value)[] headers) =>
        PostAsync(form, user, name, running.App, headers);

    private static async Task<HttpResponseMessage> PostAsync(
        Form form, string user, string name, WebApplication app, params (string Name, string Value)[] headers)
    {
        using var request = Request(HttpMethod.Post, user, Page);
        request.Headers.Add("Cookie", form.Cookie);
        foreach (var (header, value) in headers)
        {
            request.Headers.Add(header, value);
        }

        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["name"] = name,
            ["__RequestVerificationToken"] = form.Token,
        });
        return await app.GetTestClient().SendAsync(request, Token);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? user, string path = Page)
    {
        using var request = Request(method, user, path);
        return await running.App.GetTestClient().SendAsync(request, Token);
    }

    private static HttpRequestMessage Request(HttpMethod method, string? user, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (user is not null)
        {
            request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        }

        return request;
    }

    private async Task<bool> ExistsAsync(string name)
    {
        await using var db = running.Database.NewContext();
        return await db.Departments.AnyAsync(d => d.Name == name, Token);
    }

    private static async Task<(int Status, string Body)> HealthAsync(WebApplication app, string path, string? address)
    {
        var context = await app.GetTestServer().SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Path = path;
            c.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
        }, Token);
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync(Token));
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    private sealed record Form(string Cookie, string Token);
}
