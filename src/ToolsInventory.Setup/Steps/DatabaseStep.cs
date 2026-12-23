using System.Security.Principal;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Setup.Steps;

/// <summary>
/// Database, schema, accounts and permissions. It never deletes a database: undoing leaves it, empty, and the next
/// run uses it again.
/// </summary>
/// <param name="context">Answers and accounts.</param>
/// <param name="scriptDirectory">Where to write the script for the administrator of SQL Server.</param>
/// <param name="assumeNoRights">For tests: behaves as if the account could not create databases.</param>
public sealed class DatabaseStep(SetupContext context, string scriptDirectory, bool assumeNoRights = false) : ISetupStep
{
    public const string ScriptName = "create-database.sql";
    private const int SqlServer2019 = 15;
    private readonly SetupAnswers _answers = context.Answers;

    private enum Found
    {
        Nothing,
        EmptyDatabase,
        PreparedForThisServer,
        AnotherInstallation,
        OtherTables,
    }

    public string Id => "database";
    public string Name => $"Database {_answers.Database} on {_answers.SqlServer}";

    public IReadOnlyList<string> Check()
    {
        if (_answers.Problems().Count > 0)
        {
            return []; // Already reported; these values must not reach SQL Server.
        }

        try
        {
            using var connection = new SqlConnection(InstallationFiles.ConnectionString(
                _answers.Sql with { Database = "master" }, _answers.AllowUntrustedSqlCertificate));
            connection.Open();
            return Check(connection);
        }
        catch (SqlException error)
        {
            return [$"{Explain(error)} ({error.Message})"];
        }
    }

    public void Apply()
    {
        using var connection = new SqlConnection(InstallationFiles.ConnectionString(
            _answers.Sql with { Database = "master" }, _answers.AllowUntrustedSqlCertificate) + ";Pooling=false");
        connection.Open();
        if (Find(connection, out _) == Found.PreparedForThisServer)
        {
            return;
        }

        InstallationScript.RunAsync(connection, Script(null), CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Undo()
    {
        // Data is never removed by Setup.
    }

    private List<string> Check(SqlConnection connection)
    {
        if (Scalar<int>(connection, "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)") < SqlServer2019)
        {
            return ["SQL Server 2019 or later is required. SQL Server 2016 and 2017 are out of support or close to it."];
        }

        switch (Find(connection, out var installation))
        {
            case Found.AnotherInstallation:
                return ["the database already belongs to an installation. Connecting to it comes with the \"attach\" command."];
            case Found.OtherTables:
                return ["the database contains other tables. Choose another name."];
            case Found.PreparedForThisServer:
                context.InstallationId = installation;
                return [];
            case var found when assumeNoRights || !CanCreate(connection, found):
                var file = Path.Combine(scriptDirectory, ScriptName);
                File.WriteAllText(file, Script(WindowsIdentity.GetCurrent().Name));
                return [$"your account cannot create databases and logins. Ask the SQL Server administrator to run {file}, then start Setup again."];
            default:
                return [];
        }
    }

    private Found Find(SqlConnection connection, out Guid installation)
    {
        installation = Guid.Empty;
        if (Scalar<int>(connection, "SELECT COUNT(*) FROM sys.databases WHERE name = @name") == 0)
        {
            return Found.Nothing;
        }

        connection.ChangeDatabase(_answers.Database);
        try
        {
            if (Scalar<int>(connection, "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0") == 0)
            {
                return Found.EmptyDatabase;
            }

            if (Scalar<int>(connection, "SELECT COUNT(*) FROM sys.tables WHERE object_id = OBJECT_ID('ops.Installation')") == 0)
            {
                return Found.OtherTables;
            }

            // Prepared by the script and never used: registered for this machine and without any history.
            var id = Scalar<object?>(connection,
                """
                SELECT InstallationId FROM ops.Installation
                WHERE ActiveHost = @host AND RetiredAt IS NULL
                    AND NOT EXISTS (SELECT 1 FROM audit.Entry) AND NOT EXISTS (SELECT 1 FROM app.Instrument)
                """);
            if (id is Guid found)
            {
                installation = found;
                return Found.PreparedForThisServer;
            }

            return Found.AnotherInstallation;
        }
        finally
        {
            connection.ChangeDatabase("master");
        }
    }

    private bool CanCreate(SqlConnection connection, Found found)
    {
        var logins = Scalar<int>(connection, "SELECT ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY LOGIN'), 0)") == 1;
        if (found == Found.Nothing)
        {
            return logins && Scalar<int>(connection, "SELECT ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE'), 0)") == 1;
        }

        connection.ChangeDatabase(_answers.Database);
        try
        {
            return logins && Scalar<int>(connection, "SELECT ISNULL(IS_ROLEMEMBER('db_owner'), 0)") == 1;
        }
        finally
        {
            connection.ChangeDatabase("master");
        }
    }

    private string Script(string? setupLogin) => InstallationScript.Build(new InstallationScriptOptions(
        _answers.Database, context.WebLogin, context.JobsLogin, context.InstallationId, Environment.MachineName, _answers.TestEnvironment, setupLogin));

    private T Scalar<T>(SqlConnection connection, string query)
    {
#pragma warning disable CA2100 // Every query is a constant of this file; the values are parameters.
        using var command = new SqlCommand(query, connection);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@name", _answers.Database);
        command.Parameters.AddWithValue("@host", Environment.MachineName);
        return (T)command.ExecuteScalar()!;
    }

    private static string Explain(SqlException error) => error.Number switch
    {
        -2146893019 => "the certificate of SQL Server is not trusted. Install one issued by the company CA, or accept the risk with allowUntrustedSqlCertificate.",
        18456 or 18452 => "SQL Server refused your account.",
        _ => "SQL Server cannot be reached. Check name, port, firewall and that TCP/IP is enabled.",
    };
}
