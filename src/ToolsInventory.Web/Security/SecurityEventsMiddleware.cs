namespace ToolsInventory.Web.Security;

/// <summary>
/// Events for the security log. In production this category also goes to the Windows event log, and from there to the
/// SIEM (SEC-10). Never put values typed by users or personal data other than the account name here.
/// </summary>
public static partial class SecurityEvents
{
    public const string Category = "ToolsInventory.Security";
    public const int AccessDenied = 4001;

    [LoggerMessage(AccessDenied, LogLevel.Warning, "Access denied. User: {User}. Request: {Method} {Path}. Reference: {Reference}.")]
    public static partial void LogAccessDenied(ILogger logger, string user, string method, string path, string reference);
}

/// <summary>Records every refused request, wherever the refusal comes from.</summary>
public sealed class SecurityEventsMiddleware(RequestDelegate next, ILoggerFactory loggers)
{
    private const int MaximumPathLength = 200;
    private readonly ILogger _logger = loggers.CreateLogger(SecurityEvents.Category);

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Read now: showing the error page changes both.
        var (method, path) = (context.Request.Method, context.Request.Path.ToUriComponent());
        await next(context);
        if (context.Response.StatusCode == StatusCodes.Status403Forbidden)
        {
            // Encoded and shortened: a line break in the address must not look like another event.
            SecurityEvents.LogAccessDenied(
                _logger, context.User.Identity?.Name ?? "-", method, path[..Math.Min(path.Length, MaximumPathLength)], context.TraceIdentifier);
        }
    }
}
