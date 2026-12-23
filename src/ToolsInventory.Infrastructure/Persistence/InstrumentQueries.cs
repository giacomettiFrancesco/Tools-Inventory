using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class InstrumentRow
{
    public required Instrument Instrument { get; init; }
    public required CalibrationFacts Facts { get; init; }
    public required string TypeName { get; init; }
    public required string DepartmentName { get; init; }
    public required string LocationName { get; init; }
}

public static class InstrumentQueries
{
    /// <summary>
    /// One row per instrument with the facts of its last valid calibration. The left join on a single row is
    /// deliberate: a correlated FirstOrDefault would be repeated for every use of the facts.
    /// The second comparison is redundant and needed: without it EF Core writes a ROW_NUMBER over all the calibrations, and
    /// SQL Server reuses for far pages the plan of the first one (measured: 1,900 ms against 13). With it, it writes an
    /// OUTER APPLY that reads one row of the index for each instrument. See ADR 0001.
    /// </summary>
    public static IQueryable<InstrumentRow> WithFacts(this InventoryDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return
            from i in db.Instruments
            from last in db.Calibrations
                .Where(c => c.InstrumentId == i.Id && c.InstrumentId >= i.Id && c.Void == null)
                .OrderByDescending(c => c.Date).ThenByDescending(c => c.Id)
                .Select(c => new { c.Date, c.Suitable })
                .Take(1).DefaultIfEmpty()
            join type in db.InstrumentTypes on i.TypeId equals type.Id
            join department in db.Departments on i.DepartmentId equals department.Id
            join location in db.Locations on i.LocationId equals location.Id
            select new InstrumentRow
            {
                Instrument = i,
                TypeName = type.Name,
                DepartmentName = department.Name,
                LocationName = location.Name,
                Facts = new CalibrationFacts
                {
                    Condition = i.Condition,
                    SubjectToCalibration = i.SubjectToCalibration,
                    IntervalMonths = i.IntervalMonths,
                    FirstDueDate = i.FirstDueDate,
                    LastDate = last == null ? null : last.Date,
                    LastSuitable = last == null ? null : last.Suitable,
                },
            };
    }
}
