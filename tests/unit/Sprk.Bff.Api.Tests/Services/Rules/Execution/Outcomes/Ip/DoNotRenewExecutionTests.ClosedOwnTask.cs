using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ap (uac-r2, 2026-12-29): a check pass of a period that IP confirms as abandoned, whose Task has the plan's own key. The Task keeps the open side while it is open
/// work; once it is known to be closed, the period gets its do-not-pay record. The planner, the executor, W3 and W5 are the real ones.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405ap must-fire, the whole way: a person closes the period's own due Task, and IP confirms the abandonment: the check pass makes the record once and no open Task, also not the grace Task that is missing; the closed Task stays as it is; a completed one is shown once, by the run that made the record and by its later delivery, and a cancelled one is not; a later pass makes and shows nothing")]
    [InlineData((int)EventStatusCode.Completed, false)]
    [InlineData((int)EventStatusCode.Completed, true)]
    [InlineData((int)EventStatusCode.Cancelled, false)]
    [InlineData((int)EventStatusCode.Cancelled, true)]
    public async Task ACheckPass_BesideTheOwnClosedTask_MakesTheRecordOnce(int closedAs, bool graceIsMissing)
    {
        var (path, facts) = await PassPathAsync(release: graceIsMissing ? WithInstructionAndGrace() : null);
        var work = _world.Row(DueMember);
        Instruct(facts, DoNotRenew);
        var (plan, open) = await path.CheckAsync(LaterRun);
        plan!.Intents.Any(i => i.MemberKey == GraceMember).Should().Be(graceIsMissing, "the test's premise");
        plan.Intents.Single(i => i.MemberKey == DueMember).IntentId.Should().Be(work.GetAttributeValue<string>(EngineEventColumns.IntentKey), "the test's premise: the plan's own key");
        open!.State.Should().Be(PlanExecutionState.Executed);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        PeriodTasks().Should().Equal(DueMember);
        ClosedByAPerson(work, closedAs);
        var (before, version) = (work.Attributes.ToList(), work.RowVersion);
        _clock.Advance(TimeSpan.FromDays(5));
        RunDiagnostic[]? shown = closedAs == EventStatusCode.Completed ? [Shown(work, ExecutorCodes.PeriodTaskCompleted)] : null;

        var (_, made) = await path.CheckAsync(ThirdRun);

        made!.State.Should().Be(PlanExecutionState.Executed);
        PeriodTasks().Should().BeEquivalentTo(DueMember, RecordMember);
        EngineTaskRow.IsOpenWork(_world.Record()).Should().BeFalse();
        CloseOf(_world.Record()).ClosedOn.Should().Be("2026-07-01", "the day of the decision, five days before");
        work.Attributes.Should().BeEquivalentTo(before);
        work.RowVersion.Should().Be(version);
        made.Reviews.Should().BeEquivalentTo(shown);

        PlanExecutionResult? again = null;
        await NothingMoreAsync(async () => again = (await path.CheckAsync(ThirdRun)).Result!);
        again!.Reviews.Should().BeEquivalentTo(shown, "the same run is delivered again");
        await NothingMoreAsync(async () => again = (await path.CheckAsync(Guid.NewGuid())).Result!);
        again.Reviews.Should().BeNull("another run made the record");
    }

    [Theory(DisplayName = "405ap: the period's own due Task is closed when IP confirms the abandonment, and nothing else of it is there: a check pass makes the record alone, whichever way the Task was closed; an ordinary run keeps the open side as before, with a grace Task and no record")]
    [InlineData(true, EventStatusCode.Completed)]
    [InlineData(true, EventStatusCode.Closed)]
    [InlineData(true, EventStatusCode.Cancelled)]
    [InlineData(true, EventStatusCode.Transferred)]
    [InlineData(true, EventStatusCode.NoFurtherAction)]
    [InlineData(false, EventStatusCode.Completed)]
    [InlineData(false, EventStatusCode.Cancelled)]
    public async Task TheOwnClosedTask_DecidesInAnOrdinaryRunOnly(bool check, int closedAs)
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(DueMember);
        ClosedByAPerson(_world.Row(DueMember), closedAs);

        var result = await ExecuteAsync(plan, ThirdRun, plannedNow: true, check: check ? First : null);

        result.State.Should().Be(PlanExecutionState.Executed);
        PeriodTasks().Should().BeEquivalentTo(DueMember, check ? RecordMember : GraceMember);
        result.Reviews.Should().BeEquivalentTo(check && closedAs == EventStatusCode.Completed ? [Shown(_world.Row(DueMember), ExecutorCodes.PeriodTaskCompleted)] : (RunDiagnostic[]?)null);
    }

    [Fact(DisplayName = "405ap must-not-fire: the own due Task is closed and the own grace Task is open: a check pass keeps the open side: no record, and neither Task changes")]
    public async Task TheOwnGraceTaskIsOpen_KeepsTheOpenSide()
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(DueMember, GraceMember);
        ClosedByAPerson(_world.Row(DueMember), EventStatusCode.Completed);

        await NothingMoreAsync(async () =>
        {
            var result = await ExecuteAsync(plan, ThirdRun, plannedNow: true, check: First);
            result.Reviews.Should().BeNull();
            result.Intents!.Skip(1).Select(i => (i.State, i.Code)).Should().Equal(
                (nameof(IntentState.NotChosen), ExecutorCodes.PeriodOpenSideKept), (nameof(IntentState.AlreadyApplied), null), (nameof(IntentState.AlreadyApplied), null));
            return result;
        });
        PeriodTasks().Should().BeEquivalentTo(DueMember, GraceMember);
    }

    [Fact(DisplayName = "405ap must-not-fire: the own due Task is closed and a grace Task of another rule version is open: neither side, and the open Task is shown")]
    public async Task AnOpenTaskOfAnotherVersion_BesideTheOwnClosedOne_GivesNeitherSide()
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(DueMember, GraceMember);
        ClosedByAPerson(_world.Row(DueMember), EventStatusCode.Completed);
        var grace = _world.Row(GraceMember);
        Rekey(grace, anotherAction: false);

        await NothingMoreAsync(() => NeitherSideAsync(plan, Shown(grace, ExecutorCodes.PeriodOpenSideKept), ExecutorCodes.PeriodOpenSideKept));
    }

    [Theory(DisplayName = "405ap must-not-fire: whether the own due Task is closed cannot be told: its status is not known, there is none, it has the status of open work and is inactive, or the row is not verified: a check pass makes neither side and shows the row")]
    [InlineData("an unknown status", ExecutorCodes.PeriodOpenSideKept)]
    [InlineData("no status", ExecutorCodes.PeriodOpenSideKept)]
    [InlineData("open and inactive", ExecutorCodes.PeriodOpenSideKept)]
    [InlineData("completed and not verified", ExecutorCodes.PeriodTaskUnproven)]
    [InlineData("cancelled and not verified", ExecutorCodes.PeriodTaskUnproven)]
    [InlineData("an unknown status and not verified", ExecutorCodes.PeriodTaskUnproven)]
    public async Task AnOwnTaskThatIsNotKnownToBeClosed_GivesNeitherSide(string kind, string code)
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(DueMember);
        var row = _world.Row(DueMember);
        CannotBeTold(row, kind);

        await NothingMoreAsync(() => NeitherSideAsync(plan, code == ExecutorCodes.PeriodTaskUnproven
            ? new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, RuleKey, "period:1", Code: code, RowIds: [row.Id])
            : Shown(row, code), code));
        PeriodTasks().Should().Equal(DueMember);
    }

    [Fact(DisplayName = "405ap must-not-fire: a person opens the own due Task again after the side was chosen and before the record's create: the open side is kept, with no record and no grace Task")]
    public async Task TheOwnTaskIsOpenedAgainBeforeTheCreate_KeepsTheOpenSide()
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(DueMember);
        var row = _world.Row(DueMember);
        ClosedByAPerson(row, EventStatusCode.Completed);
        _world.AfterEngineRowsRead = () => _world.PersonReopens(row);
        var log = new ChoiceLog();

        var result = await ExecuteAsync(plan, ThirdRun, log: log, plannedNow: true, check: First);

        _world.AfterEngineRowsRead.Should().BeNull("the test's premise");
        log.Entries.Select(e => e.Code).Should().Equal([ExecutorCodes.PeriodAbandoned], "the test's premise: the record was chosen first");
        result.State.Should().Be(PlanExecutionState.Executed);
        PeriodTasks().Should().Equal(DueMember);
        EngineTaskRow.IsOpenWork(row).Should().BeTrue();
        result.Intents!.Skip(1).Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.NotChosen), ExecutorCodes.PeriodOpenSideKept), (nameof(IntentState.AlreadyApplied), null), (nameof(IntentState.NotChosen), ExecutorCodes.PeriodStandingAbandoned));
        result.Reviews.Should().BeNull();
    }

    [Fact(DisplayName = "405ap: the record was made and its run cannot be read when the same run is delivered again: the pass is tried again, and shows the completed Task then")]
    public async Task TheRunOfTheRecordCannotBeRead_IsTriedAgain()
    {
        var plan = await OwnTasksOfAnAbandonedPeriodAsync(DueMember);
        ClosedByAPerson(_world.Row(DueMember), EventStatusCode.Completed);
        await ExecuteAsync(plan, ThirdRun, plannedNow: true, check: First);
        _world.FaultFindOf = IntentOf(plan, RecordMember);

        (await ExecuteAsync(plan, ThirdRun, plannedNow: true, check: First)).State.Should().Be(PlanExecutionState.Failed);

        _world.FaultFindOf = null;
        (await ExecuteAsync(plan, ThirdRun, plannedNow: true, check: First)).Reviews.Should().BeEquivalentTo([Shown(_world.Row(DueMember), ExecutorCodes.PeriodTaskCompleted)]);
        PeriodTasks().Should().BeEquivalentTo(DueMember, RecordMember);
    }

    [Fact(DisplayName = "405ap: the text beside a completed Task of a period that has its do-not-pay record")]
    public void TheText_OfACompletedTask() => ExecutorCodes.PeriodTaskCompletedText.Should().Be(
        "This Task was completed, but its renewal period is set to 'do not pay'. If the fee was paid, tell an IP administrator.");

    /// <summary>The period has its own open Tasks of <paramref name="members"/> under the plan's own keys, and then stands abandoned under its parent's instruction, without a record.</summary>
    private async Task<OutcomePlan> OwnTasksOfAnAbandonedPeriodAsync(params string[] members)
    {
        _world.Clock = _clock;
        SetLevel(DoNotRenew, null);
        var plan = PlanOf("DO_NOT_RENEW", null);
        await ExecuteAsync(plan, Run, switchedOn: false);
        PeriodTasks().Should().BeEquivalentTo([DueMember, GraceMember], "the test's premise");
        foreach (var row in _world.Rows.Values.Where(r => !members.Contains(MemberOf(r))).ToList())
            _world.Rows.Remove(row.Id);
        (await ExecuteAsync(plan with { Intents = [plan.Intents[0]] }, LaterRun)).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        return plan;
    }

    /// <summary>A person closes the Task in the app.</summary>
    private static void ClosedByAPerson(Entity task, int status)
    {
        task[EventStateColumns.StatusCode] = new OptionSetValue(status);
        task[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(status));
        task["modifiedby"] = new EntityReference("systemuser", Person);
    }

    private static void CannotBeTold(Entity task, string kind)
    {
        task[EventStateColumns.StatusCode] = kind switch
        {
            "no status" => null,
            "open and inactive" => new OptionSetValue(EventStatusCode.Open),
            "completed and not verified" => new OptionSetValue(EventStatusCode.Completed),
            "cancelled and not verified" => new OptionSetValue(EventStatusCode.Cancelled),
            _ => new OptionSetValue(659490099),
        };
        if (kind == "open and inactive")
            task[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateInactive);
        if (kind.EndsWith("not verified", StringComparison.Ordinal))
            task[EngineEventColumns.ContentHash] = "sha256:" + new string('f', 64);
    }

    /// <summary>A check pass that makes neither side of the period and shows <paramref name="shown"/> alone.</summary>
    private async Task<PlanExecutionResult> NeitherSideAsync(OutcomePlan plan, RunDiagnostic shown, string code)
    {
        var result = await ExecuteAsync(plan, Guid.NewGuid(), plannedNow: true, check: First);
        result.Reviews.Should().BeEquivalentTo([shown]);
        result.Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == code && i.EventId == null);
        return result;
    }
}
