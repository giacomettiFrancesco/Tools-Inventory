using ToolsInventory.Application;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Ldap;
using ToolsInventory.Infrastructure.Persistence;

// Usage: ToolsInventory.Jobs run --data <folder>
// Exit codes: 0 done or nothing to do, 1 failed, 2 wrong usage. A run aligns the people with the directory once a day;
// the reminders join it with their phase.
if (args is not ["run", "--data", { Length: > 0 } dataDirectory])
{
    await Console.Error.WriteLineAsync("Usage: ToolsInventory.Jobs run --data <folder>");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    var files = new InstallationFiles(dataDirectory);
    var connection = files.ReadConnection();
    if (connection.State == ConnectionState.Pending)
    {
        Console.WriteLine("The database connection is being changed: nothing done.");
        return 0;
    }

    var host = files.ReadHost();
    await using var db = new InventoryDbContext(
        InventoryDbContext.OptionsFor(InstallationFiles.ConnectionString(connection.Current, host)));
    var server = InstallationFiles.Identity(host);
    var runner = new JobRunner(db, server, TimeProvider.System);
    var outcome = await runner.RunAsync("run", AlignPeopleAsync, stop.Token);

    async Task AlignPeopleAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // A context of its own: the one of the runner holds the lock of this run.
        await using var own = new InventoryDbContext(InventoryDbContext.OptionsFor(InstallationFiles.ConnectionString(connection.Current, host)));
        var caller = new JobsCaller(Environment.UserName, Guid.NewGuid().ToString("N"));
        var align = new AlignPeople(
            caller, new UnitOfWork(own, caller, server, TimeProvider.System), new PeopleStore(own), new ActiveDirectory());
        try
        {
            await runner.OnceADayAsync("sync-people", new RomeClock(TimeProvider.System).Today, RomeClock.Zone, async t =>
            {
                var result = await align.ExecuteAsync(t);
                Console.WriteLine($"sync-people: {result.Checked} checked, {result.Changed} changed");
            }, token);
        }
        catch (DirectoryUnavailableException error)
        {
            // Tried again at the next run. The rest of the run does not depend on the directory.
            await Console.Error.WriteLineAsync($"sync-people: {error.Message}");
        }
    }

    Console.WriteLine($"run: {outcome}");
    return 0;
}
#pragma warning disable CA1031 // Last barrier: the scheduler needs an exit code, not a crash dialog.
catch (Exception error)
#pragma warning restore CA1031
{
    await Console.Error.WriteLineAsync($"run failed: {error.Message}");
    return 1;
}
