using System.Linq.Expressions;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class InstrumentRow
{
    public required Instrument Instrument { get; init; }
    public required CalibrationFacts Facts { get; init; }
    public required bool? LastInTolerance { get; init; }
    public required string TypeName { get; init; }
    public required string DepartmentName { get; init; }
    public required string LocationName { get; init; }
    public required int? ResponsibleId { get; init; }
    public required string? ResponsibleName { get; init; }
    public required AccountState? ResponsibleState { get; init; }
    public required string? ResponsibleMail { get; init; }

    /// <summary>Null when the instrument is not on loan, whatever is left in its columns: see <see cref="Loan"/>.</summary>
    public required string? LoanTo { get; init; }
    public required DateOnly? LoanReturn { get; init; }
}

public static class InstrumentQueries
{
    internal static readonly Expression<Func<InstrumentRow, CalibrationFacts>> Facts = r => r.Facts;
    internal static readonly Expression<Func<InstrumentRow, DateOnly?>> DueDate = ParameterSwap.Compose(Facts, StatusRule.DueDate);

    /// <summary>A projection that also receives status and due date, both from the only definition there is.</summary>
    public static Expression<Func<InstrumentRow, T>> WithStatus<T>(
        DateOnly today, int dueSoonDays, Expression<Func<InstrumentRow, InstrumentStatus, DateOnly?, T>> make)
    {
        ArgumentNullException.ThrowIfNull(make);
        var status = ParameterSwap.Compose(Facts, StatusRule.Status(today, dueSoonDays));
        var row = make.Parameters[0];
        var body = ParameterSwap.In(make.Body, make.Parameters[1], ParameterSwap.In(status.Body, status.Parameters[0], row));
        body = ParameterSwap.In(body, make.Parameters[2], ParameterSwap.In(DueDate.Body, DueDate.Parameters[0], row));
        return Expression.Lambda<Func<InstrumentRow, T>>(body, row);
    }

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
                .OrderByDescending(c => c.Date).ThenByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id)
                .Select(c => new { c.Date, c.Suitable, c.InTolerance })
                .Take(1).DefaultIfEmpty()
            join type in db.InstrumentTypes on i.TypeId equals type.Id
            join department in db.Departments on i.DepartmentId equals department.Id
            join location in db.Locations on i.LocationId equals location.Id
            from assignment in db.Assignments.Where(a => a.InstrumentId == i.Id && a.EndedAt == null).DefaultIfEmpty()
            from person in db.People.Where(p => p.Id == assignment.PersonId).DefaultIfEmpty()
            select new InstrumentRow
            {
                Instrument = i,
                LastInTolerance = last == null ? null : last.InTolerance,
                TypeName = type.Name,
                DepartmentName = department.Name,
                LocationName = location.Name,
                ResponsibleId = person == null ? null : person.Id,
                ResponsibleName = person == null ? null : person.DisplayName,
                ResponsibleState = person == null ? null : person.AccountState,
                ResponsibleMail = person == null ? null : person.Mail,
                LoanTo = i.Condition == InstrumentCondition.OnLoan ? i.LoanTo : null,
                LoanReturn = i.Condition == InstrumentCondition.OnLoan ? i.LoanReturn : null,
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
