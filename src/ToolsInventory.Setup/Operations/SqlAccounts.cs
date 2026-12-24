using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Operations;

/// <summary>Signs in as the application would, to know now what would not work, or would be dangerous, later.</summary>
public static class SqlAccounts
{
    public const string OnlyWindows = "questa istanza accetta solo account di Windows. Chi gestisce SQL Server deve attivare l'autenticazione mista e riavviare l'istanza.";

    /// <summary>Nothing when both logins work and have no more rights than they need.</summary>
    public static async Task<IReadOnlyList<string>> ProblemsAsync(SetupContext context, SqlTarget target, (string Web, string Jobs) passwords, CancellationToken cancellationToken)
    {
        var trust = context.Answers.AllowUntrustedSqlCertificate;
        var found = await Task.WhenAll(
            ProblemAsync(target, trust, new SqlLogin(context.WebSqlLogin, passwords.Web), cancellationToken),
            ProblemAsync(target, trust, new SqlLogin(context.JobsSqlLogin, passwords.Jobs), cancellationToken));
        return [.. found.OfType<string>()];
    }

    public static async Task<string?> ProblemAsync(SqlTarget target, bool trustCertificate, SqlLogin login, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(
                new SqlConnectionStringBuilder(InstallationFiles.ConnectionString(target, trustCertificate, login)) { Pooling = false, ConnectTimeout = 10 }.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand(SqlSignIn.TooPowerfulQuery, connection);
            return (int)(await command.ExecuteScalarAsync(cancellationToken))! == 1
                ? $"{login.Name} ha troppi diritti in SQL Server: potrebbe cambiare tarature e registro delle modifiche. Non deve avere ruoli dell'istanza, né essere proprietario del database: solo ti_web per il sito, ti_jobs per i processi."
                : null;
        }
        catch (SqlException error)
        {
            return $"{login.Name}: {SqlSignIn.Explain(error.Number) ?? DatabaseStep.Explain(error)}";
        }
    }
}
