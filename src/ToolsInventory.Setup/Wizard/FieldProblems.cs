using System.Text.RegularExpressions;

namespace ToolsInventory.Setup.Wizard;

/// <summary>The problems of the answers, each with the fields that it concerns. The silent mode writes their names, the window marks them.</summary>
internal static partial class FieldProblems
{
    /// <summary>What a window calls "how to sign in to SQL Server" is made of several fields.</summary>
    public const string SignIn = "signIn";

    public static IReadOnlyList<(IReadOnlyList<string> Keys, string Text)> Of(SetupAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        return [.. answers.Problems().Select(Split)];
    }

    internal static (IReadOnlyList<string> Keys, string Text) Split(string problem)
    {
        var match = Names().Match(problem);
        var keys = match.Groups["name"].Captures.Select(c => c.Value.StartsWith("sql", StringComparison.Ordinal) && c.Value != "sqlServer" ? SignIn : c.Value).Distinct().ToList();
        return keys.Count == 0 ? ([], problem)
            : keys.Contains("certificateThumbprint") ? (keys, "Scegli il certificato del sito, oppure importalo.")
            : (keys, EngineLine.Sentence(problem[match.Length..]));
    }

    [GeneratedRegex("^(?<name>[a-z]+([A-Z][a-z]+)*)((, | e )(?<name>[a-z]+([A-Z][a-z]+)+))*:", RegexOptions.CultureInvariant)]
    private static partial Regex Names();
}
