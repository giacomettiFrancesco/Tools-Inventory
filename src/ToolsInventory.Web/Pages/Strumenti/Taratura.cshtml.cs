using System.Globalization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

[EnableRateLimiting(WebApp.UploadPolicy)]
[RequestTimeout(WebApp.LongRequestPolicy)]
[RequestSizeLimit(MaximumRequest)]
[RequestFormLimits(MultipartBodyLengthLimit = MaximumRequest)]
public sealed class TaraturaModel(OpenInstrument open, RecordCalibration record, ReadCalibrations calibrations, ReadUploadLimit limit, IClock clock) : PageModel
{
    // A little more than the limit of the documents together: slightly larger ones get a message beside the field. IIS stops at 28.6 MB.
    private const int MaximumRequest = 28 * 1024 * 1024;

    public InstrumentListItem? Item { get; private set; }

    public int MaximumMegabytes { get; private set; }

    public CalibrationInput Input { get; private set; } = new();

    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();

    public string? Problem { get; private set; }

    /// <summary>The calibration just recorded on the instrument before this one, when they are recorded one after the other.</summary>
    public (int Number, string Code)? Before { get; private set; }

    /// <summary>Number of a calibration of this instrument that came after that one: who comes back with the browser must not do it twice.</summary>
    public int? AlreadyDone { get; private set; }

    public FormField DateField => new(nameof(Input.Date), "Data della taratura", Input.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
    {
        Type = "date",
        Required = true,
        LatestDate = clock.Today,
        Error = Errors.GetValueOrDefault(nameof(Input.Date)),
        Help = $"È proposta oggi, {Display.Date(clock.Today)}: controlla che sia quella del certificato.",
    };

    public FormField NotesField => new(nameof(Input.Notes), "Note", Input.Notes)
    {
        Type = "textarea",
        MaximumLength = Calibration.NotesMaximumLength,
        Error = Errors.GetValueOrDefault(nameof(Input.Notes)),
        Help = "Obbligatorie se esito e decisione sono in contrasto.",
    };

    public IEnumerable<(string Name, string Legend, (bool Value, string Label)[] Options, bool? Value)> Choices =>
    [
        (nameof(Input.InTolerance), "Esito", [(true, "In tolleranza"), (false, "Fuori tolleranza")], Input.InTolerance),
        (nameof(Input.Suitable), "Decisione", [(true, "Idoneo"), (false, "Non idoneo")], Input.Suitable),
    ];

    /// <param name="id">Instrument.</param>
    /// <param name="dopo">Instrument of the calibration just recorded.</param>
    /// <param name="numero">Its number.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<IActionResult> OnGetAsync(int id, int? dopo, int? numero, CancellationToken cancellationToken)
    {
        // Almost always it is recorded on the same day.
        Input = new CalibrationInput { RequestId = Guid.NewGuid(), Date = clock.Today };
        // Said only if it is true: the address can be written by anybody.
        if (dopo is { } before && numero is { } number && (await calibrations.OfInstrumentAsync(before, cancellationToken)).FirstOrDefault(c => c.Number == number) is { } recorded
            && await open.ExecuteAsync(before, cancellationToken) is { } previous)
        {
            Before = (number, previous.Item.Code);
            // By time and not by number: a number that was left over is lower than others already used.
            AlreadyDone = (await calibrations.OfInstrumentAsync(id, cancellationToken)).Where(c => (c.CreatedAt, c.Id).CompareTo((recorded.CreatedAt, recorded.Id)) > 0 && c.Void is null).Max(c => c.Number);
        }

        return await ShowAsync(id, cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(
        int id, [FromForm(Name = "")] CalibrationInput input, [FromForm(Name = RecordCalibration.DocumentField)] IReadOnlyList<IFormFile>? files,
        int? prossimo, CancellationToken cancellationToken)
    {
        Input = input;
        var unreadable = ModelState.Where(s => s.Value?.Errors.Count > 0).ToDictionary(s => s.Key, _ => "Valore non valido.");
        try
        {
            if (unreadable.Count > 0)
            {
                throw new InvalidFieldsException(unreadable);
            }

            // Large files are already on disk, in temporary files that ASP.NET Core closes and removes at the end of the request.
            await record.ExecuteAsync(id, input, [.. (files ?? []).Select(f => new UploadedDocument(f.FileName, f.OpenReadStream()))], cancellationToken);
            return prossimo is { } next
                ? RedirectToPage(new { id = next, dopo = id, numero = input.Number })
                : RedirectToPage("/Strumenti/Scheda", new { id, salvato = SavedChange.Taratura });
        }
        catch (InvalidFieldsException error)
        {
            Errors = error.Problems;
        }
        catch (BusinessRuleException error)
        {
            // Nothing has been saved with this form: the next sending is a new one.
            (Problem, Input) = (error.Message, input with { RequestId = Guid.NewGuid() });
        }

        return await ShowAsync(id, cancellationToken);
    }

    private async Task<IActionResult> ShowAsync(int id, CancellationToken cancellationToken)
    {
        ModelState.Clear();
        MaximumMegabytes = await limit.MegabytesAsync(cancellationToken);
        Item = (await open.ExecuteAsync(id, cancellationToken))?.Item;
        if (Item is null)
        {
            return NotFound();
        }

        if (Item.Condition == InstrumentCondition.Retired)
        {
            // Before the PDFs are chosen, and not after they have been sent. No number is kept for what cannot be recorded.
            Problem = RecordCalibration.Retired;
            Input = Input with { Number = null };
            return Page();
        }

        // The same as before, unless it has been used, or left for so long that somebody else has it.
        var number = await record.ReserveNumberAsync(id, Input.Number, cancellationToken);
        if (Input.Number is { } shown && shown != number)
        {
            Problem ??= RecordCalibration.NumberTaken(shown);
        }

        Input = Input with { Number = number };
        return Page();
    }
}
