// Tests: spaarkeai-word-add-in-r1 task 154 — the retry marker's JSON value (EmailDocumentFilingPendingMarker), its length bound
// and the column's schema agreement (Entity.xml, the dev schema script).
//   - Justification: the marker moved from a DateTime to Multiline Text; a value that is not parseable, or that is cut to fit,
//     would send task 158's pass (or the external gate) the wrong way. These pin the shape, the never-truncate rule and the
//     overflow ruling (uac-r2: an overflow fails closed).
//   - Lifecycle: maintain (a contract of the BFF-written column).
//   - Must fire: bad JSON, a missing field, an unknown table, a bad GUID, an over-long value are Invalid; an over-long set is the
//     capped overflow marker, never refused in favour of an old, shorter list (uac-r2 gate K-b); a drift between the C# bound,
//     Entity.xml and the dev script fails.
//   - Must not fire: a round trip, the overflow marker, an absent value, and the 500-document worst case, which fit with room.

using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Services.Communication.EmailDocumentFilingPendingMarker;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public sealed class EmailDocumentFilingPendingMarkerTests
{
    private static readonly DateTime Since = new(2026, 12, 6, 10, 30, 0, DateTimeKind.Utc);
    private static readonly Guid Matter = Guid.Parse("11111111-0000-4000-8000-000000000001");
    private static readonly Guid Project = Guid.Parse("11111111-0000-4000-8000-000000000002");
    private static readonly Guid DocA = Guid.Parse("22222222-0000-4000-8000-00000000000a");
    private static readonly Guid DocB = Guid.Parse("22222222-0000-4000-8000-00000000000b");

    private static EntityReference[] Prior() => [new("sprk_matter", Matter), new("sprk_project", Project)];

    private const string Listed =
        "{\"since\":\"2026-12-06T10:30:00.0000000Z\",\"prior\":[[\"sprk_matter\",\"11111111-0000-4000-8000-000000000001\"]],"
        + "\"pending\":[\"22222222-0000-4000-8000-00000000000a\"]}";

    // ── Parse ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_NoValue_IsAbsent(string? raw) =>
        Parse(raw).State.Should().Be(MarkerState.Absent);

    [Fact]
    public void Parse_ReadsTheShape()
    {
        var parsed = Parse(Listed);

        parsed.State.Should().Be(MarkerState.Valid);
        parsed.Overflow.Should().BeFalse();
        parsed.Since.Should().Be(Since);
        parsed.Since.Kind.Should().Be(DateTimeKind.Utc);
        parsed.Prior.Should().ContainSingle().Which.Should().Match<EntityReference>(r => r.LogicalName == "sprk_matter" && r.Id == Matter);
        parsed.Pending.Should().Equal(DocA);
    }

    [Fact]
    public void RoundTrip_SerializeThenParse_GivesTheSameMarker()
    {
        var result = Serialize(Since, Prior(), [DocA, DocB]);

        result.Outcome.Should().Be(SerializeOutcome.Written);
        var parsed = Parse(result.Value);
        parsed.State.Should().Be(MarkerState.Valid);
        parsed.Since.Should().Be(Since);
        parsed.Prior.Select(r => (r.LogicalName, r.Id)).Should().Equal(("sprk_matter", Matter), ("sprk_project", Project));
        parsed.Pending.Should().Equal(DocA, DocB);
        parsed.Overflow.Should().BeFalse();
        // The value is valid JSON of the documented shape, compact.
        using var json = JsonDocument.Parse(result.Value!);
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("since", "prior", "pending");
    }

    // ── Task 158 round 4a (uac-r2 Q1): the "unfiled at create" entries ───────────────────────────────────────────────

    [Fact]
    public void RoundTrip_CreatedEntries_AreKeptWithTheirBinding_AndAbsentWhenThereAreNone()
    {
        var result = Serialize(Since, Prior(), [DocA], new Dictionary<Guid, string> { [DocB] = "0123456789abcdef" });

        result.Outcome.Should().Be(SerializeOutcome.Written);
        var parsed = Parse(result.Value);
        parsed.State.Should().Be(MarkerState.Valid);
        parsed.Pending.Should().Equal(DocA);
        parsed.Created.Should().ContainSingle().Which.Should().Be(new KeyValuePair<Guid, string>(DocB, "0123456789abcdef"));
        Serialize(Since, Prior(), [DocA]).Value.Should().NotContain("created", "a marker with no entry keeps its earlier shape");
        Parse(Listed).Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData("[[\"22222222-0000-4000-8000-00000000000b\"]]")] // no binding
    [InlineData("[[\"not-a-guid\",\"0123456789abcdef\"]]")]
    [InlineData("[[\"00000000-0000-0000-0000-000000000000\",\"0123456789abcdef\"]]")]
    [InlineData("[[\"22222222-0000-4000-8000-00000000000b\",\"NOT-HEX\"]]")]
    [InlineData("[[\"22222222-0000-4000-8000-00000000000b\",\"\"]]")]
    [InlineData("\"everything\"")]
    public void Parse_AMalformedCreatedEntry_IsInvalid(string created) =>
        Parse("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":[],\"created\":" + created + "}").State
            .Should().Be(MarkerState.Invalid);

    [Fact]
    public void Serialize_ACreatedEntryWithAnEmptyIdOrABadBinding_IsRefused()
    {
        Serialize(Since, Prior(), [DocA], new Dictionary<Guid, string> { [Guid.Empty] = "abc" }).Outcome.Should().Be(SerializeOutcome.Refused);
        Serialize(Since, Prior(), [DocA], new Dictionary<Guid, string> { [DocB] = "XYZ" }).Outcome.Should().Be(SerializeOutcome.Refused);
        Serialize(Since, Prior(), [DocA], new Dictionary<Guid, string> { [DocB] = new string('a', MaxBindingLength + 1) })
            .Outcome.Should().Be(SerializeOutcome.Refused);
    }

    [Fact]
    public void TheOverflowMarker_CarriesNoCreatedEntry_AndOneThatDoesIsInvalid()
    {
        var result = Serialize(Since, Prior(), pending: null, new Dictionary<Guid, string> { [DocB] = "0123456789abcdef" });

        result.Outcome.Should().Be(SerializeOutcome.CappedOverflow);
        result.Value.Should().NotContain("created");
        Parse("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":\"overflow\",\"created\":[[\"22222222-0000-4000-8000-00000000000b\",\"0123456789abcdef\"]]}")
            .State.Should().Be(MarkerState.Invalid);
    }

    [Fact]
    public void RoundTrip_AnOverflowMarker_IsValidAndSaysOverflow()
    {
        var result = Serialize(Since, Prior(), pending: null);

        result.Outcome.Should().Be(SerializeOutcome.CappedOverflow);
        result.Value.Should().Contain("\"pending\":\"overflow\"");
        var parsed = Parse(result.Value);
        parsed.State.Should().Be(MarkerState.Valid);
        parsed.Overflow.Should().BeTrue();
        parsed.Pending.Should().BeEmpty();
        parsed.Prior.Should().HaveCount(2);
        parsed.Since.Should().Be(Since);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("\"2026-12-06T10:30:00Z\"")] // the earlier DateTime-shaped value is not a marker
    [InlineData("{\"prior\":[],\"pending\":[]}")] // since missing
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"pending\":[]}")] // prior missing
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[]}")] // pending missing
    [InlineData("{\"since\":\"yesterday\",\"prior\":[],\"pending\":[]}")] // bad time
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[[\"sprk_nosuchtable\",\"11111111-0000-4000-8000-000000000001\"]],\"pending\":[]}")]
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[[\"sprk_matter\",\"not-a-guid\"]],\"pending\":[]}")]
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[[\"sprk_matter\"]],\"pending\":[]}")] // a pair of one
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":[\"not-a-guid\"]}")]
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":[\"00000000-0000-0000-0000-000000000000\"]}")]
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":\"everything\"}")] // only "overflow" is a literal
    [InlineData("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":7}")]
    public void Parse_Invalid_IsInvalid(string raw) =>
        Parse(raw).State.Should().Be(MarkerState.Invalid);

    [Fact]
    public void Parse_AValueLongerThanTheColumn_IsInvalid() =>
        Parse(new string(' ', MaxLength) + Listed).State.Should().Be(MarkerState.Invalid);

    [Fact]
    public void Parse_MoreThanTheListingBoundOfIds_IsInvalid()
    {
        var ids = string.Join(",", Enumerable.Range(1, EmailDocumentFilingMirror.MaxEmailDocuments + 1)
            .Select(i => $"\"{new Guid(i, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1])}\""));

        Parse("{\"since\":\"2026-12-06T10:30:00Z\",\"prior\":[],\"pending\":[" + ids + "]}").State.Should().Be(MarkerState.Invalid);
    }

    // ── Serialize ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_MoreIdsThanTheListingBound_OnAFirstSet_IsTheCappedOverflowMarker_NotNull_NotTruncated()
    {
        var ids = Enumerable.Range(0, EmailDocumentFilingMirror.MaxEmailDocuments + 1).Select(_ => Guid.NewGuid()).ToArray();

        var result = Serialize(Since, Prior(), ids);

        result.Outcome.Should().Be(SerializeOutcome.CappedOverflow);
        result.Value.Should().NotBeNull();
        result.Value!.Length.Should().BeLessThanOrEqualTo(MaxLength);
        var parsed = Parse(result.Value);
        parsed.State.Should().Be(MarkerState.Valid);
        parsed.Overflow.Should().BeTrue();
    }

    [Fact]
    public void Serialize_AnUnknownPendingSet_IsTheCappedOverflowMarker() =>
        Serialize(Since, Prior(), pending: null).Outcome.Should().Be(SerializeOutcome.CappedOverflow);

    [Fact]
    public void Serialize_ASetOverTheLengthBound_IsNeverTruncated_ItIsTheCappedOverflowMarker()
    {
        // Uac-r2 gate K-b: over an existing marker too (the mirror writes it conditionally, merging with that marker): a longer
        // pending set is never dropped in favour of the old, shorter list.
        var ids = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();
        const int small = 400; // 20 ids need about 800 characters; the overflow marker (two pairs) fits in 400

        var result = Serialize(Since, Prior(), ids, maxLength: small);

        result.Outcome.Should().Be(SerializeOutcome.CappedOverflow);
        result.Value!.Length.Should().BeLessThanOrEqualTo(small);
        Parse(result.Value).Overflow.Should().BeTrue();
    }

    [Fact]
    public void Serialize_WhenEvenTheOverflowMarkerDoesNotFit_IsRefused() =>
        Serialize(Since, Prior(), [DocA], maxLength: 50).Should().Be(new SerializeResult(SerializeOutcome.Refused, null));

    [Fact]
    public void Serialize_ATableThatIsNotAFilingTable_IsRefused() =>
        Serialize(Since, [new EntityReference("systemuser", Matter)], [DocA]).Outcome
            .Should().Be(SerializeOutcome.Refused);

    [Fact]
    public void Serialize_TheWorstCase_FitsWithAtLeastHalfTheColumnToSpare()
    {
        var longest = RegardingFieldMap.All.Select(m => m.EntityLogicalName).OrderByDescending(n => n.Length).First();
        var prior = Enumerable.Range(0, RegardingFieldMap.All.Count + EmailDocumentFilingMap.RelatedFields.Count)
            .Select(_ => new EntityReference(longest, Guid.NewGuid())).ToArray();
        var ids = Enumerable.Range(0, EmailDocumentFilingMirror.MaxEmailDocuments).Select(_ => Guid.NewGuid()).ToArray();

        var result = Serialize(Since, prior, ids);

        result.Outcome.Should().Be(SerializeOutcome.Written);
        (result.Value!.Length * 2).Should().BeLessThanOrEqualTo(MaxLength, "MaxLength is twice the worst case");
        Parse(result.Value).Pending.Should().HaveCount(EmailDocumentFilingMirror.MaxEmailDocuments);
    }

    // ── The bound and the schema ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MaxLength_IsTwiceTheWorstCaseRoundedUpToAThousand()
    {
        // 2 x (documents x 39 + pairs x longest pair + 64), rounded up to a multiple of 1,000.
        var longestTable = RegardingFieldMap.All.Max(m => m.EntityLogicalName.Length);
        var longestPair = "[\"".Length + longestTable + "\",\"".Length + 36 + "\"],".Length;
        var pairs = RegardingFieldMap.All.Count + EmailDocumentFilingMap.RelatedFields.Count;
        var worst = EmailDocumentFilingMirror.MaxEmailDocuments * 39 + pairs * longestPair + 64;

        var expected = (int)Math.Ceiling(2d * worst / 1000d) * 1000;

        pairs.Should().Be(20);
        longestPair.Should().Be(63);
        worst.Should().Be(20824);
        MaxLength.Should().Be(expected).And.Be(42000);
    }

    [Fact]
    public void TheColumnInTheSolutionSource_IsMultilineText_Secured_NotRequired_AndAsLongAsTheBound()
    {
        var entity = XDocument.Load(Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_Communication", "Entity.xml"));
        var attribute = entity.Descendants("attribute").Single(a => (string?)a.Attribute("PhysicalName") == "sprk_DocumentFilingPending");

        attribute.Element("Type")!.Value.Should().Be("ntext");
        attribute.Element("Format")!.Value.Should().Be("textarea");
        attribute.Element("MaxLength")!.Value.Should().Be(MaxLength.ToString());
        attribute.Element("IsSecured")!.Value.Should().Be("1");
        attribute.Element("RequiredLevel")!.Value.Should().Be("none");
        attribute.Element("IntroducedVersion")!.Value.Should().Be("1.3.7.0");
        attribute.Element("LogicalName")!.Value.Should().Be(EmailDocumentFilingMirror.PendingMarkerColumn);
    }

    [Fact]
    public void TheDevSchemaScript_CreatesAMemoColumnOfTheSameMaxLength()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "Set-DocumentFilingMarkerSchema.ps1"));

        script.Should().Contain("$MaxLength = " + MaxLength);
        script.Should().Contain("Microsoft.Dynamics.CRM.MemoAttributeMetadata");
        script.Should().NotContain("DateTimeAttributeMetadata");
        script.Should().Contain($"$Column = '{EmailDocumentFilingMirror.PendingMarkerColumn}'");
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            // `.git` is a FILE in a git worktree, which is how this repo is normally developed.
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }
}
