using System.Globalization;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ToolsInventory.Domain.Appearance;
using A = DocumentFormat.OpenXml.Drawing;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace ToolsInventory.Infrastructure.Export;

/// <summary>
/// Writes a table to XLSX row by row, so memory does not grow with the number of rows. The output stream must be
/// seekable: callers use a temporary file, so an error never leaves a half-downloaded document.
/// </summary>
public static class XlsxTableWriter
{
    public const int MaximumRows = 100_000;

    private const uint TextStyle = 1;
    private const uint DateStyle = 2;
    private const uint NumberStyle = 3;
    private const uint HeadingStyle = 4;
    private const uint TitleStyle = 5;

    /// <summary>Every text style has a twin with the quote prefix, this many positions further.</summary>
    private const uint InertOffset = 5;
    private const int MaximumCellLength = 32_767;
    private const string SheetName = "Elenco";
    private const long EmuPerPixel = 9_525;
    private const int LogoHeightPixels = 48;
    private const int LogoMaximumWidthPixels = 220;

    private static readonly DateOnly Epoch = new(1899, 12, 30);

    public static void Write(TableDocument document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        document.EnsureHasColumns();

        using var package = SpreadsheetDocument.Create(output, SpreadsheetDocumentType.Workbook);
        var workbook = package.AddWorkbookPart();
        var styles = workbook.AddNewPart<WorkbookStylesPart>();
        styles.Stylesheet = Styles();

        var sheet = workbook.AddNewPart<WorksheetPart>();
        var drawingId = document.Logo is null ? null : AddLogo(sheet, document.Logo);
        var headingRow = (uint)(document.Details.Count + 4);
        var lastRow = WriteSheet(document, sheet, drawingId, headingRow);

        var lastColumn = ColumnName(document.Columns.Count);
        workbook.Workbook = new Workbook(
            new Sheets(new Sheet { Id = workbook.GetIdOfPart(sheet), SheetId = 1, Name = SheetName }),
            new DefinedNames(
                new DefinedName(string.Create(CultureInfo.InvariantCulture, $"{SheetName}!$A${headingRow}:${lastColumn}${lastRow}"))
                { Name = "_xlnm._FilterDatabase", LocalSheetId = 0, Hidden = true },
                new DefinedName(string.Create(CultureInfo.InvariantCulture, $"{SheetName}!${headingRow}:${headingRow}"))
                { Name = "_xlnm.Print_Titles", LocalSheetId = 0 }));
        package.PackageProperties.Title = document.Title;
        package.PackageProperties.Creator = document.AppName;
    }

    private static uint WriteSheet(TableDocument document, WorksheetPart part, string? drawingId, uint headingRow)
    {
        using var writer = OpenXmlWriter.Create(part);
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
        writer.WriteElement(new Columns(document.Columns.Select((c, i) => new Column
        {
            Min = (uint)i + 1,
            Max = (uint)i + 1,
            Width = c.Width,
            CustomWidth = true,
        })));

        writer.WriteStartElement(new SheetData());
        WriteRow(writer, 1, 40, [(document.AppName, TextStyle)]);
        WriteRow(writer, 2, 22, [(document.Title, TitleStyle)]);
        for (var i = 0; i < document.Details.Count; i++)
        {
            WriteRow(writer, (uint)i + 3, null, [(document.Details[i], TextStyle)]);
        }

        WriteRow(writer, headingRow, null, [.. document.Columns.Select(c => ((object?)c.Header, HeadingStyle))]);

        var row = headingRow;
        var cells = new (object? Value, uint Style)[document.Columns.Count];
        foreach (var values in document.Rows)
        {
            if (row - headingRow >= MaximumRows)
            {
                throw new InvalidOperationException($"More than {MaximumRows} rows cannot be exported to one sheet.");
            }

            for (var c = 0; c < cells.Length; c++)
            {
                cells[c] = (values[c], TextStyle);
            }

            WriteRow(writer, ++row, null, cells);
        }

        writer.WriteEndElement();
        writer.WriteElement(new AutoFilter { Reference = $"{Reference(1, headingRow)}:{Reference(document.Columns.Count, row)}" });
        writer.WriteElement(new PageMargins { Left = 0.4, Right = 0.4, Top = 0.5, Bottom = 0.6, Header = 0.3, Footer = 0.3 });
        writer.WriteElement(new PageSetup
        {
            PaperSize = 9,
            Orientation = document.Landscape ? OrientationValues.Landscape : OrientationValues.Portrait,
            FitToWidth = 1,
            FitToHeight = 0,
        });
        writer.WriteElement(new HeaderFooter(new OddFooter("&RPagina &P di &N")));
        if (drawingId is not null)
        {
            writer.WriteElement(new Drawing { Id = drawingId });
        }

        writer.WriteEndElement();
        return row;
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

        var inert = clean.Length > 0 && clean[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n';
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

    private static string AddLogo(WorksheetPart sheet, LogoImage logo)
    {
        var drawing = sheet.AddNewPart<DrawingsPart>();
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
                new Xdr.ColumnId("1"), new Xdr.ColumnOffset("0"), new Xdr.RowId("0"), new Xdr.RowOffset("19050")),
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
        return sheet.GetIdOfPart(drawing);
    }

    private static Stylesheet Styles() => new(
        new NumberingFormats(new NumberingFormat { NumberFormatId = 164, FormatCode = "dd/mm/yyyy" }) { Count = 1 },
        new Fonts(
            new Font(new FontSize { Val = 10 }, new FontName { Val = "Calibri" }),
            new Font(new Bold(), new FontSize { Val = 10 }, new FontName { Val = "Calibri" }),
            new Font(new Bold(), new FontSize { Val = 14 }, new FontName { Val = "Calibri" }))
        { Count = 3 },
        new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
            new Fill(new PatternFill(new ForegroundColor { Rgb = "FFE9ECEF" }) { PatternType = PatternValues.Solid }))
        { Count = 3 },
        new Borders(new Border(
            new LeftBorder(), new RightBorder(), new TopBorder(), new BottomBorder(), new DiagonalBorder()))
        { Count = 1 },
        new CellStyleFormats(new CellFormat()) { Count = 1 },
        new CellFormats(
            new CellFormat(),
            new CellFormat { NumberFormatId = 49, ApplyNumberFormat = true },
            new CellFormat { NumberFormatId = 164, ApplyNumberFormat = true },
            new CellFormat { NumberFormatId = 0 },
            new CellFormat { FontId = 1, FillId = 2, ApplyFont = true, ApplyFill = true },
            new CellFormat { FontId = 2, ApplyFont = true },
            new CellFormat { NumberFormatId = 49, ApplyNumberFormat = true, QuotePrefix = true },
            new CellFormat(), // Twins of date and number: never used, they only keep the offset the same for all.
            new CellFormat(),
            new CellFormat { FontId = 1, FillId = 2, ApplyFont = true, ApplyFill = true, QuotePrefix = true },
            new CellFormat { FontId = 2, ApplyFont = true, QuotePrefix = true })
        { Count = 11 });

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
