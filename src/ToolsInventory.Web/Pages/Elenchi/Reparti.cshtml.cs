using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages.Elenchi;

public sealed class RepartiModel(ListDepartments list, CreateDepartment create) : PageModel
{
    [BindProperty]
    public string? NewName { get; set; }

    public IReadOnlyList<Department> Departments { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Departments = await list.ExecuteAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        try
        {
            await create.ExecuteAsync(NewName, cancellationToken);
            return RedirectToPage();
        }
        catch (BusinessRuleException error)
        {
            // The page comes back with what the user typed.
            ModelState.AddModelError(nameof(NewName), error.Message);
            Departments = await list.ExecuteAsync(cancellationToken);
            return Page();
        }
    }
}
