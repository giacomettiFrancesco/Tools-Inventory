using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Appearance;
using ToolsInventory.Infrastructure.Export;
using ToolsInventory.Infrastructure.Import;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using ToolsInventory.Tests.Integration;

// Usage: ToolsInventory.Benchmarks list|export|document|import|audit [result folder]
// Each trial runs in its own process, so memory figures do not influence each other.
var measures = args.FirstOrDefault() switch
{
    "list" => await ListTrial.RunAsync(),
    "export" => await ExportTrial.RunAsync(args.ElementAtOrDefault(1)),
    "document" => await DocumentTrial.RunAsync(),
    "import" => await ImportTrial.RunAsync(),
    "audit" => await AuditTrial.RunAsync(),
    _ => null,
};
if (measures is null)
{
    await Console.Error.WriteLineAsync("Usage: ToolsInventory.Benchmarks list|export|document|import|audit [result folder]");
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

/// <summary>FR-061 with a log of many years: every search of the page, from the filter to the rows with their names.</summary>
internal static class AuditTrial
{
    private const int Entries = 400_000;
    private const int Repetitions = 20;

    public static async Task<List<Measure>> RunAsync()
    {
        var data = SyntheticInventory.Create();
        await using var database = await InventoryDatabase.CreateAsync(data, default);
        await database.AddResponsibleAsync(200, default);
        await FillAsync(database);
        var busiest = data.Calibrations.GroupBy(c => c.InstrumentId).MaxBy(g => g.Count())!.Key;
        var code = data.Instruments[busiest - 1].Code;
        var day = new DateOnly(2027, 1, 15);
        var results = new List<Measure>();
        var byCode = new List<double>();
        foreach (var (name, filter, page) in ((string, AuditFilter, int)[])
        [
            ("everything, page 1", new(null, null, null, null, null), 1), ("everything, last page", new(null, null, null, null, null), Entries),
            ("by code", new(null, null, null, null, null, code), 1), ("by code, in three months", new(day, day.AddDays(90), null, null, null, code), 1),
            ("by code, only calibrations", new(null, null, null, "Calibration", null, code), 1), ("by code and author", new(null, null, "utente 7", null, null, code), 1),
            ("by internal number", new(null, null, null, null, "1234"), 1), ("by kind and internal number", new(null, null, null, "Calibration", "1234"), 1),
            ("by kind", new(null, null, null, "Assignment", null), 1), ("by author", new(null, null, "utente 7", null, null), 1), ("a month", new(day, day.AddDays(30), null, null, null), 1),
        ])
        {
            var times = new List<double>();
            for (var i = -2; i < Repetitions; i++)
            {
                await using var db = database.NewContext();
                var watch = Stopwatch.StartNew();
                var found = await new SearchAudit(new TestCaller(AppRole.Administrator), new AuditReader(db)).ExecuteAsync(filter, page, default);
                if (found.Rows.Items.Count == 0)
                {
                    throw new InvalidOperationException($"{name} found nothing: the measure would be meaningless.");
                }

                if (i >= 0)
                {
                    times.Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            results.Add(new Measure($"{name}, p95", Stats.Percentile95(times), "ms"));
            byCode.AddRange(filter.Instrument is null ? [] : times);
        }

        // The others are only recorded: the name of the author has no index, and is looked for in the whole log.
        results.Add(new Measure("who has changed an instrument, p95 of its searches", Stats.Percentile95(byCode), "ms", 500));
        return results;
    }

    /// <summary>What the application would have written for these data, and then changes of instruments up to the wanted number.</summary>
    private static async Task FillAsync(InventoryDatabase database)
    {
        await using var db = database.NewContext();
        db.Database.SetCommandTimeout(300);
        await db.Database.ExecuteSqlAsync(
            $$$"""
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId)
            SELECT Id, '2020-01-01', '', N'import', 'ImportHistory', 'Instrument', CAST(Id AS nvarchar(20)), NULL,
                (SELECT i.Code, i.Description, i.TypeId, i.DepartmentId, i.LocationId, i.Manufacturer, i.Model, i.Serial, i.Range, i.Resolution, i.Notes, i.IntervalMonths FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), N'import'
            FROM app.Instrument i;
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId)
            SELECT 10000 + Id, DATEADD(minute, Id, '2020-01-02'), 'S-1', CONCAT(N'SIM\utente ', Id % 40), 'RecordCalibration', 'Calibration', CAST(Id AS nvarchar(20)), NULL,
                (SELECT c.InstrumentId, c.Number, c.Date, c.InTolerance, c.Suitable, c.Notes FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), CONCAT(N'c', Id)
            FROM app.Calibration c;
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId)
            SELECT 100000 + CalibrationId, DATEADD(minute, CalibrationId, '2020-01-03'), 'S-1', N'SIM\utente 1', 'VoidCalibration', 'CalibrationVoid', CAST(CalibrationId AS nvarchar(20)), NULL, N'{"Reason":"Prova"}', CONCAT(N'v', CalibrationId)
            FROM app.CalibrationVoid;
            -- All together, as when a person leaves.
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId)
            SELECT 200000 + Id, '2027-06-01', 'S-1', N'SIM\utente 1', 'ManageInstruments', 'Assignment', CAST(Id AS nvarchar(20)), NULL,
                (SELECT a.InstrumentId, a.PersonId, a.PersonNameSnapshot FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), N'bulk'
            FROM app.Assignment a;
            DECLARE @missing int = {{{Entries}}} - (SELECT COUNT(*) FROM audit.Entry);
            WITH numbers AS (SELECT TOP (@missing) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId)
            SELECT 300000 + n, DATEADD(minute, n * 12, '2020-06-01'), 'S-1', CONCAT(N'SIM\utente ', n % 40), 'ManageInstruments', 'Instrument', CAST(1 + n % 5000 AS nvarchar(20)),
                CONCAT(N'{"DepartmentId":', 1 + n % 12, N',"Notes":"', REPLICATE(N'Nota di prima. ', 12), N'"}'), CONCAT(N'{"DepartmentId":', 1 + n % 11, N',"Notes":"', REPLICATE(N'Nota di dopo. ', 12), N'"}'), CONCAT(N'm', n)
            FROM numbers;
            EXEC sp_updatestats;
            """);
    }
}

/// <summary>NFR-03 with the real use cases: from the database to the finished file.</summary>
internal static class ExportTrial
{
    public static async Task<List<Measure>> RunAsync(string? folder)
    {
        await using var database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: 10_000), default);
        await database.AddResponsibleAsync(200, default);
        await using (var db = database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("EXEC sp_updatestats");
        }

        var all = new ExportDefinition { Columns = [.. FieldCatalog.Exportable.Select(f => f.Key)] };
        // From STR-00001 to STR-00999.
        var thousand = new ExportDefinition { Conditions = [new(FieldCatalog.Code, FilterOperator.StartsWith, ["STR-00"])] };
        var massive = all with
        {
            Conditions = [new(FieldCatalog.Code, FilterOperator.IsNot, ["STR-10000"]), new(FieldCatalog.Interval, FilterOperator.NotEmpty, [])],
            Content = ExportContent.InstrumentsAndHistory,
        };
        var results = new List<Measure>();
        foreach (var (name, definition, format, limit) in ((string, ExportDefinition, ExportFormat, double)[])
        [
            ("PDF, 1,000 rows", thousand, ExportFormat.Pdf, 10_000), ("XLSX, 10,000 rows, every column", all, ExportFormat.Xlsx, 10_000),
            ("XLSX, instruments with 50,000 calibrations", massive, ExportFormat.Xlsx, 30_000), ("CSV, 10,000 rows", all, ExportFormat.Csv, 10_000),
        ])
        {
            var (time, size, rows) = await MeasureAsync(database, folder, definition, format);
            results.Add(new Measure($"{name}, slowest of 3", time, "ms", limit));
            results.Add(new Measure($"{name}, size", size, "KB"));
            results.Add(new Measure($"{name}, rows written", rows, "rows"));
        }

        results.Add(new Measure("XLSX, 100,000 rows, peak live memory above the baseline", await PeakMemoryAsync(), "MB", 50));
        return results;
    }

    /// <summary>The longest sheet allowed (NFR-04), without the database: what counts is that memory does not follow the rows.</summary>
    private static async Task<double> PeakMemoryAsync()
    {
        await using var file = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81_920, FileOptions.DeleteOnClose);
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var peak = baseline;
        var document = new TableDocument
        {
            Look = new AppearanceValues(),
            Title = "Prova",
            Details = [],
            Sections = [new() { Name = "Righe", Columns = [.. Enumerable.Range(1, 9).Select(i => new TableColumn($"Colonna {i}", ColumnKind.Text, 20))], Rows = RowsAsync() }],
        };
        await new TableWriter().WriteAsync(document, ExportFormat.Xlsx, file, default);
        return Math.Round((Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true)) - baseline) / 1048576d, 1);

        async IAsyncEnumerable<IReadOnlyList<object?>> RowsAsync()
        {
            for (var i = 0; i < 100_000; i++)
            {
                if (i % 10_000 == 0)
                {
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true));
                    await Task.Yield();
                }

                yield return [.. Enumerable.Range(1, 9).Select(c => (object?)$"Valore {i} della colonna {c}")];
            }
        }
    }

    private static async Task<(double Milliseconds, double Kilobytes, int Rows)> MeasureAsync(
        InventoryDatabase database, string? folder, ExportDefinition definition, ExportFormat format)
    {
        var (slowest, size, rows) = (0d, 0d, 0);
        for (var i = 0; i < 3; i++)
        {
            await using var file = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81_920, FileOptions.DeleteOnClose);
            await using var db = database.NewContext();
            var caller = new TestCaller(AppRole.Reader);
            var store = new ExportStore(db);
            var maker = new DocumentMaker(
                caller, new UnitOfWork(db, caller, InventoryDatabase.Server, TimeProvider.System), store, new TableWriter(), new AppearanceStore(db, TimeProvider.System),
                new PanelSettingsStore(db, caller, TimeProvider.System), TimeProvider.System);
            var generate = new GenerateExport(caller, store, new ReadExportChoices(caller, new LookupStore(db), new PeopleStore(db)), maker, new RomeClock(TimeProvider.System));
            var watch = Stopwatch.StartNew();
            rows = (await generate.ExecuteAsync(definition, null, format, file, default)).Rows;
            slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
            size = file.Length / 1024d;
            if (i == 0 && folder is not null)
            {
                // Kept outside the repository results: useful to look at, not to version.
                var samples = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "samples"));
                file.Position = 0;
                await using var copy = File.Create(Path.Combine(samples.FullName, $"{definition.Content}-{definition.Conditions.Count}.{format.ToString().ToLowerInvariant()}"));
                await file.CopyToAsync(copy);
            }
        }

        return (Math.Round(slowest), Math.Round(size), rows);
    }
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
                new Measure("write 25 MB, slowest", writeTime, "ms", 3_000), // NFR-02 asks it for 10 MB.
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
            Number = 1,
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
        if (!await new SqlDocumentStore(db).CopyToAsync(id, 1, Stream.Null, default))
        {
            throw new InvalidOperationException($"Document {id} is missing.");
        }
    }
}

/// <summary>FR-050 and FR-052 with the expected amount of data: how long the trial and the real import keep people waiting.</summary>
internal static class ImportTrial
{
    public static async Task<List<Measure>> RunAsync()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, default);
        var folder = Directory.CreateTempSubdirectory("ti-import-").FullName;
        try
        {
            await LegacyExport.WriteAsync(SyntheticInventory.Create(), folder, documents: 1_000, default);
            var (trial, forecast) = await ImportAsync(database, folder, trial: true);
            var (import, outcome) = await ImportAsync(database, folder, trial: false);
            var (again, _) = await ImportAsync(database, folder, trial: false);
            return
            [
                new Measure("trial, 5,000 instruments and 50,000 calibrations", trial, "s"),
                new Measure("import, with 1,000 small documents", import, "s"),
                new Measure("the same import again, nothing to add", again, "s"),
                new Measure("problems and differences", forecast.Problems.Count + forecast.Differences + outcome.Problems.Count + outcome.Differences, "rows", 0),
            ];
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<(double Seconds, ImportReport Report)> ImportAsync(InventoryDatabase database, string folder, bool trial)
    {
        await using var db = database.NewContext();
        var caller = new JobsCaller("jobs", "bench");
        var import = new ImportHistory(
            caller, new UnitOfWork(db, caller, InventoryDatabase.Server, TimeProvider.System), new ImportStore(db, new PeopleStore(db)), new SqlDocumentStore(db),
            new LegacyFolder(folder), new PanelSettingsStore(db, caller, TimeProvider.System), new ReferenceClock(), TimeProvider.System);
        var watch = Stopwatch.StartNew();
        var report = await import.ExecuteAsync(trial, default);
        return (Math.Round(watch.Elapsed.TotalSeconds, 1), report);
    }

    private sealed class ReferenceClock : IClock
    {
        public DateOnly Today => SyntheticInventory.ReferenceDate;
    }
}
