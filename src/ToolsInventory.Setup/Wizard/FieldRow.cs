using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace ToolsInventory.Setup.Wizard;

/// <summary>A value to write: on the left its name and an example, on the right where to write it and, below, what is wrong with it.</summary>
internal sealed class FieldRow : Grid
{
    public const double LabelWidth = 228;

    /// <summary>From the top of a box to that of the line written in it.</summary>
    private const double LineOffset = 6;
    private readonly string _hint;
    private readonly StackPanel _below = new();
    private readonly TextBlock _note;

    /// <param name="key">As in the answers file.</param>
    /// <param name="label">What it is.</param>
    /// <param name="input">Where to write.</param>
    /// <param name="hint">Example, or when it is needed.</param>
    /// <param name="extra">Button on the right.</param>
    /// <param name="isAdvanced">Rarely needed: shown only on request.</param>
    public FieldRow(string key, string label, FrameworkElement input, string hint, Button? extra = null, bool isAdvanced = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        (Key, Input, _hint, IsAdvanced) = (key, input, hint, isAdvanced);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        ColumnDefinitions.Add(new ColumnDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The name is on the same line as what is written, whatever is below.
        var name = new StackPanel { Margin = new Thickness(0, 12 + LineOffset, 20, 12) };
        name.Children.Add(Theme.Text(label, "Ti.Strong"));
        _note = Theme.Text("", "Ti.Note", margin: new Thickness(0, 1, 0, 0));
        _note.Text = hint; // Examples to read, not values to copy.
        _note.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        name.Children.Add(_note);
        Children.Add(name);

        var value = new Grid { MinHeight = 34 };
        value.ColumnDefinitions.Add(new ColumnDefinition());
        value.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        input.VerticalAlignment = VerticalAlignment.Top;
        if (input is TextBlock or CheckBox)
        {
            input.Margin = new Thickness(0, LineOffset, 0, 0);
        }

        value.Children.Add(input);
        if (extra is not null)
        {
            extra.Margin = new Thickness(8, 0, 0, 0);
            extra.VerticalAlignment = VerticalAlignment.Top;
            value.Children.Add(extra.At(column: 1));
        }

        AutomationProperties.SetHelpText(input, hint);
        if (string.IsNullOrEmpty(AutomationProperties.GetName(input)))
        {
            input.Named(label);
        }

        var right = new StackPanel { Margin = new Thickness(0, 12, 0, 12) };
        right.Children.Add(value);
        right.Children.Add(_below);
        Children.Add(right.At(column: 1));
        Children.Add(Theme.Rule().At(row: 1, columnSpan: 2));
    }

    public string Key { get; }
    public FrameworkElement Input { get; }
    public bool IsAdvanced { get; }

    /// <summary>What is wrong, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the command chosen can change it.</summary>
    public bool IsOffered { get; set; } = true;

    public void Mark(string? problem)
    {
        Problem = problem;
        AutomationProperties.SetItemStatus(Input, problem is null ? "" : Theme.Wrong);
        AutomationProperties.SetHelpText(Input, problem ?? _hint);
        _below.Children.Clear();
        if (problem is null)
        {
            return;
        }

        var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        line.Children.Add(new StepMark(StepState.Problem) { Width = 16, Height = 16, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Top });
        line.Children.Add(Announced(Theme.Text(problem, "Ti.Note", "Ti.Danger")));
        _below.Children.Add(line);
    }

    /// <summary>Something about this value that is not wrong: how a trial went. An empty text takes it away.</summary>
    /// <param name="text">What to say.</param>
    /// <param name="tone">Null while it is still at work.</param>
    public void Tell(string text, Tone? tone)
    {
        Mark(null);
        if (text.Length > 0 && tone is null)
        {
            var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            line.Children.Add(new StepMark(StepState.Running) { Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top });
            line.Children.Add(Announced(Theme.Text(text, "Ti.Note")));
            _below.Children.Add(line);
        }
        else if (text.Length > 0)
        {
            _below.Children.Add(new Callout(text, tone!.Value) { Margin = new Thickness(0, 10, 0, 0) });
        }
    }

    /// <summary>A screen reader says it at once.</summary>
    internal static TextBlock Announced(TextBlock text)
    {
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
        text.Loaded += (_, _) => UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        return text;
    }
}

/// <summary>A framed text that must be read: how a trial went, what has gone wrong, what to be careful about.</summary>
internal sealed class Callout : ContentControl
{
    /// <param name="text">What happened. Each line is a paragraph.</param>
    /// <param name="tone">Colour and icon.</param>
    /// <param name="heading">Where it happened, or null.</param>
    public Callout(string text, Tone tone, string? heading = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        (Focusable, Message) = (false, heading is null ? text : $"{heading}: {text}");
        var words = new StackPanel();
        if (heading is not null)
        {
            words.Children.Add(Theme.Text(heading, "Ti.Heading", Theme.Brush(tone), new Thickness(0, -2, 0, 2)));
        }

        foreach (var line in text.Split(Environment.NewLine))
        {
            words.Children.Add(FieldRow.Announced(Theme.Text(line, "Ti.Body")));
        }

        var mark = new StepMark(tone switch { Tone.Good => StepState.Done, Tone.Warning => StepState.Warning, _ => StepState.Problem })
        {
            Margin = new Thickness(0, 2, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var row = new DockPanel();
        row.Children.Add(mark);
        row.Children.Add(words);
        Content = new Border { Padding = new Thickness(14, 10, 16, 11), Child = row }.Styled($"Ti.Callout.{tone}");
    }

    public string Message { get; }
}
