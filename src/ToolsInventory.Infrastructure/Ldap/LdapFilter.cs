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
            if (c is '*' or '(' or ')' or '\\' || char.IsControl(c))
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
}
