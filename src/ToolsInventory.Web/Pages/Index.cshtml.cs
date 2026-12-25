using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Pages;

public sealed class IndexModel(ICaller caller, ListOwnInstruments own, SummariseInstruments summarise) : PageModel
{
    /// <summary>The first ones, so what concerns the whole company stays on the first screen. The others are in the list.</summary>
    public PageOf<InstrumentListItem> Own { get; private set; } = new([], 0, 1, 1);

    public InstrumentSummary Summary { get; private set; } = new(new StatusTotals(new Dictionary<Domain.Instruments.InstrumentStatus, int>()), [], 0);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!Permissions.Allows(caller.Roles, Operation.ViewOwnInstruments))
        {
            // An administrator without other roles may not consult instruments: the panel is all there is to see.
            return RedirectToPage("/Admin/Index");
        }

        Summary = await summarise.ExecuteAsync(cancellationToken);
        Own = await own.ExecuteAsync(cancellationToken);
        return Page();
    }
}
