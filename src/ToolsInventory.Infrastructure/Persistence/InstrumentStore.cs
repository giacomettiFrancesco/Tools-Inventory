using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure.Mail;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class InstrumentStore(InventoryDbContext db) : IInstrumentStore
{
    private static readonly Expression<Func<InstrumentRow, DateOnly?>> Due = InstrumentQueries.DueDate;
    private readonly InstrumentTexts _texts = new(db);

    public Task<SearchReading> ReadTextAsync(string text, CancellationToken cancellationToken) => _texts.ReadAsync(text, cancellationToken);

    public async Task<PageOf<InstrumentListItem>> SearchAsync(
        InstrumentFilter filter, InstrumentSort sort, bool descending, int page, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.ResponsibleSid is { } sid)
        {
            // First who, then what: filtering by SID, SQL Server would work out the last calibration of every instrument.
            var person = await db.People.Where(p => p.Sid == sid).Select(p => (int?)p.Id).SingleOrDefaultAsync(cancellationToken);
            if (person is null)
            {
                return new PageOf<InstrumentListItem>([], 0, 1, SearchInstruments.PageSize);
            }

            filter = filter with { ResponsibleSid = null, Responsible = [person.Value] };
        }

        var window = await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken);
        var status = ParameterSwap.Compose(InstrumentQueries.Facts, StatusRule.Status(today, window));
        var reading = await ReadingAsync(filter, cancellationToken);
        var query = Apply(db.WithFacts(), filter, reading, today, status);
        if (sort == InstrumentSort.Relevance && reading?.Scores is { } scores)
        {
            return await BestAsync(query, scores, page, today, window, cancellationToken);
        }

        var total = await query.CountAsync(cancellationToken);
        var number = Math.Clamp(page, 1, Math.Max(1, (total + SearchInstruments.PageSize - 1) / SearchInstruments.PageSize));
        var items = await Order(query, sort, descending, status)
            .Skip((number - 1) * SearchInstruments.PageSize).Take(SearchInstruments.PageSize)
            .Select(InstrumentQueries.WithStatus(today, window, ListItem)).ToListAsync(cancellationToken);
        return new PageOf<InstrumentListItem>(items, total, number, SearchInstruments.PageSize);
    }

    /// <summary>How well a text fits is known here and not to SQL Server, which only says which of those instruments pass the other filters.</summary>
    private static async Task<PageOf<InstrumentListItem>> BestAsync(
        IQueryable<InstrumentRow> query, IReadOnlyDictionary<int, int> scores, int page, DateOnly today, int window, CancellationToken cancellationToken)
    {
        var all = (await query.Select(r => new { r.Instrument.Id, r.Instrument.Code }).ToListAsync(cancellationToken))
            .OrderByDescending(i => scores[i.Id]).ThenBy(i => i.Code, StringComparer.OrdinalIgnoreCase).Select(i => i.Id).ToList();
        var number = Math.Clamp(page, 1, Math.Max(1, (all.Count + SearchInstruments.PageSize - 1) / SearchInstruments.PageSize));
        int[] shown = [.. all.Skip((number - 1) * SearchInstruments.PageSize).Take(SearchInstruments.PageSize)];
        var items = await query.Where(r => shown.Contains(r.Instrument.Id)).Select(InstrumentQueries.WithStatus(today, window, ListItem)).ToDictionaryAsync(i => i.Id, cancellationToken);
        return new PageOf<InstrumentListItem>([.. shown.Where(items.ContainsKey).Select(id => items[id])], all.Count, number, SearchInstruments.PageSize);
    }

    private async Task<SearchReading?> ReadingAsync(InstrumentFilter filter, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(filter.Text) ? null : await _texts.ReadAsync(filter.Text, cancellationToken);

    public async Task<IReadOnlyDictionary<InstrumentStatus, int>> CountByStatusAsync(InstrumentFilter filter, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var status = await StatusAsync(today, cancellationToken);
        return await Apply(db.WithFacts(), filter, await ReadingAsync(filter, cancellationToken), today, status).GroupBy(status)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
    }

    public async Task<IReadOnlyList<DepartmentCount>> CountByDepartmentAsync(DateOnly today, CancellationToken cancellationToken) =>
        await db.WithFacts()
            .Select(InstrumentQueries.WithStatus(
                today, await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken), (r, status, due) => new { r.Instrument.DepartmentId, r.DepartmentName, Status = status }))
            .GroupBy(i => new { i.DepartmentId, i.DepartmentName, i.Status }).Select(g => new DepartmentCount(g.Key.DepartmentId, g.Key.DepartmentName, g.Key.Status, g.Count())).ToListAsync(cancellationToken);

    public Task<int> CountLateLoansAsync(DateOnly today, CancellationToken cancellationToken) => db.Instruments.CountAsync(Loan.Late(today), cancellationToken);

    public async Task<IReadOnlyList<(int TypeId, string Code)>> ListCodesAsync(CancellationToken cancellationToken) =>
        [.. (await db.Instruments.Select(i => new { i.TypeId, i.Code }).ToListAsync(cancellationToken)).Select(i => (i.TypeId, i.Code))];

    public async Task<IReadOnlyList<MonthCount>> CountByMonthAsync(InstrumentFilter filter, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // The month as a single number, so there is one value to group by.
        var month = ParameterSwap.Compose(Due, d => (d!.Value.Year * 12) + d.Value.Month - 1);
        var months = await Apply(db.WithFacts(), filter, await ReadingAsync(filter, cancellationToken), today, await StatusAsync(today, cancellationToken))
            .Where(ParameterSwap.Compose(Due, d => d != null)).GroupBy(month)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        return [.. months.OrderBy(m => m.Key).Select(m => new MonthCount(new DateOnly(m.Key / 12, (m.Key % 12) + 1, 1), m.Count))];
    }

    private async Task<Expression<Func<InstrumentRow, InstrumentStatus>>> StatusAsync(DateOnly today, CancellationToken cancellationToken) =>
        ParameterSwap.Compose(InstrumentQueries.Facts, StatusRule.Status(today, await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken)));

    public async Task<InstrumentDetails?> ReadAsync(int id, DateOnly today, CancellationToken cancellationToken)
    {
        var window = await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken);
        var item = await db.WithFacts().Where(r => r.Instrument.Id == id)
            .Select(InstrumentQueries.WithStatus(today, window, ListItem)).SingleOrDefaultAsync(cancellationToken);
        if (item is null)
        {
            return null;
        }

        var instrument = await db.Instruments.SingleAsync(i => i.Id == id, cancellationToken);
        var changes = await db.ConditionChanges.Where(c => c.InstrumentId == id).OrderByDescending(c => c.Id)
            .Select(c => new ConditionChange(c.From, c.To, c.Since, c.Reason, c.ChangedBy, c.ChangedAt)).ToListAsync(cancellationToken);
        return new InstrumentDetails(item, instrument, changes);
    }

    public Task<int?> FindAsync(string code, CancellationToken cancellationToken) =>
        db.Instruments.Where(i => i.Code == code).Select(i => (int?)i.Id).SingleOrDefaultAsync(cancellationToken);

    public int Add(Instrument instrument) => db.Instruments.Add(instrument).Entity.Id;

    public async Task<Instrument?> LoadAsync(int id, byte[]? expectedVersion, CancellationToken cancellationToken)
    {
        var instrument = await db.Instruments.AsTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
        if (instrument is not null && expectedVersion is not null)
        {
            // The version the user has seen, not the one just read: this is what reveals the change of somebody else.
            db.Entry(instrument).Property(i => i.RowVersion).OriginalValue = expectedVersion;
        }

        return instrument;
    }

    public void Add(InstrumentConditionChange change) => db.ConditionChanges.Add(change);

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    private static IQueryable<InstrumentRow> Apply(
        IQueryable<InstrumentRow> query, InstrumentFilter filter, SearchReading? reading, DateOnly today, Expression<Func<InstrumentRow, InstrumentStatus>> status)
    {
        if (reading is not null)
        {
            query = query.Search(reading, today, status);
        }

        if (filter.Types.Count > 0)
        {
            query = query.Where(r => filter.Types.Contains(r.Instrument.TypeId));
        }

        if (filter.Departments.Count > 0)
        {
            query = query.Where(r => filter.Departments.Contains(r.Instrument.DepartmentId));
        }

        if (filter.Locations.Count > 0)
        {
            query = query.Where(r => filter.Locations.Contains(r.Instrument.LocationId));
        }

        if (filter.Responsible.Count > 0)
        {
            var nobody = filter.Responsible.Contains(InstrumentFilter.Nobody);
            var nobodyActive = filter.Responsible.Contains(InstrumentFilter.NobodyActive);
            query = query.Where(r => (nobody && r.ResponsibleId == null) || (nobodyActive && (r.ResponsibleId == null || r.ResponsibleState != AccountState.Enabled))
                || (r.ResponsibleId != null && filter.Responsible.Contains(r.ResponsibleId.Value)));
        }

        if (filter.Statuses.Count > 0)
        {
            query = query.Where(ParameterSwap.Compose(status, s => filter.Statuses.Contains(s)));
        }

        if (filter.Conditions.Count > 0)
        {
            query = query.Where(r => filter.Conditions.Contains(r.Instrument.Condition));
        }

        if (filter.LateLoans)
        {
            query = query.Where(ParameterSwap.Compose((InstrumentRow r) => r.Instrument, Loan.Late(today)));
        }

        if (filter.DueFrom is { } from)
        {
            query = query.Where(ParameterSwap.Compose(Due, d => d >= from));
        }

        if (filter.DueTo is { } to)
        {
            query = query.Where(ParameterSwap.Compose(Due, d => d <= to));
        }

        return query;
    }

    internal static IQueryable<InstrumentRow> Order(
        IQueryable<InstrumentRow> query, InstrumentSort sort, bool descending, Expression<Func<InstrumentRow, InstrumentStatus>> status)
    {
        var ordered = sort switch
        {
            InstrumentSort.Description => By(r => r.Instrument.Description),
            InstrumentSort.Type => By(r => r.TypeName),
            InstrumentSort.Department => By(r => r.DepartmentName),
            InstrumentSort.Location => By(r => r.LocationName),
            InstrumentSort.Status => By(status),
            InstrumentSort.Responsible => descending
                ? query.OrderBy(r => r.ResponsibleName == null).ThenByDescending(r => r.ResponsibleName)
                : query.OrderBy(r => r.ResponsibleName == null).ThenBy(r => r.ResponsibleName),
            // The statuses that need nothing come first in the enumeration: here they go last.
            InstrumentSort.Urgency => query.OrderBy(ParameterSwap.Compose(status, x => x < InstrumentStatus.NotSuitable)).ThenBy(status).ThenBy(Due),
            // Without a due date they go last in both directions: there is nothing to look at.
            InstrumentSort.DueDate => descending
                ? query.OrderBy(ParameterSwap.Compose(Due, d => d == null)).ThenByDescending(Due)
                : query.OrderBy(ParameterSwap.Compose(Due, d => d == null)).ThenBy(Due),
            _ => By(r => r.Instrument.Code),
        };
        // The code is unique: pages never repeat or skip a row.
        return ordered.ThenBy(r => r.Instrument.Code);

        IOrderedQueryable<InstrumentRow> By<T>(Expression<Func<InstrumentRow, T>> key) => descending ? query.OrderByDescending(key) : query.OrderBy(key);
    }

    private static readonly Expression<Func<InstrumentRow, InstrumentStatus, DateOnly?, InstrumentListItem>> ListItem = (r, status, due) => new InstrumentListItem
    {
        Id = r.Instrument.Id,
        Code = r.Instrument.Code,
        Description = r.Instrument.Description,
        Serial = r.Instrument.Serial,
        Type = r.TypeName,
        Department = r.DepartmentName,
        Location = r.LocationName,
        ResponsibleId = r.ResponsibleId,
        Responsible = r.ResponsibleName,
        ResponsibleState = r.ResponsibleState,
        Status = status,
        Condition = r.Instrument.Condition,
        ConditionSince = r.Instrument.ConditionSince,
        LoanTo = r.LoanTo,
        LoanReturn = r.LoanReturn,
        DueDate = due,
    };
}

public sealed class LookupStore(InventoryDbContext db) : ILookupStore
{
    public async Task<IReadOnlyList<LookupItem>> ListAsync(LookupKind kind, bool withUses, CancellationToken cancellationToken) => kind switch
    {
        LookupKind.Type => await db.InstrumentTypes.OrderBy(t => t.Name)
            .Select(t => new LookupItem(t.Id, t.Name, t.IsActive, t.DefaultIntervalMonths, withUses ? db.Instruments.Count(i => i.TypeId == t.Id) : 0)).ToListAsync(cancellationToken),
        LookupKind.Department => await db.Departments.OrderBy(d => d.Name)
            .Select(d => new LookupItem(d.Id, d.Name, d.IsActive, null, withUses ? db.Instruments.Count(i => i.DepartmentId == d.Id) : 0)).ToListAsync(cancellationToken),
        _ => await db.Locations.OrderBy(l => l.Name)
            .Select(l => new LookupItem(l.Id, l.Name, l.IsActive, null, withUses ? db.Instruments.Count(i => i.LocationId == l.Id) : 0)).ToListAsync(cancellationToken),
    };

    public void Add(LookupKind kind, string name, int? defaultIntervalMonths)
    {
        _ = kind switch
        {
            LookupKind.Type => (object)db.InstrumentTypes.Add(new InstrumentType { Name = name, DefaultIntervalMonths = defaultIntervalMonths }),
            LookupKind.Department => db.Departments.Add(new Department { Name = name }),
            _ => db.Locations.Add(new Location { Name = name }),
        };
    }

    public async Task<bool> UpdateAsync(LookupKind kind, int id, string name, bool isActive, int? defaultIntervalMonths, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case LookupKind.Type when await db.InstrumentTypes.AsTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is { } type:
                (type.Name, type.IsActive, type.DefaultIntervalMonths) = (name, isActive, defaultIntervalMonths);
                return true;
            case LookupKind.Department when await db.Departments.AsTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken) is { } department:
                (department.Name, department.IsActive) = (name, isActive);
                return true;
            case LookupKind.Location when await db.Locations.AsTracking().SingleOrDefaultAsync(l => l.Id == id, cancellationToken) is { } location:
                (location.Name, location.IsActive) = (name, isActive);
                return true;
            default:
                return false;
        }
    }
}
