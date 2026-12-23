using System.Security.Claims;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Security;

/// <summary>The caller of the current request, from the claims issued by <see cref="RoleClaimsTransformation"/>.</summary>
public sealed class HttpCaller(IHttpContextAccessor accessor) : ICaller
{
    private HttpContext Context => accessor.HttpContext ?? throw new InvalidOperationException("There is no current request.");

    public string Sid => Context.User.FindFirstValue(ClaimTypes.PrimarySid) ?? "";

    public string Name => Context.User.Identity?.Name ?? "";

    public IReadOnlySet<AppRole> Roles =>
        Context.User.FindAll(AppClaims.Role).Select(claim => Enum.Parse<AppRole>(claim.Value)).ToHashSet();

    public string RequestId => Context.TraceIdentifier;
}
