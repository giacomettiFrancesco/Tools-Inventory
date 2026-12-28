using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>The pages of rules, mail server and messages, and the notices born from a calibration.</summary>
public partial class MailHttpTests
{
    private const string Managers = "capo@example.invalid";
    private static readonly DateOnly Today = new RomeClock(TimeProvider.System).Today;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-062")]
    [Trait("Req", "SEC-15")]
    public async Task Rules_are_effective_at_once_and_written_in_the_audit()
    {
        await using var site = await StartAsync($"UPDATE app.Instrument SET FirstDueDate = DATEADD(day, 40, '{Today:yyyy-MM-dd}') WHERE Id = 1;");
        var first = await site.GetAsync("amministratore", "/admin/regole");
        Assert.DoesNotMatch("id=\"MailOn\"[^>]*checked", first.RawBody); // After the installation the switch is off.
        Assert.Contains("Valido", (await site.GetAsync("lettore", "/strumenti/1")).Body, StringComparison.Ordinal);

        var saved = await SaveRulesAsync(site, ("DueSoonDays", "45"), ("MaximumDocumentMegabytes", "1"));
        Assert.Equal(HttpStatusCode.Redirect, saved.Status);
        Assert.Contains("In scadenza", (await site.GetAsync("lettore", "/strumenti/1")).Body, StringComparison.Ordinal);
        Assert.Contains("file, 1 MB in tutto", (await site.GetAsync("operatore", "/strumenti/1/taratura")).Body, StringComparison.Ordinal);
        Assert.Contains("Il file supera 1 MB", (await CalibrateAsync(site, suitable: true, bytes: 1_100_000)).Body, StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        var entry = await db.AuditEntries.SingleAsync(Token);
        Assert.Equal(("Administer", "Setting", "rules", "SIM\\amministratore"), (entry.Operation, entry.Entity, entry.EntityId, entry.ActorName));
        Assert.Contains("45", entry.After, StringComparison.Ordinal);
        Assert.Contains(site.Events, e => e.Contains("Rules", StringComparison.Ordinal) && e.Contains("due soon 45", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "FR-062")]
    [InlineData("DueSoonDays", "0", "Da 1 a 365")]
    [InlineData("DueSoonDays", "molti", "Da 1 a 365")]
    [InlineData("ReminderDaysBefore", "31, 7", "ciascuna tra 0 e")] // Outside the window it would never be used (DEC-010).
    [InlineData("ReminderDaysBefore", "sette", "ciascuna tra 0 e")]
    [InlineData("ReminderDaysBefore", "", "ciascuna tra 0 e")]
    [InlineData("ReminderRepeatDays", "0", "Da 1 a 90")]
    [InlineData("MaximumDocumentMegabytes", "26", "Da 1 a 25")]
    [InlineData("ManagerAddresses", "non un indirizzo", "Un indirizzo per riga")]
    [InlineData("ManagerAddresses", "Capo <capo@example.invalid>", "Un indirizzo per riga")]
    [InlineData("MailOn", "true", "Prima configura il server di posta")]
    public async Task A_rule_that_makes_no_sense_is_refused_beside_its_field(string field, string value, string message)
    {
        await using var site = await StartAsync();
        var refused = await SaveRulesAsync(site, (field, value));
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Contains(message, refused.Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        Assert.False(await db.Settings.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-062")]
    public async Task Two_administrators_do_not_overwrite_each_other()
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await SaveRulesAsync(site, ("DueSoonDays", "40"))).Status);
        var late = await SaveRulesAsync(site, ("DueSoonDays", "50"), ("version", "")); // From a page opened before.
        Assert.Contains("Qualcun altro ha appena cambiato", late.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"40\"", (await site.GetAsync("amministratore", "/admin/regole")).RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-065")]
    [Trait("Req", "FR-034")]
    public async Task The_mail_server_is_saved_and_tried_also_with_the_mail_off()
    {
        await using var relay = new FakeRelay();
        await using var site = await StartAsync();
        Assert.Contains("disabled", TestButton().Match((await site.GetAsync("amministratore", "/admin/posta")).RawBody).Value, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveServerAsync(site, relay.Port)).Status);

        var tried = await site.PostAsync("amministratore", "/admin/posta?handler=Test", ("recipient", "prova@example.invalid"));
        Assert.Contains("ha accettato il messaggio", tried.Body, StringComparison.Ordinal);
        Assert.Equal(["prova@example.invalid"], Assert.Single(relay.Received).Recipients);

        relay.Stop();
        tried = await site.PostAsync("amministratore", "/admin/posta?handler=Test", ("recipient", "prova@example.invalid"));
        Assert.Contains("Il server di posta non risponde", tried.Body, StringComparison.Ordinal);
        var list = await site.GetAsync("amministratore", "/admin/invii");
        Assert.All(["Inviata (1)", "Non inviata (1)", "Il server di posta non risponde", "prova@example.invalid"], t => Assert.Contains(t, list.Body, StringComparison.Ordinal));

        relay.Start();
        await site.PostAsync("amministratore", "/admin/manutenzione", ("on", "true"));
        tried = await site.PostAsync("amministratore", "/admin/posta?handler=Test", ("recipient", "prova@example.invalid"));
        Assert.Contains("Durante la manutenzione", tried.Body, StringComparison.Ordinal);
        Assert.Single(relay.Received);
    }

    [Theory]
    [Trait("Req", "SEC-16")]
    [Trait("Req", "SEC-12")]
    [InlineData("Server", "mail.altrove.example", "non sono ammessi")]
    [InlineData("Server", "127.0.0.1", "non sono ammessi")]
    [InlineData("Server", "localhost.altrove.example", "non sono ammessi")]
    [InlineData("Port", "0", "non sono ammessi")]
    [InlineData("Sender", "a@example.invalid\r\nBcc: b@example.invalid", "indirizzo valido")]
    [InlineData("Sender", "strumenti.@example.invalid", "indirizzo valido")]
    [InlineData("UserName", "utente", "serve la password")] // With the box ticked, as below.
    [InlineData("UserName", "Nome del mittente", "la connessione deve essere cifrata. Se il server di posta non chiede una password, lascia vuoto l'utente")]
    [InlineData("Encryption", "7", "deve essere cifrata")]
    public async Task A_server_that_setup_does_not_allow_is_refused(string field, string value, string message)
    {
        await using var site = await StartAsync();
        var refused = await SaveServerAsync(site, 25, (field, value), ("WithPassword", "true"));
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Contains(message, refused.Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        Assert.False(await db.Settings.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "SEC-17")]
    public async Task The_password_never_comes_back_from_any_page_or_event()
    {
        const string password = "parola-segreta-di-prova";
        await using var site = await StartAsync();
        var changes = new[] { ("Encryption", "StartTls"), ("UserName", "utente"), ("WithPassword", "true"), ("Password", password) };
        // Also when something else is wrong: the form comes back with everything but the password.
        var refused = await SaveServerAsync(site, 25, [.. changes, ("Sender", "")]);
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.DoesNotContain(password, refused.RawBody, StringComparison.Ordinal);

        var saved = await SaveServerAsync(site, 25, changes);
        Assert.Equal(OperatingSystem.IsWindows() ? HttpStatusCode.Redirect : HttpStatusCode.OK, saved.Status); // Elsewhere there is no way to encrypt it.
        foreach (var page in (string[])["/admin/posta", "/admin/audit", "/admin"])
        {
            Assert.DoesNotContain(password, (await site.GetAsync("amministratore", page)).RawBody, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(password, saved.RawBody + string.Join('\n', site.Events), StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("Ce n'è una salvata", (await site.GetAsync("amministratore", "/admin/posta")).Body, StringComparison.Ordinal);
            var moved = await SaveServerAsync(site, 2525, [.. changes.Take(3)]);
            Assert.Contains("scrivi di nuovo la password", moved.Body, StringComparison.Ordinal);
        }
    }

    /// <summary>What a browser had filled in by itself, in fields that nobody sees, is not saved.</summary>
    [Fact]
    [Trait("Req", "FR-065")]
    [Trait("Req", "SEC-17")]
    public async Task Without_the_box_user_and_password_are_ignored()
    {
        await using var site = await StartAsync();
        Assert.DoesNotMatch("id=\"WithPassword\"[^>]*checked", (await site.GetAsync("amministratore", "/admin/posta")).RawBody);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveServerAsync(site, 25, ("UserName", "utente"), ("Password", "parola-segreta-di-prova"))).Status);
        await using var db = site.Database.NewContext();
        var saved = await db.Settings.SingleAsync(Token);
        Assert.Null(saved.Secret);
        Assert.DoesNotContain("utente", saved.Value, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-033")]
    public async Task An_unsuitable_instrument_is_announced_to_managers_and_responsible()
    {
        await using var site = await StartAsync(MailOn);
        await site.PostAsync("gestore", "/strumenti/1/responsabile", ("sid", DevAuth.SimulatedDirectory.GroupSid(0)[..^4] + "1002"));
        Assert.Equal(HttpStatusCode.Redirect, (await CalibrateAsync(site, suitable: true)).Status);
        Assert.Empty(await QueueAsync(site));

        Assert.Equal(HttpStatusCode.Redirect, (await CalibrateAsync(site, suitable: false)).Status);
        var queue = await QueueAsync(site);
        Assert.Equal([Managers, "operatore@example.invalid"], queue.Select(m => m.Recipient).Order());
        Assert.All(queue, m => Assert.Equal((MailKind.NotSuitable, MailState.Pending, "Strumento non idoneo: CAL-1"), (m.Kind, m.State, m.Subject)));

        // An older one changes nothing now, so it is not announced.
        Assert.Equal(HttpStatusCode.Redirect, (await CalibrateAsync(site, suitable: false, date: Today.AddDays(-30))).Status);
        Assert.Equal(2, (await QueueAsync(site)).Count);
    }

    [Fact]
    [Trait("Req", "FR-033")]
    [Trait("Req", "FR-023")]
    public async Task Voiding_a_good_calibration_can_make_the_instrument_unsuitable_again()
    {
        await using var site = await StartAsync(MailOn);
        await CalibrateAsync(site, suitable: false, date: Today.AddDays(-10));
        await CalibrateAsync(site, suitable: true);
        Assert.Single(await QueueAsync(site));
        await using var db = site.Database.NewContext();
        var good = await db.Calibrations.Where(c => c.Suitable == true).Select(c => c.Id).SingleAsync(Token);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", $"/tarature/{good}/annulla", ("reason", "Strumento sbagliato"))).Status);
        Assert.Equal(2, (await QueueAsync(site)).Count);
    }

    [Fact]
    [Trait("Req", "FR-033")]
    public async Task An_unsuitable_instrument_that_returns_to_use_is_announced()
    {
        await using var site = await StartAsync(MailOn);
        await ConditionAsync("OutOfService");
        await CalibrateAsync(site, suitable: false);
        Assert.Empty(await QueueAsync(site)); // Nobody can use it now.
        await ConditionAsync("InUse");
        Assert.Equal(MailKind.NotSuitable, Assert.Single(await QueueAsync(site)).Kind);

        // The same when it becomes subject to calibration again.
        await SubjectAsync("false");
        await SubjectAsync("true");
        Assert.Equal(2, (await QueueAsync(site)).Count);

        async Task ConditionAsync(string to) => Assert.Equal(
            HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/strumenti/1?handler=Condition", ("to", to), ("reason", "Prova"))).Status);

        async Task SubjectAsync(string value)
        {
            var version = Version().Match((await site.GetAsync("gestore", "/strumenti/1/modifica")).Body).Groups[1].Value;
            Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync(
                "gestore", "/strumenti/1/modifica", ("version", version), ("Code", "CAL-1"), ("Description", "Calibro"), ("TypeId", "1"), ("DepartmentId", "1"), ("LocationId", "1"),
                ("IntervalMonths", "12"), ("SubjectToCalibration", value))).Status);
        }
    }

    [Fact]
    [Trait("Req", "FR-033")]
    public async Task The_notice_and_the_calibration_exist_together_or_not_at_all()
    {
        await using var site = await StartAsync(MailOn);
        await using var db = site.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER ops.Broken ON ops.OutboxMail AFTER INSERT AS THROW 50001, 'broken', 1;", Token);
        Assert.Equal(HttpStatusCode.InternalServerError, (await CalibrateAsync(site, suitable: false)).Status);
        Assert.False(await db.Calibrations.AnyAsync(Token));
        Assert.False(await db.CalibrationDocuments.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task What_has_been_given_up_can_be_put_back_from_the_page()
    {
        await using var site = await StartAsync(
            """
            INSERT INTO ops.OutboxMail (Id, Kind, DedupKey, Recipient, Subject, Content, MessageKey, State, CreatedAt, Attempts, LastError)
            VALUES (1, 1, N'a', N'uno@example.invalid', N'<b>Uno</b>', N'{}', NEWID(), 3, SYSUTCDATETIME(), 9, N'Il server di posta non risponde.'),
                   (2, 1, N'b', N'due@example.invalid', N'Due', N'{}', NEWID(), 3, SYSUTCDATETIME(), 9, NULL),
                   (3, 1, N'c', N'tre@example.invalid', N'Tre', N'{}', NEWID(), 4, SYSUTCDATETIME(), 0, NULL);
            """);
        var page = await site.GetAsync("amministratore", "/admin/invii?stato=Failed");
        Assert.Contains("&lt;b&gt;Uno&lt;/b&gt;", page.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("tre@example.invalid", page.Body, StringComparison.Ordinal);
        Assert.Contains("Le mail sono spente", (await site.PostAsync("amministratore", "/admin/invii", ("id", "1"))).Body, StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync(MailOn.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), Token);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/invii", ("id", "1"))).Status);
        Assert.Equal([MailState.Pending, MailState.Failed, MailState.Suppressed], (await QueueAsync(site)).Select(m => m.State));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/invii")).Status);
        Assert.Equal([MailState.Pending, MailState.Pending, MailState.Suppressed], (await QueueAsync(site)).Select(m => m.State));
        Assert.Equal(HttpStatusCode.BadRequest, (await site.GetAsync("amministratore", "/admin/invii?stato=9999")).Status);
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task A_mail_server_that_stops_and_a_queue_that_is_stuck_are_reported()
    {
        await using var relay = new FakeRelay();
        await using var site = await StartAsync(MailOn);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveServerAsync(site, relay.Port)).Status);
        await AssertAsync(HealthLevel.Good, HealthLevel.Good, 200);

        relay.Stop();
        await AssertAsync(HealthLevel.Error, HealthLevel.Good, 503);
        relay.Start();

        await using var db = site.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO ops.OutboxMail (Id, Kind, DedupKey, Recipient, Subject, Content, MessageKey, State, CreatedAt, Attempts)
            VALUES (1, 1, N'a', N'uno@example.invalid', N'Uno', N'[]', NEWID(), 3, SYSUTCDATETIME(), 9);
            """, Token);
        await AssertAsync(HealthLevel.Good, HealthLevel.Warning, 200);
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.OutboxMail SET State = 1, CreatedAt = DATEADD(minute, -121, SYSUTCDATETIME());", Token);
        await AssertAsync(HealthLevel.Good, HealthLevel.Error, 503);

        async Task AssertAsync(HealthLevel server, HealthLevel queue, int monitoring)
        {
            await using var scope = site.App.Services.CreateAsyncScope();
            var all = await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token);
            var health = await site.App.GetTestServer().SendAsync(c =>
            {
                c.Request.Path = "/health/mail";
                c.Connection.RemoteIpAddress = IPAddress.Loopback;
            }, Token);
            var (found, waiting) = (all.Single(c => c.Name == "Server di posta"), all.Single(c => c.Name == "Coda delle mail"));
            Assert.True((server, queue, monitoring) == (found.Level, waiting.Level, health.Response.StatusCode), $"{found}, {waiting}, {health.Response.StatusCode}");
        }
    }

    [Fact]
    [Trait("Req", "FR-030")]
    public async Task The_schedule_has_the_filters_of_the_list_and_refuses_invented_values()
    {
        await using var site = await StartAsync(
            $"UPDATE app.Instrument SET FirstDueDate = '{Today.AddDays(-1):yyyy-MM-dd}' WHERE Id = 1; UPDATE app.Instrument SET FirstDueDate = '2031-05-20' WHERE Id = 2;");
        var page = await site.GetAsync("lettore", "/scadenziario");
        Assert.Contains("CAL-1", page.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("CAL-2", page.Body, StringComparison.Ordinal);
        Assert.Contains("1, maggio 2031", page.Body, StringComparison.Ordinal);
        Assert.Contains("CAL-2", (await site.GetAsync("lettore", "/scadenziario?mese=2031-05")).Body, StringComparison.Ordinal);
        var filtered = await site.GetAsync("lettore", "/scadenziario?mese=2031-05&testo=CAL-1");
        Assert.DoesNotContain("CAL-2", filtered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("maggio 2031, ", filtered.Body, StringComparison.Ordinal);
        foreach (var wrong in (string[])["mese=2031-13", "mese=9999-12", "mese=0001-01", "mese=x", "vista=Altro", "tipo=x"])
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await site.GetAsync("lettore", $"/scadenziario?{wrong}")).Status);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("amministratore", "/scadenziario")).Status);

        // What a browser sends when the lists are left on "all".
        foreach (var path in (string[])["/scadenziario", "/strumenti"])
        {
            var form = await site.GetAsync("lettore", $"{path}?testo=CAL-1&tipo=&reparto=&ubicazione=&responsabile=&stato=");
            Assert.Equal(HttpStatusCode.OK, form.Status);
            Assert.Contains("CAL-1", form.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("CAL-2", form.Body, StringComparison.Ordinal);
        }
    }

    private const string MailOn =
        "INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES (N'rules', N'{\"MailOn\":true,\"ManagerAddresses\":[\"" + Managers + "\"]}', N'x', SYSUTCDATETIME());";

    private static Task<Site> StartAsync(string? more = null) => Site.StartAsync(
        """
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1), (2, N'CAL-2', N'Calibro', 1, 1, 1, 1, 12, 1);
        """ + more);

    private static async Task<List<Infrastructure.Persistence.OutboxMail>> QueueAsync(Site site)
    {
        await using var db = site.Database.NewContext();
        return await db.OutboxMails.OrderBy(m => m.Id).ToListAsync(Token);
    }

    private static Task<Reply> SaveRulesAsync(Site site, params (string Name, string Value)[] changes) => SaveAsync(
        site, "/admin/regole",
        new()
        {
            ["ManagerAddresses"] = Managers,
            ["DueSoonDays"] = "30",
            ["ReminderDaysBefore"] = "30, 7, 0",
            ["ReminderRepeatDays"] = "7",
            ["MaximumDocumentMegabytes"] = "25",
        },
        changes);

    private static Task<Reply> SaveServerAsync(Site site, int port, params (string Name, string Value)[] changes) => SaveAsync(
        site, "/admin/posta?handler=Save",
        new() { ["Server"] = "localhost", ["Port"] = $"{port}", ["Encryption"] = "None", ["Sender"] = "strumenti@example.invalid" },
        changes);

    /// <summary>Like a browser: opens the page, changes some fields and sends the version it has seen.</summary>
    private static async Task<Reply> SaveAsync(Site site, string address, Dictionary<string, string> fields, (string Name, string Value)[] changes)
    {
        fields["version"] = Version().Match((await site.GetAsync("amministratore", address.Split('?')[0])).Body).Groups[1].Value;
        foreach (var (name, value) in changes)
        {
            fields[name] = value;
        }

        return await site.PostAsync("amministratore", address, [.. fields.Select(f => (f.Key, f.Value))]);
    }

    private static async Task<Reply> CalibrateAsync(Site site, bool suitable, DateOnly? date = null, int bytes = 2_000)
    {
        var number = await CalibrationHttpTests.OpenAsync(site, "operatore", "/strumenti/1/taratura");
        var form = new MultipartFormDataContent
        {
            { new StringContent(Guid.NewGuid().ToString()), "RequestId" },
            { new StringContent(number), "Number" },
            { new StringContent((date ?? Today).ToString("yyyy-MM-dd", null)), "Date" },
            { new StringContent(suitable ? "true" : "false"), "InTolerance" },
            { new StringContent(suitable ? "true" : "false"), "Suitable" },
            { new ByteArrayContent([.. "%PDF-1.7\n"u8, .. new byte[bytes]]), "Document", "certificato.pdf" },
        };
        return await site.SendFormAsync("operatore", "/strumenti/1/taratura", form);
    }

    [GeneratedRegex("name=\"version\" value=\"([^\"]*)\"")]
    private static partial Regex Version();

    [GeneratedRegex("<button[^>]*>Invia la prova")]
    private static partial Regex TestButton();
}
