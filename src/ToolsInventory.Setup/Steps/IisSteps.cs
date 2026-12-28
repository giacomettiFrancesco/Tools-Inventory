using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace ToolsInventory.Setup.Steps;

internal static class Iis
{
    public const string Authentication = "-section:system.webServer/security/authentication/";

    public static bool IsPresent => File.Exists(SystemTool.AppCmd);

    /// <summary>
    /// The service on which every pool depends. Of its state only the number counts, the second of the answer: the words change with
    /// the language of Windows.
    /// </summary>
    public static bool IsServiceStopped =>
        Regex.Matches(SystemTool.Try(SystemTool.Services, "query", "WAS").Output, @":\s*(\d+)\s") is [_, var state, ..] && state.Groups[1].Value == "1";

    public static bool PoolExists(string name) => IsPresent && SystemTool.Try(SystemTool.AppCmd, "list", "apppool", $"/name:{name}").Output.Length > 0;

    public static bool SiteExists(string name) => IsPresent && SystemTool.Try(SystemTool.AppCmd, "list", "site", $"/name:{name}").Output.Length > 0;

    public static void Set(string path, string section, params string[] values) =>
        SystemTool.Run(SystemTool.AppCmd, ["set", "config", path, section, .. values, "/commit:apphost"]);

    /// <summary>The worker process keeps the binaries open: they can be replaced or removed only once it has ended.</summary>
    public static void StopPool(string name)
    {
        if (!IsPresent || IsServiceStopped)
        {
            return; // Nothing can be running, and appcmd would answer with an error for ever.
        }

        SystemTool.Try(SystemTool.AppCmd, "stop", "apppool", $"/apppool.name:{name}");
        var limit = Stopwatch.StartNew();
        while (SystemTool.Try(SystemTool.AppCmd, "list", "wp", $"/apppool.name:{name}").Output.Length > 0)
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new TimeoutException($"Il processo di {name} non si è fermato entro 60 secondi.");
            }

            Thread.Sleep(250);
        }
    }

    public static void DeleteSite(string name, params string[] sections)
    {
        if (!SiteExists(name))
        {
            return;
        }

        // Without this, the settings would stay in applicationHost.config and apply to a future site with this name.
        foreach (var section in sections)
        {
            SystemTool.Try(SystemTool.AppCmd, "clear", "config", name, section, "/commit:apphost");
        }

        SystemTool.Run(SystemTool.AppCmd, "delete", "site", $"/site.name:{name}");
    }
}

public sealed class AppPoolStep(SetupContext context) : ISetupStep
{
    private const string NightlyRecycle = "04:00:00";
    private readonly string _name = context.Answers.SiteName;

    public string Id => "pool";
    public string Name => $"Pool di applicazioni {_name}, con l'account {context.WebLogin}";

    public IReadOnlyList<string> Check() => Iis.PoolExists(_name) ? [$"esiste già il pool di applicazioni {_name}."] : [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "apppool", $"/name:{_name}", "/autoStart:false"); // StartSiteStep starts it, once everything is configured.
        KeepRunning();
        if (!context.UsesPoolIdentity)
        {
            // Windows supplies the password of a gMSA.
            SystemTool.Run(SystemTool.AppCmd, "set", "apppool", _name,
                "/processModel.identityType:SpecificUser", $"/processModel.userName:{context.Answers.WebAccount}", "/processModel.password:");
        }

        SystemTool.Run(SystemTool.AppCmd, "set", "config", "-section:system.applicationHost/applicationPools",
            $"/+[name='{_name}'].environmentVariables.[name='DataDirectory',value='{context.Answers.DataDirectory}']", "/commit:apphost");
    }

    public void Undo()
    {
        if (Iis.PoolExists(_name))
        {
            Iis.StopPool(_name);
            SystemTool.Run(SystemTool.AppCmd, "delete", "apppool", $"/apppool.name:{_name}");
        }
    }

    /// <summary>Puts it back if somebody has removed it, and with the settings of this version if it is there.</summary>
    public void Ensure()
    {
        if (Iis.PoolExists(_name))
        {
            KeepRunning();
        }
        else
        {
            Apply();
        }
    }

    /// <summary>
    /// Always one process, whatever happens to it. By default IIS stops a pool for good when its process dies five times in
    /// five minutes: here nobody would be there to start it again. The daily recycle is at night and not every 29 hours, which
    /// sooner or later is in the middle of the work; the new process answers before the old one leaves.
    /// </summary>
    private void KeepRunning()
    {
        SystemTool.Run(SystemTool.AppCmd, "set", "apppool", _name, "/managedRuntimeVersion:",
            "/startMode:AlwaysRunning", "/processModel.idleTimeout:00:00:00", "/processModel.maxProcesses:1",
            "/failure.rapidFailProtection:false", "/recycling.periodicRestart.time:00:00:00");
        SystemTool.Try(SystemTool.AppCmd, "set", "apppool", _name, $"/-recycling.periodicRestart.schedule.[value='{NightlyRecycle}']");
        SystemTool.Run(SystemTool.AppCmd, "set", "apppool", _name, $"/+recycling.periodicRestart.schedule.[value='{NightlyRecycle}']");
    }
}

/// <summary>The certificate assigned to host name and port, for every site that uses them.</summary>
public sealed class CertificateBindingStep(SetupContext context) : ISetupStep
{
    // Identifies this application among the owners of certificate bindings.
    private const string ApplicationId = "{6f0f2f0e-5b7c-4c0b-9d53-0f6f3a1f7a10}";
    private readonly string _endpoint = $"hostnameport={context.Answers.SiteHost}:{context.Answers.HttpsPort}";

    public string Id => "certificate";
    public string Name => $"Certificato per {context.Answers.SiteHost}:{context.Answers.HttpsPort}";

    public IReadOnlyList<string> Check() => Exists() ? [$"{context.Answers.SiteHost}:{context.Answers.HttpsPort} ha già un certificato assegnato."] : [];

    public void Apply() => SystemTool.Run(SystemTool.Netsh, "http", "add", "sslcert", _endpoint,
        $"certhash={context.Answers.CertificateThumbprint}", $"appid={ApplicationId}", "certstorename=MY",
        "disablelegacytls=enable"); // TLS 1.2 or later, whatever the settings of Windows (SEC-12).

    public void Undo()
    {
        if (Exists())
        {
            SystemTool.Run(SystemTool.Netsh, "http", "delete", "sslcert", _endpoint);
        }
    }

    private bool Exists() => SystemTool.Try(SystemTool.Netsh, "http", "show", "sslcert", _endpoint).ExitCode == 0;
}

/// <summary>The application, on HTTPS only and with Windows sign-in (PROGETTAZIONE.md §5.1).</summary>
public sealed class WebSiteStep(SetupContext context) : ISetupStep
{
    private const string Anonymous = $"{Iis.Authentication}anonymousAuthentication";
    private const string Windows = $"{Iis.Authentication}windowsAuthentication";
    private const string FirstRequest = "-section:system.webServer/applicationInitialization";
    private readonly SetupAnswers _answers = context.Answers;

    public string Id => "site";
    public string Name => $"Sito {context.SiteUrl}";

    public IReadOnlyList<string> Check() => Iis.SiteExists(_answers.SiteName) ? [$"esiste già il sito {_answers.SiteName}."] : [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "site", $"/name:{_answers.SiteName}",
            $"/bindings:https/{_answers.BindAddress}:{_answers.HttpsPort}:{_answers.SiteHost}", $"/physicalPath:{context.WebDirectory}");
        SystemTool.Run(SystemTool.AppCmd, "set", "site", _answers.SiteName,
            $"/bindings.[protocol='https',bindingInformation='{_answers.BindAddress}:{_answers.HttpsPort}:{_answers.SiteHost}'].sslFlags:1");
        // With a pool that is always running, the application starts with Windows and not with the first visitor.
        SystemTool.Run(SystemTool.AppCmd, "set", "app", $"{_answers.SiteName}/", $"/applicationPool:{_answers.SiteName}", "/preloadEnabled:true");

        Iis.Set(_answers.SiteName, Anonymous, "/enabled:false");
        // Extended Protection ties the sign-in to this TLS connection: a captured ticket is useless elsewhere (SEC-12).
        // Not in kernel mode: with only Kerberos among the providers IIS refused everybody, in a real domain (DEC-144). On a site that is
        // already there it would not be enough to change it: Windows remembers the old one until the site is made again.
        Iis.Set(_answers.SiteName, Windows, "/enabled:true", "/useKernelMode:false", "/extendedProtection.tokenChecking:Require");
        Iis.Set(_answers.SiteName, Windows, "/-providers.[value='NTLM']");
        if (!_answers.TestEnvironment)
        {
            Iis.Set(_answers.SiteName, Windows, "/-providers.[value='Negotiate']");
            Iis.Set(_answers.SiteName, Windows, "/+providers.[value='Negotiate:Kerberos']");
        }

        if (!context.UsesPoolIdentity)
        {
            // The service name (SPN) belongs to the account of the pool, so the tickets are opened with it.
            Iis.Set(_answers.SiteName, Windows, "/useAppPoolCredentials:true");
        }

        // Health checks are anonymous; the application answers them only to this machine.
        Iis.Set($"{_answers.SiteName}/health", Anonymous, "/enabled:true");
        // IIS starts the application with a request of its own. On any other page it would stop at the sign-in, and nothing would start.
        Iis.Set(_answers.SiteName, FirstRequest, "/doAppInitAfterRestart:true", "/+[initializationPage='/health/live']");
    }

    public void Undo()
    {
        SystemTool.Try(SystemTool.AppCmd, "clear", "config", $"{_answers.SiteName}/health", Anonymous, "/commit:apphost");
        Iis.DeleteSite(_answers.SiteName, Anonymous, Windows, FirstRequest);
    }
}

/// <summary>A separate site on the HTTP port that only sends browsers to HTTPS.</summary>
public sealed class RedirectSiteStep(SetupContext context) : ISetupStep
{
    private const string Redirect = "-section:system.webServer/httpRedirect";

    public string Id => "redirect";
    public string Name => $"Reindirizzamento dalla porta HTTP {context.Answers.HttpPort} a HTTPS";

    public IReadOnlyList<string> Check() =>
        Iis.SiteExists(context.RedirectSiteName) ? [$"esiste già il sito {context.RedirectSiteName}."] : [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "site", $"/name:{context.RedirectSiteName}",
            $"/bindings:http/{context.Answers.BindAddress}:{context.Answers.HttpPort}:{context.Answers.SiteHost}",
            $"/physicalPath:{context.RedirectDirectory}");
        SystemTool.Run(SystemTool.AppCmd, "set", "app", $"{context.RedirectSiteName}/", $"/applicationPool:{context.Answers.SiteName}");
        Iis.Set(context.RedirectSiteName, Redirect, "/enabled:true", $"/destination:{context.SiteUrl}", "/httpResponseStatus:Permanent");
    }

    public void Undo() => Iis.DeleteSite(context.RedirectSiteName, Redirect);
}

/// <summary>
/// Starts the site when nothing is left to configure. IIS restarts a running application at every change of its
/// configuration: several changes in a row, on a site that is starting, may leave it answering 503.
/// </summary>
public sealed class StartSiteStep(SetupContext context) : ISetupStep
{
    public string Id => "start";
    public string Name => $"Avvio di {context.SiteUrl}";

    public IReadOnlyList<string> Check() => [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "set", "apppool", context.Answers.SiteName, "/autoStart:true");
        SystemTool.Run(SystemTool.AppCmd, "start", "apppool", $"/apppool.name:{context.Answers.SiteName}");
    }

    /// <summary>
    /// First of all the site stops, and has ended: it starts by itself, so it may be reading its settings right when they are removed.
    /// </summary>
    public void Undo()
    {
        if (Iis.PoolExists(context.Answers.SiteName))
        {
            Iis.StopPool(context.Answers.SiteName);
        }
    }
}

internal static class LocalAddress
{
    /// <summary>The address to reach the site from this machine, without depending on the DNS.</summary>
    public static IPAddress Of(SetupAnswers answers) =>
        answers.BindAddress == "*" ? IPAddress.Loopback : IPAddress.Parse(answers.BindAddress);
}
