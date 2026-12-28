using System.Text.Json;
using FluentAssertions;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Cli.Tests.Bundle;

/// <summary>
/// Release re-cut of 2026-12-14 (owner: "Yes build new one"; task 411e bundle stop): the catalog relabel of <c>SYS.TASK.MISSED</c>
/// ("Task date passed") reaches a user only through a release bundle, and a release's content never changes (task 210: a rebuilt bundle
/// under the same id is <c>content_conflict</c>), so two new releases were cut and the old ones kept. These tests pin what each new
/// release is: the build's identity, hash and counts, and exactly how it differs from the release it follows.
/// </summary>
public sealed class RecutReleaseTests
{
    public static TheoryData<string, string, string, int, int> Releases() => new()
    {
        // folder (= version label), release id, bundle hash, artifacts, rules
        { "2027.Q1-draft2", "docketing/us/2027.Q1-draft2", "sha256:25505910e31e993feab26361cf70c5bd85aac9e0814fb22d927654ca434dfaad", 82, 46 },
        { "2027.Q1-full-draft2", "docketing/full/2027.Q1-full-draft2", "sha256:a64fd6b30513bbf596eaf523ce8003f728a7607b6a12217931034be6f48f5a5b", 1534, 1491 },
    };

    [Theory(DisplayName = "re-cut 2026-12-14: the new release's bundle matches its manifest, with its id, label, hash and counts, and nothing verified")]
    [MemberData(nameof(Releases))]
    public void Bundle_MatchesItsManifest(string folder, string releaseId, string bundleHash, int artifacts, int rules)
    {
        var (manifest, bundle) = Read(folder);

        manifest.FindBundleMismatch(bundle).Should().BeNull();
        manifest.ReleaseId.Should().Be(releaseId);
        manifest.VersionLabel.Should().Be(folder);
        manifest.BundleHash.Should().Be(bundleHash);
        manifest.Artifacts.Should().HaveCount(artifacts);
        manifest.Artifacts.Count(a => a.Kind == "rule").Should().Be(rules);
        manifest.AssuranceCounts.Verified.Should().Be(0);
    }

    [Fact(DisplayName = "re-cut 2026-12-14: 2027.Q1-draft2 is 2027.Q1-draft plus 9 catalogs and 11 signal maps, with GENERIC changed and every rule unchanged")]
    public void Draft2_AddsTwentyArtifacts_AndChangesOnlyGeneric()
    {
        var (added, removed, changed) = Compare("2027.Q1-draft", "2027.Q1-draft2");

        removed.Should().BeEmpty();
        changed.Should().Equal("catalog/GENERIC.json");
        added.Should().HaveCount(20);
        added.Count(p => p.StartsWith("catalog/", StringComparison.Ordinal)).Should().Be(9);
        added.Count(p => p.StartsWith("signal-map/", StringComparison.Ordinal)).Should().Be(11);
        added.Should().NotContain(p => p.StartsWith("rules/", StringComparison.Ordinal), "no rule (and so no outcome) is new");
    }

    [Fact(DisplayName = "re-cut 2026-12-14: 2027.Q1-full-draft2 is 2027.Q1-full-draft with only catalog/GENERIC.json changed")]
    public void FullDraft2_ChangesOnlyGeneric()
    {
        var (added, removed, changed) = Compare("2027.Q1-full-draft", "2027.Q1-full-draft2");

        added.Should().BeEmpty();
        removed.Should().BeEmpty();
        changed.Should().Equal("catalog/GENERIC.json");
    }

    [Theory(DisplayName = "re-cut 2026-12-14: the GENERIC catalog of the new release labels SYS.TASK.MISSED Task date passed and adds the two system review Task types")]
    [InlineData("2027.Q1-draft2")]
    [InlineData("2027.Q1-full-draft2")]
    public void Generic_IsTheRelabelledCatalog(string folder)
    {
        using var bundle = JsonDocument.Parse(Read(folder).Bundle);
        var generic = bundle.RootElement.GetProperty("artifacts").EnumerateArray()
            .Single(a => a.GetProperty("path").GetString() == "catalog/GENERIC.json").GetProperty("content");

        generic.GetProperty("actionTypes").EnumerateArray()
            .Single(t => t.GetProperty("code").GetString() == "SYS.TASK.MISSED").GetProperty("label").GetString().Should().Be("Task date passed");
        generic.GetProperty("taskTypes").EnumerateArray().Select(t => t.GetProperty("code").GetString())
            .Should().Equal("SYS.HELD_FIELD_CHANGE", "SYS.DOCKET_CANDIDATE");
    }

    private static (ReleaseManifest Manifest, byte[] Bundle) Read(string folder)
    {
        var release = Path.Combine(RepoContent.Root, "releases", folder);
        return (ReleaseManifest.Parse(File.ReadAllBytes(Path.Combine(release, "manifest.json"))), File.ReadAllBytes(Path.Combine(release, "bundle.json")));
    }

    /// <summary>Artifact paths added, removed and changed (by content hash) from <paramref name="before"/> to <paramref name="after"/>, ordinal.</summary>
    private static (List<string> Added, List<string> Removed, List<string> Changed) Compare(string before, string after)
    {
        var old = Read(before).Manifest.Artifacts.ToDictionary(a => a.Path, a => a.Hash, StringComparer.Ordinal);
        var @new = Read(after).Manifest.Artifacts.ToDictionary(a => a.Path, a => a.Hash, StringComparer.Ordinal);

        return (
            @new.Keys.Except(old.Keys).Order(StringComparer.Ordinal).ToList(),
            old.Keys.Except(@new.Keys).Order(StringComparer.Ordinal).ToList(),
            @new.Keys.Intersect(old.Keys).Where(p => old[p] != @new[p]).Order(StringComparer.Ordinal).ToList());
    }
}
