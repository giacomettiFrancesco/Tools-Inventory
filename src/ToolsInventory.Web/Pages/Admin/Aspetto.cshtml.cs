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
public sealed record ColorChoice(string Field, string Label, string? Chosen, string? Light, string? Dark);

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

    public IEnumerable<ColorChoice> Colors
    {
        get
        {
            // With a wrong colour there is nothing to show: its field already says so.
            var valid = Values.Problems().Keys.All(k => !k.EndsWith("Color", StringComparison.Ordinal));
            var (light, dark) = valid ? (Values.LightPalette(), Values.DarkPalette()) : (null, null);
            return
            [
                new(nameof(Values.PrimaryColor), "Colore principale", Values.PrimaryColor, light?.Link.ToString(), dark?.Link.ToString()),
                new(nameof(Values.AccentColor), "Colore d'accento", Values.AccentColor, light?.Accent.ToString(), dark?.Accent.ToString()),
                new(nameof(Values.HeaderColor), "Colore della testata", Values.HeaderColor, light?.Header.ToString(), dark?.Header.ToString()),
            ];
        }
    }

    public Task OnGetAsync(CancellationToken cancellationToken) => LoadAsync(null, cancellationToken);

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
        TryAsync(() => publish.ExecuteAsync(cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostRestoreAsync(int version, CancellationToken cancellationToken) =>
        TryAsync(() => restore.ExecuteAsync(version, cancellationToken), cancellationToken);

    private async Task<IActionResult> TryAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        try
        {
            await action();
            return RedirectToPage();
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
        ViewData["Errors"] = Errors;
    }
}
