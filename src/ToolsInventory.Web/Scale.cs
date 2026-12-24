using System.Globalization;

namespace ToolsInventory.Web;

/// <summary>Positions on the measuring scales drawn in the pages: attributes of SVG, because the content policy allows no style in the page.</summary>
public static class Scale
{
    /// <summary>From 0% to 100%, with the point that SVG wants. Nothing out of nothing is 0%.</summary>
    public static string Percent(double part, double whole) =>
        string.Create(CultureInfo.InvariantCulture, $"{(whole > 0 ? Math.Clamp(part / whole, 0, 1) * 100 : 0):0.##}%");

    /// <summary>The first day of each month between the two days, with the share of the way at which it is.</summary>
    public static IEnumerable<(DateOnly Month, double At)> Months(DateOnly from, DateOnly to)
    {
        double whole = to.DayNumber - from.DayNumber;
        for (var month = new DateOnly(from.Year, from.Month, 1).AddMonths(1); month < to; month = month.AddMonths(1))
        {
            yield return (month, (month.DayNumber - from.DayNumber) / whole);
        }
    }
}
