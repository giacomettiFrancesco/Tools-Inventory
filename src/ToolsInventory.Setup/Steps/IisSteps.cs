using System.Diagnostics;
using System.Net;

namespace ToolsInventory.Setup.Steps;

internal static class Iis
{
    public const string Authentication = "-section:system.webServer/security/authentication/";

    public static bool IsPresent => File.Exists(SystemTool.AppCmd);

    public static bool PoolExists(string name) => IsPresent && SystemTool.Try(SystemTool.AppCmd, "list", "apppool", $"/name:{name}").Output.Length > 0;

    public static bool SiteExists(string name) => IsPresent && SystemTool.Try(SystemTool.AppCmd, "list", "site", $"/name:{name}").Output.Length > 0;

    public static void Set(string path, string section, params string[] values) =>
        SystemTool.Run(SystemTool.AppCmd, ["set", "config", path, section, .. values, "/commit:apphost"]);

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
    private readonly string _name = context.Answers.SiteName;

    public string Id => "pool";
    public string Name => $"Application pool {_name}, running as {context.WebLogin}";

    public IReadOnlyList<string> Check() => Iis.PoolExists(_name) ? [$"an application pool named {_name} already exists."] : [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "apppool", $"/name:{_name}", "/managedRuntimeVersion:",
            "/startMode:AlwaysRunning", "/processModel.idleTimeout:00:00:00", "/processModel.maxProcesses:1");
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
            Stop();
            SystemTool.Run(SystemTool.AppCmd, "delete", "apppool", $"/apppool.name:{_name}");
        }
    }

    // The worker process keeps the binaries open: the files can be removed only once it has ended.
    private void Stop()
    {
        SystemTool.Try(SystemTool.AppCmd, "stop", "apppool", $"/apppool.name:{_name}");
        var limit = Stopwatch.StartNew();
        while (SystemTool.Try(SystemTool.AppCmd, "list", "wp", $"/apppool.name:{_name}").Output.Length > 0)
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new TimeoutException($"The worker process of {_name} did not stop within 60 seconds.");
            }

            Thread.Sleep(250);
        }
    }
}

/// <summary>The certificate assigned to host name and port, for every site that uses them.</summary>
public sealed class CertificateBindingStep(SetupContext context) : ISetupStep
{
    // Identifies this application among the owners of certificate bindings.
    private const string ApplicationId = "{6f0f2f0e-5b7c-4c0b-9d53-0f6f3a1f7a10}";
    private readonly string _endpoint = $"hostnameport={context.Answers.SiteHost}:{context.Answers.HttpsPort}";

    public string Id => "certificate";
    public string Name => $"Certificate for {context.Answers.SiteHost}:{context.Answers.HttpsPort}";

    public IReadOnlyList<string> Check() => Exists() ? [$"{context.Answers.SiteHost}:{context.Answers.HttpsPort} already has a certificate."] : [];

    public void Apply() => SystemTool.Run(SystemTool.Netsh, "http", "add", "sslcert", _endpoint,
        $"certhash={context.Answers.CertificateThumbprint}", $"appid={ApplicationId}", "certstorename=MY");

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
    private readonly SetupAnswers _answers = context.Answers;

    public string Id => "site";
    public string Name => $"Web site {context.SiteUrl}";

    public IReadOnlyList<string> Check() => Iis.SiteExists(_answers.SiteName) ? [$"a web site named {_answers.SiteName} already exists."] : [];

    public void Apply()
    {
        SystemTool.Run(SystemTool.AppCmd, "add", "site", $"/name:{_answers.SiteName}",
            $"/bindings:https/{_answers.BindAddress}:{_answers.HttpsPort}:{_answers.SiteHost}", $"/physicalPath:{context.WebDirectory}");
        SystemTool.Run(SystemTool.AppCmd, "set", "site", _answers.SiteName,
            $"/bindings.[protocol='https',bindingInformation='{_answers.BindAddress}:{_answers.HttpsPort}:{_answers.SiteHost}'].sslFlags:1");
        SystemTool.Run(SystemTool.AppCmd, "set", "app", $"{_answers.SiteName}/", $"/applicationPool:{_answers.SiteName}");

        Iis.Set(_answers.SiteName, Anonymous, "/enabled:false");
        // Extended Protection ties the sign-in to this TLS connection: a captured ticket is useless elsewhere (SEC-12).
        Iis.Set(_answers.SiteName, Windows, "/enabled:true", "/extendedProtection.tokenChecking:Require");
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
    }

    public void Undo()
    {
        SystemTool.Try(SystemTool.AppCmd, "clear", "config", $"{_answers.SiteName}/health", Anonymous, "/commit:apphost");
        Iis.DeleteSite(_answers.SiteName, Anonymous, Windows);
    }
}

/// <summary>A separate site on the HTTP port that only sends browsers to HTTPS.</summary>
public sealed class RedirectSiteStep(SetupContext context) : ISetupStep
{
    private const string Redirect = "-section:system.webServer/httpRedirect";

    public string Id => "redirect";
    public string Name => $"Redirect from HTTP port {context.Answers.HttpPort} to HTTPS";

    public IReadOnlyList<string> Check() =>
        Iis.SiteExists(context.RedirectSiteName) ? [$"a web site named {context.RedirectSiteName} already exists."] : [];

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

internal static class LocalAddress
{
    /// <summary>The address to reach the site from this machine, without depending on the DNS.</summary>
    public static IPAddress Of(SetupAnswers answers) =>
        answers.BindAddress == "*" ? IPAddress.Loopback : IPAddress.Parse(answers.BindAddress);
}
