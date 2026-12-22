using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using Spaarke.Rules.Tests.Evaluation.Completions;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation.RuleTypes;

/// <summary>
/// Watch rules (design 6.3, task 108): the trigger plans one "expected by / lapses on" item at the rule's offset; a confirming Action
/// closes it as confirmed; the lapse (TaskMissed about the item) closes it as lapsed and records the lapse Action as a system Action.
/// The rule is the schema example <c>rule.valid.watch.json</c> (Hague refusal window, a per-office parameter of one year for the US).
/// </summary>
public sealed class WatchEvaluatorTests
{
    private const string Trigger = "WO.DES.IR.PUBLISHED";
    private const string Confirming = "WO.DES.GRANT_STATEMENT.RECEIVED";
    private const string LapseAction = "SYS.HAGUE.REFUSAL_PERIOD.LAPSED";
    private const string RuleKey = "US-DES-HAGUE-REFUSAL-WINDOW";

    private static readonly LocalDate Published = new(2026, 3, 2);

    private static JsonObject Watch() => ExampleRule("rule.valid.watch.json");

    private static IReadOnlyList<ParametersDocument> TreatyPeriods() =>
    [
        ParametersLoader.Load(File.ReadAllText(RepoPath("content", "docketing", "schema", "examples", "parameters.valid.treaty-periods.json"))).Value!,
    ];

    private static FactSnapshot HagueDesign() => Facts(
    [
        ("asset.office.st3Code", FactValue.OfText("US")),
        ("asset.ipType", FactValue.OfText("DESIGN")),
        ("asset.filingType.routeCode", FactValue.OfText("HAGUE_DESIGNATION")),
    ]);

    private static EvaluationContext TriggerContext(JsonObject rule, FactSnapshot? facts = null) =>
        Context(Action(Trigger, Published), facts ?? HagueDesign(), [Compile(rule)], parameters: TreatyPeriods());

    private static OpenBlock OpenWatch() => new()
    {
        BlockId = BlockKeys.BlockId("action-0001", RuleKey, 1),
        RuleKey = RuleKey,
        RuleVersion = 1,
        BaseDate = Published,
        Members = [new OpenBlockMember { MemberKey = "watch", ComputedDue = new LocalDate(2027, 3, 2), DueDate = new LocalDate(2027, 3, 2) }],
    };

    private static OutcomePlan Later(EvaluationAction action, JsonObject? rule = null) =>
        Evaluator.Evaluate(Context(action, HagueDesign(), [Compile(rule ?? Watch())], [OpenWatch()], TreatyPeriods(), TestCatalogs.Empty));

    [Fact(DisplayName = "Watch: the trigger plans the watch item at the stated offset (published + the US refusal period of one year)")]
    public void Trigger_PlansTheItemAtTheOffset()
    {
        var plan = Evaluator.Evaluate(TriggerContext(Watch()));

        var item = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Empty(plan.Diagnostics);
        Assert.Equal("watch", item.MemberKey);
        Assert.Equal(PlanEventKind.Task, item.EventKind);
        Assert.Equal("DES.HAGUE.REFUSAL.WATCH", item.TypeCode);
        Assert.Equal("2027-03-02", Iso(item.ComputedDate));
        Assert.Equal("2027-03-02", Iso(item.DueDate)); // roll none: the lapses-on date is the computed date
        Assert.Equal(ContentTaskClass.Recommended, item.TaskClass);
        Assert.Equal(ContentCloseMode.Quick, item.CloseMode);
        Assert.Equal(ContentGate.Auto, item.Gate);
        Assert.Equal(BlockKeys.BlockId("action-0001", RuleKey, 1), item.BlockId);
        Assert.Equal(IntentId.Compute("action-0001", item.Rule, IntentKind.CreateTask, "watch"), item.IntentId);
        Assert.Contains(item.Trace.Steps, s => s.Argument == "HAGUE.REFUSAL_PERIOD" || s.Render().Contains("P1Y", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Watch: the trigger also plans the rule's outcomes (CreateEvent, CloseEvent) after the item, in declared order")]
    public void Trigger_PlansOutcomesAfterTheItem()
    {
        var rule = Watch();
        rule["outcomes"] = JsonNode.Parse("""
            [
              { "type": "CreateEvent", "gate": "Auto", "eventKind": "SystemAction", "actionTypeCode": "SYS.HAGUE.WATCH.STARTED" },
              { "type": "CloseEvent", "gate": "Confirm", "taskTypes": ["DES.HAGUE.PUBLICATION.CHECK"], "closeOutcome": "Completed" }
            ]
            """);

        var plan = Evaluator.Evaluate(TriggerContext(rule));

        Assert.Equal(["watch", "SYS.HAGUE.WATCH.STARTED", "close:DES.HAGUE.PUBLICATION.CHECK"], plan.Intents.Select(i => i.MemberKey));
        var started = Assert.IsType<CreateTaskIntent>(plan.Intents[1]);
        Assert.Equal(PlanEventKind.SystemAction, started.EventKind);
        Assert.Equal(Published, started.BaseDate);
        var close = Assert.IsType<CloseTaskIntent>(plan.Intents[2]);
        Assert.Equal(ContentCompletionOutcome.Completed, close.Outcome);
    }

    [Fact(DisplayName = "Watch negative: a missing anchor fact plans nothing of the rule and names the fact")]
    public void Trigger_MissingAnchor_PlansNothing()
    {
        var rule = Watch();
        rule["watch"]!["formula"] = JsonNode.Parse("""[{ "op": "anchor", "kind": "assetDate", "fact": "asset.dates.registration" }, { "op": "plus", "period": "P1Y" }, { "op": "roll", "mode": "none" }]""");

        var plan = Evaluator.Evaluate(TriggerContext(rule));

        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, diagnostic.Kind);
        Assert.Equal(["asset.dates.registration"], diagnostic.MissingFacts);
        Assert.Equal("watch", diagnostic.MemberKey);
    }

    [Fact(DisplayName = "Watch negative: an outcome type a Watch may not use is a content defect and the item is not planned either")]
    public void Trigger_ForeignOutcome_PlansNothing()
    {
        var rule = Watch();
        rule["outcomes"] = JsonNode.Parse("""[{ "type": "Notify", "gate": "Auto", "template": "T", "recipientRole": "assignedAttorney1", "channel": "inApp" }]""");

        var plan = Evaluator.Evaluate(TriggerContext(rule));

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "Watch: a confirming Action closes the open item as confirmed (Completed), automatically for a quick close")]
    public void ConfirmingAction_ClosesAsConfirmed()
    {
        var plan = Later(Action(Confirming, new LocalDate(2026, 9, 1), "action-0002"));

        var close = Assert.IsType<CloseTaskIntent>(Assert.Single(plan.Intents));
        Assert.Empty(plan.Diagnostics);
        Assert.Equal(OpenWatch().BlockId + "/watch/confirmed", close.MemberKey);
        Assert.Equal(ContentCompletionOutcome.Completed, close.Outcome);
        Assert.Equal(["DES.HAGUE.REFUSAL.WATCH"], close.TaskTypes);
        Assert.Equal(ContentGate.Auto, close.Gate);
        Assert.Equal(RuleKey, close.Rule.RuleKey);
    }

    [Fact(DisplayName = "Watch: the lapse (TaskMissed about the item) closes it as lapsed and records the lapse Action as a system Action")]
    public void Lapse_ClosesAndRecordsTheLapseAction()
    {
        var lapsedOn = new LocalDate(2027, 3, 3);
        var regarding = new ActionRegarding { BlockId = OpenWatch().BlockId, MemberKey = "watch", Outcome = ContentCompletionOutcome.Missed };

        var plan = Later(Action("SYS.TASK.MISSED", lapsedOn, "action-0003", regarding: regarding));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(2, plan.Intents.Count);
        var close = Assert.IsType<CloseTaskIntent>(plan.Intents[0]);
        Assert.Equal(OpenWatch().BlockId + "/watch/lapsed", close.MemberKey);
        Assert.Equal(ContentCompletionOutcome.NotApplicable, close.Outcome);
        var lapse = Assert.IsType<CreateTaskIntent>(plan.Intents[1]);
        Assert.Equal(PlanEventKind.SystemAction, lapse.EventKind);
        Assert.Equal(LapseAction, lapse.TypeCode);
        Assert.Equal(lapsedOn, lapse.BaseDate);
        Assert.Equal(OpenWatch().BlockId, lapse.BlockId);
        Assert.Null(lapse.DueDate);
    }

    [Fact(DisplayName = "Task 421: the watch's assignee roles ride on the watch Task, never on the lapse system Action")]
    public void Assignees_RideOnTheTaskOnly()
    {
        var rule = Watch();
        rule["watch"]!["assignees"] = JsonNode.Parse("{\"assignedTo\":\"assignedToInternal\",\"assignedTo2\":\"assignedParalegal1\"}");

        var item = Assert.IsType<CreateTaskIntent>(Assert.Single(Evaluator.Evaluate(TriggerContext(rule)).Intents));
        Assert.Equal(RuleAssigneeRole.AssignedToInternal, item.Assignees!.AssignedTo);
        Assert.Null(item.Assignees.AssignedTo1);
        Assert.Equal(RuleAssigneeRole.AssignedParalegal1, item.Assignees.AssignedTo2);

        var regarding = new ActionRegarding { BlockId = OpenWatch().BlockId, MemberKey = "watch", Outcome = ContentCompletionOutcome.Missed };
        var lapsePlan = Later(Action("SYS.TASK.MISSED", new LocalDate(2027, 3, 3), "action-0003", regarding: regarding), rule);
        var lapse = Assert.Single(lapsePlan.Intents.OfType<CreateTaskIntent>());
        Assert.Equal(PlanEventKind.SystemAction, lapse.EventKind);
        Assert.Null(lapse.Assignees);
        lapsePlan.Validate();
    }

    [Fact(DisplayName = "Watch: with no lapse Action the lapse only closes the item")]
    public void Lapse_WithoutLapseAction_OnlyCloses()
    {
        var rule = Watch();
        rule["watch"]!.AsObject().Remove("lapseAction");
        var regarding = new ActionRegarding { BlockId = OpenWatch().BlockId, MemberKey = "watch", Outcome = ContentCompletionOutcome.Missed };

        var plan = Later(Action("SYS.TASK.MISSED", new LocalDate(2027, 3, 3), "action-0003", regarding: regarding), rule);

        Assert.IsType<CloseTaskIntent>(Assert.Single(plan.Intents));
    }

    [Fact(DisplayName = "Watch negative: an unrelated Action, or a miss about another block, leaves the open item alone")]
    public void UnrelatedAction_LeavesTheItem()
    {
        var other = new ActionRegarding { BlockId = "sha256:" + new string('0', 64), MemberKey = "watch", Outcome = ContentCompletionOutcome.Missed };

        Assert.Empty(Later(Action("WO.DES.IR.RENEWED", new LocalDate(2026, 9, 1), "action-0004")).Intents);
        Assert.Empty(Later(Action("SYS.TASK.MISSED", new LocalDate(2027, 3, 3), "action-0005", regarding: other)).Intents);
    }

    [Fact(DisplayName = "Watch: the same inputs give byte-identical plans, on the trigger and on a lapse")]
    public void Deterministic()
    {
        var regarding = new ActionRegarding { BlockId = OpenWatch().BlockId, MemberKey = "watch", Outcome = ContentCompletionOutcome.Missed };
        var lapse = Action("SYS.TASK.MISSED", new LocalDate(2027, 3, 3), "action-0003", regarding: regarding);

        Assert.Equal(PlanJson.Canonical(Evaluator.Evaluate(TriggerContext(Watch()))), PlanJson.Canonical(Evaluator.Evaluate(TriggerContext(Watch()))));
        Assert.Equal(PlanJson.Canonical(Later(lapse)), PlanJson.Canonical(Later(lapse)));
    }
}
