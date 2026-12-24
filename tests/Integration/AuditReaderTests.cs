using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Administration;
using ToolsInventory.Infrastructure.Administration;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>Author and number are looked for in the different values of the log, not in every entry: what is found must be the same.</summary>
[Trait("Req", "FR-061")]
public class AuditReaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Author_and_number_find_every_entry_and_no_other()
    {
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var db = database.NewContext();
        var reader = new AuditReader(db);
        Assert.Empty(await FindAsync(actor: "anna"));
        Assert.Empty(await FindAsync(id: "12"));

        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId) VALUES
                (1, '2026-01-01', 'S', N'DOM\anna.rossi', 'x', 'Calibration', N'12', N'r'),
                (2, '2026-01-02', 'S', N'DOM\Marianna_V', 'x', 'CalibrationDocument', N'12/1', N'r'),
                (3, '2026-01-02', 'S', N'DOM\bruno', 'x', 'CalibrationDocument', N'12/2', N'r'),
                (4, '2026-01-03', 'S', N'dom\ANNA.ROSSI', 'x', 'CalibrationDocument', N'121/2', N'r'),
                (5, '2026-01-04', 'S', N'jobs 100%', 'x', 'Instrument', N'12', N'r'),
                (6, '2026-01-05', 'S', N'jobs [a]', 'x', 'Instrument', N'112', N'r'),
                (7, '2026-01-06', 'S', N'', 'x', 'A kind of the future', N'12', N'r');
            """, Token);
        Assert.Equal([4, 2, 1], await FindAsync(actor: "anna"));
        Assert.Equal([4, 1], await FindAsync(actor: " Anna.R "));
        Assert.Equal([2], await FindAsync(actor: "a_v"));
        Assert.Equal([5], await FindAsync(actor: "%"));
        Assert.Equal([6], await FindAsync(actor: "[a]"));
        Assert.Empty(await FindAsync(actor: "nobody"));
        Assert.Equal([4, 2], await FindAsync(actor: "anna", from: new DateOnly(2026, 1, 2)));
        Assert.Equal([4, 2], await FindAsync(actor: "anna", kind: "CalibrationDocument"));

        Assert.Equal([7, 5, 3, 2, 1], await FindAsync(id: "12"));
        Assert.Equal([2], await FindAsync(id: "12", actor: "anna", kind: "CalibrationDocument"));
        Assert.Equal([3, 2, 1], await FindAsync(id: "12", to: new DateOnly(2026, 1, 3)));
        Assert.Equal([2], await FindAsync(id: "12/1"));
        Assert.Empty(await FindAsync(id: "1"));

        async Task<List<long>> FindAsync(string? actor = null, string? id = null, string? kind = null, DateOnly? from = null, DateOnly? to = null)
        {
            var page = await reader.SearchAsync(new AuditFilter(from, to, actor, kind, id), 1, Token);
            Assert.Equal(page.Rows.Total, page.Rows.Items.Count);
            return [.. page.Rows.Items.Select(r => r.Id)];
        }
    }
}
