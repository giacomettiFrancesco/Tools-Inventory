using Microsoft.Data.SqlClient;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;

namespace ToolsInventory.Setup.Wizard;

/// <summary>Signs in to SQL Server and looks for the database, to know at once what the checks would say later. It changes nothing.</summary>
internal static class SqlTrial
{
    private const int UntrustedCertificate = -2146893019;
    private const int SqlServer2019 = 15;

    /// <param name="context">With answers already checked: only harmless values may reach SQL Server.</param>
    /// <param name="mustExist">The command works on a database that is already there.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<(bool Works, string Text)> RunAsync(SetupContext context, bool mustExist, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var database = InstallationDatabase.Chosen(context);
        try
        {
            int version;
            await using (var connection = await database.OpenAsync(master: true, cancellationToken))
            {
                version = int.Parse(connection.ServerVersion.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture);
            }

            if (version < SqlServer2019)
            {
                return (false, "SQL Server risponde, ma è troppo vecchio: serve la versione 2019 o una successiva.");
            }

            var name = context.Answers.Database;
            return (await database.ExistsAsync(cancellationToken), mustExist) switch
            {
                (true, true) => (true, $"Connesso a SQL Server. Il database {name} c'è."),
                (true, false) => (true, $"Connesso a SQL Server. Il database {name} c'è già: prima di usarlo Setup controlla che sia vuoto o preparato apposta."),
                (false, true) => (false, $"Connesso a SQL Server, ma il database {name} non risulta. Controlla il nome."),
                (false, false) => (true, $"Connesso a SQL Server. Il database {name} non c'è ancora: lo crea Setup."),
            };
        }
        catch (SqlException error)
        {
            return (false, Explain(error));
        }
        catch (InvalidOperationException error)
        {
            return (false, error.Message);
        }
    }

    /// <summary>As the silent mode, but with the words of the window.</summary>
    public static string Explain(SqlException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Number == UntrustedCertificate
            ? "Il certificato di SQL Server non è attendibile. Installane uno della CA aziendale. In alternativa accetta il rischio nelle opzioni avanzate, ma non con una password di SQL Server."
            : EngineLine.Sentence(DatabaseStep.Explain(error));
    }
}
