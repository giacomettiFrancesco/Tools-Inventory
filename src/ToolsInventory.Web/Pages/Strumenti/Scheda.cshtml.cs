using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Calibrations;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.People;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Web.Pages.Strumenti;

/// <summary>What has just been saved and brought back to the card. The names are those of the address.</summary>
public enum SavedChange
{
    Strumento,
    Dati,
    Condizione,
    Responsabile,
    Taratura,
    Annullo,
}

public sealed class SchedaModel(OpenInstrument open, ChangeCondition change, ReadAssignments assignments, ReadCalibrations calibrations, IClock clock) : PageModel
{
    public InstrumentDetails? Details { get; private set; }

    public IReadOnlyList<AssignmentPeriod> Assignments { get; private set; } = [];

    public IReadOnlyList<CalibrationItem> Calibrations { get; private set; } = [];

    /// <summary>The one that decides the due date: the first valid one, as the list is ordered by date.</summary>
    public int? CurrentCalibration => Calibrations.FirstOrDefault(c => c.Void is null)?.Id;

    public string? Problem { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>Since when, in the form of the condition.</summary>
    public DateOnly Since { get; private set; } = clock.Today;

    public DateOnly Today => clock.Today;

    /// <summary>The condition chosen in a form that has been refused.</summary>
    public InstrumentCondition? To { get; private set; }

    /// <summary>What to say after a change has been saved. Null when the card is simply opened.</summary>
    public string? Done { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, SavedChange? salvato, CancellationToken cancellationToken)
    {
        var result = await ShowAsync(id, cancellationToken);
        Done = salvato switch
        {
            SavedChange.Strumento => "Strumento creato.",
            SavedChange.Dati => "Dati salvati.",
            SavedChange.Condizione => "Condizione cambiata.",
            SavedChange.Responsabile => "Responsabile aggiornato.",
            SavedChange.Taratura => $"Taratura n. {Calibrations.Max(c => c.Number)} registrata.",
            SavedChange.Annullo => "Taratura annullata.",
            _ => null,
        };
        return result;
    }

    public async Task<IActionResult> OnPostConditionAsync(int id, InstrumentCondition to, DateOnly? since, string? reason, CancellationToken cancellationToken)
    {
        try
        {
            if (ModelState.GetFieldValidationState(nameof(since)) == ModelValidationState.Invalid)
            {
                throw new BusinessRuleException("La data non è valida.");
            }

            await change.ExecuteAsync(id, to, since, reason, cancellationToken);
            return RedirectToPage(new { id, salvato = SavedChange.Condizione });
        }
        catch (BusinessRuleException error)
        {
            (Problem, Reason) = (error.Message, reason);
        }
        catch (ConcurrentChangeException)
        {
            (Problem, Reason) = ("Qualcun altro ha appena modificato lo strumento. Controlla i dati e riprova.", reason);
        }

        (Since, To) = (since ?? Since, to);
        ModelState.Clear();
        return await ShowAsync(id, cancellationToken);
    }

    private async Task<IActionResult> ShowAsync(int id, CancellationToken cancellationToken)
    {
        Details = await open.ExecuteAsync(id, cancellationToken);
        Assignments = await assignments.HistoryAsync(id, cancellationToken);
        Calibrations = await calibrations.OfInstrumentAsync(id, cancellationToken);
        return Details is null ? NotFound() : Page();
    }
}
