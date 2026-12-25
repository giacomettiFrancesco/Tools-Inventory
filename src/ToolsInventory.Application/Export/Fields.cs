using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Export;

public enum FieldKind
{
    Text = 1,

    /// <summary>One or more values of a list.</summary>
    Choice,
    Date,
    Number,
}

/// <summary>The names travel in the address and are saved in the templates: do not rename them.</summary>
public enum FilterOperator
{
    Contains = 1,
    StartsWith,
    Is,
    IsNot,
    Empty,
    NotEmpty,
    AnyOf,
    NoneOf,
    Before,
    After,
    Between,
    NextDays,
    LastDays,
    Greater,
    Less,
}

/// <summary>Every field of an instrument and of its last valid calibration.</summary>
public sealed record ExportRow
{
    public required int Id { get; init; }
    public required string Code { get; init; }
    public required string Description { get; init; }
    public required string Type { get; init; }
    public required string? Manufacturer { get; init; }
    public required string? Model { get; init; }
    public required string? Serial { get; init; }
    public required string? Range { get; init; }
    public required string? Resolution { get; init; }
    public required string Department { get; init; }
    public required string Location { get; init; }
    public required string? Responsible { get; init; }
    public required InstrumentStatus Status { get; init; }
    public required InstrumentCondition Condition { get; init; }
    public required DateOnly? ConditionSince { get; init; }
    public required string? ConditionNote { get; init; }
    public required string? LoanTo { get; init; }
    public required DateOnly? LoanReturn { get; init; }
    public required bool SubjectToCalibration { get; init; }
    public required int? IntervalMonths { get; init; }
    public required DateOnly? FirstDueDate { get; init; }
    public required DateOnly? DueDate { get; init; }
    public required DateOnly? LastCalibration { get; init; }
    public required bool? LastInTolerance { get; init; }
    public required bool? LastSuitable { get; init; }
    public required string? Notes { get; init; }
}

/// <param name="Key">Identifier in addresses and templates: do not rename it.</param>
/// <param name="Label">Name for people.</param>
/// <param name="Kind">Decides the operators.</param>
/// <param name="Width">Characters in Excel, share of the page in PDF.</param>
/// <param name="Value">Value in the documents. Null for a field that can only be searched.</param>
/// <param name="CanBeEmpty">Whether "empty" makes sense.</param>
public sealed record ExportField(string Key, string Label, FieldKind Kind, double Width, Func<ExportRow, object?>? Value, bool CanBeEmpty = true)
{
    public IReadOnlyList<FilterOperator> Operators { get; } = Value is null
        ? [FilterOperator.Contains]
        : [.. FieldCatalog.OperatorsOf(Kind).Where(o => CanBeEmpty || o is not (FilterOperator.Empty or FilterOperator.NotEmpty))];
}

/// <summary>
/// The closed list of the fields that can be filtered and exported (brief §5.7, SEC-05). The browser only sends keys: what
/// is not here is refused, and no name received ever reaches a query.
/// </summary>
public static class FieldCatalog
{
    public const string Search = "search";
    public const string Code = "code";
    public const string Description = "description";
    public const string Type = "type";
    public const string Manufacturer = "manufacturer";
    public const string Model = "model";
    public const string Serial = "serial";
    public const string Range = "range";
    public const string Resolution = "resolution";
    public const string Department = "department";
    public const string Location = "location";
    public const string Responsible = "responsible";
    public const string Status = "status";
    public const string Condition = "condition";
    public const string ConditionSince = "conditionSince";
    public const string ConditionNote = "conditionNote";
    public const string LoanTo = "loanTo";
    public const string LoanReturn = "loanReturn";
    public const string Subject = "subject";
    public const string Interval = "interval";
    public const string FirstDueDate = "firstDueDate";
    public const string DueDate = "dueDate";
    public const string LastCalibration = "lastCalibration";
    public const string LastResult = "lastResult";
    public const string LastDecision = "lastDecision";
    public const string Notes = "notes";

    public static IReadOnlyList<ExportField> All { get; } =
    [
        new(Search, "Ricerca libera", FieldKind.Text, 0, null),
        new(Code, "Codice", FieldKind.Text, 13, r => r.Code, CanBeEmpty: false),
        new(Description, "Descrizione", FieldKind.Text, 34, r => r.Description, CanBeEmpty: false),
        new(Type, "Tipo", FieldKind.Choice, 20, r => r.Type, CanBeEmpty: false),
        new(Manufacturer, "Costruttore", FieldKind.Text, 18, r => r.Manufacturer),
        new(Model, "Modello", FieldKind.Text, 16, r => r.Model),
        new(Serial, "Matricola", FieldKind.Text, 14, r => r.Serial),
        new(Range, "Campo di misura", FieldKind.Text, 18, r => r.Range),
        new(Resolution, "Risoluzione", FieldKind.Text, 13, r => r.Resolution),
        new(Department, "Reparto", FieldKind.Choice, 16, r => r.Department, CanBeEmpty: false),
        new(Location, "Ubicazione", FieldKind.Choice, 16, r => r.Location, CanBeEmpty: false),
        new(Responsible, "Responsabile", FieldKind.Choice, 22, r => r.Responsible ?? Labels.Nobody),
        new(Status, "Stato", FieldKind.Choice, 15, r => new ToneText(Labels.Of(r.Status), Labels.ToneOf(r.Status)), CanBeEmpty: false),
        new(Condition, "Condizione", FieldKind.Choice, 18, r => Labels.Of(r.Condition), CanBeEmpty: false),
        new(ConditionSince, "Condizione dal", FieldKind.Date, 12, r => r.ConditionSince),
        new(ConditionNote, "Nota sulla condizione", FieldKind.Text, 30, r => r.ConditionNote),
        new(LoanTo, "In prestito a", FieldKind.Text, 22, r => r.LoanTo),
        new(LoanReturn, "Rientro previsto", FieldKind.Date, 12, r => r.LoanReturn),
        new(Subject, "Soggetto a taratura", FieldKind.Choice, 12, r => r.SubjectToCalibration ? "Sì" : "No", CanBeEmpty: false),
        new(Interval, "Intervallo (mesi)", FieldKind.Number, 11, r => r.IntervalMonths),
        new(FirstDueDate, "Prima scadenza", FieldKind.Date, 12, r => r.FirstDueDate),
        new(DueDate, "Prossima scadenza", FieldKind.Date, 12, r => r.DueDate),
        new(LastCalibration, "Ultima taratura", FieldKind.Date, 12, r => r.LastCalibration),
        // Without a calibration there is nothing to say; with an imported one the result may not have been recorded.
        new(LastResult, "Ultimo esito", FieldKind.Choice, 16, r => r.LastCalibration is null ? null : Labels.Result(r.LastInTolerance)),
        new(LastDecision, "Ultima decisione", FieldKind.Choice, 15, r => r.LastCalibration is null ? null : Labels.Decision(r.LastSuitable)),
        new(Notes, "Note", FieldKind.Text, 40, r => r.Notes),
    ];

    private static readonly Dictionary<string, ExportField> ByKey = All.ToDictionary(f => f.Key, StringComparer.Ordinal);

    public static IReadOnlyList<ExportField> Exportable { get; } = [.. All.Where(f => f.Value is not null)];

    /// <summary>The columns of the list of instruments.</summary>
    public static IReadOnlyList<string> DefaultColumns { get; } = [Code, Description, Serial, Type, Department, Location, DueDate, Status, Responsible];

    public static ExportField? Find(string? key) => key is null ? null : ByKey.GetValueOrDefault(key);

    public static IReadOnlyList<FilterOperator> OperatorsOf(FieldKind kind) => kind switch
    {
        FieldKind.Text =>
            [FilterOperator.Contains, FilterOperator.StartsWith, FilterOperator.Is, FilterOperator.IsNot, FilterOperator.Empty, FilterOperator.NotEmpty],
        FieldKind.Choice => [FilterOperator.AnyOf, FilterOperator.NoneOf, FilterOperator.Empty],
        FieldKind.Date =>
        [
            FilterOperator.Before, FilterOperator.After, FilterOperator.Between, FilterOperator.NextDays, FilterOperator.LastDays,
            FilterOperator.Empty, FilterOperator.NotEmpty,
        ],
        _ => [FilterOperator.Is, FilterOperator.Greater, FilterOperator.Less, FilterOperator.Between, FilterOperator.Empty, FilterOperator.NotEmpty],
    };

    public static string LabelOf(FilterOperator value) => value switch
    {
        FilterOperator.Contains => "contiene",
        FilterOperator.StartsWith => "inizia con",
        FilterOperator.Is => "uguale a",
        FilterOperator.IsNot => "diverso da",
        FilterOperator.Empty => "vuoto",
        FilterOperator.NotEmpty => "non vuoto",
        FilterOperator.AnyOf => "uno di",
        FilterOperator.NoneOf => "nessuno di",
        FilterOperator.Before => "prima del",
        FilterOperator.After => "dopo il",
        FilterOperator.Between => "tra",
        FilterOperator.NextDays => "nei prossimi giorni",
        FilterOperator.LastDays => "negli ultimi giorni",
        FilterOperator.Greater => "maggiore di",
        _ => "minore di",
    };
}
