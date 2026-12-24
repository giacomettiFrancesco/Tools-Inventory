using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure.Persistence;
using AuthenticationException = MailKit.Security.AuthenticationException;
using IMailTransport = ToolsInventory.Application.Mail.IMailTransport;

namespace ToolsInventory.Infrastructure.Mail;

/// <summary>What Setup has decided about the mail, and where the site is.</summary>
/// <param name="SiteUrl">Beginning of the links, without the final slash.</param>
/// <param name="Suffixes">DNS suffixes of the servers that can be used.</param>
/// <param name="Ports">Ports that can be used. Empty means any, in development only.</param>
/// <param name="AllowsUnencrypted">Exception granted by Setup (SEC-12).</param>
public sealed record MailOptions(string SiteUrl, IReadOnlyList<string> Suffixes, IReadOnlyList<int> Ports, bool AllowsUnencrypted) : IMailLimits
{
    /// <summary>For the tests, which have no public certificate.</summary>
    internal RemoteCertificateValidationCallback? CertificateValidation { get; init; }

    /// <summary>For the tests: an authority trusted without touching the machine. Everything else is checked as always.</summary>
    internal X509Certificate2? Authority { get; init; }

    public static MailOptions For(HostSettings host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var port = host.HttpsPort == 443 ? "" : $":{host.HttpsPort}";
        return new MailOptions($"https://{host.SiteHost}{port}", host.AllowedDnsSuffixes, host.AllowedMailPorts, host.AllowUnencryptedMail);
    }

    /// <summary>Only this machine: from a development site no message can leave.</summary>
    public static MailOptions ForDevelopment(string siteUrl) => new(siteUrl, ["localhost"], [], AllowsUnencrypted: true);

    public bool IsAllowed(string server, int port) =>
        port is > 0 and <= 65535 && (Ports.Count == 0 || Ports.Contains(port)) && Uri.CheckHostName(server) == UriHostNameType.Dns
        && Suffixes.Any(s => string.Equals(server, s, StringComparison.OrdinalIgnoreCase) || server.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Talks to the relay. The certificate is always verified and the messages for the administrator say what is wrong
/// without repeating what the server has answered about the sign-in (SEC-12, SEC-16, SEC-17).
/// </summary>
public sealed class SmtpTransport(InventoryDbContext db, IPanelSettings settings, MailOptions options, ISecretProtector protector, MailComposer composer) : IMailTransport
{
    // Short, because the message leaves inside a transaction for which maintenance waits.
    private const int TimeoutMilliseconds = 20_000;

    public async Task<IMailSession> OpenAsync(CancellationToken cancellationToken)
    {
        var server = (await settings.ReadMailServerAsync(cancellationToken)).Value;
        if (!server.IsConfigured())
        {
            throw new MailFailureException("Il server di posta non è configurato.");
        }

        // Checked again: what Setup allows may have changed after the setting was saved.
        if (!options.IsAllowed(server.Server, server.Port)
            || (server.Encryption == MailEncryption.None && (!options.AllowsUnencrypted || server.UserName is not null)))
        {
            throw new MailFailureException("Il server di posta configurato non è più ammesso da Setup.");
        }

        var password = server.UserName is null ? null : await PasswordAsync(cancellationToken);
        var client = new RelayClient(options.Authority)
        {
            Timeout = TimeoutMilliseconds,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ServerCertificateValidationCallback = options.CertificateValidation,
        };
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeoutMilliseconds);
            await client.ConnectAsync(server.Server, server.Port, server.Encryption switch
            {
                MailEncryption.Tls => SecureSocketOptions.SslOnConnect,
                MailEncryption.None => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls,
            }, limit.Token);
            if (password is not null)
            {
                await client.AuthenticateAsync(server.UserName!, password, limit.Token);
            }

            return new Session(client, composer, server.Sender);
        }
        catch (Exception error) when (IsFailure(error, cancellationToken))
        {
            client.Dispose();
            throw Describe(error);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<string> PasswordAsync(CancellationToken cancellationToken)
    {
        var secret = await db.Settings.Where(s => s.Section == PanelSettingsStore.MailServerSection).Select(s => s.Secret).SingleOrDefaultAsync(cancellationToken);
        try
        {
            return protector.Unprotect(secret ?? throw new SecretUnavailableException("Manca la password del server di posta: scrivila di nuovo."));
        }
        catch (SecretUnavailableException error)
        {
            throw new MailFailureException(error.Message);
        }
    }

    private static bool IsFailure(Exception error, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && error is SslHandshakeException or NotSupportedException or AuthenticationException or CommandException or ProtocolException
            or ServiceNotConnectedException or ServiceNotAuthenticatedException or IOException or SocketException or OperationCanceledException or TimeoutException;

    private static MailFailureException Describe(Exception error) => new(error switch
    {
        SslHandshakeException => "Il certificato del server di posta non è valido o non è attendibile.",
        NotSupportedException => "Il server di posta non accetta una connessione cifrata, oppure non accetta una password.",
        AuthenticationException => "Il server di posta ha rifiutato nome utente o password.",
        CommandException or ProtocolException => "Il server di posta ha dato una risposta inattesa.",
        _ => "Il server di posta non risponde.",
    });

    /// <summary>To check a certificate it asks nobody but the relay: only who has been allowed by Setup is contacted (SEC-16).</summary>
    private sealed class RelayClient(X509Certificate2? authority) : SmtpClient
    {
        protected override SslClientAuthenticationOptions GetSslClientAuthenticationOptions(string host, RemoteCertificateValidationCallback remoteCertificateValidationCallback)
        {
            var ssl = base.GetSslClientAuthenticationOptions(host, remoteCertificateValidationCallback);
            ssl.CertificateChainPolicy = new X509ChainPolicy
            {
                DisableCertificateDownloads = true,
                // One that this machine knows to be revoked is refused. Nobody is asked: a server without Internet would never have an
                // answer, and would refuse every good certificate.
                RevocationMode = X509RevocationMode.Offline,
                VerificationFlags = X509VerificationFlags.IgnoreEndRevocationUnknown | X509VerificationFlags.IgnoreCertificateAuthorityRevocationUnknown,
            };
            if (authority is not null)
            {
                ssl.CertificateChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                ssl.CertificateChainPolicy.CustomTrustStore.Add(authority);
            }

            return ssl;
        }
    }

    private sealed class Session(SmtpClient client, MailComposer composer, string sender) : IMailSession
    {
        public async Task SendAsync(OutgoingMail message, CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeoutMilliseconds);
            using var mail = await composer.ComposeAsync(message, sender, cancellationToken);
            try
            {
                await client.SendAsync(mail, limit.Token);
            }
            catch (SmtpCommandException error)
            {
                // 5xx is final for this message; the server is still there for the others.
                var code = (int)error.StatusCode;
                var what = error.ErrorCode switch
                {
                    SmtpErrorCode.RecipientNotAccepted => "il destinatario",
                    SmtpErrorCode.SenderNotAccepted => "il mittente",
                    _ => "il messaggio",
                };
                throw new MailFailureException($"Il server di posta ha rifiutato {what} (codice {code}).", permanent: code >= 500, connectionLost: !client.IsConnected);
            }
            catch (Exception error) when (IsFailure(error, cancellationToken))
            {
                throw Describe(error);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (client.IsConnected)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await client.DisconnectAsync(quit: true, limit.Token);
                }
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ProtocolException or CommandException)
            {
                // The messages have already been accepted or refused: the goodbye does not matter.
            }

            client.Dispose();
        }
    }
}
