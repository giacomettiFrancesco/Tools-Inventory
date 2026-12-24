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

    /// <summary>Who will receive them: what is left is to confirm.</summary>
    public DirectoryPerson? To { get; private set; }

    /// <summary>How many instruments the last operation has moved, from whom and to whom.</summary>
    public (int Count, string From, ResponsibleSummary To)? Done { get; private set; }

    public async Task OnGetAsync(
        [FromQuery] int? da, [FromQuery] string? a, [FromQuery] string? persona, [FromQuery] int? fatti, [FromQuery] int? prima, [FromQuery] int? nuovo, CancellationToken cancellationToken)
    {
        save.EnsureAllowed();
        await LoadAsync(da, cancellationToken);
        // Who had them has none left, and is no longer in the list.
        Done = fatti is { } count && prima is { } before && People.FirstOrDefault(p => p.PersonId == nuovo) is { } now && await assignments.NameAsync(before, cancellationToken) is { } name
            ? (count, name, now)
            : null;
        if (From is not null && a is not null)
        {
            await ChooseAsync(a, cancellationToken);
            return;
        }

        Search = await Search.RunAsync(search, persona, cancellationToken);
    }

    private async Task ChooseAsync(string sid, CancellationToken cancellationToken)
    {
        try
        {
            To = sid == From!.Sid ? null : await search.OneAsync(sid, cancellationToken);
            if (To is null)
            {
                Search = Search with { Problem = sid == From.Sid ? "La persona di partenza e quella di arrivo sono la stessa." : "Questa persona non esiste più in Active Directory o il suo account è disabilitato." };
            }
        }
        catch (DirectoryUnavailableException)
        {
            Search = Search with { Problem = PersonSearch.Unavailable };
        }
    }

    public async Task<IActionResult> OnPostAsync(int da, string? sid, int? attesi, CancellationToken cancellationToken)
    {
        string problem;
        try
        {
            var (count, personId) = await assign.AllAsync(da, sid ?? "", attesi ?? 0, cancellationToken); // Without the confirmation nothing moves.
            return RedirectToPage(new { fatti = count, prima = da, nuovo = personId });
        }
        catch (BusinessRuleException error)
        {
            problem = error.Message;
        }
        catch (DirectoryUnavailableException)
        {
            problem = PersonSearch.Unavailable;
        }

        // The confirmation again, with the number of now: who has been chosen stays chosen.
        await LoadAsync(da, cancellationToken);
        if (From is not null && sid is not null)
        {
            await ChooseAsync(sid, cancellationToken);
        }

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
                Action = "Scegli",
                IsOnlyChoice = true,
                Except = From.Sid,
                Hidden = [("da", From.PersonId.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            };
    }
}
