using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web.Pages.Tarature;

public sealed class AnnullaModel(ReadCalibrations calibrations, OpenInstrument open, VoidCalibration voiding) : PageModel
{
    public CalibrationItem? Item { get; private set; }

    public InstrumentListItem? Instrument { get; private set; }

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
            return RedirectToPage("/Strumenti/Scheda", new { id = await voiding.ExecuteAsync(id, reason, cancellationToken), salvato = Strumenti.SavedChange.Annullo });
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
        Instrument = Item is null ? null : (await open.ExecuteAsync(Item.InstrumentId, cancellationToken))?.Item;
        return Instrument is null ? NotFound() : Page();
    }
}
