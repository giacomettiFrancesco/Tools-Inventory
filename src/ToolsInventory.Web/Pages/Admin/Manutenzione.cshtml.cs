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

    /// <summary>It has just been ended from this page.</summary>
    public bool HasEnded { get; private set; }

    /// <summary>Without the database only the last known value is left, and it may be old.</summary>
    public bool IsUnknown { get; private set; }

    /// <summary>The program that has started it and will end it. Null when a person has.</summary>
    public string? StartedBy { get; private set; }

    public async Task OnGetAsync(bool terminata, CancellationToken cancellationToken)
    {
        var status = await monitor.GetAsync(cancellationToken);
        (IsOn, Message) = (status.MaintenanceOn, status.MaintenanceOn ? status.MaintenanceMessage : null);
        (IsUnknown, HasEnded, StartedBy) = (!status.DatabaseAvailable, terminata && !IsOn, IsOn ? SetMaintenance.AutomaticStart(Message) : null);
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
            return RedirectToPage(wanted ? null : new { terminata = true });
        }
        catch (BusinessRuleException error)
        {
            ModelState.AddModelError(nameof(Message), error.Message);
            IsOn = !wanted;
            return Page();
        }
    }
}
