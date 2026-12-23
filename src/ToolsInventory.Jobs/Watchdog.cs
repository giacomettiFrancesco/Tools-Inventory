using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace ToolsInventory.Jobs;

/// <summary>
/// Windows starts again a process that dies. One that is alive and does not answer is noticed only from outside: this asks
/// it a page that needs neither the database nor a sign-in and, if it does not come, has IIS replace the process.
/// It runs as SYSTEM, the only account that can: everything it needs is in the task, written by Setup. It never reads the data
/// folder, where the site can write.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Watchdog(string site, Uri address, IPAddress server)
{
    private const int Attempts = 3;
    private const int EventId = 4011;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);
    private static readonly string AppCmd = Path.Combine(Environment.SystemDirectory, "inetsrv", "appcmd.exe");

    /// <summary>True when the site answers, or is stopped on purpose.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var last = "";
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if (!IsStarted())
            {
                return true; // Setup is at work, or an administrator has stopped it.
            }

            last = await ProblemAsync(cancellationToken);
            if (last.Length == 0)
            {
                return true;
            }

            if (attempt < Attempts)
            {
                await Task.Delay(Pause, cancellationToken);
            }
        }

        if (!IsStarted())
        {
            return true;
        }

        var (exitCode, output) = Run("recycle", "apppool", $"/apppool.name:{site}");
        EventLog.WriteEntry(
            site, $"The site did not answer {Attempts} times in a row ({last}). Process replaced: {(exitCode == 0 ? "yes" : output)}.", EventLogEntryType.Error, EventId);
        return false;
    }

    private bool IsStarted() => Run("list", "apppool", $"/name:{site}", "/text:state").Output == "Started";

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
