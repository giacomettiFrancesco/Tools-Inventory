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

    public async Task<int> ReserveNumberAsync(int instrumentId, string personSid, DateTime now, DateTime until, CancellationToken cancellationToken) =>
        // One at a time, and only for the moment of the choice: whoever saves is never waited for. Numbers that are used are kept by
        // the calibrations. One left over from before an import must not end up among those of the previous application.
        (await db.Database.SqlQuery<int>(
            $"""
            SET NOCOUNT ON;
            DECLARE @locked int, @number int;
            EXEC @locked = sp_getapplock @Resource = N'ToolsInventory.CalibrationNumber', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @locked < 0 THROW 50000, N'The numbers of the calibrations are locked.', 1;
            DELETE r FROM app.CalibrationNumber r
            WHERE EXISTS (SELECT 1 FROM app.Calibration c WHERE c.Number = r.Number)
                OR (r.ReservedUntil < {now} AND r.Number < (SELECT MAX(c.Number) FROM app.Calibration c WHERE c.Origin = {(int)CalibrationOrigin.Imported}));
            SELECT @number = MIN(Number) FROM app.CalibrationNumber WHERE PersonSid = {personSid} AND InstrumentId = {instrumentId};
            IF @number IS NULL SELECT @number = MIN(Number) FROM app.CalibrationNumber WHERE ReservedUntil < {now};
            IF @number IS NULL SELECT @number = ISNULL(MAX(Number), 0) + 1 FROM (SELECT Number FROM app.Calibration UNION ALL SELECT Number FROM app.CalibrationNumber) n;
            UPDATE app.CalibrationNumber SET PersonSid = {personSid}, InstrumentId = {instrumentId}, ReservedUntil = {until} WHERE Number = @number;
            IF @@ROWCOUNT = 0 INSERT INTO app.CalibrationNumber (Number, PersonSid, InstrumentId, ReservedUntil) VALUES (@number, {personSid}, {instrumentId}, {until});
            SELECT @number AS Value;
            """).ToListAsync(cancellationToken))[0];

    public Task<bool> HoldsNumberAsync(int number, int instrumentId, string personSid, CancellationToken cancellationToken) =>
        db.CalibrationNumbers.AnyAsync(
            r => r.Number == number && r.InstrumentId == instrumentId && r.PersonSid == personSid && !db.Calibrations.Any(c => c.Number == r.Number), cancellationToken);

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
