using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.DevAuth;

/// <summary>Creates or updates the local development database and registers this machine as its active server.</summary>
public static class DevDatabase
{
    public static readonly Guid InstallationId = new("d0000000-0000-0000-0000-000000000001");
    public const int Epoch = 1;

    public static async Task PrepareAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var db = new InventoryDbContext(InventoryDbContext.OptionsFor(connectionString));
        await SchemaInstaller.ApplyAsync(db, cancellationToken);
        // Like the databases made by Setup: Express would close it at every pause.
        await db.Database.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET AUTO_CLOSE OFF;", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            IF NOT EXISTS (SELECT 1 FROM ops.Installation)
                INSERT INTO ops.Installation (Id, InstallationId, IsTestCopy, ActiveHost, ActivationEpoch, MaintenanceOn)
                VALUES (1, {InstallationId}, 1, {Environment.MachineName}, {Epoch}, 0);
            """,
            cancellationToken);
        foreach (var role in (AppRole[])[AppRole.Reader, AppRole.Operator, AppRole.Manager])
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                IF NOT EXISTS (SELECT 1 FROM app.RoleMapping WHERE Role = {(int)role})
                    INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES ({(int)role}, {SimulatedDirectory.GroupSid(role)}, {SimulatedDirectory.GroupName(role)});
                """,
                cancellationToken);
        }
    }
}
