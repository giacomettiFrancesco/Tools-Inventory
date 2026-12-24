using System.Globalization;
using System.Text.Json;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Web;

/// <param name="Field">Name of the field.</param>
/// <param name="Before">Previous value. Null when there was nothing.</param>
/// <param name="After">New value. Null when there is nothing any more.</param>
public sealed record AuditChange(string Field, string? Before, string? After);

/// <summary>
/// The audit log in words. What is stored are the names of the code, which never change; here they become Italian. A name that
/// is not known is shown as it is, and the page always offers the stored data too.
/// </summary>
public static class AuditText
{
    private const string Empty = "(vuoto)";

    /// <summary>Days. Another text that looks like one, such as a serial number, stays as it was written.</summary>
    private static readonly HashSet<string> Days = ["Date", "FirstDueDate", "ConditionSince", "Since"];

    private static readonly Dictionary<string, string> Operations = new()
    {
        [nameof(Operation.ChooseTheme)] = "Scelta del tema",
        [nameof(Operation.Export)] = "Esportazione",
        [nameof(Operation.ManageOwnTemplates)] = "Modelli personali",
        [nameof(Operation.RecordCalibration)] = "Registrazione di una taratura",
        [nameof(Operation.ManageInstruments)] = "Gestione degli strumenti",
        [nameof(Operation.VoidCalibration)] = "Annullo di una taratura",
        [nameof(Operation.ManageSharedTemplates)] = "Modelli condivisi",
        [nameof(Operation.Administer)] = "Amministrazione",
        [nameof(Operation.AlignPeople)] = "Allineamento delle persone",
        [nameof(Operation.SendMail)] = "Invio delle mail",
        [nameof(Operation.ImportHistory)] = "Import dello storico",
    };

    private static readonly Dictionary<string, string> ObjectNames = new()
    {
        ["Instrument"] = "Strumento",
        ["InstrumentConditionChange"] = "Cambio di condizione",
        ["Calibration"] = "Taratura",
        ["CalibrationDocument"] = "Certificato",
        ["CalibrationVoid"] = "Annullo",
        ["Assignment"] = "Responsabile",
        ["Person"] = "Persona",
        ["InstrumentType"] = "Tipo di strumento",
        ["Department"] = "Reparto",
        ["Location"] = "Ubicazione",
        ["RoleMapping"] = "Ruolo",
        ["Setting"] = "Impostazioni",
        ["Installation"] = "Installazione",
        ["AppearanceRow"] = "Aspetto",
        ["AppearanceImage"] = "Immagine dell'aspetto",
        ["UserPreference"] = "Preferenza personale",
        ["ExportTemplateRow"] = "Modello di esportazione",
        ["Export"] = "Esportazione",
    };

    /// <summary>With the name of the object in front when the same name means something else elsewhere.</summary>
    private static readonly Dictionary<string, string> Fields = new()
    {
        ["Code"] = "Codice",
        ["Description"] = "Descrizione",
        ["TypeId"] = "Tipo (n. interno)",
        ["DepartmentId"] = "Reparto (n. interno)",
        ["LocationId"] = "Ubicazione (n. interno)",
        ["Manufacturer"] = "Costruttore",
        ["Model"] = "Modello",
        ["Serial"] = "Matricola",
        ["Range"] = "Campo di misura",
        ["Resolution"] = "Risoluzione",
        ["SubjectToCalibration"] = "Soggetto a taratura",
        ["IntervalMonths"] = "Intervallo (mesi)",
        ["FirstDueDate"] = "Prima scadenza",
        ["Condition"] = "Condizione",
        ["ConditionSince"] = "Condizione dal",
        ["ConditionNote"] = "Nota sulla condizione",
        ["Notes"] = "Note",
        ["LegacyId"] = "Codice nel vecchio applicativo",
        ["InstrumentConditionChange.From"] = "Da",
        ["InstrumentConditionChange.To"] = "A",
        ["Since"] = "Dal",
        ["Reason"] = "Motivo",
        ["InstrumentId"] = "Strumento (n. interno)",
        ["Number"] = "Numero",
        ["Date"] = "Data",
        ["InTolerance"] = "Esito",
        ["Suitable"] = "Decisione",
        ["OperatorName"] = "Operatore",
        ["Origin"] = "Origine",
        ["CalibrationId"] = "Taratura (n. interno)",
        ["FileName"] = "Nome del file",
        ["ContentType"] = "Formato",
        ["Size"] = "Dimensione (byte)",
        ["Sha256"] = "Impronta",
        ["PersonId"] = "Persona (n. interno)",
        ["PersonNameSnapshot"] = "Nome",
        ["EndedAt"] = "Fino al",
        ["DisplayName"] = "Nome",
        ["Mail"] = "Mail",
        ["Department"] = "Reparto",
        ["AccountState"] = "Account",
        ["Name"] = "Nome",
        ["IsActive"] = "In uso",
        ["DefaultIntervalMonths"] = "Intervallo previsto (mesi)",
        ["Role"] = "Ruolo",
        ["GroupName"] = "Gruppo",
        ["GroupSid"] = "Identificativo del gruppo",
        ["Section"] = "Sezione",
        ["Value"] = "Valore",
        ["Secret"] = "Password",
        ["MaintenanceOn"] = "Manutenzione",
        ["MaintenanceMessage"] = "Messaggio",
        ["ActiveHost"] = "Server attivo",
        ["ActivationEpoch"] = "Attivazione",
        ["RetiredAt"] = "Ritirato il",
        ["IsTestCopy"] = "Ambiente di prova",
        ["ServerSettings"] = "Risposte di Setup",
        ["AppName"] = "Nome dell'applicativo",
        ["CompanyName"] = "Azienda",
        ["FooterText"] = "Testo a piè di pagina",
        ["PrimaryColor"] = "Colore principale",
        ["AccentColor"] = "Colore d'accento",
        ["HeaderColor"] = "Colore della testata",
        ["LogoId"] = "Logo (n. interno)",
        ["DarkLogoId"] = "Logo per il tema scuro (n. interno)",
        ["IconId"] = "Icona (n. interno)",
        ["DefaultTheme"] = "Tema iniziale",
        ["Theme"] = "Tema",
        ["Font"] = "Carattere",
        ["Content"] = "Contenuto",
        ["Format"] = "Formato",
        ["Height"] = "Altezza",
        ["Width"] = "Larghezza",
        ["Definition"] = "Contenuto",
        ["IsShared"] = "Condiviso",
        ["OwnerName"] = "Proprietario",
        ["Title"] = "Titolo",
        ["Filters"] = "Filtri",
        ["Columns"] = "Colonne",
        ["Rows"] = "Righe",
        // Inside the settings.
        [nameof(Rules.DueSoonDays)] = "In scadenza da (giorni prima)",
        [nameof(Rules.ReminderDaysBefore)] = "Promemoria (giorni prima)",
        [nameof(Rules.ReminderRepeatDays)] = "Ripetizione se scaduto (giorni)",
        [nameof(Rules.ManagerAddresses)] = "Indirizzi dei gestori",
        [nameof(Rules.MaximumDocumentMegabytes)] = "Limite dei PDF (MB)",
        [nameof(Rules.MailOn)] = "Mail accese",
        [nameof(MailServer.Server)] = "Server",
        [nameof(MailServer.Port)] = "Porta",
        [nameof(MailServer.Encryption)] = "Cifratura",
        [nameof(MailServer.Sender)] = "Mittente",
        [nameof(MailServer.UserName)] = "Utente",
        ["Header"] = "Intestazione",
        ["Footer"] = "Piè di pagina",
    };

    /// <summary>They repeat who, when and which row, that the page already shows. They stay in the stored data.</summary>
    private static readonly HashSet<string> Repeated =
    [
        "Id", "Sid", "ObjectGuid", "OperatorSid", "AuthorSid", "OwnerSid", "RequestId", "CreatedAt", "ChangedAt", "ChangedBy", "SavedAt", "PublishedAt", "PublishedBy", "VoidedAt", "VoidedBy",
        "StartedAt", "AssignedBy", "InstallationId",
    ];

    /// <summary>For the filter, in alphabetical order.</summary>
    public static IEnumerable<(string Name, string Label)> Objects { get; } = [.. ObjectNames.Select(o => (o.Key, o.Value)).OrderBy(o => o.Value, StringComparer.CurrentCulture)];

    public static bool Knows(string entity, string field) => Repeated.Contains(field) || Fields.ContainsKey($"{entity}.{field}") || Fields.ContainsKey(field);

    public static string OperationName(string name) => Operations.GetValueOrDefault(name, name);

    public static string ObjectName(AuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var id = row.Entity == "RoleMapping" && Enum.TryParse<AppRole>(row.EntityId, out var role) ? RoleName(role)
            : row.Entity == "Setting" ? row.EntityId switch { "rules" => "regole", "mail" => "posta", "documents" => "documenti", "connection" => "database", _ => row.EntityId }
            : row.EntityId;
        return $"{ObjectNames.GetValueOrDefault(row.Entity, row.Entity)} {id}";
    }

    public static string RoleName(AppRole role) => role switch
    {
        AppRole.Reader => "Lettore",
        AppRole.Operator => "Operatore",
        AppRole.Manager => "Gestore",
        _ => "Amministratore",
    };

    /// <summary>Only what is different. Empty when nothing can be said better than with the stored data.</summary>
    public static IReadOnlyList<AuditChange> Changes(AuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Parse(row.Before) is not { } before || Parse(row.After) is not { } after)
        {
            return [];
        }

        var changes = new List<AuditChange>();
        foreach (var name in before.Keys.Union(after.Keys).Where(n => !Repeated.Contains(n)))
        {
            var (old, now) = (before.GetValueOrDefault(name), after.GetValueOrDefault(name));
            // A setting is a text with fields of its own.
            if (name is "Value" && (old is not null || now is not null) && Inside(old) is { } oldFields && Inside(now) is { } newFields)
            {
                changes.AddRange(oldFields.Keys.Union(newFields.Keys).Select(n => Change("", n, oldFields.GetValueOrDefault(n), newFields.GetValueOrDefault(n))).OfType<AuditChange>());
            }
            else if (Change(row.Entity, name, old, now) is { } change)
            {
                changes.Add(change);
            }
        }

        return changes;

        AuditChange? Change(string entity, string name, JsonElement? old, JsonElement? now)
        {
            var label = Fields.GetValueOrDefault($"{entity}.{name}") ?? Fields.GetValueOrDefault(name, name);
            if (name == "Secret")
            {
                // What matters is that there is one: neither its value nor its length is ever shown.
                var isThere = now is { ValueKind: JsonValueKind.String };
                return row.Before is not null ? new AuditChange(label, null, isThere ? "cambiata" : "tolta") : isThere ? new AuditChange(label, null, "impostata") : null;
            }

            if (old is { } one && now is { } other && JsonElement.DeepEquals(one, other))
            {
                return null;
            }

            var (first, second) = (Text(name, old), Text(name, now));
            // Of a new row, the empty fields say nothing.
            return (row.Before is null && second is null or Empty) || (row.After is null && first is null or Empty) ? null : new AuditChange(label, first, second);
        }
    }

    private static Dictionary<string, JsonElement?>? Parse(string? json)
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

    private static Dictionary<string, JsonElement?>? Inside(JsonElement? value) => value is not { } given ? []
        : given.ValueKind == JsonValueKind.String ? Parse(given.GetString()) : null;

    private static string? Text(string field, JsonElement? value) => value is not { } given ? null : (field, given.ValueKind) switch
    {
        ("InTolerance", _) => Labels.Result(Yes(given)),
        ("Suitable", _) => Labels.Decision(Yes(given)),
        (_, JsonValueKind.Null) => Empty,
        (_, JsonValueKind.True) => "sì",
        (_, JsonValueKind.False) => "no",
        (_, JsonValueKind.Array) => given.GetArrayLength() == 0 ? Empty : string.Join(", ", given.EnumerateArray().Select(v => v.ToString())),
        (_, JsonValueKind.String) => Word(field, given.GetString()!),
        _ => given.ToString(),
    };

    private static bool? Yes(JsonElement value) => value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    private static string Word(string field, string value) => field switch
    {
        _ when value.Length == 0 => Empty,
        "Condition" or "From" or "To" when Enum.TryParse<InstrumentCondition>(value, out var condition) => Labels.Of(condition),
        "Origin" when Enum.TryParse<CalibrationOrigin>(value, out var origin) => origin == CalibrationOrigin.Imported ? "importata" : "registrata qui",
        "AccountState" when Enum.TryParse<AccountState>(value, out var state) => Display.Problem(state) ?? "attivo",
        "Role" when Enum.TryParse<AppRole>(value, out var role) => RoleName(role),
        "Theme" or "DefaultTheme" when Enum.TryParse<ThemeMode>(value, out var theme) => theme switch { ThemeMode.Light => "chiaro", ThemeMode.Dark => "scuro", _ => "come il sistema" },
        "Encryption" when Enum.TryParse<MailEncryption>(value, out var encryption) => encryption switch { MailEncryption.StartTls => "STARTTLS", MailEncryption.Tls => "TLS", _ => "nessuna" },
        _ when Days.Contains(field) && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) => Display.Date(date),
        // The instants are written in UTC, without saying it.
        "EndedAt" or "RetiredAt" when DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant) => Display.Time(instant),
        _ => value,
    };
}
