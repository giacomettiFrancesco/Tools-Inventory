using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;

namespace ToolsInventory.Tests.Integration;

/// <summary>A database with synthetic data, dropped at the end. Also compiled into the benchmarks.</summary>
public sealed class InventoryDatabase : IAsyncDisposable
{
    private InventoryDatabase(string connectionString) => ConnectionString = connectionString;

    public static ServerIdentity Server { get; } = new(new Guid("d0000000-0000-0000-0000-000000000001"), Environment.MachineName, 1);

    public string ConnectionString { get; }

    public static async Task<InventoryDatabase> CreateAsync(SyntheticInventory? data, CancellationToken cancellationToken, string? name = null)
    {
        var connectionString = new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString)
        {
            InitialCatalog = name ?? TestDatabase.NewName(),
        }.ConnectionString;
        var database = new InventoryDatabase(connectionString);
        try
        {
            await database.PrepareAsync(data, cancellationToken);
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    public InventoryDbContext NewContext() => new(InventoryDbContext.OptionsFor(ConnectionString));

    /// <summary>Gives instruments to invented people: number id to person 1 + id % people, one in ten to nobody.</summary>
    public async Task AddResponsibleAsync(int people, CancellationToken cancellationToken)
    {
        await using var db = NewContext();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, AccountState)
            SELECT n, NEWID(), CONCAT('S-1-5-21-7-7-7-', n), CONCAT(N'Persona ', RIGHT(CONCAT('000', n), 3)), 1
            FROM (SELECT TOP ({people}) CAST(ROW_NUMBER() OVER (ORDER BY object_id) AS int) AS n FROM sys.all_objects) numbers;
            INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy)
            SELECT i.Id, i.Id, p.Id, p.DisplayName, SYSUTCDATETIME(), N'x'
            FROM app.Instrument i JOIN app.Person p ON p.Id = 1 + i.Id % {people} WHERE i.Id % 10 <> 0;
            """,
            cancellationToken);
    }

    /// <summary>
    /// Not with Entity Framework, which first empties the pools of the whole program: other tests are running, and one of them counts
    /// the connections of its own.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        var settings = new SqlConnectionStringBuilder(ConnectionString);
        await using (var master = new SqlConnection(new SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString))
        {
            await master.OpenAsync();
            await using var command = new SqlCommand(
                """
                IF DB_ID(@name) IS NOT NULL
                BEGIN
                    -- Whoever still has an idle connection ends at once. Left to the next statement, each database would take three seconds.
                    DECLARE @end nvarchar(max) = N'';
                    SELECT @end += N'KILL ' + CAST(session_id AS nvarchar(10)) + N';' FROM sys.dm_exec_sessions WHERE is_user_process = 1 AND database_id = DB_ID(@name);
                    BEGIN TRY EXEC (@end); END TRY BEGIN CATCH END CATCH; -- One of them has just gone away by itself.
                    DECLARE @drop nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@name) + N';';
                    EXEC (@drop);
                END;
                """,
                master);
            command.Parameters.AddWithValue("@name", settings.InitialCatalog);
            await command.ExecuteNonQueryAsync();
        }

        await using var own = new SqlConnection(ConnectionString);
        SqlConnection.ClearPool(own);
    }
    private async Task PrepareAsync(SyntheticInventory? data, CancellationToken cancellationToken)
    {
        await using var db = NewContext();
        await SchemaInstaller.ApplyAsync(db, cancellationToken);
        // Like the databases made by Setup: Express would close it at every pause.
        await db.Database.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET AUTO_CLOSE OFF;", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO ops.Installation (Id, InstallationId, IsTestCopy, ActiveHost, ActivationEpoch, MaintenanceOn)
            VALUES (1, {Server.InstallationId}, 1, {Server.HostName}, {Server.ActivationEpoch}, 0);
            """,
            cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES
                (1, 'S-1-5-21-1000000001-1000000002-1000000003-2001', N'TI-Lettori'),
                (2, 'S-1-5-21-1000000001-1000000002-1000000003-2002', N'TI-Operatori'),
                (3, 'S-1-5-21-1000000001-1000000002-1000000003-2003', N'TI-Gestori');
            """,
            cancellationToken);
        await db.Database.ExecuteSqlAsync($"ALTER SEQUENCE app.Ids RESTART WITH 1000001;", cancellationToken);
        if (data is not null)
        {
            await LoadAsync(data, cancellationToken);
        }
    }

    private async Task LoadAsync(SyntheticInventory data, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await CopyAsync("InstrumentType", ["Id", "Name"], data.Types.Select(x => new object?[] { x.Id, x.Name }));
        await CopyAsync("Department", ["Id", "Name"], data.Departments.Select(x => new object?[] { x.Id, x.Name }));
        await CopyAsync("Location", ["Id", "Name"], data.Locations.Select(x => new object?[] { x.Id, x.Name }));
        await CopyAsync(
            "Instrument",
            ["Id", "Code", "Description", "Serial", "Manufacturer", "Model", "Range", "Resolution", "Notes", "TypeId", "DepartmentId", "LocationId", "SubjectToCalibration", "IntervalMonths", "FirstDueDate", "Condition", "ConditionSince", "ConditionNote", "LoanTo", "LoanReturn"],
            data.Instruments.Select(x => new object?[]
            {
                x.Id, x.Code, x.Description, x.Serial, x.Manufacturer, x.Model, x.Range, x.Resolution, x.Notes, x.TypeId, x.DepartmentId, x.LocationId, x.SubjectToCalibration,
                x.IntervalMonths, x.FirstDueDate?.ToDateTime(default), (int)x.Condition, x.ConditionSince?.ToDateTime(default), x.ConditionNote, x.LoanTo, x.LoanReturn?.ToDateTime(default),
            }));
        await CopyAsync(
            "Calibration",
            ["Id", "InstrumentId", "Number", "Date", "InTolerance", "Suitable", "Origin", "CreatedAt"],
            data.Calibrations.Select(x => new object?[]
            {
                x.Id, x.InstrumentId, x.Id % 9 == 0 ? null : x.Id, x.Date.ToDateTime(default), x.InTolerance, x.Suitable, (int)CalibrationOrigin.Imported, x.Date.ToDateTime(default),
            }));
        await CopyAsync(
            "CalibrationVoid",
            ["CalibrationId", "Reason", "VoidedBy", "VoidedAt"],
            data.Calibrations.Where(x => x.Void is not null).Select(x => new object?[] { x.Id, x.Void!.Reason, x.Void.VoidedBy, x.Date.ToDateTime(default) }));

        async Task CopyAsync(string table, string[] columns, IEnumerable<object?[]> rows)
        {
            using var buffer = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
            var values = rows.ToList();
            for (var c = 0; c < columns.Length; c++)
            {
                buffer.Columns.Add(columns[c], values.Select(v => v[c]).FirstOrDefault(v => v is not null)?.GetType() ?? typeof(string));
            }

            foreach (var row in values)
            {
                buffer.Rows.Add(row);
            }

            if (values.Count > 0 && columns.Contains("Name"))
            {
                buffer.Columns.Add(new DataColumn("IsActive", typeof(bool)) { DefaultValue = true });
                foreach (DataRow row in buffer.Rows)
                {
                    row["IsActive"] = true;
                }
            }

            using var copy = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints, null)
            {
                DestinationTableName = $"app.{table}",
                BatchSize = 10_000,
            };
            foreach (var column in buffer.Columns.Cast<DataColumn>().Select(c => c.ColumnName))
            {
                copy.ColumnMappings.Add(column, column);
            }

            await copy.WriteToServerAsync(buffer, cancellationToken);
        }
    }
}
