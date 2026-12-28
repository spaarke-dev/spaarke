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
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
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
    private async Task<(Entity Task, Entity Action)> MissedAsync(string member = "ssp", bool inBlock = true, string zone = MissWorld.NewYork)
    {
        var task = _world.AddTask(Yesterday, zone: zone, ruleKey: MissWorld.DeadlineRule, version: 1, member: member);
        if (inBlock)
            task[EngineEventColumns.BlockId] = Block;
        task.Sealed();
        await _world.Sweep(JustAfterMidnightNewYork).RunAsync("corr-411c3", CancellationToken.None);
        var action = _world.MissedActions.Should().ContainSingle().Subject;
        return (task, action);
    }

    /// <summary>The run's instant: the sweep's own (2027-03-10 00:05 in New York).</summary>
    private static readonly Instant SweepInstant = Instant.FromDateTimeOffset(JustAfterMidnightNewYork);

    private readonly CapturingLogger<TaskMissedRegardingTests> _logger = new();

    private Task<TaskMissedRegardingRead> ResolveAsync(Entity action, Guid? right = null, Instant? at = null) =>
        TaskMissedRegarding.ResolveAsync(_world.Dataverse.Object, action, right ?? MissWorld.Right, at ?? SweepInstant, _logger, CancellationToken.None);

    /// <summary>The missed-Task lookup answers <paramref name="rows"/> whatever its filter (a store that ignored a condition).</summary>
    private void AnswerTheLookupWith(params Entity[] rows) =>
        _world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(rows.ToList()));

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
        action.Sealed();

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

    [Fact(DisplayName = "411c-3 H-1 (must not fire): a missed Task in no block (a cycle's Task, or its block id cleared since) gives no regarding and no refusal, logged at Information with ids and the code")]
    public async Task ATaskInNoBlock_GivesNoRegarding()
    {
        var (task, action) = await MissedAsync(inBlock: false);

        var read = await ResolveAsync(action);

        read.Code.Should().BeNull();
        read.InBlock.Should().BeFalse();
        read.TaskEventId.Should().Be(task.Id);
        var entry = _logger.Entries.Should().ContainSingle(e => e.Message.Contains(TaskMissedRegardingCodes.NoBlock)).Subject;
        entry.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Information);
        entry.Message.Should().Contain(task.Id.ToString()).And.Contain(action.Id.ToString());
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire, uac-r2 F3c): a person-created row the lookup returns despite its filter is refused untrusted (the in-memory K3 re-check)")]
    public async Task APersonsRowDespiteTheFilter_IsRefusedUntrusted()
    {
        var (task, action) = await MissedAsync();
        task["createdby"] = new EntityReference("systemuser", MissWorld.Person);
        AnswerTheLookupWith(task);

        (await ResolveAsync(action)).Code.Should().Be(TaskMissedRegardingCodes.TaskUntrusted);
    }

    // ── Must fire: refusals ──

    [Theory(DisplayName = "405h must-fire: an Action or a missed Task that does not match its seal gives no regarding")]
    [InlineData(true, TaskMissedRegardingCodes.ActionUntrusted)]
    [InlineData(false, TaskMissedRegardingCodes.TaskUntrusted)]
    public async Task ARowThatIsNotVerified_GivesNoRegarding(bool theAction, string code)
    {
        var (task, action) = await MissedAsync();
        (theAction ? action : task)[EngineEventColumns.ReleaseId] = "another-release";

        var read = await ResolveAsync(action);

        read.Code.Should().Be(code);
        read.TaskEventId.Should().BeNull();
    }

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

        action.Sealed(); // task 405h: this path's own checks refuse it, not the seal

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

        action.Sealed();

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
        task.Sealed();

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.TaskUntrusted);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a missed Task on another right than the Action's is refused other_right")]
    public async Task ATaskOnAnotherRight_IsRefused()
    {
        var (task, action) = await MissedAsync();
        task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();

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
        live.Sealed();
        action[EngineEventColumns.IntentKey] = TaskMissedAction.KeyFor(live.Id, nextMonth);
        action[EngineEventColumns.BaseDate] = nextMonth.ToDateTime(TimeOnly.MinValue);
        action.Sealed();

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.NotMissed, "its date has not passed in its office");
        read.TaskEventId.Should().BeNull();
    }

    [Theory(DisplayName = "411c-3 H-1 F1 (must fire): a Task not due on the base date (the store ignored the due filter), before its date, or finished otherwise is refused not_missed")]
    [InlineData("dueMoved")]
    [InlineData("beforeTheDate")]
    [InlineData("completed")]
    [InlineData("closedOtherwise")]
    [InlineData("noDue")]
    public async Task ATaskThatIsNotThisMiss_IsRefused(string how)
    {
        var (task, action) = await MissedAsync();
        Instant? at = null;
        switch (how)
        {
            case "dueMoved": task[EventStateColumns.DueDate] = new DateTime(2027, 3, 8); AnswerTheLookupWith(task); break;
            case "beforeTheDate": at = Instant.FromUtc(2027, 3, 8, 12, 0); break;
            case "completed": task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed); break;
            case "closedOtherwise": task[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable)); break;
            case "noDue": task.Attributes.Remove(EventStateColumns.DueDate); AnswerTheLookupWith(task); break;
        }

        (await ResolveAsync(action, at: at)).Code.Should().Be(TaskMissedRegardingCodes.NotMissed);
    }

    [Fact(DisplayName = "411c-3 H-1 F1: the lookup filters the due date on the server (the Action's base date), so a moved due date names no Task")]
    public async Task TheLookup_FiltersTheDueDate()
    {
        var (task, action) = await MissedAsync();
        task[EventStateColumns.DueDate] = new DateTime(2027, 3, 8);

        (await ResolveAsync(action)).Code.Should().Be(TaskMissedRegardingCodes.TaskNotFound);
    }

    [Fact(DisplayName = "411c-3 H-1 uac-r2 F1 (must not fire): due today in its office (New York, behind UTC), still open, is not this miss although the UTC date has passed")]
    public async Task DueTodayInAnOfficeBehindUtc_IsNotMissed()
    {
        var (task, action) = await MissedAsync();
        task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        task[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive);
        task.Attributes.Remove(EngineEventColumns.CompletionOutcome);

        // 2027-03-10 02:00 UTC is 2027-03-09 21:00 in New York: the due date (03-09) is today there.
        (await ResolveAsync(action, at: Instant.FromUtc(2027, 3, 10, 2, 0))).Code.Should().Be(TaskMissedRegardingCodes.NotMissed);
    }

    [Fact(DisplayName = "411c-3 H-1 uac-r2 F1 (must fire): an office ahead of UTC (Tokyo), already the next day locally, is this miss although the UTC date is the due date")]
    public async Task AnOfficeAheadOfUtc_NextDayLocally_IsNamed()
    {
        var (task, action) = await MissedAsync(zone: "Asia/Tokyo");

        // 2027-03-09 16:00 UTC is 2027-03-10 01:00 in Tokyo.
        (await ResolveAsync(action, at: Instant.FromUtc(2027, 3, 9, 16, 0))).TaskEventId.Should().Be(task.Id);
    }

    [Fact(DisplayName = "411c-3 H-1 uac-r2 F1 (must fire): a missed Task with no trusted office zone is refused no_zone")]
    public async Task NoOfficeZone_IsRefused()
    {
        var (task, action) = await MissedAsync();
        task.Attributes.Remove(EngineEventColumns.OfficeTimeZone);
        task.Sealed();

        (await ResolveAsync(action)).Code.Should().Be(TaskMissedRegardingCodes.NoOfficeZone);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): more engine rows under the source Action than the cap name none (fails closed)")]
    public async Task TooManyCandidates_AreRefused()
    {
        var (_, action) = await MissedAsync();
        for (var i = 0; i < TaskMissedRegarding.MaxCandidates; i++)
            _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: $"m{i}"); // same due date: past the server's filter

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.TooMany);
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a read fault is Unavailable (retried), never a guess, logged as a Warning with the exception type only")]
    public async Task AReadFault_IsUnavailable()
    {
        var (_, action) = await MissedAsync();
        _world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Simulated read fault"));

        var read = await ResolveAsync(action);

        read.Code.Should().Be(TaskMissedRegardingCodes.Unavailable);
        var entry = _logger.Entries.Should().ContainSingle(e => e.Message.Contains(TaskMissedRegardingCodes.Unavailable)).Subject;
        entry.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
        entry.Message.Should().Contain(nameof(TimeoutException)).And.NotContain("Simulated");
    }

    [Fact(DisplayName = "411c-3: the cancellation of the caller propagates")]
    public async Task Cancellation_Propagates()
    {
        var (_, action) = await MissedAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => TaskMissedRegarding.ResolveAsync(_world.Dataverse.Object, action, MissWorld.Right, SweepInstant, _logger, cts.Token);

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
