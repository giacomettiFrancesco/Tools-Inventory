using System.Text.Json;

namespace ToolsInventory.Setup;

/// <summary>
/// The steps started on this server and the answers they were made with, on disk: it survives a crash or a restart in
/// the middle of Setup. What has to be removed is read from here, never from the answers of today.
/// </summary>
public sealed class SetupJournal
{
    private readonly string _path;
    private readonly SetupAnswers? _answers;
    private JournalContent _content;

    /// <param name="path">File of the journal, in a folder of its own inside the data folder.</param>
    /// <param name="answers">Answers of this run, recorded with the first step.</param>
    /// <exception cref="InvalidDataException">The journal cannot be trusted or read. Nothing may be removed.</exception>
    public SetupJournal(string path, SetupAnswers? answers = null)
    {
        (_path, _answers) = (path, answers);
        _content = Read(path);
    }

    public IReadOnlyList<string> Steps => _content.Steps;

    public bool IsComplete => _content.Complete;

    /// <summary>The answers of the run that started the steps, or null when there are none.</summary>
    public SetupAnswers? Recorded => _content.Answers;

    public void Started(string step) => Save(_content with { Steps = [.. _content.Steps, step], Answers = _content.Answers ?? _answers });

    public void Undone(string step) => Save(_content with { Steps = [.. _content.Steps.Where(s => s != step)], Complete = false });

    public void Completed() => Save(_content with { Complete = true });

    private static JournalContent Read(string path)
    {
        if (!File.Exists(path))
        {
            return new([], false, null);
        }

        // Setup removes what this file says, with the rights of an administrator: nobody else may have written it.
        var folder = new DirectoryInfo(Path.GetDirectoryName(path)!);
        var writers = Permissions.WritersOf(folder).Concat(Permissions.WritersOf(folder.Parent!, recursive: false)).Distinct().ToList();
        if (writers.Count > 0)
        {
            throw new InvalidDataException(
                $"Il diario {path} può essere stato modificato da {string.Join(", ", writers)}: Setup non lo usa. Controlla la cartella e, se non è tua, eliminala.");
        }

        try
        {
            return JsonSerializer.Deserialize<JournalContent>(File.ReadAllText(path)) ?? throw new JsonException();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(
                $"Il diario {path} è danneggiato: Setup non sa cosa ha installato. Rimuovi a mano sito, pool, attività pianificata e cartelle, poi elimina il file.", error);
        }
    }

    private void Save(JournalContent content)
    {
        var folder = new DirectoryInfo(Path.GetDirectoryName(_path)!);
        if (content.Steps.Count == 0)
        {
            _content = new([], false, null);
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

        _content = content;
        if (!folder.Exists)
        {
            Permissions.Secure(folder.Parent!);
            Permissions.Secure(folder);
        }

        // Written beside and then swapped: a crash leaves the old journal or the new one, never half of it.
        var temporary = _path + ".new";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(file, content);
        }

        File.Move(temporary, _path, overwrite: true);
    }

    private sealed record JournalContent(IReadOnlyList<string> Steps, bool Complete, SetupAnswers? Answers);
}
