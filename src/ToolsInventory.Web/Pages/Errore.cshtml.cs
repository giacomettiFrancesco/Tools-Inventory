using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Web.Errors;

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

    public string Text => Description.Text;

    public string Reference => HttpContext.TraceIdentifier;

    private (string Title, string Text) Description => ErrorMapping.Describe(StatusCodeToShow, HttpContext.Features.Get<IExceptionHandlerFeature>()?.Error);

    // Opened directly, the page is not an error of any request.
    private int StatusCodeToShow => Response.StatusCode == StatusCodes.Status200OK ? StatusCodes.Status404NotFound : Response.StatusCode;
}
