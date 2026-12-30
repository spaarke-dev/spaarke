using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// An Action that names another right than the rows made from it, or no right any more (task 405ag, slices 2 and 3; uac-r2, 2026-12-25): what a run of the rows' own right
/// does with them and shows, what a run of the right the Action names now does, and the Action's right just before each write. The real executor, guards and writer over
/// <see cref="RenewalWorld"/>. The rows come from <see cref="RenewalWorld.OtherAction"/>, the one that changes; the runs of the rows' own right are those of
/// <see cref="RenewalWorld.ActionId"/>, another Action of the same right.
/// </summary>
public sealed class MovedActionTests
{
    private const string Due = "period:4/due";
    private const string Moved = "rules.exec.period_task_action_moved";
    private const string WithoutRight = "rules.exec.action_without_right";
    private const string ClaimOfAnother = "rules.exec.claim_of_another_right";
    private const string Mismatch = "rules.evaluate.right_mismatch";
    private const string Absent = "rules.evaluate.right_absent";
    private const string MoveBackOnly = " Move the Action back.";
    private const string NewAction = " Move the Action back, and record a new Action on the right it belongs to.";
    private const string TaskFirst = "The Action this Task was made from is about another right now.";
    private const string ItemFirst = "The Action this item was made from is now about another right, so this item was not updated and can't be confirmed.";
    private const string ClaimFirst = "This Action already has a Task or an item that was made for another right, so none was made for this one.";
    private const string NewActionHere = " Move the Action back, and record a new Action on this right.";
    private const string WithoutRightText = "This Action has no right any more. Its Tasks were left as they are. Check whether they are still needed.";
    private static readonly Guid IpsAction = Guid.Parse("405e0000-0000-8000-8000-000000000003");
    private static readonly RenewalCheckPeriod Four = new("period:4", [RenewalWorld.RuleKey]);

    // What a run plans, and what the row of it is.
    private const string Ordinary = "an ordinary Task";
    private const string OrdinaryHeld = "an ordinary held item";
    private const string Renewal = "a renewal Task";
    private const string RenewalHeld = "a renewal's held item";
    private const string Period = "a renewal period";

    private readonly RenewalWorld _world = new();

    // ── The Action names another right ──

    [Theory(DisplayName = "405ag must-fire: a period's Task whose Action is about another right now is the period's Task, open or closed: no second Task, already applied with its id, one review entry, and the Task is as it was; in both positions of the renewal switch")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task APeriodTask_WhoseActionMoved_IsThePeriodsTask(bool switchedOn, bool closed)
    {
        _world.SwitchedOn = switchedOn;
        var task = await MakeAsync(closed: closed);
        Move();
        var before = Copy(task);

        var result = await RunAsync("later");

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == Moved && i.EventId == task.Id && i.LookalikeEventId == null);
        Shown(result).Should().Equal((Moved, task.Id));
        result.Reviews!.Single().Should().Match<RunDiagnostic>(r => r.RuleKey == RenewalWorld.RuleKey && r.MemberKey == Due);
        RunDiagnostics.StatusOf(RunDiagnostics.WithExecution([], result.Intents, null, result.Reviews, out _)).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        _world.Members.Should().Equal(Due);
        Untouched(before, task);
    }

    [Theory(DisplayName = "405ag: a moved Action's Task is shown in every run, once a run: the first, the second, a delivery that is repeated and a check pass; nothing is shown before the move and after the Action is back")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ItIsShownInEveryRun(bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var task = await MakeAsync();
        var before = Copy(task);
        await IsNotShownAsync("before");
        Move();

        foreach (var (pass, check) in new[] { ("1", false), ("2", false), ("2", false), ("check", true) })
        {
            var result = await RunAsync(pass, check: check);

            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.EventId == task.Id, pass);
            Shown(result).Should().Equal([(Moved, task.Id)], pass);
        }

        Right(RenewalWorld.RightId);
        await IsNotShownAsync("after");
        _world.Members.Should().Equal(Due);
        Untouched(before, task);

        async Task IsNotShownAsync(string pass)
        {
            var result = await RunAsync(pass);
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == task.Id);
            result.Reviews.Should().BeNull();
        }
    }

    [Theory(DisplayName = "405ag: the period has two Tasks of the member and the Action of one of them moved: the other one answers, whichever comes first, and the moved Action's is shown")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BesideATaskOfThisRightsAction_OnlyTheMovedOneIsShown(bool movedComesFirst)
    {
        var first = await MakeAsync();
        _world.Events.Remove(first.Id);
        var second = await MakeAsync(RenewalWorld.ActionId);
        _world.Events.Add(first.Id, first);
        var movedRow = (first.Id.CompareTo(second.Id) < 0) == movedComesFirst ? first : second;
        Move(movedRow == first ? RenewalWorld.OtherAction : RenewalWorld.ActionId);
        var other = movedRow == first ? second : first;

        // The run is of a third Action of the right, so both rows' Actions are read.
        var third = Guid.Parse("405e0000-0000-4000-8000-000000000004");
        _world.Events[third] = Copy(_world.Events[RenewalWorld.OtherAction], third);
        Right(RenewalWorld.RightId, third);
        var result = await RunAsync("later", action: third);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == other.Id);
        Shown(result).Should().Equal((Moved, movedRow.Id));
        _world.Members.Should().HaveCount(2);
    }

    [Theory(DisplayName = "405ag must-fire: a moved Action's Task of another Task type keeps that answer, and no second Task is made beside it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMovedTaskOfAnotherType_GetsNoSecondTask(bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var task = await MakeAsync();
        Move();
        var before = Copy(task);

        var result = await RunAsync("later", type: "PAT.ANOTHER");

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskOtherType && i.LookalikeEventId == task.Id);
        Shown(result).Should().BeEmpty();
        _world.Members.Should().Equal(Due);
        Untouched(before, task);
    }

    [Theory(DisplayName = "405ag must-not-fire: a row of a moved Action that is not sealed to this right is not the period's Task: the Task is made, and nothing is shown for the move")]
    [InlineData("a person made it", true)]
    [InlineData("a person made it", false)]
    [InlineData("it is sealed to the other right", true)]
    [InlineData("it is sealed to the other right", false)]
    public async Task ARowNotSealedToThisRight_StaysALookalike(string kind, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var task = await MakeAsync();
        Move();
        if (kind == "a person made it")
        {
            task["createdby"] = new EntityReference("systemuser", RenewalWorld.Person);
        }
        else
        {
            task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.OtherRight);
            task.Sealed();
        }

        var result = await RunAsync("later");

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.EventId != task.Id && i.EventId != null
            && (kind == "a person made it" ? i.Code == ExecutorCodes.PeriodTaskLookalike && i.LookalikeEventId == task.Id : i.Code == null));
        result.Reviews.Should().BeNull();
        _world.Members.Should().Equal(Due, Due);
    }

    // ── The Action cannot be read, or was deleted ──

    [Theory(DisplayName = "405ag must-fire: the Action of a Task or of a held item cannot be read: the run is retried with nothing made and nothing said of a move or of no right; the next delivery answers")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AnActionThatCannotBeRead_IsRetried(bool switchedOn, bool held)
    {
        _world.SwitchedOn = switchedOn;
        var row = await MakeAsync(held: held);
        var before = Copy(row);
        Right(null);
        _world.BeforeRow = (_, id) => id == RenewalWorld.OtherAction ? throw new TimeoutException("dataverse") : Task.CompletedTask;

        var result = await RunAsync("later", held: held);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.PeriodTasksUnread));
        Shown(result).Should().BeEmpty();
        Rows().Should().ContainSingle();

        _world.BeforeRow = null;
        Shown(await RunAsync("later", held: held)).Should().Equal((WithoutRight, row.Id));
        Rows().Should().ContainSingle();
        Untouched(before, row);
    }

    [Theory(DisplayName = "405ag: a deleted Action has the answers it had: its Task, whose link Dataverse emptied, cannot be verified; while the link is still there the Task is the period's. Nothing is shown for a move or for no right")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ADeletedAction_AnswersAsBefore(bool switchedOn, bool linkEmptied)
    {
        _world.SwitchedOn = switchedOn;
        var task = await MakeAsync();
        _world.Events.Remove(RenewalWorld.OtherAction);
        if (linkEmptied)
            task.Attributes.Remove(EngineEventColumns.SourceAction);

        var result = await RunAsync("later");

        result.Intents!.Single().Should().Match<IntentOutcome>(i => linkEmptied
            ? i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == task.Id
            : i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == task.Id);
        result.Reviews.Should().BeNull();
        _world.Members.Should().Equal(Due);
    }

    // ── The Action has no right any more ──

    [Theory(DisplayName = "405ag must-fire: an Action without a right is shown in every run that reads its Task or its held item, once a run, and no second one is made; once the Action has its right again, nothing is shown")]
    [InlineData("open", true)]
    [InlineData("open", false)]
    [InlineData("closed", true)]
    [InlineData("closed", false)]
    [InlineData("an engine Action's", true)]
    [InlineData("an engine Action's", false)]
    [InlineData("held", true)]
    [InlineData("held", false)]
    public async Task AnActionWithoutARight_IsShownInEveryRun_AndNoSecondTaskIsMade(string kind, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var held = kind == "held";
        if (kind == "an engine Action's")
            MakeEngineAction();
        var row = await MakeAsync(closed: kind == "closed", held: held);
        var before = Copy(row);
        Right(null);

        foreach (var (pass, check) in new[] { ("1", false), ("2", false), ("2", false), ("check", true) })
        {
            var result = await RunAsync(pass, check: check, held: held);

            result.State.Should().Be(PlanExecutionState.Executed, pass);
            result.Intents!.Single().Should().Match<IntentOutcome>(
                i => i.State == (held ? nameof(IntentState.NotChosen) : nameof(IntentState.AlreadyApplied)) && i.Code == WithoutRight && i.EventId == row.Id, pass);
            Shown(result).Should().Equal([(WithoutRight, row.Id)], pass);
            Rows().Should().ContainSingle(pass);
        }

        Untouched(before, row);
        Right(RenewalWorld.RightId);
        (await RunAsync("after", held: held)).Reviews.Should().BeNull();
        Rows().Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag: a held item whose Action has no right is shown by a check pass whatever became of its period: settled, and not planned any more; never as an item that is not needed")]
    [InlineData("settled")]
    [InlineData("not planned")]
    public async Task AnItemWhoseActionHasNoRight_IsShownWhateverBecameOfThePeriod(string kind)
    {
        var raise = _world.Make().Only("period:4");
        await _world.RunAsync(raise, _world.Store(raise, "raise"));
        var item = await MakeAsync(held: true);
        Right(null);
        if (kind == "settled")
            _world.Write(_world.Renewal, "sprk_outcome", new OptionSetValue((int)Sprk.Bff.Api.Services.Ip.IpFactCodes.OutcomePaid));

        var plan = kind == "settled" ? Held(_world.Make().Only(Due)) : _world.Make().Only();
        var result = await _world.Executor().ExecuteAsync(_world.RequestOf(plan, _world.Store(plan, "check")) with { CheckPeriod = Four }, CancellationToken.None);

        Shown(result).Should().Equal((WithoutRight, item.Id));
        Rows().Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag: a held item whose Action has no right, beside the period's Task: the Task answers and both are shown for what they are")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnItemWhoseActionHasNoRight_BesideThePeriodsTask(bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var task = await MakeAsync(RenewalWorld.ActionId);
        _world.Events.Remove(task.Id);
        var item = await MakeAsync(held: true);
        _world.Events.Add(task.Id, task);
        Right(null);

        var result = await RunAsync("later", version: 4, held: true);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == ExecutorCodes.PeriodTaskExists && i.EventId == task.Id);
        Shown(result).Should().Equal((WithoutRight, item.Id));
        Rows().Should().HaveCount(2);
    }

    [Theory(DisplayName = "405ag must-fire: the run has read the Action and it has no right: that is said before its rows are judged, whatever they are: a Task of another type, an item of another rule version, an unverified row beside the Task")]
    [InlineData("another Task type")]
    [InlineData("another Task type, beside an unverified row")]
    [InlineData("an item of a later version")]
    [InlineData("an item that was planned from other dates")]
    public async Task AnActionReadWithoutARight_IsSaidBeforeItsRowsAreJudged(string kind)
    {
        var held = kind.StartsWith("an item", StringComparison.Ordinal);
        var row = await MakeAsync(held: held, version: 4);
        if (kind.EndsWith("unverified row", StringComparison.Ordinal))
        {
            var id = Guid.NewGuid();
            _world.Events[id] = Copy(row, id);
            _world.Events[id][EngineEventColumns.IntentKey] = "sha256:" + new string('0', 64);
        }

        Right(null);
        if (kind == "an item that was planned from other dates")
            _world.Grant = RenewalWorld.NewGrant;
        var count = Rows().Count;

        var result = await RunAsync("later", version: kind == "an item of a later version" ? 3 : 4, held: held, type: held ? null : "PAT.ANOTHER");

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == WithoutRight
            && (held ? i.EventId : i.LookalikeEventId) == row.Id);
        Shown(result).Should().Equal((WithoutRight, row.Id));
        Rows().Should().HaveCount(count);
    }

    [Theory(DisplayName = "405ag must-fire: rows of a right that is gone, which cannot be verified, are never counted as applied and get no second Task, as the period's Task and as the holder of the plan's own key; no text advises a delete")]
    [InlineData("the period's Task", true)]
    [InlineData("the period's Task", false)]
    [InlineData("the holder of the key", true)]
    [InlineData("the holder of the key", false)]
    public async Task UnverifiedRowsOfADeletedRight_AreNotApplied_MakeNoSecondTask_AndAdviseNoDelete(string kind, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var own = kind == "the holder of the key";
        var task = await MakeAsync(own ? RenewalWorld.ActionId : RenewalWorld.OtherAction);
        if (own)
            task.Attributes.Remove(EngineEventColumns.EngineRight);
        else
            task[EngineEventColumns.EngineSeal] = "v1:" + new string('0', 64);
        Right(null);
        var before = Copy(task);

        var result = await RunAsync("later");

        result.Intents!.Single().Should().Match<IntentOutcome>(i => own
            ? i.State == nameof(IntentState.Refused) && i.Code == ExecutorCodes.ClaimHolderUnverified
            : i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == task.Id);
        _world.Members.Should().Equal(Due);
        Untouched(before, task);
        ExecutorCodes.PeriodTaskUnprovenText.Should().Be(
            "This renewal period has an item or a Task whose rules marking could not be verified, so nothing was made beside it. Ask an administrator to check it.");
        RenewalItemCodes.PeriodTaskUnprovenText.Should().Be(
            "This renewal period has another item or Task whose rules marking could not be verified, so nothing was written. Ask an administrator to check it.");
    }

    // ── A run of the right the Action names now ──

    [Theory(DisplayName = "405ag must-fire: the key of an intent is held by a verified row of another right: not chosen, never already applied, with the row's id and one review entry in every run; nothing is made and the row is as it was; for every Task and held item, open or closed")]
    [InlineData(Ordinary, false, true)]
    [InlineData(Ordinary, true, true)]
    [InlineData(OrdinaryHeld, false, true)]
    [InlineData(OrdinaryHeld, true, true)]
    [InlineData(Renewal, false, true)]
    [InlineData(Renewal, false, false)]
    [InlineData(Renewal, true, true)]
    [InlineData(Renewal, true, false)]
    [InlineData(RenewalHeld, false, true)]
    [InlineData(RenewalHeld, false, false)]
    [InlineData(RenewalHeld, true, true)]
    [InlineData(RenewalHeld, true, false)]
    [InlineData(Period, false, true)]
    public async Task AClaimOfAnotherRight_IsNotChosen_AndShownInEveryRun(string kind, bool closed, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var row = await MakeOfAsync(kind, closed);
        Move();
        var before = Copy(row);

        foreach (var pass in new[] { "1", "2", "2" })
        {
            var result = await RunOfAsync(kind, pass, RenewalWorld.OtherRight);

            result.State.Should().Be(PlanExecutionState.Executed, pass);
            result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ClaimOfAnother && i.EventId == row.Id, pass);
            Shown(result).Should().Equal([(ClaimOfAnother, row.Id)], pass);
            result.Reviews!.Single().Should().Match<RunDiagnostic>(r => r.RuleKey == row.GetAttributeValue<string>(EngineEventColumns.RuleKey) && r.MemberKey == MemberOf(kind));
            StatusOf(result).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        }

        RowsOf(kind).Should().ContainSingle();
        Untouched(before, row);
    }

    [Theory(DisplayName = "405ag must-not-fire: the key is held by a verified row of the run's own right: already applied with its id, no code and nothing shown")]
    [InlineData(Ordinary, true)]
    [InlineData(OrdinaryHeld, true)]
    [InlineData(Renewal, true)]
    [InlineData(Renewal, false)]
    [InlineData(RenewalHeld, true)]
    [InlineData(RenewalHeld, false)]
    [InlineData(Period, true)]
    public async Task AClaimOfThisRight_IsAlreadyAppliedAsBefore(string kind, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var row = await MakeOfAsync(kind);

        var result = await RunOfAsync(kind, "later", RenewalWorld.RightId);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.Code == null && i.EventId == row.Id);
        result.Reviews.Should().BeNull();
        RowsOf(kind).Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag must-not-fire: a holder that is not verified is refused as before, whatever right it names: nothing is said of another right")]
    [InlineData(Ordinary, true)]
    [InlineData(Renewal, true)]
    [InlineData(Renewal, false)]
    public async Task AnUnverifiedHolder_IsRefusedAsBefore(string kind, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var row = await MakeOfAsync(kind);
        Move();
        row[EngineEventColumns.EngineSeal] = "v1:" + new string('0', 64);

        var result = await RunOfAsync(kind, "later", RenewalWorld.OtherRight);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Refused) && i.Code == ExecutorCodes.ClaimHolderUnverified);
        result.Reviews.Should().BeNull();
        RowsOf(kind).Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag must-fire: a key that is held for another right gets no other key: the run asks for the plan's own key alone, and the keys in the store stay the same")]
    [InlineData(Ordinary)]
    [InlineData(OrdinaryHeld)]
    [InlineData(Renewal)]
    [InlineData(RenewalHeld)]
    public async Task NoOtherKeyIsMade(string kind)
    {
        await MakeOfAsync(kind);
        Move();
        var stored = Keys();
        List<string> asked = [];
        _world.BeforeCreate = create =>
        {
            asked.Add(create.IntentKey);
            return Task.CompletedTask;
        };

        await RunOfAsync(kind, "later", RenewalWorld.OtherRight);

        asked.Should().Equal(PlanOf(kind).Plan.Intents.Single().IntentId);
        Keys().Should().Equal(stored);

        List<string?> Keys() => _world.Events.Values.Select(r => r.GetAttributeValue<string?>(EngineEventColumns.IntentKey)).ToList();
    }

    [Theory(DisplayName = "405ag: the way out leads to one Task of each right: the Action is back, its Task is the period's as before, and a new Action recorded on the other right makes that right's own")]
    [InlineData(Ordinary, true)]
    [InlineData(Renewal, true)]
    [InlineData(Renewal, false)]
    public async Task TheWayOut_LeadsToOneTask(string kind, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var row = await MakeOfAsync(kind);
        Move();
        Shown(await RunOfAsync(kind, "1", RenewalWorld.OtherRight)).Should().ContainSingle();

        Right(RenewalWorld.RightId);
        var back = await RunOfAsync(kind, "back", RenewalWorld.RightId);
        back.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.AlreadyApplied) && i.EventId == row.Id);
        back.Reviews.Should().BeNull();

        var action = Guid.Parse("405e0000-0000-4000-8000-000000000005");
        _world.Events[action] = Copy(_world.Events[RenewalWorld.OtherAction], action);
        Move(action);
        foreach (var (pass, state) in new[] { ("2", IntentState.Applied), ("3", IntentState.AlreadyApplied) })
        {
            var settled = await RunOfAsync(kind, pass, RenewalWorld.OtherRight, action: action);
            settled.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == state.ToString() && i.Code == null, pass);
            settled.Reviews.Should().BeNull(pass);
        }

        RowsOf(kind).Select(r => r.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id).Should().Equal(RenewalWorld.RightId, RenewalWorld.OtherRight);
    }

    // ── The Action's right, just before each write ──

    [Theory(DisplayName = "405ag must-fire: the Action is moved while the run writes an earlier Task of its plan: the next one is not written and stays owed, the run fails with the code of the evaluation and asks for a person; for every Task and held item, in both positions of the renewal switch")]
    [InlineData(Ordinary, true)]
    [InlineData(OrdinaryHeld, true)]
    [InlineData(Renewal, true)]
    [InlineData(Renewal, false)]
    [InlineData(RenewalHeld, true)]
    [InlineData(RenewalHeld, false)]
    public Task AnActionMovedJustBeforeTheWrite_WritesNothing(string kind, bool switchedOn) => ChangedDuringTheRunAsync(kind, switchedOn, () => Move(), Mismatch);

    [Theory(DisplayName = "405ag must-fire: the Action loses its right while the run writes an earlier Task of its plan: the next one is not written and stays owed, and the run fails with the code of the evaluation; a person's Action and one the engine made")]
    [InlineData(Ordinary, false, true)]
    [InlineData(Ordinary, true, true)]
    [InlineData(OrdinaryHeld, false, true)]
    [InlineData(Renewal, false, true)]
    [InlineData(Renewal, false, false)]
    [InlineData(Renewal, true, true)]
    [InlineData(Renewal, true, false)]
    [InlineData(RenewalHeld, false, true)]
    [InlineData(RenewalHeld, false, false)]
    public Task AnActionEmptiedJustBeforeTheWrite_WritesNothing(string kind, bool engineAction, bool switchedOn)
    {
        if (engineAction)
            MakeEngineAction();
        return ChangedDuringTheRunAsync(kind, switchedOn, () => Right(null), Absent);
    }

    private async Task ChangedDuringTheRunAsync(string kind, bool switchedOn, Action change, string code)
    {
        _world.SwitchedOn = switchedOn;
        DuringTheFirstCreate(change);

        var result = await RunOfAsync(kind, "1", RenewalWorld.RightId, two: true);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, code));
        result.Intents!.Should().HaveCount(2);
        result.Intents![0].Should().Match<IntentOutcome>(i => i.EventId != null && i.Code == null);
        result.Intents[1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == code && i.EventId == null);
        result.Reviews.Should().ContainSingle().Which.Should().Match<RunDiagnostic>(
            r => r.Severity == RunDiagnosticSeverity.Review && r.Code == code && r.RowIds!.Single() == RenewalWorld.OtherAction);
        RowsOf(kind).Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag must-fire: the Action is about another right, or about none, just before a renewal period is raised: no period row and no claim for the run's right, and the run fails with the code of the evaluation")]
    [InlineData(true, Mismatch)]
    [InlineData(false, Absent)]
    public async Task AnActionMovedBeforeThePeriodIsRaised_RaisesNothing(bool moved, string code)
    {
        Right(moved ? RenewalWorld.OtherRight : null);

        var result = await RunOfAsync(Period, "1", RenewalWorld.RightId);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, code));
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == code && i.EventId == null);
        Shown(result).Should().Equal((code, RenewalWorld.OtherAction));
        _world.Renewals.Should().BeEmpty();
        RowsOf(Period).Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag must-fire: the Action is moved between the read of a held item and the write that plans it again: the item is as it was and stays owed, and the run fails with the code of the evaluation; taken up again, it plans the item again once the Action is back")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnActionMovedBeforeItsItemIsPlannedAgain_LeavesTheItem(bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var item = await MakeOfAsync(RenewalHeld);
        var before = Copy(item);
        _world.Grant = RenewalWorld.NewGrant;
        _world.AfterInputs = () =>
        {
            _world.AfterInputs = null;
            Move();
            return Task.CompletedTask;
        };

        var result = await RunOfAsync(RenewalHeld, "later", RenewalWorld.RightId);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, Mismatch));
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == Mismatch && i.EventId == item.Id);
        Shown(result).Should().Equal((Mismatch, RenewalWorld.OtherAction));
        Untouched(before, item);

        Right(RenewalWorld.RightId);
        var back = await RunOfAsync(RenewalHeld, "later", RenewalWorld.RightId);
        back.State.Should().Be(PlanExecutionState.Executed);
        back.Intents!.Single().Should().Match<IntentOutcome>(i => i.Code == ExecutorCodes.HeldItemUpdated && i.EventId == item.Id);
        back.Reviews.Should().BeNull();
        RowsOf(RenewalHeld).Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag must-fire: the Action cannot be read just before a write: nothing is written and the run is retried, in both positions of the renewal switch, with nothing said of a move or of no right; the next delivery makes the Task")]
    [InlineData(Ordinary, true, false)]
    [InlineData(Ordinary, true, true)]
    [InlineData(OrdinaryHeld, true, false)]
    [InlineData(Renewal, true, false)]
    [InlineData(Renewal, false, false)]
    [InlineData(Renewal, true, true)]
    [InlineData(Renewal, false, true)]
    [InlineData(RenewalHeld, true, false)]
    [InlineData(RenewalHeld, false, false)]
    public async Task AnActionUnreadableJustBeforeTheWrite_IsRetried(string kind, bool switchedOn, bool finalDelivery)
    {
        _world.SwitchedOn = switchedOn;
        DuringTheFirstCreate(() => _world.BeforeRow = (_, id) => id == RenewalWorld.OtherAction ? throw new TimeoutException("dataverse") : Task.CompletedTask);

        var result = await RunOfAsync(kind, "1", RenewalWorld.RightId, two: true, finalDelivery: finalDelivery);

        var code = kind is Ordinary or OrdinaryHeld ? ExecutorCodes.ClaimFault : ExecutorCodes.RenewalInputsUnavailable;
        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, code));
        result.Intents![1].Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Failed) && i.Code == code && i.EventId == null);
        result.Reviews.Should().BeNull();
        RowsOf(kind).Should().BeEmpty();

        _world.BeforeRow = null;
        (await RunOfAsync(kind, "1", RenewalWorld.RightId, two: true)).State.Should().Be(PlanExecutionState.Executed);
        RowsOf(kind).Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag must-fire: the Action claims to be the engine's and is not verified just before a write: its right is not trusted, so nothing is written, and the run fails with that code")]
    [InlineData(Ordinary, true)]
    [InlineData(Renewal, true)]
    [InlineData(Renewal, false)]
    public Task AnActionThatIsNotVerifiedAnyMore_WritesNothing(string kind, bool switchedOn)
    {
        MakeEngineAction();
        return ChangedDuringTheRunAsync(kind, switchedOn, () => _world.Events[RenewalWorld.OtherAction][EngineEventColumns.EngineSeal] = "v1:" + new string('0', 64), ExecutorCodes.SealRefused);
    }

    [Theory(DisplayName = "405ag must-not-fire: the Action is still about the run's right: each Task and item is made, nothing is shown, and the Action is read once for each write; a person's Action and one the engine made")]
    [InlineData(Ordinary, false, true)]
    [InlineData(Ordinary, true, true)]
    [InlineData(OrdinaryHeld, false, true)]
    [InlineData(Renewal, false, true)]
    [InlineData(Renewal, false, false)]
    [InlineData(Renewal, true, true)]
    [InlineData(RenewalHeld, false, true)]
    [InlineData(RenewalHeld, false, false)]
    public async Task AnActionStillAboutTheRight_GetsItsTask(string kind, bool engineAction, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        if (engineAction)
            MakeEngineAction();
        var reads = 0;
        _world.BeforeRow = (_, id) =>
        {
            reads += id == RenewalWorld.OtherAction ? 1 : 0;
            return Task.CompletedTask;
        };

        var result = await RunOfAsync(kind, "1", RenewalWorld.RightId, two: true);

        var state = kind is OrdinaryHeld or RenewalHeld ? IntentState.AwaitingConfirmation : IntentState.Applied;
        result.Intents!.Should().HaveCount(2).And.OnlyContain(i => i.State == state.ToString() && i.Code == null && i.EventId != null);
        result.Reviews.Should().BeNull();
        RowsOf(kind).Should().ContainSingle();
        reads.Should().Be(2);
    }

    [Theory(DisplayName = "405ag must-not-fire: the check just before a write is a plan's: a recalculation's date and the confirmation of a held item answer about a moved Action as they do without it")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ARecalculationAndAConfirmation_AreNotAskedTheActionsRight(bool recalculation, bool switchedOn)
    {
        _world.SwitchedOn = switchedOn;
        var made = PlanOf(Renewal);
        var request = _world.RequestOf(made, _world.Store(made, "1"));
        Move();
        await using var plans = _world.Guard().Begin(request);
        await using var session = recalculation ? _world.Guard().BeginRecalculation(request, underRelease: null) : _world.Guard().BeginHeldItem(request, throughPeriod: 4);
        var rule = made.Plan.Intents.Single().Rule.RuleKey;

        (await session.PassAsync(rule, 4, [], raises: false, CancellationToken.None)).Should().Match<RenewalPass>(p => p.Proof != null && p.Now.ActionCode == null);
        await session.DisposeAsync();
        (await plans.PassAsync(rule, 4, [], raises: false, CancellationToken.None)).Should().Match<RenewalPass>(p => p.Proof == null && p.Now.ActionCode == Mismatch, "the plan's own write is asked");
    }

    [Fact(DisplayName = "405ag: an Action that is gone just before a write is left to the create, which has the answers it had")]
    public async Task AnActionThatIsGone_IsLeftToTheCreate()
    {
        var asked = 0;
        DuringTheFirstCreate(() =>
        {
            _world.Events.Remove(RenewalWorld.OtherAction);
            _world.BeforeCreate = _ => Task.FromResult(asked++);
        });

        var result = await RunOfAsync(Ordinary, "1", RenewalWorld.RightId, two: true);

        asked.Should().Be(1);
        result.Reviews.Should().BeNull();
    }

    // ── The texts ──

    [Theory(DisplayName = "405ag must-fire: for one of IP's own Actions, and when that cannot be told, the text says only to move the Action back: no new Action")]
    [InlineData("IP's")]
    [InlineData("the creator was not read")]
    [InlineData("the application is not known")]
    public void AnIpActionsText_SaysOnlyMoveItBack(string kind)
    {
        var ip = SourceActionNow.IsIpAction(ActionRow(IpsAction, kind == "the creator was not read" ? null : RenewalWorld.App), kind == "the application is not known" ? Guid.Empty : RenewalWorld.App);

        ip.Should().Be(kind == "IP's" ? true : null);
        ExecutorCodes.ActionMovedShown(item: false, ip, mayReadAction: true).Should().Be((Moved, TaskFirst + MoveBackOnly));
        ExecutorCodes.ActionMovedShown(item: true, ip, mayReadAction: true).Should().Be((ExecutorCodes.HeldItemActionMoved, ItemFirst + MoveBackOnly));
        foreach (var item in new[] { false, true })
            ExecutorCodes.ClaimOfAnotherRightShown(item, ip, mayReadAction: true).Should().Be((ClaimOfAnother, ClaimFirst + MoveBackOnly));
    }

    [Theory(DisplayName = "405ag must-not-fire: an Action that is not IP's gets the move back and the new Action: a person's, one of the application with another id, one a person has made with an id like IP's, and one made for a person")]
    [InlineData("a person's")]
    [InlineData("the application's, another id")]
    [InlineData("a person's, an id like IP's")]
    [InlineData("made for a person, an id like IP's")]
    public void APersonsActionsText_NamesTheNewAction(string kind)
    {
        var action = ActionRow(kind.EndsWith("like IP's", StringComparison.Ordinal) ? IpsAction : RenewalWorld.OtherAction, kind.StartsWith("a person's", StringComparison.Ordinal) ? RenewalWorld.Person : RenewalWorld.App);
        if (kind.StartsWith("made for", StringComparison.Ordinal))
            action["createdonbehalfby"] = new EntityReference("systemuser", RenewalWorld.Person);

        var ip = SourceActionNow.IsIpAction(action, RenewalWorld.App);

        ip.Should().BeFalse();
        ExecutorCodes.ActionMovedShown(item: false, ip, mayReadAction: true).Should().Be((Moved, TaskFirst + NewAction));
        foreach (var item in new[] { false, true })
            ExecutorCodes.ClaimOfAnotherRightShown(item, ip, mayReadAction: true).Should().Be((ClaimOfAnother, ClaimFirst + NewActionHere));
    }

    [Fact(DisplayName = "405ag: the text of a moved Action's held item names the move back first, then the new Action")]
    public void AHeldItem_NamesTheMoveBackFirst() =>
        ExecutorCodes.ActionMovedShown(item: true, ipAction: false, mayReadAction: true).Should().Be((ExecutorCodes.HeldItemActionMoved, ItemFirst + NewAction));

    [Fact(DisplayName = "405ag must-fire: no text about an Action that is not about the row's right advises a delete or names a next calculation, whoever recorded the Action and whoever reads it; and none about an Action without a right says to move it back")]
    public void NoText_AdvisesADelete()
    {
        foreach (var item in new[] { false, true })
        {
            ExecutorCodes.ActionWithoutRightShown(item, mayReadAction: true).Should().Be((WithoutRight, WithoutRightText));
            foreach (var (ip, mayRead) in from ip in new bool?[] { true, false, null } from mayRead in new[] { true, false } select (ip, mayRead))
            {
                foreach (var text in new[]
                         {
                             ExecutorCodes.ActionMovedShown(item, ip, mayRead).Text, ExecutorCodes.ClaimOfAnotherRightShown(item, ip, mayRead).Text,
                             ExecutorCodes.ActionWithoutRightShown(item, mayRead).Text,
                         })
                {
                    text.Should().NotContainEquivalentOf("delete").And.NotContainEquivalentOf("next calculation");
                }
            }
        }
    }

    [Fact(DisplayName = "405ag must-fire: a reader who may not read the Action gets the text any such row has, with no word about an Action and none about a right")]
    public void AReaderWhoMayNotReadTheAction_GetsTheNeutralText()
    {
        foreach (var ip in new bool?[] { true, false, null })
        {
            Neutral(item: false).Should().Be(ExecutorCodes.ActionMovedShown(item: false, ip, mayReadAction: false));
            Neutral(item: true).Should().Be(ExecutorCodes.ActionMovedShown(item: true, ip, mayReadAction: false));
            Neutral(item: false).Should().Be(ExecutorCodes.ClaimOfAnotherRightShown(item: false, ip, mayReadAction: false));
            Neutral(item: true).Should().Be(ExecutorCodes.ClaimOfAnotherRightShown(item: true, ip, mayReadAction: false));
        }

        foreach (var item in new[] { false, true })
        {
            ExecutorCodes.ActionWithoutRightShown(item, mayReadAction: false).Should().Be(Neutral(item));
            Neutral(item).Text.Should().NotContainEquivalentOf("action").And.NotContainEquivalentOf("right");
        }

        static (string Code, string Text) Neutral(bool item) => item
            ? (ExecutorCodes.HeldItemNotUpdated, ExecutorCodes.HeldItemNotUpdatedText)
            : (ExecutorCodes.PeriodTaskExists, RenewalItemCodes.PeriodTaskExistsText);
    }

    [Fact(DisplayName = "405ag must-fire: the other right is not named where it is not known whether the reader may read it: the run's result holds neither right, and no text names a right or an id")]
    public async Task TheOtherRight_IsNamedOnlyToAReaderWhoMayReadIt()
    {
        var row = await MakeOfAsync(Ordinary);
        Move();

        var result = await RunOfAsync(Ordinary, "later", RenewalWorld.OtherRight);

        Shown(result).Should().Equal((ClaimOfAnother, row.Id));
        System.Text.Json.JsonSerializer.Serialize(result).Should().NotContainAny(RenewalWorld.RightId.ToString(), RenewalWorld.OtherRight.ToString());
        foreach (var (item, ip) in from item in new[] { false, true } from ip in new bool?[] { true, false, null } select (item, ip))
            ExecutorCodes.ClaimOfAnotherRightShown(item, ip, mayReadAction: true).Text.Should().NotMatchRegex("[0-9{}\"]");
    }

    // ── Helpers ──

    private static string MemberOf(string kind) => kind switch { Ordinary or OrdinaryHeld => "reminder", Period => "period:4", _ => Due };

    /// <summary>The rows of what <paramref name="kind"/> plans, in the order they were made.</summary>
    private List<Entity> RowsOf(string kind) => _world.Events.Values.Where(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == MemberOf(kind)).ToList();

    /// <summary>The plan of an evaluation of <paramref name="action"/> for one <paramref name="kind"/> of row; <paramref name="two"/>: with another of the same kind before it.</summary>
    private RenewalWorld.MadePlan PlanOf(string kind, Guid? action = null, bool two = false)
    {
        var source = action ?? RenewalWorld.OtherAction;
        var made = _world.Make(action: source, other: true);
        made = two && kind is Renewal or RenewalHeld ? made.Only("period:4/instruction", Due) : made.Only(MemberOf(kind));
        if (two && kind is Ordinary or OrdinaryHeld)
        {
            var only = (CreateTaskIntent)made.Plan.Intents.Single();
            var earlier = only with { MemberKey = "earlier", IntentId = IntentId.Compute(source.ToString("D"), only.Rule, IntentKind.CreateTask, "earlier") };
            made = made with { Plan = made.Plan with { Intents = [earlier, only] } };
        }

        return kind is OrdinaryHeld or RenewalHeld ? Held(made) : made;
    }

    /// <summary>The one row of <paramref name="kind"/> that a run of the Action made for the right.</summary>
    private async Task<Entity> MakeOfAsync(string kind, bool closed = false)
    {
        (await RunOfAsync(kind, "made", RenewalWorld.RightId)).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        var row = RowsOf(kind).Single();
        if (closed)
            _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        return row;
    }

    /// <summary>A run of the Action (<see cref="RenewalWorld.OtherAction"/>) for <paramref name="right"/>.</summary>
    private Task<PlanExecutionResult> RunOfAsync(string kind, string pass, Guid right, bool two = false, bool finalDelivery = false, Guid? action = null)
    {
        var made = PlanOf(kind, action, two);
        made = made with { Inputs = made.Inputs! with { ActionRightId = right } };
        return _world.Executor().ExecuteAsync(_world.RequestOf(made, _world.Store(made, pass, right: right), finalDelivery) with { RightId = right }, CancellationToken.None);
    }

    /// <summary>Something else happens while the run makes the first row of its plan.</summary>
    private void DuringTheFirstCreate(Action happens) => _world.BeforeCreate = _ =>
    {
        _world.BeforeCreate = null;
        happens();
        return Task.CompletedTask;
    };

    private static RulesRunStatus StatusOf(PlanExecutionResult result) =>
        RunDiagnostics.StatusOf(RunDiagnostics.WithExecution([], result.Intents, null, result.Reviews, out _));

    /// <summary>The period's due Task (or, <paramref name="held"/>, its item that waits for a person), made by a run of <paramref name="action"/>.</summary>
    private async Task<Entity> MakeAsync(Guid? action = null, bool closed = false, bool held = false, int version = 3)
    {
        var plan = _world.Make(version: version, action: action ?? RenewalWorld.OtherAction).Only(Due);
        plan = held ? Held(plan) : plan;
        var before = Rows().Select(r => r.Id).ToHashSet();
        (await _world.RunAsync(plan, _world.Store(plan, "made"))).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        var row = Rows().Single(r => !before.Contains(r.Id));
        if (closed)
            _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        return row;
    }

    /// <summary>A run of another Action of the rows' right that plans the due Task again.</summary>
    private Task<PlanExecutionResult> RunAsync(string pass, bool check = false, bool held = false, int version = 3, string? type = null, Guid? action = null)
    {
        var plan = _world.Make(version: version, action: action).Only(Due);
        plan = held ? Held(plan) : plan;
        if (type is not null)
            plan = plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => (PlanIntent)((CreateTaskIntent)i with { TypeCode = type })).ToList() } };
        return _world.Executor().ExecuteAsync(_world.RequestOf(plan, _world.Store(plan, pass)) with { CheckPeriod = check ? Four : null }, CancellationToken.None);
    }

    private static RenewalWorld.MadePlan Held(RenewalWorld.MadePlan plan) =>
        plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => (PlanIntent)((CreateTaskIntent)i with { Gate = ContentGate.Confirm })).ToList() } };

    private void Move(Guid? action = null) => Right(RenewalWorld.OtherRight, action);

    /// <summary>The Action names <paramref name="right"/> from now on; null: none, as after the right was deleted. An engine Action's own right is its stamp.</summary>
    private void Right(Guid? right, Guid? action = null)
    {
        var row = _world.Events[action ?? RenewalWorld.OtherAction];
        var engine = row.Contains(EngineEventColumns.EngineSeal);
        var column = engine ? EngineEventColumns.EngineRight : EngineEventRegardingLock.RightColumn;
        if (right is { } id)
            row[column] = new EntityReference("sprk_ipright", id);
        else
            row.Attributes.Remove(column);
    }

    /// <summary>The other Action is one the engine made for this right: a seal, and its right in the engine's own column.</summary>
    private void MakeEngineAction()
    {
        var action = Outcomes.Events.EventOutcomeTestData.EngineRow(RenewalWorld.OtherAction,
            ("createdby", new EntityReference("systemuser", RenewalWorld.App)), ("sprk_eventtypecode", "ASSET.GRANT.RECORDED"));
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalWorld.RightId);
        action.RowVersion = "1";
        _world.Events[RenewalWorld.OtherAction] = action.Sealed();
    }

    private static Entity ActionRow(Guid id, Guid? creator)
    {
        var action = new Entity(EngineEventColumns.Table, id);
        if (creator is { } by)
            action["createdby"] = new EntityReference("systemuser", by);
        return action;
    }

    /// <summary>The rows of the period's member, Tasks and items, open and closed.</summary>
    private List<Entity> Rows() => _world.Events.Values.Where(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == Due).ToList();

    private static List<(string? Code, Guid Id)> Shown(PlanExecutionResult result) =>
        (result.Reviews ?? []).Where(r => r is { Kind: RunDiagnostics.RenewalPeriodReviewKind, Severity: RunDiagnosticSeverity.Review }).Select(r => (r.Code, r.RowIds!.Single())).ToList();

    private static Entity Copy(Entity row, Guid? id = null)
    {
        var copy = new Entity(row.LogicalName, id ?? row.Id) { RowVersion = row.RowVersion };
        copy.Attributes.AddRange(row.Attributes);
        return copy;
    }

    private static void Untouched(Entity before, Entity after)
    {
        after.RowVersion.Should().Be(before.RowVersion);
        after.Attributes.Should().BeEquivalentTo(before.Attributes);
    }
}
