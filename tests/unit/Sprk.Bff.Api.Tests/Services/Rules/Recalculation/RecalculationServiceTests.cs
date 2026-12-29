using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// Recalculation compute, apply and rollback of non-secure <c>sprk_event</c> Tasks (spaarke-rules-engine-r1 task 413a-3;
/// <c>notes/task-413-design-escalation.md</c>: 413a decisions 1 to 3, D7, D8; uac-r2 D2 and K3), over the real executor, engine route and K3
/// check (<see cref="RecalculationWorld"/>).
/// </summary>
public class RecalculationServiceTests
{
    private static readonly Guid EvaluationV1 = Guid.Parse("413a3000-0000-4000-8000-0000000e0001");
    private static readonly Guid EvaluationV2 = Guid.Parse("413a3000-0000-4000-8000-0000000e0002");
    private static readonly Guid RecalcRun = Guid.Parse("413a3000-0000-4000-8000-0000000f0001");
    private static readonly Guid RecalcRun2 = Guid.Parse("413a3000-0000-4000-8000-0000000f0002");
    private static readonly Guid RollbackRun = Guid.Parse("413a3000-0000-4000-8000-0000000f00b1");

    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly LocalDate Final = new(2027, 6, 1);
    private static readonly LocalDate NewDue = new(2027, 3, 15);
    private static readonly LocalDate NewFinal = new(2027, 6, 15);

    /// <summary>A docket of one Task (member m1) created by a v1 evaluation, its due date and statutory bar set.</summary>
    private static async Task<W> DocketAsync(params string[] members)
    {
        var world = new W();
        var plan = W.Plan(W.Release1, (members.Length == 0 ? ["m1"] : members).Select(m => (PlanIntent)W.TaskIntent(m, 1, Due, Final)).ToArray());
        (await world.EvaluateAsync(plan, EvaluationV1, W.Release1)).State.Should().Be(PlanExecutionState.Executed);
        return world;
    }

    private static OutcomePlan V2(params string[] members) =>
        W.Plan(W.Release2, (members.Length == 0 ? ["m1"] : members).Select(m => (PlanIntent)W.TaskIntent(m, 2, NewDue, NewFinal)).ToArray());

    // ── Acceptance 1: a changed anchor moves the dependent due dates, as a change set of before and after values ──

    [Fact]
    public async Task AnAnchorChange_MovesTheDependentDates_InAChangeSet_WithBeforeAndAfter_AndTheStamps()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");

        // Same release and rule version, a corrected mailing date: every dependent date moves by two weeks.
        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release1, W.TaskIntent("m1", 1, NewDue, NewFinal)), W.Release1);

        set.Problem().Should().BeNull();
        set.ReleaseId.Should().Be(W.Release1);
        set.Items.Should().HaveCount(2);
        set.Items.Select(i => (i.Kind, i.TaskId, i.Column, i.Before, i.After)).Should().Equal(
            (ChangeSetItemKind.Changed, task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 15)),
            (ChangeSetItemKind.Changed, task.Id, EngineEventColumns.FinalDueDate, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 15)));
        set.Items.Should().OnlyContain(i => i.Key == new ChangeSetMatchKey(W.Action, W.RuleKey, "m1")
                                            && i.NewIntentId == task.GetAttributeValue<string>(EngineEventColumns.IntentKey)
                                            && i.NewRuleVersion == "1" && i.NewContentHash == W.Hash1
                                            && i.BeforeStamp == new ChangeSetStamp("1", W.Release1, W.Hash1) { EngineVersion = "engine-1", CalendarVersion = "USPTO 2027.1" });
        set.ChangedTaskCount.Should().Be(1);
        set.UnchangedCount.Should().Be(0);
        set.SecureWaiting.Should().Be(SecureWaiting.None);
        world.Updates.Should().BeEmpty("compute writes nothing");
    }

    [Fact]
    public async Task AReleaseChange_ListsCreatedSupersededAndClaimOnlyTasks_AndUnchangedTasksAreCountedNotListed()
    {
        var world = await DocketAsync("m1", "m2", "m3", "m5");

        // v2: m1 moves, m2 keeps its dates under the new version, m3 is gone, m4 is new; m5 stays on version 1 with its dates.
        var plan = W.Plan(W.Release2,
            W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, Due, Final), W.TaskIntent("m4", 2, NewDue), W.TaskIntent("m5", 1, Due, Final));
        var set = await world.ComputeAsync(RecalcRun, plan, W.Release2);

        set.Problem().Should().BeNull();
        set.Items.Where(i => i.Kind == ChangeSetItemKind.Changed).Should().OnlyContain(i => i.TaskId == world.TaskOf("m1").Id);
        set.Items.Single(i => i.Kind == ChangeSetItemKind.Superseded).TaskId.Should().Be(world.TaskOf("m3").Id);
        var created = set.Items.Single(i => i.Kind == ChangeSetItemKind.Created);
        created.Key.MemberKey.Should().Be("m4");
        created.After.Should().Be(new DateOnly(2027, 3, 15));
        var claimOnly = set.Items.Single(i => i.Kind == ChangeSetItemKind.ClaimOnly);
        claimOnly.TaskId.Should().Be(world.TaskOf("m2").Id, "D10: a new version that moves no date still claims");
        claimOnly.NewIntentId.Should().Be(W.TaskIntent("m2", 2, Due).IntentId);
        set.ClaimOnlyCount.Should().Be(1);
        set.UnchangedCount.Should().Be(1, "m5 keeps its dates and its version: its own key is the plan's intent id");
    }

    [Theory(DisplayName = "405c must-not-fire (uac-r2): a do-not-pay record a person reopened is never moved, and never superseded when the plan no longer has it; an open /due Task beside it is")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReopenedDoNotPayRecord_IsNeverMovedOrSuperseded(bool planned)
    {
        const string record = "period:4/do-not-pay", due = "period:3/due";
        var world = await DocketAsync(record, due);
        world.Rows[world.TaskOf(record).Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open); // reopened

        var plan = planned
            ? W.Plan(W.Release1, W.TaskIntent(record, 1, NewDue, NewFinal), W.TaskIntent(due, 1, NewDue, NewFinal))
            : W.Plan(W.Release1);
        var set = await world.ComputeAsync(RecalcRun, plan, W.Release1);

        set.Problem().Should().BeNull();
        set.Items.Should().NotContain(i => i.TaskId == world.TaskOf(record).Id);
        set.Items.Should().NotBeEmpty().And.OnlyContain(i => i.TaskId == world.TaskOf(due).Id
            && i.Kind == (planned ? ChangeSetItemKind.Changed : ChangeSetItemKind.Superseded));
    }

    [Theory(DisplayName = "405d must-fire: a notice on a right is not the plan's: a recalculation neither moves, supersedes nor counts it, whichever Action it names; the Task beside it is")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARightNotice_IsLeftAlone(bool planned)
    {
        var world = await DocketAsync("m1", "m2");
        var notice = world.Rows[world.TaskOf("m2").Id].AsNotice(RightNoticeSamples.Open);

        var set = await world.ComputeAsync(RecalcRun, planned ? W.Plan(W.Release1, W.TaskIntent("m1", 1, NewDue, NewFinal)) : W.Plan(W.Release1), W.Release1);

        set.Problem().Should().BeNull();
        set.Items.Should().NotBeEmpty().And.OnlyContain(i => i.TaskId == world.TaskOf("m1").Id);
        set.NotSelectedCount.Should().Be(0);
        EngineEventColumns.IsEngineStamped(notice).Should().BeTrue();
    }

    [Theory(DisplayName = "405h must-fire: a Task that does not match its seal, or has none, is counted not selected; it is not moved, superseded, claimed or listed as created")]
    [InlineData("changed")]
    [InlineData("no seal")]
    public async Task ATaskThatIsNotVerified_IsCountedAndNeverMoved(string how)
    {
        var world = await DocketAsync("m1", "m2");
        var row = world.Rows[world.TaskOf("m1").Id];
        if (how == "changed")
            row[EngineEventColumns.BlockId] = "another-block";
        else
            row.Attributes.Remove(EngineEventColumns.EngineSeal);

        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release1, W.TaskIntent("m1", 1, NewDue, NewFinal), W.TaskIntent("m2", 1, NewDue, NewFinal)), W.Release1);

        set.Problem().Should().BeNull();
        set.NotSelectedCount.Should().Be(1);
        set.Items.Should().NotBeEmpty().And.OnlyContain(i => i.TaskId == world.TaskOf("m2").Id && i.Kind == ChangeSetItemKind.Changed);

        var gone = await world.ComputeAsync(RecalcRun2, W.Plan(W.Release1, W.TaskIntent("m2", 1, Due, Final)), W.Release1);
        gone.NotSelectedCount.Should().Be(1);
        gone.Items.Should().BeEmpty("a Task that is not verified is not superseded either");
        (set.ErrorCount, gone.ErrorCount).Should().Be((1, 1));
        SealLines(world).Should().HaveCount(2).And.OnlyContain(l => l.Contains(row.Id.ToString()), "one event of the row in each recalculation");
    }

    private static IEnumerable<string> SealLines(W world) => world.Log.Text.Split('\n').Where(l => l.StartsWith("[RULES-SEAL]", StringComparison.Ordinal));

    [Fact(DisplayName = "405h must-fire: a secure Task that is not verified is only counted as waiting; it is in no error count, no item, no report and no log line")]
    public async Task ASecureTaskThatIsNotVerified_IsOnlyCountedAsWaiting()
    {
        var world = await DocketAsync("m1", "m2");
        var row = world.Rows[world.TaskOf("m1").Id];
        row[EngineEventColumns.BlockId] = "another-block";
        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);

        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release1, W.TaskIntent("m2", 1, NewDue, NewFinal)), W.Release1);

        (set.ErrorCount, set.NotSelectedCount, set.SecureWaiting).Should().Be((0, 0, new SecureWaiting(1, 1)));
        System.Text.Encoding.UTF8.GetString(ChangeSetReport.Write(set)).Should().NotContain(row.Id.ToString());
        world.Log.Text.Should().NotContain(row.Id.ToString());
    }

    [Theory(DisplayName = "405h must-fire: a rollback logs a held change of the run that is not verified once; one that is secure is in no log line")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARollback_LogsAHeldChangeThatIsNotVerified(bool secure)
    {
        var world = await DocketAsync("m1");
        world.PersonEdits(world.TaskOf("m1").Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 3));
        var set = await world.ComputeAsync(RecalcRun, V2("m1"), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var held = world.EngineRows.First(r => r.GetAttributeValue<string>("sprk_eventtypecode") == HeldFieldChange.TypeCode);
        world.Rows[held.Id][EngineEventColumns.ReleaseId] = "another-release";
        if (secure)
            world.Rows[held.Id]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
        var before = world.Log.Text.Length;

        await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        world.Log.Text[before..].Split('\n').Count(l => l.Contains("[RULES-SEAL] rollback:", StringComparison.Ordinal) && l.Contains(held.Id.ToString()))
            .Should().Be(secure ? 0 : 1);
        if (secure)
            world.Log.Text[before..].Should().NotContain(held.Id.ToString());
    }

    /// <summary>Task 405c: a do-not-renew period plans two alternatives. The one that did not happen is no missing Task; with neither, both are possible.</summary>
    [Theory(DisplayName = "405c: recalculation lists a period's other alternative as created only while neither side exists")]
    [InlineData("", "period:4/do-not-pay,period:4/due,period:4/grace")]
    [InlineData("period:4/do-not-pay", "")]
    [InlineData("period:4/due", "period:4/grace")]
    [InlineData("period:4/due,period:4/grace", "")]
    [InlineData("period:3/due", "period:4/do-not-pay,period:4/due,period:4/grace")]
    public async Task TheOtherAlternative_IsNotListedAsCreated(string existing, string created)
    {
        var world = existing.Length == 0 ? new W() : await DocketAsync(existing.Split(','));
        var plan = W.Plan(W.Release1,
            W.TaskIntent("period:4/do-not-pay", 1, Due, Final) with { ClosedOutcome = Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned, Alternative = PlanAlternative.DoNotPayRecord },
            W.TaskIntent("period:4/due", 1, Due, Final) with { Alternative = PlanAlternative.OpenTasks },
            W.TaskIntent("period:4/grace", 1, Due, Final) with { Alternative = PlanAlternative.OpenTasks });

        var set = await world.ComputeAsync(RecalcRun, plan, W.Release1);

        set.Problem().Should().BeNull();
        string.Join(',', set.Items.Where(i => i.Kind == ChangeSetItemKind.Created).Select(i => i.Key.MemberKey).Order(StringComparer.Ordinal)).Should().Be(created);
    }

    // ── Acceptance 2 and decision 1 / D7: apply updates the Tasks and writes the new-version claim ──

    [Fact]
    public async Task Apply_UpdatesTheTasks_StampsTheNewVersion_AndWritesTheClaimOnlyRow()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        var newIntent = W.TaskIntent("m1", 2, NewDue).IntentId;

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), "corr-apply", CancellationToken.None);

        result.RefusedCode.Should().BeNull();
        result.Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written);
        var moved = world.Rows[task.Id];
        W.DateOf(moved, EventStateColumns.DueDate).Should().Be(new DateOnly(2027, 3, 15));
        W.DateOf(moved, EngineEventColumns.FinalDueDate).Should().Be(new DateOnly(2027, 6, 15));
        moved.GetAttributeValue<string>(EngineEventColumns.RuleVersion).Should().Be("2");
        moved.GetAttributeValue<string>(EngineEventColumns.ReleaseId).Should().Be(W.Release2);
        moved.GetAttributeValue<string>(EngineEventColumns.ContentHash).Should().Be(W.Hash2);
        moved.GetAttributeValue<string>(EngineEventColumns.EngineVersion).Should().Be("engine-2", "D11: the engine version current at compute");
        moved.GetAttributeValue<string>(EngineEventColumns.CalendarVersion).Should().Be("USPTO 2027.2", "D11: the calendar version current at compute");
        moved.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(RecalcRun.ToString("D"));
        moved.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(task.GetAttributeValue<string>(EngineEventColumns.IntentKey),
            "decision 1: the Task's intent key is never rewritten");

        // D7: one claim-only row for the new-version intent id, filed under the source Action.
        var claim = result.Claims.Should().ContainSingle().Subject;
        claim.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        claim.TaskId.Should().Be(task.Id);
        var row = world.Rows[claim.ClaimEventId!.Value];
        row.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(newIntent);
        row.GetAttributeValue<string>(PlanExecutor.NameColumn).Should().Be($"Recalculation claim ({W.RuleKey})");
        row.GetAttributeValue<EntityReference>(EngineEventCreator.RegardingEventColumn).Id.Should().Be(W.Action);
        row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(W.Action);
        foreach (var absent in new[]
                 {
                     EngineEventColumns.MemberKey, EngineEventColumns.BlockId, EngineEventColumns.ClosureGroup, "sprk_eventtypecode", "sprk_description",
                     EventStateColumns.DueDate, EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate, EngineEventColumns.FieldProvenance,
                     "sprk_assignedto",
                 })
        {
            row.Contains(absent).Should().BeFalse($"D7: the claim-only row carries no {absent}");
        }

        var create = world.Creator.Creates.Last().Create;
        create.IsTask.Should().BeFalse("D7: not a Task, so it is never assigned");
        create.Columns.Keys.Should().Equal(PlanExecutor.NameColumn);
        create.Stamp.Should().Be(new EngineEventStamp(W.RuleKey, "2", W.Release2, W.Hash2) { EngineVersion = "engine-2", CalendarVersion = "USPTO 2027.2" });
        world.Creator.Creates.Last().Route.Should().Be(new EngineRunRoute(EngineRunKind.Recalculation, RecalcRun));
        ClaimOnlyRow.Is(row.Verified(W.App)).Should().BeTrue("D9: the row the apply created has the shape undo recognises");
    }

    [Fact]
    public async Task D11_ApplyStampsAllFive_AndRollbackRestoresAllFive()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        Stamp(world.Rows[task]).Should().Be(("2", W.Release2, W.Hash2, "engine-2", "USPTO 2027.2"));

        await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        Stamp(world.Rows[task]).Should().Be(("1", W.Release1, W.Hash1, "engine-1", "USPTO 2027.1"));

        static (string?, string?, string?, string?, string?) Stamp(Entity row) => (
            row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), row.GetAttributeValue<string>(EngineEventColumns.ReleaseId),
            row.GetAttributeValue<string>(EngineEventColumns.ContentHash), row.GetAttributeValue<string>(EngineEventColumns.EngineVersion),
            row.GetAttributeValue<string>(EngineEventColumns.CalendarVersion));
    }

    [Fact]
    public async Task MustFire_AReEvaluationAfterAVersionBump_CreatesNothingNew_OnceRecalculationApplied()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var before = world.EngineRows.Count;

        var evaluated = await world.EvaluateAsync(V2(), EvaluationV2, W.Release2);

        evaluated.Intents.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.AlreadyApplied));
        world.EngineRows.Should().HaveCount(before, "the new-version claim is held, so no second Task is created");
        world.EngineRows.Count(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.OA").Should().Be(1);
    }

    [Fact]
    public async Task Control_WithoutTheApply_AReEvaluationAfterAVersionBump_DoesCreateADuplicate()
    {
        // The must-fire test above can fail: without the claim the executor creates a second Task for the new version.
        var world = await DocketAsync();
        await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        var evaluated = await world.EvaluateAsync(V2(), EvaluationV2, W.Release2);

        evaluated.Intents.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.Applied));
        world.EngineRows.Count(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.OA").Should().Be(2);
    }

    [Fact]
    public async Task TheNextRecalculation_FindsExactlyOneMatch_TheClaimOnlyRowIsNeverMatched()
    {
        var world = await DocketAsync();
        await world.Service().ApplyAsync(await world.ComputeAsync(RecalcRun, V2(), W.Release2), FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var next = await world.ComputeAsync(RecalcRun2, V2(), W.Release2);

        next.Items.Should().BeEmpty("the Task already holds the v2 dates, and the claim-only row has no member key to match");
        next.UnchangedCount.Should().Be(1, "exactly one match: the Task");
        next.ErrorCount.Should().Be(0, "two rows under one key would be an error");
    }

    // ── D9: undo neither lists nor cancels the claim-only row; it still lists the Tasks ──

    [Fact]
    public async Task D9_UndoAfterARecalculationApply_NeitherListsNorCancelsTheClaimOnlyRow_AndStillListsTheTasks()
    {
        var world = await DocketAsync("m1", "m2");
        var result = await world.Service().ApplyAsync(await world.ComputeAsync(RecalcRun, V2("m1", "m2"), W.Release2), FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var claims = result.Claims.Select(c => c.ClaimEventId!.Value).ToList();
        claims.Should().HaveCount(2);

        var decision = await world.Undo().DecideAsync(W.Action, W.Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Ready, "the claim-only rows make no undo refuse");
        decision.Rows.Should().NotContain(claims, "D9: releasing a claim would let the next evaluate create a duplicate");
        decision.Rows.Should().BeEquivalentTo([world.TaskOf("m1").Id, world.TaskOf("m2").Id], "control: undo still lists the Tasks");
        world.Updates.Where(u => claims.Contains(u.Id)).Should().BeEmpty("nothing is cancelled");
    }

    [Fact]
    public async Task D9_AClaimOnlyRowAPersonTouched_IsStillCheckedAsTouched_FailClosed()
    {
        var world = await DocketAsync();
        var result = await world.Service().ApplyAsync(await world.ComputeAsync(RecalcRun, V2(), W.Release2), FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var claim = result.Claims.Single().ClaimEventId!.Value;
        world.Rows[claim]["modifiedby"] = new EntityReference("systemuser", Guid.Parse("413a3000-0000-4000-8000-0000000000e2"));

        var decision = await world.Undo().DecideAsync(W.Action, W.Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Refused);
        decision.Touched.Should().Equal([claim]);
    }

    public static TheoryData<string> NotClaimOnlyShapes => new()
    {
        "a member key", "a block id", "an event type", "a due date", "a description", "an assignee", "another name", "awaiting confirmation",
        "not engine-stamped",
    };

    [Theory]
    [MemberData(nameof(NotClaimOnlyShapes))]
    public async Task D9_ARowWithAnyOtherShape_IsNotAClaimOnlyRow(string shape)
    {
        var world = await DocketAsync();
        var result = await world.Service().ApplyAsync(await world.ComputeAsync(RecalcRun, V2(), W.Release2), FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var row = world.Rows[result.Claims.Single().ClaimEventId!.Value];
        ClaimOnlyRow.Is(row.Verified(W.App)).Should().BeTrue();
        switch (shape)
        {
            case "a member key": row[EngineEventColumns.MemberKey] = "m1"; break;
            case "a block id": row[EngineEventColumns.BlockId] = "block-1"; break;
            case "an event type": row["sprk_eventtypecode"] = "PAT.RESP.OA"; break;
            case "a due date": row[EventStateColumns.DueDate] = new DateTime(2027, 3, 1); break;
            case "a description": row["sprk_description"] = "text"; break;
            case "an assignee": row["sprk_assignedto"] = new EntityReference("contact", Guid.NewGuid()); break;
            case "another name": row[PlanExecutor.NameColumn] = $"Update field: sprk_duedate ({W.RuleKey})"; break;
            case "awaiting confirmation": row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending); break;
            default: row.Attributes.Remove(EngineEventColumns.ContentHash); break;
        }

        // Sealed again, so it is the shape that says no; a row without a stamp is not verified at all (task 405h).
        if (EngineRowSeal.Verify(row.Sealed(), W.App).Verified is { } own)
            ClaimOnlyRow.Is(own).Should().BeFalse(shape);
        else
            row.Contains(EngineEventColumns.ContentHash).Should().BeFalse(shape);
        UndoService.IsUntouchedClaimOnlyRow(row, W.App).Should().BeFalse(shape);
    }

    [Fact]
    public void D9_TheClaimOnlyCreate_WritesNoneOfTheColumnsTheShapeForbids()
    {
        var body = EngineEventCreator.BodyOf(new EngineRunRoute(EngineRunKind.Recalculation, RecalcRun),
            ClaimOnlyRow.Create(W.Action, Guid.NewGuid(), W.TaskIntent("m1", 2, NewDue).IntentId, new EngineEventStamp(W.RuleKey, "2", W.Release2, W.Hash2)));

        body.Keys.Should().NotIntersectWith(ClaimOnlyRow.AbsentColumns);
        body[PlanExecutor.NameColumn].Should().Be(ClaimOnlyRow.NameOf(W.RuleKey));
        body[EngineEventCreator.ConfirmationStateColumn].Should().Be((int)EngineConfirmationState.AutoCreated);
    }

    // ── D10: a version bump that moves no date still claims ──

    [Fact]
    public async Task D10_MustFire_AVersionBumpWithNoDateChange_ThenApply_ThenEvaluate_CreatesNothing()
    {
        var world = await DocketAsync();
        var sameDates = W.Plan(W.Release2, W.TaskIntent("m1", 2, Due, Final));
        var set = await world.ComputeAsync(RecalcRun, sameDates, W.Release2);
        set.Items.Should().ContainSingle().Which.Kind.Should().Be(ChangeSetItemKind.ClaimOnly);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var rows = world.EngineRows.Count;
        var evaluated = await world.EvaluateAsync(sameDates, EvaluationV2, W.Release2);

        applied.Items.Should().BeEmpty("a claim-only item writes no field");
        world.Updates.Should().BeEmpty("the Task is not written");
        var claim = applied.Claims.Should().ContainSingle().Subject;
        claim.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        ClaimOnlyRow.Is(world.Rows[claim.ClaimEventId!.Value].Verified(W.App)).Should().BeTrue();
        world.Creator.Creates.Last().Create.Stamp.Should().Be(
            new EngineEventStamp(W.RuleKey, "2", W.Release2, W.Hash2) { EngineVersion = "engine-2", CalendarVersion = "USPTO 2027.2" }, "D11");
        evaluated.Intents.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.AlreadyApplied));
        world.EngineRows.Should().HaveCount(rows, "no duplicate Task");
    }

    [Fact]
    public async Task D10_Control_WithoutTheClaim_AVersionBumpWithNoDateChange_CreatesADuplicate()
    {
        var world = await DocketAsync();
        var sameDates = W.Plan(W.Release2, W.TaskIntent("m1", 2, Due, Final));
        await world.ComputeAsync(RecalcRun, sameDates, W.Release2);

        var evaluated = await world.EvaluateAsync(sameDates, EvaluationV2, W.Release2);

        evaluated.Intents.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.Applied));
        world.EngineRows.Count(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.OA").Should().Be(2);
    }

    [Fact]
    public async Task D10_OnceClaimed_TheNextRecalculationListsNothing_AndRollbackLeavesTheClaimAlone()
    {
        var world = await DocketAsync();
        var sameDates = W.Plan(W.Release2, W.TaskIntent("m1", 2, Due, Final));
        var set = await world.ComputeAsync(RecalcRun, sameDates, W.Release2);
        var claim = (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Claims.Single().ClaimEventId!.Value;

        var next = await world.ComputeAsync(RecalcRun2, sameDates, W.Release2);
        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        next.Items.Should().BeEmpty("the new-version intent id is already claimed under the Action");
        next.UnchangedCount.Should().Be(1);
        rolledBack.Items.Should().BeEmpty("rollback leaves a claim-only item alone");
        world.Rows.Should().ContainKey(claim);
        world.Updates.Should().BeEmpty();
    }

    // ── D12: a version bump claims for completed, closed and Pending Tasks too, never touching their dates or status ──

    /// <summary>m1 Completed, m2 Closed, m3 Pending confirmation; the v2 plan moves every date.</summary>
    private static async Task<W> NotMovableDocketAsync()
    {
        var world = await DocketAsync("m1", "m2", "m3");
        world.Rows[world.TaskOf("m1").Id][EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Completed));
        world.Rows[world.TaskOf("m1").Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        world.Rows[world.TaskOf("m2").Id][EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Closed));
        world.Rows[world.TaskOf("m2").Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
        world.Rows[world.TaskOf("m3").Id][EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
        return world;
    }

    [Fact]
    public async Task D12_MustFire_ACompletedAClosedAndAPendingTask_ThenABump_ApplyAndEvaluate_CreateNothing()
    {
        var world = await NotMovableDocketAsync();
        var before = world.EngineRows.Select(r => (r.Id, Due: W.DateOf(r, EventStateColumns.DueDate), State: r.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value)).ToList();

        var set = await world.ComputeAsync(RecalcRun, V2("m1", "m2", "m3"), W.Release2);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var rows = world.EngineRows.Count;
        var evaluated = await world.EvaluateAsync(V2("m1", "m2", "m3"), EvaluationV2, W.Release2);

        set.Items.Should().HaveCount(3).And.OnlyContain(i => i.Kind == ChangeSetItemKind.ClaimOnly, "D12: never moved, always claimed");
        set.Items.Select(i => i.TaskId).Should().BeEquivalentTo([world.TaskOf("m1").Id, world.TaskOf("m2").Id, world.TaskOf("m3").Id]);
        applied.Claims.Should().HaveCount(3).And.OnlyContain(c => c.Outcome == EngineEventCreateOutcome.Created);
        world.Updates.Should().BeEmpty("D12: dates and status are never touched");
        before.Select(b => (b.Id, b.Due, b.State)).Should().Equal(before.Select(b =>
            (b.Id, W.DateOf(world.Rows[b.Id], EventStateColumns.DueDate), world.Rows[b.Id].GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value)));
        evaluated.Intents.Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.AlreadyApplied));
        world.EngineRows.Should().HaveCount(rows, "no completed, closed or pending obligation comes back");
    }

    [Fact]
    public async Task D12_Control_WithoutTheClaim_ACompletedAndAPendingTask_AreDuplicatedByTheBump()
    {
        var world = await NotMovableDocketAsync();
        await world.ComputeAsync(RecalcRun, V2("m1", "m2", "m3"), W.Release2);

        var evaluated = await world.EvaluateAsync(V2("m1", "m2", "m3"), EvaluationV2, W.Release2);

        evaluated.Intents.Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.Applied));
        world.EngineRows.Count(r => r.GetAttributeValue<string>("sprk_eventtypecode") == "PAT.RESP.OA").Should().Be(6);
    }

    [Fact]
    public async Task D12_ANewMemberUnderTheBump_IsStillCreated_AndASecureCompletedTaskIsCountedOnly()
    {
        var world = await NotMovableDocketAsync();
        world.Rows[world.TaskOf("m2").Id]["owningteam"] = new EntityReference("team", W.SecureTeam);

        var set = await world.ComputeAsync(RecalcRun, V2("m1", "m2", "m3", "m4"), W.Release2);

        set.Items.Single(i => i.Kind == ChangeSetItemKind.Created).Key.MemberKey.Should().Be("m4", "a genuinely new obligation has its own member key");
        set.Items.Where(i => i.Kind == ChangeSetItemKind.ClaimOnly).Select(i => i.TaskId).Should().BeEquivalentTo([world.TaskOf("m1").Id, world.TaskOf("m3").Id]);
        set.SecureWaiting.Should().Be(new SecureWaiting(1, 1), "the secure Closed Task is counted only");
    }

    [Fact]
    public async Task D12_ATaskWhoseStatusWasNotRead_IsNeverMoved_OnlyClaimed_FailClosed()
    {
        var world = await DocketAsync();
        world.Rows[world.TaskOf("m1").Id].Attributes.Remove(EventStateColumns.StatusCode);

        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        set.Items.Should().ContainSingle().Which.Kind.Should().Be(ChangeSetItemKind.ClaimOnly);
    }

    [Fact]
    public async Task D10_ASecureTaskWithAVersionBumpAndNoDateChange_IsCountedWaiting_AndNotClaimed()
    {
        var world = await DocketAsync();
        world.Rows[world.TaskOf("m1").Id]["owningteam"] = new EntityReference("team", W.SecureTeam);
        var rows = world.EngineRows.Count;

        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release2, W.TaskIntent("m1", 2, Due, Final)), W.Release2);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        set.Items.Should().BeEmpty();
        set.SecureWaiting.Should().Be(new SecureWaiting(1, 1));
        applied.Claims.Should().BeEmpty();
        world.EngineRows.Should().HaveCount(rows);
    }

    [Fact]
    public async Task ARepeatedApply_ChangesNothing_AndWritesNoSecondClaim()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var rows = world.EngineRows.Count;

        var again = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        again.Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written, "a repeat finds its own after-value");
        again.Claims.Single().Outcome.Should().Be(EngineEventCreateOutcome.ClaimHeld);
        world.EngineRows.Should().HaveCount(rows);
    }

    [Fact(DisplayName = "405a (uac-r2): a claim held by a row a person edited is still held; one a person CREATED is refused claim_holder_unverified")]
    public async Task AClaimHolder_IsVerifiedOnItsCreatorOnly()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        var first = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var claim = world.Rows[first.Claims.Single().ClaimEventId!.Value];

        claim["modifiedby"] = new EntityReference("systemuser", W.Person);
        (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Claims.Single().Outcome
            .Should().Be(EngineEventCreateOutcome.ClaimHeld, "must not fire: a person's later edit leaves the engine's claim verified");

        claim["createdby"] = new EntityReference("systemuser", W.Person);
        var refused = (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Claims.Single();
        refused.Outcome.Should().Be(EngineEventCreateOutcome.Refused, "must fire: a holder a person created is never trusted");
        refused.Code.Should().Be(ExecutorCodes.ClaimHolderUnverified);
        refused.ClaimEventId.Should().BeNull();
    }

    // ── Negative: a manual due date is not overwritten; a value changed since compute is held ──

    [Fact]
    public async Task Apply_DoesNotOverwriteAManualDueDate_ItRaisesAHeldChange()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        world.PersonEdits(task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 8)); // a person's value, before compute
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var due = result.Items.Single(i => i.Column == EventStateColumns.DueDate);
        due.State.Should().Be(RecalculationItemState.Held);
        due.Code.Should().Be(FieldTrustOrder.ManualValueCode);
        W.DateOf(world.Rows[task.Id], EventStateColumns.DueDate).Should().Be(new DateOnly(2027, 3, 8), "a manual value is never overwritten");
        var held = world.Rows[due.HeldChangeId!.Value];
        held.GetAttributeValue<string>("sprk_eventtypecode").Should().Be(HeldFieldChange.TypeCode);
        held.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(W.Action, "K3: filed under the Task's own source Action");
        result.Claims.Should().ContainSingle("the Task stays the new version's Task, so its claim is written");
    }

    // ── Task 411c R3, uac-r2 ruling C (condition 6): apply and rollback stamp what they create with the matched Task's own engine right ──

    [Fact(DisplayName = "411c ruling C must-not-fire: apply's held change and claim row carry the matched Task's own engine right")]
    public async Task Apply_StampsTheHeldChangeAndTheClaim_WithTheTasksEngineRight()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        task.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(W.Right, "the evaluation stamped the job-verified right");
        world.PersonEdits(task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 8));
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().Contain(i => i.State == RecalculationItemState.Held);
        world.Creator.Creates.Where(c => c.Route.Kind == EngineRunKind.Recalculation).Should().HaveCount(2, "one held change and one claim row")
            .And.OnlyContain(c => c.Create.EngineRightId == W.Right);
    }

    [Fact(DisplayName = "411c condition 6 must-fire: a matched Task with no engine right is written nothing and gets no held change and no claim (no other lookup)")]
    public async Task Apply_OfATaskWithNoEngineRight_IsRefused_AndNothingIsCreated()
    {
        var world = await DocketAsync("m1", "m2");
        var plan = W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, Due, Final));
        var set = await world.ComputeAsync(RecalcRun, plan, W.Release2);
        foreach (var member in new[] { "m1", "m2" })
        {
            var row = world.TaskOf(member);
            row.Attributes.Remove(EngineEventColumns.EngineRight);
            row[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, W.Right); // never read in its place
            row.Sealed();
        }

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.TaskEngineRightUntrusted);
        result.Claims.Should().ContainSingle("the claim-only Task m2 is refused too").Which.Should()
            .Be(new RecalculationClaimOutcome(world.TaskOf("m2").Id, EngineEventCreateOutcome.Refused, null, RecalculationCodes.TaskEngineRightUntrusted));
        world.Updates.Should().BeEmpty();
        world.Creator.Creates.Where(c => c.Route.Kind == EngineRunKind.Recalculation).Should().BeEmpty();
    }

    [Fact(DisplayName = "411c review pass 2: a matched Task whose stamp was cleared since compute is refused the writer's not_engine_event, as before; nothing written or created")]
    public async Task Apply_OfATaskWhoseStampWasCleared_IsRefusedNotEngineEvent()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        world.TaskOf("m1").Attributes.Remove(EngineEventColumns.RuleKey);

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotEngineEventCode);
        world.Updates.Should().BeEmpty();
        world.Creator.Creates.Where(c => c.Route.Kind == EngineRunKind.Recalculation).Should().BeEmpty();
    }

    [Theory(DisplayName = "405h must-fire: apply and rollback of a Task that no longer matches its seal write nothing, raise no held change and claim nothing")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyOrRollback_OfATaskThatIsNotVerified_IsRefused(bool rollback)
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        if (rollback)
            await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var row = world.Rows[world.TaskOf("m1").Id];
        row[EngineEventColumns.BlockId] = "another-block";
        var (updates, creates, seal) = (world.Updates.Count, world.Creator.Creates.Count, row[EngineEventColumns.EngineSeal]);

        var items = rollback
            ? (await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Items
            : (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Items;

        items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == ExecutorCodes.SealRefused);
        SealLines(world).Should().NotBeEmpty().And.OnlyContain(l => l.Contains(row.Id.ToString()) && !l.Contains("another-block"));
        world.Updates.Should().HaveCount(updates);
        world.Creator.Creates.Should().HaveCount(creates);
        row[EngineEventColumns.EngineSeal].Should().Be(seal);
    }

    [Fact(DisplayName = "411c condition 6 must-fire: rollback of a Task with no engine right writes nothing and raises no held change")]
    public async Task Rollback_OfATaskWithNoEngineRight_IsRefused_AndNothingIsCreated()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        world.PersonEdits(task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 22)); // would be held
        world.Rows[task.Id].Attributes.Remove(EngineEventColumns.EngineRight);
        world.Rows[task.Id].Sealed();
        var updates = world.Updates.Count;
        var creates = world.Creator.Creates.Count;

        var result = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.TaskEngineRightUntrusted);
        world.Updates.Should().HaveCount(updates);
        world.Creator.Creates.Should().HaveCount(creates);
    }

    [Fact(DisplayName = "411c condition 6 must-fire: a claim-only Task deleted since compute gets no claim, refused task_not_found (not untrusted)")]
    public async Task Apply_OfAClaimOnlyTaskDeletedSinceCompute_ClaimsNothing_TaskNotFound()
    {
        var world = await DocketAsync("m1", "m2");
        var plan = W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, Due, Final));
        var set = await world.ComputeAsync(RecalcRun, plan, W.Release2);
        var gone = world.TaskOf("m2").Id;
        world.Rows.Remove(gone).Should().BeTrue();

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Claims.Should().ContainSingle(c => c.TaskId == gone).Which.Should()
            .Be(new RecalculationClaimOutcome(gone, EngineEventCreateOutcome.Refused, null, RecalculationCodes.TaskNotFound));
        result.Claims.Should().HaveCount(2).And.ContainSingle(c => c.Outcome == EngineEventCreateOutcome.Created, "m1, which moved, is still claimed");
        world.Creator.Creates.Where(c => c.Route.Kind == EngineRunKind.Recalculation).Should().ContainSingle("only m1's claim row is created");
    }

    [Fact]
    public async Task Apply_ExpectsTheBeforeValue_AValueChangedSinceComputeIsHeld_NotOverwritten()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        world.PersonEdits(task.Id, EngineEventColumns.FinalDueDate, new DateOnly(2027, 6, 20)); // after compute, before apply

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var final = result.Items.Single(i => i.Column == EngineEventColumns.FinalDueDate);
        final.State.Should().Be(RecalculationItemState.Held);
        final.Code.Should().Be(EngineEventWriter.ChangedSinceCode);
        final.HeldChangeId.Should().NotBeNull();
        W.DateOf(world.Rows[task.Id], EngineEventColumns.FinalDueDate).Should().Be(new DateOnly(2027, 6, 20));
        HeldFieldChange.TryParseKey(world.Rows[final.HeldChangeId!.Value].GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().Be(new HeldFieldChangeKey(task.Id, EngineEventColumns.FinalDueDate, "2027-06-20", "2027-06-15"));
    }

    // ── Acceptance 3: rollback restores the before-values; negative: a Task edited after the apply is held, not rolled back ──

    [Fact]
    public async Task Rollback_RestoresTheBeforeValues_AndTheEarlierStamp_AndKeepsTheClaim()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var result = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Written);
        var row = world.Rows[task.Id];
        W.DateOf(row, EventStateColumns.DueDate).Should().Be(new DateOnly(2027, 3, 1));
        W.DateOf(row, EngineEventColumns.FinalDueDate).Should().Be(new DateOnly(2027, 6, 1));
        row.GetAttributeValue<string>(EngineEventColumns.RuleVersion).Should().Be("1", "D8: the earlier stamp is written back");
        row.GetAttributeValue<string>(EngineEventColumns.ReleaseId).Should().Be(W.Release1);
        row.GetAttributeValue<string>(EngineEventColumns.ContentHash).Should().Be(W.Hash1);
        row.GetAttributeValue<string>(EngineEventColumns.EngineVersion).Should().Be("engine-1");
        row.GetAttributeValue<string>(EngineEventColumns.CalendarVersion).Should().Be("USPTO 2027.1");
        row.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(RollbackRun.ToString("D"));
        world.Rows.Should().ContainKey(applied.Claims.Single().ClaimEventId!.Value, "D7: rollback keeps the claim");

        var reEvaluated = await world.EvaluateAsync(V2(), EvaluationV2, W.Release2);
        reEvaluated.Intents.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.AlreadyApplied), "so no duplicate is created");
    }

    [Fact]
    public async Task Rollback_OfATaskEditedAfterTheApply_IsNotRolledBack_AHeldChangeIsCreatedInstead()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        world.PersonEdits(task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 22)); // the person's edit after the apply

        var result = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var due = result.Items.Single(i => i.Column == EventStateColumns.DueDate);
        due.State.Should().Be(RecalculationItemState.Held);
        due.Code.Should().Be(EngineEventWriter.ChangedSinceCode);
        W.DateOf(world.Rows[task.Id], EventStateColumns.DueDate).Should().Be(new DateOnly(2027, 3, 22), "the person's edit stands");
        var held = world.Rows[due.HeldChangeId!.Value];
        HeldFieldChange.TryParseKey(held.GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().Be(new HeldFieldChangeKey(task.Id, EventStateColumns.DueDate, "2027-03-22", "2027-03-01"));
        held.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(W.Action);

        // The untouched column is still rolled back.
        result.Items.Single(i => i.Column == EngineEventColumns.FinalDueDate).State.Should().Be(RecalculationItemState.Written);
        W.DateOf(world.Rows[task.Id], EngineEventColumns.FinalDueDate).Should().Be(new DateOnly(2027, 6, 1));
    }

    [Fact]
    public async Task Rollback_OfAnItemWhoseBeforeValueWasEmpty_IsReportedAndCounted_NeverCleared()
    {
        var world = new W();
        await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent("m1", 1, Due)), EvaluationV1, W.Release1); // no statutory bar
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        set.Items.Single(i => i.Column == EngineEventColumns.FinalDueDate).Before.Should().BeNull();
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var result = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        var final = result.Items.Single(i => i.Column == EngineEventColumns.FinalDueDate);
        final.State.Should().Be(RecalculationItemState.EmptyBefore);
        final.Code.Should().Be(RecalculationCodes.RollbackEmptyBefore);
        result.Count(RecalculationItemState.EmptyBefore).Should().Be(1);
        W.DateOf(world.Rows[world.TaskOf("m1").Id], EngineEventColumns.FinalDueDate).Should().Be(new DateOnly(2027, 6, 15), "a date is never cleared");
        result.Items.Single(i => i.Column == EventStateColumns.DueDate).State.Should().Be(RecalculationItemState.Written);
        world.Log.Text.Should().Contain(RecalculationCodes.RollbackEmptyBefore);
    }

    // ── uac-r2 D2 / K3: secure or Restricted targets are counted as waiting, nothing else ──

    public static TheoryData<string> SecureTargets => new()
    {
        "the Task is owned by the Secure Record owner team",
        "the Task is filed under a secure matter",
        "the Task is Restricted",
        "the source Action is owned by the Secure Record owner team",
    };

    [Theory]
    [MemberData(nameof(SecureTargets))]
    public async Task MustFire_ASecureTarget_IsCountedWaiting_AndNeitherValueAppearsInAnyKeyDescriptionColumnRowReportOrLog(string target)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        MakeSecure(world, target, task.Id);
        var rowsBefore = world.EngineRows.Count;

        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        set.Items.Should().BeEmpty("a secure Task is never listed");
        set.UnchangedCount.Should().Be(0);
        set.ErrorCount.Should().Be(0);
        set.SecureWaiting.Should().Be(new SecureWaiting(1, 2), "counted: one partition, two date changes");
        applied.Items.Should().BeEmpty();
        applied.Claims.Should().BeEmpty();
        world.EngineRows.Should().HaveCount(rowsBefore, "no held change, claim or other row is created");
        world.Updates.Should().BeEmpty("no Task column is written");

        // Neither the current nor the proposed value, nor the Task's id, appears anywhere this run produced.
        var report = Encoding.UTF8.GetString(ChangeSetReport.Write(set));
        var rig = new ChangeSetStoreRig();
        (await rig.SaveAsync(set)).IsStored.Should().BeTrue();
        var stored = string.Join("\n", rig.BlobTexts())
                     + string.Join("\n", rig.Rows.Rows.Values.SelectMany(r => r.Attributes.Select(a => $"{a.Key}={a.Value}")));
        foreach (var value in new[] { "2027-03-01", "2027-06-01", "2027-03-15", "2027-06-15", task.Id.ToString("D") })
        {
            report.Should().NotContain(value);
            stored.Should().NotContain(value);
            world.Log.Text.Should().NotContain(value);
            world.EngineRows.Where(r => r.Id != task.Id)
                .SelectMany(r => r.Attributes.Values.OfType<string>()).Should().NotContain(s => s.Contains(value, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task SecurePartitions_AreOnePerDistinctSecureRoot_AndOnePerSourceActionWhenThereIsNoRoot()
    {
        var world = await DocketAsync("m1", "m2", "m3", "m4", "m5");
        world.Rows[world.TaskOf("m1").Id]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
        world.Rows[world.TaskOf("m2").Id]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
        world.Rows[world.TaskOf("m3").Id]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.OtherSecureMatter);
        world.Rows[world.TaskOf("m4").Id]["owningteam"] = new EntityReference("team", W.SecureTeam); // secure, no root

        var set = await world.ComputeAsync(RecalcRun, V2("m1", "m2", "m3", "m4", "m5"), W.Release2);

        set.SecureWaiting.Should().Be(new SecureWaiting(3, 8), "two matters plus the rootless Task's source Action; four Tasks of two items each");
        set.Items.Should().OnlyContain(i => i.TaskId == world.TaskOf("m5").Id, "only the ordinary Task is listed");
    }

    [Fact]
    public async Task AnOrdinaryTarget_IsListedExactlyAsBefore()
    {
        var world = await DocketAsync();
        world.Rows[world.TaskOf("m1").Id]["owningteam"] = new EntityReference("team", W.OrdinaryTeam);
        world.Rows[world.TaskOf("m1").Id]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.OrdinaryMatter);

        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        set.Items.Should().HaveCount(2);
        set.SecureWaiting.Should().Be(SecureWaiting.None);
    }

    // ── Determinism (main session decision): a recompute under the same run id gives a byte-identical report ──

    [Fact]
    public async Task ARecomputeUnderTheSameRunId_GivesAByteIdenticalReport_WhateverOrderTheRowsAndInputsCome()
    {
        var world = await DocketAsync("m1", "m2", "m3");
        await world.EvaluateAsync(W.PlanFor(W.OtherAction, W.Release1, W.TaskIntent("m9", 1, Due, Final, W.OtherAction)), EvaluationV1, W.Release1, W.OtherAction);
        RecalculationInput[] inputs =
        [
            new(W.Action, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m3", 2, NewDue), W.TaskIntent("m4", 2, NewDue)), W.Release2, W.Right),
            new(W.OtherAction, W.PlanFor(W.OtherAction, W.Release2, W.TaskIntent("m9", 2, NewDue, NewFinal, W.OtherAction)), W.Release2, W.Right),
        ];

        var first = ChangeSetReport.Write(await world.ComputeAsync(RecalcRun, inputs));
        world.ReverseReads = true;
        var second = ChangeSetReport.Write(await world.ComputeAsync(RecalcRun, [inputs[1], inputs[0]]));

        second.Should().Equal(first);
        Encoding.UTF8.GetString(first).Should().Contain("\"kind\":\"superseded\"").And.Contain("\"kind\":\"created\"");
    }

    // ── What the matching sees ──

    [Fact]
    public async Task OnlyAPlansTasks_AreMatched_NotHeldChangesOrOtherClaimRowsUnderTheAction()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        world.PersonEdits(task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 8));
        await world.Service().ApplyAsync(await world.ComputeAsync(RecalcRun, V2(), W.Release2), FactCaller.ForBackgroundRun(), null, CancellationToken.None); // raises a held change

        world.EngineRows.Should().Contain(r => r.GetAttributeValue<string>("sprk_eventtypecode") == HeldFieldChange.TypeCode);
        var next = await world.ComputeAsync(RecalcRun2, V2(), W.Release2);

        next.ErrorCount.Should().Be(0);
        next.Items.Should().OnlyContain(i => i.TaskId == task.Id);
        next.Items.Should().NotContain(i => i.Kind == ChangeSetItemKind.Superseded || i.Kind == ChangeSetItemKind.Created);
    }

    [Fact]
    public async Task CreatedAndSupersededItems_AreNeverApplied()
    {
        var world = await DocketAsync("m1", "m3");
        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release2, W.TaskIntent("m1", 1, Due, Final), W.TaskIntent("m4", 2, NewDue)), W.Release2);
        set.Items.Select(i => i.Kind).Should().BeEquivalentTo([ChangeSetItemKind.Created, ChangeSetItemKind.Superseded]);
        var rows = world.EngineRows.Count;

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().BeEmpty();
        result.Claims.Should().BeEmpty();
        world.EngineRows.Should().HaveCount(rows);
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAndRollback_RefuseAnInvalidOrTooLargeChangeSet_AndWriteNothing()
    {
        var world = await DocketAsync();
        var invalid = (await world.ComputeAsync(RecalcRun, V2(), W.Release2)) with { ReleaseId = "" };

        (await world.Service().ApplyAsync(invalid, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).RefusedCode.Should().Be(RecalculationCodes.CalculateAgain);
        (await world.Rollback().RollbackAsync(invalid, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).RefusedCode.Should().Be(RecalculationCodes.CalculateAgain);
        (await world.Service().ApplyAsync(ChangeSets.OfChanged(5001), FactCaller.ForBackgroundRun(), null, CancellationToken.None)).RefusedCode.Should().Be(ChangeSetStoreCodes.TooLarge);
        (await world.Rollback().RollbackAsync(ChangeSets.OfChanged(1), Guid.Empty, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).RefusedCode
            .Should().Be(EngineEventWriter.RouteUnknownCode);
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Compute_RefusesInputsThatAreNotOneReleaseOfDistinctActionsWithTheirOwnPlans()
    {
        var world = new W();
        var plan = V2();

        await world.Invoking(s => s.ComputeAsync(Guid.Empty, [new(W.Action, plan, W.Release2, W.Right)])).Should().ThrowAsync<ArgumentException>();
        await world.Invoking(s => s.ComputeAsync(RecalcRun, [])).Should().ThrowAsync<ArgumentException>();
        await world.Invoking(s => s.ComputeAsync(RecalcRun, [new(W.Action, plan, W.Release2, W.Right), new(W.Action, plan, W.Release2, W.Right)]))
            .Should().ThrowAsync<ArgumentException>();
        await world.Invoking(s => s.ComputeAsync(RecalcRun,
                [new(W.Action, plan, W.Release2, W.Right), new(W.OtherAction, W.PlanFor(W.OtherAction, W.Release1), W.Release1, W.Right)]))
            .Should().ThrowAsync<ArgumentException>();
        await world.Invoking(s => s.ComputeAsync(RecalcRun, [new(W.OtherAction, plan, W.Release2, W.Right)]))
            .Should().ThrowAsync<ArgumentException>("the plan is another Action's");
    }

    [Fact]
    public void TheCodes_FitTheErrorCodeColumn()
    {
        RecalculationCodes.All.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.recalc.", StringComparison.Ordinal)).And.OnlyHaveUniqueItems();
        RecalculationCodes.RollbackEmptyBefore.Should().Be("rules.recalc.rollback_empty_before");
    }

    private static void MakeSecure(W world, string target, Guid task)
    {
        switch (target)
        {
            case "the Task is owned by the Secure Record owner team":
                world.Rows[task]["owningteam"] = new EntityReference("team", W.SecureTeam);
                break;
            case "the Task is filed under a secure matter":
                world.Rows[task]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
                break;
            case "the Task is Restricted":
                world.Rows[task][InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
                break;
            case "the source Action is owned by the Secure Record owner team":
                world.Rows[W.Action]["owningteam"] = new EntityReference("team", W.SecureTeam);
                break;
        }
    }
}
