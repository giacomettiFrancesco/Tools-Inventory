using Microsoft.Data.SqlClient;
using ToolsInventory.Application;

namespace ToolsInventory.Web.Errors;

/// <summary>From an exception to what the user sees. The technical details stay in the log.</summary>
public static class ErrorMapping
{
    public const string Path = "/errore";

    // Errors of this class or above, and the ones listed, mean that the server cannot be used now.
    private const byte ConnectionErrorClass = 17;
    // 0 and 3980: the connection was closed in the middle of an answer. 1205 is a deadlock: SQL Server has undone everything, and the
    // next attempt succeeds.
    private static readonly int[] ConnectionErrors = [-2, 0, 1205, 3980, 4060, 18452, 18456];

    // Somebody is working on SQL Server: a restore, a copy, a full disk. Whoever only looks does not notice.
    private const int ReadOnly = 3906;

    // No room in the files of the database, in its log, or beyond the limit of the edition. Waiting does not help.
    private static readonly int[] FullErrors = [1101, 1105, 1827, 9002];

    public static int StatusCodeFor(Exception error) => error switch
    {
        AccessDeniedException => StatusCodes.Status403Forbidden,
        WriteRefusedException => StatusCodes.Status503ServiceUnavailable,
        BadHttpRequestException bad => bad.StatusCode,
        _ when IsDatabaseFull(error) => StatusCodes.Status507InsufficientStorage,
        _ => IsDatabaseUnavailable(error) || IsDatabaseReadOnly(error) ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError,
    };

    public static bool IsDatabaseFull(Exception? error) => Causes(error).Any(e => e is SqlException sql && FullErrors.Contains(sql.Number));

    public static bool IsDatabaseReadOnly(Exception? error) => Causes(error).Any(e => e is SqlException { Number: ReadOnly });

    /// <summary>The driver has no number when every connection is taken, or when one has broken during a transaction.</summary>
    public static bool IsDatabaseUnavailable(Exception? error) => Causes(error).Any(e => e is DatabaseUnavailableException
        || (e is SqlException sql && (sql.Class >= ConnectionErrorClass || ConnectionErrors.Contains(sql.Number)))
        || e is InvalidOperationException { Source: "Microsoft.Data.SqlClient" });

    private static IEnumerable<Exception> Causes(Exception? error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            yield return e;
        }
    }

    /// <summary>The site is closed on purpose, and will open again: nothing is wrong and there is nobody to call.</summary>
    public static bool IsMaintenance(Exception? error) => error is WriteRefusedException { Reason: WriteRefusal.Maintenance };

    /// <summary>A code to report is only for what somebody has to look into: not for a wrong address, a missing permission, a closed site.</summary>
    public static bool NeedsReference(int statusCode, Exception? error) =>
        statusCode is not (StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound) && !IsMaintenance(error);

    public static (string Title, string Text) Describe(int statusCode, Exception? error) => error switch
    {
        WriteRefusedException { Reason: WriteRefusal.Maintenance } refused =>
            ("Manutenzione in corso", refused.UserMessage ?? "Il sito è chiuso per un intervento. I dati già salvati non cambiano."),
        WriteRefusedException { Reason: WriteRefusal.WrongDatabase } =>
            ("Database non valido", "Il database collegato non è più quello di questo sito, oppure è stato dismesso. Contatta l'amministratore di sistema."),
        WriteRefusedException =>
            ("Server non attivo", "L'applicativo ora lavora su un altro server. Se vedi ancora questa pagina tra qualche minuto, contatta l'amministratore di sistema."),
        _ when IsDatabaseFull(error) =>
            ("Spazio esaurito", "L'archivio dei dati è pieno: non è stato salvato nulla. Puoi continuare a consultare. Contatta subito l'amministratore di sistema."),
        _ when IsDatabaseReadOnly(error) =>
            ("Modifiche sospese", "In questo momento l'archivio dei dati si può solo consultare: non è stato salvato nulla. Riprova tra qualche minuto."),
        _ when IsDatabaseUnavailable(error) =>
            ("Servizio non disponibile", "L'archivio dei dati non risponde. Riprova tra qualche minuto."),
        _ => statusCode switch
        {
            StatusCodes.Status400BadRequest => ("Richiesta non valida", "La pagina potrebbe essere rimasta aperta troppo a lungo. Ricaricala e riprova."),
            StatusCodes.Status401Unauthorized => ("Accesso non riuscito", "Accedi al PC con il tuo utente aziendale e riprova."),
            StatusCodes.Status403Forbidden => ("Permesso mancante", "Il tuo utente non è abilitato a questa pagina. Se ti serve, contatta l'amministratore di sistema."),
            StatusCodes.Status404NotFound => ("Pagina non trovata", "L'indirizzo non esiste o non è più valido."),
            StatusCodes.Status405MethodNotAllowed => ("Richiesta non valida", "Questa operazione non esiste."),
            StatusCodes.Status413PayloadTooLarge => ("File troppo grande", "Il file supera il limite consentito: non è stato salvato nulla. Torna indietro e scegline uno più piccolo."),
            StatusCodes.Status504GatewayTimeout => ("Tempo scaduto", "L'operazione ha richiesto troppo tempo ed è stata interrotta. Riprova."),
            StatusCodes.Status429TooManyRequests => ("Troppe richieste", "Attendi qualche secondo e riprova."),
            _ => ("Errore imprevisto", "L'operazione non è riuscita. Se si ripete, comunica il codice qui sotto all'amministratore di sistema."),
        },
    };
}
