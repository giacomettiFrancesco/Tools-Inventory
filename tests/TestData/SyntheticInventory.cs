using System.Globalization;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.TestData;

public sealed record Expected(InstrumentStatus Status, DateOnly? DueDate);

/// <summary>
/// Synthetic data with a fixed seed. The expected status is chosen first and the data is built to produce it,
/// with month arithmetic that does not use the code under test.
/// </summary>
public sealed class SyntheticInventory
{
    public static readonly DateOnly ReferenceDate = new(2027, 3, 15);
    public const int WindowDays = 30;
    private static readonly int[] Intervals = [3, 6, 12, 24, 36];
    private static readonly string[] Kinds =
        ["Calibro", "Micrometro", "Comparatore", "Manometro", "Termometro", "Bilancia", "Chiave dinamometrica", "Multimetro"];

    public required IReadOnlyList<InstrumentType> Types { get; init; }
    public required IReadOnlyList<Department> Departments { get; init; }
    public required IReadOnlyList<Location> Locations { get; init; }
    public required IReadOnlyList<Instrument> Instruments { get; init; }
    public required IReadOnlyList<Calibration> Calibrations { get; init; }
    public required IReadOnlyDictionary<int, Expected> ExpectedByInstrument { get; init; }

    public static SyntheticInventory Create(int seed = 20261223, int instruments = 5_000, int calibrations = 50_000)
    {
        // A seeded Random is reproducible, which is the point here: nothing in this class is a secret.
#pragma warning disable CA5394
        var random = new Random(seed);
        var details = new Random(seed + 1); // Apart, so these fields do not change the statuses.
        var types = Kinds.Select((name, i) => new InstrumentType { Id = i + 1, Name = name }).ToList();
        var departments = Enumerable.Range(1, 12).Select(i => new Department { Id = i, Name = $"Reparto {i:00}" }).ToList();
        var locations = Enumerable.Range(1, 40).Select(i => new Location { Id = i, Name = $"Armadio {i:00}" }).ToList();

        var targets = Enumerable.Range(0, instruments).Select(_ => PickStatus(random)).ToArray();
        var hasHistory = targets.Select(s => s is not (InstrumentStatus.ToBeCalibrated or InstrumentStatus.NotSubject)).ToArray();
        var owners = Math.Max(1, hasHistory.Count(h => h));
        var (share, remainder) = Math.DivRem(calibrations, owners);

        var instrumentList = new List<Instrument>(instruments);
        var calibrationList = new List<Calibration>(calibrations);
        var expected = new Dictionary<int, Expected>(instruments);
        var ownerIndex = 0;

        for (var i = 0; i < instruments; i++)
        {
            var id = i + 1;
            var target = targets[i];
            var interval = Intervals[random.Next(Intervals.Length)];
            var due = DueFor(target, random);
            var count = 0;
            if (hasHistory[i])
            {
                count = share + (ownerIndex++ < remainder ? 1 : 0);
            }

            var type = types[random.Next(types.Count)];
            var firstDue = count == 0 && target != InstrumentStatus.ToBeCalibrated ? due : null;
            instrumentList.Add(new Instrument
            {
                Id = id,
                Code = string.Create(CultureInfo.InvariantCulture, $"STR-{id:00000}"),
                Description = string.Create(CultureInfo.InvariantCulture, $"{type.Name} {random.Next(1, 500)} mm, n. {id}"),
                Serial = random.Next(10) == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"SN{random.Next(100_000, 999_999)}"),
                TypeId = type.Id,
                DepartmentId = departments[random.Next(departments.Count)].Id,
                LocationId = locations[random.Next(locations.Count)].Id,
                SubjectToCalibration = target != InstrumentStatus.NotSubject,
                IntervalMonths = target == InstrumentStatus.NotSubject ? null : interval,
                FirstDueDate = target == InstrumentStatus.NotSubject ? null : firstDue,
                Condition = target switch
                {
                    InstrumentStatus.Retired => InstrumentCondition.Retired,
                    InstrumentStatus.OutOfService => InstrumentCondition.OutOfService,
                    // Away or not, the status is the same.
                    _ => (id % 20) switch { 3 => InstrumentCondition.InCalibration, 7 => InstrumentCondition.OnLoan, 11 => InstrumentCondition.Untraceable, _ => InstrumentCondition.InUse },
                },
            });
            if (instrumentList[^1] is { Condition: not InstrumentCondition.InUse } changed)
            {
                (changed.ConditionSince, changed.ConditionNote) = (ReferenceDate.AddDays(-(id % 400)), string.Create(CultureInfo.InvariantCulture, $"Cantiere {id % 7}"));
                if (changed.Condition == InstrumentCondition.OnLoan)
                {
                    // Some without a return, some late, one or more on the very day.
                    changed.LoanTo = string.Create(CultureInfo.InvariantCulture, $"Reparto {id % 5}");
                    changed.LoanReturn = id % 3 == 1 ? null : ReferenceDate.AddDays((id / 20 % 21) - 10);
                }
            }

            Describe(instrumentList[^1], details);
            AddHistory(calibrationList, random, id, count, target, ShiftMonths(due ?? ReferenceDate, -interval));
            var hasDue = target is not (InstrumentStatus.NotSubject or InstrumentStatus.NotSuitable or InstrumentStatus.ToBeCalibrated);
            expected[id] = new Expected(target, hasDue ? due : null);
        }

        return new SyntheticInventory
        {
            Types = types,
            Departments = departments,
            Locations = locations,
            Instruments = instrumentList,
            Calibrations = calibrationList,
            ExpectedByInstrument = expected,
        };
    }

    /// <summary>
    /// Unstructured data for the SQL/C# comparison: month ends, leap days, missing values, voided and same-day
    /// calibrations. Nothing is expected here except that the two evaluations agree.
    /// </summary>
    public static SyntheticInventory CreateIrregular(int seed = 7, int instruments = 3_000)
    {
        var random = new Random(seed);
        var baseline = Create(seed, 1, 1);
        var instrumentList = new List<Instrument>(instruments);
        var calibrationList = new List<Calibration>();
        for (var id = 1; id <= instruments; id++)
        {
            var subject = random.Next(10) != 0;
            instrumentList.Add(new Instrument
            {
                Id = id,
                Code = string.Create(CultureInfo.InvariantCulture, $"IRR-{id:00000}"),
                Description = "Irregolare",
                TypeId = 1,
                DepartmentId = 1,
                LocationId = 1,
                SubjectToCalibration = subject,
                IntervalMonths = subject ? random.Next(1, 121) : null,
                FirstDueDate = random.Next(2) == 0 ? AnyDate(random) : null,
                Condition = random.Next(8) == 0 ? (InstrumentCondition)random.Next(2, 7) : InstrumentCondition.InUse,
            });

            for (var n = random.Next(5); n > 0; n--)
            {
                var calibrationId = calibrationList.Count + 1;
                calibrationList.Add(new Calibration
                {
                    Id = calibrationId,
                    InstrumentId = id,
                    Date = random.Next(4) == 0 && calibrationList.Count > 0 ? calibrationList[^1].Date : AnyDate(random),
                    InTolerance = NullableBool(random),
                    Suitable = NullableBool(random),
                    Void = random.Next(4) == 0 ? new CalibrationVoid { CalibrationId = calibrationId, Reason = "Prova", VoidedBy = "x" } : null,
                });
            }
        }

        return new SyntheticInventory
        {
            Types = baseline.Types,
            Departments = baseline.Departments,
            Locations = baseline.Locations,
            Instruments = instrumentList,
            Calibrations = calibrationList,
            ExpectedByInstrument = new Dictionary<int, Expected>(),
        };
    }

    /// <summary>The fields that nothing calculates: sometimes empty, sometimes equal in several instruments.</summary>
    private static void Describe(Instrument instrument, Random random)
    {
        instrument.Manufacturer = random.Next(5) == 0 ? null : new[] { "Alfa Misure", "Beta Strumenti", "Gamma & Figli", "Delta" }[random.Next(4)];
        instrument.Model = random.Next(4) == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"M{random.Next(1, 60)}-{(char)('A' + random.Next(5))}");
        instrument.Range = random.Next(4) == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"0-{random.Next(1, 20) * 25} mm");
        instrument.Resolution = random.Next(4) == 0 ? null : new[] { "0,01 mm", "0,02 mm", "0,001 mm" }[random.Next(3)];
        instrument.Notes = random.Next(3) != 0 ? null : new[] { "Usato in produzione", "Conservare all'asciutto", "Cambiare la batteria" }[random.Next(3)];
    }

    private static void AddHistory(
        List<Calibration> list, Random random, int instrumentId, int count, InstrumentStatus target, DateOnly lastDate)
    {
        if (count == 0)
        {
            return;
        }

        var suitable = target != InstrumentStatus.NotSuitable;
        // Two traps that must not change the result: a newer voided calibration and an older record on the same day.
        var newerVoided = count >= 3 && random.Next(10) == 0;
        var sameDay = count >= 4 && random.Next(20) == 0;
        var older = count - 1 - (newerVoided ? 1 : 0) - (sameDay ? 1 : 0);

        for (var n = older; n > 0; n--)
        {
            Add(lastDate.AddDays(-30 * n - random.Next(20)), random.Next(12) != 0, false);
        }

        if (sameDay)
        {
            Add(lastDate, !suitable, false);
        }

        Add(lastDate, suitable, false);
        if (newerVoided)
        {
            Add(lastDate.AddDays(1), !suitable, true);
        }

        void Add(DateOnly date, bool isSuitable, bool isVoided)
        {
            var id = list.Count + 1;
            list.Add(new Calibration
            {
                Id = id,
                InstrumentId = instrumentId,
                Date = date,
                InTolerance = isSuitable,
                Suitable = isSuitable,
                Void = isVoided ? new CalibrationVoid { CalibrationId = id, Reason = "Registrata per errore", VoidedBy = "x" } : null,
            });
        }
    }

    private static InstrumentStatus PickStatus(Random random) => random.Next(100) switch
    {
        < 5 => InstrumentStatus.Retired,
        < 9 => InstrumentStatus.OutOfService,
        < 15 => InstrumentStatus.NotSubject,
        < 18 => InstrumentStatus.NotSuitable,
        < 21 => InstrumentStatus.ToBeCalibrated,
        < 29 => InstrumentStatus.Expired,
        < 40 => InstrumentStatus.DueSoon,
        _ => InstrumentStatus.Valid,
    };

    private static DateOnly? DueFor(InstrumentStatus target, Random random)
    {
        var (from, to) = target switch
        {
            InstrumentStatus.Expired => (-300, -1),
            InstrumentStatus.DueSoon => (0, WindowDays),
            InstrumentStatus.NotSubject or InstrumentStatus.ToBeCalibrated => (0, -1),
            _ => (WindowDays + 1, 90),
        };
        if (to < from)
        {
            return null;
        }

        DateOnly due;
        do
        {
            due = ReferenceDate.AddDays(random.Next(from, to + 1));
        }
        while (due.Day > 28); // Up to day 28 adding months never needs a month-end correction.
        return due;
    }

    private static DateOnly ShiftMonths(DateOnly date, int months)
    {
        var index = (date.Year * 12) + date.Month - 1 + months;
        return new DateOnly(index / 12, (index % 12) + 1, date.Day);
    }

    private static DateOnly AnyDate(Random random) => ReferenceDate.AddDays(-random.Next(0, 3_700));

    private static bool? NullableBool(Random random) => random.Next(5) switch { 0 => null, 1 => false, _ => true };
#pragma warning restore CA5394
}
