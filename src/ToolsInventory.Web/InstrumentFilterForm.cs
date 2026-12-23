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

    public InstrumentFilter ToFilter() => new()
    {
        Text = Testo,
        Types = Chosen(Tipo),
        Departments = Chosen(Reparto),
        Locations = Chosen(Ubicazione),
        Responsible = Chosen(Responsabile),
        Statuses = Chosen(Stato),
        Conditions = Chosen(Condizione),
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
