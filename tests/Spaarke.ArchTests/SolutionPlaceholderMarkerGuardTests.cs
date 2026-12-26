using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Hand-written solution XML must never reach master (ontology D-242: the repo's solution source is always a DEV export).
/// A work branch may carry hand-written XML as a placeholder until the live DEV apply and export, but only with the
/// <see cref="Marker"/> comment in it. This guard fails a build of a pull request into master, or of master itself,
/// while any file under <c>src/dataverse/solutions</c> still carries the marker.
/// </summary>
/// <remarks>
/// Introduced by spaarke-data-onboarding-r1 task 036a (the <c>sprk_RegardingImportBatch</c> lookup, its relationship and the
/// Ontology Service AppendTo privilege). Off GitHub Actions the guard only reports, because a local build cannot tell which
/// branch the work will merge into; the pre-PR step of the project greps for the marker as well.
/// </remarks>
public class SolutionPlaceholderMarkerGuardTests
{
    public const string Marker = "PLACEHOLDER-DEV-EXPORT";

    private static string SolutionsRoot => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");

    /// <summary>True when the build is a pull request into master, or a build of master itself.</summary>
    public static bool TargetsMaster(string? baseRef, string? gitRef) =>
        string.Equals(baseRef, "master", StringComparison.Ordinal)
        || string.Equals(gitRef, "refs/heads/master", StringComparison.Ordinal);

    public static IReadOnlyList<string> FilesWithMarker(string root) =>
        Directory.EnumerateFiles(root, "*.xml", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains(Marker, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(SourceScan.RepoRoot, f))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void NoPlaceholderSolutionXml_ReachesMaster()
    {
        var marked = FilesWithMarker(SolutionsRoot);
        var targetsMaster = TargetsMaster(
            Environment.GetEnvironmentVariable("GITHUB_BASE_REF"),
            Environment.GetEnvironmentVariable("GITHUB_REF"));

        Assert.False(
            targetsMaster && marked.Count > 0,
            $"Hand-written placeholder solution XML is headed for master. Replace each file with the DEV export first (ontology D-242): {string.Join(", ", marked)}");
    }

    [Theory]
    [InlineData("master", null, true)]                       // must fire: pull request into master
    [InlineData(null, "refs/heads/master", true)]            // must fire: master build
    [InlineData("", "refs/heads/work/spaarke-data-onboarding-r1", false)] // must not fire: work-branch push
    [InlineData(null, null, false)]                          // must not fire: local build
    [InlineData("Master", null, false)]                      // ordinal: GitHub reports the exact branch name
    public void TargetsMaster_Decides(string? baseRef, string? gitRef, bool expected) =>
        Assert.Equal(expected, TargetsMaster(baseRef, gitRef));

    [Fact]
    public void FilesWithMarker_FindsAMarkedFile_AndIgnoresAnUnmarkedOne()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sprk-marker-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "marked.xml"), $"<a><!-- {Marker}: test --></a>");
            File.WriteAllText(Path.Combine(dir, "clean.xml"), "<a />");

            var found = FilesWithMarker(dir);

            Assert.Single(found);
            Assert.EndsWith("marked.xml", found[0], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
