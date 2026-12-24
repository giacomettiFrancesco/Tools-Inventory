using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Pages;

public sealed class IndexModel(ICaller caller, ListOwnInstruments own, CountInstrumentsToFix count) : PageModel
{
    public PageOf<InstrumentListItem> Own { get; private set; } = new([], 0, 1, 1);

    public IReadOnlyList<StatusCount> ToFix { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int pagina, CancellationToken cancellationToken)
    {
        if (!Permissions.Allows(caller.Roles, Operation.ViewOwnInstruments))
        {
            // An administrator without other roles may not consult instruments: the panel is all there is to see.
            return RedirectToPage("/Admin/Index");
        }

        ToFix = await count.ExecuteAsync(cancellationToken);
        Own = await own.ExecuteAsync(pagina, cancellationToken);
        return Page();
    }
}
