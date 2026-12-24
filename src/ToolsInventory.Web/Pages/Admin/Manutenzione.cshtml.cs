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

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var status = await monitor.GetAsync(cancellationToken);
        (IsOn, Message) = (status.MaintenanceOn, status.MaintenanceOn ? status.MaintenanceMessage : null);
    }

    public async Task<IActionResult> OnPostAsync(bool? on, CancellationToken cancellationToken)
    {
        if (on is not { } wanted)
        {
            return BadRequest(); // Neither yes nor no: it must not become a no.
        }

        try
        {
            await maintenance.ExecuteAsync(wanted, Message, cancellationToken);
            return RedirectToPage();
        }
        catch (BusinessRuleException error)
        {
            ModelState.AddModelError(nameof(Message), error.Message);
            IsOn = !wanted;
            return Page();
        }
    }
}
