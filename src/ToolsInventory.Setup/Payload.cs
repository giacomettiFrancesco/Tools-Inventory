using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ToolsInventory.Setup;

/// <summary>Version and SHA-256 of every file, by relative path with forward slashes.</summary>
public sealed record PayloadManifest(string Version, IReadOnlyDictionary<string, string> Files);

/// <summary>
/// The application inside Setup: a ZIP archive and the list of its hashes. Every file is checked while it is
/// extracted, and again whenever the installation is verified (SEC-18).
/// </summary>
public sealed class Payload(PayloadManifest manifest, Func<Stream> open)
{
    public const string ManifestName = "manifest.json";
    private const string Resource = "payload.zip";

    public string Version => manifest.Version;

    /// <summary>The archive embedded by scripts/package.ps1, or null in a development build.</summary>
    public static Payload? Embedded()
    {
        var assembly = Assembly.GetExecutingAssembly();
        return assembly.GetManifestResourceInfo(Resource) is null
            ? null
            : FromArchive(() => assembly.GetManifestResourceStream(Resource)!);
    }

    public static Payload FromFile(string path) => FromArchive(() => File.OpenRead(path));

    private static Payload FromArchive(Func<Stream> open)
    {
        using var stream = open();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = archive.GetEntry(ManifestName) ?? throw new InvalidDataException("Il pacchetto non contiene l'elenco dei file.");
        using var content = entry.Open();
        var manifest = JsonSerializer.Deserialize<PayloadManifest>(content, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("L'elenco dei file è vuoto.");
        return new Payload(manifest, open);
    }

    /// <summary>Checks the archive without writing anything.</summary>
    public IReadOnlyList<string> Problems()
    {
        try
        {
            using var stream = open();
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var found = archive.Entries.Where(e => e.FullName != ManifestName && !e.FullName.EndsWith('/')).ToDictionary(e => e.FullName);
            return
            [
                .. manifest.Files.Keys.Where(name => !IsSafe(name)).Select(name => $"{name}: percorso non ammesso."),
                .. manifest.Files.Keys.Except(found.Keys).Select(name => $"{name}: manca."),
                .. found.Keys.Except(manifest.Files.Keys).Select(name => $"{name}: non previsto."),
                .. manifest.Files.Where(f => found.TryGetValue(f.Key, out var entry) && Hash(entry.Open()) != f.Value).Select(f => $"{f.Key}: modificato."),
            ];
        }
        catch (InvalidDataException error)
        {
            return [error.Message];
        }
    }

    public void ExtractTo(string directory)
    {
        using var stream = open();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var (name, hash) in manifest.Files)
        {
            var entry = archive.GetEntry(name);
            if (!IsSafe(name) || entry is null)
            {
                throw new InvalidDataException($"Il pacchetto non è valido: {name}.");
            }

            var path = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
            if (Hash(File.OpenRead(path)) != hash)
            {
                throw new InvalidDataException($"Il pacchetto è stato modificato: {name}.");
            }
        }

        File.WriteAllText(Path.Combine(directory, ManifestName), JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web));
    }

    /// <summary>Compares the installed files with the hashes of this package.</summary>
    public IReadOnlyList<string> Differences(string directory)
    {
        var installed = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(directory, f).Replace('\\', '/'))
            .Where(f => f != ManifestName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. manifest.Files.Keys.Where(f => !installed.Contains(f)).Select(f => $"{f}: manca"),
            .. installed.Where(f => !manifest.Files.Keys.Contains(f, StringComparer.OrdinalIgnoreCase)).Select(f => $"{f}: aggiunto"),
            .. manifest.Files.Where(f => installed.Contains(f.Key) && Hash(File.OpenRead(Path.Combine(directory, f.Key))) != f.Value)
                .Select(f => $"{f.Key}: modificato"),
        ];
    }

    // The archive is ours, but a path that leaves the folder must be impossible all the same.
    private static bool IsSafe(string name) =>
        name.Length > 0 && !Path.IsPathRooted(name) && !name.Contains(':', StringComparison.Ordinal)
        && !name.Split('/', '\\').Any(part => part is "" or "." or "..");

    private static string Hash(Stream content)
    {
        using (content)
        {
            return Convert.ToHexStringLower(SHA256.HashData(content));
        }
    }
}
