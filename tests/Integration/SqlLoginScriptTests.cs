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
    private static readonly string Master = new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString;
    private readonly SqlConnection _connection = new(Master);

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

        // Those made by Setup are not locked by wrong attempts: anybody could stop the site. Those of a person follow the rules.
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM sys.sql_logins WHERE name IN (N'{_options.WebLogin}', N'{_options.JobsLogin}') AND is_policy_checked = 1"));
        await RunAsync($"ALTER LOGIN [{_options.WebLogin}] WITH CHECK_POLICY = ON;");
        await InstallationScript.RunAsync(_connection, InstallationScript.LoginsScript(_options.WebLogin, _options.JobsLogin, LoginPasswords.Changed), Token, ("aA1-ultima", "aA1-ultima-ancora"));
        Assert.True(await IsPasswordAsync(_options.WebLogin, "aA1-ultima") && await IsPasswordAsync(_options.JobsLogin, "aA1-ultima-ancora"));
        Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*) FROM sys.sql_logins WHERE name = N'{_options.WebLogin}' AND is_policy_checked = 1"));

        // A copy brought from another instance: the user is there, and belongs to a login of that one.
        await RunAsync($"DROP LOGIN [{_options.WebLogin}];");
        await BuildAndRunAsync(_options with { Existing = true }, ("aA1-nuova", "aA1-x"));
        Assert.Equal(2, await ScalarAsync(
            $"SELECT COUNT(*) FROM [{_options.Database}].sys.database_principals u JOIN sys.server_principals l ON l.sid = u.sid AND l.name = u.name WHERE u.name IN (N'{_options.WebLogin}', N'{_options.JobsLogin}')"));
    }

    [Fact]
    public async Task Nobody_can_lock_the_logins_made_by_setup_with_wrong_attempts()
    {
        var script = InstallationScript.LoginsScript(_options.WebLogin, _options.JobsLogin, LoginPasswords.Replaced);
        for (var run = 0; run < 2; run++) // Just made, and with a new password.
        {
            await InstallationScript.RunAsync(_connection, script, Token, ("aA1-prima-di-setup", "aA1-seconda-di-setup"));
            Assert.Equal(2, await ScalarAsync($"SELECT COUNT(*) FROM sys.sql_logins WHERE name IN (N'{_options.WebLogin}', N'{_options.JobsLogin}') AND is_policy_checked = 0 AND is_expiration_checked = 0"));
        }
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
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM sys.databases WHERE name = N'{_options.Database}'"));
    }

    [Fact]
    public async Task Only_the_logins_with_the_rights_they_need_are_accepted()
    {
        await BuildAndRunAsync(_options, ("aA1-sito", "aA1-processi"));
        Assert.Equal((null, null), (await ExcessAsync(_options.WebLogin, SqlAccount.Web), await ExcessAsync(_options.JobsLogin, SqlAccount.Jobs)));
        // Each account has its own role, and would do harm with the one of the other.
        Assert.Equal("ruolo ti_web", await ExcessAsync(_options.WebLogin, SqlAccount.Jobs));
        var (login, database) = (_options.WebLogin, _options.Database);
        var wrong = new List<string>();
        foreach (var (give, take) in new[]
        {
            Role("db_owner"), Role("db_ddladmin"), Role("db_securityadmin"), Role("db_accessadmin"), Role("db_backupoperator"), Role("db_datareader"), Role("db_datawriter"), Role("ti_jobs"), Role("ti_setup"),
            Right($"CONTROL ON DATABASE::[{database}]"), Right($"TAKE OWNERSHIP ON DATABASE::[{database}]"), Right($"BACKUP DATABASE ON DATABASE::[{database}]"), Right("CONTROL ON audit.Entry"),
            Right("ALTER ON app.Calibration"), Right("TAKE OWNERSHIP ON app.Calibration"), Right("ALTER ON ROLE::ti_setup"), Right("CONTROL ON ROLE::ti_jobs"), Right("ALTER ON SCHEMA::app"),
            Right($"IMPERSONATE ON USER::[{_options.JobsLogin}]"), Right("EXECUTE ON SCHEMA::app"), Right("SELECT ON app.Calibration"),
            ("ALTER AUTHORIZATION ON SCHEMA::ops TO [LOGIN]", "ALTER AUTHORIZATION ON SCHEMA::ops TO dbo"),
            // To its role, and to everybody: the login itself has nothing.
            ("GRANT ALTER ON SCHEMA::app TO ti_web", "REVOKE ALTER ON SCHEMA::app FROM ti_web"), ("GRANT ALTER ANY USER TO public", "REVOKE ALTER ANY USER FROM public"),
            // Outside the role that forbids it, a right given one by one is enough.
            ("ALTER ROLE ti_web DROP MEMBER [LOGIN]; GRANT UPDATE ON app.Calibration TO [LOGIN]", "ALTER ROLE ti_web ADD MEMBER [LOGIN]; REVOKE UPDATE ON app.Calibration FROM [LOGIN]"),
        })
        {
            await TryAsync($"USE [{database}]; {give}; USE master;", $"USE [{database}]; {take}; USE master;");
        }

        await using var platform = new SqlCommand("SELECT host_platform FROM sys.dm_os_host_info", _connection);
        string[] onlyOnWindows = (string)(await platform.ExecuteScalarAsync(Token))! == "Windows" ? ["bulkadmin"] : [];
        foreach (var (give, take) in ((string, string)[])
        [
            .. onlyOnWindows.Select(ServerRole),
            ServerRole("sysadmin"), ServerRole("dbcreator"), ServerRole("serveradmin"), ServerRole("securityadmin"), ServerRole("processadmin"),
            Right("CONTROL SERVER"), Right("ALTER ANY LOGIN"), Right("ALTER ANY SERVER ROLE"), Right("IMPERSONATE ANY LOGIN"), Right("ALTER ANY CONNECTION"), Right("VIEW SERVER STATE"),
            Right($"IMPERSONATE ON LOGIN::[{_options.JobsLogin}]"), Right($"CONTROL ON LOGIN::[{_options.JobsLogin}]"), Right($"ALTER ON LOGIN::[{_options.JobsLogin}]"),
        ])
        {
            await TryAsync(give, take);
        }

        // Everybody may have been allowed to look at more: it says nothing about this login.
        await RunAsync("GRANT VIEW ANY DEFINITION TO public;");
        try
        {
            Assert.Null(await ExcessAsync(login, SqlAccount.Web));
        }
        finally
        {
            await RunAsync("REVOKE VIEW ANY DEFINITION FROM public;");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));

        // The owner of the database is in no role.
        await RunAsync($"USE [{database}]; DROP USER [{login}]; ALTER AUTHORIZATION ON DATABASE::[{database}] TO [{login}]; USE master;");
        Assert.Contains("proprietario del database", await ExcessAsync(login, SqlAccount.Web), StringComparison.Ordinal);
        await RunAsync($"DECLARE @me sysname = SUSER_SNAME(), @back nvarchar(max); SET @back = N'ALTER AUTHORIZATION ON DATABASE::[{database}] TO ' + QUOTENAME(@me); EXEC (@back);");

        static (string, string) Role(string name) => ($"ALTER ROLE {name} ADD MEMBER [LOGIN]", $"ALTER ROLE {name} DROP MEMBER [LOGIN]");
        static (string, string) ServerRole(string name) => ($"ALTER SERVER ROLE {name} ADD MEMBER [LOGIN]", $"ALTER SERVER ROLE {name} DROP MEMBER [LOGIN]");
        static (string, string) Right(string right) => ($"GRANT {right} TO [LOGIN]", $"REVOKE {right} FROM [LOGIN]");

        async Task TryAsync(string give, string take)
        {
            await RunAsync(give.Replace("[LOGIN]", $"[{login}]", StringComparison.Ordinal));
            if (await ExcessAsync(login, SqlAccount.Web) is null)
            {
                wrong.Add($"not noticed: {give}");
            }

            await RunAsync(take.Replace("[LOGIN]", $"[{login}]", StringComparison.Ordinal));
            if (await ExcessAsync(login, SqlAccount.Web) is { } left)
            {
                wrong.Add($"left after {take}: {left}");
            }
        }
    }

    [Fact]
    public async Task The_check_is_repeated_when_the_instance_sacrifices_it()
    {
        var table = $"##{TestDatabase.NewName()}";
        await RunAsync($"CREATE TABLE [{table}] (id int PRIMARY KEY, n int); INSERT INTO [{table}] VALUES (1, 0), (2, 0);");
        var attempts = 0;
        Assert.Equal(2, await SqlSignIn.AgainAfterDeadlockAsync(async () =>
        {
            if (++attempts == 1)
            {
                await using var other = new SqlConnection(Master); // An open connection no longer tells its password.
                await other.OpenAsync(Token);
                await using var first = new SqlCommand($"SET DEADLOCK_PRIORITY HIGH; BEGIN TRANSACTION; UPDATE [{table}] SET n = 1 WHERE id = 2;", other);
                await first.ExecuteNonQueryAsync(Token);
                await RunAsync($"SET DEADLOCK_PRIORITY LOW; BEGIN TRANSACTION; UPDATE [{table}] SET n = 1 WHERE id = 1;");
                await using var second = new SqlCommand($"UPDATE [{table}] SET n = 1 WHERE id = 1; COMMIT;", other);
                var waiting = second.ExecuteNonQueryAsync(Token);
                try
                {
                    await RunAsync($"UPDATE [{table}] SET n = 1 WHERE id = 2;");
                }
                finally
                {
                    await waiting;
                }
            }

            return attempts;
        }));
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    public async Task What_the_instance_can_record_does_not_contain_the_passwords()
    {
        // Only of this connection: what the other tests do in the meantime would push it out of the memory of the session.
        var session = TestDatabase.NewName();
        await RunAsync(
            $"""
            CREATE EVENT SESSION [{session}] ON SERVER ADD EVENT sqlserver.rpc_starting(SET collect_statement=(1) WHERE sqlserver.session_id = {_connection.ServerProcessId}), ADD EVENT sqlserver.rpc_completed(SET collect_statement=(1) WHERE sqlserver.session_id = {_connection.ServerProcessId}), ADD EVENT sqlserver.sql_batch_starting(SET collect_batch_text=(1) WHERE sqlserver.session_id = {_connection.ServerProcessId}),
                ADD EVENT sqlserver.sql_batch_completed(SET collect_batch_text=(1) WHERE sqlserver.session_id = {_connection.ServerProcessId}), ADD EVENT sqlserver.sql_statement_starting(SET collect_statement=(1) WHERE sqlserver.session_id = {_connection.ServerProcessId}), ADD EVENT sqlserver.sp_statement_starting(SET collect_statement=(1) WHERE sqlserver.session_id = {_connection.ServerProcessId})
                ADD TARGET package0.ring_buffer(SET max_memory=(8192)) WITH (MAX_DISPATCH_LATENCY=1 SECONDS);
            ALTER EVENT SESSION [{session}] ON SERVER STATE = START;
            """);
        try
        {
            await InstallationScript.RunAsync(_connection, InstallationScript.LoginsScript(_options.WebLogin, _options.JobsLogin, LoginPasswords.Given), Token, ("aA1-segretissima-uno", "aA1-segretissima-due"));
            await InstallationScript.RunAsync(_connection, InstallationScript.LoginsScript(_options.WebLogin, _options.JobsLogin, LoginPasswords.Replaced), Token, ("aA1-segretissima-tre", "aA1-segretissima-quattro"));
            await RunAsync("SELECT 'testimone-della-prova';");
            await Task.Delay(TimeSpan.FromSeconds(3), Token);
            await using var command = new SqlCommand($"SELECT CAST(t.target_data AS nvarchar(max)) FROM sys.dm_xe_sessions s JOIN sys.dm_xe_session_targets t ON t.event_session_address = s.address WHERE s.name = N'{session}'", _connection);
            var recorded = (string)(await command.ExecuteScalarAsync(Token))!;
            Assert.Contains("testimone-della-prova", recorded, StringComparison.Ordinal);
            Assert.DoesNotContain("segretissima", recorded, StringComparison.Ordinal);
        }
        finally
        {
            await RunAsync($"DROP EVENT SESSION [{session}] ON SERVER;");
        }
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

    private async Task<string?> ExcessAsync(string login, SqlAccount account)
    {
        await RunAsync($"EXECUTE AS LOGIN = N'{login}';");
        try
        {
            await RunAsync($"USE [{_options.Database}];");
            return await SqlSignIn.ExcessOfAsync(_connection, account, 60, Token);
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
