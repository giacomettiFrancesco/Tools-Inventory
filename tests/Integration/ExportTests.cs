using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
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
    [Trait("Req", "FR-041")]
    public void Pdf_columns_give_their_room_to_the_ones_that_need_it()
    {
        // Half of the page is wanted by the notes, and the date does not fit in its own share.
        PdfTableWriter.ColumnNeed[] needs = [new(50, 50), new(0, 20), new(10, 30)];
        Assert.Equal([50, 100, 50], PdfTableWriter.Share([10, 60, 30], needs, 200).Select(w => MathF.Round(w)));
        Assert.Equal([50, 60, 90], PdfTableWriter.Share([50, 60, 90], needs, 200).Select(w => MathF.Round(w))); // Nobody needs anything.

        // Too many columns: smaller, down to a limit, and then the codes come before the words.
        Assert.Equal(1, PdfTableWriter.ScaleOf(needs, 100));
        Assert.Equal(0.9f, PdfTableWriter.ScaleOf(needs, 90), 0.001);
        Assert.Equal(0.75f, PdfTableWriter.ScaleOf(needs, 60), 0.001);
        Assert.Equal(0.5f, PdfTableWriter.ScaleOf(needs, 10));
        Assert.Equal([50, 10, 20], PdfTableWriter.Share([10, 60, 30], needs, 80).Select(w => MathF.Round(w)));
    }

    [Theory]
    [Trait("Req", "FR-041")]
    [InlineData(FieldCatalog.Department, FilterOperator.AnyOf, "Reparto: Collaudo", "1")]
    [InlineData(FieldCatalog.Status, FilterOperator.AnyOf, "Stato: Scaduto, In scadenza o Valido", "Expired", "DueSoon", "Valid")]
    [InlineData(FieldCatalog.Status, FilterOperator.AnyOf, "Stato: Scaduto o Valido", "Expired", "Valid")]
    [InlineData(FieldCatalog.Status, FilterOperator.NoneOf, "Stato: qualsiasi tranne Scaduto e Valido", "Expired", "Valid")]
    [InlineData(FieldCatalog.Department, FilterOperator.AnyOf, "Reparto: voce 9 non più esistente", "9")]
    [InlineData(FieldCatalog.Responsible, FilterOperator.Empty, "Responsabile: Nessuno")]
    [InlineData(FieldCatalog.Notes, FilterOperator.Empty, "Note: campo vuoto")]
    [InlineData(FieldCatalog.Notes, FilterOperator.NotEmpty, "Note: campo compilato")]
    [InlineData(FieldCatalog.Search, FilterOperator.Contains, "Ricerca libera: \"calibro\"", "calibro")]
    [InlineData(FieldCatalog.Code, FilterOperator.Contains, "Codice: contiene \"CAL\"", "CAL")]
    [InlineData(FieldCatalog.Code, FilterOperator.StartsWith, "Codice: inizia con \"CAL\"", "CAL")]
    [InlineData(FieldCatalog.Code, FilterOperator.Is, "Codice: \"CAL-1\"", "CAL-1")]
    [InlineData(FieldCatalog.Code, FilterOperator.IsNot, "Codice: diverso da \"CAL-1\"", "CAL-1")]
    [InlineData(FieldCatalog.DueDate, FilterOperator.Before, "Prossima scadenza: prima del 01/02/2027", "2027-02-01")]
    [InlineData(FieldCatalog.DueDate, FilterOperator.After, "Prossima scadenza: dopo il 01/02/2027", "2027-02-01")]
    [InlineData(FieldCatalog.DueDate, FilterOperator.Between, "Prossima scadenza: dal 01/02/2027 al 28/02/2027", "2027-02-01", "2027-02-28")]
    [InlineData(FieldCatalog.DueDate, FilterOperator.NextDays, "Prossima scadenza: nei prossimi 30 giorni", "30")]
    [InlineData(FieldCatalog.DueDate, FilterOperator.NextDays, "Prossima scadenza: oggi o domani", "1")]
    [InlineData(FieldCatalog.DueDate, FilterOperator.LastDays, "Prossima scadenza: negli ultimi 7 giorni", "7")]
    [InlineData(FieldCatalog.Interval, FilterOperator.Is, "Intervallo (mesi): 12", "12")]
    [InlineData(FieldCatalog.Interval, FilterOperator.Greater, "Intervallo (mesi): più di 12", "12")]
    [InlineData(FieldCatalog.Interval, FilterOperator.Less, "Intervallo (mesi): meno di 12", "12")]
    [InlineData(FieldCatalog.Interval, FilterOperator.Between, "Intervallo (mesi): da 6 a 12", "6", "12")]
    public void Filters_are_written_as_people_say_them(string field, FilterOperator filter, string expected, params string[] values)
    {
        var choices = new Dictionary<string, IReadOnlyList<ChoiceOption>>
        {
            [FieldCatalog.Department] = [new("1", "Collaudo")],
            [FieldCatalog.Status] = [new("Valid", "Valido"), new("Expired", "Scaduto"), new("DueSoon", "In scadenza")],
        };
        Assert.Equal(expected, ExportWords.Describe([new FilterCondition(field, filter, values)], choices));
    }

    /// <summary>The instructions that make the PDF draw here on a picture: nothing on the server can open a PDF.</summary>
    [Theory]
    [Trait("Req", "FR-040")]
    [Trait("Req", "FR-041")]
    [InlineData(true, FontChoice.SourceSans, "paper-landscape")]
    [InlineData(false, FontChoice.PlexSans, "paper-portrait")]
    public async Task Pdf_looks_like_its_reference(bool landscape, FontChoice font, string name)
    {
        var problems = new List<string?>();
        var pictures = await PicturesAsync(Look(landscape, font));
        Assert.Equal(2, pictures.Count); // The second page has the heading again, and no title.
        for (var p = 0; p < pictures.Count; p++)
        {
            using var picture = pictures[p];
            problems.Add(await References.CompareAsync($"{name}-{p + 1}", picture, References.AllowedOnPaper));
        }

        Assert.Empty(problems.OfType<string>());
    }

    [Fact]
    [Trait("Req", "FR-040")]
    public async Task A_change_of_the_paper_is_noticed()
    {
        var before = await PicturesAsync(Look(true, FontChoice.SourceSans));
        foreach (var other in (TableDocument[])[Look(true, FontChoice.PlexSans), Look(true, FontChoice.SourceSans, primary: "#A0522D"), Look(true, FontChoice.SourceSans, details: 2)])
        {
            var different = References.Difference(before[0], (await PicturesAsync(other))[0]);
            Assert.True(different > References.AllowedOnPaper, $"Only {different:P2} is different.");
        }
    }

    private static async Task<IReadOnlyList<SKBitmap>> PicturesAsync(TableDocument document)
    {
        const float scale = 2;
        var pictures = new List<SKBitmap>();
        await PdfTableWriter.DrawAsync(document, (size, pages) =>
        {
            foreach (var draw in pages)
            {
                using var whole = new SKBitmap((int)(size.Width * scale), (int)(size.Height * scale), SKColorType.Rgba8888, SKAlphaType.Opaque);
                using var canvas = new SKCanvas(whole);
                canvas.Clear(SKColors.White);
                canvas.Scale(scale);
                draw(canvas);
                canvas.Flush();
                pictures.Add(References.Reduce(whole));
            }
        }, Token);
        return pictures;
    }

    private static TableDocument Look(bool landscape, FontChoice font, string primary = "#2F5D8C", int details = 1)
    {
        ToneText[] tones = [new("Valido", Tone.Good), new("In scadenza", Tone.Warning), new("Scaduto", Tone.Error), new("Dismesso", Tone.Neutral)];
        return new()
        {
            Look = new AppearanceValues { CompanyName = "Officine Esempio", Font = font, PrimaryColor = primary },
            Title = "Elenco strumenti",
            Details = [.. Enumerable.Repeat("15/03/2027, Gestore Di Prova. Filtri: nessuno", details)],
            Footer = "Documento di prova",
            Sections =
            [
                new()
                {
                    Name = "Elenco",
                    ShowsName = true,
                    Columns =
                    [
                        new("Codice", ColumnKind.Text, 14, IsWhole: true), new("Descrizione", ColumnKind.Text, 40), new("Stato", ColumnKind.Text, 14),
                        new("Scadenza", ColumnKind.Date, 12), new("Intervallo", ColumnKind.Number, 10),
                    ],
                    Rows = Enumerable.Range(1, landscape ? 40 : 60).Select(i => (IReadOnlyList<object?>)
                        [$"STR-{i:00000}", i % 5 == 0 ? string.Join(' ', Enumerable.Repeat("Calibro a corsoio con una descrizione lunga", 4)) : "Micrometro", tones[i % 4], new DateOnly(2027, 1, 1).AddDays(i), 12]).ToAsyncEnumerable(),
                },
            ],
            Logo = LogoImage.TryRead(Logo),
            Landscape = landscape,
        };
    }

    /// <summary>Only signature and header are checked when it is uploaded: the rest is read here, by a library that is not .NET.</summary>
    [Theory]
    [Trait("Req", "SEC-09")]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    public async Task A_logo_damaged_on_purpose_after_its_header_does_not_stop_the_documents(SKEncodedImageFormat format)
    {
        using var bitmap = SKBitmap.Decode(Logo);
        var good = bitmap.Encode(format, 90).ToArray();
#pragma warning disable CA5394 // Reproducible on purpose.
        var random = new Random(2027);
        var accepted = 0;
        for (var i = 0; i < 100; i++)
        {
            var bad = good.ToArray();
            for (var n = random.Next(1, 30); n > 0; n--)
            {
                bad[random.Next(33, bad.Length)] = (byte)random.Next(256);
            }

            if (LogoImage.TryRead(i % 4 == 0 ? bad[..random.Next(34, bad.Length)] : bad) is not { } logo)
            {
                continue;
            }

            accepted++;
            using var pdf = new MemoryStream();
            await new TableWriter().WriteAsync(Sample([["x", "y", null, null]], logo: logo), ExportFormat.Pdf, pdf, Token);
            Assert.True(pdf.Length > 1_000);
        }
#pragma warning restore CA5394

        Assert.True(accepted > 40, $"Only {accepted} have been tried.");
    }

    [Fact]
    [Trait("Req", "SEC-09")]
    public void A_logo_larger_than_its_header_said_is_not_opened()
    {
        Assert.Equal(64, Read(64)!.Width);
        Assert.Null(Read(LogoImage.MaximumSide + 1));
        Assert.Null(PdfTableWriter.ReadLogo(null));

        // As if the first check had read another size: with a real one of this width it does not get here.
        static SKImage? Read(int width)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, 1));
            var png = bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray();
            var small = (LogoImage)Activator.CreateInstance(
                typeof(LogoImage), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [LogoFormat.Png, 10, 10, (ReadOnlyMemory<byte>)png], null)!;
            return PdfTableWriter.ReadLogo(small);
        }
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
