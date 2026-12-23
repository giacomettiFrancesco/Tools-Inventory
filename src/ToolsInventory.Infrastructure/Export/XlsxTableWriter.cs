using System.Globalization;
using System.IO.Compression;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Appearance;
using A = DocumentFormat.OpenXml.Drawing;
using RgbColor = ToolsInventory.Domain.Appearance.RgbColor;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace ToolsInventory.Infrastructure.Export;

/// <summary>
/// Writes tables to XLSX row by row, so memory does not grow with the number of rows (measured in the benchmarks). The
/// output is a temporary file, so an error never leaves a half-downloaded document.
/// </summary>
public static class XlsxTableWriter
{
    private const uint TextStyle = 1;
    private const uint DateStyle = 2;
    private const uint NumberStyle = 3;
    private const uint HeadingStyle = 4;
    private const uint TitleStyle = 5;

    /// <summary>The first of the styles with a colour, in the order of <see cref="Tone"/>.</summary>
    private const uint FirstToneStyle = 6;

    /// <summary>Every text style has a twin with the quote prefix, this many positions further.</summary>
    private const uint InertOffset = 9;
    private const int MaximumCellLength = 32_767;
    private const int MaximumFooterLength = 255;
    private const long EmuPerPixel = 9_525;
    private const int LogoHeightPixels = 48;
    private const int LogoMaximumWidthPixels = 220;

    /// <summary>Ties a sheet to its logo.</summary>
    private const string LogoLink = "rIdLogo";

    private static readonly DateOnly Epoch = new(1899, 12, 30);

    public static async Task WriteAsync(TableDocument document, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        string[] heads = [.. new[] { document.Header }.OfType<string>(), .. document.Details];
        var headingRow = (uint)heads.Length + (document.Logo is null ? 0u : 1u) + 4;

        // The library keeps a whole package in memory until the end. The sheets, which can be long, go straight into the file;
        // the library makes only what is around them, with empty sheets that are then left out.
        await using var file = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var lastRows = new uint[document.Sections.Count];
        for (var i = 0; i < lastRows.Length; i++)
        {
            await using var sheet = await file.CreateEntry(PathOf(i), CompressionLevel.Fastest).OpenAsync(cancellationToken);
            lastRows[i] = await WriteSheetAsync(document, document.Sections[i], heads, sheet, headingRow, cancellationToken);
        }

        using var frame = new MemoryStream();
        WriteFrame(document, headingRow, lastRows, frame);
        frame.Position = 0;
        await using var parts = new ZipArchive(frame, ZipArchiveMode.Read);
        foreach (var part in parts.Entries.Where(e => !Enumerable.Range(0, lastRows.Length).Any(i => e.FullName == PathOf(i))))
        {
            await using var from = await part.OpenAsync(cancellationToken);
            await using var to = await file.CreateEntry(part.FullName).OpenAsync(cancellationToken);
            await from.CopyToAsync(to, cancellationToken);
        }
    }

    private static string PathOf(int sheet) => string.Create(CultureInfo.InvariantCulture, $"xl/worksheets/sheet{sheet + 1}.xml");

    /// <summary>Everything but the content of the sheets: workbook, styles, logo and the links between them.</summary>
    private static void WriteFrame(TableDocument document, uint headingRow, uint[] lastRows, Stream output)
    {
        using var package = SpreadsheetDocument.Create(output, SpreadsheetDocumentType.Workbook);
        var workbook = package.AddWorkbookPart();
        workbook.AddNewPart<WorkbookStylesPart>().Stylesheet = Styles(document.Look.LightPalette());
        var sheets = new Sheets();
        var names = new DefinedNames();
        for (var i = 0; i < lastRows.Length; i++)
        {
            var section = document.Sections[i];
            var part = workbook.AddNewPart<WorksheetPart>();
            if (part.Uri.OriginalString != "/" + PathOf(i))
            {
                throw new InvalidOperationException($"The library has called a sheet {part.Uri}.");
            }

            part.Worksheet = new Worksheet(new SheetData());
            if (document.Logo is not null)
            {
                AddLogo(part, document.Logo);
            }

            sheets.Append(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = (uint)i + 1, Name = section.Name });
            names.Append(
                new DefinedName(string.Create(CultureInfo.InvariantCulture, $"'{section.Name}'!$A${headingRow}:${ColumnName(section.Columns.Count)}${lastRows[i]}"))
                { Name = "_xlnm._FilterDatabase", LocalSheetId = (uint)i, Hidden = true },
                new DefinedName(string.Create(CultureInfo.InvariantCulture, $"'{section.Name}'!${headingRow}:${headingRow}"))
                { Name = "_xlnm.Print_Titles", LocalSheetId = (uint)i });
        }

        workbook.Workbook = new Workbook(sheets, names);
        package.PackageProperties.Title = document.Title;
        package.PackageProperties.Creator = document.Look.AppName;
    }

    private static async Task<uint> WriteSheetAsync(
        TableDocument document, TableSection section, string[] heads, Stream output, uint headingRow, CancellationToken cancellationToken)
    {
        using var writer = OpenXmlWriter.Create(output);
        writer.WriteStartElement(new Worksheet());
        writer.WriteElement(new SheetProperties(new PageSetupProperties { FitToPage = true }));
        writer.WriteElement(new SheetViews(new SheetView(
            new Pane
            {
                VerticalSplit = headingRow,
                TopLeftCell = Reference(1, headingRow + 1),
                ActivePane = PaneValues.BottomLeft,
                State = PaneStateValues.Frozen,
            })
        { WorkbookViewId = 0, ShowGridLines = false }));
        writer.WriteElement(new Columns(section.Columns.Select((c, i) => new Column
        {
            Min = (uint)i + 1,
            Max = (uint)i + 1,
            Width = c.Width,
            CustomWidth = true,
        })));

        writer.WriteStartElement(new SheetData());
        // The logo has a row of its own: the first column is too narrow to stand beside it.
        var top = document.Logo is null ? 0u : 1u;
        if (top == 1)
        {
            WriteRow(writer, 1, 40, []);
        }

        WriteRow(writer, top + 1, null, [(document.Look.AppName, TextStyle)]);
        WriteRow(writer, top + 2, 22, [(section.ShowsName ? $"{document.Title}: {section.Name}" : document.Title, TitleStyle)]);
        for (var i = 0; i < heads.Length; i++)
        {
            WriteRow(writer, top + (uint)i + 3, null, [(heads[i], TextStyle)]);
        }

        WriteRow(writer, headingRow, null, [.. section.Columns.Select(c => ((object?)c.Header, HeadingStyle))]);

        var row = headingRow;
        var cells = new (object? Value, uint Style)[section.Columns.Count];
        await foreach (var values in section.Rows.WithCancellation(cancellationToken))
        {
            if (row - headingRow >= GenerateExport.SheetMaximumRows)
            {
                throw new InvalidOperationException($"More than {GenerateExport.SheetMaximumRows} rows cannot be exported to one sheet.");
            }

            for (var c = 0; c < cells.Length; c++)
            {
                cells[c] = values[c] is ToneText tone ? (tone.Text, FirstToneStyle + (uint)tone.Tone - (uint)Tone.Neutral) : (values[c], TextStyle);
            }

            WriteRow(writer, ++row, null, cells);
        }

        writer.WriteEndElement();
        writer.WriteElement(new AutoFilter { Reference = $"{Reference(1, headingRow)}:{Reference(section.Columns.Count, row)}" });
        writer.WriteElement(new PageMargins { Left = 0.4, Right = 0.4, Top = 0.5, Bottom = 0.6, Header = 0.3, Footer = 0.3 });
        writer.WriteElement(new PageSetup
        {
            PaperSize = 9,
            Orientation = document.Landscape ? OrientationValues.Landscape : OrientationValues.Portrait,
            FitToWidth = 1,
            FitToHeight = 0,
        });
        writer.WriteElement(new HeaderFooter(new OddFooter(Footer(document.Footer))));
        if (document.Logo is not null)
        {
            writer.WriteElement(new Drawing { Id = LogoLink });
        }

        writer.WriteEndElement();
        return row;
    }

    /// <summary>In a footer "&amp;" begins a code, and a longer text makes Excel repair the file.</summary>
    private static string Footer(string? own)
    {
        const string pages = "&RPagina &P di &N";
        var text = "";
        foreach (var rune in WithoutInvalidXml(own ?? "").EnumerateRunes())
        {
            var next = rune.Value == '&' ? "&&" : rune.ToString();
            if (text.Length + next.Length > MaximumFooterLength - pages.Length - 2)
            {
                break;
            }

            text += next;
        }

        return text.Length == 0 ? pages : $"&L{text}{pages}";
    }

    private static void WriteRow(
        OpenXmlWriter writer, uint number, double? height, ReadOnlySpan<(object? Value, uint Style)> cells)
    {
        var row = new Row { RowIndex = number };
        if (height is not null)
        {
            row.Height = height;
            row.CustomHeight = true;
        }

        writer.WriteStartElement(row);
        for (var c = 0; c < cells.Length; c++)
        {
            var (value, style) = cells[c];
            if (value is not null)
            {
                writer.WriteElement(NewCell(Reference(c + 1, number), value, style));
            }
        }

        writer.WriteEndElement();
    }

    private static Cell NewCell(string reference, object value, uint textStyle) => value switch
    {
        DateOnly date => new Cell(new CellValue((date.DayNumber - Epoch.DayNumber).ToString(CultureInfo.InvariantCulture)))
        { CellReference = reference, StyleIndex = DateStyle },
        int or decimal => new Cell(new CellValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture)))
        { CellReference = reference, StyleIndex = NumberStyle },
        string text => TextCell(reference, text, textStyle),
        _ => throw new ArgumentException($"Values of type {value.GetType().Name} cannot be exported.", nameof(value)),
    };

    private static Cell TextCell(string reference, string text, uint style)
    {
        // Inline text is never evaluated. The quote prefix keeps it inert even if the user edits the cell (SEC-08).
        // Checked on the cleaned text: an invalid character must not hide the sign behind it.
        var clean = WithoutInvalidXml(text);
        if (clean.Length > MaximumCellLength)
        {
            throw new ArgumentException($"A cell cannot contain more than {MaximumCellLength} characters.", nameof(text));
        }

        var inert = InertText.LooksLikeFormula(clean);
        return new Cell(new InlineString(new Text(clean) { Space = SpaceProcessingModeValues.Preserve }))
        {
            CellReference = reference,
            DataType = CellValues.InlineString,
            StyleIndex = inert ? style + InertOffset : style,
        };
    }

    private static string WithoutInvalidXml(string text)
    {
        var valid = true;
        for (var i = 0; i < text.Length && valid; i++)
        {
            valid = XmlConvert.IsXmlChar(text[i]);
        }

        return valid
            ? text
            : string.Concat(text.EnumerateRunes().Where(r => r.Value > 0xFFFF || XmlConvert.IsXmlChar((char)r.Value)));
    }

    private static void AddLogo(WorksheetPart sheet, LogoImage logo)
    {
        var drawing = sheet.AddNewPart<DrawingsPart>(LogoLink);
        var image = drawing.AddImagePart(logo.Format == LogoFormat.Png ? ImagePartType.Png : ImagePartType.Jpeg);
        using (var content = new MemoryStream(logo.Content.ToArray()))
        {
            image.FeedData(content);
        }

        var scale = Math.Min((double)LogoHeightPixels / logo.Height, (double)LogoMaximumWidthPixels / logo.Width);
        var width = (long)(logo.Width * scale) * EmuPerPixel;
        var height = (long)(logo.Height * scale) * EmuPerPixel;
        drawing.WorksheetDrawing = new Xdr.WorksheetDrawing(new Xdr.OneCellAnchor(
            new Xdr.FromMarker(
                new Xdr.ColumnId("0"), new Xdr.ColumnOffset("0"), new Xdr.RowId("0"), new Xdr.RowOffset("19050")),
            new Xdr.Extent { Cx = width, Cy = height },
            new Xdr.Picture(
                new Xdr.NonVisualPictureProperties(
                    new Xdr.NonVisualDrawingProperties { Id = 2, Name = "Logo", Description = "Logo" },
                    new Xdr.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true })),
                new Xdr.BlipFill(
                    new A.Blip { Embed = drawing.GetIdOfPart(image) },
                    new A.Stretch(new A.FillRectangle())),
                new Xdr.ShapeProperties(
                    new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = width, Cy = height }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })),
            new Xdr.ClientData()));
    }

    private static Stylesheet Styles(ThemePalette palette)
    {
        RgbColor[] tones = [palette.Neutral, palette.Good, palette.Warning, palette.Danger]; // In the order of Tone.
        CellFormat[] texts =
        [
            new() { NumberFormatId = 49, ApplyNumberFormat = true },
            new() { NumberFormatId = 164, ApplyNumberFormat = true },
            new() { NumberFormatId = 0 },
            new() { FontId = 1, FillId = 2, ApplyFont = true, ApplyFill = true },
            new() { FontId = 2, ApplyFont = true },
            .. tones.Select((_, i) => new CellFormat { FontId = (uint)i + 3, ApplyFont = true, NumberFormatId = 49, ApplyNumberFormat = true }),
        ];
        // The twins of date and number are never used: they only keep the offset the same for all.
        CellFormat[] formats =
        [
            new(), .. texts,
            .. texts.Select(f =>
            {
                var twin = (CellFormat)f.CloneNode(true);
                twin.QuotePrefix = true;
                return twin;
            }),
        ];
        Font[] fonts =
        [
            new(new FontSize { Val = 10 }, new FontName { Val = "Calibri" }),
            NewFont(10, palette.OnPrimarySubtle), NewFont(14, palette.Link), .. tones.Select(t => NewFont(10, t)),
        ];
        return new Stylesheet(
            new NumberingFormats(new NumberingFormat { NumberFormatId = 164, FormatCode = "dd/mm/yyyy" }) { Count = 1 },
            new Fonts(fonts) { Count = (uint)fonts.Length },
            new Fills(
                new Fill(new PatternFill { PatternType = PatternValues.None }),
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                new Fill(new PatternFill(new ForegroundColor { Rgb = Argb(palette.PrimarySubtle) }) { PatternType = PatternValues.Solid }))
            { Count = 3 },
            new Borders(new Border(
                new LeftBorder(), new RightBorder(), new TopBorder(), new BottomBorder(), new DiagonalBorder()))
            { Count = 1 },
            new CellStyleFormats(new CellFormat()) { Count = 1 },
            new CellFormats(formats) { Count = (uint)formats.Length });

        static Font NewFont(double size, RgbColor color) =>
            new(new Bold(), new FontSize { Val = size }, new Color { Rgb = Argb(color) }, new FontName { Val = "Calibri" });

        static string Argb(RgbColor color) => "FF" + color.ToString()[1..];
    }

    private static string Reference(int column, uint row) =>
        ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);

    private static string ColumnName(int number)
    {
        var name = "";
        for (; number > 0; number = (number - 1) / 26)
        {
            name = (char)('A' + ((number - 1) % 26)) + name;
        }

        return name;
    }
}
