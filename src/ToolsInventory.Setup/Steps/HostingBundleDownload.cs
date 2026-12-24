using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ToolsInventory.Setup.Steps;

/// <param name="Version">Version, such as 10.0.16.</param>
/// <param name="Address">Where the installer is.</param>
/// <param name="Sha512">Its hash, from the same list.</param>
public sealed record HostingBundleRelease(string Version, Uri Address, string Sha512);

/// <summary>
/// The newest installer of the Hosting Bundle, from the list that Microsoft publishes. Only from that site, without following it
/// elsewhere. The hash tells a download that went wrong; that it comes from Microsoft is told by its signature, checked before
/// it is started.
/// </summary>
/// <param name="handler">Network. Another one only in tests.</param>
public sealed partial class HostingBundleDownload(HttpMessageHandler? handler = null)
{
    public const string Host = "builds.dotnet.microsoft.com";
    private const string FileName = "dotnet-hosting-win.exe";
    private const long Megabyte = 1024 * 1024;
    private const long MaximumBytes = 500 * Megabyte;
    private static readonly Uri List = new($"https://{Host}/dotnet/release-metadata/10.0/releases.json");
    private const long Step = 25 * Megabyte;

    /// <summary>Without a single byte for this long, the connection is considered lost. A slow one may take its time.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <exception cref="InvalidOperationException">No connection, or an answer that is not the expected one.</exception>
    public HostingBundleRelease FindLatest() => Try(async client =>
    {
        client.MaxResponseContentBufferSize = 20 * 1024 * 1024;
        client.Timeout = TimeSpan.FromSeconds(30);
        using var list = JsonDocument.Parse(await client.GetStringAsync(List));
        foreach (var release in list.RootElement.GetProperty("releases").EnumerateArray())
        {
            // The newest come first. A release may change only the SDK, and have no installer.
            if (release.TryGetProperty("aspnetcore-runtime", out var runtime) && runtime.ValueKind == JsonValueKind.Object && runtime.GetProperty("version").GetString() is { } version
                && VersionPattern().IsMatch(version)
                && runtime.GetProperty("files").EnumerateArray().FirstOrDefault(f => f.GetProperty("name").GetString() == FileName) is { ValueKind: JsonValueKind.Object } file)
            {
                var hash = file.GetProperty("hash").GetString() ?? "";
                return Uri.TryCreate(file.GetProperty("url").GetString(), UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort
                    && address.Host == Host && HashPattern().IsMatch(hash)
                    ? new HostingBundleRelease(version, address, hash)
                    : throw new InvalidDataException("l'elenco di Microsoft non ha il formato previsto");
            }
        }

        throw new InvalidDataException("nell'elenco di Microsoft non c'è nessuna versione 10");
    });

    /// <summary>Saves the installer in the folder and returns its path.</summary>
    /// <exception cref="InvalidOperationException">No connection, or not the file of the list.</exception>
    public string Save(HostingBundleRelease release, string directory, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(log);
        return Try(async client =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var limit = new CancellationTokenSource(Patience);
            using var response = await client.GetAsync(release.Address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            var path = Path.Combine(directory, $"dotnet-hosting-{release.Version}-win.exe");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            await using (var source = await response.Content.ReadAsStreamAsync(limit.Token))
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[128 * 1024];
                var said = 0L;
                for (int read; (read = await source.ReadAsync(buffer, limit.Token)) > 0;)
                {
                    limit.CancelAfter(Patience); // From the last byte that has arrived.
                    if (target.Length + read > MaximumBytes)
                    {
                        throw new InvalidDataException("il file è troppo grande");
                    }

                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), limit.Token);
                    if (target.Length - said >= Step)
                    {
                        said = target.Length;
                        await log.WriteLineAsync($"[scarico] {said / Megabyte} MB{(response.Content.Headers.ContentLength is { } total ? $" di {total / Megabyte}" : "")}");
                    }
                }
            }

            return Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha512, StringComparison.OrdinalIgnoreCase)
                ? path
                : throw new InvalidDataException("il file scaricato non è quello dell'elenco");
        });
    }

    private T Try<T>(Func<HttpClient, Task<T>> work)
    {
        try
        {
            using var client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: handler is null);
            return Task.Run(() => work(client)).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidDataException or JsonException or KeyNotFoundException or IOException or InvalidOperationException)
        {
            var reason = error is OperationCanceledException ? "nessuna risposta" : error.Message;
            throw new InvalidOperationException($"non è stato possibile scaricare ASP.NET Core Hosting Bundle da {Host} ({reason}). Scaricalo da un altro computer e metti il file accanto a Setup.", error);
        }
    }

    [GeneratedRegex("^10\\.0\\.[0-9]{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[A-Fa-f0-9]{128}$", RegexOptions.CultureInvariant)]
    private static partial Regex HashPattern();
}
