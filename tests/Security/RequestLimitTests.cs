using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolsInventory.DevAuth;
using ToolsInventory.Tests.Integration;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>Size, time and methods, on pages that expect only a few words.</summary>
[Trait("Req", "SEC-14")]
public class RequestLimitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_body_larger_than_the_page_needs_is_refused_with_its_own_message(bool declared)
    {
        await using var site = await Site.StartAsync();
        var form = new MultipartFormDataContent { { new ByteArrayContent(new byte[400_000]), "file", "x.bin" } };
        if (!declared)
        {
            form.Headers.ContentLength = null;
        }

        var reply = await site.SendFormAsync("lettore", "/preferenze", form);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, reply.Status);
        Assert.Contains("File troppo grande", reply.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task Methods_that_no_page_uses_are_refused(string method)
    {
        await using var site = await Site.StartAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), "/preferenze") { Content = new StringContent("x") };
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, "lettore");
        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "SEC-16")]
    [InlineData("/admin/ruoli", "amministratore")]
    [InlineData("/riassegna", "gestore")]
    [InlineData("/preferenze", "lettore")]
    public async Task A_reading_request_with_a_body_is_refused(string path, string user)
    {
        await using var site = await Site.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, path) { Content = new FormUrlEncodedContent([new("text", "TI-"), new("persona", "prova")]) };
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync(user, path)).Status);
    }

    [Theory]
    [Trait("Req", "SEC-13")]
    [InlineData("amministratore", "/admin/manutenzione", "on", "forse")]
    [InlineData("amministratore", "/admin/manutenzione", "", "")]
    [InlineData("amministratore", "/admin/invii", "id", "abc")]
    [InlineData("amministratore", "/admin/ruoli?handler=Set", "role", "Manager")] // Without the group.
    [InlineData("lettore", "/preferenze", "theme", "Viola")]
    [InlineData("lettore", "/preferenze", "", "")]
    [InlineData("gestore", "/strumenti?handler=Nessuno", "x", "1")]
    public async Task What_cannot_be_read_is_refused_and_changes_nothing(string user, string path, string field, string value)
    {
        await using var site = await Site.StartAsync("UPDATE ops.Installation SET MaintenanceOn = 0;");
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(user, path, field.Length == 0 ? [] : [(field, value)])).Status);
        await using var db = site.Database.NewContext();
        Assert.Equal(0, await db.AuditEntries.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "SEC-16")]
    public async Task The_overview_cannot_be_used_to_flood_other_servers()
    {
        await using var site = await Site.StartAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 21; i++)
        {
            statuses.Add((await site.GetAsync("amministratore", "/admin")).Status);
        }

        Assert.Equal(20, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    /// <summary>Opening the form keeps a number (DEC-087): nobody may do it without end.</summary>
    [Fact]
    [Trait("Req", "SEC-04")]
    public async Task The_form_of_a_calibration_cannot_be_opened_without_end()
    {
        await using var site = await Site.StartAsync(data: ToolsInventory.TestData.SyntheticInventory.Create(instruments: 9, calibrations: 0));
        var id = await site.Database.NewContext().Instruments.Where(i => i.Condition != ToolsInventory.Domain.Instruments.InstrumentCondition.Retired).Select(i => i.Id).FirstAsync(Token);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 62; i++)
        {
            // A name of a handler that does not exist opens the form all the same.
            statuses.Add((await site.GetAsync("operatore", $"/strumenti/{id}/taratura{(i % 2 == 0 ? "" : "?handler=altro")}")).Status);
        }

        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        // Asking for the due date changes nothing, and somebody else goes on.
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("operatore", $"/strumenti/{id}/taratura?handler=Scadenza&data=2026-01-10")).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("gestore", $"/strumenti/{id}/taratura")).Status);
    }

    [Fact]
    public async Task Whoever_sends_a_form_a_byte_at_a_time_is_stopped_by_the_time_limit()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var app = DevHost.Build(
            // A real server: the one for tests has no network, and slowness is a matter of network.
            ["--environment", "Development", "--urls", "http://127.0.0.1:0", "--ConnectionStrings:Inventory", database.ConnectionString],
            b =>
            {
                b.Logging.ClearProviders();
                b.Services.PostConfigure<RequestTimeoutOptions>(o => o.DefaultPolicy = new RequestTimeoutPolicy { Timeout = TimeSpan.FromSeconds(2) });
            });
        await app.StartAsync(Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/preferenze") { Content = new DrippingContent() };
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, "lettore");

        var watch = Stopwatch.StartNew();
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };
        try
        {
            using var response = await client.SendAsync(request, Token);
            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        }
        catch (HttpRequestException)
        {
            // While the client is still sending, the server closes the connection instead of answering: it ends all the same.
        }

        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 15); // The form itself would last thirty seconds.
        using var after = new HttpRequestMessage(HttpMethod.Get, "/preferenze");
        after.Headers.Add(SimulatedAuthenticationHandler.HeaderName, "lettore");
        using var page = await client.SendAsync(after, Token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    /// <summary>A form that never ends, one byte every tenth of a second.</summary>
    private sealed class DrippingContent : HttpContent
    {
        public DrippingContent() => Headers.TryAddWithoutValidation("Content-Type", "application/x-www-form-urlencoded");

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            for (var i = 0; i < 300; i++)
            {
                await stream.WriteAsync("a"u8.ToArray(), cancellationToken);
                await stream.FlushAsync(cancellationToken);
                await Task.Delay(100, cancellationToken);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
