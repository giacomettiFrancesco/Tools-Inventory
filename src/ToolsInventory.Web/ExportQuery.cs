using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Primitives;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web;

/// <summary>
/// An export as fields of a form or as an address: the same names in both, so a view can be shared and a template is a link.
/// Condition 0 is f0 (field), o0 (operator), v0 (value or values), w0 (second value) and n0 (days).
/// </summary>
public static partial class ExportQuery
{
    /// <summary>IIS is told to accept a little more than this (web.config).</summary>
    private const int MaximumLength = 7_500;
    private const string Columns = "col";

    /// <summary>What the address or the form says. Conditions still to be completed are kept: the page shows them.</summary>
    /// <exception cref="InvalidExportException">A field, an operator or a name that no page sends.</exception>
    public static ExportDefinition Read(IEnumerable<KeyValuePair<string, StringValues>> fields)
    {
        var all = fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        var start = new ExportDefinition();
        return start with
        {
            Title = One("titolo") ?? start.Title,
            Content = Name("contenuto", start.Content),
            Sort = Name("ordine", start.Sort),
            Descending = One("inverso") == "true",
            Landscape = One("orientamento") != "verticale",
            // Absent means the usual columns; present and empty means that all of them have been removed.
            Columns = all.TryGetValue(Columns, out var columns) ? [.. columns.OfType<string>().Where(c => c.Length > 0).Distinct()] : start.Columns,
            Conditions =
            [
                .. all.Keys.Select(k => ConditionKey().Match(k)).Where(m => m.Success)
                    .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Order().Take(ExportDefinition.MaximumConditions + 1).Select(Condition),
            ],
        };

        string? One(string name) => all.TryGetValue(name, out var values) && values.Count > 0 && values[^1] is { Length: > 0 } value ? value : null;

        T Name<T>(string name, T fallback)
            where T : struct, Enum => One(name) is not { } value ? fallback
                : Enum.GetNames<T>().Contains(value, StringComparer.Ordinal) ? Enum.Parse<T>(value) : throw new InvalidExportException($"Unknown value for {name}.");

        FilterCondition Condition(int i)
        {
            var field = FieldCatalog.Find(One($"f{i}")) ?? throw new InvalidExportException("Unknown field.");
            var chosen = Name($"o{i}", field.Operators[0]);
            string[] values = all.TryGetValue($"v{i}", out var given) ? [.. given.OfType<string>().Where(v => v.Length > 0).Distinct()] : [];
            return new FilterCondition(field.Key, chosen, chosen switch
            {
                FilterOperator.Empty or FilterOperator.NotEmpty => [],
                FilterOperator.NextDays or FilterOperator.LastDays => One($"n{i}") is { } days ? [days] : [],
                FilterOperator.Between => values.Length == 0 && One($"w{i}") is null ? [] : [values.FirstOrDefault() ?? "", One($"w{i}") ?? ""],
                _ => field.Kind == FieldKind.Choice ? values : [.. values.Take(1)],
            });
        }
    }

    public static IEnumerable<KeyValuePair<string, string>> Write(ExportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        yield return new("titolo", definition.Title);
        for (var i = 0; i < definition.Conditions.Count; i++)
        {
            var c = definition.Conditions[i];
            yield return new($"f{i}", c.Field);
            yield return new($"o{i}", c.Operator.ToString());
            var days = c.Operator is FilterOperator.NextDays or FilterOperator.LastDays;
            for (var v = 0; v < c.Values.Count; v++)
            {
                yield return new(days ? $"n{i}" : v == 1 && c.Operator == FilterOperator.Between ? $"w{i}" : $"v{i}", c.Values[v]);
            }
        }

        if (!definition.Columns.SequenceEqual(FieldCatalog.DefaultColumns))
        {
            foreach (var column in definition.Columns.DefaultIfEmpty(""))
            {
                yield return new(Columns, column);
            }
        }

        if (definition.Sort != InstrumentSort.Code)
        {
            yield return new("ordine", definition.Sort.ToString());
        }

        if (definition.Descending)
        {
            yield return new("inverso", "true");
        }

        if (!definition.Landscape)
        {
            yield return new("orientamento", "verticale");
        }

        if (definition.Content != ExportContent.Instruments)
        {
            yield return new("contenuto", definition.Content.ToString());
        }
    }

    /// <summary>For the redirects, before anything is saved.</summary>
    /// <exception cref="BusinessRuleException">Too long for an address.</exception>
    public static string Address(ExportDefinition definition, string? extra = null)
    {
        var address = Link(definition, extra: extra);
        return address.Length <= MaximumLength ? address : throw new BusinessRuleException("Le condizioni sono troppe: togli qualche valore dagli elenchi.");
    }

    /// <summary>For the pages: showing a link never fails.</summary>
    public static string Link(ExportDefinition definition, int page = 1, string? extra = null)
    {
        var fields = Write(definition).ToList();
        if (page > 1)
        {
            fields.Add(new("pagina", page.ToString(CultureInfo.InvariantCulture)));
        }

        if (extra is not null)
        {
            fields.Add(new(extra, "true"));
        }

        return "/export" + new QueryBuilder(fields);
    }

    [GeneratedRegex("^f([0-9]{1,2})$")]
    private static partial Regex ConditionKey();
}

/// <summary>The other documents that start from the same list (FR-041).</summary>
public static class ExportPresets
{
    public const string ByResponsible = "responsabili";
    public const string History = "storico";

    public static ExportDefinition Apply(string? preset, ExportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return preset switch
        {
            null or "" => definition,
            ByResponsible => definition with
            {
                Title = "Strumenti per responsabile",
                Sort = InstrumentSort.Responsible,
                Descending = false,
                Columns = [FieldCatalog.Responsible, .. FieldCatalog.DefaultColumns.Where(c => c != FieldCatalog.Responsible)],
            },
            History => definition with { Title = "Storico tarature", Content = ExportContent.History },
            _ => throw new InvalidExportException("Unknown document."),
        };
    }
}
