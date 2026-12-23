using System.Globalization;
using System.Text;
using ToolsInventory.Application.Export;

namespace ToolsInventory.Infrastructure.Export;

public sealed class TableWriter : ITableWriter
{
    public Task WriteAsync(TableDocument document, ExportFormat format, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        if (document.Sections.Count == 0 || document.Sections.Any(s => s.Columns.Count == 0))
        {
            throw new ArgumentException("A table needs at least one column.");
        }

        return format switch
        {
            ExportFormat.Xlsx => XlsxTableWriter.WriteAsync(document, output, cancellationToken),
            ExportFormat.Csv => CsvTableWriter.WriteAsync(document, output, cancellationToken),
            _ => PdfTableWriter.WriteAsync(document, output, cancellationToken),
        };
    }
}

/// <summary>UTF-8 with its mark and semicolons: what Excel in Italian opens with a double click.</summary>
public static class CsvTableWriter
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public static async Task WriteAsync(TableDocument document, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        var section = document.Sections.Single();
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true) { NewLine = "\r\n" };
        foreach (var line in new[] { document.Title, document.Header }.Concat(document.Details).Where(l => l is not null))
        {
            await writer.WriteLineAsync(Cell(line));
        }

        await writer.WriteLineAsync();
        await writer.WriteLineAsync(string.Join(';', section.Columns.Select(c => Cell(c.Header))));
        await foreach (var row in section.Rows.WithCancellation(cancellationToken))
        {
            await writer.WriteLineAsync(string.Join(';', row.Select(Cell)));
        }
    }

    private static string Cell(object? value)
    {
        var text = value switch
        {
            null => "",
            DateOnly date => date.ToString("dd/MM/yyyy", Italian),
            ToneText tone => Inert(tone.Text),
            string plain => Inert(plain),
            IFormattable number => number.ToString(null, Italian),
            _ => throw new ArgumentException($"Values of type {value.GetType().Name} cannot be exported.", nameof(value)),
        };
        return text.AsSpan().IndexOfAny(";\"\r\n") >= 0 || text.Length != text.Trim().Length ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
    }

    // The apostrophe is what Excel itself uses to say "this is a text" (SEC-08).
    private static string Inert(string text) => InertText.LooksLikeFormula(text) ? "'" + text : text;
}
