using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup.Operations;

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

        /// <summary>Our script stopped before its end: it can be run again.</summary>
        Unfinished,
        PreparedForThisServer,
        AnotherInstallation,
        OtherTables,
    }

    public string Id => "database";
    public string Name => $"Database {_answers.Database} su {_answers.SqlServer}";

    public IReadOnlyList<string> Check()
    {
        if (_answers.Problems().Count > 0)
        {
            return []; // Already reported; these values must not reach SQL Server.
        }

        try
        {
            using var connection = new SqlConnection(InstallationFiles.ConnectionString(
                _answers.Sql with { Database = "master" }, _answers.AllowUntrustedSqlCertificate, context.SetupLogin));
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
            _answers.Sql with { Database = "master" }, _answers.AllowUntrustedSqlCertificate, context.SetupLogin) + ";Pooling=false");
        connection.Open();
        if (!MakesPasswords && Find(connection, out _) == Found.PreparedForThisServer && IsReady(connection))
        {
            return; // The administrator of SQL Server has already run the same script.
        }

        if (MakesPasswords)
        {
            context.Passwords.Application = (SqlPasswords.NewPassword(), SqlPasswords.NewPassword());
        }

        InstallationScript.RunAsync(connection, Script(null, context.LoginPasswords), CancellationToken.None, context.Passwords.Application).GetAwaiter().GetResult();
        if (context.Passwords.Application is { } passwords && SqlAccounts.ProblemsAsync(context, _answers.Sql, passwords, CancellationToken.None).GetAwaiter().GetResult() is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }
    }

    public void Undo()
    {
        // Data is never removed by Setup.
    }

    /// <summary>The logins are of Setup, and nobody knows their passwords: there are always new ones to set.</summary>
    private bool MakesPasswords => context.LoginPasswords == LoginPasswords.Replaced;

    private List<string> Check(SqlConnection connection)
    {
        if (Scalar<int>(connection, "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)") < SqlServer2019)
        {
            return ["serve SQL Server 2019 o successivo: 2016 e 2017 sono fuori supporto o quasi."];
        }

        if (_answers.UseSqlLogins && Scalar<int>(connection, "SELECT CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int)") == 1)
        {
            return [SqlAccounts.OnlyWindows];
        }

        var state = Find(connection, out var installation);
        if (context.LoginPasswords == LoginPasswords.Given && Scalar<int>(connection, "SELECT IIF(SUSER_ID(@web) IS NOT NULL AND SUSER_ID(@jobs) IS NOT NULL, 1, 0)") == 1)
        {
            // Those that exist are not touched: they must already be right.
            var target = state == Found.PreparedForThisServer ? _answers.Sql : _answers.Sql with { Database = "master" };
            if (SqlAccounts.ProblemsAsync(context, target, context.Passwords.Application ?? ("", ""), CancellationToken.None).GetAwaiter().GetResult() is { Count: > 0 } wrong)
            {
                return [.. wrong];
            }
        }

        if (state == Found.PreparedForThisServer)
        {
            context.InstallationId = installation;
            if (!MakesPasswords && IsReady(connection))
            {
                return [];
            }
        }

        switch (state)
        {
            case Found.AnotherInstallation:
                return ["il database appartiene già a un'installazione. Per usarla da questo server scegli il collegamento (comando attach)."];
            case Found.OtherTables:
                return ["il database contiene altre tabelle. Scegli un altro nome."];
            case var found when assumeNoRights || !CanCreate(connection, found):
                var file = Path.Combine(scriptDirectory, ScriptName);
                File.WriteAllText(file, Script(context.SetupAccount, context.WrittenPasswords));
                return [$"il tuo utente non può creare database e accessi. Chiedi a chi gestisce SQL Server di eseguire {file}, poi riavvia Setup.{WhoWritesPasswords(context)}"];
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
                // Ours if it has the history of our migrations: the script stopped very early.
                return Scalar<int>(connection, "SELECT COUNT(*) FROM sys.tables WHERE object_id = OBJECT_ID('ops.MigrationHistory')") == 0
                    ? Found.OtherTables
                    : Found.Unfinished;
            }

            if (Scalar<int>(connection, "SELECT COUNT(*) FROM ops.Installation") == 0)
            {
                return Found.Unfinished;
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

    /// <summary>Schema, accounts and kind of environment are those of the answers: there is nothing left to run.</summary>
    private bool IsReady(SqlConnection connection)
    {
        connection.ChangeDatabase(_answers.Database);
        try
        {
            var applied = Scalar<object?>(connection, "SELECT STRING_AGG(MigrationId, ',') FROM ops.MigrationHistory") as string ?? "";
            return !InstallationScript.Migrations().Except(applied.Split(',')).Any()
                && Scalar<int>(connection,
                    """
                    SELECT CASE WHEN
                        (SELECT COUNT(*) FROM ops.Installation WHERE IsTestCopy = @test) = 1
                        AND (SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()) = 1
                        AND (SELECT COUNT(*) FROM sys.database_role_members m
                            JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                            JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
                            WHERE (r.name = 'ti_web' AND u.name = @web) OR (r.name = 'ti_jobs' AND u.name = @jobs)) = 2
                    THEN 1 ELSE 0 END
                    """) == 1;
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

    private string Script(string? setupLogin, LoginPasswords passwords) => InstallationScript.Build(new InstallationScriptOptions(
        _answers.Database, context.WebSqlLogin, context.JobsSqlLogin, context.InstallationId, Environment.MachineName, _answers.TestEnvironment, setupLogin, _answers.ToJson(),
        Passwords: passwords));

    /// <summary>What to do after somebody else has chosen the passwords. Empty with Windows accounts.</summary>
    internal static string WhoWritesPasswords(SetupContext context) => !context.Answers.UseSqlLogins ? ""
        : $" Nello script deve scrivere due password e poi dartele. Nelle risposte metti sqlWebLogin \"{context.WebSqlLogin}\" e sqlJobsLogin \"{context.JobsSqlLogin}\": Setup ti chiederà le password.";

    private T Scalar<T>(SqlConnection connection, string query)
    {
#pragma warning disable CA2100 // Every query is a constant of this file; the values are parameters.
        using var command = new SqlCommand(query, connection);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@name", _answers.Database);
        command.Parameters.AddWithValue("@host", Environment.MachineName);
        command.Parameters.AddWithValue("@test", _answers.TestEnvironment);
        command.Parameters.AddWithValue("@web", context.WebSqlLogin);
        command.Parameters.AddWithValue("@jobs", context.JobsSqlLogin);
        return (T)command.ExecuteScalar()!;
    }

    internal static string Explain(SqlException error) => error.Number switch
    {
        -2146893019 => "il certificato di SQL Server non è attendibile. Installane uno della CA aziendale, oppure accetta il rischio con allowUntrustedSqlCertificate, che però non vale con una password di SQL Server.",
        18456 or 18452 => "SQL Server ha rifiutato il tuo utente. Chiedi a chi lo gestisce un accesso, e nel database il ruolo ti_setup. Se è un utente di SQL Server controlla la password, e che l'istanza accetti anche questi utenti (autenticazione mista).",
        4060 or 916 => "il database non esiste, oppure il tuo utente non può aprirlo. Nel secondo caso chiedi a chi gestisce SQL Server di aggiungerlo al ruolo ti_setup del database.",
        _ => SqlSignIn.Explain(error.Number) ?? "SQL Server non è raggiungibile. Controlla nome, porta, firewall e che TCP/IP sia attivo.",
    };
}
