using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Timeline;
using Xunit;
using Fixtures = Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Timeline.TimelineFixtures;

namespace Spaarke.Rules.Tests.Timeline;

/// <summary>
/// Task 114, category 3 of design 8.8: the branches of an open block, listed as possible next steps with no dates. The catalog's Task
/// type <c>PAT.RESP.OA</c> closes with Completed (records US.PAT.OA.RESPONSE.FILED), Extended (records US.PAT.EXTENSION.FILED),
/// Abandoned (records nothing) or NotApplicable; the non-final rejection's rule closes its RESPONSE group on the response Action.
/// </summary>
public sealed class NextStepTests
{
    /// <summary>The four members of the non-final rejection block, in member key order, and the three outcomes a person can record.</summary>
    private static readonly string[] BaseRows =
    [
        "CompleteTask PAT.RESP.OA Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ssp]",
        "CompleteTask PAT.RESP.OA Extended US.PAT.EXTENSION.FILED [bar,ext1,ext2,ssp]",
        "CompleteTask PAT.RESP.OA Abandoned - [bar,ext1,ext2,ssp]",
        "ClosesGroup - Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ssp] group=RESPONSE/AllOpen",
    ];

    // ── AC-4: a non-final rejection ─────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-4: a non-final rejection lists the response, extension and abandonment paths as next steps")]
    public void NonFinalRejection_ListsTheBranches()
    {
        var block = NonFinalBlock();

        var projection = Next([NonFinal()], block);

        Assert.Equal(BaseRows, projection.NextSteps.Select(StepRow));
        Assert.Empty(projection.Diagnostics);
        Assert.Empty(projection.Items); // nothing is dated: a next step is a branch, not a Task
        Assert.All(projection.NextSteps, step =>
        {
            Assert.Equal(block.BlockId, step.BlockId);
            Assert.Equal("US-PAT-OA-NONFINAL", step.Rule.RuleKey);
            Assert.Equal(1, step.Rule.Version);
            Assert.StartsWith("sha256:", step.Rule.ContentHash, StringComparison.Ordinal);
            Assert.Equal(NonFinal().Document.Assurance, step.Rule.Assurance); // task 213: the tier travels
        });

        // Closing the Task as not applicable starts nothing and is not a branch of the right's life; a miss is the sweep's, not a choice.
        Assert.DoesNotContain(projection.NextSteps, s => s.Outcome is ContentCompletionOutcome.NotApplicable or ContentCompletionOutcome.Missed);

        // The three outcomes of the response Task, and what each records.
        var tasks = projection.NextSteps.Where(s => s.Kind == NextStepKind.CompleteTask).ToList();
        Assert.Equal(
            [ContentCompletionOutcome.Completed, ContentCompletionOutcome.Extended, ContentCompletionOutcome.Abandoned],
            tasks.Select(s => s.Outcome!.Value));
        Assert.Equal(["US.PAT.OA.RESPONSE.FILED", "US.PAT.EXTENSION.FILED", null], tasks.Select(s => s.ActionTypeCode));
        Assert.All(tasks, s => Assert.Equal("PAT.RESP.OA", s.TaskTypeCode));

        var group = projection.NextSteps.Single(s => s.Kind == NextStepKind.ClosesGroup);
        Assert.Equal("RESPONSE", group.ClosureGroup);
        Assert.Equal(RuleClosingTarget.AllOpen, group.Target);
    }

    [Fact(DisplayName = "AC-4: the next steps sit alongside the projected Tasks of the same call")]
    public void NextSteps_SitAlongsideProjectedItems()
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()], openBlocks: [NonFinalBlock()]),
            Settings("P2Y", 10, ExpectFirstAction()));

        Assert.Equal(["ssp", "ext1", "ext2", "bar"], projection.Items.Select(i => i.MemberKey));
        Assert.Equal(BaseRows, projection.NextSteps.Select(StepRow));
    }

    [Fact(DisplayName = "405ad: a notPayableAction is no branch of an open Task and no trigger of a projected next period: both read what an outcome records")]
    public void ANotPayableAction_IsNotAnOutcomesAction()
    {
        // Every Task type of the catalog gets one, here the grant Action.
        ProjectionContext Of(CatalogSet? catalog) => Context(Filed(), [NonFinal(), Maintenance()], openBlocks: [NonFinalBlock()], catalog: catalog);
        var documents = Of(null).Catalog!.Documents
            .Select(d => new KeyValuePair<string, CatalogDocument>(d.CatalogId, d with { TaskTypes = d.TaskTypes.Select(t => t with { NotPayableActionCode = GrantedCode }).ToList() }))
            .ToList();
        var settings = Settings("P12Y", 60, ExpectGrant());

        var without = TimelineProjector.Project(Of(null), settings);
        var with = TimelineProjector.Project(Of(CatalogSet.Create(documents).Value!), settings);

        Assert.Equal(BaseRows, with.NextSteps.Select(StepRow));
        var triggers = with.Items.Where(i => i.Trigger.Origin == ProjectedTriggerOrigin.PreviousPeriod).Select(i => i.Trigger.ActionTypeCode).Distinct().ToList();
        Assert.Equal(["US.PAT.MAINT_FEE.PAID"], triggers);
        Assert.Equal(without.Items.Select(i => (Row(i), i.Trigger.ActionTypeCode)), with.Items.Select(i => (Row(i), i.Trigger.ActionTypeCode)));
    }

    [Fact(DisplayName = "A member the host reports completed is closed: it gives no step, and a listed member the host did not report is not open")]
    public void CompletedMember_IsNotAStep()
    {
        var block = NonFinalBlock(
        [
            new OpenBlockMember { MemberKey = "ssp", CompletionDate = new LocalDate(2027, 1, 5) },
            new OpenBlockMember { MemberKey = "bar" },
        ]);

        var projection = Next([NonFinal()], block);

        Assert.Equal(
            [
                "CompleteTask PAT.RESP.OA Completed US.PAT.OA.RESPONSE.FILED [bar]",
                "CompleteTask PAT.RESP.OA Extended US.PAT.EXTENSION.FILED [bar]",
                "CompleteTask PAT.RESP.OA Abandoned - [bar]",
                "ClosesGroup - Completed US.PAT.OA.RESPONSE.FILED [bar] group=RESPONSE/AllOpen",
            ],
            projection.NextSteps.Select(StepRow));
    }

    [Fact(DisplayName = "A block whose every member is completed has no next step and says nothing")]
    public void EveryMemberCompleted_NothingIsNext()
    {
        var done = new LocalDate(2027, 1, 5);
        var block = NonFinalBlock(
        [
            new OpenBlockMember { MemberKey = "ssp", CompletionDate = done },
            new OpenBlockMember { MemberKey = "ext1", CompletionDate = done },
            new OpenBlockMember { MemberKey = "ext2", CompletionDate = done },
            new OpenBlockMember { MemberKey = "bar", CompletionDate = done },
        ]);

        var projection = Next([NonFinal()], block);

        Assert.Empty(projection.NextSteps);
        Assert.Empty(projection.Diagnostics);
    }

    // ── what a rule adds ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A block closing Action is a step that closes every open member")]
    public void BlockClosingAction_IsAStep()
    {
        var rule = Fixtures.Variant(NonFinalJson(), "US-PAT-OA-NONFINAL", r =>
            r["blockClosingActions"] = JsonNode.Parse("""[{ "actionTypeCode": "US.PAT.ABANDONED.NOTICE", "closeOutcome": "Abandoned" }]"""));

        var projection = Next([Fixtures.Compile(rule)], NonFinalBlock());

        Assert.Equal([.. BaseRows, "ClosesBlock - Abandoned US.PAT.ABANDONED.NOTICE [bar,ext1,ext2,ssp]"], projection.NextSteps.Select(StepRow));
    }

    [Fact(DisplayName = "A remedy added by an Action, and one added by a miss, are steps; the miss names the member that must be missed")]
    public void RemedyMembers_ListTheirTriggers()
    {
        var projection = Next([Fixtures.Compile(WithRemedies())], NonFinalBlock());

        Assert.Equal(
            [
                .. BaseRows,
                "AddsMemberOnAction - - US.PAT.INTERVIEW.HELD [] +[report]",
                "AddsMemberOnMiss - - - [bar] +[revive] miss-of=bar",
            ],
            projection.NextSteps.Select(StepRow));
        var miss = projection.NextSteps.Single(s => s.Kind == NextStepKind.AddsMemberOnMiss);
        Assert.Equal("bar", miss.SourceMemberKey);
        Assert.Null(miss.ActionTypeCode); // a miss is not an Action the person records
    }

    [Fact(DisplayName = "A remedy whose source member is already completed is not offered: it can no longer be missed")]
    public void MissRemedy_SourceCompleted_IsNotListed()
    {
        var block = NonFinalBlock(
        [
            new OpenBlockMember { MemberKey = "ssp" },
            new OpenBlockMember { MemberKey = "bar", CompletionDate = new LocalDate(2027, 1, 5) },
        ]);

        var projection = Next([Fixtures.Compile(WithRemedies())], block);

        Assert.DoesNotContain(projection.NextSteps, s => s.Kind == NextStepKind.AddsMemberOnMiss);
        Assert.Contains(projection.NextSteps, s => s.Kind == NextStepKind.AddsMemberOnAction); // a new Action can still arrive
    }

    [Fact(DisplayName = "A remedy that an outcome adds splits that outcome's step: the member it extends, and the members it does not")]
    public void OutcomeRemedy_SplitsTheOutcomeStep()
    {
        var projection = Next([Fixtures.Compile(WithOutcomeRemedy())], NonFinalBlock());

        Assert.Equal(
            [
                "CompleteTask PAT.RESP.OA Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ssp]",
                "CompleteTask PAT.RESP.OA Extended US.PAT.EXTENSION.FILED [bar,ext1,ext2]",
                "CompleteTask PAT.RESP.OA Extended US.PAT.EXTENSION.FILED [ssp] +[ext3]",
                "CompleteTask PAT.RESP.OA Abandoned - [bar,ext1,ext2,ssp]",
                "ClosesGroup - Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ssp] group=RESPONSE/AllOpen",
            ],
            projection.NextSteps.Select(StepRow));
    }

    [Fact(DisplayName = "A remedy already in the block, however the host stamped its key, is an open member and is not offered again")]
    public void OutcomeRemedy_AlreadyInTheBlock_IsNotOfferedAgain()
    {
        var block = NonFinalBlock();
        var listed = NonFinalBlock(
        [
            new OpenBlockMember { MemberKey = "ssp" },
            new OpenBlockMember { MemberKey = "ext1" },
            new OpenBlockMember { MemberKey = "ext2" },
            new OpenBlockMember { MemberKey = "bar" },
            new OpenBlockMember { MemberKey = block.BlockId + "/ext3" },
        ]);

        var projection = Next([Fixtures.Compile(WithOutcomeRemedy())], listed);

        Assert.Equal(
            [
                "CompleteTask PAT.RESP.OA Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ext3,ssp]",
                "CompleteTask PAT.RESP.OA Extended US.PAT.EXTENSION.FILED [bar,ext1,ext2,ext3,ssp]",
                "CompleteTask PAT.RESP.OA Abandoned - [bar,ext1,ext2,ext3,ssp]",
                "ClosesGroup - Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ext3,ssp] group=RESPONSE/AllOpen",
            ],
            projection.NextSteps.Select(StepRow));
    }

    [Fact(DisplayName = "The notice of allowance example: the issue fee group closes on payment, a missed fee adds the revival review, unknown Task types are reported")]
    public void AllowanceExample_ListsItsBranches()
    {
        var rule = Fixtures.Compile(Fixtures.ExampleRule("rule.valid.deadline-family-closed-by-action.json"));

        var projection = Next([rule], NonFinalBlock(ruleKey: "US-PAT-ALLOWANCE"));

        Assert.Equal(
            [
                "ClosesGroup - Completed US.PAT.ISSUE_FEE.PAID [issueFee] group=ISSUE/AllOpen",
                "AddsMemberOnMiss - - - [issueFee] +[revivalReview] miss-of=issueFee",
            ],
            projection.NextSteps.Select(StepRow));

        // The catalog slice has neither Task type, so what they can be closed with is not known: reported, in Task type order.
        Assert.All(projection.Diagnostics, d =>
        {
            Assert.Equal(ProjectionDiagnosticKind.UnknownTaskType, d.Kind);
            Assert.Equal("US-PAT-ALLOWANCE", d.RuleKey);
        });
        Assert.Equal(2, projection.Diagnostics.Count);
        Assert.Contains("PAT.CONTINUATION.DECIDE", projection.Diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("PAT.ISSUE_FEE.PAY", projection.Diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "The notice of allowance example once the issue fee is paid: nothing closes the paid group and no miss can happen")]
    public void AllowanceExample_FeePaid_OffersNeitherBranch()
    {
        var rule = Fixtures.Compile(Fixtures.ExampleRule("rule.valid.deadline-family-closed-by-action.json"));
        var block = NonFinalBlock(
            [
                new OpenBlockMember { MemberKey = "issueFee", CompletionDate = new LocalDate(2027, 2, 1) },
                new OpenBlockMember { MemberKey = "continuationDecision" },
            ],
            ruleKey: "US-PAT-ALLOWANCE");

        var projection = Next([rule], block);

        Assert.Empty(projection.NextSteps);
        var unknown = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.UnknownTaskType, unknown.Kind);
        Assert.Contains("PAT.CONTINUATION.DECIDE", unknown.Message, StringComparison.Ordinal);
    }

    // ── watch items ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A watch lists the Action that confirms it and its lapse; a Task type outside the catalog is reported")]
    public void Watch_ListsConfirmationAndLapse()
    {
        var projection = Next([WatchRule()], NonFinalBlock(ruleKey: "US-DES-HAGUE-REFUSAL-WINDOW"));

        Assert.Equal(
            [
                "ConfirmsWatch - Completed WO.DES.GRANT_STATEMENT.RECEIVED [watch]",
                "LapsesWatch - NotApplicable SYS.HAGUE.REFUSAL_PERIOD.LAPSED [watch]",
            ],
            projection.NextSteps.Select(StepRow));
        var unknown = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.UnknownTaskType, unknown.Kind);
        Assert.Contains("DES.HAGUE.REFUSAL.WATCH", unknown.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A watch whose Task type the catalog knows also lists what the person can close it with")]
    public void Watch_WithAKnownTaskType_ListsItsOutcomes()
    {
        var rule = Fixtures.Compile(Fixtures.Variant(Fixtures.ExampleRule("rule.valid.watch.json"), "US-DES-HAGUE-REFUSAL-WINDOW", r =>
            r["watch"]!["taskType"] = "PAT.REPORT.CLIENT"));

        var projection = Next([rule], NonFinalBlock(ruleKey: "US-DES-HAGUE-REFUSAL-WINDOW"));

        Assert.Equal(
            [
                "CompleteTask PAT.REPORT.CLIENT Completed - [watch]",
                "CompleteTask PAT.REPORT.CLIENT Waived - [watch]",
                "ConfirmsWatch - Completed WO.DES.GRANT_STATEMENT.RECEIVED [watch]",
                "LapsesWatch - NotApplicable SYS.HAGUE.REFUSAL_PERIOD.LAPSED [watch]",
            ],
            projection.NextSteps.Select(StepRow));
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "A watch the host reports completed has no next step")]
    public void Watch_Completed_NothingIsNext()
    {
        var block = NonFinalBlock([new OpenBlockMember { MemberKey = "watch", CompletionDate = new LocalDate(2027, 1, 5) }], ruleKey: "US-DES-HAGUE-REFUSAL-WINDOW");

        var projection = Next([WatchRule()], block);

        Assert.Empty(projection.NextSteps);
        Assert.Empty(projection.Diagnostics);
    }

    // ── nothing is guessed ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "An open block whose rule version is not in the release is reported, with no step")]
    [InlineData("US-PAT-OA-NONFINAL", 9)]
    [InlineData("US-PAT-OA-GONE", 1)]
    public void UnknownRule_IsReported(string ruleKey, int version)
    {
        var block = NonFinalBlock(ruleKey: ruleKey, version: version);

        var projection = Next([NonFinal()], block);

        Assert.Empty(projection.NextSteps);
        var unknown = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.UnknownRule, unknown.Kind);
        Assert.Equal(ruleKey, unknown.RuleKey);
        Assert.Contains(ruleKey, unknown.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "With no catalog the outcomes of a Task are not known: reported once, and the Actions the rule declares are still listed")]
    public void NoCatalog_ReportsAndListsTheRulesActions()
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal()], openBlocks: [NonFinalBlock()], withCatalog: false),
            Settings("P1Y", 5));

        Assert.Equal(["ClosesGroup - Completed US.PAT.OA.RESPONSE.FILED [bar,ext1,ext2,ssp] group=RESPONSE/AllOpen"], projection.NextSteps.Select(StepRow));
        var missing = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.CatalogMissing, missing.Kind);
    }

    [Fact(DisplayName = "With no open block there is nothing to report about a missing catalog")]
    public void NoOpenBlocks_NoCatalogDiagnostic()
    {
        var projection = TimelineProjector.Project(Context(Filed(), [NonFinal()], withCatalog: false), Settings("P1Y", 5));

        Assert.Empty(projection.NextSteps);
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "An open block naming a rule that creates no block is a content defect, not a step")]
    public void BlockOfACycleRule_IsAContentDefect()
    {
        var cycle = Maintenance();
        var block = NonFinalBlock(ruleKey: cycle.Document.RuleKey, version: cycle.Document.Version);

        var projection = Next([cycle], block);

        Assert.Empty(projection.NextSteps);
        var defect = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Equal(cycle.Document.RuleKey, defect.RuleKey);
    }

    // ── order ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Blocks are listed by block id, whatever order the host gave them in, and the output is byte-identical")]
    public void Blocks_AreListedInBlockIdOrder()
    {
        var first = NonFinalBlock();
        var second = new OpenBlock
        {
            BlockId = BlockKeys.BlockId("action-0002", "US-PAT-OA-NONFINAL", 1),
            RuleKey = "US-PAT-OA-NONFINAL",
            RuleVersion = 1,
            BaseDate = Fixtures.Mailed,
        };

        var forward = Next([NonFinal()], first, second);
        var backward = Next([NonFinal()], second, first);

        var ordered = new[] { first.BlockId, second.BlockId }.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(ordered.SelectMany(id => Enumerable.Repeat(id, BaseRows.Length)), forward.NextSteps.Select(s => s.BlockId));
        Assert.Equal(TimelineJson.Canonical(forward), TimelineJson.Canonical(backward));
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static TimelineProjection Next(IEnumerable<CompiledRule> rules, params OpenBlock[] blocks) =>
        TimelineProjector.Project(Context(Filed(), rules, openBlocks: blocks), Settings("P1Y", 5));

    private static CompiledRule WatchRule() => Fixtures.Compile(Fixtures.ExampleRule("rule.valid.watch.json"));

    /// <summary>One line per step: kind, Task type, outcome, Action, members, the members it adds, the closure group and the member whose miss adds one.</summary>
    private static string StepRow(NextStep step) =>
        step.Kind
        + " " + (step.TaskTypeCode ?? "-")
        + " " + (step.Outcome?.ToString() ?? "-")
        + " " + (step.ActionTypeCode ?? "-")
        + " [" + string.Join(",", step.MemberKeys) + "]"
        + (step.ActivatesMemberKeys.Count == 0 ? string.Empty : " +[" + string.Join(",", step.ActivatesMemberKeys) + "]")
        + (step.ClosureGroup is null ? string.Empty : " group=" + step.ClosureGroup + "/" + step.Target)
        + (step.SourceMemberKey is null ? string.Empty : " miss-of=" + step.SourceMemberKey);

    /// <summary>The non-final block with a revival Task added on a miss of the bar and a report added when an interview is held (the remedy tests of the evaluator).</summary>
    private static JsonObject WithRemedies() => Fixtures.Variant(NonFinalJson(), "US-PAT-OA-NONFINAL", r =>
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

    /// <summary>The non-final block with a seventh-month tier that starts when the response (ssp) is extended.</summary>
    private static JsonObject WithOutcomeRemedy() => Fixtures.Variant(NonFinalJson(), "US-PAT-OA-NONFINAL", r =>
        r["members"]!.AsArray().Add(JsonNode.Parse("""
            { "key": "ext3", "taskType": "PAT.RESP.OA", "class": "Recommended", "closureGroup": "RESPONSE", "closeMode": "confirm",
              "activation": { "on": "outcome", "member": "ssp", "outcome": "Extended" }, "gate": "Auto",
              "formula": [ { "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P7M" }, { "op": "roll", "mode": "none" } ] }
            """)));
}
