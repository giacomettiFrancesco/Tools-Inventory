using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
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

/// <param name="Text">What has been changed. Null when it is the instrument itself.</param>
/// <param name="InstrumentId">The instrument it concerns, if any.</param>
/// <param name="InstrumentCode">Its code of today. Null when it is not there any more.</param>
public sealed record AuditObject(string? Text, int? InstrumentId, string? InstrumentCode);

/// <summary>
/// The audit log in words. What is stored are the names of the code, which never change; here they become Italian. A name that
/// is not known is shown as it is, and the page always offers the stored data too.
/// </summary>
public static class AuditText
{
    private const string Empty = "(vuoto)";

    private static readonly JsonSerializerOptions DefinitionJson = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Days. Another text that looks like one, such as a serial number, stays as it was written.</summary>
    private static readonly HashSet<string> Days = ["Date", "FirstDueDate", "ConditionSince", "Since", "LoanReturn"];

    /// <summary>One of these changes alone when the condition stays the same.</summary>
    private static readonly string[] AboutCondition = ["ConditionSince", "ConditionNote", "LoanTo", "LoanReturn"];

    /// <summary>When the object does not say more: see the other <see cref="OperationName(AuditRow, AuditNames)"/>.</summary>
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
        ["TypeId"] = "Tipo",
        ["DepartmentId"] = "Reparto",
        ["LocationId"] = "Ubicazione",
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
        ["LoanTo"] = "In prestito a",
        ["LoanReturn"] = "Rientro previsto",
        ["Notes"] = "Note",
        ["LegacyId"] = "Codice nel vecchio applicativo",
        ["InstrumentConditionChange.From"] = "Da",
        ["InstrumentConditionChange.To"] = "A",
        ["Since"] = "Dal",
        ["Reason"] = "Motivo",
        ["InstrumentId"] = "Strumento",
        ["Number"] = "Numero",
        ["Date"] = "Data",
        ["InTolerance"] = "Esito",
        ["Suitable"] = "Decisione",
        ["OperatorName"] = "Operatore",
        ["Origin"] = "Origine",
        ["CalibrationId"] = "Taratura",
        ["FileName"] = "Nome del file",
        ["ContentType"] = "Formato",
        ["Size"] = "Dimensione (byte)",
        ["Sha256"] = "Impronta",
        ["PersonId"] = "Persona",
        ["PersonNameSnapshot"] = "Nome",
        ["StartedAt"] = "Dal",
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
        [nameof(Rules.ManagerAddresses)] = "Indirizzi per riepilogo e avvisi",
        [nameof(Rules.MaximumDocumentMegabytes)] = "Limite dei PDF (MB)",
        [nameof(Rules.MailOn)] = "Mail accese",
        [nameof(MailServer.Server)] = "Server",
        [nameof(MailServer.Port)] = "Porta",
        [nameof(MailServer.Encryption)] = "Cifratura",
        [nameof(MailServer.Sender)] = "Mittente",
        [nameof(MailServer.UserName)] = "Utente",
        [nameof(AcceptedWarnings.Warnings)] = "Attenzioni accettate",
        ["Database"] = "Database",
        ["From"] = "Connessione precedente",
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

    /// <summary>What has been done, as precisely as the row says it.</summary>
    public static string OperationName(AuditRow row, AuditNames names)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(names);
        var (isNew, isGone) = (row.Before is null, row.After is null);
        var after = AuditJson.Parse(row.After) ?? [];
        var exact = (row.Operation, row.Entity) switch
        {
            (nameof(Operation.ManageInstruments), "Instrument") => isNew ? "Creazione dello strumento"
                : after.ContainsKey("Condition") ? "Cambio di condizione"
                : AboutCondition.Any(after.ContainsKey) ? "Aggiornamento della condizione" : "Modifica dei dati",
            (nameof(Operation.ManageInstruments), "InstrumentConditionChange") =>
                after.TryGetValue("From", out var from) && after.TryGetValue("To", out var to) && from?.ToString() == to?.ToString() ? "Aggiornamento della condizione" : "Cambio di condizione",
            (nameof(Operation.ManageInstruments), "Assignment") when !isNew && !after.ContainsKey("EndedAt") => "Correzione di un periodo",
            (nameof(Operation.ManageInstruments), "Assignment") => names.Bulk.Contains(row.RequestId) ? "Riassegnazione in blocco" : "Cambio di responsabile",
            (nameof(Operation.ManageInstruments), "Person") => isNew ? "Aggiunta di una persona" : "Aggiornamento di una persona",
            (nameof(Operation.ManageInstruments), "InstrumentType" or "Department" or "Location") => isNew ? "Nuova voce di un elenco" : "Modifica di una voce di un elenco",
            (nameof(Operation.RecordCalibration), "CalibrationDocument") => "Certificato allegato a una taratura",
            (nameof(Operation.Export), "Export") => row.EntityId == "list" ? "Esportazione di un elenco" : "Esportazione della scheda",
            (nameof(Operation.ManageOwnTemplates), _) => isNew ? "Nuovo modello personale" : isGone ? "Eliminazione di un modello personale" : "Modifica di un modello personale",
            (nameof(Operation.ManageSharedTemplates), _) => isNew ? "Nuovo modello condiviso" : isGone ? "Eliminazione di un modello condiviso" : "Modifica di un modello condiviso",
            (nameof(Operation.Administer), "RoleMapping") => isNew ? "Gruppo assegnato a un ruolo" : isGone ? "Gruppo tolto da un ruolo" : "Cambio del gruppo di un ruolo",
            (nameof(Operation.Administer), "Setting") => row.EntityId switch
            {
                "rules" => "Cambio delle regole",
                "mail" => "Cambio della posta",
                "documents" => "Cambio dei testi dei documenti",
                "connection" => "Cambio del database",
                "warnings" => "Attenzioni accettate nella Panoramica",
                _ => "Cambio delle impostazioni",
            },
            (nameof(Operation.Administer), "Installation") when after.TryGetValue("MaintenanceOn", out var on) => on is { } state && Yes(state) == true ? "Inizio della manutenzione" : "Fine della manutenzione",
            (nameof(Operation.Administer), "Installation") => "Cambio del messaggio di manutenzione",
            (nameof(Operation.Administer), "AppearanceRow") when isGone =>
                (AuditJson.Parse(row.Before) ?? []).GetValueOrDefault("PublishedAt") is { ValueKind: JsonValueKind.String } ? "Eliminazione di una vecchia versione dell'aspetto" : "Eliminazione della bozza dell'aspetto",
            (nameof(Operation.Administer), "AppearanceRow") when isNew => after.GetValueOrDefault("PublishedAt") is { ValueKind: JsonValueKind.String } ? "Pubblicazione dell'aspetto" : "Nuova bozza dell'aspetto",
            (nameof(Operation.Administer), "AppearanceRow") => "Modifica della bozza dell'aspetto",
            (nameof(Operation.Administer), "AppearanceImage") => isGone ? "Eliminazione di un'immagine dell'aspetto" : "Nuova immagine dell'aspetto",
            _ => null,
        };
        return exact ?? OperationName(row.Operation);
    }

    /// <summary>What has been changed, with the names that people know. The internal number is said only when there is nothing better.</summary>
    public static AuditObject ObjectOf(AuditRow row, AuditNames names)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(names);
        var instrument = names.InstrumentOf(row);
        return new AuditObject(row.Entity == "Instrument" && instrument is not null ? null : TextOf(row, names), instrument, names.Of("Instrument", instrument));
    }

    private static string TextOf(AuditRow row, AuditNames names)
    {
        var kind = ObjectNames.GetValueOrDefault(row.Entity, row.Entity);
        var id = AuditNames.NumberOf(row);
        switch (row.Entity)
        {
            case "Calibration" or "CalibrationVoid" or "CalibrationDocument" when id is not null:
                var calibration = names.Of("Calibration", id) switch { null => $"taratura {Internal(id.Value)}", "" => "taratura senza numero", var written => $"taratura {written}" };
                return row.Entity switch
                {
                    "Calibration" => char.ToUpperInvariant(calibration[0]) + calibration[1..],
                    "CalibrationVoid" => $"Annullo, {calibration}",
                    _ => $"Certificato {row.EntityId.Split('/')[^1]}, {calibration}",
                };
            case "Assignment" when names.Of(row.Entity, id) is { } person:
                return $"{kind} {person}";
            case "Assignment" or "InstrumentConditionChange" when names.InstrumentOf(row) is not null:
                return kind;
            case "RoleMapping" when Enum.TryParse<AppRole>(row.EntityId, out var role):
                return $"{kind} {Display.Label(role)}";
            case "Setting":
                return $"{kind} {SectionName(row.EntityId)}";
            case "Export":
                return row.EntityId == "list" ? "Elenco" : "Scheda";
            // There is only one, or it belongs to who has made the change.
            case "Installation" or "UserPreference":
                return kind;
            default:
                return names.Of(row.Entity, id) is { Length: > 0 } name ? $"{kind} {name}"
                    : id is { } number && ObjectNames.ContainsKey(row.Entity) ? $"{kind} {Internal(number)}" : $"{kind} {row.EntityId}";
        }
    }

    private static string SectionName(string section) => section switch { "rules" => "regole", "mail" => "posta", "documents" => "documenti", "connection" => "database", "warnings" => "attenzioni accettate", _ => section };

    private static string Internal(int id) => string.Create(CultureInfo.InvariantCulture, $"(numero interno {id})");

    /// <summary>Only what is different. Empty when nothing can be said better than with the stored data.</summary>
    public static IReadOnlyList<AuditChange> Changes(AuditRow row, AuditNames names)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(names);
        if (AuditJson.Parse(row.Before) is not { } before || AuditJson.Parse(row.After) is not { } after)
        {
            return [];
        }

        var changes = new List<AuditChange>();
        foreach (var name in before.Keys.Union(after.Keys).Where(n => (!Repeated.Contains(n) || IsCorrected(n)) && !IsSaidAlready(n)))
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

        // The start of a period is the moment of the row, unless it is moved afterwards.
        bool IsCorrected(string name) => name == "StartedAt" && row.Before is not null && row.After is not null;

        // The object already says which instrument and which calibration; a period has the name that the person had then.
        bool IsSaidAlready(string name) => name switch
        {
            "InstrumentId" => names.Of("Instrument", names.InstrumentOf(row)) is not null,
            "CalibrationId" => names.InstrumentOf(row) is not null,
            "PersonId" => after.ContainsKey("PersonNameSnapshot"),
            _ => false,
        };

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

            var (first, second) = (Text(name, old, names), Text(name, now, names));
            // Of a new row, the empty fields say nothing.
            return (row.Before is null && second is null or Empty) || (row.After is null && first is null or Empty) ? null : new AuditChange(label, first, second);
        }
    }


    private static Dictionary<string, JsonElement?>? Inside(JsonElement? value) => value is not { } given ? []
        : given.ValueKind == JsonValueKind.String ? AuditJson.Parse(given.GetString()) : null;

    private static string? Text(string field, JsonElement? value, AuditNames names) => value is not { } given ? null : (field, given.ValueKind) switch
    {
        (_, JsonValueKind.Number) when AuditNames.References.TryGetValue(field, out var entity) && AuditJson.Number(given) is { } id => names.Of(entity, id) is { Length: > 0 } name ? name : Internal(id),
        ("InTolerance", _) => Labels.Result(Yes(given)),
        ("Suitable", _) => Labels.Decision(Yes(given)),
        (_, JsonValueKind.Null) => Empty,
        (_, JsonValueKind.True) => "sì",
        (_, JsonValueKind.False) => "no",
        (nameof(AcceptedWarnings.Warnings), JsonValueKind.Array) when given.Deserialize<AcceptedWarning[]>() is { Length: > 0 } warnings => string.Join(" ", warnings.Select(w => $"{w.Component}: {w.Detail}")),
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
        "Role" when Enum.TryParse<AppRole>(value, out var role) => Display.Label(role),
        "Theme" or "DefaultTheme" when Enum.TryParse<ThemeMode>(value, out var theme) => theme switch { ThemeMode.Light => "chiaro", ThemeMode.Dark => "scuro", _ => "come il sistema" },
        "Section" => SectionName(value),
        "Definition" => Definition(value) ?? value,
        "Format" => value switch { "Xlsx" => "Excel", "Pdf" or "Csv" or "Png" or "Jpeg" => value.ToUpperInvariant(), _ => value },
        "ContentType" when value == CalibrationDocument.Pdf => "PDF",
        "Font" when Enum.TryParse<FontChoice>(value, out var font) => font switch { FontChoice.SourceSans => "Source Sans 3", FontChoice.PlexSans => "IBM Plex Sans", _ => "quello del sistema" },
        "Content" when value.EndsWith(" bytes", StringComparison.Ordinal) => value[..^1],
        "Encryption" when Enum.TryParse<MailEncryption>(value, out var encryption) => encryption switch { MailEncryption.StartTls => "STARTTLS", MailEncryption.Tls => "TLS", _ => "nessuna" },
        _ when Days.Contains(field) && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) => Display.Date(date),
        // The instants are written in UTC, without saying it.
        "StartedAt" or "EndedAt" or "RetiredAt" when DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant) => Display.Time(instant),
        _ => value,
    };

    /// <summary>What a template exports, in one line. Null when it is not one.</summary>
    private static string? Definition(string json)
    {
        try
        {
            if (JsonSerializer.Deserialize<ExportDefinition>(json, DefinitionJson) is not { } definition)
            {
                return null;
            }

            var columns = definition.Columns.Select(c => FieldCatalog.Find(c)?.Label ?? c);
            var conditions = definition.Conditions.Select(c => FieldCatalog.Find(c.Field)?.Label ?? c.Field).ToList();
            return $"titolo {definition.Title}; condizioni su {(conditions.Count == 0 ? "nulla" : string.Join(", ", conditions))}; colonne {string.Join(", ", columns)}; "
                + $"in ordine di {Labels.Of(definition.Sort)}{(definition.Descending ? " al contrario" : "")}; pagina {(definition.Landscape ? "orizzontale" : "verticale")}";
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
