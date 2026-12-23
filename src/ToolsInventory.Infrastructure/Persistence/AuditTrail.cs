using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>Who is writing, why and when. It exists only while a guarded transaction is open.</summary>
internal sealed record WriteScope(Operation Operation, string ActorSid, string ActorName, string RequestId, DateTime Now);

/// <summary>Turns the pending changes into audit entries with the values before and after (FR-061).</summary>
internal static class AuditTrail
{
    /// <summary>Written by the program for itself. What people decide about them is audited where they decide it.</summary>
    private static readonly HashSet<Type> OwnLog = [typeof(AuditEntry), typeof(OutboxMail), typeof(ReminderSent), typeof(DataProtectionKey)];

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), // Readable accents; markup stays escaped.
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<AuditEntry> For(ChangeTracker tracker, WriteScope scope)
    {
        var entries = new List<AuditEntry>();
        foreach (var change in tracker.Entries().Where(e => !OwnLog.Contains(e.Metadata.ClrType)))
        {
            var (before, after) = change.State switch
            {
                EntityState.Added => (null, Values(change, p => p.CurrentValue, _ => true)),
                EntityState.Deleted => (Values(change, p => p.OriginalValue, _ => true), null),
                EntityState.Modified => (Values(change, p => p.OriginalValue, Changed), Values(change, p => p.CurrentValue, Changed)),
                _ => (null, null),
            };
            if (before is null && after is null)
            {
                if (change.State is EntityState.Added or EntityState.Deleted or EntityState.Modified)
                {
                    throw new InvalidOperationException($"A change to {change.Metadata.ClrType.Name} would leave no audit entry.");
                }

                continue;
            }

            entries.Add(new AuditEntry
            {
                At = scope.Now,
                ActorSid = scope.ActorSid,
                ActorName = scope.ActorName,
                Operation = scope.Operation.ToString(),
                Entity = change.Metadata.ClrType.Name,
                EntityId = string.Join('/', change.Properties.Where(p => p.Metadata.IsPrimaryKey())
                    .Select(p => Convert.ToString(p.CurrentValue, CultureInfo.InvariantCulture))),
                Before = before,
                After = after,
                RequestId = scope.RequestId,
            });
        }

        return entries;
    }

    /// <summary>For the only write that does not go through the change tracker: the content of a document.</summary>
    public static AuditEntry ForDocument(CalibrationDocument document, WriteScope scope) => new()
    {
        At = scope.Now,
        ActorSid = scope.ActorSid,
        ActorName = scope.ActorName,
        Operation = scope.Operation.ToString(),
        Entity = nameof(CalibrationDocument),
        EntityId = string.Create(CultureInfo.InvariantCulture, $"{document.CalibrationId}/{document.Number}"),
        After = ToJson(new Dictionary<string, object?>
        {
            [nameof(document.FileName)] = document.FileName,
            [nameof(document.ContentType)] = document.ContentType,
            [nameof(document.Size)] = document.Size,
            [nameof(document.Sha256)] = Convert.ToHexStringLower(document.Sha256),
        }),
        RequestId = scope.RequestId,
    };

    /// <summary>Data that has left the application (brief §5.7): what and how much, never the content.</summary>
    public static AuditEntry ForExport(ExportRecord record, WriteScope scope) => new()
    {
        At = scope.Now,
        ActorSid = scope.ActorSid,
        ActorName = scope.ActorName,
        Operation = scope.Operation.ToString(),
        Entity = "Export",
        EntityId = record.Id,
        After = ToJson(new Dictionary<string, object?>
        {
            [nameof(record.Title)] = record.Title,
            [nameof(record.Format)] = record.Format,
            [nameof(record.Filters)] = record.Filters,
            [nameof(record.Columns)] = record.Columns,
            [nameof(record.Rows)] = record.Rows,
        }),
        RequestId = scope.RequestId,
    };

    private static string ToJson(Dictionary<string, object?> values) => JsonSerializer.Serialize(values, Json);

    private static bool Changed(PropertyEntry property)
    {
        if (!property.IsModified)
        {
            return false;
        }

        // Update() on an object read without tracking marks everything as modified, but the previous values are lost.
        if (property.Metadata.ClrType != typeof(byte[]) && Equals(property.OriginalValue, property.CurrentValue))
        {
            throw new InvalidOperationException(
                $"The previous value of {property.EntityEntry.Metadata.ClrType.Name}.{property.Metadata.Name} is unknown: read the row with AsTracking() and then change it.");
        }

        return true;
    }

    private static string? Values(EntityEntry change, Func<PropertyEntry, object?> value, Func<PropertyEntry, bool> include)
    {
        // Row versions change by themselves. Of other binary values only the size is worth writing down.
        var values = change.Properties
            .Where(p => !(p.Metadata.IsConcurrencyToken && p.Metadata.ClrType == typeof(byte[])) && include(p))
            .ToDictionary(p => p.Metadata.Name, p => value(p) is byte[] bytes ? $"{bytes.Length} bytes" : value(p));
        return values.Count == 0 ? null : ToJson(values);
    }
}
