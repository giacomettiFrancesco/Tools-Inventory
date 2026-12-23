namespace ToolsInventory.Domain.Appearance;

/// <summary>Closed list (brief §9.1): the two fonts are inside the program.</summary>
public enum FontChoice
{
    System = 1,
    SourceSans = 2,
    PlexSans = 3,
}

public enum ThemeMode
{
    System = 1,
    Light = 2,
    Dark = 3,
}

/// <summary>What the administrator chooses. Colours are kept as chosen; the corrected ones are always calculated.</summary>
public sealed record AppearanceValues
{
    public const int AppNameMaximumLength = 40;
    public const int CompanyNameMaximumLength = 80;
    public const int FooterMaximumLength = 200;

    public string AppName { get; init; } = "Tools Inventory";
    public string? CompanyName { get; init; }
    public string PrimaryColor { get; init; } = "#2F5D8C";
    public string AccentColor { get; init; } = "#6B7F93";
    public string HeaderColor { get; init; } = "#FFFFFF";
    public FontChoice Font { get; init; } = FontChoice.System;
    public ThemeMode DefaultTheme { get; init; } = ThemeMode.System;
    public string? FooterText { get; init; }

    /// <summary>Methods, because whoever fills this from a form reads every property, also when a colour is wrong.</summary>
    public ThemePalette LightPalette() => ThemePalette.Light(RgbColor.Parse(PrimaryColor), RgbColor.Parse(AccentColor), RgbColor.Parse(HeaderColor));

    public ThemePalette DarkPalette() => ThemePalette.Dark(RgbColor.Parse(PrimaryColor), RgbColor.Parse(AccentColor), RgbColor.Parse(HeaderColor));

    /// <summary>Removes the spaces around texts and turns empty ones into null.</summary>
    public AppearanceValues Clean() => this with
    {
        AppName = AppName?.Trim() ?? "",
        CompanyName = Clean(CompanyName),
        FooterText = Clean(FooterText),
        PrimaryColor = PrimaryColor?.Trim().ToUpperInvariant() ?? "",
        AccentColor = AccentColor?.Trim().ToUpperInvariant() ?? "",
        HeaderColor = HeaderColor?.Trim().ToUpperInvariant() ?? "",
    };

    /// <summary>Problems by field name, in Italian: they are shown beside the fields.</summary>
    public IReadOnlyDictionary<string, string> Problems()
    {
        var problems = new Dictionary<string, string>();
        Check(nameof(AppName), AppName.Length is > 0 and <= AppNameMaximumLength && IsPlain(AppName), $"Obbligatorio, al massimo {AppNameMaximumLength} caratteri.");
        Check(nameof(CompanyName), CompanyName is null || (CompanyName.Length <= CompanyNameMaximumLength && IsPlain(CompanyName)), $"Al massimo {CompanyNameMaximumLength} caratteri.");
        Check(nameof(FooterText), FooterText is null || (FooterText.Length <= FooterMaximumLength && IsPlain(FooterText)), $"Al massimo {FooterMaximumLength} caratteri.");
        foreach (var (name, color) in ((string, string)[])
            [(nameof(PrimaryColor), PrimaryColor), (nameof(AccentColor), AccentColor), (nameof(HeaderColor), HeaderColor)])
        {
            Check(name, RgbColor.TryParse(color, out _), "Scrivi il colore come #RRGGBB, per esempio #2F5D8C.");
        }

        Check(nameof(Font), Enum.IsDefined(Font), "Scegli un carattere dell'elenco.");
        Check(nameof(DefaultTheme), Enum.IsDefined(DefaultTheme), "Scegli un tema dell'elenco.");
        return problems;

        void Check(string name, bool valid, string message)
        {
            if (!valid)
            {
                problems[name] = message;
            }
        }
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // These texts also go into mail subjects and headings: no line breaks or other control characters.
    private static bool IsPlain(string text) => !text.Any(char.IsControl);
}
