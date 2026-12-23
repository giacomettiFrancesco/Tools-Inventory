using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>5,000 instruments and 50,000 calibrations (FR-001).</summary>
public sealed class LargeDatabase : IAsyncLifetime
{
    internal SyntheticInventory Data { get; } = SyntheticInventory.Create();
    internal InventoryDatabase Value { get; private set; } = null!;

    public const int People = 200;

    public async ValueTask InitializeAsync()
    {
        Value = await InventoryDatabase.CreateAsync(Data, CancellationToken.None);
        await Value.AddResponsibleAsync(People, CancellationToken.None);
    }

    public ValueTask DisposeAsync() => Value.DisposeAsync();
}

[Trait("Req", "FR-001")]
public class InstrumentStoreTests(LargeDatabase large) : IClassFixture<LargeDatabase>
{
    private static readonly DateOnly Today = SyntheticInventory.ReferenceDate;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_filter_returns_only_the_expected_rows_and_never_more_than_a_page()
    {
#pragma warning disable CA5394 // Reproducible on purpose.
        var random = new Random(1);
        for (var i = 0; i < 40; i++)
        {
            var filter = new InstrumentFilter
            {
                Text = random.Next(3) == 0 ? new[] { "metro", "STR-0012", "SN4", "00%", "_", "[a]", "' OR 1=1 --", "CALIBRO" }[random.Next(8)] : null,
                Types = Some(8),
                Departments = Some(12),
                Locations = Some(40),
                Statuses = [.. Some(8).Select(n => (InstrumentStatus)n)],
                Responsible = random.Next(3) == 0 ? [0, .. Enumerable.Range(1, 60)] : [],
            };
#pragma warning restore CA5394
            var expected = Expected(filter).Order(StringComparer.Ordinal).ToList();

            var first = await SearchAsync(filter, InstrumentSort.Code, false, 1);
            Assert.Equal(expected.Count, first.Total);
            Assert.Equal(expected.Take(SearchInstruments.PageSize), first.Items.Select(x => x.Code));
            Assert.All(first.Items, x => Assert.Equal(large.Data.ExpectedByInstrument[x.Id].Status, x.Status));

            var last = await SearchAsync(filter, InstrumentSort.Code, false, 9_999);
            Assert.InRange(last.Items.Count, expected.Count == 0 ? 0 : 1, SearchInstruments.PageSize);
            Assert.Equal(expected.Count == 0 ? 1 : ((expected.Count - 1) / SearchInstruments.PageSize) + 1, last.Number);
        }

        List<int> Some(int maximum) => random.Next(3) != 0 ? [] : [.. Enumerable.Range(1, random.Next(1, 4)).Select(_ => random.Next(1, maximum + 1)).Distinct()];
    }

    [Theory]
    [InlineData(InstrumentSort.Code)]
    [InlineData(InstrumentSort.Description)]
    [InlineData(InstrumentSort.Type)]
    [InlineData(InstrumentSort.Department)]
    [InlineData(InstrumentSort.Location)]
    [InlineData(InstrumentSort.DueDate)]
    [InlineData(InstrumentSort.Status)]
    [InlineData(InstrumentSort.Responsible)]
    [InlineData(InstrumentSort.Urgency)]
    public async Task Pages_in_any_order_contain_every_row_once(InstrumentSort sort)
    {
        var filter = new InstrumentFilter { Departments = [3] };
        foreach (var descending in (bool[])[false, true])
        {
            var seen = new List<InstrumentListItem>();
            PageOf<InstrumentListItem> page;
            var number = 1;
            do
            {
                page = await SearchAsync(filter, sort, descending, number++);
                seen.AddRange(page.Items);
            }
            while (page.Number < page.Count);

            Assert.Equal(Expected(filter).Order(StringComparer.Ordinal), seen.Select(x => x.Code).Order(StringComparer.Ordinal));
            if (sort == InstrumentSort.DueDate)
            {
                var dates = seen.Select(x => x.DueDate).ToList();
                var known = dates.TakeWhile(d => d is not null).ToList();
                Assert.All(dates.Skip(known.Count), d => Assert.Null(d)); // Without a date they are always last.
                Assert.Equal(descending ? known.OrderDescending() : known.Order(), known);
            }
        }
    }

    [Fact]
    [Trait("Req", "FR-013")]
    public async Task The_own_instruments_are_only_the_own_ones_and_the_urgent_ones_come_first()
    {
        await using var db = large.Value.NewContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE app.Assignment SET PersonId = 7 WHERE InstrumentId BETWEEN 1 AND 40;", Token);
        var page = await new InstrumentStore(db).SearchAsync(
            new InstrumentFilter { ResponsibleSid = "S-1-5-21-7-7-7-7" }, InstrumentSort.Urgency, false, 1, Today, Token);

        Assert.True(page.Items.Count > 40);
        Assert.All(page.Items, x => Assert.Equal(7, x.ResponsibleId));
        InstrumentStatus[] order =
        [
            InstrumentStatus.NotSuitable, InstrumentStatus.ToBeCalibrated, InstrumentStatus.Expired, InstrumentStatus.DueSoon, InstrumentStatus.Valid,
            InstrumentStatus.Retired, InstrumentStatus.OutOfService, InstrumentStatus.NotSubject,
        ];
        var positions = page.Items.Select(x => Array.IndexOf(order, x.Status)).ToList();
        Assert.Equal(positions.Order(), positions);
        // Leaves the data as the other tests expect it.
        await db.Database.ExecuteSqlRawAsync("UPDATE app.Assignment SET PersonId = 1 + InstrumentId % 200 WHERE InstrumentId BETWEEN 1 AND 40;", Token);
    }

    [Fact]
    [Trait("Req", "FR-022")]
    public async Task The_counters_agree_with_the_status_of_every_instrument()
    {
        await using var db = large.Value.NewContext();
        var counts = await new InstrumentStore(db).CountByStatusAsync(Today, Token);
        Assert.Equal(
            large.Data.ExpectedByInstrument.Values.GroupBy(e => e.Status).ToDictionary(g => g.Key, g => g.Count()).OrderBy(p => p.Key),
            counts.OrderBy(p => p.Key));
    }

    private IEnumerable<string> Expected(InstrumentFilter filter) => large.Data.Instruments
        .Where(i => filter.Text is null || new[] { i.Code, i.Description, i.Serial ?? "" }.Any(t => t.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)))
        .Where(i => filter.Types.Count == 0 || filter.Types.Contains(i.TypeId))
        .Where(i => filter.Departments.Count == 0 || filter.Departments.Contains(i.DepartmentId))
        .Where(i => filter.Locations.Count == 0 || filter.Locations.Contains(i.LocationId))
        .Where(i => filter.Statuses.Count == 0 || filter.Statuses.Contains(large.Data.ExpectedByInstrument[i.Id].Status))
        .Where(i => filter.Responsible.Count == 0 || filter.Responsible.Contains(i.Id % 10 == 0 ? InstrumentFilter.Nobody : 1 + (i.Id % LargeDatabase.People)))
        .Select(i => i.Code);

    private async Task<PageOf<InstrumentListItem>> SearchAsync(InstrumentFilter filter, InstrumentSort sort, bool descending, int page)
    {
        await using var db = large.Value.NewContext();
        return await new InstrumentStore(db).SearchAsync(filter, sort, descending, page, Today, Token);
    }
}
