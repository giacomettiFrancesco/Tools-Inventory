using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Operations;

/// <summary>Signs in as the application would, to know now what would not work, or would be dangerous, later.</summary>
public static class SqlAccounts
{
    public const string OnlyWindows = "questa istanza accetta solo account di Windows. Chi gestisce SQL Server deve attivare l'autenticazione mista e riavviare l'istanza.";
    private const int MinimumLength = 12;
    private const int TimeoutSeconds = 30;

    /// <summary>Nothing when both logins work and have no more rights than they need.</summary>
    /// <param name="context">Names of the logins.</param>
    /// <param name="database">Where to try.</param>
    /// <param name="passwords">Of site and jobs.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="master">The database is not there yet: only what counts for the whole instance.</param>
    public static async Task<IReadOnlyList<string>> ProblemsAsync(
        SetupContext context, InstallationDatabase database, (string Web, string Jobs) passwords, CancellationToken cancellationToken, bool master = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        var found = await Task.WhenAll(
            ProblemAsync(database, SqlAccount.Web, new SqlLogin(context.WebSqlLogin, passwords.Web), cancellationToken, master),
            ProblemAsync(database, SqlAccount.Jobs, new SqlLogin(context.JobsSqlLogin, passwords.Jobs), cancellationToken, master));
        return [.. found.OfType<string>()];
    }

    public static async Task<string?> ProblemAsync(InstallationDatabase database, SqlAccount account, SqlLogin login, CancellationToken cancellationToken, bool master = false)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(login);
        try
        {
            await using var connection = await database.As(login).OpenAsync(master, cancellationToken);
            return await SqlSignIn.ExcessOfAsync(connection, account, TimeoutSeconds, cancellationToken) is { } excess
                ? $"{login.Name} ha troppi diritti in SQL Server: potrebbe cambiare tarature e registro delle modifiche. Deve avere solo il ruolo {SqlSignIn.RoleOf(account)}. In più ha: {excess}."
                : null;
        }
        catch (SqlException error)
        {
            return $"{login.Name}: {SqlSignIn.Explain(error.Number) ?? DatabaseStep.Explain(error)}";
        }
    }

    /// <summary>The first of some passwords with which a login gets in, or null. Each wrong one counts among the failed attempts: the likely ones first.</summary>
    /// <exception cref="SqlException">SQL Server cannot be reached: nothing can be said about the passwords.</exception>
    public static async Task<string?> FirstGoodAsync(InstallationDatabase database, string login, IEnumerable<string?> passwords, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        foreach (var password in passwords.OfType<string>().Distinct())
        {
            try
            {
                await using var connection = await database.As(new SqlLogin(login, password)).OpenAsync(master: true, cancellationToken);
                return password;
            }
            catch (SqlException error) when (SqlSignIn.Explain(error.Number) is not null)
            {
                // Not this one.
            }
        }

        return null;
    }

    /// <summary>SQL Server receives only what it keeps of a password, and can no longer judge it.</summary>
    public static string? TooShort((string Web, string Jobs)? passwords) => passwords is { } given && Math.Min(given.Web.Length, given.Jobs.Length) < MinimumLength
        ? $"le password degli utenti di SQL Server devono avere almeno {MinimumLength} caratteri."
        : null;
}
