using ToolsInventory.Application;

namespace ToolsInventory.Infrastructure;

public sealed class RomeClock(TimeProvider time) : IClock
{
    public static TimeZoneInfo Zone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);
}
