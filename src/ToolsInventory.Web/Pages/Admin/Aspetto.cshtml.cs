using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Web.Pages.Admin;

/// <param name="Field">Name of the field.</param>
/// <param name="Label">Italian label.</param>
/// <param name="Chosen">What the administrator has typed.</param>
/// <param name="Light">What is used in the light theme.</param>
/// <param name="Dark">What is used in the dark theme.</param>
public sealed record ColorChoice(string Field, string Label, string Use, string? Chosen, string? Light, string? Dark);

/// <summary>The names are those of the address.</summary>
public enum AppearanceChange
{
    Pubblicato,
    Ripristinato,
}

[RequestSizeLimit(MaximumRequest)]
[RequestFormLimits(MultipartBodyLengthLimit = MaximumRequest)]
public sealed class AspettoModel(
    OpenAppearanceEditor open, SaveAppearanceDraft save, PublishAppearance publish, RestoreAppearance restore) : PageModel
{
    // Three images of one megabyte, and the texts.
    private const int MaximumRequest = 4 * 1024 * 1024;

    public static readonly (ImageSlot Slot, string Label, string Help)[] Slots =
    [
        (ImageSlot.Logo, "Logo", "PNG o JPEG, al massimo 1 MB."),
        (ImageSlot.DarkLogo, "Logo per il tema scuro", "Facoltativo. Se manca, il logo principale sta su un riquadro chiaro."),
        (ImageSlot.Icon, "Icona del browser", "PNG quadrato da 64 a 512 pixel."),
    ];

    public AppearanceEditor Editor { get; private set; } = new(AppearanceSnapshot.Original, false, []);

    public AppearanceValues Values { get; private set; } = new();

    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();

    public string? Problem { get; private set; }

    public IEnumerable<FormField> TextFields =>
    [
        Text(nameof(Values.AppName), "Nome dell'applicativo", Values.AppName, AppearanceValues.AppNameMaximumLength),
        Text(nameof(Values.CompanyName), "Ragione sociale", Values.CompanyName, AppearanceValues.CompanyNameMaximumLength),
        Text(nameof(Values.FooterText), "Testo a piè di pagina", Values.FooterText, AppearanceValues.FooterMaximumLength),
    ];

    public IEnumerable<ColorChoice> Colors
    {
        get
        {
            // Each one is corrected by itself. For a wrong one there is nothing to show, and its field already says so.
            var problems = Values.Problems();
            var original = new AppearanceValues();
            var usable = Values with
            {
                PrimaryColor = IsWrong(nameof(Values.PrimaryColor)) ? original.PrimaryColor : Values.PrimaryColor,
                AccentColor = IsWrong(nameof(Values.AccentColor)) ? original.AccentColor : Values.AccentColor,
                HeaderColor = IsWrong(nameof(Values.HeaderColor)) ? original.HeaderColor : Values.HeaderColor,
            };
            var (light, dark) = (usable.LightPalette(), usable.DarkPalette());
            return
            [
                Choice(nameof(Values.PrimaryColor), "Colore principale", "Pulsanti e collegamenti", Values.PrimaryColor, light.Link, dark.Link),
                Choice(nameof(Values.AccentColor), "Colore d'accento", "Scale graduate e linee del tempo", Values.AccentColor, light.Accent, dark.Accent),
                Choice(nameof(Values.HeaderColor), "Colore della testata", "Fascia in alto", Values.HeaderColor, light.Header, dark.Header),
            ];

            bool IsWrong(string name) => problems.ContainsKey(name);
            ColorChoice Choice(string name, string label, string use, string chosen, RgbColor onLight, RgbColor onDark) =>
                IsWrong(name) ? new(name, label, use, chosen, null, null) : new(name, label, use, chosen, onLight.ToString(), onDark.ToString());
        }
    }

    /// <summary>What has just changed for everybody. Null when the page is simply opened.</summary>
    public string? Done { get; private set; }

    public Task OnGetAsync(AppearanceChange? fatto, CancellationToken cancellationToken)
    {
        Done = fatto switch
        {
            AppearanceChange.Pubblicato => "Aspetto pubblicato: lo vedono tutti.",
            AppearanceChange.Ripristinato => "Aspetto ripristinato: lo vedono tutti.",
            _ => null,
        };
        return LoadAsync(null, cancellationToken);
    }

    public async Task<IActionResult> OnPostSaveAsync([FromForm] AppearanceValues values, [FromForm] ImageSlot[] remove, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!ModelState.IsValid)
        {
            return BadRequest(); // A choice outside the lists of the page: it cannot come from the page itself.
        }

        var files = remove.Distinct().ToDictionary(slot => slot, _ => Array.Empty<byte>());
        foreach (var file in Request.Form.Files.Where(f => f.Length > 0))
        {
            // Read only up to the limit: a larger file is refused by its size, without keeping it.
            if (Enum.TryParse<ImageSlot>(file.Name, out var slot) && Enum.IsDefined(slot))
            {
                using var content = new MemoryStream();
                await file.CopyToAsync(content, cancellationToken);
                files[slot] = content.ToArray();
            }
        }

        try
        {
            await save.ExecuteAsync(values, files, cancellationToken);
            return RedirectToPage("/Admin/AspettoAnteprima");
        }
        catch (InvalidFieldsException refused)
        {
            Errors = refused.Problems;
            await LoadAsync(values, cancellationToken);
            return Page();
        }
    }

    public Task<IActionResult> OnPostPublishAsync(CancellationToken cancellationToken) =>
        TryAsync(() => publish.ExecuteAsync(cancellationToken), AppearanceChange.Pubblicato, cancellationToken);

    public Task<IActionResult> OnPostRestoreAsync(int version, CancellationToken cancellationToken) =>
        TryAsync(() => restore.ExecuteAsync(version, cancellationToken), AppearanceChange.Ripristinato, cancellationToken);

    private async Task<IActionResult> TryAsync(Func<Task> action, AppearanceChange change, CancellationToken cancellationToken)
    {
        try
        {
            await action();
            return RedirectToPage(null, null, new { fatto = change });
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
            await LoadAsync(null, cancellationToken);
            return Page();
        }
    }

    private async Task LoadAsync(AppearanceValues? typed, CancellationToken cancellationToken)
    {
        Editor = await open.ExecuteAsync(cancellationToken);
        Values = typed?.Clean() ?? Editor.Draft.Values;
    }

    private FormField Text(string name, string label, string? value, int maximum) =>
        new(name, label, value) { MaximumLength = maximum, Help = $"Al massimo {maximum} caratteri.", Error = Errors.GetValueOrDefault(name) };
}
