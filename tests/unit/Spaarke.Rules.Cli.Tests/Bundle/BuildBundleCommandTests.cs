using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Cli.Bundle;
using Spaarke.Rules.Cli.Commands;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Cli.Tests.Bundle;

/// <summary>
/// <c>build-bundle</c> (task 201, FR-10, FR-13): a deterministic release bundle and manifest, built only from a valid release.
/// </summary>
public sealed class BuildBundleCommandTests
{
    private const string ReleaseId = "docketing/us/test.1";
    private const string Label = "test-draft";

    private static readonly BundleOptions Options = new(ReleaseId, Label, "2027-01-01", "1.0.0");

    private static CliRun Build(string contentRoot, string outFolder, params string[] extra) =>
        Cli.Run(["build-bundle", contentRoot, "--release-id", ReleaseId, "--version-label", Label, "--effective-date", "2027-01-01", "--out", outFolder, .. extra]);

    private static byte[] BundleOf(string outFolder) => File.ReadAllBytes(Path.Combine(outFolder, BuildBundleCommand.BundleFileName));

    private static byte[] ManifestOf(string outFolder) => File.ReadAllBytes(Path.Combine(outFolder, BuildBundleCommand.ManifestFileName));

    // ---- determinism -------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "build-bundle: two runs give byte-identical bundles and manifests and the same bundle hash")]
    public void TwoRuns_AreByteIdentical()
    {
        using var content = TempContent.WithValidRule();
        using var first = new TempFolder();
        using var second = new TempFolder();

        var one = Build(content.Root, first.Path);
        var two = Build(content.Root, second.Path);

        one.Exit.Should().Be(ExitCodes.Ok, one.Out + one.Err);
        two.Exit.Should().Be(ExitCodes.Ok, two.Out + two.Err);
        BundleOf(first.Path).Should().Equal(BundleOf(second.Path));
        ManifestOf(first.Path).Should().Equal(ManifestOf(second.Path));
        ReleaseManifest.Parse(ManifestOf(first.Path)).BundleHash.Should().Be(ReleaseManifest.Parse(ManifestOf(second.Path)).BundleHash);
    }

    [Fact(DisplayName = "build-bundle: the same content in a different folder gives the same bytes (no machine path in the bundle)")]
    public void SameContentElsewhere_GivesSameBytes()
    {
        using var content = TempContent.WithValidRule();
        using var copy = TempContent.WithValidRule();
        using var first = new TempFolder();
        using var second = new TempFolder();

        Build(content.Root, first.Path).Exit.Should().Be(ExitCodes.Ok);
        Build(copy.Root, second.Path).Exit.Should().Be(ExitCodes.Ok);

        BundleOf(first.Path).Should().Equal(BundleOf(second.Path));
        Encoding.UTF8.GetString(BundleOf(first.Path)).Should().NotContain(content.Root).And.NotContain("\\");
    }

    [Fact(DisplayName = "build-bundle: files read in another order, or edited to another key order and whitespace, give the same bundle")]
    public void OrderAndWhitespace_DoNotMatter()
    {
        using var content = TempContent.WithValidRule();
        var baseline = BundleBuilder.Build(ContentTree.Load(content.Root), Options);

        var reordered = ContentTree.Load(content.Root);
        reordered.Artifacts.Reverse();
        BundleBuilder.Build(reordered, Options).Bundle.Should().Equal(baseline.Bundle);

        var respaced = ContentTree.Load(content.Root);
        var index = respaced.Artifacts.FindIndex(a => a.Kind == ReleaseArtifactKinds.Rule);
        var rule = JsonNode.Parse(respaced.Artifacts[index].Json)!.AsObject();
        var keys = rule.Select(p => p.Key).Reverse().ToList();
        var shuffled = new JsonObject();
        foreach (var key in keys)
        {
            shuffled[key] = rule[key]!.DeepClone();
        }

        respaced.Artifacts[index] = respaced.Artifacts[index] with { Json = shuffled.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\n", "\r\n", StringComparison.Ordinal) };
        BundleBuilder.Build(respaced, Options).Bundle.Should().Equal(baseline.Bundle);
    }

    [Theory(DisplayName = "build-bundle: a different current culture gives the same bytes")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void Culture_DoesNotMatter(string culture)
    {
        using var content = TempContent.WithValidRule();
        using var first = new TempFolder();
        using var second = new TempFolder();
        Build(content.Root, first.Path).Exit.Should().Be(ExitCodes.Ok);

        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Build(content.Root, second.Path).Exit.Should().Be(ExitCodes.Ok);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved;
        }

        BundleOf(first.Path).Should().Equal(BundleOf(second.Path));
        ManifestOf(first.Path).Should().Equal(ManifestOf(second.Path));
    }

    [Fact(DisplayName = "build-bundle: the bundle is its own canonical form, so its hash is the SHA-256 of the file; no byte-order mark, no CR, no trailing newline")]
    public void Bundle_IsCanonicalAndHashedAsWritten()
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);

        var bundle = BundleOf(folder.Path);
        var manifest = ReleaseManifest.Parse(ManifestOf(folder.Path));

        CanonicalJson.Canonicalize(bundle).Should().Equal(bundle);
        manifest.BundleHash.Should().Be("sha256:" + Convert.ToHexStringLower(SHA256.HashData(bundle)));
        manifest.BundleBytes.Should().Be(bundle.Length);
        bundle[0].Should().Be((byte)'{');
        bundle[^1].Should().Be((byte)'}');
        bundle.Should().NotContain((byte)'\r').And.NotContain((byte)'\n');
        manifest.FindBundleMismatch(bundle).Should().BeNull();

        var text = Encoding.UTF8.GetString(ManifestOf(folder.Path));
        text.Should().NotContain("\r").And.EndWith("}\n");
    }

    // ---- acceptance: any single value changes the hash ----------------------------------------------------------------

    [Fact(DisplayName = "build-bundle: changing any single value of a rule, a catalog or a parameter set changes the bundle hash")]
    public void AnySingleValue_ChangesTheHash()
    {
        using var content = TempContent.WithValidRule();
        var tree = ContentTree.Load(content.Root);
        var baseline = BundleBuilder.Build(tree, Options).Manifest!.BundleHash;

        var changed = 0;
        foreach (var kind in new[] { ReleaseArtifactKinds.Rule, ReleaseArtifactKinds.Catalog, ReleaseArtifactKinds.Parameters })
        {
            var index = tree.Artifacts.FindIndex(a => a.Kind == kind && !a.Source.EndsWith("GENERIC.json", StringComparison.Ordinal));
            var original = tree.Artifacts[index];
            foreach (var leaf in Leaves(JsonNode.Parse(original.Json)!))
            {
                var mutated = JsonNode.Parse(original.Json)!;
                Mutate(mutated, leaf);
                tree.Artifacts[index] = original with { Json = mutated.ToJsonString() };

                var result = BundleBuilder.Build(tree, Options);
                result.Manifest.Should().NotBeNull(string.Join("; ", result.Findings));
                result.Manifest!.BundleHash.Should().NotBe(baseline, original.Source + " " + leaf);
                changed++;
            }

            tree.Artifacts[index] = original;
        }

        changed.Should().BeGreaterThan(60, "the check must really run over many values, not none");
        BundleBuilder.Build(tree, Options).Manifest!.BundleHash.Should().Be(baseline);
    }

    [Fact(DisplayName = "build-bundle: a changed rule value changes the bundle hash through the command, and the manifest records the rule's new hash")]
    public void ChangedRule_ChangesHashThroughTheCommand()
    {
        using var content = TempContent.WithValidRule();
        using var before = new TempFolder();
        using var after = new TempFolder();
        Build(content.Root, before.Path).Exit.Should().Be(ExitCodes.Ok);

        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["title"] = rule["title"]!.GetValue<string>() + " (revised)");
        Build(content.Root, after.Path).Exit.Should().Be(ExitCodes.Ok);

        var one = ReleaseManifest.Parse(ManifestOf(before.Path));
        var two = ReleaseManifest.Parse(ManifestOf(after.Path));
        two.BundleHash.Should().NotBe(one.BundleHash);
        var rule = "rules/US/PAT/US-PAT-OA-NONFINAL.json";
        two.Artifacts.Single(a => a.Path == rule).Hash.Should().NotBe(one.Artifacts.Single(a => a.Path == rule).Hash);
        two.Artifacts.Where(a => a.Path != rule).Should().Equal(one.Artifacts.Where(a => a.Path != rule), "only the changed rule's entry moves");
    }

    // ---- acceptance: the manifest ------------------------------------------------------------------------------------

    [Fact(DisplayName = "build-bundle: the manifest lists every artifact with its content hash, and the assurance tier counts add up")]
    public void Manifest_ListsEveryArtifact()
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);

        var manifest = ReleaseManifest.Parse(ManifestOf(folder.Path));

        var files = new[] { "calendars", "catalog", "parameters", "rules", "signal-map" }
            .Where(name => Directory.Exists(Path.Combine(content.Root, name)))
            .SelectMany(name => Directory.EnumerateFiles(Path.Combine(content.Root, name), "*.json", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(content.Root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        manifest.Artifacts.Select(a => a.Path).Should().Equal(files);
        foreach (var artifact in manifest.Artifacts)
        {
            artifact.Hash.Should().Be(ContentHash.ComputeFromJson(content.Read(artifact.Path)), artifact.Path);
            artifact.Bytes.Should().Be(CanonicalJson.Canonicalize(content.Read(artifact.Path)).Length);
        }

        manifest.Artifacts.Select(a => a.Kind).Distinct().Order(StringComparer.Ordinal)
            .Should().Equal(ReleaseArtifactKinds.Calendar, ReleaseArtifactKinds.Catalog, ReleaseArtifactKinds.Parameters, ReleaseArtifactKinds.Rule);
        // Tallied here from the files themselves, not from the manifest, so a wrong count in the builder cannot agree with the test.
        var tiers = manifest.Artifacts.Select(a => JsonNode.Parse(content.Read(a.Path))!["assurance"]!.GetValue<string>()).ToList();
        tiers.Should().Contain("migrated-draft", "the example rule is a migrated draft, so the counts are not all one tier");
        manifest.AssuranceCounts.Should().Be(new ReleaseAssuranceCounts(
            tiers.Count(t => t == "migrated-draft"), tiers.Count(t => t == "helios-draft"), tiers.Count(t => t == "authored-draft"), 0));
        manifest.Artifacts.Select(a => a.Assurance).Should().Equal(tiers);
        manifest.ReleaseId.Should().Be(ReleaseId);
        manifest.VersionLabel.Should().Be(Label);
        manifest.EffectiveDate.Should().Be("2027-01-01");
        manifest.SchemaVersion.Should().Be(RuleDocument.SupportedSchemaVersion);
        manifest.TzdbVersion.Should().Be(PinnedTimeZoneData.PinnedTzdbVersion);
        manifest.DateLibraryVersion.Should().StartWith("NodaTime ");
        manifest.EngineVersion.Should().NotBeNullOrWhiteSpace().And.NotContain("+");
        manifest.Calendars.Select(c => c.CalendarId).Should().Contain(["EPO", "USPTO", "WIPO"]);
        manifest.Calendars.Single(c => c.CalendarId == "USPTO").CalendarVersion.Should().NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName = "build-bundle: the tier counts follow the tiers of the files")]
    public void AssuranceCounts_FollowTheFiles()
    {
        using var content = TempContent.WithValidRule();
        var tree = ContentTree.Load(content.Root);
        var parameters = tree.Artifacts.FindIndex(a => a.Kind == ReleaseArtifactKinds.Parameters);
        var rule = tree.Artifacts.FindIndex(a => a.Kind == ReleaseArtifactKinds.Rule);
        tree.Artifacts[parameters] = tree.Artifacts[parameters] with { Json = SetAssurance(tree.Artifacts[parameters].Json, "helios-draft") };
        tree.Artifacts[rule] = tree.Artifacts[rule] with { Json = SetAssurance(tree.Artifacts[rule].Json, "migrated-draft") };

        var manifest = BundleBuilder.Build(tree, Options).Manifest!;

        manifest.AssuranceCounts.Should().Be(new ReleaseAssuranceCounts(MigratedDraft: 1, HeliosDraft: 1, AuthoredDraft: tree.Artifacts.Count - 2, Verified: 0));
        manifest.Artifacts.Single(a => a.Kind == ReleaseArtifactKinds.Rule).Assurance.Should().Be("migrated-draft");
    }

    [Fact(DisplayName = "build-bundle: the provisional days of the production calendars are visible in the manifest (task 204)")]
    public void ProvisionalDays_AreInTheManifest()
    {
        using var folder = new TempFolder();

        var run = Build(RepoContent.Root, folder.Path);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        var manifest = ReleaseManifest.Parse(ManifestOf(folder.Path));
        manifest.Calendars.Single(c => c.CalendarId == "USPTO").ProvisionalDays.Should().NotBeEmpty();
        var epo = manifest.Calendars.Single(c => c.CalendarId == "EPO");
        epo.Kind.Should().Be("union");
        epo.ProvisionalDays.Should().NotBeEmpty("the union shows the provisional days of its members");
        foreach (var calendar in manifest.Calendars)
        {
            calendar.ProvisionalDays.Should().OnlyContain(day => string.CompareOrdinal(day, calendar.CoverageFrom) >= 0 && string.CompareOrdinal(day, calendar.CoverageTo) <= 0);
        }
    }

    [Fact(DisplayName = "build-bundle: a closed day marked provisional is listed for its calendar and for the union that contains it, and an unmarked day is not")]
    public void ProvisionalDay_IsListedForCalendarAndUnion()
    {
        using var content = TempContent.WithValidRule();
        using var before = new TempFolder();
        using var after = new TempFolder();
        Build(content.Root, before.Path).Exit.Should().Be(ExitCodes.Ok);
        var baseline = ReleaseManifest.Parse(ManifestOf(before.Path));

        var marked = string.Empty;
        var unmarked = string.Empty;
        content.Edit("calendars/EPO-offices/EPO-MUNICH.json", calendar =>
        {
            var days = calendar["closedDays"]!.AsArray();
            marked = days[0]!["date"]!.GetValue<string>();
            unmarked = days[1]!["date"]!.GetValue<string>();
            days[0]!["provisional"] = true;
        });
        Build(content.Root, after.Path).Exit.Should().Be(ExitCodes.Ok);
        var edited = ReleaseManifest.Parse(ManifestOf(after.Path));

        IReadOnlyList<string> Days(ReleaseManifest manifest, string id) => manifest.Calendars.Single(c => c.CalendarId == id).ProvisionalDays;
        Days(baseline, "EPO-MUNICH").Should().NotContain(marked, "the day was not provisional before the edit");
        Days(edited, "EPO-MUNICH").Should().Equal(Days(baseline, "EPO-MUNICH").Append(marked).Order(StringComparer.Ordinal));
        Days(edited, "EPO").Should().Equal(Days(baseline, "EPO").Append(marked).Distinct().Order(StringComparer.Ordinal));
        Days(edited, "EPO-BERLIN").Should().Equal(Days(baseline, "EPO-BERLIN"));
        Days(edited, "USPTO").Should().Equal(Days(baseline, "USPTO"));
        edited.Calendars.SelectMany(c => c.ProvisionalDays).Should().NotContain(unmarked);
    }

    // ---- acceptance: no timestamp in the hashed bytes ----------------------------------------------------------------

    [Fact(DisplayName = "build-bundle (negative): building at two different clock times gives the same bundle; only the manifest's build time differs")]
    public void ClockTime_NeverReachesTheHashedBytes()
    {
        using var content = TempContent.WithValidRule();
        using var early = new TempFolder();
        using var late = new TempFolder();
        var t1 = new DateTimeOffset(2027, 2, 3, 4, 5, 6, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2031, 8, 9, 10, 11, 12, TimeSpan.Zero);

        RunAt(t1, content.Root, early.Path).Should().Be(ExitCodes.Ok);
        RunAt(t2, content.Root, late.Path).Should().Be(ExitCodes.Ok);

        BundleOf(early.Path).Should().Equal(BundleOf(late.Path));
        var one = ReleaseManifest.Parse(ManifestOf(early.Path));
        var two = ReleaseManifest.Parse(ManifestOf(late.Path));
        one.BundleHash.Should().Be(two.BundleHash);
        one.BuiltAt.Should().NotBeNull();
        one.BuiltAt!.Value.ToDateTimeOffset().Should().Be(t1);
        two.BuiltAt!.Value.ToDateTimeOffset().Should().Be(t2);
        one.BuiltAt.Should().NotBe(two.BuiltAt);
        (one with { BuiltAt = null }).Should().BeEquivalentTo(two with { BuiltAt = null });

        var bundleText = Encoding.UTF8.GetString(BundleOf(early.Path));
        bundleText.Should().NotContain("2027-02-03").And.NotContain("2031-08-09").And.NotContain("builtAt");
    }

    [Fact(DisplayName = "build-bundle: without --record-build-time the manifest holds no time at all and is itself reproducible")]
    public void NoBuildTimeByDefault()
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);

        Encoding.UTF8.GetString(ManifestOf(folder.Path)).Should().NotContain("builtAt");
        ReleaseManifest.Parse(ManifestOf(folder.Path)).BuiltAt.Should().BeNull();
    }

    [Fact(DisplayName = "build-bundle: the header of the hashed bundle is the release identity only; no value in it is a date-time")]
    public void BundleHeader_HasNoTimestamp()
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);

        using var document = JsonDocument.Parse(BundleOf(folder.Path));
        document.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("artifacts", "bundleFormat", "release", "schemaVersion");
        document.RootElement.GetProperty("artifacts").EnumerateArray().Select(a => a.GetProperty("path").GetString()!)
            .Should().BeInAscendingOrder(StringComparer.Ordinal, "artifacts are in ordinal order of path");
        document.RootElement.GetProperty("release").EnumerateObject().Select(p => p.Name).Should().Equal("effectiveDate", "id", "versionLabel");
        document.RootElement.GetProperty("artifacts").EnumerateArray().Select(a => a.EnumerateObject().Select(p => p.Name).ToArray())
            .Should().OnlyContain(names => names.SequenceEqual(new[] { "content", "hash", "kind", "path" }));
    }

    // ---- acceptance: an invalid release builds nothing ----------------------------------------------------------------

    [Fact(DisplayName = "build-bundle (negative): a release with an invalid rule exits 1 and writes no bundle and no manifest")]
    public void InvalidRule_ExitsOne_WritesNothing()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["match"]!["trigger"] = "US.PAT.NO.SUCH.ACTION");
        using var folder = new TempFolder();
        var target = Path.Combine(folder.Path, "release");

        var run = Build(content.Root, target);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error RV050 rules/US/PAT/US-PAT-OA-NONFINAL.json#/match/trigger").And.Contain("No bundle was built.");
        Directory.Exists(target).Should().BeFalse();
    }

    [Theory(DisplayName = "405i: a release with a rule that sets the service-start flag exits 1 with RV069 and writes no bundle, also with --allow-uncited-drafts; without the flag it builds")]
    [InlineData(false)]
    [InlineData(true)]
    public void ServiceStartFlag_BuildsNothing(bool allowUncitedDrafts)
    {
        string[] extra = allowUncitedDrafts ? [UncitedDraftPolicy.Flag] : [];
        using var flagged = TempContent.WithValidRule();
        flagged.AddCycleRule(serviceStartFlag: true);
        using var control = TempContent.WithValidRule();
        control.AddCycleRule(serviceStartFlag: false);
        using var folder = new TempFolder();
        var target = Path.Combine(folder.Path, "refused");

        var refused = Build(flagged.Root, target, extra);
        var built = Build(control.Root, Path.Combine(folder.Path, "built"), extra);

        built.Exit.Should().Be(ExitCodes.Ok, built.Out + built.Err);
        refused.Exit.Should().Be(ExitCodes.Errors, refused.Out);
        refused.Out.Should().Contain("error RV069 rules/US/PAT/US-PAT-MAINTENANCE.json#/cycle/paidOtherChannelBeforeServiceStart").And.Contain("No bundle was built.");
        Directory.Exists(target).Should().BeFalse();
    }

    [Theory(DisplayName = "build-bundle (negative): each invalid rule example of task 001 exits 1 and an earlier bundle in the folder is left as it was")]
    [InlineData("rule.invalid.missing-roll.json")]
    [InlineData("rule.invalid.two-offsets.json")]
    [InlineData("rule.invalid.verified-assurance.json")]
    public void InvalidExamples_ExitOne_LeaveEarlierBundle(string example)
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);
        var bundle = BundleOf(folder.Path);
        var manifest = ManifestOf(folder.Path);

        content.Copy(RepoContent.Example(example), "rules/US/PAT/US-PAT-BROKEN.json");
        var run = Build(content.Root, folder.Path);

        run.Exit.Should().Be(ExitCodes.Errors, example + ": " + run.Out);
        BundleOf(folder.Path).Should().Equal(bundle);
        ManifestOf(folder.Path).Should().Equal(manifest);
    }

    [Fact(DisplayName = "build-bundle (negative): a file that does not parse exits 1 and writes nothing")]
    public void BrokenFile_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Write("rules/US/PAT/US-PAT-BROKEN.json", "{ not json");
        using var folder = new TempFolder();

        var run = Build(content.Root, Path.Combine(folder.Path, "out"));

        run.Exit.Should().Be(ExitCodes.Errors);
        Directory.Exists(Path.Combine(folder.Path, "out")).Should().BeFalse();
    }

    [Fact(DisplayName = "build-bundle (negative): a file the canonical form refuses, or with no assurance tier, stops the build with a finding")]
    public void UnpackableFile_StopsTheBuild()
    {
        using var content = TempContent.WithValidRule();

        var duplicate = ContentTree.Load(content.Root);
        duplicate.Artifacts.Add(new ContentFile(ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-DUP.json", """{"assurance":"authored-draft","a":1,"a":2}"""));
        var one = BundleBuilder.Build(duplicate, Options);
        one.Bundle.Should().BeNull();
        one.Manifest.Should().BeNull();
        one.Findings.Should().ContainSingle().Which.Code.Should().Be("BUNDLE-CANONICAL");

        var unmarked = ContentTree.Load(content.Root);
        unmarked.Artifacts.Add(new ContentFile(ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-NOTIER.json", """{"a":1}"""));
        unmarked.Artifacts.Add(new ContentFile(ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-VERIFIED.json", """{"assurance":"verified"}"""));
        var two = BundleBuilder.Build(unmarked, Options);
        two.Bundle.Should().BeNull();
        two.Findings.Select(f => f.Code).Should().Equal("BUNDLE-ASSURANCE", "BUNDLE-ASSURANCE");
    }

    [Fact(DisplayName = "build-bundle (negative): a bundle over the size limit stops the build with BUNDLE-SIZE; one at the limit builds")]
    public void OversizedBundle_StopsTheBuild()
    {
        // docs/data-model/sprk_storedfile.md: sprk_sizebytes is a whole number 0 .. 2,147,483,647 and the BFF refuses a larger file.
        BundleBuilder.StoredFileMaxBytes.Should().Be(2_147_483_647L);
        using var content = TempContent.WithValidRule();
        var tree = ContentTree.Load(content.Root);
        var size = BundleBuilder.Build(tree, Options).Bundle!.Length;

        var over = BundleBuilder.Build(tree, Options, maxBytes: size - 1);
        var exact = BundleBuilder.Build(tree, Options, maxBytes: size);

        over.Bundle.Should().BeNull();
        over.Manifest.Should().BeNull();
        over.Findings.Should().ContainSingle().Which.Code.Should().Be("BUNDLE-SIZE");
        exact.Bundle.Should().NotBeNull();
    }

    [Fact(DisplayName = "build-bundle (negative): a file that passes alone but is too deep once wrapped in the bundle is a finding, not a crash")]
    public void TooDeepOnceWrapped_IsAFinding()
    {
        using var content = TempContent.WithValidRule();
        var tree = ContentTree.Load(content.Root);
        // 62 deep on its own (the canonical form accepts 64), 65 once inside the bundle (bundle, artifacts, item).
        var deep = "{\"assurance\":\"authored-draft\",\"x\":" + new string('[', 61) + new string(']', 61) + "}";
        CanonicalJson.Canonicalize(deep).Should().NotBeEmpty();
        tree.Artifacts.Add(new ContentFile(ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-DEEP.json", deep));

        var result = BundleBuilder.Build(tree, Options);

        result.Bundle.Should().BeNull();
        result.Findings.Should().ContainSingle().Which.Code.Should().Be("BUNDLE-CANONICAL");
    }

    [Fact(DisplayName = "build-bundle: every artifact kind is packed, including a signal map, and the kinds sort by path")]
    public void EveryKind_IsPacked()
    {
        using var content = TempContent.WithValidRule();
        var tree = ContentTree.Load(content.Root);
        tree.Artifacts.Add(new ContentFile(ReleaseArtifactKinds.SignalMap, "signal-map/US-PAT.json", """{"assurance":"helios-draft","signals":[]}"""));

        var manifest = BundleBuilder.Build(tree, Options).Manifest!;

        manifest.Artifacts.Select(a => a.Kind).Distinct().Order(StringComparer.Ordinal).Should().Equal(ReleaseArtifactKinds.All);
        manifest.Artifacts.Select(a => a.Path).Should().BeInAscendingOrder(StringComparer.Ordinal);
        manifest.AssuranceCounts.HeliosDraft.Should().Be(1);
    }

    [Fact(DisplayName = "build-bundle: the output folder holds the two files and no temporary file, and the importer's check of the pair passes")]
    public void OutputFolder_HoldsOnlyThePair()
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);

        Directory.EnumerateFiles(folder.Path).Select(file => System.IO.Path.GetFileName(file)).Order(StringComparer.Ordinal)
            .Should().Equal("bundle.json", "manifest.json");
        ReleaseManifest.Parse(ManifestOf(folder.Path)).FindBundleMismatch(BundleOf(folder.Path)).Should().BeNull();
    }

    [Fact(DisplayName = "build-bundle (negative): a content file that is not valid UTF-8 exits 1 and is not shipped with a replacement character")]
    public void InvalidUtf8_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        var path = Path.Combine(content.Root, "catalog", "GENERIC.json");
        var bytes = File.ReadAllBytes(path);
        var label = Encoding.UTF8.GetBytes("\"label\": \"");
        var at = bytes.AsSpan().IndexOf(label);
        at.Should().BeGreaterThan(0);
        var damaged = bytes.ToList();
        damaged.Insert(at + label.Length, 0xE9); // a lone Windows-1252 e-acute
        File.WriteAllBytes(path, damaged.ToArray());
        using var folder = new TempFolder();

        var run = Build(content.Root, Path.Combine(folder.Path, "out"));

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error LAYOUT-FILE-ENCODING catalog/GENERIC.json");
        Directory.Exists(Path.Combine(folder.Path, "out")).Should().BeFalse();
    }

    [Fact(DisplayName = "build-bundle (negative): a content file named .JSON, or nested where no loader reads it, exits 1 instead of being skipped on some systems")]
    public void FilesThatWouldBeSkipped_ExitOne()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("rule.valid.deadline-family.json"), "rules/US/PAT/US-PAT-UPPER.JSON");
        content.Write("parameters/old/treaty.json", "{}");
        using var folder = new TempFolder();

        var run = Build(content.Root, Path.Combine(folder.Path, "out"));

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error LAYOUT-FILE-EXTENSION rules/US/PAT/US-PAT-UPPER.JSON").And.Contain("error LAYOUT-FILE-NESTED parameters/old/treaty.json");
        Directory.Exists(Path.Combine(folder.Path, "out")).Should().BeFalse();
    }

    // ---- usage ---------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "build-bundle (usage): no release id or no label exits 2")]
    public void MissingIdentity_ExitsTwo()
    {
        Cli.Run("build-bundle", RepoContent.Root, "--version-label", Label).Exit.Should().Be(ExitCodes.Usage);
        var run = Cli.Run("build-bundle", RepoContent.Root, "--release-id", ReleaseId);
        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("--release-id and --version-label");
    }

    [Theory(DisplayName = "build-bundle (usage): an id, label or date the manifest would refuse exits 2 before any file is read")]
    [InlineData("--release-id", "has space")]
    [InlineData("--version-label", "../escape")]
    [InlineData("--version-label", "a/b")]
    [InlineData("--effective-date", "2027-13-01")]
    [InlineData("--engine-version", "")]
    public void BadOption_ExitsTwo(string option, string value)
    {
        string[] args = ["build-bundle", RepoContent.Root, "--release-id", ReleaseId, "--version-label", Label, option, value];

        var run = Cli.Run(args);

        run.Exit.Should().Be(ExitCodes.Usage, run.Err);
        run.Out.Should().BeEmpty();
    }

    [Fact(DisplayName = "build-bundle (usage): an unknown option, a second folder and a missing content folder exit 2")]
    public void UnknownOptionAndFolders_ExitTwo()
    {
        Cli.Run("build-bundle", RepoContent.Root, "--release-id", ReleaseId, "--version-label", Label, "--sign").Exit.Should().Be(ExitCodes.Usage);
        Cli.Run("build-bundle", RepoContent.Root, "other", "--release-id", ReleaseId, "--version-label", Label).Exit.Should().Be(ExitCodes.Usage);
        Cli.Run("build-bundle", Path.Combine(RepoContent.Root, "no-such-folder"), "--release-id", ReleaseId, "--version-label", Label).Exit.Should().Be(ExitCodes.Usage);
    }

    [Fact(DisplayName = "build-bundle: without --out the files go to releases/{version-label} under the content folder")]
    public void DefaultOutputFolder()
    {
        using var content = TempContent.WithValidRule();

        var run = Cli.Run("build-bundle", content.Root, "--release-id", ReleaseId, "--version-label", Label);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        File.Exists(Path.Combine(content.Root, "releases", Label, "bundle.json")).Should().BeTrue();
        File.Exists(Path.Combine(content.Root, "releases", Label, "manifest.json")).Should().BeTrue();
    }

    [Fact(DisplayName = "build-bundle: the seed content (no rules yet) builds, and a bundle written is not read back as release content on the next build")]
    public void SeedBuilds_AndAnEarlierBundleIsNotContent()
    {
        using var content = TempContent.Seed();
        var first = Cli.Run("build-bundle", content.Root, "--release-id", ReleaseId, "--version-label", Label);
        first.Exit.Should().Be(ExitCodes.Ok, first.Out + first.Err);
        var hash = ReleaseManifest.Parse(File.ReadAllBytes(Path.Combine(content.Root, "releases", Label, "manifest.json"))).BundleHash;

        var second = Cli.Run("build-bundle", content.Root, "--release-id", ReleaseId, "--version-label", Label);

        second.Exit.Should().Be(ExitCodes.Ok);
        ReleaseManifest.Parse(File.ReadAllBytes(Path.Combine(content.Root, "releases", Label, "manifest.json"))).BundleHash.Should().Be(hash);
    }

    [Fact(DisplayName = "build-bundle: a rule file in the layout the importer will read round-trips: the bundle's artifact content is the file's canonical JSON")]
    public void BundleContent_IsTheCanonicalFile()
    {
        using var content = TempContent.WithValidRule();
        using var folder = new TempFolder();
        Build(content.Root, folder.Path).Exit.Should().Be(ExitCodes.Ok);

        using var document = JsonDocument.Parse(BundleOf(folder.Path));
        var rule = document.RootElement.GetProperty("artifacts").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "rule");

        rule.GetProperty("path").GetString().Should().Be("rules/US/PAT/US-PAT-OA-NONFINAL.json");
        var canonical = CanonicalJson.Canonicalize(rule.GetProperty("content"));
        canonical.Should().Equal(CanonicalJson.Canonicalize(content.Read("rules/US/PAT/US-PAT-OA-NONFINAL.json")));
        ContentHash.OfCanonicalBytes(canonical).Should().Be(rule.GetProperty("hash").GetString());
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static int RunAt(DateTimeOffset now, string contentRoot, string outFolder)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        string[] args = ["--release-id", ReleaseId, "--version-label", Label, "--effective-date", "2027-01-01", "--out", outFolder, "--record-build-time", contentRoot];
        var exit = BuildBundleCommand.Run(args, stdout, stderr, new FixedClock(now));
        exit.Should().Be(ExitCodes.Ok, stdout.ToString() + stderr);
        return exit;
    }

    private static string SetAssurance(string json, string tier)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node["assurance"] = tier;
        return node.ToJsonString();
    }

    // Every leaf (string, number or boolean) of a JSON tree, as a path of keys and indexes.
    private static List<object[]> Leaves(JsonNode root)
    {
        var found = new List<object[]>();
        Walk(root, [], found);
        return found;
    }

    private static void Walk(JsonNode? node, List<object> path, List<object[]> found)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj)
                {
                    Walk(property.Value, [.. path, property.Key], found);
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    Walk(array[i], [.. path, i], found);
                }

                break;
            case JsonValue:
                found.Add([.. path]);
                break;
        }
    }

    // Changes the one leaf at path: a string gets a suffix, a number is incremented, a boolean flipped.
    private static void Mutate(JsonNode root, object[] path)
    {
        JsonNode parent = root;
        for (var i = 0; i < path.Length - 1; i++)
        {
            parent = path[i] is int index ? parent.AsArray()[index]! : parent.AsObject()[(string)path[i]]!;
        }

        var last = path[^1];
        if (path.Length == 1 && last is "assurance")
        {
            // A tier is a closed set: move it to another valid tier rather than to a value the builder refuses.
            root.AsObject()["assurance"] = root.AsObject()["assurance"]!.GetValue<string>() == "helios-draft" ? "authored-draft" : "helios-draft";
            return;
        }

        var value = (last is int position ? parent.AsArray()[position] : parent.AsObject()[(string)last])!.AsValue();
        JsonNode replacement = value.GetValueKind() switch
        {
            JsonValueKind.String => JsonValue.Create(value.GetValue<string>() + "x")!,
            JsonValueKind.Number => JsonValue.Create(value.GetValue<double>() + 1)!,
            JsonValueKind.True => JsonValue.Create(false)!,
            JsonValueKind.False => JsonValue.Create(true)!,
            _ => throw new InvalidOperationException("Not a leaf kind: " + value.GetValueKind()),
        };
        if (last is int slot)
        {
            parent.AsArray()[slot] = replacement;
        }
        else
        {
            parent.AsObject()[(string)last] = replacement;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rules-bundle-tests-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
