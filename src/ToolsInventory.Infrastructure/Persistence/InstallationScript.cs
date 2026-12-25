using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ToolsInventory.Infrastructure.Persistence;

/// <param name="Database">Name of the database.</param>
/// <param name="WebLogin">The site: a Windows account, as DOMAIN\name, or a login of SQL Server, without the backslash.</param>
/// <param name="JobsLogin">The jobs, in the same way.</param>
/// <param name="InstallationId">Identifier of the new installation.</param>
/// <param name="ActiveHost">Name of the server being installed.</param>
/// <param name="IsTestCopy">Marks a test environment.</param>
/// <param name="SetupLogin">Who runs Setup without rights on SQL Server: may only read what Setup checks.</param>
/// <param name="ServerSettings">Answers of the server, as JSON, to propose them to another one.</param>
/// <param name="Existing">
/// The database already belongs to an installation: only accounts and roles, nothing about schema and data. The accounts
/// already there stay, because their server goes on working until the new one is activated.
/// </param>
/// <param name="KeepsAccounts">A change of schema for an installation in use, where another server may have other accounts.</param>
/// <param name="Passwords">What to do with the logins of SQL Server. Without effect on Windows accounts.</param>
public sealed record InstallationScriptOptions(
    string Database, string WebLogin, string JobsLogin, Guid InstallationId, string ActiveHost, bool IsTestCopy, string? SetupLogin = null, string? ServerSettings = null,
    bool Existing = false, bool KeepsAccounts = false, LoginPasswords Passwords = LoginPasswords.None);

public enum LoginPasswords
{
    /// <summary>The logins are already there.</summary>
    None,

    /// <summary>Whoever runs the script writes them at its beginning: it is a file, and must not contain any.</summary>
    Written,

    /// <summary>Given beside the script. A login that exists keeps its own.</summary>
    Given,

    /// <summary>Given beside the script. Also a login that exists gets the new one: it was made by Setup, and nobody knows its password.</summary>
    Replaced,

    /// <summary>Like the previous one for a login of somebody else, whose rules stay as they are.</summary>
    Changed,
}

/// <summary>The schema of a database beside what a version of the program needs.</summary>
public enum SchemaFit
{
    Good,

    /// <summary>Something is missing: a copy made before an update has been put back.</summary>
    Older,

    /// <summary>A later version of the program has changed it in a way that this one cannot live with.</summary>
    Newer,
}

/// <summary>
/// The one script that creates database, schema, accounts and permissions. Setup runs it when it has the rights,
/// otherwise the database administrator runs the same text. Repeatable: what already exists is left as it is.
/// </summary>
public static partial class InstallationScript
{
    /// <summary>Where the passwords go, in the form in which SQL Server keeps them.</summary>
    private const string WebHash = "<web>";
    private const string JobsHash = "<jobs>";

    private static readonly Lazy<IReadOnlyList<string>> Contained = new(() =>
    {
        using var db = ModelOnly();
        return [.. db.Database.GetMigrations()];
    });

    /// <summary>The migrations contained in this version of the program.</summary>
    public static IReadOnlyList<string> Migrations() => Contained.Value;

    /// <summary>Whether this version of the program can work on a database with these migrations. One that has more of them is good too, unless they break it.</summary>
    public static SchemaFit Fit(IReadOnlyCollection<string> applied) =>
        applied.Except(Migrations()).Any(IsBreaking) ? SchemaFit.Newer : Migrations().Except(applied).Any() ? SchemaFit.Older : SchemaFit.Good;

    /// <summary>
    /// A change of schema that the previous version of the program cannot live with says so in its name. All the others only
    /// add: going back to that version does not touch the database (Allegato C.2).
    /// </summary>
    public static bool IsBreaking(string migration)
    {
        ArgumentNullException.ThrowIfNull(migration);
        return migration.EndsWith("_Breaking", StringComparison.Ordinal);
    }

    public static bool IsValidDatabaseName(string? name) => name is not null && DatabaseName().IsMatch(name);

    public static string Build(InstallationScriptOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!IsValidDatabaseName(options.Database))
        {
            throw new ArgumentException("The database name is not valid.", nameof(options));
        }

        var script = new StringBuilder();
        script.AppendLine("-- Tools Inventory: creates database, schema, accounts and permissions.");
        script.AppendLine("-- Run it with sqlcmd or Management Studio as a member of sysadmin, or with the rights to create");
        script.AppendLine("-- databases and logins. It can be repeated. It never deletes any data.");
        script.AppendLine("SET NOCOUNT ON;").AppendLine("SET NOEXEC OFF;").AppendLine("GO"); // On again only if the passwords are missing.
        if (options.Passwords != LoginPasswords.None && !IsWindows(options.WebLogin))
        {
            script.AppendLine(LoginsScript(options.WebLogin, options.JobsLogin, options.Passwords)).AppendLine("GO"); // First: without passwords nothing is created.
        }

        script.AppendLine(CultureInfo.InvariantCulture, $"IF DB_ID({Text(options.Database)}) IS NULL CREATE DATABASE {Name(options.Database)};").AppendLine("GO");
        // Without row versions every reader would wait for every writer. Setup verifies it afterwards.
        script.AppendLine(CultureInfo.InvariantCulture,
            $"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = {Text(options.Database)} AND is_read_committed_snapshot_on = 0) ALTER DATABASE {Name(options.Database)} SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;").AppendLine("GO");
        // SQL Server Express closes a database as soon as nobody uses it: the first request after a pause would wait for it.
        script.AppendLine(CultureInfo.InvariantCulture,
            $"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = {Text(options.Database)} AND is_auto_close_on = 1) ALTER DATABASE {Name(options.Database)} SET AUTO_CLOSE OFF;").AppendLine("GO");
        string[] logins = options.SetupLogin is null ? [options.WebLogin, options.JobsLogin] : [options.WebLogin, options.JobsLogin, options.SetupLogin];
        foreach (var login in logins.Where(IsWindows))
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"IF SUSER_ID({Text(login)}) IS NULL CREATE LOGIN {Name(login)} FROM WINDOWS;").AppendLine("GO");
        }


        script.AppendLine(CultureInfo.InvariantCulture, $"USE {Name(options.Database)};").AppendLine("GO");
        // Needed by computed columns and filtered indexes. sqlcmd has it off by default.
        script.AppendLine("SET QUOTED_IDENTIFIER ON;").AppendLine("GO");
        if (!options.Existing)
        {
            script.AppendLine(SchemaScript()).AppendLine("GO");
            script.AppendLine(SchemaInstaller.PermissionsScript()).AppendLine("GO");
        }

        foreach (var (login, role) in ((string, string)[])[(options.WebLogin, "ti_web"), (options.JobsLogin, "ti_jobs")])
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"IF USER_ID({Text(login)}) IS NULL CREATE USER {Name(login)} FOR LOGIN {Name(login)};");
            if (!IsWindows(login))
            {
                // In a copy from another instance the user is there, but belongs to the login of that one.
                script.AppendLine(CultureInfo.InvariantCulture,
                    $"IF (SELECT sid FROM sys.database_principals WHERE name = {Text(login)}) <> SUSER_SID({Text(login)}) ALTER USER {Name(login)} WITH LOGIN = {Name(login)};");
            }

            script.AppendLine(CultureInfo.InvariantCulture, $"ALTER ROLE {role} ADD MEMBER {Name(login)};").AppendLine("GO");
        }

        if (options.SetupLogin is { } setup)
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"IF USER_ID({Text(setup)}) IS NULL AND ISNULL(IS_SRVROLEMEMBER('sysadmin', {Text(setup)}), 0) = 0 CREATE USER {Name(setup)} FOR LOGIN {Name(setup)};");
            script.AppendLine(CultureInfo.InvariantCulture, $"IF USER_ID({Text(setup)}) IS NOT NULL ALTER ROLE ti_setup ADD MEMBER {Name(setup)};").AppendLine("GO");
        }

        if (options.Existing)
        {
            return script.ToString().ReplaceLineEndings("\r\n");
        }

        if (!options.KeepsAccounts)
        {
            // After a correction of the answers the accounts of the first attempt must not keep their rights.
            script.AppendLine(CultureInfo.InvariantCulture,
                $"""
                DECLARE @remove nvarchar(max) = N'';
                SELECT @remove += N'ALTER ROLE ' + QUOTENAME(r.name) + N' DROP MEMBER ' + QUOTENAME(u.name) + N';'
                FROM sys.database_role_members m
                    JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                    JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
                WHERE (r.name = N'ti_web' AND u.name <> {Text(options.WebLogin)}) OR (r.name = N'ti_jobs' AND u.name <> {Text(options.JobsLogin)});
                EXEC (@remove);
                """).AppendLine("GO");
        }

        script.AppendLine(CultureInfo.InvariantCulture,
            $"""
            IF NOT EXISTS (SELECT 1 FROM ops.Installation)
                INSERT INTO ops.Installation (Id, InstallationId, IsTestCopy, ActiveHost, ActivationEpoch, MaintenanceOn)
                VALUES (1, '{options.InstallationId:D}', {(options.IsTestCopy ? 1 : 0)}, {Text(options.ActiveHost)}, 1, 0);
            UPDATE ops.Installation SET IsTestCopy = {(options.IsTestCopy ? 1 : 0)}
            WHERE InstallationId = '{options.InstallationId:D}' AND NOT EXISTS (SELECT 1 FROM audit.Entry);
            UPDATE ops.Installation SET ServerSettings = {(options.ServerSettings is null ? "ServerSettings" : Text(options.ServerSettings))} WHERE InstallationId = '{options.InstallationId:D}';
            """).AppendLine("GO");
        return script.ToString().ReplaceLineEndings("\r\n");
    }

    /// <param name="connection">Open.</param>
    /// <param name="script">Made by <see cref="Build"/>.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="passwords">Of the logins of site and jobs. SQL Server receives only what it would keep of them.</param>
    public static async Task RunAsync(SqlConnection connection, string script, CancellationToken cancellationToken, (string Web, string Jobs)? passwords = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        foreach (var batch in BatchSeparator().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            var text = passwords is { } given && batch.Contains(WebHash, StringComparison.Ordinal)
                ? batch.Replace(WebHash, SqlSignIn.HashOf(given.Web), StringComparison.Ordinal).Replace(JobsHash, SqlSignIn.HashOf(given.Jobs), StringComparison.Ordinal) : batch;
#pragma warning disable CA2100 // The whole text is built above from validated names and quoted literals.
            await using var command = new SqlCommand(text, connection) { CommandTimeout = 300 };
#pragma warning restore CA2100
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Only the two logins, in one batch and one transaction: both change, or none, and nothing after them can fail.</summary>
    /// <param name="web">Login of the site.</param>
    /// <param name="jobs">Login of the jobs.</param>
    /// <param name="passwords">What to do with them.</param>
    public static string LoginsScript(string web, string jobs, LoginPasswords passwords)
    {
        ArgumentNullException.ThrowIfNull(web);
        ArgumentNullException.ThrowIfNull(jobs);
        var script = new StringBuilder("SET XACT_ABORT ON;").AppendLine();
        if (passwords == LoginPasswords.Written)
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"-- Scrivi qui due password lunghe e diverse, per {web} e per {jobs}. Non salvare il file con le password.");
            script.AppendLine("DECLARE @webPassword nvarchar(128) = N'', @jobsPassword nvarchar(128) = N'';");
            script.AppendLine(CultureInfo.InvariantCulture, $"IF (SUSER_ID({Text(web)}) IS NULL AND @webPassword = N'') OR (SUSER_ID({Text(jobs)}) IS NULL AND @jobsPassword = N'')");
            script.AppendLine("BEGIN");
            script.AppendLine("    RAISERROR(N'Scrivi le due password all''inizio di questa parte, poi riesegui tutto lo script.', 16, 1);");
            script.AppendLine("    SET NOEXEC ON; -- What follows would fail one line after the other.").AppendLine("END;");
            script.AppendLine("DECLARE @logins nvarchar(max) = N'';");
            foreach (var (login, password) in ((string, string)[])[(web, "@webPassword"), (jobs, "@jobsPassword")])
            {
                script.AppendLine(CultureInfo.InvariantCulture,
                    $"IF SUSER_ID({Text(login)}) IS NULL SET @logins += N'CREATE LOGIN {Name(login).Replace("'", "''", StringComparison.Ordinal)} WITH PASSWORD = N''' + REPLACE({password}, N'''', N'''''') + N''', DEFAULT_DATABASE = [master], CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;';");
            }

            return script.AppendLine("BEGIN TRANSACTION;").AppendLine("EXEC (@logins);").Append("COMMIT;").ToString();
        }

        script.AppendLine("DECLARE @policy bit, @expiration bit;").AppendLine("BEGIN TRANSACTION;");
        foreach (var (login, hash) in ((string, string)[])[(web, WebHash), (jobs, JobsHash)])
        {
            // Setup makes long random passwords: for those the rules of Windows would only add the block after some wrong attempts, with
            // which anybody on the network could stop the site. Those chosen by a person follow the rules, but do not expire.
            var policy = passwords == LoginPasswords.Given ? "ON" : "OFF";
            script.AppendLine(CultureInfo.InvariantCulture,
                $"IF SUSER_ID({Text(login)}) IS NULL CREATE LOGIN {Name(login)} WITH PASSWORD = {hash} HASHED, DEFAULT_DATABASE = [master], CHECK_POLICY = {policy}, CHECK_EXPIRATION = OFF;");
            if (passwords is LoginPasswords.Replaced or LoginPasswords.Changed)
            {
                // SQL Server takes a password in this form only while the rules are off, because it could not check it. A locked login opens again.
                script.AppendLine(CultureInfo.InvariantCulture,
                    $"""
                    ELSE
                    BEGIN
                        SELECT @policy = is_policy_checked, @expiration = is_expiration_checked FROM sys.sql_logins WHERE name = {Text(login)};
                        IF @expiration = 1 ALTER LOGIN {Name(login)} WITH CHECK_EXPIRATION = OFF;
                        IF @policy = 1 ALTER LOGIN {Name(login)} WITH CHECK_POLICY = OFF;
                        ALTER LOGIN {Name(login)} WITH PASSWORD = {hash} HASHED;
                    """);
                if (passwords == LoginPasswords.Changed)
                {
                    script.AppendLine(CultureInfo.InvariantCulture, $"    IF @policy = 1 ALTER LOGIN {Name(login)} WITH CHECK_POLICY = ON;");
                    script.AppendLine(CultureInfo.InvariantCulture, $"    IF @expiration = 1 ALTER LOGIN {Name(login)} WITH CHECK_EXPIRATION = ON;");
                }

                script.AppendLine("END;");
            }
        }

        return script.Append("COMMIT;").ToString();
    }
    /// <summary>Accounts of Windows always have their domain, or their computer, before the name.</summary>
    private static bool IsWindows(string login) => login.Contains('\\', StringComparison.Ordinal);

    private static string SchemaScript()
    {
        using var db = ModelOnly();
        return db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
    }

    // The connection is never opened.
    private static InventoryDbContext ModelOnly() => new(InventoryDbContext.OptionsFor("Server=unused.invalid;Database=unused"));

    private static string Name(string value) => $"[{value.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string Text(string value) => $"N'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseName();

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BatchSeparator();
}
