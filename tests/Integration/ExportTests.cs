using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using ToolsInventory.Infrastructure.Export;
using Xunit;

namespace ToolsInventory.Tests.Integration;

public class ExportTests
{
    private static readonly byte[] Logo = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "logo-placeholder.png"));

    [Fact]
    [Trait("Req", "FR-041")]
    public void Xlsx_is_valid_and_keeps_values_and_types()
    {
        using var stream = new MemoryStream();
        XlsxTableWriter.Write(Sample(250), stream);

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
    public void Text_that_looks_like_a_formula_stays_text(string text)
    {
        using var stream = new MemoryStream();
        XlsxTableWriter.Write(Sample([[text, "", null, null]]), stream);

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
    public void Characters_not_allowed_in_xml_do_not_break_the_file()
    {
        using var stream = new MemoryStream();
        XlsxTableWriter.Write(Sample([["a\u0001b\uD83D\uDE00", "", null, null]]), stream);

        using var package = SpreadsheetDocument.Open(stream, false);
        var row = package.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<Row>().Last();
        Assert.Equal("ab\uD83D\uDE00", row.Elements<Cell>().First().InnerText);
    }

    [Theory]
    [Trait("Req", "FR-041")]
    [InlineData(true)]
    [InlineData(false)]
    public void Pdf_has_the_expected_pages_and_embedded_fonts(bool landscape)
    {
        using var stream = new MemoryStream();
        PdfTableWriter.Write(Sample(200, landscape), stream);

        var text = Encoding.Latin1.GetString(stream.ToArray());
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        Assert.InRange(text.Split("/Type /Page\n").Length - 1, 4, 12);
        Assert.Contains("/FontFile2", text, StringComparison.Ordinal);
        Assert.Contains("/ToUnicode", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    public void Pdf_accepts_words_wider_than_their_column()
    {
        using var stream = new MemoryStream();
        PdfTableWriter.Write(Sample([[new string('W', 400), string.Concat(Enumerable.Repeat("\uD83D\uDE00", 90)), null, null]]), stream);
        Assert.True(stream.Length > 0);
    }

    [Fact]
    [Trait("Req", "SEC-09")]
    public void Only_real_png_and_jpeg_logos_are_accepted()
    {
        var png = LogoImage.TryRead(Logo);
        Assert.Equal((LogoFormat.Png, 480, 160), (png!.Format, png.Width, png.Height));

        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 17, 8, 0, 50, 0, 100, 3, 0, 0, 0];
        var read = LogoImage.TryRead(jpeg);
        Assert.Equal((LogoFormat.Jpeg, 100, 50), (read!.Format, read.Width, read.Height));

        Assert.Null(LogoImage.TryRead("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()));
        Assert.Null(LogoImage.TryRead([]));
        Assert.Null(LogoImage.TryRead(Logo[..20]));
        Assert.Null(LogoImage.TryRead(new byte[LogoImage.MaximumBytes + 1]));
        var huge = (byte[])Logo.Clone();
        huge[16] = 1;
        Assert.Null(LogoImage.TryRead(huge));
    }

    private static TableDocument Sample(int rows, bool landscape = true) => Sample(
        Enumerable.Range(1, rows).Select(i => (IReadOnlyList<object?>)
            [$"STR-{i:00000}", $"Calibro a corsoio n. {i}, àèìòù €", new DateOnly(2027, 1, 1).AddDays(i), 12]),
        landscape);

    private static TableDocument Sample(IEnumerable<IReadOnlyList<object?>> rows, bool landscape = true) => new()
    {
        AppName = "Tools Inventory",
        Title = "Elenco strumenti",
        Details = ["15/03/2027, Gestore Di Prova", "Filtri: nessuno"],
        Columns =
        [
            new("Codice", ColumnKind.Text, 14), new("Descrizione", ColumnKind.Text, 40),
            new("Scadenza", ColumnKind.Date, 12), new("Intervallo", ColumnKind.Number, 10),
        ],
        Rows = rows,
        Logo = LogoImage.TryRead(Logo),
        Landscape = landscape,
    };
}
