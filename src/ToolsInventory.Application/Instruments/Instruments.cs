using System.Globalization;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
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
}

/// <summary>Conditions of the list. Different fields are combined with "and", values of the same field with "or".</summary>
public sealed record InstrumentFilter
{
    /// <summary>Words, or parts of them, in any order: each one must be in one of the texts that describe the instrument.</summary>
    public string? Text { get; init; }
    public IReadOnlyList<int> Types { get; init; } = [];
    public IReadOnlyList<int> Departments { get; init; } = [];
    public IReadOnlyList<int> Locations { get; init; } = [];
    public IReadOnlyList<InstrumentStatus> Statuses { get; init; } = [];
    public IReadOnlyList<InstrumentCondition> Conditions { get; init; } = [];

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

    Task<IReadOnlyDictionary<InstrumentStatus, int>> CountByStatusAsync(InstrumentFilter filter, DateOnly today, CancellationToken cancellationToken);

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
    /// <returns>The instrument with exactly this code, null for anything else.</returns>
    public async Task<int?> ExecuteAsync(string? code, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return code?.Trim() is { Length: > 0 and <= Instrument.CodeMaximumLength } exact ? await store.FindAsync(exact, cancellationToken) : null;
    }
}

public sealed record StatusCount(InstrumentStatus Status, int Count);

/// <summary>The statuses that need somebody to act, for the home page (brief §9).</summary>
public sealed class CountInstrumentsToFix(ICaller caller, IInstrumentStore store, IClock clock)
{
    private static readonly InstrumentStatus[] Shown =
        [InstrumentStatus.Expired, InstrumentStatus.DueSoon, InstrumentStatus.NotSuitable, InstrumentStatus.ToBeCalibrated];

    public async Task<IReadOnlyList<StatusCount>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        var counts = await store.CountByStatusAsync(new InstrumentFilter(), clock.Today, cancellationToken);
        return [.. Shown.Select(s => new StatusCount(s, counts.GetValueOrDefault(s)))];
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

/// <summary>The instruments of whoever is connected, most urgent first (FR-013).</summary>
public sealed class ListOwnInstruments(ICaller caller, IInstrumentStore store, IClock clock)
{
    public Task<PageOf<InstrumentListItem>> ExecuteAsync(int page, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewOwnInstruments);
        // Without a SID the filter would be empty, and an empty filter means everything.
        return caller.Sid.Length == 0
            ? Task.FromResult(new PageOf<InstrumentListItem>([], 0, 1, SearchInstruments.PageSize))
            : store.SearchAsync(new InstrumentFilter { ResponsibleSid = caller.Sid }, InstrumentSort.Urgency, false, Math.Max(1, page), clock.Today, cancellationToken);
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

/// <summary>Creates an instrument, or modifies one (FR-002).</summary>
public sealed class SaveInstrument(ICaller caller, IUnitOfWork unitOfWork, IInstrumentStore store, ILookupStore lookups, NotSuitableNotice notice)
{
    private const string Duplicate = "Questo codice è già usato, anche da uno strumento dismesso. I codici non si riutilizzano.";

    /// <summary>For the pages that show the form.</summary>
    public void EnsureAllowed() => caller.Demand(Operation.ManageInstruments);

    public async Task<int> CreateAsync(InstrumentInput input, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var valid = await ValidateAsync(input, null, cancellationToken);
        var id = 0;
        await RunAsync(_ =>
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
            return Task.CompletedTask;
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
        await RunAsync(async token =>
        {
            var instrument = await store.LoadAsync(id, version, token) ?? throw new BusinessRuleException("Lo strumento non esiste.");
            var valid = await ValidateAsync(input, instrument, token);
            // An instrument that was not subject to calibration may have a bad one: now it counts.
            await notice.AroundAsync(id, () => ChangeAsync(instrument, valid, token), token);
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

    private async Task RunAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.RunAsync(Operation.ManageInstruments, work, cancellationToken);
        }
        catch (DuplicateValueException)
        {
            throw new InvalidFieldsException(new Dictionary<string, string> { [nameof(InstrumentInput.Code)] = Duplicate });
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
            problems[nameof(input.IntervalMonths)] = "Obbligatorio per uno strumento soggetto a taratura: il tipo scelto non ne ha uno predefinito.";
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

/// <summary>In use, on loan, retired...: always with a reason and a date. An instrument is never deleted (FR-003).</summary>
public sealed class ChangeCondition(ICaller caller, IUnitOfWork unitOfWork, IInstrumentStore store, NotSuitableNotice notice, IClock clock, TimeProvider time)
{
    public const int ReasonMaximumLength = Instrument.ConditionNoteMaximumLength;
    private static readonly DateOnly Oldest = new(1970, 1, 1);

    /// <param name="id">Instrument.</param>
    /// <param name="to">New condition.</param>
    /// <param name="since">Since when, also in the past. Null means today.</param>
    /// <param name="reason">Reason, or note.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(int id, InstrumentCondition to, DateOnly? since, string? reason, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var clean = reason?.Trim() ?? "";
        if (clean.Length is 0 or > ReasonMaximumLength)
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

                if ((instrument.Condition, instrument.ConditionSince, instrument.ConditionNote) == (to, day, clean))
                {
                    throw new BusinessRuleException("Questa condizione è già registrata, con la stessa data e la stessa nota.");
                }

                store.Add(new InstrumentConditionChange
                {
                    InstrumentId = id,
                    From = instrument.Condition,
                    To = to,
                    Since = day,
                    Reason = clean,
                    ChangedBy = caller.Name,
                    ChangedAt = time.GetUtcNow().UtcDateTime,
                });
                // Back in use after a bad calibration: it is now that somebody could use it.
                await notice.AroundAsync(
                    id,
                    () =>
                    {
                        (instrument.Condition, instrument.ConditionSince, instrument.ConditionNote) = (to, day, clean);
                        return store.SaveAsync(token);
                    },
                    token);
            },
            cancellationToken);
    }
}
