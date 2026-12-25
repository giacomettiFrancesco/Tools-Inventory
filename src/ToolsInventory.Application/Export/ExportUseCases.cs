using System.Globalization;
using System.Text;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Export;

/// <summary>A calibration in the history, voided ones included.</summary>
public sealed record HistoryRow
{
    public required string Code { get; init; }
    public required string Description { get; init; }
    public required DateOnly Date { get; init; }
    public required bool? InTolerance { get; init; }
    public required bool? Suitable { get; init; }
    public required string? Operator { get; init; }
    public required string? Notes { get; init; }
    public required int? Number { get; init; }
    public required IReadOnlyList<string> Documents { get; init; }
    public required string? VoidReason { get; init; }
}

/// <param name="Id">What has been exported, for the audit: "list" or the identifier of an instrument.</param>
/// <param name="Title">Title.</param>
/// <param name="Format">Format.</param>
/// <param name="Filters">Filters in words.</param>
/// <param name="Columns">Columns.</param>
/// <param name="Rows">Rows written, in every section.</param>
public sealed record ExportRecord(string Id, string Title, string Format, string Filters, IReadOnlyList<string> Columns, int Rows);

public interface IExportStore
{
    Task<PageOf<ExportRow>> PreviewAsync(ExportDefinition definition, int page, DateOnly today, CancellationToken cancellationToken);

    /// <param name="definition">What and in which order.</param>
    /// <param name="only">Among the instruments found, only these. Null means all.</param>
    /// <param name="maximum">Stops after this number of rows.</param>
    /// <param name="today">Today.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<ExportRow>> ReadAsync(
        ExportDefinition definition, IReadOnlyCollection<int>? only, int maximum, DateOnly today, CancellationToken cancellationToken);

    Task<int> CountHistoryAsync(IReadOnlyCollection<int> instrumentIds, CancellationToken cancellationToken);

    /// <summary>By code, from the most recent. Streamed: it can be long.</summary>
    IAsyncEnumerable<HistoryRow> ReadHistoryAsync(IReadOnlyCollection<int> instrumentIds);

    /// <summary>To be called inside a unit of work: writes in the audit that data has left the application.</summary>
    void Record(ExportRecord record);
}

/// <summary>Texts of the documents only (FR-040).</summary>
public sealed record DocumentTexts
{
    public const int MaximumLength = 200;

    public string? Header { get; init; }
    public string? Footer { get; init; }
}

/// <summary>The lists from which the values of a condition are chosen.</summary>
public sealed class ReadExportChoices(ICaller caller, ILookupStore lookups, IPeopleStore people)
{
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<ChoiceOption>>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ViewInstruments);
        return new Dictionary<string, IReadOnlyList<ChoiceOption>>
        {
            [FieldCatalog.Type] = await LookupAsync(LookupKind.Type),
            [FieldCatalog.Department] = await LookupAsync(LookupKind.Department),
            [FieldCatalog.Location] = await LookupAsync(LookupKind.Location),
            [FieldCatalog.Responsible] =
            [
                new(Text(InstrumentFilter.Nobody), Labels.Nobody), new(Text(InstrumentFilter.NobodyActive), "Nessuno attivo"),
                .. (await people.ListResponsibleAsync(cancellationToken)).Select(p => new ChoiceOption(Text(p.PersonId), p.Name)),
            ],
            [FieldCatalog.Status] = [.. Enum.GetValues<InstrumentStatus>().Reverse().Select(s => new ChoiceOption(s.ToString(), Labels.Of(s)))],
            [FieldCatalog.Condition] = [.. Enum.GetValues<InstrumentCondition>().Select(c => new ChoiceOption(c.ToString(), Labels.Of(c)))],
            [FieldCatalog.Subject] = [new("true", "Sì"), new("false", "No")],
            [FieldCatalog.LastResult] = [new("true", Labels.Result(true)), new("false", Labels.Result(false))],
            [FieldCatalog.LastDecision] = [new("true", Labels.Decision(true)), new("false", Labels.Decision(false))],
        };

        async Task<IReadOnlyList<ChoiceOption>> LookupAsync(LookupKind kind) =>
            [.. (await lookups.ListAsync(kind, withUses: false, cancellationToken)).Select(i => new ChoiceOption(Text(i.Id), i.IsActive ? i.Name : $"{i.Name} (non più in uso)"))];

        static string Text(int id) => id.ToString(CultureInfo.InvariantCulture);
    }
}

public sealed class PreviewExport(ICaller caller, IExportStore store, IClock clock)
{
    public Task<PageOf<ExportRow>> ExecuteAsync(ExportDefinition definition, int page, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Export);
        return store.PreviewAsync(ExportRules.Validate(definition), Math.Max(1, page), clock.Today, cancellationToken);
    }
}

public sealed record ExportedFile(string Name, string ContentType, int Rows);

/// <summary>What every document has in common: look, own texts, date and author, name of the file, audit.</summary>
public sealed class DocumentMaker(
    ICaller caller, IUnitOfWork unitOfWork, IExportStore store, ITableWriter writer, IAppearanceStore appearance, IPanelSettings settings, TimeProvider time)
{
    /// <summary>Writes the document, and only then records it: what is recorded has really been made.</summary>
    public async Task<ExportedFile> MakeAsync(
        ExportRecord record, IReadOnlyList<string> details, IReadOnlyList<TableSection> sections, bool landscape, ExportFormat format, Stream output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var look = await appearance.ReadPublishedAsync(cancellationToken);
        var logo = look.Images.TryGetValue(ImageSlot.Logo, out var id) ? await appearance.ReadImageAsync(id, cancellationToken) : null;
        var texts = (await settings.ReadDocumentTextsAsync(cancellationToken)).Value;
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), RomeTime.Zone);
        var document = new TableDocument
        {
            Look = look.Values,
            Title = record.Title,
            Details = [string.Create(CultureInfo.InvariantCulture, $"Creato il {now:dd/MM/yyyy} alle {now:HH:mm} da {caller.Name}"), .. details],
            Sections = sections,
            Logo = logo is null ? null : LogoImage.TryRead(logo.Content),
            Header = texts.Header,
            Footer = texts.Footer,
            Landscape = landscape,
        };
        await writer.WriteAsync(document, format, output, cancellationToken);
        await unitOfWork.RunAsync(
            Operation.Export,
            _ =>
            {
                store.Record(record);
                return Task.CompletedTask;
            },
            cancellationToken);
        var (extension, type) = format switch
        {
            ExportFormat.Xlsx => ("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
            ExportFormat.Csv => ("csv", "text/csv; charset=utf-8"),
            _ => ("pdf", "application/pdf"),
        };
        return new ExportedFile(string.Create(CultureInfo.InvariantCulture, $"{Plain(record.Title)}_{now:yyyy-MM-dd_HHmm}.{extension}"), type, record.Rows);
    }

    /// <summary>Letters, digits and hyphens: a name that every system accepts.</summary>
    internal static string Plain(string title)
    {
        var name = new StringBuilder();
        // Two code points are not characters: with one of them the text cannot be normalised.
        foreach (var c in title.Replace('\uFFFE', ' ').Replace('\uFFFF', ' ').Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                name.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && name.Length > 0 && name[^1] != '-')
            {
                name.Append('-');
            }
        }

        var text = name.ToString().Trim('-');
        return text.Length == 0 ? "Export" : text[..Math.Min(text.Length, 60)].TrimEnd('-');
    }
}

/// <summary>Lists of instruments and of calibrations, in the three formats (FR-041, FR-044).</summary>
public sealed class GenerateExport(ICaller caller, IExportStore store, ReadExportChoices choices, DocumentMaker maker, IClock clock)
{
    public const int PdfMaximumRows = 2_000;
    public const int SheetMaximumRows = 100_000;

    private static readonly TableColumn[] HistoryColumns =
    [
        new("Codice", ColumnKind.Text, 13, IsWhole: true), new("Descrizione", ColumnKind.Text, 30), new("Numero", ColumnKind.Number, 11), new("Data", ColumnKind.Date, 12), new("Esito", ColumnKind.Text, 15),
        new("Decisione", ColumnKind.Text, 15), new("Operatore", ColumnKind.Text, 20), new("Note", ColumnKind.Text, 30), new("Certificati", ColumnKind.Text, 24),
        new("Annullata, motivo", ColumnKind.Text, 24),
    ];

    /// <summary>The history has always these, whatever has been chosen for the instruments.</summary>
    public static IReadOnlyList<string> HistoryColumnNames { get; } = [.. HistoryColumns.Select(c => c.Header)];

    /// <param name="definition">What to export.</param>
    /// <param name="only">Rows chosen by hand, or null for all of them.</param>
    /// <param name="format">Format.</param>
    /// <param name="output">A temporary file.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<ExportedFile> ExecuteAsync(
        ExportDefinition definition, IReadOnlyCollection<int>? only, ExportFormat format, Stream output, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Export);
        var valid = ExportRules.ValidateComplete(definition);
        if (!Enum.IsDefined(format))
        {
            throw new InvalidExportException("Unknown format.");
        }

        if (format == ExportFormat.Csv && valid.Content == ExportContent.InstrumentsAndHistory)
        {
            throw new FormatLimitException("Un file CSV contiene una sola tabella: scegli gli strumenti o lo storico, oppure usa Excel.");
        }

        var instruments = await store.ReadAsync(valid, only, SheetMaximumRows + 1, clock.Today, cancellationToken);
        if (instruments.Count == 0)
        {
            throw new BusinessRuleException("Nessuno strumento corrisponde ai filtri: non c'è nulla da esportare.");
        }

        int[] ids = [.. instruments.Select(i => i.Id)];
        var withHistory = valid.Content != ExportContent.Instruments;
        var history = withHistory ? await store.CountHistoryAsync(ids, cancellationToken) : 0;
        var listed = valid.Content == ExportContent.History ? 0 : instruments.Count;
        if (format == ExportFormat.Pdf && listed + history > PdfMaximumRows)
        {
            throw new FormatLimitException($"Un PDF può contenere al massimo {PdfMaximumRows:N0} righe, qui sono {listed + history:N0}. Usa Excel, oppure restringi i filtri.");
        }

        if (Math.Max(listed, history) > SheetMaximumRows)
        {
            throw new BusinessRuleException($"Un foglio può contenere al massimo {SheetMaximumRows:N0} righe. Restringi i filtri.");
        }

        ExportField[] fields = [.. valid.Columns.Select(c => FieldCatalog.Find(c)!)];
        var sections = new List<TableSection>();
        if (listed > 0)
        {
            sections.Add(new TableSection
            {
                Name = "Strumenti",
                Columns = [.. fields.Select(f => new TableColumn(f.Label, KindOf(f), f.Width, f.Key is FieldCatalog.Code or FieldCatalog.Serial))],
                Rows = instruments.Select(i => (IReadOnlyList<object?>)[.. fields.Select(f => f.Value!(i))]).ToAsyncEnumerable(),
                ShowsName = withHistory,
            });
        }

        if (withHistory)
        {
            sections.Add(new TableSection
            {
                Name = "Storico tarature",
                Columns = HistoryColumns,
                Rows = store.ReadHistoryAsync(ids).Select(Cells),
                ShowsName = listed > 0,
            });
        }

        var filters = ExportWords.Describe(valid.Conditions, await choices.ExecuteAsync(cancellationToken));
        var details = new List<string> { $"Filtri: {filters}" };
        if (only is not null)
        {
            details.Add("Contiene solo le righe scelte a mano tra quelle trovate");
        }

        details.Add(withHistory ? $"Strumenti: {instruments.Count}. Tarature: {history}" : $"Strumenti: {instruments.Count}");
        var record = new ExportRecord(
            "list", valid.Title, format.ToString(), only is null ? filters : $"{filters}; righe scelte a mano",
            valid.Content == ExportContent.History ? HistoryColumnNames : [.. fields.Select(f => f.Label)], listed + history);
        return await maker.MakeAsync(record, details, sections, valid.Landscape, format, output, cancellationToken);
    }

    /// <summary>The documents of a calibration in one cell.</summary>
    internal static string? Names(IReadOnlyCollection<string> documents) => documents.Count == 0 ? null : string.Join("; ", documents);

    /// <summary>The colour is only for the decisions that still count.</summary>
    internal static ToneText Decision(bool? suitable, bool isVoided) =>
        new(Labels.Decision(suitable), isVoided ? Tone.Neutral : suitable switch { true => Tone.Good, false => Tone.Error, _ => Tone.Neutral });

    private static IReadOnlyList<object?> Cells(HistoryRow row) =>
    [
        row.Code, row.Description, row.Number, row.Date, Labels.Result(row.InTolerance),
        Decision(row.Suitable, row.VoidReason is not null),
        row.Operator, row.Notes, Names(row.Documents), row.VoidReason,
    ];

    private static ColumnKind KindOf(ExportField field) => field.Kind switch
    {
        FieldKind.Date => ColumnKind.Date,
        FieldKind.Number => ColumnKind.Number,
        _ => ColumnKind.Text,
    };
}

/// <summary>The card of one instrument with its whole history, voided calibrations included (FR-042).</summary>
public sealed class ExportInstrumentCard(
    ICaller caller, IInstrumentStore instruments, ICalibrationStore calibrations, IPeopleStore people, DocumentMaker maker, IClock clock)
{
    /// <summary>Null when the instrument does not exist.</summary>
    public async Task<ExportedFile?> ExecuteAsync(int id, Stream output, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Export);
        if (await instruments.ReadAsync(id, clock.Today, cancellationToken) is not { } details)
        {
            return null;
        }

        var (item, instrument) = (details.Item, details.Instrument);
        var history = await calibrations.ListAsync(id, cancellationToken);
        var periods = await people.ReadHistoryAsync(id, cancellationToken);
        TableSection[] sections =
        [
            Section("Dati", [new("Campo", ColumnKind.Text, 25), new("Valore", ColumnKind.Text, 75)],
            [
                ["Descrizione", item.Description], ["Stato", new ToneText(Labels.Of(item.Status), Labels.ToneOf(item.Status))], ["Prossima scadenza", item.DueDate],
                ["Tipo", item.Type], ["Costruttore", instrument.Manufacturer], ["Modello", instrument.Model], ["Matricola", instrument.Serial],
                ["Campo di misura", instrument.Range], ["Risoluzione", instrument.Resolution], ["Reparto", item.Department], ["Ubicazione", item.Location],
                ["Responsabile", item.Responsible ?? Labels.Nobody], ["Condizione", instrument.ConditionSince is { } since ? $"{Labels.Of(instrument.Condition)} dal {since.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}" : Labels.Of(instrument.Condition)],
                .. instrument.Condition == InstrumentCondition.OnLoan ? (IReadOnlyList<object?>[])[["In prestito a", item.LoanTo], ["Rientro previsto", item.LoanReturn]] : [],
                ["Nota sulla condizione", instrument.ConditionNote],
                ["Soggetto a taratura", instrument.SubjectToCalibration ? "Sì" : "No"],
                ["Intervallo", instrument.IntervalMonths is { } months ? $"{months} mesi" : null], ["Note", instrument.Notes],
            ]),
            Section(
                "Tarature",
                [
                    new("Numero", ColumnKind.Number, 11), new("Data", ColumnKind.Date, 12), new("Esito", ColumnKind.Text, 15), new("Decisione", ColumnKind.Text, 15), new("Operatore", ColumnKind.Text, 20),
                    new("Note", ColumnKind.Text, 30), new("Certificati", ColumnKind.Text, 24), new("Annullata", ColumnKind.Text, 30),
                ],
                history.Select(c => (IReadOnlyList<object?>)
                [
                    c.Number, c.Date, Labels.Result(c.InTolerance),
                    GenerateExport.Decision(c.Suitable, c.Void is not null),
                    c.Operator, c.Notes, GenerateExport.Names([.. c.Documents.Select(d => d.FileName)]), c.Void is { } voided ? $"ANNULLATA il {Day(voided.VoidedAt)} da {voided.VoidedBy}: {voided.Reason}" : null,
                ])),
            Section("Responsabili", [new("Nome", ColumnKind.Text, 40), new("Dal", ColumnKind.Text, 15), new("Al", ColumnKind.Text, 15), new("Assegnato da", ColumnKind.Text, 30)],
                periods.Select(p => (IReadOnlyList<object?>)[p.Name, Day(p.StartedAt), p.EndedAt is { } end ? Day(end) : "oggi", p.AssignedBy])),
            Section("Cambi di condizione", [new("Dal", ColumnKind.Date, 12), new("Da", ColumnKind.Text, 17), new("A", ColumnKind.Text, 17), new("Motivo", ColumnKind.Text, 40), new("Autore", ColumnKind.Text, 20), new("Registrato il", ColumnKind.Text, 13)],
                details.ConditionChanges.Select(c => (IReadOnlyList<object?>)[c.Since, Labels.Of(c.From), Labels.Of(c.To), c.Reason, c.ChangedBy, Day(c.ChangedAt)])),
        ];
        var record = new ExportRecord(
            id.ToString(CultureInfo.InvariantCulture), $"Scheda {item.Code}", nameof(ExportFormat.Pdf), "nessuno", [.. sections.Select(s => s.Name)], history.Count);
        return await maker.MakeAsync(record, [$"Tarature registrate: {history.Count}, di cui annullate: {history.Count(c => c.Void is not null)}"], sections, false, ExportFormat.Pdf, output, cancellationToken);

        static TableSection Section(string name, IReadOnlyList<TableColumn> columns, IEnumerable<IReadOnlyList<object?>> rows) =>
            new() { Name = name, Columns = columns, Rows = rows.ToAsyncEnumerable(), ShowsName = true };

        static string Day(DateTime utc) =>
            RomeTime.FromUtc(utc).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    }
}

/// <summary>Header and footer of the documents, from the panel.</summary>
public sealed class SaveDocumentTexts(ICaller caller, IUnitOfWork unitOfWork, IPanelSettings settings, ISecurityEvents events)
{
    public async Task ExecuteAsync(DocumentTexts texts, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        caller.Demand(Operation.Administer);
        var clean = new DocumentTexts { Header = Clean(texts.Header), Footer = Clean(texts.Footer) };
        var problems = new Dictionary<string, string>();
        foreach (var (name, text) in ((string, string?)[])[(nameof(texts.Header), clean.Header), (nameof(texts.Footer), clean.Footer)])
        {
            if (text?.Length > DocumentTexts.MaximumLength || text?.Any(char.IsControl) == true)
            {
                problems[name] = $"Una riga sola, al massimo {DocumentTexts.MaximumLength} caratteri.";
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidFieldsException(problems);
        }

        events.SettingChanged("Document texts", $"header: {clean.Header ?? "none"}; footer: {clean.Footer ?? "none"}");
        await PanelSettings.SaveAsync(unitOfWork, token => settings.SaveAsync(clean, version, token), cancellationToken);

        static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
