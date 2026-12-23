using System.Globalization;
using System.Reflection;
using SkiaSharp;

namespace ToolsInventory.Infrastructure.Export;

/// <summary>
/// Draws a table on A4 pages with SkiaSharp (ADR 0003). Text wraps inside its column and is never cut; the
/// heading row is repeated on every page. Fonts are embedded, so the output does not depend on the server.
/// </summary>
public static class PdfTableWriter
{
    private const float Margin = 36;
    private const float FontSize = 8;
    private const float LineHeight = 10.5f;
    private const float CellPadding = 3;
    private const float LogoHeight = 32;
    private const float LogoMaximumWidth = 150;
    private const float FooterHeight = 18;

    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private static readonly SKColor Ink = new(0x21, 0x25, 0x29);
    private static readonly SKColor Line = new(0xCE, 0xD4, 0xDA);
    private static readonly SKColor HeadingFill = new(0xE9, 0xEC, 0xEF);

    public static void Write(TableDocument document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        document.EnsureHasColumns();

        using var regular = LoadTypeface("SourceSans3-Regular.ttf");
        using var bold = LoadTypeface("SourceSans3-Bold.ttf");
        using var font = NewFont(regular, FontSize);
        using var headingFont = NewFont(bold, FontSize);
        using var titleFont = NewFont(bold, 14);

        var (pageWidth, pageHeight) = document.Landscape ? (841.89f, 595.28f) : (595.28f, 841.89f);
        var widths = ColumnWidths(document.Columns, pageWidth - (2 * Margin));
        var details = document.Details
            .SelectMany(line => Wrap(line, font, pageWidth - (2 * Margin))).ToList();
        var firstTop = Margin + Math.Max(LogoHeight, 34) + 8 + (details.Count * LineHeight) + 8;
        var bottom = pageHeight - Margin - FooterHeight;

        var heading = Layout([.. document.Columns.Select(c => (object?)c.Header)], widths, headingFont);
        var nextTop = Margin + heading.Height;
        var rows = document.Rows.SelectMany(row => Split(Layout(row, widths, font), bottom - nextTop)).ToList();
        var pages = Paginate(rows, firstTop + heading.Height, nextTop, bottom);

        using var stream = new SKManagedWStream(output);
        // From the defaults: a new value would mean "JPEG at quality 0" for opaque images.
        var metadata = SKDocumentPdfMetadata.Default;
        metadata.Title = document.Title;
        metadata.Creator = document.AppName;
        metadata.Creation = DateTime.UtcNow;
        using var pdf = SKDocument.CreatePdf(stream, metadata);
        using var logo = document.Logo is null ? null : SKImage.FromEncodedData(document.Logo.Content.Span);
        using var ink = new SKPaint { Color = Ink, IsAntialias = true };
        using var line = new SKPaint { Color = Line, StrokeWidth = 0.5f, IsStroke = true };
        using var fill = new SKPaint { Color = HeadingFill };

        for (var p = 0; p < pages.Count; p++)
        {
            var canvas = pdf.BeginPage(pageWidth, pageHeight);
            var y = Margin;
            if (p == 0)
            {
                DrawTitle(canvas, document, logo, pageWidth, titleFont, font, details, ink);
                y = firstTop;
            }

            canvas.DrawRect(Margin, y, pageWidth - (2 * Margin), heading.Height, fill);
            DrawRow(canvas, heading, widths, y, headingFont, ink);
            y += heading.Height;
            foreach (var row in rows[pages[p]])
            {
                DrawRow(canvas, row, widths, y, font, ink);
                y += row.Height;
                canvas.DrawLine(Margin, y, pageWidth - Margin, y, line);
            }

            var baseline = pageHeight - Margin;
            canvas.DrawText(document.AppName, Margin, baseline, SKTextAlign.Left, font, ink);
            var number = string.Create(Italian, $"Pagina {p + 1} di {pages.Count}");
            canvas.DrawText(number, pageWidth - Margin, baseline, SKTextAlign.Right, font, ink);
            pdf.EndPage();
        }

        pdf.Close();
    }

    private static void DrawTitle(
        SKCanvas canvas, TableDocument document, SKImage? logo, float pageWidth, SKFont titleFont, SKFont font,
        List<string> details, SKPaint ink)
    {
        if (logo is not null)
        {
            var scale = Math.Min(LogoHeight / logo.Height, LogoMaximumWidth / logo.Width);
            var (width, height) = (logo.Width * scale, logo.Height * scale);
            canvas.DrawImage(
                logo,
                SKRect.Create(pageWidth - Margin - width, Margin, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        canvas.DrawText(document.AppName, Margin, Margin + 9, SKTextAlign.Left, font, ink);
        canvas.DrawText(document.Title, Margin, Margin + 27, SKTextAlign.Left, titleFont, ink);
        var y = Margin + Math.Max(LogoHeight, 34) + 8;
        foreach (var detail in details)
        {
            canvas.DrawText(detail, Margin, y + FontSize, SKTextAlign.Left, font, ink);
            y += LineHeight;
        }
    }

    private static void DrawRow(SKCanvas canvas, LaidOutRow row, float[] widths, float top, SKFont font, SKPaint ink)
    {
        var x = Margin;
        for (var c = 0; c < widths.Length; c++)
        {
            var y = top + CellPadding + FontSize;
            foreach (var text in row.Cells[c])
            {
                canvas.DrawText(text, x + CellPadding, y, SKTextAlign.Left, font, ink);
                y += LineHeight;
            }

            x += widths[c];
        }
    }

    internal static List<Range> Paginate(IReadOnlyList<LaidOutRow> rows, float firstTop, float nextTop, float bottom)
    {
        var pages = new List<Range>();
        var (start, y) = (0, firstTop);
        for (var i = 0; i < rows.Count; i++)
        {
            // The first page is shorter: a row that does not fit there may fit on the next.
            if (y + rows[i].Height > bottom && (i > start || pages.Count == 0))
            {
                pages.Add(start..i);
                (start, y) = (i, nextTop);
            }

            y += rows[i].Height;
        }

        pages.Add(start..rows.Count);
        return pages;
    }

    private static LaidOutRow Layout(IReadOnlyList<object?> values, float[] widths, SKFont font)
    {
        var cells = new List<string>[widths.Length];
        var lines = 1;
        for (var c = 0; c < widths.Length; c++)
        {
            cells[c] = Wrap(Format(values[c]), font, widths[c] - (2 * CellPadding));
            lines = Math.Max(lines, cells[c].Count);
        }

        return new LaidOutRow(cells, HeightOf(lines));
    }

    /// <summary>Breaks a row into pieces no taller than a page. The common row comes back as it is.</summary>
    internal static IEnumerable<LaidOutRow> Split(LaidOutRow row, float available)
    {
        if (row.Height <= available)
        {
            return [row];
        }

        var perPage = Math.Max(1, (int)((available - (2 * CellPadding)) / LineHeight));
        var lines = row.Cells.Max(c => c.Count);
        return Enumerable.Range(0, (lines + perPage - 1) / perPage).Select(piece =>
        {
            List<string>[] cells = [.. row.Cells.Select(c => c.Skip(piece * perPage).Take(perPage).ToList())];
            return new LaidOutRow(cells, HeightOf(cells.Max(c => c.Count)));
        });
    }

    internal static float HeightOf(int lines) => (lines * LineHeight) + (2 * CellPadding);

    private static List<string> Wrap(string text, SKFont font, float width)
    {
        if (font.MeasureText(text) <= width)
        {
            return [text];
        }

        var lines = new List<string>();
        var current = "";
        foreach (var word in text.Split(' '))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (font.MeasureText(candidate) <= width)
            {
                current = candidate;
                continue;
            }

            if (current.Length > 0)
            {
                lines.Add(current);
            }

            // A single word wider than the column is broken, never cut.
            var rest = word;
            while (rest.Length > 1 && font.MeasureText(rest) > width)
            {
                var length = Math.Clamp(font.BreakText(rest, width), 1, rest.Length);
                if (char.IsHighSurrogate(rest[length - 1]))
                {
                    length = length > 1 ? length - 1 : 2;
                }

                lines.Add(rest[..length]);
                rest = rest[length..];
            }

            current = rest;
        }

        if (current.Length > 0)
        {
            lines.Add(current);
        }

        return lines;
    }

    private static string Format(object? value) => value switch
    {
        null => "",
        DateOnly date => date.ToString("dd/MM/yyyy", Italian),
        IFormattable number => number.ToString(null, Italian),
        _ => value.ToString()!.ReplaceLineEndings(" "),
    };

    private static float[] ColumnWidths(IReadOnlyList<TableColumn> columns, float available)
    {
        var total = columns.Sum(c => c.Width);
        return [.. columns.Select(c => (float)(c.Width / total * available))];
    }

    private static SKFont NewFont(SKTypeface typeface, float size) =>
        new(typeface, size) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None };

    private static SKTypeface LoadTypeface(string fileName)
    {
        var name = $"ToolsInventory.Infrastructure.Export.Fonts.{fileName}";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded font {fileName} is missing.");
        return SKTypeface.FromStream(stream)
            ?? throw new InvalidOperationException($"Embedded font {fileName} is not readable.");
    }

    internal sealed record LaidOutRow(List<string>[] Cells, float Height);
}
