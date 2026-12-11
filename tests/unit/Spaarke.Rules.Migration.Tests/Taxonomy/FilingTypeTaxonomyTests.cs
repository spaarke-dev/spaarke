using FluentAssertions;
using Spaarke.Rules.Migration.Taxonomy;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Taxonomy;

/// <summary>The filing-type taxonomy against the IP reference list (task 017 export, 50 codes).</summary>
public class FilingTypeTaxonomyTests
{
    [Fact]
    public void TheReferenceList_HasTheFiftyCodesOfTheTask017Export_WithARouteAndKindEach()
    {
        FilingTypeTaxonomy.Codes.Should().HaveCount(50);
        FilingTypeTaxonomy.Codes.Keys.Should().Contain(["XX-PAT-PROV", "XX-UM-REG", "XX-UM-REGPCT"]);
        FilingTypeTaxonomy.Codes["XX-PAT-PROV"].Offices.Should().Equal("AU", "IN");
        FilingTypeTaxonomy.Codes["XX-PAT-PROV"].Kind.Should().Be("PROVISIONAL");
        FilingTypeTaxonomy.Codes["XX-UM-REGPCT"].Route.Should().Be("REGIONAL_PCT_PHASE");
        FilingTypeTaxonomy.Codes["EP-PAT-DIV"].Route.Should().Be("REGIONAL");
        FilingTypeTaxonomy.Codes["EP-PAT-DIV"].Kind.Should().Be("DIVISIONAL");
    }

    [Theory]
    [InlineData("Provisional", "AU", "PATENT", "XX-PAT-PROV")]
    [InlineData("Provisional", "IN", "PATENT", "XX-PAT-PROV")]
    [InlineData("Provisional", "US", "PATENT", "US-PAT-PROV")]
    [InlineData("Original", "OA", "UTILITY_MODEL", "XX-UM-REG")]
    [InlineData("Original", "AP", "UTILITY_MODEL", "XX-UM-REG")]
    [InlineData("Original", "CN", "UTILITY_MODEL", "XX-UM-APP")]
    [InlineData("National/Regional Phase", "AP", "UTILITY_MODEL", "XX-UM-REGPCT")]
    [InlineData("National/Regional Phase", "KR", "UTILITY_MODEL", "XX-UM-NP")]
    public void TheTask017Codes_AreMappedAtTheirOffices(string subtype, string office, string ipType, string code)
    {
        FilingTypeTaxonomy.Subtype(subtype, office, ipType).Should().Be(new FilingTypeReading(FilingTypeStatus.Mapped, code));
    }

    [Theory]
    [InlineData("Provisional", "GB", "PATENT")]
    [InlineData("Original", "BR", "UTILITY_MODEL")]
    public void AnOfficeWithNoCode_StaysAGap(string subtype, string office, string ipType)
    {
        FilingTypeTaxonomy.Subtype(subtype, office, ipType).Status.Should().Be(FilingTypeStatus.Gap);
    }
}
