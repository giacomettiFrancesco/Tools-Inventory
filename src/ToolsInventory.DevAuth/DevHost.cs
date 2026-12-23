using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Web;

namespace ToolsInventory.DevAuth;

/// <summary>Starts the web application with simulated users and directory. Refuses any environment but Development.</summary>
public static class DevHost
{
    public const string Mode = "Simulated";

    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? customise = null) =>
        WebApp.Build(
            args,
            builder =>
            {
                customise?.Invoke(builder);
                if (!builder.Environment.IsDevelopment())
                {
                    throw new InvalidOperationException("Simulated sign-in is only available in the Development environment.");
                }

                builder.Configuration[WebApp.AuthenticationModeKey] = Mode;
                builder.Configuration["Installation:Id"] = DevDatabase.InstallationId.ToString();
                builder.Configuration["Installation:Epoch"] = DevDatabase.Epoch.ToString(CultureInfo.InvariantCulture);
                builder.Configuration[$"Roles:{AppRole.Administrator}"] = SimulatedDirectory.GroupSid(AppRole.Administrator);

                builder.Services.AddSingleton<SimulatedDirectory>();
                builder.Services.AddSingleton<IPeopleDirectory>(s => s.GetRequiredService<SimulatedDirectory>());
                builder.Services.AddSingleton<IGroupDirectory>(s => s.GetRequiredService<SimulatedDirectory>());
                builder.Services.AddAuthentication(SimulatedAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, SimulatedAuthenticationHandler>(
                        SimulatedAuthenticationHandler.SchemeName, null);
            },
            Mode);
}
