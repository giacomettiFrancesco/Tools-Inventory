using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ToolsInventory.Infrastructure;
using Xunit;

namespace ToolsInventory.Tests.Security;

public class CardHttpTests
{
    private static readonly DateOnly Today = new RomeClock(TimeProvider.System).Today;

    [Fact]
    [Trait("Req", "FR-005")]
    public async Task The_card_says_everything_once_and_names_what_is_missing()
    {
        await using var site = await StartAsync(
            """
            UPDATE app.Instrument SET Condition = 5, ConditionSince = '2026-10-05', ConditionNote = N'Cantiere Alfa', FirstDueDate = '2030-02-28', Model = N'M6-B', Notes = N'Riga uno' + CHAR(10) + N'Riga due' WHERE Id = 1;
            """);
        var card = await site.GetAsync("lettore", "/strumenti/1");
        Assert.All(["M6-B", "Cantiere Alfa", "12 mesi", "Collaudo", "Armadio 1", "Riga uno\nRiga due"], text => Assert.Equal((text, 1), (text, Regex.Count(card.Body, Regex.Escape(text)))));
        Assert.All(["In prestito dal 05/10/2026", "28/02/2030"], text => Assert.Equal((text, 1), (text, Regex.Count(card.Body, Regex.Escape(text)))));
        Assert.Contains("<dt>Non compilati</dt><dd>Costruttore, Matricola, Campo di misura, Risoluzione</dd>", card.Body, StringComparison.Ordinal);

        // Not away: where it is, since when and why are said among the data.
        await site.ExecuteAsync("UPDATE app.Instrument SET Condition = 2, SubjectToCalibration = 0, IntervalMonths = NULL, FirstDueDate = NULL, Manufacturer = N'a', Serial = N'b', Range = N'c', Resolution = N'd' WHERE Id = 1;");
        var stopped = await site.GetAsync("lettore", "/strumenti/1");
        Assert.All(["Fuori servizio dal 05/10/2026", "Cantiere Alfa", "Non soggetto a taratura"], text => Assert.Contains(text, stopped.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("Non compilati", stopped.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-003")]
    [Trait("Req", "FR-005")]
    public async Task The_calibrations_come_first_and_the_form_of_the_condition_opens_only_when_needed()
    {
        await using var site = await StartAsync();
        var card = (await site.GetAsync("gestore", "/strumenti/1")).RawBody;
        Assert.InRange(card.IndexOf("id=\"tarature\"", StringComparison.Ordinal), 1, card.IndexOf("id=\"responsabili\"", StringComparison.Ordinal));
        Assert.Contains("<details class=\"ti-disclosure mb-3\">", card, StringComparison.Ordinal);
        Assert.Contains("href=\"#to\"", card, StringComparison.Ordinal);

        // Refused: open again, with the message beside what has been typed, and the page starts there.
        var refused = (await site.PostAsync("gestore", "/strumenti/1?handler=Condition", ("to", "OnLoan"), ("since", "2999-01-01"), ("reason", "Da non perdere"))).RawBody;
        Assert.Contains("<details class=\"ti-disclosure mb-3\" open=\"open\">", refused, StringComparison.Ordinal);
        Assert.Matches("<input[^>]*value=\"Da non perdere\"[^>]*autofocus[^>]*aria-describedby=\"condition-problem reason-help\"", refused);
        Assert.Matches("role=\"alert\" id=\"condition-problem\">[^<]*futura", refused);

        var looking = (await site.GetAsync("operatore", "/strumenti/1")).RawBody;
        Assert.All(["<details", "#to", "/responsabile"], text => Assert.DoesNotContain(text, looking, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-020")]
    [Trait("Req", "FR-022")]
    public async Task Before_recording_the_page_says_what_the_due_date_will_be()
    {
        await using var site = await StartAsync();
        const string page = "/strumenti/1/taratura";
        var form = (await site.GetAsync("operatore", page)).Body;
        Assert.Contains($"data-new-due>{Italian(Today.AddMonths(12))}, con data {Italian(Today)} e decisione Idoneo. Nessuna, se è Non idoneo<", form, StringComparison.Ordinal);
        Assert.Contains("<dt>Ultima taratura valida</dt><dd>Nessuna</dd>", form, StringComparison.Ordinal);

        // The last day of a shorter month, as in the rule. The most recent one decides, voided ones excluded.
        Assert.Equal("28/02/2026, con data 28/02/2025 e decisione Idoneo. Nessuna, se è Non idoneo", await DueAsync("2025-02-28"));
        await site.ExecuteAsync(
            """
            UPDATE app.Instrument SET IntervalMonths = 6 WHERE Id = 1;
            INSERT INTO app.Calibration (Id, InstrumentId, Number, Date, InTolerance, Suitable, Origin, CreatedAt) VALUES (1, 1, 1, '2025-03-10', 1, 0, 2, '2025-03-10'), (2, 1, 2, '2025-06-10', 1, 1, 2, '2025-06-10');
            INSERT INTO app.CalibrationVoid (CalibrationId, Reason, VoidedBy, VoidedAt) VALUES (2, N'Prova', N'x', '2025-06-11');
            """);
        Assert.Contains("10/03/2025: in tolleranza, non idoneo", (await site.GetAsync("operatore", page)).Body, StringComparison.Ordinal);
        Assert.Equal("28/02/2026, con data 31/08/2025 e decisione Idoneo. Nessuna, se è Non idoneo", await DueAsync("2025-08-31"));
        Assert.Equal("10/09/2025, con data 10/03/2025 e decisione Idoneo. Nessuna, se è Non idoneo", await DueAsync("2025-03-10")); // Same day: the last one recorded decides.
        Assert.Equal("Non cambia: decide quella del 10/03/2025, più recente", await DueAsync("2025-03-09"));
        foreach (var unusable in (string[])["", "ieri", "0002-01-01", Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)])
        {
            Assert.Equal("Dipende dalla data della taratura", await DueAsync(unusable));
        }

        await site.ExecuteAsync("UPDATE app.Instrument SET SubjectToCalibration = 0, IntervalMonths = NULL WHERE Id = 1;");
        Assert.Equal("Nessuna: lo strumento non è soggetto a taratura", await DueAsync("2025-08-31"));
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("operatore", "/strumenti/99/taratura?handler=Scadenza&data=2025-08-31")).Status);
        Assert.All(["amministratore", "lettore"], user => Assert.Equal(HttpStatusCode.Forbidden, site.GetAsync(user, $"{page}?handler=Scadenza&data=2025-08-31").GetAwaiter().GetResult().Status));

        async Task<string> DueAsync(string date) => (await site.GetAsync("operatore", $"{page}?handler=Scadenza&data={date}")).Body;
    }

    private static string Italian(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static Task<Site> StartAsync(string? more = null) => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1);
        """ + more);
}
