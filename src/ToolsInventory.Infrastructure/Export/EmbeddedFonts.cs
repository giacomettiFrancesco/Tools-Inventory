using System.Reflection;

namespace ToolsInventory.Infrastructure.Export;

/// <summary>The fonts inside the program, for documents and pages (OFL-1.1).</summary>
public static class EmbeddedFonts
{
    private const string Prefix = "ToolsInventory.Infrastructure.Export.Fonts.";
    private static readonly string[] Files = ["SourceSans3-Regular.ttf", "SourceSans3-Bold.ttf", "IBMPlexSans-Regular.ttf", "IBMPlexSans-Bold.ttf"];

    /// <summary>Null when the name is not in the list.</summary>
    public static Stream? Open(string fileName) => Files.Contains(fileName, StringComparer.Ordinal)
        ? Assembly.GetExecutingAssembly().GetManifestResourceStream(Prefix + fileName)
        : null;
}
