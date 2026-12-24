using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Security;
using ToolsInventory.Web.Security;

namespace ToolsInventory.Web.Pages.Export;

/// <summary>
/// Conditions, columns, preview, templates (brief §5.7). Every button sends the whole form and comes back to an address that
/// describes it: nothing typed is lost, and the page also works without scripts.
/// </summary>
public sealed class IndexModel(PreviewExport preview, ReadExportChoices choices, ListTemplates templates, SaveTemplate save) : PageModel
{
    /// <summary>Templates offered above the form. The others are in their own page.</summary>
    public const int TemplatesShown = 5;

    public ExportDefinition Definition { get; private set; } = new();

    public IReadOnlyDictionary<string, IReadOnlyList<ChoiceOption>> Choices { get; private set; } = new Dictionary<string, IReadOnlyList<ChoiceOption>>();

    public PageOf<ExportRow>? Preview { get; private set; }

    public IReadOnlyList<ExportTemplate> Templates { get; private set; } = [];

    public string? Problem { get; private set; }

    public bool Saved { get; private set; }

    /// <summary>The preview, or the template, has been asked for with these conditions: what is missing is now a mistake.</summary>
    public bool Tried { get; private set; }

    /// <summary>The columns do not count in the history alone, that has its own.</summary>
    public bool OnlyHistory => Definition.Content == ExportContent.History;

    /// <summary>What the preview shows of each instrument.</summary>
    public IReadOnlyList<ExportField> PreviewFields => [.. (OnlyHistory ? HistoryPreview : Definition.Columns).Select(c => FieldCatalog.Find(c)!)];

    private static readonly string[] HistoryPreview = [FieldCatalog.Code, FieldCatalog.Description, FieldCatalog.LastCalibration];

    /// <summary>A condition just added has nothing yet, and that is no mistake. A value that is refused always is.</summary>
    public bool IsWrong(FilterCondition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Tried || condition.Values.Any(v => v.Length > 0);
    }

    /// <summary>The chosen columns in their order, then the others.</summary>
    public IEnumerable<(ExportField Field, bool Chosen)> Columns =>
        Definition.Columns.Select(c => (FieldCatalog.Find(c)!, true)).Concat(FieldCatalog.Exportable.Where(f => !Definition.Columns.Contains(f.Key)).Select(f => (f, false)));

    /// <summary>The values of a list, the chosen ones first. One that is no longer in the list stays, or the condition would vanish.</summary>
    public IEnumerable<(string Value, string Label)> OptionsOf(FilterCondition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var options = Choices[condition.Field];
        return condition.Values.Where(v => options.All(o => o.Value != v)).Select(v => (v, $"Voce {v}, non più in elenco"))
            .Concat(options.OrderBy(o => !condition.Values.Contains(o.Value)).Select(o => (o.Value, o.Label)));
    }

    /// <summary>Changes with the conditions: rows chosen by hand among other results do not count any more.</summary>
    public string SelectionKey => string.Join('&', ExportQuery.Write(new ExportDefinition { Conditions = Definition.Conditions }).Where(f => f.Key != "titolo").Select(f => $"{f.Key}={f.Value}"));

    public async Task<IActionResult> OnGetAsync(int pagina, bool salvato, bool provato, CancellationToken cancellationToken)
    {
        try
        {
            Definition = ExportQuery.Read(Request.Query);
            (Saved, Tried) = (salvato, provato);
            await LoadAsync(pagina, cancellationToken);
            return Page();
        }
        catch (InvalidExportException)
        {
            return BadRequest();
        }
    }

    public async Task<IActionResult> OnPostAsync(string? azione, string? aggiungi, string? modello, bool condiviso, CancellationToken cancellationToken)
    {
        try
        {
            Definition = Change(ExportQuery.Read(Request.Form), azione ?? "", aggiungi);
            var saving = azione == "salva";
            Tried = saving || (azione == "aggiorna" && !Definition.Conditions.All(ExportRules.IsComplete));
            var address = ExportQuery.Address(Definition, saving ? "salvato" : Tried ? "provato" : null); // First: a template without an address could not be opened.
            if (saving)
            {
                await save.ExecuteAsync(modello, condiviso, Definition, cancellationToken);
            }

            return LocalRedirect(address);
        }
        catch (InvalidExportException)
        {
            return BadRequest();
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            await LoadAsync(1, cancellationToken);
            return Page();
        }
    }

    public bool MayShare => Permissions.Allows(User.FindAll(AppClaims.Role).Select(c => Enum.Parse<AppRole>(c.Value)).ToHashSet(), Operation.ManageSharedTemplates);

    /// <summary>A value of the preview, with the tone when it has one.</summary>
    public static (string Text, string? Level) Show(object? value) => value switch
    {
        null => ("", null),
        ToneText tone => (tone.Text, tone.Tone.ToString().ToLowerInvariant()),
        DateOnly date => (Display.Date(date), null),
        _ => (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "", null),
    };

    private static ExportDefinition Change(ExportDefinition definition, string action, string? added)
    {
        var (verb, target) = action.Split('-', 2) is [var v, var t] ? (v, t) : (action, "");
        var columns = definition.Columns.ToList();
        var position = columns.IndexOf(target);
        switch (verb)
        {
            case "aggiungi" when FieldCatalog.Find(added) is { } field:
                return definition with { Conditions = [.. definition.Conditions, new FilterCondition(field.Key, field.Operators[0], [])] };
            case "togli" when int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var index):
                return definition with { Conditions = [.. definition.Conditions.Where((_, i) => i != index)] };
            case "su" when position > 0:
                (columns[position - 1], columns[position]) = (columns[position], columns[position - 1]);
                return definition with { Columns = columns };
            case "giu" when position >= 0 && position < columns.Count - 1:
                (columns[position + 1], columns[position]) = (columns[position], columns[position + 1]);
                return definition with { Columns = columns };
            default:
                return definition;
        }
    }

    private async Task LoadAsync(int page, CancellationToken cancellationToken)
    {
        Choices = await choices.ExecuteAsync(cancellationToken);
        // Those of the person first: they are the ones they look for.
        Templates = [.. (await templates.ExecuteAsync(cancellationToken)).OrderBy(t => t.IsShared || !t.IsOwn)];
        try
        {
            Preview = await preview.ExecuteAsync(Definition, page, cancellationToken);
        }
        catch (BusinessRuleException error)
        {
            Problem ??= error.Message;
        }
    }
}
