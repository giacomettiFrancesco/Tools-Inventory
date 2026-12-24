using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ToolsInventory.DevAuth;

/// <summary>
/// Signs in the user named by the X-Dev-User header or, for a browser, by the address (gestore.localhost) or by the DevUser
/// setting. With the address a demonstration shows several roles side by side, in one browser. It issues the same
/// claims a Windows ticket carries (SIDs, not roles), so the role mapping under test is the real one.
/// </summary>
public sealed class SimulatedAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    SimulatedDirectory directory, IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Simulated";
    public const string HeaderName = "X-Dev-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var login = Request.Headers[HeaderName].FirstOrDefault() ?? FromAddress(Request.Host.Host) ?? configuration["DevUser"];
        if (string.IsNullOrEmpty(login))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var user = directory.Users.FirstOrDefault(u => u.Login == login && u.Person.Enabled);
        if (user is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Unknown or disabled simulated user."));
        }

        List<Claim> claims =
        [
            new(ClaimTypes.Name, $"SIM\\{user.Login}"),
            new(ClaimTypes.PrimarySid, user.Person.Sid),
            .. user.Roles.Select(role => new Claim(ClaimTypes.GroupSid, SimulatedDirectory.GroupSid(role))),
        ];
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }

    /// <summary>Browsers take every name under "localhost" to this machine by themselves.</summary>
    private static string? FromAddress(string host) =>
        host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ? host[..^".localhost".Length].ToLowerInvariant() : null;
}
