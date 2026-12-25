using System.Globalization;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web;

/// <summary>The filters of the list, also used by the schedule (FR-030). They live in the address of the page.</summary>
/// <param name="Filter">Values chosen.</param>
/// <param name="Lists">Lists to choose from.</param>
/// <param name="People">Everybody who answers for something.</param>
/// <param name="WithStatus">The schedule has no status to choose: it is what it shows.</param>
/// <param name="Path">Page of the form.</param>
public sealed record InstrumentFilterForm(
    InstrumentFilter Filter, IReadOnlyList<(string Name, string Label, IReadOnlyList<LookupItem> Options, IReadOnlyList<int> Selected)> Lists,
    IReadOnlyList<ResponsibleSummary> People, bool WithStatus, string Path)
{
    /// <summary>What the page shows besides the filters, such as the month or the order: filtering again keeps it.</summary>
    public IReadOnlyList<(string Name, string? Value)> Kept { get; init; } = [];

    /// <summary>
    /// Each value in use with the address that takes only that one away. A list on the page shows one value, but an address may hold more.
    /// </summary>
    public IReadOnlyList<(string Label, string Address)> Active
    {
        get
        {
            var values = Values().ToList();
            return [.. values.Select((value, index) => (value.Label, AddressOf(values.Where((_, other) => other != index))))];
        }
    }

    private string AddressOf(IEnumerable<(string Label, string Name, string Value)> values) =>
        Path + QueryString.Create(Kept.Where(k => k.Value is not null).Select(k => KeyValuePair.Create(k.Name, k.Value)).Concat(values.Select(v => KeyValuePair.Create(v.Name, (string?)v.Value))));

    private IEnumerable<(string Label, string Name, string Value)> Values()
    {
        if (!string.IsNullOrWhiteSpace(Filter.Text))
        {
            yield return ($"Cerca: {Filter.Text}", "testo", Filter.Text);
        }

        foreach (var (name, label, options, selected) in Lists)
        {
            foreach (var id in selected)
            {
                yield return ($"{label}: {options.FirstOrDefault(o => o.Id == id)?.Name ?? Unknown(id)}", name, Text(id));
            }
        }

        foreach (var id in Filter.Responsible)
        {
            var name = id switch
            {
                InstrumentFilter.Nobody => "nessuno",
                InstrumentFilter.NobodyActive => "nessuno, o persona non più attiva",
                _ => People.FirstOrDefault(p => p.PersonId == id)?.Name ?? $"persona {Text(id)}, senza strumenti",
            };
            yield return ($"Responsabile: {name}", "responsabile", Text(id));
        }

        foreach (var status in WithStatus ? Filter.Statuses : [])
        {
            yield return ($"Stato: {Display.Label(status).ToLowerInvariant()}", "stato", status.ToString());
        }

        foreach (var condition in Filter.Conditions)
        {
            yield return ($"Condizione: {Display.Label(condition).ToLowerInvariant()}", "condizione", condition.ToString());
        }

        if (Filter.LateLoans)
        {
            yield return ("Prestito in ritardo", "ritardo", "true");
        }

        static string Text(int id) => id.ToString(CultureInfo.InvariantCulture);
        static string Unknown(int id) => $"voce {Text(id)}, non più in elenco";
    }
}

/// <summary>What the browser sends. The names are those of the address. A list left on "all" arrives as an empty value.</summary>
public sealed record InstrumentFilterQuery
{
    public string? Testo { get; init; }
    public IReadOnlyList<int?>? Tipo { get; init; }
    public IReadOnlyList<int?>? Reparto { get; init; }
    public IReadOnlyList<int?>? Ubicazione { get; init; }
    public IReadOnlyList<int?>? Responsabile { get; init; }
    public IReadOnlyList<InstrumentStatus?>? Stato { get; init; }
    public IReadOnlyList<InstrumentCondition?>? Condizione { get; init; }
    public bool Ritardo { get; init; }

    /// <summary>
    /// Far more than any page sends. Each value is shown with an address that repeats all the others, so the page grows with their square.
    /// </summary>
    private const int MaximumValues = 100;

    public static bool IsTooLong(InstrumentFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Types.Count + filter.Departments.Count + filter.Locations.Count + filter.Responsible.Count + filter.Statuses.Count + filter.Conditions.Count > MaximumValues;
    }

    public InstrumentFilter ToFilter() => new()
    {
        Text = Testo,
        Types = Chosen(Tipo),
        Departments = Chosen(Reparto),
        Locations = Chosen(Ubicazione),
        Responsible = Chosen(Responsabile),
        Statuses = Chosen(Stato),
        Conditions = Chosen(Condizione),
        LateLoans = Ritardo,
    };

    private static IReadOnlyList<T> Chosen<T>(IReadOnlyList<T?>? values)
        where T : struct => [.. (values ?? []).OfType<T>().Distinct()]; // Each repeated status would make SQL Server work out the rule once more.
}

public sealed class InstrumentFilters(ReadInstrumentChoices choices, ReadAssignments assignments)
{
    public async Task<InstrumentFilterForm> FormAsync(InstrumentFilter filter, bool withStatus, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var lists = await choices.ExecuteAsync(cancellationToken);
        return new InstrumentFilterForm(
            filter,
            [
                ("tipo", "Tipo", lists.Types, filter.Types), ("reparto", "Reparto", lists.Departments, filter.Departments),
                ("ubicazione", "Ubicazione", lists.Locations, filter.Locations),
            ],
            await assignments.ResponsibleAsync(cancellationToken), withStatus, path);
    }
}
