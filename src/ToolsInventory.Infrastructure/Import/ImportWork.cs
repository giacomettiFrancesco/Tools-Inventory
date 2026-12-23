using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Import;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Import;

public static class ImportServices
{
    /// <param name="services">Services of the jobs: caller, database, unit of work and mail are already there.</param>
    /// <param name="folder">The folder with the history.</param>
    public static IServiceCollection AddImport(this IServiceCollection services, string folder)
    {
        services.AddScoped<Application.IDocumentStore, SqlDocumentStore>();
        services.AddScoped<IImportStore, ImportStore>();
        services.AddScoped<ILegacySource>(_ => new LegacyFolder(folder));
        services.AddScoped<ImportHistory>();
        return services;
    }
}

/// <summary>
/// The import as a command of the jobs (DEC-008). The trial reads and nothing else, so it leaves no trace in the database
/// either. The real one is recorded as a run and waits for the scheduled work to end: the two never overlap.
/// </summary>
public sealed class ImportWork(JobRunner runner, IServiceScopeFactory scopes, TimeProvider time, string reportFolder, TextWriter output)
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);
    private const int Attempts = 60;

    /// <summary>False when nothing was imported, or could not be, because of what is in the files.</summary>
    public async Task<bool> RunAsync(bool trial, CancellationToken cancellationToken)
    {
        if (trial)
        {
            return await ImportAsync(trial, cancellationToken);
        }

        var importable = false;
        for (var attempt = 1; ; attempt++)
        {
            JobOutcome outcome;
            try
            {
                outcome = await runner.RunAsync("import", async token => importable = await ImportAsync(trial, token), cancellationToken);
            }
            catch (DuplicateValueException error)
            {
                throw new InvalidOperationException("Durante l'import qualcuno ha aggiunto dal sito un codice, una voce di elenco o un numero di taratura uguale. Rilancia: riprende da dove era arrivato. Se il numero è già usato, il rapporto dice quale riga cambiare.", error);
            }

            if (outcome == JobOutcome.Completed)
            {
                return importable;
            }

            if (outcome == JobOutcome.NotAllowed || attempt == Attempts)
            {
                throw new InvalidOperationException(outcome == JobOutcome.NotAllowed
                    ? "Il server è in manutenzione o non è quello attivo: non è stato importato nulla."
                    : "Un'altra attività è ancora in corso: non è stato importato nulla. Riprova più tardi.");
            }

            await Task.Delay(Pause, time, cancellationToken);
        }
    }

    private async Task<bool> ImportAsync(bool trial, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<ImportHistory>().ExecuteAsync(trial, cancellationToken);
        await output.WriteLineAsync($"{(trial ? "import-trial" : "import")}: {ImportReportFile.Outcome(report)}");
        foreach (var count in report.Counts)
        {
            await output.WriteLineAsync($"  {count.Name}: {count.InFiles} nei file, {count.AlreadyHere} già presenti, {count.Added} {(report.Written ? "aggiunti" : "da aggiungere")}{(count.LeftOut > 0 ? $", {count.LeftOut} lasciati fuori (vedi gli avvisi)" : "")}");
        }

        var path = await ImportReportFile.WriteAsync(report, reportFolder, time.GetUtcNow(), cancellationToken);
        await output.WriteLineAsync($"  rapporto: {path}");
        return report.Blocking == 0;
    }
}
