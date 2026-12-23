using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Persistence;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>One database for the whole class: every test uses its own department names.</summary>
public sealed class EmptyDatabase : IAsyncLifetime
{
    internal InventoryDatabase Value { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Value = await InventoryDatabase.CreateAsync(null, CancellationToken.None);

    public ValueTask DisposeAsync() => Value.DisposeAsync();
}

public class UnitOfWorkTests(EmptyDatabase fixture) : IClassFixture<EmptyDatabase>
{
    private readonly InventoryDatabase _database = fixture.Value;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-061")]
    public async Task Every_write_leaves_an_audit_entry_with_author_and_values_before_and_after()
    {
        await AddAsync("Collaudo");
        await using var db = _database.NewContext();
        var id = await db.Departments.Where(d => d.Name == "Collaudo").Select(d => d.Id).SingleAsync(Token);
        await TestCaller.UnitOfWork(db, AppRole.Manager).RunAsync(Operation.ManageInstruments, async token =>
        {
            var department = await db.Departments.AsTracking().SingleAsync(d => d.Id == id, token);
            department.Name = "Collaudo età €";
        }, Token);
        await TestCaller.UnitOfWork(db, AppRole.Manager).RunAsync(Operation.ManageInstruments, async token =>
            db.Departments.Remove(await db.Departments.AsTracking().SingleAsync(d => d.Id == id, token)), Token);

        var entries = await db.AuditEntries.Where(e => e.Entity == nameof(Department) && e.EntityId == $"{id}").OrderBy(e => e.Id).ToListAsync(Token);

        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Equal(
            ("SIM\\prova", "S-1-5-21-1-2-3-1000", "ManageInstruments", "richiesta-1"), (e.ActorName, e.ActorSid, e.Operation, e.RequestId)));
        Assert.Null(entries[0].Before);
        Assert.Equal("Collaudo", Value(entries[0].After, "Name"));
        // Only what changed.
        Assert.Equal("""{"Name":"Collaudo"}""", entries[1].Before);
        Assert.Equal("Collaudo età €", Value(entries[1].After, "Name"));
        Assert.Equal("Collaudo età €", Value(entries[2].Before, "Name"));
        Assert.Null(entries[2].After);
    }

    [Fact]
    [Trait("Req", "FR-061")]
    public async Task An_update_that_would_leave_no_audit_entry_is_refused()
    {
        await AddAsync("Non tracciato");
        await using var db = _database.NewContext();
        var department = await db.Departments.SingleAsync(d => d.Name == "Non tracciato", Token);

        // Read without tracking, changed and passed to Update(): the previous value is lost.
        await Assert.ThrowsAsync<InvalidOperationException>(() => TestCaller.UnitOfWork(db, AppRole.Manager).RunAsync(
            Operation.ManageInstruments,
            _ =>
            {
                department.Name = "Cambiato senza traccia";
                db.Departments.Update(department);
                return Task.CompletedTask;
            },
            Token));

        Assert.False(await db.Departments.AnyAsync(d => d.Name == "Cambiato senza traccia", Token));
    }

    [Fact]
    [Trait("Req", "FR-061")]
    public async Task Changes_outside_a_unit_of_work_cannot_be_saved()
    {
        await using var db = _database.NewContext();
        db.Departments.Add(new Department { Name = "Senza guardia" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
    }

    [Fact]
    [Trait("Req", "FR-061")]
    public async Task A_failure_leaves_neither_the_change_nor_the_audit_entry()
    {
        await using var db = _database.NewContext();
        var before = await db.AuditEntries.CountAsync(e => e.After!.Contains("Annullato"), Token);

        await Assert.ThrowsAsync<TimeoutException>(() => TestCaller.UnitOfWork(db, AppRole.Manager).RunAsync(
            Operation.ManageInstruments,
            async token =>
            {
                db.Departments.Add(new Department { Name = "Annullato" });
                await db.SaveChangesAsync(token);
                throw new TimeoutException();
            },
            Token));

        Assert.False(await db.Departments.AnyAsync(d => d.Name == "Annullato", Token));
        Assert.Equal(before, await db.AuditEntries.CountAsync(e => e.After!.Contains("Annullato"), Token));
    }

    [Fact]
    [Trait("Req", "SEC-02")]
    public async Task Without_the_permission_nothing_happens()
    {
        await using var db = _database.NewContext();
        var unitOfWork = TestCaller.UnitOfWork(db, AppRole.Reader, AppRole.Operator, AppRole.Administrator);
        var error = await Assert.ThrowsAsync<AccessDeniedException>(
            () => unitOfWork.RunAsync(Operation.ManageInstruments, _ => throw new InvalidOperationException("must not run"), Token));
        Assert.Equal(Operation.ManageInstruments, error.Operation);
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task Names_that_differ_only_by_case_are_duplicates()
    {
        await AddAsync("Officina");
        await Assert.ThrowsAsync<DuplicateValueException>(() => AddAsync("OFFICINA"));
    }

    [Theory]
    [Trait("Req", "FR-074")]
    [InlineData("UPDATE ops.Installation SET ActiveHost = N'altro-server'", WriteRefusal.ServerNotActive)]
    [InlineData("UPDATE ops.Installation SET ActivationEpoch = 2", WriteRefusal.ServerNotActive)]
    [InlineData("UPDATE ops.Installation SET RetiredAt = SYSUTCDATETIME()", WriteRefusal.WrongDatabase)]
    [InlineData("UPDATE ops.Installation SET InstallationId = NEWID()", WriteRefusal.WrongDatabase)]
    [InlineData("UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'Torniamo alle 14'", WriteRefusal.Maintenance)]
    public async Task A_server_that_may_not_write_is_refused(string change, WriteRefusal expected)
    {
        // Own database: the change would disturb the other tests.
        await using var database = await InventoryDatabase.CreateAsync(null, Token);
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync(change, Token);

        var error = await Assert.ThrowsAsync<WriteRefusedException>(() => TestCaller.UnitOfWork(db, AppRole.Manager)
            .RunAsync(Operation.ManageInstruments, _ => throw new InvalidOperationException("must not run"), Token));

        Assert.Equal(expected, error.Reason);
        if (expected == WriteRefusal.Maintenance)
        {
            Assert.Equal("Torniamo alle 14", error.UserMessage);
            // The panel must keep working, otherwise nobody could end the maintenance.
            await TestCaller.UnitOfWork(db, AppRole.Administrator).RunAsync(Operation.Administer, _ => Task.CompletedTask, Token);
        }
    }

    [Fact]
    [Trait("Req", "FR-074")]
    public async Task Another_server_cannot_be_activated_in_the_middle_of_a_write()
    {
        await using var db = _database.NewContext();
        await using var other = _database.NewContext();
        // With row versioning plain reads take no locks: the guard must take one all the same.
        Assert.True(await db.Database.SqlQueryRaw<bool>(
            "SELECT is_read_committed_snapshot_on AS Value FROM sys.databases WHERE name = DB_NAME()").SingleAsync(Token));

        await TestCaller.UnitOfWork(db, AppRole.Manager).RunAsync(Operation.ManageInstruments, async token =>
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => other.Database.ExecuteSqlRawAsync(
                "SET LOCK_TIMEOUT 300; UPDATE ops.Installation SET ActivationEpoch = 2;", token));
            Assert.Equal(1222, error.Number); // Lock request time out: it waited for this write.
        }, Token);

        // After the commit the lock is gone.
        Assert.Equal(1, await other.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 300; UPDATE ops.Installation SET ActivationEpoch = 1;", Token));
    }

    private async Task AddAsync(string name)
    {
        await using var db = _database.NewContext();
        await TestCaller.UnitOfWork(db, AppRole.Manager).RunAsync(Operation.ManageInstruments, _ =>
        {
            db.Departments.Add(new Department { Name = name });
            return Task.CompletedTask;
        }, Token);
    }

    private static string? Value(string? json, string property)
    {
        using var document = JsonDocument.Parse(json!);
        return document.RootElement.GetProperty(property).GetString();
    }
}
