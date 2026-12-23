using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Security;

public static class AppClaims
{
    /// <summary>
    /// Own claim type on purpose. The standard role check of a Windows principal also matches the names of Windows
    /// groups, so any group called "Manager" would grant the role.
    /// </summary>
    public const string Role = "toolsinventory/role";

    /// <summary>Present when the roles could not be read and the person has none among the known ones.</summary>
    public const string RolesUnknown = "toolsinventory/roles-unknown";
}

/// <summary>Replaces the incoming principal with a minimal one: SID, name and application roles.</summary>
public sealed class RoleClaimsTransformation(IInstallationMonitor monitor) : IClaimsTransformation
{
    private const string IdentityType = "ToolsInventory";

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Identity is not { IsAuthenticated: true } identity || identity.AuthenticationType == IdentityType)
        {
            return principal;
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, identity.Name ?? "") };
        if (principal.FindFirst(ClaimTypes.PrimarySid) is { } sid)
        {
            claims.Add(new Claim(ClaimTypes.PrimarySid, sid.Value));
        }

        var groups = principal.FindAll(ClaimTypes.GroupSid).Select(claim => claim.Value);
        var status = await monitor.GetAsync(CancellationToken.None);
        var roles = status.Roles.RolesFor(groups);
        claims.AddRange(roles.Select(role => new Claim(AppClaims.Role, role.ToString())));
        if (roles.Count == 0 && !status.DatabaseAvailable)
        {
            claims.Add(new Claim(AppClaims.RolesUnknown, ""));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, IdentityType));
    }
}
