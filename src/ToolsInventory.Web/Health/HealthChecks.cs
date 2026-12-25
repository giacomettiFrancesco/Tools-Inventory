using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Web.Health;

/// <summary>Health checks are anonymous, so they answer only to this machine (SEC-13).</summary>
public sealed class LocalHealthOnlyMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var address = context.Connection.RemoteIpAddress;
        // A site bound to one address is reached through it also from here: then both ends are the same address.
        var isLocal = address is not null && (IPAddress.IsLoopback(address) || address.Equals(context.Connection.LocalIpAddress));
        if (context.Request.Path.StartsWithSegments("/health") && !isLocal)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return next(context);
    }
}

/// <summary>host.json as it was when the site started. Null in development.</summary>
public sealed record LoadedSettings(string? File, string? Hash)
{
    public static string HashOf(string file) => Convert.ToHexStringLower(SHA256.HashData(System.IO.File.ReadAllBytes(file)));
}

/// <summary>Healthy when the site works with the host.json that is on disk now, and not with an older one.</summary>
public sealed class SettingsHealthCheck(LoadedSettings loaded) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(loaded.File is null || LoadedSettings.HashOf(loaded.File) == loaded.Hash
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("host.json has changed since the site started."));
}

/// <summary>Healthy with the way of signing in to SQL Server chosen with Setup, Kerberos or a password, degraded with any other (SEC-12).</summary>
public sealed class SqlSignInHealthCheck(IServiceScopeFactory scopes, OverviewOptions options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var scheme = await db.Database.SqlQuery<string>($"SELECT CAST(CONNECTIONPROPERTY('auth_scheme') AS nvarchar(40)) AS Value").ToListAsync(cancellationToken);
        return scheme is [var used] && used == SqlSignIn.Expected(options.Host) ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded();
    }
}

/// <summary>Healthy when the mail is not configured yet, or the server accepts a connection and no message is stuck.</summary>
public sealed class MailHealthCheck(IServiceScopeFactory scopes, TimeProvider time) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (!(await services.GetRequiredService<IPanelSettings>().ReadMailServerAsync(cancellationToken)).Value.IsConfigured())
        {
            return HealthCheckResult.Healthy();
        }

        await using var session = await services.GetRequiredService<IMailTransport>().OpenAsync(cancellationToken);
        var oldest = (await services.GetRequiredService<IOutbox>().SummariseAsync(cancellationToken)).OldestPending;
        return oldest < time.GetUtcNow().UtcDateTime - Overview.MailError ? HealthCheckResult.Unhealthy("Some messages are stuck.") : HealthCheckResult.Healthy();
    }
}

/// <summary>Healthy when the scheduled jobs have ended a run in the last two hours (brief §8.4). For the monitoring.</summary>
public sealed class JobsHealthCheck(IServiceScopeFactory scopes, TimeProvider time) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = time.GetUtcNow().UtcDateTime;
        var (limit, future) = (now - Overview.JobsError, now + Overview.ClockTolerance);
        return await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().JobRuns
            .AnyAsync(r => r.Command == "run" && r.Succeeded == true && r.EndedAt >= limit && r.EndedAt < future, cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The scheduled jobs have not completed a run for two hours.");
    }
}

/// <summary>Healthy until the database comes near the limit of its edition: beyond it nobody could save anything. For the monitoring.</summary>
public sealed class SpaceHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return (await DatabaseSpace.ReadAsync(scope.ServiceProvider.GetRequiredService<InventoryDbContext>(), cancellationToken)).IsRunningOut
            ? HealthCheckResult.Unhealthy("The database is near the limit of SQL Server Express.")
            : HealthCheckResult.Healthy();
    }
}

/// <summary>Healthy when the database answers, belongs to this installation and has a schema that this version can use.</summary>
public sealed class DatabaseHealthCheck(IServiceScopeFactory scopes, ServerIdentity server) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // An exception becomes "Unhealthy" in the response and a complete entry in the log.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var known = await db.Installations.AnyAsync(
            i => i.InstallationId == server.InstallationId && i.RetiredAt == null, cancellationToken);
        if (!known)
        {
            return HealthCheckResult.Unhealthy("The database belongs to another installation.");
        }

        return InstallationScript.Fit([.. await db.Database.GetAppliedMigrationsAsync(cancellationToken)]) switch
        {
            SchemaFit.Older => HealthCheckResult.Unhealthy("The schema of the database is older than the program: some pages cannot work."),
            // Setup never leaves things like this: only a copy put back by hand can. What still works depends on the change.
            SchemaFit.Newer => HealthCheckResult.Degraded("A later version of the program has changed the schema of the database."),
            _ => HealthCheckResult.Healthy(),
        };
    }
}
