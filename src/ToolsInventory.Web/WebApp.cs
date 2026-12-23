using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Server.IISIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.EventLog;
using Serilog;
using Serilog.Formatting.Compact;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Web.Errors;
using ToolsInventory.Web.Health;
using ToolsInventory.Web.Security;

namespace ToolsInventory.Web;

/// <summary>Composition root, shared by the production entry point, the development host and the tests.</summary>
public static class WebApp
{
    public const string AuthenticationModeKey = "Authentication:Mode";
    public const string WindowsMode = "Windows";
    public const string ConnectionName = "Inventory";
    private const int LogRetentionDays = 30;

    /// <summary>Protects the disk from a flood of errors: 10 GB at most.</summary>
    private const int MaximumLogFiles = 100;

    /// <param name="args">Command line arguments.</param>
    /// <param name="customise">Used by the development host and by tests. It runs before the application is built.</param>
    /// <param name="authenticationMode">The mode the caller has registered. Production only knows Windows.</param>
    public static WebApplication Build(
        string[] args, Action<WebApplicationBuilder>? customise = null, string authenticationMode = WindowsMode)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            // The pages live in this assembly even when another host starts the application.
            ApplicationName = typeof(WebApp).Assembly.GetName().Name,
        });

        if (builder.Configuration["DataDirectory"] is { Length: > 0 } dataDirectory)
        {
            ReadInstallation(builder.Configuration, new InstallationFiles(dataDirectory));
        }

        customise?.Invoke(builder);

        // Anything but the registered mode stops the start-up: asking for simulated sign-in in production fails (SEC-03).
        var requestedMode = builder.Configuration[AuthenticationModeKey] ?? WindowsMode;
        if (requestedMode != authenticationMode)
        {
            throw new InvalidOperationException($"Authentication mode '{requestedMode}' is not available in this host.");
        }

        if (authenticationMode == WindowsMode)
        {
            builder.Services.AddAuthentication(IISDefaults.AuthenticationScheme);
        }

        AddLogging(builder);
        AddSecurity(builder);
        AddPersistence(builder);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IClock, RomeClock>();
        builder.Services.AddScoped<ListDepartments>();
        builder.Services.AddScoped<CreateDepartment>();
        builder.Services.AddRazorPages();
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(5));
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        var app = builder.Build();
        UsePipeline(app);
        return app;
    }

    /// <summary>Setup only tells the site where its folder is; everything else is in the files inside it.</summary>
    private static void ReadInstallation(ConfigurationManager configuration, InstallationFiles files)
    {
        var host = files.ReadHost();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Installation:Id"] = host.InstallationId.ToString("D"),
            ["Installation:Epoch"] = host.ActivationEpoch.ToString(CultureInfo.InvariantCulture),
            [$"Roles:{AppRole.Administrator}"] = host.AdministratorsGroupSid,
            [$"ConnectionStrings:{ConnectionName}"] = InstallationFiles.ConnectionString(files.ReadConnection().Current, host),
            ["Keys:Directory"] = files.KeysDirectory,
            ["Logs:Directory"] = files.LogsDirectory,
            ["EventLog:Source"] = host.EventSource,
        });
    }

    private static void UsePipeline(WebApplication app)
    {
        var italian = CultureInfo.GetCultureInfo("it-IT");
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<SecurityEventsMiddleware>();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        app.UseRequestLocalization(new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(italian),
            SupportedCultures = [italian],
            SupportedUICultures = [italian],
            RequestCultureProviders = [],
        });
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandlingPath = ErrorMapping.Path,
            StatusCodeSelector = ErrorMapping.StatusCodeFor,
            AllowStatusCode404Response = true,
        });
        app.UseStatusCodePagesWithReExecute(ErrorMapping.Path);
        app.UseMiddleware<LocalHealthOnlyMiddleware>();
        app.UseMiddleware<SameOriginMiddleware>();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages();
        // "live" says that the process answers; "ready" that it can work. Neither says why it cannot.
        app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready").AllowAnonymous();
    }

    private static void AddLogging(WebApplicationBuilder builder)
    {
        // Without a folder (development, tests) the standard providers are enough.
        if (builder.Configuration["Logs:Directory"] is not { Length: > 0 } directory)
        {
            return;
        }

        var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                new CompactJsonFormatter(), Path.Combine(directory, "web-.log"),
                rollingInterval: RollingInterval.Day, retainedFileTimeLimit: TimeSpan.FromDays(LogRetentionDays),
                fileSizeLimitBytes: 100_000_000, rollOnFileSizeLimit: true, retainedFileCountLimit: MaximumLogFiles)
            .CreateLogger();
        builder.Logging.ClearProviders().AddSerilog(logger, dispose: true);
        if (OperatingSystem.IsWindows() && builder.Configuration["EventLog:Source"] is { Length: > 0 } source)
        {
            builder.Logging.AddEventLog(new EventLogSettings { SourceName = source });
            builder.Logging.AddFilter<EventLogLoggerProvider>(category: null, LogLevel.None);
            builder.Logging.AddFilter<EventLogLoggerProvider>(SecurityEvents.Category, LogLevel.Information);
        }
    }

    private static void AddSecurity(WebApplicationBuilder builder)
    {
        var development = builder.Environment.IsDevelopment();
        builder.Services.AddSingleton(ReadRoleMap(builder.Configuration));
        builder.Services.AddSingleton<IClaimsTransformation, RoleClaimsTransformation>();
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(AppClaims.Role)
            .Build());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICaller, HttpCaller>();
        builder.Services.AddAntiforgery(options =>
        {
            // The __Host- prefix makes the browser refuse the cookie without HTTPS or from another host.
            options.Cookie.Name = development ? "ti-antiforgery" : "__Host-ti-antiforgery";
            options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.HttpOnly = true;
        });
        builder.Services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(365);
            options.IncludeSubDomains = false;
        });

        // Antiforgery keys stay on this server and can be thrown away (DEC-002): the pages that repair the database
        // connection must work without the database. Setup creates the folder and sets its permissions.
        if (OperatingSystem.IsWindows() && builder.Configuration["Keys:Directory"] is { Length: > 0 } directory)
        {
            builder.Services.AddDataProtection()
                .SetApplicationName("ToolsInventory")
                .PersistKeysToFileSystem(new DirectoryInfo(directory))
                .ProtectKeysWithDpapi(protectToLocalMachine: true); // A gMSA has no loaded profile; the folder permissions do the rest.
        }
    }

    private static void AddPersistence(WebApplicationBuilder builder)
    {
        builder.Services.AddDbContext<InventoryDbContext>((services, options) =>
        {
            var connection = services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName);
            InventoryDbContext.Configure(
                options, connection ?? throw new DatabaseUnavailableException("The database connection is not configured."));
        });
        builder.Services.AddSingleton(services =>
        {
            var configuration = services.GetRequiredService<IConfiguration>();
            return new ServerIdentity(
                configuration.GetValue<Guid>("Installation:Id"),
                Environment.MachineName,
                configuration.GetValue<int>("Installation:Epoch"));
        });
        builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
        builder.Services.AddScoped<IDocumentStore, SqlDocumentStore>();
        builder.Services.AddScoped<IDepartmentStore, DepartmentStore>();
    }

    private static RoleMap ReadRoleMap(ConfigurationManager configuration)
    {
        // For now the groups come from the configuration. FR-066 moves all but the administrators to the database.
        var groups = new Dictionary<AppRole, string>();
        foreach (var role in Enum.GetValues<AppRole>())
        {
            if (configuration[$"Roles:{role}"] is { Length: > 0 } sid)
            {
                groups[role] = sid;
            }
        }

        return new RoleMap(groups);
    }
}
