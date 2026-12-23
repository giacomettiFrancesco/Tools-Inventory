using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using ToolsInventory.DevAuth;
using ToolsInventory.Web;
using Xunit;

namespace ToolsInventory.Tests.Security;

public class AccessTests
{
    [Theory]
    [Trait("Req", "SEC-01")]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("sconosciuto", HttpStatusCode.Unauthorized)]
    [InlineData("disabilitato", HttpStatusCode.Unauthorized)]
    [InlineData("esterno", HttpStatusCode.Forbidden)]
    [InlineData("lettore", HttpStatusCode.OK)]
    [InlineData("operatore", HttpStatusCode.OK)]
    [InlineData("gestore", HttpStatusCode.OK)]
    [InlineData("amministratore", HttpStatusCode.OK)]
    public async Task The_page_opens_only_for_people_with_a_role(string? user, HttpStatusCode expected)
    {
        await using var app = DevHost.Build(["--environment", "Development"], b => b.WebHost.UseTestServer());
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        if (user is not null)
        {
            request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        }

        using var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "SEC-03")]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Simulated_sign_in_does_not_start_outside_development(string environment) =>
        Assert.Throws<InvalidOperationException>(() => DevHost.Build(["--environment", environment]));

    [Theory]
    [Trait("Req", "SEC-03")]
    [InlineData("Production")]
    [InlineData("Development")]
    public void The_real_host_refuses_to_start_if_simulated_sign_in_is_requested(string environment) =>
        Assert.Throws<InvalidOperationException>(() => WebApp.Build(
            ["--environment", environment, $"--{WebApp.AuthenticationModeKey}", DevHost.Mode, "--Roles:Administrator", "S-1-5-32-544"]));

    [Fact]
    [Trait("Req", "SEC-02")]
    public void Without_an_administrators_group_the_application_does_not_start() =>
        Assert.Throws<ArgumentException>(() => WebApp.Build(["--environment", "Production"]));

    [Fact]
    [Trait("Req", "SEC-03")]
    public void Production_assemblies_do_not_know_the_development_host()
    {
        Assembly[] production = [typeof(WebApp).Assembly, Assembly.Load("ToolsInventory.Jobs"), Assembly.Load("ToolsInventory.Infrastructure")];
        Assert.DoesNotContain(production.SelectMany(a => a.GetReferencedAssemblies()), r => r.Name == "ToolsInventory.DevAuth");
    }
}
