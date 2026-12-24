using System.ComponentModel;
using System.Text.RegularExpressions;

namespace ToolsInventory.Setup.Wizard;

/// <summary>A value to write: its name, where to write it and, below, an example or what is wrong with it.</summary>
internal sealed class FieldRow : TableLayoutPanel
{
    private const int NoteWidth = 600;
    private readonly string _hint;
    private readonly Label _note;

    /// <param name="key">As in the answers file.</param>
    /// <param name="label">Empty when the control already says it.</param>
    /// <param name="input">Where to write.</param>
    /// <param name="hint">Example, or when it is needed.</param>
    /// <param name="extra">Button on the right.</param>
    /// <param name="isAdvanced">Rarely needed: shown only on request.</param>
    public FieldRow(string key, string label, Control input, string hint, Control? extra = null, bool isAdvanced = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        (Key, Input, _hint, IsAdvanced) = (key, input, hint, isAdvanced);
        (AutoSize, ColumnCount, Margin) = (true, 2, new Padding(0, 0, 0, 12));
        _note = WizardStyle.NewLabel(hint, WizardStyle.Muted, NoteWidth);
        if (label.Length > 0)
        {
            input.AccessibleName = label;
            AddWide(new Label { Text = label, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, 3) });
        }

        input.Margin = new Padding(0);
        input.AccessibleDescription = hint;
        Controls.Add(input);
        if (extra is null)
        {
            SetColumnSpan(input, 2);
        }
        else
        {
            extra.Anchor = AnchorStyles.Left;
            Controls.Add(extra);
        }

        AddWide(_note);
        _note.Visible = hint.Length > 0;

        void AddWide(Control control)
        {
            Controls.Add(control);
            SetColumnSpan(control, 2);
        }
    }

    public string Key { get; }
    public Control Input { get; }
    public bool IsAdvanced { get; }

    /// <summary>What is wrong, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the command chosen can change it. <see cref="Control.Visible"/> also depends on the page.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsOffered { get; set; } = true;

    public void Mark(string? problem)
    {
        Problem = problem;
        Tell(problem ?? _hint, problem is null ? WizardStyle.Muted : WizardStyle.Danger);
    }

    /// <summary>Something about this value that is not an error.</summary>
    public void Tell(string text, Color color)
    {
        (_note.Text, _note.ForeColor, _note.Visible, Input.AccessibleDescription) = (text, color, text.Length > 0, text);
    }
}

/// <summary>The problems of the answers, each with the fields that it concerns. The silent mode writes their names, the window marks them.</summary>
internal static partial class FieldProblems
{
    /// <summary>What a window calls "how to sign in to SQL Server" is made of several fields.</summary>
    public const string SignIn = "signIn";

    public static IReadOnlyList<(IReadOnlyList<string> Keys, string Text)> Of(SetupAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return [.. answers.Problems().Select(Split)];
    }

    internal static (IReadOnlyList<string> Keys, string Text) Split(string problem)
    {
        var match = Names().Match(problem);
        var keys = match.Groups["name"].Captures.Select(c => c.Value.StartsWith("sql", StringComparison.Ordinal) && c.Value != "sqlServer" ? SignIn : c.Value).Distinct().ToList();
        return keys.Count == 0 ? ([], problem)
            : keys.Contains("certificateThumbprint") ? (keys, "Scegli il certificato del sito, oppure importalo.")
            : (keys, EngineLine.Sentence(problem[match.Length..]));
    }

    [GeneratedRegex("^(?<name>[a-z]+([A-Z][a-z]+)*)((, | e )(?<name>[a-z]+([A-Z][a-z]+)+))*:", RegexOptions.CultureInvariant)]
    private static partial Regex Names();
}
