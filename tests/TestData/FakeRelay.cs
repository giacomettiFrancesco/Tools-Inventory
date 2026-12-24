using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ToolsInventory.TestData;

public sealed record ReceivedMail(IReadOnlyList<string> Recipients, string Data);

/// <summary>A mail server on this machine that keeps what it receives. Nothing ever leaves.</summary>
public sealed class FakeRelay : IAsyncDisposable
{
    private readonly ConcurrentQueue<ReceivedMail> _received = new();
    private readonly List<TcpListener> _listeners = [];
    private CancellationTokenSource _stop = new();

    public FakeRelay() => Start();

    public int Port { get; private set; }

    public IReadOnlyList<ReceivedMail> Received => [.. _received];

    /// <summary>With a certificate the server offers STARTTLS.</summary>
    public X509Certificate2? Certificate { get; set; }

    /// <summary>With a password the server asks for it, and only on an encrypted connection.</summary>
    public (string User, string Password)? Credentials { get; set; }

    /// <summary>The answer to a recipient, when it is not a yes.</summary>
    public Func<string, int?> Refuse { get; set; } = _ => null;

    /// <summary>Takes the message and closes the connection without an answer, like a server that breaks at the worst moment.</summary>
    public bool BreaksAfterReceiving { get; set; }

    public static X509Certificate2 NewCertificate(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null); // Windows wants a key it can find again.
    }

    /// <summary>On the same port as before, if it was already running.</summary>
    public void Start()
    {
        _stop = new CancellationTokenSource();
        foreach (var address in (IPAddress[])[IPAddress.Loopback, IPAddress.IPv6Loopback])
        {
            try
            {
                var listener = new TcpListener(address, Port);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _listeners.Add(listener);
                _ = AcceptAsync(listener, _stop.Token);
            }
            catch (SocketException) when (address == IPAddress.IPv6Loopback)
            {
                // A machine without IPv6.
            }
        }
    }

    public void Stop()
    {
        _stop.Cancel();
        _listeners.ForEach(l => l.Stop());
        _listeners.Clear();
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _stop.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                _ = TalkAsync(await listener.AcceptTcpClientAsync(cancellationToken), cancellationToken);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopped.
        }
    }

    private async Task TalkAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var connection = client;
        Stream stream = client.GetStream();
        try
        {
            var encrypted = false;
            var signedIn = false;
            var recipients = new List<string>();
            await SayAsync("220 relay.test ESMTP");
            while (await ReadLineAsync(stream, cancellationToken) is { } line)
            {
                var command = line.Split(' ', ':')[0].ToUpperInvariant();
                switch (command)
                {
                    case "EHLO" or "HELO":
                        await SayAsync("250-relay.test");
                        if (Certificate is not null && !encrypted)
                        {
                            await SayAsync("250-STARTTLS");
                        }

                        if (Credentials is not null && encrypted)
                        {
                            await SayAsync("250-AUTH PLAIN");
                        }

                        await SayAsync("250 8BITMIME");
                        break;
                    case "STARTTLS" when Certificate is not null:
                        await SayAsync("220 go ahead");
                        var secure = new SslStream(stream);
                        // Offline: whatever else is contacted is the work of the client under test.
                        await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = SslStreamCertificateContext.Create(Certificate, null, offline: true) }, cancellationToken);
                        (stream, encrypted) = (secure, true);
                        break;
                    case "AUTH":
                        var parts = line.Split(' ');
                        if (parts.Length < 3)
                        {
                            await SayAsync("334 ");
                        }

                        var given = Encoding.UTF8.GetString(Convert.FromBase64String(parts.Length < 3 ? await ReadLineAsync(stream, cancellationToken) ?? "" : parts[2]));
                        signedIn = Credentials is { } wanted && given.EndsWith($"\0{wanted.User}\0{wanted.Password}", StringComparison.Ordinal);
                        await SayAsync(signedIn ? "235 welcome" : $"535 refused: {given}");
                        break;
                    case "MAIL":
                        recipients.Clear();
                        await SayAsync(Credentials is null || signedIn ? "250 ok" : "530 sign in first");
                        break;
                    case "RCPT":
                        var recipient = line[(line.IndexOf('<', StringComparison.Ordinal) + 1)..line.IndexOf('>', StringComparison.Ordinal)];
                        if (Refuse(recipient) is { } code)
                        {
                            await SayAsync($"{code} no");
                            break;
                        }

                        recipients.Add(recipient);
                        await SayAsync("250 ok");
                        break;
                    case "DATA":
                        await SayAsync("354 go on");
                        var data = new StringBuilder();
                        while (await ReadLineAsync(stream, cancellationToken) is { } text && text != ".")
                        {
                            data.Append(text.StartsWith('.') ? text[1..] : text).Append("\r\n");
                        }

                        _received.Enqueue(new ReceivedMail([.. recipients], data.ToString()));
                        if (BreaksAfterReceiving)
                        {
                            return;
                        }

                        await SayAsync("250 taken");
                        break;
                    case "QUIT":
                        await SayAsync("221 bye");
                        return;
                    default:
                        await SayAsync(command is "RSET" or "NOOP" ? "250 ok" : "502 what?");
                        break;
                }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException
            or System.Security.Authentication.AuthenticationException)
        {
            // The other side has gone away, or has not trusted the certificate.
        }
        finally
        {
            await stream.DisposeAsync();
        }

        ValueTask SayAsync(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"), cancellationToken);
    }

    /// <summary>One byte at a time: nothing of what follows STARTTLS must be read too early.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (await stream.ReadAsync(one, cancellationToken) == 1)
        {
            if (one[0] == '\n')
            {
                return Encoding.UTF8.GetString([.. line]).TrimEnd('\r');
            }

            line.Add(one[0]);
        }

        return null;
    }
}
