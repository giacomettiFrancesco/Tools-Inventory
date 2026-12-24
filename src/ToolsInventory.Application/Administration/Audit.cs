using System.Globalization;
using System.Text.Json;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Application.Administration;

/// <param name="From">First day, in Rome.</param>
/// <param name="To">Last day, in Rome.</param>
/// <param name="Actor">Part of the name of who has made the change.</param>
/// <param name="Entity">Kind of object.</param>
/// <param name="EntityId">Its internal number, or its name for the few objects that have one.</param>
/// <param name="Instrument">Code of an instrument: everything that concerns it, whatever the kind of object.</param>
public sealed record AuditFilter(DateOnly? From, DateOnly? To, string? Actor, string? Entity, string? EntityId, string? Instrument = null);

public sealed record AuditRow(
    long Id, DateTime At, string Actor, string Operation, string Entity, string EntityId, string? Before, string? After, string RequestId);

/// <param name="Rows">What has been found.</param>
/// <param name="Names">Names for the internal numbers in these rows.</param>
/// <param name="Instrument">The instrument that has been looked for. Null when nobody has asked for one, or when no instrument has that code.</param>
public sealed record AuditPage(PageOf<AuditRow> Rows, AuditNames Names, AuditInstrument? Instrument);

public sealed record AuditInstrument(int Id, string Code);

/// <summary>
/// What the internal numbers of the log stand for, as things are called today. The log itself keeps the numbers: they are what
/// has been recorded, and the names are only a way to read them.
/// </summary>
public sealed record AuditNames
{
    /// <summary>Fields that hold the number of something else, with its kind.</summary>
    public static IReadOnlyDictionary<string, string> References { get; } = new Dictionary<string, string>
    {
        ["TypeId"] = "InstrumentType",
        ["DepartmentId"] = "Department",
        ["LocationId"] = "Location",
        ["PersonId"] = "Person",
        ["InstrumentId"] = "Instrument",
        ["CalibrationId"] = "Calibration",
    };

    /// <summary>By kind of object and number. The name of a calibration is the number written on its certificate, if it has one.</summary>
    public IReadOnlyDictionary<(string Entity, int Id), string> Names { get; init; } = new Dictionary<(string, int), string>();

    /// <summary>The instrument of a calibration, of an assignment or of a change of condition.</summary>
    public IReadOnlyDictionary<(string Entity, int Id), int> Owners { get; init; } = new Dictionary<(string, int), int>();

    /// <summary>Requests that have moved several instruments together.</summary>
    public IReadOnlySet<string> Bulk { get; init; } = new HashSet<string>();

    public string? Of(string entity, int? id) => id is { } number ? Names.GetValueOrDefault((entity, number)) : null;

    /// <summary>The number of the row. Of the document 12/1, the one of its calibration. Null for the objects that have a name instead.</summary>
    public static int? NumberOf(AuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return int.TryParse(row.EntityId.Split('/')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>The instrument that a row concerns. Null when it concerns none.</summary>
    public int? InstrumentOf(AuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return NumberOf(row) is not { } id ? null : row.Entity switch
        {
            // The only document about one instrument is its card.
            "Instrument" or "Export" => id,
            "Calibration" or "CalibrationVoid" or "CalibrationDocument" => Owner("Calibration", id),
            "Assignment" or "InstrumentConditionChange" => Owner(row.Entity, id),
            _ => null,
        };
    }

    private int? Owner(string entity, int id) => Owners.TryGetValue((entity, id), out var instrument) ? instrument : null;
}

/// <summary>Reads the stored values of a row, whatever they are.</summary>
public static class AuditJson
{
    /// <returns>Null when the text is not an object. Empty when there is no text.</returns>
    public static Dictionary<string, JsonElement?>? Parse(string? json)
    {
        if (json is null)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (JsonElement?)p.Value.Clone())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static int? Number(JsonElement? value) => value is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var id) ? id : null;
}

/// <summary>Who has changed something last, and when.</summary>
public sealed record LastChange(string Actor, DateTime At);

public interface IAuditReader
{
    /// <param name="entity">Kind of object.</param>
    /// <param name="entityIds">All of them: without, a log that has none would be read from one end to the other.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Null when it has never been changed, or when the database does not answer.</returns>
    Task<LastChange?> LastChangeAsync(string entity, IReadOnlyList<string> entityIds, CancellationToken cancellationToken);

    Task<AuditPage> SearchAsync(AuditFilter filter, int page, CancellationToken cancellationToken);
}

/// <summary>Every section of the panel says who has changed it last (brief §9).</summary>
public sealed class ReadLastChange(ICaller caller, IAuditReader audit, IInstallationMonitor monitor)
{
    /// <param name="entity">Kind of object.</param>
    /// <param name="entityIds">All of them.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// Null when it has never been changed. Also without the database, whose pages must work all the same, and during a maintenance
    /// started by a program, which leaves nothing in the log: the last person there has nothing to do with it.
    /// </returns>
    public async Task<LastChange?> ExecuteAsync(string entity, IReadOnlyList<string> entityIds, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Administer);
        var status = await monitor.GetAsync(cancellationToken);
        return !status.DatabaseAvailable || (entity == "Installation" && status.MaintenanceOn && SetMaintenance.AutomaticStart(status.MaintenanceMessage) is not null)
            ? null
            : await audit.LastChangeAsync(entity, entityIds, cancellationToken);
    }
}

public sealed class SearchAudit(ICaller caller, IAuditReader audit)
{
    public Task<AuditPage> ExecuteAsync(AuditFilter filter, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        caller.Demand(Operation.Administer);
        DateOnly first = new(2000, 1, 1), last = new(2199, 12, 31);
        if (filter.From < first || filter.To < first || filter.From > last || filter.To > last)
        {
            throw new BusinessRuleException("Controlla l'anno delle date.");
        }

        return filter.From > filter.To
            ? throw new BusinessRuleException("La data iniziale è successiva a quella finale.")
            : audit.SearchAsync(filter, Math.Max(1, page), cancellationToken);
    }
}
