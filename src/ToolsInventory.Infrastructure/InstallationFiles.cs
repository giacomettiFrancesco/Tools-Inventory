using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure;

/// <summary>host.json: written by Setup, read only for the service accounts (Allegato C.1).</summary>
public sealed record HostSettings
{
    public required Guid InstallationId { get; init; }
    public required int ActivationEpoch { get; init; }
    public required string AdministratorsGroupSid { get; init; }
    public required string SiteHost { get; init; }
    public required string EventSource { get; init; }
    public required string CertificateThumbprint { get; init; }

    /// <summary>The server chosen with Setup: always allowed.</summary>
    public required string SqlServer { get; init; }

    /// <summary>Other destinations the panel may use (SEC-16).</summary>
    public IReadOnlyList<string> AllowedDnsSuffixes { get; init; } = [];
    public IReadOnlyList<int> AllowedSqlPorts { get; init; } = [];

    /// <summary>Exception granted only by Setup and always reported: the SQL certificate is not verified (SEC-12).</summary>
    public bool TrustSqlCertificate { get; init; }

    /// <summary>Of the site, for the links in the messages.</summary>
    public int HttpsPort { get; init; } = 443;
    public IReadOnlyList<int> AllowedMailPorts { get; init; } = [25, 465, 587];

    /// <summary>Exception granted only by Setup and always reported: messages may travel in clear (SEC-12).</summary>
    public bool AllowUnencryptedMail { get; init; }

    /// <summary>Domain group with the two service accounts, who alone can read the password of the mail server. Null: none can be saved.</summary>
    public string? SecretsGroupSid { get; init; }

    /// <summary>Local accounts and NTLM instead of gMSA and Kerberos. Never for production.</summary>
    public bool TestEnvironment { get; init; }

    /// <summary>
    /// Null: SQL Server is reached with the Windows accounts, as in every installation made before this choice existed. Otherwise with
    /// these logins, each with its own <see cref="SqlPasswordFile"/>. Not written when null, so an older version can still read the file.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SqlLoginNames? SqlLogins { get; init; }
}

/// <summary>Where the database is. There is never a password: see <see cref="HostSettings.SqlLogins"/>.</summary>
public sealed record SqlTarget(string Server, string Database);

public enum ConnectionState
{
    Confirmed = 1,

    /// <summary>Just changed from the panel: to be confirmed at the next start (PROGETTAZIONE.md §6).</summary>
    Pending = 2,
}

/// <summary>connection.json: written by Setup and by the panel.</summary>
public sealed record ConnectionSettings(SqlTarget Current, SqlTarget? Previous, ConnectionState State);

/// <summary>The local files of an installation: everything else lives in the database.</summary>
public sealed class InstallationFiles(string dataDirectory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    public string DataDirectory { get; } = dataDirectory;
    public string HostFile => Path.Combine(DataDirectory, "host.json");
    /// <summary>The only folder with settings that the site can change.</summary>
    public string ConnectionDirectory => Path.Combine(DataDirectory, "connection");
    public string ConnectionFile => Path.Combine(ConnectionDirectory, "connection.json");
    public string KeysDirectory => Path.Combine(DataDirectory, "keys");

    /// <summary>Closed to both service accounts: each one can only read its own file. Only with <see cref="HostSettings.SqlLogins"/>.</summary>
    public string SqlDirectory => Path.Combine(DataDirectory, "sql");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>The history to import. Only the administrators of the server write here (DEC-008).</summary>
    public string ImportDirectory => Path.Combine(DataDirectory, "import");

    /// <summary>Reports of the imports, written by the jobs. They contain business data: the site has no access.</summary>
    public string ImportReportDirectory => Path.Combine(DataDirectory, "import-report");

    public HostSettings ReadHost() => Read<HostSettings>(HostFile);

    public ConnectionSettings ReadConnection() => Read<ConnectionSettings>(ConnectionFile);

    public void Write(HostSettings settings) => Write(HostFile, settings);

    public void Write(ConnectionSettings settings) => Write(ConnectionFile, settings);

    public SqlPasswordFile PasswordOf(SqlAccount account) => new(Path.Combine(SqlDirectory, account == SqlAccount.Web ? "web.bin" : "jobs.bin"));

    /// <summary>
    /// For the running application. It contains the password, if there is one: it stays in memory. A password that cannot be read
    /// is left empty and SQL Server refuses it: the panel must open all the same, because it is there that the fault is seen.
    /// </summary>
    public string ConnectionString(SqlTarget target, HostSettings host, SqlAccount account)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(host);
        return ConnectionString(target, host.TrustSqlCertificate, host.SqlLogins is not { } names ? null
            : new SqlLogin(account == SqlAccount.Web ? names.Web : names.Jobs, PasswordOf(account).Read(target.Server) ?? ""));
    }

    /// <param name="target">Server and database.</param>
    /// <param name="trustCertificate">The certificate of the server is not verified.</param>
    /// <param name="login">Null for the Windows identity of this process.</param>
    public static string ConnectionString(SqlTarget target, bool trustCertificate, SqlLogin? login = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = target.Server,
            InitialCatalog = target.Database,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = trustCertificate,
            ApplicationName = "ToolsInventory",
            PersistSecurityInfo = false,
        };
        if (login is null)
        {
            connection.IntegratedSecurity = true;
        }
        else
        {
            (connection.UserID, connection.Password) = (login.Name, login.Password);
        }

        return connection.ConnectionString;
    }

    public static ServerIdentity Identity(HostSettings host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new ServerIdentity(host.InstallationId, Environment.MachineName, host.ActivationEpoch);
    }

    private static T Read<T>(string path) =>
        JsonSerializer.Deserialize<T>(WhenFree(() => File.ReadAllText(path)), Json) ?? throw new InvalidDataException($"{path} is empty.");

    private static void Write<T>(string path, T value) => Write(path, JsonSerializer.SerializeToUtf8Bytes(value, Json));

    /// <summary>Written beside and then swapped: whoever reads finds the old content or the new one, never half of it.</summary>
    internal static void Write(string path, byte[] content)
    {
        var temporary = path + ".new";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            file.Write(content);
        }

        Replace(temporary, path); // The permissions are those of the folder.
    }

    public static void Replace(string temporary, string path) => WhenFree(() =>
    {
        File.Move(temporary, path, overwrite: true);
        return true;
    });

    /// <summary>
    /// Windows refuses to read or replace a file that somebody else, such as the jobs or the antimalware, has open. It is only for a
    /// moment: a site that did not start for this would stay down until the next control.
    /// </summary>
    public static T WhenFree<T>(Func<T> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return use();
            }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException && error is not (FileNotFoundException or DirectoryNotFoundException))
            {
                Thread.Sleep(100);
            }
        }
    }
}
