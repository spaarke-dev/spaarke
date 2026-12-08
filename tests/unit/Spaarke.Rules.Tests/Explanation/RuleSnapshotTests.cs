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

    [Fact(DisplayName = "FR-09: every rule type has an example that is explained (so a new rule type needs a snapshot)")]
    public void ExplainRule_EveryRuleType_HasAnExample()
    {
        var typesCovered = ExplanationCases.RuleExampleNames().Select(name => Load(name).RuleType).ToHashSet();

        Assert.Equal(Enum.GetValues<RuleType>().Order().ToList(), typesCovered.Order().ToList());
    }
}
