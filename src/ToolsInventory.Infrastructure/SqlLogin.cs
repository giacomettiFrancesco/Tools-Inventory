using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace ToolsInventory.Infrastructure;

/// <summary>A login of SQL Server with its password. Not a record: its text must never contain the password.</summary>
public sealed class SqlLogin(string name, string password)
{
    public string Name { get; } = name;
    public string Password { get; } = password;

    public override string ToString() => Name;
}

/// <summary>Names of the logins of SQL Server used in place of the Windows accounts. Their passwords are elsewhere.</summary>
public sealed record SqlLoginNames(string Web, string Jobs);

/// <summary>The two identities of the application on SQL Server.</summary>
public enum SqlAccount
{
    Web = 1,
    Jobs,
}

/// <summary>
/// The password of one account, encrypted for this computer. The encryption makes a copy of the file useless elsewhere; on this
/// computer the permissions of the file, set by Setup, decide who can read it. Each password belongs to one server: it is never
/// sent to another one, whatever the connection file says (SEC-16).
/// </summary>
public sealed class SqlPasswordFile(string path)
{
    private static readonly byte[] Purpose = "ToolsInventory.SqlServer.Password.v1"u8.ToArray();

    public string Path { get; } = path;

    /// <summary>Null when there is none for this server, or it cannot be read here: another computer, or another account.</summary>
    public string? Read(string server) => OperatingSystem.IsWindows() ? ReadAll().GetValueOrDefault(server) : null;

    /// <summary>By server. Empty when nothing can be read.</summary>
    [SupportedOSPlatform("windows")]
    public IReadOnlyDictionary<string, string> ReadAll()
    {
        try
        {
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(Path), Purpose, DataProtectionScope.LocalMachine);
            return new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(clear) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    /// <summary>The permissions are those of the folder, closed to both accounts: Setup then opens the file to one of them.</summary>
    [SupportedOSPlatform("windows")]
    public void Write(IReadOnlyDictionary<string, string> passwords)
    {
        var temporary = Path + ".new";
        File.WriteAllBytes(temporary, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(passwords), Purpose, DataProtectionScope.LocalMachine));
        File.Move(temporary, Path, overwrite: true);
    }
}

/// <summary>What has to be known about signing in to SQL Server with a password.</summary>
public static class SqlSignIn
{
    /// <summary>As SQL Server names it in CONNECTIONPROPERTY('auth_scheme').</summary>
    public const string Password = "SQL";
    public const string Kerberos = "KERBEROS";

    /// <summary>The way that this installation must use: any other one is reported.</summary>
    public static string Expected(HostSettings? host) => host?.SqlLogins is null ? Kerberos : Password;

    /// <summary>
    /// 1 when the current login could change what must never change, such as calibrations and audit log, or give itself the right
    /// to. Belonging to a role is not all: rights can also be given one by one, and the owner of a database has them all.
    /// </summary>
    public const string TooPowerfulQuery =
        """
        SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin') = 1 OR IS_ROLEMEMBER('db_owner') = 1
            OR EXISTS (SELECT 1 FROM (VALUES ('CONTROL SERVER'), ('ALTER ANY LOGIN'), ('ALTER ANY DATABASE'), ('CREATE ANY DATABASE')) p(name) WHERE HAS_PERMS_BY_NAME(NULL, NULL, p.name) = 1)
            OR (DB_NAME() <> 'master' AND (EXISTS (SELECT 1 FROM (VALUES ('CONTROL'), ('ALTER'), ('ALTER ANY SCHEMA'), ('ALTER ANY USER'), ('ALTER ANY ROLE')) p(name) WHERE HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', p.name) = 1)
                OR EXISTS (SELECT 1 FROM (VALUES ('audit.Entry'), ('app.Calibration'), ('app.CalibrationVoid'), ('app.CalibrationDocument')) t(name) CROSS JOIN (VALUES ('UPDATE'), ('DELETE'), ('ALTER')) p(name)
                    WHERE HAS_PERMS_BY_NAME(t.name, 'OBJECT', p.name) = 1)))
            THEN 1 ELSE 0 END
        """;

    /// <summary>What a refused sign-in with a password means, or null when it is about something else.</summary>
    /// <param name="number">Number of the error of SQL Server.</param>
    public static string? Explain(int number) => number switch
    {
        // SQL Server does not tell the two cases apart, on purpose.
        18456 or 18452 => "SQL Server ha rifiutato l'utente o la password. Se sono giusti, l'istanza accetta solo account di Windows: va attivata l'autenticazione mista.",
        18470 => "l'utente di SQL Server è disattivato.",
        18486 => "l'utente di SQL Server è bloccato per troppi tentativi sbagliati.",
        18487 => "la password dell'utente di SQL Server è scaduta.",
        18488 => "la password dell'utente di SQL Server va cambiata prima di usarla.",
        _ => null,
    };
}
