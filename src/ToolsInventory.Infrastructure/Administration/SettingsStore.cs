using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

public sealed class SettingsStore(InventoryDbContext db) : ISettingsStore
{
    private static readonly AppRole[] Mapped = [AppRole.Reader, AppRole.Operator, AppRole.Manager];

    public async Task<IReadOnlyList<RoleGroup>> ListRolesAsync(CancellationToken cancellationToken)
    {
        var stored = await db.RoleMappings.ToDictionaryAsync(m => m.Role, cancellationToken);
        return [.. Mapped.Select(role => new RoleGroup(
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

public sealed class AuditReader(InventoryDbContext db) : IAuditReader
{
    public const int PageSize = 50;

    public async Task<LastChange?> LastChangeAsync(string entity, IReadOnlyList<string> entityIds, CancellationToken cancellationToken)
    {
        try
        {
            return await db.AuditEntries.Where(e => e.Entity == entity && entityIds.Contains(e.EntityId))
                .OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Select(e => new LastChange(e.ActorName, e.At)).FirstOrDefaultAsync(cancellationToken);
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
        {
            return null; // It stopped answering a moment ago: the page is still useful without this line.
        }
    }

    public async Task<PageOf<AuditRow>> SearchAsync(AuditFilter filter, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var query = db.AuditEntries.AsQueryable();
        if (filter.From is { } from)
        {
            var start = StartOf(from);
            query = query.Where(e => e.At >= start);
        }

        if (filter.To is { } to)
        {
            var end = StartOf(to.AddDays(1));
            query = query.Where(e => e.At < end);
        }

        if (!string.IsNullOrWhiteSpace(filter.Actor))
        {
            query = query.Where(e => e.ActorName.Contains(filter.Actor.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(filter.Entity))
        {
            query = query.Where(e => e.Entity == filter.Entity.Trim());
        }

        if (!string.IsNullOrWhiteSpace(filter.EntityId))
        {
            // The documents of calibration 12 are 12/1, 12/2...
            var (id, inside) = (filter.EntityId.Trim(), filter.EntityId.Trim() + "/");
            query = query.Where(e => e.EntityId == id || e.EntityId.StartsWith(inside));
        }

        var total = await query.CountAsync(cancellationToken);
        var number = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var items = await query.OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Skip((number - 1) * PageSize).Take(PageSize)
            .Select(e => new AuditRow(e.Id, e.At, e.ActorName, e.Operation, e.Entity, e.EntityId, e.Before, e.After, e.RequestId))
            .ToListAsync(cancellationToken);
        return new PageOf<AuditRow>(items, total, number, PageSize);
    }

    // The user thinks in days of Rome, the log is in UTC.
    private static DateTime StartOf(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(default), RomeTime.Zone);
}
