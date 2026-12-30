using FluentAssertions;
using Spaarke.Rules.Migration.Tests.Support;
using Spaarke.Rules.Migration.Vocabulary;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Vocabulary;

public class VocabularyExtractorTests
{
    private const int ActionTypeField = 5;
    private const int NewAction = 1;
    private const int NewTask = 2;

    private static VocabularyResult Extract(LegacyFixture fixture)
    {
        var (data, rules) = fixture.Load();
        return VocabularyExtractor.Extract(data, rules);
    }

    [Fact]
    public void Extract_ForReferencesToActionNames_SeparatesResolvedAmbiguousOtherJurisdictionAndDangling()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [
                LegacyFixture.Rule(1, "Creates OA", 1, "2", jurisdiction: "1"),
                LegacyFixture.Rule(2, "Creates OA too", 1, "2", jurisdiction: "1"),
                LegacyFixture.Rule(3, "Creates EP notice", 1, "2", jurisdiction: "2"),
                LegacyFixture.Rule(10, "Tests OA", 2, "5", jurisdiction: "1"),
                LegacyFixture.Rule(11, "Tests EP notice", 2, "5", jurisdiction: "1"),
                LegacyFixture.Rule(12, "Tests ghost", 2, "5", jurisdiction: "1"),
                LegacyFixture.Rule(13, "Tests ghost again", 2, "5", jurisdiction: "1"),
                LegacyFixture.Rule(14, "Tests other ghost", 2, "5", jurisdiction: "1"),
            ],
            [
                LegacyFixture.Condition(1, 10, ActionTypeField, "Office Action Received"),
                LegacyFixture.Condition(2, 11, ActionTypeField, "EP Notice"),
                LegacyFixture.Condition(3, 12, ActionTypeField, "Ghost Action"),
                LegacyFixture.Condition(4, 13, ActionTypeField, "Ghost  Action "),
                LegacyFixture.Condition(5, 14, ActionTypeField, "Ghost Two"),
            ],
            [
                LegacyFixture.Outcome(1, 1, NewAction, "Office Action Received"),
                LegacyFixture.Outcome(2, 2, NewAction, "Office Action Received"),
                LegacyFixture.Outcome(3, 3, NewAction, "EP Notice"),
            ]);

        var references = Extract(fixture).ActionTypeReferences;

        references.Total.Should().Be(5);
        references.Resolved.Should().Be(1);
        references.Ambiguous.Should().Be(1, "two rules for the same jurisdiction create that Action");
        references.OtherJurisdiction.Should().Be(1, "the only creator of 'EP Notice' lists another jurisdiction");
        references.Dangling.Should().Be(3);
        references.DistinctDangling.Should().Be(2, "two spellings of one ghost name differ only by whitespace");
    }

    [Fact]
    public void Extract_ForLabelsThatDifferOnlyByCase_MergesThemAndCountsTheMerge()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [LegacyFixture.Rule(1, "A", 2, "1"), LegacyFixture.Rule(2, "B", 2, "1")],
            [],
            [LegacyFixture.Outcome(1, 1, NewTask, "Pay Fee"), LegacyFixture.Outcome(2, 2, NewTask, "pay fee")]);

        var result = Extract(fixture);

        result.TaskLabels.Should().ContainSingle();
        result.TaskLabels[0].CreatedBy.Should().Equal(1L, 2L);
        result.TaskLabels[0].Spellings.Should().Equal("Pay Fee", "pay fee");
        result.TaskSpelling.RawDistinct.Should().Be(2);
        result.TaskSpelling.NormalisedDistinct.Should().Be(1);
    }

    [Fact]
    public void Extract_ForLabelsThatProposeTheSameCode_FlagsACollisionForReview()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [LegacyFixture.Rule(1, "A", 2, "1"), LegacyFixture.Rule(2, "B", 2, "1")],
            [],
            [LegacyFixture.Outcome(1, 1, NewTask, "Pay Fee"), LegacyFixture.Outcome(2, 2, NewTask, "Pay Fee.")]);

        var result = Extract(fixture);

        result.TaskLabels.Should().HaveCount(2);
        result.TaskLabels.Should().OnlyContain(e => e.Code == "TASK.PAY_FEE");
        result.Collisions.Should().ContainKey("TASK.PAY_FEE").WhoseValue.Should().Equal("pay fee", "pay fee.");
        result.TaskLabels.Should().OnlyContain(e => e.Flags.Contains("code-collision"));
    }

    [Fact]
    public void Extract_ForDocumentCodes_ProposesAnOfficeCodeFromTheJurisdictionOfTheRulesThatTestThem()
    {
        using var fixture = new LegacyFixture();

        var documentCodes = Extract(fixture).DocumentCodes;

        documentCodes.Should().ContainSingle().Which.Code.Should().Be("US.CTNF");
    }
}
