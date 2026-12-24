namespace ToolsInventory.Setup.Wizard;

/// <summary>Colours and controls of the windows: those of the site, or those of Windows when the user has chosen high contrast.</summary>
internal static class WizardStyle
{
    public static Color Primary => Of(0x2F5D8C, SystemColors.Highlight);
    public static Color OnPrimary => Of(0xFFFFFF, SystemColors.HighlightText);
    public static Color Background => Of(0xFFFFFF, SystemColors.Window);
    public static Color Text => Of(0x212529, SystemColors.WindowText);
    public static Color Muted => Of(0x5C6670, SystemColors.WindowText);
    public static Color Good => Of(0x1A7F37, SystemColors.WindowText);
    public static Color Warning => Of(0x9A6700, SystemColors.WindowText);
    public static Color Danger => Of(0xC01C28, SystemColors.WindowText);

    /// <summary>A hint of a colour, behind a text of the same colour.</summary>
    public static Color Tint(Color color) => SystemInformation.HighContrast ? SystemColors.Window
        : Color.FromArgb(Lighter(color.R), Lighter(color.G), Lighter(color.B));

    public static Button NewButton(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(110, 34), Margin = new Padding(8, 0, 0, 0), UseVisualStyleBackColor = true };

    public static Button NewPrimaryButton(string text)
    {
        var button = NewButton(text);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.EnabledChanged += (_, _) => Paint();
        Paint();
        return button;

        void Paint() => (button.BackColor, button.ForeColor) = button.Enabled ? (Primary, OnPrimary) : (SystemColors.ControlLight, SystemColors.GrayText);
    }

    public static Button NewSmallButton(string text, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var button = new Button { Text = text, AutoSize = true, Margin = new Padding(8, 0, 0, 0), UseVisualStyleBackColor = true };
        button.Click += (_, _) => action();
        return button;
    }

    public static Label NewLabel(string text, Color color, int width) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = color, UseMnemonic = false, Margin = new Padding(0, 2, 0, 0) };

    public static Icon? LoadIcon()
    {
        using var stream = typeof(WizardStyle).Assembly.GetManifestResourceStream("setup.ico");
        return stream is null ? null : new Icon(stream);
    }

    private static Color Of(int rgb, Color highContrast) => SystemInformation.HighContrast ? highContrast : Color.FromArgb(rgb | (0xFF << 24));

    private static int Lighter(byte channel) => 255 - ((255 - channel) / 12);
}
