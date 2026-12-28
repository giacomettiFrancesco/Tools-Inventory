using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Mail;

/// <summary>One row for each section, as JSON. The password is in a column of its own, so the audit shows only its size.</summary>
public sealed class PanelSettingsStore(InventoryDbContext db, ICaller caller, TimeProvider time) : IPanelSettings
{
    internal const string MailServerSection = "mail";
    private const string RulesSection = "rules";
    private const string DocumentsSection = "documents";
    private const string WarningsSection = "warnings";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public Task<Stored<Rules>> ReadRulesAsync(CancellationToken cancellationToken) => ReadAsync<Rules>(db, RulesSection, cancellationToken);

    public Task<Stored<MailServer>> ReadMailServerAsync(CancellationToken cancellationToken) => ReadAsync<MailServer>(db, MailServerSection, cancellationToken);

    public Task<Stored<DocumentTexts>> ReadDocumentTextsAsync(CancellationToken cancellationToken) => ReadAsync<DocumentTexts>(db, DocumentsSection, cancellationToken);

    public Task SaveAsync(DocumentTexts texts, string version, CancellationToken cancellationToken) =>
        SaveAsync(DocumentsSection, JsonSerializer.Serialize(texts, Json), null, false, version, cancellationToken);

    public Task<Stored<AcceptedWarnings>> ReadAcceptedWarningsAsync(CancellationToken cancellationToken) => ReadAsync<AcceptedWarnings>(db, WarningsSection, cancellationToken);

    public Task SaveAsync(AcceptedWarnings warnings, string version, CancellationToken cancellationToken) =>
        SaveAsync(WarningsSection, JsonSerializer.Serialize(warnings, Json), null, false, version, cancellationToken);

    /// <inheritdoc cref="RulesAsync"/>
    internal static async Task<IReadOnlyList<AcceptedWarning>> AcceptedWarningsAsync(InventoryDbContext db, CancellationToken cancellationToken) =>
        (await ReadAsync<AcceptedWarnings>(db, WarningsSection, cancellationToken)).Value.Warnings;

    /// <summary>For whoever has a database context of its own.</summary>
    internal static async Task<Rules> RulesAsync(InventoryDbContext db, CancellationToken cancellationToken) =>
        (await ReadAsync<Rules>(db, RulesSection, cancellationToken)).Value;

    /// <summary>For the queries that need the window of "due soon".</summary>
    internal static async Task<int> DueSoonDaysAsync(InventoryDbContext db, CancellationToken cancellationToken) =>
        (await RulesAsync(db, cancellationToken)).DueSoonDays;

    public Task SaveAsync(Rules rules, string version, CancellationToken cancellationToken) =>
        SaveAsync(RulesSection, JsonSerializer.Serialize(rules, Json), null, false, version, cancellationToken);

    public Task SaveAsync(MailServer server, byte[]? secret, bool keepSecret, string version, CancellationToken cancellationToken) =>
        SaveAsync(MailServerSection, JsonSerializer.Serialize(server, Json), secret, keepSecret, version, cancellationToken);

    private async Task SaveAsync(string section, string value, byte[]? secret, bool keepSecret, string version, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var row = await db.Settings.AsTracking().SingleOrDefaultAsync(s => s.Section == section, cancellationToken);
        if (VersionOf(row) != version)
        {
            throw new ConcurrentChangeException(new InvalidOperationException($"The section {section} has another version."));
        }

        if (row is null)
        {
            db.Settings.Add(new Setting { Section = section, Value = value, Secret = secret, ChangedBy = caller.Name, ChangedAt = now });
            return;
        }

        (row.Value, row.ChangedBy, row.ChangedAt) = (value, caller.Name, now);
        if (!keepSecret)
        {
            row.Secret = secret;
        }
    }

    private static async Task<Stored<T>> ReadAsync<T>(InventoryDbContext db, string section, CancellationToken cancellationToken)
        where T : new()
    {
        var row = await db.Settings.SingleOrDefaultAsync(s => s.Section == section, cancellationToken);
        var value = row is null ? new T() : JsonSerializer.Deserialize<T>(row.Value, Json) ?? new T();
        return new Stored<T>(value, VersionOf(row), row?.Secret is not null);
    }

    private static string VersionOf(Setting? row) => row is null ? "" : Convert.ToBase64String(row.RowVersion);
}
