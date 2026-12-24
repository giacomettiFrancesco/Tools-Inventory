using MimeKit;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure.Mail;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>
/// With a real mail server (Postfix, prepared by CI) instead of the one written for the other tests: the same settings, checks and
/// time limits of the installed program, no exception for the certificate. TI_TEST_MAILBOX is the folder where the server puts
/// everything that arrives for example.invalid.
/// </summary>
[Trait("Req", "FR-034")]
[Trait("Req", "SEC-12")]
public class RealMailServerTests
{
    private const int SmtpPort = 25;
    private static readonly DateOnly Monday = new(2027, 1, 4);
    private static string? Mailbox => Environment.GetEnvironmentVariable("TI_TEST_MAILBOX");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reminders_and_summary_reach_the_mailboxes_over_a_verified_encrypted_connection()
    {
        await using var world = await StartAsync();
        var person = $"persona-{Guid.NewGuid():N}@example.invalid";
        var manager = $"gestore-{Guid.NewGuid():N}@example.invalid";
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = [manager] });
        await world.AddPersonAsync(1, person);
        await world.AddInstrumentAsync(1, "CAL-001", Monday.AddDays(7), person: 1, description: "Calibro à 150 mm <prova>");
        await world.RunAsync(ManualTime.At(Monday, 8));

        Assert.All(await world.QueueAsync(), m => Assert.Equal((MailState.Sent, (string?)null), (m.State, m.LastError)));
        var reminder = await ArrivedAsync(person);
        var summary = await ArrivedAsync(manager);
        Assert.Contains("CAL-001", reminder.TextBody, StringComparison.Ordinal);
        Assert.Contains(System.Net.WebUtility.HtmlEncode("Calibro à 150 mm <prova>"), reminder.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("CAL-001", summary.TextBody, StringComparison.Ordinal);
        Assert.Equal("strumenti@example.invalid", ((MailboxAddress)Assert.Single(reminder.From)).Address);
        // Written by the server: how the message has reached it.
        Assert.All([reminder, summary], m => Assert.Contains(m.Headers, h => h.Id == HeaderId.Received && h.Value.Contains("using TLSv1.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_the_server_refuses_is_reported_and_the_rest_arrives()
    {
        await using var world = await StartAsync();
        var good = $"gestore-{Guid.NewGuid():N}@example.invalid";
        // Of another domain: the server does not forward for anybody.
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = ["qualcuno@altrove.invalid", good] });
        await world.RunAsync(ManualTime.At(Monday, 8));
        var queue = (await world.QueueAsync()).ToDictionary(m => m.Recipient);
        Assert.Equal(MailState.Failed, queue["qualcuno@altrove.invalid"].State);
        Assert.Contains("ha rifiutato il destinatario (codice 55", queue["qualcuno@altrove.invalid"].LastError, StringComparison.Ordinal);
        Assert.Equal(MailState.Sent, queue[good].State);
        await ArrivedAsync(good);
    }

    private static async Task<MailWorld> StartAsync()
    {
        Assert.SkipUnless(Mailbox is not null, "TI_TEST_MAILBOX is not set: only CI prepares a mail server.");
        var world = await MailWorld.CreateAsync(Token, new MailOptions("https://strumenti.example.invalid", ["localhost"], [SmtpPort], AllowsUnencrypted: false), encryption: MailEncryption.StartTls);
        await world.SaveAsync(new MailServer { Server = "localhost", Port = SmtpPort, Encryption = MailEncryption.StartTls, Sender = "strumenti@example.invalid" });
        return world;
    }

    /// <summary>The server first answers, then delivers.</summary>
    private static async Task<MimeMessage> ArrivedAsync(string recipient)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            foreach (var file in Directory.EnumerateFiles(Mailbox!))
            {
                var message = await MimeMessage.LoadAsync(file, Token);
                if (message.To.Mailboxes.Any(m => m.Address == recipient))
                {
                    return message;
                }
            }

            await Task.Delay(500, Token);
        }

        throw new InvalidOperationException($"Nothing has arrived for {recipient}.");
    }
}
