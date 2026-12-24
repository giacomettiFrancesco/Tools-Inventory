using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Application.Export;

public enum ColumnKind
{
    Text,
    Date,
    Number,
}

/// <param name="Header">Text of the heading cell.</param>
/// <param name="Kind">Type of the values.</param>
/// <param name="Width">Relative width: characters in XLSX, share of the page in PDF.</param>
/// <param name="IsWhole">A code: on paper it stays on one line, spaces included.</param>
public sealed record TableColumn(string Header, ColumnKind Kind, double Width, bool IsWhole = false);

/// <summary>A text with a meaning: written in full, and also coloured.</summary>
public sealed record ToneText(string Text, Tone Tone);

/// <summary>A sheet in XLSX, a part with its heading in PDF.</summary>
public sealed class TableSection
{
    /// <summary>At most 31 characters, without the ones Excel refuses in the name of a sheet.</summary>
    public required string Name { get; init; }
    public required IReadOnlyList<TableColumn> Columns { get; init; }

    /// <summary>Read once. Allowed values: null, string, <see cref="ToneText"/>, DateOnly, int, decimal.</summary>
    public required IAsyncEnumerable<IReadOnlyList<object?>> Rows { get; init; }

    /// <summary>In a PDF with several parts the name is written above the table.</summary>
    public bool ShowsName { get; init; }
}

/// <summary>A tabular document, independent of its output format, with the look of the site (FR-040).</summary>
public sealed class TableDocument
{
    public required AppearanceValues Look { get; init; }
    public required string Title { get; init; }

    /// <summary>Lines under the title: date, author, filters, number of rows.</summary>
    public required IReadOnlyList<string> Details { get; init; }
    public required IReadOnlyList<TableSection> Sections { get; init; }
    public LogoImage? Logo { get; init; }

    /// <summary>Texts of the documents only, chosen by the administrator.</summary>
    public string? Header { get; init; }
    public string? Footer { get; init; }
    public bool Landscape { get; init; } = true;
}

public enum ExportFormat
{
    Xlsx = 1,
    Csv,
    Pdf,
}

public interface ITableWriter
{
    /// <summary>Writes the whole document. The output must be seekable: a temporary file, so an error never leaves half a document.</summary>
    Task WriteAsync(TableDocument document, ExportFormat format, Stream output, CancellationToken cancellationToken);
}

/// <summary>Neutralises what a spreadsheet would take for a formula. The only place that knows which signs are dangerous (SEC-08).</summary>
public static class InertText
{
    public static bool LooksLikeFormula(string text) =>
        text is { Length: > 0 } && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n';
}
