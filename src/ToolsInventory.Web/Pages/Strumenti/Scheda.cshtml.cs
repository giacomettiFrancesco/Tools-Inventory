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

    /// <summary>The loan in the form: the one there is, that may be extended, or what has been typed.</summary>
    public string? LoanTo { get; private set; }

    public DateOnly? LoanReturn { get; private set; }

    public DateOnly Today => clock.Today;

    /// <summary>The condition chosen in a form that has been refused.</summary>
    public InstrumentCondition? To { get; private set; }

    /// <summary>What to say after a change has been saved. Null when the card is simply opened.</summary>
    public string? Done { get; private set; }

    /// <summary>How the instrument is now, after that change. Null when the change already says it.</summary>
    public string? State { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, SavedChange? salvato, CancellationToken cancellationToken)
    {
        var result = await ShowAsync(id, cancellationToken);
        (LoanTo, LoanReturn) = (Details?.Item.LoanTo, Details?.Item.LoanReturn);
        Done = salvato switch
        {
            _ when Details is null => null,
            SavedChange.Strumento => $"Strumento {Details.Item.Code} creato.",
            SavedChange.Dati => $"Dati di {Details.Item.Code} salvati.",
            SavedChange.Condizione => $"{Details.Item.Code} {Display.Sentence(Details.Instrument.Condition, Details.Instrument.ConditionSince)}.",
            SavedChange.Responsabile => Details.Item.Responsible is { } name ? $"Ora il responsabile di {Details.Item.Code} è {name}." : $"Ora {Details.Item.Code} non ha un responsabile.",
            // By time and not by number: one that was left over is lower than others already used.
            SavedChange.Taratura when Calibrations.MaxBy(c => (c.CreatedAt, c.Id)) is { } last => $"Taratura n. {last.Number} registrata.",
            SavedChange.Annullo => "Taratura annullata.",
            _ => null,
        };
        // An instrument out of use has already been said to be so, by its condition.
        State = Details is null || (salvato == SavedChange.Condizione && Details.Item.Status is InstrumentStatus.Retired or InstrumentStatus.OutOfService)
            ? null
            : Display.Sentence(Details.Item.Status, Details.Item.DueDate);
        return result;
    }

    public async Task<IActionResult> OnPostConditionAsync(
        int id, InstrumentCondition to, DateOnly? since, string? reason, string? loanTo, DateOnly? loanReturn, CancellationToken cancellationToken)
    {
        try
        {
            if (ModelState.GetFieldValidationState(nameof(since)) == ModelValidationState.Invalid)
            {
                throw new BusinessRuleException("La data non è valida.");
            }

            if (to == InstrumentCondition.OnLoan && ModelState.GetFieldValidationState(nameof(loanReturn)) == ModelValidationState.Invalid)
            {
                throw new BusinessRuleException("La data del rientro non è valida.");
            }

            await change.ExecuteAsync(id, to, since, reason, new LoanTerms(loanTo, loanReturn), cancellationToken);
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

        (Since, To, LoanTo, LoanReturn) = (since ?? Since, to, loanTo, loanReturn);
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
