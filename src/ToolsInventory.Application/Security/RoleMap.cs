using System.Text.RegularExpressions;

namespace ToolsInventory.Application.Security;

/// <summary>Maps group SIDs to application roles. A role without a group is held by nobody (SEC-02).</summary>
public sealed partial class RoleMap
{
    private readonly Dictionary<AppRole, string> _groupSids;

    public RoleMap(IReadOnlyDictionary<AppRole, string> groupSids)
    {
        ArgumentNullException.ThrowIfNull(groupSids);
        foreach (var (role, sid) in groupSids)
        {
            if (!SidPattern().IsMatch(sid))
            {
                throw new ArgumentException($"The group of role {role} is not a valid SID.", nameof(groupSids));
            }
        }

        if (!groupSids.ContainsKey(AppRole.Administrator))
        {
            throw new ArgumentException("The administrators group is not configured.", nameof(groupSids));
        }

        _groupSids = new Dictionary<AppRole, string>(groupSids);
    }

    public IReadOnlySet<AppRole> RolesFor(IEnumerable<string> userGroupSids)
    {
        var groups = userGroupSids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _groupSids.Where(entry => groups.Contains(entry.Value)).Select(entry => entry.Key == AppRole.Manager ? AppRole.Operator : entry.Key).ToHashSet();
    }

    [GeneratedRegex(@"^S-1(-[0-9]{1,20}){2,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex SidPattern();
}
