using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;
using ToolsInventory.Application.Export;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Infrastructure.Export;
using Xunit;

namespace ToolsInventory.Tests.Integration;

public class ExportTests
{
    private static readonly byte[] Logo = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "logo-placeholder.png"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-041")]
    public async Task Xlsx_is_valid_and_keeps_values_and_types()
    {
        using var stream = new MemoryStream();
        await new TableWriter().WriteAsync(Sample(250), ExportFormat.Xlsx, stream, Token);

        using var package = SpreadsheetDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(package, TestContext.Current.CancellationToken)
            .Select(e => $"{e.Path?.XPath}: {e.Description}"));
        var part = package.WorkbookPart!.WorksheetParts.Single();
        Assert.Single(part.DrawingsPart!.ImageParts);
        var rows = part.Worksheet!.Descendants<Row>().ToList();
        var first = rows[^250].Elements<Cell>().ToList();
        Assert.Equal("STR-00001", first[0].InnerText);
        Assert.Equal(CellValues.InlineString, first[0].DataType!.Value);
        Assert.Null(first[2].DataType);
        Assert.Equal(new DateOnly(2027, 1, 2).ToDateTime(default).ToOADate().ToString(CultureInfo.InvariantCulture), first[2].CellValue!.Text);
        Assert.Equal("12", first[3].CellValue!.Text);
    }

    [Theory]
    [Trait("Req", "SEC-08")]
    [InlineData("=1+1")]
    [InlineData("+39")]
    [InlineData("-5")]
    [InlineData("@SUM(A1)")]
    [InlineData("\t=1+1")]
    public async Task Text_that_looks_like_a_formula_stays_text(string text)
    {
        using var stream = new MemoryStream();
        await new TableWriter().WriteAsync(Sample([[text, "", null, null]]), ExportFormat.Xlsx, stream, Token);

        using var package = SpreadsheetDocument.Open(stream, false);
        var cell = package.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<Row>().Last().Elements<Cell>().First();
        var format = package.WorkbookPart.WorkbookStylesPart!.Stylesheet!.CellFormats!.Elements<CellFormat>().ElementAt((int)cell.StyleIndex!.Value);
        Assert.Equal(CellValues.InlineString, cell.DataType!.Value);
        Assert.Null(cell.CellFormula);
        Assert.Equal(text, cell.InnerText);
        Assert.True(format.QuotePrefix!.Value);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    public async Task Characters_not_allowed_in_xml_do_not_break_the_file()
    {
        using var stream = new MemoryStream();
        await new TableWriter().WriteAsync(Sample([["a\u0001b\uD83D\uDE00", "", null, null]]), ExportFormat.Xlsx, stream, Token);

        using var package = SpreadsheetDocument.Open(stream, false);
        var row = package.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<Row>().Last();
        Assert.Equal("ab\uD83D\uDE00", row.Elements<Cell>().First().InnerText);
    }

    [Theory]
    [Trait("Req", "FR-041")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pdf_has_the_expected_pages_and_embedded_fonts(bool landscape)
    {
        using var stream = new MemoryStream();
        await new TableWriter().WriteAsync(Sample(200, landscape), ExportFormat.Pdf, stream, Token);

        var text = Encoding.Latin1.GetString(stream.ToArray());
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        Assert.InRange(text.Split("/Type /Page\n").Length - 1, 4, 12);
        Assert.Contains("/FontFile2", text, StringComparison.Ordinal);
        Assert.Contains("/ToUnicode", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    public async Task Pdf_accepts_words_wider_than_their_column()
    {
        using var stream = new MemoryStream();
        await new TableWriter().WriteAsync(Sample([[new string('W', 400), string.Concat(Enumerable.Repeat("\uD83D\uDE00", 90)), null, null]]), ExportFormat.Pdf, stream, Token);
        Assert.True(stream.Length > 0);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    public void Pdf_rows_taller_than_a_page_continue_without_losing_text()
    {
        const float available = 400;
        List<string>[] cells = [["breve"], [.. Enumerable.Range(1, 205).Select(i => $"riga {i}")]];
        var row = new PdfTableWriter.LaidOutRow(cells, PdfTableWriter.HeightOf(205));

        var pieces = PdfTableWriter.Split(row, available).ToList();
        var pages = PdfTableWriter.Paginate(pieces, firstTop: 500, nextTop: 100, bottom: 100 + available);

        Assert.True(pieces.Count > 1);
        Assert.All(pieces, piece => Assert.InRange(piece.Height, 1, available));
        Assert.Equal(cells[1], pieces.SelectMany(piece => piece.Cells[1]));
        Assert.Equal(cells[0], pieces.SelectMany(piece => piece.Cells[0]));
        Assert.Equal(pieces, pages.SelectMany(page => pieces[page]));
        // Nothing fits on the first page here, so it stays empty instead of overflowing.
        Assert.Equal(0..0, pages[0]);
        Assert.All(pages.Skip(1), page => Assert.InRange(pieces[page].Sum(piece => piece.Height), 1, available));
    }

    [Fact]
    [Trait("Req", "FR-040")]
    public async Task Pdf_keeps_an_opaque_logo_lossless()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(64, 32, SKColorType.Rgba8888, SKAlphaType.Opaque));
        bitmap.Erase(new SKColor(200, 30, 60));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new MemoryStream();

        await new TableWriter().WriteAsync(Sample([["x", "y", null, null]], logo: LogoImage.TryRead(png.ToArray())), ExportFormat.Pdf, stream, Token);

        var text = Encoding.Latin1.GetString(stream.ToArray());
        Assert.Contains("/Subtype /Image", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/DCTDecode", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-08")]
    public async Task Invalid_characters_titles_and_headings_cannot_hide_a_formula()
    {
        using var stream = new MemoryStream();
        var document = Sample([["\u0001=1+1", "", null, null]], title: "=titolo", heading: "+colonna");
        await new TableWriter().WriteAsync(document, ExportFormat.Xlsx, stream, Token);

        using var package = SpreadsheetDocument.Open(stream, false);
        var formats = package.WorkbookPart!.WorkbookStylesPart!.Stylesheet!.CellFormats!.Elements<CellFormat>().ToList();
        var cells = package.WorkbookPart.WorksheetParts.Single().Worksheet!.Descendants<Cell>()
            .Where(c => c.InnerText is "=1+1" or "=titolo" or "+colonna").ToList();
        Assert.Equal(3, cells.Count);
        Assert.All(cells, c => Assert.True(formats[(int)c.StyleIndex!.Value].QuotePrefix?.Value));
    }

    [Fact]
    [Trait("Req", "FR-041")]
    public async Task What_the_formats_cannot_hold_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => new TableWriter().WriteAsync(Sample([[new string('x', 32_768), "", null, null]]), ExportFormat.Xlsx, new MemoryStream(), Token));
        var empty = new TableDocument { Look = new(), Title = "x", Details = [], Sections = [new() { Name = "x", Columns = [], Rows = AsyncEnumerable.Empty<IReadOnlyList<object?>>() }] };
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            await Assert.ThrowsAsync<ArgumentException>(() => new TableWriter().WriteAsync(empty, format, new MemoryStream(), Token));
        }
    }

    private static TableDocument Sample(int rows, bool landscape = true) => Sample(
        Enumerable.Range(1, rows).Select(i => (IReadOnlyList<object?>)
            [$"STR-{i:00000}", $"Calibro a corsoio n. {i}, àèìòù €", new DateOnly(2027, 1, 1).AddDays(i), 12]),
        landscape);

    private static TableDocument Sample(
        IEnumerable<IReadOnlyList<object?>> rows, bool landscape = true, string title = "Elenco strumenti", string heading = "Codice",
        LogoImage? logo = null) => new()
        {
            Look = new AppearanceValues(),
            Title = title,
            Details = ["15/03/2027, Gestore Di Prova", "Filtri: nessuno"],
            Sections =
            [
                new()
                {
                    Name = "Elenco",
                    Columns =
                    [
                        new(heading, ColumnKind.Text, 14), new("Descrizione", ColumnKind.Text, 40),
                        new("Scadenza", ColumnKind.Date, 12), new("Intervallo", ColumnKind.Number, 10),
                    ],
                    Rows = rows.ToAsyncEnumerable(),
                },
            ],
            Logo = logo ?? LogoImage.TryRead(Logo),
            Landscape = landscape,
        };
}
