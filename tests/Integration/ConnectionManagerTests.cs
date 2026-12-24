using System.Runtime.Versioning;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ToolsInventory.Application.Administration;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Administration;
using ToolsInventory.Infrastructure.Ldap;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

[Trait("Req", "FR-064")]
public sealed class ConnectionManagerTests : IAsyncLifetime
{
    private static readonly string Server = new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString).DataSource;
    private readonly string _folder = Directory.CreateTempSubdirectory("TI-Test-").FullName;
    private InventoryDatabase _current = null!;
    private InventoryDatabase _other = null!;
    private InstallationFiles _files = null!;
    private int _restarts;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static HostSettings Host => new()
    {
        InstallationId = InventoryDatabase.Server.InstallationId,
        ActivationEpoch = 1,
        AdministratorsGroupSid = "S-1-5-32-544",
        SiteHost = "strumenti.example.invalid",
        EventSource = "x",
        CertificateThumbprint = "x",
        SqlServer = Server,
        AllowedDnsSuffixes = ["example.invalid"],
        AllowedSqlPorts = [1433, 14330],
        TrustSqlCertificate = true,
        TestEnvironment = true,
    };

    public async ValueTask InitializeAsync()
    {
        _current = await InventoryDatabase.CreateAsync(null, Token);
        _other = await InventoryDatabase.CreateAsync(null, Token);
        _files = new InstallationFiles(_folder);
        Directory.CreateDirectory(_files.ConnectionDirectory);
        _files.Write(new ConnectionSettings(Target(_current), null, ConnectionState.Confirmed));
    }

    public async ValueTask DisposeAsync()
    {
        await _current.DisposeAsync();
        await _other.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    [Trait("Req", "SEC-16")]
    public void A_connection_file_that_points_elsewhere_is_not_followed()
    {
        var host = new HostSettings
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
        };
        ConnectionManager.EnsureAllowed(new ConnectionSettings(new SqlTarget("sql02.example.invalid", "X"), null, ConnectionState.Confirmed), host);
        Assert.Throws<InvalidOperationException>(() => ConnectionManager.EnsureAllowed(
            new ConnectionSettings(new SqlTarget("sql.altrove.example,14333", "X"), null, ConnectionState.Confirmed), host));
    }

    [Fact]
    public async Task A_database_of_the_same_installation_is_accepted()
    {
        SkipWithoutWindowsSignIn();
        var test = await TestAsync(_other);
        Assert.Empty(test.Problems);
        Assert.NotNull(test.Target);
        Assert.NotNull(test.Current);
        Assert.Contains(test.Warnings, w => w.Contains("certificato", StringComparison.Ordinal));

        // Left by a newer version that has been undone: it only added something, and this version works with it (DEC-063).
        await ExecuteAsync(_other, "INSERT INTO ops.MigrationHistory VALUES (N'29990101000000_Future', N'99')");
        Assert.Empty((await TestAsync(_other)).Problems);
    }

    [Theory]
    [Trait("Req", "SEC-15")]
    [InlineData("UPDATE ops.Installation SET InstallationId = NEWID()", "non appartiene")]
    [InlineData("DELETE FROM ops.Installation", "non appartiene")]
    [InlineData("UPDATE ops.Installation SET RetiredAt = SYSUTCDATETIME()", "ritirato")]
    [InlineData("DELETE FROM ops.MigrationHistory", "Lo schema")]
    [InlineData("INSERT INTO ops.MigrationHistory VALUES (N'29990101000000_Future_Breaking', N'99')", "Lo schema")]
    public async Task A_database_that_is_not_ours_or_not_compatible_is_refused(string change, string expected)
    {
        SkipWithoutWindowsSignIn();
        await ExecuteAsync(_other, change);
        Assert.Contains(expected, Assert.Single((await TestAsync(_other)).Problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId) VALUES (1, SYSUTCDATETIME(), 'S', N'x', 'x', 'x', N'1', N'1')")]
    [InlineData("UPDATE ops.Installation SET ActivationEpoch = 2")]
    public async Task An_older_copy_is_refused(string changeAfterTheCopy)
    {
        SkipWithoutWindowsSignIn();
        await ExecuteAsync(_current, changeAfterTheCopy);
        Assert.Contains("copia più vecchia", Assert.Single((await TestAsync(_other)).Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_foreign_or_missing_database_is_refused_without_technical_details()
    {
        SkipWithoutWindowsSignIn();
        var missing = await Manager().TestAsync(new DatabaseTarget(Server, "NonEsiste"), Token);
        var foreign = await Manager().TestAsync(new DatabaseTarget(Server, "master"), Token);
        Assert.DoesNotContain("NonEsiste", Assert.Single(missing.Problems), StringComparison.Ordinal);
        Assert.Contains("non appartiene", Assert.Single(foreign.Problems), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-16")]
    public async Task A_destination_that_is_not_allowed_is_refused_without_connecting()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var test = await Manager().TestAsync(new DatabaseTarget($"127.0.0.1,{port}", "X"), Token);

        Assert.Contains("non è ammessa", Assert.Single(test.Problems), StringComparison.Ordinal);
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task A_confirmed_change_stays_and_a_failed_one_goes_back_by_itself()
    {
        SkipWithoutWindowsSignIn();
        var manager = Manager();
        manager.Switch(new DatabaseTarget(Server, Target(_other).Database));
        Assert.Equal(1, _restarts);
        Assert.Equal(ConnectionState.Pending, _files.ReadConnection().State);

        var confirmed = await ConnectionManager.ConfirmAsync(_files, Host, TimeSpan.FromSeconds(20), Token);
        Assert.Equal((Target(_other), ConnectionState.Confirmed), (confirmed.Current, confirmed.State));
        Assert.Equal(confirmed, _files.ReadConnection());

        // The change had closed the old database: if it fails, the old one opens again by itself.
        await ExecuteAsync(_other, "UPDATE ops.Installation SET MaintenanceOn = 1, MaintenanceMessage = N'" + ChangeConnection.MaintenanceMessage + "'");
        manager.Switch(new DatabaseTarget(Server, "NonEsiste"));
        var restored = await ConnectionManager.ConfirmAsync(_files, Host, TimeSpan.FromSeconds(2), Token);
        Assert.Equal((Target(_other), ConnectionState.Confirmed), (restored.Current, restored.State));
        Assert.Equal(restored, _files.ReadConnection());
        await using var db = _other.NewContext();
        Assert.False(await db.Installations.Select(i => i.MaintenanceOn).SingleAsync(Token));
    }

    [Theory]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)] // The jobs read it at every run, and the antimalware whenever it changes.
    [InlineData(FileShare.None)]
    public async Task A_file_that_somebody_has_open_is_waited_for(FileShare share)
    {
        await FreeSoonAsync(_files.ConnectionFile, share, () => Manager().Switch(new DatabaseTarget(Server, "Nuovo")));
        await FreeSoonAsync(_files.ConnectionFile, share, () => Assert.Equal((1, "Nuovo"), (_restarts, _files.ReadConnection().Current.Database)));
    }

    /// <summary>The site reads it once, when it starts: without the password it would stay out of the database until it starts again.</summary>
    [Theory]
    [Trait("Req", "SEC-11")]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    [InlineData(FileShare.Read)] // Another reader, such as the site while Setup changes the password.
    [InlineData(FileShare.None)]
    [SupportedOSPlatform("windows")]
    public async Task A_password_file_that_somebody_has_open_is_waited_for(FileShare share)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The passwords are encrypted by Windows.");
        Directory.CreateDirectory(_files.SqlDirectory);
        var file = _files.PasswordOf(SqlAccount.Web);
        file.Write(new Dictionary<string, string> { ["sql01"] = "first" });
        await FreeSoonAsync(file.Path, share, () => Assert.Equal("first", file.Read("sql01")));
        await FreeSoonAsync(file.Path, share, () => file.Write(new Dictionary<string, string> { ["sql01"] = "second" }));
        Assert.Equal("second", file.Read("sql01"));
    }

    private static async Task FreeSoonAsync(string path, FileShare share, Action meanwhile)
    {
        var open = new FileStream(path, FileMode.Open, FileAccess.Read, share);
        var released = Task.Run(async () =>
        {
            await Task.Delay(400, Token);
            await open.DisposeAsync();
        }, Token);
        meanwhile();
        await released;
    }

    private static SqlTarget Target(InventoryDatabase database) =>
        new(Server, new SqlConnectionStringBuilder(database.ConnectionString).InitialCatalog);

    private static async Task ExecuteAsync(InventoryDatabase database, string statement)
    {
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync(statement, Token);
    }

    // The product only connects with the Windows identity; the container of the Linux job has none.
    private static void SkipWithoutWindowsSignIn() => Assert.SkipUnless(
        new SqlConnectionStringBuilder(TestDatabase.ServerConnectionString).IntegratedSecurity, "SQL Server without Windows sign-in.");

    private Task<ConnectionTest> TestAsync(InventoryDatabase database) =>
        Manager().TestAsync(new DatabaseTarget(Server, Target(database).Database), Token);

    private ConnectionManager Manager() => new(_files, Host, TimeProvider.System, () => _restarts++, NullLogger<ConnectionManager>.Instance);
}

/// <summary>The rules that need no database.</summary>
public class AdministrationRulesTests
{
    [Theory]
    [Trait("Req", "SEC-16")]
    [InlineData("sql02.example.invalid", true)]
    [InlineData("SQL02.EXAMPLE.INVALID,14330", true)]
    [InlineData("sql02.example.invalid,8080", false)]
    [InlineData("sql02.altro.invalid", false)]
    [InlineData("example.invalid.altro.it", false)]
    [InlineData("evilexample.invalid", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("10.0.0.5,1433", false)]
    [InlineData("[::1]", false)]
    [InlineData("localhost", false)]
    [InlineData(@"sql02.example.invalid\ISTANZA", false)]
    [InlineData("tcp:sql02.example.invalid", false)]
    [InlineData("sql02.example.invalid;User ID=sa", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("sql2.example.invalid,\u0663", false)] // A digit, but not one of ours.
    public void Only_destinations_allowed_by_setup_can_be_reached(string? server, bool allowed) =>
        Assert.Equal(allowed, ConnectionManager.IsAllowed(server, ConnectionManagerTests.Host));

    [Theory]
    [Trait("Req", "SEC-05")]
    [InlineData("Rossi", "Rossi")]
    [InlineData("*)(objectClass=*", @"\2a\29\28objectClass=\2a")]
    [InlineData(@"a\b", @"a\5cb")]
    [InlineData("a\0b", @"a\00b")]
    [InlineData("Niccolò", "Niccolò")]
    [InlineData("a\u0085b", "a\u0085b")] // A control character, but its byte alone would not be text.
    public void Ldap_values_cannot_change_the_filter(string value, string expected) => Assert.Equal(expected, LdapFilter.Escape(value));

    [Theory]
    [Trait("Req", "FR-050")]
    [InlineData("rossi", "(sAMAccountName=rossi)")]
    [InlineData("azienda\\rossi", "(sAMAccountName=rossi)")]
    [InlineData("azienda.example\\rossi", "(sAMAccountName=rossi)")]
    [InlineData("rossi@azienda.example", "(userPrincipalName=rossi@azienda.example)")]
    [InlineData("AZIENDA\\r*)(cn=*", "(sAMAccountName=r\\2a\\29\\28cn=\\2a)")]
    [InlineData("ALTRA\\rossi", null)]
    public void A_login_is_searched_only_in_our_domain(string login, string? expected) =>
        Assert.Equal(expected, LdapFilter.ForLogin(login, "AZIENDA", "azienda.example"));
}
