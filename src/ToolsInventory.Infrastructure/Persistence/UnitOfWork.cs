using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Security;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>What this server believes it is. Setup writes it in host.json; the database has the last word.</summary>
public sealed record ServerIdentity(Guid InstallationId, string HostName, int ActivationEpoch);

public sealed class UnitOfWork(InventoryDbContext db, ICaller caller, ServerIdentity server, TimeProvider time) : IUnitOfWork
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    public async Task RunAsync(Operation operation, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        caller.Demand(operation);
        if (db.Scope is not null)
        {
            throw new InvalidOperationException("A unit of work is already open.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await WriteGuard.EnterAsync(db, server, allowedDuringMaintenance: operation == Operation.Administer, cancellationToken);
        db.Scope = new WriteScope(operation, caller.Sid, caller.Name, caller.RequestId, time.GetUtcNow().UtcDateTime);
        try
        {
            await work(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation })
        {
            throw new DuplicateValueException(error);
        }
        finally
        {
            db.Scope = null;
            db.ChangeTracker.Clear();
        }
    }
}

public sealed class DepartmentStore(InventoryDbContext db) : Application.Instruments.IDepartmentStore
{
    public async Task<IReadOnlyList<Domain.Instruments.Department>> ListAsync(CancellationToken cancellationToken) =>
        await db.Departments.OrderBy(d => d.Name).ToListAsync(cancellationToken);

    public void Add(Domain.Instruments.Department department) => db.Departments.Add(department);
}
