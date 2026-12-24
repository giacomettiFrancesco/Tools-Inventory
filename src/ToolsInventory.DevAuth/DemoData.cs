using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Import;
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
        var services = new ServiceCollection();
        services.AddDbContext<InventoryDbContext>(o => InventoryDbContext.Configure(o, connectionString));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, RomeClock>();
        services.AddSingleton(new ServerIdentity(DevDatabase.InstallationId, Environment.MachineName, DevDatabase.Epoch));
        services.AddSingleton<ICaller>(new JobsCaller("demo", "demo"));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IPeopleStore, PeopleStore>();
        services.AddSingleton<IPeopleDirectory, SimulatedDirectory>();
        services.AddMail(MailOptions.ForDevelopment("http://localhost"), new KeyProtection(null, ThisMachine: true));
        var folder = Directory.CreateTempSubdirectory("ti-demo-").FullName;
        services.AddImport(folder);
        try
        {
            await using var provider = services.BuildServiceProvider(validateScopes: true);
            await using var scope = provider.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Instruments.AnyAsync(cancellationToken))
            {
                return null;
            }

            DemoHistory.Write(folder, scope.ServiceProvider.GetRequiredService<IClock>().Today, withPeople: true);
            var report = await scope.ServiceProvider.GetRequiredService<ImportHistory>().ExecuteAsync(trial: false, cancellationToken);
            return report.Written ? report : throw new InvalidOperationException($"Demonstration data refused: {report.Problems[0].Message}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
