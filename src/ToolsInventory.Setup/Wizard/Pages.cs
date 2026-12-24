using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ToolsInventory.Setup.Wizard;

/// <summary>What can be done, one at a time. Up to three are cards; more are rows, so that all of them can be read together.</summary>
internal sealed class ChoiceList : StackPanel
{
    private const int MostCards = 3;
    private readonly List<RadioButton> _buttons = [];

    /// <param name="choices">Icon, title, when it is needed.</param>
    /// <param name="changed">Called when another one is chosen.</param>
    public ChoiceList(IReadOnlyList<(string Glyph, string Title, string Description)> choices, Action? changed = null)
    {
        ArgumentNullException.ThrowIfNull(choices);
        this.Named("Che cosa vuoi fare?");
        AreCards = choices.Count <= MostCards;
        if (!AreCards)
        {
            Children.Add(Theme.Rule());
        }

        foreach (var (glyph, title, description) in choices)
        {
            var button = new RadioButton { Tag = glyph, GroupName = "choice", Content = AreCards ? Card(title, description) : Row(title, description) };
            button.Styled(AreCards ? "Ti.Choice" : "Ti.ChoiceRow").Named(title);
            AutomationProperties.SetHelpText(button, description);
            button.Checked += (_, _) => changed?.Invoke();
            _buttons.Add(button);
            Children.Add(button);
            if (!AreCards)
            {
                Children.Add(Theme.Rule());
            }
        }
    }

    public bool AreCards { get; }

    /// <summary>Where the keyboard starts: on the chosen one, or on the first without choosing it.</summary>
    public RadioButton? Current => _buttons.Find(b => b.IsChecked == true) ?? _buttons.FirstOrDefault();

    /// <summary>Index of the chosen one, or -1.</summary>
    public int Selected
    {
        get => _buttons.FindIndex(b => b.IsChecked == true);
        set => _buttons[value].IsChecked = true;
    }

    private static StackPanel Card(string title, string description)
    {
        var words = new StackPanel();
        words.Children.Add(Theme.Text(title, "Ti.Heading"));
        words.Children.Add(Theme.Text(description, "Ti.Note", margin: new Thickness(0, 2, 0, 0)));
        return words;
    }

    private static Grid Row(string title, string description)
    {
        var words = new Grid();
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17, GridUnitType.Star) });
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33, GridUnitType.Star) });
        var name = Theme.Text(title, "Ti.Strong", margin: new Thickness(0, 0, 16, 0));
        name.VerticalAlignment = VerticalAlignment.Center;
        var when = Theme.Text(description, "Ti.Note");
        when.VerticalAlignment = VerticalAlignment.Center;
        words.Children.Add(name);
        words.Children.Add(when.At(column: 1));
        return words;
    }
}

/// <summary>A page of values. Those rarely needed appear only when somebody asks for them, or when they are not as proposed.</summary>
internal sealed class DataPage : StackPanel
{
    private readonly Button _more;
    private readonly Border _line = Theme.Rule();

    public DataPage(IReadOnlyList<FieldRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Rows = rows;
        _more = Theme.Button("", () =>
        {
            IsOpen = !IsOpen;
            Arrange();
        }, "Ti.Button.Quiet");
        _more.HorizontalAlignment = HorizontalAlignment.Left;
        _more.Margin = new Thickness(-11, 10, 0, 10);
        Children.Add(Theme.Rule());
        foreach (var row in rows.Where(r => !r.IsAdvanced))
        {
            Children.Add(row);
        }

        Children.Add(_more);
        Children.Add(_line);
        foreach (var row in rows.Where(r => r.IsAdvanced))
        {
            Children.Add(row);
        }

        Arrange();
    }

    public IReadOnlyList<FieldRow> Rows { get; }
    public bool IsOpen { get; set; }
    public FieldRow this[string key] => Rows.First(r => r.Key == key);

    public void Arrange()
    {
        foreach (var row in Rows)
        {
            row.Visibility = Shown(row.IsOffered && (IsOpen || !row.IsAdvanced));
        }

        _more.Visibility = Shown(Rows.Any(r => r is { IsAdvanced: true, IsOffered: true }));
        _line.Visibility = Shown(IsOpen && _more.Visibility == Visibility.Visible);
        Theme.SetText(_more, IsOpen ? "Nascondi le opzioni avanzate" : "Opzioni avanzate", IsOpen ? Glyph.Less : Glyph.More);
        AutomationProperties.SetItemStatus(_more, IsOpen ? "aperte" : "chiuse");
    }

    public static TextBox NewText(string value = "") => new TextBox { Text = value }.Styled("Ti.TextBox");

    public static CheckBox NewBox(string text, bool isChecked = false, string style = "Ti.Body")
    {
        // It takes its colour from the box, also when it cannot be used.
        var words = Theme.Text(text, style);
        words.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(CheckBox), 1) });
        return new CheckBox { Content = words, IsChecked = isChecked }.Styled("Ti.CheckBox").Named(text);
    }

    private static Visibility Shown(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>What to do now that Setup has finished, in order.</summary>
internal sealed class NextSteps : StackPanel
{
    public NextSteps(string heading, IReadOnlyList<string> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Children.Add(Theme.Text(heading, "Ti.Heading", margin: new Thickness(0, 0, 0, 10)));
        Children.Add(Theme.Rule());
        for (var i = 0; i < steps.Count; i++)
        {
            var number = Theme.Text((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "Ti.Strong", "Ti.Primary");
            (number.HorizontalAlignment, number.VerticalAlignment, number.Margin) = (HorizontalAlignment.Center, VerticalAlignment.Center, new Thickness(0, 0, 0, 2));
            var disc = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1.2), Child = number, VerticalAlignment = VerticalAlignment.Top };
            disc.Colored(Border.BorderBrushProperty, "Ti.Primary");
            var row = new DockPanel { Margin = new Thickness(0, 13, 0, 13) };
            row.Children.Add(disc);
            var words = Theme.Text(steps[i], margin: new Thickness(16, 2, 0, 4));
            row.Children.Add(words);
            Children.Add(row);
            Children.Add(Theme.Rule());
        }
    }
}

/// <summary>Few facts, one next to the other: how many steps, how long, how the verification went.</summary>
internal sealed class Facts : Grid
{
    public Facts(IReadOnlyList<(string Name, string Value)> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var (name, value) in facts)
        {
            var fact = new StackPanel();
            fact.Children.Add(Theme.Text(name, "Ti.Note"));
            fact.Children.Add(Theme.Text(value, "Ti.Heading"));

            // Columns of the same width, with a line between them.
            var index = ColumnDefinitions.Count;
            ColumnDefinitions.Add(new ColumnDefinition());
            var cell = new Border { Child = fact, BorderThickness = new Thickness(index == 0 ? 0 : 1, 0, 0, 0), Padding = new Thickness(index == 0 ? 0 : 20, 0, 12, 0) };
            Children.Add(cell.Colored(Border.BorderBrushProperty, "Ti.Line").At(column: index));
        }
    }
}
