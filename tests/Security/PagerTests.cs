using ToolsInventory.Web;
using Xunit;

namespace ToolsInventory.Tests.Security;

public class PagerTests
{
    [Theory]
    [Trait("Req", "FR-001")]
    [InlineData(1, 1, "1")]
    [InlineData(1, 2, "1 2")]
    [InlineData(1, 100, "1 2 3 … 100")]
    [InlineData(4, 100, "1 2 3 4 5 6 … 100")]
    [InlineData(5, 100, "1 2 3 4 5 6 7 … 100")] // Dots for a single page would take as much room as the page.
    [InlineData(50, 100, "1 … 48 49 50 51 52 … 100")]
    [InlineData(97, 100, "1 … 95 96 97 98 99 100")]
    [InlineData(100, 100, "1 … 98 99 100")]
    public void First_last_and_near_pages_are_shown(int number, int count, string expected) =>
        Assert.Equal(expected, string.Join(' ', new Pager(number, count, n => $"?pagina={n}").Shown.Select(p => p?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "…")));
}
