using System.Text.Json;
using FluentAssertions;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;
using FactContractVersionException = Spaarke.Rules.Evaluation.FactContractVersionException;
using FactKind = Spaarke.Rules.Evaluation.FactKind;

namespace Sprk.Bff.Api.Tests.Domain.Rules.Facts;

/// <summary>
/// The mapping of an <c>IpRightFacts</c> document (IP fact contract 1.x) to the engine's facts: null semantics, version gate, snapshot as-of,
/// link selection and the checks that a document answers the request (spaarke-rules-engine-r1 task 400, FR-03).
/// </summary>
public sealed class IpFactMapperTests
{
    private static readonly Instant AsOf = Instant.FromUtc(2027, 3, 1, 9, 0);
    private static readonly Guid RightId = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000101");
    private static readonly Guid FamilyId = Guid.Parse("fa3c2d3e-0000-4000-8000-000000000201");

    private static JsonElement Doc(string members, string version = "1.3.0") =>
        JsonDocument.Parse($$"""
            { "contractVersion": "{{version}}", "asOf": "2020-01-01T00:00:00Z", "referenceRelease": "ip-ref-test.1",
              "rightId": "{{RightId}}", "family": { "id": "{{FamilyId}}", "clientId": null }, {{members}} }
            """).RootElement.Clone();

    private static FactSnapshot Map(string members, string version = "1.3.0") =>
        IpFactMapper.Map(Doc(members, version), AsOf, "action-9", FactSource.Ip);

    [Fact]
    public void Map_NullFilingDate_IsReportedUnknownAndHeldAsNullNotDefaulted()
    {
        var snapshot = Map("""
            "ipType": "PATENT", "dates": { "filing": null, "grant": "2027-01-02" }
            """);

        snapshot.Facts.TryGet("asset.dates.filing", out var filing).Should().BeTrue("a null the source reported is held, not left missing");
        filing.Kind.Should().Be(FactKind.Null);
        filing.Date.Should().BeNull();
        snapshot.NullFacts.Should().ContainSingle(f => f.Name == "asset.dates.filing" && f.Meaning == NullFactMeaning.Unknown);
        snapshot.UnknownFacts.Should().Contain("asset.dates.filing");
        snapshot.Facts.TryGet("asset.dates.grant", out var grant).Should().BeTrue();
        grant.Date.Should().Be(new LocalDate(2027, 1, 2));
    }

    [Fact]
    public void Map_FactTheDocumentDoesNotHold_StaysMissingNotNull()
    {
        var snapshot = Map("\"ipType\": \"PATENT\"");

        snapshot.Facts.TryGet("asset.dates.filing", out _).Should().BeFalse();
        snapshot.NullFacts.Should().NotContain(f => f.Name == "asset.dates.filing");
    }

    [Theory]
    [InlineData("TRADEMARK", "asset.entitySize", NullFactMeaning.NotApplicable)]
    [InlineData("PATENT", "asset.entitySize", NullFactMeaning.Unknown)]
    [InlineData("PATENT", "asset.markForm", NullFactMeaning.NotApplicable)]
    [InlineData("TRADEMARK", "asset.markForm", NullFactMeaning.Unknown)]
    [InlineData("TRADEMARK", "asset.claimsCount", NullFactMeaning.NotApplicable)]
    [InlineData("UTILITY_MODEL", "asset.claimsCount", NullFactMeaning.Unknown)]
    public void Map_NullTypeSpecificFact_IsNotApplicableOnlyOnAnotherIpType(string ipType, string fact, NullFactMeaning expected)
    {
        var snapshot = Map($$"""
            "ipType": "{{ipType}}", "entitySize": null, "markForm": null, "kindOfMark": null, "claimsCount": null
            """);

        snapshot.NullFacts.Single(f => f.Name == fact).Meaning.Should().Be(expected);
    }

    [Theory]
    [InlineData("NATIONAL", NullFactMeaning.NotApplicable)]
    [InlineData("MADRID_DESIGNATION", NullFactMeaning.NotApplicable)]
    [InlineData("PCT_NATIONAL_PHASE", NullFactMeaning.Unknown)]
    [InlineData("REGIONAL_PCT_PHASE", NullFactMeaning.Unknown)]
    public void Map_NullNationalPhaseEntry_IsNotApplicableOffThePctPhaseRoutes(string route, NullFactMeaning expected)
    {
        var snapshot = Map($$"""
            "ipType": "PATENT", "filingType": { "routeCode": "{{route}}" }, "dates": { "filing": "2024-01-02", "nationalPhaseEntry": null }
            """);

        snapshot.NullFacts.Single(f => f.Name == "asset.dates.nationalPhaseEntry").Meaning.Should().Be(expected);
    }

    [Theory]
    [InlineData("PENDING", NullFactMeaning.NotApplicable)]
    [InlineData("CLOSED", NullFactMeaning.Unknown)]
    public void Map_NullClosedReason_IsNotApplicableUnlessTheRightIsClosed(string lifecycle, NullFactMeaning expected)
    {
        var snapshot = Map($$"""
            "ipType": "PATENT", "status": { "lifecycle": "{{lifecycle}}", "closedReasonCode": null, "closedReasonContinued": null }
            """);

        snapshot.NullFacts.Single(f => f.Name == "asset.status.closedReasonCode").Meaning.Should().Be(expected);
        snapshot.NullFacts.Single(f => f.Name == "asset.status.closedReasonContinued").Meaning.Should().Be(expected);
    }

    [Fact]
    public void Map_NullWhenTheTypeOrLifecycleIsItselfUnknown_IsUnknown()
    {
        var snapshot = Map("\"ipType\": null, \"entitySize\": null");

        snapshot.NullFacts.Single(f => f.Name == "asset.entitySize").Meaning.Should().Be(NullFactMeaning.Unknown);
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.3.0")]
    [InlineData("1.9.4")]
    public void Map_MinorVersionsOfMajorOne_AreRead(string version)
    {
        var snapshot = Map("\"ipType\": \"PATENT\"", version);

        snapshot.ContractVersion.Should().Be(version);
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("0.9.0")]
    [InlineData("one")]
    [InlineData("")]
    public void Map_OtherMajorVersionOrNone_ThrowsRatherThanAdapting(string version)
    {
        var act = () => Map("\"ipType\": \"PATENT\"", version);

        act.Should().Throw<FactContractVersionException>().Which.Message.Should().Contain("ip.contract.versionUnsupported");
    }

    [Fact]
    public void Map_WithoutAContractVersion_Throws()
    {
        var document = JsonDocument.Parse($$"""{ "rightId": "{{RightId}}", "ipType": "PATENT" }""").RootElement;

        var act = () => IpFactMapper.Map(document, AsOf, null, FactSource.Ip);

        act.Should().Throw<FactContractVersionException>();
    }

    [Fact]
    public void Map_SnapshotInstantIsTheRequestAsOfNotTheDocumentAsOf()
    {
        var snapshot = Map("\"ipType\": \"PATENT\"");

        snapshot.AsOf.Should().Be(AsOf);
        snapshot.ActionId.Should().Be("action-9");
        snapshot.ReferenceRelease.Should().Be("ip-ref-test.1");
        snapshot.FamilyId.Should().Be(FamilyId);
    }

    [Fact]
    public void Map_MetadataAndUnderscoreKeysAreNotFacts()
    {
        var snapshot = Map("\"ipType\": \"PATENT\", \"_fixture\": { \"id\": \"x\", \"covers\": [\"patent\"] }");

        snapshot.Facts.Names.Should().NotContain(name => name.Contains("_fixture") || name.Contains("contractVersion") || name.Contains("rightId") || name.Contains("referenceRelease"));
        snapshot.Facts.Names.Should().Contain("asset.ipType").And.Contain("asset.family.id");
    }

    [Fact]
    public void Map_Links_ClaimLinksNeedClaimedOtherLinksReadOnDirectionAndType()
    {
        var snapshot = Map("""
            "ipType": "PATENT",
            "links": [
              { "direction": "OUTGOING", "linkTypeCode": "PRIORITY", "date": "2025-05-30", "claimed": true },
              { "direction": "OUTGOING", "linkTypeCode": "PRIORITY", "date": "2025-01-01", "claimed": false },
              { "direction": "OUTGOING", "linkTypeCode": "PRIORITY", "date": "2024-12-01" },
              { "direction": "OUTGOING", "linkTypeCode": "US_PROVISIONAL_BENEFIT", "date": "2024-11-01", "claimed": false },
              { "direction": "INCOMING", "linkTypeCode": "US_PROVISIONAL_BENEFIT", "date": "2026-11-01", "claimed": true },
              { "direction": "OUTGOING", "linkTypeCode": "TERMINAL_DISCLAIMER", "date": null, "claimed": true },
              { "direction": "OUTGOING", "linkTypeCode": "CONTINUATION_OF", "date": "2023-03-01", "claimed": false },
              { "direction": "OUTGOING", "linkTypeCode": "DIVISIONAL_OF", "date": "2022-02-01" },
              { "direction": "INCOMING", "linkTypeCode": "CONTINUATION_OF", "date": "2027-01-01" }
            ]
            """);

        snapshot.Facts.Links.Select(l => (l.LinkTypeCode, l.Date)).Should().Equal(
            ("PRIORITY", new LocalDate(2025, 5, 30)),
            ("TERMINAL_DISCLAIMER", (LocalDate?)null),
            ("CONTINUATION_OF", new LocalDate(2023, 3, 1)),
            ("DIVISIONAL_OF", new LocalDate(2022, 2, 1)));
    }

    [Fact]
    public void Map_NullParent_ChildrenAreHeldNullAndNotApplicable()
    {
        // R4a-2: "no parent" (parent null, parentChain empty) means the parent's facts do not apply; a matchesNull test must see null.
        var snapshot = Map("\"ipType\": \"PATENT\", \"parent\": null, \"parentChain\": []");

        snapshot.Facts.TryGet("asset.parent.officeSt3Code", out var office).Should().BeTrue("a child of a null object is null, not missing");
        office.Kind.Should().Be(FactKind.Null);
        snapshot.NullFacts.Single(f => f.Name == "asset.parent").Meaning.Should().Be(NullFactMeaning.NotApplicable);
        snapshot.NullFacts.Single(f => f.Name == "asset.parent.officeSt3Code").Meaning.Should().Be(NullFactMeaning.NotApplicable);
        snapshot.NullFacts.Single(f => f.Name == "asset.parent.dates.filing").Meaning.Should().Be(NullFactMeaning.NotApplicable);
        snapshot.Facts.TryGet("asset.parent.officeCode", out _).Should().BeFalse("a name the contract does not have is never invented");
    }

    [Fact]
    public void Map_PresentParentWithANullDate_IsUnknown()
    {
        var snapshot = Map("""
            "ipType": "PATENT", "parent": { "officeSt3Code": "US", "dates": { "filing": "2026-07-15", "grant": null } }
            """);

        snapshot.NullFacts.Single(f => f.Name == "asset.parent.dates.grant").Meaning.Should().Be(NullFactMeaning.Unknown);
        snapshot.Facts.TryGet("asset.parent", out _).Should().BeFalse();
    }

    [Fact]
    public void Map_NoParent_EarliestAncestorFilingDateIsNullAndNotApplicable()
    {
        // R4b-1: the earliest ancestor filing date is derived from parentChain; with no parent it does not apply, like every parent.* path.
        var snapshot = Map("\"ipType\": \"PATENT\", \"parent\": null, \"parentChain\": []");

        snapshot.Facts.TryGet("asset.parentChain.earliestFilingDate", out var earliest).Should().BeTrue();
        earliest.Kind.Should().Be(FactKind.Null);
        snapshot.NullFacts.Single(f => f.Name == "asset.parentChain.earliestFilingDate").Meaning.Should().Be(NullFactMeaning.NotApplicable);
    }

    [Theory]
    [InlineData("")]
    [InlineData(", \"parentChain\": []")]
    [InlineData(", \"parentChain\": [ { \"officeSt3Code\": \"US\", \"filingDate\": \"2025-09-01\" }, { \"officeSt3Code\": \"US\", \"filingDate\": null } ]")]
    public void Map_ParentWithAMissingOrIncompleteChain_EarliestAncestorFilingDateIsUnknown(string chain)
    {
        // R4b-1: never a partial chain; the rule must report the fact missing, not fall back to the immediate parent.
        var snapshot = Map("\"ipType\": \"PATENT\", \"parent\": { \"officeSt3Code\": \"US\", \"dates\": { \"filing\": \"2025-09-01\" } }" + chain);

        snapshot.NullFacts.Single(f => f.Name == "asset.parentChain.earliestFilingDate").Meaning.Should().Be(NullFactMeaning.Unknown);
        snapshot.UnknownFacts.Should().Contain("asset.parentChain.earliestFilingDate");
    }

    [Fact]
    public void Map_CompleteChain_EarliestAncestorFilingDateIsTheEarliest()
    {
        var snapshot = Map("""
            "ipType": "PATENT", "parent": { "officeSt3Code": "US", "dates": { "filing": "2026-01-15" } },
            "parentChain": [
              { "officeSt3Code": "US", "filingDate": "2025-09-01" },
              { "officeSt3Code": "US", "filingDate": "2025-03-01" }
            ]
            """);

        snapshot.Facts.TryGet("asset.parentChain.earliestFilingDate", out var earliest).Should().BeTrue();
        earliest.Date.Should().Be(new LocalDate(2025, 3, 1));
        snapshot.NullFacts.Should().NotContain(f => f.Name == "asset.parentChain.earliestFilingDate");
    }

    [Theory]
    [InlineData("null", "[]", NullFactMeaning.NotApplicable)]
    [InlineData("{ \"officeSt3Code\": \"EP\" }", "[ { \"filingTypeCode\": \"EP-PAT-EPCT\", \"filingDate\": null } ]", NullFactMeaning.Unknown)]
    public void Map_NoFirstApplication_SaysWhetherItAppliesOrIsUnknown(string parent, string chain, NullFactMeaning meaning)
    {
        // Task 405ak: the first application is derived from parentChain as the earliest ancestor filing date is, and its nulls mean the same.
        var snapshot = Map("\"ipType\": \"PATENT\", \"parent\": " + parent + ", \"parentChain\": " + chain);

        foreach (var name in new[] { "asset.parentChain.firstApplication.filingTypeCode", "asset.parentChain.firstApplication.filingDate" })
            snapshot.NullFacts.Single(f => f.Name == name).Meaning.Should().Be(meaning, name);
    }

    [Fact]
    public void Map_NullRenewal_ChildrenAreHeldNull()
    {
        var snapshot = Map("\"ipType\": \"PATENT\", \"renewal\": null");

        snapshot.Facts.TryGet("asset.renewal.lastPaidPeriod", out var paid).Should().BeTrue();
        paid.Kind.Should().Be(FactKind.Null);
        snapshot.NullFacts.Should().Contain(f => f.Name == "asset.renewal.openPeriodNumber");
    }

    [Fact]
    public void Map_DuplicateProperty_ThrowsInvalidOperationNamingThePath()
    {
        // R4a-7: a raw ArgumentException from the snapshot or a dictionary is not an answer a caller can act on.
        var act = () => Map("\"ipType\": \"PATENT\", \"dates\": { \"filing\": \"2024-01-02\", \"filing\": \"2024-01-03\" }");

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("asset.dates.filing");
    }

    [Fact]
    public void Map_DottedKeyCollidingWithANestedPath_ThrowsInvalidOperationNamingThePath()
    {
        var act = () => Map("\"ipType\": \"PATENT\", \"dates\": { \"filing\": \"2024-01-02\" }, \"dates.filing\": \"2024-01-03\"");

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("asset.dates.filing");
    }

    [Fact]
    public void Map_NonIntegerNumber_IsText()
    {
        var snapshot = Map("\"ipType\": \"PATENT\", \"claimsCount\": 18.5");

        snapshot.Facts.TryGet("asset.claimsCount", out var count).Should().BeTrue();
        count.Kind.Should().Be(FactKind.Text);
        count.Text.Should().Be("18.5");
    }

    [Fact]
    public void Resolve_DocumentOfAnotherRight_IsNotFound()
    {
        var request = new FactRequest { RightId = Guid.NewGuid(), AsOf = AsOf, Caller = FactCaller.ForBackgroundRun() };

        IpFactMapper.Resolve(Doc("\"ipType\": \"PATENT\""), request, FactSource.Ip).Should().BeSameAs(FactResolution.NotFound);
    }

    [Fact]
    public void Resolve_NamedFamilyThatIsNotTheRightsFamily_IsNotFound()
    {
        var wrong = new FactRequest { RightId = RightId, AsOf = AsOf, Caller = FactCaller.ForBackgroundRun(), FamilyId = Guid.NewGuid() };
        var right = new FactRequest { RightId = RightId, AsOf = AsOf, Caller = FactCaller.ForBackgroundRun(), FamilyId = FamilyId };
        var any = new FactRequest { RightId = RightId, AsOf = AsOf, Caller = FactCaller.ForBackgroundRun() };
        var document = Doc("\"ipType\": \"PATENT\"");

        IpFactMapper.Resolve(document, wrong, FactSource.Ip).Should().BeSameAs(FactResolution.NotFound);
        IpFactMapper.Resolve(document, right, FactSource.Ip).Status.Should().Be(FactResolutionStatus.Resolved);
        IpFactMapper.Resolve(document, any, FactSource.Ip).Status.Should().Be(FactResolutionStatus.Resolved);
    }
}
