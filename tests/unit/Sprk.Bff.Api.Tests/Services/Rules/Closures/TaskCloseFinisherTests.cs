using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;
using ContentCompletionOutcome = Spaarke.Rules.Model.ContentCompletionOutcome;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>spaarke-rules-engine-r1 task 408b-2: the finisher of closes: what it finishes, what it stops, what lands on the list, its limits and its sources.</summary>
[Trait("Category", "Unit")]
public sealed class TaskCloseFinisherTests
{
    /// <summary>A close with a list that ended after the step <paramref name="after"/>.</summary>
    private static async Task<ListCloseRig> EndedAsync(string after = "the close")
    {
        var rig = await ListCloseRig.CreateAsync();
        ListCloseTests.EndAfter(rig, after);
        await rig.CloseAsync(rig.TheFirst);
        ListCloseTests.EndAfter(rig, "nothing");
        return rig;
    }

    [Theory(DisplayName = "408b-2: wherever the process ended after the close, the finisher completes it with the choice, the person and the day of the record; one Action, one run")]
    [InlineData("the close")]
    [InlineData("the claim")]
    [InlineData("the choice row")]
    [InlineData("the submit")]
    public async Task Finishes(string after)
    {
        var rig = await EndedAsync(after);

        (await rig.FinishAsync()).Should().Be(new TaskCloseFinishRun(1, 1, 0, 0, 0, false));

        await rig.ShouldLeaveOutTheFirstAsync();
        var record = rig.Records.Single();
        record.Should().Match<RunCloseChoice>(r => r.Started && r.Tries == 1 && r.Ended == null);
        (await rig.ChoiceRowAsync()).Should().Match<RunTaskChoice>(c => c.ChosenBy == Person && c.ChosenAt == record.ChosenAt);
        rig.Rows.Claims.Rows.Should().ContainSingle();
        rig.Rows.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
        (await rig.FinishAsync()).Met.Should().Be(0, "it does not wait any more");
    }

    [Fact(DisplayName = "408b-2: an open record, of a close that was not written, is no work")]
    public async Task AnOpenRecord_IsLeftAlone()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.BeforeTransaction = () => throw new TimeoutException();
        ListCloseTests.Refused(await rig.CloseAsync(rig.TheFirst), 503, ClosureCodes.CloseUnconfirmed);

        (await rig.FinishAsync()).Met.Should().Be(0);
        rig.Records.Should().ContainSingle();
        rig.Rows.Submitted.Should().BeEmpty();

        (await rig.CloseAsync(rig.TheFirst)).Value.Should().NotBeNull("the Task is still open; the next close has a record of its own");
        rig.Records.Should().HaveCount(2);
    }

    [Theory(DisplayName = "408b-2: what is not this close any more is stopped for good and creates nothing; it is listed when the Task is closed and has no completion Action that was evaluated")]
    [InlineData("reopened", CloseFinishCodes.TaskOpen, false)]
    [InlineData("deleted task", CloseFinishCodes.TaskGone, false)]
    [InlineData("other date", CloseFinishCodes.OtherClose, true)]
    [InlineData("other date, recorded", CloseFinishCodes.OtherClose, false)]
    [InlineData("other date, held by another row", CloseFinishCodes.OtherClose, true)]
    [InlineData("other person", CloseFinishCodes.OtherClose, true)]
    [InlineData("other action", CloseFinishCodes.ActionChanged, true)]
    [InlineData("action moved", CloseFinishCodes.RightChanged, true)]
    [InlineData("deleted action", CompletionCodes.DeletedByPerson, false)]
    [InlineData("broken seal", CloseFinishCodes.NotVerified, true)]
    public async Task Stops(string what, string code, bool listed)
    {
        var rig = await EndedAsync();
        var recorded = what is "other date, recorded" or "other date, held by another row";
        switch (what)
        {
            case "reopened": rig.Reopen(); break;
            case "deleted task": rig.Rows.Rows.TryRemove(TaskA, out _); break;
            case "other date" or "other date, recorded" or "other date, held by another row": rig.Task_[EventStateColumns.CompletedDate] = Today.ToDateTime(TimeOnly.MinValue).AddDays(-1); break;
            case "other person": rig.Provenance(t => t.Replace(Person.ToString("D"), ListCloseRig.Other.ToString("D"), StringComparison.Ordinal)); break;
            case "other action": rig.Task_[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.NewGuid()); rig.Task_.Sealed(); break;
            case "action moved": rig.Rows.PersonsAction(Guid.NewGuid()); break;
            case "deleted action": rig.DeletedByAPerson(); break;
            case "broken seal": rig.Task_[EngineEventColumns.RuleKey] = "another.rule"; break;
        }

        if (recorded)
        {
            rig.Rows.Claims.Rows[rig.Key] = (Guid.NewGuid(), Guid.NewGuid(), null!);
            StartRun(rig);
        }

        if (what == "other date, held by another row")
            rig.Rows.Claims.HoldersUnverified = true;

        (await rig.FinishAsync()).Should().Be(new TaskCloseFinishRun(1, 0, 1, listed ? 1 : 0, 0, false));

        rig.Records.Single().Should().Match<RunCloseChoice>(r => !r.Started && r.Ended == code && r.Listed == listed);
        rig.Rows.Claims.Rows.Should().HaveCount(recorded ? 1 : 0);
        rig.Rows.Submitted.Should().BeEmpty();
        (await rig.Rows.Runs().CloseChoiceCasesAsync(default)).Closes.Should().HaveCount(listed ? 1 : 0);
        (await rig.FinishAsync()).Met.Should().Be(0, "for good");
    }

    [Fact(DisplayName = "408b-2: a stopped close is still finished by the person who closes the Task again, and leaves the list")]
    public async Task AStoppedClose_IsFinishedByARepeat()
    {
        var rig = await EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        for (var i = 0; i < TaskCloseFinisher.MaxTries + 1; i++)
            await rig.FinishAsync();
        rig.Records.Single().Listed.Should().BeTrue();
        rig.Rows.Claims.FailCreates = false;

        (await rig.CloseAsync(null)).Value.Should().NotBeNull();

        await rig.ShouldLeaveOutTheFirstAsync();
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Started && !r.Listed && r.Ended == null);
    }

    [Fact(DisplayName = "408b-2 must-fire: another close whose Action is there and was never evaluated: looked at again, and listed when the tries are spent")]
    public async Task OtherClose_RecordedAndNotEvaluated_IsListedInTheEnd()
    {
        var rig = await EndedAsync("the choice row");
        rig.Task_[EventStateColumns.CompletedDate] = Today.ToDateTime(TimeOnly.MinValue).AddDays(-1);

        (await rig.FinishAsync()).Stopped.Should().Be(0);
        rig.Records.Single().Ended.Should().BeNull();
        for (var i = 0; i < TaskCloseFinisher.MaxTries; i++)
            await rig.FinishAsync();

        rig.Records.Single().Should().Match<RunCloseChoice>(r => !r.Started && r.Listed && r.Ended != null);
        rig.Rows.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2 must-fire: a close with a list stopped before its submit, the Task was opened and closed again without a list: every Task is created")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedAgainWithoutAList_TheEarlierChoiceIsDropped(bool finisherBetween)
    {
        var rig = await EndedAsync("the choice row");
        (await rig.ChoiceRowAsync())!.Tasks.Should().NotBeEmpty();
        rig.Reopen();
        if (finisherBetween)
            await rig.FinishAsync();

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        rig.CloseIdOnTheTask.Should().BeNull();
        (await rig.ChoiceRowAsync())!.Tasks.Should().OnlyContain(t => t.NotCounted);
        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "408b-2: the same, and the earlier choice cannot be marked: nothing is submitted, and the next repeat does it")]
    public async Task ClosedAgainWithoutAList_NotMarked_NothingIsSubmitted()
    {
        var rig = await EndedAsync("the choice row");
        rig.Reopen();
        rig.Rows.RunUpdateFault = new TimeoutException();

        ListCloseTests.Refused(await rig.CloseAsync(null), 503, ClosureCodes.CompletionNotEnqueued);

        rig.Rows.Submitted.Should().BeEmpty();
        rig.Rows.RunUpdateFault = null;
        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");
        (await rig.ChoiceRowAsync())!.Tasks.Should().OnlyContain(t => t.NotCounted);
    }

    [Theory(DisplayName = "408b-2 must-fire: the close of the Task was changed after the Action had the choice: what the list says is what happens")]
    [InlineData(false, TaskChoiceNotUsed.NotTrusted)]
    [InlineData(true, TaskChoiceNotUsed.AlreadyRecorded)]
    public async Task TheCloserIsAnother_AfterTheChoiceRow(bool evaluated, string reason)
    {
        var rig = await EndedAsync("the choice row");
        rig.Provenance(t => t.Replace(Person.ToString("D"), ListCloseRig.Other.ToString("D"), StringComparison.Ordinal));
        if (evaluated)
            StartRun(rig);

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        (await rig.ChoiceRowAsync())!.Tasks.Should().OnlyContain(t => t.NotCounted == !evaluated);
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Listed && r.Ended == reason);
    }

    /// <summary>The Task of a close with a list that ended after <paramref name="after"/> is found open or with another close, and has the first close again after that.</summary>
    private static async Task<ListCloseRig> ClosedAgainAsync(string after, string found)
    {
        var rig = await EndedAsync(after);
        var before = new[] { EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.CompletedDate }.ToDictionary(c => c, c => rig.Task_[c]);
        if (found == CloseFinishCodes.TaskOpen)
            rig.Reopen();
        else
            rig.Task_[EventStateColumns.CompletedDate] = Today.ToDateTime(TimeOnly.MinValue).AddDays(-1);
        (await rig.FinishAsync()).Stopped.Should().Be(1);
        rig.Records.Single().Ended.Should().Be(found);
        foreach (var (column, value) in before)
            rig.Task_[column] = value;
        return rig;
    }

    [Theory(DisplayName = "408b-2 must-fire: the finisher ended the record because the Task was open or had another close: when the Task has the first close again, a repeat creates every Task, and the case is listed")]
    [InlineData("the close", CloseFinishCodes.TaskOpen)]
    [InlineData("the close", CloseFinishCodes.OtherClose)]
    [InlineData("the claim", CloseFinishCodes.TaskOpen)]
    [InlineData("the choice row", CloseFinishCodes.TaskOpen)]
    public async Task ClosedAgain_TheChoiceDoesNotCount(string after, string found)
    {
        var rig = await ClosedAgainAsync(after, found);

        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");

        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Started && r.Listed && r.Ended == TaskChoiceNotUsed.ClosedAgain);
        var row = await rig.ChoiceRowAsync();
        if (after == "the choice row")
            row!.Tasks.Should().OnlyContain(t => t.NotCounted, "the Action had the choice already");
        else
            row.Should().BeNull();
        (await rig.Rows.Runs().CloseChoiceCasesAsync(default)).Closes.Should().ContainSingle();
        rig.Rows.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName = "408b-2 must-fire: a repeat whose record could not be written after the submit, and the next one: the ended choice still does not count")]
    public async Task ClosedAgain_TheRecordIsNotWritten_StillDoesNotCount()
    {
        var rig = await ClosedAgainAsync("the close", CloseFinishCodes.TaskOpen);
        rig.Rows.RunUpdateFault = new TimeoutException();
        await rig.CloseAsync(null);
        rig.Rows.RunUpdateFault = null;
        rig.Records.Single().Started.Should().BeFalse();

        await rig.CloseAsync(null);

        (await rig.ChoiceRowAsync()).Should().BeNull();
        rig.Records.Single().Ended.Should().Be(TaskChoiceNotUsed.ClosedAgain);
    }

    [Fact(DisplayName = "408b-2: the choice row cannot be marked: nothing is submitted, and the next repeat does it")]
    public async Task ClosedAgain_TheRowIsNotMarked_NothingIsSubmitted()
    {
        var rig = await ClosedAgainAsync("the choice row", CloseFinishCodes.TaskOpen);
        rig.Rows.RunUpdateFault = new TimeoutException();

        ListCloseTests.Refused(await rig.CloseAsync(null), 503, ClosureCodes.CompletionNotEnqueued);

        rig.Rows.Submitted.Should().BeEmpty();
        rig.Rows.RunUpdateFault = null;
        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");
        (await rig.ChoiceRowAsync())!.Tasks.Should().OnlyContain(t => t.NotCounted);
    }

    /// <summary>Stores the first run of the completion Action, as the start of its evaluation does.</summary>
    internal static void StartRun(ListCloseRig rig)
    {
        rig.Rows.AddLaterRun("x");
        var run = new Entity(RunRecorder.RunEntity, RunRecorder.RunIdFor(rig.ActionId!.Value, Right, EvaluateActionJobHandler.DefaultPassKey)) { RowVersion = "1" };
        foreach (var (column, value) in rig.Rows.ConfirmRuns[RunRecorder.RunIdFor(SourceAction, Right, "a-later-pass")].Attributes)
            run[column] = value;
        rig.Rows.ConfirmRuns[run.Id] = run;
    }

    [Fact(DisplayName = "408b-2 must-fire: an evaluation starts between the look at the run and the mark: the case is listed as already recorded, because the run may have read the choice before the mark")]
    public async Task ClosedAgain_WhileAnEvaluationStarts_IsListedAsAlreadyRecorded()
    {
        var rig = await ClosedAgainAsync("the submit", CloseFinishCodes.TaskOpen);
        rig.Rows.BeforeRunUpdate = () =>
        {
            StartRun(rig);
            return Task.CompletedTask;
        };

        await rig.CloseAsync(null);

        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Started && r.Listed && r.Ended == TaskChoiceNotUsed.AlreadyRecorded);
    }

    [Fact(DisplayName = "408b-2 must-fire: somebody writes the choice row between its read and the mark: nothing is submitted, and the next repeat marks the row as it is then")]
    public async Task ClosedAgain_WhileTheRowChanges_NothingIsSubmitted()
    {
        var rig = await ClosedAgainAsync("the choice row", CloseFinishCodes.TaskOpen);
        rig.Rows.BeforeRunUpdate = () =>
        {
            var row = rig.Rows.ConfirmRuns[RunRecorder.RunIdFor(rig.ActionId!.Value, Right, RunRecorder.TaskChoicePassKey)];
            row.RowVersion = (long.Parse(row.RowVersion) + 1).ToString();
            return Task.CompletedTask;
        };

        ListCloseTests.Refused(await rig.CloseAsync(null), 503, ClosureCodes.CompletionNotEnqueued);

        rig.Rows.Submitted.Should().BeEmpty();
        (await rig.CloseAsync(null)).Value!.Completion.Should().Be("Enqueued");
        (await rig.ChoiceRowAsync())!.Tasks.Should().OnlyContain(t => t.NotCounted);
        rig.Records.Single().Ended.Should().Be(TaskChoiceNotUsed.ClosedAgain);
    }

    [Fact(DisplayName = "408b-2: the Action was evaluated with the choice before the record was ended: the choice row stays as it is, and the case is listed as already recorded")]
    public async Task ClosedAgain_AfterTheEvaluation_StaysAsItIs()
    {
        var rig = await ClosedAgainAsync("the submit", CloseFinishCodes.TaskOpen);
        StartRun(rig);

        await rig.CloseAsync(null);

        (await rig.ChoiceRowAsync())!.Tasks.Should().OnlyContain(t => !t.NotCounted);
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Started && r.Listed && r.Ended == TaskChoiceNotUsed.AlreadyRecorded);
    }

    [Theory(DisplayName = "408b-2: the Task is opened and closed again outside the closings with another day, person or outcome: what was left out at the first close does not count, and the record is ended")]
    [InlineData("day")]
    [InlineData("person")]
    [InlineData("outcome")]
    public async Task OpenedAndClosedInAnotherWay_TheChoiceDoesNotCount(string other)
    {
        var rig = await EndedAsync();
        switch (other)
        {
            case "day": rig.Task_[EventStateColumns.CompletedDate] = Today.ToDateTime(TimeOnly.MinValue).AddDays(-1); break;
            case "person": rig.Provenance(t => t.Replace(Person.ToString("D"), ListCloseRig.Other.ToString("D"), StringComparison.Ordinal)); break;
            default: rig.Task_[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Abandoned)); break;
        }

        (await rig.FinishAsync()).Finished.Should().Be(0);
        rig.Records.Single().Should().Match<RunCloseChoice>(r => !r.Started && r.Ended != null);

        await rig.CloseAsync(null);

        (await rig.ChoiceRowAsync()).Should().BeNull();
    }

    [Fact(DisplayName = "408b-2: the Task changes between the finisher's look and the recording: nothing is recorded")]
    public async Task ChangedInBetween_RecordsNothing()
    {
        var rig = await EndedAsync();
        var record = rig.Records.Single();
        var expected = CompletionActionEnqueuer.CloseOf((await rig.Rows.Runs().ReadCloseChoiceAsync(record.CloseId, default)).Found!) with { ClosedBy = ListCloseRig.Other };

        var result = await rig.Rows.Enqueuer().RecordAsync(
            new RecordedTaskOutcome(Right, TaskA, ContentCompletionOutcome.Completed, new(2027, 1, 20), Spaarke.Rules.Evaluation.CompletionCause.Person) { ExpectedSourceAction = SourceAction, ExpectedClose = expected },
            rig.Rows.Catalog, "corr", default);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.OtherClose));
        rig.Rows.Claims.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: the first try waits for the pause, each try is counted before it is made, and after the last one the close is on the list")]
    public async Task Limits()
    {
        var rig = await EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        (await new TaskCloseFinisher([new ListedCloseSource(rig.Rows.Runs())], rig.Rows.Service(), rig.Clock, rig.Log.For<TaskCloseFinisher>()).RunAsync("c", default)).Met.Should().Be(0);

        for (var i = 1; i <= TaskCloseFinisher.MaxTries; i++)
        {
            (await rig.FinishAsync()).Should().Be(new TaskCloseFinishRun(1, 0, 0, 0, 1, false));
            rig.Records.Single().Tries.Should().Be(i);
        }

        rig.Rows.Claims.FailCreates = false;
        (await rig.FinishAsync()).Should().Be(new TaskCloseFinishRun(1, 0, 1, 1, 0, false));
        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Ended == CloseFinishCodes.TriesSpent && r.Listed);
        rig.Rows.Submitted.Should().BeEmpty();
        rig.Log.Text.Should().Contain(CloseFinishCodes.TriesSpent).And.NotContain(ListCloseRig.Reason);
    }

    [Fact(DisplayName = "408b-2: two runs that read the same close: one gets the try, the other leaves it")]
    public async Task TwoRuns_OneTry()
    {
        var rig = await EndedAsync();
        var source = new ListedCloseSource(rig.Rows.Runs());
        var work = (await source.ReadAsync(rig.Clock.GetUtcNow().AddDays(1), 10, default)).Closes.Single();

        (await source.ClaimTryAsync(work, default)).Should().BeTrue();
        (await source.ClaimTryAsync(work, default)).Should().BeFalse();
        (await source.ReadAsync(rig.Clock.GetUtcNow(), 10, default)).Closes.Should().BeEmpty("the claim renews the time");

        // The run whose claim is refused goes no further with that close.
        var other = new OneClose(work, claims: false);
        (await rig.FinishAsync(other)).Should().Be(new TaskCloseFinishRun(1, 0, 0, 0, 0, false));
        other.Calls.Should().Equal("claim");
        rig.Rows.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: a repeat and the finisher one after the other: one Action, one run, and the second changes nothing")]
    public async Task ARepeatAndTheFinisher_OneAction()
    {
        var rig = await EndedAsync("the claim");
        var source = new ListedCloseSource(rig.Rows.Runs());
        var work = (await source.ReadAsync(rig.Clock.GetUtcNow().AddDays(1), 10, default)).Closes.Single();
        (await rig.CloseAsync(null)).Value.Should().NotBeNull();

        var finish = await rig.Rows.Service().FinishCloseAsync(work.Close, work.SourceActionId, work.RightId, "corr", default);

        finish.State.Should().Be(CloseFinishState.Finished);
        rig.Rows.Claims.Rows.Should().ContainSingle();
        rig.Rows.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
        (await source.ClaimTryAsync(work, default)).Should().BeFalse();
    }

    [Theory(DisplayName = "408b-2: a read that fails is a try that failed, never an end")]
    [InlineData("task")]
    [InlineData("claim")]
    public async Task AFault_IsTriedAgain(string read)
    {
        var rig = await EndedAsync("the claim");
        if (read == "task")
            rig.Rows.FaultingReads.Add(TaskA);
        else
            rig.Rows.FailRunCreate = _ => true;

        (await rig.FinishAsync()).Failed.Should().Be(1);

        rig.Records.Single().Should().Match<RunCloseChoice>(r => r.Ended == null && !r.Started);
        rig.Rows.FaultingReads.Clear();
        rig.Rows.FailRunCreate = null;
        (await rig.FinishAsync()).Finished.Should().Be(1);
    }

    [Fact(DisplayName = "408b-2: a second source is worked on by the same shared part, a source that cannot be read does not keep it, and the run throws at its end")]
    public async Task Sources_AreApart()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.FailJobs = true;
        await rig.CloseAsync(null);
        rig.Rows.FailJobs = false;
        var close = TaskCloseRecord.Of(rig.Task_)!;
        close.CloseId.Should().BeNull();
        var other = new OneClose(new UnfinishedClose(TaskA, close, SourceAction, Right, 0));

        await FluentActions.Awaiting(() => rig.FinishAsync(new Unreadable(), other)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*unreadable*");

        other.Calls.Should().Equal("claim", $"finished {rig.ActionId} True");
        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "408b-2: when the completion Action is there and is not resumed, the source is told its id and that this try submitted nothing")]
    public async Task AnActionThatIsNotResumed_IsNotSubmitted()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.FailJobs = true;
        await rig.CloseAsync(null);
        rig.Rows.FailJobs = false;
        rig.Rows.Claims.NotResumable = true;
        var other = new OneClose(new UnfinishedClose(TaskA, TaskCloseRecord.Of(rig.Task_)!, SourceAction, Right, 0));

        (await rig.FinishAsync(other)).Finished.Should().Be(1);

        rig.Rows.Submitted.Should().BeEmpty();
        other.Calls.Should().Equal("claim", $"finished {rig.ActionId} False");
    }

    [Theory(DisplayName = "408b-2: a close that records no Action any more is listed when Tasks were left out at it, and only while the Task still has it")]
    [InlineData(true, "", CloseFinishCodes.NothingToRecord, true)]
    [InlineData(false, "", CloseFinishCodes.NothingToRecord, false)]
    [InlineData(true, "action moved", CloseFinishCodes.RightChanged, true)]
    [InlineData(false, "action moved", CloseFinishCodes.RightChanged, false)]
    [InlineData(true, "other date", CloseFinishCodes.OtherClose, false)]
    public async Task NothingToRecord_IsListedForACloseWithAList(bool withList, string what, string code, bool listed)
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.CloseAsync(withList ? rig.TheFirst : null);
        rig.Rows.Claims.FailCreates = false;
        var close = new OneClose(new UnfinishedClose(TaskA, TaskCloseRecord.Of(rig.Task_)!, SourceAction, Right, 0));
        rig.Rows.Catalog = Execution.Outcomes.Events.EventOutcomeTestData.Catalog(moreRenewalOutcomes: null, null);
        if (what == "action moved")
            rig.Rows.PersonsAction(Guid.NewGuid());
        if (what == "other date")
            rig.Task_[EventStateColumns.CompletedDate] = Today.ToDateTime(TimeOnly.MinValue).AddDays(-1);

        await rig.FinishAsync(close);

        close.Calls.Should().Equal("claim", $"stop {code} {listed}");
        rig.Rows.Claims.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: the record of a close is not there: the finisher does not meet that close")]
    public async Task ARecordThatIsNotThere_IsNoWork()
    {
        var rig = await EndedAsync();
        rig.Rows.ConfirmRuns.Clear();

        (await rig.FinishAsync()).Should().Be(new TaskCloseFinishRun(0, 0, 0, 0, 0, false));

        rig.Rows.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: the Task is opened again and closed with the same outcome and day in the name of the same person, by a change of its status alone: it still has the first close")]
    public async Task OpenedAndClosedByItsStatusAlone_HasTheFirstClose()
    {
        var rig = await EndedAsync();
        var (status, state) = (rig.Task_[EventStateColumns.StatusCode], rig.Task_[EventStateColumns.StateCode]);
        rig.Reopen();
        (rig.Task_[EventStateColumns.StatusCode], rig.Task_[EventStateColumns.StateCode]) = (status, state);

        (await rig.FinishAsync()).Finished.Should().Be(1);

        await rig.ShouldLeaveOutTheFirstAsync();
    }

    [Fact(DisplayName = "408b-2: a Task of a renewal period is never finished here, whatever a source says; it is listed")]
    public async Task ARenewalTask_IsNotFinishedHere()
    {
        var rig = await ListCloseRig.CreateAsync();
        rig.Rows.Rows[TaskA] = RenewalTask(TaskA);
        rig.Rows.FailJobs = true;
        await rig.CloseAsync(null);
        rig.Rows.FailJobs = false;
        var actions = rig.Rows.Claims.Rows.Count;
        var other = new OneClose(new UnfinishedClose(TaskA, TaskCloseRecord.Of(rig.Task_)!, SourceAction, Right, 0));

        await rig.FinishAsync(other);

        other.Calls.Should().Equal("claim", $"stop {CloseFinishCodes.NotOrdinary} True");
        rig.Rows.Claims.Rows.Should().HaveCount(actions);
        rig.Rows.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: the job runs the finisher in a scope of its own and answers with counts; a close to try again is no success")]
    public async Task TheJob_AnswersWithCounts()
    {
        var rig = await EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        rig.Clock.Advance(TimeSpan.FromHours(1));
        using var services = new ServiceCollection()
            .AddScoped(_ => new TaskCloseFinisher([new ListedCloseSource(rig.Rows.Runs())], rig.Rows.Service(), rig.Clock, rig.Log.For<TaskCloseFinisher>())).BuildServiceProvider();
        var job = new TaskCloseFinishJob(services.GetRequiredService<IServiceScopeFactory>(), rig.Clock);
        var context = new JobRunContext(Guid.NewGuid(), "corr", JobRunTrigger.Scheduled, new Dictionary<string, object>());

        var failed = await job.ExecuteAsync(context, default);
        failed.Success.Should().BeFalse();
        failed.ResultJson.Should().Contain("\"failed\":1").And.NotContain(Person.ToString());

        rig.Rows.Claims.FailCreates = false;
        rig.Clock.Advance(TimeSpan.FromHours(1));
        (await job.ExecuteAsync(context, default)).Should().Match<JobRunResult>(r => r.Success && r.ProcessedItems == 1);
    }

    private sealed class Unreadable : ITaskCloseSource
    {
        public string Name => "unreadable";

        public Task<UnfinishedCloses> ReadAsync(DateTimeOffset before, int most, CancellationToken ct) => throw new TimeoutException();

        public Task<bool> ClaimTryAsync(UnfinishedClose close, CancellationToken ct) => throw new NotSupportedException();

        public Task FinishedAsync(UnfinishedClose close, Guid actionId, bool submitted, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> StopAsync(UnfinishedClose close, string code, bool listed, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class OneClose(UnfinishedClose close, bool claims = true) : ITaskCloseSource
    {
        public List<string> Calls { get; } = [];

        public string Name => "one";

        public Task<UnfinishedCloses> ReadAsync(DateTimeOffset before, int most, CancellationToken ct) => Task.FromResult(new UnfinishedCloses([close], false));

        public Task<bool> ClaimTryAsync(UnfinishedClose close, CancellationToken ct)
        {
            Calls.Add("claim");
            return Task.FromResult(claims);
        }

        public Task FinishedAsync(UnfinishedClose close, Guid actionId, bool submitted, CancellationToken ct)
        {
            Calls.Add($"finished {actionId} {submitted}");
            return Task.CompletedTask;
        }

        public Task<bool> StopAsync(UnfinishedClose close, string code, bool listed, CancellationToken ct)
        {
            Calls.Add($"stop {code} {listed}");
            return Task.FromResult(true);
        }
    }
}
