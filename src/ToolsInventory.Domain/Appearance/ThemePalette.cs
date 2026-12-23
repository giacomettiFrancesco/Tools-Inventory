namespace ToolsInventory.Domain.Appearance;

/// <summary>Text on background, with the contrast it must reach.</summary>
public sealed record ColorPair(string Name, RgbColor Text, RgbColor Background, double Minimum = ThemePalette.TextContrast);

/// <summary>
/// Every shade of one theme, derived from the three colours chosen by the administrator (brief §9.1). Whatever they
/// are, text stays readable: the shades that would not reach the AA contrast are corrected just enough.
/// </summary>
public sealed record ThemePalette
{
    public const double TextContrast = 4.5;
    public const double ShapeContrast = 3;

    private static readonly RgbColor LightBackground = RgbColor.White;
    private static readonly RgbColor LightText = RgbColor.Parse("#212529");
    private static readonly RgbColor DarkBackground = RgbColor.Parse("#1B1F24");
    private static readonly RgbColor DarkText = RgbColor.Parse("#E6E8EB");

    private ThemePalette()
    {
    }

    public required RgbColor Background { get; init; }
    public required RgbColor Text { get; init; }
    public required RgbColor SecondaryText { get; init; }

    /// <summary>Background of cards, table headings and alternate areas.</summary>
    public required RgbColor Surface { get; init; }
    public required RgbColor Border { get; init; }

    /// <summary>Border of fields: it must be seen, so it is stronger than the others.</summary>
    public required RgbColor FieldBorder { get; init; }

    /// <summary>Filled buttons and selected items.</summary>
    public required RgbColor Primary { get; init; }
    public required RgbColor PrimaryHover { get; init; }
    public required RgbColor OnPrimary { get; init; }

    /// <summary>Links and outlined buttons.</summary>
    public required RgbColor Link { get; init; }
    public required RgbColor LinkHover { get; init; }
    public required RgbColor PrimarySubtle { get; init; }
    public required RgbColor OnPrimarySubtle { get; init; }

    public required RgbColor Accent { get; init; }
    public required RgbColor AccentSubtle { get; init; }
    public required RgbColor OnAccentSubtle { get; init; }

    public required RgbColor Header { get; init; }
    public required RgbColor OnHeader { get; init; }

    /// <summary>Fixed meanings, fixed colours: they are not customisable (brief §9.1).</summary>
    public required RgbColor Good { get; init; }
    public required RgbColor Warning { get; init; }
    public required RgbColor Danger { get; init; }
    public required RgbColor Neutral { get; init; }

    /// <summary>All the combinations used by the pages: the tests check each of them.</summary>
    public IEnumerable<ColorPair> Pairs =>
    [
        new("text", Text, Background), new("text on surface", Text, Surface),
        new("secondary text", SecondaryText, Background), new("secondary text on surface", SecondaryText, Surface),
        new("button", OnPrimary, Primary), new("button hover", OnPrimary, PrimaryHover),
        new("button on page", Primary, Background, ShapeContrast), new("button on surface", Primary, Surface, ShapeContrast),
        new("link", Link, Background), new("link on surface", Link, Surface),
        new("link hover", LinkHover, Background), new("link hover on surface", LinkHover, Surface),
        new("selected", OnPrimarySubtle, PrimarySubtle),
        new("accent", OnAccentSubtle, AccentSubtle), new("accent shape", Accent, Background, ShapeContrast),
        new("header", OnHeader, Header),
        new("field border", FieldBorder, Background, ShapeContrast), new("field border on surface", FieldBorder, Surface, ShapeContrast),
        new("good", Good, Background), new("good on surface", Good, Surface),
        new("warning", Warning, Background), new("warning on surface", Warning, Surface),
        new("danger", Danger, Background), new("danger on surface", Danger, Surface),
        new("neutral", Neutral, Background), new("neutral on surface", Neutral, Surface),
    ];

    public static ThemePalette Light(RgbColor primary, RgbColor accent, RgbColor header) =>
        Create(primary, accent, header, LightBackground, LightText);

    /// <summary>A light header would dazzle on a dark page: it becomes a trace of its colour on the dark background.</summary>
    public static ThemePalette Dark(RgbColor primary, RgbColor accent, RgbColor header) =>
        Create(primary, accent, header.Luminance > 0.2 ? DarkBackground.Mix(header, 0.08) : header, DarkBackground, DarkText);

    private static ThemePalette Create(RgbColor primary, RgbColor accent, RgbColor header, RgbColor background, RgbColor text)
    {
        var surface = background.Mix(text, 0.05);
        // The surface is always nearer to the text than the page: what is readable there is readable on both.
        var button = primary.AdjustedFor(surface, ShapeContrast);
        var onButton = button.ReadableText();
        var link = primary.AdjustedFor(surface, TextContrast);
        var primarySubtle = background.Mix(primary, 0.12);
        var accentShape = accent.AdjustedFor(surface, ShapeContrast);
        var accentSubtle = background.Mix(accent, 0.15);
        return new ThemePalette
        {
            Background = background,
            Text = text,
            SecondaryText = text.Mix(background, 0.25).AdjustedFor(surface, TextContrast),
            Surface = surface,
            Border = background.Mix(text, 0.18),
            FieldBorder = background.Mix(text, 0.45).AdjustedFor(surface, ShapeContrast),
            Primary = button,
            // Away from its text, so the text becomes even easier to read.
            PrimaryHover = button.Mix(onButton == RgbColor.White ? RgbColor.Black : RgbColor.White, 0.15),
            OnPrimary = onButton,
            Link = link,
            LinkHover = link.Mix(text, 0.35).AdjustedFor(surface, TextContrast),
            PrimarySubtle = primarySubtle,
            OnPrimarySubtle = primary.AdjustedFor(primarySubtle, TextContrast),
            Accent = accentShape,
            AccentSubtle = accentSubtle,
            OnAccentSubtle = accent.AdjustedFor(accentSubtle, TextContrast),
            Header = header,
            OnHeader = header.ReadableText(),
            Good = RgbColor.Parse("#1A7F37").AdjustedFor(surface, TextContrast),
            Warning = RgbColor.Parse("#9A6700").AdjustedFor(surface, TextContrast),
            Danger = RgbColor.Parse("#C01C28").AdjustedFor(surface, TextContrast),
            Neutral = RgbColor.Parse("#5C6670").AdjustedFor(surface, TextContrast),
        };
    }
}
