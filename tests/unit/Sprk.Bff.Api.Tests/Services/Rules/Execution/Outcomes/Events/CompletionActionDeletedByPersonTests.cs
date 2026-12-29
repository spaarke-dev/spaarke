using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 405an (uac-r2 2026-12-27): an Action the engine recorded, deleted by a person, is not recorded again by the same outcome. The real enqueuer, read
/// and marks over one store; "nothing recorded" is asserted on the rows and the job queue.
/// </summary>
public sealed class CompletionActionDeletedByPersonTests
{
    private const int Period = 2;
    private static readonly DateOnly Due = new(2027, 3, 9);
    private static readonly Guid AnotherSource = Guid.Parse("41100000-0000-4000-8000-0000000a00b2");
    private static readonly CompletionRecordResult Deleted = new(CompletionRecordState.Refused, "rules.completion.deleted_by_person");

    private readonly MissWorld _world = new();
    private readonly Entity _task;

    public CompletionActionDeletedByPersonTests() => _task = RenewalTask("respond/final");

    private Entity RenewalTask(string member, Guid? source = null)
    {
        var task = _world.AddTask(Due, member: member, source: source);
        task[CreateTaskHandler.TypeCodeColumn] = EventOutcomeTestData.RenewalTaskType;
        return task.Sealed();
    }

    /// <summary>A Task that asks for the same outcome under another source Action.</summary>
    private Entity TaskUnderAnotherSource()
    {
        _world.Rows[AnotherSource] = new Entity(EngineEventColumns.Table, AnotherSource);
        return RenewalTask("respond/final", AnotherSource);
    }

    private Task<CompletionRecordResult> CloseAsync(Entity? task = null, int? period = Period) => _world.Actions().RecordAsync(
        new RecordedTaskOutcome(MissWorld.Right, (task ?? _task).Id, ContentCompletionOutcome.Completed, new LocalDate(2027, 3, 1), CompletionCause.Person, period) { ExpectedSourceAction = null },
        EventOutcomeTestData.Catalog(), "corr-405an", CancellationToken.None);

    private static readonly Instant Deletion = Instant.FromDateTimeOffset(WorldDeletion.DeletedAt);
    private static readonly CompletionRecordResult CannotTell = new(CompletionRecordState.Unavailable, "rules.completion.deleted_unreadable");

    /// <summary>The true outcome of a period that was closed by mistake, as the statement <paramref name="statement"/> settles it, decided so many seconds after the deletion.</summary>
    private Task<CompletionRecordResult> SettleAsync(string statement, int? secondsAfter = 60) => _world.Actions().RecordPeriodAsync(
        new RenewalPeriodCompletion(MissWorld.SourceAction, MissWorld.Right, Period, EventOutcomeTestData.RenewalFiled, new LocalDate(2027, 3, 2),
            new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1", EventOutcomeTestData.ContentHash), statement)
        { SettlesMistake = true, SettledAt = secondsAfter is { } s ? Deletion + Duration.FromSeconds(s) : null },
        "corr-405an", CancellationToken.None);

    private async Task<Entity> RecordedAsync(Task<CompletionRecordResult> record)
    {
        var result = await record;
        result.State.Should().Be(CompletionRecordState.Enqueued);
        return _world.Rows[result.ActionEventId!.Value];
    }

    private async Task NothingMoreAsync(Func<Task<CompletionRecordResult>> again, CompletionRecordResult expected)
    {
        var (rows, jobs) = (_world.Rows.Count, _world.Submitted.Count);
        (await again()).Should().Be(expected);
        (_world.Rows.Count, _world.Submitted.Count).Should().Be((rows, jobs), "no Action and no evaluation");
    }

    [Theory(DisplayName = "405an must-fire: only the completion Action is deleted: the same close of its Task, with a period or without one, records no Action and starts no evaluation, however often")]
    [InlineData(Period)]
    [InlineData(null)]
    public async Task TheSameClose_IsNotRecordedAgain(int? period)
    {
        var action = await RecordedAsync(CloseAsync(period: period));
        await _world.DeleteActionAsync(action.Id);

        await NothingMoreAsync(() => CloseAsync(period: period), Deleted);
        await NothingMoreAsync(() => CloseAsync(period: period), Deleted);
        _world.Rows.Should().ContainKey(_task.Id, "the Task of the kept Action stays");
    }

    [Theory(DisplayName = "405an must-fire: a mark that cannot be read, or that a person changed, is Unavailable with a code of its own: nothing is recorded, and once it is read the answer is \"deleted\"")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMarkThatCannotBeTold_IsUnavailable(bool fault)
    {
        var action = await RecordedAsync(CloseAsync());
        await _world.DeleteActionAsync(action.Id);
        var mark = _world.OutcomeMarkOf(action, withItsRun: false);
        if (fault)
        {
            _world.Dataverse.SetupSequence(d => d.RetrieveAsync(RunRecorder.RunEntity, mark.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("dataverse")).ReturnsAsync(mark);
        }
        else
        {
            mark["modifiedby"] = new EntityReference("systemuser", MissWorld.Person);
        }

        await NothingMoreAsync(() => CloseAsync(), new CompletionRecordResult(CompletionRecordState.Unavailable, "rules.completion.deleted_unreadable"));

        mark["modifiedby"] = new EntityReference("systemuser", MissWorld.App);
        await NothingMoreAsync(() => CloseAsync(), Deleted);
    }

    [Fact(DisplayName = "405an must-not-fire: the same outcome under a new source Action is recorded; while its Action is there the old mark says nothing")]
    public async Task UnderANewSourceAction_ItIsRecorded()
    {
        await _world.DeleteActionAsync((await RecordedAsync(CloseAsync())).Id);

        var again = await RecordedAsync(CloseAsync(TaskUnderAnotherSource()));

        again.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(AnotherSource);
        (await CloseAsync()).Should().Be(new CompletionRecordResult(CompletionRecordState.AlreadyRecorded, null, again.Id), "the claim is asked before the mark");
    }

    [Fact(DisplayName = "405an must-fire: an outcome that was recorded again under a new source Action and deleted again is recorded by neither close")]
    public async Task DeletedTwice_NeitherIsRecorded()
    {
        await _world.DeleteActionAsync((await RecordedAsync(CloseAsync())).Id);
        var second = TaskUnderAnotherSource();
        await _world.DeleteActionAsync((await RecordedAsync(CloseAsync(second))).Id);

        await NothingMoreAsync(() => CloseAsync(second), Deleted);
        await NothingMoreAsync(() => CloseAsync(), Deleted);
    }

    [Fact(DisplayName = "405an must-fire: a true outcome is recorded although the Action it corrects was deleted; once its own Action is deleted the same statement records nothing, and a new statement does")]
    public async Task ATrueOutcome_PassesTheMarkOfWhatItCorrects_AndNotItsOwn()
    {
        await _world.DeleteActionAsync((await RecordedAsync(CloseAsync())).Id);

        var settled = await RecordedAsync(SettleAsync("statement-1"));
        await _world.DeleteActionAsync(settled.Id);

        await NothingMoreAsync(() => SettleAsync("statement-1"), Deleted);
        await NothingMoreAsync(() => CloseAsync(), Deleted);
        await RecordedAsync(SettleAsync("statement-2"));
    }

    [Fact(DisplayName = "405an must-fire: a true outcome whose own mark cannot be trusted is Unavailable, never recorded")]
    public async Task ATrueOutcome_WithAnUntrustedMark_IsUnavailable()
    {
        var settled = await RecordedAsync(SettleAsync("statement-1"));
        await _world.DeleteActionAsync(settled.Id);
        _world.OutcomeMarkOf(settled, withItsRun: true)["modifiedby"] = new EntityReference("systemuser", MissWorld.Person);

        await NothingMoreAsync(() => SettleAsync("statement-1"), CannotTell);
    }

    [Fact(DisplayName = "405an (uac-r2 2026-12-27) must-fire: a true outcome is on the Action another recorder made, and that Action is deleted after it: the same statement records nothing, and one that is decided after the deletion does")]
    public async Task ATrueOutcomeOnAnothersAction_ThatIsDeletedAfterIt_IsNotRecordedAgain()
    {
        var anothers = await RecordedAsync(CloseAsync());
        (await SettleAsync("statement-1", secondsAfter: -60)).Should().Be(new CompletionRecordResult(CompletionRecordState.AlreadyRecorded, null, anothers.Id), "the premise");
        await _world.DeleteActionAsync(anothers.Id);

        await NothingMoreAsync(() => SettleAsync("statement-1", secondsAfter: -60), Deleted);
        await RecordedAsync(SettleAsync("statement-2"));
    }

    [Theory(DisplayName = "405an (uac-r2 2026-12-27) must-fire: only a deletion later than the true outcome stops it. In the same second the order is not known: it is recorded, because an Action that comes back is seen")]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task TheTimesDecide(int secondsAfter, bool recorded)
    {
        await _world.DeleteActionAsync((await RecordedAsync(CloseAsync())).Id, WorldDeletion.DeletedAt.AddMilliseconds(999));

        if (recorded)
            await RecordedAsync(SettleAsync("statement-1", secondsAfter));
        else
            await NothingMoreAsync(() => SettleAsync("statement-1", secondsAfter), Deleted);
    }

    [Fact(DisplayName = "405an (uac-r2 2026-12-27) must-fire: a true outcome whose time cannot be read, beside the mark of a deleted Action, is Unavailable; without a mark there is nothing to compare and it is recorded")]
    public async Task ATrueOutcomeWithoutItsTime_IsUnavailable()
    {
        var first = await RecordedAsync(SettleAsync("statement-1", secondsAfter: null));
        await _world.DeleteActionAsync(first.Id);

        await NothingMoreAsync(() => SettleAsync("statement-2", secondsAfter: null), CannotTell);
        await RecordedAsync(SettleAsync("statement-2"));
    }

    [Fact(DisplayName = "405an must-fire: the mark every recorder asks for cannot be trusted: a true outcome is Unavailable, whenever it was decided")]
    public async Task ATrueOutcome_BesideAnUntrustedMark_IsUnavailable()
    {
        var action = await RecordedAsync(CloseAsync());
        await _world.DeleteActionAsync(action.Id);
        _world.OutcomeMarkOf(action, withItsRun: false)["modifiedby"] = new EntityReference("systemuser", MissWorld.Person);

        await NothingMoreAsync(() => SettleAsync("statement-1"), CannotTell);
        await NothingMoreAsync(() => SettleAsync("statement-1", secondsAfter: -60), CannotTell);
    }

    [Fact(DisplayName = "405an KNOWN LIMIT (accepted by uac-r2 2026-12-27): the same type deleted twice, both recorded by others: the mark keeps the first deletion's time, so a true outcome decided between the two is recorded again")]
    public async Task DeletedTwice_BothRecordedByOthers_TheFirstDeletionCounts()
    {
        await _world.DeleteActionAsync((await RecordedAsync(CloseAsync())).Id);
        var second = await RecordedAsync(SettleAsync("statement-1", secondsAfter: 60));
        (await SettleAsync("statement-2", secondsAfter: 120)).State.Should().Be(CompletionRecordState.AlreadyRecorded, "the premise: it is on another's Action");
        await _world.DeleteActionAsync(second.Id, WorldDeletion.DeletedAt.AddHours(1));

        await RecordedAsync(SettleAsync("statement-2", secondsAfter: 120));
    }

    [Theory(DisplayName = "405an must-fire: the Action of a passed date that a person deleted, recorded under its key or beside a held one, is not recorded again for the same Task and date; another date is")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePassedDate_IsNotRecordedAgain(bool besideAHeldKey)
    {
        var task = _world.AddTask(Due, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp");
        if (besideAHeldKey)
        {
            var held = Guid.NewGuid();
            _world.Rows[held] = EventOutcomeTestData.EngineRow(held, (EngineEventColumns.IntentKey, TaskMissedAction.KeyFor(task.Id, Due)),
                ("createdby", new EntityReference("systemuser", MissWorld.Person)));
        }

        await RecordMissAsync(Due);
        var action = _world.MissedActions.Should().ContainSingle().Subject;
        action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Contains('~').Should().Be(besideAHeldKey, "the premise");
        await _world.DeleteActionAsync(action.Id);

        await NothingMoreAsync(() => RecordMissAsync(Due), Deleted);
        _world.MissedActions.Should().BeEmpty();

        var later = Due.AddDays(7);
        task[EventStateColumns.DueDate] = later.ToDateTime(TimeOnly.MinValue);
        task.Sealed();
        (await RecordMissAsync(later)).State.Should().Be(CompletionRecordState.Enqueued);

        Task<CompletionRecordResult> RecordMissAsync(DateOnly due) =>
            _world.Actions().RecordMissAsync(new MissedTask(task.Id, due, MissRunId.For(task.Id, due)), "corr-405an", null, CancellationToken.None);
    }

    [Fact(DisplayName = "405an: a key that is found held is never created under, so an Action that goes at that moment is a claim fault, and the retry finds the mark")]
    public async Task AnActionThatGoesBetweenTheReads_IsAClaimFault()
    {
        var action = await RecordedAsync(CloseAsync());
        _world.Creator.AfterFind = () =>
        {
            _world.Creator.AfterFind = null;
            _world.DeleteActionAsync(action.Id).GetAwaiter().GetResult();
        };

        (await CloseAsync()).Should().Be(new CompletionRecordResult(CompletionRecordState.Unavailable, ExecutorCodes.ClaimFault));
        await NothingMoreAsync(() => CloseAsync(), Deleted);
    }

    [Fact(DisplayName = "405an: what a person is told is true and says what to do: it does not call a date missed and does not ask to close again")]
    public void TheText_IsHelpful() => CompletionCodes.DeletedByPersonDetail.Should().Contain("deleted by a person").And.Contain("by hand").And.NotContainEquivalentOf("missed");
}
