using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class InstrumentStore(InventoryDbContext db) : IInstrumentStore
{
    /// <summary>Days before the due date in which an instrument is "due soon". A setting from phase 3 (FR-062).</summary>
    public const int DueSoonDays = 30;

    private static readonly Expression<Func<InstrumentRow, CalibrationFacts>> Facts = r => r.Facts;
    private static readonly Expression<Func<InstrumentRow, DateOnly?>> Due = ParameterSwap.Compose(Facts, StatusRule.DueDate);

    public async Task<PageOf<InstrumentListItem>> SearchAsync(
        InstrumentFilter filter, InstrumentSort sort, bool descending, int page, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var status = ParameterSwap.Compose(Facts, StatusRule.Status(today, DueSoonDays));
        var query = Apply(db.WithFacts(), filter, status);
        var total = await query.CountAsync(cancellationToken);
        var number = Math.Clamp(page, 1, Math.Max(1, (total + SearchInstruments.PageSize - 1) / SearchInstruments.PageSize));
        var items = await Order(query, sort, descending, status)
            .Skip((number - 1) * SearchInstruments.PageSize).Take(SearchInstruments.PageSize)
            .Select(ToListItem(status)).ToListAsync(cancellationToken);
        return new PageOf<InstrumentListItem>(items, total, number, SearchInstruments.PageSize);
    }

    public async Task<IReadOnlyDictionary<InstrumentStatus, int>> CountByStatusAsync(DateOnly today, CancellationToken cancellationToken) =>
        await db.WithFacts().GroupBy(ParameterSwap.Compose(Facts, StatusRule.Status(today, DueSoonDays)))
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

    public async Task<InstrumentDetails?> ReadAsync(int id, DateOnly today, CancellationToken cancellationToken)
    {
        var status = ParameterSwap.Compose(Facts, StatusRule.Status(today, DueSoonDays));
        var item = await db.WithFacts().Where(r => r.Instrument.Id == id).Select(ToListItem(status)).SingleOrDefaultAsync(cancellationToken);
        if (item is null)
        {
            return null;
        }

        var instrument = await db.Instruments.SingleAsync(i => i.Id == id, cancellationToken);
        var changes = await db.ConditionChanges.Where(c => c.InstrumentId == id).OrderByDescending(c => c.Id)
            .Select(c => new ConditionChange(c.From, c.To, c.Reason, c.ChangedBy, c.ChangedAt)).ToListAsync(cancellationToken);
        return new InstrumentDetails(item, instrument, changes);
    }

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

    private static IQueryable<InstrumentRow> Apply(
        IQueryable<InstrumentRow> query, InstrumentFilter filter, Expression<Func<InstrumentRow, InstrumentStatus>> status)
    {
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            // A search in the middle of the text cannot use an index: accepted for this list and measured (DEC-007).
            var text = filter.Text.Trim();
            query = query.Where(r => r.Instrument.Code.Contains(text) || r.Instrument.Description.Contains(text)
                || (r.Instrument.Serial != null && r.Instrument.Serial.Contains(text)));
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

        if (filter.ResponsibleSid is not null)
        {
            query = query.Where(r => r.ResponsibleSid == filter.ResponsibleSid);
        }

        if (filter.Responsible.Count > 0)
        {
            var nobody = filter.Responsible.Contains(InstrumentFilter.Nobody);
            query = query.Where(r => (nobody && r.ResponsibleId == null) || (r.ResponsibleId != null && filter.Responsible.Contains(r.ResponsibleId.Value)));
        }

        if (filter.Statuses.Count > 0)
        {
            query = query.Where(ParameterSwap.Compose(status, s => filter.Statuses.Contains(s)));
        }

        return query;
    }

    private static IQueryable<InstrumentRow> Order(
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

    private static Expression<Func<InstrumentRow, InstrumentListItem>> ToListItem(Expression<Func<InstrumentRow, InstrumentStatus>> status)
    {
        Expression<Func<InstrumentRow, InstrumentStatus, DateOnly?, InstrumentListItem>> make = (r, s, d) => new InstrumentListItem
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
            Status = s,
            DueDate = d,
        };
        var row = make.Parameters[0];
        var body = ParameterSwap.In(make.Body, make.Parameters[1], ParameterSwap.In(status.Body, status.Parameters[0], row));
        body = ParameterSwap.In(body, make.Parameters[2], ParameterSwap.In(Due.Body, Due.Parameters[0], row));
        return Expression.Lambda<Func<InstrumentRow, InstrumentListItem>>(body, row);
    }
}

public sealed class LookupStore(InventoryDbContext db) : ILookupStore
{
    public async Task<IReadOnlyList<LookupItem>> ListAsync(LookupKind kind, CancellationToken cancellationToken) => kind switch
    {
        LookupKind.Type => await db.InstrumentTypes.OrderBy(t => t.Name)
            .Select(t => new LookupItem(t.Id, t.Name, t.IsActive, t.DefaultIntervalMonths, db.Instruments.Count(i => i.TypeId == t.Id))).ToListAsync(cancellationToken),
        LookupKind.Department => await db.Departments.OrderBy(d => d.Name)
            .Select(d => new LookupItem(d.Id, d.Name, d.IsActive, null, db.Instruments.Count(i => i.DepartmentId == d.Id))).ToListAsync(cancellationToken),
        _ => await db.Locations.OrderBy(l => l.Name)
            .Select(l => new LookupItem(l.Id, l.Name, l.IsActive, null, db.Instruments.Count(i => i.LocationId == l.Id))).ToListAsync(cancellationToken),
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
