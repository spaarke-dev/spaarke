using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// One snapshot per rule type (FR-09): each valid rule example of the schema folder (DeadlineFamily, Watch, CycleSchedule,
/// FieldDerivation and Notice, and the synthetic rule that uses every operator) rendered whole.
/// </summary>
public class RuleSnapshotTests
{
    internal const string Release = "2027.Q1";

    public static IEnumerable<object[]> ExampleNames() => ExplanationCases.RuleExampleNames().Select(name => new object[] { name });

    internal static RuleDocument Load(string name) => RuleJson.Parse(RuleTestContent.ReadExample(name + ".json"));

    [Theory(DisplayName = "FR-09 snapshot: every valid rule example is explained deterministically")]
    [MemberData(nameof(ExampleNames))]
    public void ExplainRule_EveryExample_MatchesItsSnapshot(string name) =>
        Snapshot.Assert(name, RuleExplainer.ExplainRule(Load(name), Release));

    [Fact(DisplayName = "FR-09 snapshot: a rule with no release, no sources and a content hash")]
    public void ExplainRule_NoReleaseNoSources_SaysSoAndShowsTheHash()
    {
        var rule = Load("rule.valid.cycle-schedule-helios");

        var text = RuleExplainer.ExplainRule(rule, release: null, contentHash: "sha256:" + new string('b', 64));

        Snapshot.Assert("rule.no-release-no-sources-with-hash", text);
    }

    [Fact(DisplayName = "R4c-7: the grace and window sentences name the origin the cycle counts from (anchor or absent: the base date; due: the unrolled due date)")]
    public void ExplainRule_GraceAndWindow_NameTheOrigin()
    {
        var rule = Load("rule.valid.cycle-schedule-helios");
        string Explain(ParametersCycleDateOrigin? origin) =>
            RuleExplainer.ExplainRule(rule with { Cycle = rule.Cycle! with { GraceAndWindowFrom = origin } }, Release);

        foreach (var anchor in new[] { Explain(ParametersCycleDateOrigin.Anchor), Explain(null) })
        {
            Assert.Contains("Grace: 6 months after the due date, counted from the base date in one step", anchor, StringComparison.Ordinal);
            Assert.Contains("Payment opens 3 months before the due date, counted from the base date in one step", anchor, StringComparison.Ordinal);
            Assert.DoesNotContain("after the unrolled due date", anchor, StringComparison.Ordinal);
        }

        var due = Explain(ParametersCycleDateOrigin.Due);
        Assert.Contains("Grace: 6 months after the unrolled due date (counted from the due date itself)", due, StringComparison.Ordinal);
        Assert.Contains("Payment opens 3 months before the unrolled due date (counted from the due date itself)", due, StringComparison.Ordinal);
        Assert.DoesNotContain("counted from the base date", due, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: every rule type has an example that is explained (so a new rule type needs a snapshot)")]
    public void ExplainRule_EveryRuleType_HasAnExample()
    {
        var typesCovered = ExplanationCases.RuleExampleNames().Select(name => Load(name).RuleType).ToHashSet();

        Assert.Equal(Enum.GetValues<RuleType>().Order().ToList(), typesCovered.Order().ToList());
    }
}
