using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// The driver replaces a broken connection by itself when it notices in time. If it breaks in the very moment in which it is used,
/// for example while SQL Server restarts, whoever opens a page would be told that the service is not available. Here what was only
/// reading is done again at once, on another connection. Never inside a transaction, nor on a connection that somebody holds open:
/// there the first part would be lost.
/// </summary>
internal sealed class ReadAgain(ExecutionStrategyDependencies dependencies) : IExecutionStrategy
{
    private const int Attempts = 3;

    /// <summary>From this class on, SQL Server or the driver has closed the connection.</summary>
    private const byte Closed = 20;

    /// <summary>"A severe error occurred on the current command": it has been closed in the middle of the answer.</summary>
    private const int Severe = 0;
    private readonly DbContext _context = dependencies.CurrentContext.Context;

    /// <summary>
    /// Entity Framework also reads a whole result at once when it may have to begin again. It asks while it prepares its services: the
    /// connection is taken alone, because <see cref="DbContext.Database"/> needs those same services, and the two would wait for each
    /// other for ever.
    /// </summary>
    public bool RetriesOnFailure => _context.GetService<IRelationalConnection>() is { CurrentTransaction: null } connection
        && connection.DbConnection.State == System.Data.ConnectionState.Closed;

    public TResult Execute<TState, TResult>(TState state, Func<DbContext, TState, TResult> operation, Func<DbContext, TState, ExecutionResult<TResult>>? verifySucceeded)
    {
        var alone = RetriesOnFailure; // Before the operation opens the connection.
        for (var attempt = 1; ; attempt++)
        {
            using var seen = new Opening(_context.GetService<IRelationalConnection>().DbConnection);
            try
            {
                return operation(_context, state);
            }
            catch (Exception error) when (alone && MayBegin(attempt, error, seen.HasHappened))
            {
                var broken = _context.GetService<IRelationalConnection>();
                broken.Close();
                Replace(broken);
            }
        }
    }

    public async Task<TResult> ExecuteAsync<TState, TResult>(
        TState state, Func<DbContext, TState, CancellationToken, Task<TResult>> operation, Func<DbContext, TState, CancellationToken, Task<ExecutionResult<TResult>>>? verifySucceeded,
        CancellationToken cancellationToken = default)
    {
        var alone = RetriesOnFailure; // Before the operation opens the connection.
        for (var attempt = 1; ; attempt++)
        {
            using var seen = new Opening(_context.GetService<IRelationalConnection>().DbConnection);
            try
            {
                return await operation(_context, state, cancellationToken);
            }
            catch (Exception error) when (alone && MayBegin(attempt, error, seen.HasHappened) && !cancellationToken.IsCancellationRequested)
            {
                var broken = _context.GetService<IRelationalConnection>();
                await broken.CloseAsync();
                Replace(broken);
            }
        }
    }

    /// <summary>
    /// The driver ends a connection that has died a moment later, on another thread. The same object opened again in the meantime would
    /// be closed by that late end, or taken for one still open: measured on Linux, one time out of seventy. A new object has no past.
    /// </summary>
    private static void Replace(IRelationalConnection connection) =>
        connection.SetDbConnection((DbConnection)((ICloneable)connection.DbConnection).Clone(), contextOwnsConnection: true); // With its password, that its text no longer has.

    /// <summary>Only a connection that had been established: with SQL Server stopped, trying again would make everybody wait for longer.</summary>
    private static bool MayBegin(int attempt, Exception error, bool wasOpen) => attempt < Attempts && (error as SqlException ?? error.InnerException as SqlException) switch
    {
        { } cut => (cut.Class >= Closed || cut.Number == Severe) && cut.ClientConnectionId != Guid.Empty,
        // Over the network the driver may notice before sending, or try in vain to connect again, for some seconds: then it only says
        // that the connection is not open. It uses the same exception when no connection becomes free: that one has never been open,
        // and asking again would only make it worse.
        null => wasOpen && error is InvalidOperationException { Source: "Microsoft.Data.SqlClient" },
    };

    /// <summary>Whether a connection has been open at any moment since.</summary>
    private sealed class Opening : IDisposable
    {
        private readonly DbConnection _connection;

        public Opening(DbConnection connection)
        {
            _connection = connection;
            _connection.StateChange += Note;
        }

        public bool HasHappened { get; private set; }

        public void Dispose() => _connection.StateChange -= Note;

        private void Note(object sender, System.Data.StateChangeEventArgs change) => HasHappened |= change.CurrentState == System.Data.ConnectionState.Open;
    }
}
