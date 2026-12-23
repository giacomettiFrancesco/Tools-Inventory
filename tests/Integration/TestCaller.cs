using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Tests.Integration;

/// <summary>A caller with the given roles. Also compiled into the benchmarks.</summary>
internal sealed class TestCaller(params AppRole[] roles) : ICaller
{
    public string Sid => "S-1-5-21-1-2-3-1000";
    public string Name => "SIM\\prova";
    public IReadOnlySet<AppRole> Roles { get; } = roles.ToHashSet();
    public string RequestId => "richiesta-1";

    public static UnitOfWork UnitOfWork(InventoryDbContext db, params AppRole[] roles) =>
        new(db, new TestCaller(roles), InventoryDatabase.Server, TimeProvider.System);
}
