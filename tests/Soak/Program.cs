using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Mail;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using ToolsInventory.Soak;
using ToolsInventory.TestData;
using ToolsInventory.Tests.Integration;

// Usage: ToolsInventory.Soak run <folder> <minutes> <people> <database>    the trial
//        ToolsInventory.Soak site <folder> <port>                         the site, started by the trial
// Exit code 0 only if what is in the database is exactly what the people have been told.
if (args is ["site", var siteFolder, var sitePort])
{
    return await SiteHost.RunAsync(siteFolder, int.Parse(sitePort, CultureInfo.InvariantCulture));
}

if (args is not ["run", var folder, var minutesText, var peopleText, var databaseName])
{
    await Console.Error.WriteLineAsync("Usage: ToolsInventory.Soak run <folder> <minutes> <people> <database>");
    return 2;
}

// From its own folder, with its own libraries.
var jobsProgram = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/ToolsInventory.Jobs/bin/Release/net10.0", OperatingSystem.IsWindows() ? "ToolsInventory.Jobs.exe" : "ToolsInventory.Jobs"));
var minutes = double.Parse(minutesText, CultureInfo.InvariantCulture);
var people = int.Parse(peopleText, CultureInfo.InvariantCulture);
Directory.CreateDirectory(folder);
await using var report = new StreamWriter(Path.Combine(folder, "report.txt")) { AutoFlush = true };
var saying = new Lock();
var timings = new Timings();
void Say(string text)
{
    lock (saying)
    {
        var line = $"{timings.Now:hh\\:mm\\:ss} {text}";
        Console.WriteLine(line);
        report.WriteLine(line);
    }
}

const int Instruments = 2_000;
await using var database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: Instruments, calibrations: 20_000), default, databaseName);
await using (var db = database.NewContext())
{
    await db.Database.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;");
}

await using var relay = new FakeRelay { Refuse = address => address.Contains("nessuno", StringComparison.Ordinal) ? 550 : address.Contains("pieno", StringComparison.Ordinal) ? 452 : null };
var server = new SqlConnectionStringBuilder(database.ConnectionString).DataSource;
var data = Path.Combine(folder, "data");
var files = new InstallationFiles(data);
foreach (var directory in (string[])[files.ConnectionDirectory, files.KeysDirectory, files.LogsDirectory, files.ImportDirectory, files.ImportReportDirectory, Path.Combine(folder, "temp")])
{
    Directory.CreateDirectory(directory);
}

files.Write(new HostSettings
{
    InstallationId = InventoryDatabase.Server.InstallationId,
    ActivationEpoch = InventoryDatabase.Server.ActivationEpoch,
    AdministratorsGroupSid = SimulatedDirectory.GroupSid(ToolsInventory.Application.Security.AppRole.Administrator),
    SiteHost = "localhost",
    EventSource = "",
    CertificateThumbprint = "",
    SqlServer = server,
    TrustSqlCertificate = true,
    AllowedDnsSuffixes = ["localhost"],
    AllowedMailPorts = [relay.Port],
    AllowUnencryptedMail = true,
    TestEnvironment = true,
});
files.Write(new ConnectionSettings(new SqlTarget(server, databaseName), null, ConnectionState.Confirmed));
await ConfigureMailAsync();

var port = FreePort();
var address = new Uri($"https://127.0.0.1:{port}"); // By number: for "localhost" Windows tries IPv6 first, for two seconds.
Process? site = null;
var starts = 0;
var runs = new Dictionary<(string How, int Code), int>();
using var probe = new HttpClient(new SocketsHttpHandler { SslOptions = new() { RemoteCertificateValidationCallback = (_, _, _, _) => true } }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(5) };
probe.DefaultRequestHeaders.Add(SiteHost.UserHeader, "reader-9999");
await StartSiteAsync();
var faults = new Faults(database.ConnectionString, WorksAsync, Say);
var account = new Account(Path.Combine(folder, "account.jsonl"));
using var crowd = new People(address, account, timings, Instruments, new RomeClock(TimeProvider.System).Today);
var length = TimeSpan.FromMinutes(minutes);
var start = timings.Now;
using var stop = new CancellationTokenSource(length);
using var stopWatching = new CancellationTokenSource();
var seeds = new Random(20261223);
var watching = WatchAsync(stopWatching.Token);
var jobs = JobsAsync(new Random(seeds.Next()), stop.Token);
// The process is killed only in the first third: then it must live long enough to show whether it grows.
var breaking = faults.RunAsync(new Random(seeds.Next()), () => timings.Now - start < length / 3, RestartSiteAsync, () => site, stop.Token);
var working = new List<Task>();
for (var i = 0; i < people; i++)
{
    var random = new Random(seeds.Next());
    var number = i;
    working.Add((i % 10) switch
    {
        < 5 => crowd.RecordAsync($"operator-{number}", random, stop.Token),
        < 9 => crowd.ReadAsync($"reader-{number}", random, stop.Token),
        _ => crowd.ManageAsync($"operator-{5_000 + number}", random, stop.Token),
    });
}

Say($"{people} people for {minutes} minutes on {server} / {databaseName}, site at port {port}");
await breaking;
foreach (var task in working.Append(jobs))
{
    try
    {
        await task;
    }
    catch (Exception error)
    {
        // A mistake of this program: the comparison must be made all the same.
        Say($"SOMEBODY HAS STOPPED WORKING: {error}");
    }
}

Say("everybody has gone home");
await faults.RepairAsync();
while (!await WorksAsync())
{
    await Task.Delay(500);
}

// The mail that is still waiting leaves now, without faults.
await RunJobsAsync(null);
await Task.Delay(TimeSpan.FromSeconds(30));
await stopWatching.CancelAsync();
await watching;
var (differences, figures) = await account.CompareAsync(database.ConnectionString);
var mail = await CompareMailAsync();
Say("--- times of the answers, ms (number, median, 95th percentile): first and last quarter");
var quarter = length / 4;
foreach (var kind in timings.Kinds.Prepend(null))
{
    var (first, last) = (timings.Of(kind, start, start + quarter), timings.Of(kind, start + length - quarter, TimeSpan.MaxValue));
    Say(string.Create(CultureInfo.InvariantCulture, $"{kind ?? "all",-16} {first.Count,7} {first.Median,8:0.0} {first.Percentile95,8:0.0}   {last.Count,7} {last.Median,8:0.0} {last.Percentile95,8:0.0}"));
}

Say($"answers by status (0: none): {timings.Statuses()}");
foreach (var (problem, count) in timings.Problems.OrderByDescending(p => p.Value))
{
    Say($"  {count,6} {problem}");
}

Say("--- seconds to work again after each fault (number, median, worst)");
foreach (var fault in faults.Recoveries.GroupBy(r => r.Fault))
{
    var seconds = fault.Select(f => f.Seconds).Order().ToList();
    Say(string.Create(CultureInfo.InvariantCulture, $"{fault.Key,-34} {seconds.Count,4} {seconds[seconds.Count / 2],6:0.0} {seconds[^1],6:0.0}"));
}

Say($"--- starts of the site: {starts}; runs of the jobs: {string.Join(", ", runs.Select(r => $"{r.Key.How} with {r.Key.Code}: {r.Value}"))}");
Say("--- the account and the database");
foreach (var line in figures.Concat(mail.Figures))
{
    Say(line);
}

foreach (var difference in differences.Concat(mail.Differences).Take(100))
{
    Say($"DIFFERENCE {difference}");
}

var wrong = differences.Count + mail.Differences.Count;
Say(wrong == 0 ? "The two accounts agree." : $"{wrong} differences.");
site!.Kill();
await site.WaitForExitAsync();
return wrong == 0 ? 0 : 1;

async Task<bool> WorksAsync()
{
    try
    {
        using var response = await probe.GetAsync(new Uri("/strumenti", UriKind.Relative));
        return response.StatusCode == HttpStatusCode.OK;
    }
    catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
    {
        return false;
    }
}

async Task StartSiteAsync()
{
    var information = new ProcessStartInfo(Environment.ProcessPath!, ["site", folder + Path.DirectorySeparatorChar + "data", port.ToString(CultureInfo.InvariantCulture)])
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    information.Environment["TEMP"] = information.Environment["TMP"] = Path.Combine(folder, "temp");
    site = Process.Start(information)!;
    site.OutputDataReceived += (_, _) => { };
    var errors = Path.Combine(folder, $"site-{++starts}.err.txt");
    site.ErrorDataReceived += (_, e) =>
    {
        if (e.Data is { } text)
        {
            lock (saying)
            {
                File.AppendAllText(errors, text + "\n");
            }
        }
    };
    site.BeginOutputReadLine();
    site.BeginErrorReadLine();
    await Task.CompletedTask;
}

// What IIS does when the process dies: another one at once.
async Task RestartSiteAsync()
{
    site!.Kill();
    await site.WaitForExitAsync();
    await StartSiteAsync();
}

async Task JobsAsync(Random random, CancellationToken token)
{
    while (!token.IsCancellationRequested)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(random.Next(20, 60)), token);
        }
        catch (OperationCanceledException)
        {
            break;
        }

        // One run in five dies in the middle, and the mail server sometimes breaks after taking a message.
        relay.BreaksAfterReceiving = random.Next(6) == 0;
        await RunJobsAsync(random.Next(5) == 0 ? TimeSpan.FromMilliseconds(random.Next(600, 4_000)) : null);
        relay.BreaksAfterReceiving = false;
    }
}

async Task RunJobsAsync(TimeSpan? killAfter)
{
    using var run = Process.Start(new ProcessStartInfo(jobsProgram, ["run", "--data", data])
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    })!;
    var output = Task.WhenAll(run.StandardOutput.ReadToEndAsync(), run.StandardError.ReadToEndAsync());
    using var limit = new CancellationTokenSource(killAfter ?? TimeSpan.FromMinutes(5));
    try
    {
        await run.WaitForExitAsync(limit.Token);
    }
    catch (OperationCanceledException)
    {
        run.Kill();
        await run.WaitForExitAsync(CancellationToken.None);
        if (killAfter is null)
        {
            Say("the jobs have not ended in five minutes");
        }
    }

    await output;
    runs[(killAfter is null ? "ended" : "killed", run.ExitCode)] = runs.GetValueOrDefault((killAfter is null ? "ended" : "killed", run.ExitCode)) + 1;
}

async Task WatchAsync(CancellationToken token)
{
    await using var measures = new StreamWriter(Path.Combine(folder, "measures.csv")) { AutoFlush = true };
    await measures.WriteLineAsync("time;process;workingSetMb;privateMb;handles;threads;sqlConnections;temporaryFiles;logsMb;medianMs;p95Ms;confirmed;faultInProgress");
    var before = timings.Now;
    while (true)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            site!.Refresh();
            var connections = -1;
            await using (var connection = new SqlConnection(new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString))
            {
                await connection.OpenAsync(token);
                await using var command = new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE host_process_id = @process AND database_id = DB_ID(@database)", connection);
                command.Parameters.AddWithValue("@process", site.Id);
                command.Parameters.AddWithValue("@database", databaseName);
                connections = (int)(await command.ExecuteScalarAsync(token))!;
            }

            var now = timings.Now;
            var speed = timings.Of(null, before, now);
            before = now;
            await measures.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"{now:hh\\:mm\\:ss};{site.Id};{site.WorkingSet64 / 1048576.0:0};{site.PrivateMemorySize64 / 1048576.0:0};{site.HandleCount};{site.Threads.Count};{connections};{Directory.GetFiles(Path.Combine(folder, "temp"), "*", SearchOption.AllDirectories).Length};{Directory.GetFiles(files.LogsDirectory).Sum(LengthOf) / 1048576.0:0.0};{speed.Median:0.0};{speed.Percentile95:0.0};{account.All.Count(s => s.Outcome == Outcome.Confirmed)};{faults.Busy}"));
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException or IOException or OperationCanceledException)
        {
            // The process has just been replaced, or it is the end.
        }
    }
}

async Task ConfigureMailAsync()
{
    var managers = Enumerable.Range(1, 8).Select(i => $"gestore{i}@example.invalid").Append("nessuno@example.invalid").Append("pieno@example.invalid").ToList();
    var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    await using var db = database.NewContext();
    foreach (var (section, value) in ((string, string)[])
        [
            ("rules", System.Text.Json.JsonSerializer.Serialize(new Rules { MailOn = true, ManagerAddresses = managers }, options)),
            ("mail", System.Text.Json.JsonSerializer.Serialize(new MailServer { Server = "localhost", Port = relay.Port, Encryption = MailEncryption.None, Sender = "strumenti@example.invalid" }, options)),
        ])
    {
        await db.Database.ExecuteSqlAsync($"INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES ({section}, {value}, N'soak', SYSUTCDATETIME());");
    }
}

// Nothing marked as sent may be missing, and nothing may have arrived that nobody has written.
async Task<(List<string> Differences, List<string> Figures)> CompareMailAsync()
{
    var arrived = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    foreach (var message in relay.Received)
    {
        var line = message.Data.Split("\r\n").First(l => l.StartsWith("Message-Id:", StringComparison.OrdinalIgnoreCase));
        arrived.AddOrUpdate(line[(line.IndexOf('<', StringComparison.Ordinal) + 1)..line.IndexOf('@', StringComparison.Ordinal)], 1, (_, n) => n + 1);
    }

    await using var db = database.NewContext();
    var rows = await db.OutboxMails.Select(m => new { m.MessageKey, m.State, m.Recipient, m.Attempts }).ToListAsync();
    var keys = rows.Select(r => r.MessageKey.ToString("N")).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var differences = rows.Where(r => r.State == MailState.Sent && !arrived.ContainsKey(r.MessageKey.ToString("N"))).Select(r => $"message {r.MessageKey}: marked as sent and never arrived.")
        .Concat(arrived.Keys.Where(k => !keys.Contains(k)).Select(k => $"message {k}: arrived and unknown to the queue."))
        .Concat(rows.Where(r => r.State == MailState.Failed && !r.Recipient.StartsWith("nessuno", StringComparison.Ordinal)).Select(r => $"message {r.MessageKey} to {r.Recipient}: given up."))
        .ToList();
    return (differences,
        [
            $"mail: {rows.Count} prepared, {string.Join(", ", rows.GroupBy(r => r.State).Select(g => $"{g.Key} {g.Count()}"))}; arrived {arrived.Count}, of which more than once {arrived.Values.Count(n => n > 1)}",
        ]);
}

// Of a file that is open the folder shows an old length.
static long LengthOf(string path)
{
    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    return file.Length;
}

static int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var free = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return free;
}
