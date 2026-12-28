using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Input;

/// <summary>
/// Source-scan guard for the legacy folder (enforcement ladder: guard rung). The tool must open the
/// allow-listed files by exact name and never list, glob or walk the folder, because a listing could
/// reach the credential and personal-data files that sit beside the rule tables.
/// Enforced by: this test, run by the project's own test suite.
/// </summary>
/// <remarks>
/// One exemption (task 606b): the <c>Stage</c> folder. Its command (<c>backfill-stage</c>) walks the repository's own rule files under
/// <c>content/docketing</c> to set the rule stage; it is given no legacy folder and never reads legacy data. The exemption is held to
/// that: <see cref="TheStageCommandNeverTouchesLegacyData"/> fails when a file in that folder names the legacy reader, the allow-list or the
/// legacy folder, so the exemption cannot become a way to list the legacy folder.
/// </remarks>
public partial class FolderEnumerationGuardTests
{
    [GeneratedRegex(@"\b(GetFiles|EnumerateFiles|GetDirectories|EnumerateDirectories|GetFileSystemEntries|EnumerateFileSystemEntries|EnumerateFileSystemInfos|GetFileSystemInfos)\s*\(|new\s+FileSystemWatcher")]
    private static partial Regex Enumeration();

    // --- must fire -------------------------------------------------------------------------

    [Theory]
    [InlineData("var all = Directory.GetFiles(folder, \"*.json\");")]
    [InlineData("foreach (var f in Directory.EnumerateFiles(folder))")]
    [InlineData("new DirectoryInfo(folder).GetFiles()")]
    [InlineData("Directory.EnumerateFileSystemEntries(folder)")]
    public void Scan_ForACodeLineThatListsAFolder_Fires(string line)
    {
        Enumeration().IsMatch(line).Should().BeTrue();
    }

    // --- must not fire ---------------------------------------------------------------------

    [Theory]
    [InlineData("var path = Path.Combine(Folder, table.FileName);")]
    [InlineData("if (!Directory.Exists(request.LegacyFolder))")]
    [InlineData("var bytes = File.ReadAllBytes(path);")]
    public void Scan_ForACodeLineThatNamesOneFile_DoesNotFire(string line)
    {
        Enumeration().IsMatch(line).Should().BeFalse();
    }

    [Fact]
    public void Scan_OverTheToolSource_FindsNoFolderListing()
    {
        var source = ToolSourceFolder();

        var offenders = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !IsStageCommandFile(source, f))
            .Where(f => File.ReadAllLines(f).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && Enumeration().IsMatch(l)))
            .Select(f => Path.GetRelativePath(source, f))
            .ToArray();

        offenders.Should().BeEmpty("the tool reads allow-listed files by exact name and never enumerates the legacy folder");
    }

    [Fact]
    public void TheStageCommandNeverTouchesLegacyData()
    {
        var source = ToolSourceFolder();
        var stageFiles = Directory.GetFiles(Path.Combine(source, "Stage"), "*.cs", SearchOption.AllDirectories);
        var legacyNames = new[] { "LegacyFolder", "DefaultLegacyFolder", "AllowedTables", "ForbiddenTables", "LegacyTableReader", "FreezeManifest", "--legacy" };

        stageFiles.Should().NotBeEmpty("the exemption names a folder that exists; an empty one would exempt nothing");
        var offenders = stageFiles
            .Where(f => File.ReadAllLines(f).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && legacyNames.Any(n => l.Contains(n, StringComparison.Ordinal))))
            .Select(f => Path.GetRelativePath(source, f))
            .ToArray();

        offenders.Should().BeEmpty("the stage command is exempt from the folder-listing guard only because it never reads legacy data");
    }

    [Theory]
    [InlineData("Stage", true)]
    [InlineData("Input", false)]
    [InlineData("Assemble", false)]
    [InlineData("Stagecoach", false)]
    public void TheExemptionIsOnlyTheStageFolder(string folder, bool exempt)
    {
        var source = Path.Combine(Path.GetTempPath(), "tool-source");

        IsStageCommandFile(source, Path.Combine(source, folder, "Anything.cs")).Should().Be(exempt);
        IsStageCommandFile(source, Path.Combine(source, "Program.cs")).Should().BeFalse();
    }

    private static bool IsStageCommandFile(string source, string file) =>
        Path.GetRelativePath(source, file).StartsWith("Stage" + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static string ToolSourceFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "server", "tools", "Spaarke.Rules.Migration");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find src/server/tools/Spaarke.Rules.Migration above the test output folder.");
    }
}
