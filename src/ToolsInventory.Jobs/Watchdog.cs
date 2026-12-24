using System.ComponentModel;
using System.Diagnostics;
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
internal sealed class Watchdog(string site, Uri address, IPAddress server)
{
    private const int Attempts = 3;
    private const int EventId = 4011;
    private const int LogRetentionDays = 30;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);
    private static readonly string AppCmd = Path.Combine(Environment.SystemDirectory, "inetsrv", "appcmd.exe");

    /// <summary>True when the site answers, or is stopped on purpose.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        DeleteOldLogs();
        var last = "";
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var state = StateOf("apppool");
            if (state == "Stopped" || StateOf("site") == "Stopped")
            {
                return true; // Setup is at work, or an administrator has stopped it.
            }

            // Without the web service of Windows IIS knows no state. Starting it is up to its recovery settings, or to a person.
            last = state == "Started" ? await ProblemAsync(cancellationToken) : $"the pool is not running: {(state.Length == 0 ? "unknown" : state)}";
            if (last.Length == 0)
            {
                return true;
            }

            if (attempt < Attempts)
            {
                await Task.Delay(Pause, cancellationToken);
            }
        }

        if (StateOf("apppool") == "Stopped")
        {
            return true;
        }

        var ended = EndProcesses();
        EventLog.WriteEntry(
            site, $"The site did not answer {Attempts} times in a row ({last}). Processes ended, so that Windows starts a new one: {ended}.", EventLogEntryType.Error, EventId);
        return false;
    }

    /// <summary>
    /// Ended, and not recycled: IIS would start a new process at once, but the frozen one would go on taking requests, that nobody
    /// answers, until its time to close expires.
    /// </summary>
    private int EndProcesses()
    {
        var ended = 0;
        foreach (var line in Run("list", "wp", $"/apppool.name:{site}", "/text:WP.NAME").Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var process = Process.GetProcessById(int.Parse(line, NumberStyles.None, CultureInfo.InvariantCulture));
                // As long as it is held open, Windows cannot give its number to another one. Before, it may already have done so.
                _ = process.SafeHandle;
                if (string.Equals(process.ProcessName, "w3wp", StringComparison.OrdinalIgnoreCase))
                {
                    process.Kill();
                    ended++;
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // It has ended by itself in the meantime.
            }
        }

        return ended;
    }

    private string StateOf(string kind) => Run("list", kind, $"/name:{site}", "/text:state").Output;

    /// <summary>
    /// IIS writes a line for each request and never deletes anything: in some years it would fill the disk. Only the folder of
    /// this site, that only system and administrators can write.
    /// </summary>
    private void DeleteOldLogs()
    {
        try
        {
            var root = Environment.ExpandEnvironmentVariables(Run("list", "site", $"/name:{site}", "/text:logFile.directory").Output);
            if (!Path.IsPathFullyQualified(root) || !int.TryParse(Run("list", "site", $"/name:{site}", "/text:SITE.ID").Output, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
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

    private static (int ExitCode, string Output) Run(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(AppCmd, arguments) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
