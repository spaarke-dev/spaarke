using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Remedies (design 6.2: on a member's outcome, on a miss, on a new Action) in an open block, and the notification fiction in the
/// place the rule gives it (task 107 working decision on OQ-104-1, owner to confirm).
/// </summary>
public sealed class RemedyAndFictionTests
{
    private const string EpAction = "EP.PAT.EXAM.ART94_3.P2M.RECEIVED";

    private static JsonObject EpArt94() =>
        JsonNode.Parse(SpikeRule("EP-PCT/EP-PAT-ART94-3-P2M.json").ToJsonString().Replace("\"calendar\":\"EPO\"", "\"calendar\":\"FIX-EPO\"", StringComparison.Ordinal))!.AsObject();

    private static FactSnapshot EpPatent(params (string, FactValue)[] extra) =>
        Facts([("asset.office.st3Code", FactValue.OfText("EP")), ("asset.ipType", FactValue.OfText("PATENT")), .. extra]);

    [Fact(DisplayName = "Trigger: an EP Art. 94(3) communication creates only the trigger tier; the outcome-activated tiers wait")]
    public void EpTrigger_CreatesOnlyTheTriggerTier()
    {
        var plan = Evaluator.Evaluate(Context(Action(EpAction, Mailed), EpPatent(), [Compile(EpArt94())]));

        var ssp = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal("ssp", ssp.MemberKey);
        Assert.Equal("2027-01-30", Iso(ssp.ComputedDate));
        Assert.Null(ssp.FinalDueDate); // the bar is a remedy here, not yet created
    }

    [Fact(DisplayName = "Remedy on outcome: ssp Extended adds ext1, counted from the block's communication date, in the same block")]
    public void OutcomeExtended_AddsTheNextTier()
    {
        var blockId = BlockKeys.BlockId("action-0001", "EP-PAT-ART94-3-P2M", 1);
        var block = new OpenBlock
        {
            BlockId = blockId,
            RuleKey = "EP-PAT-ART94-3-P2M",
            RuleVersion = 1,
            BaseDate = Mailed,
            Members = [new OpenBlockMember { MemberKey = "ssp", ComputedDue = new LocalDate(2027, 1, 30), DueDate = new LocalDate(2027, 2, 1) }],
        };
        var regarding = new ActionRegarding { BlockId = blockId, MemberKey = "ssp", Outcome = ContentCompletionOutcome.Extended };
        var ctx = Context(Action("SYS.TASK.EXTENDED", new LocalDate(2027, 1, 20), "action-0002", regarding: regarding), EpPatent(), [Compile(EpArt94())], [block]);

        var plan = Evaluator.Evaluate(ctx);

        var ext1 = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(blockId + "/ext1", ext1.MemberKey); // remedies are keyed by block (R3b-1)
        Assert.Equal(blockId, ext1.BlockId);
        Assert.Equal("2027-02-28", Iso(ext1.ComputedDate));
        Assert.Equal("block.baseDate", ext1.Trace.Steps[0].Argument);
        Assert.Equal("anchor 2026-11-30", ext1.Trace.Steps[0].Render());
        Assert.Equal(IntentId.Compute("action-0002", ext1.Rule, IntentKind.CreateTask, blockId + "/ext1"), ext1.IntentId);
    }

    [Fact(DisplayName = "Remedy negative: a remedy already in the block is not planned again; another outcome activates nothing")]
    public void Remedy_ExistingOrOtherOutcome_PlansNothing()
    {
        var blockId = BlockKeys.BlockId("action-0001", "EP-PAT-ART94-3-P2M", 1);
        var members = new[] { new OpenBlockMember { MemberKey = "ssp" }, new OpenBlockMember { MemberKey = "ext1" } };
        var block = new OpenBlock { BlockId = blockId, RuleKey = "EP-PAT-ART94-3-P2M", RuleVersion = 1, BaseDate = Mailed, Members = members };
        var extended = new ActionRegarding { BlockId = blockId, MemberKey = "ssp", Outcome = ContentCompletionOutcome.Extended };
        var completed = new ActionRegarding { BlockId = blockId, MemberKey = "ssp", Outcome = ContentCompletionOutcome.Completed };

        var again = Evaluator.Evaluate(Context(Action("SYS.TASK.EXTENDED", Mailed, "action-0002", regarding: extended), EpPatent(), [Compile(EpArt94())], [block]));
        var other = Evaluator.Evaluate(Context(Action("SYS.TASK.COMPLETED", Mailed, "action-0003", regarding: completed), EpPatent(), [Compile(EpArt94())], [block]));

        Assert.Empty(again.Intents);
        Assert.Empty(other.Intents);
    }

    [Fact(DisplayName = "Remedy negative: a remedy on an outcome with no block base date names the missing fact")]
    public void Remedy_NoBlockBaseDate_IsMissing()
    {
        var blockId = BlockKeys.BlockId("action-0001", "EP-PAT-ART94-3-P2M", 1);
        var block = new OpenBlock { BlockId = blockId, RuleKey = "EP-PAT-ART94-3-P2M", RuleVersion = 1, Members = [new OpenBlockMember { MemberKey = "ssp" }] };
        var regarding = new ActionRegarding { BlockId = blockId, MemberKey = "ssp", Outcome = ContentCompletionOutcome.Extended };

        var plan = Evaluator.Evaluate(Context(Action("SYS.TASK.EXTENDED", Mailed, "action-0002", regarding: regarding), EpPatent(), [Compile(EpArt94())], [block]));

        Assert.Empty(plan.Intents);
        Assert.Equal(["block.baseDate"], Assert.Single(plan.Diagnostics).MissingFacts);
    }

    private static JsonObject NonFinalWithRemedies() => Variant(NonFinal(), "US-PAT-OA-NONFINAL", r =>
    {
        var members = r["members"]!.AsArray();
        members.Add(JsonNode.Parse("""
            { "key": "revive", "taskType": "PAT.PETITION.REVIVE", "class": "Recommended", "closureGroup": "RESPONSE", "closeMode": "confirm",
              "activation": { "on": "missed", "member": "bar" }, "gate": "Confirm",
              "formula": [ { "op": "anchor", "kind": "memberDate", "member": "bar", "date": "due", "basis": "rolled" }, { "op": "plus", "period": "P2M" }, { "op": "roll", "mode": "none" } ] }
            """));
        members.Add(JsonNode.Parse("""
            { "key": "report", "taskType": "PAT.REPORT.CLIENT", "class": "Optional", "closureGroup": "RESPONSE", "closeMode": "quick",
              "activation": { "on": "action", "actionTypeCode": "US.PAT.INTERVIEW.HELD" }, "gate": "Auto",
              "formula": [ { "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ] }
            """));
    });

    [Fact(DisplayName = "Remedy on miss: the TaskMissed Action about the bar adds the revival Task from the bar's rolled due date")]
    public void Missed_AddsTheRevival()
    {
        var blockId = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1);
        var block = new OpenBlock
        {
            BlockId = blockId,
            RuleKey = "US-PAT-OA-NONFINAL",
            RuleVersion = 1,
            BaseDate = Mailed,
            Members = [new OpenBlockMember { MemberKey = "bar", ComputedDue = new LocalDate(2027, 5, 30), DueDate = new LocalDate(2027, 6, 1) }],
        };
        var missed = new ActionRegarding { BlockId = blockId, MemberKey = "bar", Outcome = ContentCompletionOutcome.Missed };

        var plan = Evaluator.Evaluate(Context(Action("SYS.TASK.MISSED", new LocalDate(2027, 6, 2), "action-0009", regarding: missed), UsPatent(), [Compile(NonFinalWithRemedies())], [block]));

        var revive = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(blockId + "/revive", revive.MemberKey);
        Assert.Equal("2027-08-01", Iso(revive.DueDate));
        Assert.Equal("the rule does not roll this date", revive.RollReason);
        Assert.Equal(ContentGate.Confirm, revive.Gate);
    }

    [Fact(DisplayName = "Remedy on a new Action: the Action's own base date anchors the remedy")]
    public void NewAction_AnchorsOnItsBaseDate()
    {
        var blockId = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1);
        var block = new OpenBlock { BlockId = blockId, RuleKey = "US-PAT-OA-NONFINAL", RuleVersion = 1, BaseDate = Mailed };

        var plan = Evaluator.Evaluate(Context(Action("US.PAT.INTERVIEW.HELD", new LocalDate(2027, 1, 12), "action-0010"), UsPatent(), [Compile(NonFinalWithRemedies())], [block]));

        var report = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(blockId + "/report", report.MemberKey);
        Assert.Equal("2027-01-26", Iso(report.DueDate));
        Assert.Equal("action.baseDate", report.Trace.Steps[0].Argument);
        Assert.Equal("anchor 2027-01-12", report.Trace.Steps[0].Render());
    }

    [Fact(DisplayName = "R3b-1: an on-action remedy fires once per open block of its rule version, keyed by block, and the plan is valid")]
    public void ActionRemedy_TwoOpenBlocks_OneIntentPerBlock()
    {
        var first = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1);
        var second = BlockKeys.BlockId("action-0005", "US-PAT-OA-NONFINAL", 1);
        var blocks = new[] { first, second }
            .Select(id => new OpenBlock { BlockId = id, RuleKey = "US-PAT-OA-NONFINAL", RuleVersion = 1, BaseDate = Mailed })
            .ToList();

        var plan = Evaluator.Evaluate(Context(Action("US.PAT.INTERVIEW.HELD", new LocalDate(2027, 1, 12), "action-0010"), UsPatent(), [Compile(NonFinalWithRemedies())], blocks));

        Assert.Empty(plan.Diagnostics);
        var reports = plan.Intents.Cast<CreateTaskIntent>().ToList();
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), reports.Select(r => r.BlockId));
        Assert.All(reports, r =>
        {
            Assert.Equal(r.BlockId + "/report", r.MemberKey);
            Assert.Equal("2027-01-26", Iso(r.DueDate));
            Assert.Equal(IntentId.Compute("action-0010", r.Rule, IntentKind.CreateTask, r.BlockId + "/report"), r.IntentId);
        });
        Assert.NotEqual(reports[0].IntentId, reports[1].IntentId);
    }

    [Fact(DisplayName = "R3b-1: a remedy the host stamped with its block-qualified key is already in the block and is not planned again")]
    public void ActionRemedy_StampedWithBlockKey_IsNotPlannedAgain()
    {
        var blockId = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1);
        var block = new OpenBlock
        {
            BlockId = blockId,
            RuleKey = "US-PAT-OA-NONFINAL",
            RuleVersion = 1,
            BaseDate = Mailed,
            Members = [new OpenBlockMember { MemberKey = blockId + "/report" }],
        };

        var plan = Evaluator.Evaluate(Context(Action("US.PAT.INTERVIEW.HELD", new LocalDate(2027, 1, 12), "action-0010"), UsPatent(), [Compile(NonFinalWithRemedies())], [block]));

        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }

    // ── notification fiction (OQ-104-1 working decision: the step runs where the rule puts it) ───────────────────────────

    private static JsonObject FictionRule(bool excessAfterPeriod) => Variant(EpArt94(), "EP-PAT-FICTION-TEST", r =>
    {
        var plus = JsonNode.Parse("""{ "op": "plus", "period": "P6M" }""");
        var fiction = JsonNode.Parse("""{ "op": "notificationFiction", "fiction": "EPO.R126", "calendar": "FIX-EPO" }""");
        var formula = new JsonArray(JsonNode.Parse("""{ "op": "anchor", "kind": "actionBaseDate" }"""));
        formula.Add(excessAfterPeriod ? plus : fiction);
        formula.Add(excessAfterPeriod ? fiction : plus);
        formula.Add(JsonNode.Parse("""{ "op": "roll", "mode": "forward", "calendar": "FIX-EPO" }"""));
        r["members"] = new JsonArray(JsonNode.Parse("""{ "key": "due", "taskType": "PAT.RESP.OA", "class": "Mandatory", "closureGroup": "RESPONSE", "closeMode": "confirm", "activation": { "on": "trigger" }, "gate": "Auto", "formula": [] }"""));
        r["members"]![0]!["formula"] = formula;
    });

    private static CreateTaskIntent Fiction(bool excessAfterPeriod, string documentDate, string? receivedDate)
    {
        var actionFacts = receivedDate is null ? FactSnapshot.Empty : Facts([("action.receivedDate", FactValue.OfDate(Date(receivedDate)))]);
        var plan = Evaluator.Evaluate(Context(Action(EpAction, Date(documentDate), facts: actionFacts), EpPatent(), [Compile(FictionRule(excessAfterPeriod))]));
        Assert.Empty(plan.Diagnostics);
        return Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
    }

    [Fact(DisplayName = "OQ-104-1 worked example: dated 2024-08-28, received 2024-09-07, 6 months: the excess after the period gives 2025-03-03")]
    public void ExcessAfterThePeriod_WorkedExample()
    {
        var task = Fiction(excessAfterPeriod: true, "2024-08-28", "2024-09-07");

        Assert.Equal("2025-03-03", Iso(task.ComputedDate));
        Assert.Equal("2025-03-03", Iso(task.DueDate));
        Assert.Equal(
            ["anchor 2024-08-28", "plus P6M -> 2025-02-28", "received 10 days after the date: excess 3 days -> 2025-03-03"],
            task.Trace.Steps.Select(s => s.Render()));
        var fiction = task.Trace.Steps[2].Fiction!;
        Assert.Equal("documentDateWithExcessExtension", NotificationFictionKindName(fiction.Kind));
        Assert.Contains(task.Trace.Facts, f => f.Name == "action.receivedDate" && f.Value == "2024-09-07");
    }

    [Fact(DisplayName = "OQ-104-1 worked example: the same excess applied directly after the anchor (the RV033 order) gives 2025-02-28")]
    public void ExcessBeforeThePeriod_GivesTheOtherDate()
    {
        var task = Fiction(excessAfterPeriod: false, "2024-08-28", "2024-09-07");

        Assert.Equal("2025-02-28", Iso(task.ComputedDate));
    }

    [Fact(DisplayName = "Fiction: the ten-day rule directly after the anchor (golden case-019 trace)")]
    public void TenDayRule_AfterTheAnchor()
    {
        var rule = Variant(FictionRule(excessAfterPeriod: false), "EP-PAT-FICTION-TEST", r => r["members"]![0]!["formula"]![2]!["period"] = "P4M");
        var plan = Evaluator.Evaluate(Context(Action(EpAction, Date("2023-10-27")), EpPatent(), [Compile(rule)]));

        var task = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(["anchor 2023-10-27", "10-day fiction -> deemed 2023-11-06", "plus P4M -> 2024-03-06"], task.Trace.Steps.Take(3).Select(s => s.Render()));
    }

    [Fact(DisplayName = "Fiction negative: an excess fiction with no receipt date names action.receivedDate and plans nothing")]
    public void ExcessFiction_NoReceipt_IsMissing()
    {
        var plan = Evaluator.Evaluate(Context(Action(EpAction, Date("2024-08-28")), EpPatent(), [Compile(FictionRule(excessAfterPeriod: true))]));

        Assert.Empty(plan.Intents);
        Assert.Equal(["action.receivedDate"], Assert.Single(plan.Diagnostics).MissingFacts);
    }

    private static string NotificationFictionKindName(Spaarke.Rules.Calendars.NotificationFictionKind kind) =>
        kind == Spaarke.Rules.Calendars.NotificationFictionKind.DocumentDateWithExcessExtension ? "documentDateWithExcessExtension" : "documentDatePlusDays";
}
