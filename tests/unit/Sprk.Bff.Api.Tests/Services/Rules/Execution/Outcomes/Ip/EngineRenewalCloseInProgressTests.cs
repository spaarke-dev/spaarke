using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.RenewalClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rule 15): <see cref="EngineRenewalCloseInProgress"/> says whether a Task of a renewal period is being closed. A started close is
/// a real one: the closure route opened its record, and its write found the Task changed. Each case then changes ONE thing.
/// </summary>
public sealed class EngineRenewalCloseInProgressTests
{
    private const string Name = "Renewal fee of a client's right";

    private readonly RenewalClosureTestRig _r = new();
    private readonly Capture _log = new();

    public EngineRenewalCloseInProgressTests()
    {
        foreach (var id in new[] { DueTask, GraceTask, InstructionTask })
            _r.Rig.Rows[id][CreateTaskHandler.NameColumn] = Name + " " + id.ToString("N")[^2..];
    }

    // ── What each answer rests on ──

    [Fact(DisplayName = "405ad close in progress: an open record names its Task, with the Task's id, the person who started the close and the time of the record")]
    public async Task OpenRecord_NamesTaskWithItsIdPersonAndTime()
    {
        await Started(DueTask, by: OtherPerson);

        var running = InProgress(await Ask());

        running.TaskId.Should().Be(DueTask);
        running.TaskName.Should().Be(Name + " a1");
        running.PersonId.Should().Be(OtherPerson);
        running.Since.Should().Be(InstantPattern.ExtendedIso.Parse(_r.Record(DueTask)!.EvaluatedAt!).Value.ToDateTimeOffset());
        running.Since.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
    }

    [Fact(DisplayName = "405ad close in progress: the grace Task counts as the due Task does, and the switch does not change the answer")]
    public async Task OpenRecordOfTheGraceTask_InProgress()
    {
        await Started(GraceTask);
        _r.Enabled = false;

        InProgress(await Ask()).TaskId.Should().Be(GraceTask);
    }

    [Fact(DisplayName = "405ad close in progress: a finished record is None")]
    public async Task FinishedRecord_None()
    {
        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.Completed);

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
    }

    [Fact(DisplayName = "405ad close in progress: a finished record of a Task that is open again is None, because no close goes on from it")]
    public async Task FinishedRecordOfAReopenedTask_None()
    {
        _r.FailIpReads = true; // the Task is closed, and the period has no outcome at IP yet
        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalNotRecorded);
        _r.FailIpReads = false;
        Set(DueTask, EventStatusCode.Open);

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
        (await _r.CloseAsync(DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.ClosedTaskReopened);
    }

    [Theory(DisplayName = "405ad close in progress: Tasks without a record, and a period without a Task, are None")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoRecord_None(bool withTasks)
    {
        if (!withTasks)
        {
            foreach (var id in new[] { DueTask, GraceTask, InstructionTask })
                _r.Rig.Rows.TryRemove(id, out _);
        }

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
        _log.Entries.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad close in progress: a started close of another period is None for this one, and is in progress for its own")]
    public async Task RecordOfAnotherPeriod_None()
    {
        _r.UsePeriod(4);
        _r.Rig.Rows[DueTask][CreateTaskHandler.NameColumn] = Name;
        await Started(DueTask);

        (await Ask(period: 3)).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
        InProgress(await Ask(period: 4)).TaskId.Should().Be(DueTask);
    }

    [Fact(DisplayName = "405ad close in progress: a started close of another right is None for this one")]
    public async Task RecordOfAnotherRight_None()
    {
        await Started(DueTask);

        (await Ask(right: Guid.NewGuid())).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
    }

    [Fact(DisplayName = "405ad close in progress: a row that is sealed to another right is not the right's Task, whatever the read answers")]
    public async Task TaskSealedToAnotherRight_None()
    {
        await Started(DueTask);
        Row(DueTask)[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.NewGuid());
        Row(DueTask).Sealed();
        AnswerPages(_ => true, size: 100);

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
    }

    [Theory(DisplayName = "405ad close in progress: a question that is not about one period's row cannot be told, and nothing is read")]
    [InlineData("another row")]
    [InlineData("a design item's row")]
    [InlineData("no right")]
    [InlineData("period 0")]
    [InlineData("period 201")]
    public async Task AnotherQuestion_Unavailable(string what)
    {
        await Started(DueTask);
        _r.Rig.Dataverse.Invocations.Clear();

        var answer = what switch
        {
            "another row" => await Ask(row: Guid.NewGuid()),
            "a design item's row" => await Ask(row: IpRenewalRowId.RowIdOf(ClosureTestRig.Right, Guid.NewGuid(), Period)),
            "no right" => await Ask(right: Guid.Empty),
            "period 0" => await Ask(period: 0),
            _ => await Ask(period: 201),
        };

        answer.Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();
        _r.Rig.Dataverse.Invocations.Should().BeEmpty();
    }

    // ── Several, and several pages ──

    [Theory(DisplayName = "405ad close in progress: of two started closes the earlier one is named, and at the same moment the one with the lower Task id")]
    [InlineData("2027-01-20T10:00:00Z", "2027-01-20T09:00:00Z", false)]
    [InlineData("2027-01-20T09:00:00Z", "2027-01-20T10:00:00Z", true)]
    [InlineData("2027-01-20T09:00:00Z", "2027-01-20T09:00:00Z", true)]
    public async Task TwoOpenRecords_TheEarlierIsNamed(string due, string grace, bool dueNamed)
    {
        await Started(DueTask);
        await Started(GraceTask);
        Rewrite(DueTask, s => s["evaluatedAt"] = due);
        Rewrite(GraceTask, s => s["evaluatedAt"] = grace);
        AnswerPages(_ => true, size: 100, descending: true);

        InProgress(await Ask()).TaskId.Should().Be(dueNamed ? DueTask : GraceTask);
    }

    [Fact(DisplayName = "405ad close in progress: a started close that nobody can finish does not hide another one that is in progress")]
    public async Task OneCannotBeFinished_TheOtherIsNamed()
    {
        await Started(DueTask);
        await Started(GraceTask);
        Set(DueTask, EventStatusCode.Cancelled);

        InProgress(await Ask()).TaskId.Should().Be(GraceTask);
    }

    [Fact(DisplayName = "405ad close in progress: every page of the right's rows is read")]
    public async Task ALaterPage_IsRead()
    {
        await Started(GraceTask);
        AnswerPages(r => r.Id is var id && (id == DueTask || id == GraceTask), size: 1);

        InProgress(await Ask()).TaskId.Should().Be(GraceTask);
    }

    // ── What cannot be told ──

    [Theory(DisplayName = "405ad close in progress: a read that faults or is not whole is Unavailable, never None, also when no close was started")]
    [InlineData("the Tasks")]
    [InlineData("the Tasks, no answer")]
    [InlineData("the Tasks, an empty further page")]
    [InlineData("the Tasks, a timeout as a cancellation")]
    [InlineData("the record")]
    [InlineData("the application's identity")]
    [InlineData("the application's identity, not known")]
    public async Task ReadFault_Unavailable(string read)
    {
        switch (read)
        {
            case "the Tasks": FaultTasks(new TimeoutException(Name)); break;
            case "the Tasks, no answer": Tasks().ReturnsAsync((EntityCollection)null!); break;
            case "the Tasks, an empty further page": Tasks().ReturnsAsync(new EntityCollection { MoreRecords = true }); break;
            case "the Tasks, a timeout as a cancellation": FaultTasks(new TaskCanceledException(Name)); break;
            case "the record":
                _r.Rig.Dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException(Name));
                break;
            case "the application's identity": Identity().ThrowsAsync(new TimeoutException(Name)); break;
            case "the application's identity, not known": Identity().ReturnsAsync(Guid.Empty); break;
        }

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();
        _log.Entries.Should().ContainSingle().Which.Should().NotContain(Name).And.Contain(Renewal.ToString("D"));

        Moq.Language.Flow.ISetup<IGenericEntityService, Task<EntityCollection>> Tasks() =>
            _r.Rig.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()));
        Moq.Language.Flow.ISetup<IGenericEntityService, Task<Guid>> Identity() =>
            _r.Rig.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>()));
        void FaultTasks(Exception fault) => Tasks().ThrowsAsync(fault);
    }

    [Fact(DisplayName = "405ad close in progress: the caller's own cancellation is passed on")]
    public async Task Cancelled_IsPassedOn()
    {
        await Started(DueTask);
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();

        await FluentActions.Awaiting(() => Ask(ct: gone.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory(DisplayName = "405ad close in progress: a record that is not this application's own of that Task, or does not say who and when, is Unavailable")]
    [InlineData("modified by a person")]
    [InlineData("created by a person")]
    [InlineData("another Task")]
    [InlineData("another member")]
    [InlineData("another member, finished")]
    [InlineData("not a closure record")]
    [InlineData("failed")]
    [InlineData("no person")]
    [InlineData("no time")]
    [InlineData("a time that cannot be read")]
    public async Task UnverifiedRecord_Unavailable(string how)
    {
        await Started(DueTask);
        var row = _r.Rig.ConfirmRuns[RecordId(DueTask)];
        switch (how)
        {
            case "modified by a person": row["modifiedby"] = new EntityReference("systemuser", OtherPerson); break;
            case "created by a person": row["createdby"] = new EntityReference("systemuser", OtherPerson); break;
            case "another Task": Rewrite(DueTask, s => s["closure"]!["taskId"] = GraceTask); break;
            case "another member": Rewrite(DueTask, s => s["closure"]!["memberKey"] = Grace); break;
            case "another member, finished":
                Rewrite(DueTask, s =>
                {
                    s["closure"]!["memberKey"] = Grace;
                    s["status"] = nameof(RulesRunStatus.Completed);
                });
                break;
            case "not a closure record": Rewrite(DueTask, s => s.Remove("closure")); break;
            case "failed": Rewrite(DueTask, s => s["status"] = nameof(RulesRunStatus.Failed)); break;
            case "no person": Rewrite(DueTask, s => s["closure"]!["closedBy"] = Guid.Empty); break;
            case "no time": Rewrite(DueTask, s => s.Remove("evaluatedAt")); break;
            case "a time that cannot be read": Rewrite(DueTask, s => s["evaluatedAt"] = "yesterday"); break;
        }

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();
        _log.Entries.Should().ContainSingle().Which.Should().NotContain(Name);
    }

    [Theory(DisplayName = "405ad close in progress: a row this application created that may be the period's Task and is not verified is Unavailable, though no close was started")]
    [InlineData("no seal")]
    [InlineData("no origin")]
    [InlineData("the grace Task's member")]
    [InlineData("another period's member")]
    [InlineData("no member")]
    [InlineData("no source Action")]
    public async Task UnverifiedTask_Unavailable(string change)
    {
        switch (change)
        {
            case "no seal": Row(DueTask).Attributes.Remove(EngineEventColumns.EngineSeal); break;
            case "no origin": Row(DueTask).Attributes.Remove(EngineEventColumns.Source); break;
            case "the grace Task's member": Row(DueTask)[EngineEventColumns.MemberKey] = Grace; break;
            case "another period's member": Row(DueTask)[EngineEventColumns.MemberKey] = "period:4/due"; break;
            case "no member": Row(DueTask).Attributes.Remove(EngineEventColumns.MemberKey); break;
            case "no source Action": Row(DueTask).Attributes.Remove(EngineEventColumns.SourceAction); break;
        }

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();
        if (change == "another period's member")
            (await Ask(period: 4)).Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>("the row says it is of that one");
    }

    [Theory(DisplayName = "405ad close in progress must-not-fire: an unverified row that is not the period's, or that this application did not create, does not hold the answer")]
    [InlineData("the instruction Task")]
    [InlineData("another period")]
    [InlineData("a person's row")]
    public async Task UnverifiedRowOfNoConcern_None(string which)
    {
        switch (which)
        {
            case "the instruction Task": Row(InstructionTask).Attributes.Remove(EngineEventColumns.EngineSeal); break;
            case "another period":
                _r.Rig.Rows[DueTask] = ClosureTestRig.RenewalTask(DueTask, "period:4/due");
                Row(DueTask).Attributes.Remove(EngineEventColumns.EngineSeal);
                break;
            case "a person's row": Row(DueTask)["createdby"] = new EntityReference("systemuser", OtherPerson); break;
        }

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
    }

    [Theory(DisplayName = "405ad close in progress: a verified Task that names no source Action, or whose status was not answered, is Unavailable")]
    [InlineData("no source Action")]
    [InlineData("no status")]
    public async Task IncompleteTask_Unavailable(string what)
    {
        await Started(DueTask);
        if (what == "no status")
            Row(DueTask).Attributes.Remove(EventStateColumns.StatusCode);
        else
            Row(DueTask).Attributes.Remove(EngineEventColumns.SourceAction);
        Row(DueTask).Sealed();

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();
    }

    // ── A started close that can no longer be finished ──

    [Theory(DisplayName = "405ad close in progress: a Task closed in a way that the record does not say is None, and no close by either person finishes the record")]
    [InlineData("cancelled")]
    [InlineData("no further action")]
    [InlineData("transferred")]
    [InlineData("waived")]
    [InlineData("missed")]
    [InlineData("completed, no outcome")]
    [InlineData("completed, another date")]
    [InlineData("completed, no date")]
    [InlineData("completed date and outcome, status Closed")]
    [InlineData("completed, a record of another outcome")]
    public async Task TaskClosedAnotherWay_None(string how)
    {
        await Started(DueTask);
        switch (how)
        {
            case "cancelled": Set(DueTask, EventStatusCode.Cancelled); break;
            case "no further action": Set(DueTask, EventStatusCode.NoFurtherAction); break;
            case "transferred": Set(DueTask, EventStatusCode.Transferred); break;
            case "waived": Set(DueTask, EventStatusCode.Closed, ContentCompletionOutcome.Waived); break;
            case "missed": Set(DueTask, EventStatusCode.Closed, ContentCompletionOutcome.Missed); break;
            case "completed, no outcome": Set(DueTask, EventStatusCode.Completed, null, StartedOn); break;
            case "completed, another date": Set(DueTask, EventStatusCode.Completed, ContentCompletionOutcome.Completed, StartedOn.AddDays(1)); break;
            case "completed, no date": Set(DueTask, EventStatusCode.Completed, ContentCompletionOutcome.Completed); break;
            case "completed date and outcome, status Closed": Set(DueTask, EventStatusCode.Closed, ContentCompletionOutcome.Completed, StartedOn); break;
            case "completed, a record of another outcome":
                Set(DueTask, EventStatusCode.Completed, ContentCompletionOutcome.Completed, StartedOn);
                Rewrite(DueTask, s => s["closure"]!["outcome"] = nameof(ContentCompletionOutcome.Waived));
                break;
        }

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();

        foreach (var person in new[] { ClosureTestRig.Person, OtherPerson })
        {
            foreach (var outcome in new[] { "Completed", "Waived" })
                await _r.CloseAsync(DueTask, outcome, DateOnly.FromDateTime(StartedOn), person);
        }

        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.InProgress, "no close finishes it");
        (_r.IpWrites, _r.Rig.Writes.Count).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405ad close in progress: a deleted Task is None, and a close of it writes nothing")]
    public async Task DeletedTask_None()
    {
        await Started(DueTask);
        _r.Rig.Rows.TryRemove(DueTask, out _);

        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
        (await _r.CloseAsync(GraceTask, "Waived", ClosureTestRig.Today)).Refusal.Should().BeNull("the period's other Task is closed as before");
        (await _r.Rig.Service().CloseAsync(DueTask, ClosureTestRig.Request(Outcome, ClosureTestRig.Today), _r.Rig.Caller(), bulk: false, "corr-405ad", CancellationToken.None))
            .Refusal!.Status.Should().Be(404);
        _r.Record(DueTask)!.Status.Should().Be(RulesRunStatus.InProgress);
        _r.IpWrites.Should().Be(0);
    }

    [Fact(DisplayName = "405ad close in progress must-fire: a Task completed elsewhere with the record's own outcome and date is in progress, because the same person can finish it")]
    public async Task TaskCompletedAsTheRecordSays_InProgress()
    {
        await Started(DueTask);
        Set(DueTask, EventStatusCode.Completed, ContentCompletionOutcome.Completed, StartedOn);

        InProgress(await Ask()).TaskId.Should().Be(DueTask);

        (await _r.CloseAsync(DueTask)).Refusal.Should().BeNull();
        (_r.Record(DueTask)!.Status, _r.PaidAtIp).Should().Be((RulesRunStatus.Completed, true));
        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
    }

    [Theory(DisplayName = "405ad close in progress must-fire: a Task in any open status is in progress, and another person can finish the close")]
    [InlineData(EventStatusCode.Draft)]
    [InlineData(EventStatusCode.OnHold)]
    [InlineData(EventStatusCode.Reassigned)]
    public async Task OpenTaskInAnyStatus_InProgress(int status)
    {
        await Started(DueTask);
        Set(DueTask, status);

        InProgress(await Ask()).TaskId.Should().Be(DueTask);

        (await _r.CloseAsync(DueTask, on: ClosureTestRig.Today, by: OtherPerson)).Refusal.Should().BeNull();
        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.None>();
    }

    // ── What is logged, and which answer IP gets ──

    [Fact(DisplayName = "405ad close in progress: the Task's name is in no log line")]
    public async Task TheTasksName_IsNotLogged()
    {
        await Started(DueTask);
        InProgress(await Ask()).TaskName.Should().StartWith(Name);
        Row(GraceTask).Attributes.Remove(EngineEventColumns.EngineSeal);
        (await Ask()).Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();

        _log.Entries.Should().NotBeEmpty().And.OnlyContain(e => !e.Contains(Name, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405ad registration: with both modules added, the engine's answer is the only one")]
    public void TheEngineAnswerReplacesTheDefault()
    {
        var services = new ServiceCollection();
        services.AddIpModule();
        services.Should().ContainSingle(d => d.ServiceType == typeof(IIpRenewalCloseInProgress))
            .Which.ImplementationType.Should().Be(typeof(NoEngineRenewalCloseInProgress));

        services.AddRulesModule();

        services.Should().ContainSingle(d => d.ServiceType == typeof(IIpRenewalCloseInProgress))
            .Which.ImplementationType.Should().Be(typeof(EngineRenewalCloseInProgress));
    }

    // ── The world ──

    /// <summary>The date the started close names.</summary>
    private static readonly DateTime StartedOn = new(2027, 1, 15);

    /// <summary>A close as Completed that opened its record and was not written: the Task changed under it.</summary>
    private async Task Started(Guid task, Guid? by = null)
    {
        _r.Rig.ChangeBeforeWrite = task;
        (await _r.CloseAsync(task, on: DateOnly.FromDateTime(StartedOn), by: by)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        _r.Record(task)!.Status.Should().Be(RulesRunStatus.InProgress);
    }

    private Task<IpRenewalCloseInProgressAnswer> Ask(Guid? right = null, int period = Period, Guid? row = null, CancellationToken ct = default)
    {
        var about = right ?? ClosureTestRig.Right;
        return new EngineRenewalCloseInProgress(_r.Rig.Dataverse.Object, _r.Rig.Runs(), _log)
            .ReadAsync(row ?? IpRenewalRowId.RowIdOf(about, null, period), about, period, ct);
    }

    private static IpRenewalCloseInProgressAnswer.InProgress InProgress(IpRenewalCloseInProgressAnswer answer) =>
        answer.Should().BeOfType<IpRenewalCloseInProgressAnswer.InProgress>().Subject;

    private Entity Row(Guid task) => _r.Rig.Rows[task];

    private void Set(Guid task, int status, ContentCompletionOutcome? outcome = null, DateTime? completedOn = null)
    {
        var row = Row(task);
        row[EventStateColumns.StatusCode] = new OptionSetValue(status);
        row[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(status));
        row[EngineEventColumns.CompletionOutcome] = outcome is { } o ? new OptionSetValue(CompletionOutcomeChoice.Of(o)) : null;
        row[EventStateColumns.CompletedDate] = completedOn;
    }

    /// <summary>Changes the stored record of <paramref name="task"/>'s close, still as this application's own row.</summary>
    private void Rewrite(Guid task, Action<JsonObject> change)
    {
        var record = _r.Rig.ConfirmRuns[RecordId(task)];
        var state = JsonNode.Parse(record.GetAttributeValue<string>(RunRecorder.ResultColumn))!.AsObject();
        change(state);
        record[RunRecorder.ResultColumn] = state.ToJsonString();
    }

    /// <summary>Answers the event reads with the rows <paramref name="which"/> takes, in pages of <paramref name="size"/>, each with the cookie of the page before.</summary>
    private void AnswerPages(Func<Entity, bool> which, int size, bool descending = false) =>
        _r.Rig.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                q.EntityName.Should().Be(EngineEventColumns.Table);
                var page = q.PageInfo.PageNumber;
                q.PageInfo.PagingCookie.Should().Be(page == 1 ? null : $"cookie-{page - 1}");
                var rows = _r.Rig.Rows.Values.Where(which).OrderBy(r => r.Id).ToList();
                if (descending)
                    rows.Reverse();
                return new EntityCollection(rows.Skip((page - 1) * size).Take(size).Select(r => r.To(q.ColumnSet)).ToList())
                {
                    MoreRecords = rows.Count > page * size,
                    PagingCookie = $"cookie-{page}",
                };
            });

    /// <summary>What was logged, as it reads.</summary>
    private sealed class Capture : ILogger<EngineRenewalCloseInProgress>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(formatter(state, exception) + exception);
    }
}

/// <summary>Task 405ad: the same, in the container the application builds from its own <c>Program</c>.</summary>
public sealed class EngineRenewalCloseInProgressContainerTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Fact(DisplayName = "405ad registration: the application's own container gives IP the engine's answer, and no other")]
    public void TheApplicationsContainer_GivesTheEnginesAnswer()
    {
        using var scope = factory.Services.CreateScope();

        scope.ServiceProvider.GetServices<IIpRenewalCloseInProgress>().Should().ContainSingle().Which.Should().BeOfType<EngineRenewalCloseInProgress>();
    }
}
