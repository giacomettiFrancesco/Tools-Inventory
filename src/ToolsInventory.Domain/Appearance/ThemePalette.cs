namespace ToolsInventory.Domain.Appearance;

/// <summary>Text on background, with the contrast it must reach.</summary>
public sealed record ColorPair(string Name, RgbColor Text, RgbColor Background, double Minimum = ThemePalette.TextContrast);

/// <summary>A message on a trace of its own colour: the fill, the frame around it, its colour made readable there, and a link.</summary>
public sealed record SubtleColor(RgbColor Fill, RgbColor Line, RgbColor On, RgbColor Link);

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

    /// <summary>What makes white cooler, without the colour of the company: the pages stay calm whatever that is.</summary>
    private static readonly RgbColor Slate = RgbColor.Parse("#375F87");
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

    /// <summary>The same meanings for bars and icons, that need less contrast than words and so may be livelier.</summary>
    public required RgbColor GoodShape { get; init; }
    public required RgbColor WarningShape { get; init; }
    public required RgbColor DangerShape { get; init; }

    // Only for the pages of the site: files and mails do not use what follows.

    /// <summary>Behind the panels: a shade darker than them, in both themes.</summary>
    public required RgbColor Canvas { get; init; }

    /// <summary>Head of tables and bars of tools, inside a panel.</summary>
    public required RgbColor Quiet { get; init; }

    /// <summary>What is under the mouse.</summary>
    public required RgbColor Hover { get; init; }

    /// <summary>The thin rules between rows and around panels.</summary>
    public required RgbColor Line { get; init; }

    /// <summary>Statuses and messages on a trace of their own colour.</summary>
    public required SubtleColor GoodSubtle { get; init; }
    public required SubtleColor WarningSubtle { get; init; }
    public required SubtleColor DangerSubtle { get; init; }
    public required SubtleColor NeutralSubtle { get; init; }

    /// <summary>On the header, whatever its colour: the page where one is, the names of the others, the rules.</summary>
    public required RgbColor HeaderMark { get; init; }
    public required RgbColor OnHeaderSecondary { get; init; }
    public required RgbColor HeaderLine { get; init; }
    public required RgbColor HeaderEdge { get; init; }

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
        new("good, shape", GoodShape, Surface, ShapeContrast), new("warning, shape", WarningShape, Surface, ShapeContrast), new("danger, shape", DangerShape, Surface, ShapeContrast),
        new("warning, shape on its trace", WarningShape, WarningSubtle.Fill, ShapeContrast), new("danger, shape on its trace", DangerShape, DangerSubtle.Fill, ShapeContrast),
        new("header mark", HeaderMark, Header, ShapeContrast), new("header, secondary", OnHeaderSecondary, Header),
        new("header edge", HeaderEdge, Header, ShapeContrast), new("text on selected", Text, PrimarySubtle),
        .. new[] { ("canvas", Canvas), ("quiet", Quiet), ("hover", Hover) }.SelectMany(on => new ColorPair[]
        {
            new($"text on {on.Item1}", Text, on.Item2), new($"secondary text on {on.Item1}", SecondaryText, on.Item2),
            new($"link on {on.Item1}", Link, on.Item2), new($"link hover on {on.Item1}", LinkHover, on.Item2),
            new($"field border on {on.Item1}", FieldBorder, on.Item2, ShapeContrast), new($"button on {on.Item1}", Primary, on.Item2, ShapeContrast),
            new($"good on {on.Item1}", Good, on.Item2), new($"warning on {on.Item1}", Warning, on.Item2),
            new($"danger on {on.Item1}", Danger, on.Item2), new($"neutral on {on.Item1}", Neutral, on.Item2),
        }),
        .. new[] { ("good", GoodSubtle), ("warning", WarningSubtle), ("danger", DangerSubtle), ("neutral", NeutralSubtle) }
            .SelectMany(on => new ColorPair[] { new($"{on.Item1} on its trace", on.Item2.On, on.Item2.Fill), new($"text on the trace of {on.Item1}", Text, on.Item2.Fill), new($"link on the trace of {on.Item1}", on.Item2.Link, on.Item2.Fill) }),
    ];

    public static ThemePalette Light(RgbColor primary, RgbColor accent, RgbColor header) =>
        Create(primary, accent, header, LightBackground, LightText);

    /// <summary>A light header would dazzle on a dark page: it becomes a trace of its colour on the dark background.</summary>
    public static ThemePalette Dark(RgbColor primary, RgbColor accent, RgbColor header) =>
        Create(primary, accent, header.Luminance > 0.2 ? DarkBackground.Mix(header, 0.08) : header, DarkBackground, DarkText);

    private static ThemePalette Create(RgbColor primary, RgbColor accent, RgbColor header, RgbColor background, RgbColor text)
    {
        var surface = background.Mix(text, 0.05);
        var isDark = background == DarkBackground;
        // The surface is always nearer to the text than the page: what is readable there is readable on both.
        var button = primary.AdjustedFor(surface, ShapeContrast);
        var onButton = button.ReadableText();
        var link = primary.AdjustedFor(surface, TextContrast);
        var primarySubtle = background.Mix(primary, 0.12);
        var accentShape = accent.AdjustedFor(surface, ShapeContrast);
        var accentSubtle = background.Mix(accent, 0.15);
        var onHeader = header.ReadableText();
        var (good, warning, danger, neutral) = (Status("#1A7F37"), Status("#9A6700"), Status("#C01C28"), Status("#5C6670"));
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
            OnHeader = onHeader,
            Good = good,
            Warning = warning,
            Danger = danger,
            Neutral = neutral,
            // None of these is nearer to the text than the surface, so what is readable there is readable here too.
            Canvas = isDark ? background.Mix(RgbColor.Black, 0.28) : background.Mix(Slate, 0.05),
            Quiet = isDark ? background.Mix(text, 0.035) : background.Mix(Slate, 0.03),
            Hover = isDark ? surface : background.Mix(Slate, 0.055),
            Line = isDark ? background.Mix(text, 0.13) : background.Mix(Slate, 0.17),
            GoodShape = Shape("#2C9A4B"),
            WarningShape = Shape("#C98300"),
            DangerShape = Shape("#CF2A36"),
            GoodSubtle = Subtle(good, "#1A7F37"),
            WarningSubtle = Subtle(warning, "#F0B429"),
            DangerSubtle = Subtle(danger, "#D92D3A"),
            NeutralSubtle = Subtle(neutral, "#5C6670"),
            HeaderMark = primary.AdjustedFor(header, ShapeContrast),
            OnHeaderSecondary = onHeader.Mix(header, 0.28).AdjustedFor(header, TextContrast),
            HeaderLine = header.Mix(onHeader, 0.14),
            HeaderEdge = header.Mix(onHeader, 0.4).AdjustedFor(header, ShapeContrast),
        };

        RgbColor Status(string color) => RgbColor.Parse(color).AdjustedFor(surface, TextContrast);

        // With some room: on a trace of the same colour the contrast is a little lower than on the surface.
        RgbColor Shape(string color) => RgbColor.Parse(color).AdjustedFor(surface, ShapeContrast + 0.4);

        SubtleColor Subtle(RgbColor color, string trace)
        {
            var tint = RgbColor.Parse(trace);
            var fill = background.Mix(tint, isDark ? 0.12 : 0.09);
            return new(fill, background.Mix(tint, isDark ? 0.32 : 0.35), color.AdjustedFor(fill, TextContrast), link.AdjustedFor(fill, TextContrast));
        }
    }
}
