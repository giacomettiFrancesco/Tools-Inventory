using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

/// <summary>The filters are in the address of the page: a view can be shared with a link (brief §9).</summary>
public sealed class IndexModel(SearchInstruments search, ReadInstrumentChoices choices, ReadAssignments assignments) : PageModel
{
    public InstrumentFilter Filter { get; private set; } = new();

    public InstrumentSort Sort { get; private set; } = InstrumentSort.Code;

    public bool Descending { get; private set; }

    public PageOf<InstrumentListItem> Result { get; private set; } = new([], 0, 1, 1);

    public IReadOnlyList<ResponsibleSummary> People { get; private set; } = [];

    public IReadOnlyList<(string Name, string Label, IReadOnlyList<LookupItem> Options, IReadOnlyList<int> Selected)> Lists { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(
        string? testo, int[] tipo, int[] reparto, int[] ubicazione, int[] responsabile, InstrumentStatus[] stato, InstrumentSort? ordine, bool inverso, int pagina,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest(); // A value outside the closed lists.
        }

        Filter = new InstrumentFilter { Text = testo, Types = tipo, Departments = reparto, Locations = ubicazione, Responsible = responsabile, Statuses = stato };
        (Sort, Descending) = (ordine ?? InstrumentSort.Code, inverso);
        Result = await search.ExecuteAsync(Filter, Sort, Descending, pagina, cancellationToken);
        People = await assignments.ResponsibleAsync(cancellationToken);
        var lists = await choices.ExecuteAsync(cancellationToken);
        Lists =
        [
            ("tipo", "Tipo", lists.Types, Filter.Types), ("reparto", "Reparto", lists.Departments, Filter.Departments),
            ("ubicazione", "Ubicazione", lists.Locations, Filter.Locations),
        ];
        return Page();
    }

    public string? LinkTo(int page, InstrumentSort sort, bool descending) => Url.Page(null, new
    {
        testo = Filter.Text,
        tipo = Filter.Types,
        reparto = Filter.Departments,
        ubicazione = Filter.Locations,
        responsabile = Filter.Responsible,
        stato = Filter.Statuses,
        ordine = sort == InstrumentSort.Code ? (InstrumentSort?)null : sort,
        inverso = descending ? "true" : null,
        pagina = page == 1 ? (int?)null : page,
    });
}
