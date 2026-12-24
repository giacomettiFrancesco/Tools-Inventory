using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web.Pages.Elenchi;

public sealed class IndexModel(ListLookups list, SaveLookup save) : PageModel
{
    [FromRoute(Name = "kind")]
    public string Path { get; set; } = "";

    public LookupKind Kind => Path switch
    {
        "tipi" => LookupKind.Type,
        "reparti" => LookupKind.Department,
        _ => LookupKind.Location,
    };

    public string Title => Kind switch
    {
        LookupKind.Type => "Tipi di strumento",
        LookupKind.Department => "Reparti",
        _ => "Ubicazioni",
    };

    /// <summary>Name of this list among the filters of the instruments.</summary>
    public string FilterName => Kind switch
    {
        LookupKind.Type => "tipo",
        LookupKind.Department => "reparto",
        _ => "ubicazione",
    };

    public IReadOnlyList<LookupItem> Items { get; private set; } = [];

    /// <summary>The only row open for changes, with what has been typed. Null when nothing is being changed.</summary>
    public LookupItem? Editing { get; private set; }

    public string? NewName { get; private set; }

    public int? NewInterval { get; private set; }

    public string? Problem { get; private set; }

    public bool Saved { get; private set; }

    public async Task OnGetAsync(bool salvato, int? modifica, CancellationToken cancellationToken)
    {
        (Saved, Items) = (salvato, await list.ExecuteAsync(Kind, cancellationToken));
        Editing = Items.FirstOrDefault(i => i.Id == modifica);
    }

    /// <summary>Without an identifier it is a new item, always active.</summary>
    public async Task<IActionResult> OnPostAsync(int? id, string? name, int? interval, bool active, CancellationToken cancellationToken)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                // Otherwise a number that cannot be read would erase the interval, or add a new item.
                throw new BusinessRuleException("Uno dei valori non è valido: usa solo numeri interi per i mesi.");
            }

            await save.ExecuteAsync(Kind, id, name, active, interval, cancellationToken);
            return RedirectToPage(new { salvato = true });
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            (NewName, NewInterval) = id is null ? (name, interval) : (null, null);
            Items = await list.ExecuteAsync(Kind, cancellationToken);
            // The row stays open with what has been typed: nothing has to be written again.
            Editing = Items.FirstOrDefault(i => i.Id == id) is { } item ? item with { Name = name ?? "", DefaultIntervalMonths = interval, IsActive = active } : null;
            return Page();
        }
    }
}
