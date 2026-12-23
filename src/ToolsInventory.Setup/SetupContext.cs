using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using ToolsInventory.Infrastructure;

namespace ToolsInventory.Setup;

/// <summary>What every step needs to know: answers, package, folders and accounts.</summary>
public sealed class SetupContext(SetupAnswers answers, Payload payload)
{
    public SetupAnswers Answers { get; } = answers;
    public Payload Payload { get; } = payload;
    public InstallationFiles Files { get; } = new(answers.DataDirectory);

    /// <summary>Decided while checking the database: a new one, or the one the database administrator has prepared.</summary>
    public Guid InstallationId { get; set; } = Guid.NewGuid();

    public string JournalPath => Path.Combine(Answers.DataDirectory, "setup", "journal.json");
    public string ReportPath => Path.Combine(Answers.DataDirectory, "setup", "verify.txt");
    public string ReleaseDirectory => Path.Combine(Answers.InstallDirectory, "releases", Payload.Version);
    public string WebDirectory => Path.Combine(ReleaseDirectory, "web");
    public string JobsExecutable => Path.Combine(ReleaseDirectory, "jobs", "ToolsInventory.Jobs.exe");
    public string RedirectDirectory => Path.Combine(Answers.InstallDirectory, "redirect");
    public string RedirectSiteName => $"{Answers.SiteName}-http";
    public string TaskName => $@"\{Answers.SiteName}\run";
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
    public static readonly string Dism = Path.Combine(Environment.SystemDirectory, "dism.exe");

    public static (int ExitCode, string Output) Try(string tool, params string[] arguments)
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

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} non si è avviato.");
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

/// <summary>Folder and file permissions, always by SID: names change with the language of the system.</summary>
internal static class Permissions
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>Replaces the permissions: full control to system and administrators, the given rights to the others.</summary>
    public static void Set(DirectoryInfo directory, params (SecurityIdentifier Account, FileSystemRights Rights)[] grants)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (account, rights) in Everyone(grants))
        {
            security.AddAccessRule(new FileSystemAccessRule(
                account, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        directory.SetAccessControl(security);
    }

    public static void Set(FileInfo file, params (SecurityIdentifier Account, FileSystemRights Rights)[] grants)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (account, rights) in Everyone(grants))
        {
            security.AddAccessRule(new FileSystemAccessRule(account, rights, AccessControlType.Allow));
        }

        file.SetAccessControl(security);
    }

    /// <summary>Accounts, other than system and administrators, that can change something in the folder.</summary>
    public static IReadOnlyList<string> WritersOf(DirectoryInfo directory) =>
    [
        .. directory.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Prepend(directory)
            .SelectMany(item => WritersOf(item is DirectoryInfo d ? d.GetAccessControl() : ((FileInfo)item).GetAccessControl())).Distinct(),
    ];

    public static IReadOnlyList<string> WritersOf(FileInfo file) => WritersOf(file.GetAccessControl());

    private static IReadOnlyList<string> WritersOf(FileSystemSecurity security)
    {
        const FileSystemRights writing = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        return
        [
            .. security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writing) != 0
                    && !rule.IdentityReference.Equals(System) && !rule.IdentityReference.Equals(Administrators))
                .Select(rule => rule.IdentityReference.Value).Distinct(),
        ];
    }

    private static IEnumerable<(SecurityIdentifier Account, FileSystemRights Rights)> Everyone(
        (SecurityIdentifier Account, FileSystemRights Rights)[] grants) =>
        [(System, FileSystemRights.FullControl), (Administrators, FileSystemRights.FullControl), .. grants];
}
