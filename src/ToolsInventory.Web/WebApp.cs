using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Server.IISIntegration;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Formatting.Compact;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Appearance;
using ToolsInventory.Infrastructure.Export;
using ToolsInventory.Infrastructure.Ldap;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Web.Appearance;
using ToolsInventory.Web.Calibrations;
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
    public const string ProbePolicy = "probe";
    public const string UploadPolicy = "upload";
    public const string DownloadPolicy = "download";
    public const string LongRequestPolicy = "long";
    public const string ExportPolicy = "export";
    public const string OverviewPolicy = "overview";
    private const int UploadsPerMinute = 10;

    /// <summary>Whoever records one after the other opens a form for each.</summary>
    private const int FormsPerMinute = 60;
    private const int DownloadsTogether = 4;
    private const int DownloadsWaiting = 8;
    private const int ExportsTogether = 2;
    private const int ExportsPerMinute = 20;
    private const int OverviewsPerMinute = 20;
    private const string AdministratorsPolicy = "administrators";
    private const int ProbesPerMinute = 20;
    private const int SavesPerMinute = 120;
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
        builder.Services.AddScoped<ListLookups>();
        builder.Services.AddScoped<SaveLookup>();
        builder.Services.AddScoped<SearchInstruments>();
        builder.Services.AddScoped<ReadSearchText>();
        builder.Services.AddScoped<OpenInstrument>();
        builder.Services.AddScoped<FindInstrument>();
        builder.Services.AddScoped<ReadInstrumentChoices>();
        builder.Services.AddScoped<SaveInstrument>();
        builder.Services.AddScoped<ChangeCondition>();
        builder.Services.AddScoped<ListOwnInstruments>();
        builder.Services.AddScoped<SummariseInstruments>();
        builder.Services.AddScoped<SuggestCodes>();
        builder.Services.AddScoped<ReadSchedule>();
        builder.Services.AddScoped<InstrumentFilters>();
        builder.Services.AddScoped<ICalibrationStore, CalibrationStore>();
        builder.Services.AddScoped<ReadCalibrations>();
        builder.Services.AddScoped<RecordCalibration>();
        builder.Services.AddScoped<VoidCalibration>();
        builder.Services.AddScoped<IPeopleStore, PeopleStore>();
        builder.Services.AddScoped<SearchPeople>();
        builder.Services.AddScoped<ReadAssignments>();
        builder.Services.AddScoped<AssignResponsible>();
        builder.Services.AddSingleton<ITableWriter, TableWriter>();
        builder.Services.AddScoped<IExportStore, ExportStore>();
        builder.Services.AddScoped<ITemplateStore, TemplateStore>();
        builder.Services.AddScoped<ReadExportChoices>();
        builder.Services.AddScoped<PreviewExport>();
        builder.Services.AddScoped<DocumentMaker>();
        builder.Services.AddScoped<GenerateExport>();
        builder.Services.AddScoped<ExportInstrumentCard>();
        builder.Services.AddScoped<ListTemplates>();
        builder.Services.AddScoped<SaveTemplate>();
        builder.Services.AddScoped<DeleteTemplate>();
        builder.Services.AddScoped<SaveDocumentTexts>();
        AddAdministration(builder);
        builder.Services.AddRazorPages(options => options.Conventions.AuthorizeFolder("/Admin", AdministratorsPolicy));
        // Missing texts are reported by the use cases, in Italian, and not by the framework.
        builder.Services.Configure<MvcOptions>(options =>
        {
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            options.Filters.Add(new KnownHandlerFilter());
            options.Filters.Add(new FormValuesOnlyFilter());
        });
        builder.Services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("ready", timeout: TimeSpan.FromSeconds(5))
            .AddCheck<SettingsHealthCheck>("settings")
            .AddCheck<SqlSignInHealthCheck>("sql-signin", timeout: TimeSpan.FromSeconds(5))
            .AddCheck<MailHealthCheck>("mail", timeout: TimeSpan.FromSeconds(30))
            .AddCheck<JobsHealthCheck>("jobs", timeout: TimeSpan.FromSeconds(5))
            .AddCheck<SpaceHealthCheck>("space", timeout: TimeSpan.FromSeconds(5));
        // Only what is the same for everybody and holds no secret. Never the pages: beside a text that comes from the address, the size
        // of a compressed answer says something about the rest of it (DEC-128).
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.MimeTypes = ["text/css", "text/javascript", "font/ttf"];
        });
        // A browser asks for each of these files once a year: two milliseconds more here, a third less on the line.
        builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
        builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        var app = builder.Build();
        UsePipeline(app);
        return app;
    }

    /// <summary>Setup only tells the site where its folder is; everything else is in the files inside it.</summary>
    private static void ReadInstallation(ConfigurationManager configuration, InstallationFiles files)
    {
        var hash = InstallationFiles.WhenFree(() => LoadedSettings.HashOf(files.HostFile)); // Before reading: a change in between is noticed.
        var host = files.ReadHost();
        // After a change from the panel the new database has one minute to answer; then the previous one comes back.
        var connection = ConnectionManager.ConfirmAsync(files, host, TimeSpan.FromSeconds(60), CancellationToken.None).GetAwaiter().GetResult();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Installation:Id"] = host.InstallationId.ToString("D"),
            ["Installation:HostFile"] = files.HostFile,
            ["Installation:HostFileHash"] = hash,
            ["Installation:Epoch"] = host.ActivationEpoch.ToString(CultureInfo.InvariantCulture),
            [$"Roles:{AppRole.Administrator}"] = host.AdministratorsGroupSid,
            [$"ConnectionStrings:{ConnectionName}"] = files.ConnectionString(connection.Current, host, SqlAccount.Web),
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
        app.UseResponseCompression();
        // The addresses carry the hash of the content (asp-append-version), so the browser can keep them.
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = file => file.Context.Response.Headers.CacheControl =
                file.Context.Request.Query.ContainsKey("v") ? "private, max-age=31536000, immutable" : "private, max-age=3600",
        });
        app.UseRouting();
        app.UseRequestTimeouts();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseMiddleware<AvailabilityMiddleware>();
        app.UseMiddleware<RequestBodyMiddleware>();
        app.MapRazorPages();
        app.MapAppearance();
        app.MapCalibrationDocuments();
        // "live" says that the process answers; "ready" that it can work. Neither says why it cannot.
        app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();
        // The others are for the final verification of Setup; "mail", "jobs" and "space" for the monitoring.
        foreach (var name in (string[])["ready", "settings", "sql-signin", "mail", "jobs", "space"])
        {
            app.MapHealthChecks($"/health/{name}", new() { Predicate = check => check.Name == name }).AllowAnonymous();
        }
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
        builder.Services.AddSingleton<IClaimsTransformation, RoleClaimsTransformation>();
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(AppClaims.Role)
            .Build())
            .AddPolicy(AdministratorsPolicy, policy => policy.RequireAuthenticatedUser().RequireClaim(AppClaims.Role, nameof(AppRole.Administrator)));
        // A request cannot last for ever (SEC-14). Documents have more time, because the network may be slow.
        builder.Services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = new RequestTimeoutPolicy { Timeout = TimeSpan.FromSeconds(60) };
            options.AddPolicy(LongRequestPolicy, TimeSpan.FromMinutes(10));
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Tests of connections and searches in the directory reach other servers: limited for each user (SEC-14, SEC-16).
            // Assigning and saving also ask the directory for one person or group: a higher limit, so work is never stopped.
            options.AddPolicy(ProbePolicy, context =>
            {
                var request = context.Request;
                var post = HttpMethods.IsPost(request.Method);
                var probe = post ? request.Path.StartsWithSegments("/admin/connessione") || request.Path.StartsWithSegments("/admin/posta") : request.Query.ContainsKey("persona") || request.Query.ContainsKey("text");
                // The page that asks for the confirmation also looks for one person.
                return probe || post || request.Query.ContainsKey("a")
                    ? RateLimitPartition.GetFixedWindowLimiter((context.User.Identity?.Name, probe), key => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = key.probe ? ProbesPerMinute : SavesPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                    })
                    : RateLimitPartition.GetNoLimiter<(string?, bool)>(default);
            });
            // Each opening of the overview connects to the directory and to the mail server.
            options.AddPolicy(OverviewPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.Identity?.Name ?? "", _ => new FixedWindowRateLimiterOptions { PermitLimit = OverviewsPerMinute, Window = TimeSpan.FromMinutes(1) }));
            // Two at a time for each user (SEC-14). A third one is refused at once instead of waiting: it would only pile up.
            options.AddPolicy(ExportPolicy, context => HttpMethods.IsPost(context.Request.Method)
                ? RateLimitPartition.GetConcurrencyLimiter(
                    context.User.Identity?.Name ?? "", _ => new ConcurrencyLimiterOptions { PermitLimit = ExportsTogether, QueueLimit = 0 })
                : RateLimitPartition.GetNoLimiter(""));
            // An endpoint has only one policy: how often is decided here, for the same requests.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                HttpMethods.IsPost(context.Request.Method) && context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == ExportPolicy
                    ? RateLimitPartition.GetFixedWindowLimiter(
                        context.User.Identity?.Name ?? "", _ => new FixedWindowRateLimiterOptions { PermitLimit = ExportsPerMinute, Window = TimeSpan.FromMinutes(1) })
                    : RateLimitPartition.GetNoLimiter(""));
            // Opening the form keeps a number, so it has a limit of its own; the due date, asked when the day changes, only reads.
            options.AddPolicy(UploadPolicy, context => !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(
                    context.User.Identity?.Name ?? "", _ => new FixedWindowRateLimiterOptions { PermitLimit = UploadsPerMinute, Window = TimeSpan.FromMinutes(1) })
                : string.Equals(context.Request.Query["handler"], "Scadenza", StringComparison.OrdinalIgnoreCase) ? RateLimitPartition.GetNoLimiter("")
                : RateLimitPartition.GetFixedWindowLimiter(
                    $"form {context.User.Identity?.Name}", _ => new FixedWindowRateLimiterOptions { PermitLimit = FormsPerMinute, Window = TimeSpan.FromMinutes(1) }));
            // Somebody may open several certificates together; a few more wait for their turn.
            options.AddPolicy(DownloadPolicy, context => RateLimitPartition.GetConcurrencyLimiter(
                context.User.Identity?.Name ?? "", _ => new ConcurrencyLimiterOptions { PermitLimit = DownloadsTogether, QueueLimit = DownloadsWaiting }));
        });
        builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, AuthorizationResultHandler>();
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
            builder.Services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(s => new KeyFiles(new DirectoryInfo(directory), s.GetRequiredService<ILoggerFactory>()));
            builder.Services.AddDataProtection()
                .SetApplicationName("ToolsInventory")
                .ProtectKeysWithDpapi(protectToLocalMachine: true); // A gMSA has no loaded profile; the folder permissions do the rest.
        }
    }

    private static void AddPersistence(WebApplicationBuilder builder)
    {
        builder.Services.AddDbContext<InventoryDbContext>((services, options) =>
        {
            var connection = services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName);
            InventoryDbContext.Configure(
                options, connection ?? throw new DatabaseUnavailableException("The database connection is not configured."), readsAgain: true);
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
        builder.Services.AddScoped<ILookupStore, LookupStore>();
        builder.Services.AddScoped<IInstrumentStore, InstrumentStore>();
    }

    private static void AddAdministration(WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var connection = configuration.GetConnectionString(ConnectionName);
        var administrators = configuration[$"Roles:{AppRole.Administrator}"] ?? "";
        // Checked now: without administrators the application must not start (SEC-02).
        _ = new RoleMap(administrators.Length == 0
            ? new Dictionary<AppRole, string>()
            : new Dictionary<AppRole, string> { [AppRole.Administrator] = administrators });

        var services = builder.Services;
        services.AddSingleton(s => new MonitorOptions(connection, administrators, s.GetRequiredService<ServerIdentity>()));
        services.AddSingleton<IInstallationMonitor, InstallationMonitor>();
        services.AddSingleton(new LoadedSettings(configuration["Installation:HostFile"], configuration["Installation:HostFileHash"]));
        services.AddScoped<ISettingsStore, SettingsStore>();
        services.AddScoped<IAuditReader, AuditReader>();
        services.AddScoped<ISecurityEvents, SecurityEventLog>();
        services.AddScoped<IOverview, Overview>();
        services.AddScoped<GetOverview>();
        services.AddScoped<AcceptWarning>();
        services.AddScoped<SetMaintenance>();
        services.AddScoped<ListRoleGroups>();
        services.AddScoped<SearchGroups>();
        services.AddScoped<SetRoleGroup>();
        services.AddScoped<TestConnection>();
        services.AddScoped<ChangeConnection>();
        services.AddScoped<SearchAudit>();
        services.AddScoped<ReadLastChange>();

        services.AddSingleton<IAppearanceProvider, AppearanceProvider>();
        services.AddSingleton<ThemeCache>();
        services.AddScoped<IThemePreferences, ThemePreferences>();
        services.AddScoped<PageAppearance>();
        services.AddScoped<OpenAppearanceEditor>();
        services.AddScoped<SaveAppearanceDraft>();
        services.AddScoped<PublishAppearance>();
        services.AddScoped<RestoreAppearance>();
        services.AddScoped<ChooseTheme>();

        var version = typeof(WebApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";
        var files = configuration["DataDirectory"] is { Length: > 0 } directory ? new InstallationFiles(directory) : null;
        var host = files?.ReadHost();
        services.AddSingleton(new OverviewOptions(version, connection, host, files?.LogsDirectory));
        services.AddMail(
            host is null ? MailOptions.ForDevelopment(configuration["Mail:SiteUrl"] ?? "http://localhost") : MailOptions.For(host),
            host is null ? new KeyProtection(null, ThisMachine: true) : KeyProtection.For(host));
        services.AddScoped<ReadPanelSettings>();
        services.AddScoped<ReadUploadLimit>();
        services.AddScoped<SaveRules>();
        services.AddScoped<SaveMailServer>();
        services.AddScoped<SendTestMail>();
        services.AddScoped<ReadOutbox>();
        services.AddScoped<RetryFailedMail>();
        if (files is not null && host is not null)
        {
            services.AddSingleton<IConnectionManager>(s => new ConnectionManager(
                files, host, s.GetRequiredService<TimeProvider>(), () => RestartSoon(s.GetRequiredService<IHostApplicationLifetime>()), s.GetRequiredService<ILogger<ConnectionManager>>()));
        }
        else
        {
            services.AddSingleton<IConnectionManager>(new FixedConnection(connection));
        }

        if (OperatingSystem.IsWindows())
        {
            // Only one: it counts the requests still waiting for a domain controller.
            services.TryAddSingleton<ActiveDirectory>();
            services.TryAddSingleton<IGroupDirectory>(s => s.GetRequiredService<ActiveDirectory>());
            services.TryAddSingleton<IPeopleDirectory>(s => s.GetRequiredService<ActiveDirectory>());
        }
    }

    /// <summary>IIS starts the application again at the next request. The delay lets the answer reach the browser.</summary>
    private static void RestartSoon(IHostApplicationLifetime lifetime) =>
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            lifetime.StopApplication();
        });

    /// <summary>In development there is no installation whose connection could be changed.</summary>
    private sealed class FixedConnection(string? connection) : IConnectionManager
    {
        private readonly SqlConnectionStringBuilder _connection = new(connection);

        public DatabaseTarget Current => new(_connection.DataSource, _connection.InitialCatalog);

        public Task<ConnectionTest> TestAsync(DatabaseTarget target, CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTest(["La connessione si cambia solo su un server installato con Setup."], [], null, null));

        public Task RecordAsync(DatabaseTarget target, ICaller caller, CancellationToken cancellationToken) => throw new InvalidOperationException("There is no installation.");

        public void Switch(DatabaseTarget target) => throw new InvalidOperationException("There is no installation.");
    }
}
