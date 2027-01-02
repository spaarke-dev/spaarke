using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (FR-21, FR-23; fact contract 1.7.0): the fact read model's rules. Domain-logic tests (ADR-038): the builder
/// takes already-read rows and a time, so nothing is mocked and nothing does I/O. The worked examples (patent, Madrid, Hague and EU design)
/// run over <c>tests/fixtures/ip-module</c>, converted to rows by the one adapter at the bottom of this file, so the fixtures and the document
/// cannot drift apart; the engine's own reader (<see cref="IpFactDocument"/>) reads every document built here.
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the stated contract (the three worked examples, the version, the
/// 1.3.0 renewal and parent-chain facts, the 1.4.0 allowance and national-phase rules, contract-style codes, effective owners, the renewal
/// instruction order and the links-pending signal's two halves); who may read what is in <c>tests/integration/auth/Ip</c>.
/// </remarks>
public class IpFactReadModelTests
{
    private static readonly Instant AsOf = Instant.FromUtc(2026, 12, 13, 9, 0);

    // =====================================================================================
    // Worked example: patent (US national stage of a PCT, a continuation, the PCT, the unitary patent)
    // =====================================================================================

    [Fact]
    public void Patent_USNationalStage_MatchesTheContractShape_WithRouteKindAndSubtypeCodes()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns", nationalPhaseEntry: "2026-07-20", filings: [("pat-us-ns", "2025-01-10")]);

        doc["contractVersion"]!.GetValue<string>().Should().Be("1.15.0");
        doc["asOf"]!.GetValue<string>().Should().Be("2026-12-13T09:00:00Z");
        doc["ipType"]!.GetValue<string>().Should().Be("PATENT");
        At(doc, "filingType.code").Should().Be("US-PAT-NS");
        At(doc, "filingType.routeCode").Should().Be("PCT_NATIONAL_PHASE");
        At(doc, "filingType.filingKindCode").Should().Be("ORIGINAL");
        At(doc, "filingType.subtypeCode").Should().Be("UTILITY");
        At(doc, "office.st3Code").Should().Be("US");
        At(doc, "office.kind").Should().Be("NATIONAL");
        At(doc, "status.lifecycle").Should().Be("PENDING");
        At(doc, "status.stageCode").Should().Be("FILED");
        At(doc, "status.st27State").Should().Be("ACTIVE");
        At(doc, "status.closedReasonContinued").Should().BeNull("a right that is not Closed has no continued flag");
        At(doc, "dates.filing").Should().Be("2025-01-10", "the international filing date (1.11.0)");
        At(doc, "dates.filingBasis").Should().Be("PCT_RECORDED");
        At(doc, "dates.earliestPriority").Should().Be("2024-01-15", "from the claimed US_PROVISIONAL_BENEFIT link");
        At(doc, "dates.nationalPhaseEntry").Should().Be("2026-07-20");
        doc["entitySize"]!.GetValue<string>().Should().Be("SMALL");
        At(doc, "numbers.applicationNormalised").Should().Be("18200001");
        At(doc, "numbers.identityNumber").Should().Be("18200001");
        At(doc, "numbers.identityDiscriminator").Should().Be("BASE");
        At(doc, "parent.filingTypeCode").Should().Be("WO-PAT-PCT");
        At(doc, "parent.routeCode").Should().Be("PCT_INTL");
        At(doc, "parent.dates.earliestPriority").Should().Be("2024-01-15", "the parent's own claimed priority link");
        doc["parentChain"]!.AsArray().Select(c => c!["filingDate"]!.GetValue<string>()).Should().Equal("2025-01-10");
        doc["designations"]!.AsArray().Should().BeEmpty();
        doc["classes"]!.AsArray().Should().BeEmpty();
        doc["renewal"].Should().BeNull("the right has no renewal row");
    }

    [Fact]
    public void Patent_Links_AreBothDirections_WithFlagsClaimedAndTheClaimedDate()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns");

        var links = doc["links"]!.AsArray().Select(l => l!.AsObject()).ToList();
        links.Select(l => (l["direction"]!.GetValue<string>(), l["linkTypeCode"]!.GetValue<string>())).Should().Equal(
            ("OUTGOING", "US_PROVISIONAL_BENEFIT"), ("INCOMING", "TERMINAL_DISCLAIMER"));
        var benefit = links[0];
        benefit["claimed"]!.GetValue<bool>().Should().BeTrue();
        benefit["date"]!.GetValue<string>().Should().Be("2024-01-15", "the other right's filing date");
        benefit["otherFilingTypeCode"]!.GetValue<string>().Should().Be("US-PAT-PROV");
        benefit["outside"].Should().BeNull();
        var incoming = links[1];
        incoming["otherFilingTypeCode"]!.GetValue<string>().Should().Be("US-PAT-CON");
        incoming["flags"]!["affectsTerm"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void Patent_Continuation_HasNoEarliestPriority_NoRenewal_AndTheChainOfItsAncestors()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-con", filings: [("pat-us-ns", "2025-01-10")]);

        At(doc, "filingType.filingKindCode").Should().Be("CONTINUATION");
        At(doc, "dates.earliestPriority").Should().BeNull("no claim means null; there is no fallback to the filing date");
        At(doc, "dates.nationalPhaseEntry").Should().BeNull();
        doc["parentChain"]!.AsArray().Select(c => c!["filingDate"]!.GetValue<string>()).Should().Equal("2025-01-10", "2025-01-10");
        doc["parentChain"]!.AsArray().Select(c => c!["filingTypeCode"]!.GetValue<string>()).Should().Equal("US-PAT-NS", "WO-PAT-PCT");
        At(doc, "renewalInstruction.code").Should().Be("ASK");
        At(doc, "renewalInstruction.source").Should().Be("DEFAULT");
    }

    [Fact]
    public void Patent_PCT_EarliestPriority_ComesFromClaimedLinksOnly_AndTheOutsideLinkIsKeptButNotCounted()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-wo-pct");

        At(doc, "dates.earliestPriority").Should().Be("2024-01-15", "the unclaimed 2023-12-20 outside filing does not count");
        var outside = doc["links"]!.AsArray().Single(l => l!["outside"] is not null)!.AsObject();
        outside["claimed"]!.GetValue<bool>().Should().BeFalse();
        outside["otherRightId"].Should().BeNull();
        outside["date"]!.GetValue<string>().Should().Be("2023-12-20");
        outside["outside"]!["officeSt3Code"]!.GetValue<string>().Should().Be("GB");
        outside["outside"]!["applicationNumberNormalised"]!.GetValue<string>().Should().Be("GB24000011");
    }

    [Fact]
    public void Patent_ClosedProvisional_CarriesTheClosedReason_AndItsContinuedFlag()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-prov");

        At(doc, "status.lifecycle").Should().Be("CLOSED");
        At(doc, "status.closedReasonCode").Should().Be("NON_PROVISIONAL_FILED");
        doc["status"]!["closedReasonContinued"]!.GetValue<bool>().Should().BeTrue("a route-completed reason is not a loss");
        At(doc, "status.st27State").Should().Be("NOT_ACTIVE", "a Closed right takes its ST.27 state from the closed reason");
        At(doc, "filingType.subtypeCode").Should().Be("UTILITY");
        At(doc, "filingType.filingKindCode").Should().Be("PROVISIONAL");
    }

    // =====================================================================================
    // Worked example: trademark and Madrid
    // =====================================================================================

    [Fact]
    public void Trademark_USApplication_HasPerClassFilingBasis_AndUseDates_AndTheMarkFacts()
    {
        var doc = Fixtures.Build("trademark-madrid.json", "tm-us-app");

        doc["ipType"]!.GetValue<string>().Should().Be("TRADEMARK");
        doc["markForm"]!.GetValue<string>().Should().Be("WORD");
        doc["kindOfMark"]!.GetValue<string>().Should().Be("INDIVIDUAL");
        var classes = doc["classes"]!.AsArray().Select(c => c!.AsObject()).ToList();
        classes.Select(c => c["niceClass"]!.GetValue<int>()).Should().Equal(9, 42);
        classes.Select(c => c["filingBasisCode"]!.GetValue<string>()).Should().Equal("US-1A", "US-1B");
        classes[0]["firstUseDate"]!.GetValue<string>().Should().Be("2024-06-01");
        classes[0]["firstUseInCommerceDate"]!.GetValue<string>().Should().Be("2024-07-01");
        classes[1]["firstUseDate"].Should().BeNull();
        classes.Select(c => c["statusCode"]!.GetValue<string>()).Should().OnlyContain(s => s == "PENDING");
        classes.Select(c => c["niceEdition"]!.GetValue<string>()).Should().OnlyContain(s => s == "12-2026");
    }

    [Fact]
    public void Madrid_IR_HasItsDesignations_WithDesignationDates_NoParent_AndTheBasicAndTransformLinks()
    {
        var doc = Fixtures.Build("trademark-madrid.json", "tm-wo-ir");

        At(doc, "filingType.routeCode").Should().Be("MADRID_IR");
        doc["parent"].Should().BeNull();
        doc["parentChain"]!.AsArray().Should().BeEmpty("an international registration has no procedural parent");
        doc["classes"]!.AsArray().Select(c => c!["filingBasisCode"]).Should().OnlyContain(b => b == null, "an IR class has no US-style basis");
        var designations = doc["designations"]!.AsArray().Select(d => d!.AsObject()).ToList();
        designations.Select(d => d["officeSt3Code"]!.GetValue<string>()).Should().BeEquivalentTo("EM", "CN", "JP");
        designations.Should().OnlyContain(d => d["designationDate"]!.GetValue<string>() == "2025-08-15" && d["filingTypeCode"]!.GetValue<string>() == "XX-TM-MD");
        designations.Select(d => d["lifecycle"]!.GetValue<string>()).Should().OnlyContain(l => l == "PENDING");
        doc["links"]!.AsArray().Select(l => (l!["direction"]!.GetValue<string>(), l["linkTypeCode"]!.GetValue<string>())).Should().Equal(
            ("OUTGOING", "MADRID_BASIC"), ("OUTGOING", "PRIORITY"), ("INCOMING", "TM_TRANSFORM_SOURCE"));
        At(doc, "dates.earliestPriority").Should().Be("2025-03-01", "the basic US application's filing date, by the claimed priority link");
        At(doc, "dates.designation").Should().BeNull("designation dates live on the designation rights");
    }

    [Fact]
    public void Madrid_Designation_ReadsItsOwnDesignationDate_AndItsParentIR()
    {
        var doc = Fixtures.Build("trademark-madrid.json", "tm-cn-md");

        At(doc, "dates.designation").Should().Be("2025-08-15");
        At(doc, "filingType.routeCode").Should().Be("MADRID_DESIGNATION");
        At(doc, "parent.routeCode").Should().Be("MADRID_IR");
        At(doc, "parent.officeSt3Code").Should().Be("WO");
    }

    // =====================================================================================
    // Worked example: design, Hague and EU
    // =====================================================================================

    [Fact]
    public void Design_EU_HasItsDesignItems_InOrder_WithoutProductText()
    {
        var doc = Fixtures.Build("design-hague-eu.json", "dsg-eu");

        doc["ipType"]!.GetValue<string>().Should().Be("DESIGN");
        At(doc, "filingType.routeCode").Should().Be("EU_WIDE");
        var items = doc["designItems"]!.AsArray().Select(i => i!.AsObject()).ToList();
        items.Select(i => i["itemNumber"]!.GetValue<int>()).Should().Equal(1, 2, 3);
        items.Select(i => i["locarnoClass"]!.GetValue<string>()).Should().OnlyContain(c => c.Length == 5 && c[2] == '-');
        items.Select(i => i["statusCode"]!.GetValue<string>()).Should().OnlyContain(s => s == "PENDING");
        doc.ToJsonString().Should().NotContain("Fixture product").And.NotContain("doc-placeholder", "no product text and no representation reach the document (ADR-015)");
        At(doc, "dates.earliestPriority").Should().Be("2024-08-01", "the claimed priority link to the German utility model");
    }

    [Fact]
    public void Design_HagueIR_HasItsDesignations()
    {
        var doc = Fixtures.Build("design-hague-eu.json", "dsg-wo-ir");

        At(doc, "filingType.routeCode").Should().Be("HAGUE_IR");
        doc["designations"]!.AsArray().Select(d => d!["officeSt3Code"]!.GetValue<string>()).Should().BeEquivalentTo("US", "JP");
        doc["designations"]!.AsArray().Select(d => d!["filingTypeCode"]!.GetValue<string>()).Should().OnlyContain(c => c == "XX-DES-HD");
    }

    // =====================================================================================
    // The document as a whole
    // =====================================================================================

    [Theory]
    [InlineData("patent-family.json", "pat-us-ns")]
    [InlineData("patent-family.json", "pat-us-con")]
    [InlineData("patent-family.json", "pat-wo-pct")]
    [InlineData("trademark-madrid.json", "tm-us-app")]
    [InlineData("trademark-madrid.json", "tm-wo-ir")]
    [InlineData("design-hague-eu.json", "dsg-eu")]
    [InlineData("design-hague-eu.json", "dsg-wo-ir")]
    public void EveryDocument_HasExactlyTheContractsTopLevelFacts_AndTheEnginesReaderReadsIt(string file, string key)
    {
        var doc = Fixtures.Build(file, key);

        doc.Select(p => p.Key).Should().BeEquivalentTo(
            "contractVersion", "asOf", "referenceRelease", "rightId", "ipType", "filingType", "office", "status", "dates", "entitySize", "markForm",
            "kindOfMark", "language", "claimsCount", "classes", "designItems", "parent", "parentChain", "designations", "links", "parties",
            "family", "numbers", "planning", "renewalInstruction", "renewalScope", "priorityClaim", "renewal", "linksPending");
        var element = JsonSerializer.SerializeToElement(doc);
        var read = IpFactDocument.Read(element);
        read.ContractVersion.Should().Be("1.15.0");
        read.RightId.Should().Be(Guid.Parse(doc["rightId"]!.GetValue<string>()));
        read.FamilyId.Should().Be(Guid.Parse(doc["family"]!["id"]!.GetValue<string>()));
        read.ReferenceRelease.Should().Be("ip-ref-fixture.1");

        // rules-engine-r1 405k: a fact added to the contract needs a decision whether the daily renewal check's fingerprint covers it.
        read.Facts.Names.Should().BeSubsetOf(RenewalInputsFingerprint.Facts.Keys);

        // 405n: and every fact it covers is in the document, or a renewal write would wait for one that never comes.
        var fingerprint = RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = "ANY",
            ReleaseContentHash = "sha256:" + new string('1', 64),
            Period = 1,
            Facts = read.Facts,
            RecordedDate = null,
            PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
            History = RenewalHistory.Of([]),
            ParentHistoryUnreadable = false,
        });
        (fingerprint.Value is not null, fingerprint.NotReadable).Should().Be((true, (string?)null));
    }

    [Fact]
    public void Guids_AreBareLowercase_AndDatesAreIsoDays_AndNoNameOrTitleIsEmitted()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns");
        var json = doc.ToJsonString();

        System.Text.RegularExpressions.Regex.Matches(json, "\"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\"")
            .Select(m => m.Value.Trim('"')).Should().OnlyContain(g => g == g.ToLowerInvariant() && !g.Contains('{'));
        json.Should().NotContain("Fixture", "no fixture title, party or inventor name reaches the document (ADR-015, NFR-04)");
        System.Text.RegularExpressions.Regex.Matches(json, "\"(dates|filingDate|fromDate)\":\"([^\"]*)\"").Should().NotBeEmpty();
        doc["dates"]!.AsObject().Where(p => p.Key != "filingBasis").Select(p => p.Value?.GetValue<string>()).Where(v => v is not null)
            .Should().OnlyContain(v => System.Text.RegularExpressions.Regex.IsMatch(v!, @"^\d{4}-\d{2}-\d{2}$"));
    }

    [Fact]
    public void ChoiceCodes_AreUpperSnakeCase_OrTheContractsBasisCodes()
    {
        var codes = new[]
        {
            IpFactCodes.IpType(659490001), IpFactCodes.Lifecycle(659490002), IpFactCodes.St27State(659490001), IpFactCodes.Route(659490004),
            IpFactCodes.FilingKind(659490009), IpFactCodes.Subtype(659490002), IpFactCodes.OfficeKind(100000002), IpFactCodes.EntitySize(100000002),
            IpFactCodes.KindOfMark(100000001), IpFactCodes.MarkForm(100000003), IpFactCodes.OwnershipRole(100000001), IpFactCodes.ClassStatus(100000004),
            IpFactCodes.DesignItemStatus(100000003), IpFactCodes.RenewalInstruction(659490003),
        };

        codes.Should().OnlyContain(c => c != null && System.Text.RegularExpressions.Regex.IsMatch(c, "^[A-Z][A-Z0-9_]*$"));
        codes.Should().Contain(["UTILITY_MODEL", "IN_FORCE", "REGIONAL_PCT_PHASE", "BRANCH_OFF", "DESIGN_PATENT", "SHAPE_3D", "PAID_OTHER_CHANNEL"]);
        new[] { 100000000L, 100000001, 100000002, 100000003, 100000004 }.Select(v => IpFactCodes.FilingBasis(v))
            .Should().Equal("US-1A", "US-1B", "US-44D", "US-44E", "US-66A");
        IpFactCodes.IpType(1).Should().BeNull("an unmapped value is unknown, never a guess");
        IpFactCodes.Route(null).Should().BeNull();
    }

    // =====================================================================================
    // Contract 1.4.0: allowance and national phase entry
    // =====================================================================================

    [Fact]
    public void Allowance_IsTheRightsAllowanceDate_OnAnyRoute()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns", allowance: "2026-12-01");

        At(doc, "dates.allowance").Should().Be("2026-12-01");
        At(Fixtures.Build("patent-family.json", "pat-us-ns"), "dates.allowance").Should().BeNull();
    }

    [Theory]
    [InlineData("pat-us-ns", "PCT_NATIONAL_PHASE", true)]
    [InlineData("pat-cn-np", "PCT_NATIONAL_PHASE", true)]
    [InlineData("pat-ep-epct", "REGIONAL_PCT_PHASE", true)]
    [InlineData("pat-us-con", "NATIONAL", false)]
    [InlineData("pat-wo-pct", "PCT_INTL", false)]
    [InlineData("pat-ep-up", "UNITARY", false)]
    [InlineData("pat-gb-val", "VALIDATION", false)]
    [InlineData("pat-cn-div", "NATIONAL", false)]
    public void NationalPhaseEntry_IsEmitted_OnlyOnThePctNationalAndRegionalPhaseRoutes(string key, string route, bool emitted)
    {
        var doc = Fixtures.Build("patent-family.json", key, nationalPhaseEntry: "2026-07-20");

        At(doc, "filingType.routeCode").Should().Be(route);
        At(doc, "dates.nationalPhaseEntry").Should().Be(emitted ? "2026-07-20" : null);
    }

    [Theory]
    [InlineData("pat-us-ns")]
    [InlineData("pat-ep-epct")]
    public void NationalPhaseEntry_NeverFallsBackToTheFilingDate_WhenTheColumnIsEmpty(string key)
    {
        var doc = Fixtures.Build("patent-family.json", key, filings: [(key, "2025-01-10")]);

        At(doc, "dates.nationalPhaseEntry").Should().BeNull();
        At(doc, "dates.filing").Should().NotBeNull();
    }

    // =====================================================================================
    // Contract 1.11.0 and 1.12.0: every filing date of the document is judged, each right by its own parent (IpFilingDateFactTests has the rule)
    // =====================================================================================

    /// <summary>The fixtures follow the rule themselves: a right in a PCT phase has the PCT application's filing date and its own entry date, and the unitary effect
    /// and the validations of a European patent have the filing date of the patent.</summary>
    [Theory]
    [InlineData("patent-family.json", 5)]
    [InlineData("pct-national-phase-20.json", 20)]
    public void TheFixtures_GiveARightThatTakesItsParentsFilingDate_ThatDate(string file, int expected)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures", "ip-module")))
            dir = dir.Parent;
        var rights = JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "fixtures", "ip-module", file)))!["rights"]!.AsArray()
            .ToDictionary(r => r!["key"]!.GetValue<string>(), r => r!);
        string? Text(JsonNode right, string name) => right[name]?.GetValue<string>();

        var following = rights.Values.Where(r => Text(r, "parent") is { } parent
            && (Text(rights[parent], "filingType") == "WO-PAT-PCT" || Text(r, "filingType") is "EP-PAT-UP" or "XX-PAT-VAL")).ToList();

        following.Should().HaveCount(expected);
        foreach (var right in following)
        {
            Text(right, "filingDate").Should().Be(Text(rights[Text(right, "parent")!], "filingDate"), Text(right, "key"));
            (Text(right, "nationalPhaseEntryDate") is not null).Should().Be(Text(right, "filingType") is not ("EP-PAT-UP" or "XX-PAT-VAL"), Text(right, "key"));
        }
    }

    /// <summary>The Euro-PCT right disagrees with the PCT application and with its validation: its date is null wherever the validation's document shows it, and so
    /// is the validation's own.</summary>
    [Fact]
    public void FilingDate_OfAEuroPctParentThatDisagrees_IsNullInTheValidationsParentAndChain_AndTheValidationHasNone()
    {
        var disagrees = Fixtures.Build("patent-family.json", "pat-gb-val", filings: [("pat-ep-epct", "2026-07-10")]);
        var agrees = Fixtures.Build("patent-family.json", "pat-gb-val");

        At(disagrees, "parent.filingTypeCode").Should().Be("EP-PAT-EPCT");
        disagrees["parent"]!["dates"]!.AsObject().ContainsKey("filing").Should().BeTrue("null, not left out");
        At(disagrees, "parent.dates.filing").Should().BeNull();
        ChainDates(disagrees).Should().Equal(null, "2025-01-10");
        At(agrees, "parent.dates.filing").Should().Be("2025-01-10");
        ChainDates(agrees).Should().Equal("2025-01-10", "2025-01-10");
        At(agrees, "dates.filing").Should().Be("2025-01-10");
        At(agrees, "dates.filingBasis").Should().Be("PARENT_RECORDED");
        agrees["parent"]!.ToJsonString().Should().NotContain("filingBasis", "it is given for the right itself only");
        At(disagrees, "dates.filing").Should().BeNull("the validation and the European patent disagree");
        disagrees.ToJsonString().Should().NotContain("filingBasis");

        // The two records are compared as they are stored; whether the European patent's own date holds is judged in its own entry.
        var together = Fixtures.Build("patent-family.json", "pat-gb-val", filings: [("pat-ep-epct", "2026-07-10"), ("pat-gb-val", "2026-07-10")]);
        (At(together, "dates.filing"), At(together, "dates.filingBasis"), At(together, "parent.dates.filing")).Should().Be(("2026-07-10", "PARENT_RECORDED", null));

        // The engine's reader makes no date from part of the chain.
        EarliestAncestor(disagrees).Should().Be(FactKind.Null);
        EarliestAncestor(agrees).Should().Be(FactKind.Date);

        static IEnumerable<string?> ChainDates(JsonObject doc) => doc["parentChain"]!.AsArray().Select(c => c!["filingDate"]?.GetValue<string>());
        static FactKind? EarliestAncestor(JsonObject doc) =>
            IpFactDocument.Read(JsonSerializer.SerializeToElement(doc)).Facts.TryGet(IpFactDocument.EarliestAncestorFilingDateFact, out var fact) ? fact.Kind : null;
    }

    [Theory]
    [InlineData("pat-ep-up")]
    [InlineData("pat-gb-val")]
    public void FilingDate_OfAPartOfAEuropeanPatent_IsThePatents_OrNone_AndEnteredWhenThePatentHasNone(string key)
    {
        JsonObject Of(string? patent, bool asApplication = true) =>
            Fixtures.Build("patent-family.json", key, filings: [("pat-ep-epct", patent)], asApplication: asApplication);

        foreach (var asApplication in new[] { true, false })
        {
            At(Of("2025-01-10", asApplication), "dates.filingBasis").Should().Be("PARENT_RECORDED");
            At(Of("2025-01-09", asApplication), "dates.filing").Should().BeNull();
            At(Of(null, asApplication), "dates.filing").Should().Be("2025-01-10");
        }

        At(Of(null), "dates.filingBasis").Should().Be("ENTERED");
        Of(null, asApplication: false)["dates"]!.AsObject().ContainsKey("filingBasis").Should().BeFalse();
    }

    /// <summary>The filing date of a validation that disagrees with its European patent is null in the document of a right that claims priority from it.</summary>
    [Fact]
    public void FilingDate_OfAValidationThatDisagrees_IsNoLinkDate_AndNoEarliestPriority()
    {
        (string From, string To)[] claims = [("pat-ep-up", "pat-gb-val")];
        var disagrees = Fixtures.Build("patent-family.json", "pat-ep-up", claims: claims, filings: [("pat-gb-val", "2024-07-15")]);
        var agrees = Fixtures.Build("patent-family.json", "pat-ep-up", claims: claims);

        (disagrees["links"]!.AsArray().Single()!["date"]?.GetValue<string>(), At(disagrees, "dates.earliestPriority")).Should().Be((null, null));
        (agrees["links"]!.AsArray().Single()!["date"]?.GetValue<string>(), At(agrees, "dates.earliestPriority")).Should().Be(("2025-01-10", "2025-01-10"));
    }

    [Fact]
    public void FilingDate_OfAUSNationalStageThatDisagrees_IsNoLinkDate_AndNoEarliestPriority_OfTheRightOrOfItsParent()
    {
        (string From, string To)[] claims = [("pat-gb-val", "pat-us-ns"), ("pat-ep-epct", "pat-us-ns")];
        var disagrees = Fixtures.Build("patent-family.json", "pat-gb-val", claims: claims, filings: [("pat-us-ns", "2026-07-15")]);
        var agrees = Fixtures.Build("patent-family.json", "pat-gb-val", claims: claims);

        disagrees["links"]!.AsArray().Single()!["date"].Should().BeNull();
        At(disagrees, "dates.earliestPriority").Should().BeNull();
        At(disagrees, "parent.dates.earliestPriority").Should().BeNull();
        agrees["links"]!.AsArray().Single()!["date"]!.GetValue<string>().Should().Be("2025-01-10");
        At(agrees, "dates.earliestPriority").Should().Be("2025-01-10");
        At(agrees, "parent.dates.earliestPriority").Should().Be("2025-01-10");
    }

    [Fact]
    public void FilingBasis_IsLeftOut_WhenThereIsNone_AndIsNeverEnteredForAPerson()
    {
        JsonObject Of(string? pctFiled, bool asApplication) =>
            Fixtures.Build("patent-family.json", "pat-us-ns", filings: [("pat-us-ns", "2025-01-10"), ("pat-wo-pct", pctFiled)], asApplication: asApplication);

        At(Of(null, asApplication: true), "dates.filingBasis").Should().Be("ENTERED", "the PCT application has no filing date");
        Of(null, asApplication: false)["dates"]!.AsObject().ContainsKey("filingBasis").Should().BeFalse();
        At(Of(null, asApplication: false), "dates.filing").Should().Be("2025-01-10");
        At(Of("2025-01-10", asApplication: false), "dates.filingBasis").Should().Be("PCT_RECORDED");
        var disagrees = Of("2025-01-09", asApplication: true);
        At(disagrees, "dates.filing").Should().BeNull();
        disagrees["dates"]!.AsObject().ContainsKey("filingBasis").Should().BeFalse();
        disagrees.ContainsKey("unavailableFacts").Should().BeFalse("no list says why");
    }

    /// <summary>A person who can't read the parent, and a person whose right has none: one document, member for member.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("2025-01-10")]
    [InlineData("2026-07-15")]
    public void ForAPerson_AParentTheyCantRead_AndNoParent_GiveTheSameDocument(string? entry)
    {
        var type = new IpFactFilingType(Guid.NewGuid(), "US-PAT-NS", 659490002, 659490000, 659490000, 659490000, "ip-ref-fixture.1");
        var right = new IpFactRight
        {
            Id = Guid.NewGuid(),
            FilingTypeId = type.Id,
            FilingDate = new DateOnly(2025, 1, 10),
            NationalPhaseEntryDate = entry is null ? null : DateOnly.Parse(entry),
        };
        string Of(Guid? parentId, bool asApplication) => IpFactReadModel.Build(new IpFactWorld
        {
            Subject = right with { ParentId = parentId },
            ReadAsApplication = asApplication,
            Rights = new Dictionary<Guid, IpFactRight> { [right.Id] = right with { ParentId = parentId } },
            FilingTypes = new Dictionary<Guid, IpFactFilingType> { [type.Id] = type },
            RenewalHistories = new Dictionary<Guid, IpRenewalJudgedHistory<IpFactRenewal>>
            {
                [right.Id] = IpRenewalSamples.Judge(new List<IpFactRenewal>(), right.Id, Fixtures.AppIdentity),
            },
            Reinstatements = new Dictionary<Guid, IpLastingReinstatement> { [right.Id] = new IpLastingReinstatement.None() },
        }, AsOf).ToJsonString();

        Of(Guid.NewGuid(), asApplication: false).Should().Be(Of(null, asApplication: false));
        Of(null, asApplication: false).Should().NotContain("filingBasis").And.Contain(entry == "2025-01-10" ? "\"filing\":null" : "\"filing\":\"2025-01-10\"");
        if (entry != "2025-01-10")
            Of(Guid.NewGuid(), asApplication: true).Should().NotBe(Of(null, asApplication: true), "the application is told the two apart");
    }

    // =====================================================================================
    // Contract 1.3.0: the right's renewal state, the parent's last paid term, the instruction order
    // =====================================================================================

    [Fact]
    public void Renewal_State_IsDerivedFromTheRightsRows()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", renewals:
        [
            (1, 100000000, "2026-01-05"), (2, 100000001, "2026-12-01"), (3, null, null),
        ]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(2);
        doc["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(2, "paid by another channel counts as paid");
        At(doc, "renewal.lastPaidOn").Should().Be("2026-12-01");
        doc["renewal"]!["openPeriodNumber"]!.GetValue<int>().Should().Be(3);
    }

    [Theory]
    [InlineData(100000003)] // Abandoned
    [InlineData(100000006)] // Not paid
    public void Renewal_AnAbandonedOrNotPaidPeriod_IsRecorded_ButNotPaid_AndNothingIsOpen(int outcome)
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", renewals: [(1, 100000000, "2026-01-05"), (2, outcome, null)]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(2);
        doc["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(1);
        At(doc, "renewal.lastPaidOn").Should().Be("2026-01-05");
        doc["renewal"]!["openPeriodNumber"].Should().BeNull();
        doc["renewal"]!["lastNotPayablePeriod"].Should().BeNull();
    }

    [Fact]
    public void Renewal_APeriodReopenedByLeavingAbandon_IsOpen_AndNotRecorded()
    {
        // Task 064g (D-21a): W5 clears the outcome when a decision leaves Abandon, so the reopened period 2 is the open period and is not
        // history; the abandoned control above records it.
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", renewals: [(1, 100000000, "2026-01-05"), (2, null, null)]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(1);
        doc["renewal"]!["openPeriodNumber"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public void Renewal_LastRecordedPeriod_CountsThroughThePeriodsARecordedBlockCovers()
    {
        // Task 063: a recorded block (periods 3 to 5, covered 3) records through 5; an open block counts nothing; null covered reads as 1.
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals:
        [
            (1, 100000000, null), (3, 100000001, 3), (6, null, 4),
        ]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(5);
        doc["renewal"]!["openPeriodNumber"]!.GetValue<int>().Should().Be(6);
        IpFactCodes.LastPeriodCovered(4, null).Should().Be(4);
        IpFactCodes.LastPeriodCovered(4, 0).Should().Be(4, "a stored 0 never counts backwards");
        IpFactCodes.LastPeriodCovered(4, 2).Should().Be(5);
    }

    [Fact]
    public void Renewal_ABlock_NeverCoversPastTheLastPeriod()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [(3, IpFactCodes.OutcomePaid, int.MaxValue)]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(200);
        doc["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(200);
        IpFactCodes.LastPeriodCovered(1, int.MaxValue).Should().Be(200);
        IpFactCodes.LastPeriodCovered(200, int.MaxValue).Should().Be(200);
        IpFactCodes.LastPeriodCovered(1, 200).Should().Be(200);
        IpFactCodes.LastPeriodCovered(2, 198).Should().Be(199, "a block that ends below the last period keeps its end");
    }

    [Fact]
    public void Renewal_WithNoRows_IsNull_AndTheParentsLastPaidTermIsReadFromTheParentsRows()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", parentRenewals: [(4, 100000000, "2026-03-03"), (5, 100000001, "2026-09-09")]);

        doc["renewal"].Should().BeNull();
        doc["parent"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(5);
        At(doc, "parent.lastPaidOn").Should().Be("2026-09-09");
        Fixtures.Build("patent-family.json", "pat-ep-up")["parent"]!["lastPaidPeriod"].Should().BeNull();
    }

    // Contract 1.9.0: the lasting reinstatement of the right

    private static readonly Guid Reinstated = Fixtures.Stable("pat-ep-up");
    private static readonly Guid ReinstatementRecord = Guid.Parse("a0610000-0000-4000-8000-0000000000f7");

    private static IpLastingReinstatement.Found ReinstatedAt(int? lapsedPeriod, int? limit = null) =>
        new(ReinstatementRecord, Shared.Ip.IpReinstatementSamples.Facts(Reinstated, lapsedPeriod), limit ?? lapsedPeriod);

    [Fact]
    public void AReinstatement_IsAFactOfTheRenewal_AndTheLapsedPeriodIsNoLongerOpen()
    {
        (int, long?, string?)[] rows = [(3, 100000000, "2025-03-03"), (4, null, null)];
        JsonObject Build(IpLastingReinstatement? reinstatement) => Fixtures.Build("patent-family.json", "pat-ep-up", renewals: rows, reinstatement: reinstatement);

        var never = Build(null)["renewal"]!.AsObject();
        never.ContainsKey("reinstatement").Should().BeFalse("the fact is left out, never null");
        never["openPeriodNumber"]!.GetValue<int>().Should().Be(4);

        var renewal = Build(ReinstatedAt(4))["renewal"]!.AsObject();
        renewal["reinstatement"]!.ToJsonString().Should().Be(
            $$"""{"recordId":"{{ReinstatementRecord:D}}","reinstatedOn":"2026-12-01","lapsedPeriod":4,"lapsedPeriodOpen":true,"hasDesignItemRows":false,"skippedThroughPeriod":4}""");
        renewal["openPeriodNumber"].Should().BeNull();
        (renewal["lastRecordedPeriod"]!.GetValue<int>(), renewal["lastPaidPeriod"]!.GetValue<int>()).Should().Be((3, 3), "neither changes");

        var none = Build(ReinstatedAt(null))["renewal"]!.AsObject();
        none["openPeriodNumber"]!.GetValue<int>().Should().Be(4, "no lapsed period was found, so nothing is skipped");
        none["reinstatement"]!.AsObject().Should().ContainKey("lapsedPeriod").WhoseValue.Should().BeNull();
        none["reinstatement"]!.AsObject().Should().ContainKey("skippedThroughPeriod").WhoseValue.Should().BeNull();

        var again = Build(ReinstatedAt(null, limit: 4))["renewal"]!.AsObject();
        again["openPeriodNumber"].Should().BeNull("an earlier reinstatement skipped the period, and it stays skipped");
        again["reinstatement"]!["lapsedPeriod"].Should().BeNull("the latest record's own value");
        again["reinstatement"]!["skippedThroughPeriod"]!.GetValue<int>().Should().Be(4);
    }

    [Fact]
    public void AReinstatement_OfARightWithNoRow_IsStillAFact()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", reinstatement: ReinstatedAt(null));

        doc["renewal"]!["reinstatement"]!["recordId"]!.GetValue<string>().Should().Be(ReinstatementRecord.ToString("D"));
        doc["renewal"]!["lastRecordedPeriod"].Should().BeNull();
        doc.ContainsKey("unavailableFacts").Should().BeFalse();
    }

    [Fact]
    public void AReinstatementThatIsNotTrusted_IsNamedUnavailable_AndTheRestOfTheRenewalStays()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", renewals: [(4, null, null)],
            reinstatement: new IpLastingReinstatement.NotTrusted(Guid.NewGuid(), IpReinstatementRecord.ChangedCode));

        doc["unavailableFacts"]!.AsArray().Select(f => f!.GetValue<string>()).Should().Equal(IpFactReadModel.ReinstatementPath);
        doc["renewal"]!.AsObject().ContainsKey("reinstatement").Should().BeFalse();
        doc["renewal"]!["openPeriodNumber"]!.GetValue<int>().Should().Be(4);
    }

    [Fact]
    public void RenewalInstruction_ResolvesRight_ThenParent_ThenFamily_ThenAsk()
    {
        const long payAuto = 659490000, doNotRenew = 659490002, paidElsewhere = 659490003;
        var right = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (payAuto, 4, "2027-01-01"), parentInstruction: doNotRenew, familyInstruction: paidElsewhere);
        var parent = Fixtures.Build("patent-family.json", "pat-ep-up", parentInstruction: doNotRenew, familyInstruction: paidElsewhere);
        var family = Fixtures.Build("patent-family.json", "pat-ep-up", familyInstruction: paidElsewhere);
        var none = Fixtures.Build("patent-family.json", "pat-ep-up");

        (At(right, "renewalInstruction.code"), At(right, "renewalInstruction.source")).Should().Be(("PAY_AUTO", "RIGHT"));
        right["renewalInstruction"]!["fromPeriod"]!.GetValue<int>().Should().Be(4);
        At(right, "renewalInstruction.serviceStartDate").Should().Be("2027-01-01");
        (At(parent, "renewalInstruction.code"), At(parent, "renewalInstruction.source")).Should().Be(("DO_NOT_RENEW", "PARENT"));
        (At(family, "renewalInstruction.code"), At(family, "renewalInstruction.source")).Should().Be(("PAID_OTHER_CHANNEL", "FAMILY"));
        (At(none, "renewalInstruction.code"), At(none, "renewalInstruction.source")).Should().Be(("ASK", "DEFAULT"));
    }

    /// <summary>
    /// Task 064c-1 characterization, written against the 1.5.0 builder BEFORE the resolver was switched: the TOP of <c>renewalInstruction</c>
    /// (code, source, fromPeriod, serviceStartDate) is the first level that holds an instruction, whatever its from-period, for every
    /// combination of the three levels. 1.6.0 adds <c>belowFromPeriod</c> beneath it and changes nothing here.
    /// </summary>
    [Fact]
    public void RenewalInstruction_TopOfTheDocument_IsTheFirstLevelHoldingAnInstruction_ForEveryCombination()
    {
        long?[] values = [null, 659490000, 659490002, 659490003, 1]; // 1: a value this code does not know (1.7.0)
        int?[] froms = [null, 4];
        var checkedCombinations = 0;
        foreach (var r in values) foreach (var rf in froms) foreach (var p in values) foreach (var pf in froms) foreach (var f in values) foreach (var ff in froms)
        {
            var doc = Fixtures.Build("patent-family.json", "pat-ep-up",
                rightInstruction: r is null ? null : (r.Value, rf, "2027-01-01"), parentInstruction: p, parentInstructionFrom: pf,
                familyInstruction: f, familyInstructionFrom: ff);

            var (value, from, source, start) =
                r is not null ? (r, rf, "RIGHT", "2027-01-01")
                : p is not null ? (p, pf, "PARENT", (string?)null)
                : f is not null ? (f, ff, "FAMILY", (string?)null)
                : ((long?)null, (int?)null, "DEFAULT", (string?)null);
            var why = $"right {r}/{rf}, parent {p}/{pf}, family {f}/{ff}";

            At(doc, "renewalInstruction.code").Should().Be(value is null ? "ASK" : IpFactCodes.RenewalInstruction(value) ?? "UNKNOWN", why);
            At(doc, "renewalInstruction.source").Should().Be(source, why);
            doc["renewalInstruction"]!["fromPeriod"]?.GetValue<int>().Should().Be(from, why);
            At(doc, "renewalInstruction.serviceStartDate").Should().Be(start, why);
            checkedCombinations++;
        }

        checkedCombinations.Should().Be(5 * 2 * 5 * 2 * 5 * 2);
    }

    // =====================================================================================
    // Task 064c-1 (contract 1.6.0): renewalInstruction.belowFromPeriod, from the one resolver W5 also uses
    // =====================================================================================

    private const long PayAutoValue = 659490000;
    private const long DoNotRenewValue = 659490002;

    private static JsonObject InstructionOf(JsonObject doc) => doc["renewalInstruction"]!.AsObject();

    [Fact]
    public void RenewalInstruction_HasExactlyTheContractsMembers_AtEveryLevel()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (PayAutoValue, 7, "2027-01-01"),
            parentInstruction: DoNotRenewValue, parentInstructionFrom: 4, familyInstruction: PayAutoValue, familyInstructionFrom: 2);

        var top = InstructionOf(doc);
        top.Select(p => p.Key).Should().Equal("code", "source", "fromPeriod", "serviceStartDate", "belowFromPeriod", "endedBy");
        var below = top["belowFromPeriod"]!.AsObject();
        below.Select(p => p.Key).Should().Equal("code", "source", "fromPeriod", "serviceStartDate", "belowFromPeriod");
        below["belowFromPeriod"]!.AsObject().Select(p => p.Key).Should().Equal("code", "source", "fromPeriod", "serviceStartDate", "belowFromPeriod");
    }

    [Fact]
    public void BelowFromPeriod_IsNull_WhenTheSupplyingLevelHasNoFromPeriod_OrStartsAtOne_OrNothingIsAbove()
    {
        const long paidElsewhere = 659490003;
        var noFrom = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (PayAutoValue, null, "2027-01-01"), familyInstruction: DoNotRenewValue, familyInstructionFrom: 3);
        var fromOne = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (PayAutoValue, 1, "2027-01-01"), familyInstruction: DoNotRenewValue);
        var lastLevel = Fixtures.Build("patent-family.json", "pat-ep-up", familyInstruction: paidElsewhere, familyInstructionFrom: 6);
        var none = Fixtures.Build("patent-family.json", "pat-ep-up");

        foreach (var doc in new[] { noFrom, fromOne, lastLevel, none })
        {
            InstructionOf(doc).ContainsKey("belowFromPeriod").Should().BeTrue("the member is always there");
            InstructionOf(doc)["belowFromPeriod"].Should().BeNull();
        }

        (At(noFrom, "renewalInstruction.code"), At(noFrom, "renewalInstruction.source")).Should().Be(("PAY_AUTO", "RIGHT"), "the top is unchanged");
        (At(lastLevel, "renewalInstruction.code"), At(lastLevel, "renewalInstruction.source")).Should().Be(("PAID_OTHER_CHANNEL", "FAMILY"));
    }

    [Fact]
    public void BelowFromPeriod_OfTwoThresholds_IsTheNextLevelUp()
    {
        // right PAY_AUTO from 5, family DO_NOT_RENEW from 3: both levels are given as stored
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (PayAutoValue, 5, "2027-01-01"), familyInstruction: DoNotRenewValue, familyInstructionFrom: 3);

        var top = InstructionOf(doc);
        (top["code"]!.GetValue<string>(), top["source"]!.GetValue<string>(), top["fromPeriod"]!.GetValue<int>()).Should().Be(("PAY_AUTO", "RIGHT", 5));
        At(doc, "renewalInstruction.serviceStartDate").Should().Be("2027-01-01");
        var below = top["belowFromPeriod"]!.AsObject();
        (below["code"]!.GetValue<string>(), below["source"]!.GetValue<string>(), below["fromPeriod"]!.GetValue<int>()).Should().Be(("DO_NOT_RENEW", "FAMILY", 3));
        below["belowFromPeriod"].Should().BeNull();
    }

    [Fact]
    public void BelowFromPeriod_OfThreeThresholds_NestsRightParentFamily_ThreeDeep()
    {
        // right PAY_AUTO from 7, parent DO_NOT_RENEW from 4, family PAY_AUTO from 2: every level is given as stored, also the one behind the parent
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (PayAutoValue, 7, "2027-01-01"),
            parentInstruction: DoNotRenewValue, parentInstructionFrom: 4, familyInstruction: PayAutoValue, familyInstructionFrom: 2);

        var expected = JsonNode.Parse("""
            {
              "code": "PAY_AUTO", "source": "RIGHT", "fromPeriod": 7, "serviceStartDate": "2027-01-01",
              "belowFromPeriod": {
                "code": "DO_NOT_RENEW", "source": "PARENT", "fromPeriod": 4, "serviceStartDate": null,
                "belowFromPeriod": {
                  "code": "PAY_AUTO", "source": "FAMILY", "fromPeriod": 2, "serviceStartDate": null,
                  "belowFromPeriod": null
                }
              },
              "endedBy": "PARENT"
            }
            """);
        JsonNode.DeepEquals(InstructionOf(doc), expected).Should().BeTrue("the whole member, three levels: " + InstructionOf(doc).ToJsonString());
        Depth(InstructionOf(doc)).Should().Be(IpFactCodes.MaxInstructionDepth);
    }

    private static int Depth(JsonObject node) => node["belowFromPeriod"] is JsonObject below ? 1 + Depth(below) : 1;

    [Fact]
    public void ARightWithNoOwnInstruction_ButAParentAndFamilyThatStartLate_NestsFromTheParent()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", parentInstruction: DoNotRenewValue, parentInstructionFrom: 4, familyInstruction: PayAutoValue);

        var top = InstructionOf(doc);
        (top["source"]!.GetValue<string>(), top["fromPeriod"]!.GetValue<int>()).Should().Be(("PARENT", 4));
        At(doc, "renewalInstruction.belowFromPeriod.source").Should().Be("FAMILY");
        At(doc, "renewalInstruction.belowFromPeriod.code").Should().Be("PAY_AUTO");
    }

    /// <summary>
    /// Contract 1.13.0: <c>endedBy</c> is the first parent or family level that ends the look-up, and the member is absent when none does: a level that
    /// covers every period is in front of it, it applies from period 1, or the look-up ends for another reason (a from-period below 1).
    /// </summary>
    [Theory]
    [InlineData(null, null, true, 10, false, null, "PARENT")]
    [InlineData(null, null, true, 2, true, null, "PARENT")]
    [InlineData(true, 10, true, 10, false, null, "PARENT")]
    [InlineData(true, 10, true, 10, true, 3, "PARENT")]
    [InlineData(null, null, false, null, true, 3, "FAMILY")]
    [InlineData(true, 10, false, null, true, 3, "FAMILY")]
    [InlineData(true, null, true, 10, false, null, null)]
    [InlineData(true, 1, true, 10, false, null, null)]
    [InlineData(null, null, true, null, true, 3, null)]
    [InlineData(true, 10, true, 1, true, 3, null)]
    [InlineData(true, 10, false, null, false, null, null)]
    [InlineData(null, null, false, null, false, null, null)]
    [InlineData(true, 0, true, 10, false, null, null)]
    [InlineData(null, null, true, 0, true, 3, null)]
    public void EndedBy_IsOnTheTopObjectOnly_AndOnlyWhenAParentOrFamilyLevelEndsTheLookUp(
        bool? right, int? rightFrom, bool parent, int? parentFrom, bool family, int? familyFrom, string? endedBy)
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up",
            rightInstruction: right is null ? null : (PayAutoValue, rightFrom, "2027-01-01"), parentInstruction: parent ? DoNotRenewValue : null, parentInstructionFrom: parentFrom,
            familyInstruction: family ? PayAutoValue : null, familyInstructionFrom: familyFrom);

        var top = InstructionOf(doc);
        top.ContainsKey("endedBy").Should().Be(endedBy is not null, "the member is left out, never null");
        top["endedBy"]?.GetValue<string>().Should().Be(endedBy);
        top["source"]!.GetValue<string>().Should().Be(right is not null ? "RIGHT" : parent ? "PARENT" : family ? "FAMILY" : "DEFAULT", "the levels are given as stored");
        for (var node = top["belowFromPeriod"] as JsonObject; node is not null; node = node["belowFromPeriod"] as JsonObject)
            node.ContainsKey("endedBy").Should().BeFalse("a nested node never has the member");
    }

    /// <summary>The document and W5's derivation agree for every combination: reading the document at a period IS the resolver's answer.</summary>
    [Fact]
    public void TheDocument_ReadAtAPeriod_IsTheResolversAnswer_ForEveryCombination()
    {
        long?[] values = [null, PayAutoValue, DoNotRenewValue, 1];
        int?[] froms = [null, 3];
        var count = 0;
        foreach (var r in values) foreach (var rf in froms) foreach (var p in values) foreach (var pf in froms) foreach (var f in values) foreach (var ff in froms)
        {
            var doc = Fixtures.Build("patent-family.json", "pat-ep-up",
                rightInstruction: r is null ? null : (r.Value, rf, "2027-01-01"), parentInstruction: p, parentInstructionFrom: pf,
                familyInstruction: f, familyInstructionFrom: ff);
            var levels = new IpRenewalStandingFacts(r, r is null ? null : rf, null, p, p is null ? null : pf, f, f is null ? null : ff, null);

            foreach (var period in new[] { 1, 2, 3, 4, 5 })
            {
                var (code, source) = ReadAt(InstructionOf(doc), period);
                var expected = IpFactCodes.InstructionFor(levels.InstructionLevels, period);
                (code, source).Should().Be((expected.Code, expected.Source), $"right {r}/{rf}, parent {p}/{pf}, family {f}/{ff} at period {period}");
                var derived = IpRenewalDecisionRules.StandingDecisionOf(levels, period, null);
                derived.Decision.Should().Be(code switch { "PAY_AUTO" => IpRenewalDecisionKey.PayAuto, "DO_NOT_RENEW" => IpRenewalDecisionKey.DoNotRenew, _ => null });
                if (derived.Decision is not null)
                    derived.Source.Should().Be(source);
            }

            count++;
        }

        count.Should().Be(4 * 2 * 4 * 2 * 4 * 2);
    }

    private static (string Code, string Source) ReadAt(JsonObject top, int period)
    {
        for (JsonObject? node = top; node is not null; node = node["belowFromPeriod"] as JsonObject)
        {
            var from = node["fromPeriod"]?.GetValue<int>();
            if (from < 1 || (node["source"]!.GetValue<string>() is "PARENT" or "FAMILY" && from > 1))
                break;
            if (from is null || period >= from)
                return (node["code"]!.GetValue<string>(), node["source"]!.GetValue<string>());
        }

        return ("ASK", "DEFAULT");
    }

    [Fact]
    public void TheEnginesReader_ReadsTheNestedLevels_AsFactsUnderTheInstruction()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", rightInstruction: (PayAutoValue, 7, "2027-01-01"),
            parentInstruction: DoNotRenewValue, parentInstructionFrom: 4, familyInstruction: PayAutoValue, familyInstructionFrom: 2);

        var read = IpFactDocument.Read(JsonSerializer.SerializeToElement(doc));

        read.ContractVersion.Should().Be("1.15.0");
        string Text(string name) => read.Facts.TryGet(name, out var v) ? v.Text ?? "<null>" : "<missing>";
        Text("asset.renewalInstruction.code").Should().Be("PAY_AUTO");
        Text("asset.renewalInstruction.belowFromPeriod.code").Should().Be("DO_NOT_RENEW");
        Text("asset.renewalInstruction.belowFromPeriod.source").Should().Be("PARENT");
        Text("asset.renewalInstruction.belowFromPeriod.belowFromPeriod.code").Should().Be("PAY_AUTO");
        Text("asset.renewalInstruction.belowFromPeriod.belowFromPeriod.source").Should().Be("FAMILY");
        read.Facts.TryGet("asset.renewalInstruction.belowFromPeriod.belowFromPeriod.fromPeriod", out var from).Should().BeTrue();
        from!.Integer.Should().Be(2);
        read.Facts.TryGet("asset.renewalInstruction.belowFromPeriod.serviceStartDate", out _).Should().BeTrue("a held null: every level carries the member");
        Text("asset.renewalInstruction.endedBy").Should().Be("PARENT");
    }

    // =====================================================================================
    // Task 064h (contract 1.5.0): renewalScope { code, source }, from the one helper W3 and W5 use
    // =====================================================================================

    private const long EngineManaged = IpFactCodes.RenewalScopeEngineManaged, MonitorOnly = IpFactCodes.RenewalScopeMonitorOnly, Off = IpFactCodes.RenewalScopeOff;

    public static TheoryData<string> ScopeCases => new(Shared.Ip.IpRenewalScopeCases.All.Select(c => c.Id));

    /// <summary>The shared cases (<c>tests/fixtures/ip-renewal-scope/cases.json</c>), which the rules engine reads too.</summary>
    [Theory]
    [MemberData(nameof(ScopeCases))]
    public void RenewalScope_IsTheSharedCasesAnswer(string id)
    {
        var c = Shared.Ip.IpRenewalScopeCases.All.Single(x => x.Id == id);
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", rightScope: c.StoredRight, familyScope: c.StoredFamily);

        (At(doc, "renewalScope.code"), At(doc, "renewalScope.source")).Should().Be((c.Code, c.Source));
        doc["renewalScope"]!.AsObject().Select(p => p.Key).Should().Equal("code", "source");
    }

    [Fact]
    public void TheSharedScopeCases_HoldAnUnknownValueThatDecides_AndOneThatDoesNot()
    {
        var cases = Shared.Ip.IpRenewalScopeCases.All;

        cases.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        cases.Where(c => c.Code == "UNKNOWN").Select(c => c.Source).Distinct().Should().BeEquivalentTo("RIGHT", "FAMILY");
        cases.Should().Contain(c => c.Family == "UNKNOWN" && c.Code != "UNKNOWN");
    }

    [Fact]
    public void RenewalScope_IsTheValueW3AndW5Resolve_ForEveryInput()
    {
        foreach (long? right in new long?[] { null, EngineManaged, MonitorOnly, Off, 9 })
        {
            foreach (long? family in new long?[] { null, EngineManaged, MonitorOnly, Off, 9 })
            {
                var doc = Fixtures.Build("patent-family.json", "pat-ep-up", rightScope: right, familyScope: family);

                At(doc, "renewalScope.code").Should().Be(IpFactCodes.RenewalScopeCode(IpFactCodes.ResolveRenewalScope(right, family)), $"{right}/{family}");
                IpRenewalPeriodRules.ScopeProblem(right, family).Should().Be(At(doc, "renewalScope.code") switch
                {
                    "OFF" => "ip_renewal.scope_off",
                    "UNKNOWN" => "ip_renewal.scope_unknown",
                    _ => null,
                }, "W3 and W5 refuse exactly what the document names");
            }
        }
    }

    // =====================================================================================
    // uac-r2 pass 1 F1 (task 063): a paid block counts as paid through its last period, so planning continues
    // =====================================================================================

    [Fact]
    public void Renewal_APaidBlock_IsPaidThroughItsLastPeriod_TheSameCountAsRecorded()
    {
        // A block paid for periods 3 to 5 (covered 3). Before the fix lastPaidPeriod was 3 (the block's first term) while
        // lastRecordedPeriod was 5, which the planner reads as an abandon (paid < recorded) and stops the series.
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [(1, IpFactCodes.OutcomePaid, null), (3, IpFactCodes.OutcomePaid, 3)]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(5);
        doc["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(5, "a paid block is paid through every period it covers");

        var parent = Fixtures.Build("patent-family.json", "pat-ep-up", parentCoveredRenewals: [(3, IpFactCodes.OutcomePaidOtherChannel, 3)]);
        parent["parent"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(5, "parameter 14a reads the parent's last paid period the same way");
    }

    [Fact]
    public void Planner_AfterAPaidBlock_PlansTheNextPeriod()
    {
        // The real engine (Evaluator, CyclePlanner) over the committed release, reading the document this read model builds. A US utility
        // patent's maintenance fees 1 and 2 paid as one block: the next fee is the third. Before the fix: nothing (read as an abandon).
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns", coveredRenewals: [(1, IpFactCodes.OutcomePaid, 2)]);
        Granted(doc, "2015-03-10");

        var renewal = PlannedRenewal(doc).Should().ContainSingle("the series continues after a paid block").Subject;
        renewal.PeriodNumber.Should().Be(3);
    }

    [Fact]
    public void Planner_AfterAPaidBlockAtTheParent_PlansTheNextPeriodOfTheChild()
    {
        // Parameter 14a: a US reissue counts the fees paid on the original patent (its procedural parent). The parent paid fees 1 and 2
        // as one block; the reissue's next fee is the third. Before the fix the parent's last paid period was 1, so fee 2 was planned again.
        var doc = Fixtures.Build("patent-family.json", "pat-us-con", parentCoveredRenewals: [(1, IpFactCodes.OutcomePaid, 2)]);
        Granted(doc, "2015-03-10");
        doc["filingType"]!["code"] = "US-PAT-RE";
        doc["parent"]!["dates"]!["grant"] = "2015-03-10";

        var renewal = PlannedRenewal(doc).Should().ContainSingle().Subject;
        renewal.PeriodNumber.Should().Be(3);
    }

    // =====================================================================================
    // uac-r2 pass 1 F2 (ruling 2b): the facts and W3 judge the renewal history with ONE helper (IpRenewalHistory)
    // =====================================================================================

    private static readonly Guid Person = Guid.Parse("a0630000-0000-4000-8000-0000000000d1");

    [Fact]
    public void History_ARowAPersonCreated_IsIgnoredByTheFactsAndByW3()
    {
        // (b) A person creates renewal rows at period 15 natively (one open, one marked paid). Neither is engine evidence.
        var right = Fixtures.Stable("pat-ep-up");
        var personOpen = new IpFactRenewal(right, 15, null, null) { Id = Guid.NewGuid(), CreatedBy = Person };
        var personPaid = new IpFactRenewal(right, 15, IpFactCodes.OutcomePaid, null) { Id = Guid.NewGuid(), CreatedBy = Person };

        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [(3, IpFactCodes.OutcomePaid, null)], extraRenewals: [personOpen, personPaid]);

        doc["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(3, "the person's paid row at 15 is not history");
        doc["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(3);
        doc["renewal"]!["openPeriodNumber"].Should().BeNull("the person's open row at 15 is not an open period");
        Fixtures.Build("patent-family.json", "pat-ep-up", extraRenewals: [personOpen, personPaid])["renewal"]
            .Should().BeNull("a right whose only rows a person created has no renewal history");

        // W3 judges the same rows the same way: period 4 is written, neither refused as recorded (15) nor as another open period (15).
        IpRenewalRow Row(IpFactRenewal r) => new()
        {
            Id = r.Id,
            CreatedBy = r.CreatedBy,
            ModifiedBy = r.CreatedBy,
            RightId = right,
            PeriodNumber = r.PeriodNumber,
            Outcome = r.Outcome,
        };
        var paid3 = new IpRenewalRow
        {
            Id = IpRenewalRowId.RowIdOf(right, null, 3),
            CreatedBy = Fixtures.AppIdentity,
            ModifiedBy = Fixtures.AppIdentity,
            RightId = right,
            PeriodNumber = 3,
            Outcome = IpFactCodes.OutcomePaid,
        };
        IpRenewalSamples.Decide(IpRenewalSamples.Period(4, right: right), Fixtures.AppIdentity, null, [paid3, Row(personOpen), Row(personPaid)])
            .Should().Be(new IpRenewalDecision(IpRenewalDecisionKind.Create, IpRenewalPeriodRules.WrittenCode));
    }

    public static TheoryData<string> UnreadableRows => new() { "period number", "id", "right", "another application", "on behalf of" };

    /// <summary>One row that cannot be placed, at <paramref name="right"/> or moved off it.</summary>
    private static IpFactRenewal UnreadableRow(string kind, Guid right)
    {
        var intact = Fixtures.AppRow(new IpFactRenewal(right, 4, null, null));
        return kind switch
        {
            "period number" => intact with { PeriodNumber = 9 },
            "id" => intact with { Id = Guid.NewGuid() },
            "right" => intact with { RightId = Guid.NewGuid() },
            "another application" => intact with { CreatedBy = IpRenewalSamples.OtherApplication },
            "on behalf of" => intact with { CreatedOnBehalfBy = Person },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    [Theory]
    [MemberData(nameof(UnreadableRows))]
    public void History_ThatCannotBeRead_LeavesRenewalOut_AndNamesIt_AndNothingElse(string kind)
    {
        var paid3 = (3, (long?)IpFactCodes.OutcomePaid, (int?)null);

        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [paid3], extraRenewals: [UnreadableRow(kind, Fixtures.Stable("pat-ep-up"))]);

        doc.ContainsKey("renewal").Should().BeFalse("absent, never null: null says no row counts");
        Unavailable(doc).Should().Equal("renewal");
        doc["linksPending"]!.GetValue<bool>().Should().BeFalse("the links are there");
        doc["parent"]!.AsObject().Should().ContainKeys("lastPaidPeriod", "lastPaidOn");
        var readable = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [paid3]);
        readable["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(3, "the control");
        readable.Remove("renewal");
        doc.Remove("unavailableFacts");
        JsonNode.DeepEquals(doc, readable).Should().BeTrue("every other fact is the same");
    }

    [Theory]
    [MemberData(nameof(UnreadableRows))]
    public void History_OfTheParentThatCannotBeRead_LeavesItsTwoFactsOut_AndNamesThem_AndTheRestOfTheParentStays(string kind)
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [(3, IpFactCodes.OutcomePaid, null)],
            extraRenewals: [UnreadableRow(kind, ParentOf("pat-ep-up"))]);

        Unavailable(doc).Should().Equal("parent.lastPaidPeriod", "parent.lastPaidOn");
        doc["parent"]!.AsObject().Should().NotContainKeys("lastPaidPeriod", "lastPaidOn");
        doc["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(3, "the right's own history can be read");
        var readable = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [(3, IpFactCodes.OutcomePaid, null)]);
        readable["parent"]!.AsObject().Remove("lastPaidPeriod");
        readable["parent"]!.AsObject().Remove("lastPaidOn");
        JsonNode.DeepEquals(doc["parent"], readable["parent"]).Should().BeTrue("the other facts of the parent stay");
    }

    [Fact]
    public void History_ThatCannotBeRead_AndLinksPending_AreBothNamed_InTheContractsOrder()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-ep-up", linksPending: true,
            extraRenewals: [UnreadableRow("id", Fixtures.Stable("pat-ep-up")), UnreadableRow("id", ParentOf("pat-ep-up"))]);

        doc["linksPending"]!.GetValue<bool>().Should().BeTrue();
        Unavailable(doc).Should().Equal("links", "dates.earliestPriority", "renewal", "parent.lastPaidPeriod", "parent.lastPaidOn");
        doc.ContainsKey("renewal").Should().BeFalse();
        doc["links"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public void History_WithNoRow_OrADesignItemsAlone_IsNull_AndNothingIsUnavailable()
    {
        var right = Fixtures.Stable("pat-ep-up");
        var item = Guid.NewGuid();
        var ofADesignItem = new IpFactRenewal(right, 7, IpFactCodes.OutcomePaid, null)
        {
            Id = IpRenewalRowId.RowIdOf(right, item, 7),
            DesignItemId = item,
            CreatedBy = Fixtures.AppIdentity,
        };

        foreach (IpFactRenewal[] rows in new IpFactRenewal[][] { [], [ofADesignItem] })
        {
            var doc = Fixtures.Build("patent-family.json", "pat-ep-up", extraRenewals: rows);
            doc.ContainsKey("renewal").Should().BeTrue();
            doc["renewal"].Should().BeNull();
            doc.ContainsKey("unavailableFacts").Should().BeFalse();
        }

        var withPaid = Fixtures.Build("patent-family.json", "pat-ep-up", coveredRenewals: [(3, IpFactCodes.OutcomePaid, null)], extraRenewals: [ofADesignItem]);
        withPaid["renewal"]!["lastPaidPeriod"]!.GetValue<int>().Should().Be(3, "a design item's row changes no fact of the right as a whole");
        withPaid["renewal"]!["lastRecordedPeriod"]!.GetValue<int>().Should().Be(3);
    }

    // =====================================================================================
    // 1.7.0 with the engine's own planner
    // =====================================================================================

    [Fact]
    public void Planner_WhenTheRenewalHistoryCannotBeRead_PlansNoRenewal_AndSaysTheFactsAreMissing_WhileNullPlansTheCurrentPeriod()
    {
        JsonObject Granted2015(params IpFactRenewal[] rows)
        {
            var doc = Fixtures.Build("patent-family.json", "pat-us-ns", extraRenewals: rows);
            Granted(doc, "2015-03-10");
            return doc;
        }

        var none = Granted2015();
        none.ContainsKey("renewal").Should().BeTrue();
        none["renewal"].Should().BeNull();
        PlannedRenewal(none).Should().ContainSingle("no renewal row: the current period is planned");

        var unreadable = PlanOf(Granted2015(UnreadableRow("period number", Fixtures.Stable("pat-us-ns"))));
        unreadable.Intents.OfType<Spaarke.Rules.Plans.RaiseRenewalIntent>().Should().BeEmpty("nothing is planned from a history that cannot be read");
        unreadable.Diagnostics.Should().NotBeEmpty();
        System.Text.Json.JsonSerializer.Serialize(unreadable.Diagnostics).Should().Contain("asset.renewal");
    }

    private static Guid ParentOf(string key) => Guid.Parse(Fixtures.Build("patent-family.json", key)["parent"]!["rightId"]!.GetValue<string>());

    private static IEnumerable<string> Unavailable(JsonObject doc) => doc["unavailableFacts"]!.AsArray().Select(f => f!.GetValue<string>());

    /// <summary>The document of a granted right (the maintenance-fee series starts at a granted stage).</summary>
    private static void Granted(JsonObject doc, string grant)
    {
        doc["status"]!["stageCode"] = "GRANTED";
        doc["status"]!["lifecycle"] = "IN_FORCE";
        doc["dates"]!["grant"] = grant;
    }

    /// <summary>The renewal periods the committed release plans for <paramref name="doc"/> when a maintenance fee is recorded as paid.</summary>
    private static List<Spaarke.Rules.Plans.RaiseRenewalIntent> PlannedRenewal(JsonObject doc)
    {
        var plan = PlanOf(doc);
        plan.Diagnostics.Should().BeEmpty();
        return plan.Intents.OfType<Spaarke.Rules.Plans.RaiseRenewalIntent>().ToList();
    }

    private static Spaarke.Rules.Plans.OutcomePlan PlanOf(JsonObject doc)
    {
        var release = Spaarke.Rules.Bundles.ReleaseBundleReader.Read(
            Sprk.Bff.Api.Tests.Services.Rules.Store.RulesReleaseFiles.CanonicalBundle).Content!;
        var facts = Sprk.Bff.Api.Services.Rules.Facts.IpFactMapper.Map(
            IpFactReadModel.ToElement(doc), AsOf, "action-063", Sprk.Bff.Api.Services.Rules.Facts.FactSource.Ip);
        return Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction
            {
                ActionId = "action-063",
                TypeCode = "US.PAT.MAINT.FEE.PAID",
                BaseDate = new LocalDate(2022, 9, 1),
                Facts = FactSnapshot.Empty,
            },
            Facts = facts.Facts,
            Rules = release.Rules,
            Calendars = release.Calendars,
            Parameters = release.Parameters,
            Catalog = release.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = release.ReleaseId },
            AsOf = new LocalDate(2026, 12, 13),
            CalendarKnownAt = AsOf,
        });
    }

    // =====================================================================================
    // Parties
    // =====================================================================================

    [Fact]
    public void CurrentOwnership_IsTheEffectiveRows_ARightsOwnRowsOfARoleOverrideTheFamilys_AndEndedRowsAreLeftOut()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns", extraOwners:
        [
            // The right's own APPLICANT row overrides the family's applicant row; an ended OWNER row of the family is not current.
            (IsRight: true, Role: 100000000L, Org: "own-org", From: "2026-07-15", To: (string?)null),
            (IsRight: false, Role: 100000001L, Org: "old-owner", From: "2020-01-01", To: "2025-12-31"),
        ]);

        var rows = doc["parties"]!["currentOwnership"]!.AsArray().Select(o => o!.AsObject()).ToList();
        rows.Should().ContainSingle("the family's applicant row is overridden and its owner row ended");
        rows[0]["role"]!.GetValue<string>().Should().Be("APPLICANT");
        rows[0]["partyKind"]!.GetValue<string>().Should().Be("ORGANIZATION");
        rows[0]["partyId"]!.GetValue<string>().Should().Be(Fixtures.Stable("own-org").ToString("D"));
        rows[0]["inherited"]!.GetValue<bool>().Should().BeFalse();
        rows[0]["fromDate"]!.GetValue<string>().Should().Be("2026-07-15");
    }

    [Fact]
    public void CurrentOwnership_WithNoRightRows_IsTheFamilysRows_MarkedInherited()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns");

        var row = doc["parties"]!["currentOwnership"]!.AsArray().Single()!.AsObject();
        row["role"]!.GetValue<string>().Should().Be("APPLICANT");
        row["inherited"]!.GetValue<bool>().Should().BeTrue();
        row["share"]!.GetValue<decimal>().Should().Be(100m, "the stored percentage, as the column holds it");
        doc["parties"]!["annuityProviderId"].Should().BeNull();
    }

    // =====================================================================================
    // Links pending (task 037b run row): must fire, must not fire
    // =====================================================================================

    [Fact]
    public void LinksPending_WhenTheCreatingRunHasNotCompletedItsLinks_SaysSo_WithUnavailableFacts_AndNoLinksOrPriority()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns", linksPending: true, filings: [("pat-us-ns", "2025-01-10")]);

        doc["linksPending"]!.GetValue<bool>().Should().BeTrue();
        doc["unavailableFacts"]!.AsArray().Select(f => f!.GetValue<string>()).Should().Equal("links", "dates.earliestPriority");
        doc["links"]!.AsArray().Should().BeEmpty("a half-written link set never reads as the right's links");
        At(doc, "dates.earliestPriority").Should().BeNull("a missing link is unknown, not 'no priority claim'");
        At(doc, "dates.filing").Should().Be("2025-01-10", "facts the pending links do not anchor stay available");
    }

    [Fact]
    public void LinksPending_WhenTheRunIsCompleteOrThereIsNoRun_IsFalse_WithTheLinksAndPriorityPresent()
    {
        var doc = Fixtures.Build("patent-family.json", "pat-us-ns", linksPending: false);

        doc["linksPending"]!.GetValue<bool>().Should().BeFalse();
        doc.ContainsKey("unavailableFacts").Should().BeFalse("nothing is unavailable");
        doc["links"]!.AsArray().Should().NotBeEmpty();
        At(doc, "dates.earliestPriority").Should().Be("2024-01-15");
    }

    private static string? At(JsonNode doc, string dotted)
    {
        JsonNode? node = doc;
        foreach (var part in dotted.Split('.'))
        {
            node = node?[part];
            if (node is null)
                return null;
        }

        return node.GetValueKind() == JsonValueKind.Null ? null : node.ToString();
    }

    /// <summary>
    /// The one adapter from <c>tests/fixtures/ip-module</c> (string keys, fixture-local codes) to the read model's rows: keys become stable GUIDs
    /// and the fixture's route, kind, subtype and stage names become the stored choice values the production reader would read.
    /// </summary>
    private static class Fixtures
    {
        private static readonly string[] Routes =
            ["NATIONAL", "PCT_INTL", "PCT_NATIONAL_PHASE", "REGIONAL", "REGIONAL_PCT_PHASE", "UNITARY", "VALIDATION", "MADRID_IR", "MADRID_DESIGNATION",
                "HAGUE_IR", "HAGUE_DESIGNATION", "EU_WIDE"];

        private static readonly string[] Kinds =
            ["ORIGINAL", "PROVISIONAL", "CONTINUATION", "CIP", "DIVISIONAL", "REISSUE", "TRANSFORMATION", "CONVERSION", "RE_REGISTRATION", "BRANCH_OFF"];

        private static readonly string[] Subtypes = ["UTILITY", "PLANT", "DESIGN_PATENT", "UTILITY_MODEL", "SPC"];

        // Design 5.5.4: filing type code -> (route, kind, subtype). Fixture files hold the codes, never these hidden classifications.
        private static readonly Dictionary<string, (string Route, string Kind, string? Subtype)> FilingTypes = new()
        {
            ["US-PAT-PROV"] = ("NATIONAL", "PROVISIONAL", "UTILITY"),
            ["WO-PAT-PCT"] = ("PCT_INTL", "ORIGINAL", "UTILITY"),
            ["US-PAT-NS"] = ("PCT_NATIONAL_PHASE", "ORIGINAL", "UTILITY"),
            ["US-PAT-CON"] = ("NATIONAL", "CONTINUATION", "UTILITY"),
            ["EP-PAT-EPCT"] = ("REGIONAL_PCT_PHASE", "ORIGINAL", "UTILITY"),
            ["EP-PAT-UP"] = ("UNITARY", "ORIGINAL", "UTILITY"),
            ["XX-PAT-VAL"] = ("VALIDATION", "ORIGINAL", "UTILITY"),
            ["XX-PAT-NP"] = ("PCT_NATIONAL_PHASE", "ORIGINAL", "UTILITY"),
            ["XX-PAT-DIV"] = ("NATIONAL", "DIVISIONAL", "UTILITY"),
            ["US-TM-APP"] = ("NATIONAL", "ORIGINAL", null),
            ["WO-TM-IR"] = ("MADRID_IR", "ORIGINAL", null),
            ["XX-TM-MD"] = ("MADRID_DESIGNATION", "ORIGINAL", null),
            ["XX-TM-TRANS"] = ("NATIONAL", "TRANSFORMATION", null),
            ["EM-DES-RCD"] = ("EU_WIDE", "ORIGINAL", null),
            ["WO-DES-IR"] = ("HAGUE_IR", "ORIGINAL", null),
            ["XX-DES-HD"] = ("HAGUE_DESIGNATION", "ORIGINAL", null),
            ["XX-UM-APP"] = ("NATIONAL", "ORIGINAL", "UTILITY_MODEL"),
        };

        private static readonly string[] IpTypes = ["patent", "utilityModel", "design", "trademark", "spc"];

        internal static Guid Stable(string key) => new(MD5.HashData(Encoding.UTF8.GetBytes(key)));

        /// <summary>The document of right <paramref name="key"/> in <paramref name="file"/>, with the optional column and row overrides.</summary>
        internal static JsonObject Build(
            string file, string key, string? nationalPhaseEntry = null, string? allowance = null, bool linksPending = false,
            (int Period, long? Outcome, string? PaidOn)[]? renewals = null, (int Period, long? Outcome, string? PaidOn)[]? parentRenewals = null,
            (long Instruction, int? FromPeriod, string ServiceStart)? rightInstruction = null, long? parentInstruction = null,
            long? familyInstruction = null,
            (bool IsRight, long Role, string Org, string From, string? To)[]? extraOwners = null,
            (int Period, long? Outcome, int? Covered)[]? coveredRenewals = null,
            (int Period, long? Outcome, int? Covered)[]? parentCoveredRenewals = null, IEnumerable<IpFactRenewal>? extraRenewals = null,
            long? rightScope = null, long? familyScope = null, int? parentInstructionFrom = null, int? familyInstructionFrom = null,
            IpLastingReinstatement? reinstatement = null, (string Key, string? Filed)[]? filings = null, (string From, string To)[]? claims = null,
            bool asApplication = true)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(FindFixtureDirectory(), file)));
            var root = json.RootElement;
            var rightsJson = root.GetProperty("rights").EnumerateArray().ToList();
            var byKey = rightsJson.ToDictionary(r => r.GetProperty("key").GetString()!);
            var subjectJson = byKey[key];
            var parentKey = Str(subjectJson, "parent");

            var rights = rightsJson.Select(r => RightOf(r, byKey, root)).ToDictionary(r => r.Id);
            foreach (var (of, filed) in filings ?? [])
                rights[Stable(of)] = rights[Stable(of)] with { FilingDate = filed is null ? null : DateOnly.Parse(filed) };
            var subjectId = Stable(key);
            var subject = rights[subjectId] with
            {
                NationalPhaseEntryDate = nationalPhaseEntry is null ? null : DateOnly.Parse(nationalPhaseEntry),
                AllowanceDate = allowance is null ? null : DateOnly.Parse(allowance),
                RenewalInstruction = rightInstruction?.Instruction,
                RenewalInstructionFromPeriod = rightInstruction?.FromPeriod,
                RenewalServiceStartDate = rightInstruction is null ? null : DateOnly.Parse(rightInstruction.Value.ServiceStart),
                RenewalScope = rightScope,
            };
            rights[subjectId] = subject;
            if (parentKey is not null && parentInstruction is not null)
                rights[Stable(parentKey)] = rights[Stable(parentKey)] with { RenewalInstruction = parentInstruction, RenewalInstructionFromPeriod = parentInstructionFrom };

            var familyKey = Str(subjectJson, "family")!;
            var familyJson = root.GetProperty("families").EnumerateArray().Single(f => f.GetProperty("key").GetString() == familyKey);
            var firstFiling = Str(familyJson, "firstFiling");
            var family = new IpFactFamily(
                Stable(familyKey), IpTypeValue(Str(familyJson, "type")!), firstFiling is null ? null : Stable(firstFiling),
                Str(familyJson, "earliestPriorityDate") is { } d ? DateOnly.Parse(d) : null, Stable("client:" + familyKey), familyInstruction, familyInstructionFrom, null, familyScope);

            var links = root.GetProperty("links").EnumerateArray().Select(LinkOf)
                .Concat((claims ?? []).Select(c => new IpFactLink(Stable(c.From + c.To), Stable(c.From), Stable(c.To), Stable("linktype:PRIORITY"), true, null, null, null)))
                .ToList();
            var owners = OwnershipOf(root, familyKey, extraOwners);

            var renewalRows = RenewalsOf(subjectId, renewals).Concat(parentKey is null ? [] : RenewalsOf(Stable(parentKey), parentRenewals))
                .Concat((coveredRenewals ?? []).Select(r => AppRow(new IpFactRenewal(subjectId, r.Period, r.Outcome, null, r.Covered))))
                .Concat(parentKey is null ? [] : (parentCoveredRenewals ?? []).Select(r => AppRow(new IpFactRenewal(Stable(parentKey), r.Period, r.Outcome, null, r.Covered))))
                .Concat(extraRenewals ?? [])
                .ToList();

            var reinstatements = new Dictionary<Guid, IpLastingReinstatement> { [subjectId] = reinstatement ?? new IpLastingReinstatement.None() };
            if (parentKey is not null)
                reinstatements[Stable(parentKey)] = new IpLastingReinstatement.None();

            var world = new IpFactWorld
            {
                Subject = subject,
                ReadAsApplication = asApplication,
                Rights = rights,
                Children = rights.Values.Where(r => r.ParentId == subjectId).ToList(),
                Families = new Dictionary<Guid, IpFactFamily> { [family.Id] = family },
                FilingTypes = rights.Values.Select(r => r.FilingTypeId).OfType<Guid>().Distinct().ToDictionary(id => id, id => FilingTypeOf(id, rightsJson)),
                Offices = rightsJson.Select(r => Str(r, "office")!).Concat(links.Where(l => l.OutsideOfficeId is not null).Select(_ => "GB")).Distinct()
                    .ToDictionary(o => Stable("office:" + o), OfficeOf),
                Stages = new[] { "Filed", "Granted", "Closed" }.ToDictionary(s => Stable("stage:" + s), StageOf),
                ClosedReasons = rightsJson.Select(r => Str(r, "closedReason")).OfType<string>().Distinct().ToDictionary(c => Stable("closed:" + c), ClosedReasonOf),
                LinkTypes = new[] { "PRIORITY", "US_PROVISIONAL_BENEFIT", "TERMINAL_DISCLAIMER", "MADRID_BASIC", "TM_TRANSFORM_SOURCE", "FILED_TOGETHER", "SENIORITY" }
                    .ToDictionary(c => Stable("linktype:" + c), LinkTypeOf),
                Links = links.Where(l => l.FromRightId == subjectId || l.ToRightId == subjectId || (parentKey is not null && l.FromRightId == Stable(parentKey))).ToList(),
                Classes = ClassesOf(root, key),
                DesignItems = DesignItemsOf(root, key),
                RenewalHistories = reinstatements
                    .ToDictionary(r => r.Key, r => IpRenewalSamples.Judge(renewalRows, r.Key, AppIdentity, r.Value.SkippedThroughPeriod)),
                Reinstatements = reinstatements,
                FamilyOwnership = owners.Where(o => o.RightId is null).ToList(),
                RightOwnership = owners.Where(o => o.RightId == subjectId).ToList(),
                LinksPending = linksPending,
            };
            return IpFactReadModel.Build(world, AsOf);
        }

        private static IpFactRight RightOf(JsonElement r, Dictionary<string, JsonElement> byKey, JsonElement root)
        {
            var key = Str(r, "key")!;
            var facts = r.GetProperty("facts");
            var filingTypeCode = Str(r, "filingType")!;
            var route = FilingTypes[filingTypeCode].Route;
            var app = r.TryGetProperty("applicationNumber", out var a) && a.ValueKind == JsonValueKind.Object ? a.GetProperty("normalised").GetString() : null;
            var intl = r.TryGetProperty("internationalNumber", out var i) && i.ValueKind == JsonValueKind.Object ? i.GetProperty("normalised").GetString() : null;
            var stage = Str(r, "stage")!;
            var closedReason = Str(r, "closedReason");
            return new IpFactRight
            {
                Id = Stable(key),
                FamilyId = Stable(Str(r, "family")!),
                ParentId = Str(r, "parent") is { } p ? Stable(p) : null,
                FilingTypeId = Stable("ft:" + filingTypeCode),
                OfficeId = Stable("office:" + Str(r, "office")),
                StageId = Stable("stage:" + stage),
                ClosedReasonId = closedReason is null ? null : Stable("closed:" + closedReason),
                Lifecycle = Str(r, "expectedLifecycle") switch { "Planned" => 659490000, "Pending" => 659490001, "In force" => 659490002, _ => 659490003 },
                FilingDate = DateOnly.Parse(Str(r, "filingDate")!),
                DesignationDate = route is "MADRID_DESIGNATION" or "HAGUE_DESIGNATION" ? DateOnly.Parse(Str(r, "filingDate")!) : null,
                EntitySize = facts.TryGetProperty("entitySize", out var es) ? es.GetString() switch { "large" => 100000000, "small" => 100000001, _ => 100000002 } : null,
                MarkForm = facts.TryGetProperty("markForm", out var mf) && mf.GetString() == "word" ? 100000000 : null,
                KindOfMark = facts.TryGetProperty("kindOfMark", out var km) && km.GetString() == "individual" ? 100000000 : null,
                ApplicationNumberNorm = app,
                InternationalNumberNorm = intl,
                IdentityNumberNorm = app ?? intl,
                IdentityDiscriminator = "BASE",
            };
        }

        private static IpFactFilingType FilingTypeOf(Guid id, List<JsonElement> rights)
        {
            var code = rights.Select(r => Str(r, "filingType")!).Distinct().Single(c => Stable("ft:" + c) == id);
            var (route, kind, subtype) = FilingTypes[code];
            var ipType = rights.First(r => Str(r, "filingType") == code).GetProperty("ipType").GetString()!;
            return new IpFactFilingType(id, code, 659490000 + Array.IndexOf(Routes, route), 659490000 + Array.IndexOf(Kinds, kind),
                subtype is null ? null : 659490000 + Array.IndexOf(Subtypes, subtype), IpTypeValue(ipType), "ip-ref-fixture.1");
        }

        private static long IpTypeValue(string ipType) => 659490000 + Array.IndexOf(IpTypes, ipType);

        private static IpFactOffice OfficeOf(string st3) => new(
            Stable("office:" + st3), st3, st3 == "WO" ? 100000002 : st3 is "EP" or "EM" ? 100000001 : 100000000,
            st3 == "US" ? ["PCT", "PARIS"] : [], false, null, false);

        private static IpFactStage StageOf(string stage) => stage switch
        {
            "Filed" => new IpFactStage(Stable("stage:Filed"), "FILED", 659490001, 659490000, "ip-ref-fixture.1"),
            "Granted" => new IpFactStage(Stable("stage:Granted"), "GRANTED", 659490002, 659490000, "ip-ref-fixture.1"),
            _ => new IpFactStage(Stable("stage:Closed"), "CLOSED", 659490003, 659490001, "ip-ref-fixture.1"),
        };

        private static IpFactClosedReason ClosedReasonOf(string code) => new(
            Stable("closed:" + code), code, code is "NON_PROVISIONAL_FILED" or "NATIONAL_PHASE_FILED" or "PCT_FILED" or "VALIDATIONS_FILED", 659490001, "ip-ref-fixture.1");

        private static IpFactLinkType LinkTypeOf(string code) => new(
            Stable("linktype:" + code), code, code == "TERMINAL_DISCLAIMER", code == "PRIORITY", false, false, "ip-ref-fixture.1");

        private static IpFactLink LinkOf(JsonElement l)
        {
            var outside = l.TryGetProperty("outside", out var o) && o.ValueKind == JsonValueKind.Object ? o : (JsonElement?)null;
            return new IpFactLink(
                Stable(Str(l, "key")!), Stable(Str(l, "from")!), Str(l, "to") is { } to ? Stable(to) : null, Stable("linktype:" + Str(l, "type")),
                l.GetProperty("claimed").GetBoolean(), outside is null ? null : Stable("office:" + Str(outside.Value, "office")),
                outside?.GetProperty("number").GetProperty("normalised").GetString(), outside is null ? null : DateOnly.Parse(Str(outside.Value, "date")!));
        }

        private static List<IpFactClass> ClassesOf(JsonElement root, string rightKey) =>
            !root.TryGetProperty("classes", out var classes) ? [] : classes.EnumerateArray().Where(c => Str(c, "right") == rightKey).Select(c => new IpFactClass(
                Stable(Str(c, "key")!), c.GetProperty("niceClass").GetInt32(), Str(c, "niceEdition"),
                Str(c, "filingBasis") switch { "1(a)" => 100000000, "1(b)" => 100000001, "44(d)" => 100000002, "44(e)" => 100000003, "66(a)" => 100000004, _ => null },
                100000000, c.TryGetProperty("firstUseDate", out var fu) && fu.ValueKind == JsonValueKind.String ? DateOnly.Parse(fu.GetString()!) : null,
                c.TryGetProperty("firstUseInCommerceDate", out var fc) && fc.ValueKind == JsonValueKind.String ? DateOnly.Parse(fc.GetString()!) : null)).ToList();

        private static List<IpFactDesignItem> DesignItemsOf(JsonElement root, string rightKey) =>
            !root.TryGetProperty("designItems", out var items) ? [] : items.EnumerateArray().Where(d => Str(d, "right") == rightKey).Select(d => new IpFactDesignItem(
                Stable(Str(d, "key")!), d.GetProperty("designNumber").GetInt32(), Str(d, "locarnoClass"), 100000000)).ToList();

        private static List<IpFactRenewal> RenewalsOf(Guid rightId, (int Period, long? Outcome, string? PaidOn)[]? rows) =>
            (rows ?? []).Select(r => AppRow(new IpFactRenewal(rightId, r.Period, r.Outcome, r.PaidOn is null ? null : DateOnly.Parse(r.PaidOn)))).ToList();

        /// <summary>The BFF's own identity in these documents: the creator of every fixture renewal row (task 063, uac-r2 pass 1 F2).</summary>
        internal static readonly Guid AppIdentity = Guid.Parse("a0630000-0000-4000-8000-0000000000ee");

        /// <summary>
        /// A row W3 wrote: the application created it, at the computed id of its right and period.
        /// </summary>
        internal static IpFactRenewal AppRow(IpFactRenewal row) =>
            row with { Id = IpRenewalRowId.RowIdOf(row.RightId!.Value, null, row.PeriodNumber!.Value), CreatedBy = AppIdentity };

        private static List<IpOwnership.OwnershipRow> OwnershipOf(
            JsonElement root, string familyKey, (bool IsRight, long Role, string Org, string From, string? To)[]? extra)
        {
            var rows = root.GetProperty("ownership").EnumerateArray().Where(o => Str(o, "target") == familyKey).Select(o => new IpOwnership.OwnershipRow(
                Stable(Str(o, "key")!), Stable("party:" + Str(o, "party")), null, Str(o, "role") == "owner" ? 100000001 : 100000000,
                o.GetProperty("share").GetDecimal(), DateOnly.Parse(Str(o, "from")!), Str(o, "to") is { } to ? DateOnly.Parse(to) : null, null,
                Stable(familyKey), null)).ToList();
            foreach (var e in extra ?? [])
            {
                rows.Add(new IpOwnership.OwnershipRow(
                    Stable("extra:" + e.Org), Stable(e.Org), null, e.Role, 100m, DateOnly.Parse(e.From), e.To is null ? null : DateOnly.Parse(e.To), null,
                    e.IsRight ? null : Stable(familyKey), e.IsRight ? Stable("pat-us-ns") : null));
            }

            return rows;
        }

        private static string? Str(JsonElement element, string property) =>
            element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static string FindFixtureDirectory()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, "tests", "fixtures", "ip-module");
                if (Directory.Exists(candidate))
                    return candidate;
            }

            throw new DirectoryNotFoundException("tests/fixtures/ip-module not found above " + AppContext.BaseDirectory);
        }
    }
}
