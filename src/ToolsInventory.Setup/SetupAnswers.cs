using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Setup;

/// <summary>
/// The answers file. Unknown fields are refused: a typing error is noticed at once, and nobody can believe that a
/// password written here is used (SEC-18).
/// </summary>
public sealed partial record SetupAnswers
{
    /// <summary>Only with <see cref="TestEnvironment"/>: the virtual account of the application pool.</summary>
    public const string PoolIdentity = "ApplicationPoolIdentity";

    /// <summary>Only with <see cref="TestEnvironment"/>: a built-in account with few rights.</summary>
    public const string LocalService = "LocalService";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public required string SiteHost { get; init; }
    public string SiteName { get; init; } = "ToolsInventory";
    public string BindAddress { get; init; } = "*";
    public int HttpsPort { get; init; } = 443;
    public int HttpPort { get; init; } = 80;
    public required string CertificateThumbprint { get; init; }
    public required string WebAccount { get; init; }
    public required string JobsAccount { get; init; }

    /// <summary>DOMAIN\group or SID.</summary>
    public required string AdministratorsGroup { get; init; }
    public required string SqlServer { get; init; }
    public string Database { get; init; } = "ToolsInventory";
    public string InstallDirectory { get; init; } = @"C:\Program Files\ToolsInventory";
    public string DataDirectory { get; init; } = @"C:\ProgramData\ToolsInventory";
    public bool AllowUntrustedSqlCertificate { get; init; }

    /// <summary>The messages may travel in clear to a mail server that cannot encrypt. Never with a password (SEC-12).</summary>
    public bool AllowUnencryptedMail { get; init; }

    /// <summary>DOMAIN\group or SID, with the two service accounts as members: only it can read the password of the mail server. Empty: no password can be saved.</summary>
    public string? SecretsGroup { get; init; }

    /// <summary>DNS suffixes of the servers that the panel may use. By default, those of the SQL server and of the site.</summary>
    public IReadOnlyList<string>? AllowedDnsSuffixes { get; init; }
    public IReadOnlyList<int> AllowedSqlPorts { get; init; } = [1433];
    public IReadOnlyList<int> AllowedMailPorts { get; init; } = [25, 465, 587];
    public bool TestEnvironment { get; init; }

    /// <summary>
    /// Site and jobs sign in to SQL Server with a login and a password instead of their Windows accounts: for an instance outside the
    /// domain. Here and below nothing is written when it is not used, so an older version can still read these answers.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseSqlLogins { get; init; }

    /// <summary>Logins made by the administrator of SQL Server. Empty, together with the other: Setup makes them, with random passwords.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? SqlWebLogin { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? SqlJobsLogin { get; init; }

    /// <summary>Login of whoever runs Setup. Empty: their Windows account. It says nothing about the installation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? SqlSetupLogin { get; init; }

    /// <summary>
    /// Where SQL Server writes the copy made before an update or a move, as SQL Server sees it. For a move both instances must
    /// reach it. Empty: the default folder of the instance.
    /// </summary>
    public string? BackupDirectory { get; init; }

    [JsonIgnore]
    public SqlTarget Sql => new(SqlServer, Database);

    [JsonIgnore]
    public IReadOnlyList<string> DefaultDnsSuffixes =>
        [.. new[] { SqlServer.Split(',', '\\')[0], SiteHost }.Where(h => h.Contains('.', StringComparison.Ordinal))
            .Select(h => h[(h.IndexOf('.', StringComparison.Ordinal) + 1)..]).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    public static SetupAnswers Read(string path) =>
        JsonSerializer.Deserialize<SetupAnswers>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("The answers file is empty.");

    public static SetupAnswers Parse(string json) => JsonSerializer.Deserialize<SetupAnswers>(json, Json) ?? throw new JsonException("There are no answers.");

    /// <summary>The fields written in a file. The others are those of the installation that already exists.</summary>
    public static JsonObject ReadFields(string path) =>
        JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true }, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject
        ?? throw new InvalidDataException("The answers file is empty.");

    /// <summary>These answers, with the given fields in place of the same ones. An unknown field is refused as in a complete file.</summary>
    public SetupAnswers With(JsonObject fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var all = JsonNode.Parse(ToJson(), new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
        foreach (var (name, value) in fields)
        {
            all[name] = value?.DeepClone();
        }

        return Parse(all.ToJsonString());
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Names of the fields that differ. Records compare lists by reference: here the content counts.</summary>
    public IReadOnlyList<string> DifferencesFrom(SetupAnswers other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var (mine, theirs) = (JsonNode.Parse(Plain(this).ToJson())!.AsObject(), JsonNode.Parse(Plain(other).ToJson())!.AsObject());
        // A field left out by one of the two has the initial value there.
        return [.. mine.Concat(theirs).Select(f => f.Key).Distinct().Where(name => !JsonNode.DeepEquals(mine[name], theirs[name]))];
    }

    /// <summary>An empty text is a missing one, and the digits of a thumbprint have no case.</summary>
    private static SetupAnswers Plain(SetupAnswers answers) => answers with
    {
        CertificateThumbprint = answers.CertificateThumbprint?.ToUpperInvariant() ?? "",
        SecretsGroup = string.IsNullOrEmpty(answers.SecretsGroup) ? null : answers.SecretsGroup,
        BackupDirectory = string.IsNullOrEmpty(answers.BackupDirectory) ? null : answers.BackupDirectory,
        SqlWebLogin = string.IsNullOrEmpty(answers.SqlWebLogin) ? null : answers.SqlWebLogin,
        SqlJobsLogin = string.IsNullOrEmpty(answers.SqlJobsLogin) ? null : answers.SqlJobsLogin,
        SqlSetupLogin = string.IsNullOrEmpty(answers.SqlSetupLogin) ? null : answers.SqlSetupLogin,
    };

    public bool IsSameAs(SetupAnswers other) => DifferencesFrom(other).Count == 0;

    public void Write(string path) => File.WriteAllText(path, ToJson());

    /// <summary>
    /// These values end up in IIS configuration paths, command lines and SQL: only harmless characters are accepted.
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        Require(SiteNamePattern().IsMatch(SiteName ?? ""), "siteName: solo lettere, cifre e trattini, al massimo 50.");
        Require(HostPattern().IsMatch(SiteHost ?? "") && !IPAddress.TryParse(SiteHost, out _),
            "siteHost: serve un nome DNS, perché Kerberos non funziona con un indirizzo IP.");
        Require(BindAddress == "*" || IPAddress.TryParse(BindAddress, out _), "bindAddress: * oppure un indirizzo IP.");
        Require(HttpsPort is > 0 and <= 65535 && HttpPort is > 0 and <= 65535 && HttpsPort != HttpPort, "httpsPort e httpPort: due porte valide e diverse.");
        Require(ThumbprintPattern().IsMatch(CertificateThumbprint ?? ""), "certificateThumbprint: servono 40 cifre esadecimali. Scegli il certificato del sito.");
        Require(IsServiceAccount(WebAccount, PoolIdentity), "webAccount: serve un gMSA, scritto DOMINIO\\nome$.");
        Require(IsServiceAccount(JobsAccount, LocalService), "jobsAccount: serve un gMSA, scritto DOMINIO\\nome$.");
        Require(!string.Equals(WebAccount, JobsAccount, StringComparison.OrdinalIgnoreCase), "webAccount e jobsAccount: servono due account diversi.");
        Require(GroupPattern().IsMatch(AdministratorsGroup ?? ""), "administratorsGroup: serve DOMINIO\\gruppo oppure un SID.");
        Require(string.IsNullOrEmpty(SecretsGroup) || GroupPattern().IsMatch(SecretsGroup), "secretsGroup: serve DOMINIO\\gruppo oppure un SID, o niente.");
        Require(SqlServerPattern().IsMatch(SqlServer ?? ""), "sqlServer: scrivi server, server,porta oppure server\\istanza.");
        Require(InstallationScript.IsValidDatabaseName(Database), "database: solo lettere, cifre e trattini bassi, iniziando con una lettera.");
        Require((AllowedDnsSuffixes ?? []).All(HostPattern().IsMatch) && AllowedSqlPorts.Concat(AllowedMailPorts).All(p => p is > 0 and <= 65535) && AllowedMailPorts.Count > 0,
            "allowedDnsSuffixes, allowedSqlPorts e allowedMailPorts: suffissi DNS senza punto iniziale e porte valide.");
        Require(IsUsableFolder(InstallDirectory) && IsUsableFolder(DataDirectory), "installDirectory e dataDirectory: percorsi completi di cartelle locali, non di un disco.");
        Require(string.IsNullOrEmpty(BackupDirectory) || (BackupPattern().IsMatch(BackupDirectory) && !BackupDirectory.Contains("..", StringComparison.Ordinal)),
            "backupDirectory: una cartella locale di SQL Server o una condivisione di rete.");
        Require(string.IsNullOrEmpty(SqlSetupLogin) || SqlLoginPattern().IsMatch(SqlSetupLogin), "sqlSetupLogin: il nome di un utente di SQL Server, senza dominio. Per usare il tuo account di Windows non scriverlo.");
        Require(string.IsNullOrEmpty(SqlWebLogin) == string.IsNullOrEmpty(SqlJobsLogin), "sqlWebLogin e sqlJobsLogin: servono tutti e due, oppure nessuno se li deve creare Setup.");
        Require(UseSqlLogins || string.IsNullOrEmpty(SqlWebLogin), "sqlWebLogin e sqlJobsLogin valgono solo con useSqlLogins.");
        string[] logins = [.. new[] { SqlWebLogin, SqlJobsLogin }.Where(l => !string.IsNullOrEmpty(l)).Select(l => l!)];
        Require(logins.All(l => SqlLoginPattern().IsMatch(l) && !l.Equals("sa", StringComparison.OrdinalIgnoreCase)) && logins.Append(SqlSetupLogin).Distinct(StringComparer.OrdinalIgnoreCase).Count() == logins.Length + 1,
            "sqlWebLogin e sqlJobsLogin: due utenti di SQL Server diversi tra loro e da chi installa, mai sa. Solo lettere, cifre, punti, trattini e trattini bassi.");
        // Somebody in the middle could show any certificate: a Windows account gives away nothing, a password would be lost.
        Require(!AllowUntrustedSqlCertificate || TestEnvironment || !(UseSqlLogins || !string.IsNullOrEmpty(SqlSetupLogin)),
            "allowUntrustedSqlCertificate: non si può usare con una password di SQL Server, perché chi si mette in mezzo la leggerebbe. Installa su questo server il certificato di SQL Server, come spiega il manuale operativo.");
        if (problems.Count == 0)
        {
            Require(!Contains(InstallDirectory, DataDirectory) && !Contains(DataDirectory, InstallDirectory),
                "installDirectory e dataDirectory: una cartella non può stare dentro l'altra.");
        }

        return problems;

        void Require(bool condition, string message)
        {
            if (!condition)
            {
                problems.Add(message);
            }
        }
    }

    private bool IsServiceAccount(string? value, string testValue) =>
        (TestEnvironment && value == testValue) || GmsaPattern().IsMatch(value ?? "");

    private static bool IsUsableFolder(string? path) =>
        path is not null && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && FolderPattern().IsMatch(path) && Path.GetFullPath(path).TrimEnd('\\').Length > 3;

    private static bool Contains(string outer, string inner) =>
        (Path.GetFullPath(inner).TrimEnd('\\') + '\\').StartsWith(Path.GetFullPath(outer).TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]{0,49}$", RegexOptions.CultureInvariant)]
    private static partial Regex SiteNamePattern();

    [GeneratedRegex(@"^(?=.{1,253}$)[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    [GeneratedRegex("^[A-Fa-f0-9]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ThumbprintPattern();

    [GeneratedRegex(@"^[A-Za-z0-9.-]{1,255}\\[A-Za-z0-9._-]{1,63}\$$", RegexOptions.CultureInvariant)]
    private static partial Regex GmsaPattern();

    [GeneratedRegex(@"^(S-1(-[0-9]{1,20}){2,16}|[\w .-]{1,255}\\[\w .&()-]{1,255})$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,255}(\\[A-Za-z0-9_$]{1,16})?(,[0-9]{1,5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlLoginPattern();

    [GeneratedRegex(@"^[A-Za-z]:\\[\w .()\\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex FolderPattern();

    [GeneratedRegex(@"^([A-Za-z]:\\|\\\\[A-Za-z0-9.-]+\\)[\w .()$\\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupPattern();
}
