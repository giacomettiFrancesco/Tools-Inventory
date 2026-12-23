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

/// <summary>The steps started on this server, on disk: it survives a crash or a restart in the middle of Setup.</summary>
public sealed class SetupJournal(string path)
{
    private JournalContent _content = File.Exists(path)
        ? JsonSerializer.Deserialize<JournalContent>(File.ReadAllText(path)) ?? new([], false)
        : new([], false);

    public IReadOnlyList<string> Steps => _content.Steps;

    public bool IsComplete => _content.Complete;

    public void Started(string step) => Save(_content with { Steps = [.. _content.Steps, step] });

    public void Undone(string step) => Save(new JournalContent([.. _content.Steps.Where(s => s != step)], false));

    public void Completed() => Save(_content with { Complete = true });

    private void Save(JournalContent content)
    {
        _content = content;
        var folder = new DirectoryInfo(Path.GetDirectoryName(path)!);
        if (content.Steps.Count == 0)
        {
            if (folder.Exists)
            {
                folder.Delete(recursive: true);
                if (!folder.Parent!.EnumerateFileSystemInfos().Any())
                {
                    folder.Parent.Delete();
                }
            }

            return;
        }

        if (!folder.Exists)
        {
            // Setup obeys this file when it removes things: nobody else may write it.
            folder.Create();
            Permissions.Set(folder);
        }

        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        JsonSerializer.Serialize(file, content);
    }

    private sealed record JournalContent(IReadOnlyList<string> Steps, bool Complete);
}

/// <summary>Checks every step before applying any; a failure undoes the applied steps in reverse order.</summary>
public sealed class SetupEngine(IReadOnlyList<ISetupStep> steps, SetupJournal journal, TextWriter log)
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
                return SetupOutcome.ChecksFailed;
            }

            if (!Undo())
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
                return Undo() ? SetupOutcome.RolledBack : SetupOutcome.RollbackIncomplete;
            }
        }

        journal.Completed();
        return SetupOutcome.Completed;
    }

    /// <summary>Undoes the steps in the journal, from the last to the first. Returns false if something is left.</summary>
    public bool Undo()
    {
        var complete = true;
        foreach (var id in journal.Steps.Reverse().ToList())
        {
            var step = steps.FirstOrDefault(s => s.Id == id);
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
