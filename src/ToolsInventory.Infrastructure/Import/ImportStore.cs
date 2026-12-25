using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Import;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Import;

public sealed class ImportStore(InventoryDbContext db, IPeopleStore peopleStore) : IImportStore
{
    /// <summary>The longest compared column: a longer text is refused by the analysis.</summary>
    private const int ComparedLength = 100;

    public async Task<long?> ReadFreeSpaceAsync(CancellationToken cancellationToken) => (await DatabaseSpace.ReadAsync(db, cancellationToken)).FreeBytes;

    public async Task<ImportFacts> ReadFactsAsync(IEnumerable<string> texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var instruments = await db.Instruments.Select(i => new { i.Id, i.Code, i.LegacyId }).ToListAsync(cancellationToken);
        var calibrations = await db.Calibrations.Where(c => c.LegacyId != null)
            .Select(c => new { c.Id, c.LegacyId, c.Number, Documents = db.CalibrationDocuments.Where(d => d.CalibrationId == c.Id).Select(d => new ArchivedDocument(d.Number, d.FileName, d.Sha256)).ToList() })
            .ToListAsync(cancellationToken);
        var numbers = await db.Calibrations.Where(c => c.Number != null).Select(c => c.Number!.Value).ToHashSetAsync(cancellationToken);
        List<string> names =
        [
            .. await db.InstrumentTypes.Select(t => t.Name).ToListAsync(cancellationToken), .. await db.Departments.Select(d => d.Name).ToListAsync(cancellationToken),
            .. await db.Locations.Select(l => l.Name).ToListAsync(cancellationToken),
        ];
        var sameText = await CompareAsync(
            texts.Concat(names).Concat(instruments.SelectMany(i => new[] { i.Code, i.LegacyId ?? "" })).Concat(calibrations.Select(c => c.LegacyId!)), cancellationToken);
        return new ImportFacts(
            sameText, instruments.Where(i => i.LegacyId is not null).ToDictionary(i => i.LegacyId!, i => i.Id, sameText),
            instruments.ToDictionary(i => i.Code, i => i.LegacyId, sameText), calibrations.ToDictionary(c => c.LegacyId!, c => new ArchivedCalibration(c.Id, c.Number, c.Documents), sameText), numbers);
    }

    /// <summary>Asks the database which texts are equal: nobody else knows its rules exactly.</summary>
    private async Task<IEqualityComparer<string>> CompareAsync(IEnumerable<string> texts, CancellationToken cancellationToken)
    {
        string[] distinct = [.. texts.Where(t => t.Length is > 0 and <= ComparedLength).Distinct(StringComparer.Ordinal)];
        var json = JsonSerializer.Serialize(distinct);
        var ranks = await db.Database.SqlQuery<TextRank>(
            $"SELECT CAST([key] AS int) AS Position, CAST(DENSE_RANK() OVER (ORDER BY CAST([value] AS nvarchar(100)) COLLATE Latin1_General_100_CI_AS) AS int) AS Rank FROM OPENJSON({json})")
            .ToListAsync(cancellationToken);
        return new DatabaseText(ranks.ToDictionary(r => distinct[r.Position], r => r.Rank, StringComparer.Ordinal));
    }

    private sealed record TextRank(int Position, int Rank);

    /// <summary>Two texts are equal when the database gave them the same rank. One it was not asked about is equal only to itself.</summary>
    private sealed class DatabaseText(Dictionary<string, int> ranks) : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) =>
            string.Equals(x, y, StringComparison.Ordinal) || (x is not null && y is not null && ranks.TryGetValue(x, out var a) && ranks.TryGetValue(y, out var b) && a == b);

        public int GetHashCode(string obj) => ranks.TryGetValue(obj, out var rank) ? rank : StringComparer.Ordinal.GetHashCode(obj);
    }

    public async Task<IReadOnlyList<int>> AddInstrumentsAsync(
        IReadOnlyList<LegacyInstrument> instruments, IReadOnlyDictionary<string, DirectoryPerson> people, IEqualityComparer<string> sameText, string author, DateTime now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        ArgumentNullException.ThrowIfNull(people);
        var types = await db.InstrumentTypes.ToDictionaryAsync(t => t.Name, t => t.Id, sameText, cancellationToken);
        var departments = await db.Departments.ToDictionaryAsync(d => d.Name, d => d.Id, sameText, cancellationToken);
        var locations = await db.Locations.ToDictionaryAsync(l => l.Name, l => l.Id, sameText, cancellationToken);
        var responsible = new Dictionary<Guid, int>();
        var ids = new List<int>(instruments.Count);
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
                ConditionSince = legacy.ConditionSince,
                ConditionNote = legacy.ConditionNote,
                LoanTo = legacy.LoanTo,
                LoanReturn = legacy.LoanReturn,
            };
            db.Instruments.Add(instrument);
            ids.Add(instrument.Id);
            if (instrument.Condition != InstrumentCondition.InUse || instrument.ConditionNote is not null)
            {
                // Otherwise, once it is back, nobody could see any more to whom it had been lent.
                db.ConditionChanges.Add(new InstrumentConditionChange
                {
                    InstrumentId = instrument.Id,
                    From = InstrumentCondition.InUse,
                    To = instrument.Condition,
                    Since = instrument.ConditionSince ?? DateOnly.FromDateTime(RomeTime.FromUtc(now)),
                    Reason = Labels.Loan(legacy.LoanTo, legacy.LoanReturn, legacy.ConditionNote) is { Length: > 0 } reason ? reason : "Dal vecchio applicativo",
                    ChangedBy = author,
                    ChangedAt = now,
                });
            }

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
        return ids;
    }

    public async Task<IReadOnlyList<int>> AddCalibrationsAsync(
        IReadOnlyList<(LegacyCalibration Calibration, int InstrumentId)> calibrations, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(calibrations);
        var added = calibrations.Select(c => new Calibration
        {
            InstrumentId = c.InstrumentId,
            LegacyId = c.Calibration.LegacyId,
            Number = c.Calibration.Number,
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

    public async Task<bool> IsIntactAsync(int calibrationId, int number, CancellationToken cancellationToken) =>
        (await db.Database.SqlQuery<bool>(
            $"SELECT CAST(CASE WHEN HASHBYTES('SHA2_256', Content) = Sha256 AND DATALENGTH(Content) = Size THEN 1 ELSE 0 END AS bit) AS Value FROM app.CalibrationDocument WHERE CalibrationId = {calibrationId} AND Number = {number}")
            .ToListAsync(cancellationToken)) is [true];

    public async Task<IReadOnlyDictionary<string, ArchivedInstrument>> ReadOutcomeAsync(IEqualityComparer<string> sameText, CancellationToken cancellationToken)
    {
        var counts = await db.Calibrations.Where(c => c.LegacyId != null).GroupBy(c => c.InstrumentId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var rows = await db.WithFacts().Where(r => r.Instrument.LegacyId != null).Select(r => new { r.Instrument.Id, r.Instrument.Code, r.Instrument.LegacyId, r.Facts })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.LegacyId!, r => new ArchivedInstrument(r.Code, counts.GetValueOrDefault(r.Id), r.Facts), sameText);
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
