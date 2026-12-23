using System.Text.Json;
using System.Text.RegularExpressions;

namespace ToolsInventory.Setup;

/// <summary>Answers for the phase 0 trial: publish the site on the loopback address. Never contains passwords.</summary>
public sealed partial record SiteAnswers(string SiteName, string SourceDirectory, string TargetDirectory, int Port, string HostFile)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static SiteAnswers Read(string path) =>
        JsonSerializer.Deserialize<SiteAnswers>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException("The answers file is empty.");

    /// <summary>The name ends up in IIS configuration paths, so only harmless characters are accepted.</summary>
    public bool HasValidSiteName => SiteName is not null && SiteNamePattern().IsMatch(SiteName);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]{0,49}$", RegexOptions.CultureInvariant)]
    private static partial Regex SiteNamePattern();
}
