using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Appearance;

/// <summary>A published version, or the draft of one administrator while <see cref="PublishedAt"/> is null.</summary>
public sealed class AppearanceRow
{
    public int Id { get; init; }
    public required string AuthorSid { get; init; }
    public string? PublishedBy { get; init; }
    public DateTime? PublishedAt { get; init; }
    public required string AppName { get; set; }
    public string? CompanyName { get; set; }
    public required string PrimaryColor { get; set; }
    public required string AccentColor { get; set; }
    public required string HeaderColor { get; set; }
    public FontChoice Font { get; set; }
    public ThemeMode DefaultTheme { get; set; }
    public string? FooterText { get; set; }
    public int? LogoId { get; set; }
    public int? DarkLogoId { get; set; }
    public int? IconId { get; set; }
}

/// <summary>An uploaded image. Never modified, so its address can be cached for ever.</summary>
public sealed class AppearanceImage
{
    public int Id { get; init; }
    public LogoFormat Format { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public required byte[] Content { get; init; }
}

public sealed class UserPreference
{
    public required string Sid { get; init; }
    public ThemeMode Theme { get; set; }
}

public sealed class AppearanceStore(InventoryDbContext db, TimeProvider time) : IAppearanceStore
{
    public const int VersionsKept = 10;

    public async Task<AppearanceSnapshot> ReadPublishedAsync(CancellationToken cancellationToken) =>
        Snapshot(await db.Appearances.Where(a => a.PublishedAt != null).OrderByDescending(a => a.Id).FirstOrDefaultAsync(cancellationToken))
        ?? AppearanceSnapshot.Original;

    public async Task<AppearanceSnapshot?> ReadDraftAsync(string authorSid, CancellationToken cancellationToken) =>
        Snapshot(await db.Appearances.SingleOrDefaultAsync(a => a.PublishedAt == null && a.AuthorSid == authorSid, cancellationToken));

    public async Task<AppearanceSnapshot?> ReadVersionAsync(int version, CancellationToken cancellationToken) =>
        Snapshot(await db.Appearances.SingleOrDefaultAsync(a => a.PublishedAt != null && a.Id == version, cancellationToken));

    public async Task<IReadOnlyList<AppearanceVersion>> ListPublishedAsync(CancellationToken cancellationToken) =>
        await db.Appearances.Where(a => a.PublishedAt != null).OrderByDescending(a => a.Id).Take(VersionsKept)
            .Select(a => new AppearanceVersion(a.Id, a.AppName, a.PublishedBy!, a.PublishedAt!.Value)).ToListAsync(cancellationToken);

    public async Task<StoredImage?> ReadImageAsync(int id, CancellationToken cancellationToken) =>
        await db.AppearanceImages.Where(i => i.Id == id)
            .Select(i => new StoredImage(i.Id, i.Format, i.Width, i.Height, i.Content)).SingleOrDefaultAsync(cancellationToken);

    public Task<bool> IsPublishedImageAsync(int id, CancellationToken cancellationToken) =>
        db.Appearances.AnyAsync(a => a.PublishedAt != null && (a.LogoId == id || a.DarkLogoId == id || a.IconId == id), cancellationToken);

    public async Task SaveDraftAsync(
        string authorSid, AppearanceSnapshot basis, AppearanceValues values, IReadOnlyList<ImageChange> images, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(images);
        var ids = new Dictionary<ImageSlot, int?>();
        foreach (var slot in Enum.GetValues<ImageSlot>())
        {
            ids[slot] = basis.Images.TryGetValue(slot, out var id) ? id : null;
        }

        foreach (var (slot, image) in images)
        {
            if (image is null)
            {
                ids[slot] = null;
                continue;
            }

            var row = new AppearanceImage { Format = image.Format, Width = image.Width, Height = image.Height, Content = image.Content.ToArray() };
            db.AppearanceImages.Add(row);
            ids[slot] = row.Id; // Known already: identifiers are assigned before saving.
        }

        var draft = await db.Appearances.AsTracking().SingleOrDefaultAsync(a => a.PublishedAt == null && a.AuthorSid == authorSid, cancellationToken);
        if (draft is null)
        {
            db.Appearances.Add(Row(values, ids, authorSid, null, null));
        }
        else
        {
            (draft.AppName, draft.CompanyName, draft.FooterText) = (values.AppName, values.CompanyName, values.FooterText);
            (draft.PrimaryColor, draft.AccentColor, draft.HeaderColor) = (values.PrimaryColor, values.AccentColor, values.HeaderColor);
            (draft.Font, draft.DefaultTheme) = (values.Font, values.DefaultTheme);
            (draft.LogoId, draft.DarkLogoId, draft.IconId) = (ids[ImageSlot.Logo], ids[ImageSlot.DarkLogo], ids[ImageSlot.Icon]);
        }

        await db.SaveChangesAsync(cancellationToken);
        await RemoveUnusedImagesAsync(cancellationToken);
    }

    public async Task DeleteDraftAsync(string authorSid, CancellationToken cancellationToken)
    {
        var draft = await db.Appearances.AsTracking().SingleOrDefaultAsync(a => a.PublishedAt == null && a.AuthorSid == authorSid, cancellationToken);
        if (draft is not null)
        {
            db.Appearances.Remove(draft);
            await db.SaveChangesAsync(cancellationToken);
            await RemoveUnusedImagesAsync(cancellationToken);
        }
    }

    public async Task PublishAsync(AppearanceSnapshot source, string publishedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var ids = Enum.GetValues<ImageSlot>().ToDictionary(slot => slot, slot => source.Images.TryGetValue(slot, out var id) ? id : (int?)null);
        db.Appearances.Add(Row(source.Values, ids, "", publishedBy, time.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(cancellationToken);
        var old = await db.Appearances.AsTracking().Where(a => a.PublishedAt != null)
            .OrderByDescending(a => a.Id).Skip(VersionsKept).ToListAsync(cancellationToken);
        db.Appearances.RemoveRange(old);
        await db.SaveChangesAsync(cancellationToken);
        await RemoveUnusedImagesAsync(cancellationToken);
    }

    private async Task RemoveUnusedImagesAsync(CancellationToken cancellationToken)
    {
        // Without the content: it can be a megabyte each.
        var unused = await db.AppearanceImages
            .Where(i => !db.Appearances.Any(a => a.LogoId == i.Id || a.DarkLogoId == i.Id || a.IconId == i.Id))
            .Select(i => new { i.Id, i.Format, i.Width, i.Height }).ToListAsync(cancellationToken);
        foreach (var image in unused)
        {
            if (db.AppearanceImages.Local.FirstOrDefault(i => i.Id == image.Id) is { } tracked)
            {
                db.Entry(tracked).State = EntityState.Detached;
            }

            db.AppearanceImages.Remove(new AppearanceImage { Id = image.Id, Format = image.Format, Width = image.Width, Height = image.Height, Content = [] });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static AppearanceRow Row(AppearanceValues values, Dictionary<ImageSlot, int?> images, string authorSid, string? publishedBy, DateTime? publishedAt) => new()
    {
        AuthorSid = authorSid,
        PublishedBy = publishedBy,
        PublishedAt = publishedAt,
        AppName = values.AppName,
        CompanyName = values.CompanyName,
        PrimaryColor = values.PrimaryColor,
        AccentColor = values.AccentColor,
        HeaderColor = values.HeaderColor,
        Font = values.Font,
        DefaultTheme = values.DefaultTheme,
        FooterText = values.FooterText,
        LogoId = images[ImageSlot.Logo],
        DarkLogoId = images[ImageSlot.DarkLogo],
        IconId = images[ImageSlot.Icon],
    };

    private static AppearanceSnapshot? Snapshot(AppearanceRow? row)
    {
        if (row is null)
        {
            return null;
        }

        var images = new Dictionary<ImageSlot, int>();
        foreach (var (slot, id) in ((ImageSlot, int?)[])[(ImageSlot.Logo, row.LogoId), (ImageSlot.DarkLogo, row.DarkLogoId), (ImageSlot.Icon, row.IconId)])
        {
            if (id is { } value)
            {
                images[slot] = value;
            }
        }

        return new AppearanceSnapshot(row.Id, new AppearanceValues
        {
            AppName = row.AppName,
            CompanyName = row.CompanyName,
            PrimaryColor = row.PrimaryColor,
            AccentColor = row.AccentColor,
            HeaderColor = row.HeaderColor,
            Font = row.Font,
            DefaultTheme = row.DefaultTheme,
            FooterText = row.FooterText,
        }, images);
    }
}

/// <summary>Keeps the published appearance for a few seconds. A page must never fail because of its colours.</summary>
public sealed class AppearanceProvider(IServiceScopeFactory scopes, IInstallationMonitor monitor, TimeProvider time) : IAppearanceProvider
{
    private static readonly TimeSpan Validity = TimeSpan.FromSeconds(30);
    private AppearanceSnapshot _current = AppearanceSnapshot.Original;
    private long _readAt;
    private int _generation;
    private int _readGeneration = -1;

    public async Task<AppearanceSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        // A reading that started before a publication does not count as made after it.
        var generation = Volatile.Read(ref _generation);
        if (_readGeneration == generation && time.GetElapsedTime(_readAt) < Validity)
        {
            return _current;
        }

        if (!(await monitor.GetAsync(cancellationToken)).DatabaseAvailable)
        {
            return _current;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            // For everybody, and for a while: whoever closes the browser must not leave the others with the initial colours.
            _current = await scope.ServiceProvider.GetRequiredService<IAppearanceStore>().ReadPublishedAsync(CancellationToken.None);
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException or DatabaseUnavailableException)
        {
            // Already reported by the monitor of the installation: the last known appearance stays in use.
        }

        (_readAt, _readGeneration) = (time.GetTimestamp(), generation);
        return _current;
    }

    public void Invalidate() => Interlocked.Increment(ref _generation);
}
