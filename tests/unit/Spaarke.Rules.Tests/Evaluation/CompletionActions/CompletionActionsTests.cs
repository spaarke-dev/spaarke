using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using Engine = Spaarke.Rules.Evaluation.CompletionActions;

namespace Spaarke.Rules.Tests.Evaluation.Completions;

/// <summary>
/// Completion Actions and re-entry (task 108; design 8.8, FR-04, FR-07). A renewal Task completed by a person records
/// <c>US.TM.RENEWAL.FILED</c>; that Action advances the term expiry (FieldDerivation) and the next renewal is due on the advanced expiry,
/// not on the old one and not on the completion date. Facts: the golden fixture <c>renewal-due-trademark-us</c> (expiry 2027-02-14;
/// U-15 is open, so the live acceptance waits for the IP read model).
/// </summary>
public sealed class CompletionActionsTests
{
    private const string TaskId = "task-0150-renewal-2";
    private const string Filed = "US.TM.RENEWAL.FILED";

    private static readonly LocalDate CompletedOn = new(2026, 12, 20);

    private static IReadOnlyList<CompiledRule> RenewalRules() =>
        [Compile(TestCatalogs.Rule("rule.us-tm-renewal-term.json")), Compile(TestCatalogs.Rule("rule.us-tm-renewal-next.json"))];

    private static TaskCompletion Renewal(ContentCompletionOutcome outcome, CompletionCause cause = CompletionCause.Person) => new()
    {
        TaskId = TaskId,
        TaskTypeCode = "TM.RENEWAL",
        Outcome = outcome,
        CompletionDate = CompletedOn,
        Cause = cause,
    };

    /// <summary>Evaluates a completion Action with the release catalog, the way a host does (re-entry is the evaluator's, R3b-6).</summary>
    private static OutcomePlan Reenter(EvaluationAction action, IReadOnlyList<CompiledRule> rules, FactSnapshot? facts = null) =>
        Evaluator.Evaluate(Context(action, facts ?? GoldenFacts("renewal-due-trademark-us"), rules, catalog: TestCatalogs.TmRenewal()));

    // ── The renewal chain ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-07: a renewal completed by a person records US.TM.RENEWAL.FILED on the completion date, with a stable id")]
    public void Completed_RecordsTheRenewalFiledAction()
    {
        var decision = Engine.Decide(Renewal(ContentCompletionOutcome.Completed), TestCatalogs.TmRenewal());

        var action = Assert.IsType<EvaluationAction>(decision.Action);
        Assert.Equal(Filed, action.TypeCode);
        Assert.Equal(CompletedOn, action.BaseDate);
        Assert.Null(action.Regarding);
        Assert.Equal(Engine.ActionId(TaskId, ContentCompletionOutcome.Completed, Filed), action.ActionId);
        Assert.Matches("^sha256:[0-9a-f]{64}$", action.ActionId);
        Assert.Contains("US.TM.RENEWAL.FILED", decision.Reason, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-07 acceptance: the completed renewal yields the next renewal due on the new expiry (2037-02-14), not the old one or the completion date")]
    public void Completed_YieldsTheNextRenewalFromTheNewExpiry()
    {
        var action = Engine.Decide(Renewal(ContentCompletionOutcome.Completed), TestCatalogs.TmRenewal()).Action!;

        var plan = Reenter(action, RenewalRules());

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(2, plan.Intents.Count);
        var expiry = Assert.IsType<UpdateFieldIntent>(plan.Intents[0]);
        Assert.Equal("asset.dates.expiry", expiry.Field);
        Assert.Equal("2037-02-14", Iso(expiry.DateValue));
        Assert.Equal(ContentGate.Confirm, expiry.Gate);

        var next = Assert.IsType<CreateTaskIntent>(plan.Intents[1]);
        Assert.Equal("TM.RENEWAL", next.TypeCode);
        Assert.Equal("2037-02-14", Iso(next.DueDate));
        Assert.NotEqual(CompletedOn, next.DueDate);
        Assert.Contains(next.Trace.Facts, f => f.Name == "asset.dates.expiry" && f.Value == "2037-02-14");
        Assert.Equal(IntentId.Compute(action.ActionId, next.Rule, IntentKind.CreateTask, "renewal"), next.IntentId);
    }

    [Fact(DisplayName = "R3b-6: the public Evaluate applies the derivation first, so the renewal-filed Action plans from the new expiry, never the old 2027-02-14")]
    public void Evaluate_RenewalFiled_PlansFromTheNewExpiry()
    {
        var action = Engine.Decide(Renewal(ContentCompletionOutcome.Completed), TestCatalogs.TmRenewal()).Action!;

        // No catalog in the context (the CLI golden suite's call): the derivation still runs first.
        var plan = Evaluator.Evaluate(Context(action, GoldenFacts("renewal-due-trademark-us"), RenewalRules()));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal("2037-02-14", Iso(Assert.IsType<UpdateFieldIntent>(plan.Intents[0]).DateValue));
        var next = plan.Intents.OfType<CreateTaskIntent>().Single();
        Assert.Equal("2037-02-14", Iso(next.DueDate));
        Assert.Contains(next.Trace.Facts, f => f.Name == "asset.dates.expiry" && f.Value == "2037-02-14");
    }

    [Fact(DisplayName = "FR-07 negative: a renewal closed as not applicable records no Action, so no next renewal is planned")]
    public void NotApplicable_YieldsNoNextRenewal()
    {
        var decision = Engine.Decide(Renewal(ContentCompletionOutcome.NotApplicable), TestCatalogs.TmRenewal());

        Assert.Null(decision.Action);
        Assert.Contains("not applicable", decision.Reason, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ad: a renewal closed as not applicable records no Action, also when its Task type has a notPayableAction")]
    public void NotApplicable_RecordsNothing_WithANotPayableAction()
    {
        var catalog = TestCatalogs.TmRenewalWithNotPayable();

        Assert.Equal(TestCatalogs.NotPayable, catalog.FindTaskType("TM.RENEWAL")!.NotPayableActionCode);
        Assert.Null(Engine.Decide(Renewal(ContentCompletionOutcome.NotApplicable), catalog).Action);
        Assert.Null(catalog.FindTaskType("TM.RENEWAL")!.FindOutcome(ContentCompletionOutcome.NotApplicable)!.CompletionActionCode);
        Assert.Equal(Filed, Engine.Decide(Renewal(ContentCompletionOutcome.Completed), catalog).Action!.TypeCode);
    }

    [Fact(DisplayName = "FR-07 negative: abandoning the renewal records the lapse instruction, which starts neither the expiry write nor a next renewal")]
    public void Abandoned_RecordsTheLapseInstructionOnly()
    {
        var action = Engine.Decide(Renewal(ContentCompletionOutcome.Abandoned), TestCatalogs.TmRenewal()).Action!;

        var plan = Reenter(action, RenewalRules());

        Assert.Equal("US.TM.RENEWAL.LAPSE.INSTRUCTED", action.TypeCode);
        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }

    [Theory(DisplayName = "FR-07 negative: a close by the closure group, a recalculation or an Action records nothing")]
    [InlineData(CompletionCause.ClosureGroup)]
    [InlineData(CompletionCause.Recalculation)]
    [InlineData(CompletionCause.Action)]
    public void NonPersonClose_RecordsNothing(CompletionCause cause)
    {
        Assert.Null(Engine.Decide(Renewal(ContentCompletionOutcome.Completed, cause), TestCatalogs.TmRenewal()).Action);
    }

    [Theory(DisplayName = "FR-07 negative: Missed, an outcome declared without an Action, and an outcome not declared record nothing")]
    [InlineData(ContentCompletionOutcome.Missed)]
    [InlineData(ContentCompletionOutcome.Waived)]
    [InlineData(ContentCompletionOutcome.Extended)]
    public void OutcomeWithoutAction_RecordsNothing(ContentCompletionOutcome outcome)
    {
        Assert.Null(Engine.Decide(Renewal(outcome), TestCatalogs.TmRenewal()).Action);
    }

    [Fact(DisplayName = "FR-07 negative: a Task type missing from the catalog release records nothing and says so")]
    public void UnknownTaskType_RecordsNothing()
    {
        var decision = Engine.Decide(Renewal(ContentCompletionOutcome.Completed), TestCatalogs.Empty);

        Assert.Null(decision.Action);
        Assert.Contains("not in the catalog release", decision.Reason, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-07: a block member's completion Action is about the member, so its same-block on-outcome remedies can fire")]
    public void BlockMember_CarriesRegarding()
    {
        var completion = new TaskCompletion
        {
            TaskId = TaskId,
            TaskTypeCode = "TM.RENEWAL",
            Outcome = ContentCompletionOutcome.Completed,
            CompletionDate = CompletedOn,
            Cause = CompletionCause.Person,
            BlockId = "sha256:" + new string('a', 64),
            MemberKey = "renewal",
        };

        var regarding = Engine.Decide(completion, TestCatalogs.TmRenewal()).Action!.Regarding!;

        Assert.Equal("renewal", regarding.MemberKey);
        Assert.Equal(ContentCompletionOutcome.Completed, regarding.Outcome);
        Assert.Throws<ArgumentException>(() => Engine.Decide(
            new TaskCompletion { TaskId = TaskId, TaskTypeCode = "TM.RENEWAL", Outcome = ContentCompletionOutcome.Completed, CompletionDate = CompletedOn, Cause = CompletionCause.Person, MemberKey = "renewal" },
            TestCatalogs.TmRenewal()));
    }

    [Fact(DisplayName = "FR-07: the completion Action id is stable and differs by Task, outcome and Action type")]
    public void ActionId_IsStableAndDistinct()
    {
        var id = Engine.ActionId(TaskId, ContentCompletionOutcome.Completed, Filed);

        Assert.Equal(id, Engine.ActionId(TaskId, ContentCompletionOutcome.Completed, Filed));
        Assert.NotEqual(id, Engine.ActionId("task-other", ContentCompletionOutcome.Completed, Filed));
        Assert.NotEqual(id, Engine.ActionId(TaskId, ContentCompletionOutcome.Abandoned, Filed));
        Assert.NotEqual(id, Engine.ActionId(TaskId, ContentCompletionOutcome.Completed, "US.TM.RENEWAL.LAPSE.INSTRUCTED"));
    }

    // ── Milestone anchors and derived facts ──────────────────────────────────────────────────────────────────────────────

    private static JsonObject RegistrationAnchored() =>
        Variant(TestCatalogs.Rule("rule.us-tm-renewal-next.json"), "XX-TEST-TM-FIRST-RENEWAL", rule =>
        {
            rule["slot"] = "XX-TEST-TM-FIRST-RENEWAL";
            rule["match"]!["trigger"] = "US.TM.REGISTERED";
            rule["members"]![0]!["formula"] = JsonNode.Parse("""[{ "op": "anchor", "kind": "assetDate", "fact": "asset.dates.registration" }, { "op": "plus", "period": "P10Y" }, { "op": "roll", "mode": "none" }]""");
        });

    [Fact(DisplayName = "FR-04 milestone: the registered Action records asset.dates.registration, so a rule anchored on it reads the Action's date")]
    public void Milestone_RecordsItsAssetDate()
    {
        var facts = Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("TRADEMARK")), ("asset.dates.registration", FactValue.Null)]);
        var action = Action("US.TM.REGISTERED", new LocalDate(2027, 3, 1), "action-reg");

        var plan = Reenter(action, [Compile(RegistrationAnchored())], facts);
        var unaware = Evaluator.Evaluate(Context(action, facts, [Compile(RegistrationAnchored())])); // no catalog: no milestone overlay

        Assert.Equal("2037-03-01", Iso(Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents)).DueDate));
        Assert.Equal(["asset.dates.registration"], Assert.Single(unaware.Diagnostics).MissingFacts);
    }

    [Fact(DisplayName = "R3b-5: two derivations that write different expiries plan no write to that field, keep their other writes, and say why")]
    public void ConflictingDerivations_MakeTheFieldUnknown()
    {
        var other = Variant(TestCatalogs.Rule("rule.us-tm-renewal-term.json"), "XX-TEST-TM-RENEWAL-TERM-B", rule =>
        {
            rule["slot"] = "XX-TEST-TM-RENEWAL-TERM-B";
            rule["outcomes"]![0]!["formula"]![1]!["period"] = "P9Y";
            rule["outcomes"]!.AsArray().Add(JsonNode.Parse("""{ "type": "UpdateField", "gate": "Confirm", "field": "asset.status.stageCode", "valueKind": "code", "value": "RENEWED" }"""));
        });
        var action = Engine.Decide(Renewal(ContentCompletionOutcome.Completed), TestCatalogs.TmRenewal()).Action!;

        var plan = Reenter(action, [.. RenewalRules(), Compile(other)]);

        Assert.DoesNotContain(plan.Intents.OfType<UpdateFieldIntent>(), w => w.Field == "asset.dates.expiry");
        Assert.Equal("asset.status.stageCode", Assert.Single(plan.Intents.OfType<UpdateFieldIntent>()).Field);
        Assert.Empty(plan.Intents.OfType<CreateTaskIntent>());
        Assert.Contains(plan.Diagnostics, d => d.Kind == PlanDiagnosticKind.ContentDefect && d.Message.Contains("asset.dates.expiry", StringComparison.Ordinal));
        Assert.Contains(plan.Diagnostics, d => d.Kind == PlanDiagnosticKind.MissingFact && d.RuleKey == "XX-TEST-TM-RENEWAL-NEXT");
    }

    [Fact(DisplayName = "Re-entry: with no milestone, derivation or watch, a catalog changes nothing (same bytes)")]
    public void Evaluate_WithOrWithoutCatalog_SameWhenNothingIsRecorded()
    {
        var ctx = NonFinalContext();
        var withCatalog = Context(ctx.Action, ctx.Facts, ctx.Rules, catalog: TestCatalogs.Empty);

        Assert.Equal(PlanJson.Canonical(Evaluator.Evaluate(ctx)), PlanJson.Canonical(Evaluator.Evaluate(withCatalog)));
    }

    [Fact(DisplayName = "Re-entry: byte-identical plans for the same inputs, whatever order the rules come in")]
    public void Reenter_IsDeterministic()
    {
        var action = Engine.Decide(Renewal(ContentCompletionOutcome.Completed), TestCatalogs.TmRenewal()).Action!;

        var forward = PlanJson.Canonical(Reenter(action, RenewalRules()));
        var reversed = PlanJson.Canonical(Reenter(action, RenewalRules().Reverse().ToList()));

        Assert.Equal(forward, reversed);
        Assert.Equal(forward, PlanJson.Canonical(Reenter(action, RenewalRules())));
    }

    // ── Loop fixtures for task 111 ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Loop fixture (111): a rule recording its own trigger plans it once per evaluation; the cycle is structural, not run here")]
    public void Loop_CreateEventSelf_IsPlannedOncePerEvaluation()
    {
        var facts = Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("TRADEMARK"))]);
        var plan = Reenter(Action("XX.LOOP.EVENT.RECORDED", Mailed), [Compile(TestCatalogs.Rule("loop.create-event-self.json"))], facts);

        var recorded = plan.Intents.OfType<CreateTaskIntent>().Single(i => i.EventKind == PlanEventKind.SystemAction);
        Assert.Equal("XX.LOOP.EVENT.RECORDED", recorded.TypeCode); // its own trigger: an automatic cycle for 111 to report
    }

    [Fact(DisplayName = "Loop fixture (111): a watch whose lapse Action is its own trigger records that Action on lapse")]
    public void Loop_WatchLapseRetriggers()
    {
        var rule = TestCatalogs.Rule("loop.watch-lapse-retriggers.json");
        var block = new OpenBlock { BlockId = BlockKeys.BlockId("action-0001", "XX-TEST-LOOP-WATCH-LAPSE", 1), RuleKey = "XX-TEST-LOOP-WATCH-LAPSE", RuleVersion = 1 };
        var regarding = new ActionRegarding { BlockId = block.BlockId, MemberKey = "watch", Outcome = ContentCompletionOutcome.Missed };
        var facts = Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("TRADEMARK"))]);

        var plan = Evaluator.Evaluate(Context(Action("SYS.TASK.MISSED", Mailed, "action-0002", regarding: regarding), facts, [Compile(rule)], [block], catalog: TestCatalogs.TmRenewal()));

        Assert.Equal("XX.LOOP.WINDOW.LAPSED", plan.Intents.OfType<CreateTaskIntent>().Single().TypeCode);
        Assert.Equal(["XX.LOOP.WINDOW.LAPSED"], ((ActionTypeTrigger)RuleJson.Parse(rule.ToJsonString()).Match.Trigger).Codes);
    }

    [Fact(DisplayName = "Chain fixture (111): the renewal cycle passes through a person's completion (TM.RENEWAL Completed records its own trigger)")]
    public void Chain_RenewalCycleIsPersonGated()
    {
        var next = RuleJson.Parse(TestCatalogs.Rule("rule.us-tm-renewal-next.json").ToJsonString());
        var taskType = TestCatalogs.TmRenewal().FindTaskType(next.Members![0].TaskType)!;

        Assert.Equal([taskType.FindOutcome(ContentCompletionOutcome.Completed)!.CompletionActionCode!], ((ActionTypeTrigger)next.Match.Trigger).Codes);
    }
}
