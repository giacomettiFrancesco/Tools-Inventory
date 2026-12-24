using System.Diagnostics;
using ToolsInventory.Infrastructure;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Operations;

/// <summary>
/// Takes this server from one state to another: version, answers, database. Update, change of the settings, repair, move of
/// the database and the way back from each of them are all this one operation. It can be repeated and it can start from a
/// server left half way by a previous run, because every part is first removed in both its forms.
/// </summary>
public sealed class ServerMover(TextWriter log)
{
    private const string JobsProcess = "ToolsInventory.Jobs";
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(60);

    /// <summary>For the tests: called with the name of each stage. An exception here is like a server that stops there.</summary>
    public Action<string>? Stage { get; init; }

    /// <summary>Puts the files of a version beside those in use, without touching them.</summary>
    public void Prepare(SetupContext to)
    {
        ArgumentNullException.ThrowIfNull(to);
        Stage?.Invoke("files");
        if (!Directory.Exists(to.ReleaseDirectory))
        {
            log.WriteLine($"[eseguo] Programma {to.Payload.Version} in {to.ReleaseDirectory}");
            to.Payload.ExtractTo(to.ReleaseDirectory);
        }
    }

    /// <param name="from">What may be on the server now.</param>
    /// <param name="to">What must be there.</param>
    /// <param name="database">The database to use.</param>
    /// <param name="epoch">Activation that this server believes to be its own.</param>
    public void Move(SetupContext from, SetupContext to, SqlTarget database, int epoch)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(database);
        log.WriteLine($"[eseguo] Arresto di {to.SiteUrl} e dei processi");
        Stop(to);
        Stage?.Invoke("stopped");

        var before = Parts(from);
        var after = Parts(to);
        foreach (var part in after.Reverse().Concat(before.Reverse()))
        {
            part.Undo();
        }

        // A new version may need more of Windows than the one that installed this server.
        new WindowsFeaturesStep().Apply();
        new WebServiceRecoveryStep().Apply();
        Stage?.Invoke("removed");
        log.WriteLine($"[eseguo] Programma {to.Payload.Version}, impostazioni e permessi");
        new FilesStep(to).Ensure();
        new DataFolderStep(to).Ensure(database, epoch);
        new EventSourceStep(to).Ensure();
        new AppPoolStep(to).Ensure();
        Stage?.Invoke("settings");
        foreach (var part in after)
        {
            log.WriteLine($"[eseguo] {part.Name}");
            part.Apply();
        }

        Stage?.Invoke("applied");
        log.WriteLine($"[eseguo] Avvio di {to.SiteUrl}");
        new StartSiteStep(to).Apply();
        Stage?.Invoke("started");
    }

    /// <summary>Removes what a change had begun to create.</summary>
    public static void Remove(SetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var part in Parts(context).Reverse())
        {
            part.Undo();
        }
    }

    /// <summary>The site reads host.json only when it starts.</summary>
    public static void Restart(SetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Iis.StopPool(context.Answers.SiteName);
        SystemTool.Run(SystemTool.AppCmd, "start", "apppool", $"/apppool.name:{context.Answers.SiteName}");
    }

    /// <summary>Nothing of the program is running any more: its files can be replaced.</summary>
    public static void Stop(SetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var command in SetupContext.JobCommands)
        {
            SystemTool.Try(SystemTool.TaskScheduler, "/Change", "/TN", context.TaskNameOf(command), "/DISABLE"); // Applied again when the tasks are created again.
            SystemTool.Try(SystemTool.TaskScheduler, "/End", "/TN", context.TaskNameOf(command));
        }

        // Before the pool: the control of the site, if it is at work right now, could start it again.
        var limit = Stopwatch.StartNew();
        while (IsRunning(context.Answers.InstallDirectory))
        {
            if (limit.Elapsed > StopTimeout)
            {
                throw new TimeoutException($"I processi di {context.Answers.SiteName} non si sono fermati entro {StopTimeout.TotalSeconds:0} secondi.");
            }

            Thread.Sleep(250);
        }

        if (Iis.PoolExists(context.Answers.SiteName))
        {
            Iis.StopPool(context.Answers.SiteName);
        }
    }

    private static IReadOnlyList<ISetupStep> Parts(SetupContext context) =>
    [
        new CertificateBindingStep(context), new WebSiteStep(context), new RedirectSiteStep(context), new ScheduledTaskStep(context), new InstalledProgramStep(context),
    ];

    private static bool IsRunning(string directory)
    {
        var found = false;
        foreach (var process in Process.GetProcessesByName(JobsProcess))
        {
            using (process)
            {
                try
                {
                    found |= process.MainModule?.FileName.StartsWith(directory.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase) == true;
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It has just ended.
                }
            }
        }

        return found;
    }
}
