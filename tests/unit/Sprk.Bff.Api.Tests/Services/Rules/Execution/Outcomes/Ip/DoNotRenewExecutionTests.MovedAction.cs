using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405ag (uac-r2, 2026-12-25): the run's Action is about another right, or about none, just before a write of its plan. What is not written stays owed: the run ends
/// Failed with the code of the evaluation, never complete, and is taken up again from its stored plan once the Action is back. The whole path: the real job handler, run
/// recorder, inputs reader and executor (<see cref="JobPath"/>).
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string Mismatch = EvaluateActionJobHandler.RightMismatchCode;
    private const string Absent = EvaluateActionJobHandler.RightAbsentCode;
    private const string NoticeBefore = "notice-before";
    private const string OrdinaryPlan = "an ordinary Task plan";
    private const string RenewalPlan = "a renewal plan";

    /// <summary>The plan, the member key of the last row that is made before the Action is another one's, and the code. The row after it is the first that is owed.</summary>
    public static TheoryData<string, string, string> MovedDuring => new()
    {
        { OrdinaryPlan, NoticeBefore, Mismatch }, // the ordinary Task
        { OrdinaryPlan, NoticeBefore, Absent },
        { OrdinaryPlan, OtherMember, Mismatch }, // a notice after it
        { RenewalPlan, NoticeBefore, Mismatch }, // the raise of the period
        { RenewalPlan, NoticeBefore, Absent },
        { RenewalPlan, "period:1", Mismatch }, // the period's Task
        { RenewalPlan, "period:1", Absent },
        { RenewalPlan, DueMember, Absent }, // the ordinary Task after the period
    };

    [Theory(DisplayName = "405ag must-fire: the Action is moved, or loses its right, while the run writes its plan, and is back before the next delivery: the first delivery fails with everything it did not write owed, and the next one makes each of those once and completes the run")]
    [MemberData(nameof(MovedDuring))]
    public async Task AnActionThatIsBackBeforeTheNextDelivery_GetsEveryTaskOnce(string plan, string last, string code)
    {
        var path = await MovedPathAsync(plan, last, code);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        path.RunStatus.Should().NotBe((int)ProcessingJobStatus.Failed, "a retry follows");
        path.RunErrorCode.Should().Be(code);
        var made = Owed(path, last, code);

        Name(path, new EntityReference("sprk_ipright", Right));
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        Finished(path, made);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed, "and once more: nothing is left to do");
        Finished(path, made);
    }

    [Theory(DisplayName = "405ag must-fire: the Action is not back: the next delivery ends the run Failed with the code and what the first one did stays recorded, nothing more is written; taken up again once the Action is back, the stored plan is resumed and every Task is there once")]
    [MemberData(nameof(MovedDuring))]
    public async Task AnActionThatIsNotBack_EndsTheRunFailed_AndItIsTakenUpAgain(string plan, string last, string code)
    {
        var path = await MovedPathAsync(plan, last, code);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);
        var made = Owed(path, last, code);

        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Poisoned);

        path.RunStatus.Should().Be((int)ProcessingJobStatus.Failed);
        path.RunErrorCode.Should().Be(code);
        path.State.Status.Should().Be(RulesRunStatus.Failed);
        Owed(path, last, code).Should().Equal(made, "nothing more was written");

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Poisoned, "and as often as it is tried");
        Owed(path, last, code).Should().Equal(made);

        Name(path, new EntityReference("sprk_ipright", Right));
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        Finished(path, made);
    }

    [Theory(DisplayName = "405ag must-fire: the Action is moved, or loses its right, during the last delivery: the run is stored Failed with the code, what was not written is owed, and the re-drive makes each of those once when the Action is back")]
    [MemberData(nameof(MovedDuring))]
    public async Task AnActionMovedDuringTheLastDelivery_EndsTheRunFailed(string plan, string last, string code)
    {
        var path = await MovedPathAsync(plan, last, code);

        var (outcome, final) = await path.DeliverAsync(5);

        (outcome.Status, final).Should().Be((JobStatus.Failed, true));
        path.RunStatus.Should().Be((int)ProcessingJobStatus.Failed);
        path.RunErrorCode.Should().Be(code);
        path.State.Status.Should().Be(RulesRunStatus.Failed);
        var made = Owed(path, last, code);

        Name(path, new EntityReference("sprk_ipright", Right));
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        Finished(path, made);
    }

    [Fact(DisplayName = "405ag must-fire: IP is unavailable on the last delivery and the Action is moved after that: the run ends Failed with the Action's code, which the rest of the plan waits for, and the period keeps IP's")]
    public async Task AnActionMovedAfterAPeriodIsOwed_GivesTheRunItsCode()
    {
        var path = await MovedPathAsync(RenewalPlan, "period:1", Mismatch);
        _world.WritesFault = true;

        (await path.DeliverAsync(5)).Outcome.Status.Should().Be(JobStatus.Failed);

        path.RunErrorCode.Should().Be(Mismatch);
        path.State.Execution!.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.Applied), null),
            (nameof(IntentState.Failed), IpRenewalPeriodRules.UnavailableCode),
            (nameof(IntentState.NotReached), IpRenewalPeriodRules.UnavailableCode),
            (nameof(IntentState.Failed), Mismatch),
            (nameof(IntentState.NotReached), Mismatch));

        _world.WritesFault = false;
        Name(path, new EntityReference("sprk_ipright", Right));
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        Finished(path, [.. _world.Rows.Values.Where(r => MemberOf(r) == NoticeBefore).Select(r => r.Id)]);
    }

    /// <summary>The job of a person's Action whose right becomes another one, or none, while the row of <paramref name="last"/> is made.</summary>
    private async Task<JobPath> MovedPathAsync(string plan, string last, string code)
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        if (plan == OrdinaryPlan)
            path.Keeps = i => !i.MemberKey.StartsWith("period:", StringComparison.Ordinal);
        _world.WhileCreating = (last, () => Name(path, code == Mismatch ? new EntityReference("sprk_ipright", Guid.NewGuid()) : null));
        return path;
    }

    private static void Name(JobPath path, EntityReference? right) =>
        path.Rig.Rows.PersonWrite(EvaluationRig.ActionId, new Dictionary<string, object> { [EngineEventRegardingLock.RightColumn] = (object?)right ?? DBNull.Value });

    /// <summary>
    /// The run stopped right after <paramref name="last"/>: that row and those before it are made, each later intent is owed with the code, and the Action is shown once.
    /// Returns the ids of the rows.
    /// </summary>
    private List<Guid> Owed(JobPath path, string last, string code)
    {
        var intents = path.Executed!.Intents;
        var next = intents.Select(i => i.MemberKey).ToList().IndexOf(last) + 1;
        next.Should().BeInRange(1, intents.Count - 1, "the test's premise");
        var execution = path.State.Execution!;
        (execution.State, execution.Code).Should().Be((nameof(PlanExecutionState.Failed), code));
        execution.Intents!.Select(i => (i.IntentId, i.State, i.Code)).Should().Equal(intents.Select((i, at) => (i.IntentId,
            (at < next ? IntentState.Applied : at == next ? IntentState.Failed : IntentState.NotReached).ToString(), at < next ? null : (string?)code)));
        path.State.Diagnostics.Should().ContainSingle(d => d.Kind == RunDiagnostics.RenewalPeriodReviewKind).Which.Should().Match<RunDiagnostic>(
            d => d.Severity == RunDiagnosticSeverity.Review && d.Code == code && d.RowIds!.Single() == EvaluationRig.ActionId);
        _world.Rows.Values.Select(MemberOf).Should().Equal(intents.Take(next).Select(i => i.MemberKey));
        _world.Renewals.Should().Be(intents.Take(next).OfType<RaiseRenewalIntent>().Count());
        path.Notices.Pings.Should().Be(intents.Take(next).OfType<NotifyIntent>().Count());
        return [.. _world.Rows.Keys];
    }

    /// <summary>The run is complete: one row of each intent of its stored plan, for the run's right, the ones <paramref name="made"/> before among them; nothing is shown.</summary>
    private void Finished(JobPath path, IReadOnlyList<Guid> made)
    {
        var intents = path.Executed!.Intents;
        path.RunStatus.Should().Be((int)ProcessingJobStatus.Completed);
        path.RunErrorCode.Should().BeNull();
        path.State.Status.Should().Be(RulesRunStatus.Completed);
        path.State.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        (path.State.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.RenewalPeriodReviewKind);
        _world.Rows.Values.Select(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey)).Should().BeEquivalentTo(intents.Select(i => i.IntentId));
        _world.Rows.Values.Should().OnlyContain(r => r.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id == Right);
        _world.Rows.Keys.Should().Contain(made);
        _world.Renewals.Should().Be(intents.OfType<RaiseRenewalIntent>().Count());
        var notices = intents.OfType<NotifyIntent>().Count();
        (path.Notices.Rows.Count, path.Notices.Pings).Should().Be((notices, notices), "a delivered notice is not sent again");
    }
}
