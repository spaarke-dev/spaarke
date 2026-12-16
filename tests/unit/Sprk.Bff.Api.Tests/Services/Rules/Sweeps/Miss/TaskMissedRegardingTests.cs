using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411c-3 (H-1): the evaluation of a TaskMissed Action names the member and block that was missed, from trusted
/// engine data only (<see cref="TaskMissedRegarding"/>): the Action's own intent key (writer-only, set once by the creator) names the missed Task
/// by hash; the Task is re-read app-only, K3-checked, held to the same right, and its block id recomputed from its creating version. Each
/// refusal is a code; nothing is regarded from anything else. The TaskMissed Action is the one the real sweep records. Synthetic ids only.
/// </summary>
public sealed class TaskMissedRegardingTests
{
    private static readonly DateTimeOffset JustAfterMidnightNewYork = new(2027, 3, 10, 5, 5, 0, TimeSpan.Zero);
    private static readonly DateOnly Yesterday = new(2027, 3, 9);
    private static readonly Guid OtherRight = Guid.Parse("41100000-0000-4000-8000-0000000f0bad");
    private static readonly string Block = BlockKeys.BlockId(MissWorld.SourceAction.ToString("D"), MissWorld.DeadlineRule, 1);

    private readonly MissWorld _world = new();

    /// <summary>A missed deadline Task of the block <see cref="Block"/>, and the TaskMissed Action the real sweep records for it.</summary>
    private async Task<(Entity Task, Entity Action)> MissedAsync(string member = "ssp", bool inBlock = true)
    {
        var task = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: member);
        if (inBlock)
            task[EngineEventColumns.BlockId] = Block;
        await _world.Sweep(JustAfterMidnightNewYork).RunAsync("corr-411c3", CancellationToken.None);
        var action = _world.MissedActions.Should().ContainSingle().Subject;

        // Dataverse reads the date-only base date back as a DateTime (the create wrote it as text).
        action[EngineEventColumns.BaseDate] = DateTime.Parse(action.GetAttributeValue<string>(EngineEventColumns.BaseDate), System.Globalization.CultureInfo.InvariantCulture);
        return (task, action);
    }

    private static readonly LocalDate SweepDay = new(2027, 3, 10);

    private Task<TaskMissedRegardingRead> ResolveAsync(Entity action, Guid? right = null, LocalDate? asOf = null) =>
        TaskMissedRegarding.ResolveAsync(_world.Dataverse.Object, action, right ?? MissWorld.Right, asOf ?? SweepDay, CancellationToken.None);

    // ── Must fire: the regarded member ──

    [Fact(DisplayName = "411c-3 H-1 (must fire): the TaskMissed Action the sweep recorded names its missed Task (closed as missed by the mark), in a block")]
    public async Task TheRecordedAction_NamesItsMissedTask()
    {
        var (task, action) = await MissedAsync();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed, "the sweep marked it");

        var read = await ResolveAsync(action);

        read.Code.Should().BeNull();
        read.TaskEventId.Should().Be(task.Id);
        read.InBlock.Should().BeTrue();
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): evaluated before the sweep's mark (the Task still open work), the Task is named")]
    public async Task BeforeTheMark_TheOpenTaskIsNamed()
    {
        var (task, action) = await MissedAsync();
        task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        task[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive);
        task.Attributes.Remove(EngineEventColumns.CompletionOutcome);

        (await ResolveAsync(action)).TaskEventId.Should().Be(task.Id);
    }

    [Fact(DisplayName = "411c-3 H-1: the regarding is the open-block read's classification of the named Task, outcome Missed; left out by that read, refused identity")]
    public void TheRegarding_IsTheReadersClassification()
    {
        var read = new TaskMissedRegardingRead(Guid.NewGuid(), InBlock: true, null);

        var (regarding, code) = read.RegardingOf(new EngineRegardedMember(Block, "ssp"));
        code.Should().BeNull();
        (regarding!.BlockId, regarding.MemberKey, regarding.Outcome).Should().Be((Block, "ssp", ContentCompletionOutcome.Missed));

        read.RegardingOf(null).Should().Be(((ActionRegarding?)null, TaskMissedRegardingCodes.Identity));
        (read with { InBlock = false }).RegardingOf(null).Should().Be(((ActionRegarding?)null, (string?)null), "a cycle's Task: nothing to regard, no refusal");
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): among several Tasks of the same source Action, only the missed one is named")]
    public async Task AmongSiblings_OnlyTheMissedTaskIsNamed()
    {
        var sibling = _world.AddTask(Yesterday.AddDays(30), ruleKey: MissWorld.DeadlineRule, version: 1, member: "bar");
        sibling[EngineEventColumns.BlockId] = Block;
        var (task, action) = await MissedAsync();

        var read = await ResolveAsync(action);

        read.TaskEventId.Should().Be(task.Id);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): an Action recorded beside a squatted key (key~suffix) still names its Task")]
    public async Task ASquattedKeyAction_StillNamesItsTask()
    {
        var (task, action) = await MissedAsync();
        action[EngineEventColumns.IntentKey] = CompletionActionEnqueuer.SquattedKeyOf(TaskMissedAction.KeyFor(task.Id, Yesterday));

        var read = await ResolveAsync(action);

        read.Code.Should().BeNull();
        read.TaskEventId.Should().Be(task.Id);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a missed remedy member ({block}/{member}) is named, in a block")]
    public async Task ARemedyMember_IsNamed()
    {
        var (task, action) = await MissedAsync(member: BlockKeys.Remedy(Block, "revivalReview"), inBlock: true);

        var read = await ResolveAsync(action);

        read.Code.Should().BeNull();
        read.TaskEventId.Should().Be(task.Id);
        read.InBlock.Should().BeTrue();
    }

    [Fact(DisplayName = "411c-3 H-1 (must not fire): a missed Task in no block (a cycle's Task) gives no regarding and no refusal")]
    public async Task ATaskInNoBlock_GivesNoRegarding()
    {
        var (task, action) = await MissedAsync(inBlock: false);

        var read = await ResolveAsync(action);

        read.Code.Should().BeNull();
        read.InBlock.Should().BeFalse();
        read.TaskEventId.Should().Be(task.Id);
    }

    // ── Must fire: refusals ──

    [Theory(DisplayName = "411c-3 H-1 (must fire): an Action that fails K3, is about another right, or lacks its key, source or base date is refused")]
    [InlineData("person")]
    [InlineData("otherRight")]
    [InlineData("noKey")]
    [InlineData("noSource")]
    [InlineData("noBaseDate")]
    [InlineData("badSuffix")]
    public async Task AnUntrustedAction_IsRefused(string how)
    {
        var (task, action) = await MissedAsync();
        switch (how)
        {
            case "person": action["createdby"] = new EntityReference("systemuser", MissWorld.Person); break;
            case "otherRight": action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight); break;
            case "noKey": action.Attributes.Remove(EngineEventColumns.IntentKey); break;
            case "noSource": action.Attributes.Remove(EngineEventColumns.SourceAction); break;
            case "noBaseDate": action.Attributes.Remove(EngineEventColumns.BaseDate); break;
            case "badSuffix": action[EngineEventColumns.IntentKey] = TaskMissedAction.KeyFor(task.Id, Yesterday) + "~not-a-suffix"; break;
        }

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.ActionUntrusted);
        read.TaskEventId.Should().BeNull();
    }

    [Theory(DisplayName = "411c-3 H-1 (must fire): a key, base date or source Action naming no engine Task of this application is refused not_found")]
    [InlineData("baseDateEdited")]
    [InlineData("sourceRepointed")]
    [InlineData("taskDeleted")]
    [InlineData("taskByPerson")]
    [InlineData("taskOnBehalf")]
    [InlineData("taskForPerson")]
    public async Task NoTrustedTask_IsRefusedNotFound(string how)
    {
        var (task, action) = await MissedAsync();
        switch (how)
        {
            case "baseDateEdited": action[EngineEventColumns.BaseDate] = new DateTime(2027, 3, 8); break;
            case "sourceRepointed": action[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.NewGuid()); break;
            case "taskDeleted": _world.Rows.TryRemove(task.Id, out _); break;
            case "taskByPerson": task["createdby"] = new EntityReference("systemuser", MissWorld.Person); break;
            case "taskOnBehalf": task["createdonbehalfby"] = new EntityReference("systemuser", MissWorld.Person); break;
            case "taskForPerson": task[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", MissWorld.Person); break;
        }

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.TaskNotFound);
        read.TaskEventId.Should().BeNull();
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a forged row carrying the same key under the source Action is never taken for the Task")]
    public async Task AForgedRowWithTheKey_IsNotTheTask()
    {
        var (task, action) = await MissedAsync();
        _world.Rows.TryRemove(task.Id, out _);
        var forged = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp", creator: MissWorld.Person);
        forged[EngineEventColumns.BlockId] = Block;

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.TaskNotFound, "the key is a hash over the missed Task's own id");
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a missed Task that is not engine-stamped, or has no engine right, is refused untrusted")]
    public async Task AnUnstampedTask_IsRefusedUntrusted()
    {
        var (task, action) = await MissedAsync();
        task.Attributes.Remove(EngineEventColumns.EngineRight);

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.TaskUntrusted);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a missed Task on another right than the Action's is refused other_right")]
    public async Task ATaskOnAnotherRight_IsRefused()
    {
        var (task, action) = await MissedAsync();
        task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.OtherRight);
    }

    // ── Adversarial pass F1: the Action's key, base date and source are not field-secured, so the Task named must really be this miss ──

    [Fact(DisplayName = "411c-3 H-1 F1 (must fire): an Action edited to name a live sibling Task due later (key, base date) is refused not_missed")]
    public async Task AnActionRedirectedToALiveTask_IsRefused()
    {
        var (_, action) = await MissedAsync();
        var nextMonth = Yesterday.AddMonths(1);
        var live = _world.AddTask(nextMonth, ruleKey: MissWorld.DeadlineRule, version: 1, member: "bar");
        live[EngineEventColumns.BlockId] = Block;
        action[EngineEventColumns.IntentKey] = TaskMissedAction.KeyFor(live.Id, nextMonth);
        action[EngineEventColumns.BaseDate] = nextMonth.ToDateTime(TimeOnly.MinValue);

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.NotMissed, "its date has not come");
        read.TaskEventId.Should().BeNull();
    }

    [Theory(DisplayName = "411c-3 H-1 F1 (must fire): a Task not due on the base date, not yet due, or finished otherwise is refused not_missed")]
    [InlineData("dueMoved")]
    [InlineData("asOfBeforeDue")]
    [InlineData("completed")]
    [InlineData("closedOtherwise")]
    [InlineData("noDue")]
    public async Task ATaskThatIsNotThisMiss_IsRefused(string how)
    {
        var (task, action) = await MissedAsync();
        LocalDate? asOf = null;
        switch (how)
        {
            case "dueMoved": task[EventStateColumns.DueDate] = new DateTime(2027, 3, 8); break;
            case "asOfBeforeDue": asOf = new LocalDate(2027, 3, 8); break;
            case "completed": task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed); break;
            case "closedOtherwise": task[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable)); break;
            case "noDue": task.Attributes.Remove(EventStateColumns.DueDate); break;
        }

        (await ResolveAsync(action, asOf: asOf)).Code.Should().Be(TaskMissedRegardingCodes.NotMissed);
    }

    [Fact(DisplayName = "411c-3 H-1 F1 (must not fire): due on the as-of date itself (an office ahead of UTC) is still this miss")]
    public async Task DueOnTheAsOfDate_IsNamed()
    {
        var (task, action) = await MissedAsync();

        (await ResolveAsync(action, asOf: new LocalDate(2027, 3, 9))).TaskEventId.Should().Be(task.Id);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): more engine rows under the source Action than the cap name none (fails closed)")]
    public async Task TooManyCandidates_AreRefused()
    {
        var (_, action) = await MissedAsync();
        for (var i = 0; i < TaskMissedRegarding.MaxCandidates; i++)
            _world.AddTask(Yesterday.AddDays(60), ruleKey: MissWorld.DeadlineRule, version: 1, member: $"m{i}");

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.TooMany);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a read fault is Unavailable (retried), never a guess")]
    public async Task AReadFault_IsUnavailable()
    {
        var (_, action) = await MissedAsync();
        _world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Simulated read fault"));

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.Unavailable);
    }

    [Fact(DisplayName = "411c-3: the cancellation of the caller propagates")]
    public async Task Cancellation_Propagates()
    {
        var (_, action) = await MissedAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => TaskMissedRegarding.ResolveAsync(_world.Dataverse.Object, action, MissWorld.Right, SweepDay, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "411c-3: the lookup is app-only and filtered on the server to this application's own engine rows under the source Action")]
    public async Task TheLookup_IsFilteredOnTheServer()
    {
        var (_, action) = await MissedAsync();
        _world.Queries.Clear();

        await ResolveAsync(action);

        var query = _world.Queries.Should().ContainSingle().Subject;
        query.TopCount.Should().Be(TaskMissedRegarding.MaxCandidates + 1);
        var conditions = query.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator)).ToList();
        conditions.Should().Contain((EngineEventColumns.SourceAction, ConditionOperator.Equal));
        conditions.Should().Contain((EngineEventColumns.Source, ConditionOperator.Equal));
        conditions.Should().Contain(("createdby", ConditionOperator.Equal));
        conditions.Should().Contain(("createdonbehalfby", ConditionOperator.Null));
        conditions.Should().Contain((RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null));
    }

    [Fact(DisplayName = "411c-3: every regarding code is distinct and fits sprk_errorcode (50)")]
    public void TheCodes_FitTheErrorColumn()
    {
        TaskMissedRegardingCodes.All.Should().OnlyHaveUniqueItems();
        TaskMissedRegardingCodes.All.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.evaluate.missed_", StringComparison.Ordinal));
    }
}
