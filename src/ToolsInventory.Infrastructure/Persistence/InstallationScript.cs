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
public sealed record InstallationScriptOptions(
    string Database, string WebLogin, string JobsLogin, Guid InstallationId, string ActiveHost, bool IsTestCopy, string? SetupLogin = null);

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
        script.AppendLine("-- databases and logins. It can be repeated. It never deletes anything.");
        script.AppendLine("SET NOCOUNT ON;").AppendLine("GO");
        script.AppendLine(CultureInfo.InvariantCulture, $"IF DB_ID({Text(options.Database)}) IS NULL CREATE DATABASE {Name(options.Database)};").AppendLine("GO");
        string[] logins = options.SetupLogin is null ? [options.WebLogin, options.JobsLogin] : [options.WebLogin, options.JobsLogin, options.SetupLogin];
        foreach (var login in logins)
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"IF SUSER_ID({Text(login)}) IS NULL CREATE LOGIN {Name(login)} FROM WINDOWS;").AppendLine("GO");
        }

        script.AppendLine(CultureInfo.InvariantCulture, $"USE {Name(options.Database)};").AppendLine("GO");
        // Needed by computed columns and filtered indexes. sqlcmd has it off by default.
        script.AppendLine("SET QUOTED_IDENTIFIER ON;").AppendLine("GO");
        script.AppendLine(SchemaScript()).AppendLine("GO");
        script.AppendLine(SchemaInstaller.PermissionsScript()).AppendLine("GO");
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

        script.AppendLine(CultureInfo.InvariantCulture,
            $"""
            IF NOT EXISTS (SELECT 1 FROM ops.Installation)
                INSERT INTO ops.Installation (Id, InstallationId, IsTestCopy, ActiveHost, ActivationEpoch, MaintenanceOn)
                VALUES (1, '{options.InstallationId:D}', {(options.IsTestCopy ? 1 : 0)}, {Text(options.ActiveHost)}, 1, 0);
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
