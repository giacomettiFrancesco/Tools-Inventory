using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Mail;

namespace ToolsInventory.Web.Pages.Admin;

public sealed class DocumentiModel(ReadPanelSettings read, SaveDocumentTexts save) : PageModel
{
    public DocumentTexts Input { get; private set; } = new();

    public string Version { get; private set; } = "";

    public bool Saved { get; private set; }

    public string? Problem { get; private set; }

    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();

    public IEnumerable<FormField> Fields =>
    [
        Field(nameof(Input.Header), "Riga sotto il titolo, facoltativa", Input.Header, "Per esempio il nome di una procedura o il codice di un modulo."),
        Field(nameof(Input.Footer), "Piè di pagina, facoltativo", Input.Footer, "Accanto al numero di pagina. Se è vuoto, nei PDF c'è il nome dell'applicativo."),
    ];

    public async Task OnGetAsync(bool salvato, CancellationToken cancellationToken)
    {
        var stored = await read.DocumentTextsAsync(cancellationToken);
        (Input, Version, Saved) = (stored.Value, stored.Version, salvato);
    }

    public async Task<IActionResult> OnPostAsync([FromForm(Name = "")] DocumentTexts input, [FromForm] string? version, CancellationToken cancellationToken)
    {
        (Input, Version) = (input, version ?? "");
        try
        {
            await save.ExecuteAsync(input, Version, cancellationToken);
            return RedirectToPage(new { salvato = true });
        }
        catch (InvalidFieldsException error)
        {
            Errors = error.Problems;
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
        }

        return Page();
    }

    private FormField Field(string name, string label, string? value, string help) =>
        new(name, label, value) { MaximumLength = DocumentTexts.MaximumLength, Help = help, Error = Errors.GetValueOrDefault(name) };
}
