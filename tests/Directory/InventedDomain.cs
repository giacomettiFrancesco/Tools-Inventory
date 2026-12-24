using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Text.Json;
using ToolsInventory.Infrastructure.Ldap;
using Xunit;

namespace ToolsInventory.Tests.Directory;

/// <summary>An account or a group as the domain itself knows it, written by content.py.</summary>
public sealed record Known(string Sid, Guid ObjectGuid);

/// <summary>
/// The domain that provision.sh builds on a machine thrown away at the end. The credentials are the Kerberos ticket of the
/// process, as in production they are those of the service account.
/// </summary>
internal static class InventedDomain
{
    /// <summary>No real domain can end like this: these tests can never reach one by mistake (DEC-014).</summary>
    private const string OnlySuffix = ".example.invalid";

    private static readonly Dictionary<string, Known> All = Read();

    private static string Name => Environment.GetEnvironmentVariable("TI_TEST_DIRECTORY") ?? "";

    /// <summary>More people than one request asks for.</summary>
    public static IReadOnlyList<Guid> ManyPeople => [.. All.Where(k => k.Key.StartsWith("persona", StringComparison.Ordinal)).Select(k => k.Value.ObjectGuid)];

    public static ActiveDirectory Open()
    {
        Assert.SkipWhen(Name.Length == 0, "Only against the invented domain of directory.yml.");
        Assert.EndsWith(OnlySuffix, Name, StringComparison.Ordinal);
        return new ActiveDirectory(new LinuxHost(Name));
    }

    public static Known Get(string name) => All[name];

    private static Dictionary<string, Known> Read() => Environment.GetEnvironmentVariable("TI_TEST_DIRECTORY_CONTENT") is { Length: > 0 } file
        ? JsonSerializer.Deserialize<Dictionary<string, Known>>(File.ReadAllText(file), JsonSerializerOptions.Web)!
        : [];

    /// <summary>
    /// The library has no switch for signing and encryption here: they are asked with LDAPSASL_SECPROPS. SIDs are read by Windows
    /// only, so here they are read by hand.
    /// </summary>
    private sealed class LinuxHost(string domain) : IDirectoryHost
    {
        private const int HeaderLength = 8;

        public string Domain => domain;

        public string ShortDomain => "TIPROVA";

        public void Protect(LdapSessionOptions options)
        {
        }

        public string SidText(byte[] sid) =>
            string.Join('-', ["S", "1", Text(sid[HeaderLength - 1]), .. Enumerable.Range(0, sid[1]).Select(i => Text(BitConverter.ToUInt32(sid, HeaderLength + (4 * i))))]);

        public byte[]? SidBytes(string sid)
        {
            if (sid.Split('-') is not ["S", "1", var authority, .. var parts] || !parts.Append(authority).All(p => uint.TryParse(p, CultureInfo.InvariantCulture, out _)))
            {
                return null;
            }

            return
            [
                1, (byte)parts.Length, 0, 0, 0, 0, 0, byte.Parse(authority, CultureInfo.InvariantCulture),
                .. parts.SelectMany(p => BitConverter.GetBytes(uint.Parse(p, CultureInfo.InvariantCulture))),
            ];
        }

        private static string Text(uint number) => number.ToString(CultureInfo.InvariantCulture);
    }
}
