using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>Who is writing, why and when. It exists only while a guarded transaction is open.</summary>
internal sealed record WriteScope(Operation Operation, string ActorSid, string ActorName, string RequestId, DateTime Now);

/// <summary>Turns the pending changes into audit entries with the values before and after (FR-061).</summary>
internal static class AuditTrail
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), // Readable accents; markup stays escaped.
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<AuditEntry> For(ChangeTracker tracker, WriteScope scope)
    {
        var entries = new List<AuditEntry>();
        foreach (var change in tracker.Entries().Where(e => e.Entity is not AuditEntry))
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

    private static bool Changed(PropertyEntry property) =>
        property.IsModified && !Equals(property.OriginalValue, property.CurrentValue);

    private static string? Values(EntityEntry change, Func<PropertyEntry, object?> value, Func<PropertyEntry, bool> include)
    {
        // Binary values (row versions, documents) say nothing to a reader and would bloat the log.
        var values = change.Properties
            .Where(p => p.Metadata.ClrType != typeof(byte[]) && include(p))
            .ToDictionary(p => p.Metadata.Name, value);
        return values.Count == 0 ? null : JsonSerializer.Serialize(values, Json);
    }
}
