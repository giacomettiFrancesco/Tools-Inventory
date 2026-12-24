using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

/// <param name="ConnectionString">Database in use, or null when it is not configured.</param>
/// <param name="AdministratorsGroupSid">From host.json: it works without the database.</param>
/// <param name="Server">Identity of this server.</param>
public sealed record MonitorOptions(string? ConnectionString, string AdministratorsGroupSid, ServerIdentity Server);

/// <summary>
/// Reads roles, maintenance and active server at most every few seconds. Without the database the last known values stay
/// valid, and administrators can always sign in because their group does not come from there (brief §4, resilience).
/// </summary>
public sealed partial class InstallationMonitor(MonitorOptions options, TimeProvider time, ILogger<InstallationMonitor> logger)
    : IInstallationMonitor, IDisposable
{
    private const int ConnectTimeoutSeconds = 3;
    private static readonly TimeSpan Validity = TimeSpan.FromSeconds(10);

    /// <summary>While the database is away the site is closed: it must open again soon after it is back.</summary>
    private static readonly TimeSpan ValidityOfFailure = TimeSpan.FromSeconds(3);
    private readonly SemaphoreSlim _reading = new(1, 1);
    private InstallationStatus _status = new(false, true, false, null, new RoleMap(
        new Dictionary<AppRole, string> { [AppRole.Administrator] = options.AdministratorsGroupSid }));
    private long _readAt;
    private int _generation;
    private int _readGeneration = -1;

    public async Task<InstallationStatus> GetAsync(CancellationToken cancellationToken)
    {
        if (IsFresh)
        {
            return _status;
        }

        await _reading.WaitAsync(cancellationToken);
        try
        {
            if (!IsFresh)
            {
                // If something changes during the reading, the next request reads again.
                var generation = Volatile.Read(ref _generation);
                // Everybody waits for this reading: it does not end because the one who has started it closes the browser.
                _status = await ReadAsync(CancellationToken.None);
                (_readAt, _readGeneration) = (time.GetTimestamp(), generation);
            }

            return _status;
        }
        finally
        {
            _reading.Release();
        }
    }

    public void Invalidate() => Interlocked.Increment(ref _generation);

    public void Dispose() => _reading.Dispose();

    private bool IsFresh => _readGeneration == Volatile.Read(ref _generation) && time.GetElapsedTime(_readAt) < (_status.DatabaseAvailable ? Validity : ValidityOfFailure);

    private async Task<InstallationStatus> ReadAsync(CancellationToken cancellationToken)
    {
        if (options.ConnectionString is null)
        {
            return _status with { DatabaseAvailable = false };
        }

        try
        {
            // Short time-out: every request waits for this reading when the database is down.
            var connection = new SqlConnectionStringBuilder(options.ConnectionString) { ConnectTimeout = ConnectTimeoutSeconds };
            await using var db = new InventoryDbContext(InventoryDbContext.OptionsFor(connection.ConnectionString, readsAgain: true));
            db.Database.SetCommandTimeout(ConnectTimeoutSeconds);
            var installation = await db.Installations.SingleOrDefaultAsync(cancellationToken);
            var groups = await db.RoleMappings.ToDictionaryAsync(m => m.Role, m => m.GroupSid, cancellationToken);
            groups[AppRole.Administrator] = options.AdministratorsGroupSid;
            var active = installation is { RetiredAt: null } && installation.InstallationId == options.Server.InstallationId
                && string.Equals(installation.ActiveHost, options.Server.HostName, StringComparison.OrdinalIgnoreCase)
                && installation.ActivationEpoch == options.Server.ActivationEpoch;
            return new InstallationStatus(true, active, installation?.MaintenanceOn ?? false, installation?.MaintenanceMessage, new RoleMap(groups), installation?.IsTestCopy ?? false);
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException or ArgumentException)
        {
            LogReadFailed(logger, error);
            return _status with { DatabaseAvailable = false };
        }
    }

    [LoggerMessage(LogLevel.Warning, "The installation status could not be read: the last known values stay in use.")]
    private static partial void LogReadFailed(ILogger logger, Exception error);
}
