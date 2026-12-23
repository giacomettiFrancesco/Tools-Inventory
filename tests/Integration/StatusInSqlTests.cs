using Microsoft.EntityFrameworkCore;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>The rule translated to SQL gives the same answers as the rule in C# (brief §5.3).</summary>
[Trait("Req", "FR-022")]
public class StatusInSqlTests
{
    [Fact]
    public async Task Sql_matches_the_values_known_by_construction()
    {
        var token = TestContext.Current.CancellationToken;
        var data = SyntheticInventory.Create();
        await using var database = await InventoryDatabase.CreateAsync(data, token);

        var actual = await EvaluateInSqlAsync(database, token);

        Assert.Equal(data.Instruments.Count, actual.Count);
        Assert.DoesNotContain(actual, a => a.Value != data.ExpectedByInstrument[a.Key]);
    }

    [Fact]
    public async Task Sql_matches_csharp_on_irregular_data()
    {
        var token = TestContext.Current.CancellationToken;
        var data = SyntheticInventory.CreateIrregular();
        await using var database = await InventoryDatabase.CreateAsync(data, token);
        var status = StatusRule.Status(SyntheticInventory.ReferenceDate, SyntheticInventory.WindowDays).Compile();
        var calibrations = data.Calibrations.ToLookup(c => c.InstrumentId);

        var actual = await EvaluateInSqlAsync(database, token);

        foreach (var instrument in data.Instruments)
        {
            var last = calibrations[instrument.Id].Where(c => c.Void is null)
                .OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).FirstOrDefault();
            var facts = new CalibrationFacts
            {
                Condition = instrument.Condition,
                SubjectToCalibration = instrument.SubjectToCalibration,
                IntervalMonths = instrument.IntervalMonths,
                FirstDueDate = instrument.FirstDueDate,
                LastDate = last?.Date,
                LastSuitable = last?.Suitable,
            };
            Assert.Equal(new Expected(status(facts), StatusRule.DueDateOf(facts)), actual[instrument.Id]);
        }
    }

    [Fact]
    public async Task Filtering_by_status_happens_in_the_database()
    {
        var token = TestContext.Current.CancellationToken;
        var data = SyntheticInventory.Create(instruments: 400, calibrations: 3_000);
        await using var database = await InventoryDatabase.CreateAsync(data, token);
        await using var db = database.NewContext();
        var status = StatusRule.Status(SyntheticInventory.ReferenceDate, SyntheticInventory.WindowDays);
        var isExpired = ParameterSwap.Compose(
            ParameterSwap.Compose<InstrumentRow, CalibrationFacts, InstrumentStatus>(r => r.Facts, status),
            s => s == InstrumentStatus.Expired);

        var query = db.WithFacts().Where(isExpired);

        var expected = data.ExpectedByInstrument.Where(e => e.Value.Status == InstrumentStatus.Expired).Select(e => e.Key);
        Assert.Equal(expected.Order(), (await query.Select(r => r.Instrument.Id).ToListAsync(token)).Order());
        // One join on the last calibration, not one subquery for each use of the facts.
        Assert.Equal(1, query.ToQueryString().Split("[app].[Calibration]").Length - 1);
        // The form that reads one row of the index for each instrument: the other one is a hundred times slower (ADR 0001).
        Assert.Contains("OUTER APPLY", query.ToQueryString(), StringComparison.Ordinal);
    }

    private static async Task<Dictionary<int, Expected>> EvaluateInSqlAsync(InventoryDatabase database, CancellationToken token)
    {
        await using var db = database.NewContext();
        var status = ParameterSwap.Compose<InstrumentRow, CalibrationFacts, InstrumentStatus>(
            r => r.Facts, StatusRule.Status(SyntheticInventory.ReferenceDate, SyntheticInventory.WindowDays));
        var due = ParameterSwap.Compose<InstrumentRow, CalibrationFacts, DateOnly?>(r => r.Facts, StatusRule.DueDate);
        var byStatus = await db.WithFacts().Select(Pair(r => r.Instrument.Id, status)).ToDictionaryAsync(x => x.Id, x => x.Value, token);
        var byDue = await db.WithFacts().Select(Pair(r => r.Instrument.Id, due)).ToDictionaryAsync(x => x.Id, x => x.Value, token);
        return byStatus.ToDictionary(x => x.Key, x => new Expected(x.Value, byDue[x.Key]));
    }

    private static System.Linq.Expressions.Expression<Func<InstrumentRow, Keyed<T>>> Pair<T>(
        System.Linq.Expressions.Expression<Func<InstrumentRow, int>> id, System.Linq.Expressions.Expression<Func<InstrumentRow, T>> value)
    {
        System.Linq.Expressions.Expression<Func<int, T, Keyed<T>>> make = (i, v) => new Keyed<T> { Id = i, Value = v };
        var row = id.Parameters[0];
        var body = ParameterSwap.In(make.Body, make.Parameters[0], id.Body);
        body = ParameterSwap.In(body, make.Parameters[1], ParameterSwap.In(value.Body, value.Parameters[0], row));
        return System.Linq.Expressions.Expression.Lambda<Func<InstrumentRow, Keyed<T>>>(body, row);
    }

    private sealed class Keyed<T>
    {
        public int Id { get; init; }
        public required T Value { get; init; }
    }
}
