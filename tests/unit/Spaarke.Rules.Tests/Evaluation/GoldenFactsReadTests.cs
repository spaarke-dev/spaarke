using NodaTime;
using Spaarke.Rules.Evaluation;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// The golden fixtures as the evaluator tests read them (<see cref="Fixtures.EvaluationFixtures.GoldenFacts"/>) must be the facts the BFF
/// resolver and the CLI read from the same file (review wave 4a, R4a-4: one reader, <c>IpFactDocument</c>), including a child of a
/// null object read as null (R4a-2).
/// </summary>
public sealed class GoldenFactsReadTests
{
    [Fact(DisplayName = "R4a-4: the US national stage passes only its claimed OUTGOING benefit link; the INCOMING terminal disclaimer is not this right's anchor")]
    public void NationalStage_PassesOnlyTheClaimedOutgoingLink()
    {
        var facts = GoldenFacts("pct-family-us-national-phase");

        var link = Assert.Single(facts.Links);
        Assert.Equal("US_PROVISIONAL_BENEFIT", link.LinkTypeCode);
        Assert.Equal(new LocalDate(2024, 1, 15), link.Date);
    }

    [Fact(DisplayName = "R4a-4: an unclaimed PRIORITY link is not a priority anchor")]
    public void PctInternational_DropsTheUnclaimedPriorityLink()
    {
        var facts = GoldenFacts("pct-family-wo-international");

        Assert.All(facts.Links, link => Assert.Equal("PRIORITY", link.LinkTypeCode));
        Assert.Single(facts.Links);
    }

    [Theory(DisplayName = "R4a-2: on a right with parent: null, every contract child of parent reads as null, not missing")]
    [InlineData("asset.parent.officeSt3Code")]
    [InlineData("asset.parent.filingTypeCode")]
    [InlineData("asset.parent.dates.filing")]
    [InlineData("asset.parent.lastPaidPeriod")]
    public void NullParent_ChildFactsAreNull(string fact)
    {
        var facts = GoldenFacts("trademark-us-application");

        Assert.True(facts.TryGet(fact, out var value), fact + " must be held (as null), not missing");
        Assert.Equal(FactKind.Null, value.Kind);
    }

    [Fact(DisplayName = "R4a-2 control: a name the contract does not have under parent stays missing, even when parent is null")]
    public void NullParent_UnknownChildStaysMissing()
    {
        var facts = GoldenFacts("trademark-us-application");

        Assert.False(facts.TryGet("asset.parent.officeCode", out _), "the reader must not invent a fact the contract does not have");
    }

    [Fact(DisplayName = "R4a-2 control: a right with a parent reads the parent's values, and no null is added")]
    public void PresentParent_ReadsItsValues()
    {
        var facts = GoldenFacts("patent-us-continuation");

        Assert.True(facts.TryGet("asset.parent.officeSt3Code", out var office));
        Assert.Equal("US", office.Text);
        Assert.False(facts.TryGet("asset.parent", out _));
    }
}
