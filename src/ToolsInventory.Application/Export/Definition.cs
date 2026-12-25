using System.Globalization;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Export;

/// <summary>
/// A condition on a field. The values are texts: identifiers or names for a choice, yyyy-MM-dd for a date, whole numbers for
/// a number. Two values only for "between".
/// </summary>
public sealed record FilterCondition(string Field, FilterOperator Operator, IReadOnlyList<string> Values);

public enum ExportContent
{
    Instruments = 1,

    /// <summary>With the calibrations of the same instruments in a second sheet.</summary>
    InstrumentsAndHistory,

    /// <summary>Only the calibrations of the instruments found.</summary>
    History,
}

/// <summary>Everything that decides what a document contains. A template is one of these with a name (FR-043).</summary>
public sealed record ExportDefinition
{
    public const int TitleMaximumLength = 100;
    public const int MaximumConditions = 20;

    public string Title { get; init; } = "Elenco strumenti";
    public IReadOnlyList<FilterCondition> Conditions { get; init; } = [];

    /// <summary>Keys of the fields, in order. Not used for the history alone, whose columns are fixed.</summary>
    public IReadOnlyList<string> Columns { get; init; } = FieldCatalog.DefaultColumns;
    public InstrumentSort Sort { get; init; } = InstrumentSort.Code;
    public bool Descending { get; init; }
    public bool Landscape { get; init; } = true;
    public ExportContent Content { get; init; } = ExportContent.Instruments;

    /// <summary>The same instruments as a page of the site, in the same order (FR-041).</summary>
    /// <param name="title">Title of the document.</param>
    /// <param name="filter">What the page shows.</param>
    /// <param name="sort">Order.</param>
    /// <param name="descending">Reversed.</param>
    /// <param name="today">A document has no "late": it has the loans to give back before this day.</param>
    public static ExportDefinition From(string title, InstrumentFilter filter, InstrumentSort sort, bool descending, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var conditions = new List<FilterCondition>();
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            conditions.Add(new FilterCondition(FieldCatalog.Search, FilterOperator.Contains, [filter.Text.Trim()]));
        }

        Add(FieldCatalog.Type, filter.Types.Select(Text));
        Add(FieldCatalog.Department, filter.Departments.Select(Text));
        Add(FieldCatalog.Location, filter.Locations.Select(Text));
        Add(FieldCatalog.Responsible, filter.Responsible.Select(Text));
        Add(FieldCatalog.Status, filter.Statuses.Select(s => s.ToString()));
        Add(FieldCatalog.Condition, filter.Conditions.Select(c => c.ToString()));
        if (filter.LateLoans)
        {
            conditions.Add(new FilterCondition(FieldCatalog.LoanReturn, FilterOperator.Before, [Iso(today)]));
        }

        if (filter is { DueFrom: { } from, DueTo: { } to })
        {
            conditions.Add(new FilterCondition(FieldCatalog.DueDate, FilterOperator.Between, [Iso(from), Iso(to)]));
        }

        return new ExportDefinition { Title = title, Conditions = conditions, Sort = sort, Descending = descending };

        void Add(string field, IEnumerable<string> values)
        {
            string[] chosen = [.. values];
            if (chosen.Length > 0)
            {
                conditions.Add(new FilterCondition(field, FilterOperator.AnyOf, chosen));
            }
        }

        static string Text(int id) => id.ToString(CultureInfo.InvariantCulture);

        static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

/// <summary>The data is right but does not fit in the chosen format. The message, in Italian, suggests another one.</summary>
public sealed class FormatLimitException(string message) : Exception(message);

/// <summary>Something that no page of this site can have sent: a field, an operator or a value outside the closed lists.</summary>
public sealed class InvalidExportException(string message) : Exception(message);

public static class ExportRules
{
    private const int MaximumValues = 2_000;
    private const int MaximumTextLength = 200;
    private const int MaximumDays = 36_500;

    /// <summary>
    /// False when a value is missing or badly written: the condition does not count yet, and the page says so. An exception
    /// is only for what no page can send.
    /// </summary>
    /// <exception cref="InvalidExportException">Field, operator or value outside the closed lists.</exception>
    public static bool IsComplete(FilterCondition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var field = FieldCatalog.Find(condition.Field) ?? throw new InvalidExportException("Unknown field.");
        if (!field.Operators.Contains(condition.Operator))
        {
            throw new InvalidExportException("This operator does not belong to the field.");
        }

        if (condition.Values.Count > MaximumValues || condition.Values.Any(v => v.Length > MaximumTextLength))
        {
            throw new InvalidExportException("Too many values, or too long.");
        }

        var values = condition.Values;
        switch (condition.Operator)
        {
            case FilterOperator.Empty or FilterOperator.NotEmpty:
                return true;
            case FilterOperator.NextDays or FilterOperator.LastDays:
                return values.Count == 1 && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days <= MaximumDays;
        }

        if (values.Count != (condition.Operator == FilterOperator.Between ? 2 : 1) && field.Kind != FieldKind.Choice)
        {
            return false;
        }

        return values.Count > 0 && values.All(v => !string.IsNullOrWhiteSpace(v)) && field.Kind switch
        {
            FieldKind.Date => values.All(v => DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)),
            FieldKind.Number => values.All(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _)),
            FieldKind.Choice => values.All(v => IsChoice(field.Key, v)) ? true : throw new InvalidExportException("A value outside the list."),
            _ => true,
        };
    }

    /// <summary>For what leaves the page: a file or a template must not have fewer conditions than the ones shown.</summary>
    /// <inheritdoc cref="Validate"/>
    public static ExportDefinition ValidateComplete(ExportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Conditions.All(IsComplete)
            ? Validate(definition)
            : throw new BusinessRuleException("C'è una condizione da completare o da correggere: sistemala oppure toglila.");
    }

    /// <summary>Checks everything but the conditions still to be completed, which are left out.</summary>
    /// <exception cref="InvalidExportException">Something outside the closed lists.</exception>
    /// <exception cref="BusinessRuleException">Something the user can correct.</exception>
    public static ExportDefinition Validate(ExportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Conditions.Count > ExportDefinition.MaximumConditions)
        {
            throw new BusinessRuleException($"Al massimo {ExportDefinition.MaximumConditions} condizioni.");
        }

        if (definition.Columns.Any(c => FieldCatalog.Find(c)?.Value is null) || definition.Columns.Distinct().Count() != definition.Columns.Count
            || !Enum.IsDefined(definition.Sort) || definition.Sort == InstrumentSort.Urgency || !Enum.IsDefined(definition.Content))
        {
            throw new InvalidExportException("Column, order or content outside the closed lists.");
        }

        var title = definition.Title.Trim();
        if (title.Length is 0 or > ExportDefinition.TitleMaximumLength || title.Any(char.IsControl))
        {
            throw new BusinessRuleException($"Il titolo è obbligatorio e non può superare {ExportDefinition.TitleMaximumLength} caratteri.");
        }

        if (definition.Columns.Count == 0 && definition.Content != ExportContent.History)
        {
            throw new BusinessRuleException("Scegli almeno una colonna.");
        }

        return definition with { Title = title, Conditions = [.. definition.Conditions.Where(IsComplete)] };
    }

    private static bool IsChoice(string field, string value) => field switch
    {
        FieldCatalog.Status => IsName<InstrumentStatus>(value),
        FieldCatalog.Condition => IsName<InstrumentCondition>(value),
        FieldCatalog.Subject or FieldCatalog.LastResult or FieldCatalog.LastDecision => value is "true" or "false",
        _ => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id)
            && (id > 0 || (field == FieldCatalog.Responsible && id is InstrumentFilter.Nobody or InstrumentFilter.NobodyActive)),
    };

    // Enum.TryParse would also accept a number, or several names together.
    private static bool IsName<T>(string value)
        where T : struct, Enum => Enum.GetNames<T>().Contains(value, StringComparer.Ordinal);
}

/// <param name="Value">What travels.</param>
/// <param name="Label">What people read.</param>
public sealed record ChoiceOption(string Value, string Label);

/// <summary>Says a filter in words, for the document and for the audit.</summary>
public static class ExportWords
{
    public static string Describe(IReadOnlyList<FilterCondition> conditions, IReadOnlyDictionary<string, IReadOnlyList<ChoiceOption>> choices)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return conditions.Count == 0 ? "nessuno" : string.Join("; ", conditions.Select(c => Describe(c, choices)));
    }

    private static string Describe(FilterCondition condition, IReadOnlyDictionary<string, IReadOnlyList<ChoiceOption>> choices)
    {
        var field = FieldCatalog.Find(condition.Field)!;
        string[] values = [.. condition.Values.Select(v => field.Kind switch
        {
            FieldKind.Date when DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) =>
                date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            FieldKind.Choice => choices.GetValueOrDefault(field.Key)?.FirstOrDefault(o => o.Value == v)?.Label ?? $"voce {v} non più esistente",
            FieldKind.Text => $"\"{v}\"",
            _ => v,
        })];
        var first = values.Length > 0 ? values[0] : "";
        return $"{field.Label}: " + condition.Operator switch
        {
            FilterOperator.AnyOf => List(values, "o"),
            FilterOperator.NoneOf => $"qualsiasi tranne {List(values, "e")}",
            FilterOperator.Empty when field.Key == FieldCatalog.Responsible => Labels.Nobody,
            FilterOperator.Empty => "campo vuoto",
            FilterOperator.NotEmpty => "campo compilato",
            FilterOperator.Is => first,
            FilterOperator.IsNot => $"diverso da {first}",
            // The free search has no other operator: there is nothing to tell apart.
            FilterOperator.Contains => field.Key == FieldCatalog.Search ? first : $"contiene {first}",
            FilterOperator.StartsWith => $"inizia con {first}",
            FilterOperator.Before => $"prima del {first}",
            FilterOperator.After => $"dopo il {first}",
            FilterOperator.Between => field.Kind == FieldKind.Date ? $"dal {first} al {values[1]}" : $"da {first} a {values[1]}",
            // Today is always included.
            FilterOperator.NextDays => first switch { "0" => "oggi", "1" => "oggi o domani", _ => $"nei prossimi {first} giorni" },
            FilterOperator.LastDays => first switch { "0" => "oggi", "1" => "ieri o oggi", _ => $"negli ultimi {first} giorni" },
            FilterOperator.Greater => $"più di {first}",
            _ => $"meno di {first}",
        };
    }

    /// <summary>Scaduto, In scadenza o Valido.</summary>
    private static string List(string[] values, string last) =>
        values.Length < 2 ? string.Concat(values) : $"{string.Join(", ", values[..^1])} {last} {values[^1]}";
}
