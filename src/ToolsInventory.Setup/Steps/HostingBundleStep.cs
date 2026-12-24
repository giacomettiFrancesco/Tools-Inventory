using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ToolsInventory.Setup.Steps;

/// <summary>
/// ASP.NET Core Hosting Bundle (Allegato C.2). When it is missing and its installer is beside Setup, Setup checks that
/// Microsoft has signed it and installs it after IIS: installed before IIS, it would leave the module out. If whoever runs
/// Setup agrees, Setup downloads it (DEC-088).
/// </summary>
/// <param name="setupDirectory">Folder where the installer may be.</param>
/// <param name="programFiles">Program Files. Another folder only in tests.</param>
/// <param name="download">Null when nobody has agreed to a download.</param>
public sealed class HostingBundleStep(string setupDirectory, string programFiles, HostingBundleDownload? download = null) : ISetupStep, IDisposable
{
    private const string Pattern = "dotnet-hosting-10.*-win.exe";

    private const string FolderPrefix = "ToolsInventory-Bundle-";
    private HostingBundleRelease? _release;
    private DirectoryInfo? _downloaded;

    /// <param name="download">Whoever runs Setup agrees to a download from Microsoft, if it is needed.</param>
    public HostingBundleStep(bool download = false)
        : this(
            Path.GetDirectoryName(Environment.ProcessPath) ?? "", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            download ? new HostingBundleDownload() : null)
    {
    }

    /// <summary>It is not installed, and its installer is not beside Setup.</summary>
    public bool IsMissing => !IsInstalled && Installer is null;

    public string Id => "bundle";

    public string Name => IsInstalled ? "ASP.NET Core Hosting Bundle già installato"
        : download is not null && IsMissing ? $"Scaricamento da {HostingBundleDownload.Host} e installazione di ASP.NET Core Hosting Bundle{(_release is null ? "" : $" {_release.Version}")} (resta installato)"
        : "Installazione di ASP.NET Core Hosting Bundle (resta installato)";

    private bool HasRuntime
    {
        get
        {
            var shared = Path.Combine(programFiles, "dotnet", "shared", "Microsoft.AspNetCore.App");
            return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "10.0.*").Any();
        }
    }

    private bool HasModule => File.Exists(Path.Combine(programFiles, "IIS", "Asp.Net Core Module", "V2", "aspnetcorev2.dll"));

    private bool IsInstalled => HasRuntime && HasModule;

    private string? Installer => Newest(setupDirectory) ?? (_downloaded is null ? null : Newest(_downloaded.FullName));

    /// <summary>
    /// Downloads the installer, if it is needed and whoever runs Setup has agreed. Before every other step: when it fails, nothing
    /// has been changed on the server.
    /// </summary>
    /// <exception cref="InvalidOperationException">No connection, or not the expected file.</exception>
    public void Prepare(TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (download is null || !IsMissing)
        {
            return;
        }

        // What a run that was closed half way has left.
        foreach (var old in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(FolderPrefix + "*").Where(d => d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)))
        {
            Delete(old, log);
        }

        _release = download.FindLatest();
        log.WriteLine($"[scarico] ASP.NET Core Hosting Bundle {_release.Version} da {HostingBundleDownload.Host}");
        _downloaded = new DirectoryInfo(Path.Combine(Path.GetTempPath(), $"{FolderPrefix}{Guid.NewGuid():N}"));
        Permissions.Secure(_downloaded); // Only administrators: nobody can put another program in its place.
        download.Save(_release, _downloaded.FullName, log);
    }

    public void Dispose()
    {
        if (_downloaded is not null)
        {
            Delete(_downloaded, TextWriter.Null);
            _downloaded = null;
        }
    }

    /// <summary>A file that is still held must not undo an installation that has gone well.</summary>
    private static void Delete(DirectoryInfo folder, TextWriter log)
    {
        try
        {
            Folder.Delete(folder.FullName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.WriteLine($"[attenzione] Elimina a mano {folder.FullName}: {error.Message}");
        }
    }

    private static string? Newest(string directory) => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, Pattern).Order(StringComparer.OrdinalIgnoreCase).LastOrDefault()
        : null;

    public IReadOnlyList<string> Check()
    {
        if (IsInstalled)
        {
            return [];
        }

        if (Installer is not { } file)
        {
            if (download is null)
            {
                return ["manca ASP.NET Core 10 Hosting Bundle, o è stato installato prima di IIS. Scaricalo dal sito di Microsoft e metti il file accanto a Setup: lo installa Setup. Se questo server raggiunge internet può scaricarlo Setup: nella procedura guidata rispondi Sì alla domanda, da riga di comando aggiungi --download."];
            }

            try
            {
                _release = download.FindLatest(); // For the plan, that saves nothing: the version, and whether there is a connection.
                return [];
            }
            catch (InvalidOperationException error)
            {
                return [error.Message];
            }
        }

        return IsSignedByMicrosoft(file) ? [] : [$"{file} non è firmato da Microsoft: scaricalo di nuovo dal sito di Microsoft."];
    }

    public void Apply()
    {
        if (IsInstalled)
        {
            return;
        }

        var file = Installer ?? throw new InvalidOperationException("L'installazione di ASP.NET Core Hosting Bundle non è più accanto a Setup.");
        // Held open, so nobody can replace it between the check and the start.
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!IsSignedByMicrosoft(file))
        {
            throw new InvalidOperationException($"{file} non è firmato da Microsoft.");
        }

        var log = Path.Combine(Path.GetTempPath(), "ToolsInventory-HostingBundle.log");
        // It skips what Windows believes installed, even if the files are gone: then it takes a repair.
        var exitCode = 0;
        foreach (var action in HasRuntime ? (string[])["/repair"] : ["/install", "/repair"])
        {
            (exitCode, _) = SystemTool.Try(file, action, "/quiet", "/norestart", "/log", log);
            if (exitCode is not (0 or 3010) || IsInstalled)
            {
                break;
            }
        }

        if (exitCode is not (0 or 3010) || !IsInstalled)
        {
            var missing = (HasRuntime, HasModule) switch { (true, true) => "", (false, true) => ", manca ASP.NET Core", (true, false) => ", manca il modulo per IIS", _ => ", mancano ASP.NET Core e il modulo per IIS" };
            throw new InvalidOperationException($"ASP.NET Core Hosting Bundle non si è installato (codice {exitCode}{missing}). Il registro è in {log}. Installalo a mano e riavvia Setup.");
        }
    }

    public void Undo()
    {
        // Other applications may have started to use it: it stays, as stated in the plan.
    }

    /// <summary>Asked to Windows PowerShell, which is part of Windows: .NET cannot verify the signature of a program.</summary>
    public static bool IsSignedByMicrosoft(string file)
    {
        const string command = "$s = Get-AuthenticodeSignature -LiteralPath $env:TI_FILE; \"$($s.Status)|$($s.SignerCertificate.Subject)\"";
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-Command", command])
        {
            start.ArgumentList.Add(argument);
        }

        // The path travels outside of the command, so it is never interpreted. The modules must be those of Windows.
        start.Environment["TI_FILE"] = file;
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows PowerShell non si è avviato.");
        var answer = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return answer.StartsWith("Valid|", StringComparison.Ordinal) && IsMicrosoft(answer["Valid|".Length..]);
    }

    /// <summary>The organisation, and not the same words inside another part of the name.</summary>
    internal static bool IsMicrosoft(string subject)
    {
        const string organization = "2.5.4.10";
        try
        {
            return new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames()
                .Any(part => !part.HasMultipleElements && part.GetSingleElementType().Value == organization && part.GetSingleElementValue() == "Microsoft Corporation");
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
