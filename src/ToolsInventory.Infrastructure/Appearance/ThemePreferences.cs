using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Appearance;

/// <summary>Themes already read, for every request of every user. A few hundred people: it never needs emptying.</summary>
public sealed class ThemeCache
{
    internal ConcurrentDictionary<string, ThemeMode?> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Grows with every choice: a reading that started before one is not kept.</summary>
    internal int Generation;
}

public sealed class ThemePreferences(IServiceProvider services, IInstallationMonitor monitor, ThemeCache cache) : IThemePreferences
{
    public async Task<ThemeMode?> GetAsync(string sid, CancellationToken cancellationToken)
    {
        if (cache.Values.TryGetValue(sid, out var known))
        {
            return known;
        }

        if (!(await monitor.GetAsync(cancellationToken)).DatabaseAvailable)
        {
            return null;
        }

        var generation = Volatile.Read(ref cache.Generation);
        try
        {
            var theme = await Db.UserPreferences.Where(p => p.Sid == sid).Select(p => (ThemeMode?)p.Theme).SingleOrDefaultAsync(cancellationToken);
            if (generation == Volatile.Read(ref cache.Generation))
            {
                cache.Values[sid] = theme;
            }

            return theme;
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException or DatabaseUnavailableException)
        {
            return null;
        }
    }

    // Asked only when needed: without a configured database even creating it fails.
    private InventoryDbContext Db => services.GetRequiredService<InventoryDbContext>();

    public async Task SetAsync(string sid, ThemeMode theme, CancellationToken cancellationToken)
    {
        var preference = await Db.UserPreferences.AsTracking().SingleOrDefaultAsync(p => p.Sid == sid, cancellationToken);
        if (preference is null)
        {
            Db.UserPreferences.Add(new UserPreference { Sid = sid, Theme = theme });
        }
        else
        {
            preference.Theme = theme;
        }
    }

    public void Forget(string sid)
    {
        Interlocked.Increment(ref cache.Generation);
        cache.Values.TryRemove(sid, out _);
    }
}
