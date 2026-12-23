namespace ToolsInventory.Setup;

public interface ISetupStep
{
    string Name { get; }

    /// <summary>Looks for problems without changing anything. Each message says how to fix it.</summary>
    IReadOnlyList<string> Check();

    void Apply();

    /// <summary>Removes what <see cref="Apply"/> did. It must also work after a partial <see cref="Apply"/>.</summary>
    void Undo();
}

public enum SetupOutcome
{
    Completed,
    Planned,
    ChecksFailed,
    RolledBack,
    RollbackIncomplete,
}

/// <summary>Checks every step before applying any; a failure undoes the applied steps in reverse order.</summary>
public sealed class SetupEngine(IReadOnlyList<ISetupStep> steps, TextWriter log)
{
    public SetupOutcome Install(bool planOnly)
    {
        var problems = steps.SelectMany(step => step.Check().Select(problem => $"{step.Name}: {problem}")).ToList();
        foreach (var problem in problems)
        {
            log.WriteLine($"[check] {problem}");
        }

        if (problems.Count > 0)
        {
            return SetupOutcome.ChecksFailed;
        }

        if (planOnly)
        {
            foreach (var step in steps)
            {
                log.WriteLine($"[plan] {step.Name}");
            }

            return SetupOutcome.Planned;
        }

        for (var i = 0; i < steps.Count; i++)
        {
            log.WriteLine($"[apply] {steps[i].Name}");
            try
            {
                steps[i].Apply();
            }
#pragma warning disable CA1031 // Whatever the reason, the server must go back to its initial state.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log.WriteLine($"[error] {steps[i].Name}: {error.Message}");
                return Undo(i) ? SetupOutcome.RolledBack : SetupOutcome.RollbackIncomplete;
            }
        }

        return SetupOutcome.Completed;
    }

    /// <summary>Undoes every step, from the last to the first. Returns false if something could not be removed.</summary>
    public bool Uninstall() => Undo(steps.Count - 1);

    private bool Undo(int from)
    {
        var complete = true;
        for (var i = from; i >= 0; i--)
        {
            log.WriteLine($"[undo] {steps[i].Name}");
            try
            {
                steps[i].Undo();
            }
#pragma warning disable CA1031 // One failure must not prevent the other steps from being undone.
            catch (Exception error)
#pragma warning restore CA1031
            {
                complete = false;
                log.WriteLine($"[error] {steps[i].Name}: {error.Message}");
            }
        }

        return complete;
    }
}
