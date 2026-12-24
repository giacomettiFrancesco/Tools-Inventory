using System.Text;

namespace ToolsInventory.Setup.Wizard;

internal enum LineKind
{
    Text,
    Planned,
    Running,
    Done,
    Undone,
    Warning,
    Problem,
}

/// <summary>A line of the engine, as the window shows it. The engine writes the same ones for the silent mode.</summary>
internal sealed record EngineLine(LineKind Kind, string Text)
{
    public static EngineLine Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        const string download = "[scarico]";
        if (line.StartsWith(download, StringComparison.Ordinal))
        {
            return new EngineLine(LineKind.Text, "Download: " + line[download.Length..].Trim());
        }

        if (line.StartsWith('[') && line.IndexOf(']', StringComparison.Ordinal) is > 0 and var end && KindOf(line[1..end].Trim()) is { } kind)
        {
            return new EngineLine(kind, Sentence(line[(end + 1)..]));
        }

        return new EngineLine(LineKind.Text, line.Trim());
    }

    /// <summary>Begins with a capital letter, as in a window and not after a label.</summary>
    public static string Sentence(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? "" : char.ToUpperInvariant(trimmed[0]) + trimmed[1..];
    }

    private static LineKind? KindOf(string label) => label switch
    {
        "previsto" => LineKind.Planned,
        "eseguo" => LineKind.Running,
        "annullo" => LineKind.Undone,
        "attenzione" or "ATTENZIONE" => LineKind.Warning,
        "controllo" or "errore" or "ERRORE" => LineKind.Problem,
        "OK" => LineKind.Done,
        _ => null,
    };
}

/// <summary>Cuts into lines what the engine writes, on whatever thread it works.</summary>
internal sealed class LineWriter(Action<string> emit) : TextWriter
{
    private readonly StringBuilder _pending = new();
    private readonly Lock _lock = new();

    public override Encoding Encoding => Encoding.Unicode;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(string? value)
    {
        lock (_lock)
        {
            foreach (var c in value ?? "")
            {
                if (c == '\n')
                {
                    emit(_pending.ToString());
                    _pending.Clear();
                }
                else if (c != '\r')
                {
                    _pending.Append(c);
                }
            }
        }
    }

    public override void WriteLine() => Write("\n");

    public override void WriteLine(string? value) => Write(value + "\n");
}
