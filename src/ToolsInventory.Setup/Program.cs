using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup;

/// <summary>
/// Silent mode (Allegato C.2). Exit codes: 0 done, 1 not done, 2 wrong usage, 3 done but the verification failed.
/// </summary>
public static class Program
{
    internal const string NoPackage = "Questa copia non contiene l'applicativo. Crea il pacchetto con scripts/package.ps1.";

    private const string Usage =
        """
        Uso: ToolsInventory.Setup.exe                                         procedura guidata
             ToolsInventory.Setup.exe <comando> [--answers <file>] [opzioni]

        Su un server nuovo (--answers obbligatorio):
          install         controlla tutto, installa, verifica
          attach          collega questo server a un'installazione esistente; resta in attesa di activate
            --test-copy     il database è una copia ripristinata: ne fa un ambiente di prova separato
          --download      con questi due: se manca ASP.NET Core Hosting Bundle, lo scarica dal sito di Microsoft

        Dove l'applicativo è già installato (nel file basta scrivere ciò che cambia):
          activate        rende questo server quello attivo; l'altro smette subito di scrivere
            --confirm       il server attivo non risponde perché è spento o perso
          update          passa alla versione di questo pacchetto
            --backup-done   una copia recente del database esiste già
          rollback        torna alla versione precedente, o annulla un intervento interrotto
          configure       applica le risposte cambiate, per esempio un nuovo certificato, e ripara
          move-database   sposta i dati su un'altra istanza o con un altro nome
          sql-passwords   cambia le password degli utenti di SQL Server, se l'applicativo usa quelli
          verify          controlla l'installazione e scrive il rapporto
          uninstall       rimuove tutto da questo server; non tocca mai il database

          --plan          con tutti, tranne verify e uninstall: mostra cosa farebbe, senza modificare nulla

        Le password di SQL Server, se servono, Setup le chiede. In un'esecuzione automatica vanno nelle variabili d'ambiente
        TI_SQL_SETUP_PASSWORD (chi installa), TI_SQL_WEB_PASSWORD e TI_SQL_JOBS_PASSWORD (sito e processi): mai nel file, né nel comando.
        """;

    /// <summary>Commands and the options that each one accepts. A plan of anything else would not be a plan: it is refused.</summary>
    private static readonly Dictionary<string, string[]> Commands = new()
    {
        ["install"] = ["--plan", "--download"],
        ["attach"] = ["--plan", "--test-copy", "--download"],
        ["activate"] = ["--plan", "--confirm", "--backup-done"],
        ["update"] = ["--plan", "--backup-done"],
        ["rollback"] = ["--plan"],
        ["configure"] = ["--plan"],
        ["move-database"] = ["--plan"],
        ["sql-passwords"] = ["--plan"],
        ["verify"] = [],
        ["uninstall"] = [],
    };

    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        // The windows are loaded only here: on Server Core the silent mode never touches them.
        return args.Length == 0 ? Wizard.WizardWindow.RunGuided() : RunSilentAsync(args).GetAwaiter().GetResult();
    }

    private static async Task<int> RunSilentAsync(string[] args)
    {
        if (ReadArguments(args) is not { } request)
        {
            await Console.Error.WriteLineAsync(Usage);
            return 2;
        }

        SetupAnswers answers;
        Payload? payload;
        SqlPasswords passwords;
        try
        {
            passwords = SqlPasswords.FromEnvironment();
            var fields = request.Answers is null ? new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true }) : SetupAnswers.ReadFields(request.Answers);
            if (request.Command == "attach" && SetupRequest.SetupLoginOf(fields) is { } login)
            {
                passwords.Setup ??= SqlPasswords.AskAtConsole(login, SqlPasswords.SetupVariable); // Needed to read the other answers.
            }

            answers = request.Command switch
            {
                "install" => SetupAnswers.Read(request.Answers!),
                "attach" => await SetupRequest.OfDatabaseAsync(fields, CancellationToken.None, passwords),
                _ => SetupRequest.OfThisServer(fields),
            };
            passwords.Complete(request.Command, answers, SqlPasswords.AskAtConsole);
            payload = request.Package is { } file ? Payload.FromFile(file) : Payload.Embedded();
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or SqlException or InvalidOperationException or ArgumentException)
        {
            await Console.Error.WriteLineAsync(error is SqlException refused ? $"{DatabaseStep.Explain(refused)} ({refused.Message})" : error.Message);
            return 2;
        }

        if (payload is null)
        {
            await Console.Error.WriteLineAsync(NoPackage);
            return 2;
        }

        // The engine of a new installation lists these with everything else that is missing.
        if (request.Command is not ("install" or "attach") && answers.Problems() is { Count: > 0 } problems)
        {
            await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, problems));
            return 2;
        }

        var directory = request.Answers is null ? Environment.CurrentDirectory : Path.GetDirectoryName(Path.GetFullPath(request.Answers))!;
        try
        {
            return await ExecuteAsync(request.Command, new SetupContext(answers, payload) { Passwords = passwords }, directory, Console.Out, request.Options);
        }
#pragma warning disable CA1031 // Last barrier: whoever has started it needs the reason and an exit code, not the trace of a program that has crashed.
        catch (Exception error)
#pragma warning restore CA1031
        {
            await Console.Error.WriteLineAsync(error.Message);
            return 1;
        }
    }

    /// <summary>Runs a command and, if it has changed the server, verifies the result.</summary>
    internal static async Task<int> ExecuteAsync(string command, SetupContext context, string scriptDirectory, TextWriter log, SetupOptions options)
    {
        switch (command)
        {
            case "verify":
                return await VerifyAsync(InstalledContext(context), log);
            case "uninstall":
                using (var alone = Hold(context, log))
                {
                    return alone is not null && Uninstall(context, log) ? 0 : 1;
                }
        }

        var outcome = await RunAsync(command, context, scriptDirectory, log, options);
        return outcome switch
        {
            SetupOutcome.Planned => 0,
            SetupOutcome.Completed or SetupOutcome.AlreadyInstalled => await VerifyAsync(InstalledContext(context), log) == 0 ? 0 : 3,
            _ => 1,
        };
    }

    public static async Task<SetupOutcome> RunAsync(string command, SetupContext context, string scriptDirectory, TextWriter log, SetupOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(options);
        if (command is "install" or "attach")
        {
            // These values name folders to remove, sites and tasks: with one that is not valid nothing may even be looked at.
            if (context.Answers.Problems() is { Count: > 0 } problems)
            {
                foreach (var problem in problems)
                {
                    await log.WriteLineAsync($"[controllo] {problem}");
                }

                return SetupOutcome.ChecksFailed;
            }
        }

        using var alone = Hold(context, log);
        if (alone is null)
        {
            return SetupOutcome.ChecksFailed;
        }

        if (command is "install" or "attach")
        {
            // Alone: without rights the other checks could not even look, or would report what is not true.
            if (!PrerequisitesStep.IsAdministrator)
            {
                await log.WriteLineAsync($"[controllo] {PrerequisitesStep.NeedsAdministrator}");
                return SetupOutcome.ChecksFailed;
            }

            using var bundle = new HostingBundleStep(options.Download);
            if (!options.Plan)
            {
                try
                {
                    bundle.Prepare(log);
                }
                catch (InvalidOperationException error)
                {
                    await log.WriteLineAsync($"[controllo] {error.Message}");
                    return SetupOutcome.ChecksFailed;
                }
            }

            var outcome = NewEngine(context, scriptDirectory, log, command == "attach" ? new AttachDatabaseStep(context, scriptDirectory, options.TestCopy) : null, bundle).Install(options.Plan);
            if (outcome == SetupOutcome.Completed && command == "attach" && !options.TestCopy)
            {
                await log.WriteLineAsync("Questo server è in attesa: si apre solo agli amministratori e non scrive. Quando sei pronto esegui activate.");
            }

            return outcome;
        }

        var commands = new SetupCommands(context, new SetupJournal(context.JournalPath), scriptDirectory, log, options);
        return command switch
        {
            "activate" => await commands.ActivateAsync(CancellationToken.None),
            "update" => await commands.UpdateAsync(CancellationToken.None),
            "rollback" => await commands.RollbackAsync(CancellationToken.None),
            "configure" => await commands.ConfigureAsync(CancellationToken.None),
            "move-database" => await commands.MoveDatabaseAsync(CancellationToken.None),
            "sql-passwords" => await commands.ChangePasswordsAsync(CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };
    }

    /// <summary>
    /// One command at a time, whoever starts it. The change of another one that is still at work looks like one that was interrupted,
    /// and undoing it in the middle would leave the server half way. Null when somebody else is at work.
    /// </summary>
    private static Mutex? Hold(SetupContext context, TextWriter log)
    {
        try
        {
            // Only its existence counts, not who owns it. Windows forgets it when the program ends, however it ends.
            var folder = Path.GetFullPath(context.Answers.DataDirectory).TrimEnd('\\').Replace('\\', '/').ToUpperInvariant();
            var held = new Mutex(initiallyOwned: false, $@"Global\ToolsInventory.Setup {folder}", out var isFirst);
            if (isFirst)
            {
                return held;
            }

            held.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // Of somebody else, with other rights.
        }

        log.WriteLine("[controllo] un altro comando di Setup è al lavoro su questo server. Aspetta che finisca, poi ripeti.");
        return null;
    }

    /// <summary>What is on this server now: answers and version of the journal, which a command may just have changed.</summary>
    public static SetupContext InstalledContext(SetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var journal = new SetupJournal(context.JournalPath);
        return journal is { Recorded: { } answers, Version: { } version }
            ? context.With(answers, version == context.Payload.Version ? context.Payload : Payload.FromInstalled(new SetupContext(answers, context.Payload).ReleaseDirectoryOf(version)))
            : context;
    }

    public static bool Uninstall(SetupContext context, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(log);
        var journal = new SetupJournal(context.JournalPath);
        if (journal.Steps.Count == 0)
        {
            log.WriteLine($"In {context.Answers.DataDirectory} non risulta alcuna installazione: non è stato rimosso nulla.");
            return false;
        }

        return new SetupCommands(context, journal, "", log, new SetupOptions()).ForgetInterrupted() == SetupOutcome.Completed && NewEngine(context, "", log).UndoRecorded();
    }

    /// <param name="context">Answers and package.</param>
    /// <param name="scriptDirectory">Where to leave scripts for the administrator of SQL Server.</param>
    /// <param name="log">Where to write the progress.</param>
    /// <param name="database">What to do with the database, if it is not a new one.</param>
    /// <param name="bundle">The step of the Hosting Bundle, if it has been prepared before.</param>
    public static SetupEngine NewEngine(SetupContext context, string scriptDirectory, TextWriter? log = null, ISetupStep? database = null, HostingBundleStep? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        log ??= Console.Out;
        var journal = new SetupJournal(context.JournalPath, context.Answers);
        if (journal.Recorded is not { } recorded)
        {
            return new SetupEngine(StepsFor(context, scriptDirectory, database, bundle), journal, log, version: context.Payload.Version);
        }

        if (!recorded.IsSameAs(context.Answers))
        {
            log.WriteLine("Le risposte sono diverse da quelle dell'installazione presente su questo server: per rimuoverla valgono quelle registrate allora.");
        }

        return new SetupEngine(
            StepsFor(context, scriptDirectory, database, bundle), journal, log, StepsFor(new SetupContext(recorded, context.Payload), scriptDirectory), context.Payload.Version);
    }

    /// <summary>The order matters: accounts need the pool, the site needs files, settings and database.</summary>
    public static IReadOnlyList<ISetupStep> StepsFor(SetupContext context, string scriptDirectory, ISetupStep? database = null, HostingBundleStep? bundle = null) =>
    [
        new PrerequisitesStep(context),
        new WindowsFeaturesStep(),
        bundle ?? new HostingBundleStep(),
        new WebServiceRecoveryStep(),
        new AppPoolStep(context),
        new FilesStep(context),
        database ?? new DatabaseStep(context, scriptDirectory),
        new DataFolderStep(context),
        new EventSourceStep(context),
        new CertificateBindingStep(context),
        new WebSiteStep(context),
        new RedirectSiteStep(context),
        new StartSiteStep(context),
        new ScheduledTaskStep(context),
        new InstalledProgramStep(context),
    ];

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

    private static Arguments? ReadArguments(string[] args)
    {
        if (!Commands.TryGetValue(args[0], out var allowed))
        {
            return null;
        }

        string? answers = null, package = null;
        var flags = new HashSet<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--answers" && i + 1 < args.Length)
            {
                answers = args[++i];
            }
            else if (args[i] == "--package" && i + 1 < args.Length)
            {
                package = args[++i]; // For tests and development builds, which have no embedded package.
            }
            else if (!allowed.Contains(args[i]) || !flags.Add(args[i]))
            {
                return null;
            }
        }

        var needsAnswers = args[0] is "install" or "attach";
        return needsAnswers && answers is null ? null : new Arguments(args[0], answers, package, new SetupOptions(
            flags.Contains("--plan"), flags.Contains("--confirm"), flags.Contains("--backup-done"), flags.Contains("--test-copy"), flags.Contains("--download")));
    }

    private sealed record Arguments(string Command, string? Answers, string? Package, SetupOptions Options);
}
