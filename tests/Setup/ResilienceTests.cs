using System.Diagnostics;
using System.Net;
using ToolsInventory.Setup;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>What breaks a server in real life. After each fault the site must work again, and nobody has to touch it.</summary>
[Collection("IIS")]
public sealed class ResilienceTests(Installation installation) : IClassFixture<Installation>
{
    private readonly SetupContext _context = installation.Context;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Pool => _context.Answers.SiteName;

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task However_many_times_its_process_dies_the_site_comes_back()
    {
        RequireInstallation();
        for (var death = 1; death <= 8; death++)
        {
            await AnswersAsync("/health/live", HttpStatusCode.OK, $"after {death - 1} deaths");
            using var process = Worker() ?? throw new InvalidOperationException("The pool has no process.");
            process.Kill();
            await process.WaitForExitAsync(Token);
        }

        await AnswersAsync("/", HttpStatusCode.OK, "after 8 deaths");
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task When_windows_starts_the_site_is_ready_before_the_first_visitor()
    {
        RequireInstallation();
        await RestartWebServerAsync();
        // Nobody asks for a page: the application must have been loaded all the same.
        await UntilAsync(() => Task.FromResult(IsLoaded()), "The application has not been loaded by itself.");
        await AnswersAsync("/", HttpStatusCode.OK, "after the restart");
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task Started_before_the_database_it_works_as_soon_as_the_database_is_there()
    {
        RequireInstallation();
        var database = _context.Answers.Database;
        await Installation.ExecuteAsync("master", $"ALTER DATABASE [{database}] SET OFFLINE WITH ROLLBACK IMMEDIATE;");
        try
        {
            await AnswersAsync("/health/ready", HttpStatusCode.ServiceUnavailable, "without the database");
            await RestartWebServerAsync();
            await AnswersAsync("/health/live", HttpStatusCode.OK, "started without the database");
            await AnswersAsync("/health/ready", HttpStatusCode.ServiceUnavailable, "started without the database");
        }
        finally
        {
            await Installation.ExecuteAsync("master", $"ALTER DATABASE [{database}] SET ONLINE;");
        }

        var watch = Stopwatch.StartNew();
        await AnswersAsync("/health/ready", HttpStatusCode.OK, "with the database back");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"It took {watch.Elapsed.TotalSeconds:0} seconds.");
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task A_process_that_no_longer_answers_is_replaced_and_a_site_stopped_on_purpose_is_left_alone()
    {
        RequireInstallation();
        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the beginning");
        using var frozen = Worker() ?? throw new InvalidOperationException("The pool has no process.");
        Assert.Equal(0, NtSuspendProcess(frozen.Handle));
        var before = DateTime.Now.AddSeconds(-1);
        try
        {
            Run("schtasks.exe", "/Run", "/TN", _context.TaskNameOf(SetupContext.WatchCommand));
            await UntilAsync(() => Task.FromResult(Worker() is { } other && other.Id != frozen.Id), "The process has not been replaced.", seconds: 90);
            await AnswersAsync("/health/live", HttpStatusCode.OK, "with the new process");
        }
        finally
        {
            if (!frozen.HasExited)
            {
                frozen.Kill();
            }
        }

        Assert.True(frozen.HasExited);

        using var log = new EventLog("Application");
        Assert.Contains(log.Entries.Cast<EventLogEntry>().Reverse().TakeWhile(e => e.TimeGenerated >= before), e => e.Source == Pool && e.InstanceId == 4011);

        Run("inetsrv\\appcmd.exe", "stop", "apppool", $"/apppool.name:{Pool}");
        try
        {
            Run("schtasks.exe", "/Run", "/TN", _context.TaskNameOf(SetupContext.WatchCommand));
            await Task.Delay(TimeSpan.FromSeconds(5), Token);
            Assert.Null(Worker());
        }
        finally
        {
            Run("inetsrv\\appcmd.exe", "start", "apppool", $"/apppool.name:{Pool}");
        }

        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the end");
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern int NtSuspendProcess(IntPtr process);

    /// <summary>What Windows does at start-up with the two services, without restarting the machine.</summary>
    private static async Task RestartWebServerAsync()
    {
        Run("net.exe", "stop", "WAS", "/y");
        Run("net.exe", "start", "W3SVC");
        await Task.Delay(500, Token);
    }

    private bool IsLoaded()
    {
        try
        {
            using var process = Worker();
            return process?.Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase)) == true;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false; // It is just starting, or ending.
        }
    }

    private Process? Worker()
    {
        var output = Run("inetsrv\\appcmd.exe", "list", "wp", $"/apppool.name:{Pool}", "/text:WP.NAME").Trim();
        try
        {
            return int.TryParse(output.Split('\n')[0].Trim(), out var id) ? Process.GetProcessById(id) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private async Task AnswersAsync(string path, HttpStatusCode expected, string when)
    {
        var last = "nothing";
        await UntilAsync(
            async () =>
            {
                try
                {
                    using var client = InstallationTests.Client(_context, signIn: true);
                    using var response = await client.GetAsync(new Uri(_context.SiteUrl + path), Token);
                    last = $"{(int)response.StatusCode}";
                    return response.StatusCode == expected;
                }
                catch (HttpRequestException error)
                {
                    last = error.Message;
                    return false;
                }
            },
            () => $"{path} {when}: expected {(int)expected}, last answer {last}.");
    }

    private static Task UntilAsync(Func<Task<bool>> isTrue, string problem, int seconds = 40) => UntilAsync(isTrue, () => problem, seconds);

    private static async Task UntilAsync(Func<Task<bool>> isTrue, Func<string> problem, int seconds = 40)
    {
        var watch = Stopwatch.StartNew();
        while (!await isTrue())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), problem());
            await Task.Delay(300, Token);
        }
    }

    private static string Run(string tool, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), arguments)
        {
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var error = process.StandardError.ReadToEndAsync(Token);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output + error.GetAwaiter().GetResult();
    }

    private void RequireInstallation()
    {
        Assert.SkipWhen(Installation.Package is null, "TI_PACKAGE is not set.");
        Assert.True(installation.Outcome == SetupOutcome.Completed, installation.Log.ToString());
    }
}
