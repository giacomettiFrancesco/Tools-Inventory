using System.Text.Json;

namespace ToolsInventory.Setup;

public interface ISetupStep
{
    /// <summary>Stable identifier, written in the journal.</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>Looks for problems without changing the server. Each message says how to fix it.</summary>
    IReadOnlyList<string> Check();

    void Apply();

    /// <summary>
    /// Removes what <see cref="Apply"/> did. It must also work after a partial <see cref="Apply"/>. It is only called
    /// for steps found in the journal, so it never removes something that Setup did not create.
    /// </summary>
    void Undo();
}

public enum SetupOutcome
{
    Completed = 1,
    AlreadyInstalled,
    Planned,
    ChecksFailed,
    RolledBack,
    RollbackIncomplete,
}

/// <summary>Checks every step before applying any; a failure undoes the applied steps in reverse order.</summary>
/// <param name="steps">Steps of this run.</param>
/// <param name="journal">What has been done on this server.</param>
/// <param name="log">Where to write the progress.</param>
/// <param name="recorded">The same steps, made with the answers in the journal: they undo what another run has done.</param>
/// <param name="version">Version being installed.</param>
public sealed class SetupEngine(
    IReadOnlyList<ISetupStep> steps, SetupJournal journal, TextWriter log, IReadOnlyList<ISetupStep>? recorded = null, string? version = null)
{
    public SetupOutcome Install(bool planOnly)
    {
        if (journal.IsComplete)
        {
            log.WriteLine("Già installato su questo server: nulla da fare.");
            return SetupOutcome.AlreadyInstalled;
        }

        if (journal.Steps.Count > 0)
        {
            log.WriteLine("Un'esecuzione precedente si è interrotta: prima va rimosso ciò che ha lasciato.");
            if (planOnly)
            {
                // The checks would find those remains and call them problems: they are made after the cleaning.
                foreach (var name in journal.Steps.Reverse().Select(id => (recorded ?? steps).FirstOrDefault(s => s.Id == id)?.Name ?? id))
                {
                    log.WriteLine($"[previsto] Rimozione: {name}");
                }

                log.WriteLine("[previsto] Poi i controlli e una nuova installazione.");
                return SetupOutcome.Planned;
            }

            if (!UndoRecorded())
            {
                return SetupOutcome.RollbackIncomplete;
            }
        }

        var problems = steps.SelectMany(step => step.Check().Select(problem => $"{step.Name}: {problem}")).ToList();
        foreach (var problem in problems)
        {
            log.WriteLine($"[controllo] {problem}");
        }

        if (problems.Count > 0)
        {
            return SetupOutcome.ChecksFailed;
        }

        if (planOnly)
        {
            foreach (var step in steps)
            {
                log.WriteLine($"[previsto] {step.Name}");
            }

            return SetupOutcome.Planned;
        }

        foreach (var step in steps)
        {
            log.WriteLine($"[eseguo] {step.Name}");
            try
            {
                journal.Started(step.Id);
                step.Apply();
            }
#pragma warning disable CA1031 // Whatever the reason, the server must go back to its initial state.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log.WriteLine($"[errore] {step.Name}: {error.Message}");
                return Undo(steps) ? SetupOutcome.RolledBack : SetupOutcome.RollbackIncomplete;
            }
        }

        journal.Completed(version);
        return SetupOutcome.Completed;
    }

    /// <summary>Undoes what another run has done. Returns false if something is left.</summary>
    public bool UndoRecorded() => Undo(recorded ?? steps);

    private bool Undo(IReadOnlyList<ISetupStep> made)
    {
        // From the last to the first.
        var complete = true;
        foreach (var id in journal.Steps.Reverse().ToList())
        {
            var step = made.FirstOrDefault(s => s.Id == id);
            if (step is null)
            {
                log.WriteLine($"[errore] Il passo {id} non è noto a questa versione di Setup.");
                complete = false;
                continue;
            }

            log.WriteLine($"[annullo] {step.Name}");
            try
            {
                step.Undo();
                journal.Undone(id);
            }
#pragma warning disable CA1031 // One failure must not prevent the other steps from being undone.
            catch (Exception error)
#pragma warning restore CA1031
            {
                complete = false;
                log.WriteLine($"[errore] {step.Name}: {error.Message}");
            }
        }

        return complete;
    }
}
