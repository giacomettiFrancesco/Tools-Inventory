using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Infrastructure.Export;

namespace ToolsInventory.Web.Appearance;

/// <summary>
/// Style sheet, images and fonts. They contain nothing private and error pages need them too, so no role is asked:
/// in production Windows sign-in is required by IIS all the same.
/// </summary>
public static class AppearanceEndpoints
{
    // The address changes with the content (ThemeCss.AddressOf), so the browser never needs to ask again.
    private const string ForEver = "private, max-age=31536000, immutable";

    public static void MapAppearance(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/tema").AllowAnonymous();
        group.MapGet("/{version:int}.css", async (int version, HttpContext context, IAppearanceProvider provider, IAppearanceStore store, CancellationToken token) =>
        {
            var current = await provider.GetAsync(token);
            var snapshot = version == 0 ? AppearanceSnapshot.Original
                : version == current.Version ? current
                : await store.ReadVersionAsync(version, token);
            if (snapshot is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = ForEver;
            return Results.Text(ThemeCss.Build(snapshot.Values), "text/css; charset=utf-8");
        });
        group.MapGet("/immagini/{id:int}", async (int id, HttpContext context, IAppearanceStore store, ICaller caller, CancellationToken token) =>
        {
            var published = await store.IsPublishedImageAsync(id, token);
            var own = !published && Permissions.Allows(caller.Roles, Operation.Administer)
                && (await store.ReadDraftAsync(caller.Sid, token))?.Images.Values.Contains(id) == true;
            var image = published || own ? await store.ReadImageAsync(id, token) : null;
            if (image is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = published ? ForEver : "no-store";
            return Results.Bytes(image.Content, image.Format == LogoFormat.Png ? "image/png" : "image/jpeg");
        });
        group.MapGet("/caratteri/{file}", (string file, HttpContext context) =>
        {
            // Null for any name that is not one of the embedded fonts: nothing is looked up on disk.
            var font = EmbeddedFonts.Open(file);
            if (font is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = ForEver;
            return Results.Stream(font, "font/ttf");
        });

        // Only its author sees a draft.
        app.MapGet("/admin/aspetto/bozza.css", async (HttpContext context, ICaller caller, OpenAppearanceEditor editor, CancellationToken token) =>
        {
            caller.Demand(Operation.Administer);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Text(ThemeCss.Build((await editor.ExecuteAsync(token)).Draft.Values), "text/css; charset=utf-8");
        });
    }
}

/// <summary>What the layout needs, read once for each request.</summary>
public sealed class PageAppearance(IAppearanceProvider provider, IThemePreferences preferences, ICaller caller)
{
    private AppearanceSnapshot? _snapshot;

    public async Task<AppearanceSnapshot> GetAsync(CancellationToken cancellationToken) => _snapshot ??= await provider.GetAsync(cancellationToken);

    /// <summary>"light", "dark" or "auto". The choice of the person prevails over the general one (FR-069).</summary>
    public async Task<string> ThemeAsync(CancellationToken cancellationToken)
    {
        var own = caller.Sid.Length == 0 ? null : await preferences.GetAsync(caller.Sid, cancellationToken);
        return (own ?? (await GetAsync(cancellationToken)).Values.DefaultTheme) switch
        {
            ThemeMode.Light => "light",
            ThemeMode.Dark => "dark",
            _ => "auto",
        };
    }

    public async Task<ThemeMode?> OwnThemeAsync(CancellationToken cancellationToken) =>
        caller.Sid.Length == 0 ? null : await preferences.GetAsync(caller.Sid, cancellationToken);
}
