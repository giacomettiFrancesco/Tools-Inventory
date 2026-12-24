using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using SkiaSharp;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Tests.Integration;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>The pages beside the pictures of how they must look, in the two themes (brief §10).</summary>
public sealed class VisualTests(RunningBrowser running) : IClassFixture<RunningBrowser>, IAsyncLifetime
{
    // Without dates and quantities, that change with the day of the test.
    private static readonly (string Name, string User, string Path)[] Pages =
    [
        ("preview", "amministratore", "/admin/aspetto/anteprima"),
        ("preferences", "lettore", "/preferenze"),
        ("types", "gestore", "/elenchi/tipi"),
        ("new", "gestore", "/strumenti/nuovo"),
        ("nothing", "lettore", "/strumenti?testo=nessuno"),
    ];

    public async ValueTask InitializeAsync()
    {
        // The font that the application carries with it: the same on every system.
        await using var db = running.Database.NewContext();
        await db.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM app.Appearance;
            INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, CompanyName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme)
            VALUES (1, 'S-1-5-18', N'x', SYSUTCDATETIME(), N'Tools Inventory', N'Officine Esempio', '#2F5D8C', '#6B7F93', '#FFFFFF', {(int)FontChoice.SourceSans}, {(int)ThemeMode.System});
            """, TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [Trait("Req", "FR-068")]
    [Trait("Req", "FR-069")]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task The_pages_look_like_their_references(ColorScheme scheme)
    {
        var problems = new List<string?>();
        foreach (var (name, user, path) in Pages)
        {
            using var now = await PictureAsync(user, path, scheme);
            problems.Add(await References.CompareAsync($"{name}-{(scheme == ColorScheme.Dark ? "dark" : "light")}", now, References.AllowedOnPages));
        }

        Assert.Empty(problems.OfType<string>());
    }

    /// <summary>A comparison that tolerates everything would prove nothing.</summary>
    [Theory]
    [Trait("Req", "FR-068")]
    [InlineData(":root { --ti-canvas: #E3E8EE !important; }")] // The background, a little darker.
    [InlineData(".ti-header { padding-bottom: 12px !important; }")] // Everything lower.
    [InlineData(".btn-primary, .ti-panel { visibility: hidden; }")]
    [InlineData("body { font-size: 110% !important; }")]
    public async Task A_change_of_the_look_is_noticed(string change)
    {
        using var before = await PictureAsync("lettore", "/preferenze", ColorScheme.Light);
        using var after = await PictureAsync("lettore", "/preferenze", ColorScheme.Light, change);
        var different = References.Difference(before, after);
        Assert.True(different > References.AllowedOnPages, $"Only {different:P2} is different.");
    }

    private async Task<SKBitmap> PictureAsync(string user, string path, ColorScheme scheme, string? change = null)
    {
        await using var context = await running.SignInAsync(user, scheme);
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        await page.EvaluateAsync("() => document.fonts.ready.then(() => true)");
        if (change is not null)
        {
            // Not as a style in the page, that the content policy refuses.
            await page.EvaluateAsync("css => { const sheet = new CSSStyleSheet(); sheet.replaceSync(css); document.adoptedStyleSheets = [sheet]; }", change);
        }

        using var whole = SKBitmap.Decode(await page.ScreenshotAsync(new() { Animations = ScreenshotAnimations.Disabled }));
        return References.Reduce(whole);
    }
}
