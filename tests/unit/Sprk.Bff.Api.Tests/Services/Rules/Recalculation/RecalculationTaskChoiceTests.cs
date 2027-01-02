using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// Task 408b-2: a recalculation and the Tasks a person left out when recording the Action. They are not proposed again; an apply stores the date the plan gives beside the one the
/// person saw. The Task m1 is there, the Task m2 was left out.
/// </summary>
public class RecalculationTaskChoiceTests
{
    private static readonly Guid EvaluationV1 = Guid.Parse("408b3000-0000-4000-8000-0000000e0001");
    private static readonly Guid RecalcRun = Guid.Parse("408b3000-0000-4000-8000-0000000f0001");
    private static readonly Guid RecalcRun2 = Guid.Parse("408b3000-0000-4000-8000-0000000f0002");
    private static readonly Guid Person = Guid.Parse("408b3000-0000-4000-8000-0000000000e1");
    private static readonly Guid Team = Guid.Parse("408b3000-0000-4000-8000-0000000000d1");
    private static readonly Guid ChoiceRow = RunRecorder.RunIdFor(W.Action, W.Right, RunRecorder.TaskChoicePassKey);

    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly LocalDate NewDue = new(2027, 3, 15);
    private static readonly LocalDate LaterDue = new(2027, 4, 15);

    private readonly W _world = new();

    private async Task DocketAsync(params string[] members) =>
        (await _world.EvaluateAsync(W.Plan(W.Release1, members.Select(m => (PlanIntent)W.TaskIntent(m, 1, Due)).ToArray()), EvaluationV1, W.Release1)).State
        .Should().Be(PlanExecutionState.Executed);

    private async Task LeaveOutAsync(string member = "m2") =>
        (await _world.Recorder().RecordTaskChoiceAsync(W.Action, W.Right, "US.PAT.OA.NONFINAL.MAILED", Person,
            [TaskChoiceRowTests.Entry(W.Action, W.Right, member, Due, W.RuleKey, reason: "handled elsewhere")], RecordOwnerResolution.Owned(Team), CancellationToken.None))
        .Should().Be(TaskChoiceWriteOutcome.Stored);

    /// <summary>m1 is there, m2 was left out.</summary>
    private async Task DocketWithOneLeftOutAsync()
    {
        await DocketAsync("m1");
        await LeaveOutAsync();
    }

    private static OutcomePlan Plan(LocalDate due, params string[] members) =>
        W.Plan(W.Release1, members.Select(m => (PlanIntent)W.TaskIntent(m, 1, due)).ToArray());

    private Task<RecalculationChangeSet> ComputeAsync(LocalDate due, Guid? run = null) => _world.ComputeAsync(run ?? RecalcRun, Plan(due, "m1", "m2"), W.Release1);

    private Task<RecalculationWriteResult> ApplyAsync(RecalculationChangeSet set) =>
        _world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), "corr-408b", CancellationToken.None);

    private string StoredChoice() => _world.Runs.Rows[ChoiceRow].GetAttributeValue<string>(RunRecorder.ResultColumn);

    private RunTaskChoice Choice() => RulesRunState.TryParse(StoredChoice())!.TaskChoice!;

    private void StoreAs(RunTaskChoice choice)
    {
        var state = RulesRunState.TryParse(StoredChoice())!;
        state.TaskChoice = choice;
        _world.Runs.Rows[ChoiceRow][RunRecorder.ResultColumn] = state.Serialize();
    }

    private static string Json(RecalculationChangeSet set) => JsonSerializer.Serialize(set);

    // ── The calculation ──

    [Fact(DisplayName = "A left-out Task is no item and in no count; the set names it apart, with the stored date and the plan's; the calculation writes nothing")]
    public async Task Compute_TaskLeftOutByTrustedChoice_IsNotListedAsCreated()
    {
        await DocketWithOneLeftOutAsync();
        var stored = StoredChoice();

        var set = await ComputeAsync(NewDue);

        set.Problem().Should().BeNull();
        set.Items.Should().ContainSingle().Which.Key.MemberKey.Should().Be("m1");
        (set.UnchangedCount, set.ErrorCount, set.HeldCount).Should().Be((0, 0, 0));
        set.LeftOutByPerson.Should().Equal(new LeftOutTaskDate(new ChangeSetMatchKey(W.Action, W.RuleKey, "m2"), W.Right, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 15)) { BeforeIsSeenDate = true });
        StoredChoice().Should().Be(stored);
        _world.Runs.Calls.Should().NotContain(c => c.StartsWith("conditional", StringComparison.Ordinal) || c.StartsWith("update", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "A choice that is not trusted leaves out nothing: the set is the one without a choice, and the log says the choice is not trusted")]
    public async Task Compute_ChoiceNotTrusted_IsAsWithoutAChoice()
    {
        await DocketAsync("m1");
        var without = await ComputeAsync(NewDue);
        await LeaveOutAsync();
        _world.Runs.Rows[ChoiceRow]["modifiedby"] = new EntityReference("systemuser", Person);
        _world.Log.Clear();

        var set = await ComputeAsync(NewDue);

        Json(set).Should().Be(Json(without));
        set.Items.Should().Contain(i => i.Kind == ChangeSetItemKind.Created && i.Key.MemberKey == "m2");
        _world.Log.Text.Should().Contain("[RULES-CHOICE]").And.Contain(nameof(TaskChoiceReadOutcome.NotTrusted));
    }

    [Fact(DisplayName = "A choice that cannot be read ends the calculation with its code; it is never taken for no choice")]
    public async Task Compute_ChoiceUnavailable_Throws()
    {
        await DocketWithOneLeftOutAsync();
        ChoiceReadFails();

        var compute = () => ComputeAsync(NewDue);

        (await compute.Should().ThrowAsync<RenewalGuardUnavailableException>()).Which.Code.Should().Be(RecalculationCodes.TaskChoiceUnavailable);
    }

    [Fact(DisplayName = "A plan that creates nothing asks for no choice")]
    public async Task Compute_NothingToCreate_ReadsNoChoice()
    {
        await DocketAsync("m1", "m2");
        ChoiceReadFails();

        (await ComputeAsync(NewDue)).Items.Should().HaveCount(2).And.OnlyContain(i => i.Kind == ChangeSetItemKind.Changed);
    }

    [Fact(DisplayName = "A Task that is there is matched and moved, whatever the choice says")]
    public async Task Compute_RealTaskOfTheSameKey_IsMatched()
    {
        await DocketAsync("m1", "m2");
        await LeaveOutAsync();

        var set = await _world.ComputeAsync(RecalcRun, Plan(NewDue, "m1", "m2", "m3"), W.Release1);

        set.LeftOutByPerson.Should().BeEmpty();
        set.Items.Where(i => i.Kind == ChangeSetItemKind.Changed).Select(i => i.Key.MemberKey).Should().BeEquivalentTo("m1", "m2");
    }

    [Fact(DisplayName = "The same Action type again as a new Action: its Task is proposed")]
    public async Task Compute_AnotherActionOfTheSameType_HasItsTask()
    {
        await LeaveOutAsync();
        var plan = W.PlanFor(W.OtherAction, W.Release1, W.TaskIntent("m2", 1, Due, action: W.OtherAction));

        var set = await _world.ComputeAsync(RecalcRun, [new RecalculationInput(W.OtherAction, plan, W.Release1, W.Right)]);

        set.LeftOutByPerson.Should().BeEmpty();
        set.Items.Should().ContainSingle().Which.Kind.Should().Be(ChangeSetItemKind.Created);
    }

    private void ChoiceReadFails() =>
        _world.Runs.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, ChoiceRow, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("the read timed out"));

    // ── The apply ──

    [Fact(DisplayName = "An applied set stores the newer date with its run; who, when, the seen date and that there was a reason stay; nothing is created")]
    public async Task Apply_StoresTheNewerDate()
    {
        await DocketWithOneLeftOutAsync();
        var before = Choice();

        (await ApplyAsync(await ComputeAsync(NewDue))).RetryCode.Should().BeNull();

        var after = Choice();
        (after.ChosenBy, after.ChosenAt).Should().Be((before.ChosenBy, before.ChosenAt));
        after.Tasks.Should().Equal(before.Tasks[0] with { NewerDueDate = "2027-03-15", NewerDueDateRunId = RecalcRun });
        (after.Tasks[0].SeenDueDate, after.Tasks[0].HasReason, after.Tasks[0].NotCounted).Should().Be(("2027-03-01", true, false));
        _world.EngineRows.Should().ContainSingle().Which.GetAttributeValue<string>(EngineEventColumns.MemberKey).Should().Be("m1");
        (await _world.Recorder().ReadTaskChoiceAsync(W.Action, W.Right, CancellationToken.None)).Outcome.Should().Be(TaskChoiceReadOutcome.Choice);
    }

    [Fact(DisplayName = "The next recalculation starts from the newer date, and a set applied again writes nothing")]
    public async Task Apply_Again_WritesNothing()
    {
        await DocketWithOneLeftOutAsync();
        var first = await ComputeAsync(NewDue);
        await ApplyAsync(first);
        var stored = StoredChoice();
        _world.Runs.Calls.Clear();

        await ApplyAsync(first);
        StoredChoice().Should().Be(stored);
        _world.Runs.Calls.Should().NotContain(c => c.StartsWith("conditional", StringComparison.Ordinal));

        var second = await ComputeAsync(LaterDue, RecalcRun2);
        second.LeftOutByPerson.Single().Before.Should().Be(new DateOnly(2027, 3, 15));
        await ApplyAsync(second);
        (Choice().Tasks[0].NewerDueDate, Choice().Tasks[0].NewerDueDateRunId, Choice().Tasks[0].SeenDueDate).Should().Be(("2027-04-15", RecalcRun2, "2027-03-01"));

        // An older set that is applied late does not take the date back.
        await ApplyAsync(first);
        Choice().Tasks[0].NewerDueDate.Should().Be("2027-04-15");
    }

    [Fact(DisplayName = "The row changed in between: it is read again and the date is stored over the new version")]
    public async Task Apply_RowChangedOnce_IsTriedAgain()
    {
        await DocketWithOneLeftOutAsync();
        var set = await ComputeAsync(NewDue);
        _world.Runs.BeforeConditionalUpdate = () => _world.Runs.Versions[ChoiceRow]++;

        (await ApplyAsync(set)).RetryCode.Should().BeNull();

        Choice().Tasks[0].NewerDueDate.Should().Be("2027-03-15");
        _world.Runs.Calls.Count(c => c.StartsWith("conditional", StringComparison.Ordinal)).Should().Be(2);
    }

    [Theory(DisplayName = "A conflict that stays, or a fault: the applied set stands, the choice keeps its date, and the next recalculation stores it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_DateNotStored_TheSetStands_AndTheNextOneStoresIt(bool conflict)
    {
        await DocketWithOneLeftOutAsync();
        var set = await ComputeAsync(NewDue);
        var stored = StoredChoice();
        var fails = true;
        var version = _world.Runs.Versions[ChoiceRow];
        _world.Runs.Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(RunRecorder.RunEntity, ChoiceRow, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (fails)
                    return Task.FromException(conflict ? new System.Data.DBConcurrencyException("version mismatch") : new TimeoutException("the write timed out"));
                _world.Runs.Rows[id][RunRecorder.ResultColumn] = fields[RunRecorder.ResultColumn];
                return Task.CompletedTask;
            });

        var result = await ApplyAsync(set);

        result.RetryCode.Should().BeNull();
        result.Items.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.Written);
        W.DateOf(_world.TaskOf("m1"), "sprk_duedate").Should().Be(new DateOnly(2027, 3, 15));
        StoredChoice().Should().Be(stored);
        _world.Log.Text.Should().Contain(conflict ? nameof(TaskChoiceRefreshOutcome.Conflict) : nameof(TaskChoiceRefreshOutcome.Unavailable));

        fails = false;
        await ApplyAsync(await ComputeAsync(NewDue, RecalcRun2));
        (Choice().Tasks[0].NewerDueDate, Choice().Tasks[0].NewerDueDateRunId).Should().Be(("2027-03-15", RecalcRun2));
    }

    [Fact(DisplayName = "An apply that is to be tried again stores no date yet")]
    public async Task Apply_NotFinal_StoresNoDate()
    {
        const string renewal = "period:4/due";
        _world.AddPeriod(4);
        await DocketAsync(renewal);
        await LeaveOutAsync();
        var set = await _world.ComputeAsync(RecalcRun, Plan(NewDue, renewal, "m2"), W.Release1);
        set.LeftOutByPerson.Should().ContainSingle();
        var stored = StoredChoice();
        _world.BeforeFacts = () => throw new TimeoutException("the read timed out");

        (await ApplyAsync(set)).RetryCode.Should().NotBeNull();

        StoredChoice().Should().Be(stored);
    }

    [Fact(DisplayName = "The new plan no longer has the Task: the old date stays and nothing is deleted")]
    public async Task Apply_MemberGone_KeepsTheChoice()
    {
        await DocketWithOneLeftOutAsync();
        await ApplyAsync(await ComputeAsync(NewDue));
        var stored = StoredChoice();

        var set = await _world.ComputeAsync(RecalcRun2, Plan(LaterDue, "m1", "m3"), W.Release1);
        await ApplyAsync(set);

        set.LeftOutByPerson.Should().BeEmpty();
        StoredChoice().Should().Be(stored);
    }

    [Fact(DisplayName = "An entry that does not count stays so: its Task is proposed, and an apply writes nothing to it")]
    public async Task Apply_EntryNotCounted_StaysSo()
    {
        await DocketWithOneLeftOutAsync();
        var other = await ComputeAsync(NewDue);
        StoreAs(Choice() with { Tasks = [Choice().Tasks[0] with { NotCounted = true }] });
        var stored = StoredChoice();

        var set = await ComputeAsync(NewDue);
        await ApplyAsync(set);
        await ApplyAsync(other); // computed while the entry still counted

        set.LeftOutByPerson.Should().BeEmpty();
        set.Items.Should().Contain(i => i.Kind == ChangeSetItemKind.Created && i.Key.MemberKey == "m2");
        StoredChoice().Should().Be(stored);
    }

    // ── The rollback ──

    private static readonly Guid RollbackRun = Guid.Parse("408b3000-0000-4000-8000-0000000f0009");

    private Task<RecalculationWriteResult> RollbackAsync(RecalculationChangeSet set, Guid? run = null) =>
        _world.Rollback().RollbackAsync(set, run ?? RollbackRun, FactCaller.ForBackgroundRun(), "corr-408b", CancellationToken.None);

    private int ConditionalWrites() => _world.Runs.Calls.Count(c => c.StartsWith("conditional", StringComparison.Ordinal));

    /// <summary>The set as production has it for a rollback: written to its report and read back.</summary>
    private static RecalculationChangeSet Stored(RecalculationChangeSet set) =>
        set with { LeftOutByPerson = ChangeSetReport.Read(ChangeSetReport.Write(set), set.RunId)!.LeftOutByPerson };

    private async Task<RecalculationChangeSet> AppliedAsync(LocalDate due, Guid run)
    {
        var set = Stored(await ComputeAsync(due, run));
        (await ApplyAsync(set)).RetryCode.Should().BeNull();
        return set;
    }

    [Fact(DisplayName = "Rollback after one apply: the choice is again the one the person made; asked again nothing is written")]
    public async Task Rollback_AfterOneApply_PutsBackToNone()
    {
        await DocketWithOneLeftOutAsync();
        var chosen = StoredChoice();
        var set = await AppliedAsync(NewDue, RecalcRun);
        StoredChoice().Should().NotBe(chosen);

        var result = await RollbackAsync(set);

        StoredChoice().Should().Be(chosen);
        result.LeftOutDates.Should().ContainSingle().Which.Should().Be(new LeftOutDateOutcome(set.LeftOutByPerson[0], RecalculationItemState.Written));
        result.Items.Should().ContainSingle("a left-out Task is no item").Which.State.Should().Be(RecalculationItemState.Written);
        W.DateOf(_world.TaskOf("m1"), "sprk_duedate").Should().Be(new DateOnly(2027, 3, 1));

        _world.Runs.Calls.Clear();
        (await RollbackAsync(set)).LeftOutDates.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.Written);
        ConditionalWrites().Should().Be(0);
        StoredChoice().Should().Be(chosen);
    }

    /// <summary>Rolls <paramref name="set"/> back under <paramref name="run"/> and gives what became of the Task that is there and of the one left out, which is the same.</summary>
    private async Task<(RecalculationItemState State, string? Code)> BothAsync(RecalculationChangeSet set, Guid run)
    {
        var result = await RollbackAsync(set, run);
        result.RetryCode.Should().BeNull();
        var there = result.Items.Should().ContainSingle().Subject;
        var left = result.LeftOutDates.Should().ContainSingle().Subject;
        (left.State, left.Code).Should().Be((there.State, there.Code), "a left-out Task's date is rolled back as a Task's is");
        W.DateOf(_world.TaskOf("m1"), "sprk_duedate").Should().Be(Choice().Tasks[0].DueDate.ToDateOnly());
        return (left.State, left.Code);
    }

    [Theory(DisplayName = "Two applies, rolled back in either order: each rollback ends the same for the Task that is there and the one left out; the first date comes back under the rollback's run, and the first set is superseded then")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rollback_AfterTwoApplies_IsTheSameForBoth(bool firstIsTriedBefore)
    {
        await DocketWithOneLeftOutAsync();
        var first = await AppliedAsync(NewDue, RecalcRun);
        var second = await AppliedAsync(LaterDue, RecalcRun2);
        (second.LeftOutByPerson[0].BeforeIsSeenDate, second.LeftOutByPerson[0].BeforeRunId).Should().Be((false, RecalcRun));
        Guid[] runs = [.. Enumerable.Range(0, 4).Select(_ => Guid.NewGuid())];
        if (firstIsTriedBefore)
            (await BothAsync(first, runs[0])).Should().Be((RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded));

        (await BothAsync(second, runs[1])).Should().Be((RecalculationItemState.Written, null));

        var back = Choice().Tasks[0];
        (back.NewerDueDate, back.NewerDueDateRunId).Should().Be(("2027-03-15", runs[1]));
        _world.Runs.Calls.Clear();
        (await BothAsync(second, runs[1])).Should().Be((RecalculationItemState.Written, null), "the same rollback again");
        ConditionalWrites().Should().Be(0);
        (await BothAsync(second, runs[2])).Should().Be((RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded), "another rollback of the same set");
        (await BothAsync(first, runs[3])).Should().Be((RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded));
        Choice().Tasks[0].Should().Be(back);
    }

    [Fact(DisplayName = "A later set gave the date since: it stays, nothing is written, and the result says so")]
    public async Task Rollback_LaterSetApplied_KeepsItsDate()
    {
        await DocketWithOneLeftOutAsync();
        var first = await AppliedAsync(NewDue, RecalcRun);
        await AppliedAsync(LaterDue, RecalcRun2);
        var stored = StoredChoice();
        _world.Runs.Calls.Clear();

        var result = await RollbackAsync(first);

        StoredChoice().Should().Be(stored);
        ConditionalWrites().Should().Be(0);
        result.LeftOutDates.Should().ContainSingle().Which.Should()
            .Be(new LeftOutDateOutcome(first.LeftOutByPerson[0], RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded));
    }

    [Fact(DisplayName = "Rollback: the row changed in between is read again, and the date is put back over the new version")]
    public async Task Rollback_RowChangedOnce_IsTriedAgain()
    {
        await DocketWithOneLeftOutAsync();
        var chosen = StoredChoice();
        var set = await AppliedAsync(NewDue, RecalcRun);
        _world.Runs.Calls.Clear();
        _world.Runs.BeforeConditionalUpdate = () => _world.Runs.Versions[ChoiceRow]++;

        (await RollbackAsync(set)).LeftOutDates.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.Written);

        StoredChoice().Should().Be(chosen);
        ConditionalWrites().Should().Be(2);
    }

    [Theory(DisplayName = "Rollback: a conflict that stays is in the result; after a fault the rollback is to be tried again, and then puts the date back")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_DateNotPutBack_IsInTheResult(bool conflict)
    {
        await DocketWithOneLeftOutAsync();
        var chosen = StoredChoice();
        var set = await AppliedAsync(NewDue, RecalcRun);
        var applied = StoredChoice();
        var fails = true;
        _world.Runs.Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(RunRecorder.RunEntity, ChoiceRow, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (fails)
                    return Task.FromException(conflict ? new System.Data.DBConcurrencyException("version mismatch") : new TimeoutException("the write timed out"));
                _world.Runs.Rows[id][RunRecorder.ResultColumn] = fields[RunRecorder.ResultColumn];
                return Task.CompletedTask;
            });

        var result = await RollbackAsync(set);

        StoredChoice().Should().Be(applied);
        var (state, code) = conflict
            ? (RecalculationItemState.Conflict, RecalculationCodes.StillChanging)
            : (RecalculationItemState.Unavailable, RecalculationCodes.TaskChoiceUnavailable);
        result.LeftOutDates.Should().ContainSingle().Which.Should().Be(new LeftOutDateOutcome(set.LeftOutByPerson[0], state, code));
        result.RetryCode.Should().Be(conflict ? null : code);

        fails = false;
        (await RollbackAsync(set)).RetryCode.Should().BeNull();
        StoredChoice().Should().Be(chosen);
    }

    [Fact(DisplayName = "Rollback: a choice that cannot be read has the rollback tried again; one that is not trusted is in the result, and nothing is written")]
    public async Task Rollback_ChoiceNotReadable()
    {
        await DocketWithOneLeftOutAsync();
        var set = await AppliedAsync(NewDue, RecalcRun);
        _world.Runs.Calls.Clear();
        _world.Runs.Rows[ChoiceRow]["modifiedby"] = new EntityReference("systemuser", Person);

        (await RollbackAsync(set)).LeftOutDates.Should().ContainSingle().Which.Should()
            .Be(new LeftOutDateOutcome(set.LeftOutByPerson[0], RecalculationItemState.NotFound, RecalculationCodes.TaskChoiceNotFound));

        ChoiceReadFails();
        (await RollbackAsync(set)).RetryCode.Should().Be(RecalculationCodes.TaskChoiceUnavailable);
        ConditionalWrites().Should().Be(0);
    }

    [Fact(DisplayName = "A stored set that does not say where the date was from is read; its rollback leaves the date, says so in the result, and logs ids only")]
    public async Task Rollback_SetWithoutTheEarlierRun_KeepsTheDate()
    {
        await DocketWithOneLeftOutAsync();
        var set = await AppliedAsync(NewDue, RecalcRun);
        var applied = StoredChoice();
        var text = System.Text.Encoding.UTF8.GetString(ChangeSetReport.Write(set));
        text.Should().Contain(",\"beforeIsSeenDate\":true");
        var read = ChangeSetReport.Read(System.Text.Encoding.UTF8.GetBytes(text.Replace(",\"beforeIsSeenDate\":true", string.Empty, StringComparison.Ordinal)), set.RunId);
        var old = set with { LeftOutByPerson = read!.LeftOutByPerson };
        _world.Log.Clear();

        var result = await RollbackAsync(old);

        StoredChoice().Should().Be(applied);
        result.LeftOutDates.Should().ContainSingle().Which.Should()
            .Be(new LeftOutDateOutcome(old.LeftOutByPerson[0], RecalculationItemState.Refused, RecalculationCodes.RollbackBeforeNotKnown));
        _world.Log.Text.Should().Contain(RecalculationCodes.RollbackBeforeNotKnown).And.Contain(W.Action.ToString("D")).And.NotContain("2027-03").And.NotContain("m2");
    }

    [Fact(DisplayName = "Rollback puts back the date alone: a mark set since that the entry does not count stays, as do who, when, the seen date and the reason")]
    public async Task Rollback_KeepsEverythingElse()
    {
        await DocketWithOneLeftOutAsync();
        var chosen = Choice();
        var set = await AppliedAsync(NewDue, RecalcRun);
        StoreAs(Choice() with { Tasks = [Choice().Tasks[0] with { NotCounted = true }] });

        await RollbackAsync(set);

        (Choice().ChosenBy, Choice().ChosenAt).Should().Be((chosen.ChosenBy, chosen.ChosenAt));
        Choice().Tasks.Should().Equal(chosen.Tasks[0] with { NotCounted = true });
    }

    [Fact(DisplayName = "The preview of a rollback says the date would be put back, and writes nothing")]
    public async Task Preview_WritesNothing()
    {
        await DocketWithOneLeftOutAsync();
        var set = await AppliedAsync(NewDue, RecalcRun);
        var applied = StoredChoice();
        _world.Runs.Calls.Clear();

        var result = await _world.Rollback().PreviewAsync(set, FactCaller.ForBackgroundRun(), CancellationToken.None);

        result.LeftOutDates.Should().ContainSingle().Which.State.Should().Be(RecalculationItemState.WouldBeWritten);
        StoredChoice().Should().Be(applied);
        ConditionalWrites().Should().Be(0);
    }

    [Theory(DisplayName = "The preview of a set that is rolled back already says the same for the Task that is there and the one left out, and writes nothing")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_AfterTheRollback_IsTheSameForBoth(bool anEarlierSetWasApplied)
    {
        await DocketWithOneLeftOutAsync();
        if (anEarlierSetWasApplied)
            await AppliedAsync(LaterDue, RecalcRun2);
        var set = await AppliedAsync(NewDue, RecalcRun);
        (await BothAsync(set, RollbackRun)).Should().Be((RecalculationItemState.Written, null));
        var stored = StoredChoice();
        _world.Runs.Calls.Clear();

        var preview = await _world.Rollback().PreviewAsync(set, FactCaller.ForBackgroundRun(), CancellationToken.None);

        var there = preview.Items.Should().ContainSingle().Subject;
        var left = preview.LeftOutDates.Should().ContainSingle().Subject;
        ((left.State, left.Code), (there.State, there.Code)).Should()
            .Be(((RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded), (RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded)));
        StoredChoice().Should().Be(stored);
        ConditionalWrites().Should().Be(0);
    }

    [Fact(DisplayName = "While an item of the rollback is to be tried again the date is not put back yet")]
    public async Task Rollback_NotFinal_PutsNothingBack()
    {
        const string renewal = "period:4/due";
        _world.AddPeriod(4);
        await DocketAsync(renewal);
        await LeaveOutAsync();
        _world.InForce = W.Release1;
        var set = (await _world.ComputeAsync(RecalcRun, Plan(NewDue, renewal, "m2"), W.Release1)) with { Origin = ChangeSetOrigin.Release };
        (await ApplyAsync(set)).RetryCode.Should().BeNull();
        var applied = StoredChoice();
        Choice().Tasks[0].NewerDueDateRunId.Should().Be(RecalcRun);
        _world.BeforeQuery = table =>
        {
            if (table == "sprk_ruleset")
                throw new TimeoutException("the read timed out");
        };

        var result = await RollbackAsync(set);

        result.RetryCode.Should().NotBeNull();
        result.LeftOutDates.Should().BeEmpty();
        StoredChoice().Should().Be(applied);
    }

    // ── The stored report ──

    [Fact(DisplayName = "The stored report keeps the left-out Tasks, with no person and no reason; a set without any has no such member")]
    public async Task Report_KeepsTheLeftOutTasks()
    {
        await DocketAsync("m1");
        var without = await ComputeAsync(NewDue);
        await LeaveOutAsync();
        var set = await ComputeAsync(NewDue);

        var bytes = ChangeSetReport.Write(set);
        var read = ChangeSetReport.Read(bytes, set.RunId);

        read!.LeftOutByPerson.Should().Equal(set.LeftOutByPerson);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        text.Should().Contain("\"leftOutByPerson\":").And.NotContain("handled elsewhere").And.NotContain(Person.ToString("D"));
        System.Text.Encoding.UTF8.GetString(ChangeSetReport.Write(without)).Should().NotContain("leftOutByPerson");
    }

    [Fact(DisplayName = "A set that names a left-out Task twice, or without its right, is not valid")]
    public void Problem_OfABadLeftOutTask()
    {
        var task = new LeftOutTaskDate(new ChangeSetMatchKey(W.Action, W.RuleKey, "m2"), W.Right, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 15));
        var set = ChangeSets.Mixed();

        (set with { LeftOutByPerson = [task] }).Problem().Should().BeNull();
        (set with { LeftOutByPerson = [task, task with { After = new DateOnly(2027, 4, 1) }] }).Problem().Should().NotBeNull();
        (set with { LeftOutByPerson = [task with { RightId = Guid.Empty }] }).Problem().Should().NotBeNull();
        (set with { LeftOutByPerson = [task with { BeforeIsSeenDate = true, BeforeRunId = RecalcRun }] }).Problem().Should().NotBeNull();
        (set with { LeftOutByPerson = [task with { BeforeRunId = Guid.Empty }] }).Problem().Should().NotBeNull();
    }
}
