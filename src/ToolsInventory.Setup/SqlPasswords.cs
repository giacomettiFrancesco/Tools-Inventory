using System.Security.Cryptography;
using System.Text;

namespace ToolsInventory.Setup;

/// <summary>
/// The passwords of SQL Server needed by this run, only in memory. They come from the window, from the keyboard or from three
/// environment variables, never from a file or from the command line, which other programs can read (SEC-18).
/// </summary>
public sealed class SqlPasswords
{
    public const string SetupVariable = "TI_SQL_SETUP_PASSWORD";
    public const string WebVariable = "TI_SQL_WEB_PASSWORD";
    public const string JobsVariable = "TI_SQL_JOBS_PASSWORD";

    /// <summary>Of whoever runs Setup, if they have a login of SQL Server.</summary>
    public string? Setup { get; set; }

    /// <summary>Of the site and of the jobs, both or none.</summary>
    public (string Web, string Jobs)? Application { get; set; }

    public SqlPasswords Copy() => new() { Setup = Setup, Application = Application };

    /// <summary>Reads the variables and takes them away: the programs that Setup starts must not receive them.</summary>
    public static SqlPasswords FromEnvironment()
    {
        var (setup, web, jobs) = (Take(SetupVariable), Take(WebVariable), Take(JobsVariable));
        return (web is null) == (jobs is null)
            ? new SqlPasswords { Setup = setup, Application = web is null ? null : (web, jobs!) }
            : throw new InvalidDataException($"{WebVariable} e {JobsVariable}: servono tutte e due, oppure nessuna.");

        static string? Take(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }

    /// <summary>43 characters from 32 random bytes, after a beginning that satisfies every rule on the kinds of characters.</summary>
    public static string NewPassword() => "aA1-" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=');

    /// <summary>Asks what is missing for a command.</summary>
    /// <param name="command">As in the silent mode.</param>
    /// <param name="answers">Which logins there are.</param>
    /// <param name="ask">Given the login and the name of its variable, returns the password, or null to give up.</param>
    /// <returns>False if somebody has given up.</returns>
    public bool Complete(string command, SetupAnswers answers, Func<string, string, string?> ask)
    {
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(ask);
        if (command == "uninstall")
        {
            return true; // It never goes near SQL Server.
        }

        if (answers.SqlSetupLogin is { Length: > 0 } setup && (Setup ??= ask(setup, SetupVariable)) is null)
        {
            return false;
        }

        if (Application is null && command is "install" or "attach" && answers is { UseSqlLogins: true, SqlWebLogin: { Length: > 0 } web, SqlJobsLogin: { Length: > 0 } jobs })
        {
            Application = ask(web, WebVariable) is { } first && ask(jobs, JobsVariable) is { } second ? (first, second) : null;
            return Application is not null;
        }

        return true;
    }

    /// <summary>From the keyboard, without showing it. Without a keyboard the variable is needed.</summary>
    public static string AskAtConsole(string login, string variable)
    {
        if (Console.IsInputRedirected)
        {
            throw new InvalidDataException($"Manca la password dell'utente di SQL Server {login}: mettila nella variabile d'ambiente {variable}.");
        }

        Console.Write($"Password dell'utente di SQL Server {login}: ");
        var typed = new StringBuilder();
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                typed.Length = Math.Max(0, typed.Length - 1);
            }
            else if (key.KeyChar >= ' ')
            {
                typed.Append(key.KeyChar);
            }
        }

        Console.WriteLine();
        return typed.Length > 0 ? typed.ToString() : throw new InvalidDataException("La password è vuota.");
    }

    public override string ToString() => nameof(SqlPasswords);
}
