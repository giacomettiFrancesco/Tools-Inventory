using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ToolsInventory.Soak;

/// <summary>How the requests have gone, for each kind.</summary>
internal sealed class Timings
{
    private readonly ConcurrentQueue<(TimeSpan At, string Kind, double Milliseconds, int Status)> _all = new();
    private readonly Stopwatch _since = Stopwatch.StartNew();

    public ConcurrentDictionary<string, int> Problems { get; } = new();

    public TimeSpan Now => _since.Elapsed;

    public void Add(string kind, double milliseconds, int status) => _all.Enqueue((_since.Elapsed, kind, milliseconds, status));

    /// <summary>Of the answers that have succeeded: those during a fault would only measure the fault.</summary>
    public (int Count, double Median, double Percentile95) Of(string? kind, TimeSpan from, TimeSpan to)
    {
        var values = _all.Where(t => t.At >= from && t.At < to && t.Status is >= 200 and < 400 && (kind is null || t.Kind == kind)).Select(t => t.Milliseconds).Order().ToList();
        return values.Count == 0 ? (0, 0, 0) : (values.Count, values[values.Count / 2], values[(int)(values.Count * 0.95)]);
    }

    public IEnumerable<string> Kinds => _all.Select(t => t.Kind).Distinct().Order();

    public string Statuses() => string.Join(", ", _all.GroupBy(t => t.Status).OrderBy(g => g.Key).Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key}: {g.Count()}")));
}

/// <summary>People who work, change their mind, close the browser and lose the network.</summary>
internal sealed partial class People(Uri site, Account account, Timings timings, int instruments, DateOnly today) : IDisposable
{
    private static readonly string[] Searches = ["metro", "SN1", "calibro *", "\U0001F527", "%_[", "Reparto"];

    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        SslOptions = new() { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { BaseAddress = site, Timeout = TimeSpan.FromSeconds(100) };

    public void Dispose() => _client.Dispose();

    public async Task RecordAsync(string user, Random random, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await PauseAsync(random, 6_000, 14_000, stop);
            var instrument = random.Next(1, instruments + 1);
            var page = await GetAsync(user, $"/strumenti/{instrument}/taratura", "form", stop);
            if (page is not { Status: 200 } || Number().Match(page.Body) is not { Success: true } number)
            {
                continue; // Away, or retired.
            }

            var form = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = TokenField().Match(page.Body).Groups[1].Value,
                ["RequestId"] = RequestField().Match(page.Body).Groups[1].Value,
                ["Number"] = number.Groups[1].Value,
                ["Date"] = today.AddDays(-random.Next(0, 30)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["InTolerance"] = "true",
                ["Suitable"] = "true",
                ["Notes"] = random.Next(4) == 0 ? "Prova \U0001F527 \u202Eodnauq\u202C \u0000 fine" : "",
            };
            if (random.Next(8) == 0)
            {
                (form["InTolerance"], form["Suitable"]) = ("false", "false");
            }

            var documents = Enumerable.Range(0, random.Next(10) switch { < 7 => 1, < 9 => 2, _ => 3 }).Select(_ => NewPdf(random)).ToList();
            var wrong = random.Next(30) == 0;
            if (wrong)
            {
                documents[^1] = "MZ this is not a document"u8.ToArray();
            }

            var sent = new Sent(
                Guid.Parse(form["RequestId"]), instrument, int.Parse(form["Number"], CultureInfo.InvariantCulture), DateOnly.Parse(form["Date"], CultureInfo.InvariantCulture),
                form["Suitable"] == "true", SiteHost.SidOf(user), [.. documents.Select(Account.HashOf)]);
            account.Add(sent);
            account.Settle(sent, await SendUntilAnsweredAsync(user, page.Cookie, form, documents, sent, random, stop));
        }
    }

    /// <summary>As the page does: the same form is sent again until somebody says yes or no. Now and then the person gives up.</summary>
    private async Task<Outcome> SendUntilAnsweredAsync(
        string user, string cookie, Dictionary<string, string> form, List<byte[]> documents, Sent sent, Random random, CancellationToken stop)
    {
        var address = $"/strumenti/{sent.Instrument}/taratura";
        switch (random.Next(20))
        {
            case 0: // The network goes away in the middle of the documents.
                sent.Attempts++;
                await SendAsync(user, address, cookie, () => Content(form, documents, cutAfter: random.Next(0, documents.Max(d => d.Length))), "cut upload", CancellationToken.None);
                break;
            case 1: // The browser is closed while the server is working.
                using (var closed = new CancellationTokenSource(random.Next(1, 120)))
                {
                    sent.Attempts++;
                    await SendAsync(user, address, cookie, () => Content(form, documents), "closed browser", closed.Token);
                }

                break;
            case 2: // Twice at the same moment.
                sent.Attempts++;
                _ = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => SendAsync(user, address, cookie, () => Content(form, documents), "double", CancellationToken.None)));
                break;
        }

        for (var attempt = 0; attempt < 60; attempt++)
        {
            sent.Attempts++;
            var answer = await SendAsync(user, address, cookie, () => Content(form, documents), "save", CancellationToken.None);
            switch (answer?.Status)
            {
                case 302 or 303 when answer.Location?.Contains("salvato", StringComparison.Ordinal) == true:
                    return Outcome.Confirmed;
                case 200:
                    var text = WebUtility.HtmlDecode(Alert().Match(answer.Body).Groups[1].Value).Trim();
                    timings.Problems.AddOrUpdate($"refused: {Digits().Replace(text, "#")}", 1, (_, n) => n + 1);
                    return Outcome.Refused;
                case 400:
                    timings.Problems.AddOrUpdate("400 for a complete form", 1, (_, n) => n + 1);
                    return Outcome.Unknown;
            }

            if (stop.IsCancellationRequested && attempt > 10)
            {
                return Outcome.Unknown;
            }

            if (answer?.Status != 429 && random.Next(25) == 0)
            {
                return Outcome.Unknown; // Goes home.
            }

            await PauseAsync(random, answer?.Status == 429 ? 15_000 : 1_500, answer?.Status == 429 ? 25_000 : 4_000, CancellationToken.None);
        }

        return Outcome.Unknown;
    }

    public async Task ReadAsync(string user, Random random, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await PauseAsync(random, 500, 4_000, stop);
            switch (random.Next(12))
            {
                case 0:
                    await GetAsync(user, "/", "home", stop);
                    break;
                case 1:
                    await GetAsync(user, "/scadenziario", "schedule", stop);
                    break;
                case < 5:
                    await GetAsync(user, $"/strumenti?testo={Uri.EscapeDataString(Searches[random.Next(Searches.Length)])}&pagina={random.Next(1, 40)}", "search", stop);
                    break;
                case < 8 when account.AnyConfirmed(random) is { } known:
                    await DownloadAsync(user, known, random, stop);
                    break;
                case 8:
                    await ExportAsync(user, random, stop);
                    break;
                default:
                    await GetAsync(user, $"/strumenti/{random.Next(1, instruments + 1)}", "card", stop);
                    break;
            }
        }
    }

    public async Task ManageAsync(string user, Random random, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await PauseAsync(random, 10_000, 25_000, stop);
            if (account.AnyConfirmed(random) is not { Voided: false } known || await GetAsync(user, $"/strumenti/{known.Instrument}", "card", stop) is not { Status: 200 } card
                || VoidLink().Matches(card.Body) is not { Count: > 0 } links)
            {
                continue;
            }

            foreach (var link in links.Select(l => l.Value))
            {
                var page = await GetAsync(user, link, "void form", stop);
                if (page is not { Status: 200 } || NumberOnPage(page.Body) != known.Number)
                {
                    continue;
                }

                var answer = await SendAsync(user, link, page.Cookie, () => new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = TokenField().Match(page.Body).Groups[1].Value,
                    ["reason"] = $"Soak {known.Number}",
                }), "void", CancellationToken.None);
                if (answer is { Status: 302 or 303 })
                {
                    known.Voided = true;
                }

                break;
            }
        }
    }

    private static int NumberOnPage(string body) =>
        VoidedNumber().Match(WebUtility.HtmlDecode(body)) is { Success: true } number ? int.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

    private async Task DownloadAsync(string user, Sent known, Random random, CancellationToken stop)
    {
        if (await GetAsync(user, $"/strumenti/{known.Instrument}", "card", stop) is not { Status: 200 } card)
        {
            return;
        }

        if (!card.Body.Contains($"{known.Number}", StringComparison.Ordinal))
        {
            timings.Problems.AddOrUpdate("A confirmed calibration is not on the page of its instrument", 1, (_, n) => n + 1);
        }

        if (DocumentLink().Matches(card.Body) is not { Count: > 0 } links)
        {
            return;
        }

        var link = links[random.Next(links.Count)].Value;
        var watch = Stopwatch.StartNew();
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(stop);
        if (random.Next(10) == 0)
        {
            closed.CancelAfter(random.Next(1, 100));
        }

        try
        {
            using var request = Request(HttpMethod.Get, user, link);
            using var response = await _client.SendAsync(request, closed.Token);
            var content = await response.Content.ReadAsByteArrayAsync(closed.Token);
            timings.Add("document", watch.Elapsed.TotalMilliseconds, (int)response.StatusCode);
            if (response.IsSuccessStatusCode && !Known(Account.HashOf(content)))
            {
                timings.Problems.AddOrUpdate("A document is not one of those sent", 1, (_, n) => n + 1);
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            timings.Add("document", watch.Elapsed.TotalMilliseconds, 0);
        }
    }

    private bool Known(string hash) => account.All.Any(s => s.Hashes.Contains(hash));

    private async Task ExportAsync(string user, Random random, CancellationToken stop)
    {
        if (await GetAsync(user, "/export", "export form", stop) is not { Status: 200 } page)
        {
            return;
        }

        var kind = random.Next(4);
        using var closed = new CancellationTokenSource(random.Next(5) == 0 ? random.Next(20, 1_500) : 100_000);
        await SendAsync(user, "/export/genera", page.Cookie, () => new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenField().Match(page.Body).Groups[1].Value,
            ["formato"] = kind switch { 0 => "Pdf", 1 => "Csv", _ => "Xlsx" },
            ["contenuto"] = kind == 3 ? "InstrumentsAndHistory" : "Instruments",
            ["f0"] = "department",
            ["v0"] = $"{random.Next(1, 13)}",
        }), "export", closed.Token);
    }

    private sealed record Reply(int Status, string Body, string? Location, string Cookie);

    private async Task<Reply?> GetAsync(string user, string address, string kind, CancellationToken stop)
    {
        using var request = Request(HttpMethod.Get, user, address);
        return await ExchangeAsync(request, kind, stop);
    }

    private async Task<Reply?> SendAsync(string user, string address, string cookie, Func<HttpContent> content, string kind, CancellationToken stop)
    {
        using var request = Request(HttpMethod.Post, user, address);
        request.Headers.Add("Cookie", cookie);
        request.Content = content();
        return await ExchangeAsync(request, kind, stop);
    }

    private async Task<Reply?> ExchangeAsync(HttpRequestMessage request, string kind, CancellationToken stop)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await _client.SendAsync(request, stop);
            var body = response.Content.Headers.ContentType?.MediaType == "text/html" ? await response.Content.ReadAsStringAsync(stop) : "";
            if (body.Length == 0)
            {
                await response.Content.CopyToAsync(Stream.Null, stop);
            }

            timings.Add(kind, watch.Elapsed.TotalMilliseconds, (int)response.StatusCode);
            if ((int)response.StatusCode is >= 400 and not 429)
            {
                timings.Problems.AddOrUpdate($"{(int)response.StatusCode} {kind}: {WebUtility.HtmlDecode(Heading().Match(body).Groups[1].Value)}", 1, (_, n) => n + 1);
            }

            var cookie = response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.First().Split(';')[0] : "";
            return new Reply((int)response.StatusCode, body, response.Headers.Location?.ToString(), cookie);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            timings.Add(kind, watch.Elapsed.TotalMilliseconds, 0);
            return null;
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string user, string address)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Add(SiteHost.UserHeader, user);
        return request;
    }

    private static MultipartFormDataContent Content(Dictionary<string, string> form, List<byte[]> documents, int? cutAfter = null)
    {
        var content = new MultipartFormDataContent();
        foreach (var (name, value) in form)
        {
            content.Add(new StringContent(value), name);
        }

        foreach (var (index, document) in documents.Index())
        {
            content.Add(cutAfter is { } bytes ? new StreamContent(new BrokenStream(document, bytes)) : new ByteArrayContent(document), "Document", $"certificato {index + 1} \u00E8.pdf");
        }

        return content;
    }

    private static byte[] NewPdf(Random random)
    {
        var content = new byte[random.Next(40) == 0 ? random.Next(3_000_000, 9_000_000) : random.Next(5_000, 400_000)];
        random.NextBytes(content);
        "%PDF-1.7\n"u8.CopyTo(content);
        return content;
    }

    private static async Task PauseAsync(Random random, int from, int to, CancellationToken stop)
    {
        try
        {
            await Task.Delay(random.Next(from, to), stop);
        }
        catch (OperationCanceledException)
        {
            // The trial is ending.
        }
    }

    /// <summary>Declares its whole length and breaks before the end.</summary>
    private sealed class BrokenStream(byte[] content, int after) : MemoryStream(content, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => Position >= after ? throw new IOException("Cut.") : base.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position >= after ? throw new IOException("Cut.") : base.ReadAsync(buffer[..Math.Min(buffer.Length, 16_384)], cancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    [GeneratedRegex("name=\"RequestId\" value=\"([^\"]+)\"")]
    private static partial Regex RequestField();

    [GeneratedRegex("name=\"Number\" value=\"([0-9]+)\"")]
    private static partial Regex Number();

    [GeneratedRegex("alert-danger[^>]*>([^<]+)")]
    private static partial Regex Alert();

    [GeneratedRegex("<h1[^>]*>([^<]+)")]
    private static partial Regex Heading();

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Digits();

    [GeneratedRegex("/tarature/[0-9]+/annulla")]
    private static partial Regex VoidLink();

    [GeneratedRegex("/tarature/[0-9]+/documenti/[0-9]+")]
    private static partial Regex DocumentLink();

    [GeneratedRegex(@"Taratura n\. ([0-9]+)")]
    private static partial Regex VoidedNumber();
}
