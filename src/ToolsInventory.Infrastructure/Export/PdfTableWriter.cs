using System.Globalization;
using SkiaSharp;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Infrastructure.Export;

/// <summary>
/// Draws tables on A4 pages with SkiaSharp (ADR 0003). Text wraps inside its column and is never cut; dates, numbers and
/// codes stay whole, and the other columns make room for them. The heading row is repeated on every page. Fonts are
/// embedded, so the output does not depend on the server.
/// </summary>
public static class PdfTableWriter
{
    private const float Margin = 36;
    private const float FontSize = 8;
    private const float LineHeight = 10.5f;
    private const float CellPadding = 3;
    private const float LogoHeight = 32;
    private const float LogoMaximumWidth = 150;

    private const float SectionGap = 16;
    private const float NameHeight = 20;

    /// <summary>A longer text with a digit inside is the name of a file, not a code: it may continue on the next line.</summary>
    private const int CodeMaximumLength = 20;

    /// <summary>No single column takes more than this share of the page for a word of its own.</summary>
    private const float WidestWord = 0.3f;

    /// <summary>With many columns the text becomes smaller: down to the first so that words stay whole, to the second only for codes.</summary>
    private const float SmallerForWords = 0.75f;
    private const float SmallerForCodes = 0.5f;
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public static async Task WriteAsync(TableDocument document, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        await DrawAsync(document, (size, pages) =>
        {
            using var stream = new SKManagedWStream(output);
            // From the defaults: a new value would mean "JPEG at quality 0" for opaque images.
            var metadata = SKDocumentPdfMetadata.Default;
            metadata.Title = document.Title;
            metadata.Creator = document.Look.AppName;
            metadata.Creation = DateTime.UtcNow;
            using var pdf = SKDocument.CreatePdf(stream, metadata);
            foreach (var draw in pages)
            {
                draw(pdf.BeginPage(size.Width, size.Height));
                pdf.EndPage();
            }

            pdf.Close();
        }, cancellationToken);
    }

    /// <summary>
    /// Only the header is read here. The size is checked again as this library sees it, before it takes the memory for the whole image:
    /// a file made on purpose could tell two different ones.
    /// </summary>
    internal static SKImage? ReadLogo(LogoImage? logo)
    {
        if (logo is null)
        {
            return null;
        }

        using var data = SKData.CreateCopy(logo.Content.Span);
        using var codec = SKCodec.Create(data);
        return codec?.Info is { Width: <= LogoImage.MaximumSide, Height: <= LogoImage.MaximumSide } ? SKImage.FromEncodedData(data) : null;
    }

    /// <summary>Gives the size of the pages and what draws each of them, that is valid only during the call.</summary>
    internal static async Task DrawAsync(TableDocument document, Action<SKSize, IReadOnlyList<Action<SKCanvas>>> onto, CancellationToken cancellationToken)
    {
        using var pen = new Pen(document.Look);

        var (pageWidth, pageHeight) = document.Landscape ? (841.89f, 595.28f) : (595.28f, 841.89f);
        var available = pageWidth - (2 * Margin);
        using var logo = ReadLogo(document.Logo);
        var logoScale = logo is null ? 0 : Math.Min(LogoHeight / logo.Height, LogoMaximumWidth / logo.Width);
        var besideLogo = available - (logo is null ? 0 : (logo.Width * logoScale) + 12);
        var company = Wrap(document.Look.CompanyName is { } name ? $"{document.Look.AppName} - {name}" : document.Look.AppName, pen.Text, besideLogo);
        var title = Wrap(document.Title, pen.Title, besideLogo);
        // On the right there is the number of the page, and nobody knows yet how many there are.
        var footer = Wrap(document.Footer ?? document.Look.AppName, pen.Text, available - pen.Text.MeasureText("Pagina 9999 di 9999") - 12);
        var bottom = pageHeight - Margin - 7.5f - (footer.Count * LineHeight);
        var details = new[] { document.Header }.OfType<string>().Concat(document.Details).SelectMany(line => Wrap(line, pen.Text, available)).ToList();
        var titleTop = Margin + ((company.Count - 1) * LineHeight) + 27;
        var detailsTop = Math.Max(Margin + LogoHeight, titleTop - 11 + (title.Count * 17)) + 8;

        var pages = await LayOutAsync(document, available, detailsTop + (details.Count * LineHeight) + 8, bottom, pen, cancellationToken);

        onto(new SKSize(pageWidth, pageHeight), [.. pages.Select((_, p) => (Action<SKCanvas>)(canvas => DrawPage(canvas, p)))]);

        void DrawPage(SKCanvas canvas, int p)
        {
            if (p == 0)
            {
                DrawTitle(canvas, logo, logoScale, pageWidth, company, title, titleTop, details, detailsTop, pen);
            }

            foreach (var draw in pages[p])
            {
                draw(canvas);
            }

            var baseline = pageHeight - Margin;
            var number = string.Create(Italian, $"Pagina {p + 1} di {pages.Count}");
            for (var i = 0; i < footer.Count; i++)
            {
                canvas.DrawText(footer[i], Margin, baseline - ((footer.Count - 1 - i) * LineHeight), SKTextAlign.Left, pen.Text, pen.Ink);
            }

            canvas.DrawText(number, pageWidth - Margin, baseline, SKTextAlign.Right, pen.Text, pen.Ink);
        }
    }

    /// <summary>Decides what goes on each page before drawing, because every page says how many there are.</summary>
    private static async Task<List<List<Action<SKCanvas>>>> LayOutAsync(
        TableDocument document, float available, float top, float bottom, Pen pen, CancellationToken cancellationToken)
    {
        var pages = new List<List<Action<SKCanvas>>> { new() };
        var y = top;
        foreach (var section in document.Sections)
        {
            var (heading, whole, widths, scale) = Arrange(section.Columns, await section.Rows.ToListAsync(cancellationToken), available, pen);
            var rows = whole.SelectMany(row => Split(row, ((bottom - Margin) / scale) - heading.Height)).ToList();

            if (rows.Count == 0)
            {
                rows.Add(Layout(["Nessun dato", .. new object?[widths.Length - 1]], widths, pen.Text));
            }

            // The name of a part is never left alone at the end of a page.
            var name = section.ShowsName ? NameHeight : 0;
            if (y > top && y + name + (scale * (heading.Height + rows[0].Height)) > bottom)
            {
                pages.Add([]);
                y = Margin;
            }

            if (section.ShowsName)
            {
                var baseline = y + 12;
                pages[^1].Add(canvas => canvas.DrawText(section.Name, Margin, baseline, SKTextAlign.Left, pen.Section, pen.Accent));
                y += name;
            }

            var first = true;
            foreach (var range in Paginate(rows, (y / scale) + heading.Height, (Margin / scale) + heading.Height, bottom / scale))
            {
                if (!first)
                {
                    pages.Add([]);
                    y = Margin;
                }

                first = false;
                var (from, start) = (range, y);
                pages[^1].Add(canvas =>
                {
                    canvas.Save();
                    canvas.Scale(scale, scale, Margin, start);
                    DrawTable(canvas, heading, rows, from, widths, start, available / scale, pen);
                    canvas.Restore();
                });
                y += scale * (heading.Height + rows[range].Sum(r => r.Height));
            }

            y += SectionGap;
        }

        return pages;
    }

    /// <summary>The lines of every cell. The table is laid out in its own size, and made smaller only when it is drawn.</summary>
    internal static LaidOutTable Arrange(IReadOnlyList<TableColumn> columns, IReadOnlyList<IReadOnlyList<object?>> values, float available, Pen pen)
    {
        var needs = columns.Select((column, c) => NeedOf(column, values.Select(v => v[c]), available, pen)).ToList();
        var scale = ScaleOf(needs, available);
        var widths = Share([.. columns.Select(c => c.Width)], needs, available / scale);
        return new LaidOutTable(Layout([.. columns.Select(c => (object?)c.Header)], widths, pen.Heading), [.. values.Select(row => Layout(row, widths, pen.Text))], widths, scale);
    }

    private static void DrawTable(
        SKCanvas canvas, LaidOutRow heading, List<LaidOutRow> rows, Range range, float[] widths, float y, float available, Pen pen)
    {
        canvas.DrawRect(Margin, y, available, heading.Height, pen.Fill);
        DrawRow(canvas, heading, widths, y, pen.Heading, pen.OnFill, pen);
        y += heading.Height;
        foreach (var row in rows[range])
        {
            DrawRow(canvas, row, widths, y, pen.Text, pen.Ink, pen);
            y += row.Height;
            canvas.DrawLine(Margin, y, Margin + available, y, pen.Line);
        }
    }

    private static void DrawTitle(
        SKCanvas canvas, SKImage? logo, float logoScale, float pageWidth, List<string> company, List<string> title, float titleTop, List<string> details,
        float detailsTop, Pen pen)
    {
        if (logo is not null)
        {
            var (width, height) = (logo.Width * logoScale, logo.Height * logoScale);
            canvas.DrawImage(
                logo,
                SKRect.Create(pageWidth - Margin - width, Margin, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        for (var i = 0; i < company.Count; i++)
        {
            canvas.DrawText(company[i], Margin, Margin + 9 + (i * LineHeight), SKTextAlign.Left, pen.Text, pen.Ink);
        }

        for (var i = 0; i < title.Count; i++)
        {
            canvas.DrawText(title[i], Margin, titleTop + (i * 17), SKTextAlign.Left, pen.Title, pen.Accent);
        }

        for (var i = 0; i < details.Count; i++)
        {
            canvas.DrawText(details[i], Margin, detailsTop + FontSize + (i * LineHeight), SKTextAlign.Left, pen.Text, pen.Ink);
        }
    }

    private static void DrawRow(SKCanvas canvas, LaidOutRow row, float[] widths, float top, SKFont font, SKPaint ink, Pen pen)
    {
        var x = Margin;
        for (var c = 0; c < widths.Length; c++)
        {
            var y = top + CellPadding + FontSize;
            var tone = row.Tones?[c];
            foreach (var text in row.Cells[c])
            {
                canvas.DrawText(text, x + CellPadding, y, SKTextAlign.Left, tone is null ? font : pen.Heading, tone is null ? ink : pen.Of(tone.Value));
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
        var tones = new Tone?[widths.Length];
        var lines = 1;
        for (var c = 0; c < widths.Length; c++)
        {
            tones[c] = (values[c] as ToneText)?.Tone;
            cells[c] = Wrap(Format(values[c]), font, widths[c] - (2 * CellPadding));
            lines = Math.Max(lines, cells[c].Count);
        }

        return new LaidOutRow(cells, HeightOf(lines), tones);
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
            return new LaidOutRow(cells, HeightOf(cells.Max(c => c.Count)), row.Tones);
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
        ToneText tone => tone.Text,
        IFormattable number => number.ToString(null, Italian),
        // The fonts have no sign for a tab, nor for the technical diameter: the letter that looks like it is what people type.
        _ => value.ToString()!.ReplaceLineEndings(" ").Replace('\t', ' ').Replace('\u2300', '\u00D8'),
    };

    /// <param name="Codes">Room for the widest date, number or code: less would break it in two.</param>
    /// <param name="Words">Room for the widest word too, the ones of the heading included.</param>
    internal sealed record ColumnNeed(float Codes, float Words);

    private static ColumnNeed NeedOf(TableColumn column, IEnumerable<object?> values, float available, Pen pen)
    {
        var (codes, words) = (0f, Widest(column.Header.Split(' '), pen.Heading));
        foreach (var value in values)
        {
            var font = value is ToneText ? pen.Heading : pen.Text;
            var text = Format(value);
            string[] parts = column.IsWhole || column.Kind != ColumnKind.Text ? [text] : text.Split(' ');
            codes = Math.Max(codes, Widest(parts.Where(p => column.IsWhole || (p.Length <= CodeMaximumLength && p.Any(char.IsAsciiDigit))), font));
            words = Math.Max(words, Widest(parts.Where(p => p.Length <= CodeMaximumLength), font));
        }

        var most = WidestWord * available;
        return new ColumnNeed(Padded(codes), Padded(Math.Max(codes, words)));

        // Half a point more: a sum of widths is never exact.
        float Padded(float width) => Math.Min(width + (2 * CellPadding) + 0.5f, most);

        static float Widest(IEnumerable<string> parts, SKFont font) => parts.Select(p => font.MeasureText(p)).DefaultIfEmpty().Max();
    }

    /// <summary>1 when everything fits, as in the documents of the program. Less when many columns have been chosen.</summary>
    internal static float ScaleOf(IReadOnlyList<ColumnNeed> needs, float available)
    {
        var (codes, words) = (available / needs.Sum(n => n.Codes), available / needs.Sum(n => n.Words));
        return Math.Max(SmallerForCodes, Math.Min(1, Math.Max(words, Math.Min(codes, SmallerForWords))));
    }

    /// <summary>Shares the page in the wanted proportions, but no column gets less than it needs: the others give it their room.</summary>
    internal static float[] Share(IReadOnlyList<double> wanted, IReadOnlyList<ColumnNeed> needs, float available)
    {
        // When not even the words fit, the codes come first and the words share what is left.
        var (codes, words) = (needs.Sum(n => n.Codes), needs.Sum(n => n.Words));
        var part = words <= available ? 1 : codes >= available ? 0 : (available - codes) / (words - codes);
        float[] least = [.. needs.Select(n => n.Codes + (part * (n.Words - n.Codes)))];
        if (words > available)
        {
            var fit = Math.Min(1, available / codes);
            return [.. least.Select(l => l * fit)];
        }

        var needy = new HashSet<int>();
        while (true)
        {
            var room = available - needy.Sum(c => least[c]);
            var total = Enumerable.Range(0, wanted.Count).Where(c => !needy.Contains(c)).Sum(c => wanted[c]);
            float[] widths = [.. wanted.Select((w, c) => needy.Contains(c) ? least[c] : (float)(w / total * room))];
            var found = Enumerable.Range(0, wanted.Count).Where(c => !needy.Contains(c) && widths[c] < least[c]).ToList();
            if (found.Count == 0)
            {
                return widths;
            }

            needy.UnionWith(found);
        }
    }

    private static SKFont NewFont(SKTypeface typeface, float size) =>
        new(typeface, size) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None };

    private static SKTypeface LoadTypeface(string fileName)
    {
        using var stream = EmbeddedFonts.Open(fileName)
            ?? throw new InvalidOperationException($"Embedded font {fileName} is missing.");
        return SKTypeface.FromStream(stream)
            ?? throw new InvalidOperationException($"Embedded font {fileName} is not readable.");
    }

    internal sealed record LaidOutRow(List<string>[] Cells, float Height, Tone?[]? Tones = null);

    internal sealed record LaidOutTable(LaidOutRow Heading, IReadOnlyList<LaidOutRow> Rows, float[] Widths, float Scale);

    /// <summary>Fonts and colours of a document. The light theme, because it is made to be printed.</summary>
    internal sealed class Pen : IDisposable
    {
        private readonly SKTypeface _regular;
        private readonly SKTypeface _bold;
        private readonly SKPaint[] _tones; // In the order of Tone.

        public Pen(AppearanceValues look)
        {
            ArgumentNullException.ThrowIfNull(look);
            var family = look.Font == FontChoice.PlexSans ? "IBMPlexSans" : "SourceSans3";
            (_regular, _bold) = (LoadTypeface($"{family}-Regular.ttf"), LoadTypeface($"{family}-Bold.ttf"));
            (Text, Heading, Section, Title) = (NewFont(_regular, FontSize), NewFont(_bold, FontSize), NewFont(_bold, 11), NewFont(_bold, 14));
            var palette = look.LightPalette();
            _tones = [.. new[] { palette.Neutral, palette.Good, palette.Warning, palette.Danger }.Select(Solid)];
            (Ink, Accent, Fill, OnFill) = (Solid(palette.Text), Solid(palette.Link), Solid(palette.PrimarySubtle), Solid(palette.OnPrimarySubtle));
            Line = new() { Color = ColorOf(palette.Border), StrokeWidth = 0.5f, IsStroke = true };
        }

        public SKFont Text { get; }
        public SKFont Heading { get; }
        public SKFont Section { get; }
        public SKFont Title { get; }
        public SKPaint Ink { get; }
        public SKPaint Accent { get; }
        public SKPaint Fill { get; }
        public SKPaint OnFill { get; }
        public SKPaint Line { get; }

        public SKPaint Of(Tone tone) => _tones[tone - Tone.Neutral];

        public void Dispose()
        {
            foreach (var item in (IDisposable[])[Text, Heading, Section, Title, Ink, Accent, Fill, OnFill, Line, .. _tones, _regular, _bold])
            {
                item.Dispose();
            }
        }

        private static SKPaint Solid(RgbColor color) => new() { Color = ColorOf(color), IsAntialias = true };

        private static SKColor ColorOf(RgbColor color) => new(color.R, color.G, color.B);
    }
}
