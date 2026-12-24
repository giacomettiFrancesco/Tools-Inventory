using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using ToolsInventory.Application.Administration;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;
using ToolsInventory.Setup.Wizard;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>Signing in to SQL Server with a login and a password: the rules that need neither SQL Server nor IIS.</summary>
public sealed class SqlLoginRulesTests : IDisposable
{
    private static readonly SetupAnswers Windows = new()
    {
        SiteHost = "strumenti.example.invalid",
        CertificateThumbprint = new string('A', 40),
        WebAccount = @"EXAMPLE\web$",
        JobsAccount = @"EXAMPLE\jobs$",
        AdministratorsGroup = @"EXAMPLE\Amministratori TI",
        SqlServer = "sql01.example.invalid,1433",
    };

    private static readonly SetupAnswers Sql = Windows with { UseSqlLogins = true, SqlSetupLogin = "installatore" };
    private readonly string _folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-12")]
    public void Each_wrong_choice_is_refused_with_its_reason()
    {
        Assert.Empty(Sql.Problems());
        Assert.Empty((Sql with { SqlWebLogin = "ti_sito", SqlJobsLogin = "ti_processi" }).Problems());
        foreach (var (wrong, field) in new[]
        {
            (Sql with { SqlWebLogin = "ti_sito" }, "sqlWebLogin"), (Sql with { SqlWebLogin = "a", SqlJobsLogin = "A" }, "sqlWebLogin"),
            (Sql with { SqlWebLogin = "installatore", SqlJobsLogin = "b" }, "sqlWebLogin"), (Sql with { SqlWebLogin = "SA", SqlJobsLogin = "b" }, "sqlWebLogin"),
            (Sql with { SqlWebLogin = "a]; DROP", SqlJobsLogin = "b" }, "sqlWebLogin"), (Sql with { UseSqlLogins = false, SqlWebLogin = "a", SqlJobsLogin = "b" }, "sqlWebLogin"),
            (Windows with { SqlSetupLogin = @"EXAMPLE\persona" }, "sqlSetupLogin"),
            // Whoever is in the middle would read the password.
            (Sql with { AllowUntrustedSqlCertificate = true }, "allowUntrustedSqlCertificate"),
            (Windows with { SqlSetupLogin = "installatore", AllowUntrustedSqlCertificate = true }, "allowUntrustedSqlCertificate"),
        })
        {
            Assert.StartsWith(field, Assert.Single(wrong.Problems()), StringComparison.Ordinal);
        }

        Assert.Empty((Windows with { AllowUntrustedSqlCertificate = true }).Problems());
        Assert.Empty((Sql with { AllowUntrustedSqlCertificate = true, TestEnvironment = true }).Problems());
    }

    [Fact]
    [Trait("Req", "SEC-12")]
    public async Task A_password_is_not_sent_to_look_for_an_installation_without_a_verified_certificate()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var fields = new JsonObject
        {
            ["sqlServer"] = $"localhost,{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}",
            ["sqlSetupLogin"] = "installatore",
            ["allowUntrustedSqlCertificate"] = true,
        };
        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => SetupRequest.OfDatabaseAsync(fields, TestContext.Current.CancellationToken, new SqlPasswords { Setup = "x" }));
        Assert.Contains("allowUntrustedSqlCertificate", refused.Message, StringComparison.Ordinal);
        Assert.False(listener.Pending());
    }

    [Fact]
    [Trait("Req", "FR-071")]
    public void An_installation_made_before_this_choice_goes_on_with_windows_accounts()
    {
        // As written by 0.9.0 and by every version until this choice.
        var files = new InstallationFiles(_folder);
        File.WriteAllText(files.HostFile,
            """
            { "installationId": "7a4e0a56-7c3b-4b5e-9a55-0a9b6b1d1c11", "activationEpoch": 1, "administratorsGroupSid": "S-1-5-32-544", "siteHost": "strumenti.example.invalid",
              "eventSource": "ToolsInventory", "certificateThumbprint": "A", "sqlServer": "sql01.example.invalid,1433", "allowedDnsSuffixes": ["example.invalid"], "allowedSqlPorts": [1433],
              "trustSqlCertificate": false, "httpsPort": 443, "allowedMailPorts": [25], "allowUnencryptedMail": false, "secretsGroupSid": null, "testEnvironment": false }
            """);
        var host = files.ReadHost();
        Assert.Null(host.SqlLogins);
        var connection = new SqlConnectionStringBuilder(files.ConnectionString(new SqlTarget("sql01.example.invalid,1433", "X"), host, SqlAccount.Web));
        Assert.Equal((true, "", ""), (connection.IntegratedSecurity, connection.UserID, connection.Password));
        Assert.Equal(SqlSignIn.Kerberos, SqlSignIn.Expected(host));

        // And with Windows accounts nothing new is written: the version before can still read it after a return.
        files.Write(host);
        Assert.DoesNotContain("sqlLogins", File.ReadAllText(files.HostFile), StringComparison.OrdinalIgnoreCase);
        foreach (var name in new[] { "useSqlLogins", "sqlWebLogin", "sqlJobsLogin", "sqlSetupLogin" })
        {
            Assert.DoesNotContain(name, Windows.ToJson(), StringComparison.OrdinalIgnoreCase);
        }

        // What one of the two leaves out is still a difference, from both sides.
        Assert.Equal(["useSqlLogins", "sqlSetupLogin"], Windows.DifferencesFrom(Sql));
        Assert.Equal(["useSqlLogins", "sqlSetupLogin"], Sql.DifferencesFrom(Windows));
    }

    [Fact]
    [Trait("Req", "SEC-16")]
    [Trait("Req", "SEC-11")]
    public void A_password_belongs_to_one_server_and_to_this_computer()
    {
        var files = new InstallationFiles(_folder);
        Directory.CreateDirectory(files.SqlDirectory);
        var file = files.PasswordOf(SqlAccount.Web);
        file.Write(new Dictionary<string, string> { ["sql01.example.invalid,1433"] = "Segreta-1" });
        var host = ConnectionHost();

        Assert.Equal("Segreta-1", Connection("SQL01.example.invalid,1433").Password);
        Assert.Equal(("ti_sito", false, false), (Connection("sql01.example.invalid,1433").UserID, Connection("sql01.example.invalid,1433").IntegratedSecurity, Connection("sql01.example.invalid,1433").PersistSecurityInfo));
        Assert.Equal("", Connection("sql02.example.invalid,1433").Password);
        Assert.Null(files.PasswordOf(SqlAccount.Jobs).Read("sql01.example.invalid,1433"));

        // Another server of the domain, allowed with Windows accounts, is not when there is a password to lose.
        Assert.True(ConnectionManager.IsAllowed("sql02.example.invalid", host with { SqlLogins = null }));
        Assert.False(ConnectionManager.IsAllowed("sql02.example.invalid", host));
        Assert.True(ConnectionManager.IsAllowed("sql01.example.invalid,1433", host));

        var bytes = File.ReadAllBytes(file.Path);
        Assert.DoesNotContain("Segreta", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        bytes[^1] ^= 1; // As from another computer: Windows cannot open it.
        File.WriteAllBytes(file.Path, bytes);
        Assert.Null(file.Read("sql01.example.invalid,1433"));
        Assert.Equal("", Connection("sql01.example.invalid,1433").Password); // The site starts all the same, and its panel says why it does not work.

        SqlConnectionStringBuilder Connection(string server) => new(files.ConnectionString(new SqlTarget(server, "X"), host, SqlAccount.Web));
    }

    [Fact]
    [Trait("Req", "SEC-16")]
    public void With_a_password_setup_only_goes_to_the_server_chosen_with_it()
    {
        // The site can write the file with the connection: whoever has taken the site would choose who receives the password.
        var context = new SetupContext(Windows with { DataDirectory = _folder, SqlSetupLogin = "installatore" }, Payload.Named("0")) { Passwords = new SqlPasswords { Setup = "x" } };
        Directory.CreateDirectory(context.Files.ConnectionDirectory);
        context.Files.Write(ConnectionHost() with { SqlLogins = null });
        var withWindows = new SetupContext(Windows with { DataDirectory = _folder }, Payload.Named("0"));

        Use("sql01.example.invalid,1433");
        Assert.Equal("sql01.example.invalid,1433", InstallationDatabase.InUse(context).Target.Server);
        Use("sql02.example.invalid"); // The panel may choose it, and a Windows account gives nothing away.
        Assert.Equal("sql02.example.invalid", InstallationDatabase.InUse(withWindows).Target.Server);
        Assert.Contains("account di Windows", Assert.Throws<InvalidOperationException>(() => InstallationDatabase.InUse(context)).Message, StringComparison.Ordinal);
        Use("altrove.invalid");
        Assert.All([context, withWindows], c => Assert.Contains("non lo ha contattato", Assert.Throws<InvalidOperationException>(() => InstallationDatabase.InUse(c)).Message, StringComparison.Ordinal));

        void Use(string server) => context.Files.Write(new ConnectionSettings(new SqlTarget(server, "X"), null, ConnectionState.Confirmed));
    }

    [Fact]
    [Trait("Req", "FR-071")]
    public void The_logins_keep_their_names_when_the_computer_changes_its_own()
    {
        var context = new SetupContext(Sql with { DataDirectory = _folder }, Payload.Named("0"));
        Assert.Equal($"ToolsInventory_{Environment.MachineName}_web", context.WebSqlLogin);
        context.Files.Write(ConnectionHost() with { SqlLogins = new SqlLoginNames("ToolsInventory_PRIMA_web", "ToolsInventory_PRIMA_jobs") });
        Assert.Equal(("ToolsInventory_PRIMA_web", "ToolsInventory_PRIMA_jobs"), (context.WebSqlLogin, context.JobsSqlLogin));
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    public void Passwords_come_from_the_environment_and_are_not_left_there()
    {
        try
        {
            Environment.SetEnvironmentVariable(SqlPasswords.SetupVariable, "uno");
            Environment.SetEnvironmentVariable(SqlPasswords.WebVariable, "due");
            Assert.Throws<InvalidDataException>(SqlPasswords.FromEnvironment); // Only one of the two.
            Assert.Null(Environment.GetEnvironmentVariable(SqlPasswords.WebVariable));

            Environment.SetEnvironmentVariable(SqlPasswords.SetupVariable, "uno");
            Environment.SetEnvironmentVariable(SqlPasswords.WebVariable, "due");
            Environment.SetEnvironmentVariable(SqlPasswords.JobsVariable, "tre");
            var passwords = SqlPasswords.FromEnvironment();
            Assert.Equal(("uno", ("due", "tre")), (passwords.Setup, passwords.Application!.Value));
            Assert.All([SqlPasswords.SetupVariable, SqlPasswords.WebVariable, SqlPasswords.JobsVariable], name => Assert.Null(Environment.GetEnvironmentVariable(name)));
            Assert.DoesNotContain("uno", $"{passwords} {new SqlLogin("installatore", "uno")}", StringComparison.Ordinal);
        }
        finally
        {
            foreach (var name in new[] { SqlPasswords.SetupVariable, SqlPasswords.WebVariable, SqlPasswords.JobsVariable })
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    public void Only_the_passwords_that_a_command_needs_are_asked()
    {
        var given = Sql with { SqlWebLogin = "ti_sito", SqlJobsLogin = "ti_processi" };
        Assert.Empty(Asked("install", Windows));
        Assert.Equal(["installatore"], Asked("install", Sql));
        Assert.Equal(["installatore", "ti_sito", "ti_processi"], Asked("install", given));
        Assert.Equal(["installatore"], Asked("update", given));
        Assert.Equal(["installatore"], Asked("sql-passwords", given)); // It makes new ones, whoever has made the logins.
        Assert.Empty(Asked("uninstall", given));
        Assert.False(new SqlPasswords().Complete("update", Sql, (_, _) => null));

        static List<string> Asked(string command, SetupAnswers answers)
        {
            var asked = new List<string>();
            Assert.True(new SqlPasswords().Complete(command, answers, (login, _) =>
            {
                asked.Add(login);
                return "x";
            }));
            return asked;
        }
    }

    [Fact]
    [Trait("Req", "SEC-18")]
    [Trait("Req", "SEC-11")]
    public void A_script_never_contains_a_password()
    {
        var options = new InstallationScriptOptions("Strumenti", "ti_sito", "ti_processi", Guid.NewGuid(), "SRV", false, SetupLogin: "installatore");
        var written = InstallationScript.Build(options with { Passwords = LoginPasswords.Written });
        Assert.Contains("Scrivi qui due password", written, StringComparison.Ordinal);
        Assert.Contains("DECLARE @webPassword nvarchar(128) = N'', @jobsPassword nvarchar(128) = N'';", written, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM WINDOWS", written, StringComparison.Ordinal);
        Assert.True(written.IndexOf("@webPassword", StringComparison.Ordinal) < written.IndexOf("CREATE DATABASE", StringComparison.Ordinal)); // Without passwords not even an empty database.
        Assert.DoesNotContain("@webPassword", InstallationScript.Build(options with { Passwords = LoginPasswords.Replaced }), StringComparison.Ordinal);
        Assert.DoesNotContain("Password", InstallationScript.Build(options), StringComparison.Ordinal); // An update has nothing to do with them.

        // With Windows accounts the script is the one of always.
        var windows = InstallationScript.Build(options with { WebLogin = @"EXAMPLE\web$", JobsLogin = @"EXAMPLE\jobs$", SetupLogin = null, Passwords = LoginPasswords.Written });
        Assert.DoesNotContain("PASSWORD", windows, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WITH LOGIN", windows, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void The_window_offers_the_choice_and_keeps_the_passwords_out_of_the_answers()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var given = Sql with { SqlWebLogin = "ti_sito", SqlJobsLogin = "ti_processi" };
                using var dialog = new SqlSignInDialog(given, new SqlPasswords { Setup = "uno", Application = ("due", "tre") }, onlySetup: false);
                Assert.Equal(given, dialog.ApplyTo(Windows));
                Assert.Equal(("uno", ("due", "tre")), (dialog.Passwords().Setup, dialog.Passwords().Application!.Value));
                var fields = Descendants(dialog).OfType<TextBox>().ToList();
                Assert.Equal(6, fields.Count);
                Assert.All(fields, f => Assert.True(f.Enabled && f.AccessibleName!.Contains("assword", StringComparison.Ordinal) == f.UseSystemPasswordChar));

                using var untouched = new SqlSignInDialog(Windows, new SqlPasswords(), onlySetup: false);
                Assert.Equal(Windows, untouched.ApplyTo(Windows));
                Assert.All(Descendants(untouched).OfType<TextBox>(), f => Assert.False(f.Enabled));

                // Where the application is installed only who runs Setup, and new passwords, can be written.
                using var installed = new SqlSignInDialog(given, new SqlPasswords(), onlySetup: true);
                Assert.Equal(4, Descendants(installed).OfType<TextBox>().Count(f => f.Enabled));

                using var form = new WizardForm(null);
                form.Fill(given);
                Assert.Equal(given.ToJson(), form.Answers() is var typed ? (typed with { CertificateThumbprint = given.CertificateThumbprint }).ToJson() : "");
            }
#pragma warning disable CA1031 // Carried to the test thread below.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.True(failure is null, failure?.ToString());

        static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
    }

    private static HostSettings ConnectionHost() => new()
    {
        InstallationId = Guid.NewGuid(),
        ActivationEpoch = 1,
        AdministratorsGroupSid = "S-1-5-32-544",
        SiteHost = "strumenti.example.invalid",
        EventSource = "x",
        CertificateThumbprint = "x",
        SqlServer = "sql01.example.invalid,1433",
        AllowedDnsSuffixes = ["example.invalid"],
        AllowedSqlPorts = [1433],
        SqlLogins = new SqlLoginNames("ti_sito", "ti_processi"),
    };
}

/// <summary>
/// An installation whose installer, site and jobs all sign in with a password. The installer may only create databases and logins.
/// It needs an instance that accepts logins of SQL Server.
/// </summary>
public sealed class SqlLoginInstallation : Installation
{
    public static readonly string Installer = $"TI_Test_{Guid.NewGuid():N}";
    internal string InstallerPassword { get; } = SqlPasswords.NewPassword();

    /// <summary>Null when it does. On the CI it always must: a test left out there would be a silent hole.</summary>
    internal static async Task<bool> AcceptsPasswordsAsync()
    {
        var accepts = await SqlAsync<int>("master", "SELECT CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int)") == 0;
        return accepts || (Environment.GetEnvironmentVariable("CI") == "true" ? throw new InvalidOperationException("The instance of the tests must accept logins of SQL Server.") : false);
    }

    internal static Task CreateLoginAsync(string name, string password, string rights = "") => RunWithPasswordAsync(
        $"DECLARE @create nvarchar(max) = N'CREATE LOGIN [{name}] WITH PASSWORD = N''' + REPLACE(@password, N'''', N'''''') + N''', CHECK_POLICY = OFF;'; EXEC (@create); {rights}", password);

    internal static async Task RunWithPasswordAsync(string statement, string password)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // Names generated by these tests.
        await using var command = new SqlCommand(statement, connection);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@password", password);
        await command.ExecuteNonQueryAsync();
    }

    protected override async Task<bool> CanStartAsync()
    {
        if (!await AcceptsPasswordsAsync())
        {
            return false;
        }

        await CreateLoginAsync(Installer, InstallerPassword, $"GRANT CREATE ANY DATABASE TO [{Installer}]; GRANT ALTER ANY LOGIN TO [{Installer}];");
        return true;
    }

    protected override SetupContext Adapt(SetupContext context) => new(context.Answers with { UseSqlLogins = true, SqlSetupLogin = Installer }, context.Payload)
    {
        Passwords = new SqlPasswords { Setup = InstallerPassword },
    };

    protected override async Task CleanAsync()
    {
        foreach (var login in new[] { Context.WebSqlLogin, Context.JobsSqlLogin, Installer })
        {
            await DropLoginAsync(login);
        }
    }

    /// <summary>With the sessions it may still have.</summary>
    internal static Task DropLoginAsync(string login) => ExecuteAsync("master",
        $"""
        DECLARE @kill nvarchar(max) = N'';
        SELECT @kill += N'KILL ' + CAST(session_id AS nvarchar(10)) + N';' FROM sys.dm_exec_sessions WHERE login_name = N'{login}';
        EXEC (@kill);
        IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}];
        """);
}

[Collection("IIS")]
public sealed class SqlLoginTests(SqlLoginInstallation installation) : IClassFixture<SqlLoginInstallation>
{
    private readonly SetupContext _context = installation.Context;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SqlTarget Current => _context.Files.ReadConnection().Current;

    private (string Web, string Jobs) Kept => new DataFolderStep(_context).ReadPasswords(Current.Server)!.Value;

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "FR-075")]
    [Trait("Req", "SEC-11")]
    [Trait("Req", "SEC-18")]
    public async Task Everything_works_with_logins_of_sql_server_and_no_password_is_left_anywhere()
    {
        RequireInstallation();
        var checks = await new Verification(_context).RunAsync(Token);
        Assert.True(checks.All(c => c.Status != CheckStatus.Failed), Verification.Report(checks, DateTimeOffset.Now) + installation.Log);
        Assert.Equal(CheckStatus.Passed, checks.Single(c => c.Id == "sqlsignin").Status);
        Assert.Contains(_context.WebSqlLogin, checks.Single(c => c.Id == "database").Detail, StringComparison.Ordinal);
        Assert.Equal("SQL", await Installation.SqlAsync<string>(Current.Database, "SELECT TOP (1) JSON_VALUE(Counters, '$.signIn') FROM ops.JobRun WHERE Succeeded = 1 AND Command = 'run' ORDER BY Id DESC"));

        // Each account can read its own password and not the other one.
        Assert.Equal([SetupContext.SidOf(_context.WebLogin).Value], ReadersOf(_context.Files.PasswordOf(SqlAccount.Web).Path));
        Assert.Equal([SetupContext.SidOf(_context.JobsLogin).Value], ReadersOf(_context.Files.PasswordOf(SqlAccount.Jobs).Path));
        Assert.Empty(ReadersOf(_context.Files.SqlDirectory));

        string[] secrets = [Kept.Web, Kept.Jobs, installation.InstallerPassword];
        Assert.Equal(3, secrets.Distinct().Count());
        var places = new Dictionary<string, string> { ["log"] = installation.Log.ToString(), ["report"] = Verification.Report(checks, DateTimeOffset.Now) };
        foreach (var file in Directory.EnumerateFiles(installation.Work, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".dll", StringComparison.Ordinal)))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var content = new MemoryStream();
            await stream.CopyToAsync(content, Token);
            places[file] = Encoding.UTF8.GetString(content.ToArray()) + Encoding.Unicode.GetString(content.ToArray());
        }

        places["answers in the database"] = await Installation.SqlAsync<string>(Current.Database, "SELECT ServerSettings FROM ops.Installation");
        using (var events = new EventLog("Application"))
        {
            places["events"] = string.Join('\n', events.Entries.Cast<EventLogEntry>().Where(e => e.Source == _context.Answers.SiteName).Select(e => e.Message));
        }

        Assert.All(places, place => Assert.DoesNotContain(secrets, secret => place.Value.Contains(secret, StringComparison.Ordinal)));
        Assert.Contains(SqlLoginInstallation.Installer, places[_context.JournalPath], StringComparison.Ordinal); // The search does find what is there.

        static IEnumerable<string> ReadersOf(string path)
        {
            FileSystemSecurity security = Directory.Exists(path) ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value)
                .Except([new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value]);
        }
    }

    [Theory]
    [Trait("Req", "SEC-11")]
    [Trait("Req", "FR-075")]
    [InlineData("ALTER ROLE db_owner ADD MEMBER [{0}];", "ALTER ROLE db_owner DROP MEMBER [{0}];")]
    [InlineData("ALTER ROLE db_securityadmin ADD MEMBER [{0}];", "ALTER ROLE db_securityadmin DROP MEMBER [{0}];")]
    [InlineData("GRANT CONTROL ON DATABASE::[{1}] TO [{0}];", "REVOKE CONTROL ON DATABASE::[{1}] FROM [{0}];")]
    [InlineData("USE master; ALTER SERVER ROLE sysadmin ADD MEMBER [{0}];", "USE master; ALTER SERVER ROLE sysadmin DROP MEMBER [{0}];")]
    [InlineData("USE master; GRANT ALTER ANY LOGIN TO [{0}];", "USE master; REVOKE ALTER ANY LOGIN FROM [{0}];")]
    [InlineData("ALTER ROLE ti_jobs ADD MEMBER [{0}];", "ALTER ROLE ti_jobs DROP MEMBER [{0}];")]
    [InlineData("ALTER ROLE ti_setup ADD MEMBER [{0}];", "ALTER ROLE ti_setup DROP MEMBER [{0}];")]
    public async Task A_login_that_could_rewrite_the_history_is_reported(string give, string take)
    {
        RequireInstallation();
        Assert.Null(await SqlAccounts.ProblemAsync(InstallationDatabase.InUse(_context), SqlAccount.Web, new SqlLogin(_context.WebSqlLogin, Kept.Web), Token));
        try
        {
            await Installation.ExecuteAsync(Current.Database, string.Format(CultureInfo.InvariantCulture, give, _context.WebSqlLogin, Current.Database));
            var problem = await SqlAccounts.ProblemAsync(InstallationDatabase.InUse(_context), SqlAccount.Web, new SqlLogin(_context.WebSqlLogin, Kept.Web), Token);
            Assert.Contains("troppi diritti", problem, StringComparison.Ordinal);
            var checks = await new Verification(_context).RunAsync(Token, "jobs", "mail", "files");
            Assert.Contains("troppi diritti", checks.Single(c => c is { Id: "sqlsignin", Status: CheckStatus.Failed }).Detail, StringComparison.Ordinal);
            if (give.StartsWith("ALTER ROLE", StringComparison.Ordinal))
            {
                Assert.Contains("altri ruoli", checks.Single(c => c is { Id: "schema", Status: CheckStatus.Failed }).Detail, StringComparison.Ordinal);
            }

            // Nobody runs the checks of Setup every day: the site looks by itself.
            using var client = InstallationTests.Client(_context, signIn: true);
            Assert.Contains("troppi diritti", await client.GetStringAsync(new Uri(_context.SiteUrl + "/admin"), Token), StringComparison.Ordinal);
        }
        finally
        {
            await Installation.ExecuteAsync(Current.Database, string.Format(CultureInfo.InvariantCulture, take, _context.WebSqlLogin, Current.Database));
        }

        Assert.Null(await SqlAccounts.ProblemAsync(InstallationDatabase.InUse(_context), SqlAccount.Web, new SqlLogin(_context.WebSqlLogin, Kept.Web), Token));
    }

    [Fact]
    [Trait("Req", "FR-075")]
    public async Task Every_refused_sign_in_says_what_to_do()
    {
        RequireInstallation();
        var login = TestDatabase.NewName();
        await SqlLoginInstallation.CreateLoginAsync(login, "aA1-prima");
        try
        {
            Assert.Null(await ProblemAsync("aA1-prima"));
            Assert.Contains("rifiutato l'utente o la password", await ProblemAsync("sbagliata"), StringComparison.Ordinal);
            await Installation.ExecuteAsync("master", $"ALTER LOGIN [{login}] DISABLE;");
            Assert.Contains("disattivato", await ProblemAsync("aA1-prima"), StringComparison.Ordinal);
            await SqlLoginInstallation.RunWithPasswordAsync(
                $"ALTER LOGIN [{login}] ENABLE; DECLARE @change nvarchar(max) = N'ALTER LOGIN [{login}] WITH PASSWORD = N''' + @password + N''' MUST_CHANGE, CHECK_EXPIRATION = ON, CHECK_POLICY = ON;'; EXEC (@change);", "aA1-seconda-Lunga");
            Assert.Contains("va cambiata", await ProblemAsync("aA1-seconda-Lunga"), StringComparison.Ordinal);
        }
        finally
        {
            await SqlLoginInstallation.DropLoginAsync(login);
        }

        async Task<string> ProblemAsync(string password) =>
            await SqlAccounts.ProblemAsync(InstallationDatabase.InUse(_context), SqlAccount.Web, new SqlLogin(login, password), Token, master: true) is { } problem ? problem.Replace(password, "PASSWORD", StringComparison.Ordinal) is var clean && clean == problem ? problem : throw new InvalidOperationException("The password is in the message.") : null!;
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    [Trait("Req", "FR-071")]
    public async Task The_passwords_can_be_changed_without_installing_again()
    {
        RequireInstallation();
        var before = Kept;
        using var log = new StringWriter();
        Assert.Equal(SetupOutcome.Planned, await Commands(log, options: new SetupOptions(Plan: true)).ChangePasswordsAsync(Token));
        Assert.Equal(before, Kept);

        // It stops after keeping the new ones and before setting them: it is enough to repeat.
        await Assert.ThrowsAsync<PowerFailureException>(() => Commands(log, crashAt: "kept").ChangePasswordsAsync(Token));
        Assert.True(await Commands(log).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.NotEqual(before, Kept);
        Assert.Null(new DataFolderStep(_context).ReadPasswords(SqlPasswordFile.NextOf(Current.Server)));
        Assert.Contains("rifiutato", await SqlAccounts.ProblemAsync(InstallationDatabase.InUse(_context), SqlAccount.Web, new SqlLogin(_context.WebSqlLogin, before.Web), Token), StringComparison.Ordinal);
        await RequireWorkingAsync(_context);

        // Already changed by the administrator of SQL Server.
        var now = Kept;
        await SetPasswordAsync(_context.WebSqlLogin, "aA1-scelta-da-altri");
        Assert.True(await Commands(log, Given("aA1-scelta-da-altri", now.Jobs)).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal(("aA1-scelta-da-altri", now.Jobs), Kept);
        await RequireWorkingAsync(_context);

        // SQL Server receives only what it keeps of a password, and could not say that it is too easy.
        using var refused = new StringWriter();
        Assert.Equal(SetupOutcome.ChecksFailed, await Commands(refused, Given("x", "y")).ChangePasswordsAsync(Token));
        Assert.Contains("almeno 12", refused.ToString(), StringComparison.Ordinal);
        Assert.Equal(("aA1-scelta-da-altri", now.Jobs), Kept);
        Assert.DoesNotContain("aA1-scelta-da-altri", log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    [Trait("Req", "FR-071")]
    public async Task Whatever_fails_while_the_passwords_change_the_site_keeps_those_that_work()
    {
        RequireInstallation();
        using var log = new StringWriter();
        // Nothing of the database is touched: also one that nobody can write lets the passwords change.
        var before = Kept;
        await Installation.ExecuteAsync("master", $"ALTER DATABASE [{Current.Database}] SET READ_ONLY WITH ROLLBACK IMMEDIATE;");
        try
        {
            Assert.True(await Commands(log).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        }
        finally
        {
            await Installation.ExecuteAsync("master", $"ALTER DATABASE [{Current.Database}] SET READ_WRITE WITH ROLLBACK IMMEDIATE;");
        }

        Assert.NotEqual(before, Kept);
        await RequireWorkingAsync(_context);

        // The answer is lost after SQL Server has changed them, and before it has.
        before = Kept;
        Assert.True(await Commands(log, failAt: "set").ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.NotEqual(before, Kept);
        await RequireWorkingAsync(_context);
        before = Kept;
        Assert.Equal(SetupOutcome.RolledBack, await Commands(log, failAt: "kept").ChangePasswordsAsync(Token));
        Assert.Equal(before, Kept);
        await RequireWorkingAsync(_context);

        // A process that does not end must not leave the site stopped, and neither must an error that nobody has thought of.
        Assert.Equal(SetupOutcome.RolledBack, await Commands(log, failAt: "stopping").ChangePasswordsAsync(Token));
        Assert.Equal(before, Kept);
        await RequireWorkingAsync(_context);
        Assert.Equal(SetupOutcome.RolledBack, await Commands(log, failAt: "kept", failure: new System.Security.Cryptography.CryptographicException("Guasto della prova.")).ChangePasswordsAsync(Token));
        Assert.Equal(before, Kept);
        await RequireWorkingAsync(_context);

        // Without the right on the logins each one changes its own. It stops between the two, and then it is repeated.
        await Assert.ThrowsAsync<PowerFailureException>(() => Commands(log, crashAt: "half", noRights: true).ChangePasswordsAsync(Token));
        Assert.True(await Commands(log, noRights: true).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.NotEqual(before.Web, Kept.Web);
        Assert.NotEqual(before.Jobs, Kept.Jobs);
        await RequireWorkingAsync(_context);
        before = Kept;
        Assert.Equal(SetupOutcome.RolledBack, await Commands(log, failAt: "half", noRights: true).ChangePasswordsAsync(Token));
        Assert.Equal((true, true), (before.Web != Kept.Web, before.Jobs == Kept.Jobs));
        await RequireWorkingAsync(_context);

        // One is already the new one.
        await SetPasswordAsync(_context.WebSqlLogin, "aA1-cambiata-da-altri");
        Assert.True(await Commands(log, Given("aA1-cambiata-da-altri", "aA1-ancora-da-cambiare"), noRights: true).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal(("aA1-cambiata-da-altri", "aA1-ancora-da-cambiare"), Kept);
        await RequireWorkingAsync(_context);

        // Nobody knows them any more: only the administrator of SQL Server can help.
        await SetPasswordAsync(_context.JobsSqlLogin, "aA1-di-nessuno");
        using var refused = new StringWriter();
        Assert.Equal(SetupOutcome.ChecksFailed, await Commands(refused, noRights: true).ChangePasswordsAsync(Token));
        Assert.Contains(SqlPasswords.JobsVariable, refused.ToString(), StringComparison.Ordinal);
        Assert.True(await Commands(log).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString()); // With the right they are given again.
        await RequireWorkingAsync(_context);
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    public async Task The_sessions_opened_with_the_old_passwords_end_if_the_installer_may_end_them()
    {
        RequireInstallation();
        var login = _context.WebSqlLogin;
        var before = Kept;
        await using var old = new SqlConnection(InstallationFiles.ConnectionString(Current, true, new SqlLogin(login, before.Web)) + ";Pooling=false");
        await old.OpenAsync(Token);
        using var log = new StringWriter();
        // The installer of these tests may not end the sessions of others, and it is said.
        Assert.True(await Commands(log).ChangePasswordsAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Contains("sessioni aperte", log.ToString(), StringComparison.Ordinal);
        await Installation.ExecuteAsync("master", $"GRANT ALTER ANY CONNECTION TO [{SqlLoginInstallation.Installer}]; GRANT VIEW SERVER STATE TO [{SqlLoginInstallation.Installer}];");
        try
        {
            using var second = new StringWriter();
            Assert.True(await Commands(second).ChangePasswordsAsync(Token) == SetupOutcome.Completed, second.ToString());
            Assert.DoesNotContain("sessioni aperte", second.ToString(), StringComparison.Ordinal);
            await using var command = new SqlCommand("SELECT 1", old);
            await Assert.ThrowsAsync<SqlException>(() => command.ExecuteScalarAsync(Token));
        }
        finally
        {
            await Installation.ExecuteAsync("master", $"REVOKE ALTER ANY CONNECTION FROM [{SqlLoginInstallation.Installer}]; REVOKE VIEW SERVER STATE FROM [{SqlLoginInstallation.Installer}];");
        }

        // Made by Setup it is not locked by wrong attempts, or anybody could stop the site.
        Assert.False(await Installation.SqlAsync<bool>("master", $"SELECT is_policy_checked FROM sys.sql_logins WHERE name = N'{login}'"));
        await RequireWorkingAsync(_context);
    }

    [Fact]
    [Trait("Req", "SEC-16")]
    [Trait("Req", "FR-075")]
    public async Task No_command_follows_the_site_to_another_server()
    {
        RequireInstallation();
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var used = _context.Files.ReadConnection();
        try
        {
            _context.Files.Write(new ConnectionSettings(new SqlTarget($"localhost,{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}", Current.Database), null, ConnectionState.Confirmed));
            var checks = await new Verification(_context) { StartTimeout = TimeSpan.FromSeconds(1) }.RunAsync(Token);
            Assert.All(["schema", "sqltls", "sqlsignin", "jobs"], id => Assert.Equal((id, id == "sqltls" ? CheckStatus.Warning : CheckStatus.Failed), (id, checks.Single(c => c.Id == id).Status)));
            Assert.Contains("non lo ha contattato", checks.Single(c => c.Id == "schema").Detail, StringComparison.Ordinal);
            foreach (var command in new[] { "update", "activate", "configure", "move-database", "sql-passwords" })
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => Program.RunAsync(command, _context, installation.Work, TextWriter.Null, new SetupOptions()));
            }

            Assert.False(listener.Pending());
        }
        finally
        {
            _context.Files.Write(used);
        }

        await RequireWorkingAsync(_context);
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    [Trait("Req", "FR-075")]
    public async Task Who_can_read_a_password_that_is_not_theirs_is_reported()
    {
        RequireInstallation();
        var file = new FileInfo(_context.Files.PasswordOf(SqlAccount.Web).Path);
        var wrong = file.GetAccessControl();
        wrong.AddAccessRule(new FileSystemAccessRule(SetupContext.SidOf(_context.JobsLogin), FileSystemRights.Read, AccessControlType.Allow));
        try
        {
            file.SetAccessControl(wrong);
            var checks = await new Verification(_context).RunAsync(Token, "jobs", "mail", "files", "sqlsignin");
            Assert.Contains("password di SQL Server non loro", checks.Single(c => c is { Id: "permissions", Status: CheckStatus.Failed }).Detail, StringComparison.Ordinal);
        }
        finally
        {
            wrong.RemoveAccessRuleAll(new FileSystemAccessRule(SetupContext.SidOf(_context.JobsLogin), FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(wrong);
        }

        Assert.Equal(CheckStatus.Passed, (await new Verification(_context).RunAsync(Token, "jobs", "mail", "files", "sqlsignin")).Single(c => c.Id == "permissions").Status);
    }

    private SqlPasswords Given(string web, string jobs) => new() { Setup = installation.InstallerPassword, Application = (web, jobs) };

    private static Task SetPasswordAsync(string login, string password) => SqlLoginInstallation.RunWithPasswordAsync(
        $"DECLARE @change nvarchar(max) = N'ALTER LOGIN [{login}] WITH PASSWORD = N''' + @password + N''''; EXEC (@change);", password);
    [Fact]
    [Trait("Req", "FR-064")]
    [Trait("Req", "SEC-15")]
    [Trait("Req", "SEC-16")]
    public async Task The_panel_changes_the_database_and_never_the_server_that_receives_the_password()
    {
        RequireInstallation();
        var copy = InstallationDatabase.Chosen(_context.With(_context.Answers with { Database = TestDatabase.NewName() }, _context.Payload));
        var source = InstallationDatabase.InUse(_context);
        var file = "";
        // The site of the test is this process: the file of the site has only its account, the system and the administrators.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        // With Windows accounts this other server would be allowed.
        var host = _context.Files.ReadHost() with { AllowedDnsSuffixes = ["localhost"], AllowedSqlPorts = [port] };
        var manager = new ConnectionManager(_context.Files, host, TimeProvider.System, () => { }, NullLogger<ConnectionManager>.Instance);
        Assert.True(ConnectionManager.IsAllowed($"sql.localhost,{port}", host with { SqlLogins = null }));
        try
        {
            var elsewhere = await manager.TestAsync(new DatabaseTarget($"sql.localhost,{port}", "X"), Token);
            Assert.Contains("riceverebbe la password", Assert.Single(elsewhere.Problems), StringComparison.Ordinal);
            Assert.False(listener.Pending());

            file = await source.BackupAsync(null, Token);
            await copy.CreateFromAsync(file, Token);
            var target = new DatabaseTarget(copy.Target.Server, copy.Target.Database);
            Assert.Empty((await manager.TestAsync(target, Token)).Problems);
            await Installation.ExecuteAsync(copy.Target.Database, $"ALTER ROLE db_owner ADD MEMBER [{_context.WebSqlLogin}];");
            Assert.Contains("troppi diritti", Assert.Single((await manager.TestAsync(target, Token)).Problems), StringComparison.Ordinal);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Installation.ExecuteAsync("master", $"IF DB_ID(N'{copy.Target.Database}') IS NOT NULL BEGIN ALTER DATABASE [{copy.Target.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{copy.Target.Database}]; END;");
            if (file.Length > 0)
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    [Trait("Req", "FR-072")]
    [Trait("Req", "FR-074")]
    public async Task A_second_server_has_its_own_logins_and_the_first_goes_on()
    {
        RequireInstallation();
        var other = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20]).Answers;
        var fields = new JsonObject
        {
            ["sqlServer"] = Current.Server,
            ["database"] = Current.Database,
            ["sqlSetupLogin"] = SqlLoginInstallation.Installer,
            ["allowUntrustedSqlCertificate"] = true,
            ["testEnvironment"] = true,
            ["siteName"] = other.SiteName,
            ["httpsPort"] = other.HttpsPort,
            ["httpPort"] = other.HttpPort,
            ["installDirectory"] = other.InstallDirectory,
            ["dataDirectory"] = other.DataDirectory,
        };
        var passwords = new SqlPasswords { Setup = installation.InstallerPassword };
        var second = new SetupContext(await SetupRequest.OfDatabaseAsync(fields, Token, passwords), _context.Payload) { Passwords = passwords };
        Assert.True(second.Answers.UseSqlLogins); // As the installation does.
        Assert.NotEqual(_context.WebSqlLogin, second.WebSqlLogin);
        using var log = new StringWriter();
        try
        {
            Assert.True(await Program.RunAsync("attach", second, installation.Work, log, new SetupOptions()) == SetupOutcome.Completed, log.ToString());
            await RequireWorkingAsync(_context);
            Assert.True(await Program.RunAsync("activate", second, installation.Work, log, new SetupOptions()) == SetupOutcome.Completed, log.ToString());
            await RequireWorkingAsync(second);
            Assert.True(await Program.RunAsync("activate", _context, installation.Work, log, new SetupOptions()) == SetupOutcome.Completed, log.ToString());
            await RequireWorkingAsync(_context);
        }
        finally
        {
            Assert.True(Program.Uninstall(second, log), log.ToString());
            Assert.False(Directory.Exists(second.Answers.DataDirectory)); // With its passwords.
            foreach (var login in new[] { second.WebSqlLogin, second.JobsSqlLogin })
            {
                await Installation.ExecuteAsync(Current.Database, $"IF USER_ID(N'{login}') IS NOT NULL DROP USER [{login}];");
                await SqlLoginInstallation.DropLoginAsync(login);
            }
        }
    }

    [Fact]
    [Trait("Req", "FR-073")]
    public async Task The_database_moves_and_a_move_that_stops_goes_back()
    {
        RequireInstallation();
        var original = Current;
        var before = Kept;
        var to = new SetupContext(_context.Answers with { Database = TestDatabase.NewName() }, _context.Payload) { Passwords = new SqlPasswords { Setup = installation.InstallerPassword } };
        using var log = new StringWriter();
        try
        {
            await Assert.ThrowsAsync<PowerFailureException>(() => new SetupCommands(to, new SetupJournal(to.JournalPath), installation.Work, log, new SetupOptions())
            {
                UndoOnFailure = false,
                Mover = new ServerMover(log) { Stage = stage => Crash(stage, "started") },
            }.MoveDatabaseAsync(Token));
            Assert.True(await Commands(log).RollbackAsync(Token) == SetupOutcome.Completed, log.ToString());
            Assert.Equal((original, before), (Current, Kept));
            await RequireWorkingAsync(_context);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Installation.ExecuteAsync("master", $"IF DB_ID(N'{to.Answers.Database}') IS NOT NULL BEGIN ALTER DATABASE [{to.Answers.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{to.Answers.Database}]; END;");
        }
    }

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-11")]
    public async Task The_administrator_of_sql_server_prepares_everything_with_the_script()
    {
        RequireInstallation();
        var answers = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20]).Answers with { UseSqlLogins = true };
        var context = new SetupContext(answers, _context.Payload);
        var (web, jobs) = (context.WebSqlLogin, context.JobsSqlLogin);
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString);
        await connection.OpenAsync(Token);
        try
        {
            var problem = Assert.Single(new DatabaseStep(context, installation.Work, assumeNoRights: true).Check());
            Assert.Contains($"sqlWebLogin \"{web}\"", problem, StringComparison.Ordinal);
            var script = await File.ReadAllTextAsync(Path.Combine(installation.Work, DatabaseStep.ScriptName), Token);

            // Forgetting the passwords stops everything that follows, also in the tools that go on after an error.
            foreach (var batch in System.Text.RegularExpressions.Regex.Split(script, @"^GO\r?$", System.Text.RegularExpressions.RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
#pragma warning disable CA2100 // The script of Setup.
                await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
                await Record.ExceptionAsync(() => command.ExecuteNonQueryAsync(Token));
            }

            await connection.CloseAsync();
            await connection.OpenAsync(Token);
            Assert.Equal((0, 0), (await Installation.SqlAsync<int>("master", $"SELECT COUNT(*) FROM sys.databases WHERE name = N'{answers.Database}'"), await Installation.SqlAsync<int>("master", $"SELECT COUNT(*) FROM sys.sql_logins WHERE name IN (N'{web}', N'{jobs}')")));

            var written = script.Replace("@webPassword nvarchar(128) = N''", "@webPassword nvarchar(128) = N'aA1-sito''lungo'", StringComparison.Ordinal)
                .Replace("@jobsPassword nvarchar(128) = N''", "@jobsPassword nvarchar(128) = N'aA1-processi-lungo'", StringComparison.Ordinal);
            await InstallationScript.RunAsync(connection, written, Token);
            await InstallationScript.RunAsync(connection, script, Token); // The logins are there: it can be repeated without the passwords.

            var given = answers with { SqlWebLogin = web, SqlJobsLogin = jobs };
            var wrong = new SetupContext(given, _context.Payload) { Passwords = new SqlPasswords { Application = ("aA1-sito'lungo", "sbagliata") } };
            Assert.Contains(jobs, Assert.Single(new DatabaseStep(wrong, installation.Work, assumeNoRights: true).Check()), StringComparison.Ordinal);
            var right = new SetupContext(given, _context.Payload) { Passwords = new SqlPasswords { Application = ("aA1-sito'lungo", "aA1-processi-lungo") } };
            var step = new DatabaseStep(right, installation.Work, assumeNoRights: true);
            Assert.Empty(step.Check());
            step.Apply();

            // A login that is too powerful is refused before anything is installed.
            await Installation.ExecuteAsync("master", $"ALTER SERVER ROLE sysadmin ADD MEMBER [{web}];");
            Assert.Contains("troppi diritti", Assert.Single(step.Check()), StringComparison.Ordinal);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Installation.ExecuteAsync("master", $"IF DB_ID(N'{answers.Database}') IS NOT NULL BEGIN ALTER DATABASE [{answers.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{answers.Database}]; END;");
            await SqlLoginInstallation.DropLoginAsync(web);
            await SqlLoginInstallation.DropLoginAsync(jobs);
        }
    }

    private SetupCommands Commands(TextWriter log, SqlPasswords? passwords = null, string? crashAt = null, SetupOptions? options = null, bool noRights = false, string? failAt = null, Exception? failure = null)
    {
        var context = new SetupContext(_context.Answers, _context.Payload) { Passwords = passwords ?? new SqlPasswords { Setup = installation.InstallerPassword } };
        return new SetupCommands(context, new SetupJournal(context.JournalPath), installation.Work, log, options ?? new SetupOptions())
        {
            AssumeNoRights = noRights,
            UndoOnFailure = crashAt is null,
            Mover = new ServerMover(log)
            {
                Stage = stage =>
                {
                    Crash(stage, crashAt);
                    if (stage == failAt)
                    {
                        throw failure ?? new InvalidOperationException("Guasto della prova.");
                    }
                },
            },
        };
    }

    private static void Crash(string stage, string? at)
    {
        if (stage == at)
        {
            throw new PowerFailureException();
        }
    }

    private sealed class PowerFailureException : Exception;

    private static async Task RequireWorkingAsync(SetupContext context)
    {
        var checks = await new Verification(context).RunAsync(Token);
        Assert.True(checks.All(c => c.Status != CheckStatus.Failed), Verification.Report(checks, DateTimeOffset.Now));
    }

    private void RequireInstallation()
    {
        Assert.SkipUnless(Installation.Package is not null, "Without a package there is nothing to install.");
        Assert.SkipUnless(installation.Context is not null, "The instance accepts only Windows accounts.");
        Assert.True(installation.Outcome == SetupOutcome.Completed, installation.Log.ToString());
    }
}
