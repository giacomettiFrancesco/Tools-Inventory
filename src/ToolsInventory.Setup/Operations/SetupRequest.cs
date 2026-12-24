using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using ToolsInventory.Infrastructure;

namespace ToolsInventory.Setup.Operations;

/// <summary>
/// Puts together the answers of a command: those of the file and, for what the file does not say, those of the installation
/// that already exists. A file may contain only what changes.
/// </summary>
public static class SetupRequest
{
    private static readonly string DefaultDataDirectory = Defaults().DataDirectory;

    /// <summary>For a server where the application is installed: the answers of its journal, with the fields of the file.</summary>
    /// <exception cref="InvalidDataException">There is no installation.</exception>
    public static SetupAnswers OfThisServer(JsonObject fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var directory = Text(fields, "dataDirectory") ?? DefaultDataDirectory;
        // The answers are taken only from a journal that nobody else could have written.
        var recorded = new SetupJournal(new SetupContext(Defaults() with { DataDirectory = directory }, Payload.Named("0")).JournalPath).Recorded
            ?? throw new InvalidDataException($"In {directory} non risulta alcuna installazione. Se la cartella delle impostazioni è un'altra, indicala con dataDirectory nel file di risposte.");
        return recorded.With(fields);
    }

    /// <summary>For a new server: the answers of the installation, read from its database, with the fields of the file.</summary>
    /// <param name="fields">Those of the file.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="passwords">Needed if whoever runs Setup has a login of SQL Server.</param>
    /// <exception cref="InvalidDataException">The database cannot be found from the file.</exception>
    public static async Task<SetupAnswers> OfDatabaseAsync(JsonObject fields, CancellationToken cancellationToken, SqlPasswords? passwords = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        // Checked before they reach SQL Server, like all the others.
        var trust = fields["allowUntrustedSqlCertificate"]?.GetValue<bool>() ?? false;
        var probe = Defaults() with
        {
            SqlServer = Text(fields, "sqlServer") ?? "",
            Database = Text(fields, "database") ?? Defaults().Database,
            SqlSetupLogin = SetupLoginOf(fields),
            AllowUntrustedSqlCertificate = trust,
            TestEnvironment = fields["testEnvironment"]?.GetValue<bool>() ?? false,
        };
        string[] needed = ["sqlServer:", "database:", "sqlSetupLogin:", "allowUntrustedSqlCertificate:"];
        if (probe.Problems().Where(p => needed.Any(n => p.StartsWith(n, StringComparison.Ordinal))).ToList() is { Count: > 0 } wrong)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, wrong));
        }

        var login = new SetupContext(probe, Payload.Named("0")) { Passwords = passwords ?? new SqlPasswords() }.SetupLogin;
        var facts = await new InstallationDatabase(probe.Sql, trust, login).ReadAsync(cancellationToken);
        var answers = facts?.Settings is { } settings
            // Every server has its own logins of SQL Server, and whoever installs it their own.
            ? (settings with
            {
                SqlServer = probe.SqlServer,
                Database = probe.Database,
                AllowUntrustedSqlCertificate = trust,
                InstallDirectory = Defaults().InstallDirectory,
                DataDirectory = Defaults().DataDirectory,
                SqlWebLogin = null,
                SqlJobsLogin = null,
                SqlSetupLogin = null,
            }).With(fields)
            : SetupAnswers.Parse(fields.ToJsonString());
        return fields.ContainsKey("certificateThumbprint") ? answers : answers with { CertificateThumbprint = CertificateFor(answers) };
    }

    /// <summary>The login of whoever runs Setup, needed before anything else can be read. Null for their Windows account.</summary>
    public static string? SetupLoginOf(JsonObject fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return Text(fields, "sqlSetupLogin") is { Length: > 0 } login ? login : null;
    }

    /// <summary>The same certificate if it has been imported here, otherwise the only valid one for the name of the site.</summary>
    private static string CertificateFor(SetupAnswers answers)
    {
        using (var same = SetupContext.FindCertificate(answers.CertificateThumbprint))
        {
            if (same is not null)
            {
                return answers.CertificateThumbprint;
            }
        }

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var valid = store.Certificates.Where(c => c.HasPrivateKey && c.NotAfter > DateTime.Now && c.NotBefore <= DateTime.Now && c.MatchesHostname(answers.SiteHost)).ToList();
        return valid is [var only] ? only.Thumbprint : answers.CertificateThumbprint; // None or many: the checks say what is missing.
    }

    private static string? Text(JsonObject fields, string name) => fields[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static SetupAnswers Defaults() => new()
    {
        SiteHost = "",
        CertificateThumbprint = "",
        WebAccount = "",
        JobsAccount = "",
        AdministratorsGroup = "",
        SqlServer = "",
    };
}
