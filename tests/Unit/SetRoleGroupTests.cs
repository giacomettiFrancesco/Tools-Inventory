using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using Xunit;

namespace ToolsInventory.Tests.Unit;

[Trait("Req", "SEC-02")]
public class SetRoleGroupTests
{
    private const string Domain = "S-1-5-21-1-2-3";

    /// <summary>Windows reads more than one way of writing the same SID, and the directory answers with the usual one.</summary>
    [Theory]
    [InlineData("BU", "S-1-5-32-545")]
    [InlineData("S-1-5-21-1-2-3-0x201", Domain + "-513")]
    [InlineData("S-1-5-21-1-2-3-0513", Domain + "-513")]
    public async Task A_group_that_holds_everybody_is_refused_however_it_is_written(string written, string found)
    {
        var world = new World(new DirectoryGroup(found, "Tutti"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => SetAsync(world, written));
        Assert.Empty(world.Done);
    }

    /// <summary>In a ticket opened here these are the groups of this server, whose members are not those of the domain.</summary>
    [Fact]
    public async Task A_built_in_group_is_refused_because_every_computer_has_its_own()
    {
        var world = new World(new DirectoryGroup("S-1-5-32-544", "Administrators"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => SetAsync(world, "S-1-5-32-544"));
        Assert.Empty(world.Done);
    }

    [Fact]
    public async Task What_is_saved_is_the_group_of_the_directory()
    {
        var world = new World(new DirectoryGroup($"{Domain}-1105", "TI-Lettori"));
        await SetAsync(world, $"{Domain}-1105");
        Assert.Equal([$"event {Domain}-1105", $"saved {Domain}-1105"], world.Done);
    }

    private static Task SetAsync(World world, string sid) =>
        new SetRoleGroup(world, world, world, world, world, world).ExecuteAsync(AppRole.Reader, sid, TestContext.Current.CancellationToken);

    /// <summary>Every port of the use case, with a directory that knows one group.</summary>
    private sealed class World(DirectoryGroup group) : ICaller, IUnitOfWork, ISettingsStore, IGroupDirectory, ISecurityEvents, IInstallationMonitor
    {
        public List<string> Done { get; } = [];
        public string Sid => "S-1";
        public string Name => "SIM\\prova";
        public IReadOnlySet<AppRole> Roles { get; } = new HashSet<AppRole> { AppRole.Administrator };
        public string RequestId => "1";

        public Task RunAsync(Operation operation, Func<CancellationToken, Task> work, CancellationToken cancellationToken) => work(cancellationToken);

        public Task SetRoleAsync(AppRole role, DirectoryGroup? group, CancellationToken cancellationToken)
        {
            Done.Add($"saved {group?.Sid}");
            return Task.CompletedTask;
        }

        public void SettingChanged(string setting, string detail) => Done.Add($"event {detail.Split('(')[^1].TrimEnd(')')}");

        public Task<DirectoryGroup?> FindGroupAsync(string sid, CancellationToken cancellationToken) => Task.FromResult<DirectoryGroup?>(group);

        public void Invalidate()
        {
        }

        public Task<IReadOnlyList<DirectoryGroup>> SearchGroupsAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<InstallationStatus> GetAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public void CalibrationVoided(int calibrationId, int instrumentId) => throw new NotSupportedException();

        public Task<IReadOnlyList<RoleGroup>> ListRolesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetMaintenanceAsync(bool enabled, string? message, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
