using Microsoft.Extensions.Configuration;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using ToolsInventory.Web;

// Usage: ToolsInventory.DevAuth [settings]              the site with simulated sign-in
//        ToolsInventory.DevAuth [settings] --Demo true  the same, with an invented archive if the database is empty
//        ToolsInventory.DevAuth demo-files <folder>     writes that archive in the format of the import, for a trial server
if (args is ["demo-files", { Length: > 0 } folder])
{
    // A trial server without a domain has no directory: with responsible people the import would stop.
    DemoHistory.Write(folder, new RomeClock(TimeProvider.System).Today, withPeople: false);
    return;
}

var app = DevHost.Build(args);
if (app.Configuration.GetConnectionString(WebApp.ConnectionName) is { } connection)
{
    await DevDatabase.PrepareAsync(connection, CancellationToken.None);
    if (app.Configuration.GetValue<bool>("Demo"))
    {
        await DemoData.LoadAsync(connection, CancellationToken.None);
    }
}

await app.RunAsync();
