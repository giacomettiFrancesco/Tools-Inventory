using Microsoft.Extensions.Configuration;
using ToolsInventory.DevAuth;
using ToolsInventory.Web;

var app = DevHost.Build(args);
if (app.Configuration.GetConnectionString(WebApp.ConnectionName) is { } connection)
{
    await DevDatabase.PrepareAsync(connection, CancellationToken.None);
}

await app.RunAsync();
