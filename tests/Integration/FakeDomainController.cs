using System.Formats.Asn1;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ToolsInventory.Tests.Integration;

/// <summary>
/// On this computer only. It answers the questions that Windows asks before signing in, or nothing at all, refuses every sign-in
/// and remembers what it has received.
/// </summary>
internal sealed class FakeDomainController : IDisposable
{
    private static readonly Asn1Tag Search = new(TagClass.Application, 3);
    private static readonly Asn1Tag SignIn = new(TagClass.Application, 0);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly MemoryStream _received = new();
    private readonly bool _isSilent;

    public FakeDomainController(bool isSilent)
    {
        _isSilent = isSilent;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    public bool HasReceived(string text)
    {
        lock (_received)
        {
            return Encoding.ASCII.GetString(_received.ToArray()).Contains(text, StringComparison.Ordinal);
        }
    }

    public void Dispose() => _listener.Dispose();

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            // The test has ended.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            var buffer = new byte[65_536];
            // On this computer each request, always short, arrives in one piece.
            while (await stream.ReadAsync(buffer) is var count and > 0)
            {
                lock (_received)
                {
                    _received.Write(buffer, 0, count);
                }

                if (!_isSilent)
                {
                    await stream.WriteAsync(AnswerTo(buffer.AsMemory(0, count)));
                }
            }
        }
    }

    private static byte[] AnswerTo(ReadOnlyMemory<byte> request)
    {
        var message = new AsnReader(request, AsnEncodingRules.BER).ReadSequence();
        var id = (int)message.ReadInteger();
        var operation = message.PeekTag();
        return operation.HasSameClassAndValue(Search) ? [.. Message(id, 4, RootEntry), .. Message(id, 5, w => Result(w, 0))]
            : operation.HasSameClassAndValue(SignIn) ? Message(id, 1, w => Result(w, 49))
            : [];
    }

    private static byte[] Message(int id, int operation, Action<AsnWriter> content)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(id);
            using (writer.PushSequence(new Asn1Tag(TagClass.Application, operation)))
            {
                content(writer);
            }
        }

        return writer.Encode();
    }

    private static void Result(AsnWriter writer, int code)
    {
        writer.WriteEncodedValue([0x0a, 1, (byte)code]);
        writer.WriteOctetString([]);
        writer.WriteOctetString([]);
    }

    private static void RootEntry(AsnWriter writer)
    {
        writer.WriteOctetString([]);
        using (writer.PushSequence())
        {
            Attribute("supportedSASLMechanisms", "GSSAPI", "GSS-SPNEGO");
            Attribute("supportedCapabilities", "1.2.840.113556.1.4.800", "1.2.840.113556.1.4.1670");
            Attribute("defaultNamingContext", "DC=ti,DC=example,DC=invalid");
            Attribute("dnsHostName", "localhost");
        }

        void Attribute(string name, params string[] values)
        {
            using (writer.PushSequence())
            {
                writer.WriteOctetString(Encoding.UTF8.GetBytes(name));
                using (writer.PushSetOf())
                {
                    foreach (var value in values)
                    {
                        writer.WriteOctetString(Encoding.UTF8.GetBytes(value));
                    }
                }
            }
        }
    }
}
