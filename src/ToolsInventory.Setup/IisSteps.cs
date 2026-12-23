using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Principal;

namespace ToolsInventory.Setup;

/// <summary>Runs Windows tools by full path and with separate arguments: nothing goes through a shell.</summary>
internal static class SystemTool
{
    public static readonly string AppCmd = Path.Combine(Environment.SystemDirectory, "inetsrv", "appcmd.exe");
    public static readonly string Icacls = Path.Combine(Environment.SystemDirectory, "icacls.exe");

    public static (int ExitCode, string Output) Try(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} did not start.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Trim());
    }

    public static void Run(string tool, params string[] arguments)
    {
        var (exitCode, output) = Try(tool, arguments);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(tool)} failed with code {exitCode}: {output}");
        }
    }
}

public sealed class PrerequisitesStep(SiteAnswers answers) : ISetupStep
{
    public string Name => "Prerequisites";

    public IReadOnlyList<string> Check()
    {
        var problems = new List<string>();
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                problems.Add("run Setup as a local administrator.");
            }
        }

        if (!File.Exists(SystemTool.AppCmd))
        {
            problems.Add("IIS is not installed: enable the Web Server role with Windows Authentication.");
        }

        var module = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "IIS", "Asp.Net Core Module", "V2", "aspnetcorev2.dll");
        if (!File.Exists(module))
        {
            problems.Add("install the ASP.NET Core 10 Hosting Bundle.");
        }

        if (!answers.HasValidSiteName)
        {
            problems.Add("the site name may contain only letters, digits and hyphens.");
        }

        if (!File.Exists(Path.Combine(answers.SourceDirectory, "web.config")))
        {
            problems.Add($"{answers.SourceDirectory} does not contain the published application.");
        }

        if (!File.Exists(answers.HostFile))
        {
            problems.Add($"{answers.HostFile} does not exist.");
        }

        return problems;
    }

    public void Apply()
    {
        // Only checks: there is nothing to apply or undo.
    }

    public void Undo()
    {
    }
}

public sealed class AppPoolStep(SiteAnswers answers) : ISetupStep
{
    public string Name => $"Application pool {answers.SiteName}";

    public IReadOnlyList<string> Check() =>
        answers.HasValidSiteName && File.Exists(SystemTool.AppCmd) && Exists()
            ? [$"an application pool named {answers.SiteName} already exists."]
            : [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "apppool", $"/name:{answers.SiteName}", "/managedRuntimeVersion:",
            "/startMode:AlwaysRunning", "/processModel.idleTimeout:00:00:00");
        SystemTool.Run(SystemTool.AppCmd, "set", "config", "-section:system.applicationHost/applicationPools",
            $"/+[name='{answers.SiteName}'].environmentVariables.[name='HostFile',value='{answers.HostFile}']", "/commit:apphost");
    }

    public void Undo()
    {
        if (Exists())
        {
            SystemTool.Run(SystemTool.AppCmd, "delete", "apppool", $"/apppool.name:{answers.SiteName}");
        }
    }

    private bool Exists() => SystemTool.Try(SystemTool.AppCmd, "list", "apppool", $"/name:{answers.SiteName}").Output.Length > 0;
}

public sealed class FilesStep(SiteAnswers answers) : ISetupStep
{
    public string Name => $"Files in {answers.TargetDirectory}";

    public IReadOnlyList<string> Check() =>
        Directory.Exists(answers.TargetDirectory) ? [$"{answers.TargetDirectory} already exists."] : [];

    public void Apply()
    {
        foreach (var directory in Directory.EnumerateDirectories(answers.SourceDirectory, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Target(directory));
        }

        Directory.CreateDirectory(answers.TargetDirectory);
        foreach (var file in Directory.EnumerateFiles(answers.SourceDirectory, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Target(file));
        }

        // Read only: the web account must not be able to change its own binaries (SEC-18).
        SystemTool.Run(SystemTool.Icacls, answers.TargetDirectory, "/grant", $"IIS AppPool\\{answers.SiteName}:(OI)(CI)RX");
        SystemTool.Run(SystemTool.Icacls, answers.HostFile, "/grant", $"IIS AppPool\\{answers.SiteName}:R");
    }

    public void Undo()
    {
        if (Directory.Exists(answers.TargetDirectory))
        {
            Directory.Delete(answers.TargetDirectory, recursive: true);
        }

        if (File.Exists(answers.HostFile))
        {
            // The account may already be gone, or never have been granted: nothing to report in that case.
            SystemTool.Try(SystemTool.Icacls, answers.HostFile, "/remove", $"IIS AppPool\\{answers.SiteName}");
        }
    }

    private string Target(string path) =>
        Path.Combine(answers.TargetDirectory, Path.GetRelativePath(answers.SourceDirectory, path));
}

public sealed class WebSiteStep(SiteAnswers answers) : ISetupStep
{
    private const string Authentication = "-section:system.webServer/security/authentication/";

    public string Name => $"Web site {answers.SiteName} on 127.0.0.1:{answers.Port}";

    public IReadOnlyList<string> Check()
    {
        var problems = new List<string>();
        if (answers.HasValidSiteName && File.Exists(SystemTool.AppCmd) && Exists())
        {
            problems.Add($"a web site named {answers.SiteName} already exists.");
        }

        if (answers.Port is < 1 or > 65535)
        {
            problems.Add("the port must be between 1 and 65535.");
        }
        else if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == answers.Port))
        {
            problems.Add($"port {answers.Port} is already in use.");
        }

        return problems;
    }

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "site", $"/name:{answers.SiteName}",
            $"/bindings:http/127.0.0.1:{answers.Port}:", $"/physicalPath:{answers.TargetDirectory}");
        SystemTool.Run(SystemTool.AppCmd, "set", "app", $"{answers.SiteName}/", $"/applicationPool:{answers.SiteName}");
        SystemTool.Run(SystemTool.AppCmd, "set", "config", answers.SiteName,
            $"{Authentication}anonymousAuthentication", "/enabled:false", "/commit:apphost");
        SystemTool.Run(SystemTool.AppCmd, "set", "config", answers.SiteName,
            $"{Authentication}windowsAuthentication", "/enabled:true", "/commit:apphost");
    }

    public void Undo()
    {
        if (!Exists())
        {
            return;
        }

        StopWorker();
        foreach (var section in (string[])["anonymousAuthentication", "windowsAuthentication"])
        {
            SystemTool.Try(SystemTool.AppCmd, "clear", "config", answers.SiteName, $"{Authentication}{section}", "/commit:apphost");
        }

        SystemTool.Run(SystemTool.AppCmd, "delete", "site", $"/site.name:{answers.SiteName}");
    }

    // The worker process keeps the binaries open: the files can be removed only once it has ended.
    private void StopWorker()
    {
        SystemTool.Try(SystemTool.AppCmd, "stop", "apppool", $"/apppool.name:{answers.SiteName}");
        var limit = Stopwatch.StartNew();
        while (SystemTool.Try(SystemTool.AppCmd, "list", "wp", $"/apppool.name:{answers.SiteName}").Output.Length > 0)
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new TimeoutException($"The worker process of {answers.SiteName} did not stop within 60 seconds.");
            }

            Thread.Sleep(250);
        }
    }

    private bool Exists() => SystemTool.Try(SystemTool.AppCmd, "list", "site", $"/name:{answers.SiteName}").Output.Length > 0;
}
