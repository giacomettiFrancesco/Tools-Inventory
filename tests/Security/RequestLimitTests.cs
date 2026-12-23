using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.TestHost;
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
