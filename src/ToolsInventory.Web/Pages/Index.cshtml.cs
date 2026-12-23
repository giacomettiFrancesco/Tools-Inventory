using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Pages;

public sealed class IndexModel(ICaller caller, ListOwnInstruments own, CountInstrumentsToFix count) : PageModel
{
    /// <summary>Null for an administrator without other roles, who may not consult instruments.</summary>
    public PageOf<InstrumentListItem>? Own { get; private set; }

    public IReadOnlyList<StatusCount> ToFix { get; private set; } = [];

    public async Task OnGetAsync(int pagina, CancellationToken cancellationToken)
    {
        if (Permissions.Allows(caller.Roles, Operation.ViewOwnInstruments))
        {
            ToFix = await count.ExecuteAsync(cancellationToken);
            Own = await own.ExecuteAsync(pagina, cancellationToken);
        }
    }
}
