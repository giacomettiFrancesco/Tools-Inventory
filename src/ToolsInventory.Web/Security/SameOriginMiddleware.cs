using Microsoft.Net.Http.Headers;

namespace ToolsInventory.Web.Security;

/// <summary>
/// Refuses writes that come from another site (SEC-04). It is a second barrier besides the antiforgery token:
/// Windows sign-in is automatic, so any page the user visits could otherwise send requests on their behalf.
/// </summary>
public sealed class SameOriginMiddleware(RequestDelegate next, ILogger<SameOriginMiddleware> logger)
{
    private static readonly Action<ILogger, string, Exception?> LogRefused = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(1001, "CrossSiteWriteRefused"), "Write to {Path} refused: it comes from another site.");

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)
            || IsSameOrigin(request))
        {
            return next(context);
        }

        LogRefused(logger, request.Path, null);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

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
