using System.Text;
using NodaTime;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// The release manifest (task 201): the contract between the bundle builder (CLI) and the importer (task 210). It must write the same
/// bytes every time, read back what it wrote, refuse anything that is not a manifest, and say whether a bundle is the one it describes.
/// </summary>
public class ReleaseManifestTests
{
    private static readonly byte[] BundleBytes = Encoding.UTF8.GetBytes("""{"artifacts":[],"bundleFormat":"1.0"}""");

    private static ReleaseManifest Sample(Action<ReleaseManifestBuilder>? change = null)
    {
        var builder = new ReleaseManifestBuilder();
        change?.Invoke(builder);
        return builder.Build();
    }

    // A mutable stand-in so each test changes one thing and the rest stays valid.
    private sealed class ReleaseManifestBuilder
    {
        public string ReleaseId = "docketing/us/2027.Q1.1";
        public string VersionLabel = "2027.Q1.1";
        public string? EffectiveDate = "2027-01-01";
        public string BundleHash = ContentHash.OfCanonicalBytes(BundleBytes);
        public long BundleLength = BundleBytes.Length;
        public List<ReleaseArtifact> Artifacts =
        [
            new(ReleaseArtifactKinds.Catalog, "catalog/GENERIC.json", Hash("a"), 120, ReleaseAssuranceTiers.AuthoredDraft),
            new(ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-ISSUE-FEE.json", Hash("b"), 900, ReleaseAssuranceTiers.MigratedDraft),
            new(ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-OA-FINAL.json", Hash("c"), 1200, ReleaseAssuranceTiers.MigratedDraft),
        ];

        public ReleaseAssuranceCounts? Counts;
        public List<ReleaseCalendar> Calendars =
        [
            new("EPO", "EP", "union", "2026.1", "2015-01-01", "2028-12-31", ["2028-01-06", "2028-12-25"]),
            new("USPTO", "US", "office", "2026.1", "2015-01-01", "2037-12-31", []),
        ];

        public Instant? BuiltAt;
        public string ManifestFormat = ReleaseManifest.SupportedManifestFormat;

        public ReleaseManifest Build() => new()
        {
            ManifestFormat = ManifestFormat,
            ReleaseId = ReleaseId,
            VersionLabel = VersionLabel,
            EffectiveDate = EffectiveDate,
            SchemaVersion = "1.0",
            EngineVersion = "1.0.0",
            DateLibraryVersion = "NodaTime 3.3.7",
            TzdbVersion = "2026f",
            BundleHash = BundleHash,
            BundleBytes = BundleLength,
            AssuranceCounts = Counts ?? ReleaseAssuranceCounts.Of(Artifacts),
            Calendars = Calendars,
            Artifacts = Artifacts,
            BuiltAt = BuiltAt,
        };
    }

    private static string Hash(string seed) => ContentHash.OfCanonicalBytes(Encoding.UTF8.GetBytes(seed));

    private static ReleaseManifestException Refused(Action<ReleaseManifestBuilder> change) =>
        Assert.Throws<ReleaseManifestException>(() => Sample(change).Validate());

    [Fact(DisplayName = "ReleaseManifest: the same manifest writes the same bytes, LF only, one trailing LF, no byte-order mark")]
    public void ToUtf8_IsDeterministicAndLfOnly()
    {
        var first = Sample().ToUtf8();
        var second = Sample().ToUtf8();

        Assert.Equal(first, second);
        var text = Encoding.UTF8.GetString(first);
        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("}\n", text, StringComparison.Ordinal);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
        Assert.NotEqual(0xEF, first[0]);
        Assert.StartsWith("{\n  \"manifestFormat\": \"1.0\",\n  \"releaseId\"", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "ReleaseManifest: what is written is read back, field for field, and writes the same bytes again")]
    public void RoundTrip_KeepsEveryField()
    {
        var original = Sample(b => b.BuiltAt = Instant.FromUtc(2027, 3, 4, 5, 6, 7));
        var bytes = original.ToUtf8();

        var read = ReleaseManifest.Parse(bytes);

        Assert.Equal(original.ReleaseId, read.ReleaseId);
        Assert.Equal(original.VersionLabel, read.VersionLabel);
        Assert.Equal("2027-01-01", read.EffectiveDate);
        Assert.Equal(original.BundleHash, read.BundleHash);
        Assert.Equal(original.BundleBytes, read.BundleBytes);
        Assert.Equal(original.AssuranceCounts, read.AssuranceCounts);
        Assert.Equal(3, read.Artifacts.Count);
        Assert.Equal(original.Artifacts, read.Artifacts);
        Assert.Equal(new[] { "2028-01-06", "2028-12-25" }, read.Calendars[0].ProvisionalDays);
        Assert.Equal(Instant.FromUtc(2027, 3, 4, 5, 6, 7), read.BuiltAt);
        Assert.Equal(bytes, read.ToUtf8());
    }

    [Fact(DisplayName = "ReleaseManifest: no effective date and no build time are left out, not written as null")]
    public void OptionalValues_AreAbsentNotNull()
    {
        var text = Encoding.UTF8.GetString(Sample(b => b.EffectiveDate = null).ToUtf8());

        Assert.DoesNotContain("effectiveDate", text, StringComparison.Ordinal);
        Assert.DoesNotContain("builtAt", text, StringComparison.Ordinal);
        Assert.DoesNotContain("null", text, StringComparison.Ordinal);
        Assert.Null(ReleaseManifest.Parse(text).EffectiveDate);
    }

    [Fact(DisplayName = "ReleaseManifest: the build time is the only thing that differs between two builds at different times, and it is not in the bundle hash")]
    public void BuiltAt_ChangesOnlyItself()
    {
        var early = Sample(b => b.BuiltAt = Instant.FromUtc(2027, 1, 1, 0, 0, 0)).ToUtf8();
        var late = Sample(b => b.BuiltAt = Instant.FromUtc(2031, 6, 7, 8, 9, 10)).ToUtf8();

        Assert.NotEqual(early, late);
        Assert.Equal(ReleaseManifest.Parse(early).BundleHash, ReleaseManifest.Parse(late).BundleHash);
        var stripped = (string text) => string.Join('\n', text.Split('\n').Where(line => !line.Contains("builtAt", StringComparison.Ordinal)));
        Assert.Equal(stripped(Encoding.UTF8.GetString(early)), stripped(Encoding.UTF8.GetString(late)));
    }

    [Fact(DisplayName = "ReleaseManifest: the assurance counts say zero verified and add up to the artifacts")]
    public void AssuranceCounts_AddUp()
    {
        var manifest = Sample();

        Assert.Equal(new ReleaseAssuranceCounts(MigratedDraft: 2, HeliosDraft: 0, AuthoredDraft: 1, Verified: 0), manifest.AssuranceCounts);
        Assert.Contains("\"verified\": 0", Encoding.UTF8.GetString(manifest.ToUtf8()), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): counts that do not equal the listed artifacts are refused")]
    public void CountsThatDisagree_AreRefused()
    {
        var error = Refused(b => b.Counts = new ReleaseAssuranceCounts(0, 0, 3));

        Assert.Equal("/assuranceCounts", error.Pointer);
    }

    [Theory(DisplayName = "ReleaseManifest (negative): a release id or label that would not fit its column or is not a plain token is refused")]
    [InlineData("releaseId", "")]
    [InlineData("releaseId", "has space")]
    [InlineData("releaseId", "/leading-slash")]
    [InlineData("releaseId", "..")]
    [InlineData("versionLabel", "")]
    [InlineData("versionLabel", "a/b")]
    [InlineData("versionLabel", "-draft")]
    public void BadIdentity_IsRefused(string field, string value)
    {
        var error = Refused(b =>
        {
            if (field == "releaseId")
            {
                b.ReleaseId = value;
            }
            else
            {
                b.VersionLabel = value;
            }
        });

        Assert.Equal("/" + field, error.Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): a release id over 100 characters or a label over 50 is refused; the limits themselves are accepted")]
    public void IdentityLengthLimits()
    {
        Sample(b => { b.ReleaseId = new string('a', 100); b.VersionLabel = new string('b', 50); }).Validate();

        Assert.Equal("/releaseId", Refused(b => b.ReleaseId = new string('a', 101)).Pointer);
        Assert.Equal("/versionLabel", Refused(b => b.VersionLabel = new string('b', 51)).Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): an effective date that is not an ISO date is refused")]
    public void BadEffectiveDate_IsRefused()
    {
        Assert.Equal("/effectiveDate", Refused(b => b.EffectiveDate = "2027-02-30").Pointer);
        Assert.Equal("/effectiveDate", Refused(b => b.EffectiveDate = "01/01/2027").Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): a bundle hash that is not sha256: plus 64 lowercase hex digits is refused")]
    public void BadBundleHash_IsRefused()
    {
        Assert.Equal("/bundleHash", Refused(b => b.BundleHash = "sha256:ABC").Pointer);
        Assert.Equal("/bundleHash", Refused(b => b.BundleHash = Hash("x").ToUpperInvariant()).Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): artifacts out of order, repeated, with a bad hash, kind or tier are refused")]
    public void BadArtifacts_AreRefused()
    {
        var outOfOrder = Refused(b => b.Artifacts = [b.Artifacts[1], b.Artifacts[0], b.Artifacts[2]]);
        Assert.Equal("/artifacts/1/path", outOfOrder.Pointer);

        var repeated = Refused(b => b.Artifacts = [b.Artifacts[0], b.Artifacts[0]]);
        Assert.Equal("/artifacts/1/path", repeated.Pointer);

        Assert.Equal("/artifacts/0/hash", Refused(b => b.Artifacts[0] = b.Artifacts[0] with { Hash = "sha256:00" }).Pointer);
        Assert.Equal("/artifacts/0/kind", Refused(b => b.Artifacts[0] = b.Artifacts[0] with { Kind = "label" }).Pointer);
        Assert.Equal("/artifacts/0/assurance", Refused(b => b.Artifacts[0] = b.Artifacts[0] with { Assurance = "verified" }).Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): calendars out of order, a bad coverage date or a provisional day out of order are refused")]
    public void BadCalendars_AreRefused()
    {
        Assert.Equal("/calendars/1/calendarId", Refused(b => b.Calendars = [b.Calendars[1], b.Calendars[0]]).Pointer);
        Assert.Equal("/calendars/0/coverageFrom", Refused(b => b.Calendars[0] = b.Calendars[0] with { CoverageFrom = "2015-13-01" }).Pointer);
        Assert.Equal(
            "/calendars/0/provisionalDays/1",
            Refused(b => b.Calendars[0] = b.Calendars[0] with { ProvisionalDays = ["2028-12-25", "2028-01-06"] }).Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest (negative): an unknown manifest format is refused")]
    public void UnknownFormat_IsRefused()
    {
        Assert.Equal("/manifestFormat", Refused(b => b.ManifestFormat = "2.0").Pointer);
    }

    [Fact(DisplayName = "ReleaseManifest.Parse (negative): an unknown property, a missing property, a wrong type, a duplicate key and non-JSON are refused")]
    public void Parse_IsStrict()
    {
        var good = Encoding.UTF8.GetString(Sample().ToUtf8());

        var unknown = Assert.Throws<ReleaseManifestException>(() => ReleaseManifest.Parse(good.Replace("\"tzdbVersion\"", "\"signature\": \"x\",\n  \"tzdbVersion\"", StringComparison.Ordinal)));
        Assert.Equal("/signature", unknown.Pointer);

        var missing = Assert.Throws<ReleaseManifestException>(() => ReleaseManifest.Parse(good.Replace("\"tzdbVersion\": \"2026f\",", string.Empty, StringComparison.Ordinal)));
        Assert.Equal("/tzdbVersion", missing.Pointer);

        var wrongType = Assert.Throws<ReleaseManifestException>(() => ReleaseManifest.Parse(good.Replace("\"bundleBytes\": " + BundleBytes.Length, "\"bundleBytes\": \"" + BundleBytes.Length + "\"", StringComparison.Ordinal)));
        Assert.Equal("/bundleBytes", wrongType.Pointer);

        Assert.Throws<ReleaseManifestException>(() => ReleaseManifest.Parse(good.Replace("\"releaseId\"", "\"versionLabel\": \"x\",\n  \"releaseId\"", StringComparison.Ordinal)));
        Assert.Throws<ReleaseManifestException>(() => ReleaseManifest.Parse("{ not json"));
        Assert.Throws<ReleaseManifestException>(() => ReleaseManifest.Parse("[]"));
    }

    // A bundle and a manifest that really describe each other: the bundle is canonical JSON built the way the CLI builds it.
    private static (ReleaseManifest Manifest, byte[] Bundle) Matching(Func<string, string>? editBundleJson = null)
    {
        (string Kind, string Path, string Json)[] files =
        [
            (ReleaseArtifactKinds.Catalog, "catalog/GENERIC.json", """{"assurance":"authored-draft","catalogId":"GENERIC"}"""),
            (ReleaseArtifactKinds.Rule, "rules/US/PAT/US-PAT-ISSUE-FEE.json", """{"assurance":"migrated-draft","ruleKey":"US-PAT-ISSUE-FEE","values":[1,2.5]}"""),
        ];
        var artifacts = files
            .Select(f => new ReleaseArtifact(f.Kind, f.Path, ContentHash.ComputeFromJson(f.Json), CanonicalJson.Canonicalize(f.Json).Length, JsonAssurance(f.Json)))
            .ToList();
        var items = string.Join(",", files.Select((f, i) =>
            "{\"content\":" + f.Json + ",\"hash\":\"" + artifacts[i].Hash + "\",\"kind\":\"" + f.Kind + "\",\"path\":\"" + f.Path + "\"}"));
        var text = "{\"artifacts\":[" + items + "],\"bundleFormat\":\"1.0\",\"release\":{\"effectiveDate\":\"2027-01-01\",\"id\":\"docketing/us/2027.Q1.1\",\"versionLabel\":\"2027.Q1.1\"},\"schemaVersion\":\"1.0\"}";
        var bundle = CanonicalJson.Canonicalize(editBundleJson is null ? text : editBundleJson(text));
        var manifest = Sample(b =>
        {
            b.Artifacts = artifacts;
            b.BundleHash = ContentHash.OfCanonicalBytes(bundle);
            b.BundleLength = bundle.Length;
        });
        return (manifest, bundle);
    }

    private static string JsonAssurance(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.GetProperty("assurance").GetString()!;
    }

    [Fact(DisplayName = "FindBundleMismatch: the bundle the manifest describes matches")]
    public void Bundle_ThatMatches_IsAccepted()
    {
        var (manifest, bundle) = Matching();

        Assert.Null(manifest.FindBundleMismatch(bundle));
    }

    [Fact(DisplayName = "FindBundleMismatch (negative): a bundle changed by one byte is refused with the two hashes named")]
    public void TamperedBundle_IsRefused()
    {
        var (manifest, bundle) = Matching();
        var tampered = (byte[])bundle.Clone();
        tampered[^3] ^= 1; // same length, one bit different

        var message = manifest.FindBundleMismatch(tampered);

        Assert.NotNull(message);
        Assert.Contains("does not match", message, StringComparison.Ordinal);
        Assert.Contains(manifest.BundleHash, message, StringComparison.Ordinal);
        Assert.Contains(ContentHash.OfCanonicalBytes(tampered), message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FindBundleMismatch (negative): a bundle of another length is refused before it is hashed")]
    public void WrongLength_IsRefused()
    {
        var (manifest, bundle) = Matching();

        var message = manifest.FindBundleMismatch(bundle.AsMemory(0, bundle.Length - 1));

        Assert.NotNull(message);
        Assert.Contains("bytes", message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "FindBundleMismatch (negative): a manifest edited after the build, with the bundle untouched, is refused")]
    [InlineData("releaseId")]
    [InlineData("versionLabel")]
    [InlineData("effectiveDate")]
    [InlineData("artifactPath")]
    [InlineData("artifactHash")]
    [InlineData("artifactAssurance")]
    [InlineData("artifactCount")]
    public void EditedManifest_IsRefused(string edit)
    {
        var (manifest, bundle) = Matching();
        var edited = edit switch
        {
            "releaseId" => manifest with { ReleaseId = "docketing/us/2099.Q4" },
            "versionLabel" => manifest with { VersionLabel = "2027.Q1.final" },
            "effectiveDate" => manifest with { EffectiveDate = "2030-01-01" },
            "artifactPath" => manifest with { Artifacts = [manifest.Artifacts[0], manifest.Artifacts[1] with { Path = "rules/US/PAT/US-PAT-OTHER.json" }] },
            "artifactHash" => manifest with { Artifacts = [manifest.Artifacts[0] with { Hash = Hash("another") }, manifest.Artifacts[1]] },
            "artifactAssurance" => manifest with { Artifacts = [manifest.Artifacts[0], manifest.Artifacts[1] with { Assurance = ReleaseAssuranceTiers.AuthoredDraft }], AssuranceCounts = new ReleaseAssuranceCounts(0, 0, 2) },
            _ => manifest with { Artifacts = [manifest.Artifacts[0]], AssuranceCounts = new ReleaseAssuranceCounts(0, 0, 1) },
        };

        var message = edited.FindBundleMismatch(bundle);

        Assert.NotNull(message);
    }

    [Fact(DisplayName = "FindBundleMismatch (negative): a bundle whose declared artifact hash is not the hash of its content is refused even when the manifest agrees with the bundle")]
    public void DeclaredHashThatLies_IsRefused()
    {
        var (honest, _) = Matching();
        var lie = Hash("not the content");
        var (_, bundle) = Matching(text => text.Replace(honest.Artifacts[1].Hash, lie, StringComparison.Ordinal));
        var manifest = honest with
        {
            Artifacts = [honest.Artifacts[0], honest.Artifacts[1] with { Hash = lie }],
            BundleHash = ContentHash.OfCanonicalBytes(bundle),
            BundleBytes = bundle.Length,
        };

        var message = manifest.FindBundleMismatch(bundle);

        Assert.NotNull(message);
        Assert.Contains("US-PAT-ISSUE-FEE", message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FindBundleMismatch (negative): bytes that are not a release bundle are refused with a message, not an exception")]
    public void NotABundle_IsRefused()
    {
        var bytes = Encoding.UTF8.GetBytes("{\"a\":1}");
        var manifest = Sample(b =>
        {
            b.BundleHash = ContentHash.OfCanonicalBytes(bytes);
            b.BundleLength = bytes.Length;
        });
        Assert.NotNull(manifest.FindBundleMismatch(bytes));

        var notJson = Encoding.UTF8.GetBytes("not json at all");
        var other = Sample(b =>
        {
            b.BundleHash = ContentHash.OfCanonicalBytes(notJson);
            b.BundleLength = notJson.Length;
        });
        Assert.NotNull(other.FindBundleMismatch(notJson));
    }

    [Fact(DisplayName = "ReleaseManifest: ToString names the release and prints no time (the type is a record holding an Instant)")]
    public void ToString_IsTheIdentity()
    {
        var text = Sample(b => b.BuiltAt = Instant.FromUtc(2027, 3, 4, 5, 6, 7)).ToString();

        Assert.Contains("docketing/us/2027.Q1.1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2027-03-04", text, StringComparison.Ordinal);
    }
}
