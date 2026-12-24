using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The practice to agreement-type map (specialist-legal-agents-contracts-r2 task 020, FR-17): the general review maps the caller's <c>practice</c> to the
/// <c>sprk_agreementtype</c> key the run records. The BFF reads the one authored file (<c>infra/dataverse/agreement-practice-map.json</c>), embedded, so the
/// map cannot drift from the file the profile and the registry rows are authored against.
/// </summary>
public sealed class AgreementPracticeMapTests
{
    [Fact]
    public void TheEmbeddedMap_ListsTheFivePractices_InFileOrder_OneToOne()
    {
        AgreementPracticeMap.Practices.Should().Equal("nda", "msa", "svc", "lic", "dpa");
        var types = AgreementPracticeMap.Practices.Select(p => AgreementPracticeMap.TryGetType(p, out var t) ? t : null).ToList();

        types.Should().Equal("nda", "msa", "services", "licensing", "dpa");
        types.Should().OnlyHaveUniqueItems();
        foreach (var practice in AgreementPracticeMap.Practices)
        {
            AgreementPracticeMap.TryGetType(practice, out var type).Should().BeTrue();
            AgreementPracticeMap.TryGetPractice(type, out var back).Should().BeTrue();
            back.Should().Be(practice);
        }
    }

    [Fact]
    public void TheEmbeddedMap_IsTheFileOnDisk()
    {
        var path = Path.Combine(AuthoredActionMirror.RepoRoot(), "infra", "dataverse", "agreement-practice-map.json");

        using var embedded = typeof(AgreementPracticeMap).Assembly.GetManifestResourceStream(AgreementPracticeMap.ResourceName);

        embedded.Should().NotBeNull("the csproj embeds the authored file");
        using var reader = new StreamReader(embedded!);
        JsonSerializer.Deserialize<JsonElement>(reader.ReadToEnd()).GetRawText()
            .Should().Be(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path)).GetRawText(), "one authored map, no copy to drift");
    }

    [Theory]
    [InlineData("NDA")]
    [InlineData("employment")]
    [InlineData("licensing")] // a type key, not a practice
    [InlineData("services")]
    [InlineData("")]
    [InlineData(null)]
    public void APracticeThatIsNotInTheMap_IsNotMapped_CaseSensitive(string? practice)
    {
        AgreementPracticeMap.TryGetType(practice, out var type).Should().BeFalse();
        type.Should().BeEmpty();
    }

    [Theory]
    [InlineData("svc")] // a practice, not a type key
    [InlineData("lic")]
    [InlineData("employment")]
    [InlineData(null)]
    public void ATypeKeyThatIsNotInTheMap_HasNoPractice(string? type)
    {
        AgreementPracticeMap.TryGetPractice(type, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("msa.term", "msa")]
    [InlineData("svc.sla", "svc")]
    [InlineData("nda.non-solicit", "nda")]
    [InlineData("noprefix", null)]
    [InlineData(".leading", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void APositionsPractice_IsItsTopicIdPrefix(string? topic, string? practice)
    {
        AgreementPracticeMap.PracticeOfTopic(topic).Should().Be(practice);
    }

    [Theory]
    [InlineData("""{"practices":[{"practice":"a","agreementTypeKey":"x"},{"practice":"b","agreementTypeKey":"x"}]}""")] // two practices, one type
    [InlineData("""{"practices":[{"practice":"a","agreementTypeKey":"x"},{"practice":"a","agreementTypeKey":"y"}]}""")] // one practice, two types
    [InlineData("""{"practices":[{"practice":" ","agreementTypeKey":"x"}]}""")]
    [InlineData("""{"practices":[{"practice":"a"}]}""")]
    [InlineData("""{"practices":[]}""")]
    [InlineData("""{"other":1}""")]
    [InlineData("not json")]
    public void AMapThatIsNotOneToOne_OrIsMalformed_IsRefused_NotGuessedAt(string json)
    {
        var act = () => AgreementPracticeMap.Parse(json);

        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void TheStartToolsPracticeChoices_AreExactlyThePracticesOfTheMap()
    {
        var schema = new ReviewAgreementTool().Create(new ServiceCollection().BuildServiceProvider()).ProtocolTool.InputSchema;

        schema.GetProperty("properties").GetProperty("practice").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(AgreementPracticeMap.Practices, "a practice added to the map without the tool (or the reverse) is a drift this test refuses");
    }
}
