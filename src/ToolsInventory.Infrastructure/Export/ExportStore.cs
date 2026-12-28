using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Export;

public sealed class ExportStore(InventoryDbContext db) : IExportStore
{
    public const int PageSize = 25;
    private readonly InstrumentTexts _texts = new(db);

    private static readonly Expression<Func<InstrumentRow, InstrumentStatus, DateOnly?, ExportRow>> Row = (r, status, due) => new ExportRow
    {
        Id = r.Instrument.Id,
        Code = r.Instrument.Code,
        Description = r.Instrument.Description,
        Type = r.TypeName,
        Manufacturer = r.Instrument.Manufacturer,
        Model = r.Instrument.Model,
        Serial = r.Instrument.Serial,
        Range = r.Instrument.Range,
        Resolution = r.Instrument.Resolution,
        Department = r.DepartmentName,
        Location = r.LocationName,
        Responsible = r.ResponsibleName,
        Status = status,
        Condition = r.Instrument.Condition,
        ConditionSince = r.Instrument.ConditionSince,
        ConditionNote = r.Instrument.ConditionNote,
        LoanTo = r.LoanTo,
        LoanReturn = r.LoanReturn,
        SubjectToCalibration = r.Instrument.SubjectToCalibration,
        IntervalMonths = r.Instrument.IntervalMonths,
        FirstDueDate = r.Instrument.FirstDueDate,
        DueDate = due,
        LastCalibration = r.Facts.LastDate,
        LastInTolerance = r.LastInTolerance,
        LastSuitable = r.Facts.LastSuitable,
        Notes = r.Instrument.Notes,
    };

    public async Task<int> CountAsync(IReadOnlyList<FilterCondition> conditions, DateOnly today, CancellationToken cancellationToken) =>
        await (await ApplyAsync(conditions, today, await StatusAsync(today, cancellationToken), cancellationToken)).CountAsync(cancellationToken);

    public async Task<PageOf<ExportRow>> PreviewAsync(ExportDefinition definition, int page, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var total = await CountAsync(definition.Conditions, today, cancellationToken);
        var number = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var items = await (await QueryAsync(definition, null, today, cancellationToken)).Skip((number - 1) * PageSize).Take(PageSize).ToListAsync(cancellationToken);
        return new PageOf<ExportRow>(items, total, number, PageSize);
    }

    public async Task<IReadOnlyList<ExportRow>> ReadAsync(
        ExportDefinition definition, IReadOnlyCollection<int>? only, int maximum, DateOnly today, CancellationToken cancellationToken) =>
        await (await QueryAsync(definition, only, today, cancellationToken)).Take(maximum).ToListAsync(cancellationToken);

    public Task<int> CountHistoryAsync(IReadOnlyCollection<int> instrumentIds, CancellationToken cancellationToken) =>
        db.Calibrations.CountAsync(c => instrumentIds.Contains(c.InstrumentId), cancellationToken);

    public IAsyncEnumerable<HistoryRow> ReadHistoryAsync(IReadOnlyCollection<int> instrumentIds) =>
        (from c in db.Calibrations.Where(c => instrumentIds.Contains(c.InstrumentId))
         join i in db.Instruments on c.InstrumentId equals i.Id
         orderby i.Code, c.Date descending, c.CreatedAt descending, c.Id descending
         select new HistoryRow
         {
             Code = i.Code,
             Description = i.Description,
             Number = c.Number,
             Date = c.Date,
             InTolerance = c.InTolerance,
             Suitable = c.Suitable,
             Operator = c.OperatorName,
             Notes = c.Notes,
             Documents = db.CalibrationDocuments.Where(d => d.CalibrationId == c.Id).OrderBy(d => d.Number).Select(d => d.FileName).ToList(),
             VoidReason = c.Void == null ? null : c.Void.Reason,
         }).AsAsyncEnumerable();

    public void Record(ExportRecord record) =>
        db.AuditEntries.Add(AuditTrail.ForExport(record, db.Scope ?? throw new InvalidOperationException("An export is recorded inside a unit of work.")));

    private async Task<IQueryable<ExportRow>> QueryAsync(
        ExportDefinition definition, IReadOnlyCollection<int>? only, DateOnly today, CancellationToken cancellationToken)
    {
        var window = await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken);
        var status = ParameterSwap.Compose(InstrumentQueries.Facts, StatusRule.Status(today, window));
        var query = await ApplyAsync(definition.Conditions, today, status, cancellationToken);
        if (only is not null)
        {
            query = query.Where(r => only.Contains(r.Instrument.Id));
        }

        return InstrumentStore.Order(query, definition.Sort, definition.Descending, status).Select(InstrumentQueries.WithStatus(today, window, Row));
    }

    private async Task<Expression<Func<InstrumentRow, InstrumentStatus>>> StatusAsync(DateOnly today, CancellationToken cancellationToken) =>
        ParameterSwap.Compose(InstrumentQueries.Facts, StatusRule.Status(today, await PanelSettingsStore.DueSoonDaysAsync(db, cancellationToken)));

    private async Task<IQueryable<InstrumentRow>> ApplyAsync(
        IReadOnlyList<FilterCondition> conditions, DateOnly today, Expression<Func<InstrumentRow, InstrumentStatus>> status, CancellationToken cancellationToken)
    {
        var query = db.WithFacts();
        foreach (var condition in conditions)
        {
            query = condition.Field == FieldCatalog.Search
                ? query.Search(await _texts.ReadAsync(condition.Values[0], cancellationToken), today, status)
                : query.Where(Translate(condition, today, status));
        }

        return query;
    }

    /// <summary>From the closed list to an expression of this file: nothing that arrives from outside becomes part of a query (SEC-05).</summary>
    private static Expression<Func<InstrumentRow, bool>> Translate(
        FilterCondition c, DateOnly today, Expression<Func<InstrumentRow, InstrumentStatus>> status) => c.Field switch
        {
            FieldCatalog.Code => Text(r => r.Instrument.Code, c),
            FieldCatalog.Description => Text(r => r.Instrument.Description, c),
            FieldCatalog.Manufacturer => Text(r => r.Instrument.Manufacturer, c),
            FieldCatalog.Model => Text(r => r.Instrument.Model, c),
            FieldCatalog.Serial => Text(r => r.Instrument.Serial, c),
            FieldCatalog.Range => Text(r => r.Instrument.Range, c),
            FieldCatalog.Resolution => Text(r => r.Instrument.Resolution, c),
            FieldCatalog.Notes => Text(r => r.Instrument.Notes, c),
            FieldCatalog.ConditionNote => Text(r => r.Instrument.ConditionNote, c),
            FieldCatalog.LoanTo => Text(r => r.LoanTo, c),
            FieldCatalog.Type => Choice(r => r.Instrument.TypeId, c),
            FieldCatalog.Department => Choice(r => r.Instrument.DepartmentId, c),
            FieldCatalog.Location => Choice(r => r.Instrument.LocationId, c),
            FieldCatalog.Responsible => Responsible(c),
            FieldCatalog.Status => Choice(status, c),
            FieldCatalog.Condition => Choice(r => r.Instrument.Condition, c),
            FieldCatalog.Subject => YesOrNo(r => r.Instrument.SubjectToCalibration, c),
            FieldCatalog.LastResult => YesOrNo(r => r.LastInTolerance, c),
            FieldCatalog.LastDecision => YesOrNo(r => r.Facts.LastSuitable, c),
            FieldCatalog.Interval => Number(r => r.Instrument.IntervalMonths, c),
            FieldCatalog.FirstDueDate => Date(r => r.Instrument.FirstDueDate, c, today),
            FieldCatalog.ConditionSince => Date(r => r.Instrument.ConditionSince, c, today),
            FieldCatalog.LoanReturn => Date(r => r.LoanReturn, c, today),
            FieldCatalog.DueDate => Date(InstrumentQueries.DueDate, c, today),
            FieldCatalog.LastCalibration => Date(r => r.Facts.LastDate, c, today),
            _ => throw new InvalidExportException("Unknown field."),
        };

    private static Expression<Func<InstrumentRow, bool>> Text(Expression<Func<InstrumentRow, string?>> field, FilterCondition c)
    {
        var text = c.Values.Count > 0 ? c.Values[0].Trim() : "";
        // Without a value a field is not equal to any text: "different" includes it.
        return ParameterSwap.Compose(field, c.Operator switch
        {
            FilterOperator.Contains => v => v != null && v.Contains(text),
            FilterOperator.StartsWith => v => v != null && v.StartsWith(text),
            FilterOperator.Is => v => v == text,
            FilterOperator.IsNot => v => v == null || v != text,
            FilterOperator.Empty => v => v == null || v == "",
            FilterOperator.NotEmpty => (Expression<Func<string?, bool>>)(v => v != null && v != ""),
            _ => throw Refused(),
        });
    }

    private static Expression<Func<InstrumentRow, bool>> Choice(Expression<Func<InstrumentRow, int>> field, FilterCondition c)
    {
        int[] ids = [.. c.Values.Select(v => int.Parse(v, CultureInfo.InvariantCulture))];
        return ParameterSwap.Compose(field, c.Operator switch
        {
            FilterOperator.AnyOf => v => ids.Contains(v),
            FilterOperator.NoneOf => (Expression<Func<int, bool>>)(v => !ids.Contains(v)),
            _ => throw Refused(),
        });
    }

    private static Expression<Func<InstrumentRow, bool>> Choice<T>(Expression<Func<InstrumentRow, T>> field, FilterCondition c)
        where T : struct, Enum
    {
        T[] values = [.. c.Values.Select(Enum.Parse<T>)];
        return ParameterSwap.Compose(field, c.Operator switch
        {
            FilterOperator.AnyOf => v => values.Contains(v),
            FilterOperator.NoneOf => (Expression<Func<T, bool>>)(v => !values.Contains(v)),
            _ => throw Refused(),
        });
    }

    private static Expression<Func<InstrumentRow, bool>> YesOrNo(Expression<Func<InstrumentRow, bool?>> field, FilterCondition c)
    {
        bool yes = c.Values.Contains("true"), no = c.Values.Contains("false");
        return ParameterSwap.Compose(field, c.Operator switch
        {
            FilterOperator.AnyOf => v => (yes && v == true) || (no && v == false),
            FilterOperator.NoneOf => v => v == null || (!yes && v == true) || (!no && v == false),
            FilterOperator.Empty => (Expression<Func<bool?, bool>>)(v => v == null),
            _ => throw Refused(),
        });
    }

    private static Expression<Func<InstrumentRow, bool>> Responsible(FilterCondition c)
    {
        int[] ids = [.. c.Values.Select(v => int.Parse(v, CultureInfo.InvariantCulture))];
        bool nobody = ids.Contains(InstrumentFilter.Nobody), nobodyActive = ids.Contains(InstrumentFilter.NobodyActive);
        return c.Operator switch
        {
            FilterOperator.AnyOf => r => (nobody && r.ResponsibleId == null)
                || (nobodyActive && (r.ResponsibleId == null || r.ResponsibleState != AccountState.Enabled)) || (r.ResponsibleId != null && ids.Contains(r.ResponsibleId.Value)),
            FilterOperator.NoneOf => r => !((nobody && r.ResponsibleId == null)
                || (nobodyActive && (r.ResponsibleId == null || r.ResponsibleState != AccountState.Enabled)) || (r.ResponsibleId != null && ids.Contains(r.ResponsibleId.Value))),
            FilterOperator.Empty => r => r.ResponsibleId == null,
            _ => throw Refused(),
        };
    }

    private static Expression<Func<InstrumentRow, bool>> Number(Expression<Func<InstrumentRow, int?>> field, FilterCondition c)
    {
        int[] n = [.. c.Values.Select(v => int.Parse(v, CultureInfo.InvariantCulture))];
        int first = n.ElementAtOrDefault(0), second = n.ElementAtOrDefault(1);
        return ParameterSwap.Compose(field, c.Operator switch
        {
            FilterOperator.Is => v => v == first,
            FilterOperator.Greater => v => v > first,
            FilterOperator.Less => v => v < first,
            FilterOperator.Between => v => v >= first && v <= second,
            FilterOperator.Empty => v => v == null,
            FilterOperator.NotEmpty => (Expression<Func<int?, bool>>)(v => v != null),
            _ => throw Refused(),
        });
    }

    private static Expression<Func<InstrumentRow, bool>> Date(Expression<Func<InstrumentRow, DateOnly?>> field, FilterCondition c, DateOnly today)
    {
        var (first, last) = c.Operator switch
        {
            FilterOperator.NextDays => (today, today.AddDays(int.Parse(c.Values[0], CultureInfo.InvariantCulture))),
            FilterOperator.LastDays => (today.AddDays(-int.Parse(c.Values[0], CultureInfo.InvariantCulture)), today),
            _ => (Day(0), Day(1)),
        };
        return ParameterSwap.Compose(field, c.Operator switch
        {
            FilterOperator.Before => v => v < first,
            FilterOperator.After => v => v > first,
            FilterOperator.Between or FilterOperator.NextDays or FilterOperator.LastDays => v => v >= first && v <= last,
            FilterOperator.Empty => v => v == null,
            FilterOperator.NotEmpty => (Expression<Func<DateOnly?, bool>>)(v => v != null),
            _ => throw Refused(),
        });

        DateOnly Day(int index) => c.Values.Count > index ? DateOnly.ParseExact(c.Values[index], "yyyy-MM-dd", CultureInfo.InvariantCulture) : default;
    }

    private static InvalidExportException Refused() => new("This operator does not belong to the field.");
}

public sealed class ExportTemplateRow
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public required string OwnerSid { get; set; }
    public required string OwnerName { get; set; }
    public bool IsShared { get; init; }

    /// <summary>JSON of <see cref="ExportDefinition"/>.</summary>
    public required string Definition { get; set; }
    public DateTime SavedAt { get; set; }
    public byte[] RowVersion { get; init; } = [];
}

public sealed class TemplateStore(InventoryDbContext db) : ITemplateStore
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public async Task<IReadOnlyList<ExportTemplate>> ListAsync(string ownerSid, CancellationToken cancellationToken) =>
    [
        .. (await db.ExportTemplates.Where(t => t.IsShared || t.OwnerSid == ownerSid).OrderBy(t => t.Name).ToListAsync(cancellationToken))
            .Select(t => new ExportTemplate(t.Id, t.Name, t.OwnerName, t.IsShared, t.OwnerSid == ownerSid, Read(t.Definition))),
    ];

    public async Task SaveAsync(
        string name, string ownerSid, string owner, bool forEverybody, ExportDefinition definition, DateTime now, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(definition, Json);
        var row = await db.ExportTemplates.AsTracking()
            .SingleOrDefaultAsync(t => t.IsShared == forEverybody && t.Name == name && (forEverybody || t.OwnerSid == ownerSid), cancellationToken);
        if (row is null)
        {
            db.ExportTemplates.Add(new ExportTemplateRow { Name = name, OwnerSid = ownerSid, OwnerName = owner, IsShared = forEverybody, Definition = json, SavedAt = now });
        }
        else
        {
            (row.Name, row.OwnerSid, row.OwnerName, row.Definition, row.SavedAt) = (name, ownerSid, owner, json, now);
        }
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken)
    {
        if (await db.ExportTemplates.AsTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken) is { } row)
        {
            db.ExportTemplates.Remove(row);
        }
    }

    /// <summary>A field that a later version no longer has disappears from the template instead of making it useless.</summary>
    private static ExportDefinition Read(string json)
    {
        var stored = JsonSerializer.Deserialize<ExportDefinition>(json, Json) ?? new ExportDefinition();
        return stored with
        {
            Columns = [.. stored.Columns.Where(c => FieldCatalog.Find(c)?.Value is not null)],
            Conditions = [.. stored.Conditions.Where(c => FieldCatalog.Find(c.Field)?.Operators.Contains(c.Operator) == true)],
        };
    }
}
