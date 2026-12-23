using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;

// Usage: ToolsInventory.Jobs run --data <folder>
// Exit codes: 0 done or nothing to do, 1 failed, 2 wrong usage. Reminders and directory alignment join "run" with
// their phases; for now a run proves that account, permissions and database work.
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
    var outcome = await new JobRunner(db, InstallationFiles.Identity(host), TimeProvider.System)
        .RunAsync("run", _ => Task.CompletedTask, stop.Token);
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
