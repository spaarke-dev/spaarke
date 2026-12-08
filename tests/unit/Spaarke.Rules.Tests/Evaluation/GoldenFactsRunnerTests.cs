using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Every golden fact fixture of task 011 (<c>content/docketing/golden/facts/</c>) against every DeadlineFamily spike draft of task 004,
/// for every Action type those drafts are triggered by. The fixtures carry facts only, no expected rule results (their README), so the
/// expectation here is the contract: a valid plan, the same bytes twice, no throw, and each rule either planned whole, reported, or
/// out of scope by the right's office and IP type. The CycleSchedule drafts (US-TM-*) are task 109's and are not loaded.
/// </summary>
public sealed class GoldenFactsRunnerTests
{
    private static readonly IReadOnlyList<CompiledRule> DeadlineDrafts = LoadDrafts();

    private static IReadOnlyList<CompiledRule> LoadDrafts()
    {
        var root = RepoPath("content", "docketing", "drafts", "spike");
        return new[] { "US", "EP-PCT" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.json"))
            .Order(StringComparer.Ordinal)
            .Select(path => RuleJson.Parse(File.ReadAllText(path)))
            .Where(rule => rule.RuleType == RuleType.DeadlineFamily)
            .Select(rule => CompiledRule.Compile(Retarget(rule)))
            .ToList();
    }

    // The drafts roll on EPO; the golden calendar of that office is FIX-EPO (USPTO is loaded under its own id).
    private static RuleDocument Retarget(RuleDocument rule) =>
        RuleJson.Parse(System.Text.Json.Nodes.JsonNode.Parse(RuleJson.Serialize(rule))!.ToJsonString().Replace("\"calendar\":\"EPO\"", "\"calendar\":\"FIX-EPO\"", StringComparison.Ordinal));

    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var name in GoldenFactFiles())
        {
            data.Add(name);
        }

        return data;
    }

    [Fact(DisplayName = "Golden: the runner sees the eleven fixtures and the eight DeadlineFamily drafts")]
    public void Runner_SeesTheCorpus()
    {
        Assert.Equal(11, GoldenFactFiles().Count);
        Assert.Equal(8, DeadlineDrafts.Count);
    }

    [Theory(DisplayName = "Golden: each fixture under each draft trigger gives a valid, repeatable plan, and in-scope rules plan their trigger tiers")]
    [MemberData(nameof(Fixtures))]
    public void Fixture_UnderEveryTrigger(string fixture)
    {
        var facts = GoldenFacts(fixture);
        facts.TryGet("asset.office.st3Code", out var office);
        facts.TryGet("asset.ipType", out var ipType);

        foreach (var rule in DeadlineDrafts)
        {
            var trigger = ((ActionTypeTrigger)rule.Document.Match.Trigger).Code;

            // 2026-11-30: inside both golden calendars' coverage for every tier of every draft.
            var ctx = Context(Action(trigger, Mailed), facts, DeadlineDrafts);

            var plan = Evaluator.Evaluate(ctx);
            plan.Validate();
            Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(Evaluator.Evaluate(ctx)));

            var inScope = rule.Document.Scope.Offices.Contains(office.Text ?? string.Empty, StringComparer.Ordinal)
                && ContentEnumNames.TryParse<ContentIpType>(ipType.Text, out var type) && rule.Document.Scope.IpTypes.Contains(type);
            var mine = plan.Intents.Where(i => i.Rule.RuleKey == rule.Document.RuleKey).ToList();
            if (inScope)
            {
                var triggerMembers = rule.Document.Members!.Where(m => m.Activation is TriggerActivation).Select(m => m.Key);
                Assert.Equal(triggerMembers, mine.Select(i => i.MemberKey));
                Assert.Empty(plan.Diagnostics);
            }
            else
            {
                Assert.Empty(mine);
                Assert.DoesNotContain(plan.Diagnostics, d => d.RuleKey == rule.Document.RuleKey);
            }
        }
    }
}
