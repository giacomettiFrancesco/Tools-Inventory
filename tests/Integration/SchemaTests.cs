using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>A database with a few instruments and one user for each application role.</summary>
public sealed class DatabaseWithRoles : IAsyncLifetime
{
    internal InventoryDatabase Value { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Value = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: 30, calibrations: 200), CancellationToken.None);
        await using var db = Value.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE USER test_web WITHOUT LOGIN; ALTER ROLE ti_web ADD MEMBER test_web;
            CREATE USER test_jobs WITHOUT LOGIN; ALTER ROLE ti_jobs ADD MEMBER test_jobs;
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId)
            VALUES (999999, SYSUTCDATETIME(), 'S-1-0', N'x', 'x', 'x', N'1', N'1');
            """);
    }

    public ValueTask DisposeAsync() => Value.DisposeAsync();
}

public class SchemaTests(DatabaseWithRoles fixture) : IClassFixture<DatabaseWithRoles>
{
    private const int PermissionDenied = 229;
    private const int ColumnPermissionDenied = 230;
    private readonly InventoryDatabase _database = fixture.Value;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task The_migrations_match_the_model_and_can_be_repeated()
    {
        await using var db = _database.NewContext();
        Assert.False(db.Database.HasPendingModelChanges(), "The model changed: run scripts/migration.ps1.");
        await SchemaInstaller.ApplyAsync(db, Token);
    }

    [Theory]
    [Trait("Req", "SEC-10")]
    [InlineData("UPDATE audit.Entry SET ActorName = N'altro'")]
    [InlineData("DELETE FROM audit.Entry")]
    [InlineData("TRUNCATE TABLE audit.Entry")]
    [InlineData("UPDATE app.Calibration SET Suitable = 1")]
    [InlineData("DELETE FROM app.Calibration")]
    [InlineData("UPDATE app.CalibrationVoid SET Reason = N'altro'")]
    [InlineData("DELETE FROM app.CalibrationVoid")]
    [InlineData("UPDATE app.CalibrationDocument SET FileName = N'altro'")]
    [InlineData("DELETE FROM app.CalibrationDocument")]
    [InlineData("DELETE FROM app.InstrumentConditionChange")]
    [InlineData("DELETE FROM app.Instrument")]
    public async Task History_cannot_be_changed_by_the_application_accounts(string statement)
    {
        await AssertDeniedAsync("test_web", statement);
        await AssertDeniedAsync("test_jobs", statement);
    }

    [Theory]
    [Trait("Req", "SEC-11")]
    [InlineData("CREATE TABLE app.Nuova (Id int)")]
    [InlineData("ALTER TABLE app.Instrument ADD Extra int")]
    [InlineData("DROP TABLE app.Instrument")]
    [InlineData("ALTER ROLE db_owner ADD MEMBER test_web")]
    [InlineData("UPDATE ops.Installation SET ActiveHost = N'altro'")]
    [InlineData("UPDATE ops.Installation SET RetiredAt = NULL")]
    [InlineData("INSERT INTO ops.MigrationHistory VALUES (N'x', N'x')")]
    public async Task The_application_accounts_have_no_more_rights_than_needed(string statement)
    {
        await AssertDeniedAsync("test_web", statement);
        await AssertDeniedAsync("test_jobs", statement);
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    public async Task The_web_account_has_the_rights_it_needs()
    {
        await using var db = _database.NewContext();
        await db.Database.OpenConnectionAsync(Token);
        await db.Database.ExecuteSqlRawAsync("EXECUTE AS USER = 'test_web';", Token);
        try
        {
            await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(Operation.ManageInstruments, async token =>
            {
                db.Departments.Add(new Department { Name = "Scritto dal sito" });
                (await db.Instruments.AsTracking().FirstAsync(token)).Notes = "Modificato dal sito";
            }, Token);
            await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET MaintenanceOn = 0, MaintenanceMessage = NULL;", Token);
            var instrument = await db.Instruments.Select(i => i.Id).FirstAsync(Token);
            // Twice: the second time the first number is given back, and what is no longer needed is deleted.
            await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(Operation.RecordCalibration, async token =>
            {
                var store = new CalibrationStore(db);
                var number = await store.ReserveNumberAsync(instrument, null, "S-1", DateTime.UtcNow, DateTime.UtcNow.AddHours(1), token);
                Assert.Equal(number, await store.ReserveNumberAsync(instrument, null, "S-1", DateTime.UtcNow, DateTime.UtcNow.AddHours(1), token));
            }, Token);
            Assert.Equal(30, await db.WithFacts().CountAsync(Token));
            Assert.Equal(2, await db.AuditEntries.CountAsync(e => e.RequestId == "richiesta-1", Token));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("REVERT;", Token);
        }
    }

    [Fact]
    [Trait("Req", "FR-010")]
    public async Task The_database_refuses_a_second_active_responsible()
    {
        await using var db = _database.NewContext();
        const string insert =
            """
            INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy)
            VALUES (NEXT VALUE FOR app.Ids, 1, 1, N'Prova', SYSUTCDATETIME(), N'Prova');
            """;
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, AccountState)
            VALUES (1, NEWID(), 'S-1-5-21-9', N'Prova', 1);
            """ + insert, Token);

        var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(insert, Token));
        Assert.Contains("UX_Assignment_Active", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-020")]
    [InlineData("(1, NULL, 1, 'S', NULL, 900001)", "CK_Calibration_Complete")]
    [InlineData("(1, 1, NULL, 'S', NULL, 900001)", "CK_Calibration_Complete")]
    [InlineData("(1, 1, 1, NULL, NULL, 900001)", "CK_Calibration_Complete")]
    [InlineData("(1, 1, 0, 'S', NULL, 900001)", "CK_Calibration_Notes")]
    [InlineData("(1, 0, 1, 'S', N'  ', 900001)", "CK_Calibration_Notes")]
    [InlineData("(1, 1, 1, 'S', NULL, NULL)", "CK_Calibration_Number")]
    [InlineData("(2, 1, 1, 'S', NULL, 0)", "CK_Calibration_Number")]
    [InlineData("(1, 1, 1, 'S', NULL, 1)", "IX_Calibration_Number")]
    public async Task The_database_itself_refuses_an_incomplete_calibration(string values, string constraint)
    {
        await using var db = _database.NewContext();
        // Origin, result, decision, operator, notes, number. The texts come from the attributes above.
        var statement =
            $"""
            INSERT INTO app.Calibration (Id, InstrumentId, Date, CreatedAt, Origin, InTolerance, Suitable, OperatorSid, Notes, Number)
            SELECT 900001, 1, '2027-01-01', '2027-01-01', * FROM (VALUES {values}) v (a, b, c, d, e, f);
            """;
        var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(statement, Token));
        Assert.Contains(constraint, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-066")]
    public async Task The_administrators_group_cannot_be_stored_in_the_database()
    {
        await using var db = _database.NewContext();
        var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES (4, 'S-1-5-32-544', N'x');", Token));
        Assert.Contains("CK_RoleMapping_Role", error.Message, StringComparison.Ordinal);
    }

    private async Task AssertDeniedAsync(string user, string statement)
    {
        await using var connection = new SqlConnection(_database.ConnectionString + ";Pooling=false");
        await connection.OpenAsync(Token);
        // Both texts come from this file. The transaction protects the shared data if a statement is not refused.
#pragma warning disable CA2100
        await using var command = new SqlCommand($"BEGIN TRANSACTION; EXECUTE AS USER = '{user}'; {statement};", connection);
#pragma warning restore CA2100
        var error = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(Token));
        // 229/230: no permission on object or column. The others are the refusals of schema and role changes.
        Assert.Contains(error.Number, new[] { PermissionDenied, ColumnPermissionDenied, 262, 1088, 2760, 3701, 4701, 15151 });
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    [Trait("Req", "FR-074")]
    public async Task Who_runs_setup_without_rights_can_activate_a_server_and_not_touch_the_data()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await InventoryDatabase.CreateAsync(null, token);
        await using var db = database.NewContext();
        await db.Database.OpenConnectionAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE USER test_setup WITHOUT LOGIN; ALTER ROLE ti_setup ADD MEMBER test_setup; EXECUTE AS USER = 'test_setup';", token);
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'x';
                UPDATE ops.Installation SET RetiredAt = SYSUTCDATETIME();
                UPDATE ops.Installation SET RetiredAt = NULL, ActiveHost = N'y', ActivationEpoch = ActivationEpoch + 1, ServerSettings = N'{{}}', MaintenanceOn = 0;
                SELECT COUNT(*) FROM audit.Entry; SELECT COUNT(*) FROM ops.MigrationHistory;
                """, token);
            foreach (var statement in (string[])
                ["SELECT 1 FROM app.CalibrationDocument", "SELECT 1 FROM app.Setting", "SELECT 1 FROM ops.OutboxMail", "UPDATE ops.Installation SET InstallationId = NEWID()", "UPDATE app.Instrument SET Code = N'x'"])
            {
                var refused = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => db.Database.ExecuteSqlRawAsync(statement, token));
                Assert.True(refused.Number is 229 or 230, $"{statement}: {refused.Message}");
            }
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("REVERT;", CancellationToken.None);
        }
    }
}
