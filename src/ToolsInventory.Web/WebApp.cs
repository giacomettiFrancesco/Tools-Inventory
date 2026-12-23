using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Server.IISIntegration;
using ToolsInventory.Application;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Web.Security;

namespace ToolsInventory.Web;

/// <summary>Composition root, shared by the production entry point, the development host and the tests.</summary>
public static class WebApp
{
    public const string AuthenticationModeKey = "Authentication:Mode";
    public const string WindowsMode = "Windows";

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

        var hostFile = builder.Configuration["HostFile"];
        if (!string.IsNullOrEmpty(hostFile))
        {
            builder.Configuration.AddJsonFile(hostFile, optional: false, reloadOnChange: false);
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

        builder.Services.AddSingleton(ReadRoleMap(builder.Configuration));
        builder.Services.AddSingleton<IClaimsTransformation, RoleClaimsTransformation>();
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(AppClaims.Role)
            .Build());
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IClock, RomeClock>();
        builder.Services.AddRazorPages();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages();
        return app;
    }

    private static RoleMap ReadRoleMap(ConfigurationManager configuration)
    {
        // Phase 0 reads the groups from the configuration. FR-066 moves all but the administrators to the database.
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
