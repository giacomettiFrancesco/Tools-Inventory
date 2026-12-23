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
        await EnsureThisServerMayWriteAsync(operation, cancellationToken);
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

    /// <summary>
    /// Reads the installation row and keeps a shared lock on it until the end of the transaction. Whoever activates
    /// another server or turns maintenance on waits for the writes in progress; later writes see the new value.
    /// </summary>
    private async Task EnsureThisServerMayWriteAsync(Operation operation, CancellationToken cancellationToken)
    {
        var installation = (await db.Installations
            .FromSql($"SELECT * FROM ops.Installation WITH (HOLDLOCK)")
            .ToListAsync(cancellationToken)).SingleOrDefault();

        if (installation is null || installation.RetiredAt is not null || installation.InstallationId != server.InstallationId)
        {
            throw new WriteRefusedException(WriteRefusal.WrongDatabase);
        }

        if (!string.Equals(installation.ActiveHost, server.HostName, StringComparison.OrdinalIgnoreCase)
            || installation.ActivationEpoch != server.ActivationEpoch)
        {
            throw new WriteRefusedException(WriteRefusal.ServerNotActive);
        }

        if (installation.MaintenanceOn && operation != Operation.Administer)
        {
            throw new WriteRefusedException(WriteRefusal.Maintenance, installation.MaintenanceMessage);
        }
    }
}

public sealed class DepartmentStore(InventoryDbContext db) : Application.Instruments.IDepartmentStore
{
    public async Task<IReadOnlyList<Domain.Instruments.Department>> ListAsync(CancellationToken cancellationToken) =>
        await db.Departments.OrderBy(d => d.Name).ToListAsync(cancellationToken);

    public void Add(Domain.Instruments.Department department) => db.Departments.Add(department);
}
