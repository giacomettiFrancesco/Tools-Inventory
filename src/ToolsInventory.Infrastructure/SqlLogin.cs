using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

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

    /// <summary>
    /// Where the next password of a server is kept while it is being changed: if everything stops in that moment, it is not lost.
    /// No name of a server contains a colon.
    /// </summary>
    public static string NextOf(string server) => "next:" + server;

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

    /// <summary>The role of each account, the only one it may have.</summary>
    public static string RoleOf(SqlAccount account) => account == SqlAccount.Web ? "ti_web" : "ti_jobs";

    /// <summary>
    /// What the current login has beyond what it needs, in words, or null. With more it could change what must never change, such as
    /// calibrations and audit log, or give itself the right to. The list is of what is expected: whatever else there is, also what a
    /// future version of SQL Server may invent, is reported. The parameter @role is that of the account.
    /// </summary>
    public const string ExcessQuery =
        """
        DECLARE @found TABLE (item nvarchar(300) COLLATE DATABASE_DEFAULT);
        INSERT INTO @found SELECT CONCAT(N'ruolo ', name) FROM sys.login_token WHERE type = 'SERVER ROLE' AND name <> 'public'
        INSERT INTO @found SELECT CONCAT(N'permesso ', mine.permission_name) FROM fn_my_permissions(NULL, 'SERVER') mine
            WHERE mine.permission_name NOT IN ('CONNECT SQL', 'VIEW ANY DATABASE')
                -- Everybody may have been allowed to look at more: it is not about this login.
                AND NOT (mine.permission_name LIKE 'VIEW %' AND EXISTS (SELECT 1 FROM sys.server_permissions p
                    WHERE p.grantee_principal_id = 2 AND p.class = 100 AND p.state IN ('G', 'W') AND p.permission_name COLLATE DATABASE_DEFAULT = mine.permission_name COLLATE DATABASE_DEFAULT))
        INSERT INTO @found SELECT CONCAT(N'permesso ', permission_name) FROM sys.server_permissions
            WHERE grantee_principal_id = SUSER_ID() AND state IN ('G', 'W') AND NOT (class = 100 AND permission_name IN ('CONNECT SQL', 'VIEW ANY DATABASE'))
        INSERT INTO @found SELECT CONCAT(N'proprietario del database ', name) FROM sys.databases WHERE owner_sid = SUSER_SID()
        INSERT INTO @found SELECT CONCAT(N'proprietario di ', name) FROM sys.server_principals WHERE owning_principal_id = SUSER_ID();
        IF DB_NAME() <> 'master'
        BEGIN
            INSERT INTO @found SELECT N'utente dbo' WHERE USER_NAME() = 'dbo'
            INSERT INTO @found SELECT CONCAT(N'ruolo ', name) FROM sys.user_token WHERE type = 'ROLE' AND name NOT IN ('public', @role)
            INSERT INTO @found SELECT CONCAT(N'permesso ', permission_name) FROM sys.database_permissions
                WHERE grantee_principal_id = DATABASE_PRINCIPAL_ID() AND state IN ('G', 'W') AND NOT (class = 0 AND permission_name = 'CONNECT')
            INSERT INTO @found SELECT CONCAT(N'permesso ', permission_name, N' al ruolo ', @role) FROM sys.database_permissions
                WHERE grantee_principal_id = DATABASE_PRINCIPAL_ID(@role) AND state IN ('G', 'W') AND NOT (class IN (1, 3) AND permission_name IN ('SELECT', 'INSERT', 'UPDATE', 'DELETE'))
            INSERT INTO @found SELECT CONCAT(N'proprietario di ', name) FROM sys.schemas WHERE principal_id = DATABASE_PRINCIPAL_ID()
            INSERT INTO @found SELECT CONCAT(N'proprietario di ', name) FROM sys.database_principals WHERE owning_principal_id = DATABASE_PRINCIPAL_ID()
            INSERT INTO @found SELECT CONCAT(N'proprietario di ', name) FROM sys.objects WHERE principal_id = DATABASE_PRINCIPAL_ID()
            -- Whatever the way in which it is given, for example to everybody.
            INSERT INTO @found SELECT CONCAT(N'permesso ', p.name) FROM (VALUES ('CONTROL'), ('ALTER'), ('ALTER ANY SCHEMA'), ('ALTER ANY USER'), ('ALTER ANY ROLE'), ('TAKE OWNERSHIP')) p(name)
                WHERE HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', p.name) = 1
            INSERT INTO @found SELECT CONCAT(N'permesso ', p.name, N' su ', t.name)
                FROM (VALUES ('audit.Entry'), ('app.Calibration'), ('app.CalibrationVoid'), ('app.CalibrationDocument'), ('app.InstrumentConditionChange')) t(name)
                CROSS JOIN (VALUES ('UPDATE'), ('DELETE'), ('ALTER'), ('CONTROL'), ('TAKE OWNERSHIP')) p(name) WHERE HAS_PERMS_BY_NAME(t.name, 'OBJECT', p.name) = 1;
        END;
        SELECT STRING_AGG(CAST(item AS nvarchar(max)), N', ') WITHIN GROUP (ORDER BY item) FROM @found;
        """;

    /// <summary>Runs <see cref="ExcessQuery"/> as the login of the connection.</summary>
    public static Task<string?> ExcessOfAsync(SqlConnection connection, SqlAccount account, int timeoutSeconds, CancellationToken cancellationToken) => AgainAfterDeadlockAsync(async () =>
    {
        await using var command = new SqlCommand(ExcessQuery, connection) { CommandTimeout = timeoutSeconds };
        command.Parameters.AddWithValue("@role", RoleOf(account));
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    });

    /// <summary>
    /// The catalogue of the instance is of everybody: while others create logins and databases, SQL Server may sacrifice whoever is
    /// only looking. It costs nothing to look again.
    /// </summary>
    internal static async Task<T> AgainAfterDeadlockAsync<T>(Func<Task<T>> read)
    {
        const int deadlock = 1205;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await read();
            }
            catch (SqlException error) when (error.Number == deadlock && attempt < 5)
            {
                // The other one has gone on meanwhile.
            }
        }
    }

    /// <summary>
    /// The password as SQL Server keeps it since version 2012, worked out here: the statement that sets it, which the traces of the
    /// instance may record, does not contain it.
    /// </summary>
    public static string HashOf(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(4);
        return $"0x0200{Convert.ToHexString(salt)}{Convert.ToHexString(SHA512.HashData([.. Encoding.Unicode.GetBytes(password), .. salt]))}";
    }
    /// <summary>What a refused sign-in with a password means, or null when it is about something else.</summary>
    /// <param name="number">Number of the error of SQL Server.</param>
    public static string? Explain(int number) => number switch
    {
        // SQL Server does not tell the cases apart, on purpose: not even that of a login that is locked.
        18456 or 18452 => "SQL Server ha rifiutato l'utente o la password. Se sono giusti, l'utente può essere bloccato per troppi tentativi sbagliati, oppure l'istanza accetta solo account di Windows (autenticazione mista spenta).",
        18470 => "l'utente di SQL Server è disattivato.",
        18486 => "l'utente di SQL Server è bloccato per troppi tentativi sbagliati.",
        18487 => "la password dell'utente di SQL Server è scaduta.",
        18488 => "la password dell'utente di SQL Server va cambiata prima di usarla.",
        _ => null,
    };
}
