using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using Xunit;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// The one reader of an <c>IpRightFacts</c> document (IP fact contract 1.x; review wave 4a, R4a-4, R4a-2, R4a-7): naming, numbers, links,
/// the version gate, the nullable objects and the refusals. The BFF, the CLI and the evaluator tests all read through it.
/// </summary>
public sealed class IpFactDocumentTests
{
    private const string RightId = "5b1c2d3e-0000-4000-8000-000000000101";
    private const string FamilyId = "fa3c2d3e-0000-4000-8000-000000000201";

    private static IpFactDocument Read(string members, string version = "1.3.0")
    {
        using var document = JsonDocument.Parse($$"""
            { "contractVersion": "{{version}}", "asOf": "2026-12-08T09:00:00Z", "referenceRelease": "ip-ref-test.1",
              "rightId": "{{RightId}}", "family": { "id": "{{FamilyId}}" }{{(members.Length == 0 ? "" : ", " + members)}} }
            """);
        return IpFactDocument.Read(document.RootElement);
    }

    private static FactValue Fact(IpFactDocument read, string name)
    {
        Assert.True(read.Facts.TryGet(name, out var value), name + " is missing");
        return value;
    }

    [Fact(DisplayName = "Reader: envelope (version, right, family, reference release, asOf) is read; metadata and _ keys are not facts")]
    public void Envelope_IsReadAndNotFacts()
    {
        var read = Read("\"ipType\": \"PATENT\", \"_fixture\": { \"id\": \"x\" }");

        Assert.Equal("1.3.0", read.ContractVersion);
        Assert.Equal(Guid.Parse(RightId), read.RightId);
        Assert.Equal(Guid.Parse(FamilyId), read.FamilyId);
        Assert.Equal("ip-ref-test.1", read.ReferenceRelease);
        Assert.Equal(Instant.FromUtc(2026, 12, 8, 9, 0), read.AsOf);
        Assert.Equal(["asset.family.id", "asset.ipType"], read.Facts.Names);
    }

    [Fact(DisplayName = "Reader: dates, text, integers, booleans and code lists; a non-integer number is its JSON text; a list of objects is no fact")]
    public void Values_AreTyped()
    {
        var read = Read("""
            "dates": { "filing": "2024-01-02" }, "ipType": "PATENT", "claimsCount": 18, "share": 0.5,
            "office": { "oneClassPerApplication": true, "treaties": ["PCT", "PARIS"] }, "classes": [{ "x": 1 }]
            """);

        Assert.Equal(new LocalDate(2024, 1, 2), Fact(read, "asset.dates.filing").Date);
        Assert.Equal("PATENT", Fact(read, "asset.ipType").Text);
        Assert.Equal(18, Fact(read, "asset.claimsCount").Integer);
        Assert.Equal(FactKind.Text, Fact(read, "asset.share").Kind);
        Assert.Equal("0.5", Fact(read, "asset.share").Text);
        Assert.True(Fact(read, "asset.office.oneClassPerApplication").Boolean);
        Assert.Equal(["PCT", "PARIS"], Fact(read, "asset.office.treaties").Codes!);
        Assert.False(read.Facts.TryGet("asset.classes", out _));
    }

    [Fact(DisplayName = "Reader: links are OUTGOING only; PRIORITY and US_PROVISIONAL_BENEFIT need claimed: true; other types ignore claimed")]
    public void Links_FollowTheContractRule()
    {
        var read = Read("""
            "links": [
              { "direction": "OUTGOING", "linkTypeCode": "PRIORITY", "date": "2025-05-30", "claimed": true },
              { "direction": "OUTGOING", "linkTypeCode": "PRIORITY", "date": "2025-01-01", "claimed": false },
              { "direction": "OUTGOING", "linkTypeCode": "PRIORITY", "date": "2024-12-01" },
              { "direction": "OUTGOING", "linkTypeCode": "US_PROVISIONAL_BENEFIT", "date": "2024-11-01", "claimed": false },
              { "direction": "INCOMING", "linkTypeCode": "US_PROVISIONAL_BENEFIT", "date": "2026-11-01", "claimed": true },
              { "direction": "OUTGOING", "linkTypeCode": "TERMINAL_DISCLAIMER", "date": null, "claimed": true },
              { "direction": "OUTGOING", "linkTypeCode": "CONTINUATION_OF", "date": "2023-03-01", "claimed": false },
              { "direction": "OUTGOING", "date": "2022-01-01" },
              { "direction": "INCOMING", "linkTypeCode": "CONTINUATION_OF", "date": "2027-01-01" }
            ]
            """);

        Assert.Equal(
            [("PRIORITY", new LocalDate(2025, 5, 30)), ("TERMINAL_DISCLAIMER", (LocalDate?)null), ("CONTINUATION_OF", new LocalDate(2023, 3, 1))],
            read.Facts.Links.Select(l => (l.LinkTypeCode, l.Date)));
    }

    [Theory(DisplayName = "Reader: a null parent or renewal makes every contract child path null; the object itself is null too")]
    [InlineData("parent", "asset.parent.officeSt3Code")]
    [InlineData("parent", "asset.parent.dates.earliestPriority")]
    [InlineData("parent", "asset.parent.lastPaidOn")]
    [InlineData("renewal", "asset.renewal.lastRecordedPeriod")]
    [InlineData("renewal", "asset.renewal.openPeriodNumber")]
    [InlineData("renewal", "asset.renewal.lastNotPayablePeriod")]
    public void NullableObject_ChildrenAreNull(string member, string child)
    {
        var read = Read("\"" + member + "\": null");

        Assert.Equal(FactKind.Null, Fact(read, "asset." + member).Kind);
        Assert.Equal(FactKind.Null, Fact(read, child).Kind);
    }

    [Theory(DisplayName = "Reader (405ad): the last not payable period is read when the document gives it, whichever version of contract 1 it names; left out, it stays left out, and nothing is refused")]
    [InlineData("1.9.0")]
    [InlineData("1.10.0")]
    public void LastNotPayablePeriod_IsOptional(string version)
    {
        const string state = "\"lastRecordedPeriod\": 1, \"lastPaidPeriod\": 1, \"lastPaidOn\": null, \"openPeriodNumber\": null";

        Assert.Equal(2, Fact(Read("\"renewal\": { " + state + ", \"lastNotPayablePeriod\": 2 }", version), "asset.renewal.lastNotPayablePeriod").Integer);
        Assert.False(Read("\"renewal\": { " + state + " }", version).Facts.TryGet("asset.renewal.lastNotPayablePeriod", out _));
    }

    [Fact(DisplayName = "Reader (negative): a null parent adds no name the contract does not have, and another null object adds no children")]
    public void NullableObject_InventsNothing()
    {
        var read = Read("\"parent\": null, \"planning\": null");

        Assert.False(read.Facts.TryGet("asset.parent.officeCode", out _));
        Assert.Equal(["asset.family.id", "asset.planning"], read.Facts.Names.Where(n => !n.StartsWith("asset.parent", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "Reader: a present parent is read as given; asset.parent is not a fact and absent children stay missing")]
    public void PresentParent_IsReadAsGiven()
    {
        var read = Read("\"parent\": { \"officeSt3Code\": \"US\" }");

        Assert.Equal("US", Fact(read, "asset.parent.officeSt3Code").Text);
        Assert.False(read.Facts.TryGet("asset.parent", out _));
        Assert.False(read.Facts.TryGet("asset.parent.lastPaidPeriod", out _));
    }

    [Fact(DisplayName = "Reader: parentChain with a filingDate on every ancestor derives the earliest ancestor filing date (R4b-1)")]
    public void ParentChain_AllDated_DerivesTheEarliest()
    {
        // CON2 of CON1 of an original: the grandparent (not the immediate parent) is the earliest; the order of the chain does not matter.
        var read = Read("""
            "parent": { "officeSt3Code": "US", "dates": { "filing": "2025-09-01" } },
            "parentChain": [
              { "rightId": "r1", "filingTypeCode": "US-PAT-CON", "officeSt3Code": "US", "filingDate": "2025-09-01" },
              { "rightId": "r0", "filingTypeCode": "US-PAT-UTIL", "officeSt3Code": "US", "filingDate": "2025-03-01" },
              { "rightId": "rx", "filingTypeCode": "WO-PAT-PCT", "officeSt3Code": "WO", "filingDate": "2025-06-30" }
            ]
            """);

        var earliest = Fact(read, IpFactDocument.EarliestAncestorFilingDateFact);
        Assert.Equal("asset.parentChain.earliestFilingDate", IpFactDocument.EarliestAncestorFilingDateFact);
        Assert.Equal(FactKind.Date, earliest.Kind);
        Assert.Equal(new LocalDate(2025, 3, 1), earliest.Date);
    }

    [Fact(DisplayName = "Reader: the immediate parent's own filing date counts too, when the chain omits it (K-4c-2)")]
    public void ParentChain_ParentFilingDateEarlierThanTheChain_IsTheEarliest()
    {
        // The chain lists the grandparent only (2025-06-30); parent.dates.filing (2025-03-01) is earlier, so it is the earliest.
        var read = Read("""
            "parent": { "officeSt3Code": "US", "dates": { "filing": "2025-03-01" } },
            "parentChain": [ { "rightId": "rx", "filingTypeCode": "WO-PAT-PCT", "officeSt3Code": "WO", "filingDate": "2025-06-30" } ]
            """);

        Assert.Equal(new LocalDate(2025, 3, 1), Fact(read, IpFactDocument.EarliestAncestorFilingDateFact).Date);
    }

    [Theory(DisplayName = "Reader: a parent with no filing date (absent or null) leaves the chain to decide (K-4c-2)")]
    [InlineData("\"parent\": { \"officeSt3Code\": \"US\" }")]
    [InlineData("\"parent\": { \"officeSt3Code\": \"US\", \"dates\": { \"filing\": null } }")]
    [InlineData("\"parent\": { \"officeSt3Code\": \"US\", \"dates\": { \"filing\": \"2025-09-01\" } }")]
    public void ParentChain_ParentWithoutAnEarlierDate_ChainDecides(string parent)
    {
        var read = Read(parent + ", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" }, { \"filingDate\": \"2025-03-01\" } ]");

        Assert.Equal(new LocalDate(2025, 3, 1), Fact(read, IpFactDocument.EarliestAncestorFilingDateFact).Date);
    }

    [Theory(DisplayName = "Reader (negative): the parent's filing date never stands in for a missing or incomplete chain, and an unreadable one is null (K-4c-2)")]
    [InlineData("\"2020-01-01\"", "")]
    [InlineData("\"2020-01-01\"", ", \"parentChain\": []")]
    [InlineData("\"2020-01-01\"", ", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" }, { \"rightId\": \"r0\" } ]")]
    [InlineData("\"March 2025\"", ", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" } ]")]
    [InlineData("20250301", ", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" } ]")]
    public void ParentChain_ParentDateDoesNotRepairTheChain(string parentFiling, string chain)
    {
        var read = Read("\"parent\": { \"officeSt3Code\": \"US\", \"dates\": { \"filing\": " + parentFiling + " } }" + chain);

        Assert.Equal(FactKind.Null, Fact(read, IpFactDocument.EarliestAncestorFilingDateFact).Kind);
    }

    [Theory(DisplayName = "Reader: no parent (parent null) makes the earliest ancestor filing date null (R4b-1)")]
    [InlineData("\"parent\": null, \"parentChain\": []")]
    [InlineData("\"parent\": null")]
    [InlineData("\"parent\": null, \"parentChain\": null")]
    public void ParentChain_NoParent_IsNull(string members)
    {
        var read = Read(members);

        Assert.Equal(FactKind.Null, Fact(read, IpFactDocument.EarliestAncestorFilingDateFact).Kind);
    }

    [Theory(DisplayName = "Reader (negative): a parent with no chain, an empty chain or an ancestor without a filingDate is null, never a partial chain (R4b-1)")]
    [InlineData("")]
    [InlineData(", \"parentChain\": null")]
    [InlineData(", \"parentChain\": []")]
    [InlineData(", \"parentChain\": { \"filingDate\": \"2025-03-01\" }")]
    [InlineData(", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" }, { \"rightId\": \"r0\" } ]")]
    [InlineData(", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" }, { \"filingDate\": null } ]")]
    [InlineData(", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" }, { \"filingDate\": \"March 2025\" } ]")]
    [InlineData(", \"parentChain\": [ { \"filingDate\": \"2025-09-01\" }, \"r0\" ]")]
    public void ParentChain_IncompleteUnderAParent_IsNull(string chain)
    {
        var read = Read("\"parent\": { \"officeSt3Code\": \"US\", \"dates\": { \"filing\": \"2025-09-01\" } }" + chain);

        Assert.Equal(FactKind.Null, Fact(read, IpFactDocument.EarliestAncestorFilingDateFact).Kind);
    }

    [Fact(DisplayName = "Reader: a document with neither parent nor parentChain leaves the earliest ancestor filing date missing")]
    public void ParentChain_DocumentHoldsNeither_IsMissing()
    {
        var read = Read("\"ipType\": \"PATENT\"");

        Assert.False(read.Facts.TryGet(IpFactDocument.EarliestAncestorFilingDateFact, out _));
    }

    [Fact(DisplayName = "Reader (negative): a document key that collides with the derived ancestor fact throws naming the path")]
    public void ParentChain_DerivedFactCollision_Throws()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => Read("\"parent\": null, \"parentChain.earliestFilingDate\": \"2020-01-01\""));

        Assert.Contains("'asset.parentChain.earliestFilingDate'", thrown.Message, StringComparison.Ordinal);
    }

    // ── the first application (task 405ak) ───────────────────────────────────────────────────────────────────────────

    private const string EuropeanParent = "\"parent\": { \"officeSt3Code\": \"EP\", \"filingTypeCode\": \"EP-PAT-EPCT\", \"dates\": { \"filing\": \"2023-01-10\" } }";
    private const string EuropeanLink = "{ \"filingTypeCode\": \"EP-PAT-EPCT\", \"officeSt3Code\": \"EP\", \"filingDate\": \"2023-01-10\" }";
    private const string PctLink = "{ \"filingTypeCode\": \"WO-PAT-PCT\", \"officeSt3Code\": \"WO\", \"filingDate\": \"2021-06-15\" }";

    private static (string? Type, LocalDate? Date) FirstApplicationOf(string members)
    {
        var read = Read(members);
        var (type, date) = (Fact(read, IpFactDocument.FirstApplicationFilingTypeFact), Fact(read, IpFactDocument.FirstApplicationFilingDateFact));
        Assert.Equal(type.Kind == FactKind.Null, date.Kind == FactKind.Null); // together or not at all
        return (type.Text, date.Date);
    }

    [Theory(DisplayName = "Reader (405ak): the last entry of the chain is the first application, with its filing type and its own filing date, at one level, two and three")]
    [InlineData(EuropeanLink, "EP-PAT-EPCT", "2023-01-10")]
    [InlineData(EuropeanLink + "," + PctLink, "WO-PAT-PCT", "2021-06-15")]
    [InlineData("{ \"filingTypeCode\": \"EP-PAT-DIV\", \"filingDate\": \"2024-02-01\" }," + EuropeanLink + "," + PctLink, "WO-PAT-PCT", "2021-06-15")]
    [InlineData(EuropeanLink + ", { \"filingTypeCode\": \"WO-PAT-PCT\", \"filingDate\": \"2023-01-10\" }", "WO-PAT-PCT", "2023-01-10")]
    public void FirstApplication_IsTheLastOfTheChain(string chain, string type, string date)
    {
        Assert.Equal("asset.parentChain.firstApplication.filingTypeCode", IpFactDocument.FirstApplicationFilingTypeFact);
        Assert.Equal("asset.parentChain.firstApplication.filingDate", IpFactDocument.FirstApplicationFilingDateFact);
        Assert.Equal((type, (LocalDate?)LocalDatePattern.Iso.Parse(date).Value), FirstApplicationOf(EuropeanParent + ", \"parentChain\": [ " + chain + " ]"));
    }

    [Theory(DisplayName = "Reader (405ak, negative): no first application from a chain that is absent, empty, no list or incomplete: any ancestor without a filing type or a readable date takes the type and the date away")]
    [InlineData("")]
    [InlineData(", \"parentChain\": null")]
    [InlineData(", \"parentChain\": []")]
    [InlineData(", \"parentChain\": " + PctLink)]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", \"r0\" ]")]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", { \"filingDate\": \"2021-06-15\" } ]")]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", { \"filingTypeCode\": null, \"filingDate\": \"2021-06-15\" } ]")]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", { \"filingTypeCode\": \" \", \"filingDate\": \"2021-06-15\" } ]")]
    [InlineData(", \"parentChain\": [ { \"filingDate\": \"2023-01-10\" }, " + PctLink + " ]")]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", { \"filingTypeCode\": \"WO-PAT-PCT\" } ]")]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", { \"filingTypeCode\": \"WO-PAT-PCT\", \"filingDate\": null } ]")]
    [InlineData(", \"parentChain\": [ " + EuropeanLink + ", { \"filingTypeCode\": \"WO-PAT-PCT\", \"filingDate\": \"June 2021\" } ]")]
    [InlineData(", \"parentChain\": [ { \"filingTypeCode\": \"EP-PAT-EPCT\", \"filingDate\": null }, " + PctLink + " ]")]
    public void FirstApplication_IncompleteChain_IsNull(string chain) => Assert.Equal((null, null), FirstApplicationOf(EuropeanParent + chain));

    [Theory(DisplayName = "Reader (405ak, negative): no first application when an application below it, or the parent, was filed before it: the order of the chain or a date is wrong, and the later date is never used")]
    [InlineData("2023-01-10", "2021-06-15", "2023-01-10")]
    [InlineData("2020-12-31", "2023-01-10", "2021-06-15")]
    public void FirstApplication_NotTheEarliest_IsNull(string parent, string first, string last) => Assert.Equal((null, null), FirstApplicationOf(
        "\"parent\": { \"dates\": { \"filing\": \"" + parent + "\" } }, \"parentChain\": [ { \"filingTypeCode\": \"EP-PAT-EPCT\", \"filingDate\": \"" + first
        + "\" }, { \"filingTypeCode\": \"WO-PAT-PCT\", \"filingDate\": \"" + last + "\" } ]"));

    [Theory(DisplayName = "Reader (405al): no first application when the right itself was filed before it, or its own filing date cannot be read; one on the same day, later or not recorded leaves the chain to decide")]
    [InlineData("\"2021-06-14\"", false)]
    [InlineData("\"2021-06-15\"", true)]
    [InlineData("\"2023-01-10\"", true)]
    [InlineData("\"June 2021\"", false)]
    [InlineData("20210615", false)]
    [InlineData("null", true)]
    public void FirstApplication_OwnFilingDate(string own, bool known) => Assert.Equal(
        known ? ("WO-PAT-PCT", new LocalDate(2021, 6, 15)) : (null, (LocalDate?)null),
        FirstApplicationOf("\"dates\": { \"filing\": " + own + " }, " + EuropeanParent + ", \"parentChain\": [ " + EuropeanLink + "," + PctLink + " ]"));

    [Fact(DisplayName = "Reader (405al): the filing types that are a first filing are IP's original ones with no parent and no link they need")]
    public void FirstFilingTypes_AreIpsOwn()
    {
        const int Original = 659490000; // sprk_filingkind; the same number says "no parent" in sprk_parentrule
        using var seed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Fixtures.EvaluationFixtures.RepoPath("scripts", "seed-data", "reference", "sprk_ipfilingtype_ref.json")));
        static bool Empty(System.Text.Json.JsonElement row, string name) =>
            string.IsNullOrEmpty(row.GetProperty(name).ToString()); // a null reads as an empty text
        var types = seed.RootElement.GetProperty("rows").EnumerateArray()
            .Where(row => row.GetProperty("sprk_filingkind").GetInt32() == Original && row.GetProperty("sprk_parentrule").GetInt32() == Original
                && Empty(row, "sprk_allowedparentcodes") && Empty(row, "sprk_requiredlinktypes"))
            .Select(row => row.GetProperty("sprk_code").GetString()!).Order(StringComparer.Ordinal);

        Assert.Equal(types, IpFactDocument.FirstFilingTypes.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("EP-PAT-EPCT", IpFactDocument.FirstFilingTypes);
        Assert.DoesNotContain("US-PAT-PROV", IpFactDocument.FirstFilingTypes);
    }

    [Fact(DisplayName = "Reader (405ak): with no parent the first application is null, whatever the chain holds; a document with neither parent nor parentChain leaves it missing; a key that collides with it throws")]
    public void FirstApplication_NoParentOrNoMember()
    {
        Assert.Equal((null, null), FirstApplicationOf("\"parent\": null, \"parentChain\": []"));
        Assert.Equal((null, null), FirstApplicationOf("\"parent\": null, \"parentChain\": [ " + PctLink + " ]"));

        var read = Read("\"ipType\": \"PATENT\"");
        Assert.False(read.Facts.TryGet(IpFactDocument.FirstApplicationFilingTypeFact, out _));
        Assert.False(read.Facts.TryGet(IpFactDocument.FirstApplicationFilingDateFact, out _));

        var thrown = Assert.Throws<InvalidOperationException>(() => Read("\"parent\": null, \"parentChain.firstApplication.filingDate\": \"2020-01-01\""));
        Assert.Contains("'asset.parentChain.firstApplication.filingDate'", thrown.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Reader: minor versions of MAJOR 1 read; any other MAJOR or none throws FactContractVersionException")]
    [InlineData("1.2.0", true)]
    [InlineData("1.4.0", true)]
    [InlineData("2.0.0", false)]
    [InlineData("0.9.0", false)]
    [InlineData("one", false)]
    [InlineData("", false)]
    public void Version_Gate(string version, bool reads)
    {
        if (reads)
        {
            Assert.Equal(version, Read("", version).ContractVersion);
        }
        else
        {
            var thrown = Assert.Throws<FactContractVersionException>(() => Read("", version));
            Assert.Contains("ip.contract.versionUnsupported", thrown.Message, StringComparison.Ordinal);
        }
    }

    [Theory(DisplayName = "Reader (negative): a repeated property or a dotted key that collides throws InvalidOperationException naming the path")]
    [InlineData("\"ipType\": \"PATENT\", \"ipType\": \"TRADEMARK\"", "asset.ipType")]
    [InlineData("\"dates\": { \"filing\": \"2024-01-02\" }, \"dates.filing\": \"2024-01-03\"", "asset.dates.filing")]
    [InlineData("\"parent\": null, \"parent.officeSt3Code\": \"US\"", "asset.parent.officeSt3Code")]
    public void Collision_IsAnInvalidOperationNamingThePath(string members, string path)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => Read(members));

        Assert.IsNotType<FactContractVersionException>(thrown);
        Assert.Contains("'" + path + "'", thrown.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Reader (negative): not an object, or no valid rightId, throws InvalidOperationException")]
    [InlineData("[]")]
    [InlineData("{ \"contractVersion\": \"1.3.0\" }")]
    [InlineData("{ \"contractVersion\": \"1.3.0\", \"rightId\": \"not-a-guid\" }")]
    public void Envelope_Refused(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Throws<InvalidOperationException>(() => IpFactDocument.Read(document.RootElement));
    }

    [Fact(DisplayName = "Reader: an asOf that is not an ISO instant reads as none (the host passes its own)")]
    public void AsOf_NotAnInstant_IsNull()
    {
        using var document = JsonDocument.Parse($$"""{ "contractVersion": "1.3.0", "rightId": "{{RightId}}", "asOf": "yesterday" }""");

        Assert.Null(IpFactDocument.Read(document.RootElement).AsOf);
    }
}
