using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>
/// A real installation on this machine: IIS, SQL Server, certificate, scheduled task. Everything has a unique name, listens
/// only on the loopback address and is removed at the end. Runs only when scripts/verify provides the package.
/// </summary>
public class Installation : IAsyncLifetime
{
    private readonly string _name = $"TI-Test-{Guid.NewGuid():N}"[..20];
    internal TestData.FakeRelay Relay { get; } = new();
    private X509Certificate2? _certificate;
    internal string Work { get; private set; } = "";
    private bool _localServiceLoginExisted;

    public static string? Package => Environment.GetEnvironmentVariable("TI_PACKAGE") is { Length: > 0 } path ? path : null;

    internal SetupContext Context { get; private set; } = null!;
    internal StringWriter Log { get; } = new();
    internal SetupOutcome Outcome { get; private set; }

    /// <summary>False when the machine lacks something that this installation needs: its tests are then skipped.</summary>
    protected virtual Task<bool> CanStartAsync() => Task.FromResult(true);

    /// <summary>For an installation with other answers.</summary>
    protected virtual SetupContext Adapt(SetupContext context) => context;

    /// <summary>What has been created for it beside the installation.</summary>
    protected virtual Task CleanAsync() => Task.CompletedTask;

    public async ValueTask InitializeAsync()
    {
        if (Package is null || !await CanStartAsync())
        {
            return;
        }

        Payload.FromFile(Package); // Fails here, before anything is created, if the package is not readable.
        Work = Directory.CreateTempSubdirectory("TI-Test-").FullName;
        _certificate = CreateCertificate("localhost");
        Context = Adapt(NewContext(_name));
        _localServiceLoginExisted = await SqlAsync<int>("master", $"SELECT COUNT(*) FROM sys.server_principals WHERE name = N'{Context.JobsLogin}'") > 0;
        Outcome = Program.NewEngine(Context, Work, Log).Install(planOnly: false);
    }

    internal SetupContext NewContext(string name, Func<SetupAnswers, SetupAnswers>? change = null)
    {
        var sql = new SqlConnectionStringBuilder(TestData.TestDatabase.ServerConnectionString);
        var answers = new SetupAnswers
        {
            SiteHost = "localhost",
            SiteName = name,
            BindAddress = "127.0.0.1",
            HttpsPort = FreePort(),
            HttpPort = FreePort(),
            CertificateThumbprint = _certificate!.Thumbprint,
            WebAccount = SetupAnswers.PoolIdentity,
            JobsAccount = SetupAnswers.LocalService,
            AdministratorsGroup = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value,
            SqlServer = sql.DataSource,
            Database = TestData.TestDatabase.NewName(),
            InstallDirectory = Path.Combine(Work, name, "program"),
            DataDirectory = Path.Combine(Work, name, "data"),
            AllowUntrustedSqlCertificate = true,
            AllowUnencryptedMail = true,
            AllowedDnsSuffixes = ["localhost"],
            AllowedMailPorts = [Relay.Port],
            TestEnvironment = true,
        };
        return new SetupContext(change?.Invoke(answers) ?? answers, Payload.FromFile(Package!));
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        if (Context is null)
        {
            return;
        }

        try
        {
            Assert.True(Program.Uninstall(Context, Log), Log.ToString());
        }
        finally
        {
            await RemoveFromSqlAsync(Context);
            if (!_localServiceLoginExisted)
            {
                await ExecuteAsync("master", $"IF SUSER_ID(N'{Context.JobsLogin}') IS NOT NULL DROP LOGIN [{Context.JobsLogin}];");
            }

            await CleanAsync();
            RemoveCertificate(_certificate!);
            Directory.Delete(Work, recursive: true);
        }
    }

    internal static async Task RemoveFromSqlAsync(SetupContext context)
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync("master",
            $"""
            IF DB_ID(N'{context.Answers.Database}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{context.Answers.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{context.Answers.Database}];
            END;
            IF SUSER_ID(N'{context.WebLogin}') IS NOT NULL DROP LOGIN [{context.WebLogin}];
            """);
        await RemoveCopiesAsync(context.Answers.Database);
    }

    /// <summary>The copies made by Setup stay, for who may need them. Those of the tests are of nobody.</summary>
    internal static async Task RemoveCopiesAsync(string database)
    {
        var folder = await SqlAsync<string>("master", "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))");
        foreach (var file in Directory.GetFiles(folder, $"{database}*.bak*"))
        {
            File.Delete(file);
        }
    }

    internal static async Task<T> SqlAsync<T>(string database, string query)
    {
        await using var connection = await OpenAsync(database);
#pragma warning disable CA2100 // Names generated by these tests.
        await using var command = new SqlCommand(query, connection);
#pragma warning restore CA2100
        return (T)(await command.ExecuteScalarAsync())!;
    }

    internal static async Task ExecuteAsync(string database, string statement)
    {
        await using var connection = await OpenAsync(database);
#pragma warning disable CA2100 // Names generated by these tests.
        await using var command = new SqlCommand(statement, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }

    internal static X509Certificate2 CreateCertificate(string host)
    {
        // Self-signed and never trusted: the tests recognise it by its thumbprint.
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        using var created = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(90));
        var certificate = X509CertificateLoader.LoadPkcs12(
            created.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet);
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Add(certificate);
        return certificate;
    }

    internal static void RemoveCertificate(X509Certificate2 certificate)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Remove(certificate);
        using (var key = certificate.GetRSAPrivateKey() as RSACng)
        {
            key?.Key.Delete();
        }

        certificate.Dispose();
    }

    private static async Task<SqlConnection> OpenAsync(string database)
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(TestData.TestDatabase.ServerConnectionString)
        {
            InitialCatalog = database,
            Pooling = false,
        }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

[Collection("IIS")]
public class InstallationTests(Installation installation) : IClassFixture<Installation>
{
    private readonly SetupContext _context = installation.Context;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "FR-075")]
    [Trait("Req", "SEC-12")]
    public async Task A_new_server_is_installed_and_every_check_passes()
    {
        RequirePackage();
        Assert.True(installation.Outcome == SetupOutcome.Completed, installation.Log.ToString());

        var results = await VerifyAsync();

        var failed = results.Where(r => r.Status == CheckStatus.Failed).ToList();
        Assert.True(failed.Count == 0, $"{Verification.Report(failed, DateTimeOffset.Now)}{Environment.NewLine}{await DiagnoseAsync()}");
        // The exceptions of a test environment are reported, never silently accepted.
        Assert.Equal(["signin", "sqltls", "sqlsignin"], results.Where(r => r.Status == CheckStatus.Warning).Select(r => r.Id));
    }

    [Fact]
    [Trait("Req", "SEC-01")]
    [Trait("Req", "SEC-10")]
    [Trait("Req", "SEC-13")]
    public async Task Sign_in_errors_and_eventsWork_on_the_real_server()
    {
        RequirePackage();
        await new Verification(_context).WaitForSiteAsync(Token);
        using var anonymous = Client(signIn: false);
        using var signedIn = Client(signIn: true);
        var site = new Uri(_context.SiteUrl);

        using var refused = await anonymous.GetAsync(site, Token);
        using var arrival = await signedIn.GetAsync(site, Token);
        using var home = await signedIn.GetAsync(new Uri(site, "/admin"), Token);
        using var denied = await signedIn.GetAsync(new Uri(site, "/elenchi/reparti?segreto=1"), Token);
        using var health = await anonymous.GetAsync(new Uri(site, "/health/live"), Token);
        using var trace = await signedIn.SendAsync(new HttpRequestMessage(HttpMethod.Trace, new Uri(site, "/health/live")), Token);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal((HttpStatusCode.Redirect, "/admin"), (arrival.StatusCode, arrival.Headers.Location?.OriginalString)); // Who only administers starts from the panel.
        Assert.True(home.StatusCode == HttpStatusCode.OK, $"The panel answered {(int)home.StatusCode}. {(home.IsSuccessStatusCode ? "" : await DiagnoseAsync())}");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); // Administrators do not inherit the other permissions.
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.False(trace.IsSuccessStatusCode);
        Assert.False(home.Headers.Contains("Server"));
        Assert.False(home.Headers.Contains("X-Powered-By"));

        using var log = new EventLog("Application");
        var message = log.Entries.Cast<EventLogEntry>().Last(e => e.Source == _context.Answers.SiteName).Message;
        Assert.Contains("/elenchi/reparti", message, StringComparison.Ordinal);
        Assert.Contains(Environment.UserName, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("segreto", message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-12")]
    [InlineData(SslProtocols.Tls12, true)]
#pragma warning disable CA5397, SYSLIB0039 // The old protocol is tried because it must be refused.
    [InlineData(SslProtocols.Tls11, false)]
#pragma warning restore CA5397, SYSLIB0039
    public async Task Only_recent_versions_of_tls_are_accepted(SslProtocols version, bool accepted)
    {
        RequirePackage();
        await new Verification(_context).WaitForSiteAsync(Token);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _context.Answers.HttpsPort, Token);
        await using var stream = new SslStream(client.GetStream(), false, (_, certificate, _, _) => certificate?.GetCertHashString() == _context.Answers.CertificateThumbprint);
        var failure = await Record.ExceptionAsync(() => stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost", EnabledSslProtocols = version }, Token));
        Assert.Equal(accepted, failure is null);
        // Windows would refuse the old one from this side too: what counts is what Setup has asked of the server.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), ["http", "show", "sslcert", $"hostnameport=localhost:{_context.Answers.HttpsPort}", "json=enable"]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        var binding = await process.StandardOutput.ReadToEndAsync(Token);
        var flags = int.Parse(System.Text.RegularExpressions.Regex.Match(binding, "\"DefaultFlags\":\\s*(\\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(0x400, flags & 0x400); // HTTP_SERVICE_CONFIG_SSL_FLAG_DISABLE_LEGACY_TLS
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    public void The_local_files_are_closed_to_everybody_else()
    {
        RequirePackage();
        var files = _context.Files;
        foreach (var path in (string[])[files.HostFile, files.ConnectionDirectory, files.ConnectionFile, files.KeysDirectory, files.LogsDirectory, files.ImportDirectory, files.ImportReportDirectory, _context.JournalPath])
        {
            FileSystemSecurity security = Directory.Exists(path) ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            var accounts = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Select(r => r.IdentityReference.Value).ToHashSet();
            Assert.DoesNotContain(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value, accounts);
            Assert.DoesNotContain(new SecurityIdentifier(WellKnownSidType.WorldSid, null).Value, accounts);
            Assert.DoesNotContain(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null).Value, accounts);
        }
    }

    [Fact]
    [Trait("Req", "FR-050")]
    [Trait("Req", "FR-052")]
    public async Task The_history_is_imported_on_request_with_the_account_of_the_jobs()
    {
        RequirePackage();
        var (source, reports) = (_context.Files.ImportDirectory, _context.Files.ImportReportDirectory);
        var database = _context.Files.ReadConnection().Current.Database;
        await File.WriteAllTextAsync(Path.Combine(source, "instruments.csv"),
            "legacy_id;code;description;type;manufacturer;model;serial;range;resolution;department;location;interval_months;condition;responsible_login;notes\n"
            + "1;STORICO-1;Calibro;Calibro;;;;;;Officina;Armadio;12;in_use;;\n", Token);
        await File.WriteAllTextAsync(Path.Combine(source, "calibrations.csv"),
            "legacy_id;instrument_legacy_id;date;in_tolerance;suitable;operator_name;notes;due_date\n10;1;2026-01-31;true;true;M. Prova;;2027-01-31\n", Token);
        await File.WriteAllTextAsync(Path.Combine(source, "documents.csv"), "calibration_legacy_id;relative_path;original_name\n10;a.pdf;a.pdf\n", Token);
        Directory.CreateDirectory(Path.Combine(source, "files"));
        await File.WriteAllTextAsync(Path.Combine(source, "files", "a.pdf"), "%PDF-1.4", Token);

        await RunAsync("import-trial", "prova-*.xlsx");
        Assert.Equal(0, await Installation.SqlAsync<int>(database, "SELECT COUNT(*) FROM app.Instrument WHERE LegacyId = N'1'"));
        await RunAsync("import", "import-*.xlsx");
        Assert.Equal(1, await Installation.SqlAsync<int>(database,
            "SELECT COUNT(*) FROM app.Instrument i JOIN app.Calibration c ON c.InstrumentId = i.Id JOIN app.CalibrationDocument d ON d.CalibrationId = c.Id WHERE i.LegacyId = N'1'"));

        async Task RunAsync(string command, string report)
        {
            Run("schtasks.exe", "/Run", "/TN", _context.TaskNameOf(command));
            var limit = Stopwatch.StartNew();
            while (Directory.GetFiles(reports, report).Length == 0)
            {
                Assert.True(limit.Elapsed < TimeSpan.FromSeconds(60), $"{command} left no report. {await DiagnoseAsync()}");
                await Task.Delay(250, Token);
            }
        }
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public void Installing_again_changes_nothing_and_another_installation_is_refused()
    {
        RequirePackage();
        using var log = new StringWriter();
        Assert.Equal(SetupOutcome.AlreadyInstalled, Program.NewEngine(_context, "", log).Install(planOnly: false));

        // Same names, another data folder: everything that already exists is reported together.
        var other = new SetupContext(_context.Answers with { DataDirectory = _context.Answers.DataDirectory + "2" }, _context.Payload);
        Assert.Equal(SetupOutcome.ChecksFailed, Program.NewEngine(other, "", log).Install(planOnly: false));
        Assert.All(["pool di applicazioni", "il sito", "Registro eventi", "attività pianificata", "contiene già dei file", "ha già un certificato"],
            text => Assert.Contains(text, log.ToString(), StringComparison.Ordinal));
        Assert.False(Directory.Exists(other.Answers.DataDirectory));
    }

    /// <summary>Each fault is provoked, detected by its own check and only then repaired.</summary>
    [Fact]
    [Trait("Req", "FR-075")]
    [Trait("Req", "SEC-18")]
    public async Task Every_check_detects_its_own_fault()
    {
        RequirePackage();
        var name = _context.Answers.SiteName;
        var database = _context.Answers.Database;
        var program = new DirectoryInfo(_context.Answers.InstallDirectory);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var hostFile = await File.ReadAllTextAsync(_context.Files.HostFile, Token);
        var victim = Path.Combine(_context.WebDirectory, "appsettings.json");

        await FaultAsync("files",
            () => File.WriteAllText(victim + ".evil", "x"),
            () => File.Delete(victim + ".evil"));
        await FaultAsync("permissions",
            () => Grant(program, users, FileSystemRights.Modify, add: true),
            () => Grant(program, users, FileSystemRights.Modify, add: false));
        await FaultAsync("redirect",
            () => AppCmd("stop", "site", $"/site.name:{_context.RedirectSiteName}"),
            () => AppCmd("start", "site", $"/site.name:{_context.RedirectSiteName}"));
        await FaultAsync("site",
            () => Reconfigure(name, "-section:system.webServer/security/authentication/windowsAuthentication", "/+providers.[value='NTLM']"),
            () => Reconfigure(name, "-section:system.webServer/security/authentication/windowsAuthentication", "/-providers.[value='NTLM']"));
        await FaultAsync("signin",
            () => Reconfigure(name, "-section:system.webServer/security/authentication/windowsAuthentication", "/extendedProtection.tokenChecking:None"),
            () => Reconfigure(name, "-section:system.webServer/security/authentication/windowsAuthentication", "/extendedProtection.tokenChecking:Require"));
        await FaultAsync("signin",
            () => Reconfigure(name, "-section:system.webServer/security/authentication/windowsAuthentication", "/useKernelMode:true"),
            // As "configure" does. Put back by hand it would not be enough: Windows remembers the old one as long as the site is there.
            () => new ServerMover(TextWriter.Null).Move(_context, _context, _context.Files.ReadConnection().Current, _context.Files.ReadHost().ActivationEpoch));
        await FaultAsync("group",
            () => File.WriteAllText(_context.Files.HostFile, hostFile.Replace("S-1-5-32-545", "S-1-5-32-546", StringComparison.Ordinal)),
            () => File.WriteAllText(_context.Files.HostFile, hostFile));
        // The file is right but the site has started with another one: only the site can tell.
        await FaultAsync("group",
            () =>
            {
                StopPool(name);
                File.WriteAllText(_context.Files.HostFile, hostFile.Replace("S-1-5-32-545", "S-1-5-32-546", StringComparison.Ordinal));
                AppCmd("start", "apppool", $"/apppool.name:{name}");
                new Verification(_context).WaitForSiteAsync(Token).GetAwaiter().GetResult();
                File.WriteAllText(_context.Files.HostFile, hostFile);
            },
            () => AppCmd("recycle", "apppool", $"/apppool.name:{name}"));
        await FaultAsync("permissions",
            () => Run("icacls.exe", _context.Answers.DataDirectory, "/setowner", "*S-1-5-19"),
            () => Run("icacls.exe", _context.Answers.DataDirectory, "/setowner", "*S-1-5-32-544"));
        await FaultAsync("events",
            () => EventLog.DeleteEventSource(name),
            () => EventLog.CreateEventSource(new EventSourceCreationData(name, "Application")));
        await FaultAsync("database",
            () => Sql(database, $"ALTER ROLE ti_web DROP MEMBER [{_context.WebLogin}];"),
            () => Sql(database, $"ALTER ROLE ti_web ADD MEMBER [{_context.WebLogin}];"),
            alsoAffected: "schema");
        await FaultAsync("schema",
            () => Sql(database, "GRANT UPDATE ON audit.Entry (ActorName) TO ti_web;"),
            () => Sql(database, "REVOKE UPDATE ON audit.Entry (ActorName) FROM ti_web; DENY UPDATE ON audit.Entry TO ti_web;"));
        await FaultAsync("schema",
            () => Sql(database, "REVOKE UPDATE ON app.Calibration FROM ti_web;"),
            () => Sql(database, "DENY UPDATE ON app.Calibration TO ti_web;"));
        await FaultAsync("schema",
            () => Sql(database, $"ALTER ROLE db_owner ADD MEMBER [{_context.WebLogin}];"),
            () => Sql(database, $"ALTER ROLE db_owner DROP MEMBER [{_context.WebLogin}];"));
        await FaultAsync("schema",
            () => Sql("master", $"ALTER DATABASE [{database}] SET AUTO_CLOSE ON;"),
            () => Sql("master", $"ALTER DATABASE [{database}] SET AUTO_CLOSE OFF;"));
        await FaultAsync("schema",
            () => Sql("master", $"ALTER DATABASE [{database}] SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE;"),
            () => Sql("master", $"ALTER DATABASE [{database}] SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;"));
        await using (installation.Relay)
        {
            // Configured as the panel would do it: the site reaches the server, and the jobs send with their own account.
            Sql(database, $$"""INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES (N'mail', N'{"Server":"localhost","Port":{{installation.Relay.Port}},"Encryption":"None","Sender":"strumenti@example.invalid"}', N'x', SYSUTCDATETIME()), (N'rules', N'{"MailOn":true}', N'x', SYSUTCDATETIME());""");
            Sql(database, """INSERT INTO ops.OutboxMail (Id, Kind, DedupKey, Recipient, Subject, Content, MessageKey, State, CreatedAt, NextAttemptAt, Attempts) VALUES (1, 1, N'prova', N'uno@example.invalid', N'Prova', N'{"Title":"Prova","Paragraphs":[],"Tables":[]}', NEWID(), 1, SYSUTCDATETIME(), SYSUTCDATETIME(), 0);""");
            await FaultAsync("mail", installation.Relay.Stop, installation.Relay.Start);
            Sql(database, "UPDATE ops.OutboxMail SET NextAttemptAt = CreatedAt;"); // The attempt made with the server stopped has moved it.
            Assert.DoesNotContain(await VerifyAsync(), r => r.Status == CheckStatus.Failed);
            Assert.Equal(["uno@example.invalid"], Assert.Single(installation.Relay.Received).Recipients);
            Sql(database, "DELETE FROM app.Setting;");
        }

        await FaultAsync("jobs",
            () => Run("schtasks.exe", "/Change", "/TN", _context.TaskName, "/DISABLE"),
            () => Run("schtasks.exe", "/Change", "/TN", _context.TaskName, "/ENABLE"));

        // The certificate is only looked up, so a wrong thumbprint is the same as a missing certificate.
        var without = new SetupContext(_context.Answers with { CertificateThumbprint = new string('0', 40) }, _context.Payload);
        Assert.Contains(await new Verification(without).RunAsync(Token), r => r is { Id: "certificate", Status: CheckStatus.Failed });

        // In production what a test environment only reports is an error: here nobody uses Kerberos.
        var production = new SetupContext(_context.Answers with { TestEnvironment = false }, _context.Payload);
        Assert.Contains(await new Verification(production).RunAsync(Token), r => r is { Id: "sqlsignin", Status: CheckStatus.Failed });
        try
        {
            File.WriteAllText(_context.Files.HostFile, hostFile.Replace("\"trustSqlCertificate\": true", "\"trustSqlCertificate\": false", StringComparison.Ordinal));
            Assert.Contains(await VerifyAsync(), r => r is { Id: "sqltls", Status: CheckStatus.Failed });
        }
        finally
        {
            File.WriteAllText(_context.Files.HostFile, hostFile);
        }

        AppCmd("recycle", "apppool", $"/apppool.name:{name}");
        Assert.Empty(await FailedUntilAsync(ids => ids.Count == 0));
    }

    [Fact]
    [Trait("Req", "FR-064")]
    public async Task The_database_can_be_changed_from_the_panel_and_changed_back()
    {
        RequirePackage();
        var original = _context.Answers.Sql;
        var copy = TestData.TestDatabase.NewName();
        var backup = Path.Combine(await Installation.SqlAsync<string>("master", "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))"), $"{copy}.bak");
        try
        {
            // What "move-database" will do: a copy of the same installation under another name.
            await Installation.ExecuteAsync("master",
                $"""
                BACKUP DATABASE [{original.Database}] TO DISK = N'{backup}' WITH COPY_ONLY, INIT;
                DECLARE @folder nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400));
                DECLARE @data nvarchar(500) = @folder + N'{copy}.mdf', @log nvarchar(500) = @folder + N'{copy}.ldf';
                RESTORE DATABASE [{copy}] FROM DISK = N'{backup}' WITH MOVE N'{original.Database}' TO @data, MOVE N'{original.Database}_log' TO @log;
                """);

            await ChangeDatabaseAsync(copy);
            Assert.Equal(copy, _context.Files.ReadConnection().Current.Database);
            // Nobody can write in the old database any more, the new one is open and knows who has moved the application.
            Assert.True(await Installation.SqlAsync<bool>(original.Database, "SELECT MaintenanceOn FROM ops.Installation"));
            Assert.False(await Installation.SqlAsync<bool>(copy, "SELECT MaintenanceOn FROM ops.Installation"));
            Assert.Equal(1, await Installation.SqlAsync<int>(copy, "SELECT COUNT(*) FROM audit.Entry WHERE Entity = 'Setting' AND EntityId = N'connection'"));
            await ChangeDatabaseAsync(original.Database);
            Assert.False(await Installation.SqlAsync<bool>(original.Database, "SELECT MaintenanceOn FROM ops.Installation"));
            Assert.Equal(new ConnectionSettings(original, new SqlTarget(original.Server, copy), ConnectionState.Confirmed), _context.Files.ReadConnection());
        }
        finally
        {
            _context.Files.Write(new ConnectionSettings(original, null, ConnectionState.Confirmed));
            await Installation.ExecuteAsync("master",
                $"IF DB_ID(N'{copy}') IS NOT NULL BEGIN ALTER DATABASE [{copy}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{copy}]; END;");
            File.Delete(backup);
        }
    }

    private async Task ChangeDatabaseAsync(string database)
    {
        await new Verification(_context).WaitForSiteAsync(Token);
        using var client = Client(signIn: true);
        var page = new Uri(new Uri(_context.SiteUrl), "/admin/connessione");
        using var form = await client.GetAsync(page, Token);
        form.EnsureSuccessStatusCode();
        var cookie = Assert.Single(form.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-", cookie, StringComparison.Ordinal);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        var token = System.Text.RegularExpressions.Regex.Match(
            await form.Content.ReadAsStringAsync(Token), "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

        using var request = new HttpRequestMessage(HttpMethod.Post, page + "?handler=Change")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Server"] = _context.Answers.SqlServer,
                ["Database"] = database,
                ["__RequestVerificationToken"] = token,
            }),
        };
        request.Headers.Add("Cookie", cookie.Split(';')[0]);
        using var response = await client.SendAsync(request, Token);
        Assert.Contains("si riavvia", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);

        // The application stops by itself, IIS starts it again and the new connection is confirmed.
        var limit = Stopwatch.StartNew();
        while (_context.Files.ReadConnection() is not { State: ConnectionState.Confirmed } settings || settings.Current.Database != database)
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(60), "The new connection was not confirmed within a minute.");
            await Task.Delay(500, Token);
            await new Verification(_context).WaitForSiteAsync(Token);
        }
    }

    [Fact]
    [Trait("Req", "SEC-12")]
    public void An_untrusted_sql_certificate_is_refused_unless_accepted()
    {
        RequirePackage();
        var strict = installation.NewContext("TI-Test-strict", a => a with { AllowUntrustedSqlCertificate = false });
        var problem = Assert.Single(new DatabaseStep(strict, "").Check());
        Assert.Contains("non è attendibile", problem, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task Without_rights_on_sql_server_the_administrator_gets_a_script_and_setup_continues_afterwards()
    {
        RequirePackage();
        // The accounts of the main installation exist already, so the script has valid logins to create.
        var folder = Directory.CreateTempSubdirectory("TI-Test-");
        var context = new SetupContext(_context.Answers with { Database = TestData.TestDatabase.NewName() }, _context.Payload);
        try
        {
            var step = new DatabaseStep(context, folder.FullName, assumeNoRights: true);
            var problem = Assert.Single(step.Check());
            var file = Path.Combine(folder.FullName, DatabaseStep.ScriptName);
            Assert.Contains(file, problem, StringComparison.Ordinal);
            var installationId = context.InstallationId;

            // What the administrator does. Twice: the script can be repeated.
            await using (var connection = new SqlConnection(InstallationFiles.ConnectionString(context.Answers.Sql with { Database = "master" }, true) + ";Pooling=false"))
            {
                await connection.OpenAsync(Token);
                var script = await File.ReadAllTextAsync(file, Token);
                await InstallationScript.RunAsync(connection, script, Token);
                await InstallationScript.RunAsync(connection, script, Token);
            }

            // Another run of Setup recognises the database prepared for this server and adopts it.
            var second = new SetupContext(context.Answers, _context.Payload);
            Assert.NotEqual(installationId, second.InstallationId);
            Assert.Empty(new DatabaseStep(second, folder.FullName, assumeNoRights: true).Check());
            Assert.Equal(installationId, second.InstallationId);

            // Once it has been used it belongs to an installation, and Setup keeps away from it.
            await Installation.ExecuteAsync(context.Answers.Database,
                "INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId) VALUES (1, SYSUTCDATETIME(), 'S', N'x', 'x', 'x', N'1', N'1');");
            Assert.Contains("appartiene già", Assert.Single(new DatabaseStep(second, folder.FullName).Check()), StringComparison.Ordinal);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Installation.ExecuteAsync("master",
                $"IF DB_ID(N'{context.Answers.Database}') IS NOT NULL BEGIN ALTER DATABASE [{context.Answers.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{context.Answers.Database}]; END;");
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-11")]
    public async Task A_script_that_stopped_or_was_made_for_other_accounts_is_completed()
    {
        RequirePackage();
        var folder = Directory.CreateTempSubdirectory("TI-Test-");
        // The first attempt used the wrong account for the site.
        var wrong = new SetupContext(_context.Answers with { Database = TestData.TestDatabase.NewName(), TestEnvironment = false }, _context.Payload);
        var options = new InstallationScriptOptions(
            wrong.Answers.Database, _context.JobsLogin, _context.JobsLogin, wrong.InstallationId, Environment.MachineName, false);
        var batches = InstallationScript.Build(options).Split("GO\r\n");
        try
        {
            await using var connection = new SqlConnection(InstallationFiles.ConnectionString(wrong.Answers.Sql with { Database = "master" }, true) + ";Pooling=false");
            await connection.OpenAsync(Token);

            // Everything but the last part, which registers the installation.
            var last = Array.FindLastIndex(batches, b => b.Contains("INSERT INTO ops.Installation", StringComparison.Ordinal));
            await InstallationScript.RunAsync(connection, string.Join("GO\r\n", batches[..last]), Token);
            Assert.Empty(new DatabaseStep(wrong, folder.FullName).Check());
            await InstallationScript.RunAsync(connection, InstallationScript.Build(options), Token);

            var right = new SetupContext(wrong.Answers with { TestEnvironment = true }, _context.Payload);
            Assert.Single(new DatabaseStep(right, folder.FullName, assumeNoRights: true).Check()); // Prepared, but not for these accounts.
            var step = new DatabaseStep(right, folder.FullName);
            Assert.Empty(step.Check());
            step.Apply();

            Assert.Equal(wrong.InstallationId, right.InstallationId);
            Assert.Empty(new DatabaseStep(right, folder.FullName, assumeNoRights: true).Check());
            Assert.Equal($"ti_jobs:{_context.JobsLogin},ti_web:{_context.WebLogin}", await Installation.SqlAsync<string>(right.Answers.Database,
                """
                SELECT STRING_AGG(CONCAT(r.name, ':', u.name), ',') WITHIN GROUP (ORDER BY r.name) FROM sys.database_role_members m
                JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                JOIN sys.database_principals u ON u.principal_id = m.member_principal_id WHERE r.name LIKE 'ti[_]%'
                """));
            Assert.True(await Installation.SqlAsync<bool>(right.Answers.Database, "SELECT IsTestCopy FROM ops.Installation"));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Installation.ExecuteAsync("master",
                $"IF DB_ID(N'{wrong.Answers.Database}') IS NOT NULL BEGIN ALTER DATABASE [{wrong.Answers.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{wrong.Answers.Database}]; END;");
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task A_database_with_other_tables_is_refused()
    {
        RequirePackage();
        var context = new SetupContext(_context.Answers with { Database = TestData.TestDatabase.NewName() }, _context.Payload);
        await Installation.ExecuteAsync("master", $"CREATE DATABASE [{context.Answers.Database}];");
        try
        {
            await Installation.ExecuteAsync(context.Answers.Database, "CREATE TABLE dbo.Fatture (Id int);");
            Assert.Contains("altre tabelle", Assert.Single(new DatabaseStep(context, "").Check()), StringComparison.Ordinal);
        }
        finally
        {
            await Installation.ExecuteAsync("master", $"DROP DATABASE [{context.Answers.Database}];");
        }
    }

    [Fact]
    [Trait("Req", "FR-070")]
    public async Task A_failure_half_way_leaves_the_server_as_it_was()
    {
        RequirePackage();
        var context = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20]);
        var steps = Program.StepsFor(context, "").TakeWhile(s => s.Id != "task").Append(new FailingStep()).ToList();
        using var log = new StringWriter();
        try
        {
            var outcome = new SetupEngine(steps, new SetupJournal(context.JournalPath), log).Install(planOnly: false);

            Assert.True(outcome == SetupOutcome.RolledBack, log.ToString());
            Assert.False(Directory.Exists(context.Answers.InstallDirectory));
            Assert.False(Directory.Exists(context.Answers.DataDirectory));
            Assert.False(EventLog.SourceExists(context.Answers.SiteName));
            var configuration = await File.ReadAllTextAsync(Path.Combine(Environment.SystemDirectory, "inetsrv", "config", "applicationHost.config"), Token);
            Assert.DoesNotContain(context.Answers.SiteName, configuration, StringComparison.OrdinalIgnoreCase);
            // The database stays, empty: Setup never deletes one. The next run uses it again.
            Assert.Empty(new DatabaseStep(context, "").Check());
        }
        finally
        {
            await Installation.RemoveFromSqlAsync(context);
        }
    }

    private async Task FaultAsync(string id, Action provoke, Action repair, string? alsoAffected = null)
    {
        provoke();
        try
        {
            // Only its own check may fail: this also proves that the previous fault has been repaired.
            // Nothing about IIS, files of the program or events can change what the scheduled task does: it is not run for those faults.
            string[] except = id is "redirect" or "site" or "signin" or "events" or "group" or "permissions" ? ["jobs", "sqlsignin"] : [];
            var failed = await FailedUntilAsync(ids => ids.Contains(id) && ids.All(f => f == id || f == alsoAffected), except);
            Assert.True(failed.Contains(id), $"The fault of \"{id}\" was not detected.");
            if (!failed.All(f => f == id || f == alsoAffected))
            {
                Assert.Fail($"The fault of \"{id}\" was also reported by: {string.Join(", ", failed)}.{Environment.NewLine}{await DiagnoseAsync()}");
            }
        }
        finally
        {
            repair();
        }
    }

    /// <summary>Windows ignores a start while the run before is still there, and says that all is well.</summary>
    [Fact]
    [Trait("Req", "FR-075")]
    public async Task A_run_that_is_still_ending_is_not_taken_for_a_fault()
    {
        RequirePackage();
        await using var holder = new SqlConnection(new SqlConnectionStringBuilder(TestData.TestDatabase.ServerConnectionString) { InitialCatalog = _context.Answers.Database, Pooling = false }.ConnectionString);
        await holder.OpenAsync(Token);
        await using var hold = (SqlTransaction)await holder.BeginTransactionAsync(Token);
        await using (var command = new SqlCommand("SELECT COUNT(*) FROM ops.JobRun WITH (TABLOCKX, HOLDLOCK)", holder, hold))
        {
            await command.ExecuteScalarAsync(Token); // Nobody can write here: the run cannot end.
        }

        Run("schtasks.exe", "/Run", "/TN", _context.TaskName);
        await Task.Delay(TimeSpan.FromSeconds(1), Token);
        var everythingElse = (await new Verification(_context).RunAsync(Token, "jobs", "sqlsignin")).Select(r => r.Id).Append("sqlsignin").ToArray();
        var verification = new Verification(_context).RunAsync(Token, everythingElse);
        await Task.Delay(TimeSpan.FromSeconds(3), Token);
        Run("schtasks.exe", "/End", "/TN", _context.TaskName);
        await hold.RollbackAsync(Token);

        Assert.Equal(("jobs", CheckStatus.Passed), Assert.Single(await verification) is var jobs ? (jobs.Id, jobs.Status) : default);
    }

    // IIS applies a change of configuration after a moment.
    private async Task<List<string>> FailedUntilAsync(Predicate<List<string>> expected, params string[] except)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            var failed = (await VerifyAsync(except)).Where(r => r.Status == CheckStatus.Failed).Select(r => r.Id).ToList();
            if (expected(failed) || limit.Elapsed > TimeSpan.FromSeconds(15))
            {
                return failed;
            }

            await Task.Delay(500, Token);
        }
    }

    /// <summary>What an administrator would look at when the site does not work: its answer, its log and the event log.</summary>
    private async Task<string> DiagnoseAsync()
    {
        var text = new System.Text.StringBuilder();
        using var client = Client(signIn: false);
        using var answer = await client.GetAsync(new Uri(_context.SiteUrl + "/health/live"), Token);
        // The page of IIS says which module has refused and why, after a long style sheet.
        var body = System.Text.RegularExpressions.Regex.Replace(await answer.Content.ReadAsStringAsync(Token), "(?s)<style.*?</style>|<[^>]+>|&nbsp;|\\s+", " ");
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"/health/live: {(int)answer.StatusCode} {answer.ReasonPhrase}: {System.Text.RegularExpressions.Regex.Replace(body, " +", " ")[..Math.Min(1_500, System.Text.RegularExpressions.Regex.Replace(body, " +", " ").Length)]}");
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss} now");
        foreach (var file in new DirectoryInfo(_context.Files.LogsDirectory).EnumerateFiles())
        {
            using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            foreach (var line in (await reader.ReadToEndAsync(Token)).Split('\n').TakeLast(15))
            {
                text.AppendLine(line[..Math.Min(1_500, line.Length)]);
            }
        }

        foreach (var name in (string[])["Application", "System"])
        {
            using var log = new EventLog(name);
            foreach (var entry in log.Entries.Cast<EventLogEntry>().Where(e => e.TimeGenerated > DateTime.Now.AddMinutes(-5)
                && (e.Source.Contains("AspNetCore", StringComparison.OrdinalIgnoreCase) || e.Source is ".NET Runtime" or "Application Error" or "Microsoft-Windows-WAS")).TakeLast(12))
            {
                text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{entry.TimeGenerated:HH:mm:ss} {entry.Source} {entry.EntryType}: {entry.Message[..Math.Min(600, entry.Message.Length)]}");
            }
        }

        return text.ToString();
    }

    private Task<IReadOnlyList<CheckResult>> VerifyAsync(params string[] except) => new Verification(_context).RunAsync(Token, except);

    private static void RequirePackage() => Assert.SkipWhen(Installation.Package is null, "TI_PACKAGE is not set.");

    private static void Sql(string database, string statement) => Installation.ExecuteAsync(database, statement).GetAwaiter().GetResult();

    private static void AppCmd(params string[] arguments) => Run(Path.Combine("inetsrv", "appcmd.exe"), arguments);

    /// <summary>With the pool stopped, like Setup does: changes to a site that is starting may leave it unavailable.</summary>
    private static void Reconfigure(string name, string section, string change)
    {
        StopPool(name);
        AppCmd("set", "config", name, section, change, "/commit:apphost");
        AppCmd("start", "apppool", $"/apppool.name:{name}");
    }

    /// <summary>A recycle keeps the old process alive while the new one starts: here the old one must be gone.</summary>
    private static void StopPool(string name)
    {
        AppCmd("stop", "apppool", $"/apppool.name:{name}");
        var limit = Stopwatch.StartNew();
        while (WorkersOf(name).Length > 0 && limit.Elapsed < TimeSpan.FromSeconds(30))
        {
            Thread.Sleep(200);
        }

        static string WorkersOf(string pool)
        {
            using var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "inetsrv", "appcmd.exe"), ["list", "wp", $"/apppool.name:{pool}"])
            { CreateNoWindow = true, RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }
    }

    private static void Run(string tool, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), arguments) { CreateNoWindow = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static void Grant(DirectoryInfo directory, SecurityIdentifier account, FileSystemRights rights, bool add)
    {
        var security = directory.GetAccessControl();
        var rule = new FileSystemAccessRule(
            account, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow);
        if (add)
        {
            security.AddAccessRule(rule);
        }
        else
        {
            security.RemoveAccessRule(rule);
        }

        directory.SetAccessControl(security);
    }

    private HttpClient Client(bool signIn) => Client(_context, signIn);

    internal static HttpClient Client(SetupContext context, bool signIn) => new(new SocketsHttpHandler
    {
        Credentials = signIn ? CredentialCache.DefaultCredentials : null,
        UseProxy = false,
        AllowAutoRedirect = false,
        // "localhost" may mean ::1, where IIS answers 400 because the site listens only on 127.0.0.1.
        ConnectCallback = async (connection, token) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, connection.DnsEndPoint.Port, token);
            return new NetworkStream(socket, ownsSocket: true);
        },
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == context.Answers.CertificateThumbprint,
        },
    })
    { Timeout = TimeSpan.FromSeconds(60) };

    private sealed class FailingStep : ISetupStep
    {
        public string Id => "failing";
        public string Name => "A step that fails";

        public IReadOnlyList<string> Check() => [];

        public void Apply() => throw new InvalidOperationException("provoked");

        public void Undo()
        {
        }
    }
}
