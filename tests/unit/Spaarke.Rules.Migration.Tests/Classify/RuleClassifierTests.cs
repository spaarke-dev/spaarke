using FluentAssertions;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Classify;

/// <summary>
/// The classifier is checked against the review's 149 numbers on the real legacy data every time the tool
/// runs (counts.md); the real data is not in the repository, so these tests pin the rules that decide a
/// kind, a gap and a verdict on a small invented set.
/// </summary>
public class RuleClassifierTests
{
    private const int FilingDate = 1;
    private const int DueDate = 3;

    private static RuleAnalysis Classify(LegacyFixture fixture, long ruleId)
    {
        var (data, rules) = fixture.Load();
        return RuleClassifier.ClassifyAll(rules, data.Lookups).Single(a => a.RuleId == ruleId);
    }

    private static object DueOffset(int id, int rule, string label, string months, int baseFieldValueType) =>
        LegacyFixture.Outcome(id, rule, outcomeType: 2, label, field: DueDate, value: months, valueType: 1, baseField: FilingDate, baseFieldValueType: baseFieldValueType);

    [Fact]
    public void Classify_ForATaskRuleWithAPositiveOffsetAndNoOtherQuirk_IsVerdictA()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [LegacyFixture.Rule(1, "Pay fee", ruleType: 2, trigger: "1")],
            [],
            [LegacyFixture.Outcome(1, 1, 2, "Pay Fee"), DueOffset(2, 1, "Pay Fee", "3", baseFieldValueType: 8)]);

        var analysis = Classify(fixture, 1);

        analysis.Kind.Code.Should().Be("IP-TASK");
        analysis.Verdict.Should().Be(Verdicts.A);
        analysis.Gaps.Should().BeEmpty();
        analysis.Transforms.Should().BeEmpty();
    }

    [Fact]
    public void Classify_ForAnOffsetBeforeTheBaseDate_ReportsGapG1AndVerdictC()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [LegacyFixture.Rule(1, "Pay fee", ruleType: 2, trigger: "1")],
            [],
            [LegacyFixture.Outcome(1, 1, 2, "Pay Fee"), DueOffset(2, 1, "Pay Fee", "30", baseFieldValueType: 5)]);

        var analysis = Classify(fixture, 1);

        analysis.Gaps.Should().ContainSingle().Which.Should().StartWith("G1");
        analysis.Flags.Should().Contain("negative-offset");
        analysis.Verdict.Should().Be(Verdicts.C);
    }

    [Fact]
    public void Classify_ForARuleWithNoOutcomes_IsEmptyWithGapG0()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules([LegacyFixture.Rule(1, "Nothing", ruleType: 2, trigger: "1")], [], []);

        var analysis = Classify(fixture, 1);

        analysis.Kind.Code.Should().Be("EMPTY");
        analysis.Gaps.Should().ContainSingle().Which.Should().StartWith("G0");
        analysis.Verdict.Should().Be(Verdicts.C);
    }

    [Fact]
    public void Classify_ForAMissedTaskRuleTriggeredByATask_IsTMissAndAsksForTierMerging()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [LegacyFixture.Rule(1, "Missed", ruleType: 2, trigger: "4")],
            [LegacyFixture.Condition(1, 1, field: DueDate, value: null, valueType: 4)],
            []);

        var analysis = Classify(fixture, 1);

        analysis.Kind.Code.Should().Be("T-MISS");
        analysis.Transforms.Should().Contain(Transforms.MergeTiers);
        analysis.Verdict.Should().Be(Verdicts.B);
    }

    [Fact]
    public void Classify_ForATaskTriggeredRuleThatCreatesATaskWithNoStatusTest_IsTCreatedWithGapG7()
    {
        using var fixture = new LegacyFixture();
        fixture.SetRules(
            [LegacyFixture.Rule(1, "Follow-up", ruleType: 2, trigger: "4")],
            [],
            [LegacyFixture.Outcome(1, 1, 2, "Follow Up")]);

        var analysis = Classify(fixture, 1);

        analysis.Kind.Code.Should().Be("T-CREATED");
        analysis.Gaps.Should().ContainSingle().Which.Should().StartWith("G7");
    }

    [Fact]
    public void Classify_ForARuleThatTurnsADocumentIntoAnAction_IsDocActionAndAnArtifactOfTheSignalMap()
    {
        using var fixture = new LegacyFixture();

        var (data, rules) = fixture.Load();
        var analysis = RuleClassifier.ClassifyAll(rules, data.Lookups).Single(a => a.RuleId == 101);

        analysis.Kind.Code.Should().Be("DOC-ACTION");
        analysis.Artifact.Should().Be("signal-map-entry");
    }
}
