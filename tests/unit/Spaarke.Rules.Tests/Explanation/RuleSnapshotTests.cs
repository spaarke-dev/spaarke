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

    [Fact(DisplayName = "405al: the text of a rule says by which date the series starts, and how long after a date it ends")]
    public void RuleText_FirstTermAndEndOfTerm()
    {
        var rule = Load("rule.valid.cycle-schedule");
        string Explain(ParametersCycleSchedule cycle) => RuleExplainer.ExplainRule(rule with { Cycle = cycle }, Release);
        var text = Explain(rule.Cycle! with
        {
            FirstTermOnOrAfter = "asset.dates.grant",
            Until = new ParametersCycleUntil(ParametersCycleUntilKind.AssetDate, null, "asset.dates.filing") { Period = ParametersPeriod.Parse("P20Y") },
        });

        Assert.Contains("The series starts with the first term whose anniversary of the base date is on or after the asset date asset.dates.grant (before any month-end move or roll); terms before it are not payable for this right", text, StringComparison.Ordinal);
        Assert.Contains("The series stops: at the last cycle date on or before the day 20 years after the asset date asset.dates.filing", text, StringComparison.Ordinal);
        Assert.DoesNotContain("The series starts with", Explain(rule.Cycle!), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405am: the text of a rule says which terms the payment after the grant takes and whether it ends with the month; without the two members it is as before")]
    public void RuleText_PaymentAfterTheGrant()
    {
        var rule = Load("rule.valid.cycle-schedule");
        string Explain(ParametersCycleAccumulatedThrough? through, bool endOfMonth) => RuleExplainer.ExplainRule(
            rule with
            {
                Cycle = rule.Cycle! with
                {
                    AccumulatedAtGrant = new ParametersCycleAccumulatedAtGrant(ParametersCycleAccumulatedMode.ToGrantDate, ParametersPeriod.Parse("P3M"), null) { Through = through, EndOfMonth = endOfMonth },
                },
            },
            Release);

        const string Before = "Terms that fell due before grant are payable together after grant: all earlier terms up to the grant date (due date offset 3 months";
        foreach (var through in new ParametersCycleAccumulatedThrough?[] { null, ParametersCycleAccumulatedThrough.Grant })
        {
            Assert.Contains(Before + ")", Explain(through, false), StringComparison.Ordinal);
            Assert.Contains(Before + ", moved to the last day of its month)", Explain(through, true), StringComparison.Ordinal);
        }

        const string Through = "Terms are payable together after grant: all terms whose anniversary of the base date is on or before the day 3 months after the grant date (before any month-end move) (due date offset 3 months";
        Assert.Contains(Through + ")", Explain(ParametersCycleAccumulatedThrough.DueDay, false), StringComparison.Ordinal);
        Assert.Contains(Through + ", moved to the last day of its month)", Explain(ParametersCycleAccumulatedThrough.DueDay, true), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ad: the text of a rule with a list of triggers names each of them")]
    public void RuleText_NamesEveryTrigger()
    {
        string Explain(string trigger)
        {
            var node = RuleTestContent.LoadNode("rule.valid.cycle-schedule.json");
            node["match"]!["trigger"] = System.Text.Json.Nodes.JsonNode.Parse(trigger);
            return RuleExplainer.ExplainRule(RuleJson.Parse(RuleTestContent.Text(node)), Release);
        }

        Assert.Contains("It applies when the Action US.PAT.A is recorded and all of these hold:", Explain("\"US.PAT.A\""), StringComparison.Ordinal);
        Assert.Contains("It applies when the Action US.PAT.A or the Action US.PAT.B is recorded and all of these hold:", Explain("[\"US.PAT.A\",\"US.PAT.B\"]"), StringComparison.Ordinal);
        Assert.Contains("It applies when the Action US.PAT.A, the Action US.PAT.B or the Action US.PAT.C is recorded and all of these hold:", Explain("[\"US.PAT.A\",\"US.PAT.B\",\"US.PAT.C\"]"), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-09: every rule type has an example that is explained (so a new rule type needs a snapshot)")]
    public void ExplainRule_EveryRuleType_HasAnExample()
    {
        var typesCovered = ExplanationCases.RuleExampleNames().Select(name => Load(name).RuleType).ToHashSet();

        Assert.Equal(Enum.GetValues<RuleType>().Order().ToList(), typesCovered.Order().ToList());
    }
}
