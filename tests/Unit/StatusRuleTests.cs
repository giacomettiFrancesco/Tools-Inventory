using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Unit;

[Trait("Req", "FR-022")]
public class StatusRuleTests
{
    private static readonly DateOnly Today = new(2027, 3, 15);
    private static readonly Func<CalibrationFacts, InstrumentStatus> Status = StatusRule.Status(Today, 30).Compile();

    /// <summary>
    /// The reference table of brief §5.3. The last case (voided calibration) depends on which calibration is
    /// selected, so here it uses the remaining one; the selection is tested against SQL Server.
    /// </summary>
    [Theory]
    [InlineData("2026-03-15", 12, true, null, "2027-03-15", InstrumentStatus.DueSoon)]
    [InlineData("2026-03-14", 12, true, null, "2027-03-14", InstrumentStatus.Expired)]
    [InlineData("2026-04-14", 12, true, null, "2027-04-14", InstrumentStatus.DueSoon)]
    [InlineData("2026-04-15", 12, true, null, "2027-04-15", InstrumentStatus.Valid)]
    [InlineData("2026-08-31", 6, true, null, "2027-02-28", InstrumentStatus.Expired)]
    [InlineData("2027-03-01", 12, false, null, null, InstrumentStatus.NotSuitable)]
    [InlineData(null, 12, null, "2027-03-01", "2027-03-01", InstrumentStatus.Expired)]
    [InlineData(null, 12, null, null, null, InstrumentStatus.ToBeCalibrated)]
    [InlineData("2026-02-01", 12, true, null, "2027-02-01", InstrumentStatus.Expired)]
    public void Reference_cases_of_the_brief(
        string? last, int interval, bool? suitable, string? firstDue, string? expectedDue, InstrumentStatus expected)
    {
        var facts = new CalibrationFacts
        {
            Condition = InstrumentCondition.InUse,
            SubjectToCalibration = true,
            IntervalMonths = interval,
            FirstDueDate = Date(firstDue),
            LastDate = Date(last),
            LastSuitable = suitable,
        };

        Assert.Equal(Date(expectedDue), StatusRule.DueDateOf(facts));
        Assert.Equal(expected, Status(facts));
    }

    [Theory]
    [InlineData(InstrumentCondition.Retired, false, InstrumentStatus.Retired)]
    [InlineData(InstrumentCondition.OutOfService, false, InstrumentStatus.OutOfService)]
    [InlineData(InstrumentCondition.InUse, false, InstrumentStatus.NotSubject)]
    [InlineData(InstrumentCondition.InUse, true, InstrumentStatus.NotSuitable)]
    [InlineData(InstrumentCondition.InCalibration, true, InstrumentStatus.NotSuitable)]
    [InlineData(InstrumentCondition.OnLoan, true, InstrumentStatus.NotSuitable)]
    [InlineData(InstrumentCondition.Untraceable, false, InstrumentStatus.NotSubject)]
    public void The_first_condition_that_applies_wins(InstrumentCondition condition, bool subject, InstrumentStatus expected)
    {
        // Everything is wrong with this instrument at once: only the order decides.
        var facts = new CalibrationFacts
        {
            Condition = condition,
            SubjectToCalibration = subject,
            IntervalMonths = 1,
            LastDate = new DateOnly(2020, 1, 1),
            LastSuitable = false,
        };

        Assert.Equal(expected, Status(facts));
    }

    [Fact]
    public void An_imported_calibration_without_a_decision_counts_for_the_due_date()
    {
        var facts = new CalibrationFacts
        {
            Condition = InstrumentCondition.InUse,
            SubjectToCalibration = true,
            IntervalMonths = 12,
            LastDate = new DateOnly(2027, 1, 10),
        };

        Assert.Equal(InstrumentStatus.Valid, Status(facts));
    }

    [Fact]
    public void A_negative_window_is_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => StatusRule.Status(Today, -1));

    [Fact]
    public void Synthetic_data_is_reproducible_and_has_the_requested_size()
    {
        var first = SyntheticInventory.Create();
        var second = SyntheticInventory.Create();

        Assert.Equal(5_000, first.Instruments.Count);
        Assert.Equal(50_000, first.Calibrations.Count);
        Assert.Equivalent(first.Instruments, second.Instruments, strict: true);
        Assert.Equal(Fingerprint(first), Fingerprint(second));
        Assert.NotEqual(Fingerprint(first), Fingerprint(SyntheticInventory.Create(seed: 1)));
        Assert.Equal(Enum.GetValues<InstrumentStatus>(), first.ExpectedByInstrument.Values.Select(e => e.Status).Distinct().Order());
    }

    private static IEnumerable<string> Fingerprint(SyntheticInventory data) =>
        data.Calibrations.Select(c => $"{c.Id}|{c.InstrumentId}|{c.Date:O}|{c.InTolerance}|{c.Suitable}|{c.Void?.Reason}");

    private static DateOnly? Date(string? value) =>
        value is null ? null : DateOnly.ParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
