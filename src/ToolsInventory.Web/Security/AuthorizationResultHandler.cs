using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using ToolsInventory.Application;

namespace ToolsInventory.Web.Security;

/// <summary>
/// Without the database the roles of a person may be unknown. Access is refused all the same, but the page says that
/// the service is not available instead of accusing the person of having no permission.
/// </summary>
public sealed class AuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        return authorizeResult.Forbidden && context.User.HasClaim(c => c.Type == AppClaims.RolesUnknown)
            ? throw new DatabaseUnavailableException("The roles of the user cannot be read now.")
            : _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
