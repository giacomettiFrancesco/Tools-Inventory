using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using Xunit;

namespace ToolsInventory.Tests.Unit;

[Trait("Req", "FR-064")]
public class ChangeConnectionTests
{
    private static readonly DatabaseFacts Facts = new(1, null, 1, 1);
    private static readonly DatabaseTarget Target = new("sql.example.invalid", "Nuovo");

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)] // The database in use stops answering during the change.
    [InlineData(false, false, true)] // It never answered: there is nothing to compare.
    public async Task Without_the_second_comparison_nothing_changes(bool answersBefore, bool answersLater, bool changed)
    {
        var world = new World(answersBefore, answersLater);
        var test = await new ChangeConnection(world, world, world, world, world, world).ExecuteAsync(Target, TestContext.Current.CancellationToken);
        Assert.Equal(changed, test.Accepted);
        Assert.Equal(changed ? ["record", "switch"] : [], world.Done);
        // The maintenance of the old database stays only if the change has been made.
        Assert.Equal(answersBefore && changed, world.MaintenanceKept);
    }

    [Fact]
    public async Task If_the_new_connection_cannot_be_written_the_users_are_not_left_in_maintenance()
    {
        var world = new World(true, true) { CannotWrite = true };
        await Assert.ThrowsAsync<IOException>(() => new ChangeConnection(world, world, world, world, world, world).ExecuteAsync(Target, TestContext.Current.CancellationToken));
        Assert.False(world.MaintenanceKept);
    }

    /// <summary>Every port of the use case, just enough to see what it does.</summary>
    private sealed class World(bool answersBefore, bool answersLater)
        : ICaller, IUnitOfWork, ISettingsStore, IConnectionManager, ISecurityEvents, IInstallationMonitor
    {
        private int _tests;
        private bool _maintenance;

        public List<string> Done { get; } = [];
        public bool MaintenanceKept { get; private set; }
        public string Sid => "S-1";
        public string Name => "SIM\\prova";
        public IReadOnlySet<AppRole> Roles { get; } = new HashSet<AppRole> { AppRole.Administrator };
        public string RequestId => "1";
        public DatabaseTarget Current => new("sql.example.invalid", "Vecchio");

        public async Task RunAsync(Operation operation, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            await work(cancellationToken); // An exception undoes the transaction, so the next line is not reached.
            MaintenanceKept = _maintenance;
        }

        public Task SetMaintenanceAsync(bool enabled, string? message, CancellationToken cancellationToken)
        {
            _maintenance = enabled;
            return Task.CompletedTask;
        }

        public Task<ConnectionTest> TestAsync(DatabaseTarget target, CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTest([], [], Facts, (_tests++ == 0 ? answersBefore : answersLater) ? Facts : null));

        public Task RecordAsync(DatabaseTarget target, ICaller caller, CancellationToken cancellationToken)
        {
            Done.Add("record");
            return Task.CompletedTask;
        }

        public bool CannotWrite { get; init; }

        public void Switch(DatabaseTarget target)
        {
            if (CannotWrite)
            {
                throw new IOException("The disk is full.");
            }

            Done.Add("switch");
        }

        public Task<InstallationStatus> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new InstallationStatus(
            true, true, false, null, new RoleMap(new Dictionary<AppRole, string> { [AppRole.Administrator] = "S-1-5-32-544" })));

        public void Invalidate()
        {
        }

        public void SettingChanged(string setting, string detail)
        {
        }

        public void CalibrationVoided(int calibrationId, int instrumentId) => throw new NotSupportedException();

        public Task<IReadOnlyList<RoleGroup>> ListRolesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetRoleAsync(AppRole role, DirectoryGroup? group, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
