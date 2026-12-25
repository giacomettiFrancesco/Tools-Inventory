using System.Globalization;
using ToolsInventory.Application.Import;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.TestData;

namespace ToolsInventory.Tests.Integration;

/// <summary>Writes synthetic data in the canonical format. Also compiled into the benchmarks.</summary>
internal static class LegacyExport
{
    public static async Task WriteAsync(SyntheticInventory data, string folder, int documents, CancellationToken cancellationToken)
    {
        var (types, departments, locations) = (data.Types.ToDictionary(t => t.Id, t => t.Name), data.Departments.ToDictionary(d => d.Id, d => d.Name), data.Locations.ToDictionary(l => l.Id, l => l.Name));
        Directory.CreateDirectory(Path.Combine(folder, LegacyFormat.DocumentsFolder));
        await File.WriteAllLinesAsync(Path.Combine(folder, LegacyFormat.InstrumentsFile), data.Instruments.Select(i => string.Join(';',
            i.Id.ToString(CultureInfo.InvariantCulture), i.Code, i.Description, types[i.TypeId], i.Manufacturer, i.Model, i.Serial, i.Range, i.Resolution, departments[i.DepartmentId],
            locations[i.LocationId], i.IntervalMonths?.ToString(CultureInfo.InvariantCulture),
            i.Condition switch
            {
                InstrumentCondition.Retired => "retired",
                InstrumentCondition.OutOfService => "out_of_service",
                InstrumentCondition.InCalibration => "in_calibration",
                InstrumentCondition.OnLoan => "on_loan",
                InstrumentCondition.Untraceable => "untraceable",
                _ => "in_use",
            }, $"{i.ConditionSince:yyyy-MM-dd}", i.ConditionNote, i.LoanTo, $"{i.LoanReturn:yyyy-MM-dd}", "", i.Notes))
            .Prepend(string.Join(';', LegacyFormat.InstrumentColumns)), cancellationToken);

        // The canonical format has no voided calibrations: the previous application did not have them either.
        var valid = data.Calibrations.Where(c => c.Void is null).ToList();
        var last = valid.GroupBy(c => c.InstrumentId).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).First().Id);
        await File.WriteAllLinesAsync(Path.Combine(folder, LegacyFormat.CalibrationsFile), valid.Select(c => string.Join(';',
            c.Id.ToString(CultureInfo.InvariantCulture), c.InstrumentId.ToString(CultureInfo.InvariantCulture), c.Id.ToString(CultureInfo.InvariantCulture), c.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            c.InTolerance == true ? "true" : "false", c.Suitable == true ? "true" : "false", "M. Prova", "",
            last[c.InstrumentId] == c.Id ? data.ExpectedByInstrument[c.InstrumentId].DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : ""))
            .Prepend(string.Join(';', LegacyFormat.CalibrationColumns)), cancellationToken);

        var attached = valid.Take(documents).ToList();
        foreach (var calibration in attached)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, LegacyFormat.DocumentsFolder, $"{calibration.Id}.pdf"), $"%PDF-1.4 {calibration.Id}", cancellationToken);
        }

        await File.WriteAllLinesAsync(Path.Combine(folder, LegacyFormat.DocumentsFile),
            attached.Select(c => $"{c.Id};{c.Id}.pdf;Certificato {c.Id}.pdf").Prepend(string.Join(';', LegacyFormat.DocumentColumns)), cancellationToken);
    }
}
