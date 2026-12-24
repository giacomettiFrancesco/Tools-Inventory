using Microsoft.EntityFrameworkCore;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// SQL Server Express refuses every write when the data reach a limit: 10 GB, and 50 from the version 2025 on. The other editions
/// have none that matters here.
/// </summary>
/// <param name="UsedMb">Data really present: a file may have been made larger in advance.</param>
/// <param name="LimitMb">Null without a limit.</param>
public sealed record DatabaseSpace(int UsedMb, int? LimitMb)
{
    private const int Express = 4;
    private const int SqlServer2025 = 17;

    /// <summary>From 70% on (brief §8.4).</summary>
    public bool IsRunningOut => UsedMb > LimitMb * 7L / 10;

    /// <summary>Null without a limit.</summary>
    public long? FreeBytes => LimitMb is { } limit ? Math.Max(0, limit - UsedMb) * 1024L * 1024 : null;

    public static int? LimitOf(int edition, int version) => edition != Express ? null : version >= SqlServer2025 ? 51_200 : 10_240;

    public static async Task<DatabaseSpace> ReadAsync(InventoryDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var used = await db.Database.SqlQuery<int>($"SELECT CAST(SUM(CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint)) / 128 AS int) AS Value FROM sys.database_files WHERE type = 0").ToListAsync(cancellationToken);
        var server = await db.Database.SqlQuery<int>($"SELECT CAST(SERVERPROPERTY('EngineEdition') AS int) AS Value UNION ALL SELECT 1000 + CAST(SERVERPROPERTY('ProductMajorVersion') AS int)").ToListAsync(cancellationToken);
        return new DatabaseSpace(used[0], LimitOf(server.Min(), server.Max() - 1000));
    }
}
