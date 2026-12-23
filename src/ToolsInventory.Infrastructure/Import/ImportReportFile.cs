using System.Globalization;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Infrastructure.Export;

namespace ToolsInventory.Infrastructure.Import;

/// <summary>The report of an import as a workbook: summary, problems, comparison of every instrument (FR-050, FR-052).</summary>
public static class ImportReportFile
{
    /// <summary>What a person can still read. The total is always written in the summary.</summary>
    public const int MaximumProblems = 10_000;
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>Writes the report in the folder and returns its path.</summary>
    public static async Task<string> WriteAsync(ImportReport report, string folder, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var local = TimeZoneInfo.ConvertTime(now, RomeClock.Zone);
        var name = string.Create(CultureInfo.InvariantCulture, $"{(report.IsTrial ? "prova" : "import")}-{local:yyyyMMdd-HHmmss}");
        var path = Path.Combine(folder, $"{name}.xlsx");
        for (var copy = 2; File.Exists(path); copy++)
        {
            path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{name}-{copy}.xlsx")); // Two in the same second.
        }
        var document = new TableDocument
        {
            Look = new AppearanceValues(),
            Title = report.IsTrial ? "Prova a vuoto dell'import" : "Import dello storico",
            Details = [local.ToString("dd/MM/yyyy HH:mm", Italian), Outcome(report)],
            Sections = [Summary(report), Problems(report), Reconciliation(report)],
        };
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        await new TableWriter().WriteAsync(document, ExportFormat.Xlsx, output, cancellationToken);
        return path;
    }

    /// <summary>The result in one sentence, also for the log.</summary>
    public static string Outcome(ImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report switch
        {
            { Blocking: > 0 } => $"Non importabile: errori bloccanti {report.Blocking}. Nell'archivio non è cambiato nulla.",
            { IsTrial: true } => $"Importabile. Differenze da controllare: {report.Differences}. Nell'archivio non è cambiato nulla.",
            _ => $"Importato. Differenze da controllare: {report.Differences}.",
        };
    }

    private static TableSection Summary(ImportReport report) => new()
    {
        Name = "Riepilogo",
        Columns =
        [
            new("Voce", ColumnKind.Text, 34), new("Nei file", ColumnKind.Number, 12), new("Già presenti", ColumnKind.Number, 14),
            new(report.Written ? "Aggiunti" : "Da aggiungere", ColumnKind.Number, 16),
        ],
        Rows = Rows(
        [
            .. report.Counts.Select(c => (IReadOnlyList<object?>)[c.Name, c.InFiles, c.AlreadyHere, c.Added]),
            ["Errori bloccanti", report.Blocking, null, null],
            ["Avvisi", report.Problems.Count - report.Blocking, null, null],
            ["Strumenti con differenze", report.Differences, null, null],
        ]),
    };

    private static TableSection Problems(ImportReport report) => new()
    {
        Name = "Errori e avvisi",
        Columns =
        [
            new("Gravità", ColumnKind.Text, 12), new("File", ColumnKind.Text, 18), new("Riga", ColumnKind.Number, 8), new("Colonna", ColumnKind.Text, 22),
            new("Problema", ColumnKind.Text, 100),
        ],
        // The blocking ones first: they are the ones to correct.
        Rows = Rows(report.Problems.OrderByDescending(p => p.IsBlocking).Take(MaximumProblems)
            .Select(p => (IReadOnlyList<object?>)[p.IsBlocking ? new ToneText("Bloccante", Tone.Error) : new ToneText("Avviso", Tone.Warning), p.File, p.Line, p.Column, p.Message])),
    };

    private static TableSection Reconciliation(ImportReport report) => new()
    {
        Name = "Quadratura",
        Columns =
        [
            new("Codice", ColumnKind.Text, 18), new("Confronto", ColumnKind.Text, 14), new("Tarature nei file", ColumnKind.Number, 16), new("Tarature qui", ColumnKind.Number, 14),
            new("Ultima nei file", ColumnKind.Date, 15), new("Ultima qui", ColumnKind.Date, 14), new("Scadenza nei file", ColumnKind.Date, 17),
            new("Scadenza qui", ColumnKind.Date, 14), new("Spiegazione", ColumnKind.Text, 80),
        ],
        Rows = Rows(report.Reconciliation.OrderBy(r => r.Matches).Take(GenerateExport.SheetMaximumRows).Select(r => (IReadOnlyList<object?>)
        [
            r.Code, r.Matches ? new ToneText("Uguale", Tone.Good) : new ToneText("Diverso", Tone.Warning), r.ExpectedCalibrations, r.Calibrations,
            r.ExpectedLastDate, r.LastDate, r.ExpectedDueDate, r.DueDate, r.Note,
        ])),
    };

    private static async IAsyncEnumerable<IReadOnlyList<object?>> Rows(IEnumerable<IReadOnlyList<object?>> rows)
    {
        await Task.CompletedTask;
        foreach (var row in rows)
        {
            yield return row;
        }
    }
}
