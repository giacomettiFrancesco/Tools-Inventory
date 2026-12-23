using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Ldap;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Jobs;

// Usage: ToolsInventory.Jobs run --data <folder>
// Exit codes: 0 done or nothing to do, 1 failed, 2 wrong usage. What a run does is in ScheduledWork.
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

var log = Console.Out;
try
{
    var files = new InstallationFiles(dataDirectory);
    log = new JobsLog(files.LogsDirectory, TimeProvider.System);
    ((JobsLog)log).Clean();
    var connection = files.ReadConnection();
    if (connection.State == ConnectionState.Pending)
    {
        Console.WriteLine("The database connection is being changed: nothing done.");
        return 0;
    }

    var host = files.ReadHost();
    ConnectionManager.EnsureAllowed(connection, host);
    var services = new ServiceCollection();
    services.AddDbContext<InventoryDbContext>(o => InventoryDbContext.Configure(o, InstallationFiles.ConnectionString(connection.Current, host)));
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton(InstallationFiles.Identity(host));
    services.AddSingleton<ICaller>(new JobsCaller(Environment.UserName, Guid.NewGuid().ToString("N")));
    services.AddScoped<IUnitOfWork, UnitOfWork>();
    services.AddScoped<IPeopleStore, PeopleStore>();
    services.AddScoped<AlignPeople>();
    services.AddMail(MailOptions.For(host), KeyProtection.For(host));
    if (OperatingSystem.IsWindows())
    {
        services.AddSingleton<IPeopleDirectory, ActiveDirectory>();
    }

    await using var provider = services.BuildServiceProvider(validateScopes: true);
    await using var scope = provider.CreateAsyncScope();
    var runner = new JobRunner(
        scope.ServiceProvider.GetRequiredService<InventoryDbContext>(), provider.GetRequiredService<ServerIdentity>(), TimeProvider.System);
    var work = new ScheduledWork(runner, provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, log);
    await log.WriteLineAsync($"run: {await runner.RunAsync("run", work.RunAsync, stop.Token)}");
    return 0;
}
#pragma warning disable CA1031 // Last barrier: the scheduler needs an exit code, not a crash dialog.
catch (Exception error)
#pragma warning restore CA1031
{
    await log.WriteLineAsync($"run failed: {error.Message}");
    return 1;
}
