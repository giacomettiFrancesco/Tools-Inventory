using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// Creates or updates the schema and the permissions of the application accounts. Run by Setup with the identity of
/// whoever starts it, never by the web site or the jobs, which cannot change the schema (SEC-11).
/// </summary>
public static class SchemaInstaller
{
    public static async Task ApplyAsync(InventoryDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Database.MigrateAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(PermissionsScript(), cancellationToken);
    }

    /// <summary>Repeatable: running it again leaves the permissions as they are.</summary>
    public static string PermissionsScript()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("ToolsInventory.Infrastructure.Persistence.permissions.sql")
            ?? throw new InvalidOperationException("The permissions script is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
