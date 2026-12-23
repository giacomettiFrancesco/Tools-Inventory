using System.Security.Principal;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup.Operations;

namespace ToolsInventory.Setup.Steps;

/// <summary>
/// Uses the database of an installation that already exists (FR-072). It adds the accounts of this server and touches
/// nothing else: the server in use goes on working until this one is activated.
/// </summary>
/// <param name="context">Answers and accounts.</param>
/// <param name="scriptDirectory">Where to write the script for the administrator of SQL Server.</param>
/// <param name="testCopy">The database is a restored copy, to be turned into a separate test environment.</param>
public sealed class AttachDatabaseStep(SetupContext context, string scriptDirectory, bool testCopy) : ISetupStep
{
    public const string ScriptName = "attach-database.sql";
    private readonly InstallationDatabase _database = new(context.Answers.Sql, context.Answers.AllowUntrustedSqlCertificate);

    /// <summary>The same as the step of a new installation: the removal treats them in the same way.</summary>
    public string Id => "database";

    public string Name => $"{(testCopy ? "Ambiente di prova dalla copia" : "Collegamento a")} {context.Answers.Database} su {context.Answers.SqlServer}";

    public IReadOnlyList<string> Check() => context.Answers.Problems().Count > 0 ? [] : CheckAsync().GetAwaiter().GetResult();

    public void Apply() => ApplyAsync().GetAwaiter().GetResult();

    public void Undo()
    {
        // The data and the server in use have nothing to do with this one.
    }

    private async Task<IReadOnlyList<string>> CheckAsync()
    {
        try
        {
            if (!await _database.ExistsAsync(CancellationToken.None))
            {
                return ["il database non esiste, oppure il tuo utente non può vederlo: in questo caso chiedi a chi gestisce SQL Server di aggiungerlo al ruolo ti_setup del database."];
            }

            if (await _database.ReadAsync(CancellationToken.None) is not { } facts)
            {
                return ["il database non è di Tools Inventory."];
            }

            var problems = new List<string>();
            // Changes that only add something stay after a return to the previous version, which works with them.
            if (facts.Applied.Except(context.Payload.Migrations).Any(InstallationScript.IsBreaking))
            {
                problems.Add($"il database è di una versione più recente di questo pacchetto ({context.Payload.Version}). Usa il pacchetto della versione in uso, o uno successivo.");
            }

            if (testCopy)
            {
                problems.AddRange(await CheckCopyAsync(facts));
                (context.InstallationId, context.ActivationEpoch) = (Guid.NewGuid(), 1);
                return problems;
            }

            if (facts.RetiredAt is not null)
            {
                problems.Add("il database è stato ritirato: i dati sono stati spostati altrove. Indica quello nuovo.");
            }

            (context.InstallationId, context.ActivationEpoch) = (facts.InstallationId, 0);
            if (!await _database.KnowsAccountsAsync(context.WebLogin, context.JobsLogin, CancellationToken.None) && !await CanAddAccountsAsync())
            {
                var file = Path.Combine(scriptDirectory, ScriptName);
                await File.WriteAllTextAsync(file, Script(WindowsIdentity.GetCurrent().Name));
                problems.Add($"il tuo utente non può aggiungere gli account di questo server. Chiedi a chi gestisce SQL Server di eseguire {file}, poi riavvia Setup.");
            }

            return problems;
        }
        catch (SqlException error)
        {
            return [$"{DatabaseStep.Explain(error)} ({error.Message})"];
        }
    }

    /// <summary>Turning the real database into a test one would stop the real servers: it must prove to be a copy.</summary>
    private async Task<IReadOnlyList<string>> CheckCopyAsync(InstallationFacts facts)
    {
        var problems = new List<string>();
        if (await _database.UntouchedCopySinceAsync(CancellationToken.None) is null)
        {
            problems.Add("il database non risulta una copia ripristinata e mai usata, quindi Setup non lo tocca. Ripristina una copia con un altro nome e indica quella.");
        }

        // Restored in its own place it is the real one, even if nobody has used it yet.
        if (string.Equals(facts.Settings?.Database, context.Answers.Database, StringComparison.OrdinalIgnoreCase)
            && string.Equals(facts.Settings?.SqlServer, context.Answers.SqlServer, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("il database ha il nome di quello vero, sulla stessa istanza. Ripristina la copia con un altro nome.");
        }

        if (string.Equals(facts.Settings?.SiteHost, context.Answers.SiteHost, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("siteHost: per la prova serve un nome diverso da quello del sito vero.");
        }

        if (!(await _database.RightsAsync(CancellationToken.None)).Owner || !await _database.CanCreateAsync(CancellationToken.None))
        {
            problems.Add("servono i diritti di amministratore sulla copia e quello di creare accessi in SQL Server.");
        }

        return problems;
    }

    private async Task ApplyAsync()
    {
        if (testCopy)
        {
            await _database.BecomeTestCopyAsync(context.InstallationId, CancellationToken.None);
            await _database.RunAsync(InstallationScript.Build(Options(null) with { IsTestCopy = true, Existing = false, ServerSettings = context.Answers.ToJson() }) + context.SchemaScript, CancellationToken.None);
        }
        else if (!await _database.KnowsAccountsAsync(context.WebLogin, context.JobsLogin, CancellationToken.None))
        {
            await _database.RunAsync(Script(null), CancellationToken.None);
        }
    }

    private async Task<bool> CanAddAccountsAsync() =>
        (await _database.RightsAsync(CancellationToken.None)).Owner && await _database.CanCreateAsync(CancellationToken.None);

    private string Script(string? setupLogin) => InstallationScript.Build(Options(setupLogin));

    private InstallationScriptOptions Options(string? setupLogin) => new(
        context.Answers.Database, context.WebLogin, context.JobsLogin, context.InstallationId, Environment.MachineName, context.Answers.TestEnvironment, setupLogin, Existing: true);
}
