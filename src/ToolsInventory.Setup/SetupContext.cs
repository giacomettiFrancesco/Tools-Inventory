using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Setup;

/// <summary>What every step needs to know: answers, package, folders and accounts.</summary>
public sealed class SetupContext(SetupAnswers answers, Payload payload)
{
    public SetupAnswers Answers { get; } = answers;
    public Payload Payload { get; } = payload;
    public InstallationFiles Files { get; } = new(answers.DataDirectory);

    /// <summary>Decided while checking the database: a new one, or the one the database administrator has prepared.</summary>
    public Guid InstallationId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Activation that this server believes to be its own. The database counts from 1: with 0 the server waits, and nobody
    /// can write from it until it is activated (FR-074).
    /// </summary>
    public int ActivationEpoch { get; set; } = 1;

    /// <summary>Shared by every context of the same run.</summary>
    public SqlPasswords Passwords { get; init; } = new();

    /// <summary>Who runs Setup, for SQL Server. Null for their Windows account.</summary>
    public SqlLogin? SetupLogin => Answers.SqlSetupLogin is { Length: > 0 } login ? new SqlLogin(login, Passwords.Setup ?? "") : null;

    /// <summary>The name of whoever runs Setup, as SQL Server knows it.</summary>
    public string SetupAccount => SetupLogin?.Name ?? WindowsIdentity.GetCurrent().Name;

    /// <summary>
    /// The site for SQL Server. The logins made by Setup have the name of this computer: a second server has its own, and changing
    /// the passwords of one never stops the other.
    /// </summary>
    public string WebSqlLogin => !Answers.UseSqlLogins ? WebLogin : Answers.SqlWebLogin is { Length: > 0 } login ? login : MadeLogins.Web;

    public string JobsSqlLogin => !Answers.UseSqlLogins ? JobsLogin : Answers.SqlJobsLogin is { Length: > 0 } login ? login : MadeLogins.Jobs;

    /// <summary>Where the application is installed they are those in use, also if the computer has changed its name since.</summary>
    private SqlLoginNames MadeLogins => (File.Exists(Files.HostFile) ? Files.ReadHost().SqlLogins : null)
        ?? new SqlLoginNames($"{Answers.SiteName}_{Environment.MachineName}_web", $"{Answers.SiteName}_{Environment.MachineName}_jobs");

    /// <summary>What Setup does with the two logins when it runs the script by itself.</summary>
    public LoginPasswords LoginPasswords => !Answers.UseSqlLogins ? LoginPasswords.None : string.IsNullOrEmpty(Answers.SqlWebLogin) ? LoginPasswords.Replaced : LoginPasswords.Given;

    /// <summary>What the script for the administrator of SQL Server does with them.</summary>
    public LoginPasswords WrittenPasswords => Answers.UseSqlLogins ? LoginPasswords.Written : LoginPasswords.None;

    /// <summary>The same run about other answers, or another version. Who runs Setup does not change with them.</summary>
    public SetupContext With(SetupAnswers answers, Payload payload)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return new SetupContext(answers with { SqlSetupLogin = Answers.SqlSetupLogin }, payload) { Passwords = Passwords, SchemaScript = SchemaScript };
    }

    /// <summary>For the tests: statements after those of <see cref="InstallationScript"/>, like a version with another schema.</summary>
    public string SchemaScript { get; init; } = "";

    public string JournalPath => Path.Combine(Answers.DataDirectory, "setup", "journal.json");
    public string ReportPath => Path.Combine(Answers.DataDirectory, "setup", "verify.txt");
    public string ReleaseDirectory => ReleaseDirectoryOf(Payload.Version);

    public string ReleaseDirectoryOf(string version) => Path.Combine(Answers.InstallDirectory, "releases", version);

    public string WebDirectory => Path.Combine(ReleaseDirectory, "web");
    public string JobsExecutable => Path.Combine(ReleaseDirectory, "jobs", "ToolsInventory.Jobs.exe");
    public string RedirectDirectory => Path.Combine(Answers.InstallDirectory, "redirect");
    public string RedirectSiteName => $"{Answers.SiteName}-http";
    /// <summary>The only command with a timetable.</summary>
    public const string ScheduledCommand = "run";
    public const string WatchCommand = "watch";

    /// <summary>Commands of the jobs, one task each.</summary>
    public static IReadOnlyList<string> JobCommands { get; } = [ScheduledCommand, "import-trial", "import", WatchCommand];

    public string TaskName => TaskNameOf(ScheduledCommand);

    public string TaskNameOf(string command) => $@"\{Answers.SiteName}\{command}";
    public string SiteUrl => $"https://{Answers.SiteHost}{(Answers.HttpsPort == 443 ? "" : $":{Answers.HttpsPort}")}";

    public bool UsesPoolIdentity => Answers.WebAccount == SetupAnswers.PoolIdentity;

    /// <summary>The account of the site as DOMAIN\name.</summary>
    public string WebLogin => UsesPoolIdentity ? $@"IIS AppPool\{Answers.SiteName}" : Answers.WebAccount;

    /// <summary>The account of the jobs as DOMAIN\name, in the language of the system for the built-in one.</summary>
    public string JobsLogin => Answers.JobsAccount == SetupAnswers.LocalService
        ? new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null).Translate(typeof(NTAccount)).Value
        : Answers.JobsAccount;

    public static SecurityIdentifier SidOf(string account) => account.StartsWith("S-1-", StringComparison.Ordinal)
        ? new SecurityIdentifier(account)
        : (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));

    public static X509Certificate2? FindCertificate(string thumbprint)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false).FirstOrDefault();
    }
}

/// <summary>Runs Windows tools by full path and with separate arguments: nothing goes through a shell.</summary>
internal static class SystemTool
{
    public static readonly string AppCmd = Path.Combine(Environment.SystemDirectory, "inetsrv", "appcmd.exe");
    public static readonly string Netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
    public static readonly string TaskScheduler = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
    public static readonly string Services = Path.Combine(Environment.SystemDirectory, "sc.exe");
    public static readonly string Dism = Path.Combine(Environment.SystemDirectory, "dism.exe");

    private const int AttemptsWhenBusy = 15;

    public static (int ExitCode, string Output) Try(string tool, params string[] arguments) =>
        tool == AppCmd ? WhenFree(() => Start(tool, arguments), () => Thread.Sleep(TimeSpan.FromSeconds(1))) : Start(tool, arguments);

    /// <summary>
    /// IIS has one configuration file for the whole server: while its console, a monitoring tool or another installation has it
    /// open, a command is refused and has changed nothing. Waiting a moment is better than undoing an installation.
    /// </summary>
    internal static (int ExitCode, string Output) WhenFree(Func<(int ExitCode, string Output)> run, Action wait)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = run();
            if (result.ExitCode == 0 || attempt == AttemptsWhenBusy || !IsBusy(result.Output))
            {
                return result;
            }

            wait();
        }

        // Shared or locked by somebody else, in the form in which appcmd writes the codes of Windows.
        static bool IsBusy(string output) => output.Contains("80070020", StringComparison.Ordinal) || output.Contains("80070021", StringComparison.Ordinal);
    }

    /// <summary>A tool that is not there, such as that of IIS after somebody has removed it, has failed like any other: a removal must go on.</summary>
    private static (int ExitCode, string Output) Start(string tool, string[] arguments)
    {
        var start = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception missing)
        {
            return (missing.NativeErrorCode, missing.Message);
        }

        // Both read at the same time: a full error pipe would otherwise block the tool for ever.
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, (output + error.GetAwaiter().GetResult()).Trim());
    }

    public static void Run(string tool, params string[] arguments)
    {
        var (exitCode, output) = Try(tool, arguments);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(tool)} ha dato errore {exitCode}: {output}");
        }
    }
}
