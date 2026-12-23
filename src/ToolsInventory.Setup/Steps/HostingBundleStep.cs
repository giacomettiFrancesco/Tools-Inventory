using System.Diagnostics;

namespace ToolsInventory.Setup.Steps;

/// <summary>
/// ASP.NET Core Hosting Bundle (Allegato C.2). When it is missing and its installer is beside Setup, Setup checks that
/// Microsoft has signed it and installs it after IIS: installed before IIS, it would leave the module out.
/// </summary>
/// <param name="setupDirectory">Folder where the installer may be.</param>
/// <param name="programFiles">Program Files. Another folder only in tests.</param>
public sealed class HostingBundleStep(string setupDirectory, string programFiles) : ISetupStep
{
    private const string Pattern = "dotnet-hosting-10.*-win.exe";

    public HostingBundleStep()
        : this(Path.GetDirectoryName(Environment.ProcessPath) ?? "", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
    {
    }

    public string Id => "bundle";

    public string Name => IsInstalled ? "ASP.NET Core Hosting Bundle già installato" : "Installazione di ASP.NET Core Hosting Bundle (resta installato)";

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

    private string? Installer => Directory.Exists(setupDirectory)
        ? Directory.EnumerateFiles(setupDirectory, Pattern).Order(StringComparer.OrdinalIgnoreCase).LastOrDefault()
        : null;

    public IReadOnlyList<string> Check()
    {
        if (IsInstalled)
        {
            return [];
        }

        return Installer is not { } file
            ? ["manca ASP.NET Core 10 Hosting Bundle, o è stato installato prima di IIS. Scaricalo dal sito di Microsoft e metti il file accanto a Setup: lo installa Setup."]
            : IsSignedByMicrosoft(file) ? [] : [$"{file} non è firmato da Microsoft: scaricalo di nuovo dal sito di Microsoft."];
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
        return answer.StartsWith("Valid|", StringComparison.Ordinal) && answer.Contains("O=Microsoft Corporation,", StringComparison.Ordinal);
    }
}
