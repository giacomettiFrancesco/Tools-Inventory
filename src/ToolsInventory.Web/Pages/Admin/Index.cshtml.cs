using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Web.Pages.Admin;

[EnableRateLimiting(WebApp.OverviewPolicy)]
public sealed class IndexModel(GetOverview overview, AcceptWarning accept) : PageModel
{
    public IReadOnlyList<ComponentHealth> Components { get; private set; } = [];

    public IReadOnlyList<MissingSetting> Missing { get; private set; } = [];

    /// <summary>Why the last request has changed nothing.</summary>
    public string? Problem { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken) => (Components, Missing) = await overview.ExecuteAsync(cancellationToken);

    public Task<IActionResult> OnPostAcceptAsync([FromForm] string? component, [FromForm] string? detail, CancellationToken cancellationToken) =>
        ChangeAsync(() => accept.ExecuteAsync(component, detail, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostWithdrawAsync([FromForm] string? component, CancellationToken cancellationToken) =>
        ChangeAsync(() => accept.WithdrawAsync(component, cancellationToken), cancellationToken);

    private async Task<IActionResult> ChangeAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        try
        {
            await change();
            return RedirectToPage();
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            await OnGetAsync(cancellationToken);
            return Page();
        }
    }

    public static string Label(HealthLevel level) => level switch
    {
        HealthLevel.Good => "OK",
        HealthLevel.Warning => "Attenzione",
        _ => "Errore",
    };
}
