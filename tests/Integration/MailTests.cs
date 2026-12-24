using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>Reminders, summary and queue, from the instruments to what a mail server receives.</summary>
public class MailTests
{
    private const string Anna = "anna@example.invalid";
    private static readonly DateOnly FirstDay = new(2027, 1, 1);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-031")]
    public async Task In_sixty_days_every_threshold_gives_one_reminder_and_after_a_stop_only_the_last_one()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = [MailWorld.Manager], ReminderDaysBefore = [30, 7, 1, 0] });
        await world.AddPersonAsync(1, Anna);
        await world.AddPersonAsync(2, "disabilitato@example.invalid", state: 2);
        await world.AddPersonAsync(3, null);
        await world.AddInstrumentAsync(1, "FUTURO", new DateOnly(2027, 2, 5), person: 1);
        await world.AddInstrumentAsync(2, "SCADUTO", new DateOnly(2026, 12, 20), person: 1);
        await world.AddInstrumentAsync(3, "NEL-FERMO", new DateOnly(2027, 1, 29), person: 1);
        await world.AddInstrumentAsync(4, "SENZA", new DateOnly(2027, 1, 20));
        await world.AddInstrumentAsync(5, "DISABILITATO", new DateOnly(2027, 1, 20), person: 2);
        await world.AddInstrumentAsync(6, "SENZA-MAIL", new DateOnly(2027, 1, 20), person: 3);
        await world.AddInstrumentAsync(7, "LONTANO", new DateOnly(2028, 1, 1), person: 1);

        // Two runs a day, at 6:30 and at 8:00. The process is stopped from 28 to 30 January.
        var days = new Dictionary<DateOnly, List<(string Recipient, MimeMessage Message)>>();
        for (var day = FirstDay; day < FirstDay.AddDays(60); day = day.AddDays(1))
        {
            if (day >= new DateOnly(2027, 1, 28) && day <= new DateOnly(2027, 1, 30))
            {
                continue;
            }

            var before = world.Received().Count;
            await world.RunAsync(ManualTime.At(day, 6, 30));
            Assert.Equal(before, world.Received().Count); // Nobody is disturbed before seven.
            await world.RunAsync(ManualTime.At(day, 8));
            days[day] = [.. world.Received().Skip(before).Where(m => m.Message.Subject!.StartsWith("Tarature", StringComparison.Ordinal))];
            Assert.Equal(days[day].Count, days[day].Select(m => m.Recipient).Distinct().Count()); // One message for each person.
        }

        Assert.Equal("01-06 01-31 02-04 02-05 02-12 02-19 02-26", DaysOf("FUTURO", Anna));
        Assert.Equal("01-01 01-03 01-10 01-17 01-24 01-31 02-07 02-14 02-21 02-28", DaysOf("SCADUTO", Anna));
        Assert.Equal("01-01 01-22 01-31 02-05 02-12 02-19 02-26", DaysOf("NEL-FERMO", Anna)); // 28 and 29 January become one, on the 31st.
        foreach (var code in (string[])["SENZA", "DISABILITATO", "SENZA-MAIL"])
        {
            Assert.Equal("01-01 01-13 01-19 01-20 01-27 02-03 02-10 02-17 02-24", DaysOf(code, MailWorld.Manager));
        }

        Assert.DoesNotContain(world.Received(), m => m.Message.TextBody!.Contains("LONTANO", StringComparison.Ordinal));
        Assert.All(world.Received(), m => Assert.Contains(m.Recipient, (string[])[Anna, MailWorld.Manager]));

        string DaysOf(string code, string recipient) => string.Join(' ', days
            .Where(d => d.Value.Any(m => m.Recipient == recipient && m.Message.TextBody!.Contains($"- {code},", StringComparison.Ordinal)))
            .Select(d => d.Key.ToString("MM-dd", null)));
    }

    [Fact]
    [Trait("Req", "FR-031")]
    [Trait("Req", "FR-003")]
    public async Task A_reminder_says_where_to_look_for_an_instrument_on_loan()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = [MailWorld.Manager] });
        await world.AddInstrumentAsync(1, "PRESTATO", new DateOnly(2026, 12, 20));
        await world.AddInstrumentAsync(2, "PRESENTE", new DateOnly(2026, 12, 20));
        await using var db = world.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE app.Instrument SET Condition = 5, ConditionSince = '2026-10-05', ConditionNote = N'Cantiere <Alfa>' WHERE Id = 1;", Token);

        await world.RunAsync(ManualTime.At(FirstDay, 8));
        var lines = Assert.Single(world.Received(), m => m.Message.Subject!.StartsWith("Tarature", StringComparison.Ordinal)).Message.TextBody!.Split('\n');
        Assert.Contains("in prestito dal 05/10/2026 (Cantiere <Alfa>)", Assert.Single(lines, l => l.StartsWith("- PRESTATO,", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain("prestito", Assert.Single(lines, l => l.StartsWith("- PRESENTE,", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-062")]
    public async Task With_the_mail_off_nothing_ever_leaves_and_once_on_the_situation_of_the_day_does()
    {
        await using var world = await MailWorld.CreateAsync(Token, on: false);
        await world.AddPersonAsync(1, Anna);
        await world.AddInstrumentAsync(1, "A", FirstDay.AddDays(5), person: 1);
        for (var day = 0; day < 3; day++)
        {
            await world.RunAsync(ManualTime.At(FirstDay.AddDays(day), 8));
        }

        Assert.Equal(2, (await world.QueueAsync()).Count); // One reminder and one summary: they are not prepared again every day.
        Assert.All(await world.QueueAsync(), m => Assert.Equal(MailState.Suppressed, m.State));

        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = [MailWorld.Manager] });
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(3), 6)); // Too early for new messages: the old ones must not leave.
        Assert.Empty(world.Relay.Received);
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(3), 8)); // Monday 4 January.
        Assert.Equal([Anna, MailWorld.Manager], world.Received().Select(m => m.Recipient).Order());
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(4), 8));
        Assert.Equal(2, world.Relay.Received.Count);

        // Switched off with something waiting: it does not leave either.
        world.Relay.Stop();
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(5), 8));
        await world.SaveAsync(new Rules { MailOn = false, ManagerAddresses = [MailWorld.Manager] });
        world.Relay.Start();
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(5), 9));
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = [MailWorld.Manager] });
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(5), 10));
        Assert.Equal(2, world.Relay.Received.Count);

        // What was withheld has reached nobody: the next morning it is prepared again.
        await world.RunAsync(ManualTime.At(FirstDay.AddDays(6), 8));
        Assert.Equal(3, world.Relay.Received.Count);
        Assert.Contains("- A,", world.Received()[^1].Message.TextBody!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-067")]
    [Trait("Req", "FR-074")]
    public async Task During_maintenance_or_on_a_server_that_is_not_active_nothing_leaves()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await using var db = world.Database.NewContext();
        foreach (var (change, undo) in ((FormattableString, FormattableString)[])
        [
            ($"UPDATE ops.Installation SET MaintenanceOn = 1;", $"UPDATE ops.Installation SET MaintenanceOn = 0;"),
            ($"UPDATE ops.Installation SET ActiveHost = N'altro';", $"UPDATE ops.Installation SET ActiveHost = {InventoryDatabase.Server.HostName};"),
        ])
        {
            await db.Database.ExecuteSqlAsync(change, Token);
            Assert.Equal(JobOutcome.NotAllowed, await world.RunAsync(ManualTime.At(FirstDay, 8)));
            Assert.Empty(world.Relay.Received);
            await db.Database.ExecuteSqlAsync(undo, Token);
        }

        Assert.Equal(JobOutcome.Completed, await world.RunAsync(ManualTime.At(FirstDay, 8)));
        Assert.Single(world.Relay.Received);
    }

    [Fact]
    [Trait("Req", "FR-031")]
    [Trait("Req", "NFR-06")]
    public async Task After_a_run_with_the_clock_ahead_the_reminders_go_on()
    {
        // A server may start with a wrong clock and correct it some minutes later: one run is enough.
        await using var world = await MailWorld.CreateAsync(Token);
        await world.AddInstrumentAsync(1, "CLOCK-1", new DateOnly(2027, 1, 20));
        await world.RunAsync(ManualTime.At(new DateOnly(2030, 1, 4), 8));
        world.Relay.Refuse = _ => 450; // For the moment: the next attempt is decided with the same clock.
        await world.RunAsync(ManualTime.At(new DateOnly(2030, 1, 11), 8));
        world.Relay.Refuse = _ => null;
        Assert.Contains(await world.QueueAsync(), m => m.State == MailState.Pending);

        await world.RunAsync(ManualTime.At(new DateOnly(2027, 1, 13), 8));
        Assert.Single(world.Received(), m => m.Message.Subject == "Tarature in scadenza: 1");
        Assert.DoesNotContain(await world.QueueAsync(), m => m.State == MailState.Pending);
        await world.RunAsync(ManualTime.At(new DateOnly(2027, 1, 14), 8)); // Already told.
        Assert.Single(world.Received(), m => m.Message.Subject == "Tarature in scadenza: 1");
        await world.RunAsync(ManualTime.At(new DateOnly(2027, 1, 20), 8));
        Assert.Equal(2, world.Received().Count(m => m.Message.Subject == "Tarature in scadenza: 1"));
    }

    [Fact]
    [Trait("Req", "FR-032")]
    public async Task The_summary_leaves_once_a_week_even_if_empty_and_after_a_stop()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        // 1 January 2027 is a Friday, in the last ISO week of 2026: the day before is in the same week, and gets no second summary.
        foreach (var (day, hour, expected) in ((int, int, int)[])[(-1, 8, 1), (0, 8, 1), (1, 8, 1), (3, 6, 1), (3, 8, 2), (3, 9, 2), (6, 8, 2), (12, 8, 3), (13, 8, 3), (17, 7, 4)])
        {
            await world.RunAsync(ManualTime.At(FirstDay.AddDays(day), hour));
            Assert.Equal(expected, world.Relay.Received.Count);
        }

        Assert.All(world.Received(), m => Assert.Contains("nessuno strumento ha bisogno di attenzione", m.Message.TextBody!, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-032")]
    public async Task The_summary_contains_every_section()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.AddPersonAsync(1, Anna);
        await world.AddPersonAsync(2, null, state: 3);
        await world.AddInstrumentAsync(1, "SCADUTO", FirstDay.AddDays(-1), person: 1);
        await world.AddInstrumentAsync(2, "VICINO", FirstDay.AddDays(30), person: 1);
        await world.AddInstrumentAsync(3, "DA-TARARE", null, person: 1);
        await world.AddInstrumentAsync(4, "VALIDO", FirstDay.AddDays(31), person: 2);
        await world.AddInstrumentAsync(5, "NON-IDONEO", FirstDay, person: 1);
        await world.AddInstrumentAsync(6, "DISMESSO", FirstDay);
        await using (var db = world.Database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE app.Instrument SET Condition = 3 WHERE Id = 6;
                INSERT INTO app.Calibration (Id, InstrumentId, Date, InTolerance, Suitable, Origin, CreatedAt) VALUES (1, 5, '2026-12-01', 0, 0, 2, SYSUTCDATETIME());
                """, Token);
        }

        await world.RunAsync(ManualTime.At(FirstDay, 8));
        var text = world.Received().Single(m => m.Recipient == MailWorld.Manager).Message.TextBody!;
        var sections = text.ReplaceLineEndings("\n").Split("\n\n").Where(s => s.Contains("\n- ", StringComparison.Ordinal))
            .ToDictionary(s => s[..s.IndexOf(':', StringComparison.Ordinal)], s => string.Join(' ', s.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l[2..l.IndexOf(',', StringComparison.Ordinal)])));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["Scaduti"] = "SCADUTO",
                ["In scadenza"] = "VICINO",
                ["Non idonei"] = "NON-IDONEO",
                ["Da tarare"] = "DA-TARARE",
                ["Senza responsabile attivo"] = "VALIDO",
            }.OrderBy(p => p.Key),
            sections.OrderBy(p => p.Key));
        Assert.DoesNotContain("DISMESSO", text, StringComparison.Ordinal);

        // The list opened from the last section has the same instruments.
        await using var list = world.Database.NewContext();
        var page = await new InstrumentStore(list).SearchAsync(
            new InstrumentFilter { Responsible = [InstrumentFilter.NobodyActive], Statuses = [.. Enum.GetValues<InstrumentStatus>().Where(s => s != InstrumentStatus.Retired)] },
            InstrumentSort.Code, false, 1, FirstDay, Token);
        Assert.Equal(["VALIDO"], page.Items.Select(i => i.Code));
        Assert.Contains("Senza responsabile attivo: 1", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-035")]
    [Trait("Req", "SEC-06")]
    public async Task A_message_looks_like_the_site_carries_its_logo_and_encodes_every_text()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.AddPersonAsync(1, Anna);
        await world.AddInstrumentAsync(1, "A&B", FirstDay, person: 1, description: "<script>alert(1)</script>");
        var logo = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "logo-placeholder.png"), Token);
        await using (var db = world.Database.NewContext())
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO app.AppearanceImage (Id, Format, Width, Height, Content) VALUES (1, 0, 200, 50, {logo});
                INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, CompanyName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme, LogoId)
                VALUES (1, '', N'x', SYSUTCDATETIME(), N'Officina <1>', N'Azienda di prova', '#7A1FA2', '#6B7F93', '#FFFFFF', 1, 1, 1);
                """, Token);
        }

        await world.RunAsync(ManualTime.At(FirstDay, 8));
        var message = world.Received().Single(m => m.Recipient == Anna).Message;
        Assert.Equal("Officina <1>", Assert.Single(message.From.Mailboxes).Name);
        var image = Assert.Single(message.BodyParts.OfType<MimePart>(), p => p.ContentType.IsMimeType("image", "png"));
        using var content = new MemoryStream();
        await image.Content!.DecodeToAsync(content, Token);
        Assert.Equal(logo, content.ToArray());

        var html = message.HtmlBody!;
        Assert.Contains($"src=\"cid:{image.ContentId}\"", html, StringComparison.Ordinal);
        Assert.DoesNotMatch("(?i)(src|background)=\"?https?:|url\\(|<link|<script", html); // Nothing is loaded from elsewhere.
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Officina &lt;1&gt;", html, StringComparison.Ordinal);
        Assert.Contains("#7A1FA2", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://strumenti.example.invalid/strumenti/1\"", html, StringComparison.Ordinal);
        foreach (var part in (string[])["A&B", "<script>alert(1)</script>", "Officina", "01/01/2027", "https://strumenti.example.invalid/strumenti/1", "Azienda di prova"])
        {
            Assert.Contains(part, message.TextBody, StringComparison.Ordinal);
        }
    }
}
