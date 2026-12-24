using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.DevAuth;
using ToolsInventory.TestData;
using ToolsInventory.Web;

namespace ToolsInventory.Soak;

/// <summary>
/// The real site in a process of its own, that can be killed. It reads the same files as in production (settings, connection,
/// keys, logs); only the sign-in is simulated, with as many people as needed.
/// </summary>
internal static class SiteHost
{
    public const string Mode = "Soak";
    public const string UserHeader = "X-Soak-User";

    public static async Task<int> RunAsync(string folder, int port)
    {
        using var certificate = FakeRelay.NewCertificate("localhost");
        await using var app = WebApp.Build(
            ["--environment", "Production", "--DataDirectory", folder, $"--{WebApp.AuthenticationModeKey}", Mode],
            builder =>
            {
                builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, port, o => o.UseHttps(certificate)));
                builder.Services.AddSingleton<SimulatedDirectory>();
                builder.Services.AddSingleton<IPeopleDirectory>(s => s.GetRequiredService<SimulatedDirectory>());
                builder.Services.AddSingleton<IGroupDirectory>(s => s.GetRequiredService<SimulatedDirectory>());
                builder.Services.AddAuthentication(Mode).AddScheme<AuthenticationSchemeOptions, SignIn>(Mode, null);
            },
            Mode);
        await app.RunAsync();
        return 0;
    }

    /// <summary>A person is a role and a number: "operator-7".</summary>
    private sealed class SignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[UserHeader].FirstOrDefault()?.Split('-') is not [var role, var number])
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new(ClaimTypes.Name, $@"SOAK\{role}-{number}"), new(ClaimTypes.PrimarySid, SidOf($"{role}-{number}")),
                    new(ClaimTypes.GroupSid, SimulatedDirectory.GroupSid(Enum.Parse<AppRole>(role, ignoreCase: true))),
                ],
                Mode));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Mode)));
        }
    }

    public static string SidOf(string user) =>
        $"S-1-5-21-9-9-9-{((int)Enum.Parse<AppRole>(user.Split('-')[0], ignoreCase: true) * 10_000) + int.Parse(user.Split('-')[1], System.Globalization.CultureInfo.InvariantCulture)}";
}
