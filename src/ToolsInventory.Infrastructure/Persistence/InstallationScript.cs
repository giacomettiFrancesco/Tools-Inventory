using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ToolsInventory.Infrastructure.Persistence;

/// <param name="Database">Name of the database.</param>
/// <param name="WebLogin">Windows account of the site, as DOMAIN\name.</param>
/// <param name="JobsLogin">Windows account of the jobs.</param>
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
public sealed record InstallationScriptOptions(
    string Database, string WebLogin, string JobsLogin, Guid InstallationId, string ActiveHost, bool IsTestCopy, string? SetupLogin = null, string? ServerSettings = null,
    bool Existing = false, bool KeepsAccounts = false);

/// <summary>
/// The one script that creates database, schema, accounts and permissions. Setup runs it when it has the rights,
/// otherwise the database administrator runs the same text. Repeatable: what already exists is left as it is.
/// </summary>
public static partial class InstallationScript
{
    /// <summary>The migrations contained in this version of the program.</summary>
    public static IReadOnlyList<string> Migrations()
    {
        using var db = ModelOnly();
        return [.. db.Database.GetMigrations()];
    }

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
        script.AppendLine("SET NOCOUNT ON;").AppendLine("GO");
        script.AppendLine(CultureInfo.InvariantCulture, $"IF DB_ID({Text(options.Database)}) IS NULL CREATE DATABASE {Name(options.Database)};").AppendLine("GO");
        // Without row versions every reader would wait for every writer. Setup verifies it afterwards.
        script.AppendLine(CultureInfo.InvariantCulture,
            $"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = {Text(options.Database)} AND is_read_committed_snapshot_on = 0) ALTER DATABASE {Name(options.Database)} SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;").AppendLine("GO");
        // SQL Server Express closes a database as soon as nobody uses it: the first request after a pause would wait for it.
        script.AppendLine(CultureInfo.InvariantCulture,
            $"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = {Text(options.Database)} AND is_auto_close_on = 1) ALTER DATABASE {Name(options.Database)} SET AUTO_CLOSE OFF;").AppendLine("GO");
        string[] logins = options.SetupLogin is null ? [options.WebLogin, options.JobsLogin] : [options.WebLogin, options.JobsLogin, options.SetupLogin];
        foreach (var login in logins)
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

    public static async Task RunAsync(SqlConnection connection, string script, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        foreach (var batch in BatchSeparator().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
#pragma warning disable CA2100 // The whole text is built above from validated names and quoted literals.
            await using var command = new SqlCommand(batch, connection) { CommandTimeout = 300 };
#pragma warning restore CA2100
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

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
