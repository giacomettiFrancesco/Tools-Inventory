using Microsoft.EntityFrameworkCore.Design;
using ToolsInventory.Infrastructure.Persistence;

Console.Error.WriteLine("Use scripts/migration.ps1.");
return 2;

/// <summary>Creating a migration only compares models: the connection is never opened.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args) =>
        new(InventoryDbContext.OptionsFor("Server=unused.invalid;Database=unused"));
}
