using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

public sealed class SettingsStore(InventoryDbContext db) : ISettingsStore
{
    private static readonly AppRole[] Mapped = [AppRole.Reader, AppRole.Operator];

    public async Task<IReadOnlyList<RoleGroup>> ListRolesAsync(CancellationToken cancellationToken)
    {
        var stored = await db.RoleMappings.ToDictionaryAsync(m => m.Role, cancellationToken);
        // The old role is shown as long as a group has it: whoever is in that group can do what the operators do.
        return [.. Mapped.Concat(stored.Keys.Where(role => role == AppRole.Manager)).Select(role => new RoleGroup(
            role, stored.TryGetValue(role, out var mapping) ? new DirectoryGroup(mapping.GroupSid, mapping.GroupName) : null))];
    }

    public async Task SetRoleAsync(AppRole role, DirectoryGroup? group, CancellationToken cancellationToken)
    {
        var mapping = await db.RoleMappings.AsTracking().SingleOrDefaultAsync(m => m.Role == role, cancellationToken);
        if (group is null)
        {
            if (mapping is not null)
            {
                db.RoleMappings.Remove(mapping);
            }
        }
        else if (mapping is null)
        {
            db.RoleMappings.Add(new RoleMapping { Role = role, GroupSid = group.Sid, GroupName = group.Name });
        }
        else
        {
            (mapping.GroupSid, mapping.GroupName) = (group.Sid, group.Name);
        }
    }

    public async Task SetMaintenanceAsync(bool enabled, string? message, CancellationToken cancellationToken)
    {
        var installation = await db.Installations.AsTracking().SingleAsync(cancellationToken);
        (installation.MaintenanceOn, installation.MaintenanceMessage) = (enabled, message);
        await db.SaveChangesAsync(cancellationToken); // At once: from here on nobody else can write.
    }
}
