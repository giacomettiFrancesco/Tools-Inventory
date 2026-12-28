using System.Globalization;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Application.Instruments;

/// <summary>Columns by which the list can be ordered: a closed list (SEC-05).</summary>
public enum InstrumentSort
{
    Code = 1,
    Description,
    Type,
    Department,
    Location,
    DueDate,
    Status,
    Responsible,

    /// <summary>Not a column: first what needs somebody to act, last what is no longer in use.</summary>
    Urgency,

    /// <summary>Not a column: first what fits best the text that is searched.</summary>
    Relevance,
}

public static class InstrumentSorts
{
    /// <summary>Those that a person chooses.</summary>
    public static IReadOnlyList<InstrumentSort> Columns { get; } = [.. Enum.GetValues<InstrumentSort>().Where(IsColumn)];

    public static bool IsColumn(this InstrumentSort sort) => Enum.IsDefined(sort) && sort is not (InstrumentSort.Urgency or InstrumentSort.Relevance);
}

/// <summary>Conditions of the list. Different fields are combined with "and", values of the same field with "or".</summary>
public sealed record InstrumentFilter
{
    /// <summary>As people write it: see <see cref="TextSearch"/>.</summary>
    public string? Text { get; init; }
    public IReadOnlyList<int> Types { get; init; } = [];
    public IReadOnlyList<int> Departments { get; init; } = [];
    public IReadOnlyList<int> Locations { get; init; } = [];
    public IReadOnlyList<InstrumentStatus> Statuses { get; init; } = [];
    public IReadOnlyList<InstrumentCondition> Conditions { get; init; } = [];

    /// <summary>Only what is on loan and should already be back.</summary>
    public bool LateLoans { get; init; }

    /// <summary>People by identifier; <see cref="Nobody"/> means without a responsible.</summary>
    public IReadOnlyList<int> Responsible { get; init; } = [];

    /// <summary>Only the instruments of the person with this SID (FR-013).</summary>
    public string? ResponsibleSid { get; init; }

    /// <summary>First and last due date.</summary>
    public DateOnly? DueFrom { get; init; }
    public DateOnly? DueTo { get; init; }

    public const int Nobody = 0;

    /// <summary>Nobody, or somebody whose account does not work any more.</summary>
    public const int NobodyActive = -1;
}

public sealed record InstrumentListItem
{
    public required int Id { get; init; }
    public required string Code { get; init; }
    public required string Description { get; init; }
    public required string? Serial { get; init; }
    public required string Type { get; init; }
    public required string Department { get; init; }
    public required string Location { get; init; }
    public required int? ResponsibleId { get; init; }
    public required string? Responsible { get; init; }
    public required AccountState? ResponsibleState { get; init; }
    public required InstrumentStatus Status { get; init; }
    public required InstrumentCondition Condition { get; init; }
    public required DateOnly? ConditionSince { get; init; }

    /// <summary>To whom it is lent and when it should be back. Null when it is not on loan.</summary>
    public required string? LoanTo { get; init; }
    public required DateOnly? LoanReturn { get; init; }
    public required DateOnly? DueDate { get; init; }
}

public sealed record ConditionChange(InstrumentCondition From, InstrumentCondition To, DateOnly Since, string Reason, string ChangedBy, DateTime ChangedAt);

/// <param name="Item">What the list shows.</param>
/// <param name="Instrument">Every field.</param>
/// <param name="ConditionChanges">From the most recent.</param>
public sealed record InstrumentDetails(InstrumentListItem Item, Instrument Instrument, IReadOnlyList<ConditionChange> ConditionChanges);

/// <summary>The fields of the form, as typed.</summary>
public sealed record InstrumentInput
{
    public string? Code { get; init; }
    public string? Description { get; init; }
    public int? TypeId { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
    public string? Serial { get; init; }
    public string? Range { get; init; }
    public string? Resolution { get; init; }
    public int? DepartmentId { get; init; }
    public int? LocationId { get; init; }
    public bool SubjectToCalibration { get; init; } = true;

    /// <summary>Empty for a new instrument means "the one of its type".</summary>
    public int? IntervalMonths { get; init; }
    public DateOnly? FirstDueDate { get; init; }
    public string? Notes { get; init; }

    /// <summary>Who answers for it, as written. Empty for nobody.</summary>
    public string? Responsible { get; init; }

    /// <summary>The person chosen among those offered. Empty when the name was only written.</summary>
    public string? ResponsibleSid { get; init; }

    /// <summary>The name that was there when the form was opened: when it is still the same, nobody has asked for a change.</summary>
    public string? ResponsibleSeen { get; init; }

    public static InstrumentInput From(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return new InstrumentInput
        {
            Code = instrument.Code,
            Description = instrument.Description,
            TypeId = instrument.TypeId,
            Manufacturer = instrument.Manufacturer,
            Model = instrument.Model,
            Serial = instrument.Serial,
            Range = instrument.Range,
            Resolution = instrument.Resolution,
            DepartmentId = instrument.DepartmentId,
            LocationId = instrument.LocationId,
            SubjectToCalibration = instrument.SubjectToCalibration,
            IntervalMonths = instrument.IntervalMonths,
            FirstDueDate = instrument.FirstDueDate,
            Notes = instrument.Notes,
        };
    }
}

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface IInstrumentStore
{
    Task<PageOf<InstrumentListItem>> SearchAsync(
        InstrumentFilter filter, InstrumentSort sort, bool descending, int page, DateOnly today, CancellationToken cancellationToken);

    /// <summary>What has been understood of a text. Asking again for the same one costs nothing.</summary>
    Task<SearchReading> ReadTextAsync(string text, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<InstrumentStatus, int>> CountByStatusAsync(InstrumentFilter filter, DateOnly today, CancellationToken cancellationToken);

    /// <summary>Every instrument, counted by department and status.</summary>
    Task<IReadOnlyList<DepartmentCount>> CountByDepartmentAsync(DateOnly today, CancellationToken cancellationToken);

    Task<int> CountLateLoansAsync(DateOnly today, CancellationToken cancellationToken);

    /// <summary>The code of every instrument, with its type.</summary>
    Task<IReadOnlyList<(int TypeId, string Code)>> ListCodesAsync(CancellationToken cancellationToken);

    /// <summary>How many due dates in each month, among the instruments of the filter.</summary>
    Task<IReadOnlyList<MonthCount>> CountByMonthAsync(InstrumentFilter filter, DateOnly today, CancellationToken cancellationToken);

    Task<InstrumentDetails?> ReadAsync(int id, DateOnly today, CancellationToken cancellationToken);

    /// <summary>The instrument with exactly this code, or null.</summary>
    Task<int?> FindAsync(string code, CancellationToken cancellationToken);

    /// <summary>Returns the identifier of the new instrument.</summary>
    int Add(Instrument instrument);

    /// <summary>The instrument to modify, or null. With a version, the save fails if somebody else has changed it since.</summary>
    Task<Instrument?> LoadAsync(int id, byte[]? expectedVersion, CancellationToken cancellationToken);

    void Add(InstrumentConditionChange change);

    /// <summary>Saves what has been changed so far: from here on the status is the new one.</summary>
    Task SaveAsync(CancellationToken cancellationToken);
}

public sealed class SearchInstruments(ICaller caller, IInstrumentStore store, IClock clock)
{
    public const int PageSize = 50;

    public Task<PageOf<InstrumentListItem>> ExecuteAsync(
        InstrumentFilter filter, InstrumentSort sort, bool descending, int page, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.SearchAsync(filter, Enum.IsDefined(sort) ? sort : InstrumentSort.Code, descending, Math.Max(1, page), clock.Today, cancellationToken);
    }
}

/// <summary>To say on the page what has been understood of the text, and what has been corrected.</summary>
public sealed class ReadSearchText(ICaller caller, IInstrumentStore store)
{
    public async Task<SearchReading> ExecuteAsync(string? text, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return string.IsNullOrWhiteSpace(text) ? new SearchReading() : await store.ReadTextAsync(text, cancellationToken);
    }
}

public sealed class OpenInstrument(ICaller caller, IInstrumentStore store, IClock clock)
{
    public Task<InstrumentDetails?> ExecuteAsync(int id, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return store.ReadAsync(id, clock.Today, cancellationToken);
    }
}

/// <summary>Who has the instrument in their hands types its code, or reads it with a scanner (FR-001).</summary>
public sealed class FindInstrument(ICaller caller, IInstrumentStore store)
{
    /// <returns>The instrument with this code, also written in haste if there is only one ("cal7" for CAL-007). Null for anything else.</returns>
    public async Task<int?> ExecuteAsync(string? code, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return code?.Trim() is { Length: > 0 and <= Instrument.CodeMaximumLength } written
            ? await store.FindAsync(written, cancellationToken) ?? (await store.ReadTextAsync(written, cancellationToken)).OnlyCode
            : null;
    }
}

public sealed record DepartmentCount(int DepartmentId, string Department, InstrumentStatus Status, int Count);

/// <summary>Some instruments, counted by status.</summary>
public sealed record StatusTotals(IReadOnlyDictionary<InstrumentStatus, int> ByStatus)
{
    public int Total => ByStatus.Values.Sum();

    public int this[InstrumentStatus status] => ByStatus.GetValueOrDefault(status);
}

/// <param name="All">The whole company.</param>
/// <param name="Departments">By name. Those without instruments are not there.</param>
/// <param name="LateLoans">On loan, and they should already be back.</param>
public sealed record InstrumentSummary(StatusTotals All, IReadOnlyList<(int Id, string Name, StatusTotals Counts)> Departments, int LateLoans);

/// <summary>How the instruments of the whole company are, for the home page (brief §9).</summary>
public sealed class SummariseInstruments(ICaller caller, IInstrumentStore store, IClock clock)
{
    /// <summary>The statuses that say whether an instrument can be used. The others are counted only in the total.</summary>
    public static readonly IReadOnlyList<InstrumentStatus> Shown =
        [InstrumentStatus.Valid, InstrumentStatus.DueSoon, InstrumentStatus.Expired, InstrumentStatus.NotSuitable, InstrumentStatus.ToBeCalibrated];

    public async Task<InstrumentSummary> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        var counts = await store.CountByDepartmentAsync(clock.Today, cancellationToken);
        return new InstrumentSummary(
            Totals(counts),
            [.. counts.GroupBy(c => (c.DepartmentId, c.Department)).OrderBy(d => d.Key.Department, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => (d.Key.DepartmentId, d.Key.Department, Totals(d)))],
            await store.CountLateLoansAsync(clock.Today, cancellationToken));

        static StatusTotals Totals(IEnumerable<DepartmentCount> counts) => new(counts.GroupBy(c => c.Status).ToDictionary(s => s.Key, s => s.Sum(c => c.Count)));
    }
}

/// <param name="Month">First day of the month.</param>
/// <param name="Count">Instruments with a due date in it.</param>
public sealed record MonthCount(DateOnly Month, int Count);

public sealed record DueSchedule(int Expired, int DueSoon, IReadOnlyList<MonthCount> Months);

/// <summary>What is due and when, with the same filters as the list (FR-030).</summary>
public sealed class ReadSchedule(ICaller caller, IInstrumentStore store, IClock clock)
{
    /// <summary>The statuses that have a due date to respect. The others are not used, or need something else first.</summary>
    public static readonly IReadOnlyList<InstrumentStatus> WithDueDate = [InstrumentStatus.Expired, InstrumentStatus.DueSoon, InstrumentStatus.Valid];

    public async Task<DueSchedule> ExecuteAsync(InstrumentFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        caller.Demand(Operation.ViewInstruments);
        var relevant = filter with { Statuses = WithDueDate, DueFrom = null, DueTo = null };
        var counts = await store.CountByStatusAsync(relevant, clock.Today, cancellationToken);
        return new DueSchedule(
            counts.GetValueOrDefault(InstrumentStatus.Expired), counts.GetValueOrDefault(InstrumentStatus.DueSoon),
            await store.CountByMonthAsync(relevant, clock.Today, cancellationToken));
    }
}

/// <summary>The most urgent instruments of whoever is connected, and how many they are in all (FR-013).</summary>
public sealed class ListOwnInstruments(ICaller caller, IInstrumentStore store, IClock clock)
{
    public const int Shown = 5;

    public async Task<PageOf<InstrumentListItem>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewOwnInstruments);
        // Without a SID the filter would be empty, and an empty filter means everything.
        if (caller.Sid.Length == 0)
        {
            return new PageOf<InstrumentListItem>([], 0, 1, SearchInstruments.PageSize);
        }

        var page = await store.SearchAsync(new InstrumentFilter { ResponsibleSid = caller.Sid }, InstrumentSort.Urgency, false, 1, clock.Today, cancellationToken);
        return page with { Items = [.. page.Items.Take(Shown)] };
    }
}

/// <summary>The lists for filters and forms.</summary>
public sealed record InstrumentChoices(IReadOnlyList<LookupItem> Types, IReadOnlyList<LookupItem> Departments, IReadOnlyList<LookupItem> Locations);

public sealed class ReadInstrumentChoices(ICaller caller, ILookupStore lookups)
{
    public async Task<InstrumentChoices> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return new InstrumentChoices(
            await lookups.ListAsync(LookupKind.Type, withUses: false, cancellationToken),
            await lookups.ListAsync(LookupKind.Department, withUses: false, cancellationToken),
            await lookups.ListAsync(LookupKind.Location, withUses: false, cancellationToken));
    }
}

/// <summary>The last code used for each type, for who has to find the next one.</summary>
public sealed class SuggestCodes(ICaller caller, IInstrumentStore store)
{
    public async Task<IReadOnlyDictionary<int, string>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        return (await store.ListCodesAsync(cancellationToken)).GroupBy(i => i.TypeId)
            .Select(type => (type.Key, Last: LastOf(type.Select(i => i.Code)))).Where(t => t.Last is not null).ToDictionary(t => t.Key, t => t.Last!);
    }

    /// <returns>The highest number among the codes that begin like most of them. Null when they follow no order.</returns>
    public static string? LastOf(IEnumerable<string> codes)
    {
        var numbered = codes.Select(code => (Code: code, Start: code.TrimEnd([.. "0123456789"]))).Where(c => c.Start.Length < c.Code.Length)
            .GroupBy(c => c.Start, c => c.Code, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        // By number, and not by text: 9 comes before 10. A code has at most 50 digits, more than any number type holds.
        return numbered?.OrderBy(code => code[numbered.Key.Length..].TrimStart('0').Length).ThenBy(code => code[numbered.Key.Length..].TrimStart('0'), StringComparer.Ordinal).Last();
    }
}

/// <summary>Creates an instrument, or modifies one (FR-002).</summary>
public sealed class SaveInstrument(
    ICaller caller, IUnitOfWork unitOfWork, IInstrumentStore store, ILookupStore lookups, IPeopleStore people, IPeopleDirectory directory, NotSuitableNotice notice, IClock clock, TimeProvider time)
{
    /// <summary>For the pages that show the form.</summary>
    public void EnsureAllowed() => caller.Demand(Operation.ManageInstruments);

    public async Task<int> CreateAsync(InstrumentInput input, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var valid = await ValidateAsync(input, null, cancellationToken);
        var responsible = await FindResponsibleAsync(input, cancellationToken);
        var id = 0;
        await RunAsync(valid.Code!, null, async token =>
        {
            id = store.Add(new Instrument
            {
                Code = valid.Code!,
                Description = valid.Description!,
                Manufacturer = valid.Manufacturer,
                Model = valid.Model,
                Serial = valid.Serial,
                Range = valid.Range,
                Resolution = valid.Resolution,
                Notes = valid.Notes,
                TypeId = valid.TypeId!.Value,
                DepartmentId = valid.DepartmentId!.Value,
                LocationId = valid.LocationId!.Value,
                SubjectToCalibration = valid.SubjectToCalibration,
                IntervalMonths = valid.IntervalMonths,
                FirstDueDate = valid.FirstDueDate,
                Condition = InstrumentCondition.InUse,
            });
            if (responsible is not null)
            {
                await store.SaveAsync(token);
                await AssignAsync(id, responsible, token);
            }
        }, cancellationToken);
        return id;
    }

    /// <param name="id">Instrument to modify.</param>
    /// <param name="input">New values.</param>
    /// <param name="version">Version shown to the user: if it has changed meanwhile nothing is saved.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task UpdateAsync(int id, InstrumentInput input, byte[] version, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        // The same name as before: the directory is not even asked. It may be down, or the person may have left, and the rest is saved.
        var changes = IsResponsibleChanged(input);
        var responsible = changes ? await FindResponsibleAsync(input, cancellationToken) : null;
        await RunAsync(input.Code, id, async token =>
        {
            var instrument = await store.LoadAsync(id, version, token) ?? throw new BusinessRuleException("Lo strumento non esiste.");
            var valid = await ValidateAsync(input, instrument, token);
            // An instrument that was not subject to calibration may have a bad one: now it counts.
            await notice.AroundAsync(id, () => ChangeAsync(instrument, valid, token), token);
            if (changes)
            {
                var now = (await store.ReadAsync(id, clock.Today, token))?.Item.Responsible;
                if (now != Clean(input.ResponsibleSeen))
                {
                    throw Refused($"Nel frattempo qualcun altro ha cambiato il responsabile: ora è {now ?? "nessuno"}. Riapri la scheda e controlla.");
                }

                await AssignAsync(id, responsible, token);
            }
        }, cancellationToken);

        Task ChangeAsync(Instrument instrument, InstrumentInput valid, CancellationToken token)
        {
            instrument.Code = valid.Code!;
            instrument.Description = valid.Description!;
            instrument.Manufacturer = valid.Manufacturer;
            instrument.Model = valid.Model;
            instrument.Serial = valid.Serial;
            instrument.Range = valid.Range;
            instrument.Resolution = valid.Resolution;
            instrument.Notes = valid.Notes;
            instrument.TypeId = valid.TypeId!.Value;
            instrument.DepartmentId = valid.DepartmentId!.Value;
            instrument.LocationId = valid.LocationId!.Value;
            instrument.SubjectToCalibration = valid.SubjectToCalibration;
            instrument.IntervalMonths = valid.IntervalMonths;
            instrument.FirstDueDate = valid.FirstDueDate;
            return store.SaveAsync(token);
        }
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool IsResponsibleChanged(InstrumentInput input) => !string.IsNullOrEmpty(input.ResponsibleSid) || Clean(input.Responsible) != Clean(input.ResponsibleSeen);

    private static InvalidFieldsException Refused(string problem, IReadOnlyList<DirectoryPerson>? choices = null) =>
        new(new Dictionary<string, string> { [nameof(InstrumentInput.Responsible)] = problem }) { People = choices ?? [] };

    /// <summary>Before the unit of work: a slow directory must not hold locks. Null for nobody.</summary>
    private async Task<DirectoryPerson?> FindResponsibleAsync(InstrumentInput input, CancellationToken cancellationToken)
    {
        if (Clean(input.Responsible) is not { } name)
        {
            return null;
        }

        try
        {
            if (!string.IsNullOrEmpty(input.ResponsibleSid))
            {
                // Asked again to the directory: what comes from the browser is only an identifier.
                return await directory.FindBySidAsync(input.ResponsibleSid, cancellationToken) is { Enabled: true } person ? person
                    : throw Refused("Questa persona non esiste più in Active Directory o il suo account è disabilitato.");
            }

            if (name.Length < DirectorySearch.MinimumLength)
            {
                throw Refused($"Scrivi almeno {DirectorySearch.MinimumLength} caratteri del nome.");
            }

            var found = await directory.SearchAsync(name, cancellationToken);
            var same = found.Where(p => string.Equals(p.DisplayName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            return found.Count == 0 ? throw Refused("Nessuna persona con questo nome. Controlla come è scritto, oppure lascia vuoto.")
                : same is [var only] ? only
                : found is [var one] ? one
                : throw Refused("Più persone corrispondono: scegli quella giusta.", same.Count > 0 ? same : found);
        }
        catch (DirectoryUnavailableException)
        {
            throw Refused(Clean(input.ResponsibleSeen) is { } before
                ? $"Active Directory non risponde. Rimetti {before} e salva il resto: lo cambierai più tardi."
                : "Active Directory non risponde. Lascia vuoto e salva il resto: lo aggiungerai più tardi.");
        }
    }

    private async Task AssignAsync(int id, DirectoryPerson? person, CancellationToken cancellationToken)
    {
        int? personId = person is null ? null : await people.KeepAsync(person, cancellationToken);
        await people.AssignAsync([id], personId, person?.DisplayName, caller.Name, time.GetUtcNow().UtcDateTime, cancellationToken);
    }

    /// <param name="code">Code that is being saved.</param>
    /// <param name="own">The instrument, when it exists already.</param>
    /// <param name="work">What to do.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task RunAsync(string? code, int? own, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.RunAsync(Operation.ManageInstruments, work, cancellationToken);
        }
        catch (DuplicateValueException)
        {
            // Null only if the other one has just changed its code.
            var other = await store.FindAsync(code!.Trim(), cancellationToken) is { } id ? await store.ReadAsync(id, clock.Today, cancellationToken) : null;
            if (own is not null && other?.Item.Id == own)
            {
                throw Refused("Qualcun altro ha appena cambiato il responsabile. Riapri la scheda e controlla.");
            }

            throw new InvalidFieldsException(new Dictionary<string, string>
            {
                [nameof(InstrumentInput.Code)] = other is null
                    // Or somebody else was keeping the same person in the same moment: the second time it goes through, or says what is wrong.
                    ? "Un altro salvataggio è arrivato nello stesso momento e non è stato salvato nulla. Premi di nuovo Salva."
                    : $"Codice già usato da \"{other.Item.Description}\"{(other.Item.Condition == InstrumentCondition.Retired ? ", dismesso. I codici non si riutilizzano." : ".")}",
            })
            { SameCode = other?.Item.Id };
        }
    }

    private async Task<InstrumentInput> ValidateAsync(InstrumentInput input, Instrument? existing, CancellationToken cancellationToken)
    {
        var problems = new Dictionary<string, string>();
        var type = await ChooseAsync(LookupKind.Type, input.TypeId, existing?.TypeId, nameof(input.TypeId));
        await ChooseAsync(LookupKind.Department, input.DepartmentId, existing?.DepartmentId, nameof(input.DepartmentId));
        await ChooseAsync(LookupKind.Location, input.LocationId, existing?.LocationId, nameof(input.LocationId));

        // The interval of the type is only a suggestion for new instruments (FR-004).
        var interval = !input.SubjectToCalibration ? null : input.IntervalMonths ?? (existing is null ? type?.DefaultIntervalMonths : null);
        if (input.SubjectToCalibration && interval is null)
        {
            problems[nameof(input.IntervalMonths)] = "Obbligatorio per uno strumento soggetto a taratura" + (existing is not null ? "."
                : type is null ? ": scrivilo, oppure scegli un tipo che ne ha già uno."
                : ": il tipo scelto non ne ha uno predefinito.");
        }
        else if (interval is < Instrument.MinimumInterval or > Instrument.MaximumInterval)
        {
            problems[nameof(input.IntervalMonths)] = $"Da {Instrument.MinimumInterval} a {Instrument.MaximumInterval} mesi.";
        }

        if (input.SubjectToCalibration && input.FirstDueDate is { Year: < 1970 or > 2200 })
        {
            problems[nameof(input.FirstDueDate)] = "Controlla l'anno.";
        }

        var result = input with
        {
            Code = Text(input.Code, nameof(input.Code), Instrument.CodeMaximumLength, required: true),
            Description = Text(input.Description, nameof(input.Description), Instrument.DescriptionMaximumLength, required: true),
            Manufacturer = Text(input.Manufacturer, nameof(input.Manufacturer), Instrument.NameMaximumLength),
            Model = Text(input.Model, nameof(input.Model), Instrument.NameMaximumLength),
            Serial = Text(input.Serial, nameof(input.Serial), Instrument.NameMaximumLength),
            Range = Text(input.Range, nameof(input.Range), Instrument.DescriptionMaximumLength),
            Resolution = Text(input.Resolution, nameof(input.Resolution), Instrument.NameMaximumLength),
            Notes = Text(input.Notes, nameof(input.Notes), Instrument.NotesMaximumLength),
            IntervalMonths = interval,
            FirstDueDate = input.SubjectToCalibration ? input.FirstDueDate : null,
        };
        return problems.Count == 0 ? result : throw new InvalidFieldsException(problems);

        string? Text(string? value, string field, int maximum, bool required = false)
        {
            var clean = string.IsNullOrWhiteSpace(value) ? null : value.ReplaceLineEndings("\n").Trim();
            if (clean is null && required)
            {
                problems[field] = "Obbligatorio.";
            }
            else if (clean?.Length > maximum)
            {
                problems[field] = $"Al massimo {maximum} caratteri.";
            }
            else if (field != nameof(input.Notes) && clean?.Any(char.IsControl) == true)
            {
                problems[field] = "Una riga sola, senza a capo.";
            }

            return clean;
        }

        async Task<LookupItem?> ChooseAsync(LookupKind kind, int? id, int? current, string field)
        {
            // An item no longer active stays valid only for the instrument that already has it.
            var item = id is null ? null : (await lookups.ListAsync(kind, withUses: false, cancellationToken)).FirstOrDefault(i => i.Id == id && (i.IsActive || i.Id == current));
            if (item is null)
            {
                problems[field] = "Scegli una voce dell'elenco.";
            }

            return item;
        }
    }
}

/// <param name="To">To whom.</param>
/// <param name="Return">When it should be back. Null when nobody knows.</param>
public sealed record LoanTerms(string? To, DateOnly? Return);

/// <summary>In use, on loan, retired...: always with a reason and a date. An instrument is never deleted (FR-003).</summary>
public sealed class ChangeCondition(ICaller caller, IUnitOfWork unitOfWork, IInstrumentStore store, NotSuitableNotice notice, IClock clock, TimeProvider time)
{
    public const int ReasonMaximumLength = Instrument.ConditionNoteMaximumLength;
    private static readonly DateOnly Oldest = new(1970, 1, 1);

    /// <param name="id">Instrument.</param>
    /// <param name="to">New condition.</param>
    /// <param name="since">Since when, also in the past. Null means today.</param>
    /// <param name="reason">Reason, or note. A loan has its reason in the borrower: there it may be missing.</param>
    /// <param name="loan">Only counts for a loan.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(int id, InstrumentCondition to, DateOnly? since, string? reason, LoanTerms? loan, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var clean = reason?.Trim() ?? "";
        if (clean.Length > ReasonMaximumLength || (clean.Length == 0 && to != InstrumentCondition.OnLoan))
        {
            throw new BusinessRuleException($"Il motivo è obbligatorio e non può superare {ReasonMaximumLength} caratteri.");
        }

        if (!Enum.IsDefined(to))
        {
            throw new BusinessRuleException("Scegli una condizione dell'elenco.");
        }

        var day = since ?? clock.Today;
        if (day > clock.Today || day < Oldest)
        {
            throw new BusinessRuleException(day > clock.Today ? "La data non può essere futura." : "Controlla l'anno.");
        }

        var (borrower, back) = to == InstrumentCondition.OnLoan ? Check(loan, day) : (null, null);
        // The history only has words: the borrower and the return become part of them, and stay when the instrument is back.
        var (note, history) = to == InstrumentCondition.OnLoan ? (clean.Length == 0 ? null : clean, Labels.Loan(borrower, back, clean)) : (clean, clean);
        if (history.Length > ReasonMaximumLength)
        {
            throw new BusinessRuleException($"La nota è troppo lunga: per questo prestito non può superare {ReasonMaximumLength - (history.Length - clean.Length)} caratteri.");
        }

        await unitOfWork.RunAsync(
            Operation.ManageInstruments,
            async token =>
            {
                var instrument = await store.LoadAsync(id, null, token) ?? throw new BusinessRuleException("Lo strumento non esiste.");
                // A loan can pass to somebody else, or be extended: the same condition again, with another note.
                if (instrument.Condition == to && !to.IsAway())
                {
                    throw new BusinessRuleException("Lo strumento è già in questa condizione.");
                }

                if (instrument.Condition != to && day < instrument.ConditionSince)
                {
                    throw new BusinessRuleException($"La data non può essere prima di quella della condizione attuale, {instrument.ConditionSince.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}. Se è quella a essere sbagliata, prima aggiornala.");
                }

                if ((instrument.Condition, instrument.ConditionSince, instrument.ConditionNote, instrument.LoanTo, instrument.LoanReturn) == (to, day, note, borrower, back))
                {
                    throw new BusinessRuleException("Questa condizione è già registrata, con gli stessi dati.");
                }

                store.Add(new InstrumentConditionChange
                {
                    InstrumentId = id,
                    From = instrument.Condition,
                    To = to,
                    Since = day,
                    Reason = history,
                    ChangedBy = caller.Name,
                    ChangedAt = time.GetUtcNow().UtcDateTime,
                });
                // Back in use after a bad calibration: it is now that somebody could use it.
                await notice.AroundAsync(
                    id,
                    () =>
                    {
                        (instrument.Condition, instrument.ConditionSince, instrument.ConditionNote) = (to, day, note);
                        (instrument.LoanTo, instrument.LoanReturn) = (borrower, back);
                        return store.SaveAsync(token);
                    },
                    token);
            },
            cancellationToken);
    }

    private (string Borrower, DateOnly? Return) Check(LoanTerms? loan, DateOnly since)
    {
        var borrower = loan?.To?.Trim() ?? "";
        if (borrower.Length is 0 or > Loan.BorrowerMaximumLength || borrower.Any(char.IsControl))
        {
            throw new BusinessRuleException($"Per un prestito scrivi a chi, con al massimo {Loan.BorrowerMaximumLength} caratteri.");
        }

        // Before today is fine: it may be written down when it is already late.
        return loan?.Return is { } back && (back < since || back > clock.Today.AddYears(Loan.MaximumYears))
            ? throw new BusinessRuleException(back < since ? "Il rientro non può essere prima dell'inizio del prestito." : "Controlla l'anno del rientro.")
            : (borrower, loan?.Return);
    }
}
