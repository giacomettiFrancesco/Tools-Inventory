using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>Decides whether this server may write now (PROGETTAZIONE.md §4). Used by the site and by the jobs.</summary>
public static class WriteGuard
{
    /// <summary>
    /// Reads the installation row and keeps a shared lock on it until the end of the transaction. Whoever activates
    /// another server or turns maintenance on waits for the writes in progress; later writes see the new value. For the panel the
    /// lock is an update one: ordinary writes go on beside it, and a second administrator waits.
    /// </summary>
    /// <exception cref="WriteRefusedException">Maintenance, or this server is not the active one.</exception>
    public static async Task EnterAsync(
        InventoryDbContext db, ServerIdentity server, bool allowedDuringMaintenance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(server);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The guard needs an open transaction: its lock would be released at once.");
        }

        // Who administers may change this very row. With a shared lock two of them would wait for each other for ever.
        var installation = (await (allowedDuringMaintenance
                ? db.Installations.FromSql($"SELECT * FROM ops.Installation WITH (UPDLOCK, HOLDLOCK)")
                : db.Installations.FromSql($"SELECT * FROM ops.Installation WITH (HOLDLOCK)"))
            .ToListAsync(cancellationToken)).SingleOrDefault();

        if (installation is null || installation.RetiredAt is not null || installation.InstallationId != server.InstallationId)
        {
            throw new WriteRefusedException(WriteRefusal.WrongDatabase);
        }

        if (!string.Equals(installation.ActiveHost, server.HostName, StringComparison.OrdinalIgnoreCase)
            || installation.ActivationEpoch != server.ActivationEpoch)
        {
            throw new WriteRefusedException(WriteRefusal.ServerNotActive);
        }

        if (installation.MaintenanceOn && !allowedDuringMaintenance)
        {
            throw new WriteRefusedException(WriteRefusal.Maintenance, installation.MaintenanceMessage);
        }
    }
}
