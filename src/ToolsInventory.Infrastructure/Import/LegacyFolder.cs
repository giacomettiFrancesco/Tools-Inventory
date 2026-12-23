using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ToolsInventory.Application.Import;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Infrastructure.Import;

/// <summary>
/// The folder with the history (brief §5.6). Documents are looked up in the list of what is really there, made without
/// following links: a path that would lead elsewhere can never be opened, however it is written.
/// </summary>
public sealed class LegacyFolder(string root) : ILegacySource
{
    private const string ManifestFile = "manifest.json";
    private readonly Lazy<Contents> _documents = new(() => Scan(Path.Combine(root, LegacyFormat.DocumentsFolder)));

    public int? ReadVersion(ICollection<ImportProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var path = Path.Combine(root, ManifestFile);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(path));
            if (manifest.RootElement.ValueKind == JsonValueKind.Object && manifest.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number))
            {
                return number;
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // Reported below, like a manifest without its version.
        }

        problems.Add(new ImportProblem(ManifestFile, null, null, true, "Non si legge la versione. Il contenuto deve essere {\"version\": 1}."));
        return null;
    }

    public IEnumerable<LegacyLine> Read(string file, IReadOnlyList<string> columns, ICollection<ImportProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(problems);
        var (text, problem) = ReadText(Path.Combine(root, file));
        if (text is null)
        {
            problems.Add(new ImportProblem(file, null, null, true, problem!));
            yield break;
        }

        List<string>? header = null;
        foreach (var (number, fields, error) in Csv.Parse(text))
        {
            if (error is not null)
            {
                problems.Add(new ImportProblem(file, number, null, true, error));
                if (header is null)
                {
                    yield break;
                }
            }
            else if (header is null)
            {
                header = [.. fields.Select(f => f.Trim())];
                if (HeaderProblem(header, columns) is { } wrong)
                {
                    problems.Add(new ImportProblem(file, number, null, true, wrong));
                    yield break;
                }
            }
            else if (fields.Count != header.Count)
            {
                problems.Add(new ImportProblem(
                    file, number, null, true, $"{fields.Count} valori invece di {header.Count}. Un testo che contiene ; o un a capo va tra virgolette."));
            }
            else
            {
                yield return new LegacyLine(number, header.Zip(fields).ToDictionary(p => p.First, p => p.Second.Trim(), StringComparer.Ordinal));
            }
        }

        if (header is null)
        {
            problems.Add(new ImportProblem(file, null, null, true, "Il file è vuoto: manca la riga con i nomi delle colonne."));
        }
    }

    public async Task<LegacyFile> ExamineAsync(string relativePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var path = relativePath.Replace('\\', '/');
        var segments = path.Split('/');
        if (path.StartsWith('/') || path.Contains(':', StringComparison.Ordinal) || segments.Any(s => s is "." or "..") || _documents.Value.Links.Any(l => IsUnder(path, l)))
        {
            return new LegacyFile(LegacyPathState.Forbidden);
        }

        if (_documents.Value.Closed.Any(c => IsUnder(path, c)))
        {
            return new LegacyFile(LegacyPathState.Unreadable);
        }

        if (!_documents.Value.Files.TryGetValue(path, out var full))
        {
            return new LegacyFile(LegacyPathState.Missing);
        }

        try
        {
            await using var content = Open(relativePath);
            if (content.Length > CalibrationDocument.MaximumBytes)
            {
                return new LegacyFile(LegacyPathState.TooLarge, content.Length);
            }

            var start = new byte[5];
            var read = await content.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);
            content.Position = 0;
            return new LegacyFile(
                LegacyPathState.Found, content.Length, await SHA256.HashDataAsync(content, cancellationToken), start.AsSpan(0, read).SequenceEqual("%PDF-"u8));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new LegacyFile(LegacyPathState.Unreadable);
        }
    }

    public IReadOnlyList<string> ListDocuments(ICollection<ImportProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        const string folder = LegacyFormat.DocumentsFolder;
        foreach (var closed in _documents.Value.Closed)
        {
            problems.Add(new ImportProblem(folder, null, null, true, $"La cartella {folder}/{closed} non si può leggere: controlla i permessi. I file vanno copiati, non spostati."));
        }

        foreach (var link in _documents.Value.Links)
        {
            problems.Add(new ImportProblem(folder, null, null, false, $"{folder}/{link} è un collegamento: non viene seguito. Copia i file veri."));
        }

        return [.. _documents.Value.Files.Keys.Order(StringComparer.OrdinalIgnoreCase)];
    }

    public Stream Open(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return new FileStream(
            _documents.Value.Files[relativePath.Replace('\\', '/')], FileMode.Open, FileAccess.Read, FileShare.Read, 81_920, FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static bool IsUnder(string path, string link) =>
        link.Length == 0 || path.Equals(link, StringComparison.OrdinalIgnoreCase) || path.StartsWith(link + "/", StringComparison.OrdinalIgnoreCase);

    private static (string? Text, string? Problem) ReadText(string path)
    {
        try
        {
            // Not File.ReadAllText: after a mark at the start it would replace the wrong bytes in silence.
            ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
            return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes), null);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, "Il file non c'è. Se non ci sono dati, lascia solo la riga con i nomi delle colonne.");
        }
        catch (DecoderFallbackException)
        {
            return (null, "Il file non è in UTF-8: gli accenti andrebbero persi. Salvalo di nuovo come UTF-8.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, "Il file non si può leggere: controlla che non sia aperto in un altro programma e i permessi della cartella.");
        }
    }

    private static string? HeaderProblem(List<string> header, IReadOnlyList<string> columns)
    {
        var (missing, unknown) = (columns.Except(LegacyFormat.OptionalColumns).Except(header).ToList(), header.Except(columns).ToList());
        return missing.Count > 0 ? $"Mancano le colonne: {string.Join(", ", missing)}. Il separatore è il punto e virgola."
            : unknown.Count > 0 ? $"Colonne non previste: {string.Join(", ", unknown.Select(u => u.Length <= 80 ? u : u[..80] + "…"))}."
            : header.Distinct().Count() != header.Count ? "Una colonna è ripetuta."
            : null;
    }

    /// <param name="Files">Full path of every file, by relative path.</param>
    /// <param name="Links">Links, that are never followed. The empty one is the folder itself.</param>
    /// <param name="Closed">Folders that cannot be listed. The empty one is the folder itself.</param>
    private sealed record Contents(Dictionary<string, string> Files, List<string> Links, List<string> Closed);

    private static Contents Scan(string folder)
    {
        var contents = new Contents(new(StringComparer.OrdinalIgnoreCase), [], []);
        var start = new DirectoryInfo(folder);
        if (start.Exists)
        {
            Add(start, "");
        }

        return contents;

        void Add(FileSystemInfo item, string path)
        {
            if (IsLink(item))
            {
                contents.Links.Add(path);
            }
            else if (item is DirectoryInfo directory)
            {
                try
                {
                    foreach (var inner in directory.GetFileSystemInfos())
                    {
                        Add(inner, path.Length == 0 ? inner.Name : $"{path}/{inner.Name}");
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    contents.Closed.Add(path);
                }
            }
            else
            {
                contents.Files.TryAdd(path, item.FullName);
            }
        }

        // Files compacted by the deduplication of Windows are reparse points too, but they lead nowhere else.
        static bool IsLink(FileSystemInfo item) => item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.LinkTarget is not null;
    }
}

/// <summary>Values separated by semicolons, quoted as RFC 4180 says. A wrong row does not stop the following ones.</summary>
internal static class Csv
{
    public static IEnumerable<(int Line, List<string> Fields, string? Error)> Parse(string text)
    {
        var (position, line) = (0, 1);
        while (position < text.Length)
        {
            var start = line;
            var (fields, error) = ReadRow(text, ref position, ref line);
            if (error is not null || fields.Count > 1 || fields[0].Trim().Length > 0)
            {
                yield return (start, fields, error);
            }
        }
    }

    private static (List<string> Fields, string? Error) ReadRow(string text, ref int position, ref int line)
    {
        var fields = new List<string>();
        while (true)
        {
            string field;
            if (position < text.Length && text[position] == '"')
            {
                if (ReadQuoted(text, ref position, ref line) is not { } quoted)
                {
                    return (fields, "Le virgolette aperte in questa riga non si chiudono.");
                }

                field = quoted;
                if (position < text.Length && text[position] is not (';' or '\r' or '\n'))
                {
                    SkipLine(text, ref position, ref line);
                    return (fields, "Dopo le virgolette di chiusura c'è altro testo. Le virgolette dentro un testo si scrivono doppie.");
                }
            }
            else
            {
                var end = text.AsSpan(position).IndexOfAny(";\r\n");
                end = end < 0 ? text.Length : position + end;
                field = text[position..end];
                position = end;
            }

            fields.Add(field);
            if (position < text.Length && text[position] == ';')
            {
                position++;
                continue;
            }

            SkipLine(text, ref position, ref line);
            return (fields, null);
        }
    }

    /// <summary>From the opening quotes to after the closing ones. Null when they never close.</summary>
    private static string? ReadQuoted(string text, ref int position, ref int line)
    {
        var value = new StringBuilder();
        for (position++; position < text.Length; position++)
        {
            if (text[position] == '"')
            {
                if (position + 1 < text.Length && text[position + 1] == '"')
                {
                    position++;
                }
                else
                {
                    position++;
                    return value.ToString();
                }
            }
            else if (text[position] == '\n')
            {
                line++;
            }

            value.Append(text[position]);
        }

        return null;
    }

    private static void SkipLine(string text, ref int position, ref int line)
    {
        var end = text.AsSpan(position).IndexOfAny('\r', '\n');
        if (end < 0)
        {
            position = text.Length;
            return;
        }

        position += end;
        position += text.AsSpan(position).StartsWith("\r\n") ? 2 : 1;
        line++;
    }
}
