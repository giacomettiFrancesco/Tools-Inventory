namespace ToolsInventory.Setup;

public static class Program
{
    /// <summary>Phase 0: silent mode only, with the two commands the trial needs.</summary>
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is not [("install" or "uninstall") and var command, "--answers", var path, ..]
            || args.Skip(3).Any(a => a != "--plan"))
        {
            Console.Error.WriteLine("Usage: ToolsInventory.Setup.exe install|uninstall --answers <file> [--plan]");
            return 2;
        }

        var answers = SiteAnswers.Read(path);
        var engine = new SetupEngine(StepsFor(answers), Console.Out);
        if (command == "uninstall")
        {
            return answers.HasValidSiteName && engine.Uninstall() ? 0 : 1;
        }

        return engine.Install(planOnly: args.Contains("--plan")) is SetupOutcome.Completed or SetupOutcome.Planned ? 0 : 1;
    }

    // The files need the identity of the application pool; the site needs both.
    public static IReadOnlyList<ISetupStep> StepsFor(SiteAnswers answers) =>
        [new PrerequisitesStep(answers), new AppPoolStep(answers), new FilesStep(answers), new WebSiteStep(answers)];
}
