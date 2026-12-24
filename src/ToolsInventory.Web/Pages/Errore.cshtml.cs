using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Web.Errors;
using ToolsInventory.Web.Security;

namespace ToolsInventory.Web.Pages;

/// <summary>
/// Shown for every failed request, whatever its method. It never touches the database and has no handler: it changes
/// nothing, so it needs neither sign-in nor antiforgery token.
/// </summary>
[AllowAnonymous]
[IgnoreAntiforgeryToken]
public sealed class ErroreModel : PageModel
{
    public string Heading => Description.Title;

    public string Text => IsOutsider ? "Il tuo utente non è abilitato a entrare. Se devi usare questo applicativo, contatta l'amministratore di sistema." : Description.Text;

    /// <summary>Who Windows says it is, when that is what the refusal depends on: people may have more than one account.</summary>
    public string? Account => StatusCodeToShow == StatusCodes.Status403Forbidden ? User.Identity?.Name : null;

    /// <summary>In none of the groups with a role: also the home page would be refused.</summary>
    public bool IsOutsider => Account is not null && !User.HasClaim(c => c.Type == AppClaims.Role);

    /// <summary>Null when there is nothing to report.</summary>
    public string? Reference => ErrorMapping.NeedsReference(StatusCodeToShow, Error) ? HttpContext.TraceIdentifier : null;

    public bool IsMaintenance => ErrorMapping.IsMaintenance(Error);

    /// <summary>Where to go when the site opens again: the page that was asked for, or the home page after a form, which must not be sent again.</summary>
    public string Address => HttpMethods.IsGet(Request.Method) && HttpContext.Features.Get<IExceptionHandlerPathFeature>()?.Path is { } path
        && UriHelper.BuildRelative(Request.PathBase, path, Request.QueryString) is var address && Url.IsLocalUrl(address) // For a browser two slashes begin the name of a server.
        ? address
        : "/";

    private Exception? Error => HttpContext.Features.Get<IExceptionHandlerFeature>()?.Error;

    private (string Title, string Text) Description => ErrorMapping.Describe(StatusCodeToShow, Error);

    // Opened directly, the page is not an error of any request.
    private int StatusCodeToShow => Response.StatusCode == StatusCodes.Status200OK ? StatusCodes.Status404NotFound : Response.StatusCode;
}
