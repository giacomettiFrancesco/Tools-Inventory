namespace ToolsInventory.Domain.Reminders;

/// <summary>When a reminder is due (brief §5.4). A threshold is a number of days from the due date: negative before it.</summary>
public static class ReminderRule
{
    /// <summary>
    /// The most recent threshold already reached, or null. Only this one counts: after a stop of some days the earlier
    /// ones are not sent any more.
    /// </summary>
    public static int? LatestThreshold(DateOnly dueDate, DateOnly today, IEnumerable<int> daysBefore, int repeatDays)
    {
        ArgumentNullException.ThrowIfNull(daysBefore);
        ArgumentOutOfRangeException.ThrowIfLessThan(repeatDays, 1);
        var past = today.DayNumber - dueDate.DayNumber;
        return past >= repeatDays
            ? past - (past % repeatDays)
            : daysBefore.Select(d => (int?)-d).Where(t => t <= past).Max();
    }
}

/// <summary>How long to wait before sending again a message that has failed: 1, 5, 15, 60 minutes, then every 4 hours for a day.</summary>
public static class RetryRule
{
    private static readonly TimeSpan Limit = TimeSpan.FromHours(24);
    private static readonly int[] Minutes = [1, 5, 15, 60];

    /// <param name="attempts">Attempts already made, at least one.</param>
    /// <param name="firstAttempt">When the first one was made.</param>
    /// <param name="now">Now.</param>
    /// <returns>The next attempt, or null when it is time to give up.</returns>
    public static DateTime? Next(int attempts, DateTime firstAttempt, DateTime now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
        var last = firstAttempt + Limit;
        if (now >= last)
        {
            return null;
        }

        var next = now.AddMinutes(attempts <= Minutes.Length ? Minutes[attempts - 1] : 240);
        return next < last ? next : last;
    }
}
