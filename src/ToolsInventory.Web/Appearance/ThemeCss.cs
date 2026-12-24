using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Web.Appearance;

/// <summary>
/// The variables of the published appearance, as a style sheet. It is written only from validated values: a colour is
/// three numbers and a font is an item of a list, so there is nothing to escape (SEC-19).
/// </summary>
public static class ThemeCss
{
    private static readonly ConcurrentDictionary<AppearanceValues, string> Hashes = new();

    /// <summary>
    /// The browser keeps the style sheet for ever, and its content depends on the program too: with the version of the
    /// appearance alone, a corrected shade would not arrive before a year.
    /// </summary>
    public static string AddressOf(AppearanceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var hash = Hashes.GetOrAdd(snapshot.Values, values => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Build(values))))[..12]);
        return string.Create(CultureInfo.InvariantCulture, $"/tema/{snapshot.Version}.css?v={hash}");
    }

    public static string Build(AppearanceValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var css = new StringBuilder();
        AppendFonts(css, values.Font);
        css.Append(":root,[data-bs-theme=light]{color-scheme:light;");
        Append(css, values.LightPalette());
        // Only on the screen: paper is white, whatever the theme of who prints.
        css.Append("}\n@media screen{[data-bs-theme=dark]{color-scheme:dark;");
        Append(css, values.DarkPalette());
        css.Append("}}\n");
        return css.ToString();
    }

    private static void Append(StringBuilder css, ThemePalette palette)
    {
        foreach (var (name, color) in ((string, RgbColor)[])
        [
            ("background", palette.Background), ("text", palette.Text), ("text-secondary", palette.SecondaryText),
            ("surface", palette.Surface), ("border", palette.Border), ("field-border", palette.FieldBorder),
            ("primary", palette.Primary), ("primary-hover", palette.PrimaryHover), ("on-primary", palette.OnPrimary),
            ("link", palette.Link), ("link-hover", palette.LinkHover),
            ("primary-subtle", palette.PrimarySubtle), ("on-primary-subtle", palette.OnPrimarySubtle),
            ("accent", palette.Accent), ("accent-subtle", palette.AccentSubtle), ("on-accent-subtle", palette.OnAccentSubtle),
            ("header", palette.Header), ("on-header", palette.OnHeader),
            ("good", palette.Good), ("warning", palette.Warning), ("danger", palette.Danger), ("neutral", palette.Neutral),
        ])
        {
            css.Append(CultureInfo.InvariantCulture, $"--ti-{name}:{color};--ti-{name}-rgb:{color.R},{color.G},{color.B};");
        }

        foreach (var (name, color) in ((string, RgbColor)[])
        [
            ("canvas", palette.Canvas), ("quiet", palette.Quiet), ("hover", palette.Hover), ("line", palette.Line),
            ("good-shape", palette.GoodShape), ("warning-shape", palette.WarningShape), ("danger-shape", palette.DangerShape),
            ("header-mark", palette.HeaderMark), ("on-header-secondary", palette.OnHeaderSecondary),
            ("header-line", palette.HeaderLine), ("header-edge", palette.HeaderEdge),
        ])
        {
            css.Append(CultureInfo.InvariantCulture, $"--ti-{name}:{color};");
        }

        foreach (var (name, subtle) in ((string, SubtleColor)[])
        [
            ("good", palette.GoodSubtle), ("warning", palette.WarningSubtle), ("danger", palette.DangerSubtle), ("neutral", palette.NeutralSubtle),
        ])
        {
            css.Append(CultureInfo.InvariantCulture, $"--ti-{name}-fill:{subtle.Fill};--ti-{name}-line:{subtle.Line};--ti-on-{name}-fill:{subtle.On};--ti-link-on-{name}-fill:{subtle.Link};");
        }
    }

    private static void AppendFonts(StringBuilder css, FontChoice font)
    {
        const string system = "system-ui,-apple-system,\"Segoe UI\",Roboto,\"Helvetica Neue\",Arial,sans-serif";
        if (EmbeddedFont(font) is not { } name)
        {
            css.Append(CultureInfo.InvariantCulture, $":root{{--ti-font:{system}}}\n");
            return;
        }

        foreach (var (weight, file) in ((int, string)[])[(400, "Regular"), (700, "Bold")])
        {
            css.Append(CultureInfo.InvariantCulture,
                $"@font-face{{font-family:\"TI {name}\";font-weight:{weight};font-display:swap;src:url(\"/tema/caratteri/{name}-{file}.ttf\") format(\"truetype\")}}\n");
        }

        css.Append(CultureInfo.InvariantCulture, $":root{{--ti-font:\"TI {name}\",{system}}}\n");
    }

    private static string? EmbeddedFont(FontChoice font) => font switch
    {
        FontChoice.SourceSans => "SourceSans3",
        FontChoice.PlexSans => "IBMPlexSans",
        _ => null,
    };
}
