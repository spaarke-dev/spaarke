using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Xunit;

namespace Spaarke.Rules.Tests.Bundles;

/// <summary>
/// The one reader of a release bundle (task 405ad): every committed release loads and keeps the bytes and hashes of its rules, and a
/// release with a rule that holds a marker (<see cref="RuleMarkers"/>) is refused as a whole.
/// </summary>
public sealed class ReleaseBundleReaderTests
{
    private static string ReleaseFile(string release, string file) => EvaluationFixtures.RepoPath("content", "docketing", "releases", release, file);

    public static IEnumerable<object[]> CommittedReleases() =>
        Directory.EnumerateDirectories(EvaluationFixtures.RepoPath("content", "docketing", "releases")).Order(StringComparer.Ordinal).Select(d => new object[] { Path.GetFileName(d) });

    [Fact(DisplayName = "The control: the committed releases the tests below read are there")]
    public void TheCommittedReleasesAreThere() => Assert.True(CommittedReleases().Count() >= 4);

    [Theory(DisplayName = "405ad: every rule of a committed release is written back with the bytes and the hash its manifest records")]
    [MemberData(nameof(CommittedReleases))]
    public void EveryCommittedRelease_KeepsItsHash(string release)
    {
        using var bundle = JsonDocument.Parse(File.ReadAllBytes(ReleaseFile(release, "bundle.json")));
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(ReleaseFile(release, "manifest.json")));
        var hashes = manifest.RootElement.GetProperty("artifacts").EnumerateArray().ToDictionary(a => a.GetProperty("path").GetString()!, a => a.GetProperty("hash").GetString()!, StringComparer.Ordinal);
        var rules = bundle.RootElement.GetProperty("artifacts").EnumerateArray().Where(a => a.GetProperty("kind").GetString() == ReleaseArtifactKinds.Rule).ToList();

        Assert.NotEmpty(rules);
        foreach (var rule in rules)
        {
            var path = rule.GetProperty("path").GetString()!;
            var json = Encoding.UTF8.GetBytes(rule.GetProperty("content").GetRawText());
            var written = CanonicalJson.Serialize(RuleJson.Parse(json));

            Assert.True(CanonicalJson.Canonicalize(json).AsSpan().SequenceEqual(written), path + " is written back with other bytes");
            Assert.Equal(hashes[path], ContentHash.OfCanonicalBytes(written));
        }

        Assert.Equal(manifest.RootElement.GetProperty("bundleHash").GetString(), ContentHash.ComputeFromJson(File.ReadAllBytes(ReleaseFile(release, "bundle.json"))));
    }

    [Theory(DisplayName = "405ad: every catalog of a committed release keeps the hash its manifest records, and a Task type has a notPayableAction only where its catalog says so")]
    [MemberData(nameof(CommittedReleases))]
    public void CatalogWithoutTheMember_KeepsItsHash(string release)
    {
        using var bundle = JsonDocument.Parse(File.ReadAllBytes(ReleaseFile(release, "bundle.json")));
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(ReleaseFile(release, "manifest.json")));
        var hashes = manifest.RootElement.GetProperty("artifacts").EnumerateArray().ToDictionary(a => a.GetProperty("path").GetString()!, a => a.GetProperty("hash").GetString()!, StringComparer.Ordinal);
        var catalogs = bundle.RootElement.GetProperty("artifacts").EnumerateArray().Where(a => a.GetProperty("kind").GetString() == ReleaseArtifactKinds.Catalog).ToList();

        Assert.NotEmpty(catalogs);
        foreach (var catalog in catalogs)
        {
            var path = catalog.GetProperty("path").GetString()!;
            var json = catalog.GetProperty("content").GetRawText();
            var loaded = CatalogLoader.Load(json, path);

            Assert.True(loaded.Succeeded, string.Join("; ", loaded.Diagnostics));
            Assert.Equal(json.Contains("\"notPayableAction\"", StringComparison.Ordinal), loaded.Value!.TaskTypes.Any(t => t.NotPayableActionCode is not null));
            Assert.Equal(hashes[path], ContentHash.ComputeFromJson(Encoding.UTF8.GetBytes(json)));
        }
    }

    [Theory(DisplayName = "405ad: every committed release is still loaded")]
    [MemberData(nameof(CommittedReleases))]
    public void EveryCommittedRelease_IsStillLoaded(string release)
    {
        var load = ReleaseBundleReader.Read(File.ReadAllBytes(ReleaseFile(release, "bundle.json")));

        Assert.Empty(load.Problems);
        Assert.False(load.HoldsMarker);
        Assert.NotEmpty(load.Content!.Rules);
    }

    [Theory(DisplayName = "405ad: a release with one rule that holds a marker is refused, and the problem names the rule, the kind and the place")]
    [MemberData(nameof(UnknownMarkerCases.Kinds), MemberType = typeof(UnknownMarkerCases))]
    public void ARuleWithAMarker_RefusesTheRelease(string kind)
    {
        var (bundle, ruleKey, pointer) = UnknownMarkerCases.Put(File.ReadAllBytes(ReleaseFile("2027.Q1-draft2", "bundle.json")), kind);

        var load = ReleaseBundleReader.Read(Encoding.UTF8.GetBytes(bundle.ToJsonString()));

        Assert.Null(load.Content);
        Assert.True(load.HoldsMarker);
        var problem = Assert.Single(load.Problems);
        Assert.Contains(ruleKey, problem, StringComparison.Ordinal);
        Assert.Contains(kind, problem, StringComparison.Ordinal);
        Assert.Contains(pointer, problem, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ad: there is a case for every kind of marker")]
    public void EveryKindOfMarkerHasACase() =>
        Assert.Equal(Enum.GetValues<RuleMarkerKind>().Order(), UnknownMarkerCases.All.Select(c => c.Kind).Order());
}
