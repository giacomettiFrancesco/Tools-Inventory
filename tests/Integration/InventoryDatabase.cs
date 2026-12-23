using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;

namespace ToolsInventory.Tests.Integration;

/// <summary>A database with synthetic data, dropped at the end. Also compiled into the benchmarks.</summary>
public sealed class InventoryDatabase : IAsyncDisposable
{
    private InventoryDatabase(string connectionString) => ConnectionString = connectionString;

    public string ConnectionString { get; }

    public static async Task<InventoryDatabase> CreateAsync(SyntheticInventory? data, CancellationToken cancellationToken)
    {
        var connectionString = new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString)
        {
            InitialCatalog = TestDatabase.NewName(),
        }.ConnectionString;
        var database = new InventoryDatabase(connectionString);
        await using var db = database.NewContext();
        await db.Database.EnsureCreatedAsync(cancellationToken);
        if (data is not null)
        {
            await database.LoadAsync(data, cancellationToken);
        }

        return database;
    }

    public InventoryDbContext NewContext() => new(InventoryDbContext.OptionsFor(ConnectionString));

    public async ValueTask DisposeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
        SqlConnection.ClearAllPools();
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
            ["Id", "Code", "Description", "Serial", "TypeId", "DepartmentId", "LocationId", "SubjectToCalibration", "IntervalMonths", "FirstDueDate", "Condition"],
            data.Instruments.Select(x => new object?[]
            {
                x.Id, x.Code, x.Description, x.Serial, x.TypeId, x.DepartmentId, x.LocationId, x.SubjectToCalibration,
                x.IntervalMonths, x.FirstDueDate?.ToDateTime(default), (int)x.Condition,
            }));
        await CopyAsync(
            "Calibration",
            ["Id", "InstrumentId", "Date", "InTolerance", "Suitable"],
            data.Calibrations.Select(x => new object?[] { x.Id, x.InstrumentId, x.Date.ToDateTime(default), x.InTolerance, x.Suitable }));
        await CopyAsync(
            "CalibrationVoid",
            ["CalibrationId", "Reason"],
            data.Calibrations.Where(x => x.Void is not null).Select(x => new object?[] { x.Id, x.Void!.Reason }));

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

            using var copy = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints, null)
            {
                DestinationTableName = $"app.{table}",
                BatchSize = 10_000,
            };
            foreach (var column in columns)
            {
                copy.ColumnMappings.Add(column, column);
            }

            await copy.WriteToServerAsync(buffer, cancellationToken);
        }
    }
}
