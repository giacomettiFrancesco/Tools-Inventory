using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Web.Pages.Export;

public sealed class ModelliModel(ICaller caller, ListTemplates list, DeleteTemplate delete) : PageModel
{
    public IReadOnlyList<ExportTemplate> Templates { get; private set; } = [];

    public string? Problem { get; private set; }

    public bool MayManageShared => Permissions.Allows(caller.Roles, Operation.ManageSharedTemplates);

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
