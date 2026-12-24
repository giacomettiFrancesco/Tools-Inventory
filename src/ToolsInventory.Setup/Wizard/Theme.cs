using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;

namespace ToolsInventory.Setup.Wizard;

internal enum Tone
{
    Good,
    Warning,
    Danger,
}

/// <summary>Reads Theme.xaml and gives the parts of the window their look. The colours follow high contrast, also when it changes.</summary>
internal static class Theme
{
    /// <summary>What <see cref="AutomationProperties.ItemStatusProperty"/> says of a wrong field: Theme.xaml looks for it.</summary>
    public const string Wrong = "Errore";

    /// <param name="target">Resources of the application or of a window.</param>
    /// <param name="highContrast">Null to follow Windows.</param>
    public static void Apply(ResourceDictionary target, bool? highContrast = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("Theme.xaml")!;
        var theme = (ResourceDictionary)XamlReader.Load(stream);
        target.MergedDictionaries.Add(theme);
        ChoosePalette();
        if (highContrast is null)
        {
            SystemParameters.StaticPropertyChanged += OnWindowsChanged;
        }

        void OnWindowsChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
            {
                ChoosePalette();
            }
        }

        void ChoosePalette()
        {
            theme.MergedDictionaries.Clear();
            theme.MergedDictionaries.Add((ResourceDictionary)theme[highContrast ?? SystemParameters.HighContrast ? "Ti.Palette.HighContrast" : "Ti.Palette.Light"]);
        }
    }

    public static T Styled<T>(this T element, string style) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, style);
        return element;
    }

    public static T Colored<T>(this T element, DependencyProperty property, string brush) where T : FrameworkElement
    {
        element.SetResourceReference(property, brush);
        return element;
    }

    public static T At<T>(this T element, int row = 0, int column = 0, int columnSpan = 1) where T : UIElement
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
        return element;
    }

    public static T Named<T>(this T element, string name) where T : DependencyObject
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    /// <param name="text">What it says.</param>
    /// <param name="style">Ti.Body, Ti.Strong, Ti.Title, Ti.Heading, Ti.Note, Ti.Value, Ti.Numeral.</param>
    /// <param name="color">Null for that of the style.</param>
    /// <param name="margin">Space around.</param>
    public static TextBlock Text(string text, string style = "Ti.Body", string? color = null, Thickness margin = default)
    {
        var block = new TextBlock { Margin = margin }.Styled(style);
        TechnicalText.Write(block, text);
        return color is null ? block : block.Colored(TextBlock.ForegroundProperty, color);
    }

    /// <summary>An icon says nothing to a screen reader: the words are next to it.</summary>
    public static TextBlock Icon(string glyph, double size = 16, string? color = null)
    {
        var icon = new TextBlock { Text = glyph, FontSize = size }.Styled("Ti.Icon");
        return color is null ? icon : icon.Colored(TextBlock.ForegroundProperty, color);
    }

    public static Button Button(string text, Action action, string style = "Ti.Button", string? glyph = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        var button = new Button().Styled(style).Named(text.Replace("_", "", StringComparison.Ordinal));
        SetText(button, text, glyph);
        button.Click += (_, _) => action();
        return button;
    }

    public static void SetText(Button button, string text, string? glyph = null)
    {
        ArgumentNullException.ThrowIfNull(button);
        button.Named(text);
        if (glyph is null)
        {
            button.Content = text;
            return;
        }

        // The colour is that of the button, also when it is off.
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = glyph, FontSize = 14, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Ti.Icons");
        line.Children.Add(icon);
        line.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        button.Content = line;
    }

    public static Border Rule(Thickness margin = default) => new Border { Height = 1, Margin = margin, SnapsToDevicePixels = true }.Colored(Border.BackgroundProperty, "Ti.Line");

    /// <summary>Where nothing can be chosen, the arrows must still scroll. There is a stop for the Tab key only if there is something to scroll.</summary>
    public static T ScrollsByKeys<T>(this T viewer) where T : ScrollViewer
    {
        ArgumentNullException.ThrowIfNull(viewer);
        (viewer.Focusable, viewer.IsTabStop) = (true, false);
        viewer.ScrollChanged += (_, _) => viewer.IsTabStop = viewer.ScrollableHeight > 0;
        return viewer;
    }

    public static string Brush(Tone tone) => $"Ti.{tone}";
}

/// <summary>Icons of Windows: Segoe Fluent Icons, or the same codes in Segoe MDL2 Assets.</summary>
internal static class Glyph
{
    public const string Install = "\uE896";
    public const string Connect = "\uE71B";
    public const string Trial = "\uF196";
    public const string Update = "\uE895";
    public const string Activate = "\uE7E8";
    public const string Repair = "\uE90F";
    public const string Move = "\uE8AB";
    public const string Password = "\uE8D7";
    public const string Back = "\uE7A7";
    public const string Verify = "\uE9D5";
    public const string Remove = "\uE74D";
    public const string Details = "\uE756";
    public const string Copy = "\uE8C8";
    public const string Open = "\uE8A7";
    public const string More = "\uE70D";
    public const string Less = "\uE70E";
    public const string Minimize = "\uE921";
    public const string Maximize = "\uE922";
    public const string Restore = "\uE923";
    public const string Close = "\uE8BB";
}
