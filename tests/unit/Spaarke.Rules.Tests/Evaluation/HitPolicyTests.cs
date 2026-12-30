using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// The per-slot hit policies (acceptance criteria 2 to 4): Unique, Priority and Collect, with the cases where a missing fact makes
/// the result uncertain. Every rule here is the non-final rejection rule under another key, so only the policy differs.
/// </summary>
public sealed class HitPolicyTests
{
    private static JsonObject Rule(string key, string policy, int? priority = null, Action<JsonObject>? edit = null) =>
        Variant(NonFinal(), key, r =>
        {
            r["hitPolicy"] = policy;
            if (priority is { } p)
            {
                r["priority"] = p;
            }

            edit?.Invoke(r);
        });

    // A test on a fact the snapshot does not hold: the rule cannot be decided.
    private static void NeedsUnknownFact(JsonObject rule) =>
        rule["match"]!["tests"] = JsonNode.Parse("""[{ "attr": "asset.entitySize", "test": "in", "values": ["SMALL"] }]""");

    [Fact(DisplayName = "AC-2 negative: a Unique slot with two hits is a conflict with no intents")]
    public void Unique_TwoHits_IsAConflict()
    {
        var plan = Evaluator.Evaluate(NonFinalContext(Variant(NonFinal(), "US-PAT-OA-NONFINAL-COPY")));

        Assert.Empty(plan.Intents);
        var conflict = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.HitPolicyConflict, conflict.Kind);
        Assert.Contains("US-PAT-OA-NONFINAL v1", conflict.Message, StringComparison.Ordinal);
        Assert.Contains("US-PAT-OA-NONFINAL-COPY v1", conflict.Message, StringComparison.Ordinal);
        plan.Validate();
    }

    [Fact(DisplayName = "Unique: one hit beside a rule that cannot be decided plans nothing and names the missing fact")]
    public void Unique_HitBesideUndecided_PlansNothing()
    {
        var plan = Evaluator.Evaluate(NonFinalContext(Variant(NonFinal(), "US-PAT-OA-NONFINAL-SMALL", NeedsUnknownFact)));

        Assert.Empty(plan.Intents);
        var missing = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal(["asset.entitySize"], missing.MissingFacts);
        Assert.Equal("US-PAT-OA-NONFINAL-SMALL", missing.RuleKey);
    }

    [Fact(DisplayName = "Unique: a rule whose test is false does not count as a hit")]
    public void Unique_FalseTest_IsNoHit()
    {
        var other = Variant(NonFinal(), "US-PAT-OA-NONFINAL-DESIGN", r =>
            r["match"]!["tests"] = JsonNode.Parse("""[{ "attr": "asset.ipType", "test": "in", "values": ["DESIGN"] }]"""));

        var plan = Evaluator.Evaluate(NonFinalContext(other));

        Assert.Empty(plan.Diagnostics);
        Assert.All(plan.Intents, i => Assert.Equal("US-PAT-OA-NONFINAL", i.Rule.RuleKey));
        Assert.Equal(4, plan.Intents.Count);
    }

    [Fact(DisplayName = "AC-3: Priority picks the hit with the highest priority")]
    public void Priority_PicksTheHighest()
    {
        var ctx = Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(Rule("A-LOW", "Priority", 10)), Compile(Rule("B-HIGH", "Priority", 30)), Compile(Rule("C-MID", "Priority", 20))]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(4, plan.Intents.Count);
        Assert.All(plan.Intents, i => Assert.Equal("B-HIGH", i.Rule.RuleKey));
    }

    [Fact(DisplayName = "Priority negative: a tie at the top is a conflict (no tie-break is defined)")]
    public void Priority_TieAtTheTop_IsAConflict()
    {
        var ctx = Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(Rule("A", "Priority", 30)), Compile(Rule("B", "Priority", 30)), Compile(Rule("C", "Priority", 5))]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.HitPolicyConflict, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "Priority: an undecided rule above the best hit makes the result uncertain; one below it does not")]
    public void Priority_UndecidedRules()
    {
        var above = Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(Rule("A", "Priority", 10)), Compile(Rule("B", "Priority", 20, NeedsUnknownFact))]);
        var below = Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(Rule("A", "Priority", 10)), Compile(Rule("B", "Priority", 5, NeedsUnknownFact))]);

        var uncertain = Evaluator.Evaluate(above);
        var decided = Evaluator.Evaluate(below);

        Assert.Empty(uncertain.Intents);
        Assert.Equal(["asset.entitySize"], Assert.Single(uncertain.Diagnostics).MissingFacts);
        Assert.Empty(decided.Diagnostics);
        Assert.All(decided.Intents, i => Assert.Equal("A", i.Rule.RuleKey));
    }

    [Fact(DisplayName = "AC-4: Collect returns every hit, in rule key order, whatever order the rules come in")]
    public void Collect_AllHits_StableOrder()
    {
        var rules = new[] { Rule("C", "Collect"), Rule("A", "Collect"), Rule("B", "Collect") };
        var forward = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), rules.Select(Compile)));
        var reversed = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), rules.Reverse().Select(Compile)));

        Assert.Equal(12, forward.Intents.Count);
        Assert.Equal(["A", "B", "C"], forward.Intents.Select(i => i.Rule.RuleKey).Distinct());
        Assert.Equal(PlanJson.Canonical(forward), PlanJson.Canonical(reversed));

        // Members keep their declared order inside each rule.
        Assert.Equal(["ssp", "ext1", "ext2", "bar"], forward.Intents.Take(4).Select(i => i.MemberKey));
    }

    [Fact(DisplayName = "Collect: an undecided rule is reported and the hits still apply")]
    public void Collect_Undecided_IsReported()
    {
        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(Rule("A", "Collect")), Compile(Rule("B", "Collect", edit: NeedsUnknownFact))]));

        Assert.Equal(4, plan.Intents.Count);
        Assert.Equal("B", Assert.Single(plan.Diagnostics).RuleKey);
    }

    [Fact(DisplayName = "Negative: rules of one slot with different hit policies are a conflict")]
    public void MixedPolicies_IsAConflict()
    {
        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(Rule("A", "Collect")), Compile(Rule("B", "Priority", 3))]));

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.HitPolicyConflict, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "Slots: rules in different slots are resolved separately, slot order")]
    public void DifferentSlots_AreIndependent()
    {
        var other = Variant(NonFinal(), "AA-OTHER-SLOT", r => r["slot"] = "AA-SLOT");

        var plan = Evaluator.Evaluate(NonFinalContext(other));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(8, plan.Intents.Count);
        Assert.Equal("AA-OTHER-SLOT", plan.Intents[0].Rule.RuleKey);
    }
}
