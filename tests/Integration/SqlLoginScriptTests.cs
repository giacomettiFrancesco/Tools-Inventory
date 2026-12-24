using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>
/// The script of the installation with logins of SQL Server. Nobody signs in with them here: their rights are read by
/// impersonating them, so these tests also work on an instance that accepts only Windows accounts.
/// </summary>
[Trait("Req", "SEC-11")]
public sealed partial class SqlLoginScriptTests : IAsyncLifetime
{
    private readonly InstallationScriptOptions _options = new(
        TestDatabase.NewName(), $"{TestDatabase.NewName()}_web", $"{TestDatabase.NewName()}_jobs", Guid.NewGuid(), "SRV", IsTestCopy: true, Passwords: LoginPasswords.Given);
    private readonly SqlConnection _connection = new(new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _connection.OpenAsync(Token);

    public async ValueTask DisposeAsync()
    {
        await _connection.CloseAsync(); // Whatever a test has left in the session.
        await _connection.OpenAsync(CancellationToken.None);
        await RunAsync(
            $"""
            IF DB_ID(N'{_options.Database}') IS NOT NULL BEGIN ALTER DATABASE [{_options.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_options.Database}]; END;
            IF SUSER_ID(N'{_options.WebLogin}') IS NOT NULL DROP LOGIN [{_options.WebLogin}];
            IF SUSER_ID(N'{_options.JobsLogin}') IS NOT NULL DROP LOGIN [{_options.JobsLogin}];
            """);
        await _connection.DisposeAsync();
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task The_passwords_given_beside_the_script_are_the_ones_set()
    {
        await BuildAndRunAsync(_options, ("aA1-l'apostrofo", "aA1-processi"));
        Assert.True(await IsPasswordAsync(_options.WebLogin, "aA1-l'apostrofo") && await IsPasswordAsync(_options.JobsLogin, "aA1-processi"));

        // The logins of the administrator of SQL Server keep their own. Those of Setup get the new one.
        await BuildAndRunAsync(_options, ("aA1-altra", "aA1-altra-ancora"));
        Assert.True(await IsPasswordAsync(_options.WebLogin, "aA1-l'apostrofo"));
        await BuildAndRunAsync(_options with { Passwords = LoginPasswords.Replaced }, ("aA1-altra", "aA1-altra-ancora"));
        Assert.True(await IsPasswordAsync(_options.WebLogin, "aA1-altra") && await IsPasswordAsync(_options.JobsLogin, "aA1-altra-ancora"));

        // A copy brought from another instance: the user is there, and belongs to a login of that one.
        await RunAsync($"DROP LOGIN [{_options.WebLogin}];");
        await BuildAndRunAsync(_options with { Existing = true }, ("aA1-nuova", "aA1-x"));
        Assert.Equal(2, await ScalarAsync(
            $"SELECT COUNT(*) FROM [{_options.Database}].sys.database_principals u JOIN sys.server_principals l ON l.sid = u.sid AND l.name = u.name WHERE u.name IN (N'{_options.WebLogin}', N'{_options.JobsLogin}')"));
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task A_script_without_its_passwords_creates_nothing_even_in_a_tool_that_goes_on()
    {
        foreach (var batch in Batches().Split(InstallationScript.Build(_options with { Passwords = LoginPasswords.Written })).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await Record.ExceptionAsync(() => RunAsync(batch));
        }

        await _connection.CloseAsync();
        await _connection.OpenAsync(Token);
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM sys.sql_logins WHERE name IN (N'{_options.WebLogin}', N'{_options.JobsLogin}')"));
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM [{_options.Database}].sys.tables"));
    }

    [Fact]
    public async Task Only_the_logins_with_the_rights_they_need_are_accepted()
    {
        await BuildAndRunAsync(_options, ("aA1-sito", "aA1-processi"));
        Assert.Equal((0, 0), (await TooPowerfulAsync(_options.WebLogin), await TooPowerfulAsync(_options.JobsLogin)));
        var (login, database) = (_options.WebLogin, _options.Database);
        foreach (var (give, take) in new[]
        {
            ($"ALTER ROLE db_owner ADD MEMBER [{login}]", $"ALTER ROLE db_owner DROP MEMBER [{login}]"),
            ($"ALTER ROLE db_ddladmin ADD MEMBER [{login}]", $"ALTER ROLE db_ddladmin DROP MEMBER [{login}]"),
            ($"ALTER ROLE db_securityadmin ADD MEMBER [{login}]", $"ALTER ROLE db_securityadmin DROP MEMBER [{login}]"),
            ($"ALTER ROLE db_accessadmin ADD MEMBER [{login}]", $"ALTER ROLE db_accessadmin DROP MEMBER [{login}]"),
            ($"GRANT CONTROL ON DATABASE::[{database}] TO [{login}]", $"REVOKE CONTROL ON DATABASE::[{database}] FROM [{login}]"),
            ($"GRANT CONTROL ON audit.Entry TO [{login}]", $"REVOKE CONTROL ON audit.Entry FROM [{login}]"),
            // Outside the role that forbids it, a right given one by one is enough.
            ($"ALTER ROLE ti_web DROP MEMBER [{login}]; GRANT UPDATE ON app.Calibration TO [{login}]", $"ALTER ROLE ti_web ADD MEMBER [{login}]; REVOKE UPDATE ON app.Calibration FROM [{login}]"),
        })
        {
            await RunAsync($"USE [{database}]; {give}; USE master;");
            Assert.True(await TooPowerfulAsync(login) == 1, give);
            await RunAsync($"USE [{database}]; {take}; USE master;");
            Assert.True(await TooPowerfulAsync(login) == 0, take);
        }

        foreach (var (give, take) in new[]
        {
            ($"ALTER SERVER ROLE sysadmin ADD MEMBER [{login}]", $"ALTER SERVER ROLE sysadmin DROP MEMBER [{login}]"),
            ($"ALTER SERVER ROLE dbcreator ADD MEMBER [{login}]", $"ALTER SERVER ROLE dbcreator DROP MEMBER [{login}]"),
            ($"GRANT ALTER ANY LOGIN TO [{login}]", $"REVOKE ALTER ANY LOGIN FROM [{login}]"),
        })
        {
            await RunAsync(give);
            Assert.True(await TooPowerfulAsync(login) == 1, give);
            await RunAsync(take);
            Assert.True(await TooPowerfulAsync(login) == 0, take);
        }

        // The owner of the database is in no role.
        await RunAsync($"USE [{database}]; DROP USER [{login}]; ALTER AUTHORIZATION ON DATABASE::[{database}] TO [{login}]; USE master;");
        Assert.Equal(1, await TooPowerfulAsync(login));
        await RunAsync($"DECLARE @me sysname = SUSER_SNAME(), @back nvarchar(max); SET @back = N'ALTER AUTHORIZATION ON DATABASE::[{database}] TO ' + QUOTENAME(@me); EXEC (@back);");
    }

    [Fact]
    [Trait("Req", "SEC-12")]
    public async Task Where_passwords_are_accepted_the_connection_of_the_product_signs_in()
    {
        Assert.SkipUnless(await ScalarAsync("SELECT 1 - CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int)") == 1, "The instance accepts only Windows accounts.");
        await BuildAndRunAsync(_options, ("aA1-sito", "aA1-processi"));
        var target = new SqlTarget(_connection.DataSource, _options.Database);
        await using var connection = new SqlConnection(InstallationFiles.ConnectionString(target, true, new SqlLogin(_options.WebLogin, "aA1-sito")) + ";Pooling=false");
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand("SELECT CAST(CONNECTIONPROPERTY('auth_scheme') AS nvarchar(40))", connection);
        Assert.Equal(SqlSignIn.Password, await command.ExecuteScalarAsync(Token));
        Assert.DoesNotContain("aA1-sito", connection.ConnectionString, StringComparison.Ordinal); // Once open it is no longer there.

        await using var wrong = new SqlConnection(InstallationFiles.ConnectionString(target, true, new SqlLogin(_options.WebLogin, "aA1-sbagliata")) + ";Pooling=false");
        var refused = await Assert.ThrowsAsync<SqlException>(() => wrong.OpenAsync(Token));
        Assert.NotNull(SqlSignIn.Explain(refused.Number));
        Assert.DoesNotContain("aA1-sbagliata", refused.ToString(), StringComparison.Ordinal);
    }

    private Task BuildAndRunAsync(InstallationScriptOptions options, (string, string) passwords) =>
        InstallationScript.RunAsync(_connection, InstallationScript.Build(options) + "USE master;", Token, passwords);

    private async Task<bool> IsPasswordAsync(string login, string password)
    {
        await using var command = new SqlCommand("SELECT PWDCOMPARE(@password, password_hash) FROM sys.sql_logins WHERE name = @login", _connection);
        command.Parameters.AddWithValue("@password", password);
        command.Parameters.AddWithValue("@login", login);
        return (int)(await command.ExecuteScalarAsync(Token))! == 1;
    }

    private async Task<int> TooPowerfulAsync(string login)
    {
        await RunAsync($"EXECUTE AS LOGIN = N'{login}';");
        try
        {
            await RunAsync($"USE [{_options.Database}];");
            return await ScalarAsync(SqlSignIn.TooPowerfulQuery);
        }
        finally
        {
            await RunAsync("USE master; REVERT;");
        }
    }

    private async Task RunAsync(string statement)
    {
#pragma warning disable CA2100 // Names generated by these tests.
        await using var command = new SqlCommand(statement, _connection) { CommandTimeout = 120 };
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private async Task<int> ScalarAsync(string query)
    {
#pragma warning disable CA2100 // Names generated by these tests.
        await using var command = new SqlCommand(query, _connection);
#pragma warning restore CA2100
        return (int)(await command.ExecuteScalarAsync(Token))!;
    }

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();
}
