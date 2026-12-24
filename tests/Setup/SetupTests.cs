using System.IO.Compression;
using System.Text.Json;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;
using Xunit;

namespace ToolsInventory.Tests.Setup;

public sealed class SetupEngineTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;

    private string JournalPath => Path.Combine(_folder, "setup", "journal.json");

    public void Dispose()
    {
        // The journal also removes its folder when nothing is left to undo.
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void Nothing_is_applied_when_a_check_fails()
    {
        var steps = new[] { new FakeStep("a"), new FakeStep("b") { Problem = "missing" }, new FakeStep("c") { Problem = "wrong" } };
        using var log = new StringWriter();

        Assert.Equal(SetupOutcome.ChecksFailed, Engine(steps, log).Install(planOnly: false));
        Assert.All(steps, s => Assert.Empty(s.Calls));
        Assert.Contains("b: missing", log.ToString(), StringComparison.Ordinal);
        Assert.Contains("c: wrong", log.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void A_plan_changes_nothing()
    {
        var step = new FakeStep("a");
        Assert.Equal(SetupOutcome.Planned, Engine([step]).Install(planOnly: true));
        Assert.Empty(step.Calls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void A_failure_undoes_the_applied_steps_in_reverse_order()
    {
        var order = new List<string>();
        var steps = new[] { new FakeStep("a", order), new FakeStep("b", order), new FakeStep("c", order) { ApplyFails = true }, new FakeStep("d", order) };

        Assert.Equal(SetupOutcome.RolledBack, Engine(steps).Install(planOnly: false));
        Assert.Equal(["apply a", "apply b", "apply c", "undo c", "undo b", "undo a"], order);
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void What_could_not_be_undone_stays_in_the_journal()
    {
        var steps = new[] { new FakeStep("a"), new FakeStep("b") { UndoFails = true }, new FakeStep("c") { ApplyFails = true } };
        Assert.Equal(SetupOutcome.RollbackIncomplete, Engine(steps).Install(planOnly: false));
        Assert.Equal(["b"], new SetupJournal(JournalPath).Steps);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void After_a_crash_the_next_run_removes_what_was_left_and_starts_again()
    {
        // The journal of a run that died while applying "b".
        var crashed = new SetupJournal(JournalPath);
        crashed.Started("a");
        crashed.Started("b");
        var order = new List<string>();

        Assert.Equal(SetupOutcome.Completed, Engine([new FakeStep("a", order), new FakeStep("b", order), new FakeStep("c", order)]).Install(planOnly: false));
        Assert.Equal(["undo b", "undo a", "apply a", "apply b", "apply c"], order);
        Assert.True(new SetupJournal(JournalPath).IsComplete);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void Running_it_again_changes_nothing()
    {
        Assert.Equal(SetupOutcome.Completed, Engine([new FakeStep("a")]).Install(planOnly: false));
        var again = new FakeStep("a");
        Assert.Equal(SetupOutcome.AlreadyInstalled, Engine([again]).Install(planOnly: false));
        Assert.Empty(again.Calls);
    }

    [Fact]
    [Trait("Req", "FR-076")]
    public void Without_a_journal_nothing_is_ever_removed()
    {
        // The answers may name a folder or a site that Setup has not created.
        var step = new FakeStep("a");
        Assert.True(Engine([step]).UndoRecorded());
        Assert.Empty(step.Calls);
    }

    private SetupEngine Engine(IReadOnlyList<ISetupStep> steps, TextWriter? log = null) =>
        new(steps, new SetupJournal(JournalPath), log ?? TextWriter.Null);

    private sealed class FakeStep(string id, List<string>? order = null) : ISetupStep
    {
        public List<string> Calls { get; } = order ?? [];
        public string? Problem { get; init; }
        public bool ApplyFails { get; init; }
        public bool UndoFails { get; init; }
        public string Id => id;
        public string Name => id;

        public IReadOnlyList<string> Check() => Problem is null ? [] : [Problem];

        public void Apply() => Record("apply", ApplyFails);

        public void Undo() => Record("undo", UndoFails);

        private void Record(string action, bool fails)
        {
            Calls.Add($"{action} {id}");
            if (fails)
            {
                throw new InvalidOperationException($"{action} failed");
            }
        }
    }
}

public class SetupAnswersTests
{
    private static readonly SetupAnswers Valid = new()
    {
        SiteHost = "strumenti.example.invalid",
        CertificateThumbprint = new string('A', 40),
        WebAccount = @"EXAMPLE\web$",
        JobsAccount = @"EXAMPLE\jobs$",
        AdministratorsGroup = @"EXAMPLE\Amministratori TI",
        SqlServer = "sql01.example.invalid,1433",
    };

    [Fact]
    [Trait("Req", "FR-070")]
    public void Production_answers_are_accepted() => Assert.Empty(Valid.Problems());

    [Theory]
    [Trait("Req", "FR-070")]
    [InlineData("siteHost", "10.0.0.1")]
    [InlineData("siteHost", "a b")]
    [InlineData("siteName", "x']/evil")]
    [InlineData("database", "x]; DROP DATABASE y")]
    [InlineData("sqlServer", "sql;User ID=sa")]
    [InlineData("webAccount", "ApplicationPoolIdentity")]
    [InlineData("webAccount", @"EXAMPLE\persona")]
    [InlineData("jobsAccount", @"EXAMPLE\web$")]
    [InlineData("administratorsGroup", "")]
    [InlineData("certificateThumbprint", "abc")]
    [InlineData("installDirectory", @"C:\")]
    [InlineData("installDirectory", @"..\x")]
    [InlineData("installDirectory", @"\\server\share")]
    [InlineData("dataDirectory", @"C:\Program Files\ToolsInventory\data")]
    [InlineData("dataDirectory", "C:\\x\" /evil")]
    public void Unsafe_or_wrong_answers_are_refused(string field, string value)
    {
        var json = JsonSerializer.SerializeToNode(Valid, JsonSerializerOptions.Web)!;
        json[field] = value;
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, json.ToJsonString());
            Assert.NotEmpty(SetupAnswers.Read(file).Problems());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [Trait("Req", "SEC-02")]
    [InlineData("S-1-5-11", null, 1)]
    [InlineData("S-1-5-2", null, 1)]
    [InlineData("S-1-5-15", null, 1)]
    [InlineData("S-1-5-21-1-2-3-513", null, 1)]
    [InlineData("S-1-5-21-1-2-3-1105", "S-1-1-0", 1)]
    [InlineData("S-1-5-21-1-2-3-1105", "S-1-5-21-1-2-3-1106", 0)]
    public void A_group_that_holds_everybody_neither_administers_nor_reads_the_password_of_the_mail(string administrators, string? secrets, int problems)
    {
        var answers = Valid with { WebAccount = "S-1-5-21-1-2-3-1201", JobsAccount = "S-1-5-21-1-2-3-1202", AdministratorsGroup = administrators, SecretsGroup = secrets };
        Assert.Equal(problems, PrerequisitesStep.AccountProblems(answers).Count);
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    public void A_password_in_the_answers_is_refused()
    {
        var file = Path.GetTempFileName();
        try
        {
            var json = JsonSerializer.SerializeToNode(Valid, JsonSerializerOptions.Web)!;
            json["sqlPassword"] = "x";
            File.WriteAllText(file, json.ToJsonString());
            Assert.Throws<JsonException>(() => SetupAnswers.Read(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    [Trait("Req", "FR-071")]
    public void The_same_value_written_in_another_way_is_not_a_difference()
    {
        var typed = Valid with { SecretsGroup = "", BackupDirectory = "", CertificateThumbprint = new string('a', 40) };
        Assert.Empty(typed.DifferencesFrom(Valid));
        Assert.Equal(["httpsPort"], (typed with { HttpsPort = 8443 }).DifferencesFrom(Valid));
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    public async Task With_answers_that_are_not_valid_nothing_is_even_looked_at()
    {
        // A folder of somebody else, with a journal that would make Setup remove what it names.
        var context = new SetupContext(Valid with { DataDirectory = @"\\127.0.0.1\altri\dati" }, new Payload(new PayloadManifest("1.0.0", new Dictionary<string, string>()), () => Stream.Null));
        using var log = new StringWriter();
        foreach (var command in new[] { "install", "attach" })
        {
            Assert.Equal(SetupOutcome.ChecksFailed, await Program.RunAsync(command, context, "", log, new SetupOptions(Plan: true)));
        }

        Assert.All(log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries), line => Assert.Contains("dataDirectory", line, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void The_sample_answers_can_be_read()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "ToolsInventory.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.Empty(SetupAnswers.Read(Path.Combine(directory.FullName, "deploy", "answers.example.json")).Problems());
    }
}

[Trait("Req", "SEC-18")]
public sealed class PayloadTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_intact_package_is_extracted_and_recognised()
    {
        var payload = Payload.FromFile(Create(("web/a.dll", "aaa"), ("jobs/b.dll", "bbb")));
        var target = Path.Combine(_folder, "out");

        Assert.Empty(payload.Problems());
        payload.ExtractTo(target);
        Assert.Empty(payload.Differences(target));

        File.AppendAllText(Path.Combine(target, "web", "a.dll"), "x");
        File.WriteAllText(Path.Combine(target, "web", "new.dll"), "x");
        File.Delete(Path.Combine(target, "jobs", "b.dll"));
        Assert.Equal(["jobs/b.dll: manca", "web/new.dll: aggiunto", "web/a.dll: modificato"], payload.Differences(target));
    }

    [Theory]
    [InlineData("web/a.dll", "altered", "modificato")]
    [InlineData("web/other.dll", "aaa", "non previsto")]
    [InlineData(null, null, "manca")]
    public void An_altered_package_is_refused(string? name, string? content, string expected)
    {
        var path = Create(("web/a.dll", "aaa"));
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            if (name is null || name == "web/a.dll")
            {
                archive.GetEntry("web/a.dll")!.Delete();
            }

            if (name is not null)
            {
                Write(archive, name, content!);
            }
        }

        var payload = Payload.FromFile(path);
        Assert.Contains(payload.Problems(), p => p.Contains(expected, StringComparison.Ordinal));
        if (expected != "non previsto")
        {
            Assert.Throws<InvalidDataException>(() => payload.ExtractTo(Path.Combine(_folder, "out")));
        }
    }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("web/../../evil.dll")]
    [InlineData("C:/evil.dll")]
    [InlineData("/evil.dll")]
    [InlineData("web\\..\\..\\evil.dll")]
    public void A_path_that_leaves_the_folder_is_refused(string name)
    {
        var payload = Payload.FromFile(Create((name, "x")));
        Assert.Contains(payload.Problems(), p => p.Contains("non ammesso", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => payload.ExtractTo(Path.Combine(_folder, "out")));
    }

    private string Create(params (string Name, string Content)[] files)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var hashes = files.ToDictionary(f => f.Name, f => Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(f.Content))));
        Write(archive, Payload.ManifestName, JsonSerializer.Serialize(new PayloadManifest("1.0.0", hashes), JsonSerializerOptions.Web));
        foreach (var (name, content) in files)
        {
            Write(archive, name, content);
        }

        return path;
    }

    private static void Write(ZipArchive archive, string name, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(content);
    }
}
