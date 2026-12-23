using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Security;

public static class AppClaims
{
    /// <summary>
    /// Own claim type on purpose. The standard role check of a Windows principal also matches the names of Windows
    /// groups, so any group called "Manager" would grant the role.
    /// </summary>
    public const string Role = "toolsinventory/role";
}

/// <summary>Replaces the incoming principal with a minimal one: SID, name and application roles.</summary>
public sealed class RoleClaimsTransformation(RoleMap roles) : IClaimsTransformation
{
    private const string IdentityType = "ToolsInventory";

    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Identity is not { IsAuthenticated: true } identity || identity.AuthenticationType == IdentityType)
        {
            return Task.FromResult(principal);
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, identity.Name ?? "") };
        if (principal.FindFirst(ClaimTypes.PrimarySid) is { } sid)
        {
            claims.Add(new Claim(ClaimTypes.PrimarySid, sid.Value));
        }

        var groups = principal.FindAll(ClaimTypes.GroupSid).Select(claim => claim.Value);
        claims.AddRange(roles.RolesFor(groups).Select(role => new Claim(AppClaims.Role, role.ToString())));
        return Task.FromResult(new ClaimsPrincipal(new ClaimsIdentity(claims, IdentityType)));
    }
}
