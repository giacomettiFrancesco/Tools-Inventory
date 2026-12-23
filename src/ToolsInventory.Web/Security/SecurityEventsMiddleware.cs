using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Security;

/// <summary>
/// Events for the security log. In production this category also goes to the Windows event log, and from there to the
/// SIEM (SEC-10). Never put values typed by users or personal data other than the account name here.
/// </summary>
public static partial class SecurityEvents
{
    public const string Category = "ToolsInventory.Security";
    public const int AccessDenied = 4001;
    public const int SettingChanged = 4002;
    public const int CalibrationVoided = 4003;

    [LoggerMessage(AccessDenied, LogLevel.Warning, "Access denied. User: {User}. Request: {Method} {Path}. Reference: {Reference}.")]
    public static partial void LogAccessDenied(ILogger logger, string user, string method, string path, string reference);

    [LoggerMessage(SettingChanged, LogLevel.Warning, "Setting changed. User: {User}. Setting: {Setting}. Value: {Detail}. Reference: {Reference}.")]
    public static partial void LogSettingChanged(ILogger logger, string user, string setting, string detail, string reference);

    [LoggerMessage(CalibrationVoided, LogLevel.Warning, "Calibration voided. User: {User}. Calibration: {Calibration}. Instrument: {Instrument}. Reference: {Reference}.")]
    public static partial void LogCalibrationVoided(ILogger logger, string user, int calibration, int instrument, string reference);
}

public sealed class SecurityEventLog(ILoggerFactory loggers, ICaller caller) : ISecurityEvents
{
    public void SettingChanged(string setting, string detail) =>
        SecurityEvents.LogSettingChanged(loggers.CreateLogger(SecurityEvents.Category), caller.Name, setting, detail.ReplaceLineEndings(" "), caller.RequestId);

    public void CalibrationVoided(int calibrationId, int instrumentId) =>
        SecurityEvents.LogCalibrationVoided(loggers.CreateLogger(SecurityEvents.Category), caller.Name, calibrationId, instrumentId, caller.RequestId);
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
