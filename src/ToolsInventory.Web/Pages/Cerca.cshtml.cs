using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web.Pages;

/// <summary>The search in the header: an exact code opens its card, anything else the list with those words (FR-001).</summary>
public sealed class CercaModel(FindInstrument find) : PageModel
{
    public async Task<IActionResult> OnGetAsync(string? testo, CancellationToken cancellationToken) =>
        await find.ExecuteAsync(testo, cancellationToken) is { } id
            ? RedirectToPage("/Strumenti/Scheda", new { id })
            : RedirectToPage("/Strumenti/Index", new { testo = string.IsNullOrWhiteSpace(testo) ? null : testo.Trim() });
}
