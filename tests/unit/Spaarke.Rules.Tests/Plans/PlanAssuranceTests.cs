using System.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// Task 213 (owner direction 2026-12-09): unverified rules run with a warning. Every intent names the assurance tier of the rule
/// version behind it on its rule reference, the plan JSON carries it (additively: an older plan without it still reads, and no
/// intent id changes), and the plan explanation opens with a not-counsel-verified warning naming each rule version and its tier.
/// </summary>
public sealed class PlanAssuranceTests
{
    [Fact(DisplayName = "213: every intent of a migrated-draft rule names the tier migrated-draft on its rule reference")]
    public void Intents_CarryTheRuleTier()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());

        Assert.NotEmpty(plan.Intents);
        Assert.All(plan.Intents, intent => Assert.Equal(ContentAssurance.MigratedDraft, intent.Rule.Assurance));
    }

    [Fact(DisplayName = "213: the tier follows the rule version: an authored-draft rule's intents say authored-draft")]
    public void Intents_FollowEachRulesTier()
    {
        var authored = Variant(NonFinal(), "US-PAT-OA-NONFINAL-AUTHORED", r => r["assurance"] = "authored-draft");

        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(authored)]));

        Assert.NotEmpty(plan.Intents);
        Assert.All(plan.Intents, intent => Assert.Equal(ContentAssurance.AuthoredDraft, intent.Rule.Assurance));
    }

    [Fact(DisplayName = "213: the plan JSON carries the tier as its schema name and reads back; the intent ids are those of the four id inputs only")]
    public void PlanJson_CarriesTheTier()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());
        var json = Encoding.UTF8.GetString(PlanJson.Canonical(plan));

        Assert.Contains("\"assurance\":\"migrated-draft\"", json, StringComparison.Ordinal);
        var read = PlanJson.Parse(PlanJson.Serialize(plan));
        Assert.All(read.Intents, intent => Assert.Equal(ContentAssurance.MigratedDraft, intent.Rule.Assurance));
        Assert.All(plan.Intents, intent =>
            Assert.Equal(IntentId.Compute(plan.Source.ActionId, intent.Rule.RuleKey, intent.Rule.Version, intent.Kind, intent.MemberKey), intent.IntentId));
    }

    [Fact(DisplayName = "213 (negative): a plan written before task 213 (no tier on the rule reference) still parses, with no tier")]
    public void OlderPlan_WithoutTier_StillReads()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());
        var older = Encoding.UTF8.GetString(PlanJson.Canonical(plan)).Replace("\"assurance\":\"migrated-draft\",", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("\"assurance\"", older, StringComparison.Ordinal);

        var read = PlanJson.Parse(Encoding.UTF8.GetBytes(older));

        Assert.All(read.Intents, intent => Assert.Null(intent.Rule.Assurance));
        Assert.Equal(plan.Intents.Select(i => i.IntentId), read.Intents.Select(i => i.IntentId));
    }

    [Fact(DisplayName = "213: the plan explains itself: a warning line names each rule version and its tier, and each intent says draft - not counsel-verified")]
    public void ExplainPlan_ShowsTheWarning()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());

        var text = RuleExplainer.ExplainPlan(plan);

        var warning = Assert.Single(text.Split('\n'), line => line.StartsWith("Warning: ", StringComparison.Ordinal));
        Assert.Contains(AssuranceText.NotVerified, warning, StringComparison.Ordinal);
        Assert.Contains(plan.Intents[0].Rule.RuleKey + " version 1 (migrated-draft)", warning, StringComparison.Ordinal);
        Assert.Equal(plan.Intents.Count, text.Split('\n').Count(line => line.Contains("Assurance: " + AssuranceText.For(ContentAssurance.MigratedDraft), StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "213: the tier on the plan wins over the caller's lookup, and the lookup still explains an older plan")]
    public void ExplainPlan_PrefersThePlansTier()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());

        var withLookup = RuleExplainer.ExplainPlan(plan, _ => ContentAssurance.HeliosDraft);

        Assert.Equal(RuleExplainer.ExplainPlan(plan), withLookup);
        var older = PlanJson.Parse(Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(PlanJson.Canonical(plan)).Replace("\"assurance\":\"migrated-draft\",", string.Empty, StringComparison.Ordinal)));
        Assert.Contains("(helios-draft)", RuleExplainer.ExplainPlan(older, _ => ContentAssurance.HeliosDraft), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "213 (negative): a plan with no tier on its rule references and no lookup is refused, never shown as verified")]
    public void ExplainPlan_WithoutAnyTier_IsRefused()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());
        var older = PlanJson.Parse(Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(PlanJson.Canonical(plan)).Replace("\"assurance\":\"migrated-draft\",", string.Empty, StringComparison.Ordinal)));

        const string Expected = "No assurance tier is known for rule US-PAT-OA-NONFINAL version 1; refusing to explain it without one (it is never shown as verified).";
        Assert.Equal(Expected, Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainPlan(older)).Message);
        Assert.Equal(Expected, Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainTrace(older.Intents[0].Trace, null, older.Release)).Message);
        Assert.Equal(Expected, Assert.Throws<ExplanationException>(() => RuleExplainer.ExplainIntent(older.Intents[0], null, older.Release)).Message);
    }
}
