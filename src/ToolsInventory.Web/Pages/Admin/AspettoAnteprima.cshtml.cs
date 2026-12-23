using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Appearance;

namespace ToolsInventory.Web.Pages.Admin;

public sealed class AspettoAnteprimaModel(OpenAppearanceEditor open) : PageModel
{
    public AppearanceEditor Editor { get; private set; } = new(AppearanceSnapshot.Original, false, []);

    public async Task OnGetAsync(CancellationToken cancellationToken) => Editor = await open.ExecuteAsync(cancellationToken);
}
