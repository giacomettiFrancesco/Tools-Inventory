using System.Text.Json;
using ToolsInventory.Infrastructure;

namespace ToolsInventory.Setup;

public enum ChangeKind
{
    Update = 1,
    Rollback,
    Configure,
    MoveDatabase,
    Activate,
}

/// <param name="Active">Of the server that was active.</param>
/// <param name="Own">The one that this server believed to be its own.</param>
public sealed record ActivationEpochs(int Active, int Own);

/// <summary>
/// A change that has begun on a complete installation. It is written before touching anything and removed at the end: found
/// by a later run, it says what has to be put back (FR-071).
/// </summary>
public sealed record ServerChange
{
    public required ChangeKind Kind { get; init; }
    public required SetupAnswers Answers { get; init; }
    public required string Version { get; init; }

    /// <summary>Migrations that were in the database before.</summary>
    public IReadOnlyList<string> Schema { get; init; } = [];

    /// <summary>Copy of the database made by this change.</summary>
    public string? Backup { get; init; }

    /// <summary>The database in use before.</summary>
    public SqlTarget? Database { get; init; }

    /// <summary>The maintenance is of this change, which must also end it. Otherwise an administrator had started it.</summary>
    public bool StartedMaintenance { get; init; }

    /// <summary>Entries of the audit log when the copy was made: with more, the copy no longer has all the data.</summary>
    public long? AuditEntries { get; init; }

    /// <summary>The copy is being put back: until it is finished the database cannot be read.</summary>
    public bool Restoring { get; init; }

    /// <summary>For an activation: where it started from.</summary>
    public ActivationEpochs? Epochs { get; init; }

    /// <summary>The folder of the version was not there before.</summary>
    public bool IsNewVersion { get; init; }
}

/// <summary>
/// The steps started on this server and the answers they were made with, on disk: it survives a crash or a restart in
/// the middle of Setup. What has to be removed is read from here, never from the answers of today.
/// </summary>
public sealed class SetupJournal
{
    /// <summary>Versions kept on the server: the one in use and those to go back to.</summary>
    private const int VersionsKept = 3;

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

    /// <summary>The version in use.</summary>
    public string? Version => _content.Version;

    /// <summary>The versions used before, still on the server, from the oldest.</summary>
    public IReadOnlyList<string> Previous => _content.Previous ?? [];

    /// <summary>The last change has ended, and its maintenance perhaps has not: the next run ends it.</summary>
    public bool MustReopen => _content.MustReopen;

    /// <summary>A change that has begun and has not ended.</summary>
    public ServerChange? Change => _content.Change;

    public void Started(string step) => Save(_content with { Steps = [.. _content.Steps, step], Answers = _content.Answers ?? _answers });

    public void Undone(string step) => Save(_content with { Steps = [.. _content.Steps.Where(s => s != step)], Complete = false });

    public void Completed(string? version = null) => Save(_content with { Complete = true, Version = version ?? _content.Version });

    /// <summary>Written again also during the change, when there is more to say about it.</summary>
    public void Begin(ServerChange change) => Save(_content with { Change = change });

    /// <summary>The server is as it was.</summary>
    public void Abandon() => Save(_content with { Change = null });

    /// <summary>The server is as the change wanted it. Returns the versions that are no longer needed.</summary>
    public IReadOnlyList<string> Finish()
    {
        var change = _content.Change ?? throw new InvalidOperationException("There is no change to finish.");
        var earlier = _content.Version is { } used && used != change.Version && change.Kind != ChangeKind.Rollback ? Previous.Append(used) : Previous;
        List<string> all = [.. earlier.Where(v => v != change.Version).Distinct()];
        var kept = all.TakeLast(VersionsKept - 1).ToList();
        if (change.Kind == ChangeKind.Rollback && _content.Version is { } left)
        {
            all.Add(left); // The version that did not work: it comes back with its package.
        }

        Save(_content with { Answers = change.Answers, Version = change.Version, Previous = kept, Change = null, MustReopen = change.StartedMaintenance });
        return [.. all.Except(kept)];
    }

    /// <summary>The users can work again.</summary>
    public void Reopened() => Save(_content with { MustReopen = false });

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

    private sealed record JournalContent(
        IReadOnlyList<string> Steps, bool Complete, SetupAnswers? Answers, string? Version = null, IReadOnlyList<string>? Previous = null, ServerChange? Change = null,
        bool MustReopen = false);
}
