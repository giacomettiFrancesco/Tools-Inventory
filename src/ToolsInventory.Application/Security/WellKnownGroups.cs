using System.Text.RegularExpressions;

namespace ToolsInventory.Application.Security;

/// <summary>
/// Groups that, in practice, hold every account of the domain or every authenticated principal.
/// Giving an application role to one of these would grant that role to everyone, so it is refused (SEC-02).
/// </summary>
public static partial class WellKnownGroups
{
    // Everyone, Anonymous, Network, Interactive, Authenticated Users, This Organization, the NTLM / local-account contexts, what
    // a domain controller adds to every sign-in (S-1-18), and the built-in Users / Guests / Pre-Windows 2000 groups: each is held by
    // far more people than a role should be.
    private static readonly HashSet<string> Universal = new(StringComparer.OrdinalIgnoreCase)
    {
        "S-1-1-0", "S-1-5-7", "S-1-5-2", "S-1-5-4", "S-1-5-11", "S-1-5-15", "S-1-5-113", "S-1-5-114", "S-1-18-1", "S-1-18-2",
        "S-1-5-32-545", "S-1-5-32-546", "S-1-5-32-554",
    };

    /// <summary>True for a group every (or almost every) member of the domain belongs to.</summary>
    public static bool IsTooBroad(string sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        return Universal.Contains(sid) || PrimaryDomainGroup().IsMatch(sid);
    }

    /// <summary>
    /// True for the groups that every Windows computer has, such as Administrators. Those found in the directory are of the domain
    /// controllers, while a sign-in to this server carries those of this server: the role would go to other people.
    /// </summary>
    public static bool IsBuiltIn(string sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        return sid.StartsWith("S-1-5-32-", StringComparison.OrdinalIgnoreCase);
    }

    // Domain Users (513), Domain Guests (514), Domain Computers (515): the primary group of every domain member.
    [GeneratedRegex(@"^S-1-5-21(-[0-9]{1,10}){3}-51[345]$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PrimaryDomainGroup();
}
