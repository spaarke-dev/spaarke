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

    [Fact]
    public void FactOf_ReadsTheLocalFilingFieldsAsTheRulesReading()
    {
        FactTaxonomy.FactOf("IPRight.Local Filing Date", ["PATENT"], FactTaxonomy.Filing).Should().Be(FactTaxonomy.Filing);
        FactTaxonomy.FactOf("IPRight.National Filing Date", ["PATENT"], FactTaxonomy.NationalPhaseEntry).Should().Be(FactTaxonomy.NationalPhaseEntry);
        FactTaxonomy.Anchor("IPRight.Local Filing Date", ["PATENT"], null).Should().BeNull();
    }
}
