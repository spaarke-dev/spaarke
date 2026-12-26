using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-24): an open engine Task that is overdue by its own stored due date and zone and is not verified. The
/// sweep does not mark it, and a person is shown it once: one run row with one review item, whatever happens to the Task and however often the sweep
/// runs. Must-fire and must-not-fire. The notice to its assignees is in <see cref="MissUnverifiedNoticeTests"/>.
/// </summary>
public sealed class MissUnprovenTaskTests
{
    private static readonly DateTimeOffset Now = MissSweepServiceTests.NewYorkFiveAfterMidnight;
    private static readonly DateOnly Yesterday = new(2027, 3, 1);
    private static readonly DateOnly Today = new(2027, 3, 2);
    private static readonly Guid AnotherRight = Guid.Parse("41100000-0000-4000-8000-0000000f0bad");

    private readonly MissWorld _world = new();
    private readonly CapturingLogger<MissSweepService> _log = new();

    public MissUnprovenTaskTests() => _world.SweepLogger = _log;

    /// <summary>An engine Task whose stored rule version is not the one it was sealed with.</summary>
    private Entity Unproven(DateOnly due)
    {
        var task = _world.AddTask(due);
        _world.Assign(task, MissWorld.ContactA);
        task[EngineEventColumns.RuleVersion] = "9";
        return task;
    }

    private Task<MissSweepRun> SweepAsync(DateTimeOffset? now = null) => _world.Sweep(now ?? Now).RunAsync("corr-1", CancellationToken.None);

    private RulesRunState TheItem()
    {
        var row = _world.Runs.Runs.Should().ContainSingle().Subject;
        return RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
    }

    private int RunWrites => _world.Runs.Calls.Count(c => !c.StartsWith("retrieve", StringComparison.Ordinal));

    [Fact(DisplayName = "405h must-fire: the Task is not marked, no miss notice is sent and no Action recorded for it; one review item with its own code, and a warning with ids and codes only")]
    public async Task AnOverdueTaskThatIsNotVerified_IsShownOnce()
    {
        var task = Unproven(Yesterday);

        var run = await SweepAsync();

        run.Should().BeEquivalentTo(new { Ran = true, Read = 1, Marked = 0, Failed = 0 }, o => o.ExcludingMissingMembers());
        run.Counts.Should().Equal(new Dictionary<string, int> { ["miss.task_unproven"] = 1 });
        _world.Writes.Should().BeEmpty();
        _world.Outbox.Select(o => o.Id).Should().NotContain(NotifyHandler.OutboxRowIdFor(MissNotifier.IntentKeyOf(task.Id, Yesterday), MissWorld.UserA));
        _world.MissedActions.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();

        var state = TheItem();
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be("miss.task_unproven");
        (state.RunId, state.ActionEventId, state.RightId).Should().Be((MissRunId.ReviewItemOf(task.Id), task.Id, Guid.Empty), "the right a row states is not proven, so none is named");
        state.Diagnostics.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new RunDiagnostic("OverdueTaskUnproven", RunDiagnosticSeverity.Review, Code: "miss.task_unproven", RowIds: [task.Id], RightUnproven: true));
        _world.OwnersAsked.Should().ContainSingle();

        var line = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        line.Should().Contain(task.Id.ToString()).And.Contain("miss.task_unproven").And.Contain(EngineRowSeal.SealMismatch);
    }

    [Fact(DisplayName = "405h must-fire: a Task that is not verified and not overdue is counted under rules.exec.seal_refused and logged once; no item and no notice")]
    public async Task ATaskNotOverdueThatIsNotVerified_IsCountedAndLogged()
    {
        var task = Unproven(Today);

        var run = await SweepAsync();

        run.Counts.Should().Equal(new Dictionary<string, int> { ["rules.exec.seal_refused"] = 1 });
        _log.Entries.Where(e => e.Event == Sprk.Bff.Api.Services.Rules.Execution.Core.RulesExecutionEvents.EngineSealRefused).Should().ContainSingle()
            .Which.Message.Should().Contain(task.Id.ToString()).And.Contain(EngineRowSeal.SealMismatch);
        _world.Runs.Runs.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h must-fire: whatever changes on the Task afterwards, every later sweep finds the one item and writes nothing")]
    [InlineData("nothing")]
    [InlineData("the due date")]
    [InlineData("the right")]
    [InlineData("why it is not verified")]
    public async Task ALaterSweep_FindsTheItem(string changed)
    {
        var task = Unproven(Yesterday);
        await SweepAsync();
        var writes = RunWrites;
        switch (changed)
        {
            case "the due date":
                task[EventStateColumns.DueDate] = new DateTime(2027, 2, 20);
                break;
            case "the right":
                task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, AnotherRight);
                break;
            case "why it is not verified":
                task[EngineEventColumns.EngineSeal] = null;
                break;
        }

        var run = await SweepAsync(Now.AddDays(1));

        run.Counts.Should().Equal(new Dictionary<string, int> { [MissDecision.TaskUnprovenCode] = 1 });
        run.Failed.Should().Be(0);
        RunWrites.Should().Be(writes);
        TheItem().RightId.Should().Be(Guid.Empty);
        _log.Entries.Count(e => e.Level == LogLevel.Warning).Should().Be(1, "the warning goes with the item");
    }

    [Fact(DisplayName = "405h must-fire: two sweeps at the same moment leave one item")]
    public async Task ParallelSweeps_LeaveOneItem()
    {
        Unproven(Yesterday);
        _world.BeforeRunOwner = async () => (await SweepAsync()).Failed.Should().Be(0);

        (await SweepAsync()).Failed.Should().Be(0);

        var state = TheItem();
        (state.Status, state.Diagnostics!.Count).Should().Be((RulesRunStatus.Failed, 1));
    }

    [Theory(DisplayName = "405h must-fire: any refusal of the seal, or a missing engine stamp, is shown")]
    [InlineData("no seal", EngineRowSeal.SealMissing)]
    [InlineData("the source link is empty", EngineRowSeal.SealMismatch)]
    [InlineData("another zone, still overdue", EngineRowSeal.SealMismatch)]
    [InlineData("no rule version", EngineRowSeal.NotEngine)]
    [InlineData("only a rule key is left", EngineRowSeal.NotEngine)]
    public void EveryRefusal_IsShown(string @case, string reason)
    {
        var task = _world.AddTask(new DateOnly(2027, 2, 1));
        switch (@case)
        {
            case "no seal":
                task[EngineEventColumns.EngineSeal] = null;
                break;
            case "the source link is empty":
                task[EngineEventColumns.SourceAction] = null;
                break;
            case "another zone, still overdue":
                task[EngineEventColumns.OfficeTimeZone] = MissWorld.Tokyo;
                break;
            case "no rule version":
                task[EngineEventColumns.RuleVersion] = null;
                break;
            default:
                foreach (var column in EngineRowSeal.SealedColumns.Append(EngineEventColumns.EngineSeal)
                             .Except([EngineEventColumns.RuleKey, EngineEventColumns.OfficeTimeZone]))
                    task[column] = null;
                break;
        }

        var verdict = Decide(task);

        (verdict.Missed, verdict.ReasonCode, verdict.Unproven?.Reason).Should().Be((false, MissDecision.TaskUnprovenCode, reason));
    }

    [Theory(DisplayName = "405h must-not-fire: a person's Task, one not overdue, one that is not open, and one with no zone or due date of its own are not shown")]
    [InlineData("a person's own Task", EngineEventColumns.OfficeZoneNotEngineTaskCode)]
    [InlineData("a person made it, with engine stamps", EngineEventColumns.OfficeZoneNotEngineTaskCode)]
    [InlineData("made for a person", EngineEventColumns.OfficeZoneNotEngineTaskCode)]
    [InlineData("due today", ExecutorCodes.SealRefused)]
    [InlineData("due yesterday, and it still is yesterday in its zone", ExecutorCodes.SealRefused)]
    [InlineData("closed", ExecutorCodes.SealRefused)]
    [InlineData("held for a confirmation", ExecutorCodes.SealRefused)]
    [InlineData("no zone", ExecutorCodes.SealRefused)]
    [InlineData("a zone that is not one", ExecutorCodes.SealRefused)]
    [InlineData("no due date", ExecutorCodes.SealRefused)]
    public async Task AnyOtherRow_IsNotShown(string @case, string code)
    {
        var task = @case switch
        {
            "a person made it, with engine stamps" => _world.AddTask(Yesterday, creator: MissWorld.Person),
            "made for a person" => _world.AddTask(Yesterday, forPerson: true),
            "due today" => _world.AddTask(Today),
            "due yesterday, and it still is yesterday in its zone" => _world.AddTask(Yesterday, zone: "America/Los_Angeles"),
            "closed" => _world.AddTask(Yesterday, status: EventStatusCode.Closed),
            _ => _world.AddTask(Yesterday),
        };
        _world.Assign(task, MissWorld.ContactA);
        task[EngineEventColumns.RuleVersion] = "9";
        switch (@case)
        {
            case "a person's own Task":
                foreach (var column in EngineRowSeal.SealedColumns.Append(EngineEventColumns.EngineSeal).Except([EngineEventColumns.OfficeTimeZone]))
                    task[column] = null;
                break;
            case "held for a confirmation":
                task[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
                break;
            case "no zone":
                task[EngineEventColumns.OfficeTimeZone] = null;
                break;
            case "a zone that is not one":
                task[EngineEventColumns.OfficeTimeZone] = "UTC+01";
                break;
            case "no due date":
                task[EventStateColumns.DueDate] = null;
                break;
        }

        Decide(task).Should().Be(new MissVerdict(false, code), "the read is only an optimisation: the decision asks it of every row");
        (await SweepAsync()).Marked.Should().Be(0);
        _world.Runs.Calls.Should().BeEmpty();
        _world.Writes.Should().BeEmpty();
        _world.Journal.Should().BeEmpty("nobody is told either (task 405ac)");
    }

    [Fact(DisplayName = "405h must-fire: an item that could not be created is counted and holds no other Task back; the next sweep writes it")]
    public async Task AFailedCreate_IsRetriedByTheNextSweep()
    {
        Unproven(Yesterday);
        var good = _world.AddTask(Yesterday);
        _world.BeforeRunOwner = () => throw new TimeoutException("Simulated ownership read fault");

        var first = await SweepAsync();

        first.Counts.Should().Contain(MissSweepService.UnprovenRetryCode, 1).And.NotContainKeys(MissDecision.TaskUnprovenCode, MissSweepService.RowFaultCode);
        (first.Failed, first.Marked).Should().Be((1, 1));
        _world.Status(good.Id).Should().Be(EventStatusCode.Closed);
        _world.Runs.Runs.Should().BeEmpty();

        var second = await SweepAsync();

        second.Counts.Should().Equal(new Dictionary<string, int> { [MissDecision.TaskUnprovenCode] = 1 });
        TheItem().Diagnostics.Should().ContainSingle();
    }

    [Fact(DisplayName = "405h must-fire: an item whose row was created and not finished is not taken for one that is there; the next sweep finishes it")]
    public async Task AFailedFinish_IsFinishedByTheNextSweep()
    {
        Unproven(Yesterday);
        _world.Runs.BeforeConditionalUpdate = () => throw new TimeoutException("Simulated write fault");

        var first = await SweepAsync();

        (first.Failed, TheItem().Status).Should().Be((1, RulesRunStatus.InProgress));

        (await SweepAsync()).Failed.Should().Be(0);

        var state = TheItem();
        (state.Status, state.Diagnostics?.Count).Should().Be((RulesRunStatus.Failed, 1));
    }

    [Fact(DisplayName = "405h must-fire: an item whose write was not applied is counted for a retry, never as shown")]
    public async Task AWriteThatWasNotApplied_IsCountedForARetry()
    {
        var task = Unproven(Yesterday);
        _world.Runs.BeforeConditionalUpdate = () =>
            _world.Runs.ForeignWrite(MissRunId.ReviewItemOf(task.Id), new() { ["sprk_result"] = "not a run" });

        var run = await SweepAsync();

        run.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.UnprovenRetryCode] = 1 });
        run.Failed.Should().Be(1);
    }

    [Fact(DisplayName = "405h must-fire: a row this application did not write is not taken for the item; it is left as it is and counted for a retry")]
    public async Task ARowOfAPerson_IsNotTheItem()
    {
        var task = Unproven(Yesterday);
        await SweepAsync();
        _world.Runs.PersonWrite(MissRunId.ReviewItemOf(task.Id), new() { ["sprk_name"] = "changed" });
        var writes = RunWrites;

        var run = await SweepAsync();

        run.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.UnprovenRetryCode] = 1 });
        run.Failed.Should().Be(1);
        RunWrites.Should().Be(writes);
    }

    [Fact(DisplayName = "405h: a Task that is verified later is marked as any other; its item stays as it was written")]
    public async Task ATaskVerifiedLater_IsHandledNormally()
    {
        var task = Unproven(Yesterday);
        await SweepAsync();
        task[EngineEventColumns.RuleVersion] = "3";

        var run = await SweepAsync();

        run.Marked.Should().Be(1);
        _world.Outbox.Select(o => o.Id).Should().Contain(NotifyHandler.OutboxRowIdFor(MissNotifier.IntentKeyOf(task.Id, Yesterday), MissWorld.UserA));
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        TheItem().Diagnostics.Should().ContainSingle();
    }

    private static MissVerdict Decide(Entity task) => MissDecision.Decide(task, MissWorld.App, Instant.FromDateTimeOffset(Now));
}
