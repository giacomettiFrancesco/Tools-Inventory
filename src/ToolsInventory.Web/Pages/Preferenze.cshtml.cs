using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Web.Appearance;

namespace ToolsInventory.Web.Pages;

public sealed class PreferenzeModel(ChooseTheme choose, PageAppearance appearance) : PageModel
{
    public ThemeMode? Own { get; private set; }

    /// <summary>The one published by the administrators, in force until a person chooses.</summary>
    public ThemeMode General { get; private set; } = ThemeMode.System;

    public bool Saved { get; private set; }

    public static string Label(ThemeMode theme) => theme switch
    {
        ThemeMode.Light => "Chiaro",
        ThemeMode.Dark => "Scuro",
        _ => "Come il sistema",
    };

    public async Task OnGetAsync(bool salvato, CancellationToken cancellationToken) =>
        (Saved, Own, General) = (salvato, await appearance.OwnThemeAsync(cancellationToken), (await appearance.GetAsync(cancellationToken)).Values.DefaultTheme);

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
