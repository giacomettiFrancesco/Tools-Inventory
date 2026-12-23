using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using ToolsInventory.Setup;
using Xunit;

namespace ToolsInventory.Tests.Setup;

public class SetupEngineTests
{
    [Fact]
    [Trait("Req", "FR-070")]
    public void Nothing_is_applied_when_a_check_fails()
    {
        var steps = new[] { new FakeStep("a"), new FakeStep("b") { Problem = "missing" }, new FakeStep("c") { Problem = "wrong" } };
        using var log = new StringWriter();

        Assert.Equal(SetupOutcome.ChecksFailed, new SetupEngine(steps, log).Install(planOnly: false));
        Assert.All(steps, s => Assert.Empty(s.Calls));
        Assert.Contains("b: missing", log.ToString(), StringComparison.Ordinal);
        Assert.Contains("c: wrong", log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void A_plan_changes_nothing()
    {
        var step = new FakeStep("a");
        Assert.Equal(SetupOutcome.Planned, new SetupEngine([step], TextWriter.Null).Install(planOnly: true));
        Assert.Empty(step.Calls);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void A_failure_undoes_the_applied_steps_in_reverse_order()
    {
        var order = new List<string>();
        var steps = new[]
        {
            new FakeStep("a", order), new FakeStep("b", order) { UndoFails = true },
            new FakeStep("c", order) { ApplyFails = true }, new FakeStep("d", order),
        };

        Assert.Equal(SetupOutcome.RollbackIncomplete, new SetupEngine(steps, TextWriter.Null).Install(planOnly: false));
        Assert.Equal(["apply a", "apply b", "apply c", "undo c", "undo b", "undo a"], order);
    }

    private sealed class FakeStep(string name, List<string>? order = null) : ISetupStep
    {
        public List<string> Calls { get; } = order ?? [];
        public string? Problem { get; init; }
        public bool ApplyFails { get; init; }
        public bool UndoFails { get; init; }
        public string Name => name;

        public IReadOnlyList<string> Check() => Problem is null ? [] : [Problem];

        public void Apply() => Record("apply", ApplyFails);

        public void Undo() => Record("undo", UndoFails);

        private void Record(string action, bool fails)
        {
            Calls.Add($"{action} {name}");
            if (fails)
            {
                throw new InvalidOperationException($"{action} failed");
            }
        }
    }
}

/// <summary>
/// Trial 0.11 on the real IIS of this machine. It creates an application pool and a site with a unique name, on the
/// loopback address, and removes them. It runs only when scripts/verify provides the published application.
/// </summary>
public class IisTrialTests
{
    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-01")]
    public async Task Setup_publishes_a_protected_site_and_removes_it()
    {
        var published = Environment.GetEnvironmentVariable("TI_PUBLISHED_WEB");
        Assert.SkipWhen(string.IsNullOrEmpty(published), "TI_PUBLISHED_WEB is not set.");
        var token = TestContext.Current.CancellationToken;
        var name = $"TI-Test-{Guid.NewGuid():N}"[..20];
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), name)).FullName;
        try
        {
            var hostFile = Path.Combine(work, "host.json");
            var answers = new SiteAnswers(name, published!, Path.Combine(work, "site"), FreePort(), hostFile);
            using var log = new StringWriter();
            var engine = new SetupEngine(Program.StepsFor(answers), log);

            // First with a group the current user is not in, then with one it is in.
            await WriteHostFileAsync(hostFile, "S-1-5-21-1-2-3-4", token);
            try
            {
                Assert.True(engine.Install(planOnly: false) == SetupOutcome.Completed, log.ToString());
                Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(answers.Port, signIn: false, token));
                Assert.Equal(HttpStatusCode.Forbidden, await GetAsync(answers.Port, signIn: true, token));
            }
            finally
            {
                Assert.True(engine.Uninstall(), log.ToString());
            }

            await WriteHostFileAsync(hostFile, CurrentUserGroup(), token);
            try
            {
                Assert.True(engine.Install(planOnly: false) == SetupOutcome.Completed, log.ToString());
                Assert.Equal(HttpStatusCode.OK, await GetAsync(answers.Port, signIn: true, token));
            }
            finally
            {
                Assert.True(engine.Uninstall(), log.ToString());
            }

            Assert.False(Directory.Exists(answers.TargetDirectory));
            Assert.Equal(SetupOutcome.Planned, engine.Install(planOnly: true)); // The checks would find any leftover.
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static async Task WriteHostFileAsync(string path, string administrators, CancellationToken token) =>
        await File.WriteAllTextAsync(
            path, JsonSerializer.Serialize(new { Roles = new Dictionary<string, string> { ["Administrator"] = administrators } }), token);

    private static async Task<HttpStatusCode> GetAsync(int port, bool signIn, CancellationToken token)
    {
        using var handler = new HttpClientHandler { UseDefaultCredentials = signIn, UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{port}/"), token);
        return response.StatusCode;
    }

    private static string CurrentUserGroup()
    {
        // Local users group: present in the token of any interactive account, elevated or not.
        using var identity = WindowsIdentity.GetCurrent();
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value;
        Assert.Contains(identity.Groups!, g => g.Value == users);
        return users;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
