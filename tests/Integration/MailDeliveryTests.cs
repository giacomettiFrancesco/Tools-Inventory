using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using ToolsInventory.Application;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>The queue and the connection to the mail server, when something does not work.</summary>
public class MailDeliveryTests
{
    private const string Anna = "anna@example.invalid";
    private static readonly DateOnly FirstDay = new(2027, 1, 1);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task With_the_server_down_the_messages_wait_and_then_leave_once()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.AddPersonAsync(1, Anna);
        await world.AddInstrumentAsync(1, "A", FirstDay, person: 1);
        world.Relay.Stop();
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        var waiting = await world.QueueAsync();
        Assert.Equal(2, waiting.Count); // The reminder and the summary of the week.
        Assert.All(waiting, m => Assert.Equal((MailState.Pending, 1, "Il server di posta non risponde."), (m.State, m.Attempts, m.LastError)));

        world.Relay.Start();
        await world.RunAsync(ManualTime.At(FirstDay, 8)); // Its turn has not come yet.
        Assert.Empty(world.Relay.Received);
        await world.RunAsync(ManualTime.At(FirstDay, 8, 15));
        await world.RunAsync(ManualTime.At(FirstDay, 8, 30));
        Assert.Equal(2, world.Relay.Received.Count);
        Assert.All(await world.QueueAsync(), m => Assert.Equal((MailState.Sent, 2, null), (m.State, m.Attempts, m.LastError)));
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task After_a_day_of_attempts_a_message_is_given_up_and_can_be_put_back()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        world.Relay.Refuse = _ => 451; // "Not now": as good as a server that does not answer, and quicker to say.
        var start = ManualTime.At(FirstDay, 8);
        // Every quarter of an hour would be slow and would add nothing: only the times at which something is due.
        foreach (var minutes in (int[])[0, 15, 30, 45, 105, 345, 585, 825, 1_065, 1_305])
        {
            await world.RunAsync(start.AddMinutes(minutes));
            Assert.Equal(MailState.Pending, Assert.Single(await world.QueueAsync()).State);
        }

        await world.RunAsync(start.AddHours(24));
        Assert.Equal(MailState.Failed, Assert.Single(await world.QueueAsync()).State);
        world.Relay.Refuse = _ => null;
        await world.RunAsync(start.AddHours(25));
        Assert.Empty(world.Relay.Received);

        await world.AsAdministratorAsync(async services =>
        {
            var retry = ActivatorUtilities.CreateInstance<RetryFailedMail>(services);
            Assert.Equal(1, await retry.ExecuteAsync(null, Token));
        });
        await world.RunAsync(start.AddHours(26));
        Assert.Single(world.Relay.Received);
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task A_message_sent_twice_because_the_answer_was_lost_has_the_same_identifier()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        world.Relay.BreaksAfterReceiving = true;
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        world.Relay.BreaksAfterReceiving = false;
        await world.RunAsync(ManualTime.At(FirstDay, 8, 15));

        var received = world.Received();
        Assert.Equal(2, received.Count);
        Assert.Single(received.Select(m => m.Message.MessageId).Distinct());
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task A_message_that_cannot_be_prepared_does_not_stop_the_others()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await using var db = world.Database.NewContext();
        // The oldest ones: contents that cannot be read, and an address that was written directly in the database.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO ops.OutboxMail (Id, Kind, DedupKey, Recipient, Subject, Content, MessageKey, State, CreatedAt, NextAttemptAt, Attempts)
            VALUES (1, 1, N'a', N'uno@example.invalid', N'Uno', N'[]', NEWID(), 1, '2026-01-01', '2026-01-01', 0),
                   (2, 1, N'b', N'due.@example.invalid', N'Due', N'{{"Title":"x","Paragraphs":[],"Tables":[]}}', NEWID(), 1, '2026-01-01', '2026-01-01', 0);
            """, Token);
        Assert.Equal(JobOutcome.Completed, await world.RunAsync(ManualTime.At(FirstDay, 8)));
        Assert.Equal([MailWorld.Manager], world.Received().Select(m => m.Recipient));
        var stuck = (await world.QueueAsync()).Where(m => m.Id <= 2).ToList();
        Assert.All(stuck, m => Assert.Equal((MailState.Pending, 1), (m.State, m.Attempts)));
        Assert.All(stuck, m => Assert.Contains("non si può preparare", m.LastError, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task A_message_that_has_already_failed_lets_the_others_go_first()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await using var db = world.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO ops.OutboxMail (Id, Kind, DedupKey, Recipient, Subject, Content, MessageKey, State, CreatedAt, NextAttemptAt, Attempts)
            VALUES (1, 1, N'a', N'fallita@example.invalid', N'Uno', N'{{"Title":"x","Paragraphs":[],"Tables":[]}}', NEWID(), 1, '2026-01-01', '2026-01-01', 2),
                   (2, 1, N'b', N'nuova@example.invalid', N'Due', N'{{"Title":"x","Paragraphs":[],"Tables":[]}}', NEWID(), 1, '2026-01-02', '2026-01-02', 0);
            """, Token);
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        Assert.Equal(["nuova@example.invalid", MailWorld.Manager, "fallita@example.invalid"], world.Received().Select(m => m.Recipient));
    }

    [Fact]
    [Trait("Req", "FR-031")]
    public async Task A_responsible_with_a_wrong_address_is_like_one_without()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.AddPersonAsync(1, "anna.@example.invalid");
        await world.AddInstrumentAsync(1, "A", FirstDay, person: 1);
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        Assert.Equal([MailWorld.Manager, MailWorld.Manager], world.Received().Select(m => m.Recipient)); // The reminder and the summary.
    }

    [Fact]
    [Trait("Req", "FR-062")]
    public async Task Switching_the_mail_off_stops_a_run_in_progress()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        string[] addresses = [.. Enumerable.Range(1, 5).Select(n => $"gestore{n}@example.invalid")];
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = addresses });
        world.Relay.Refuse = _ =>
        {
            using var db = world.Database.NewContext();
            db.Database.ExecuteSqlRaw("UPDATE app.Setting SET Value = JSON_MODIFY(Value, '$.MailOn', CAST(0 AS bit)) WHERE Section = N'rules';");
            return null;
        };
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        Assert.Single(world.Relay.Received);
        Assert.Equal(4, (await world.QueueAsync()).Count(m => m.State == MailState.Suppressed));
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task A_server_that_does_not_greet_does_not_hold_the_installation()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        await world.SaveAsync(new MailServer
        {
            Server = "localhost",
            Port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port,
            Encryption = MailEncryption.None,
            Sender = "strumenti@example.invalid",
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var test = world.AsAdministratorAsync(services => ActivatorUtilities.CreateInstance<SendTestMail>(services, new QuietMonitor()).ExecuteAsync(Anna, stop.Token));
        var connected = silent.AcceptTcpClientAsync(Token).AsTask();
        if (await Task.WhenAny(connected, test) == test)
        {
            await test; // It has not even tried: this says why.
        }

        using var client = await connected; // The message is now waiting for a greeting that never comes.

        await using var db = world.Database.NewContext();
        db.Database.SetCommandTimeout(5);
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET MaintenanceOn = 1;", Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => test);
    }

    private sealed class QuietMonitor : Application.Administration.IInstallationMonitor
    {
        public Task<Application.Administration.InstallationStatus> GetAsync(CancellationToken cancellationToken) => Task.FromResult(
            new Application.Administration.InstallationStatus(true, true, false, null, new Application.Security.RoleMap(new Dictionary<Application.Security.AppRole, string> { [Application.Security.AppRole.Administrator] = "S-1-5-21-1-2-3-4" })));

        public void Invalidate()
        {
        }
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task An_address_refused_for_good_does_not_stop_the_others()
    {
        await using var world = await MailWorld.CreateAsync(Token);
        await world.SaveAsync(new Rules { MailOn = true, ManagerAddresses = ["primo@example.invalid", "errato@example.invalid", "pieno@example.invalid", "ultimo@example.invalid"] });
        world.Relay.Refuse = r => r.StartsWith("errato", StringComparison.Ordinal) ? 550 : r.StartsWith("pieno", StringComparison.Ordinal) ? 452 : null;
        await world.RunAsync(ManualTime.At(FirstDay, 8));

        Assert.Equal(["primo@example.invalid", "ultimo@example.invalid"], world.Received().Select(m => m.Recipient));
        var states = (await world.QueueAsync()).ToDictionary(m => m.Recipient, m => (m.State, m.LastError));
        Assert.Equal((MailState.Failed, "Il server di posta ha rifiutato il destinatario (codice 550)."), states["errato@example.invalid"]);
        Assert.Equal((MailState.Pending, "Il server di posta ha rifiutato il destinatario (codice 452)."), states["pieno@example.invalid"]);
    }

    [Theory]
    [Trait("Req", "SEC-12")]
    [InlineData(false, MailEncryption.StartTls, "non accetta una connessione cifrata")] // The server does not offer it.
    [InlineData(true, MailEncryption.StartTls, "non è valido o non è attendibile")] // Its certificate is not trusted.
    [InlineData(false, MailEncryption.None, "non è più ammesso")] // Without the exception of Setup.
    public async Task Without_a_trusted_encrypted_connection_nothing_leaves(bool withCertificate, MailEncryption encryption, string problem)
    {
        await using var world = await MailWorld.CreateAsync(Token, MailWorld.Options(allowUnencrypted: false), encryption: encryption);
        using var certificate = FakeRelay.NewCertificate("localhost");
        world.Relay.Certificate = withCertificate ? certificate : null;
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        Assert.Empty(world.Relay.Received);
        Assert.Contains(problem, Assert.Single(await world.QueueAsync()).LastError, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-12")]
    [Trait("Req", "SEC-16")]
    public async Task The_mail_server_is_the_only_one_that_is_contacted()
    {
        // A certificate may name other addresses. What is needed to check it comes from the server itself or from this machine.
        var other = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        other.Start();
        try
        {
            using var authority = NewAuthority();
            using var certificate = NewCertificate(authority, new X509AuthorityInformationAccessExtension(null, [$"http://127.0.0.1:{((System.Net.IPEndPoint)other.LocalEndpoint).Port}/{Guid.NewGuid():N}.cer"]));

            await using var world = await MailWorld.CreateAsync(Token, MailWorld.Options(allowUnencrypted: false), encryption: MailEncryption.StartTls);
            world.Relay.Certificate = certificate;
            await world.RunAsync(ManualTime.At(FirstDay, 8));
            Assert.Contains("non è valido o non è attendibile", Assert.Single(await world.QueueAsync()).LastError, StringComparison.Ordinal);
            Assert.False(other.Pending());
        }
        finally
        {
            other.Stop();
        }
    }

    [Theory]
    [Trait("Req", "SEC-12")]
    [Trait("Req", "SEC-16")]
    [InlineData(true)] // It says where the list of the revoked ones is, and that place does not answer: a server without Internet.
    [InlineData(false)] // It says nothing, as those of many company authorities.
    public async Task A_good_certificate_is_accepted_also_when_nobody_can_tell_whether_it_has_been_revoked(bool namesTheList)
    {
        var list = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        list.Start();
        try
        {
            using var authority = NewAuthority();
            using var certificate = NewCertificate(authority, namesTheList
                ? CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([$"http://127.0.0.1:{((System.Net.IPEndPoint)list.LocalEndpoint).Port}/{Guid.NewGuid():N}.crl"])
                : null);
            await using var world = await MailWorld.CreateAsync(Token, MailWorld.Options(allowUnencrypted: false, authority: authority), encryption: MailEncryption.StartTls);
            world.Relay.Certificate = certificate;
            await world.RunAsync(ManualTime.At(FirstDay, 8));
            Assert.Null(Assert.Single(await world.QueueAsync()).LastError);
            Assert.Single(world.Relay.Received);
            Assert.False(list.Pending()); // Only the mail server has been contacted.
        }
        finally
        {
            list.Stop();
        }
    }

    private static X509Certificate2 NewAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=Prova {Guid.NewGuid():N}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
    }

    /// <summary>For localhost, with one more thing written in it.</summary>
    private static X509Certificate2 NewCertificate(X509Certificate2 authority, X509Extension? more)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        if (more is not null)
        {
            request.CertificateExtensions.Add(more);
        }

        using var bare = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Guid.NewGuid().ToByteArray());
        using var withKey = bare.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null); // Windows wants a key it can find again.
    }
    [Fact]
    [Trait("Req", "SEC-17")]
    [Trait("Req", "FR-065")]
    public async Task The_password_works_and_is_nowhere_to_be_read()
    {
        const string password = "parola-segreta-di-prova";
        var windows = OperatingSystem.IsWindows();
        using var certificate = FakeRelay.NewCertificate("localhost");
        await using var world = await MailWorld.CreateAsync(Token, MailWorld.Options(trusted: certificate), encryption: MailEncryption.StartTls);
        (world.Relay.Certificate, world.Relay.Credentials) = (certificate, ("utente", password));
        var server = new MailServer { Server = "localhost", Port = world.Relay.Port, Sender = "strumenti@example.invalid", UserName = "utente" };

        if (!windows)
        {
            // There is no way to protect the keys here: the password must be refused, never saved in clear.
            Assert.Contains("non si può cifrare", (await RefusedAsync(server, password)).Problems[SaveMailServer.PasswordField], StringComparison.Ordinal);
            await using var untouched = world.Database.NewContext();
            Assert.False(await untouched.DataProtectionKeys.AnyAsync(Token));
            Assert.False(await untouched.Settings.AnyAsync(s => s.Secret != null, Token));
            return;
        }

        await SaveAsync(server, password);
        await world.RunAsync(ManualTime.At(FirstDay, 8));
        Assert.Single(world.Relay.Received);

        // It must still work after years: nothing renews the key.
        await using (var keys = world.Database.NewContext())
        {
            var key = System.Xml.Linq.XElement.Parse(await keys.DataProtectionKeys.Select(k => k.Xml).SingleAsync(Token));
            Assert.True((DateTimeOffset)key.Element("expirationDate")! > DateTimeOffset.UtcNow.AddYears(50));
            foreach (var date in (string[])["creationDate", "activationDate", "expirationDate"])
            {
                key.Element(date)!.SetValue(((DateTimeOffset)key.Element(date)!).AddYears(-10));
            }

            var aged = key.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
            await keys.Database.ExecuteSqlAsync($"UPDATE ops.DataProtectionKey SET Xml = {aged}; UPDATE ops.OutboxMail SET State = 1, NextAttemptAt = CreatedAt;", Token);
            await world.RunAsync(ManualTime.At(FirstDay, 8, 30));
            Assert.Equal(2, world.Relay.Received.Count);
        }

        // Saving again without it keeps it; another server, port or user asks for it again.
        await SaveAsync(server with { Sender = "altro@example.invalid" }, null);
        foreach (var other in (MailServer[])[server with { Server = "x.localhost" }, server with { Port = 2525 }, server with { UserName = "altro" }])
        {
            Assert.Contains("scrivi di nuovo la password", (await RefusedAsync(other, "")).Problems[SaveMailServer.PasswordField], StringComparison.Ordinal);
        }

        // A wrong one: the answer of the server repeats it, the message for the administrator does not.
        await SaveAsync(server, "sbagliata");
        await using var db = world.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.OutboxMail SET State = 1, NextAttemptAt = CreatedAt;", Token);
        await world.RunAsync(ManualTime.At(FirstDay, 9));
        Assert.Equal("Il server di posta ha rifiutato nome utente o password.", Assert.Single(await world.QueueAsync()).LastError);

        var written = string.Join(
            '\n', (await db.AuditEntries.Select(e => e.Before + e.After).ToListAsync(Token))
                .Concat(await db.Settings.Select(s => s.Value).ToListAsync(Token)).Concat(await db.DataProtectionKeys.Select(k => k.Xml).ToListAsync(Token)));
        Assert.DoesNotContain(password, written, StringComparison.Ordinal);
        Assert.DoesNotContain("sbagliata", written, StringComparison.Ordinal);
        Assert.DoesNotContain("<masterKey", written, StringComparison.Ordinal); // The keys are there only encrypted.
        Assert.Contains("encryptedSecret", written, StringComparison.Ordinal);
        Assert.Contains("Secret", written, StringComparison.Ordinal); // That it has changed is known.

        Task SaveAsync(MailServer value, string? secret) => world.AsAdministratorAsync(async services =>
        {
            var version = (await services.GetRequiredService<IPanelSettings>().ReadMailServerAsync(Token)).Version;
            await services.GetRequiredService<SaveMailServer>().ExecuteAsync(value, secret, version, Token);
        });

        Task<InvalidFieldsException> RefusedAsync(MailServer value, string? secret) => Assert.ThrowsAsync<InvalidFieldsException>(() => SaveAsync(value, secret));
    }

    [Fact]
    [Trait("Req", "SEC-17")]
    public async Task Without_a_way_to_protect_the_keys_no_password_is_saved()
    {
        await using var world = await MailWorld.CreateAsync(Token, protection: new KeyProtection(null, ThisMachine: false), encryption: MailEncryption.StartTls);
        await world.AsAdministratorAsync(async services =>
        {
            var version = (await services.GetRequiredService<IPanelSettings>().ReadMailServerAsync(Token)).Version;
            var refused = await Assert.ThrowsAsync<InvalidFieldsException>(() => services.GetRequiredService<SaveMailServer>().ExecuteAsync(
                new MailServer { Server = "localhost", Port = 25, Sender = "a@example.invalid", UserName = "utente" }, "parola", version, Token));
            Assert.Contains("non si può cifrare", refused.Problems[SaveMailServer.PasswordField], StringComparison.Ordinal);
        });
        await using var db = world.Database.NewContext();
        Assert.False(await db.Settings.AnyAsync(s => s.Secret != null, Token));
        Assert.False(await db.DataProtectionKeys.AnyAsync(Token));
    }
}
