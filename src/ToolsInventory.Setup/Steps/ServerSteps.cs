using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;

namespace ToolsInventory.Setup.Steps;

/// <summary>Everything the customer prepares before Setup (Allegato C.2). It never changes anything.</summary>
public sealed class PrerequisitesStep(SetupContext context, SetupAnswers? inUse = null) : ISetupStep
{
    public const string NeedsAdministrator = "avvia Setup come amministratore del server.";
    private const int WindowsServer2025Build = 26100;

    public static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public string Id => "prerequisites";
    public string Name => "Prerequisiti";

    public IReadOnlyList<string> Check()
    {
        var answers = context.Answers;
        var problems = new List<string>(answers.Problems());
        problems.AddRange(context.Payload.Problems().Select(p => $"il pacchetto è danneggiato o modificato, scaricalo di nuovo: {p}"));
        if (!IsAdministrator)
        {
            problems.Add(NeedsAdministrator);
        }

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, WindowsServer2025Build))
        {
            problems.Add("serve Windows Server 2025 o successivo.");
        }

        if (problems.Count > 0)
        {
            return problems; // The other checks would only repeat these.
        }

        problems.AddRange(CertificateProblems(answers));
        problems.AddRange(AccountProblems(answers));
        // Where a feature is still missing, Windows starts the services when Setup adds it.
        if (WindowsFeaturesStep.Missing().Count == 0 && Iis.IsServiceStopped)
        {
            problems.Add("i servizi web di Windows (WAS e W3SVC) sono fermi, e nessun sito può partire. Avvia W3SVC, poi ripeti.");
        }

        var busy = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        foreach (var port in (int[])[answers.HttpsPort, answers.HttpPort])
        {
            // IIS shares its ports among sites by host name, so only custom ports must be free.
            // The ports of this same installation are busy because it works.
            if (port is not (80 or 443) && busy.Contains(port) && port != inUse?.HttpsPort && port != inUse?.HttpPort)
            {
                problems.Add($"la porta {port} è già in uso.");
            }
        }

        return problems;
    }

    public void Apply()
    {
        // Only checks.
    }

    public void Undo()
    {
        // Only checks.
    }

    internal static IReadOnlyList<string> AccountProblems(SetupAnswers answers)
    {
        var problems = new List<string>();
        foreach (var (field, account, isGroup) in ((string, string, bool)[])
            [("webAccount", answers.WebAccount, false), ("jobsAccount", answers.JobsAccount, false),
             ("administratorsGroup", answers.AdministratorsGroup, true), ("secretsGroup", answers.SecretsGroup ?? "", true)])
        {
            if (account is "" or SetupAnswers.PoolIdentity or SetupAnswers.LocalService)
            {
                continue;
            }

            try
            {
                // Everybody would administer the application, or could read the password of the mail server.
                if (WellKnownGroups.IsTooBroad(SetupContext.SidOf(account).Value) && isGroup && !answers.TestEnvironment)
                {
                    problems.Add($"{field}: {account} contiene tutti gli utenti. Indica un gruppo creato per l'applicativo.");
                }
            }
            catch (Exception error) when (error is IdentityNotMappedException or SystemException)
            {
                problems.Add($"{field}: {account} non trovato. Controlla il nome e che il server sia in dominio.");
            }
        }

        return problems;
    }

    private static IEnumerable<string> CertificateProblems(SetupAnswers answers)
    {
        using var certificate = SetupContext.FindCertificate(answers.CertificateThumbprint);
        if (certificate is null)
        {
            yield return "il certificato non è nell'archivio del computer (Personale). Importalo con la chiave privata.";
            yield break;
        }

        if (!certificate.HasPrivateKey)
        {
            yield return "il certificato non ha la chiave privata. Importa il file PFX.";
        }

        if (certificate.NotAfter < DateTime.Now || certificate.NotBefore > DateTime.Now)
        {
            yield return $"il certificato vale solo dal {certificate.NotBefore:d} al {certificate.NotAfter:d}.";
        }

        if (!certificate.MatchesHostname(answers.SiteHost))
        {
            yield return $"il certificato non è per {answers.SiteHost}.";
        }
    }
}

public sealed class WindowsFeaturesStep : ISetupStep
{
    private static readonly (string Component, string Feature)[] Needed =
    [
        ("W3SVC", "IIS-WebServer"), ("WindowsAuthentication", "IIS-WindowsAuthentication"), ("HttpRedirect", "IIS-HttpRedirect"),
        ("AppWarmUp", "IIS-ApplicationInit"),
    ];

    public string Id => "features";
    public string Name => Missing() is { Count: > 0 } missing ? $"Attivazione di {string.Join(", ", missing)} (restano attive)" : "Funzionalità di Windows già attive";

    public IReadOnlyList<string> Check() => [];

    public void Apply()
    {
        foreach (var feature in Missing())
        {
            var (exitCode, output) = SystemTool.Try(SystemTool.Dism, "/Online", "/Enable-Feature", $"/FeatureName:{feature}", "/All", "/NoRestart", "/Quiet");
            if (exitCode is not (0 or 3010))
            {
                throw new InvalidOperationException($"Windows non ha attivato {feature} (codice {exitCode}): {output}");
            }
        }
    }

    public void Undo()
    {
        // Other sites may have started to use them: Windows features are left enabled, as stated in the plan.
    }

    public static List<string> Missing()
    {
        using var components = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\InetStp\Components");
        return [.. Needed.Where(n => components?.GetValue(n.Component) is not 1).Select(n => n.Feature)];
    }
}

/// <summary>
/// If the web service of Windows dies, by default nothing starts it again: the one below it, WAS, comes back alone and no site
/// answers. What an administrator has already decided is respected.
/// </summary>
public sealed class WebServiceRecoveryStep : ISetupStep
{
    private const string Service = "W3SVC";

    public string Id => "recovery";
    public string Name => IsSet ? "Servizio web di Windows: ripartenza automatica già attiva" : "Ripartenza automatica del servizio web di Windows dopo un arresto anomalo (resta attiva)";

    public static bool IsSet
    {
        get
        {
            // Four numbers of four bytes come first; the third one is how many actions there are.
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Service}");
            return key?.GetValue("FailureActions") is byte[] { Length: > 16 } actions && BitConverter.ToInt32(actions, 12) > 0;
        }
    }

    public IReadOnlyList<string> Check() => [];

    public void Apply()
    {
        if (!IsSet)
        {
            SystemTool.Run(SystemTool.Services, "failure", Service, "reset=", "86400", "actions=", "restart/5000/restart/30000/restart/60000");
        }
    }

    public void Undo()
    {
        // It is good for every site of the server: it stays, as stated in the plan.
    }
}

/// <summary>Program files: read only for the service accounts (SEC-18).</summary>
public sealed class FilesStep(SetupContext context) : ISetupStep
{
    public string Id => "files";
    public string Name => $"Programma in {context.ReleaseDirectory}";

    public IReadOnlyList<string> Check() => Permissions.ProblemAbove(new DirectoryInfo(context.Answers.InstallDirectory)) is { } above
        ? [above]
        : Folder.ProblemsOf(context.Answers.InstallDirectory);

    public void Apply()
    {
        Secure();
        context.Payload.ExtractTo(context.ReleaseDirectory);
        Permissions.TakeOwnership(new DirectoryInfo(context.Answers.InstallDirectory));
    }

    /// <summary>The version of the context, whole and closed. To be called while nothing of it is running.</summary>
    public void Ensure()
    {
        Secure();
        if (Directory.Exists(context.ReleaseDirectory) && context.Payload.Differences(context.ReleaseDirectory).Count > 0)
        {
            if (!context.Payload.CanExtract)
            {
                throw new InvalidDataException($"I file della versione {context.Payload.Version} sono stati modificati: per ripararli serve il suo pacchetto.");
            }

            Folder.Delete(context.ReleaseDirectory);
        }

        if (!Directory.Exists(context.ReleaseDirectory))
        {
            context.Payload.ExtractTo(context.ReleaseDirectory);
        }

        Permissions.TakeOwnership(new DirectoryInfo(context.Answers.InstallDirectory));
    }

    private void Secure()
    {
        const FileSystemRights reading = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
        Permissions.Secure(
            new DirectoryInfo(context.Answers.InstallDirectory), (SetupContext.SidOf(context.WebLogin), reading), (SetupContext.SidOf(context.JobsLogin), reading));
        Directory.CreateDirectory(context.RedirectDirectory);
    }

    public void Undo() => Folder.Delete(context.Answers.InstallDirectory);
}

/// <summary>Local settings, keys and logs, each with the least rights (Allegato C.1).</summary>
public sealed class DataFolderStep(SetupContext context) : ISetupStep
{
    public string Id => "data";
    public string Name => $"Impostazioni in {context.Answers.DataDirectory}";

    public IReadOnlyList<string> Check() => Folder.ProblemsOf(context.Answers.DataDirectory, context.Files.ImportDirectory, context.Files.ImportReportDirectory);

    public void Apply()
    {
        if (context.Passwords.Application is { } passwords && context.Answers.UseSqlLogins)
        {
            KeepPasswords(context.Answers.SqlServer, passwords);
        }

        Ensure(context.Answers.Sql, context.ActivationEpoch);
    }

    /// <summary>
    /// Writes the passwords of the two logins, each where only its account can read it. Those of other servers stay: after a move
    /// that is given up they are needed again.
    /// </summary>
    public void KeepPasswords(string server, (string Web, string Jobs) passwords, bool onlyThese = false)
    {
        Permissions.Secure(new DirectoryInfo(context.Answers.DataDirectory));
        Permissions.Secure(new DirectoryInfo(context.Files.SqlDirectory));
        foreach (var (account, password) in ((SqlAccount, string)[])[(SqlAccount.Web, passwords.Web), (SqlAccount.Jobs, passwords.Jobs)])
        {
            var file = context.Files.PasswordOf(account);
            var all = new Dictionary<string, string>(onlyThese ? new Dictionary<string, string>() : file.ReadAll(), StringComparer.OrdinalIgnoreCase) { [server] = password };
            file.Write(all);
        }

        SecurePasswords();
    }

    /// <summary>Those in use on a server, to give them also to its next one. Null if they cannot be read.</summary>
    public (string Web, string Jobs)? ReadPasswords(string server) =>
        context.Files.PasswordOf(SqlAccount.Web).Read(server) is { } web && context.Files.PasswordOf(SqlAccount.Jobs).Read(server) is { } jobs ? (web, jobs) : null;

    private void SecurePasswords()
    {
        const FileSystemRights reading = FileSystemRights.Read | FileSystemRights.Synchronize;
        foreach (var (account, login) in ((SqlAccount, string)[])[(SqlAccount.Web, context.WebLogin), (SqlAccount.Jobs, context.JobsLogin)])
        {
            if (new FileInfo(context.Files.PasswordOf(account).Path) is { Exists: true } file)
            {
                Permissions.Secure(file, (SetupContext.SidOf(login), reading));
            }
        }
    }

    /// <summary>Folders with their rights, and the settings of the answers. The connection of the panel is replaced only if it is another one.</summary>
    public void Ensure(SqlTarget database, int epoch)
    {
        const FileSystemRights reading = FileSystemRights.Read | FileSystemRights.Synchronize;
        const FileSystemRights writing = FileSystemRights.Modify | FileSystemRights.Synchronize;
        var (web, jobs) = (SetupContext.SidOf(context.WebLogin), SetupContext.SidOf(context.JobsLogin));
        var answers = context.Answers;

        // The folder itself is closed: each account gets only the files and folders it needs.
        Permissions.Secure(new DirectoryInfo(answers.DataDirectory));
        context.Files.Write(new HostSettings
        {
            InstallationId = context.InstallationId,
            ActivationEpoch = epoch,
            AdministratorsGroupSid = SetupContext.SidOf(answers.AdministratorsGroup).Value,
            SiteHost = answers.SiteHost,
            EventSource = answers.SiteName,
            CertificateThumbprint = answers.CertificateThumbprint,
            SqlServer = database.Server,
            AllowedDnsSuffixes = answers.AllowedDnsSuffixes ?? answers.DefaultDnsSuffixes,
            AllowedSqlPorts = answers.AllowedSqlPorts,
            TrustSqlCertificate = answers.AllowUntrustedSqlCertificate,
            HttpsPort = answers.HttpsPort,
            AllowedMailPorts = answers.AllowedMailPorts,
            AllowUnencryptedMail = answers.AllowUnencryptedMail,
            SecretsGroupSid = string.IsNullOrEmpty(answers.SecretsGroup) ? null : SetupContext.SidOf(answers.SecretsGroup).Value,
            TestEnvironment = answers.TestEnvironment,
            SqlLogins = answers.UseSqlLogins ? new SqlLoginNames(context.WebSqlLogin, context.JobsSqlLogin) : null,
        });
        if (answers.UseSqlLogins)
        {
            Permissions.Secure(new DirectoryInfo(context.Files.SqlDirectory));
            SecurePasswords();
        }

        Permissions.Secure(new DirectoryInfo(context.Files.ConnectionDirectory), (web, writing), (jobs, reading));
        if (!File.Exists(context.Files.ConnectionFile) || context.Files.ReadConnection() is not { State: ConnectionState.Confirmed } used || used.Current != database)
        {
            context.Files.Write(new ConnectionSettings(database, null, ConnectionState.Confirmed));
        }

        Permissions.Secure(new FileInfo(context.Files.HostFile), (web, reading), (jobs, reading));
        Permissions.Secure(new DirectoryInfo(context.Files.KeysDirectory), (web, writing));
        Permissions.Secure(new DirectoryInfo(context.Files.LogsDirectory), (web, writing), (jobs, writing));
        Permissions.Secure(new DirectoryInfo(context.Files.ImportDirectory), (jobs, FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize));
        Permissions.Secure(new DirectoryInfo(context.Files.ImportReportDirectory), (jobs, writing));
    }

    public void Undo()
    {
        // The journal is in the same folder and is still needed: it goes away by itself with the last step.
        File.Delete(context.Files.HostFile);
        Folder.Delete(context.Files.ConnectionDirectory);
        Folder.Delete(context.Files.SqlDirectory);
        Folder.Delete(context.Files.KeysDirectory);
        Folder.Delete(context.Files.LogsDirectory);
        // What the customer has put there, and what was found in it, is not of the program.
        Folder.DeleteIfEmpty(context.Files.ImportDirectory);
        Folder.DeleteIfEmpty(context.Files.ImportReportDirectory);
    }
}

/// <summary>The source of the security events in the Windows event log (SEC-10).</summary>
public sealed class EventSourceStep(SetupContext context) : ISetupStep
{
    public string Id => "events";
    public string Name => $"Origine {context.Answers.SiteName} nel Registro eventi";

    public IReadOnlyList<string> Check() =>
        EventLog.SourceExists(context.Answers.SiteName) ? [$"nel Registro eventi esiste già l'origine {context.Answers.SiteName}."] : [];

    public void Apply() => EventLog.CreateEventSource(new EventSourceCreationData(context.Answers.SiteName, "Application"));

    /// <summary>Puts it back if somebody has removed it.</summary>
    public void Ensure()
    {
        if (!EventLog.SourceExists(context.Answers.SiteName))
        {
            Apply();
        }
    }

    public void Undo()
    {
        if (EventLog.SourceExists(context.Answers.SiteName))
        {
            EventLog.DeleteEventSource(context.Answers.SiteName);
        }
    }
}

/// <summary>
/// The jobs, every 15 minutes (brief §4), the two commands of the import, started only by hand (DEC-008), and the control that
/// the site answers, every minute.
/// </summary>
public sealed class ScheduledTaskStep(SetupContext context) : ISetupStep
{
    public string Id => "task";
    public string Name => $"Attività pianificata {context.TaskName}, quella che controlla il sito e quelle a richiesta per l'import";

    public IReadOnlyList<string> Check() => [.. SetupContext.JobCommands.Select(context.TaskNameOf).Where(Exists).Select(t => $"esiste già l'attività pianificata {t}.")];

    public void Apply()
    {
        foreach (var command in SetupContext.JobCommands)
        {
            Create(command);
        }
    }

    private void Create(string command)
    {
        // The definition contains no secret: a gMSA has no password to write down.
        var file = Path.GetTempFileName();
        try
        {
            using (var writer = new StreamWriter(file, append: false, Encoding.Unicode)) // The scheduler reads only UTF-16.
            {
                Definition(command).Save(writer);
            }

            SystemTool.Run(SystemTool.TaskScheduler, "/Create", "/TN", context.TaskNameOf(command), "/XML", file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    public void Undo()
    {
        foreach (var task in SetupContext.JobCommands.Select(context.TaskNameOf).Where(Exists))
        {
            SystemTool.Try(SystemTool.TaskScheduler, "/End", "/TN", task);
            SystemTool.Run(SystemTool.TaskScheduler, "/Delete", "/TN", task, "/F");
        }
    }

    private static bool Exists(string task) => SystemTool.Try(SystemTool.TaskScheduler, "/Query", "/TN", task).ExitCode == 0;

    private XDocument Definition(string command)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var watch = command == SetupContext.WatchCommand;
        var local = context.Answers.JobsAccount == SetupAnswers.LocalService;
        var every = watch ? "PT1M" : command == SetupContext.ScheduledCommand ? "PT15M" : null;
        return new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.4"),
            new XElement(ns + "Triggers", every is null ? null : new XElement(ns + "TimeTrigger",
                new XElement(ns + "Repetition", new XElement(ns + "Interval", every)),
                new XElement(ns + "StartBoundary", "2026-01-01T00:00:00"),
                new XElement(ns + "Enabled", "true"))),
            new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "Jobs"),
                // Only SYSTEM can replace the process of another account. It does nothing else, and reads nothing that the site can write.
                new XElement(ns + "UserId", watch ? "S-1-5-18" : SetupContext.SidOf(context.JobsLogin).Value),
                // "Password" is how the scheduler names a gMSA; Windows supplies the credentials.
                local || watch ? null : new XElement(ns + "LogonType", "Password"),
                new XElement(ns + "RunLevel", watch ? "HighestAvailable" : "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(ns + "StopIfGoingOnBatteries", "false"),
                new XElement(ns + "StartWhenAvailable", "true"),
                // The documents of many years take their time.
                new XElement(ns + "ExecutionTimeLimit", watch ? "PT4M" : command == SetupContext.ScheduledCommand ? "PT2H" : "PT24H"),
                new XElement(ns + "Enabled", "true")),
            new XElement(ns + "Actions", new XAttribute("Context", "Jobs"), new XElement(ns + "Exec",
                new XElement(ns + "Command", context.JobsExecutable),
                new XElement(ns + "Arguments", watch
                    ? $"{command} --site \"{context.Answers.SiteName}\" --url {context.SiteUrl} --server {LocalAddress.Of(context.Answers)}"
                    : $"{command} --data \"{context.Answers.DataDirectory}\"")))));
    }
}

/// <summary>The entry among the installed programs.</summary>
public sealed class InstalledProgramStep(SetupContext context) : ISetupStep
{
    public string Id => "program";
    public string Name => "Voce tra i programmi installati";
    private string Key => $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{context.Answers.SiteName}";

    public IReadOnlyList<string> Check()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Key);
        return key is null ? [] : [$"{context.Answers.SiteName} è già tra i programmi installati."];
    }

    public void Apply()
    {
        using var key = Registry.LocalMachine.CreateSubKey(Key);
        key.SetValue("DisplayName", context.Answers.SiteName == "ToolsInventory" ? "Tools Inventory" : $"Tools Inventory ({context.Answers.SiteName})");
        key.SetValue("DisplayVersion", context.Payload.Version);
        key.SetValue("InstallLocation", context.Answers.InstallDirectory);
        key.SetValue("URLInfoAbout", context.SiteUrl);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        // Windows would start a removal without the answers and without a confirmation: it is done with Setup (DEC-066).
        key.SetValue("NoRemove", 1, RegistryValueKind.DWord);
        key.SetValue("UninstallString", "");
    }

    public void Undo() => Registry.LocalMachine.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);
}

internal static class Folder
{
    /// <summary>
    /// A folder for Setup must not exist, or be empty and not belong to somebody else. A removal leaves the given ones, which
    /// are the customer's: they may be there, if they are safe.
    /// </summary>
    public static IReadOnlyList<string> ProblemsOf(string path, params string[] left) =>
        left.Prepend(path).Select(p => Permissions.ProblemOf(new DirectoryInfo(p))).OfType<string>().ToList() is { Count: > 0 } problems ? problems
        : Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Except(left, StringComparer.OrdinalIgnoreCase).Any() ? [$"{path} contiene già dei file. Scegli un'altra cartella o svuotala."]
        : [];

    public static void DeleteIfEmpty(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
        {
            Directory.Delete(path);
        }
    }

    /// <summary>Antivirus and indexing can hold a file for a moment after its process has ended.</summary>
    public static void Delete(string path)
    {
        for (var attempt = 1; Directory.Exists(path); attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(250);
            }
        }
    }
}
