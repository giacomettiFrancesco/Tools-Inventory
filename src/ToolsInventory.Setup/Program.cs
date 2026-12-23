using System.Text.Json;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup;

/// <summary>
/// Silent mode (Allegato C.2). Exit codes: 0 done, 1 not done, 2 wrong usage, 3 installed but the verification failed.
/// </summary>
public static class Program
{
    internal const string NoPackage = "Questa copia non contiene l'applicativo. Crea il pacchetto con scripts/package.ps1.";

    private const string Usage =
        """
        Uso: ToolsInventory.Setup.exe                                    procedura guidata
             ToolsInventory.Setup.exe <comando> --answers <file> [--plan]
          install     controlla tutto, installa, verifica
          verify      controlla un'installazione esistente e scrive il rapporto
          uninstall   rimuove tutto da questo server; non tocca mai il database
          --plan      con install: mostra cosa farebbe, senza modificare nulla
        """;

    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        // The windows are loaded only here: on Server Core the silent mode never touches them.
        return args.Length == 0 ? Wizard.WizardForm.RunGuided() : RunSilentAsync(args).GetAwaiter().GetResult();
    }

    private static async Task<int> RunSilentAsync(string[] args)
    {
        // --package is for tests and development builds, which have no embedded package.
        if (args is not [("install" or "verify" or "uninstall") and var command, "--answers", var path, .. var rest]
            || rest is not ([] or ["--plan"] or ["--package", _]))
        {
            await Console.Error.WriteLineAsync(Usage);
            return 2;
        }

        SetupAnswers answers;
        Payload? payload;
        try
        {
            answers = SetupAnswers.Read(path);
            payload = rest is ["--package", var file] ? Payload.FromFile(file) : Payload.Embedded();
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync(error.Message);
            return 2;
        }

        if (payload is null)
        {
            await Console.Error.WriteLineAsync(NoPackage);
            return 2;
        }

        var problems = answers.Problems();
        if (command != "install" && problems.Count > 0)
        {
            await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, problems));
            return 2;
        }

        var context = new SetupContext(answers, payload);
        return command switch
        {
            "install" => await InstallAsync(context, Path.GetDirectoryName(Path.GetFullPath(path))!, rest is ["--plan"]),
            "verify" => await VerifyAsync(context),
            _ => NewEngine(context, "").Undo() ? 0 : 1,
        };
    }

    public static SetupEngine NewEngine(SetupContext context, string scriptDirectory, TextWriter? log = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new SetupEngine(StepsFor(context, scriptDirectory), new SetupJournal(context.JournalPath), log ?? Console.Out);
    }

    /// <summary>The order matters: accounts need the pool, the site needs files, settings and database.</summary>
    public static IReadOnlyList<ISetupStep> StepsFor(SetupContext context, string scriptDirectory) =>
    [
        new PrerequisitesStep(context),
        new WindowsFeaturesStep(),
        new AppPoolStep(context),
        new FilesStep(context),
        new DatabaseStep(context, scriptDirectory),
        new DataFolderStep(context),
        new EventSourceStep(context),
        new CertificateBindingStep(context),
        new WebSiteStep(context),
        new RedirectSiteStep(context),
        new ScheduledTaskStep(context),
        new InstalledProgramStep(context),
    ];

    private static async Task<int> InstallAsync(SetupContext context, string scriptDirectory, bool planOnly)
    {
        var outcome = NewEngine(context, scriptDirectory).Install(planOnly);
        return outcome switch
        {
            SetupOutcome.Planned => 0,
            SetupOutcome.Completed or SetupOutcome.AlreadyInstalled => await VerifyAsync(context) == 0 ? 0 : 3,
            _ => 1,
        };
    }

    internal static async Task<int> VerifyAsync(SetupContext context, TextWriter? log = null)
    {
        var results = await new Verification(context).RunAsync(CancellationToken.None);
        var report = Verification.Report(results, DateTimeOffset.Now);
        await (log ?? Console.Out).WriteLineAsync(report);
        if (Directory.Exists(Path.GetDirectoryName(context.ReportPath)))
        {
            await File.WriteAllTextAsync(context.ReportPath, report);
        }

        return results.Any(r => r.Status == CheckStatus.Failed) ? 1 : 0;
    }
}
