using ToolsInventory.Application.Security;

namespace ToolsInventory.Application;

/// <summary>
/// The only way to write. It checks the permission, opens the transaction, verifies that this server may write,
/// runs the work, adds the audit entries and commits: all or nothing.
/// </summary>
public interface IUnitOfWork
{
    /// <exception cref="AccessDeniedException">The caller has no role that allows the operation.</exception>
    /// <exception cref="WriteRefusedException">Maintenance, or this server is not the active one.</exception>
    /// <exception cref="DuplicateValueException">A unique value already exists.</exception>
    /// <exception cref="ConcurrentChangeException">Somebody else has changed the same data.</exception>
    Task RunAsync(Operation operation, Func<CancellationToken, Task> work, CancellationToken cancellationToken);
}
