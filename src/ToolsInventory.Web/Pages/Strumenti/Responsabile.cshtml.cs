using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;

namespace ToolsInventory.Web.Pages.Strumenti;

[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class ResponsabileModel(OpenInstrument open, SearchPeople search, SaveInstrument save, AssignResponsible assign) : PageModel
{
    public InstrumentListItem? Item { get; private set; }

    public PersonSearch Search { get; private set; } = new("Assegna", []);

    public async Task<IActionResult> OnGetAsync(int id, [FromQuery] string? persona, CancellationToken cancellationToken)
    {
        save.EnsureAllowed();
        Search = await Search.RunAsync(search, persona, cancellationToken);
        return await ShowAsync(id, cancellationToken);
    }

    /// <summary>Without a person the instrument stays without a responsible.</summary>
    public async Task<IActionResult> OnPostAsync(int id, string? sid, CancellationToken cancellationToken)
    {
        try
        {
            await assign.OneAsync(id, sid, cancellationToken);
            return RedirectToPage("/Strumenti/Scheda", new { id, salvato = SavedChange.Responsabile });
        }
        catch (BusinessRuleException error)
        {
            Search = Search with { Problem = error.Message };
        }
        catch (DirectoryUnavailableException)
        {
            Search = Search with { Problem = PersonSearch.Unavailable };
        }

        return await ShowAsync(id, cancellationToken);
    }

    private async Task<IActionResult> ShowAsync(int id, CancellationToken cancellationToken)
    {
        Item = (await open.ExecuteAsync(id, cancellationToken))?.Item;
        return Item is null ? NotFound() : Page();
    }
}
