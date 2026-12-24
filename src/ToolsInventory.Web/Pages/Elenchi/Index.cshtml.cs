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

    public string NewLabel => Kind switch
    {
        LookupKind.Type => "Nuovo tipo",
        LookupKind.Department => "Nuovo reparto",
        _ => "Nuova ubicazione",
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

    /// <summary>The values from which the open row started, to notice if somebody else has changed them.</summary>
    public LookupValues? Seen { get; private set; }

    public string? Problem { get; private set; }

    /// <summary>What is wrong in the open row, below its field: "name" or "interval".</summary>
    public IReadOnlyDictionary<string, string> RowErrors { get; private set; } = new Dictionary<string, string>();

    public bool Saved { get; private set; }

    /// <summary>The row that has just been saved: the page goes back there.</summary>
    public int? SavedRow { get; private set; }

    public async Task OnGetAsync(bool salvato, int? voce, int? modifica, CancellationToken cancellationToken)
    {
        Items = await list.ExecuteAsync(Kind, cancellationToken);
        Editing = Items.FirstOrDefault(i => i.Id == modifica);
        Seen = Editing is null ? null : Values(Editing);
        SavedRow = salvato && Editing is null ? Items.FirstOrDefault(i => i.Id == voce)?.Id : null;
        Saved = salvato && SavedRow is null;
    }

    /// <summary>Without an identifier it is a new item, always active.</summary>
    public async Task<IActionResult> OnPostAsync(
        int? id, string? name, int? interval, bool active, string? wasName, int? wasInterval, bool wasActive, CancellationToken cancellationToken)
    {
        var changedMeanwhile = false;
        Seen = wasName is null ? null : new LookupValues(wasName, wasInterval, wasActive);
        try
        {
            if (!ModelState.IsValid)
            {
                // Otherwise a number that cannot be read would erase the interval, or add a new item.
                const string Unreadable = "Uno dei valori non è valido: usa solo numeri interi per i mesi.";
                throw id is null ? new BusinessRuleException(Unreadable) : new InvalidFieldsException(new Dictionary<string, string> { [nameof(interval)] = Unreadable });
            }

            await save.ExecuteAsync(Kind, id, name, active, interval, Seen, cancellationToken);
            return RedirectToPage(new { salvato = true, voce = id });
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
        }
        catch (InvalidFieldsException error)
        {
            (Problem, RowErrors) = id is null ? (error.Problems.Values.First(), RowErrors) : (null, error.Problems);
        }
        catch (ConcurrentChangeException)
        {
            changedMeanwhile = true;
        }

        ModelState.Clear();
        (NewName, NewInterval) = id is null ? (name, interval) : (null, null);
        Items = await list.ExecuteAsync(Kind, cancellationToken);
        if (Items.FirstOrDefault(i => i.Id == id) is { } stored)
        {
            // The row stays open with what has been typed: nothing has to be written again.
            Editing = stored with { Name = name ?? "", DefaultIntervalMonths = interval, IsActive = active };
            if (changedMeanwhile)
            {
                // From now on the row starts from the present values: saving again is a conscious choice.
                Seen = Values(stored);
                RowErrors = new Dictionary<string, string> { [nameof(name)] = $"Qualcun altro ha appena cambiato questa voce: ora è {Describe(stored)}. Se salvi di nuovo, vale ciò che è scritto qui." };
            }
        }

        return Page();
    }

    private static LookupValues Values(LookupItem item) => new(item.Name, item.DefaultIntervalMonths, item.IsActive);

    private string Describe(LookupItem item) =>
        $"\"{item.Name}\"" + (Kind != LookupKind.Type ? "" : item.DefaultIntervalMonths is { } months ? $", {Display.Count(months, "mese", "mesi")}" : ", senza intervallo")
        + (item.IsActive ? ", utilizzabile" : ", non utilizzabile");
}
