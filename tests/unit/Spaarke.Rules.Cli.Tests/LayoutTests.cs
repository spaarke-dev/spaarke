using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// The layout of <c>content/docketing/</c> (task 200 step 1): the README's layout section names exactly the folders on disk, the
/// area folders exist, and the seed catalog is the shared one.
/// </summary>
public sealed partial class LayoutTests
{
    private const string Heading = "## Layout and the CLI";

    [Fact(DisplayName = "Layout: the README layout section names exactly the top-level folders on disk")]
    public void ReadmeLayout_MatchesFoldersOnDisk()
    {
        var named = LayoutRows().Select(path => path.Split('/')[0]).ToHashSet(StringComparer.Ordinal);
        var onDisk = Directory.EnumerateDirectories(RepoContent.Root).Select(d => Path.GetFileName(d)).ToHashSet(StringComparer.Ordinal);

        named.Should().BeEquivalentTo(onDisk, "the README layout section and the folders of content/docketing must agree: update " + Heading + " when a folder is added or removed");
    }

    [Fact(DisplayName = "Layout: every concrete folder the README layout section names exists on disk")]
    public void ReadmeLayout_ConcreteFoldersExist()
    {
        foreach (var path in LayoutRows().Where(p => !p.Contains('{', StringComparison.Ordinal) && !p.Contains('*', StringComparison.Ordinal)))
        {
            Directory.Exists(Path.Combine(RepoContent.Root, path.TrimEnd('/'))).Should().BeTrue(path + " is in the README layout section but not on disk");
        }
    }

    [Theory(DisplayName = "Layout: the US area folders exist so content tasks never create a folder in the same place")]
    [InlineData("rules/US/PAT")]
    [InlineData("rules/US/TM")]
    [InlineData("rules/US/DES")]
    [InlineData("signal-map")]
    [InlineData("parameters")]
    [InlineData("releases")]
    public void AreaFolders_Exist(string folder)
    {
        Directory.Exists(Path.Combine(RepoContent.Root, folder)).Should().BeTrue();
        File.Exists(Path.Combine(RepoContent.Root, folder, ".gitkeep")).Should().BeTrue(folder + " is empty and needs its .gitkeep so git keeps it");
    }

    [Fact(DisplayName = "Layout: the seed catalog is catalog/GENERIC.json with the system Task missed Action")]
    public void GenericCatalog_IsTheSharedSeed()
    {
        var generic = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(RepoContent.Root, "catalog", "GENERIC.json")))!;

        generic["catalogId"]!.GetValue<string>().Should().Be("GENERIC");
        generic["assurance"]!.GetValue<string>().Should().Be("authored-draft");
        generic["actionTypes"]!.AsArray().Select(a => a!["code"]!.GetValue<string>()).Should().Contain("SYS.TASK.MISSED");
    }

    private static List<string> LayoutRows()
    {
        var readme = File.ReadAllText(Path.Combine(RepoContent.Root, "README.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = readme.IndexOf(Heading, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the README must have a '" + Heading + "' section");
        var next = readme.IndexOf("\n#", start + Heading.Length, StringComparison.Ordinal);
        var section = next < 0 ? readme[start..] : readme[start..next];
        return section.Split('\n')
            .Select(line => FirstCell().Match(line))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .ToList();
    }

    [GeneratedRegex(@"^\| `([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex FirstCell();
}
