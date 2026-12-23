using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Application.Appearance;

public enum ImageSlot
{
    Logo = 1,
    DarkLogo = 2,
    Icon = 3,
}

/// <param name="Id">Identifier, part of the address of the image: a new image has a new address.</param>
/// <param name="Format">PNG or JPEG.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Content">The file as it was uploaded.</param>
public sealed record StoredImage(int Id, LogoFormat Format, int Width, int Height, byte[] Content);

/// <summary>An appearance ready to be used. Version 0 is the original one, which needs no database.</summary>
public sealed record AppearanceSnapshot(int Version, AppearanceValues Values, IReadOnlyDictionary<ImageSlot, int> Images)
{
    public static AppearanceSnapshot Original { get; } = new(0, new AppearanceValues(), new Dictionary<ImageSlot, int>());
}

public sealed record AppearanceVersion(int Version, string AppName, string PublishedBy, DateTime PublishedAt);

public sealed record AppearanceEditor(AppearanceSnapshot Draft, bool HasDraft, IReadOnlyList<AppearanceVersion> Published);

/// <summary>A change to an image: a new one, or its removal when <see cref="Image"/> is null.</summary>
public sealed record ImageChange(ImageSlot Slot, LogoImage? Image);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface IAppearanceStore
{
    Task<AppearanceSnapshot> ReadPublishedAsync(CancellationToken cancellationToken);

    Task<AppearanceSnapshot?> ReadDraftAsync(string authorSid, CancellationToken cancellationToken);

    Task<AppearanceSnapshot?> ReadVersionAsync(int version, CancellationToken cancellationToken);

    Task<IReadOnlyList<AppearanceVersion>> ListPublishedAsync(CancellationToken cancellationToken);

    Task<StoredImage?> ReadImageAsync(int id, CancellationToken cancellationToken);

    Task SaveDraftAsync(string authorSid, AppearanceSnapshot basis, AppearanceValues values, IReadOnlyList<ImageChange> images, CancellationToken cancellationToken);

    Task DeleteDraftAsync(string authorSid, CancellationToken cancellationToken);

    /// <summary>Adds a published version and removes the ones beyond the last ten.</summary>
    Task PublishAsync(AppearanceSnapshot source, string publishedBy, CancellationToken cancellationToken);
}

/// <summary>The appearance in use, kept in memory. Without the database, the last known one or the original.</summary>
public interface IAppearanceProvider
{
    Task<AppearanceSnapshot> GetAsync(CancellationToken cancellationToken);

    void Invalidate();
}

public sealed class OpenAppearanceEditor(ICaller caller, IAppearanceStore store)
{
    public async Task<AppearanceEditor> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var draft = await store.ReadDraftAsync(caller.Sid, cancellationToken);
        return new AppearanceEditor(
            draft ?? await store.ReadPublishedAsync(cancellationToken), draft is not null, await store.ListPublishedAsync(cancellationToken));
    }
}

/// <summary>Thrown with one message for each wrong field.</summary>
public sealed class AppearanceRefusedException(IReadOnlyDictionary<string, string> problems) : Exception("The appearance is not valid.")
{
    public IReadOnlyDictionary<string, string> Problems { get; } = problems;
}

public sealed class SaveAppearanceDraft(ICaller caller, IUnitOfWork unitOfWork, IAppearanceStore store)
{
    private const int IconMinimum = 64;
    private const int IconMaximum = 512;

    /// <param name="values">Texts and choices as typed.</param>
    /// <param name="files">New files by position. An empty array removes the image; a missing position leaves it as it is.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(AppearanceValues values, IReadOnlyDictionary<ImageSlot, byte[]> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(files);
        caller.Demand(Operation.Administer);
        var clean = values.Clean();
        var problems = new Dictionary<string, string>(clean.Problems());
        var images = new List<ImageChange>();
        foreach (var (slot, content) in files)
        {
            if (content.Length == 0)
            {
                images.Add(new ImageChange(slot, null));
                continue;
            }

            var image = LogoImage.TryRead(content);
            if (image is null)
            {
                problems[slot.ToString()] = "Serve un'immagine PNG o JPEG, al massimo 1 MB e 4000 pixel per lato.";
            }
            else if (slot == ImageSlot.Icon && (image.Format != LogoFormat.Png || image.Width != image.Height || image.Width is < IconMinimum or > IconMaximum))
            {
                problems[slot.ToString()] = $"L'icona dev'essere un PNG quadrato da {IconMinimum} a {IconMaximum} pixel.";
            }
            else
            {
                images.Add(new ImageChange(slot, image));
            }
        }

        if (problems.Count > 0)
        {
            throw new AppearanceRefusedException(problems);
        }

        await unitOfWork.RunAsync(
            Operation.Administer,
            async token =>
            {
                var basis = await store.ReadDraftAsync(caller.Sid, token) ?? await store.ReadPublishedAsync(token);
                await store.SaveDraftAsync(caller.Sid, basis, clean, images, token);
            },
            cancellationToken);
    }
}

public sealed class PublishAppearance(
    ICaller caller, IUnitOfWork unitOfWork, IAppearanceStore store, IAppearanceProvider provider, ISecurityEvents events)
{
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var draft = await store.ReadDraftAsync(caller.Sid, cancellationToken)
            ?? throw new BusinessRuleException("Non c'è nessuna bozza da pubblicare.");
        events.SettingChanged("Appearance", "published");
        await unitOfWork.RunAsync(
            Operation.Administer,
            async token =>
            {
                await store.PublishAsync(draft, caller.Name, token);
                await store.DeleteDraftAsync(caller.Sid, token);
            },
            cancellationToken);
        provider.Invalidate();
    }
}

/// <summary>A restore publishes again an old version: the history stays a straight line (PROGETTAZIONE.md §10).</summary>
public sealed class RestoreAppearance(
    ICaller caller, IUnitOfWork unitOfWork, IAppearanceStore store, IAppearanceProvider provider, ISecurityEvents events)
{
    /// <param name="version">One of the published versions, or 0 for the original appearance.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(int version, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var source = version == 0
            ? AppearanceSnapshot.Original
            : await store.ReadVersionAsync(version, cancellationToken) ?? throw new BusinessRuleException("Questa versione non è più conservata.");
        events.SettingChanged("Appearance", $"restored from {version}");
        await unitOfWork.RunAsync(Operation.Administer, token => store.PublishAsync(source, caller.Name, token), cancellationToken);
        provider.Invalidate();
    }
}

public interface IThemePreferences
{
    /// <summary>Null when the person has never chosen, or the choice cannot be read now.</summary>
    Task<ThemeMode?> GetAsync(string sid, CancellationToken cancellationToken);

    /// <summary>To be called inside a unit of work.</summary>
    Task SetAsync(string sid, ThemeMode theme, CancellationToken cancellationToken);

    void Forget(string sid);
}

public sealed class ChooseTheme(ICaller caller, IUnitOfWork unitOfWork, IThemePreferences preferences)
{
    public async Task ExecuteAsync(ThemeMode theme, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ChooseTheme);
        if (!Enum.IsDefined(theme))
        {
            throw new BusinessRuleException("Tema non valido.");
        }

        await unitOfWork.RunAsync(Operation.ChooseTheme, token => preferences.SetAsync(caller.Sid, theme, token), cancellationToken);
        preferences.Forget(caller.Sid);
    }
}
