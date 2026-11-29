using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The manual-triage write path (spaarke-intake-pipeline-r1 task 016, FR-10, owner decision 2026-11-28): a request the REAL orchestrator
/// left in Needs triage is claimed by a member of its owning team and completed by that claimer through the <c>complete-triage</c> executor.
/// The completion is ONE write of the stage (Needs triage to In review) conditional on the row version the checks read, then ONE
/// <see cref="SignalTriggerKind.IntakeNeedsTriage"/> trigger so the re-evaluation closes the item ConditionCleared. The same checks as an
/// approval: record check as the caller, owning-team membership, the caller's own contact, and the caller's existing claim.
/// </summary>
/// <remarks>Maintain-class (ADR-038). The trigger's evaluation is <c>SignalReevaluationJobTests.IntakeTriage</c>; the commit route's handling
/// of the non-resolving action is <c>DecisionCommitServiceTests.IntakeTriage</c>.</remarks>
public sealed class IntakeTriageServiceTests
{
    private static async Task<IntakeApprovalTestBed> ClaimedBy(Caller caller)
    {
        var bed = await new IntakeApprovalTestBed().NeedsTriageAsync();
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.SetClaimer(caller.ContactId);
        bed.Run.Triggers.Clear();
        return bed;
    }

    private static int? Stage(IntakeApprovalTestBed bed) => bed.Run.RequestStage();

    // ── Claim ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_ANeedsTriageRequest_SetsOnlyTheClaimer_ToTheCallersOwnContact()
    {
        var bed = await new IntakeApprovalTestBed().NeedsTriageAsync();
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().ClaimAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Done);
        bed.ClaimedBy().Should().Be(Alice.ContactId);
        bed.WritesSince(before).Should().ContainSingle().Which.Fields.Keys.Should().Equal(IntakeRunStore.RequestClaimedBy);
        Stage(bed).Should().Be(IntakeRequestStages.NeedsTriage, "a claim does not move the stage");
    }

    [Fact]
    public async Task Claim_ANeedsTriageRequestSomeoneElseHolds_IsAlreadyClaimed_AndNothingChanges()
    {
        var bed = await ClaimedBy(Bob);
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().ClaimAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.AlreadyClaimed);
        bed.ClaimedBy().Should().Be(Bob.ContactId);
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Fact]
    public async Task Claim_ANeedsTriageRequest_IsNeverRefusedByAHarnessSwitch_BecauseATriageHasNoHarness()
    {
        var bed = await new IntakeApprovalTestBed().NeedsTriageAsync();
        bed.Run.Options.CurrentValue = new Sprk.Bff.Api.Configuration.IntakePipelineOptions { Harnesses = { ["nda"] = false } };

        var result = await bed.Service().ClaimAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Done);
    }

    // ── Complete triage ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CompleteTriage_TheClaimer_MovesTheStageToInReview_InOneWrite_AndQueuesOneReEvaluation()
    {
        var bed = await ClaimedBy(Alice);
        var before = bed.Run.Dataverse.Writes.Count;
        var signalId = Guid.NewGuid();

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, signalId, CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Done);
        result.TriggerNotQueued.Should().BeFalse();
        Stage(bed).Should().Be(IntakeRequestStages.InReview);
        var write = bed.WritesSince(before).Should().ContainSingle().Subject;
        write.Entity.Should().Be(IntakeRunStore.RequestEntity);
        write.Fields.Keys.Should().Equal(IntakeRunStore.RequestIntakeStage);
        bed.Run.Triggers.Should().ContainSingle().Which.Should().Be(
            (SignalTriggerKind.IntakeNeedsTriage, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, signalId));
        bed.Run.Enqueued.Should().BeEmpty("no job, no Action dispatch, no outbound message");
        bed.Run.Harness.StepCalls.Should().BeEmpty();
        bed.Run.Door.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteTriageExecutor_TheClaimer_IsDone_ThroughTheRealPreflightAndWrite()
    {
        var bed = await ClaimedBy(Alice);
        var executor = new CompleteTriageExecutor(bed.Service());
        var request = ActionRequest(Alice);

        (await executor.PreflightAsync(request, CancellationToken.None)).Should().BeNull();
        var outcome = await executor.ExecuteAsync(request, CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Warning.Should().BeNull();
        executor.Code.Should().Be(DecisionActionCatalog.CompleteTriageCode);
        Stage(bed).Should().Be(IntakeRequestStages.InReview);
        bed.Run.Triggers.Should().ContainSingle().Which.SourceId.Should().Be(request.SignalId, "a retry of the same commit re-sends the same key");
    }

    [Fact]
    public async Task CompleteTriageExecutor_ASecondCompletion_IsACleanPreflightRefusal_NotAnExecuteFailure()
    {
        var bed = await ClaimedBy(Alice);
        var executor = new CompleteTriageExecutor(bed.Service());
        await executor.ExecuteAsync(ActionRequest(Alice), CancellationToken.None);
        var before = bed.Run.Dataverse.Writes.Count;

        var refusal = await executor.PreflightAsync(ActionRequest(Alice), CancellationToken.None);

        refusal.Should().NotBeNull();
        refusal!.ReasonCode.Should().Be(DecisionActionReasons.InvalidState, "the request is no longer in Needs triage: 422 at preflight");
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteTriage_Unclaimed_IsWrongState_AndWritesNothing()
    {
        var bed = await new IntakeApprovalTestBed().NeedsTriageAsync();
        bed.Run.Triggers.Clear();
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.WrongState);
        (await new CompleteTriageExecutor(bed.Service()).PreflightAsync(ActionRequest(Alice), CancellationToken.None))!
            .ReasonCode.Should().Be(DecisionActionReasons.InvalidState);
        bed.WritesSince(before).Should().BeEmpty();
        bed.Run.Triggers.Should().BeEmpty();
        Stage(bed).Should().Be(IntakeRequestStages.NeedsTriage);
    }

    [Fact]
    public async Task CompleteTriage_ByAMemberWhoIsNotTheClaimer_IsForbidden_SoThePreflightAnswersNotAuthorized()
    {
        var bed = await ClaimedBy(Alice);
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().CompleteTriageAsync(Http(Bob), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Forbidden);
        (await new CompleteTriageExecutor(bed.Service()).PreflightAsync(ActionRequest(Bob), CancellationToken.None))!
            .ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized, "403 at preflight");
        bed.WritesSince(before).Should().BeEmpty();
        bed.Run.Triggers.Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteTriage_ByTheClaimerWhoLeftTheOwningTeam_IsForbidden_AndWritesNothing()
    {
        var bed = await ClaimedBy(Alice);
        bed.Teams[Alice.UserId] = [OtherTeamId];
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Forbidden);
        (await new CompleteTriageExecutor(bed.Service()).PreflightAsync(ActionRequest(Alice), CancellationToken.None))!
            .ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        bed.WritesSince(before).Should().BeEmpty();
        Stage(bed).Should().Be(IntakeRequestStages.NeedsTriage);
    }

    [Fact]
    public async Task CompleteTriage_TheRequestIsNotInNeedsTriage_IsWrongState_AndWritesNothing()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        bed.Run.Triggers.Clear();
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.WrongState);
        bed.WritesSince(before).Should().BeEmpty();
        bed.Run.Triggers.Should().BeEmpty();
        Stage(bed).Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Theory]
    [InlineData("stage")]
    [InlineData("claimer")]
    public async Task CompleteTriage_TheRequestChangedAfterTheChecksReadIt_IsWrongState_AndNothingIsWritten(string change)
    {
        var bed = await ClaimedBy(Alice);
        // The checks have read the request; before the completion writes, someone changes it on the form (or another completion lands).
        var changed = 0;
        bed.Identity.Setup(i => i.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid user, CancellationToken _) =>
            {
                if (Interlocked.Exchange(ref changed, 1) == 0)
                {
                    if (change == "stage")
                        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.InReview));
                    else
                        bed.SetClaimer(Bob.ContactId);
                }

                return Task.FromResult(new PersonIdentity(user, TeamIds: [TeamId]));
            });
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.WrongState, "the write is conditional on the row version the checks read");
        bed.WritesSince(before).Should().BeEmpty();
        bed.Run.Triggers.Should().BeEmpty("nothing changed, so nothing is re-evaluated");
    }

    [Fact]
    public async Task CompleteTriageExecutor_TheReEvaluationWasNotQueued_IsDoneWithAWarning_BecauseTheStageHasMoved()
    {
        var bed = await ClaimedBy(Alice);
        bed.Run.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var outcome = await new CompleteTriageExecutor(bed.Service()).ExecuteAsync(ActionRequest(Alice), CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Warning.Should().Be(IntakeApprovalExecutorBase.IntakeTriageTriggerNotQueuedWarning, "the nightly pass closes the item instead");
        Stage(bed).Should().Be(IntakeRequestStages.InReview);
    }

    [Fact]
    public async Task CompleteTriage_TheRunIsLeftAsItEnded_Completed()
    {
        var bed = await ClaimedBy(Alice);

        await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        bed.Run.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.Completed, "a triaged run ended Completed; completing the triage touches no run");
    }
}
