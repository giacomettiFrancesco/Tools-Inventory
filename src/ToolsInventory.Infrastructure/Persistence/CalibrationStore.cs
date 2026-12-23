using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class CalibrationStore(InventoryDbContext db) : ICalibrationStore
{
    public async Task<IReadOnlyList<CalibrationItem>> ListAsync(int instrumentId, CancellationToken cancellationToken) =>
        await Items(db.Calibrations.Where(c => c.InstrumentId == instrumentId).OrderByDescending(c => c.Date).ThenByDescending(c => c.Id))
            .ToListAsync(cancellationToken);

    public Task<CalibrationItem?> ReadAsync(int id, CancellationToken cancellationToken) =>
        Items(db.Calibrations.Where(c => c.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public Task<int?> FindRequestAsync(Guid requestId, int instrumentId, CancellationToken cancellationToken) =>
        db.Calibrations.Where(c => c.RequestId == requestId && c.InstrumentId == instrumentId).Select(c => (int?)c.Id).SingleOrDefaultAsync(cancellationToken);

    public Task<InstrumentCondition?> ConditionOfAsync(int instrumentId, CancellationToken cancellationToken) =>
        db.Instruments.Where(i => i.Id == instrumentId).Select(i => (InstrumentCondition?)i.Condition).SingleOrDefaultAsync(cancellationToken);

    public async Task<int> AddAsync(Calibration calibration, CancellationToken cancellationToken)
    {
        db.Calibrations.Add(calibration);
        await db.SaveChangesAsync(cancellationToken);
        return calibration.Id;
    }

    public void Add(CalibrationVoid voiding) => db.CalibrationVoids.Add(voiding);

    // The document is read without its content, which is only ever streamed.
    private IQueryable<CalibrationItem> Items(IQueryable<Calibration> query) =>
        from c in query
        select new CalibrationItem
        {
            Id = c.Id,
            InstrumentId = c.InstrumentId,
            Date = c.Date,
            InTolerance = c.InTolerance,
            Suitable = c.Suitable,
            Notes = c.Notes,
            Operator = c.OperatorName,
            Origin = c.Origin,
            CreatedAt = c.CreatedAt,
            Document = db.CalibrationDocuments.Where(d => d.CalibrationId == c.Id)
                .Select(d => new DocumentInfo(d.CalibrationId, d.FileName, d.ContentType, d.Size)).SingleOrDefault(),
            Void = c.Void == null ? null : new VoidInfo(c.Void.Reason, c.Void.VoidedBy, c.Void.VoidedAt),
        };
}
