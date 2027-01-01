using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Issue #4435 (piece 414a): the rules <see cref="ActionRuleLookup.For"/> selects give the byte-identical plan of the whole rule list. Each
/// case is one a narrower selection gets wrong; the golden suites check the same over the committed content.
/// </summary>
public sealed class ActionRuleLookupTests
{
    private const string OtherAction = "US.PAT.OTHER.ACTION";
    private const string NonFinalKey = "US-PAT-OA-NONFINAL";

    [Fact(DisplayName = "4435: rules of other Action types are left out and the plan is the same")]
    public void UnrelatedRules_AreLeftOut()
    {
        var unrelated = Compile(Variant(NonFinal(), "US-PAT-UNRELATED", r => Trigger(r, OtherAction)));
        var selected = SamePlan([unrelated, Compile(NonFinal())], NonFinalAction, [], out var plan);

        Assert.Equal([NonFinalKey], selected.Select(r => r.Document.RuleKey));
        Assert.NotEmpty(plan.Intents.OfType<CreateTaskIntent>()); // the control: the comparison is not between two empty plans
    }

    [Fact(DisplayName = "4435: a version the Action does not trigger still counts: two versions in force are a conflict, never the triggered one alone")]
    public void AnotherVersionsTrigger_StillCounts()
    {
        var second = Compile(Variant(NonFinal(), NonFinalKey, r =>
        {
            r["version"] = 2;
            Trigger(r, OtherAction);
        }));
        var selected = SamePlan([Compile(NonFinal()), second], NonFinalAction, [], out var plan);

        Assert.Equal(2, selected.Count);
        Assert.Empty(plan.Intents);
        Assert.Contains("are all in force", Assert.Single(plan.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "4435: the rule of an open block is selected although the Action does not trigger it, so its block is closed")]
    public void OpenBlockRule_IsSelected()
    {
        var block = new OpenBlock { BlockId = "block-1", RuleKey = NonFinalKey, RuleVersion = 1, BaseDate = Mailed };
        var selected = SamePlan([Compile(NonFinal())], ResponseFiledAction, [block], out var plan);

        Assert.Single(selected);
        Assert.NotEmpty(plan.Intents.OfType<CloseTaskIntent>());
        Assert.Empty(ActionRuleLookup.Build([Compile(NonFinal())]).For(ResponseFiledAction, [], [])); // the control: only the block brings the rule in
    }

    [Fact(DisplayName = "4435: a triggered rule and an open block of another rule are both selected, in list order, and the plan is the same")]
    public void TriggeredRuleAndAnotherRulesBlock_AreBothSelected()
    {
        const string blockKey = "US-PAT-A-BLOCK";
        var ofTheBlock = Compile(Variant(NonFinal(), blockKey, r => Trigger(r, OtherAction)));
        var closedByTheAction = Compile(Variant(NonFinal(), "US-PAT-Z-FILED", r => Trigger(r, ResponseFiledAction)));
        var block = new OpenBlock { BlockId = "block-1", RuleKey = blockKey, RuleVersion = 1, BaseDate = Mailed };

        var selected = SamePlan([closedByTheAction, Compile(NonFinal()), ofTheBlock], ResponseFiledAction, [block], out var plan);

        Assert.Equal(["US-PAT-Z-FILED", blockKey], selected.Select(r => r.Document.RuleKey));
        Assert.NotEmpty(plan.Intents.OfType<CreateTaskIntent>());
        Assert.NotEmpty(plan.Intents.OfType<CloseTaskIntent>());
    }

    [Fact(DisplayName = "4435: an open block of a rule the release does not have gives the same plan, with the evaluator's own report")]
    public void OpenBlockOfAnUnknownRule_IsReportedTheSame()
    {
        var block = new OpenBlock { BlockId = "block-1", RuleKey = "NO-SUCH-RULE", RuleVersion = 1, BaseDate = Mailed };
        Assert.Single(SamePlan([Compile(NonFinal())], NonFinalAction, [block], out var plan));

        Assert.NotEmpty(plan.Diagnostics);
    }

    [Fact(DisplayName = "4435: a rule of another office whose governing date is missing is still reported, as with every rule")]
    public void OutOfScopeRuleWithAMissingGoverningDate_IsKept()
    {
        var elsewhere = Compile(Variant(NonFinal(), "EP-PAT-ELSEWHERE", r =>
        {
            r["scope"]!["offices"] = new JsonArray("EP");
            r["governingDate"] = JsonNode.Parse("""{ "kind": "assetDate", "fact": "asset.dates.grant" }""");
        }));
        Assert.Equal(2, SamePlan([Compile(NonFinal()), elsewhere], NonFinalAction, [], out var plan).Count);

        Assert.Contains(plan.Diagnostics, d => d.RuleKey == "EP-PAT-ELSEWHERE");
    }

    [Theory(DisplayName = "4435 with 405k: a renewal rule that matches nothing is reported the same, alone and beside one of its slot that applies")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ARenewalRuleThatMatchesNothing_IsReportedTheSame(bool withOneThatApplies, bool reported)
    {
        var utility = ExampleRule("rule.valid.cycle-schedule.json");
        Trigger(utility, NonFinalAction);
        var design = Variant(utility, "US-PAT-MAINTENANCE-DESIGN", r => r["match"]!["tests"]![0]!["values"] = new JsonArray("DESIGN"));
        var elsewhere = Variant(utility, "US-PAT-MAINTENANCE-OTHER", r => Trigger(r, OtherAction));
        CompiledRule[] rules = withOneThatApplies ? [Compile(utility), Compile(design), Compile(elsewhere)] : [Compile(utility), Compile(elsewhere)];

        var selected = SamePlan(rules, NonFinalAction, [], out var plan, ("asset.filingType.subtypeCode", FactValue.OfText("DESIGN")));

        Assert.Equal(rules.Length - 1, selected.Count);
        Assert.Equal(reported, plan.Diagnostics.Any(d => d.Kind == PlanDiagnosticKind.RuleNotMatched));
    }

    [Theory(DisplayName = "405ad: a rule with a list of triggers answers each of its Actions, with the plan it has under every rule")]
    [InlineData(OtherAction)]
    [InlineData(NonFinalAction)]
    public void ListRule_AnswersEachOfItsActions(string actionType)
    {
        var rule = Compile(Variant(NonFinal(), NonFinalKey, r => r["match"]!["trigger"] = new JsonArray(OtherAction, NonFinalAction)));
        var elsewhere = Compile(Variant(NonFinal(), "US-PAT-UNRELATED", r => Trigger(r, "US.PAT.A.THIRD.ACTION")));

        var selected = SamePlan([elsewhere, rule], actionType, [], out var plan);

        Assert.Equal([NonFinalKey], selected.Select(r => r.Document.RuleKey));
        Assert.NotEmpty(plan.Intents.OfType<CreateTaskIntent>());
    }

    [Fact(DisplayName = "405ad: a rule with a list of triggers does not answer an Action its list does not name")]
    public void ListRule_DoesNotAnswerAThirdAction()
    {
        var rule = Compile(Variant(NonFinal(), NonFinalKey, r => r["match"]!["trigger"] = new JsonArray(OtherAction, NonFinalAction)));

        Assert.Empty(SamePlan([rule], "US.PAT.A.THIRD.ACTION", [], out var plan));

        Assert.Empty(plan.Intents);
    }

    [Fact(DisplayName = "408b-2: the rule of a block with a left-out Task is selected although the block is not open and the Action does not trigger it")]
    public void RuleOfABlockWithALeftOutTask_IsSelected()
    {
        const string later = "US.PAT.INTERVIEW.HELD";
        CompiledRule[] rules = [Compile(Variant(NonFinal(), NonFinalKey, r => r["members"]![1]!["activation"] = JsonNode.Parse("{ \"on\": \"action\", \"actionTypeCode\": \"" + later + "\" }")))];
        LeftOutBlock[] leftOut = [new() { BlockId = "block-1", RuleKey = NonFinalKey, RuleVersion = 1, Members = [new LeftOutMember { MemberKey = "bar" }] }];
        OutcomePlan Plan(IReadOnlyList<CompiledRule> read) => Evaluator.Evaluate(Context(Action(later, Mailed), UsPatent(), read, leftOut: leftOut));

        var selected = ActionRuleLookup.Build(rules).For(later, [], leftOut);

        Assert.Single(selected);
        Assert.Equal(PlanDiagnosticKind.LeftOutByPerson, Assert.Single(Plan(rules).Diagnostics).Kind);
        Assert.Equal(PlanJson.Canonical(Plan(rules)), PlanJson.Canonical(Plan(selected)));
        Assert.Empty(ActionRuleLookup.Build(rules).For(later, [], [])); // the control: only the left-out Task brings the rule in
    }

    [Fact(DisplayName = "4435 (negative): an unknown Action type selects nothing, and an empty one is refused")]
    public void UnknownAndEmptyActionType()
    {
        var lookup = ActionRuleLookup.Build([Compile(NonFinal())]);

        Assert.Empty(lookup.For("NO.SUCH.ACTION", [], []));
        Assert.Throws<ArgumentException>(() => lookup.For(string.Empty, [], []));
        Assert.Throws<ArgumentNullException>(() => lookup.For("NO.SUCH.ACTION", [], null!));
    }

    private static void Trigger(JsonObject rule, string code) => rule["match"]!["trigger"] = code;

    /// <summary>Evaluates with every rule and with the selected ones, asserts the same plan bytes, and returns the selection.</summary>
    private static IReadOnlyList<CompiledRule> SamePlan(CompiledRule[] rules, string actionType, OpenBlock[] blocks, out OutcomePlan plan, params (string Name, FactValue Value)[] facts)
    {
        var selected = ActionRuleLookup.Build(rules).For(actionType, blocks, []);
        plan = Evaluator.Evaluate(Context(Action(actionType, Mailed), UsPatent(facts), rules, blocks));
        var narrowed = Evaluator.Evaluate(Context(Action(actionType, Mailed), UsPatent(facts), selected, blocks));

        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(narrowed));
        return selected;
    }
}
