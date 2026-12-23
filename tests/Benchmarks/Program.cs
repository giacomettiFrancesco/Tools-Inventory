using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Export;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using ToolsInventory.Tests.Integration;

// Usage: ToolsInventory.Benchmarks list|export|document [result folder]
// Each trial runs in its own process, so memory figures do not influence each other.
var measures = args.FirstOrDefault() switch
{
    "list" => await ListTrial.RunAsync(),
    "export" => ExportTrial.Run(args.ElementAtOrDefault(1)),
    "document" => await DocumentTrial.RunAsync(),
    _ => null,
};
if (measures is null)
{
    await Console.Error.WriteLineAsync("Usage: ToolsInventory.Benchmarks list|export|document [result folder]");
    return 2;
}

var report = new
{
    trial = args[0],
    processors = Environment.ProcessorCount,
    runtime = Environment.Version.ToString(),
    measures,
    passed = measures.All(m => m.Limit is null || m.Value <= m.Limit),
};
var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
Console.WriteLine(json);
if (args.Length > 1)
{
    Directory.CreateDirectory(args[1]);
    await File.WriteAllTextAsync(Path.Combine(args[1], $"{args[0]}.json"), json.ReplaceLineEndings("\n") + "\n");
}

return report.passed ? 0 : 1;

internal sealed record Measure(string Name, double Value, string Unit, double? Limit = null);

internal static class Stats
{
    public static double Percentile95(IEnumerable<double> values)
    {
        var ordered = values.Order().ToList();
        return Math.Round(ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1], 1);
    }
}

/// <summary>Trial 0.8: instrument list with the calculated status, NFR-01.</summary>
internal static class ListTrial
{
    private const int Repetitions = 30;

    public static async Task<List<Measure>> RunAsync()
    {
        await using var database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(), default);
        await database.AddResponsibleAsync(200, default);
        await using (var db = database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("EXEC sp_updatestats");
        }

        var facts = (Expression<Func<InstrumentRow, CalibrationFacts>>)(r => r.Facts);
        var status = ParameterSwap.Compose(facts, StatusRule.Status(SyntheticInventory.ReferenceDate, SyntheticInventory.WindowDays));
        (string Name, InstrumentFilter Filter, InstrumentSort Sort, int Page)[] pages =
        [
            ("page 1 by code", new(), InstrumentSort.Code, 1),
            ("page 60 by code", new(), InstrumentSort.Code, 60),
            ("text search", new() { Text = "metro" }, InstrumentSort.Code, 1),
            ("expired", new() { Statuses = [InstrumentStatus.Expired] }, InstrumentSort.Code, 1),
            ("due soon by due date", new() { Statuses = [InstrumentStatus.DueSoon] }, InstrumentSort.DueDate, 1),
            ("department and expired", new() { Departments = [3], Statuses = [InstrumentStatus.Expired] }, InstrumentSort.Code, 1),
            ("all by due date", new(), InstrumentSort.DueDate, 1),
            ("all by responsible, page 40", new(), InstrumentSort.Responsible, 40),
            ("own instruments", new() { ResponsibleSid = "S-1-5-21-7-7-7-7" }, InstrumentSort.Urgency, 1),
        ];

        var results = new List<Measure>();
        var all = new List<double>();
        foreach (var (name, filter, sort, number) in pages)
        {
            var times = new List<double>();
            for (var i = -2; i < Repetitions; i++)
            {
                await using var db = database.NewContext();
                var watch = Stopwatch.StartNew();
                var page = await new InstrumentStore(db).SearchAsync(filter, sort, false, number, SyntheticInventory.ReferenceDate, default);
                Record(times, i, watch, page.Total > 0 && page.Items.Count > 0);
            }

            results.Add(new Measure($"{name}, p95", Stats.Percentile95(times), "ms"));
            all.AddRange(times);
        }
        var counters = new List<double>();
        for (var i = -2; i < Repetitions; i++)
        {
            await using var db = database.NewContext();
            var watch = Stopwatch.StartNew();
            var groups = await db.WithFacts().Select(status).GroupBy(s => s).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
            Record(counters, i, watch, groups.Count == 8);
        }

        results.Add(new Measure("home page counters, p95", Stats.Percentile95(counters), "ms"));
        all.AddRange(counters);
        var months = new List<double>();
        for (var i = -2; i < Repetitions; i++)
        {
            await using var db = database.NewContext();
            var watch = Stopwatch.StartNew();
            var store = new InstrumentStore(db);
            var filter = new InstrumentFilter { Statuses = ReadSchedule.WithDueDate };
            var byStatus = await store.CountByStatusAsync(filter, SyntheticInventory.ReferenceDate, default);
            var byMonth = await store.CountByMonthAsync(filter, SyntheticInventory.ReferenceDate, default);
            Record(months, i, watch, byStatus.Count == 3 && byMonth.Count > 0);
        }

        results.Add(new Measure("schedule, p95", Stats.Percentile95(months), "ms"));
        all.AddRange(months);
        results.Add(new Measure("NFR-01, p95 of all requests", Stats.Percentile95(all), "ms", 500));
        return results;
    }

    private static void Record(List<double> times, int iteration, Stopwatch watch, bool valid)
    {
        if (!valid)
        {
            throw new InvalidOperationException("The query returned no data: the measure would be meaningless.");
        }

        if (iteration >= 0)
        {
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
    }
}

/// <summary>Trial 0.9: PDF of 2,000 rows and XLSX of 10,000 rows with a logo, NFR-03.</summary>
internal static class ExportTrial
{
    public static List<Measure> Run(string? folder)
    {
        var data = SyntheticInventory.Create();
        var types = data.Types.ToDictionary(t => t.Id, t => t.Name);
        var departments = data.Departments.ToDictionary(d => d.Id, d => d.Name);
        var locations = data.Locations.ToDictionary(l => l.Id, l => l.Name);
        var rows = data.Instruments.Concat(data.Instruments).Select(i => (IReadOnlyList<object?>)
        [
            i.Code, i.Description, types[i.TypeId], i.Serial, departments[i.DepartmentId], locations[i.LocationId],
            i.IntervalMonths, data.ExpectedByInstrument[i.Id].DueDate, data.ExpectedByInstrument[i.Id].Status.ToString(),
        ]).ToList();

        var (pdfTime, pdfSize) = Measure(folder, "trial.pdf", s => PdfTableWriter.Write(Document(rows.Take(2_000)), s));
        var (xlsxTime, xlsxSize) = Measure(folder, "trial.xlsx", s => XlsxTableWriter.Write(Document(rows), s));
        return
        [
            new Measure("PDF, 2,000 rows, slowest of 5", pdfTime, "ms", 10_000),
            new Measure("PDF size", pdfSize, "KB"),
            new Measure("XLSX, 10,000 rows, slowest of 5", xlsxTime, "ms", 10_000),
            new Measure("XLSX size", xlsxSize, "KB"),
        ];
    }

    private static (double Milliseconds, double Kilobytes) Measure(string? folder, string name, Action<Stream> write)
    {
        var slowest = 0d;
        var size = 0d;
        for (var i = 0; i < 5; i++)
        {
            using var file = new FileStream(
                Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81_920, FileOptions.DeleteOnClose);
            var watch = Stopwatch.StartNew();
            write(file);
            slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
            size = file.Length / 1024d;
            if (i == 0 && folder is not null)
            {
                // Kept outside the repository results: useful to look at, not to version.
                var samples = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "samples"));
                file.Position = 0;
                using var copy = File.Create(Path.Combine(samples.FullName, name));
                file.CopyTo(copy);
            }
        }

        return (Math.Round(slowest), Math.Round(size));
    }

    private static TableDocument Document(IEnumerable<IReadOnlyList<object?>> rows) => new()
    {
        AppName = "Tools Inventory",
        Title = "Elenco strumenti",
        Details = [string.Create(CultureInfo.InvariantCulture, $"Dati sintetici al {SyntheticInventory.ReferenceDate:dd/MM/yyyy}"), "Filtri: nessuno"],
        Columns =
        [
            new("Codice", ColumnKind.Text, 12), new("Descrizione", ColumnKind.Text, 34), new("Tipo", ColumnKind.Text, 20),
            new("Matricola", ColumnKind.Text, 12), new("Reparto", ColumnKind.Text, 12), new("Ubicazione", ColumnKind.Text, 13),
            new("Intervallo", ColumnKind.Number, 10), new("Scadenza", ColumnKind.Date, 12), new("Stato", ColumnKind.Text, 15),
        ],
        Rows = rows,
        Logo = LogoImage.TryRead(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "logo-placeholder.png"))),
    };
}

/// <summary>Trial 0.10: 25 MB documents are streamed, so memory does not follow the size of the document.</summary>
internal static class DocumentTrial
{
    private const int Size = 25 * 1024 * 1024;
    private const int Documents = 8;

    public static async Task<List<Measure>> RunAsync()
    {
        await using var database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: 50, calibrations: 50), default);
        var source = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(Size));
            var hash = SHA256.HashData(await File.ReadAllBytesAsync(source));

            // The first document warms up driver and buffers; the others are measured.
            await WriteAsync(database, source, hash, 1);
            await ReadAsync(database, 1);

            var (writeTime, writeMemory) = await MeasureAsync(id => WriteAsync(database, source, hash, id));
            var (readTime, readMemory) = await MeasureAsync(id => ReadAsync(database, id));
            return
            [
                new Measure("write 25 MB, slowest", writeTime, "ms"),
                new Measure("write, peak live memory above the baseline", writeMemory, "MB", 8),
                new Measure("read 25 MB, slowest", readTime, "ms"),
                new Measure("read, peak live memory above the baseline", readMemory, "MB", 8),
            ];
        }
        finally
        {
            File.Delete(source);
        }
    }

    private static async Task<(double Milliseconds, double Megabytes)> MeasureAsync(Func<int, Task> action)
    {
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var peak = baseline;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            // A forced collection at every sample: what remains is memory in use, not garbage waiting to be freed.
            while (!stop.IsCancellationRequested)
            {
                peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true));
                await Task.Delay(5);
            }
        });

        var slowest = 0d;
        for (var id = 2; id <= Documents; id++)
        {
            var watch = Stopwatch.StartNew();
            await action(id);
            slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
        }

        await stop.CancelAsync();
        await sampler;
        return (Math.Round(slowest), Math.Round((peak - baseline) / 1048576d, 1));
    }

    private static async Task WriteAsync(InventoryDatabase database, string source, byte[] hash, int id)
    {
        await using var db = database.NewContext();

        await using var content = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81_920, useAsync: true);
        var document = new CalibrationDocument
        {
            CalibrationId = id,
            FileName = "taratura.pdf",
            ContentType = "application/pdf",
            Size = Size,
            Sha256 = hash,
        };
        await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(
            Operation.RecordCalibration, token => new SqlDocumentStore(db).AddAsync(document, content, token), default);
    }

    private static async Task ReadAsync(InventoryDatabase database, int id)
    {
        await using var db = database.NewContext();
        if (!await new SqlDocumentStore(db).CopyToAsync(id, Stream.Null, default))
        {
            throw new InvalidOperationException($"Document {id} is missing.");
        }
    }
}
