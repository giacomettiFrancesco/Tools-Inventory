using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;
using ToolsInventory.Web.Security;

namespace ToolsInventory.Web.Pages.Export;

public sealed class ModelliModel(ListTemplates list, DeleteTemplate delete) : PageModel
{
    public IReadOnlyList<ExportTemplate> Templates { get; private set; } = [];

    public string? Problem { get; private set; }

    public bool MayManageShared => User.HasClaim(AppClaims.Role, nameof(Application.Security.AppRole.Manager));

    public async Task OnGetAsync(CancellationToken cancellationToken) => Templates = await list.ExecuteAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken cancellationToken)
    {
        try
        {
            await delete.ExecuteAsync(id, cancellationToken);
            return RedirectToPage();
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            await OnGetAsync(cancellationToken);
            return Page();
        }
    }
}
