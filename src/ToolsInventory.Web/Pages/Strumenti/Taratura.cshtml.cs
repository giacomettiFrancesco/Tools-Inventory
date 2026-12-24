using System.Globalization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

[EnableRateLimiting(WebApp.UploadPolicy)]
[RequestTimeout(WebApp.LongRequestPolicy)]
[RequestSizeLimit(MaximumRequest)]
[RequestFormLimits(MultipartBodyLengthLimit = MaximumRequest)]
public sealed class TaraturaModel(ICaller caller, OpenInstrument open, RecordCalibration record, ReadCalibrations calibrations, ReadUploadLimit limit, IClock clock) : PageModel
{
    // A little more than the limit of the documents together: slightly larger ones get a message beside the field. IIS stops at 28.6 MB.
    private const int MaximumRequest = 28 * 1024 * 1024;

    public InstrumentListItem? Item { get; private set; }

    public Instrument? Instrument { get; private set; }

    /// <summary>The one that decides the due date now.</summary>
    public CalibrationItem? Last { get; private set; }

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
        Help = "È proposta oggi: controlla il certificato.",
    };

    public FormField NotesField => new(nameof(Input.Notes), "Note", Input.Notes)
    {
        Type = "textarea",
        MaximumLength = Calibration.NotesMaximumLength,
        Error = Errors.GetValueOrDefault(nameof(Input.Notes)),
        Rows = 2,
        Help = "Obbligatorie se esito e decisione sono in contrasto.",
    };

    public IEnumerable<(string Name, string Legend, string Help, (bool Value, string Label)[] Options, bool? Value)> Choices =>
    [
        (nameof(Input.InTolerance), "Esito", "Che cosa dice il certificato", [(true, "In tolleranza"), (false, "Fuori tolleranza")], Input.InTolerance),
        (nameof(Input.Suitable), "Decisione", "Se lo strumento si può usare", [(true, "Idoneo"), (false, "Non idoneo")], Input.Suitable),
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

    /// <summary>For the script of the page, when the date changes: the rule stays here, in its only place.</summary>
    /// <param name="id">Instrument.</param>
    /// <param name="data">Date of the calibration.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<IActionResult> OnGetScadenzaAsync(int id, DateOnly? data, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.RecordCalibration); // Like the page it belongs to.
        return await ReadInstrumentAsync(id, cancellationToken) ? Content(NewDueDate(ModelState.IsValid ? data : null)) : NotFound();
    }

    /// <summary>What becomes of the due date with a calibration of that day. It says so with its condition: the decision is still to be made.</summary>
    public string NewDueDate(DateOnly? date)
    {
        if (date is not { } day || day > clock.Today || day.Year < 1970)
        {
            return "Dipende dalla data della taratura";
        }

        if (!Instrument!.SubjectToCalibration)
        {
            return "Nessuna: lo strumento non è soggetto a taratura";
        }

        if (Last?.Date > day)
        {
            return $"Non cambia: decide quella del {Display.Date(Last.Date)}, più recente";
        }

        var due = StatusRule.DueDateOf(new CalibrationFacts
        {
            Condition = Instrument.Condition,
            SubjectToCalibration = true,
            IntervalMonths = Instrument.IntervalMonths,
            FirstDueDate = Instrument.FirstDueDate,
            LastDate = day,
            LastSuitable = true,
        });
        return $"{Display.Date(due)}, con data {Display.Date(day)} e decisione Idoneo. Nessuna, se è Non idoneo";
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
        if (!await ReadInstrumentAsync(id, cancellationToken))
        {
            return NotFound();
        }

        if (Item!.Condition == InstrumentCondition.Retired)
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

    private async Task<bool> ReadInstrumentAsync(int id, CancellationToken cancellationToken)
    {
        if (await open.ExecuteAsync(id, cancellationToken) is not { } details)
        {
            return false;
        }

        (Item, Instrument) = (details.Item, details.Instrument);
        Last = (await calibrations.OfInstrumentAsync(id, cancellationToken)).FirstOrDefault(c => c.Void is null);
        return true;
    }
}
