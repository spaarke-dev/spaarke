using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (b2b, decided 2026-12-11): the family wizard's member facts mapped onto the right's own columns
/// (<see cref="IpWizardMemberFacts"/>): choices by label or code, ignoring case; text as given; an unknown value or a fact that does not apply
/// to the IP type refuses with a stable code on the wizard's storable list.
/// </summary>
public sealed class IpWizardMemberFactsTests
{
    private const long Patent = 659490000;

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<(int Value, string Label)>> Options =
        new Dictionary<string, IReadOnlyList<(int Value, string Label)>>
        {
            ["sprk_entitysize"] = [(100000000, "Large"), (100000001, "Small"), (100000002, "Micro")],
            ["sprk_markform"] = [(100000000, "Word"), (100000003, "3D shape")],
            ["sprk_kindofmark"] = [(100000000, "Individual"), (100000001, "Collective")],
        };

    private static (IReadOnlyDictionary<string, object> Columns, string? Code) Map(long ipType, params (string Name, string Value)[] facts) =>
        IpWizardMemberFacts.ColumnsOf(facts.ToDictionary(f => f.Name, f => f.Value, StringComparer.OrdinalIgnoreCase), ipType, Options);

    [Theory]
    [InlineData("Small", 100000001)]
    [InlineData("small", 100000001)]
    [InlineData(" MICRO ", 100000002)]
    [InlineData("100000000", 100000000)]
    public void AChoiceFact_MapsByLabelCodeOrValue_IgnoringCase(string value, int expected)
    {
        var (columns, code) = Map(Patent, ("entitySize", value));

        code.Should().BeNull();
        columns.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("sprk_entitysize", expected));
    }

    [Fact]
    public void TrademarkFacts_MapTheirChoicesByCode_AndTheRegisterAsText()
    {
        var (columns, code) = Map(IpClassDesign.TrademarkIpType, ("markForm", "3d-shape"), ("kindOfMark", "Collective"), ("register", " Principal "));

        code.Should().BeNull();
        columns.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_markform"] = 100000003,
            ["sprk_kindofmark"] = 100000001,
            ["sprk_register"] = "Principal",
        });
    }

    [Theory]
    [InlineData("entitySize", "Huge")]
    [InlineData("entitySize", "small-ish")]
    public void AnUnknownChoiceValue_Refuses_ClassificationUndecided(string name, string value) =>
        Map(Patent, (name, value)).Code.Should().Be(IpRefusalCodes.ClassificationUndecided);

    [Fact]
    public void ARegisterLongerThanItsColumn_Refuses() =>
        Map(IpClassDesign.TrademarkIpType, ("register", new string('x', IpWizardMemberFacts.RegisterMaxLength + 1))).Code
            .Should().Be(IpRefusalCodes.ClassificationUndecided);

    [Theory]
    [InlineData("markForm", "Word", Patent)]
    [InlineData("kindOfMark", "Individual", Patent)]
    [InlineData("register", "Principal", Patent)]
    [InlineData("entitySize", "Small", IpClassDesign.TrademarkIpType)]
    public void AFactThatDoesNotApplyToTheIpType_Refuses_IpTypeMismatch(string name, string value, long ipType) =>
        Map(ipType, (name, value)).Code.Should().Be(IpRefusalCodes.IpTypeMismatch);

    [Fact]
    public void EveryRefusalCode_IsOnTheWizardsStorableList()
    {
        Sprk.Bff.Api.Services.Signals.DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes.Should()
            .Contain([IpRefusalCodes.ClassificationUndecided, IpRefusalCodes.IpTypeMismatch]);
    }

    [Theory]
    [InlineData("3D shape", "3d-shape")]
    [InlineData("Word", "word")]
    [InlineData(" Combined  mark ", "combined-mark")]
    public void TheOptionCode_IsTheLabelLowerCasedWithHyphens(string label, string code) =>
        IpWizardMemberFacts.CodeOf(label).Should().Be(code);
}
