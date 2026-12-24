using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Import;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.DevAuth;

/// <summary>Fills the database of the demonstration with the real import: what people see has gone through every check.</summary>
public static class DemoData
{
    /// <summary>The name written in scripts/dev.ps1: no other database is ever deleted.</summary>
    public const string DatabaseName = "ToolsInventory_Demo";

    private static readonly TimeSpan JobsEvery = TimeSpan.FromMinutes(15);

    private static readonly ServerIdentity Server = new(DevDatabase.InstallationId, Environment.MachineName, DevDatabase.Epoch);

    /// <summary>To start afresh after a rehearsal.</summary>
    public static async Task DeleteAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var db = new InventoryDbContext(InventoryDbContext.OptionsFor(connectionString));
        if (db.Database.GetDbConnection().Database != DatabaseName)
        {
            throw new InvalidOperationException($"Only {DatabaseName} can be deleted.");
        }

        await db.Database.EnsureDeletedAsync(cancellationToken);
    }

    /// <summary>Does nothing if there is already something, so what has been done in a demonstration stays.</summary>
    /// <returns>The report, or null if there was nothing to do.</returns>
    public static async Task<ImportReport?> LoadAsync(string connectionString, CancellationToken cancellationToken)
    {
        var folder = Directory.CreateTempSubdirectory("ti-demo-").FullName;
        try
        {
            await using var provider = Services(connectionString, folder);
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            if (await db.Instruments.AnyAsync(cancellationToken))
            {
                return null;
            }

            DemoHistory.Write(folder, scope.ServiceProvider.GetRequiredService<IClock>().Today, withPeople: true);
            var report = await scope.ServiceProvider.GetRequiredService<ImportHistory>().ExecuteAsync(trial: false, cancellationToken);
            if (!report.Written)
            {
                throw new InvalidOperationException($"Demonstration data refused: {report.Problems[0].Message}");
            }

            // The format of the import has no interval for the types: in an office the manager writes it once.
            var manager = new DemoManager();
            var save = new SaveLookup(manager, new UnitOfWork(db, manager, Server, TimeProvider.System), new LookupStore(db));
            foreach (var type in await db.InstrumentTypes.AsNoTracking().ToListAsync(cancellationToken))
            {
                await save.ExecuteAsync(LookupKind.Type, type.Id, type.Name, true, DemoHistory.IntervalOf(type.Name), cancellationToken);
            }

            return report;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>What the scheduled task does on a server, or the panel would say, rightly, that nobody does it.</summary>
    public static async Task WorkAsync(string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await using (var provider = Services(connectionString, ""))
                await using (var scope = provider.CreateAsyncScope())
                {
                    var runner = new JobRunner(scope.ServiceProvider.GetRequiredService<InventoryDbContext>(), Server, TimeProvider.System);
                    var work = new ScheduledWork(runner, provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, Console.Out);
                    try
                    {
                        await runner.RunAsync("run", work.RunAsync, cancellationToken);
                    }
#pragma warning disable CA1031 // As on a server: a run that fails is recorded, and the next one tries again.
                    catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
                    {
                        await Console.Error.WriteLineAsync($"run: {error.Message}");
                    }
                }

                await Task.Delay(JobsEvery, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The site is closing.
        }
    }

    private static ServiceProvider Services(string connectionString, string importFolder)
    {
        var services = new ServiceCollection();
        services.AddDbContext<InventoryDbContext>(o => InventoryDbContext.Configure(o, connectionString));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, RomeClock>();
        services.AddSingleton(Server);
        services.AddSingleton<ICaller>(new JobsCaller("demo", "demo"));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IPeopleStore, PeopleStore>();
        services.AddScoped<AlignPeople>();
        services.AddSingleton<IPeopleDirectory, SimulatedDirectory>();
        services.AddMail(MailOptions.ForDevelopment("http://localhost"), new KeyProtection(null, ThisMachine: true));
        services.AddImport(importFolder);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class DemoManager : ICaller
    {
        public string Sid => new SimulatedDirectory().Users.Single(u => u.Login == "gestore").Person.Sid;
        public string Name => "SIM\\gestore";
        public IReadOnlySet<AppRole> Roles { get; } = new HashSet<AppRole> { AppRole.Manager };
        public string RequestId => "demo";
    }
}
