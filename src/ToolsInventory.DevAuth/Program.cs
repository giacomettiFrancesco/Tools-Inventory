using Microsoft.Extensions.Configuration;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using ToolsInventory.Web;

// Usage: ToolsInventory.DevAuth [settings]              the site with simulated sign-in
//        ToolsInventory.DevAuth [settings] --Demo true  the same, with an invented archive if the database is empty
//        ToolsInventory.DevAuth demo-files <folder>     writes that archive in the format of the import, for a trial server
if (args is ["demo-files", { Length: > 0 } folder])
{
    if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
    {
        // Certificates of another day would remain among the new ones.
        await Console.Error.WriteLineAsync($"{folder} is not empty: choose a new folder.");
        return 1;
    }

    // A trial server without a domain has no directory: with responsible people the import would stop.
    DemoHistory.Write(folder, new RomeClock(TimeProvider.System).Today, withPeople: false);
    return 0;
}

var app = DevHost.Build(args);
if (app.Configuration.GetConnectionString(WebApp.ConnectionName) is { } connection)
{
    var demo = app.Configuration.GetValue<bool>("Demo");
    if (demo && app.Configuration.GetValue<bool>("Fresh"))
    {
        await DemoData.DeleteAsync(connection, CancellationToken.None);
    }

    await DevDatabase.PrepareAsync(connection, CancellationToken.None);
    if (demo)
    {
        await DemoData.LoadAsync(connection, CancellationToken.None);
        _ = DemoData.WorkAsync(connection, app.Lifetime.ApplicationStopping);
    }
}

await app.RunAsync();
return 0;
