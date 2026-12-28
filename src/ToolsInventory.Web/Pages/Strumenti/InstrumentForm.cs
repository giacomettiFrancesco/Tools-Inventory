using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

/// <summary>The form shared by creation and modification. After an error it comes back with what was typed.</summary>
public abstract class InstrumentForm(ReadInstrumentChoices choices) : PageModel
{
    private InstrumentChoices _lists = new([], [], []);
    private int? _sameCode;

    /// <summary>The last code used for each type.</summary>
    protected IReadOnlyDictionary<int, string> LastCodes { get; set; } = new Dictionary<int, string>();

    public InstrumentInput Input { get; protected set; } = new();

    /// <summary>Version shown to the user, as text. Empty for a new instrument.</summary>
    public string Version { get; protected set; } = "";

    public bool Conflict { get; protected set; }

    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();

    /// <summary>The people among whom to choose, when the name is of more than one.</summary>
    public IReadOnlyList<DirectoryPerson> Candidates { get; private set; } = [];

    public abstract string Heading { get; }

    public abstract string CancelUrl { get; }

    protected virtual bool IsNew => false;

    /// <summary>Each field with its width, in twelfths: at the smallest screen the whole form fits, with the button.</summary>
    public IEnumerable<(FormField Field, int Width)> DescribingFields =>
    [
        (Text(nameof(Input.Code), "Codice", Input.Code, Instrument.CodeMaximumLength, "Non si può riutilizzare, nemmeno dopo la dismissione.") with
        {
            Required = true,
            ErrorLink = _sameCode is { } same ? ($"/strumenti/{same}", "Apri la sua scheda") : null,
        }, 3),
        (Text(nameof(Input.Description), "Descrizione", Input.Description, Instrument.DescriptionMaximumLength) with { Required = true }, 6),
        (Choice(nameof(Input.TypeId), "Tipo", Input.TypeId, IsNew
            // Written in the list, it is known before choosing and also without scripts.
            ? [.. _lists.Types.Select(t => t with { Name = t.DefaultIntervalMonths is { } months ? $"{t.Name}, ogni {Display.Count(months, "mese", "mesi")}" : $"{t.Name}, senza intervallo previsto" })]
            : _lists.Types) with { Notes = LastCodes.ToDictionary(c => c.Key.ToString(CultureInfo.InvariantCulture), c => $"Ultimo codice usato: {c.Value}") }, 3),
        (Text(nameof(Input.Manufacturer), "Costruttore", Input.Manufacturer, Instrument.NameMaximumLength), 3),
        (Text(nameof(Input.Model), "Modello", Input.Model, Instrument.NameMaximumLength), 3),
        (Text(nameof(Input.Serial), "Matricola", Input.Serial, Instrument.NameMaximumLength), 3),
        (Text(nameof(Input.Range), "Campo di misura", Input.Range, Instrument.DescriptionMaximumLength), 3),
        (Text(nameof(Input.Resolution), "Risoluzione", Input.Resolution, Instrument.NameMaximumLength), 3),
        (Choice(nameof(Input.DepartmentId), "Reparto", Input.DepartmentId, _lists.Departments), 3),
        (Choice(nameof(Input.LocationId), "Ubicazione", Input.LocationId, _lists.Locations), 3),
    ];

    public IEnumerable<(FormField Field, int Width)> CalibrationFields =>
    [
        (Text(nameof(Input.IntervalMonths), "Intervallo di taratura, in mesi", Input.IntervalMonths?.ToString(CultureInfo.InvariantCulture), null,
            IsNew ? "Se lo lasci vuoto vale quello del tipo." : "Obbligatorio se lo strumento è soggetto a taratura.")
            with { Type = "number", Minimum = Instrument.MinimumInterval, Maximum = Instrument.MaximumInterval }, 3),
        (Text(nameof(Input.FirstDueDate), "Prima scadenza", Input.FirstDueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null,
            "Vale solo finché non c'è una taratura.") with { Type = "date" }, 3),
        (Text(nameof(Input.Notes), "Note", Input.Notes, Instrument.NotesMaximumLength) with { Type = "textarea", Rows = 2 }, 12),
    ];

    protected async Task<IActionResult> SaveAsync(InstrumentInput input, Func<Task<int>> save, CancellationToken cancellationToken)
    {
        Input = input;
        try
        {
            // A number or a date that cannot be read is reported beside its field, like any other error.
            var unreadable = ModelState.Where(s => s.Value?.Errors.Count > 0).ToDictionary(s => s.Key, _ => "Valore non valido.");
            return unreadable.Count > 0
                ? throw new InvalidFieldsException(unreadable)
                : RedirectToPage("/Strumenti/Scheda", new { id = await save(), salvato = IsNew ? SavedChange.Strumento : SavedChange.Dati });
        }
        catch (InvalidFieldsException error)
        {
            (Errors, _sameCode, Candidates) = (error.Problems, error.SameCode, error.People);
        }

        await LoadChoicesAsync(cancellationToken);
        return Page();
    }

    protected virtual async Task LoadChoicesAsync(CancellationToken cancellationToken) => _lists = await choices.ExecuteAsync(cancellationToken);

    private FormField Text(string name, string label, string? value, int? maximum, string? help = null) =>
        new(name, label, value) { MaximumLength = maximum, Help = help, Error = Errors.GetValueOrDefault(name) };

    private FormField Choice(string name, string label, int? value, IReadOnlyList<LookupItem> items) =>
        new(name, label, value?.ToString(CultureInfo.InvariantCulture))
        {
            Required = true,
            Error = Errors.GetValueOrDefault(name),
            Options = [.. items.Where(i => i.IsActive || i.Id == value).Select(i => (i.Id.ToString(CultureInfo.InvariantCulture), i.IsActive ? i.Name : $"{i.Name} (non più in uso)"))],
        };
}

[EnableRateLimiting(WebApp.ProbePolicy)] // Saving may ask the directory for the responsible.
public sealed class NuovoModel(ReadInstrumentChoices choices, SaveInstrument save, SuggestCodes suggest) : InstrumentForm(choices)
{
    public override string Heading => "Nuovo strumento";

    public override string CancelUrl => "/strumenti";

    protected override bool IsNew => true;

    public Task OnGetAsync(CancellationToken cancellationToken)
    {
        save.EnsureAllowed();
        return LoadChoicesAsync(cancellationToken);
    }

    protected override async Task LoadChoicesAsync(CancellationToken cancellationToken)
    {
        await base.LoadChoicesAsync(cancellationToken);
        LastCodes = await suggest.ExecuteAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostAsync([FromForm(Name = "")] InstrumentInput input, CancellationToken cancellationToken) =>
        SaveAsync(input, () => save.CreateAsync(input, cancellationToken), cancellationToken);
}

[EnableRateLimiting(WebApp.ProbePolicy)]
public sealed class ModificaModel(ReadInstrumentChoices choices, OpenInstrument open, SaveInstrument save) : InstrumentForm(choices)
{
    public int Id { get; private set; }

    public override string Heading => $"Modifica {Input.Code}";

    public override string CancelUrl => $"/strumenti/{Id}";

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken cancellationToken)
    {
        save.EnsureAllowed();
        Id = id;
        if (await open.ExecuteAsync(id, cancellationToken) is not { } details)
        {
            return NotFound();
        }

        Input = InstrumentInput.From(details.Instrument) with { Responsible = details.Item.Responsible, ResponsibleSeen = details.Item.Responsible };
        Version = Convert.ToBase64String(details.Instrument.RowVersion);
        await LoadChoicesAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(
        int id, [FromForm(Name = "")] InstrumentInput input, [FromForm] string? version, CancellationToken cancellationToken)
    {
        Id = id;
        Version = version ?? "";
        var seen = new byte[8];
        if (!Convert.TryFromBase64String(Version, seen, out var length) || length != seen.Length)
        {
            return BadRequest();
        }

        try
        {
            return await SaveAsync(input, async () =>
            {
                await save.UpdateAsync(id, input, seen, cancellationToken);
                return id;
            }, cancellationToken);
        }
        catch (BusinessRuleException)
        {
            return NotFound(); // The instrument has never existed: instruments are not deleted.
        }
        catch (ConcurrentChangeException)
        {
            // From now on the form refers to the current version: saving again is a conscious choice.
            var details = await open.ExecuteAsync(id, cancellationToken);
            (Conflict, Version) = (true, Convert.ToBase64String(details!.Instrument.RowVersion));
            await LoadChoicesAsync(cancellationToken);
            return Page();
        }
    }
}
