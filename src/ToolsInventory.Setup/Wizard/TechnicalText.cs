using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Documents;

namespace ToolsInventory.Setup.Wizard;

/// <summary>
/// Paths, addresses, accounts and versions inside a sentence are written with equal-width characters: they are the part that the
/// administrator compares and copies. The text itself does not change.
/// </summary>
internal static partial class TechnicalText
{
    public static void Write(TextBlock block, string text)
    {
        ArgumentNullException.ThrowIfNull(block);
        block.Inlines.Clear();
        foreach (var (part, isTechnical) in Split(text))
        {
            var run = new Run(part);
            if (isTechnical)
            {
                run.SetResourceReference(TextElement.FontFamilyProperty, "Ti.Mono");
            }

            block.Inlines.Add(run);
        }
    }

    public static IReadOnlyList<(string Text, bool IsTechnical)> Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = new List<(string, bool)>();
        var start = 0;
        foreach (Match match in Technical().Matches(text))
        {
            var length = match.Value.TrimEnd('.', ',', ':', ';').Length;
            if (match.Index > start)
            {
                parts.Add((text[start..match.Index], false));
            }

            parts.Add((text.Substring(match.Index, length), true));
            start = match.Index + length;
        }

        if (start < text.Length)
        {
            parts.Add((text[start..], false));
        }

        return parts;
    }

    // In this order: a web address; a path, whose folders may contain spaces; DOMAIN\name, server\instance or a scheduled task;
    // a DNS name, an IP address or a version with at least two dots, with its port.
    [GeneratedRegex("""https?://[^\s,;]+|\b[A-Za-z]:\\(?:[^\\/:*?"<>|\r\n,;]+\\)*[^\\/:*?"<>|\s,;]*|\\{0,2}[\w.-]+(?:\\[\w.$-]+)+|\b[\w-]+(?:\.[\w-]+){2,}(?:[,:]\d+)?""", RegexOptions.CultureInvariant)]
    private static partial Regex Technical();
}
