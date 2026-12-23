using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Security;

/// <summary>
/// During maintenance only the administration panel opens (FR-067). On a server that is not the active one,
/// administrators may look but nobody else gets in (FR-074). The guard on every write does not depend on this.
/// </summary>
public sealed class AvailabilityMiddleware(RequestDelegate next, IInstallationMonitor monitor)
{
    private static readonly PathString[] AlwaysOpen = ["/admin", "/errore", "/health", "/tema"];

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!AlwaysOpen.Any(path => context.Request.Path.StartsWithSegments(path)))
        {
            var status = await monitor.GetAsync(context.RequestAborted);
            var administrator = context.User.HasClaim(AppClaims.Role, nameof(AppRole.Administrator));
            if (!status.DatabaseAvailable && !administrator)
            {
                // Without asking the database again: everybody would wait for its time-out, one after the other.
                throw new DatabaseUnavailableException("The last reading of the installation status has failed.");
            }

            // First the maintenance: during a move the database is also closed, and "server not active" would mislead.
            if (status.MaintenanceOn)
            {
                throw new WriteRefusedException(WriteRefusal.Maintenance, status.MaintenanceMessage);
            }

            if (!status.IsActiveServer && !administrator)
            {
                throw new WriteRefusedException(WriteRefusal.ServerNotActive);
            }
        }

        await next(context);
    }
}
