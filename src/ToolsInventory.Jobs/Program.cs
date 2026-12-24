using System.Net;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Import;
using ToolsInventory.Infrastructure.Ldap;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Jobs;

// Usage: ToolsInventory.Jobs run --data <folder>             what is due, every 15 minutes: see ScheduledWork
//        ToolsInventory.Jobs import-trial --data <folder>    checks the history to import and writes only the report
//        ToolsInventory.Jobs import --data <folder>          imports it
//        ToolsInventory.Jobs watch --site <name> --url <address> --server <IP>    replaces the process of a site that does not answer
// Exit codes: 0 done or nothing to do, 1 failed, 2 wrong usage, 3 the history cannot be imported as it is.
if (args is ["watch", "--site", { Length: > 0 } site, "--url", { } url, "--server", { } server] && OperatingSystem.IsWindows()
    && Uri.TryCreate(url, UriKind.Absolute, out var address) && IPAddress.TryParse(server, out var ip))
{
    return await new Watchdog(site, address, ip).RunAsync(CancellationToken.None) ? 0 : 1;
}

if (args is not [("run" or "import-trial" or "import") and var command, "--data", { Length: > 0 } dataDirectory])
{
    await Console.Error.WriteLineAsync("Usage: ToolsInventory.Jobs run|import-trial|import --data <folder>");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

var log = Console.Out;
try
{
    var files = new InstallationFiles(dataDirectory);
    log = new JobsLog(files.LogsDirectory, TimeProvider.System);
    ((JobsLog)log).Clean();
    var connection = files.ReadConnection();
    if (connection.State == ConnectionState.Pending)
    {
        await log.WriteLineAsync($"{command}: the database connection is being changed, nothing done.");
        return command == "run" ? 0 : 1;
    }

    var host = files.ReadHost();
    ConnectionManager.EnsureAllowed(connection, host);
    var services = new ServiceCollection();
    services.AddDbContext<InventoryDbContext>(o => InventoryDbContext.Configure(o, files.ConnectionString(connection.Current, host, SqlAccount.Jobs)));
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton(InstallationFiles.Identity(host));
    services.AddSingleton<ICaller>(new JobsCaller(Environment.UserName, Guid.NewGuid().ToString("N")));
    services.AddScoped<IUnitOfWork, UnitOfWork>();
    services.AddScoped<IPeopleStore, PeopleStore>();
    services.AddScoped<AlignPeople>();
    services.AddMail(MailOptions.For(host), KeyProtection.For(host));
    services.AddImport(files.ImportDirectory);
    if (OperatingSystem.IsWindows())
    {
        services.AddSingleton<IPeopleDirectory, ActiveDirectory>();
    }

    await using var provider = services.BuildServiceProvider(validateScopes: true);
    await using var scope = provider.CreateAsyncScope();
    var scopes = provider.GetRequiredService<IServiceScopeFactory>();
    var runner = new JobRunner(
        scope.ServiceProvider.GetRequiredService<InventoryDbContext>(), provider.GetRequiredService<ServerIdentity>(), TimeProvider.System);
    if (command != "run")
    {
        var import = new ImportWork(runner, scopes, TimeProvider.System, files.ImportReportDirectory, log);
        return await import.RunAsync(command == "import-trial", stop.Token) ? 0 : 3;
    }

    var work = new ScheduledWork(runner, scopes, TimeProvider.System, log);
    await log.WriteLineAsync($"run: {await runner.RunAsync("run", work.RunAsync, stop.Token)}");
    return 0;
}
#pragma warning disable CA1031 // Last barrier: the scheduler needs an exit code, not a crash dialog.
catch (Exception error)
#pragma warning restore CA1031
{
    await log.WriteLineAsync($"{command} failed: {error.Message}");
    return 1;
}
