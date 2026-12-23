using System.Linq.Expressions;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Domain.Calibrations;

/// <summary>
/// The single definition of due date and status (brief §5.3, DEC-001). It is an expression so the same
/// rule runs compiled in memory and translated to SQL: there is no second version to keep aligned.
/// </summary>
public static class StatusRule
{
    public static Expression<Func<CalibrationFacts, DateOnly?>> DueDate { get; } = f =>
        !f.SubjectToCalibration || f.LastSuitable == false ? null
        : f.LastDate != null ? f.LastDate.Value.AddMonths(f.IntervalMonths ?? 0)
        : f.FirstDueDate;

    private static readonly Func<CalibrationFacts, DateOnly?> CompiledDueDate = DueDate.Compile();

    public static Expression<Func<CalibrationFacts, InstrumentStatus>> Status(DateOnly today, int windowDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(windowDays);
        var windowEnd = today.AddDays(windowDays);

        // Order matters: the first condition that applies wins.
        Expression<Func<CalibrationFacts, DateOnly?, InstrumentStatus>> rule = (f, due) =>
            f.Condition == InstrumentCondition.Retired ? InstrumentStatus.Retired
            : f.Condition == InstrumentCondition.OutOfService ? InstrumentStatus.OutOfService
            : !f.SubjectToCalibration ? InstrumentStatus.NotSubject
            : f.LastSuitable == false ? InstrumentStatus.NotSuitable
            : due == null ? InstrumentStatus.ToBeCalibrated
            : due < today ? InstrumentStatus.Expired
            : due <= windowEnd ? InstrumentStatus.DueSoon
            : InstrumentStatus.Valid;

        var facts = rule.Parameters[0];
        var dueBody = ParameterSwap.In(DueDate.Body, DueDate.Parameters[0], facts);
        var body = ParameterSwap.In(rule.Body, rule.Parameters[1], dueBody);
        return Expression.Lambda<Func<CalibrationFacts, InstrumentStatus>>(body, facts);
    }

    public static DateOnly? DueDateOf(CalibrationFacts facts) => CompiledDueDate(facts);
}
