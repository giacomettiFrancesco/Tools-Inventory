using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;

namespace ToolsInventory.Web.Pages;

[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class RiassegnaModel(ReadAssignments assignments, SearchPeople search, SaveInstrument save, AssignResponsible assign) : PageModel
{
    public IReadOnlyList<ResponsibleSummary> People { get; private set; } = [];

    public ResponsibleSummary? From { get; private set; }

    public PersonSearch Search { get; private set; } = new("Riassegna", []);

    /// <summary>How many instruments the last operation has moved.</summary>
    public int? Done { get; private set; }

    public async Task OnGetAsync([FromQuery] int? da, [FromQuery] string? persona, [FromQuery] int? fatti, CancellationToken cancellationToken)
    {
        save.EnsureAllowed();
        Done = fatti;
        await LoadAsync(da, cancellationToken);
        Search = await Search.RunAsync(search, persona, cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(int da, string? sid, CancellationToken cancellationToken)
    {
        string problem;
        try
        {
            return RedirectToPage(new { fatti = await assign.AllAsync(da, sid ?? "", cancellationToken) });
        }
        catch (BusinessRuleException error)
        {
            problem = error.Message;
        }
        catch (DirectoryUnavailableException)
        {
            problem = PersonSearch.Unavailable;
        }

        await LoadAsync(da, cancellationToken);
        Search = Search with { Problem = problem };
        return Page();
    }

    private async Task LoadAsync(int? from, CancellationToken cancellationToken)
    {
        People = await assignments.ResponsibleAsync(cancellationToken);
        From = People.FirstOrDefault(p => p.PersonId == from);
        Search = From is null
            ? Search with { Hidden = [] }
            : Search with
            {
                // One click moves everything: the button says how much.
                Action = $"Passa {Display.Count(From.Instruments, "strumento", "strumenti")}",
                Hidden = [("da", From.PersonId.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            };
    }
}
