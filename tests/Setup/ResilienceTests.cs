using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Net;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;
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

        await AnswersAsync("/admin", HttpStatusCode.OK, "after 8 deaths");
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task When_windows_starts_the_site_is_ready_before_the_first_visitor()
    {
        RequireInstallation();
        await RestartWebServerAsync();
        // Nobody asks for a page: the application must have been loaded all the same.
        await UntilAsync(() => Task.FromResult(IsLoaded()), "The application has not been loaded by itself.");
        await AnswersAsync("/admin", HttpStatusCode.OK, "after the restart");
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
        // Within two minutes IIS itself replaces a process that is all still. Without its control it is like one whose pages are
        // blocked while the rest goes on: only the watchdog notices.
        Run("inetsrv\\appcmd.exe", "set", "apppool", Pool, "/processModel.pingingEnabled:false");
        Run("inetsrv\\appcmd.exe", "stop", "apppool", $"/apppool.name:{Pool}");
        await UntilAsync(() => Task.FromResult(Worker() is null), "The old process has not ended.");
        Run("inetsrv\\appcmd.exe", "start", "apppool", $"/apppool.name:{Pool}");
        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the beginning");
        using var frozen = Worker() ?? throw new InvalidOperationException("The pool has no process.");
        Assert.Equal(0, NtSuspendProcess(frozen.Handle));
        try
        {
            // One that has just started may only be slow: it is given two minutes.
            Assert.Equal(1, await WatchAsync());
            Assert.Equal((frozen.Id, 0), (Worker()?.Id, Replacements()));

            // Then the task does it by itself, at one of its runs.
            await UntilAsync(() => Task.FromResult(Worker() is { } other && other.Id != frozen.Id), "The process has not been replaced.", seconds: 260);
            Assert.True(DateTime.Now - frozen.StartTime > TimeSpan.FromMinutes(2));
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

        Assert.Equal(1, Replacements());
        foreach (var kind in (string[])["apppool", "site"])
        {
            // Run to its end, as the task does: nothing happens and nothing is written.
            Run("inetsrv\\appcmd.exe", "stop", kind, $"/{kind}.name:{Pool}");
            try
            {
                Assert.Equal((kind, 0, 1), (kind, await WatchAsync(), Replacements()));
            }
            finally
            {
                Run("inetsrv\\appcmd.exe", "start", kind, $"/{kind}.name:{Pool}");
            }
        }

        Run("inetsrv\\appcmd.exe", "set", "apppool", Pool, "/processModel.pingingEnabled:true");
        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the end");
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task A_pool_that_windows_has_closed_because_its_account_could_not_sign_in_starts_again()
    {
        // As when the server starts before the domain controllers: IIS says "stopped", as if somebody had done it.
        RequireInstallation();
        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the beginning");
        Run("schtasks.exe", "/Change", "/TN", _context.TaskNameOf(SetupContext.WatchCommand), "/DISABLE"); // It runs every minute: here it is run by hand.
        Run("inetsrv\\appcmd.exe", "set", "apppool", Pool, "/processModel.identityType:SpecificUser", "/processModel.userName:ti-test-nobody", "/processModel.password:x");
        try
        {
            await AnswersAsync("/health/live", HttpStatusCode.ServiceUnavailable, "with an account that cannot sign in");
            await UntilAsync(() => Task.FromResult(PoolState() == "Stopped"), "Windows has not closed the pool.");
        }
        finally
        {
            Run("inetsrv\\appcmd.exe", "set", "apppool", Pool, "/processModel.identityType:ApplicationPoolIdentity", "/processModel.userName:", "/processModel.password:");
        }

        Assert.Equal("Stopped", PoolState()); // The account is right again, and nothing happens by itself.
        Run("schtasks.exe", "/Change", "/TN", _context.TaskNameOf(SetupContext.WatchCommand), "/ENABLE");
        Run("schtasks.exe", "/Run", "/TN", _context.TaskNameOf(SetupContext.WatchCommand));
        await AnswersAsync("/health/live", HttpStatusCode.OK, "after the control");
    }

    /// <summary>The control, run to its end as the task does.</summary>
    private async Task<int> WatchAsync()
    {
        using var watch = Process.Start(new ProcessStartInfo(_context.JobsExecutable, [SetupContext.WatchCommand, "--site", Pool, "--url", _context.SiteUrl, "--server", "127.0.0.1"]) { CreateNoWindow = true })!;
        await watch.WaitForExitAsync(Token);
        return watch.ExitCode;
    }

    private string PoolState() => Run("inetsrv\\appcmd.exe", "list", "apppool", $"/name:{Pool}", "/text:state").Trim();

    /// <summary>Replacements written by the watchdog of this installation, whose name is unique.</summary>
    private int Replacements()
    {
        using var log = new EventLogReader(new EventLogQuery("Application", PathType.LogName, $"*[System[Provider[@Name='{Pool}'] and EventID=4011]]"));
        var count = 0;
        while (log.ReadEvent() is { } entry)
        {
            entry.Dispose();
            count++;
        }

        return count;
    }

    [Fact]
    [Trait("Req", "FR-075")]
    public async Task The_final_verification_notices_what_would_leave_the_site_down()
    {
        RequireInstallation();
        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the beginning");
        Assert.Equal(CheckStatus.Passed, await RestartCheckAsync());
        Run("inetsrv\\appcmd.exe", "set", "apppool", Pool, "/failure.rapidFailProtection:true");
        try
        {
            Assert.Equal(CheckStatus.Failed, await RestartCheckAsync());
        }
        finally
        {
            Run("inetsrv\\appcmd.exe", "set", "apppool", Pool, "/failure.rapidFailProtection:false");
        }

        Run("schtasks.exe", "/Change", "/TN", _context.TaskNameOf(SetupContext.WatchCommand), "/DISABLE");
        try
        {
            Assert.Equal(CheckStatus.Failed, await RestartCheckAsync());
        }
        finally
        {
            Run("schtasks.exe", "/Change", "/TN", _context.TaskNameOf(SetupContext.WatchCommand), "/ENABLE");
        }

        async Task<CheckStatus> RestartCheckAsync() => (await new Verification(Program.InstalledContext(_context)).RunAsync(Token, "jobs", "sqlsignin", "redirect", "mail")).Single(r => r.Id == "restart").Status;
    }

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "FR-076")]
    public async Task With_the_web_services_of_windows_stopped_a_repair_says_so_and_touches_nothing()
    {
        RequireInstallation();
        await AnswersAsync("/health/live", HttpStatusCode.OK, "at the beginning");
        using var log = new StringWriter();
        Run("net.exe", "stop", "WAS", "/y");
        try
        {
            Assert.True(await Program.RunAsync("configure", _context, installation.Work, log, new SetupOptions()) == SetupOutcome.ChecksFailed, log.ToString());
            Assert.Contains("Avvia W3SVC", log.ToString(), StringComparison.Ordinal);
            Assert.Null(new SetupJournal(_context.JournalPath).Change);

            // Whoever only removes must not wait for a process that cannot be there.
            var watch = Stopwatch.StartNew();
            Iis.StopPool(Pool);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"It took {watch.Elapsed.TotalSeconds:0} seconds.");
        }
        finally
        {
            Run("net.exe", "start", "W3SVC");
            if (new SetupJournal(_context.JournalPath).Change is not null)
            {
                await Program.RunAsync("rollback", _context, installation.Work, log, new SetupOptions());
            }
        }

        await AnswersAsync("/health/live", HttpStatusCode.OK, "after the restart");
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
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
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
