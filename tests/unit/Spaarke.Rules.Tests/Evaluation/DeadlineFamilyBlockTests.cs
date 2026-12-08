using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// The task 004 non-final rejection block (US-PAT-OA-NONFINAL) through the evaluator (acceptance criterion 1), its close by the
/// response-filed Action (closedByAction), and the block rules of design 6.2.
/// </summary>
public sealed class DeadlineFamilyBlockTests
{
    [Fact(DisplayName = "AC-1: the non-final rejection mailed 2026-11-30 yields the four response Tasks of one block, with dates and closure group")]
    public void NonFinal_YieldsTheResponseBlock()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());

        Assert.Empty(plan.Diagnostics);
        var tasks = plan.Intents.Cast<CreateTaskIntent>().ToList();
        Assert.Equal(["ssp", "ext1", "ext2", "bar"], tasks.Select(t => t.MemberKey));
        Assert.Equal(["2027-02-28", "2027-03-30", "2027-04-30", "2027-05-30"], tasks.Select(t => Iso(t.ComputedDate)));

        // 28 Feb 2027 is a Sunday; 30 May 2027 is a Sunday and 31 May 2027 is Memorial Day.
        Assert.Equal(["2027-03-01", "2027-03-30", "2027-04-30", "2027-06-01"], tasks.Select(t => Iso(t.DueDate)));
        Assert.All(tasks, t =>
        {
            Assert.Equal(PlanEventKind.Task, t.EventKind);
            Assert.Equal("PAT.RESP.OA", t.TypeCode);
            Assert.Equal("RESPONSE", t.ClosureGroup);
            Assert.Equal(ContentGate.Auto, t.Gate);
            Assert.Equal(ContentCloseMode.Confirm, t.CloseMode);
            Assert.Equal(BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1), t.BlockId);
            Assert.Equal(IntentId.Compute("action-0001", t.Rule, IntentKind.CreateTask, t.MemberKey), t.IntentId);
        });
        Assert.Equal(["2027-06-01", "2027-06-01", "2027-06-01", "null"], tasks.Select(t => Iso(t.FinalDueDate)));
        Assert.Equal([ContentTaskClass.Mandatory, ContentTaskClass.Recommended, ContentTaskClass.Recommended, ContentTaskClass.Mandatory], tasks.Select(t => t.TaskClass!.Value));
        Assert.Equal(["USPTO 2026.1"], plan.CalendarVersions);
        plan.Validate();
    }

    [Fact(DisplayName = "AC-1: each Task carries its derivation and the roll reason as the 'because' clause")]
    public void NonFinal_TraceAndRollReason()
    {
        var plan = Evaluator.Evaluate(NonFinalContext());
        var ssp = (CreateTaskIntent)plan.Intents[0];
        var ext1 = (CreateTaskIntent)plan.Intents[1];

        Assert.Equal(["anchor 2026-11-30", "plus P3M -> 2027-02-28", "roll forward -> 2027-03-01"], ssp.Trace.Steps.Select(s => s.Render()));
        Assert.Equal("action.baseDate", ssp.Trace.Steps[0].Argument);
        Assert.Equal("USPTO", ssp.Trace.Steps[^1].Roll!.CalendarId);
        Assert.Equal(Mailed, ssp.Trace.EffectiveDate);
        Assert.Contains(ssp.Trace.Facts, f => f.Name == "action.baseDate" && f.Value == "2026-11-30");
        Assert.Contains(ssp.Trace.Facts, f => f.Name == "asset.office.st3Code" && f.Value == "US");
        Assert.StartsWith("the USPTO 2026.1 calendar (office US, as known at 2026-12-08T00:00:00Z) is closed on Sunday 28 Feb 2027 (weekend)", ssp.RollReason, StringComparison.Ordinal);
        Assert.StartsWith("the date is an open day on the USPTO 2026.1 calendar", ext1.RollReason, StringComparison.Ordinal);
        Assert.Equal(["anchor 2026-11-30", "plus P4M -> 2027-03-30"], ext1.Trace.Steps.Select(s => s.Render()));
    }

    [Fact(DisplayName = "closedByAction: the response-filed Action closes the open RESPONSE group as Completed, on confirmation")]
    public void ResponseFiled_ClosesTheResponseGroup()
    {
        var blockId = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1);
        var block = new OpenBlock { BlockId = blockId, RuleKey = "US-PAT-OA-NONFINAL", RuleVersion = 1, BaseDate = Mailed };
        var ctx = Context(Action(ResponseFiledAction, new NodaTime.LocalDate(2027, 2, 20), "action-0002"), UsPatent(), [Compile(NonFinal())], [block]);

        var plan = Evaluator.Evaluate(ctx);

        var close = Assert.IsType<CloseTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(blockId + "/RESPONSE/allOpen", close.MemberKey);
        Assert.Equal(CloseDisposition.Close, close.Disposition);
        Assert.Equal(["PAT.RESP.OA"], close.TaskTypes);
        Assert.Equal(ContentCompletionOutcome.Completed, close.Outcome);
        Assert.Equal(ContentGate.Confirm, close.Gate);
        Assert.Equal("2027-02-20", Iso(close.Trace.EffectiveDate));
        Assert.Contains(close.Trace.Facts, f => f.Name == "block.id" && f.Value == blockId);
        Assert.Empty(plan.Diagnostics);
    }

    [Fact(DisplayName = "closedByAction negative: an Action that is not a closing Action closes nothing")]
    public void OtherAction_ClosesNothing()
    {
        var block = new OpenBlock { BlockId = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1), RuleKey = "US-PAT-OA-NONFINAL", RuleVersion = 1 };
        var ctx = Context(Action("US.PAT.IDS.FILED", Mailed, "action-0002"), UsPatent(), [Compile(NonFinal())], [block]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }

    [Fact(DisplayName = "closedByAction negative: an open block whose rule version is not in the release is reported, not guessed")]
    public void OpenBlock_UnknownVersion_IsAContentDefect()
    {
        var block = new OpenBlock { BlockId = "sha256:" + new string('b', 64), RuleKey = "US-PAT-OA-NONFINAL", RuleVersion = 9 };
        var ctx = Context(Action(ResponseFiledAction, Mailed, "action-0002"), UsPatent(), [Compile(NonFinal())], [block]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "Block close: a block closing Action closes the whole block; a Mandatory member makes it Confirm")]
    public void BlockClosingAction_ClosesTheBlock()
    {
        var rule = NonFinal();
        rule["blockClosingActions"] = System.Text.Json.Nodes.JsonNode.Parse("""[{ "actionTypeCode": "US.PAT.ABANDONED.NOTICE", "closeOutcome": "Abandoned" }]""");
        var blockId = BlockKeys.BlockId("action-0001", "US-PAT-OA-NONFINAL", 1);
        var ctx = Context(Action("US.PAT.ABANDONED.NOTICE", Mailed, "action-0003"), UsPatent(), [Compile(rule)], [new OpenBlock { BlockId = blockId, RuleKey = "US-PAT-OA-NONFINAL", RuleVersion = 1 }]);

        var close = Assert.IsType<CloseTaskIntent>(Assert.Single(Evaluator.Evaluate(ctx).Intents));

        Assert.Equal(blockId + "/block", close.MemberKey);
        Assert.Equal(ContentCompletionOutcome.Abandoned, close.Outcome);
        Assert.Equal(ContentGate.Confirm, close.Gate);
    }

    [Fact(DisplayName = "Block: a block is planned whole or not at all; a roll outside the calendar's coverage reports the member and plans nothing")]
    public void OutsideCoverage_PlansNothing()
    {
        // FIX-USPTO covers 2016-2037: the bar of an action mailed 2037-07-30 is 2038-01-30, outside the coverage.
        var ctx = Context(Action(NonFinalAction, new NodaTime.LocalDate(2037, 7, 30)), UsPatent(), [Compile(NonFinal())]);

        var plan = Evaluator.Evaluate(ctx);

        Assert.Empty(plan.Intents);
        var outside = plan.Diagnostics.Where(d => d.Kind == PlanDiagnosticKind.OutsideCalendarCoverage).ToList();
        Assert.Contains(outside, d => d.MemberKey == "bar");
        Assert.All(outside, d => Assert.Equal("US-PAT-OA-NONFINAL", d.RuleKey));
        Assert.DoesNotContain(plan.Diagnostics, d => d.MemberKey == "ssp");
        Assert.Empty(plan.CalendarVersions);
    }

    [Fact(DisplayName = "Scope: a right outside the rule's offices or IP types does not match, and nothing is reported")]
    public void OutOfScope_DoesNotMatch()
    {
        var ep = Context(Action(NonFinalAction, Mailed), Facts([("asset.office.st3Code", FactValue.OfText("EP")), ("asset.ipType", FactValue.OfText("PATENT"))]), [Compile(NonFinal())]);
        var trademark = Context(Action(NonFinalAction, Mailed), Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("TRADEMARK"))]), [Compile(NonFinal())]);

        Assert.All(new[] { Evaluator.Evaluate(ep), Evaluator.Evaluate(trademark) }, plan =>
        {
            Assert.Empty(plan.Intents);
            Assert.Empty(plan.Diagnostics);
        });
    }

    [Fact(DisplayName = "Version: the version in force on the governing date is used; none in force means the rule does not apply")]
    public void Version_SelectedByGoverningDate()
    {
        var v1 = NonFinal();
        v1["effective"] = System.Text.Json.Nodes.JsonNode.Parse("""{ "from": "1900-01-01", "to": "2026-12-31" }""");
        var v2 = NonFinal();
        v2["version"] = 2;
        v2["effective"] = System.Text.Json.Nodes.JsonNode.Parse("""{ "from": "2027-01-01" }""");

        var before = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(v2), Compile(v1)]));
        var after = Evaluator.Evaluate(Context(Action(NonFinalAction, new NodaTime.LocalDate(2027, 1, 4)), UsPatent(), [Compile(v1), Compile(v2)]));

        Assert.All(before.Intents, i => Assert.Equal(1, i.Rule.Version));
        Assert.All(after.Intents, i => Assert.Equal(2, i.Rule.Version));
        Assert.Equal(4, before.Intents.Count);
        Assert.Equal(4, after.Intents.Count);
    }

    [Fact(DisplayName = "Version negative: two versions in force on one date are a content defect, not a pick")]
    public void Version_TwoInForce_IsADefect()
    {
        var v2 = NonFinal();
        v2["version"] = 2;

        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(NonFinal()), Compile(v2)]));

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }
}
