using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.DevAuth;

namespace ToolsInventory.Tests.Security;

/// <summary>
/// Issues a valid antiforgery token for any user, also one that cannot open the page with the form. So a refused write
/// is refused because of the permission and not because of the token.
/// </summary>
internal static class Forgery
{
    public static async Task<(string Cookie, string Token)> IssueAsync(IServiceProvider services, string user)
    {
        await using var scope = services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers[SimulatedAuthenticationHandler.HeaderName] = user;
        context.User = (await context.AuthenticateAsync()).Principal!;
        var tokens = scope.ServiceProvider.GetRequiredService<IAntiforgery>().GetTokens(context);
        return ($"ti-antiforgery={tokens.CookieToken}", tokens.RequestToken!);
    }
}
