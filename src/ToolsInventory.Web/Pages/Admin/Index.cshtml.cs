using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Web.Pages.Admin;

[EnableRateLimiting(WebApp.OverviewPolicy)]
public sealed class IndexModel(GetOverview overview) : PageModel
{
    public IReadOnlyList<ComponentHealth> Components { get; private set; } = [];

    public IReadOnlyList<MissingSetting> Missing { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) => (Components, Missing) = await overview.ExecuteAsync(cancellationToken);

    public static string Label(HealthLevel level) => level switch
    {
        HealthLevel.Good => "OK",
        HealthLevel.Warning => "Attenzione",
        _ => "Errore",
    };
}
