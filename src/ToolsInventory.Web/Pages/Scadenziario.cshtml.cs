using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages;

/// <summary>The names are those of the address.</summary>
public enum ScheduleView
{
    /// <summary>Expired and due soon together, or every status when a month is chosen.</summary>
    Tutti,
    Scaduti,
    InScadenza,
}

public sealed class ScadenziarioModel(ReadSchedule schedule, SearchInstruments search, ReadSearchText read, InstrumentFilters filters, IClock clock) : PageModel
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public InstrumentFilterForm Form { get; private set; } = null!;

    public DueSchedule Schedule { get; private set; } = new(0, 0, []);

    public ScheduleView View { get; private set; }

    /// <summary>First day of the chosen month.</summary>
    public DateOnly? Month { get; private set; }

    /// <summary>First day of the month in which we are.</summary>
    public DateOnly CurrentMonth { get; } = clock.Today.AddDays(1 - clock.Today.Day);

    public PageOf<InstrumentListItem> Result { get; private set; } = new([], 0, 1, 1);

    /// <summary>What has been understood of the text.</summary>
    public SearchReading Reading { get; private set; } = new();

    /// <summary>The list as it is shown, with the due date first.</summary>
    public ExportDefinition Export { get; private set; } = new();

    public string Heading => Month is { } month ? $"Scadenze di {Name(month)}" : View switch
    {
        ScheduleView.Scaduti => "Scaduti",
        ScheduleView.InScadenza => "In scadenza",
        _ => "Scaduti e in scadenza",
    };

    public async Task<IActionResult> OnGetAsync(
        [FromQuery(Name = "")] InstrumentFilterQuery query, ScheduleView vista, string? mese, int pagina, CancellationToken cancellationToken)
    {
        DateOnly month = default;
        if (!ModelState.IsValid || (mese is not null && (!DateOnly.TryParseExact(mese, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out month) || month.Year is < 1900 or > 2300)))
        {
            return BadRequest();
        }

        var filter = query.ToFilter() with { Statuses = [] };
        if (InstrumentFilterQuery.IsTooLong(filter))
        {
            return BadRequest();
        }

        (View, Month) = (vista, mese is null ? null : month);
        Reading = await read.ExecuteAsync(filter.Text, cancellationToken);
        Schedule = await schedule.ExecuteAsync(filter, cancellationToken);
        var shown = Month is { } first
            ? filter with { Statuses = ReadSchedule.WithDueDate, DueFrom = first, DueTo = first.AddMonths(1).AddDays(-1) }
            : filter with
            {
                Statuses = View switch
                {
                    ScheduleView.Scaduti => [InstrumentStatus.Expired],
                    ScheduleView.InScadenza => [InstrumentStatus.DueSoon],
                    _ => [InstrumentStatus.Expired, InstrumentStatus.DueSoon],
                },
            };
        Result = await search.ExecuteAsync(shown, InstrumentSort.DueDate, false, pagina, cancellationToken);
        Export = ExportDefinition.From($"Scadenziario: {Heading.ToLowerInvariant()}", shown, InstrumentSort.DueDate, false, clock.Today) with
        {
            Columns = [FieldCatalog.DueDate, FieldCatalog.Status, .. FieldCatalog.DefaultColumns.Where(c => c is not (FieldCatalog.DueDate or FieldCatalog.Status))],
        };
        Form = (await filters.FormAsync(filter, withStatus: false, "/scadenziario", cancellationToken)) with
        {
            Kept = [("vista", View == ScheduleView.Tutti ? null : View.ToString()), ("mese", Month?.ToString("yyyy-MM", CultureInfo.InvariantCulture))],
        };
        return Page();
    }

    public string? LinkTo(ScheduleView view, DateOnly? month, int page) => LinkTo(view, month, page, Form.Filter.Text);

    /// <summary>The same page with other words.</summary>
    public string? LinkTo(string text) => LinkTo(View, Month, 1, text);

    private string? LinkTo(ScheduleView view, DateOnly? month, int page, string? text) => Url.Page(null, new
    {
        testo = text,
        tipo = Form.Filter.Types,
        reparto = Form.Filter.Departments,
        ubicazione = Form.Filter.Locations,
        responsabile = Form.Filter.Responsible,
        condizione = Form.Filter.Conditions,
        ritardo = Form.Filter.LateLoans ? "true" : null,
        vista = view == ScheduleView.Tutti ? (ScheduleView?)null : view,
        mese = month?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        pagina = page == 1 ? (int?)null : page,
    });

    public static string Name(DateOnly month) => month.ToString("MMMM yyyy", Italian);

    public static string ShortName(int month) => Italian.DateTimeFormat.GetAbbreviatedMonthName(month);
}
