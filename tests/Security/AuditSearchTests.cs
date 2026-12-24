using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>"Who has changed this instrument?", asked by who knows only its code (FR-061).</summary>
[Trait("Req", "FR-061")]
public class AuditSearchTests
{
    private const string Log = "/admin/audit";
    private static readonly DateOnly Today = new RomeClock(TimeProvider.System).Today;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-011")]
    [Trait("Req", "FR-012")]
    [Trait("Req", "FR-020")]
    public async Task The_code_of_an_instrument_finds_everything_that_has_happened_to_it()
    {
        await using var site = await StartAsync();
        var people = site.App.Services.GetRequiredService<SimulatedDirectory>().Users.ToDictionary(u => u.Login, u => u.Person.Sid);
        var (gestore, operatore) = (people["gestore"], people["operatore"]);
        await SucceedsAsync(site.PostAsync("gestore", "/strumenti/nuovo", ("Code", "CHI-041"), ("Description", "Chiave"), ("TypeId", "1"), ("DepartmentId", "1"), ("LocationId", "1"), ("SubjectToCalibration", "true"), ("IntervalMonths", "12")));
        await using var db = site.Database.NewContext();
        var id = await db.Instruments.Where(i => i.Code == "CHI-041").Select(i => i.Id).SingleAsync(Token);
        await SucceedsAsync(site.PostAsync("gestore", $"/strumenti/{id}?handler=Condition", ("to", "OnLoan"), ("since", Iso(Today)), ("reason", "Cantiere Alfa")));
        await SucceedsAsync(site.PostAsync("gestore", $"/strumenti/{id}/responsabile", ("sid", operatore)));
        await SucceedsAsync(site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", operatore)));
        var person = await db.People.Where(p => p.Sid == operatore).Select(p => p.Id).SingleAsync(Token);
        await SucceedsAsync(site.PostAsync("gestore", "/riassegna", ("da", Text(person)), ("sid", gestore), ("attesi", "2")));
        await site.ExecuteAsync(
            $$"""
            INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, InTolerance, Suitable, Origin, CreatedAt) VALUES (900, {{id}}, 1234, '2026-01-10', 1, 1, 2, '2026-01-10'), (901, 1, 1235, '2026-01-10', 1, 1, 2, '2026-01-10');
            INSERT INTO app.CalibrationDocument (CalibrationId, Number, FileName, ContentType, Size, Sha256, Content) VALUES (900, 1, N'uno.pdf', N'application/pdf', 3, HASHBYTES('SHA2_256', '1'), 0x01);
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId) VALUES
                (900, '2026-01-10', 'S-1', N'SIM\anna', 'RecordCalibration', 'Calibration', N'900', NULL, N'{"InstrumentId":{{id}},"Number":1234,"Suitable":true}', N'r1'),
                (901, '2026-01-10', 'S-1', N'SIM\anna', 'RecordCalibration', 'CalibrationDocument', N'900/1', NULL, N'{"FileName":"uno.pdf"}', N'r1'),
                (902, '2026-01-11', 'S-1', N'SIM\anna', 'RecordCalibration', 'Calibration', N'901', NULL, N'{"InstrumentId":1,"Number":1235}', N'r2');
            """);
        await SucceedsAsync(site.PostAsync("gestore", "/tarature/900/annulla", ("reason", "Registrata per errore")));

        var page = await site.GetAsync("amministratore", $"{Log}?strumento=chi-041");
        var rows = Rows(page.Body);
        Assert.Contains($"{rows.Count} modifiche dello strumento CHI-041", page.Body, StringComparison.Ordinal);
        Assert.All(
            [
                "Creazione dello strumento Strumento CHI-041 ", "Cambio di condizione Strumento CHI-041 Condizione: da In uso a In prestito", "Cambio di condizione Cambio di condizione Strumento CHI-041 ",
                "Cambio di responsabile Responsabile Operatore Di Prova Strumento CHI-041 ", "Riassegnazione in blocco Responsabile Operatore Di Prova Strumento CHI-041 ",
                "Riassegnazione in blocco Responsabile Gestore Di Prova Strumento CHI-041 ", "Registrazione di una taratura Taratura 1234 Strumento CHI-041 ",
                "Certificato allegato a una taratura Certificato 1, taratura 1234 Strumento CHI-041 ", "Annullo di una taratura Annullo, taratura 1234 Strumento CHI-041 ",
            ],
            expected => Assert.Contains(rows, r => r.Contains(expected, StringComparison.Ordinal)));
        Assert.DoesNotContain(rows, r => r.Contains("CAL-1", StringComparison.Ordinal) || r.Contains("Gestione degli strumenti", StringComparison.Ordinal));
        // The single change that came before is not a move of several instruments.
        Assert.Equal(2, rows.Count(r => r.Contains("Riassegnazione in blocco", StringComparison.Ordinal)));

        // Together with the other filters, in the place of the number too, and by number as before.
        Assert.Single(Rows((await site.GetAsync("amministratore", $"{Log}?strumento=CHI-041&entity=Calibration")).Body));
        Assert.Equal(2, Rows((await site.GetAsync("amministratore", $"{Log}?strumento=CHI-041&actor=anna")).Body).Count);
        Assert.Equal(2, Rows((await site.GetAsync("amministratore", $"{Log}?strumento=CHI-041&to=2026-01-31")).Body).Count);
        Assert.Equal(rows.Count, Rows((await site.GetAsync("amministratore", $"{Log}?entityId=CHI-041")).Body).Count);
        Assert.Equal(2, Rows((await site.GetAsync("amministratore", $"{Log}?entityId=900&to=2026-01-31")).Body).Count);
    }

    [Fact]
    public async Task A_code_that_nobody_has_is_not_an_instrument_that_nobody_has_changed()
    {
        await using var site = await StartAsync();
        var unknown = await site.GetAsync("amministratore", $"{Log}?strumento=%3Cb%3E-99");
        Assert.Contains("Nessuno strumento ha il codice <strong><b>-99</strong>", unknown.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", unknown.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Nessuna modifica trovata", unknown.Body, StringComparison.Ordinal);
        Assert.Contains("Nessuna modifica trovata per lo strumento CAL-1.", (await site.GetAsync("amministratore", $"{Log}?strumento=CAL-1")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-060")]
    public async Task The_link_to_the_card_is_only_for_who_may_open_it()
    {
        await using var site = await StartAsync("INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, After, RequestId) VALUES (1, '2026-01-10', 'S-1', N'x', 'ImportHistory', 'Instrument', N'1', N'{\"Code\":\"CAL-1\"}', N'r');");
        var page = await site.GetAsync("amministratore", $"{Log}?strumento=CAL-1");
        Assert.Contains("<span class=\"ti-code\">CAL-1</span>", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/strumenti/1\"", page.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("amministratore", "/strumenti/1")).Status);

        // The same person is now a reader as well.
        await site.ExecuteAsync($"UPDATE app.RoleMapping SET GroupSid = '{SimulatedDirectory.GroupSid(AppRole.Administrator)}' WHERE Role = 1;");
        site.App.Services.GetRequiredService<IInstallationMonitor>().Invalidate();
        Assert.Contains("<a class=\"ti-code\" href=\"/strumenti/1\">CAL-1</a>", (await site.GetAsync("amministratore", $"{Log}?strumento=CAL-1")).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Names_take_the_place_of_the_numbers_and_no_english_word_is_left()
    {
        await using var site = await StartAsync(
            """
            INSERT INTO app.Department (Id, Name, IsActive) VALUES (2, N'Montaggio', 1);
            INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, AccountState) VALUES (5, NEWID(), 'S-5', N'Rosa Verdi', 1);
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId) VALUES
                (1, '2026-01-10', 'S-1', N'x', 'ManageInstruments', 'Instrument', N'1', N'{"DepartmentId":1,"LocationId":77}', N'{"DepartmentId":2,"LocationId":1}', N'r1'),
                (2, '2026-01-10', 'S-1', N'x', 'ManageInstruments', 'Department', N'2', N'{"Name":"Prima"}', N'{"Name":"Montaggio"}', N'r2'),
                (3, '2026-01-10', 'S-1', N'x', 'AlignPeople', 'Person', N'5', N'{"AccountState":"Enabled"}', N'{"AccountState":"Disabled"}', N'r3'),
                (4, '2026-01-10', 'S-1', N'x', 'Export', 'Export', N'list', NULL, N'{"Title":"Elenco strumenti","Format":"Xlsx","Rows":3}', N'r4'),
                (5, '2026-01-10', 'S-1', N'x', 'Export', 'Export', N'1', NULL, N'{"Title":"Scheda CAL-1","Format":"Pdf"}', N'r5'),
                (6, '2026-01-10', 'S-1', N'x', 'ManageOwnTemplates', 'ExportTemplateRow', N'9', NULL, N'{"Name":"Mio","Definition":"{\"Title\":\"Elenco\",\"Conditions\":[{\"Field\":\"status\",\"Operator\":\"AnyOf\",\"Values\":[\"Valid\"]}],\"Columns\":[\"code\",\"dueDate\"],\"Sort\":\"Code\",\"Descending\":false,\"Landscape\":true,\"Content\":\"Instruments\"}"}', N'r6'),
                (7, '2026-01-10', 'S-1', N'x', 'Administer', 'Installation', N'1', N'{"MaintenanceOn":false}', N'{"MaintenanceOn":true}', N'r7'),
                (8, '2026-01-10', 'S-1', N'x', 'Administer', 'AppearanceRow', N'4', NULL, N'{"AppName":"Prova","Font":"PlexSans","DefaultTheme":"System","PublishedAt":"2026-01-10T00:00:00"}', N'r8'),
                (9, '2026-01-10', 'S-1', N'x', 'Administer', 'AppearanceImage', N'3', NULL, N'{"Format":"Png","Content":"200 bytes"}', N'r9'),
                (10, '2026-01-10', 'S-1', N'x', 'ManageInstruments', 'Assignment', N'8', N'{"StartedAt":"2026-01-10T11:00:00","AssignedBy":"x"}', N'{"StartedAt":"2025-01-10T11:00:00","AssignedBy":"y"}', N'r10'),
                (11, '2026-01-10', 'S-1', N'x', 'ManageInstruments', 'Assignment', N'9', N'{"StartedAt":"2026-01-10T11:00:00"}', N'{"StartedAt":"2025-01-11T11:00:00"}', N'r10');
            """);
        var page = await site.GetAsync("amministratore", Log);
        var rows = Rows(page.Body);
        Assert.All(
            [
                "Modifica dei dati Strumento CAL-1 Reparto: da Collaudo a Montaggio Ubicazione: da (numero interno 77) a Armadio 1", "Modifica di una voce di un elenco Reparto Montaggio Nome: da Prima a Montaggio",
                "Allineamento delle persone Persona Rosa Verdi Account: da attivo a account disabilitato", "Esportazione di un elenco Elenco Titolo: Elenco strumenti Formato: Excel", "Esportazione della scheda Scheda Strumento CAL-1 Titolo: Scheda CAL-1 Formato: PDF",
                "Nuovo modello personale Modello di esportazione (numero interno 9) Nome: Mio Contenuto: titolo Elenco; condizioni su Stato; colonne Codice, Prossima scadenza; in ordine di Codice; pagina orizzontale",
                "Correzione di un periodo Responsabile (numero interno 8) Dal: da 10/01/2026 12:00 a 10/01/2025 12:00", "Inizio della manutenzione Installazione Manutenzione: da no a sì", "Pubblicazione dell'aspetto Aspetto (numero interno 4)", "Carattere: IBM Plex Sans", "Nuova immagine dell'aspetto Immagine dell'aspetto (numero interno 3) Formato: PNG Contenuto: 200 byte",
            ],
            expected => Assert.Contains(rows, r => r.Contains(expected, StringComparison.Ordinal)));
        Assert.All((string[])["list", "Xlsx", "PlexSans", "bytes"], word => Assert.DoesNotContain(rows, r => Regex.IsMatch(r, $@"\b{word}\b")));
        // The log is the proof: the number is still there, one click away.
        Assert.Contains("{\"DepartmentId\":1,\"LocationId\":77}", page.Body, StringComparison.Ordinal);
        Assert.Contains("oggetto <code>Department</code>, numero interno <code>2</code>", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_paper_the_filters_in_use_are_written()
    {
        await using var site = await StartAsync("INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, After, RequestId) VALUES (1, '2026-01-10', 'S-1', N'anna', 'ImportHistory', 'Instrument', N'1', N'{}', N'r');");
        Assert.Contains(
            "d-print-block mb-1\">Filtri: strumento CAL-1; dal 01/01/2026; al 31/01/2026; autore anna; oggetto Strumento</p>",
            (await site.GetAsync("amministratore", $"{Log}?strumento=cal-1&from=2026-01-01&to=2026-01-31&actor=anna&entity=Instrument")).Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Filtri:", (await site.GetAsync("amministratore", Log)).Body, StringComparison.Ordinal);
    }

    private static async Task SucceedsAsync(Task<Reply> reply)
    {
        var result = await reply;
        Assert.True(result.Status == HttpStatusCode.Redirect, Regex.Match(result.Body, "role=\"alert\"[^>]*>([^<]*)").Value + result.Status);
    }

    /// <summary>The rows as they are read, without the stored data.</summary>
    private static List<string> Rows(string body)
    {
        var table = Regex.Match(body, "<tbody>.*</tbody>", RegexOptions.Singleline).Value;
        return [.. table.Split("</tr>")[..^1].Select(r => Regex.Replace(Regex.Replace(r, "<details>.*?</details>|<[^>]+>", " ", RegexOptions.Singleline), "\\s+", " ") + " ")];
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Text(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static Task<Site> StartAsync(string more = "") => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (1, N'Calibro', 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition) VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1);
        """ + more);
}
