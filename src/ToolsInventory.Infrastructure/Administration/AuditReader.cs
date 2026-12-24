using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

public sealed class AuditReader(InventoryDbContext db) : IAuditReader
{
    public const int PageSize = 50;

    public async Task<LastChange?> LastChangeAsync(string entity, IReadOnlyList<string> entityIds, CancellationToken cancellationToken)
    {
        try
        {
            return await db.AuditEntries.Where(e => e.Entity == entity && entityIds.Contains(e.EntityId))
                .OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Select(e => new LastChange(e.ActorName, e.At)).FirstOrDefaultAsync(cancellationToken);
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
        {
            return null; // It stopped answering a moment ago: the page is still useful without this line.
        }
    }

    public async Task<AuditPage> SearchAsync(AuditFilter filter, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var (entity, id, code) = (Clean(filter.Entity), Clean(filter.EntityId), Clean(filter.Instrument));
        var instrument = code is not null ? await FindAsync(code, cancellationToken)
            // Whoever writes a code where a number is expected means the instrument.
            : entity is null && id is not null && !id.All(char.IsAsciiDigit) ? await FindAsync(id, cancellationToken) : null;
        if (code is not null && instrument is null)
        {
            return new AuditPage(new PageOf<AuditRow>([], 0, 1, PageSize), new AuditNames(), null);
        }

        var query = instrument is null ? db.AuditEntries : await AboutAsync(instrument.Id, cancellationToken);
        if (filter.From is { } from)
        {
            var start = StartOf(from);
            query = query.Where(e => e.At >= start);
        }

        if (filter.To is { } to)
        {
            var end = StartOf(to.AddDays(1));
            query = query.Where(e => e.At < end);
        }

        if (Clean(filter.Actor) is { } actor)
        {
            // Also for one instrument, whose changes are few: with a LIKE, SQL Server reads the whole index by author (measured: 1,000 ms against 13).
            var names = await ActorsAsync(actor, cancellationToken);
            query = query.Where(e => names.Contains(e.ActorName));
        }

        if (entity is not null)
        {
            query = query.Where(e => e.Entity == entity);
        }

        if (id is not null && (instrument is null || code is not null))
        {
            // The documents of calibration 12 are 12/1, 12/2...
            var inside = id + "/";
            if (instrument is null && entity is null)
            {
                // The index begins with the kind of object: with all the kinds, each part of the search is a seek.
                var kinds = await KindsAsync(cancellationToken);
                query = query.Where(e => kinds.Contains(e.Entity));
            }

            query = query.Where(e => e.EntityId == id).Concat(query.Where(e => e.EntityId.StartsWith(inside)));
        }

        var total = await query.CountAsync(cancellationToken);
        var number = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        // First which ones, from the indexes alone, and then their content: together, SQL Server would read the content of many more.
        var ids = await query.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Skip((number - 1) * PageSize).Take(PageSize)
            .Select(e => e.Id).ToListAsync(cancellationToken);
        var rows = await db.AuditEntries.Where(e => ids.Contains(e.Id)).OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Select(e => new AuditRow(e.Id, e.At, e.ActorName, e.Operation, e.Entity, e.EntityId, e.Before, e.After, e.RequestId))
            .ToListAsync(cancellationToken);
        return new AuditPage(new PageOf<AuditRow>(rows, total, number, PageSize), await NamesAsync(rows, cancellationToken), instrument);
    }

    /// <summary>
    /// Everybody who has that text in the name. The query jumps in the index from a name to the next one: a few hundred reads instead
    /// of the whole log, which has the same names over and over again.
    /// </summary>
    private Task<List<string>> ActorsAsync(string text, CancellationToken cancellationToken) => db.Database.SqlQuery<string>(
        $"""
        WITH names AS (
            SELECT CAST(MIN(ActorName) AS nvarchar(200)) AS Name FROM audit.Entry
            UNION ALL
            SELECT Name FROM (SELECT e.ActorName AS Name, ROW_NUMBER() OVER (ORDER BY e.ActorName) AS Position FROM names n JOIN audit.Entry e ON e.ActorName > n.Name) later WHERE Position = 1)
        SELECT Name AS Value FROM names WHERE CHARINDEX({text}, Name) > 0 OPTION (MAXRECURSION 0)
        """).ToListAsync(cancellationToken);

    /// <summary>The kinds of object that are in the log, in the same way.</summary>
    private Task<List<string>> KindsAsync(CancellationToken cancellationToken) => db.Database.SqlQuery<string>(
        $"""
        WITH kinds AS (
            SELECT CAST(MIN(Entity) AS varchar(50)) AS Kind FROM audit.Entry
            UNION ALL
            SELECT Kind FROM (SELECT e.Entity AS Kind, ROW_NUMBER() OVER (ORDER BY e.Entity) AS Position FROM kinds k JOIN audit.Entry e ON e.Entity > k.Kind) later WHERE Position = 1)
        SELECT Kind AS Value FROM kinds WHERE Kind IS NOT NULL OPTION (MAXRECURSION 0)
        """).ToListAsync(cancellationToken);

    private Task<AuditInstrument?> FindAsync(string code, CancellationToken cancellationToken) =>
        db.Instruments.Where(i => i.Code == code).Select(i => new AuditInstrument(i.Id, i.Code)).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Everything recorded about an instrument. Calibrations, assignments and changes are never deleted, so their tables know the
    /// number of each one: every part of the search is a seek in the index by object, however long the log is.
    /// </summary>
    private async Task<IQueryable<AuditEntry>> AboutAsync(int instrument, CancellationToken cancellationToken)
    {
        var own = Text(instrument);
        var calibrations = await TextsAsync(db.Calibrations.Where(c => c.InstrumentId == instrument).Select(c => c.Id));
        var assignments = await TextsAsync(db.Assignments.Where(a => a.InstrumentId == instrument).Select(a => a.Id));
        var changes = await TextsAsync(db.ConditionChanges.Where(c => c.InstrumentId == instrument).Select(c => c.Id));
        List<string> documents =
        [
            .. (await (from d in db.CalibrationDocuments join c in db.Calibrations on d.CalibrationId equals c.Id where c.InstrumentId == instrument select new { d.CalibrationId, d.Number })
                .ToListAsync(cancellationToken)).Select(d => $"{Text(d.CalibrationId)}/{Text(d.Number)}"),
        ];
        return db.AuditEntries.Where(e => e.Entity == "Instrument" && e.EntityId == own)
            .Concat(db.AuditEntries.Where(e => e.Entity == "Export" && e.EntityId == own))
            .Concat(db.AuditEntries.Where(e => e.Entity == "InstrumentConditionChange" && changes.Contains(e.EntityId)))
            .Concat(db.AuditEntries.Where(e => e.Entity == "Assignment" && assignments.Contains(e.EntityId)))
            .Concat(db.AuditEntries.Where(e => e.Entity == "Calibration" && calibrations.Contains(e.EntityId)))
            .Concat(db.AuditEntries.Where(e => e.Entity == "CalibrationVoid" && calibrations.Contains(e.EntityId)))
            .Concat(db.AuditEntries.Where(e => e.Entity == "CalibrationDocument" && documents.Contains(e.EntityId)));

        async Task<List<string>> TextsAsync(IQueryable<int> ids) => [.. (await ids.ToListAsync(cancellationToken)).Select(Text)];
    }

    /// <summary>Only for the numbers that these rows contain: a few searches by key, whatever is in the log.</summary>
    private async Task<AuditNames> NamesAsync(List<AuditRow> rows, CancellationToken cancellationToken)
    {
        var wanted = new HashSet<(string Entity, int Id)>();
        foreach (var row in rows)
        {
            if (AuditNames.NumberOf(row) is { } own)
            {
                wanted.Add((row.Entity is "CalibrationVoid" or "CalibrationDocument" ? "Calibration" : row.Entity is "Export" ? "Instrument" : row.Entity, own));
            }

            foreach (var values in new[] { AuditJson.Parse(row.Before), AuditJson.Parse(row.After) }.OfType<Dictionary<string, System.Text.Json.JsonElement?>>())
            {
                wanted.UnionWith(AuditNames.References.Where(r => AuditJson.Number(values.GetValueOrDefault(r.Key)) is not null).Select(r => (r.Value, AuditJson.Number(values[r.Key])!.Value)));
            }
        }

        var names = new Dictionary<(string, int), string>();
        var owners = new Dictionary<(string, int), int>();
        if (Of("Calibration") is { Count: > 0 } calibrations)
        {
            foreach (var c in await db.Calibrations.Where(c => calibrations.Contains(c.Id)).Select(c => new { c.Id, c.InstrumentId, c.Number }).ToListAsync(cancellationToken))
            {
                owners[("Calibration", c.Id)] = c.InstrumentId;
                names[("Calibration", c.Id)] = c.Number is { } number ? Text(number) : "";
            }
        }

        if (Of("Assignment") is { Count: > 0 } assignments)
        {
            foreach (var a in await db.Assignments.Where(a => assignments.Contains(a.Id)).Select(a => new { a.Id, a.InstrumentId, a.PersonNameSnapshot }).ToListAsync(cancellationToken))
            {
                owners[("Assignment", a.Id)] = a.InstrumentId;
                names[("Assignment", a.Id)] = a.PersonNameSnapshot;
            }
        }

        if (Of("InstrumentConditionChange") is { Count: > 0 } changes)
        {
            foreach (var c in await db.ConditionChanges.Where(c => changes.Contains(c.Id)).Select(c => new { c.Id, c.InstrumentId }).ToListAsync(cancellationToken))
            {
                owners[("InstrumentConditionChange", c.Id)] = c.InstrumentId;
            }
        }

        wanted.UnionWith(owners.Values.Select(id => ("Instrument", id)));
        await AddAsync("Instrument", ids => db.Instruments.Where(i => ids.Contains(i.Id)).Select(i => ValueTuple.Create(i.Id, i.Code)));
        await AddAsync("Person", ids => db.People.Where(p => ids.Contains(p.Id)).Select(p => ValueTuple.Create(p.Id, p.DisplayName)));
        await AddAsync("InstrumentType", ids => db.InstrumentTypes.Where(t => ids.Contains(t.Id)).Select(t => ValueTuple.Create(t.Id, t.Name)));
        await AddAsync("Department", ids => db.Departments.Where(d => ids.Contains(d.Id)).Select(d => ValueTuple.Create(d.Id, d.Name)));
        await AddAsync("Location", ids => db.Locations.Where(l => ids.Contains(l.Id)).Select(l => ValueTuple.Create(l.Id, l.Name)));
        await AddAsync("ExportTemplateRow", ids => db.ExportTemplates.Where(t => ids.Contains(t.Id)).Select(t => ValueTuple.Create(t.Id, t.Name)));
        return new AuditNames { Names = names, Owners = owners, Bulk = await BulkAsync(rows, cancellationToken) };

        List<int> Of(string entity) => [.. wanted.Where(w => w.Entity == entity).Select(w => w.Id)];

        async Task AddAsync(string entity, Func<List<int>, IQueryable<ValueTuple<int, string>>> read)
        {
            if (Of(entity) is { Count: > 0 } ids)
            {
                foreach (var (id, name) in await read(ids).ToListAsync(cancellationToken))
                {
                    names[(entity, id)] = name;
                }
            }
        }
    }

    /// <summary>A single change closes one period and opens another. More than one of a kind in the same request is a move of several instruments.</summary>
    private async Task<HashSet<string>> BulkAsync(List<AuditRow> rows, CancellationToken cancellationToken)
    {
        // The import opens thousands of them at once, and says so by itself.
        List<AuditRow> assignments = [.. rows.Where(r => r is { Entity: "Assignment", Operation: "ManageInstruments" })];
        if (assignments.Count == 0)
        {
            return [];
        }

        // By instant, which has an index: what is written together has the same one.
        List<DateTime> instants = [.. assignments.Select(r => r.At).Distinct()];
        List<string> requests = [.. assignments.Select(r => r.RequestId).Distinct()];
        return [.. await db.AuditEntries.Where(e => instants.Contains(e.At) && e.Entity == "Assignment" && requests.Contains(e.RequestId))
            .GroupBy(e => new { e.RequestId, IsNew = e.Before == null }).Where(g => g.Count() > 1).Select(g => g.Key.RequestId).Distinct().ToListAsync(cancellationToken)];
    }

    private static string Text(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // The user thinks in days of Rome, the log is in UTC.
    private static DateTime StartOf(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(default), RomeTime.Zone);
}
