using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.People;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Import;

public sealed class ImportStore(InventoryDbContext db, IPeopleStore peopleStore) : IImportStore
{
    private static readonly StringComparer SameText = StringComparer.OrdinalIgnoreCase; // As the columns compare.

    public async Task<ImportFacts> ReadFactsAsync(CancellationToken cancellationToken)
    {
        var instruments = await db.Instruments.Select(i => new { i.Id, i.Code, i.LegacyId }).ToListAsync(cancellationToken);
        var calibrations = await db.Calibrations.Where(c => c.LegacyId != null)
            .Select(c => new { c.Id, c.LegacyId, HasDocument = db.CalibrationDocuments.Any(d => d.CalibrationId == c.Id) }).ToListAsync(cancellationToken);
        return new ImportFacts(
            instruments.Where(i => i.LegacyId is not null).ToDictionary(i => i.LegacyId!, i => (i.Id, i.Code), SameText),
            instruments.ToDictionary(i => i.Code, i => i.LegacyId, SameText),
            calibrations.ToDictionary(c => c.LegacyId!, c => (c.Id, c.HasDocument), SameText));
    }

    public async Task AddInstrumentsAsync(
        IReadOnlyList<LegacyInstrument> instruments, IReadOnlyDictionary<string, DirectoryPerson> people, string author, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        ArgumentNullException.ThrowIfNull(people);
        var types = await db.InstrumentTypes.ToDictionaryAsync(t => t.Name, t => t.Id, SameText, cancellationToken);
        var departments = await db.Departments.ToDictionaryAsync(d => d.Name, d => d.Id, SameText, cancellationToken);
        var locations = await db.Locations.ToDictionaryAsync(l => l.Name, l => l.Id, SameText, cancellationToken);
        var responsible = new Dictionary<Guid, int>();
        foreach (var legacy in instruments)
        {
            var instrument = new Instrument
            {
                LegacyId = legacy.LegacyId,
                Code = legacy.Code,
                Description = legacy.Description,
                Manufacturer = legacy.Manufacturer,
                Model = legacy.Model,
                Serial = legacy.Serial,
                Range = legacy.Range,
                Resolution = legacy.Resolution,
                Notes = legacy.Notes,
                TypeId = IdOf(types, legacy.Type, name => db.InstrumentTypes.Add(new InstrumentType { Name = name }).Entity.Id),
                DepartmentId = IdOf(departments, legacy.Department, name => db.Departments.Add(new Department { Name = name }).Entity.Id),
                LocationId = IdOf(locations, legacy.Location, name => db.Locations.Add(new Location { Name = name }).Entity.Id),
                SubjectToCalibration = legacy.IntervalMonths is not null,
                IntervalMonths = legacy.IntervalMonths,
                Condition = legacy.Condition,
            };
            db.Instruments.Add(instrument);
            if (legacy.ResponsibleLogin is null || !people.TryGetValue(legacy.ResponsibleLogin, out var person))
            {
                continue;
            }

            if (!responsible.TryGetValue(person.ObjectGuid, out var personId))
            {
                personId = await peopleStore.KeepAsync(person, cancellationToken);
                responsible.Add(person.ObjectGuid, personId);
            }

            db.Assignments.Add(new Assignment
            {
                InstrumentId = instrument.Id,
                PersonId = personId,
                PersonNameSnapshot = person.DisplayName,
                StartedAt = now,
                AssignedBy = author,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<int>> AddCalibrationsAsync(
        IReadOnlyList<(LegacyCalibration Calibration, int InstrumentId)> calibrations, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(calibrations);
        var added = calibrations.Select(c => new Calibration
        {
            InstrumentId = c.InstrumentId,
            LegacyId = c.Calibration.LegacyId,
            Date = c.Calibration.Date,
            InTolerance = c.Calibration.InTolerance,
            Suitable = c.Calibration.Suitable,
            OperatorName = c.Calibration.Operator,
            Notes = c.Calibration.Notes,
            Origin = CalibrationOrigin.Imported,
            CreatedAt = now,
        }).ToList();
        db.Calibrations.AddRange(added);
        await db.SaveChangesAsync(cancellationToken);
        return [.. added.Select(c => c.Id)];
    }

    public async Task<bool> IsIntactAsync(int calibrationId, CancellationToken cancellationToken) =>
        (await db.Database.SqlQuery<bool>(
            $"SELECT CAST(CASE WHEN HASHBYTES('SHA2_256', Content) = Sha256 AND DATALENGTH(Content) = Size THEN 1 ELSE 0 END AS bit) AS Value FROM app.CalibrationDocument WHERE CalibrationId = {calibrationId}")
            .ToListAsync(cancellationToken)) is [true];

    public async Task<IReadOnlyDictionary<string, ArchivedInstrument>> ReadOutcomeAsync(CancellationToken cancellationToken)
    {
        var counts = await db.Calibrations.Where(c => c.LegacyId != null).GroupBy(c => c.InstrumentId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        // Today does not matter here: only the due date is read, from the same definition as everywhere.
        var rows = await db.WithFacts().Where(r => r.Instrument.LegacyId != null)
            .Select(InstrumentQueries.WithStatus(DateOnly.MinValue, 0, (r, status, due) => new { r.Instrument.Id, r.Instrument.LegacyId, r.Facts.LastDate, Due = due }))
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.LegacyId!, r => new ArchivedInstrument(counts.GetValueOrDefault(r.Id), r.LastDate, r.Due), SameText);
    }

    private static int IdOf(Dictionary<string, int> known, string name, Func<string, int> add)
    {
        if (!known.TryGetValue(name, out var id))
        {
            id = add(name);
            known.Add(name, id);
        }

        return id;
    }
}
