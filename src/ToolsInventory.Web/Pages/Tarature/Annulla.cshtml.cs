using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;

namespace ToolsInventory.Web.Pages.Tarature;

public sealed class AnnullaModel(ReadCalibrations calibrations, VoidCalibration voiding) : PageModel
{
    public CalibrationItem? Item { get; private set; }

    public string? Reason { get; private set; }

    public string? Problem { get; private set; }

    public Task<IActionResult> OnGetAsync(int id, CancellationToken cancellationToken)
    {
        voiding.EnsureAllowed();
        return ShowAsync(id, cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(int id, string? reason, CancellationToken cancellationToken)
    {
        try
        {
            return RedirectToPage("/Strumenti/Scheda", new { id = await voiding.ExecuteAsync(id, reason, cancellationToken) });
        }
        catch (BusinessRuleException error)
        {
            (Problem, Reason) = (error.Message, reason);
        }

        return await ShowAsync(id, cancellationToken);
    }

    private async Task<IActionResult> ShowAsync(int id, CancellationToken cancellationToken)
    {
        Item = await calibrations.OneAsync(id, cancellationToken);
        return Item is null ? NotFound() : Page();
    }
}
