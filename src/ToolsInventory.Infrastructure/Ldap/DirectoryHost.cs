using System.DirectoryServices.Protocols;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace ToolsInventory.Infrastructure.Ldap;

/// <summary>
/// What <see cref="ActiveDirectory"/> asks to the computer it runs on. In production there is only <see cref="WindowsHost"/>; the
/// tests against an invented domain run on Linux, where these few things are done in another way (DEC-122).
/// </summary>
internal interface IDirectoryHost
{
    /// <summary>DNS name of the domain. Empty outside a domain.</summary>
    string Domain { get; }

    /// <summary>The same domain before the backslash of a login.</summary>
    string ShortDomain { get; }

    int Port => 389;

    /// <summary>Signs and encrypts the connection, which is not open yet.</summary>
    void Protect(LdapSessionOptions options);

    string SidText(byte[] sid);

    /// <summary>Null when the text is not a SID.</summary>
    byte[]? SidBytes(string sid);
}

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsHost : IDirectoryHost
{
    public string Domain => IPGlobalProperties.GetIPGlobalProperties().DomainName;

    /// <summary>Of the computer, like <see cref="Domain"/>. The one of the account is another when the import is run by a local account.</summary>
    public string ShortDomain => JoinedDomain() ?? Environment.UserDomainName;

    public void Protect(LdapSessionOptions options)
    {
        options.Signing = true;
        options.Sealing = true;
    }

    public string SidText(byte[] sid) => new SecurityIdentifier(sid, 0).Value;

    public byte[]? SidBytes(string sid)
    {
        try
        {
            var identifier = new SecurityIdentifier(sid);
            var bytes = new byte[identifier.BinaryLength];
            identifier.GetBinaryForm(bytes, 0);
            return bytes;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Asked to this computer, not to the domain. Null outside a domain.</summary>
    internal static string? JoinedDomain()
    {
        const int domain = 3;
        if (NetGetJoinInformation(null, out var name, out var status) != 0)
        {
            return null;
        }

        try
        {
            return status == domain ? Marshal.PtrToStringUni(name) : null;
        }
        finally
        {
            _ = NetApiBufferFree(name);
        }
    }

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int NetGetJoinInformation(string? server, out nint name, out int status);

    [LibraryImport("netapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int NetApiBufferFree(nint buffer);
}
