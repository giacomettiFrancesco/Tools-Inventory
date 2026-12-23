using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Web.Health;

/// <summary>Health checks are anonymous, so they answer only to this machine (SEC-13).</summary>
public sealed class LocalHealthOnlyMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var address = context.Connection.RemoteIpAddress;
        if (context.Request.Path.StartsWithSegments("/health") && (address is null || !IPAddress.IsLoopback(address)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return next(context);
    }
}

/// <summary>Healthy when the database answers and belongs to this installation.</summary>
public sealed class DatabaseHealthCheck(IServiceScopeFactory scopes, ServerIdentity server) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // An exception becomes "Unhealthy" in the response and a complete entry in the log.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var known = await db.Installations.AnyAsync(
            i => i.InstallationId == server.InstallationId && i.RetiredAt == null, cancellationToken);
        return known ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("The database belongs to another installation.");
    }
}
