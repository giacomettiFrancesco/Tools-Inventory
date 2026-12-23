using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Web.Pages.Admin;

public sealed class ManutenzioneModel(SetMaintenance maintenance, IInstallationMonitor monitor) : PageModel
{
    [BindProperty]
    public string? Message { get; set; }

    public bool IsOn { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken) => IsOn = (await monitor.GetAsync(cancellationToken)).MaintenanceOn;

    public async Task<IActionResult> OnPostAsync(bool on, CancellationToken cancellationToken)
    {
        try
        {
            await maintenance.ExecuteAsync(on, Message, cancellationToken);
            return RedirectToPage();
        }
        catch (BusinessRuleException error)
        {
            ModelState.AddModelError(nameof(Message), error.Message);
            IsOn = !on;
            return Page();
        }
    }
}
