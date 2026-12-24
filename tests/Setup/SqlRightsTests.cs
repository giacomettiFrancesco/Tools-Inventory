using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Operations;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>The rights on SQL Server that the operations manual asks for are enough, and nobody has to be sysadmin.</summary>
[Collection("IIS")]
public sealed class SqlRightsTests
{
    private const string Web = @"NT AUTHORITY\NETWORK SERVICE";
    private const string Jobs = @"NT AUTHORITY\LOCAL SERVICE";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-11")]
    public async Task Who_may_only_create_databases_and_logins_can_install_update_copy_and_restore()
    {
        var (installer, member) = (TestDatabase.NewName(), TestDatabase.NewName());
        var options = new InstallationScriptOptions(TestDatabase.NewName(), Web, Jobs, Guid.NewGuid(), Environment.MachineName, IsTestCopy: true);
        var file = "";
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString);
        await connection.OpenAsync(Token);
        var before = await LoginsAsync(connection);
        try
        {
            // Only impersonated: nobody ever signs in with it.
            await RunAsync(connection,
                $"""
                DECLARE @create nvarchar(max) = N'';
                SELECT @create += N'CREATE LOGIN [' + name + N'] WITH PASSWORD = N''' + CONVERT(nvarchar(100), CRYPT_GEN_RANDOM(32), 1) + N'aA!''; GRANT CREATE ANY DATABASE TO [' + name + N'];'
                FROM (VALUES (N'{installer}'), (N'{member}')) logins(name);
                EXEC (@create);
                GRANT ALTER ANY LOGIN TO [{installer}];
                """);
            await RunAsync(connection, $"EXECUTE AS LOGIN = '{installer}';");
            Assert.Equal(0, await ScalarAsync<int>(connection, "SELECT IS_SRVROLEMEMBER('sysadmin')"));

            await InstallationScript.RunAsync(connection, InstallationScript.Build(options), Token);
            await RunAsync(connection, "USE master; REVERT;");
            // An update runs the script again, when the right on the logins has been taken away.
            await RunAsync(connection, $"REVOKE ALTER ANY LOGIN FROM [{installer}]; EXECUTE AS LOGIN = '{installer}';");
            await InstallationScript.RunAsync(connection, InstallationScript.Build(options with { KeepsAccounts = true }), Token);
            Assert.Equal(1, await ScalarAsync<int>(connection, "SELECT IS_ROLEMEMBER('db_owner')"));
            Assert.Equal(1, await ScalarAsync<int>(connection, InstallationDatabase.MayRestoreQuery));

            await RunAsync(connection, "USE master;");
            var folder = await ScalarAsync<string>(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))");
            file = Path.Combine(folder, options.Database + ".bak");
            await RunAsync(connection, InstallationDatabase.BackupScript(options.Database), file);
            await RunAsync(connection, $"ALTER DATABASE [{options.Database}] SET OFFLINE WITH ROLLBACK IMMEDIATE; RESTORE DATABASE [{options.Database}] FROM DISK = @p0 WITH REPLACE, CHECKSUM, RECOVERY;", file);
            Assert.Equal(1, await ScalarAsync<int>(connection, $"SELECT COUNT(*) FROM [{options.Database}].ops.Installation"));

            // Who has only been added to db_owner may change the schema and make a copy, but not put it back: Setup must know before.
            await RunAsync(connection, "USE master; REVERT;");
            await RunAsync(connection, $"USE [{options.Database}]; CREATE USER [{member}] FOR LOGIN [{member}]; ALTER ROLE db_owner ADD MEMBER [{member}];");
            await RunAsync(connection, "USE master;");
            await RunAsync(connection, $"EXECUTE AS LOGIN = '{member}';");
            await RunAsync(connection, $"USE [{options.Database}];");
            Assert.Equal((1, 0), (await ScalarAsync<int>(connection, "SELECT IS_ROLEMEMBER('db_owner')"), await ScalarAsync<int>(connection, InstallationDatabase.MayRestoreQuery)));
            await RunAsync(connection, "USE master;");
            await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, $"RESTORE DATABASE [{options.Database}] FROM DISK = @p0 WITH REPLACE, CHECKSUM, RECOVERY;", file));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var administrator = new SqlConnection(connection.ConnectionString);
            await administrator.OpenAsync(CancellationToken.None);
            await connection.CloseAsync();
            await RunAsync(administrator, $"IF DB_ID('{options.Database}') IS NOT NULL DROP DATABASE [{options.Database}]; IF SUSER_ID('{installer}') IS NOT NULL DROP LOGIN [{installer}]; IF SUSER_ID('{member}') IS NOT NULL DROP LOGIN [{member}];");
            foreach (var login in new[] { Web, Jobs }.Except(before, StringComparer.OrdinalIgnoreCase))
            {
                await RunAsync(administrator, $"IF SUSER_ID('{login}') IS NOT NULL DROP LOGIN [{login}];");
            }

            if (file.Length > 0)
            {
                File.Delete(file); // The instance of the tests is on this machine.
            }
        }
    }

    [Fact]
    [Trait("Req", "FR-071")]
    public async Task A_copy_that_cannot_be_put_back_says_why_also_when_the_database_does_not_open_again()
    {
        var name = TestDatabase.NewName();
        var context = new SetupContext(new SetupAnswers
        {
            SiteHost = "",
            CertificateThumbprint = "",
            WebAccount = "",
            JobsAccount = "",
            AdministratorsGroup = "",
            SqlServer = new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString).DataSource,
            Database = name,
            AllowUntrustedSqlCertificate = true,
        }, Payload.Named("0"));
        await Installation.ExecuteAsync("master", $"CREATE DATABASE [{name}];");
        var data = await Installation.SqlAsync<string>("master", $"SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID(N'{name}') AND type = 0");
        try
        {
            var database = InstallationDatabase.Chosen(context);
            var copy = await database.BackupAsync(null, Token);
            var error = await Assert.ThrowsAsync<SqlException>(() => database.RestoreAsync(copy, () =>
            {
                File.Delete(copy);
                File.Move(data, data + ".x"); // The disk, for example, is no longer there.
            }, Token));
            Assert.Contains(Path.GetFileName(copy), error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Move(data + ".x", data);
            await Installation.ExecuteAsync("master", $"ALTER DATABASE [{name}] SET ONLINE; DROP DATABASE [{name}];");
        }
    }

    private static async Task<IReadOnlyList<string>> LoginsAsync(SqlConnection connection) =>
        (await ScalarAsync<string>(connection, "SELECT STRING_AGG(CAST(name AS nvarchar(max)), '|') FROM sys.server_principals")).Split('|');

    private static async Task RunAsync(SqlConnection connection, string text, params object[] values)
    {
        await using var command = Command(connection, text, values);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private static async Task<T> ScalarAsync<T>(SqlConnection connection, string text)
    {
        await using var command = Command(connection, text, []);
        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    private static SqlCommand Command(SqlConnection connection, string text, object[] values)
    {
#pragma warning disable CA2100 // Only names made by this test.
        var command = new SqlCommand(text, connection) { CommandTimeout = 120 };
#pragma warning restore CA2100
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters.AddWithValue($"@p{i}", values[i]);
        }

        return command;
    }
}
