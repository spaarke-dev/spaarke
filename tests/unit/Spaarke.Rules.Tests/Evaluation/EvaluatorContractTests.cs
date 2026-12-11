using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// The evaluator's contract (FR-03): a missing fact is reported and never guessed (acceptance criterion 5), identical inputs give
/// byte-identical plans (criterion 6), and every rule type has its evaluator (criterion 7; the stubs were replaced by tasks 108 and 109).
/// </summary>
public sealed class EvaluatorContractTests
{
    private static JsonObject FromFilingDate() => Variant(NonFinal(), "US-PAT-FROM-FILING", r =>
    {
        foreach (var member in r["members"]!.AsArray())
        {
            member!["formula"]![0] = JsonNode.Parse("""{ "op": "anchor", "kind": "assetDate", "fact": "asset.dates.filing" }""");
        }
    });

    [Fact(DisplayName = "AC-5 negative: a missing anchor fact yields a missing-fact diagnostic and no intent, and nothing throws")]
    public void MissingAnchor_IsReported()
    {
        var ctx = Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(FromFilingDate())]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        Assert.Equal(4, plan.Diagnostics.Count);
        Assert.All(plan.Diagnostics, d =>
        {
            Assert.Equal(PlanDiagnosticKind.MissingFact, d.Kind);
            Assert.Equal(["asset.dates.filing"], d.MissingFacts);
            Assert.Equal("US-PAT-FROM-FILING", d.RuleKey);
        });
        Assert.Equal(["ssp", "ext1", "ext2", "bar"], plan.Diagnostics.Select(d => d.MemberKey));
    }

    [Fact(DisplayName = "AC-5 negative: a null anchor fact (a Planned right with no filing date, golden fixture) is also a missing fact")]
    public void NullAnchor_IsReported()
    {
        var ctx = Context(Action(NonFinalAction, Mailed), GoldenFacts("patent-planned-null-facts"), [Compile(FromFilingDate())]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        Assert.All(plan.Diagnostics, d => Assert.Equal(["asset.dates.filing"], d.MissingFacts));
    }

    [Fact(DisplayName = "AC-5 negative: a missing scope fact makes the rule undecided, named, with no intent")]
    public void MissingScopeFact_IsReported()
    {
        var ctx = Context(Action(NonFinalAction, Mailed), Facts([("asset.ipType", FactValue.OfText("PATENT"))]), [Compile(NonFinal())]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        Assert.Equal(["asset.office.st3Code"], Assert.Single(plan.Diagnostics).MissingFacts);
    }

    [Fact(DisplayName = "AC-5 negative: a calendar that is not in the release is a content defect, not a crash")]
    public void UnknownCalendar_IsAContentDefect()
    {
        var rule = Variant(NonFinal(), "US-PAT-NO-CALENDAR", r => r["members"]![0]!["formula"]![2]!["calendar"] = "NOPE");

        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(rule)]));

        Assert.Empty(plan.Intents);
        var defect = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Equal("ssp", defect.MemberKey);
    }

    [Fact(DisplayName = "AC-6: identical inputs give byte-identical plans, run after run")]
    public void IdenticalInputs_IdenticalBytes()
    {
        var first = PlanJson.Canonical(Evaluator.Evaluate(NonFinalContext()));
        var second = PlanJson.Canonical(Evaluator.Evaluate(NonFinalContext()));

        Assert.Equal(first, second);
    }

    [Theory(DisplayName = "AC-6: the plan bytes do not depend on the thread culture")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("tr-TR")]
    public void IdenticalInputs_AnyCulture(string culture)
    {
        var invariant = CultureScope.Run("", () => PlanJson.Canonical(Evaluator.Evaluate(NonFinalContext())));

        Assert.Equal(invariant, CultureScope.Run(culture, () => PlanJson.Canonical(Evaluator.Evaluate(NonFinalContext()))));
    }

    [Fact(DisplayName = "AC-6: the plan bytes do not depend on the order of the rules or the facts")]
    public void IdenticalInputs_AnyOrder()
    {
        var rules = new[] { NonFinal(), Variant(NonFinal(), "AA-SLOT-RULE", r => r["slot"] = "AA"), FromFilingDate() };
        var a = Context(Action(NonFinalAction, Mailed), UsPatent(), rules.Select(Compile));
        var b = Context(Action(NonFinalAction, Mailed), Facts([("asset.ipType", FactValue.OfText("PATENT")), ("asset.office.st3Code", FactValue.OfText("US"))]), rules.Reverse().Select(Compile));

        Assert.Equal(PlanJson.Canonical(Evaluator.Evaluate(a)), PlanJson.Canonical(Evaluator.Evaluate(b)));
    }

    // Task 108 replaced the Watch, FieldDerivation and Notice stubs (their tests: Evaluation/RuleTypes/), task 109 the CycleSchedule
    // stub (its tests: Evaluation/Cycles/, including that no CycleSchedule example or draft throws).
    [Fact(DisplayName = "AC-7: each rule type has its evaluator")]
    public void Stubs_AreTheFourNamed()
    {
        var types = typeof(Evaluator).Assembly.GetTypes()
            .Where(t => t.Namespace == "Spaarke.Rules.Evaluation.RuleTypes" && t.Name.EndsWith("Evaluator", StringComparison.Ordinal))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(["CycleScheduleEvaluator", "DeadlineFamilyEvaluator", "FieldDerivationEvaluator", "NoticeEvaluator", "WatchEvaluator"], types);
    }
}
