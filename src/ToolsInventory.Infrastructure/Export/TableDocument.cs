using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Infrastructure.Export;

public enum ColumnKind
{
    Text,
    Date,
    Number,
}

/// <param name="Header">Text of the heading cell.</param>
/// <param name="Kind">Type of the values.</param>
/// <param name="Width">Relative width: characters in XLSX, share of the page in PDF.</param>
public sealed record TableColumn(string Header, ColumnKind Kind, double Width);

/// <summary>A tabular document, independent of its output format.</summary>
public sealed class TableDocument
{
    public required string AppName { get; init; }
    public required string Title { get; init; }

    /// <summary>Lines under the title: date, author, filters, number of rows.</summary>
    public required IReadOnlyList<string> Details { get; init; }
    public required IReadOnlyList<TableColumn> Columns { get; init; }

    /// <summary>Rows are enumerated once per output. Allowed values: null, string, DateOnly, int, decimal.</summary>
    public required IEnumerable<IReadOnlyList<object?>> Rows { get; init; }
    public LogoImage? Logo { get; init; }
    public bool Landscape { get; init; } = true;

    internal void EnsureHasColumns()
    {
        if (Columns.Count == 0)
        {
            throw new ArgumentException("A table needs at least one column.");
        }
    }
}
