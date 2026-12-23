using ToolsInventory.Domain.Reminders;
using Xunit;

namespace ToolsInventory.Tests.Unit;

public class ReminderRuleTests
{
    private static readonly DateOnly Due = new(2027, 3, 15);

    [Theory]
    [Trait("Req", "FR-031")]
    [InlineData(-31, null)]
    [InlineData(-30, -30)]
    [InlineData(-8, -30)]
    [InlineData(-7, -7)]
    [InlineData(-1, -7)]
    [InlineData(0, 0)]
    [InlineData(6, 0)]
    [InlineData(7, 7)]
    [InlineData(13, 7)]
    [InlineData(14, 14)]
    [InlineData(400, 399)]
    public void Only_the_most_recent_threshold_counts(int daysFromDue, int? expected) =>
        Assert.Equal(expected, ReminderRule.LatestThreshold(Due, Due.AddDays(daysFromDue), [7, 30, 0], 7));

    [Fact]
    [Trait("Req", "FR-031")]
    public void Without_a_threshold_on_the_day_itself_the_last_one_before_it_stays()
    {
        Assert.Equal(-7, ReminderRule.LatestThreshold(Due, Due.AddDays(3), [30, 7], 7));
        Assert.Null(ReminderRule.LatestThreshold(Due, Due.AddDays(3), [], 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReminderRule.LatestThreshold(Due, Due, [7], 0));
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public void The_attempts_get_rarer_and_stop_after_a_day()
    {
        var first = new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        var minutes = new List<double>();
        var now = first;
        while (RetryRule.Next(minutes.Count + 1, first, now) is { } next)
        {
            minutes.Add((next - now).TotalMinutes);
            now = next;
        }

        Assert.Equal([1, 5, 15, 60, 240, 240, 240, 240, 240, 159], minutes);
        Assert.Equal(first.AddHours(24), now);
    }
}
