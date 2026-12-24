using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Setup;

/// <param name="Version">Version of the program.</param>
/// <param name="Files">SHA-256 of every file, by relative path with forward slashes.</param>
/// <param name="Migrations">What the program expects in the schema of the database.</param>
public sealed record PayloadManifest(string Version, IReadOnlyDictionary<string, string> Files, IReadOnlyList<string>? Migrations = null);

/// <summary>
/// The application inside Setup: a ZIP archive and the list of its hashes. Every file is checked while it is
/// extracted, and again whenever the installation is verified (SEC-18).
/// </summary>
public sealed class Payload(PayloadManifest manifest, Func<Stream>? open)
{
    public const string ManifestName = "manifest.json";
    private const string Resource = "payload.zip";

    public string Version => manifest.Version;

    /// <summary>False for a version that is only known by its files on the server.</summary>
    public bool CanExtract => open is not null;

    /// <summary>A version of which only the name is needed.</summary>
    public static Payload Named(string version) => new(new PayloadManifest(version, new Dictionary<string, string>(), []), null);

    /// <summary>Without the list, those of this Setup: they are built together.</summary>
    public IReadOnlyList<string> Migrations => manifest.Migrations ?? InstallationScript.Migrations();

    /// <summary>To compare versions. What follows a dash does not count.</summary>
    public static Version Number(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return System.Version.TryParse(version.Split('-', '+')[0], out var number) ? number : throw new InvalidDataException($"La versione {version} non è valida.");
    }

    /// <summary>A version that is already on this server: its list of files was written by the Setup that installed it.</summary>
    public static Payload FromInstalled(string directory)
    {
        var file = Path.Combine(directory, ManifestName);
        if (!File.Exists(file))
        {
            throw new InvalidDataException($"La versione in {directory} non c'è più.");
        }

        var manifest = JsonSerializer.Deserialize<PayloadManifest>(File.ReadAllText(file), JsonSerializerOptions.Web) ?? throw new InvalidDataException($"{file} è vuoto.");
        return new Payload(manifest, null);
    }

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
        if (open is null)
        {
            return [];
        }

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
        using var stream = (open ?? throw new InvalidDataException($"I file della versione {Version} non sono integri e questo pacchetto ne contiene un'altra."))();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var name in manifest.Files.Keys)
        {
            var entry = archive.GetEntry(name);
            if (!IsSafe(name) || entry is null)
            {
                throw new InvalidDataException($"Il pacchetto non è valido: {name}.");
            }

            var path = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }

        // As they are on the disk. Not one by one while they are written: each would wait for the antivirus, more than half of the time.
        foreach (var (name, hash) in manifest.Files)
        {
            if (Hash(File.OpenRead(Path.Combine(directory, name))) != hash)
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
