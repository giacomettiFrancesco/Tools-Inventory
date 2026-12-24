using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using ToolsInventory.Jobs;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>What the control of the site does when IIS cannot tell how it is. The rest is tried on the real IIS, in the Setup tests.</summary>
public sealed class WatchdogTests
{
    [Theory]
    [SupportedOSPlatform("windows")]
    [Trait("Req", "NFR-06")]
    [InlineData("ERROR ( hresult:80070020, message:Failed to commit configuration changes. )", 32)]
    [InlineData("ERROR ( hresult:80070021, message:Configuration error )", 33)]
    [InlineData("", 1)]
    public async Task A_site_that_answers_is_never_ended_because_iis_cannot_be_read(string says, int code)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The control works on IIS.");
        var folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            // In the place of appcmd, one that finds the settings of IIS open elsewhere.
            var tool = Path.Combine(folder, "appcmd.cmd");
            await File.WriteAllTextAsync(tool, $"@{(says.Length == 0 ? "rem" : $"echo {says.Replace("(", "^(", StringComparison.Ordinal).Replace(")", "^)", StringComparison.Ordinal)}")}\r\n@exit /b {code}\r\n", stop.Token);
            listener.Start();
            var answering = AnswerAsync(listener, stop.Token);
            var address = new Uri($"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}");
            Assert.True(await new Watchdog("TI-Test-nobody", address, IPAddress.Loopback, tool).RunAsync(stop.Token));
            await stop.CancelAsync();
            await answering;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task AnswerAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(cancellationToken);
                await using var stream = client.GetStream();
                _ = await stream.ReadAsync(new byte[4096], cancellationToken);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\nHealthy"u8.ToArray(), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The end of the test.
        }
    }
}
