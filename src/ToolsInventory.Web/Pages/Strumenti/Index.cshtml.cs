using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

/// <summary>The filters are in the address of the page: a view can be shared with a link (brief §9).</summary>
public sealed class IndexModel(SearchInstruments search, InstrumentFilters filters) : PageModel
{
    public InstrumentFilterForm Form { get; private set; } = null!;

    public InstrumentSort Sort { get; private set; } = InstrumentSort.Code;

    public bool Descending { get; private set; }

    public PageOf<InstrumentListItem> Result { get; private set; } = new([], 0, 1, 1);

    public async Task<IActionResult> OnGetAsync(
        [FromQuery(Name = "")] InstrumentFilterQuery query, InstrumentSort? ordine, bool inverso, int pagina, CancellationToken cancellationToken)
    {
        var filter = query.ToFilter();
        if (!ModelState.IsValid || InstrumentFilterQuery.IsTooLong(filter))
        {
            return BadRequest(); // A value outside the closed lists, or more of them than any page sends.
        }

        (Sort, Descending) = (ordine ?? InstrumentSort.Code, inverso);
        Result = await search.ExecuteAsync(filter, Sort, Descending, pagina, cancellationToken);
        Form = (await filters.FormAsync(filter, withStatus: true, "/strumenti", cancellationToken)) with
        {
            Kept = [("ordine", Sort == InstrumentSort.Code ? null : Sort.ToString()), ("inverso", Descending ? "true" : null)],
        };
        return Page();
    }

    public string? LinkTo(int page, InstrumentSort sort, bool descending) => Url.Page(null, new
    {
        testo = Form.Filter.Text,
        tipo = Form.Filter.Types,
        reparto = Form.Filter.Departments,
        ubicazione = Form.Filter.Locations,
        responsabile = Form.Filter.Responsible,
        stato = Form.Filter.Statuses,
        condizione = Form.Filter.Conditions,
        ritardo = Form.Filter.LateLoans ? "true" : null,
        ordine = sort == InstrumentSort.Code ? (InstrumentSort?)null : sort,
        inverso = descending ? "true" : null,
        pagina = page == 1 ? (int?)null : page,
    });
}
