using ToolsInventory.Application;

namespace ToolsInventory.Infrastructure;

public sealed class RomeClock(TimeProvider time) : IClock
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Rome).DateTime);
}
