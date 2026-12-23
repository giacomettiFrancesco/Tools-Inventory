using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Infrastructure.Persistence;

public sealed class CalibrationStore(InventoryDbContext db) : ICalibrationStore
{
    public async Task<IReadOnlyList<CalibrationItem>> ListAsync(int instrumentId, CancellationToken cancellationToken) =>
        await Items(db.Calibrations.Where(c => c.InstrumentId == instrumentId).OrderByDescending(c => c.Date).ThenByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id))
            .ToListAsync(cancellationToken);

    public Task<CalibrationItem?> ReadAsync(int id, CancellationToken cancellationToken) =>
        Items(db.Calibrations.Where(c => c.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public async Task<SentCalibration?> FindRequestAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var sent = await db.Calibrations.Where(c => c.RequestId == requestId)
            .Select(c => new { Calibration = c, Hashes = db.CalibrationDocuments.Where(d => d.CalibrationId == c.Id).Select(d => d.Sha256).ToList() })
            .SingleOrDefaultAsync(cancellationToken);
        return sent is null ? null : new SentCalibration(sent.Calibration.Id, new SentContent(
            sent.Calibration.InstrumentId, sent.Calibration.Date, sent.Calibration.InTolerance, sent.Calibration.Suitable,
            sent.Calibration.Notes, sent.Calibration.OperatorSid, SentContent.Of(sent.Hashes)));
    }

    public async Task<int> NextNumberAsync(CancellationToken cancellationToken) =>
        (await db.Calibrations.MaxAsync(c => c.Number, cancellationToken) ?? 0) + 1;

    public Task<InstrumentCondition?> ConditionOfAsync(int instrumentId, CancellationToken cancellationToken) =>
        db.Instruments.Where(i => i.Id == instrumentId).Select(i => (InstrumentCondition?)i.Condition).SingleOrDefaultAsync(cancellationToken);

    public async Task<int> AddAsync(Calibration calibration, CancellationToken cancellationToken)
    {
        db.Calibrations.Add(calibration);
        await db.SaveChangesAsync(cancellationToken);
        return calibration.Id;
    }

    public async Task AddAsync(CalibrationVoid voiding, CancellationToken cancellationToken)
    {
        db.CalibrationVoids.Add(voiding);
        await db.SaveChangesAsync(cancellationToken);
    }

    // The documents are read without their content, which is only ever streamed.
    private IQueryable<CalibrationItem> Items(IQueryable<Calibration> query) =>
        from c in query
        select new CalibrationItem
        {
            Id = c.Id,
            InstrumentId = c.InstrumentId,
            Number = c.Number,
            Date = c.Date,
            InTolerance = c.InTolerance,
            Suitable = c.Suitable,
            Notes = c.Notes,
            Operator = c.OperatorName,
            Origin = c.Origin,
            CreatedAt = c.CreatedAt,
            Documents = db.CalibrationDocuments.Where(d => d.CalibrationId == c.Id).OrderBy(d => d.Number)
                .Select(d => new DocumentInfo(d.Number, d.FileName, d.ContentType, d.Size)).ToList(),
            Void = c.Void == null ? null : new VoidInfo(c.Void.Reason, c.Void.VoidedBy, c.Void.VoidedAt),
        };
}
