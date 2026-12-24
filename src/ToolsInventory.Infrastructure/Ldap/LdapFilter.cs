using System.Globalization;
using System.Text;

namespace ToolsInventory.Infrastructure.Ldap;

/// <summary>Escaping of values inside an LDAP filter (RFC 4515): whatever is typed stays a value (SEC-05).</summary>
public static class LdapFilter
{
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is '*' or '(' or ')' or '\\' or < ' ' or '\x7f') // One byte each. The others are longer, and legal as they are.
            {
                result.Append(CultureInfo.InvariantCulture, $"\\{(int)c:x2}");
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    public static string Escape(ReadOnlySpan<byte> value)
    {
        var result = new StringBuilder(value.Length * 3);
        foreach (var b in value)
        {
            result.Append(CultureInfo.InvariantCulture, $"\\{b:x2}");
        }

        return result.ToString();
    }

    /// <summary>For DOMAIN\name, name or name@domain. Null for another domain: the same name there is another person.</summary>
    public static string? ForLogin(string login, params string[] ourDomain)
    {
        ArgumentNullException.ThrowIfNull(login);
        var (domain, name) = login.Split('\\', 2) is [var before, var after] ? (before, after) : (null, login);
        return domain is not null && !ourDomain.Contains(domain, StringComparer.OrdinalIgnoreCase) ? null
            : $"({(name.Contains('@', StringComparison.Ordinal) ? "userPrincipalName" : "sAMAccountName")}={Escape(name)})";
    }
}
