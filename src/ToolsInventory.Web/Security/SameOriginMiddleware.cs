using Microsoft.Net.Http.Headers;

namespace ToolsInventory.Web.Security;

/// <summary>
/// Refuses writes that come from another site (SEC-04). It is a second barrier besides the antiforgery token:
/// Windows sign-in is automatic, so any page the user visits could otherwise send requests on their behalf.
/// Of what only reads, another site may give a link to follow, and nothing else: a page that opens can keep a number for the
/// person (DEC-087) or ask other servers, and must not do it without being seen.
/// </summary>
public sealed class SameOriginMiddleware(RequestDelegate next)
{

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) ? !IsLoadedByAnotherSite(request)
            : HttpMethods.IsOptions(request.Method) || IsSameOrigin(request))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    /// <summary>An image, a frame, a request of a script. A followed link takes the whole window: it navigates, and is a document.</summary>
    private static bool IsLoadedByAnotherSite(HttpRequest request) =>
        request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site"
        && (request.Headers["Sec-Fetch-Mode"] != "navigate" || request.Headers["Sec-Fetch-Dest"] != "document");

    private static bool IsSameOrigin(HttpRequest request)
    {
        // Browsers always send at least one of the two headers with a write; a page cannot forge them.
        // Without both, the caller is not a browser and the antiforgery token decides.
        var site = request.Headers["Sec-Fetch-Site"];
        if (site.Count > 0 && site != "same-origin")
        {
            return false;
        }

        var origin = request.Headers[HeaderNames.Origin];
        return origin.Count == 0
            || string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);
    }
}
