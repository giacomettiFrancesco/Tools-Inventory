using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Import;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>The import of the history with real files and a real database, as the account of the jobs.</summary>
public sealed class ImportTests : IAsyncLifetime
{
    private const string Instruments = "legacy_id;code;description;type;manufacturer;model;serial;range;resolution;department;location;interval_months;condition;responsible_login;notes\n";
    private const string Calibrations = "legacy_id;instrument_legacy_id;date;in_tolerance;suitable;operator_name;notes;due_date\n";
    private const string Documents = "calibration_legacy_id;relative_path;original_name\n";
    private const string GoodInstrument = "1;A-1;Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;";
    private const string GoodCalibration = "10;1;2026-01-31;true;true;M. Prova;;";
    private static readonly string Samples = Path.Combine(AppContext.BaseDirectory, "import");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"ti-import-{Guid.NewGuid():N}");
    private readonly FakeDirectory _directory = new();
    private InventoryDatabase _database = null!;
    private bool _mailOn;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "files"));
        _database = await InventoryDatabase.CreateAsync(null, Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task The_trial_says_what_would_happen_and_writes_nothing()
    {
        var before = await CountRowsAsync();
        var report = await ImportAsync(trial: true, Samples);

        Assert.Empty(report.Problems);
        Assert.False(report.Written);
        Assert.Equal([("Strumenti", 6, 0, 6), ("Tarature", 7, 0, 7), ("Documenti", 5, 0, 5)], report.Counts.Select(c => (c.Name, c.InFiles, c.AlreadyHere, c.Added)));
        Assert.Equal(0, report.Differences);
        Assert.Equal(before, await CountRowsAsync());
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-051")]
    [Trait("Req", "FR-052")]
    public async Task The_samples_are_imported_whole_and_only_once()
    {
        var report = await ImportAsync(trial: false, Samples);
        Assert.True(report.Written);
        Assert.Empty(report.Problems);
        Assert.Equal(6, report.Reconciliation.Count);
        Assert.All(report.Reconciliation, r => Assert.True(r.Matches, r.ToString()));
        Assert.Equal(new DateOnly(2026, 2, 28), report.Reconciliation.Single(r => r.Code == "MIC-001").DueDate); // The last written of the same day.

        await using (var db = _database.NewContext())
        {
            var thermometer = await db.Instruments.SingleAsync(i => i.Code == "TER-001", Token);
            Assert.Equal("Sonda detta \"lunga\".\nCambiare la batteria.", thermometer.Notes);
            Assert.Equal((InstrumentCondition.OutOfService, "-20-200 °C", (int?)12), (thermometer.Condition, thermometer.Range, thermometer.IntervalMonths));
            var level = await db.Instruments.SingleAsync(i => i.Code == "LIV-001", Token);
            Assert.Equal((false, (int?)null, "Livella 1/2\""), (level.SubjectToCalibration, level.IntervalMonths, level.Description));

            var unknown = await db.Calibrations.SingleAsync(c => c.LegacyId == "5005", Token);
            Assert.Equal((null, null, null, CalibrationOrigin.Imported), (unknown.InTolerance, unknown.Suitable, unknown.OperatorName, unknown.Origin));
            Assert.Equal(["Gestore Di Prova", "Operatore Di Prova"], await db.Assignments.Select(a => a.PersonNameSnapshot).OrderBy(n => n).ToListAsync(Token));
            Assert.Equal(1, await db.Departments.CountAsync(d => d.Name == "Officina", Token));

            foreach (var (legacyId, number, file, type) in new[] { ("5002", 1, "2025/5002.pdf", "application/pdf"), ("5002", 2, "2025/5002-rapporto.pdf", "application/pdf"), ("5005", 1, "foto.png", "image/png") })
            {
                var id = await db.Calibrations.Where(c => c.LegacyId == legacyId).Select(c => c.Id).SingleAsync(Token);
                var document = await db.CalibrationDocuments.SingleAsync(d => d.CalibrationId == id && d.Number == number, Token);
                var original = await File.ReadAllBytesAsync(Path.Combine(Samples, "files", file), Token);
                using var stored = new MemoryStream();
                Assert.True(await new SqlDocumentStore(db).CopyToAsync(id, number, stored, Token));
                Assert.Equal(original, stored.ToArray());
                Assert.Equal(SHA256.HashData(original), document.Sha256);
                Assert.Equal(type, document.ContentType);
            }

            Assert.True(await db.AuditEntries.AnyAsync(e => e.Operation == "ImportHistory" && e.Entity == "Calibration", Token));
        }

        var rows = await CountRowsAsync();
        var again = await ImportAsync(trial: false, Samples);
        Assert.All(again.Counts, c => Assert.Equal((c.InFiles, 0), (c.AlreadyHere, c.Added)));
        Assert.Equal(0, again.Differences);
        Assert.Equal(rows, await CountRowsAsync());
    }

    [Theory]
    [Trait("Req", "FR-050")]
    [InlineData("instruments.csv", ";A-2;Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;", "legacy_id")]
    [InlineData("instruments.csv", "2;A-1;Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;", "code")] // Code used by the first row.
    [InlineData("instruments.csv", "1;A-2;Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;", "legacy_id")]
    [InlineData("instruments.csv", "2;A-2;;Calibro;;;;;;Officina;Armadio;12;in_use;;", "description")]
    [InlineData("instruments.csv", "2;A-2;Calibro;Calibro;;;;;;Officina;Armadio;0;in_use;;", "interval_months")]
    [InlineData("instruments.csv", "2;A-2;Calibro;Calibro;;;;;;Officina;Armadio;12;rotto;;", "condition")]
    [InlineData("instruments.csv", "2;A-2;Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;;", null)] // One value too many.
    [InlineData("instruments.csv", "2;A-2;\"Calibro\" lungo;Calibro;;;;;;Officina;Armadio;12;in_use;;", null)]
    [InlineData("instruments.csv", "2;A-2;\"Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;", null)] // Quotes never closed.
    [InlineData("calibrations.csv", "11;9;2026-01-31;true;true;;;", "instrument_legacy_id")]
    [InlineData("calibrations.csv", "11;1;31/01/2026;true;true;;;", "date")]
    [InlineData("calibrations.csv", "11;1;2027-03-16;true;true;;;", "date")] // Tomorrow, for the test.
    [InlineData("calibrations.csv", "11;1;;true;true;;;", "date")]
    [InlineData("calibrations.csv", "11;1;2026-01-31;sì;true;;;", "in_tolerance")]
    [InlineData("calibrations.csv", "10;1;2026-01-31;true;true;;;", "legacy_id")]
    [InlineData("documents.csv", "99;a.pdf;a.pdf", "calibration_legacy_id")]
    [InlineData("documents.csv", "10;manca.pdf;a.pdf", "relative_path")]
    [InlineData("documents.csv", "10;vuoto.pdf;a.pdf", "relative_path")]
    [InlineData("documents.csv", "10;a.pdf;programma.exe", "original_name")]
    public async Task A_wrong_row_is_reported_with_its_place_and_blocks_everything(string file, string row, string? column)
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "a.pdf"), "%PDF-1.4", Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "vuoto.pdf"), "", Token);
        await PrepareAsync(
            GoodInstrument + "\n" + (file == "instruments.csv" ? row : ""), GoodCalibration + "\n" + (file == "calibrations.csv" ? row : ""), file == "documents.csv" ? row : "");
        var before = await CountRowsAsync();
        var report = await ImportAsync(trial: false);

        var problem = Assert.Single(report.Problems, p => p.IsBlocking);
        Assert.Equal((file, file == "documents.csv" ? 2 : 3, column), (problem.File, problem.Line, problem.Column));
        Assert.False(report.Written);
        Assert.Equal(before, await CountRowsAsync());
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task All_the_mistakes_are_found_in_one_go()
    {
        await PrepareAsync("1;;;Calibro;;;;;;Officina;Armadio;x;in_use;;\n\n\n2;B;B;B;;;;;;B;B;;boh;;", "10;1;ieri;true;true;;;");
        var report = await ImportAsync(trial: true);
        Assert.Equal(
            [("instruments.csv", 2, "code"), ("instruments.csv", 2, "description"), ("instruments.csv", 2, "interval_months"), ("instruments.csv", 5, "condition"),
                ("calibrations.csv", 2, "instrument_legacy_id"), ("calibrations.csv", 2, "date")],
            report.Problems.Select(p => (p.File, p.Line ?? 0, p.Column ?? "")));
    }

    [Theory]
    [Trait("Req", "FR-050")]
    [InlineData("legacy_id,code,description", "Mancano le colonne")]
    [InlineData("", "vuoto")]
    [InlineData(null, "non c'è")]
    public async Task A_file_that_is_not_what_it_should_be_is_reported(string? instruments, string expected)
    {
        await PrepareAsync("", "");
        var path = Path.Combine(_folder, "instruments.csv");
        File.Delete(path);
        if (instruments is not null)
        {
            await File.WriteAllTextAsync(path, instruments, Token);
        }

        Assert.Contains(expected, Assert.Single((await ImportAsync(trial: true)).Problems).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task Another_encoding_or_version_is_refused_and_a_mark_at_the_start_is_not_a_problem()
    {
        await PrepareAsync(GoodInstrument.Replace("Officina", "Qualità", StringComparison.Ordinal), "");
        var path = Path.Combine(_folder, "instruments.csv");
        var text = await File.ReadAllTextAsync(path, Token);
        await File.WriteAllTextAsync(path, text.ReplaceLineEndings("\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), Token);
        Assert.Empty((await ImportAsync(trial: true)).Problems);

        foreach (var wrong in new[] { Encoding.Latin1.GetBytes(text), [.. Encoding.UTF8.Preamble, .. Encoding.Latin1.GetBytes(text)], [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)] })
        {
            await File.WriteAllBytesAsync(path, wrong, Token);
            Assert.Contains("UTF-8", Assert.Single((await ImportAsync(trial: true)).Problems).Message, StringComparison.Ordinal);
        }

        await File.WriteAllTextAsync(path, text, Token);
        foreach (var (manifest, refused) in new[] { ("{\"version\":2}", true), ("versione 1", true), ("[]", true), ("{\"version\":1}", false) })
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "manifest.json"), manifest, Token);
            Assert.Equal(refused, (await ImportAsync(trial: true)).Blocking == 1);
        }
    }

    [Theory]
    [Trait("Req", "FR-051")]
    [InlineData("../segreto.pdf")]
    [InlineData("..\\segreto.pdf")]
    [InlineData("sotto/../../segreto.pdf")]
    [InlineData("/segreto.pdf")]
    [InlineData("\\\\server\\dati\\segreto.pdf")]
    [InlineData("C:\\segreto.pdf")]
    [InlineData("C:segreto.pdf")]
    [InlineData("a.pdf:nascosto")]
    [InlineData("collegata/segreto.pdf")]
    [InlineData("collegamento.pdf")]
    public async Task A_path_that_leads_outside_the_folder_is_refused(string path)
    {
        var outside = Path.Combine(_folder, "fuori");
        Directory.CreateDirectory(outside);
        foreach (var file in new[] { Path.Combine(outside, "segreto.pdf"), Path.Combine(_folder, "segreto.pdf"), Path.Combine(_folder, "files", "a.pdf") })
        {
            await File.WriteAllTextAsync(file, "%PDF-1.4 riservato", Token);
        }

        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_folder, "files", "collegata"), outside);
            File.CreateSymbolicLink(Path.Combine(_folder, "files", "collegamento.pdf"), Path.Combine(outside, "segreto.pdf"));
        }
        catch (IOException) when (OperatingSystem.IsWindows() && path.StartsWith("colleg", StringComparison.Ordinal))
        {
            Assert.Skip("Creating links needs an elevated shell.");
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            // The other paths do not need the links.
        }

        await PrepareAsync(GoodInstrument, GoodCalibration, $"10;{path};a.pdf");
        var report = await ImportAsync(trial: false);
        Assert.Contains("non è ammesso", Assert.Single(report.Problems, p => p.IsBlocking).Message, StringComparison.Ordinal);
        Assert.False(report.Written);
        if (path.StartsWith("colleg", StringComparison.Ordinal))
        {
            Assert.Equal(2, report.Problems.Count(p => !p.IsBlocking && p.Message.Contains("è un collegamento", StringComparison.Ordinal))); // Listed even when no row names them.
        }
    }

    [Fact]
    [Trait("Req", "FR-051")]
    public async Task Extra_files_and_false_pdfs_are_listed_and_do_not_block()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "finto.pdf"), "<html>", Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "in più.pdf"), "%PDF-1.4", Token);
        await PrepareAsync(GoodInstrument, GoodCalibration, "10;finto.pdf;certificato.pdf");
        var report = await ImportAsync(trial: false);

        Assert.True(report.Written);
        Assert.Equal(["documents.csv", "files"], report.Problems.Select(p => p.File));
        Assert.Contains("in più.pdf", report.Problems[1].Message, StringComparison.Ordinal);
        await using var db = _database.NewContext();
        Assert.Equal("application/octet-stream", (await db.CalibrationDocuments.SingleAsync(Token)).ContentType); // Never opened in the browser.
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-051")]
    public async Task What_was_missing_is_added_by_the_next_import_and_the_rest_is_not_touched()
    {
        await PrepareAsync(GoodInstrument, GoodCalibration);
        await ImportAsync(trial: false);
        await using (var db = _database.NewContext())
        {
            await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(Operation.ManageInstruments, async t =>
                (await db.Instruments.AsTracking().SingleAsync(t)).Description = "Corretta a mano", Token);
        }

        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "a.pdf"), "%PDF-1.4", Token);
        await PrepareAsync(GoodInstrument, GoodCalibration + "\n11;1;2026-07-31;true;false;;;2027-07-31", "10;a.pdf;a.pdf");
        var report = await ImportAsync(trial: false);

        Assert.Equal([(1, 0), (1, 1), (0, 1)], report.Counts.Select(c => (c.AlreadyHere, c.Added)));
        var difference = Assert.Single(report.Reconciliation);
        Assert.False(difference.Matches);
        Assert.Null(difference.DueDate);
        Assert.Contains("Non idoneo", difference.Note, StringComparison.Ordinal);
        await using var after = _database.NewContext();
        Assert.Equal("Corretta a mano", (await after.Instruments.SingleAsync(Token)).Description);
        Assert.Equal(1, await after.CalibrationDocuments.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-051")]
    public async Task Several_documents_of_a_calibration_are_all_imported_and_later_ones_are_added()
    {
        foreach (var (name, text) in new[] { ("a.pdf", "uno"), ("b.pdf", "due"), ("c.pdf", "uno"), ("d.pdf", "tre") })
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "files", name), "%PDF-1.4 " + text, Token);
        }

        // Two different ones with the same name are kept, two equal ones are not.
        await PrepareAsync(GoodInstrument, GoodCalibration, "10;a.pdf;certificato.pdf\n10;b.pdf;certificato.pdf\n10;c.pdf;copia.pdf");
        var first = await ImportAsync(trial: false);
        Assert.Contains("identico", Assert.Single(first.Problems, p => p.File == "documents.csv").Message, StringComparison.Ordinal);
        Assert.Equal(new ImportCount("Documenti", 3, 0, 2, 1), first.Counts[2]);

        await PrepareAsync(GoodInstrument, GoodCalibration, "10;d.pdf;rapporto.pdf\n10;b.pdf;certificato.pdf\n10;a.pdf;certificato.pdf");
        var second = await ImportAsync(trial: false);
        Assert.DoesNotContain(second.Problems, p => p.File == "documents.csv");
        Assert.Equal(new ImportCount("Documenti", 3, 2, 1), second.Counts[2]);

        // A file changed after the import does not replace the one in the archive.
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "d.pdf"), "%PDF-1.4 cambiato", Token);
        var third = await ImportAsync(trial: false);
        Assert.Contains("resta quello di prima", Assert.Single(third.Problems, p => p.File == "documents.csv").Message, StringComparison.Ordinal);
        Assert.Equal(new ImportCount("Documenti", 3, 2, 0, 1), third.Counts[2]);

        await using var db = _database.NewContext();
        var stored = await db.CalibrationDocuments.OrderBy(d => d.Number).ToListAsync(Token);
        Assert.Equal([(1, "certificato.pdf"), (2, "certificato.pdf"), (3, "rapporto.pdf")], stored.Select(d => (d.Number, d.FileName)));
        Assert.All(stored.Zip(["uno", "due", "tre"]), d => Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes("%PDF-1.4 " + d.Second)), d.First.Sha256));
    }

    [Theory]
    [Trait("Req", "FR-051")]
    [InlineData("10;b.pdf;certificato.pdf\n10;b.pdf;rapporto.pdf")]
    [InlineData("10;b.pdf;rapporto.pdf\n10;b.pdf;certificato.pdf")]
    public async Task A_new_document_named_twice_is_stored_even_if_one_name_is_taken(string rows)
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "a.pdf"), "%PDF-1.4 uno", Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "b.pdf"), "%PDF-1.4 due", Token);
        await PrepareAsync(GoodInstrument, GoodCalibration, "10;a.pdf;certificato.pdf");
        await ImportAsync(trial: false);
        await PrepareAsync(GoodInstrument, GoodCalibration, rows);
        Assert.Equal(new ImportCount("Documenti", 2, 0, 1, 1), (await ImportAsync(trial: false)).Counts[2]);
        await using var db = _database.NewContext();
        Assert.Equal(["certificato.pdf", "rapporto.pdf"], await db.CalibrationDocuments.OrderBy(d => d.Number).Select(d => d.FileName).ToListAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task Too_many_documents_for_one_calibration_are_refused()
    {
        var rows = Enumerable.Range(1, LegacyFormat.MaximumDocumentsOfCalibration + 1).ToList();
        foreach (var number in rows)
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "files", $"{number}.pdf"), $"%PDF-1.4 {number}", Token);
        }

        await PrepareAsync(GoodInstrument, GoodCalibration, string.Join('\n', rows.Select(n => $"10;{n}.pdf;{n}.pdf")));
        var problem = Assert.Single((await ImportAsync(trial: true)).Problems);
        Assert.Equal((true, LegacyFormat.MaximumDocumentsOfCalibration + 2), (problem.IsBlocking, problem.Line));
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task The_terms_of_a_loan_are_imported_only_for_what_is_on_loan()
    {
        async Task WriteAsync(params string[] rows) => await File.WriteAllTextAsync(
            Path.Combine(_folder, "instruments.csv"),
            Instruments.Replace("condition;", "condition;condition_since;condition_note;loan_to;loan_return;", StringComparison.Ordinal)
                + string.Join('\n', rows.Select((row, n) => $"{n + 1};L-{n + 1};Calibro;Calibro;;;;;;Officina;Armadio;12;{row};;")), Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "documents.csv"), Documents, Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "calibrations.csv"), Calibrations + GoodCalibration, Token);

        await WriteAsync(
            "on_loan;2026-10-05;;Cantiere Alfa;domani", "on_loan;2026-10-05;;Cantiere Alfa;2999-01-01", $"on_loan;2026-10-05;;{new string('a', 101)};",
            $"on_loan;2026-10-05;{new string('n', 490)};Cantiere Alfa;2026-12-20");
        Assert.Equal(
            [(2, "loan_return"), (3, "loan_return"), (4, "loan_to"), (5, "condition_note")],
            (await ImportAsync(trial: true)).Problems.Where(p => p is { IsBlocking: true, File: "instruments.csv" }).Select(p => (p.Line ?? 0, p.Column ?? "")));

        await WriteAsync("on_loan;2026-10-05;Con custodia;Cantiere Alfa;2026-12-20", "on_loan;2026-10-05;;;2026-12-20", "in_use;;;Cantiere Beta;2026-12-20");
        var problem = Assert.Single((await ImportAsync(trial: false)).Problems);
        Assert.Equal((false, 4, "loan_to"), (problem.IsBlocking, problem.Line, problem.Column));

        await using var db = _database.NewContext();
        DateOnly? back = new DateOnly(2026, 12, 20);
        Assert.Equal([("Cantiere Alfa", back), (null, back), (null, null)], (await db.Instruments.OrderBy(i => i.Code).ToListAsync(Token)).Select(i => (i.LoanTo, i.LoanReturn)));
        Assert.Equal(
            ["A Cantiere Alfa, rientro previsto il 20/12/2026. Con custodia", "Rientro previsto il 20/12/2026"],
            (await db.ConditionChanges.ToListAsync(Token)).OrderBy(c => c.InstrumentId).Select(c => c.Reason));
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task Numbers_and_conditions_of_the_previous_application_are_kept()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "instruments.csv"),
            Instruments.Replace("condition;", "condition;condition_since;condition_note;", StringComparison.Ordinal) + "1;A-1;Calibro;Calibro;;;;;;Officina;Armadio;12;on_loan;2026-10-05;Cantiere Alfa;;", Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "documents.csv"), Documents, Token);
        var header = Calibrations.Replace("date;", "number;date;", StringComparison.Ordinal);
        await CalibrationsAsync("10;1;7;2026-01-31;true;true;;;\n11;1;;2026-02-01;true;true;;;");
        Assert.Empty((await ImportAsync(trial: false)).Problems);

        await using (var db = _database.NewContext())
        {
            var instrument = await db.Instruments.SingleAsync(Token);
            Assert.Equal((InstrumentCondition.OnLoan, new DateOnly(2026, 10, 5), "Cantiere Alfa"), (instrument.Condition, instrument.ConditionSince, instrument.ConditionNote));
            var change = await db.ConditionChanges.SingleAsync(Token); // The loan stays in the history when the instrument comes back.
            Assert.Equal((InstrumentCondition.InUse, InstrumentCondition.OnLoan, new DateOnly(2026, 10, 5), "Cantiere Alfa"), (change.From, change.To, change.Since, change.Reason));
            Assert.Equal((null, null), (instrument.LoanTo, instrument.LoanReturn));
            Assert.Equal([null, 7], await db.Calibrations.Select(c => c.Number).Order().ToListAsync(Token));
        }

        // The same rows again are not a repetition of the number. Another calibration with it is.
        await CalibrationsAsync("10;1;7;2026-01-31;true;true;;;\n12;1;7;2026-02-02;true;true;;;\n13;1;0;2026-02-02;true;true;;;\n14;1;8;2026-02-02;true;true;;;\n15;1;8;2026-02-02;true;true;;;");
        var problems = (await ImportAsync(trial: false)).Problems;
        Assert.Equal([(3, "number"), (3, "number"), (4, "number"), (6, "number")], problems.Select(p => (p.Line ?? 0, p.Column ?? "")));

        // A date in the wrong column would move the sequence for ever. A number added later does not enter by itself.
        await CalibrationsAsync("10;1;8;2026-01-31;true;true;;;\n12;1;20260131;2026-02-02;true;true;;;\n13;1;5000;2026-02-02;true;true;;;");
        Assert.Equal(
            [(2, false), (3, true), (4, false)], (await ImportAsync(trial: true)).Problems.OrderBy(p => p.Line).Select(p => (p.Line ?? 0, p.IsBlocking)));

        Task CalibrationsAsync(string rows) => File.WriteAllTextAsync(Path.Combine(_folder, "calibrations.csv"), header + rows, Token);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task A_calibration_recorded_during_the_import_does_not_take_a_number_of_the_files()
    {
        // 450 calibrations are written in three pieces. The two of the last day are of the same instrument: the second one counts.
        var rows = Enumerable.Range(1, 448).Select(n => $"{n};1;{n};2025-01-01;true;true;;;").Append("449;1;900;2026-01-31;false;false;;;").Append("450;1;899;2026-01-31;true;true;;;");
        await File.WriteAllTextAsync(Path.Combine(_folder, "calibrations.csv"), Calibrations.Replace("date;", "number;date;", StringComparison.Ordinal) + string.Join('\n', rows), Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "instruments.csv"), Instruments + GoodInstrument, Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "documents.csv"), Documents, Token);

        // Somebody records one as soon as the first piece is there.
        await using var trigger = _database.NewContext();
        await trigger.Database.ExecuteSqlRawAsync(
            """
            CREATE TRIGGER app.SomebodyRecords ON app.Calibration AFTER INSERT AS
            IF NOT EXISTS (SELECT 1 FROM app.Calibration WHERE Id = 999999) AND TRIGGER_NESTLEVEL() = 1
                INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, InTolerance, Suitable, Origin, OperatorSid, CreatedAt)
                SELECT 999999, MIN(InstrumentId), (SELECT MAX(Number) + 1 FROM app.Calibration), '2024-01-01', 1, 1, 1, 'S', SYSUTCDATETIME() FROM inserted;
            """, Token);
        Assert.True((await ImportAsync(trial: false)).Written);

        Assert.Equal(901, await trigger.Calibrations.Where(c => c.Id == 999999).Select(c => c.Number).SingleAsync(Token));
        var last = await trigger.Calibrations.OrderByDescending(c => c.Date).ThenByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).FirstAsync(Token);
        Assert.Equal("450", last.LegacyId);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task A_code_written_by_hand_in_the_archive_is_not_taken_over()
    {
        await PrepareAsync(GoodInstrument, "");
        await ImportAsync(trial: false);
        await PrepareAsync("2;a-1;Altro;Calibro;;;;;;Officina;Armadio;12;in_use;;", "");
        Assert.Equal("code", Assert.Single((await ImportAsync(trial: false)).Problems, p => p.IsBlocking).Column);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task Texts_that_the_database_considers_equal_are_equal_already_in_the_trial()
    {
        const string rest = ";;;;;;Officina;Armadio;12;in_use;;";
        await PrepareAsync($"1;A-1;Uno;Straße{rest}\n2;A-2;Due;Strasse{rest}\n3;A-3;Tre;STRASSE{rest}", "");
        Assert.Empty((await ImportAsync(trial: true)).Problems);
        Assert.True((await ImportAsync(trial: false)).Written);
        await using (var db = _database.NewContext())
        {
            Assert.Equal("Straße", (await db.InstrumentTypes.SingleAsync(Token)).Name);
        }

        // The accent as one character and as two; a wide digit; an identifier that differs in case.
        await PrepareAsync($"10;Qualit\u00E0;Uno;B{rest}\n11;Qualita\u0300;Due;B{rest}\n12;A-\uFF11;Tre;B{rest}\nx;X-1;Uno;B{rest}\nX;X-2;Due;B{rest}", "");
        var problems = (await ImportAsync(trial: true)).Problems;
        Assert.Equal([(3, "code"), (4, "code"), (6, "legacy_id")], problems.Select(p => (p.Line ?? 0, p.Column ?? "")));
        Assert.Contains("stesso testo", problems[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-052")]
    public async Task A_later_trial_compares_with_what_the_archive_says_now()
    {
        await PrepareAsync(GoodInstrument, GoodCalibration + "2027-01-31\n11;1;2025-01-31;true;true;;;");
        Assert.Equal(0, (await ImportAsync(trial: false)).Differences);
        await using (var db = _database.NewContext())
        {
            await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(Operation.ManageInstruments, async t =>
                (await db.Instruments.AsTracking().SingleAsync(t)).IntervalMonths = 6, Token);
        }

        // One calibration is new, one is no longer in the files, and the interval is not the one of the files.
        await PrepareAsync("", GoodCalibration + "2027-01-31\n12;1;2026-02-28;true;true;;;2027-02-28");
        var trial = Assert.Single((await ImportAsync(trial: true)).Reconciliation); // Also without its row in instruments.csv.
        Assert.Equal((2, 3, new DateOnly(2026, 8, 28)), (trial.ExpectedCalibrations, trial.Calibrations, trial.DueDate));
        Assert.Contains("non ci sono più", trial.Note, StringComparison.Ordinal);
        Assert.Equal(trial, Assert.Single((await ImportAsync(trial: false)).Reconciliation));

        await PrepareAsync(GoodInstrument, GoodCalibration + "2027-01-31\n11;1;2025-01-31;true;true;;;\n12;1;2026-02-28;true;true;;;2027-02-28");
        Assert.Contains("più 6 mesi", Assert.Single((await ImportAsync(trial: true)).Reconciliation).Note, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-052")]
    public async Task On_the_same_day_the_last_recorded_counts_whoever_recorded_it()
    {
        await PrepareAsync(GoodInstrument, GoodCalibration);
        await ImportAsync(trial: false);
        await using (var db = _database.NewContext())
        {
            // The site took its block of identifiers before the import: this one is lower.
            var instrument = await db.Instruments.Select(i => i.Id).SingleAsync(Token);
            await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(Operation.RecordCalibration, _ =>
            {
                db.Calibrations.Add(new Calibration
                {
                    Id = 1,
                    InstrumentId = instrument,
                    Date = new DateOnly(2026, 1, 31),
                    InTolerance = false,
                    Suitable = false,
                    OperatorSid = "S-1-5-21-1",
                    OperatorName = "Prova",
                    Origin = CalibrationOrigin.Application,
                    Number = 1,
                    CreatedAt = DateTime.UtcNow.AddMinutes(1),
                });
                return Task.CompletedTask;
            }, Token);
            Assert.False((await db.WithFacts().Select(r => r.Facts.LastSuitable).SingleAsync(Token)));
            Assert.Equal(1, (await new CalibrationStore(db).ListAsync(instrument, Token))[0].Id);
        }

        var difference = Assert.Single((await ImportAsync(trial: true)).Reconciliation);
        Assert.False(difference.Matches);
        Assert.Contains("un'altra", difference.Note, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-052")]
    public async Task A_different_decision_on_the_same_day_is_a_difference()
    {
        await PrepareAsync(GoodInstrument, GoodCalibration);
        await ImportAsync(trial: false);
        await PrepareAsync(GoodInstrument, "11;1;2026-01-31;false;false;;;\n" + GoodCalibration); // Above: in the files the first one still wins.
        var trial = Assert.Single((await ImportAsync(trial: true)).Reconciliation);
        Assert.Equal((true, false, false), (trial.ExpectedSuitable, trial.Suitable, trial.Matches));
        Assert.Equal(trial, Assert.Single((await ImportAsync(trial: false)).Reconciliation));
    }

    [Fact]
    [Trait("Req", "FR-051")]
    public async Task A_document_corrected_after_the_import_is_reported()
    {
        var path = Path.Combine(_folder, "files", "a.pdf");
        await File.WriteAllTextAsync(path, "%PDF-1.4 uno", Token);
        await PrepareAsync(GoodInstrument, GoodCalibration, "10;a.pdf;a.pdf");
        Assert.Empty((await ImportAsync(trial: false)).Problems);
        await File.WriteAllTextAsync(path, "%PDF-1.4 due", Token);
        var problem = Assert.Single((await ImportAsync(trial: false)).Problems);
        Assert.False(problem.IsBlocking);
        Assert.Contains("resta quello di prima", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-051")]
    public async Task A_folder_that_cannot_be_read_is_named_in_the_report()
    {
        var closed = Directory.CreateDirectory(Path.Combine(_folder, "files", "2025")).FullName;
        await File.WriteAllTextAsync(Path.Combine(closed, "a.pdf"), "%PDF-1.4", Token);
        await PrepareAsync(GoodInstrument, GoodCalibration, "10;2025/a.pdf;a.pdf");
        Close();
        try
        {
            var problems = (await ImportAsync(trial: false)).Problems;
            Assert.All(problems, p => Assert.True(p.IsBlocking));
            Assert.Equal(["documents.csv", "files"], problems.Select(p => p.File));
            Assert.Contains("files/2025", problems[1].Message, StringComparison.Ordinal);
        }
        finally
        {
            Open();
        }

        void Close()
        {
            if (OperatingSystem.IsWindows())
            {
                Icacls("/deny", "*S-1-1-0:(RX)");
            }
            else
            {
                File.SetUnixFileMode(closed, UnixFileMode.None);
            }
        }

        void Open()
        {
            if (OperatingSystem.IsWindows())
            {
                Icacls("/remove:d", "*S-1-1-0");
            }
            else
            {
                File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        void Icacls(string action, string value)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"), [closed, action, value]) { CreateNoWindow = true, RedirectStandardOutput = true };
            using var process = Process.Start(start)!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
    }

    [Fact]
    [Trait("Req", "FR-051")]
    public async Task A_document_that_changes_during_the_import_undoes_its_piece()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "files", "a.pdf"), "%PDF-1.4 buono", Token);
        await PrepareAsync(GoodInstrument, GoodCalibration, "10;a.pdf;a.pdf");
        await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(trial: false, source: new ChangingFolder(_folder)));

        await using (var db = _database.NewContext())
        {
            Assert.Equal((0, 0), (await db.Calibrations.CountAsync(Token), await db.CalibrationDocuments.CountAsync(Token)));
        }

        // The next import goes on from where it was.
        Assert.Equal([0, 1, 1], (await ImportAsync(trial: false)).Counts.Select(c => c.Added));
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task Unknown_people_are_a_warning_and_a_silent_directory_blocks()
    {
        await PrepareAsync(GoodInstrument.Replace("in_use;;", "in_use;AZIENDA\\nessuno;", StringComparison.Ordinal) + "\n2;A-2;B;B;;;;;;B;B;12;in_use;disabilitato;", "");
        var report = await ImportAsync(trial: true);
        Assert.Equal([false, false], report.Problems.Select(p => p.IsBlocking));

        _directory.IsDown = true;
        Assert.Contains("Active Directory", Assert.Single((await ImportAsync(trial: false)).Problems).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public void A_transaction_holds_few_calibrations_and_at_most_a_hundred_megabytes()
    {
        const long megabyte = 1024 * 1024;
        LegacyCalibration[] many = [.. Enumerable.Range(1, 450).Select(n => new LegacyCalibration
        {
            Line = n, LegacyId = $"{n}", InstrumentLegacyId = "1", Number = null, Date = default, InTolerance = null, Suitable = null, Operator = null, Notes = null, DueDate = null,
        })];
        Assert.Equal([200, 200, 50], ImportHistory.Pieces(many, _ => 1).Select(p => p.Count));
        Assert.Equal([4, 4, 2], ImportHistory.Pieces(many[..10], _ => 25 * megabyte).Select(p => p.Count));
        Assert.Equal([1, 1], ImportHistory.Pieces(many[..2], _ => 150 * megabyte).Select(p => p.Count)); // One that is too large still goes, alone.
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public void Documents_that_do_not_fit_in_the_database_stop_the_import_before_it_starts()
    {
        const long gigabyte = 1024L * 1024 * 1024;
        Assert.Null(ImportHistory.SpaceProblem(500 * gigabyte, null));
        Assert.Null(ImportHistory.SpaceProblem(9 * gigabyte, 10 * gigabyte));
        var problem = ImportHistory.SpaceProblem(10 * gigabyte, 10 * gigabyte);
        Assert.True(problem?.IsBlocking);
        Assert.Contains("10.240 MB", problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    public async Task Whoever_forgets_the_mail_on_is_warned()
    {
        _mailOn = true;
        await PrepareAsync(GoodInstrument, "");
        Assert.Contains("mail sono accese", Assert.Single((await ImportAsync(trial: true)).Problems, p => !p.IsBlocking).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "SEC-03")]
    public async Task Nobody_can_import_from_the_site()
    {
        await using var db = _database.NewContext();
        var import = Import(db, new TestCaller(Enum.GetValues<AppRole>()), new LegacyFolder(Samples));
        await Assert.ThrowsAsync<AccessDeniedException>(() => import.ExecuteAsync(true, Token));
    }

    [Fact]
    [Trait("Req", "FR-052")]
    public async Task Many_instruments_end_up_with_the_expected_due_date()
    {
        var data = SyntheticInventory.Create(instruments: 1_000, calibrations: 10_000);
        await LegacyExport.WriteAsync(data, _folder, documents: 20, Token);
        var report = await ImportAsync(trial: false);

        Assert.Empty(report.Problems);
        Assert.Equal(1_000, report.Reconciliation.Count);
        Assert.Equal(0, report.Differences);
        var expected = data.Instruments.ToDictionary(i => i.Code, i => data.ExpectedByInstrument[i.Id].DueDate);
        Assert.All(report.Reconciliation, r => Assert.Equal(expected[r.Code], r.DueDate));
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-052")]
    public async Task The_command_leaves_a_workbook_with_problems_and_comparison()
    {
        await PrepareAsync(GoodInstrument.Replace("Calibro;Calibro", "=1+1;Calibro", StringComparison.Ordinal), GoodCalibration.Replace(";;", ";;2026-12-31", StringComparison.Ordinal));
        var reports = Directory.CreateDirectory(Path.Combine(_folder, "rapporti")).FullName;
        await using var services = Services();
        await using var output = new StringWriter();
        await using var db = _database.NewContext();
        var work = new ImportWork(
            new JobRunner(db, InventoryDatabase.Server, TimeProvider.System), services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, reports, output);

        Assert.True(await work.RunAsync(trial: true, Token));
        Assert.Equal(0, await db.JobRuns.CountAsync(Token));
        Assert.True(await work.RunAsync(trial: false, Token));
        Assert.Equal(("import", true), await db.JobRuns.Select(r => new ValueTuple<string, bool?>(r.Command, r.Succeeded)).SingleAsync(Token));
        Assert.Contains("Importato. Differenze da controllare: 1.", output.ToString(), StringComparison.Ordinal);

        using var package = SpreadsheetDocument.Open(Directory.GetFiles(reports, "import-*.xlsx").Single(), false);
        Assert.Equal(["Riepilogo", "Errori e avvisi", "Quadratura"], package.WorkbookPart!.Workbook!.Descendants<Sheet>().Select(s => s.Name!.Value));
        Assert.Contains("più 12 mesi", string.Concat(package.WorkbookPart.WorksheetParts.Select(p => p.Worksheet!.InnerText)), StringComparison.Ordinal);

        await File.AppendAllTextAsync(Path.Combine(_folder, "calibrations.csv"), $"\nx;1;2026-01-31;boh;true;;;\n{new string('y', 40_000)};1;{new string('z', 40_000)};true;true;;;", Token);
        Assert.False(await work.RunAsync(trial: false, Token));
        Assert.Equal((2, 0), (Directory.GetFiles(reports, "import-*.xlsx").Length, Directory.GetFiles(reports, "*.tmp").Length));
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET MaintenanceOn = 1;", Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => work.RunAsync(trial: false, Token));
    }

    private async Task PrepareAsync(string instruments, string calibrations, string documents = "")
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "instruments.csv"), Instruments + instruments, Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "calibrations.csv"), Calibrations + calibrations, Token);
        await File.WriteAllTextAsync(Path.Combine(_folder, "documents.csv"), Documents + documents, Token);
    }

    private async Task<ImportReport> ImportAsync(bool trial, string? folder = null, ILegacySource? source = null)
    {
        await using var db = _database.NewContext();
        await db.Database.OpenConnectionAsync(Token);
        await db.Database.ExecuteSqlRawAsync(
            """
            IF USER_ID('test_jobs') IS NULL CREATE USER test_jobs WITHOUT LOGIN;
            ALTER ROLE ti_jobs ADD MEMBER test_jobs;
            EXECUTE AS USER = 'test_jobs';
            """, Token);
        try
        {
            return await Import(db, new JobsCaller("jobs", "import-1"), source ?? new LegacyFolder(folder ?? _folder)).ExecuteAsync(trial, Token);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("REVERT;", CancellationToken.None);
        }
    }

    private ImportHistory Import(InventoryDbContext db, ICaller caller, ILegacySource source) => new(
        caller, new UnitOfWork(db, caller, InventoryDatabase.Server, TimeProvider.System), new ImportStore(db, new PeopleStore(db)), new SqlDocumentStore(db), source,
        new FixedSettings(_mailOn), new FixedClock(), TimeProvider.System, _directory);

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddDbContext<InventoryDbContext>(o => InventoryDbContext.Configure(o, _database.ConnectionString));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(InventoryDatabase.Server);
        services.AddSingleton<ICaller>(new JobsCaller("jobs", "import-1"));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IPeopleStore, PeopleStore>();
        services.AddSingleton<IPeopleDirectory>(_directory);
        services.AddMail(MailWorld.Options(), new KeyProtection(null, ThisMachine: true));
        services.AddImport(_folder);
        services.AddSingleton<IClock, FixedClock>();
        return services.BuildServiceProvider(validateScopes: true);
    }

    /// <summary>Rows of every table, by name.</summary>
    private async Task<IReadOnlyList<string>> CountRowsAsync()
    {
        await using var db = _database.NewContext();
        return await db.Database.SqlQueryRaw<string>(
            """
            SELECT CONCAT(OBJECT_SCHEMA_NAME(t.object_id), '.', t.name, ' ', SUM(p.rows)) AS Value
            FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1) GROUP BY t.object_id, t.name ORDER BY 1
            """).ToListAsync(Token);
    }

    private sealed class FixedClock : IClock
    {
        public DateOnly Today => SyntheticInventory.ReferenceDate;
    }

    private sealed class FixedSettings(bool mailOn) : IPanelSettings
    {
        public Task<Stored<Rules>> ReadRulesAsync(CancellationToken cancellationToken) => Task.FromResult(new Stored<Rules>(new Rules { MailOn = mailOn }, "", false));

        public Task<Stored<MailServer>> ReadMailServerAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stored<Application.Export.DocumentTexts>> ReadDocumentTextsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(Rules rules, string version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(MailServer server, byte[]? secret, bool keepSecret, string version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(Application.Export.DocumentTexts texts, string version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stored<Application.Administration.AcceptedWarnings>> ReadAcceptedWarningsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(Application.Administration.AcceptedWarnings warnings, string version, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeDirectory : IPeopleDirectory
    {
        private static readonly Dictionary<string, DirectoryPerson> People = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AZIENDA\\operatore"] = Person(1, "Operatore Di Prova", true),
            ["gestore"] = Person(2, "Gestore Di Prova", true),
            ["disabilitato"] = Person(3, "Account Disabilitato", false),
        };

        public bool IsDown { get; set; }

        public Task<DirectoryPerson?> FindByLoginAsync(string login, CancellationToken cancellationToken) =>
            IsDown ? throw new DirectoryUnavailableException("Simulated failure.") : Task.FromResult(People.GetValueOrDefault(login));

        public Task<IReadOnlyList<DirectoryPerson>> SearchAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DirectoryPerson?> FindBySidAsync(string sid, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> objectGuids, CancellationToken cancellationToken) => throw new NotSupportedException();

        private static DirectoryPerson Person(int number, string name, bool enabled) =>
            new(new Guid(number, 0, 0, new byte[8]), $"S-1-5-21-9-9-9-{number}", name, null, null, enabled);
    }

    /// <summary>The file read to be stored is not the one that was examined.</summary>
    private sealed class ChangingFolder(string folder) : ILegacySource
    {
        private readonly LegacyFolder _inner = new(folder);

        public int? ReadVersion(ICollection<ImportProblem> problems) => _inner.ReadVersion(problems);

        public IEnumerable<LegacyLine> Read(string file, IReadOnlyList<string> columns, ICollection<ImportProblem> problems) => _inner.Read(file, columns, problems);

        public Task<LegacyFile> ExamineAsync(string relativePath, CancellationToken cancellationToken) => _inner.ExamineAsync(relativePath, cancellationToken);

        public IReadOnlyList<string> ListDocuments(ICollection<ImportProblem> problems) => _inner.ListDocuments(problems);

        public Stream Open(string relativePath) => new MemoryStream(Encoding.UTF8.GetBytes("%PDF-1.4 altro"));
    }
}
