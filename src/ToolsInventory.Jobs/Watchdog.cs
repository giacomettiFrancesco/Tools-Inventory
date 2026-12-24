using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace ToolsInventory.Jobs;

/// <summary>
/// Windows starts again a process that dies. One that is alive and does not answer is noticed only from outside: this asks
/// it a page that needs neither the database nor a sign-in and, if it does not come, ends the process.
/// It runs as SYSTEM, the only account that can: everything it needs is in the task, written by Setup. It never reads the data
/// folder, where the site can write.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Watchdog(string site, Uri address, IPAddress server, string? tool = null)
{
    private const int Attempts = 3;
    private const int EventId = 4011;
    private const int StartedAgainEventId = 4012;
    private const int LogRetentionDays = 30;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A site may take its time to start, on a server just switched on or while it confirms a change of database (60 seconds). The
    /// control runs every minute: without this it would end one process after the other, each while it is starting.
    /// </summary>
    private static readonly TimeSpan StillStarting = TimeSpan.FromMinutes(2);

    /// <summary>Some runs of this control. Each failed attempt leaves another event.</summary>
    private static readonly TimeSpan DisabledWithin = TimeSpan.FromMinutes(15);
    private readonly string _appCmd = tool ?? Path.Combine(Environment.SystemDirectory, "inetsrv", "appcmd.exe");

    /// <summary>True when the site answers, or is stopped on purpose.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        DeleteOldLogs();
        var disabled = StateOf("apppool") == "Stopped" && WindowsHasDisabledThePool();
        if (disabled)
        {
            Run("start", "apppool", $"/apppool.name:{site}");
            EventLog.WriteEntry(site, "Windows had disabled the application pool because its account could not sign in: started again.", EventLogEntryType.Warning, StartedAgainEventId);
        }

        var last = "";
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            // First the site: if it answers it is not touched, whatever IIS says or does not manage to say.
            last = await ProblemAsync(cancellationToken);
            if (last.Length == 0)
            {
                return true;
            }

            if (StateOf("apppool") == "Stopped" || StateOf("site") == "Stopped")
            {
                return !disabled; // Setup is at work, or an administrator has stopped it. Or the account still cannot sign in: another time.
            }
            if (attempt < Attempts)
            {
                await Task.Delay(Pause, cancellationToken);
            }
        }

        var state = StateOf("apppool");
        if (state == "Stopped")
        {
            return !disabled;
        }

        if (state == "Started" && Processes().Any(IsStarting))
        {
            return false; // Another time, if it still does not answer.
        }

        // Without its state (the web service of Windows is stopped, or somebody has the settings of IIS open) it may be stopped on purpose.
        var done = state == "Started" ? $"Processes ended, so that Windows starts a new one: {EndProcesses()}." : "The state of the pool cannot be read: nothing has been done.";
        EventLog.WriteEntry(site, $"The site did not answer {Attempts} times in a row ({last}). {done}", EventLogEntryType.Error, EventId);
        return false;
    }

    /// <summary>
    /// Ended, and not recycled: IIS would start a new process at once, but the frozen one would go on taking requests, that nobody
    /// answers, until its time to close expires.
    /// </summary>
    private int EndProcesses()
    {
        var ended = 0;
        foreach (var process in Processes())
        {
            try
            {
                process.Kill();
                ended++;
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                // It has ended by itself in the meantime.
            }
        }

        return ended;
    }

    /// <summary>The processes of the site, held open: as long as they are, Windows cannot give their numbers to others.</summary>
    private List<Process> Processes()
    {
        var found = new List<Process>();
        foreach (var line in Run("list", "wp", $"/apppool.name:{site}", "/text:WP.NAME").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                continue;
            }

            try
            {
                var process = Process.GetProcessById(id);
                _ = process.SafeHandle;
                // Before being held, the number may already have been given to another one.
                if (string.Equals(process.ProcessName, "w3wp", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(process);
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // It has ended by itself in the meantime.
            }
        }

        return found;
    }

    private static bool IsStarting(Process process)
    {
        try
        {
            return DateTime.Now - process.StartTime < StillStarting;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return true; // It has just ended: another one is about to start.
        }
    }

    /// <summary>
    /// One failed sign-in of its account is enough for Windows to close a pool for good, whatever its settings: it happens when a
    /// server starts before the domain controllers. For IIS it is then stopped, as if somebody had done it: only the event tells.
    /// A recent one, so that a pool stopped on purpose stays so.
    /// </summary>
    private bool WindowsHasDisabledThePool()
    {
        var query = $"*[System[Provider[@Name='Microsoft-Windows-WAS'] and (EventID=5057 or EventID=5059) and TimeCreated[timediff(@SystemTime) <= {DisabledWithin.TotalMilliseconds:0}]] and EventData[Data[@Name='AppPoolID']='{site}']]";
        try
        {
            using var log = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
            using var found = log.ReadEvent();
            return found is not null;
        }
        catch (EventLogException)
        {
            return false;
        }
    }

    private string StateOf(string kind) => Run("list", kind, $"/name:{site}", "/text:state");

    /// <summary>
    /// IIS writes a line for each request and never deletes anything: in some years it would fill the disk. Only the folder of
    /// this site, that only system and administrators can write.
    /// </summary>
    private void DeleteOldLogs()
    {
        try
        {
            var root = Environment.ExpandEnvironmentVariables(Run("list", "site", $"/name:{site}", "/text:logFile.directory"));
            if (!Path.IsPathFullyQualified(root) || !int.TryParse(Run("list", "site", $"/name:{site}", "/text:SITE.ID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                return;
            }

            var folder = new DirectoryInfo(Path.Combine(root, string.Create(CultureInfo.InvariantCulture, $"W3SVC{id}")));
            foreach (var log in folder.Exists ? folder.EnumerateFiles("*.log").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-LogRetentionDays)) : [])
            {
                log.Delete();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Another time: what counts here is the site.
        }
    }

    private async Task<string> ProblemAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ConnectCallback = async (context, token) =>
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(server, context.DnsEndPoint.Port), token);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };
#pragma warning disable CA5359 // Only whether this machine answers itself. An expired certificate is not a reason to replace the process.
            handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true };
#pragma warning restore CA5359
            using var client = new HttpClient(handler) { Timeout = Patience };
            using var response = await client.GetAsync(new Uri(address, "/health/live"), cancellationToken);
            // Whoever refuses is alive. Only an error of the server may mean that the application has not started.
            return (int)response.StatusCode < 500 ? "" : $"answer {(int)response.StatusCode}";
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return error is TaskCanceledException ? $"nothing in {Patience.TotalSeconds:0} seconds" : error.Message;
        }
    }

    /// <summary>Empty when it fails: the text of an error must never be taken for a state or for the number of a process.</summary>
    private string Run(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(_appCmd, arguments) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : "";
    }
}
