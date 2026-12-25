using System.Linq.Expressions;

namespace ToolsInventory.Domain.Instruments;

/// <summary>
/// To whom an instrument is lent and when it comes back. The two columns count only while the condition is "on loan": a version that
/// does not know them leaves them there when the instrument is back.
/// </summary>
public static class Loan
{
    public const int BorrowerMaximumLength = 100;
    public const int MaximumYears = 10;

    /// <summary>The instruments that should be back. The day of the return is still a good one, as for the due date.</summary>
    public static Expression<Func<Instrument, bool>> Late(DateOnly today) => i => i.Condition == InstrumentCondition.OnLoan && i.LoanReturn < today;

    /// <param name="expected">Return of an instrument on loan. Null for any other.</param>
    /// <param name="today">Today.</param>
    public static bool IsLate(DateOnly? expected, DateOnly today) => expected < today;
}
