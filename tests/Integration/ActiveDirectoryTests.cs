using System.DirectoryServices.Protocols;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using ToolsInventory.Application;
using ToolsInventory.Infrastructure.Ldap;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>
/// The real code of the directory, on this computer only: no domain is reached. What a domain answers is tried in
/// tests/Directory, against an invented one.
/// </summary>
public class ActiveDirectoryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-063")]
    [SupportedOSPlatform("windows")]
    public async Task A_domain_controller_that_accepts_and_never_answers_is_left_soon()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The connection is made by Windows.");
        using var server = new FakeDomainController(isSilent: true);
        var directory = new ActiveDirectory(new Loopback(server.Port)) { Limit = TimeSpan.FromSeconds(3) };
        await Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.PingAsync(Token).WaitAsync(TimeSpan.FromSeconds(30), Token));
    }

    /// <summary>The library cannot be interrupted: what has been left waiting keeps its thread, so there must not be too many.</summary>
    [Fact]
    [Trait("Req", "SEC-14")]
    [Trait("Req", "FR-063")]
    [SupportedOSPlatform("windows")]
    public async Task With_a_domain_controller_that_hangs_the_requests_do_not_pile_up()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The connection is made by Windows.");
        using var server = new FakeDomainController(isSilent: true);
        var directory = new ActiveDirectory(new Loopback(server.Port)) { Limit = TimeSpan.FromSeconds(2), Together = 2 };
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.PingAsync(Token))));

        // Both are still there, although nobody waits for them any more: the next ones are refused at once.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var refused = await Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.PingAsync(Token));
        Assert.Contains("still waiting", refused.Message, StringComparison.Ordinal);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1);
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    [SupportedOSPlatform("windows")]
    public async Task A_request_that_ends_gives_its_place_back_also_when_it_fails()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The connection is made by Windows.");
        using var server = new FakeDomainController(isSilent: false);
        var directory = new ActiveDirectory(new Loopback(server.Port)) { Together = 1 };
        for (var i = 0; i < 3; i++)
        {
            var error = await Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.PingAsync(Token));
            Assert.DoesNotContain("still waiting", error.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The two names come from the same place: the computer, and not the account that runs the import.</summary>
    [Fact]
    [Trait("Req", "FR-010")]
    [SupportedOSPlatform("windows")]
    public void The_short_name_of_the_domain_is_that_of_the_computer()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows knows it.");
        var joined = WindowsHost.JoinedDomain();
        Assert.Equal(new WindowsHost().Domain.Length == 0, joined is null);
        Assert.Equal(joined ?? Environment.UserDomainName, new WindowsHost().ShortDomain);
    }

    /// <summary>Whoever answers in place of the domain controller must not receive anything to reuse elsewhere.</summary>
    [Fact]
    [Trait("Req", "SEC-12")]
    [SupportedOSPlatform("windows")]
    public async Task Without_kerberos_the_sign_in_fails_and_ntlm_is_never_offered()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The connection is made by Windows.");
        using (var server = new FakeDomainController(isSilent: false))
        {
            await Assert.ThrowsAsync<DirectoryUnavailableException>(() => new ActiveDirectory(new Loopback(server.Port)).PingAsync(Token));
            Assert.True(server.HasReceived("supportedSASLMechanisms"));
            Assert.False(server.HasReceived("NTLMSSP"));
        }

        // With the usual setting of Windows the same server does receive it: the check above can fail.
        using var control = new FakeDomainController(isSilent: false);
        using var connection = new LdapConnection(new LdapDirectoryIdentifier("127.0.0.1", control.Port)) { AuthType = AuthType.Negotiate };
        connection.SessionOptions.ProtocolVersion = 3;
        Assert.Throws<LdapException>(connection.Bind);
        Assert.True(control.HasReceived("NTLMSSP"));
    }
    /// <summary>In a domain that shows less than usual to ordinary accounts, this attribute is the one that goes missing.</summary>
    [Theory]
    [Trait("Req", "FR-010")]
    [SupportedOSPlatform("windows")]
    [InlineData("512", true)]
    [InlineData("514", false)]
    [InlineData(null, null)]
    public void An_account_whose_state_cannot_be_read_is_never_taken_for_enabled(string? state, bool? enabled)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "SIDs are read by Windows.");
        var entry = Entry(state);
        if (enabled is null)
        {
            Assert.Throws<DirectoryUnavailableException>(() => new ActiveDirectory().ToPerson(entry));
        }
        else
        {
            Assert.Equal(enabled, new ActiveDirectory().ToPerson(entry).Enabled);
        }
    }

    /// <summary>The library has no public way of making an answer.</summary>
    private static SearchResultEntry Entry(string? state)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var attributes = (SearchResultAttributeCollection)Activator.CreateInstance(typeof(SearchResultAttributeCollection), nonPublic: true)!;
        var add = typeof(SearchResultAttributeCollection).GetMethod("Add", any, [typeof(string), typeof(DirectoryAttribute)])!;
        Add("objectguid", new byte[16]);
        Add("objectsid", [1, 1, 0, 0, 0, 0, 0, 5, 7, 0, 0, 0]);
        Add("displayname", "Persona"u8.ToArray());
        Add("samaccountname", "persona"u8.ToArray());
        if (state is not null)
        {
            Add("useraccountcontrol", Encoding.UTF8.GetBytes(state));
        }

        return (SearchResultEntry)Activator.CreateInstance(typeof(SearchResultEntry), any, null, ["CN=Persona", attributes], null)!;

        void Add(string name, byte[] value) => add.Invoke(attributes, [name, new DirectoryAttribute(name, value)]);
    }

    [SupportedOSPlatform("windows")]
    private sealed class Loopback(int port) : IDirectoryHost
    {
        private readonly WindowsHost _windows = new();

        public string Domain => "127.0.0.1";

        public string ShortDomain => "SIM";

        public int Port => port;

        public void Protect(LdapSessionOptions options) => _windows.Protect(options);

        public string SidText(byte[] sid) => _windows.SidText(sid);

        public byte[]? SidBytes(string sid) => _windows.SidBytes(sid);
    }
}
