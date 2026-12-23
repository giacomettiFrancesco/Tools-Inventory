using Microsoft.EntityFrameworkCore;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>SQL Server Express refuses every write when the data files reach 10 GB. The other editions have no limit that matters here.</summary>
/// <param name="SizeMb">Size of the data files.</param>
/// <param name="IsLimited">The edition is Express.</param>
public sealed record DatabaseSpace(int SizeMb, bool IsLimited)
{
    private const int MaximumMb = 10_240;
    private const int WarningMb = 7_168; // 70% (brief §8.4)
    private const int Express = 4;

    public bool IsRunningOut => IsLimited && SizeMb > WarningMb;

    /// <summary>Null without a limit.</summary>
    public long? FreeBytes => IsLimited ? Math.Max(0, MaximumMb - SizeMb) * 1024L * 1024 : null;

    public static async Task<DatabaseSpace> ReadAsync(InventoryDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var size = await db.Database.SqlQuery<int>($"SELECT CAST(SUM(CAST(size AS bigint)) / 128 AS int) AS Value FROM sys.database_files WHERE type = 0").ToListAsync(cancellationToken);
        var edition = await db.Database.SqlQuery<int>($"SELECT CAST(SERVERPROPERTY('EngineEdition') AS int) AS Value").ToListAsync(cancellationToken);
        return new DatabaseSpace(size[0], edition[0] == Express);
    }
}
