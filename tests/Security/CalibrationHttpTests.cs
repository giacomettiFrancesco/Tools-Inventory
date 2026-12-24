using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.DevAuth;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Infrastructure;
using Xunit;

namespace ToolsInventory.Tests.Security;

public class CalibrationHttpTests
{
    private const string Page = "/strumenti/1/taratura";
    private static readonly DateOnly Today = new RomeClock(TimeProvider.System).Today;
    private static readonly byte[] Pdf = [.. "%PDF-1.7\n"u8, .. RandomNumberGenerator.GetBytes(200_000)];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-021")]
    [Trait("Req", "FR-022")]
    public async Task A_calibration_is_recorded_and_its_document_comes_back_identical()
    {
        await using var site = await StartAsync();
        Assert.Contains("Da tarare", (await site.GetAsync("lettore", "/strumenti/1")).Body, StringComparison.Ordinal);
        // The operator is whoever is connected, whatever the form says.
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore", ("OperatorName", "Qualcun altro"), ("Operator", "Qualcun altro"))).Status);

        var card = await site.GetAsync("lettore", "/strumenti/1");
        var due = Today.AddMonths(12).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        Assert.All(["Valido", due, "SIM\\operatore", "In tolleranza", "Idoneo", "certificato.pdf", "<strong>Ultima</strong>"], text => Assert.Contains(text, card.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("Qualcun altro", card.Body, StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        var id = await db.Calibrations.Select(c => c.Id).SingleAsync(Token);
        using var open = await DownloadAsync(site, "lettore", $"/tarature/{id}/documenti/1");
        Assert.Equal(SHA256.HashData(Pdf), SHA256.HashData(await open.Content.ReadAsByteArrayAsync(Token)));
        Assert.Equal(("application/pdf", "inline", (long)Pdf.Length),
            (open.Content.Headers.ContentType?.MediaType, open.Content.Headers.ContentDisposition?.DispositionType, open.Content.Headers.ContentLength));
        Assert.Equal("nosniff", Assert.Single(open.Headers.GetValues("X-Content-Type-Options")));
        using var saved = await DownloadAsync(site, "lettore", $"/tarature/{id}/documenti/1?scarica=true");
        Assert.Equal("attachment", saved.Content.Headers.ContentDisposition?.DispositionType);

        Assert.Equal(["Calibration", "CalibrationDocument"], (await db.AuditEntries.Select(e => e.Entity).ToListAsync(Token)).Order());
    }

    [Theory]
    [Trait("Req", "FR-020")]
    [InlineData("InTolerance", "", "Scegli l'esito")]
    [InlineData("Suitable", "", "Scegli la decisione")]
    [InlineData("Suitable", "forse", "Valore non valido")]
    [InlineData("Date", "", "Obbligatoria")]
    [InlineData("Date", "tomorrow", "futura")]
    [InlineData("Date", "0026-12-23", "Controlla l'anno")]
    [InlineData("Suitable", "false", "in contrasto")]
    [InlineData("RequestId", "00000000-0000-0000-0000-000000000000", "Ricaricala")]
    public async Task Without_every_required_value_nothing_is_saved(string field, string value, string message)
    {
        await using var site = await StartAsync();
        var text = value == "tomorrow" ? Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : value;
        var response = await RecordAsync(site, "operatore", (field, text));
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Contains(message, response.Body, StringComparison.Ordinal);
        await AssertNothingSavedAsync(site);
    }

    [Theory]
    [Trait("Req", "FR-020")]
    [Trait("Req", "SEC-07")]
    [InlineData("none", "obbligatorio")]
    [InlineData("empty", "vuoto")]
    [InlineData("renamed", "non è un PDF")]
    [InlineData("extension", "non è un PDF")]
    [InlineData("short", "non è un PDF")]
    [InlineData("large", "supera 25 MB")]
    public async Task Only_a_real_pdf_within_the_limit_is_accepted(string kind, string message)
    {
        await using var site = await StartAsync();
        var (name, content) = kind switch
        {
            "empty" => ("a.pdf", Array.Empty<byte>()),
            "renamed" => ("a.pdf", "MZ program renamed to look like a document"u8.ToArray()),
            "extension" => ("a.html", Pdf),
            "short" => ("a.pdf", "%PD"u8.ToArray()),
            "large" => ("a.pdf", [.. Pdf, .. new byte[CalibrationDocument.MaximumBytes]]),
            _ => ("", (byte[]?)null),
        };
        var response = await SendAsync(site, "operatore", Page, Fields(), name, content);
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Contains(message, response.Body, StringComparison.Ordinal);
        await AssertNothingSavedAsync(site);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-021")]
    public async Task Several_documents_are_kept_in_order_and_each_comes_back_identical()
    {
        await using var site = await StartAsync();
        (string Name, byte[] Content)[] files = [("rapporto.pdf", [.. Pdf, 1]), ("certificato.pdf", Pdf), ("certificato.pdf", [.. Pdf, 2])]; // The same name is allowed.
        var fields = Fields();
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(site, "operatore", Page, fields, files)).Status);
        // Sent again in another order it is the same calibration. With one file less it is not.
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(site, "operatore", Page, fields, [files[2], files[0], files[1]])).Status);
        Assert.Contains("NON sono stati salvati", (await SendAsync(site, "operatore", Page, fields, [files[0], files[1]])).Body, StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        var id = await db.Calibrations.Select(c => c.Id).SingleAsync(Token);
        var card = await site.GetAsync("lettore", "/strumenti/1");
        foreach (var (index, file) in files.Index())
        {
            var address = $"/tarature/{id}/documenti/{index + 1}";
            Assert.Contains($"href=\"{address}\"", card.RawBody, StringComparison.Ordinal);
            using var document = await DownloadAsync(site, "lettore", address);
            Assert.Equal(file.Name, document.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.Equal(file.Content, await document.Content.ReadAsByteArrayAsync(Token));
        }

        foreach (var missing in (int[])[0, 4])
        {
            Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("lettore", $"/tarature/{id}/documenti/{missing}")).Status);
        }

        Assert.Equal([$"{id}/1", $"{id}/2", $"{id}/3"], await db.AuditEntries.Where(e => e.Entity == "CalibrationDocument").Select(e => e.EntityId).Order().ToListAsync(Token));
        Assert.Contains("3 modifiche", (await site.GetAsync("amministratore", $"/admin/audit?entity=CalibrationDocument&entityId={id}")).Body, StringComparison.Ordinal);
        Assert.Matches($"/tarature/{id}/documenti/\\d\"[^>]*>rapporto.pdf</a>(?s:.*?)/tarature/{id}/documenti/\\d\"[^>]*>certificato.pdf</a>", (await site.GetAsync("gestore", $"/tarature/{id}/annulla")).Body);
    }

    [Theory]
    [Trait("Req", "FR-020")]
    [Trait("Req", "SEC-07")]
    [InlineData("false one", "\"secondo.pdf\" non è un PDF")]
    [InlineData("empty one", "\"secondo.pdf\" è vuoto")]
    [InlineData("the same twice", "sono lo stesso documento")]
    [InlineData("too many", "Al massimo 10 file")]
    [InlineData("too large together", "insieme superano 25 MB")]
    public async Task One_wrong_document_among_others_stops_everything(string kind, string message)
    {
        await using var site = await StartAsync();
        (string, byte[])[] files = kind switch
        {
            "false one" => [("primo.pdf", Pdf), ("secondo.pdf", "MZ program"u8.ToArray())],
            "empty one" => [("primo.pdf", Pdf), ("secondo.pdf", [])],
            "the same twice" => [("primo.pdf", Pdf), ("secondo.pdf", Pdf)],
            "too many" => [.. Enumerable.Range(0, 11).Select(i => ($"{i}.pdf", (byte[])[.. "%PDF-1.7\n"u8, (byte)i]))],
            _ => [("primo.pdf", [.. Pdf, .. new byte[13 * 1024 * 1024]]), ("secondo.pdf", [.. Pdf, .. new byte[12 * 1024 * 1024]])],
        };
        var response = await SendAsync(site, "operatore", Page, Fields(), files);
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Contains(message, response.Body, StringComparison.Ordinal);
        await AssertNothingSavedAsync(site);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task Each_calibration_has_its_own_number_and_a_number_is_never_used_twice()
    {
        // The history of the previous application goes on from its last number.
        await using var site = await StartAsync(
            "INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, Origin, CreatedAt) VALUES (1, 1, 22031, '2020-01-01', 2, '2020-01-01'), (2, 1, NULL, '2020-01-02', 2, '2020-01-02'), (3, 1, NULL, '2020-01-03', 2, '2020-01-03');");
        Assert.Equal("22032", await OpenAsync(site, "operatore", Page));
        // Whoever opens the form keeps the number, for one instrument: also after a mistake, and if they open it again.
        Assert.Equal("22033", await OpenAsync(site, "gestore", Page));
        Assert.Equal("22034", await OpenAsync(site, "operatore", "/strumenti/2/taratura"));
        Assert.Contains("data-number>22032<", (await RecordAsync(site, "operatore", ("Date", ""))).RawBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore")).Status);
        Assert.Contains("Taratura n. 22032 registrata", (await site.GetAsync("operatore", "/strumenti/1?salvato=Taratura")).Body, StringComparison.Ordinal);

        // A number of somebody else: the PDF may carry it, so nothing is changed in silence.
        var refused = await RecordAsync(site, "gestore", ("Number", "22032"));
        Assert.Contains("il numero 22032 è stato assegnato", refused.Body, StringComparison.Ordinal);
        Assert.Contains("data-number>22033<", refused.RawBody, StringComparison.Ordinal);
        // Said also when the form comes back for another reason: at the second sending nobody would notice the new number.
        var corrected = await RecordAsync(site, "gestore", ("Number", "22032"), ("Date", ""));
        Assert.All(["il numero 22032 è stato assegnato", "Obbligatoria"], text => Assert.Contains(text, corrected.Body, StringComparison.Ordinal));
        Assert.Contains("La pagina non è valida", (await RecordAsync(site, "gestore", ("Number", ""))).Body, StringComparison.Ordinal);
        Assert.Contains("il numero 22034 è stato assegnato", (await RecordAsync(site, "operatore", ("Number", "22034"))).Body, StringComparison.Ordinal); // Kept for another instrument.

        // A voided one keeps its number.
        await using var db = site.Database.NewContext();
        var id = await db.Calibrations.Where(c => c.Number == 22032).Select(c => c.Id).SingleAsync(Token);
        await site.PostAsync("gestore", $"/tarature/{id}/annulla", ("reason", "Prova"));
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "gestore")).Status);
        Assert.Equal([22031, 22032, 22033], await db.Calibrations.Where(c => c.Number != null).Select(c => c.Number!.Value).Order().ToListAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task From_one_calibration_to_the_next_the_page_says_what_has_been_recorded()
    {
        await using var site = await StartAsync();
        Assert.Contains($"value=\"{Iso(Today)}\"", (await site.GetAsync("operatore", Page)).RawBody, StringComparison.Ordinal); // The day is almost always today.
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore", ("prossimo", "2"))).Status);
        Assert.Contains("Taratura n. 1 di CAL-1 registrata", (await site.GetAsync("operatore", "/strumenti/2/taratura?dopo=1&numero=1")).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("registrata.", (await site.GetAsync("operatore", "/strumenti/2/taratura?dopo=1&numero=7")).Body, StringComparison.Ordinal); // Nobody can make the page lie.

        // Back with the browser, after the second one: it must not be done again.
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(site, "operatore", "/strumenti/2/taratura", Fields(), "certificato.pdf", Pdf)).Status);
        var back = await site.GetAsync("operatore", "/strumenti/2/taratura?dopo=1&numero=1");
        Assert.Contains("già tarato, con la n. 2", back.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Ora tocca a questo", back.Body, StringComparison.Ordinal);

        // "After" means later, although a number that was left over is lower.
        await site.ExecuteAsync("INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, InTolerance, Suitable, Origin, OperatorSid, CreatedAt) VALUES (50, 1, 9, '2020-01-01', 1, 1, 1, 'S', '2020-01-01');");
        Assert.Contains("già tarato, con la n. 2", (await site.GetAsync("operatore", "/strumenti/2/taratura?dopo=1&numero=9")).Body, StringComparison.Ordinal);

        await site.ExecuteAsync("UPDATE app.Instrument SET Condition = 3 WHERE Id = 2;");
        Assert.Contains("è dismesso", (await site.GetAsync("operatore", "/strumenti/2/taratura")).Body, StringComparison.Ordinal); // Before choosing the PDFs.
        Assert.Contains("è dismesso", (await SendAsync(site, "operatore", "/strumenti/2/taratura", Fields(("Number", "")), "certificato.pdf", Pdf)).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task The_card_says_the_number_just_recorded_also_when_it_is_not_the_highest()
    {
        await using var site = await StartAsync();
        Assert.Equal(("1", "2"), (await OpenAsync(site, "operatore", Page), await OpenAsync(site, "gestore", Page)));
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "gestore")).Status);
        Assert.Contains("Taratura n. 2 registrata", (await site.GetAsync("gestore", "/strumenti/1?salvato=Taratura")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore")).Status);
        Assert.Contains("Taratura n. 1 registrata", (await site.GetAsync("operatore", "/strumenti/1?salvato=Taratura")).Body, StringComparison.Ordinal);
    }
    [Theory]
    [Trait("Req", "FR-020")]
    [InlineData("ON")] // As in the databases made by Setup.
    [InlineData("OFF")]
    public async Task People_who_record_together_all_succeed_each_with_its_own_number(string snapshot)
    {
        await using var site = await StartAsync(
            $"""
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
            SELECT n, CONCAT(N'ALTRO-', n), N'Calibro', 1, 1, 1, 1, 12, 1 FROM (VALUES (3), (4), (5), (6), (7), (8)) v(n);
            ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT {snapshot} WITH ROLLBACK IMMEDIATE;
            """);
        var pages = Enumerable.Range(1, 8).SelectMany(i => ((string[])["operatore", "gestore"]).Select(user => (User: user, Page: $"/strumenti/{i}/taratura"))).ToList();
        // All of them open the form, and only then all of them save.
        var open = await Task.WhenAll(pages.Select(async p => (p.User, p.Page, Number: await OpenAsync(site, p.User, p.Page))));
        Assert.Equal(Enumerable.Range(1, 16), open.Select(o => int.Parse(o.Number, CultureInfo.InvariantCulture)).Order());
        var saved = await Task.WhenAll(open.Select(o => SendAsync(site, o.User, o.Page, Fields(("Number", o.Number)), "certificato.pdf", Pdf)));
        Assert.All(saved, r => Assert.Equal(HttpStatusCode.Redirect, r.Status));

        await using var db = site.Database.NewContext();
        Assert.Equal(Enumerable.Range(1, 16), await db.Calibrations.Select(c => c.Number!.Value).Order().ToListAsync(Token));
        Assert.Equal("17", await OpenAsync(site, "operatore", Page));
        Assert.Equal(1, await db.CalibrationNumbers.CountAsync(Token)); // The used ones are not kept twice.
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task A_number_that_nobody_used_goes_to_the_next_one()
    {
        await using var site = await StartAsync();
        Assert.Equal(("1", "2"), (await OpenAsync(site, "operatore", Page), await OpenAsync(site, "gestore", Page)));
        await site.ExecuteAsync("UPDATE app.CalibrationNumber SET ReservedUntil = DATEADD(minute, -1, SYSUTCDATETIME()) WHERE Number = 1;");

        // Late, but nobody has taken it meanwhile: it is still good.
        Assert.Contains("Obbligatoria", (await RecordAsync(site, "operatore", ("Number", "1"), ("Date", ""))).Body, StringComparison.Ordinal);
        await site.ExecuteAsync("UPDATE app.CalibrationNumber SET ReservedUntil = DATEADD(minute, -1, SYSUTCDATETIME()) WHERE Number = 1;");
        Assert.Equal("1", await OpenAsync(site, "gestore", "/strumenti/2/taratura"));
        Assert.Contains("il numero 1 è stato assegnato", (await RecordAsync(site, "operatore", ("Number", "1"))).Body, StringComparison.Ordinal);

        // After an import the numbers go on from there: one left over from before would look like one of the old application.
        await site.ExecuteAsync(
            """
            UPDATE app.CalibrationNumber SET ReservedUntil = DATEADD(minute, -1, SYSUTCDATETIME());
            INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, Origin, CreatedAt) VALUES (1, 1, 500, '2020-01-01', 2, '2020-01-01');
            """);
        Assert.Equal("501", await OpenAsync(site, "operatore", Page));

        // Also for whoever has the form open while the import runs: the files may have that very number.
        await site.ExecuteAsync("INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, Origin, CreatedAt) VALUES (2, 1, 600, '2020-01-02', 2, '2020-01-02');");
        var refused = await RecordAsync(site, "operatore", ("Number", "501"));
        Assert.Contains("il numero 501 è stato assegnato", refused.Body, StringComparison.Ordinal);
        Assert.Contains("data-number>601<", refused.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task A_number_belongs_to_one_person_and_stays_theirs_while_they_save()
    {
        await using var site = await StartAsync("ALTER TABLE app.CalibrationDocument ADD CONSTRAINT CK_Provoked CHECK (FileName <> N'certificato.pdf');");
        Assert.Equal("1", await OpenAsync(site, "operatore", Page));
        Assert.Contains("il numero 1 è stato assegnato", (await RecordAsync(site, "gestore", ("Number", "1"))).Body, StringComparison.Ordinal); // Not used yet, and already not theirs.
        Assert.Contains("il numero 5000 è stato assegnato", (await RecordAsync(site, "gestore", ("Number", "5000"))).Body, StringComparison.Ordinal); // Invented.

        // Kept again when the form is opened again, and when the saving begins: from then on nobody else can be shown it.
        const string late = "UPDATE app.CalibrationNumber SET ReservedUntil = DATEADD(minute, -1, SYSUTCDATETIME()) WHERE Number = 1;";
        await using var db = site.Database.NewContext();
        foreach (var act in (Func<Task>[])[() => OpenAsync(site, "operatore", Page), () => RecordAsync(site, "operatore", ("Number", "1"))])
        {
            await site.ExecuteAsync(late);
            await act();
            Assert.InRange(await db.CalibrationNumbers.Where(n => n.Number == 1).Select(n => n.ReservedUntil).SingleAsync(Token), DateTime.UtcNow.AddHours(11), DateTime.UtcNow.AddHours(13));
        }

        // A page from before the update, or left open for days: nobody has the number, so it is still good.
        await site.ExecuteAsync("ALTER TABLE app.CalibrationDocument DROP CONSTRAINT CK_Provoked; DELETE FROM app.CalibrationNumber;");
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore", ("Number", "1"))).Status);
    }
    [Fact]
    [Trait("Req", "FR-020")]
    public async Task No_number_is_kept_for_what_cannot_be_recorded()
    {
        await using var site = await StartAsync("UPDATE app.Instrument SET Condition = 3 WHERE Id = 2;");
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("operatore", "/strumenti/99/taratura")).Status);
        Assert.DoesNotContain("data-number", (await site.GetAsync("operatore", "/strumenti/2/taratura")).RawBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("lettore", Page)).Status);
        await using var db = site.Database.NewContext();
        Assert.False(await db.CalibrationNumbers.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task If_a_document_cannot_be_saved_nothing_is_saved()
    {
        await using var site = await StartAsync("ALTER TABLE app.CalibrationDocument ADD CONSTRAINT CK_Provoked CHECK (FileName <> N'certificato.pdf');");
        Assert.Equal(HttpStatusCode.InternalServerError, (await RecordAsync(site, "operatore")).Status);
        Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(site, "operatore", Page, Fields(), ("rapporto.pdf", [.. Pdf, 1]), ("certificato.pdf", Pdf))).Status);
        await AssertNothingSavedAsync(site);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task Result_and_decision_may_contradict_each_other_only_with_notes_and_confirmation()
    {
        await using var site = await StartAsync();
        Assert.Contains("spiega il motivo", (await RecordAsync(site, "operatore", ("Suitable", "false"), ("Confirmed", "true"))).Body, StringComparison.Ordinal);
        Assert.Contains("Conferma che", (await RecordAsync(site, "operatore", ("Suitable", "false"), ("Notes", "Cassa rotta"))).Body, StringComparison.Ordinal);
        await AssertNothingSavedAsync(site);

        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore", ("Suitable", "false"), ("Notes", "Cassa rotta <b>"), ("Confirmed", "true"))).Status);
        var card = await site.GetAsync("lettore", "/strumenti/1");
        Assert.Contains("Non idoneo", card.Body, StringComparison.Ordinal);
        Assert.Contains("Cassa rotta &lt;b&gt;", card.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task The_same_form_sent_twice_makes_one_calibration()
    {
        await using var site = await StartAsync();
        var fields = Fields(("Number", await OpenAsync(site, "operatore", Page)));
        var together = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(site, "operatore", Page, fields, "certificato.pdf", Pdf)));
        Assert.All(together, r => Assert.Equal(HttpStatusCode.Redirect, r.Status));
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(site, "operatore", Page, fields, "certificato.pdf", Pdf)).Status);
        await using var db = site.Database.NewContext();
        Assert.Equal(1, await db.Calibrations.CountAsync(Token));
        Assert.Equal(1, await db.CalibrationDocuments.CountAsync(Token));

        // Any difference makes it another calibration, sent from an old page: it must be refused aloud, never lost in silence.
        byte[] otherPdf = [.. Pdf, 1];
        foreach (var (user, page, change, content) in ((string, string, (string, string)[], byte[])[])
        [
            ("operatore", Page, [("InTolerance", "false"), ("Suitable", "false")], Pdf), ("operatore", Page, [("Date", Iso(Today.AddDays(-1)))], Pdf),
            ("operatore", Page, [("Notes", "Altro")], Pdf), ("operatore", Page, [], otherPdf), ("operatore", "/strumenti/2/taratura", [], Pdf), ("gestore", Page, [], Pdf),
        ])
        {
            var changed = new Dictionary<string, string>(fields);
            foreach (var (name, value) in change)
            {
                changed[name] = value;
            }

            var refused = await SendAsync(site, user, page, changed, "certificato.pdf", content);
            Assert.Contains("NON sono stati salvati", refused.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(fields["RequestId"], refused.Body, StringComparison.Ordinal); // The page can be used again.
        }

        Assert.Equal(1, await db.Calibrations.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-022")]
    [Trait("Req", "FR-023")]
    public async Task The_most_recent_valid_calibration_decides_and_voiding_it_brings_back_the_previous_one()
    {
        await using var site = await StartAsync();
        await RecordAsync(site, "operatore", ("Date", Iso(Today.AddDays(-10))), ("InTolerance", "false"), ("Suitable", "false"));
        Assert.Contains("ti-status-error\">Non idoneo", (await site.GetAsync("lettore", "/strumenti/1")).Body, StringComparison.Ordinal);
        await RecordAsync(site, "operatore", ("Date", Iso(Today.AddDays(-10)))); // Same day: the last one recorded counts.
        await RecordAsync(site, "operatore", ("Date", Iso(Today.AddMonths(-13)))); // In the past: it does not count.
        Assert.Contains("ti-status-good\">Valido", (await site.GetAsync("lettore", "/strumenti/1")).Body, StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        var current = await db.Calibrations.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).Select(c => c.Id).FirstAsync(Token);
        var address = $"/tarature/{current}/annulla";
        Assert.Contains("motivo è obbligatorio", (await site.PostAsync("gestore", address, ("reason", " "))).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", address, ("reason", "Strumento sbagliato"))).Status);

        Assert.Contains(site.Events, e => e.Contains($"Calibration: {current}. Instrument: 1", StringComparison.Ordinal) && !e.Contains("sbagliato", StringComparison.Ordinal));
        var again = await site.GetAsync("gestore", address);
        Assert.All(["CAL-1", "già annullata", "certificato.pdf"], text => Assert.Contains(text, again.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("name=\"reason\"", again.Body, StringComparison.Ordinal);

        var card = await site.GetAsync("lettore", "/strumenti/1");
        Assert.Contains("ti-status-error\">Non idoneo", card.Body, StringComparison.Ordinal);
        Assert.Contains($"<s>{Today.AddDays(-10).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}</s>", card.Body, StringComparison.Ordinal);
        Assert.Contains("Strumento sbagliato", card.Body, StringComparison.Ordinal);
        // Its document can still be opened, and it cannot be voided twice.
        using var document = await DownloadAsync(site, "lettore", $"/tarature/{current}/documenti/1");
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Contains("già annullata", (await site.PostAsync("gestore", address, ("reason", "Ancora"))).Body, StringComparison.Ordinal);
        Assert.Equal(1, await db.CalibrationVoids.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-060")]
    [Trait("Req", "SEC-02")]
    public async Task Operators_record_managers_also_void_and_the_others_only_look()
    {
        await using var site = await StartAsync();
        await RecordAsync(site, "gestore");
        await using var db = site.Database.NewContext();
        var id = await db.Calibrations.Select(c => c.Id).SingleAsync(Token);

        foreach (var user in (string[])["lettore", "amministratore"])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, Page)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(site, user)).Status);
        }

        foreach (var user in (string[])["lettore", "operatore", "amministratore"])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, $"/tarature/{id}/annulla")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, $"/tarature/{id}/annulla", ("reason", "x"))).Status);
        }

        foreach (var (user, expected) in ((string?, HttpStatusCode)[])
            [("lettore", HttpStatusCode.OK), ("amministratore", HttpStatusCode.Forbidden), ("esterno", HttpStatusCode.Forbidden), (null, HttpStatusCode.Unauthorized)])
        {
            Assert.Equal(expected, (await site.GetAsync(user, $"/tarature/{id}/documenti/1")).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("lettore", "/tarature/999/documenti/1")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("gestore", "/tarature/999/annulla")).Status);
        Assert.Equal(1, await db.Calibrations.CountAsync(Token));
        Assert.False(await db.CalibrationVoids.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task A_retired_instrument_cannot_be_calibrated()
    {
        await using var site = await StartAsync("UPDATE app.Instrument SET Condition = 3;");
        Assert.Contains("è dismesso", (await RecordAsync(site, "operatore")).Body, StringComparison.Ordinal);
        await AssertNothingSavedAsync(site);
    }

    [Fact]
    [Trait("Req", "SEC-07")]
    public async Task Old_formats_and_hostile_names_are_only_downloaded_and_never_interpreted()
    {
        await using var site = await StartAsync(
            """
            INSERT INTO app.Calibration (Id, InstrumentId, Date, Origin, CreatedAt) VALUES (1, 1, '2020-01-01', 2, '2020-01-01'), (2, 1, '2020-01-02', 2, '2020-01-02');
            INSERT INTO app.CalibrationDocument (CalibrationId, Number, FileName, ContentType, Size, Sha256, Content)
            VALUES (1, 1, N'"><script>.html' + CHAR(13) + CHAR(10) + N'X-Evil: 1', N'text/html', 24, HASHBYTES('SHA2_256', 'x'), CAST('<script>alert(1)</script>' AS varbinary(max)));
            UPDATE app.CalibrationDocument SET Size = DATALENGTH(Content);
            """);
        using var response = await DownloadAsync(site, "lettore", "/tarature/1/documenti/1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.False(response.Headers.Contains("X-Evil") || response.Content.Headers.Contains("X-Evil"));

        var card = await site.GetAsync("lettore", "/strumenti/1");
        Assert.DoesNotContain("\"><script>.html", card.RawBody, StringComparison.Ordinal);
        Assert.Contains("Non registrato", card.Body, StringComparison.Ordinal); // The imported history may lack some values.
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("lettore", "/tarature/2/documenti/1")).Status);
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public async Task Uploads_are_limited_for_each_user_and_opening_the_form_is_not()
    {
        await using var site = await StartAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("operatore", Page)).Status);
            statuses.Add((await RecordAsync(site, "operatore")).Status);
        }

        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.Redirect));
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "gestore")).Status); // Somebody else is not affected.
    }

    [Fact]
    [Trait("Req", "FR-020")]
    public async Task A_line_break_counts_once_as_in_the_browser()
    {
        await using var site = await StartAsync();
        var notes = string.Concat(Enumerable.Repeat(new string('x', 99) + "\r\n", 20)).TrimEnd();
        Assert.Equal(HttpStatusCode.Redirect, (await RecordAsync(site, "operatore", ("Notes", notes))).Status);
        await using var db = site.Database.NewContext();
        Assert.Equal(1_999, (await db.Calibrations.Select(c => c.Notes).SingleAsync(Token))!.Length);
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public async Task Slow_downloads_do_not_keep_the_database_busy_and_are_limited_for_each_user()
    {
        await using var site = await StartAsync();
        await SendAsync(site, "operatore", Page, Fields(), "certificato.pdf", [.. Pdf, .. new byte[4 * 1024 * 1024]]);
        await using var db = site.Database.NewContext();
        var id = await db.Calibrations.Select(c => c.Id).SingleAsync(Token);

        // Twelve browsers that ask and do not read: four are served, eight wait.
        var slow = Enumerable.Range(0, 12).Select(_ => OpenAsync("lettore")).ToList();
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (slow.Count(t => t.IsCompletedSuccessfully) < 4)
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(20), "Four downloads should have started.");
            await Task.Delay(50, Token);
        }

        await Task.Delay(1_000, Token); // The others have time to arrive and to wait for their turn.
        Assert.Equal(4, slow.Count(t => t.IsCompletedSuccessfully));
        using (var refused = await OpenAsync("lettore"))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        }

        // Those four are waiting for their browsers, and no connection waits with them.
        var busy = await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND session_id <> @@SPID AND wait_type = 'ASYNC_NETWORK_IO'").ToListAsync(Token);
        Assert.Equal(0, busy[0]);
        using (var other = await OpenAsync("gestore"))
        {
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        }

        while (slow.Count > 0)
        {
            var next = await Task.WhenAny(slow);
            slow.Remove(next);
            using var served = await next; // Each one that leaves lets the next one in.
            Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        }

        async Task<HttpResponseMessage> OpenAsync(string user)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"/tarature/{id}/documenti/1");
            request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
            return await site.App.GetTestClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Token);
        }
    }

    [Fact]
    [Trait("Req", "FR-022")]
    public async Task The_home_page_counts_what_needs_somebody_to_act()
    {
        await using var site = await StartAsync();
        await RecordAsync(site, "operatore", ("Date", Iso(Today.AddMonths(-14))));
        var home = await site.GetAsync("lettore", "/");
        Assert.Equal(["0", "0", "1", "0", "1"], System.Text.RegularExpressions.Regex.Matches(home.RawBody, "ti-counter-number\">(\\d+)<").Select(m => m.Groups[1].Value));
        Assert.Contains("/strumenti?stato=Expired", home.RawBody, StringComparison.Ordinal);
        Assert.Contains("1 strumento, pagina 1 di 1", (await site.GetAsync("lettore", "/strumenti?stato=Expired")).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("ti-counter", (await site.GetAsync("amministratore", "/")).RawBody, StringComparison.Ordinal);
    }

    private static Task<Site> StartAsync(string? more = null) => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1), (2, N'CAL-2', N'Calibro', 1, 1, 1, 1, 12, 1);
        """ + more);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Fields(params (string Name, string Value)[] changes)
    {
        var fields = new Dictionary<string, string>
        {
            ["RequestId"] = Guid.NewGuid().ToString(),
            ["Date"] = Iso(Today),
            ["InTolerance"] = "true",
            ["Suitable"] = "true",
        };
        foreach (var (name, value) in changes)
        {
            fields[name] = value;
        }

        return fields;
    }

    /// <summary>Opens the form, as a browser does, and returns the number that it shows. One that nobody has if there is no form.</summary>
    internal static async Task<string> OpenAsync(Site site, string user, string page) =>
        System.Text.RegularExpressions.Regex.Match((await site.GetAsync(user, page)).RawBody, "data-number>([0-9]+)<") is { Success: true } shown ? shown.Groups[1].Value : "9999999";

    private static Task<Reply> RecordAsync(Site site, string user, params (string Name, string Value)[] changes) =>
        SendAsync(site, user, Page, Fields(changes), "certificato.pdf", Pdf);

    private static Task<Reply> SendAsync(Site site, string user, string page, Dictionary<string, string> fields, string fileName, byte[]? content) =>
        SendAsync(site, user, page, fields, content is null ? [] : [(fileName, content)]);

    private static async Task<Reply> SendAsync(Site site, string user, string page, Dictionary<string, string> fields, params (string Name, byte[] Content)[] files)
    {
        if (!fields.ContainsKey("Number"))
        {
            fields["Number"] = await OpenAsync(site, user, page);
        }

        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        foreach (var (name, content) in files)
        {
            form.Add(new ByteArrayContent(content), "Document", name);
        }

        return await site.SendFormAsync(user, page, form);
    }

    private static async Task<HttpResponseMessage> DownloadAsync(Site site, string user, string address)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        return await site.App.GetTestClient().SendAsync(request, Token);
    }

    private static async Task AssertNothingSavedAsync(Site site)
    {
        await using var db = site.Database.NewContext();
        Assert.False(await db.Calibrations.AnyAsync(Token));
        Assert.False(await db.CalibrationDocuments.AnyAsync(Token));
        Assert.False(await db.AuditEntries.AnyAsync(Token));
    }
}
