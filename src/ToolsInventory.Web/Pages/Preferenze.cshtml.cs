using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Web.Appearance;

namespace ToolsInventory.Web.Pages;

public sealed class PreferenzeModel(ChooseTheme choose, PageAppearance appearance) : PageModel
{
    public ThemeMode? Own { get; private set; }

    public bool Saved { get; private set; }

    public async Task OnGetAsync(bool salvato, CancellationToken cancellationToken) =>
        (Saved, Own) = (salvato, await appearance.OwnThemeAsync(cancellationToken));

    public async Task<IActionResult> OnPostAsync(ThemeMode theme, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(theme))
        {
            return BadRequest();
        }

        await choose.ExecuteAsync(theme, cancellationToken);
        return RedirectToPage(new { salvato = true });
    }
}
