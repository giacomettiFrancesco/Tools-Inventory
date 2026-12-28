using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

/// <summary>The filters are in the address of the page: a view can be shared with a link (brief §9).</summary>
public sealed class IndexModel(SearchInstruments search, ReadSearchText read, InstrumentFilters filters) : PageModel
{
    public InstrumentFilterForm Form { get; private set; } = null!;

    public InstrumentSort Sort { get; private set; } = InstrumentSort.Code;

    public bool Descending { get; private set; }

    /// <summary>With words to look for, the best come first. Otherwise the codes in order.</summary>
    private InstrumentSort _usual = InstrumentSort.Code;

    /// <summary>What has been understood of the text.</summary>
    public SearchReading Reading { get; private set; } = new();

    public PageOf<InstrumentListItem> Result { get; private set; } = new([], 0, 1, 1);

    public async Task<IActionResult> OnGetAsync(
        [FromQuery(Name = "")] InstrumentFilterQuery query, InstrumentSort? ordine, bool inverso, int pagina, CancellationToken cancellationToken)
    {
        var filter = query.ToFilter();
        if (!ModelState.IsValid || InstrumentFilterQuery.IsTooLong(filter))
        {
            return BadRequest(); // A value outside the closed lists, or more of them than any page sends.
        }

        Reading = await read.ExecuteAsync(filter.Text, cancellationToken);
        _usual = Reading.Scores is null ? InstrumentSort.Code : InstrumentSort.Relevance;
        (Sort, Descending) = (ordine ?? _usual, inverso && ordine is not null);
        if (Sort == InstrumentSort.Relevance)
        {
            Sort = _usual;
        }
        Result = await search.ExecuteAsync(filter, Sort, Descending, pagina, cancellationToken);
        Form = (await filters.FormAsync(filter, withStatus: true, "/strumenti", cancellationToken)) with
        {
            Kept = [("ordine", Sort == _usual ? null : Sort.ToString()), ("inverso", Descending ? "true" : null)],
        };
        return Page();
    }

    public string? LinkTo(int page, InstrumentSort sort, bool descending) => LinkTo(page, sort, descending, Form.Filter.Text);

    /// <summary>The same page with other words.</summary>
    public string? LinkTo(string text) => LinkTo(1, _usual, false, text);

    private string? LinkTo(int page, InstrumentSort sort, bool descending, string? text) => Url.Page(null, new
    {
        testo = text,
        tipo = Form.Filter.Types,
        reparto = Form.Filter.Departments,
        ubicazione = Form.Filter.Locations,
        responsabile = Form.Filter.Responsible,
        stato = Form.Filter.Statuses,
        condizione = Form.Filter.Conditions,
        ritardo = Form.Filter.LateLoans ? "true" : null,
        ordine = sort == _usual && !descending ? (InstrumentSort?)null : sort,
        inverso = descending ? "true" : null,
        pagina = page == 1 ? (int?)null : page,
    });
}
