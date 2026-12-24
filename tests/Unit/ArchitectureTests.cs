using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ToolsInventory.Tests.Unit;

/// <summary>Verifies the dependency arrows of PROGETTAZIONE.md §1 on the project files.</summary>
public class ArchitectureTests
{
    private static readonly Dictionary<string, string[]> AllowedReferences = new()
    {
        ["Domain"] = [],
        ["Application"] = ["Domain"],
        ["Infrastructure"] = ["Application"],
        ["Web"] = ["Infrastructure"],
        ["Jobs"] = ["Infrastructure"],
        ["Setup"] = ["Infrastructure"],
        ["DevAuth"] = ["Web"],
    };

    /// <summary>Layers that must stay free of any package.</summary>
    private static readonly string[] WithoutPackages = ["Domain", "Application"];

    [Fact]
    public void Projects_respect_the_dependency_rules()
    {
        var projects = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories);
        Assert.Equal(AllowedReferences.Count, projects.Length);
        Assert.Empty(projects.SelectMany(p => Violations(ShortName(p), XDocument.Load(p))));
    }

    [Theory]
    [InlineData("Domain", "<ProjectReference Include=\"../ToolsInventory.Infrastructure/ToolsInventory.Infrastructure.csproj\" />")]
    [InlineData("Web", "<ProjectReference Include=\"../ToolsInventory.DevAuth/ToolsInventory.DevAuth.csproj\" />")]
    [InlineData("Domain", "<PackageReference Include=\"Microsoft.EntityFrameworkCore\" />")]
    [InlineData("Application", "<FrameworkReference Include=\"Microsoft.AspNetCore.App\" />")]
    public void A_forbidden_dependency_is_reported(string project, string reference)
    {
        var document = XDocument.Parse($"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>{reference}</ItemGroup></Project>");
        Assert.Single(Violations(project, document));
    }

    [Fact]
    [Trait("Req", "SEC-06")]
    public void Pages_never_switch_off_encoding_or_use_inline_code()
    {
        var pages = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "ToolsInventory.Web"), "*.cshtml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(pages);
        foreach (var page in pages)
        {
            var text = File.ReadAllText(page);
            Assert.DoesNotContain("Html.Raw", text, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"(?i)<script(?![^>]*\bsrc=)|\son[a-z]+\s*=|\sstyle\s*=|<style|javascript:", text);
        }
    }

    /// <summary>With a plain "action" the framework does not add the antiforgery token, and the browser gets a refusal.</summary>
    [Fact]
    [Trait("Req", "SEC-04")]
    public void Every_form_that_changes_something_carries_its_token()
    {
        var pages = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "ToolsInventory.Web", "Pages"), "*.cshtml", SearchOption.AllDirectories);
        var forms = pages.SelectMany(p => Regex.Matches(File.ReadAllText(p), "<form[^>]*method=\"post\"[^>]*>").Select(m => (Page: Path.GetFileName(p), Tag: m.Value))).ToList();
        Assert.True(forms.Count > 10);
        Assert.DoesNotContain(forms, f => Regex.IsMatch(f.Tag, "\\saction="));
    }

    /// <summary>
    /// The file with the connection in use can be written by the site. Whoever opens a connection must first look at where it leads
    /// (SEC-16): these files do, and nobody else opens one.
    /// </summary>
    [Fact]
    [Trait("Req", "SEC-16")]
    public void Only_known_files_open_a_connection_to_a_server_they_have_checked()
    {
        var source = Path.Combine(RepositoryRoot(), "src");
        var files = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && Regex.IsMatch(File.ReadAllText(f), @"new SqlConnection\(|InstallationFiles\.ConnectionString\("))
            .Select(f => Path.GetFileName(f)).Order();
        Assert.Equal(["ConnectionManager.cs", "InstallationDatabase.cs"], files);
    }

    /// <summary>These calls bypass guard and audit. Each exception must be justified here.</summary>
    [Fact]
    [Trait("Req", "FR-061")]
    public void Only_known_files_write_without_the_change_tracker()
    {
        string[] allowed =
        [
            "SchemaInstaller.cs", // Schema, run by Setup.
            "InstallationScript.cs", // Schema and accounts, run by Setup or by the administrator of SQL Server.
            "ConnectionManager.cs", // Ends the maintenance left by a change of database that failed, before the site starts.
            "InstallationDatabase.cs", // Setup only: activation, maintenance, copies. It leaves its trace in the event log of Windows.
            "JobRunner.cs", // Its own record of the runs, after the guard.
            "DevDatabase.cs", // Development only.
            "CalibrationStore.cs", // Numbers kept for a form that is open: they are not data yet, and the calibration that uses one is audited (DEC-087).
            "SqlDocumentStore.cs", // Streams the content inside a unit of work and adds its own audit entry.
        ];
        var source = Path.Combine(RepositoryRoot(), "src");
        var files = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\.(ExecuteUpdate|ExecuteDelete|ExecuteSql|ExecuteNonQuery)\w*\s*\(|SqlQuery(Raw)?<\w+>\(\s*\$*""""""[^""]*\b(INSERT INTO|UPDATE|DELETE)\b"))
            .Select(f => Path.GetFileName(f)).Order();
        Assert.Equal(allowed.Order(), files);
    }

    private static IEnumerable<string> Violations(string project, XDocument document)
    {
        foreach (var reference in document.Descendants("ProjectReference"))
        {
            var target = ShortName(reference.Attribute("Include")!.Value);
            if (!AllowedReferences[project].Contains(target))
            {
                yield return $"{project} must not reference {target}.";
            }
        }

        if (WithoutPackages.Contains(project))
        {
            foreach (var reference in document.Descendants().Where(e => e.Name.LocalName is "PackageReference" or "FrameworkReference"))
            {
                yield return $"{project} must not depend on {reference.Attribute("Include")!.Value}.";
            }
        }
    }

    private static string ShortName(string path) =>
        Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).Replace("ToolsInventory.", "", StringComparison.Ordinal);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ToolsInventory.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
