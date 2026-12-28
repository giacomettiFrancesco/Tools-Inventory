using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Appearance;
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
            var manager = new DemoCaller("gestore", AppRole.Operator);
            var work = new UnitOfWork(db, manager, Server, TimeProvider.System);
            var save = new SaveLookup(manager, work, new LookupStore(db));
            foreach (var type in await db.InstrumentTypes.AsNoTracking().ToListAsync(cancellationToken))
            {
                await save.ExecuteAsync(LookupKind.Type, type.Id, type.Name, true, DemoHistory.IntervalOf(type.Name), cancellationToken);
            }

            await work.RunAsync(Operation.ManageInstruments, token => AgeAssignmentsAsync(db, manager.Name, token), cancellationToken);
            await DressAsync(db, cancellationToken);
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

    /// <summary>The import makes everybody responsible from today: here some of them have been for months, after somebody else.</summary>
    private static async Task AgeAssignmentsAsync(InventoryDbContext db, string author, CancellationToken cancellationToken)
    {
        var people = await db.People.OrderBy(p => p.Id).ToListAsync(cancellationToken);
        foreach (var (assignment, index) in (await db.Assignments.AsTracking().OrderBy(a => a.InstrumentId).ToListAsync(cancellationToken)).Select((a, i) => (a, i)))
        {
            var start = assignment.StartedAt.AddDays(-20 - (index * 37 % 380)).AddMinutes(-(index * 13 % 400));
            db.Entry(assignment).Property(a => a.StartedAt).CurrentValue = start;
            db.Entry(assignment).Property(a => a.AssignedBy).CurrentValue = author;
            var end = start;
            for (var before = index % 3; before > 0; before--)
            {
                var person = people[(index + (before * 3)) % people.Count];
                if (person.Id == assignment.PersonId)
                {
                    continue;
                }

                var from = end.AddDays(-90 - (index * 11 % 300));
                db.Assignments.Add(new Assignment { InstrumentId = assignment.InstrumentId, PersonId = person.Id, PersonNameSnapshot = person.DisplayName, StartedAt = from, EndedAt = end, AssignedBy = author });
                end = from;
            }
        }
    }

    /// <summary>A company that does not exist, with its logo: a placeholder on every page looks unfinished.</summary>
    private static async Task DressAsync(InventoryDbContext db, CancellationToken cancellationToken)
    {
        var administrator = new DemoCaller("amministratore", AppRole.Administrator);
        var work = new UnitOfWork(db, administrator, Server, TimeProvider.System);
        var store = new AppearanceStore(db, TimeProvider.System);
        await new SaveAppearanceDraft(administrator, work, store).ExecuteAsync(
            new AppearanceValues { CompanyName = DemoLogo.Company, FooterText = "Dimostrazione: persone, strumenti e certificati sono inventati." },
            new Dictionary<ImageSlot, byte[]> { [ImageSlot.Logo] = DemoLogo.Draw(dark: false), [ImageSlot.DarkLogo] = DemoLogo.Draw(dark: true), [ImageSlot.Icon] = DemoLogo.DrawIcon() },
            cancellationToken);
        await work.RunAsync(
            Operation.Administer,
            async token =>
            {
                await store.PublishAsync((await store.ReadDraftAsync(administrator.Sid, token))!, administrator.Name, token);
                await store.DeleteDraftAsync(administrator.Sid, token);
            },
            cancellationToken);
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

    private sealed class DemoCaller(string login, AppRole role) : ICaller
    {
        public string Sid { get; } = new SimulatedDirectory().Users.Single(u => u.Login == login).Person.Sid;
        public string Name => $"SIM\\{login}";
        public IReadOnlySet<AppRole> Roles { get; } = new HashSet<AppRole> { role };
        public string RequestId => "demo";
    }
}
