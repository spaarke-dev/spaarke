using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Taxonomy;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Taxonomy;

/// <summary>R4a-1: the asset fact of the legacy local filing date, read from the filing types a rule's tests admit.</summary>
public class FactTaxonomyTests
{
    private static JsonObject In(string attr, params string[] values) => ConditionTranslator.In(attr, values);

    public static TheoryData<string, JsonObject[], string?> Cases => new()
    {
        { "PCT phase codes", [In(ConditionTranslator.FilingTypeCode, "US-PAT-NS", "EP-PAT-EPCT", "XX-UM-REGPCT")], FactTaxonomy.NationalPhaseEntry },
        { "PCT phase routes", [In(ConditionTranslator.RouteCode, "PCT_NATIONAL_PHASE", "REGIONAL_PCT_PHASE")], FactTaxonomy.NationalPhaseEntry },
        { "intersection of two tests", [In(ConditionTranslator.FilingTypeCode, "XX-PAT-NP"), In(ConditionTranslator.FilingTypeCode, "XX-PAT-APP", "XX-PAT-NP")], FactTaxonomy.NationalPhaseEntry },
        { "divisional codes", [In(ConditionTranslator.FilingTypeCode, "EP-PAT-DIV", "XX-PAT-DIV")], FactTaxonomy.Filing },
        { "divisional kind", [In(ConditionTranslator.FilingKindCode, "DIVISIONAL")], FactTaxonomy.Filing },
        { "EU-wide filing", [In(ConditionTranslator.FilingTypeCode, "EM-DES-RCD")], FactTaxonomy.Filing },
        { "no filing-type test", [ConditionTranslator.NotIn(ConditionTranslator.FilingTypeCode, ["US-PAT-PROV"], matchesNull: false)], null },
        { "direct and PCT phase mixed", [In(ConditionTranslator.FilingTypeCode, "XX-PAT-APP", "XX-PAT-NP")], null },
        { "designation route", [In(ConditionTranslator.RouteCode, "MADRID_DESIGNATION")], null },
        { "contradictory tests", [In(ConditionTranslator.FilingTypeCode, "XX-PAT-NP"), In(ConditionTranslator.FilingKindCode, "DIVISIONAL")], null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void LocalFilingFact_FollowsTheAdmittedRoutes(string because, JsonObject[] tests, string? expected)
    {
        FactTaxonomy.LocalFilingFact(tests).Should().Be(expected, because);
    }

    public static TheoryData<string, JsonObject[], string[], string[], bool> ParentCases => new()
    {
        { "no filing-type test, US patent", [], ["US"], ["PATENT"], true },
        { "provisional only", [In(ConditionTranslator.FilingTypeCode, "US-PAT-PROV")], ["US"], ["PATENT"], false },
        { "originals only", [In(ConditionTranslator.FilingTypeCode, "US-PAT-UTIL", "US-PAT-PLANT")], ["US"], ["PATENT"], false },
        { "divisional only", [In(ConditionTranslator.FilingKindCode, "DIVISIONAL")], ["DE"], ["PATENT"], true },
        { "original and divisional", [In(ConditionTranslator.FilingTypeCode, "XX-PAT-APP", "XX-PAT-DIV")], ["DE"], ["PATENT"], true },
        { "national route admits divisionals", [In(ConditionTranslator.RouteCode, "NATIONAL")], ["US"], ["PATENT"], true },
        { "PCT phase route", [In(ConditionTranslator.RouteCode, "PCT_NATIONAL_PHASE")], ["US"], ["PATENT"], true },
        { "designation route", [In(ConditionTranslator.RouteCode, "MADRID_DESIGNATION")], ["EM"], ["TRADEMARK"], true },
        { "EM designs: a Hague designation exists", [], ["EM"], ["DESIGN"], true },
        { "WO patents: the international application only", [], ["WO"], ["PATENT"], false },
        { "a test on the parent office means a parent", [In(ConditionTranslator.ParentOffice, "US"), In(ConditionTranslator.FilingTypeCode, "US-PAT-UTIL")], ["US"], ["PATENT"], true },
        { "a filing type outside the scope is fail safe", [In(ConditionTranslator.FilingTypeCode, "US-PAT-DIV")], ["WO"], ["PATENT"], true },
    };

    [Theory]
    [MemberData(nameof(ParentCases))]
    public void CanHaveParent_FollowsTheFilingTypesTheRuleAdmits(string because, JsonObject[] tests, string[] offices, string[] ipTypes, bool expected)
    {
        FactTaxonomy.CanHaveParent(tests, offices, ipTypes).Should().Be(expected, because);
    }

    [Fact]
    public void TheParentBearingCodes_AreTheIpReferenceRowsWithARequiredParentOrLink()
    {
        // From sprk_ipfilingtype_ref.json at 6d782a301d: sprk_parentrule = required parent (24 rows), or sprk_requiredlinktypes set (7 rows).
        FilingTypeTaxonomy.CodesWithParent.Should().HaveCount(31).And.OnlyContain(c => FilingTypeTaxonomy.Codes.ContainsKey(c));
        FilingTypeTaxonomy.CodesWithParent.Should().Contain(["US-PAT-DIV", "US-PAT-CON", "US-PAT-CIP", "US-PAT-NS", "XX-PAT-NP", "XX-TM-MD", "XX-DES-HD", "DE-UM-BRANCH", "XX-TM-CONV", "XX-TM-TRANS", "GB-TM-COMP"]);
        FilingTypeTaxonomy.CodesWithParent.Should().NotContain(["US-PAT-UTIL", "US-PAT-PROV", "XX-PAT-APP", "XX-PAT-PROV", "WO-PAT-PCT", "EM-TM-EUTM", "XX-TM-APP"]);
    }

    [Fact]
    public void FactOf_ReadsTheLocalFilingFieldsAsTheRulesReading()
    {
        FactTaxonomy.FactOf("IPRight.Local Filing Date", ["PATENT"], FactTaxonomy.Filing).Should().Be(FactTaxonomy.Filing);
        FactTaxonomy.FactOf("IPRight.National Filing Date", ["PATENT"], FactTaxonomy.NationalPhaseEntry).Should().Be(FactTaxonomy.NationalPhaseEntry);
        FactTaxonomy.Anchor("IPRight.Local Filing Date", ["PATENT"], null).Should().BeNull();
    }
}
