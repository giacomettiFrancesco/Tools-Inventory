using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Steps;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>What Setup refuses to touch, to trust or to run.</summary>
[Trait("Req", "SEC-18")]
public sealed class SafetyTests : IDisposable
{
    private const string LocalService = "*S-1-5-19";
    private readonly string _folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;

    public void Dispose()
    {
        // Some tests give a folder to another account: first it comes back.
        Icacls(_folder, "/setowner", "*S-1-5-32-544", "/T", "/C");
        Icacls(_folder, "/reset", "/T", "/C");
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "FR-076")]
    public void What_is_removed_comes_from_the_journal_and_not_from_the_answers_of_today()
    {
        var crashed = Context("vecchia");
        var journal = new SetupJournal(crashed.JournalPath, crashed.Answers);
        journal.Started("files");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(crashed.Answers.InstallDirectory).FullName, "a.dll"), "x");

        // The answers now name a folder that belongs to somebody else.
        var today = Context("cliente");
        var precious = Path.Combine(Directory.CreateDirectory(today.Answers.InstallDirectory).FullName, "contratto.docx");
        File.WriteAllText(precious, "x");
        using var log = new StringWriter();

        Assert.True(Program.NewEngine(today, "", log).UndoRecorded());

        Assert.True(File.Exists(precious));
        Assert.False(Directory.Exists(crashed.Answers.InstallDirectory));
        Assert.Contains("Le risposte sono diverse", log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    public void A_folder_prepared_by_somebody_else_is_refused_before_and_during_the_installation()
    {
        var context = Context("programma");
        Directory.CreateDirectory(context.Answers.DataDirectory);
        Icacls(context.Answers.DataDirectory, "/setowner", LocalService);

        Assert.Contains("appartiene a", Assert.Single(new DataFolderStep(context).Check()), StringComparison.Ordinal);
        // Also if the folder appears after the checks.
        var journal = new SetupJournal(context.JournalPath, context.Answers);
        Assert.Throws<InvalidOperationException>(() => journal.Started("files"));
        Assert.False(File.Exists(context.JournalPath));
    }

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-11")]
    public void What_a_removal_leaves_does_not_prevent_a_new_installation_unless_it_is_unsafe()
    {
        var context = Context("programma");
        foreach (var left in (string[])[context.Files.ImportDirectory, context.Files.ImportReportDirectory])
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(left).FullName, "a.csv"), "x");
        }

        Assert.Empty(new DataFolderStep(context).Check());
        Icacls(context.Files.ImportDirectory, "/setowner", LocalService);
        Assert.Contains("appartiene a", Assert.Single(new DataFolderStep(context).Check()), StringComparison.Ordinal);
        Icacls(context.Files.ImportDirectory, "/setowner", "*S-1-5-32-544");
        File.WriteAllText(Path.Combine(context.Answers.DataDirectory, "altro.txt"), "x");
        Assert.Contains("contiene già dei file", Assert.Single(new DataFolderStep(context).Check()), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    public void A_folder_that_is_a_link_to_another_one_is_refused()
    {
        var context = Context("programma");
        var real = Directory.CreateDirectory(Path.Combine(_folder, "vera")).FullName;
        Directory.CreateSymbolicLink(context.Answers.InstallDirectory, real);
        Assert.Contains("collegamento", Assert.Single(new FilesStep(context).Check()), StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-11")]
    [InlineData("/setowner", LocalService)]
    [InlineData("/grant", LocalService + ":(OI)(CI)M")]
    public void A_journal_that_others_could_have_written_is_not_obeyed(string action, string value)
    {
        var context = Context("programma");
        new SetupJournal(context.JournalPath, context.Answers).Started("files");
        Icacls(Path.GetDirectoryName(context.JournalPath)!, action, value);
        var error = Assert.Throws<InvalidDataException>(() => Program.NewEngine(context, "", TextWriter.Null));
        Assert.Contains("può essere stato modificato", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-070")]
    [InlineData("")]
    [InlineData("{\"Steps\":[\"fil")]
    public void A_damaged_journal_stops_with_an_explanation(string content)
    {
        var context = Context("programma");
        new SetupJournal(context.JournalPath, context.Answers).Started("files");
        File.WriteAllText(context.JournalPath, content);
        var error = Assert.Throws<InvalidDataException>(() => new SetupJournal(context.JournalPath));
        Assert.Contains("danneggiato", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void A_missing_hosting_bundle_is_reported_also_without_iis_and_only_microsoft_can_provide_it()
    {
        // An empty Program Files is a server where nothing has been installed yet.
        var empty = Directory.CreateDirectory(Path.Combine(_folder, "vuota")).FullName;
        using var step = new HostingBundleStep(_folder, empty);
        Assert.Contains("manca ASP.NET Core 10 Hosting Bundle", Assert.Single(step.Check()), StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(_folder, "dotnet-hosting-10.0.99-win.exe"), "not a program");
        Assert.Contains("non è firmato da Microsoft", Assert.Single(step.Check()), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(step.Apply);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void The_hosting_bundle_is_downloaded_only_from_microsoft_and_only_as_published()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_folder, "vuota")).FullName;
        var content = "not a program"u8.ToArray();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(content));
        const string good = "https://builds.dotnet.microsoft.com/dotnet/aspnetcore/Runtime/10.0.16/dotnet-hosting-10.0.16-win.exe";
        static string List(string url, string hash, string version = "10.0.16") =>
            $$$"""{"releases":[{"release-version":"10.0.17"},{"aspnetcore-runtime":{"version":"{{{version}}}","files":[{"name":"other.zip"},{"name":"dotnet-hosting-win.exe","url":"{{{url}}}","hash":"{{{hash}}}"}]}}]}""";

        // The plan only reads the list. The file comes later, and one that Microsoft has not signed is never started.
        var before = Directory.GetDirectories(Path.GetTempPath(), "ToolsInventory-*");
        var network = new FakeNetwork(List(good, hash), content);
        using var step = new HostingBundleStep(_folder, empty, new HostingBundleDownload(network));
        Assert.True(step.IsMissing);
        Assert.Empty(step.Check());
        Assert.Contains("10.0.16", step.Name, StringComparison.Ordinal);
        Assert.Single(network.Asked);
        using var log = new StringWriter();
        network.Asked.Clear();
        step.Prepare(log);
        Assert.Equal(good, network.Asked[^1]);
        Assert.Contains("10.0.16 da builds.dotnet.microsoft.com", log.ToString(), StringComparison.Ordinal);
        Assert.Contains("non è firmato da Microsoft", Assert.Single(step.Check()), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(step.Apply);
        step.Dispose();

        // Another file, although from the right place: known before any other step.
        using var other = new HostingBundleStep(_folder, empty, new HostingBundleDownload(new FakeNetwork(List(good, new string('0', 128)), content)));
        Assert.Contains("non è quello dell'elenco", Assert.Throws<InvalidOperationException>(() => other.Prepare(log)).Message, StringComparison.Ordinal);
        other.Dispose();

        // Without consent nothing is asked to anybody.
        using var alone = new HostingBundleStep(_folder, empty);
        alone.Prepare(log);
        Assert.Contains("--download", Assert.Single(alone.Check()), StringComparison.Ordinal);

        // Another place, no list, no connection: said before anything is installed, with what to do.
        foreach (var list in (string?[])
        [
            List(good.Replace("builds.dotnet.microsoft.com", "example.invalid", StringComparison.Ordinal), hash), List(good.Replace("https", "http", StringComparison.Ordinal), hash),
            List(good.Replace(".com/", ".com:444/", StringComparison.Ordinal), hash), List(good, "x"), List(good, hash, "10.0.16/../../x"), List(good, hash, "11.0.0"), "<html>", "{}", null,
        ])
        {
            network = new FakeNetwork(list, content);
            using var refused = new HostingBundleStep(_folder, empty, new HostingBundleDownload(network));
            Assert.Contains("accanto a Setup", Assert.Single(refused.Check()), StringComparison.Ordinal);
            Assert.Single(network.Asked);
        }

        Assert.Equal(before, Directory.GetDirectories(Path.GetTempPath(), "ToolsInventory-*")); // Nothing is left behind.
    }

    [Fact]
    public void The_signature_of_microsoft_is_recognised_and_an_altered_file_is_not()
    {
        var original = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        Assert.True(HostingBundleStep.IsSignedByMicrosoft(original));

        // Also with a name that a shell would interpret.
        var altered = Path.Combine(_folder, "it's $(altered) & [1].exe");
        var bytes = File.ReadAllBytes(original);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(altered, bytes);
        Assert.False(HostingBundleStep.IsSignedByMicrosoft(altered));
    }

    [Fact]
    [Trait("Req", "FR-075")]
    public async Task A_site_that_accepts_and_never_answers_does_not_stop_setup()
    {
        using var frozen = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        frozen.Start(); // Windows accepts the connections, and nobody reads them.
        var context = Context("programma");
        var answers = context.Answers with { HttpsPort = ((System.Net.IPEndPoint)frozen.LocalEndpoint).Port };
        var clock = Stopwatch.StartNew();
        await new Verification(new SetupContext(answers, context.Payload)) { StartTimeout = TimeSpan.FromSeconds(6) }.WaitForSiteAsync(TestContext.Current.CancellationToken);
        Assert.InRange(clock.Elapsed.TotalSeconds, 5, 20);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task The_settings_of_iis_open_elsewhere_for_a_moment_do_not_stop_setup()
    {
        var used = Path.Combine(Environment.SystemDirectory, "inetsrv", "config", "applicationHost.config");
        Assert.SkipUnless(File.Exists(SystemTool.AppCmd) && File.Exists(used), "IIS is not here, or the shell is not elevated.");
        // A copy: the one of this machine is not touched. appcmd waits for five seconds by itself, and then gives up.
        var copy = Path.Combine(_folder, "applicationHost.config");
        File.Copy(used, copy);
        var open = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
        var closed = Task.Run(async () =>
        {
            await Task.Delay(6_500, TestContext.Current.CancellationToken);
            await open.DisposeAsync();
        }, TestContext.Current.CancellationToken);
        SystemTool.Run(SystemTool.AppCmd, "add", "apppool", "/name:TI-Test-held", $"/apphostconfig:{copy}");
        await closed;
        Assert.Contains("\"TI-Test-held\"", await File.ReadAllTextAsync(copy, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    /// <summary>Answers with the list first and with the file after it. Without a list there is no connection.</summary>
    private sealed class FakeNetwork(string? list, byte[] file) : System.Net.Http.HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return list is null
                ? throw new System.Net.Http.HttpRequestException("No route.")
                : Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = Asked.Count == 1 ? new System.Net.Http.StringContent(list) : new System.Net.Http.ByteArrayContent(file),
                });
        }
    }

    private SetupContext Context(string install) => new(
        new SetupAnswers
        {
            SiteHost = "strumenti.example.invalid",
            SiteName = "TI-Test-safety",
            CertificateThumbprint = new string('A', 40),
            WebAccount = @"EXAMPLE\web$",
            JobsAccount = @"EXAMPLE\jobs$",
            AdministratorsGroup = @"EXAMPLE\Amministratori",
            SqlServer = "sql.example.invalid",
            InstallDirectory = Path.Combine(_folder, install),
            DataDirectory = Path.Combine(_folder, "dati"),
        },
        new Payload(new PayloadManifest("1.0.0", new Dictionary<string, string>()), () => Stream.Null));

    private static void Icacls(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"), arguments)
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    public void A_program_below_a_folder_that_others_can_replace_is_refused()
    {
        // The site is watched by a program that runs as SYSTEM: whoever can rename a folder above it chooses what runs.
        var step = new FilesStep(Context("applicazioni"));
        var above = Directory.CreateDirectory(Path.GetDirectoryName(Context("applicazioni").Answers.InstallDirectory)!);
        Assert.Empty(step.Check());
        foreach (var (rights, refused) in ((FileSystemRights, bool)[])[(FileSystemRights.ReadAndExecute, false), (FileSystemRights.CreateDirectories, false), (FileSystemRights.Modify, true)])
        {
            var security = above.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), rights, AccessControlType.Allow));
            above.SetAccessControl(security);
            Assert.Equal((rights, refused), (rights, step.Check().Any(problem => problem.Contains("può sostituire", StringComparison.Ordinal))));
        }
    }
}
