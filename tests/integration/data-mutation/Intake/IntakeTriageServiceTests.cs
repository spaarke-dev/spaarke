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
    public async Task CompleteTriage_TheClaimer_MovesTheStageToInReview_AndStampsTheReview_InOneTransaction_AndQueuesNothing()
    {
        var bed = await ClaimedBy(Alice);
        var before = bed.Run.Dataverse.Writes.Count;
        var transactions = bed.Run.Dataverse.Transactions.Count;
        var reviewId = Guid.NewGuid();

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, reviewId, CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Done);
        Stage(bed).Should().Be(IntakeRequestStages.InReview);
        bed.Run.Dataverse.Transactions.Skip(transactions).Should().ContainSingle()
            .Which.Should().Equal((IntakeRunStore.RunEntity, bed.RunId), (IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId));
        var writes = bed.WritesSince(before);
        writes.Should().HaveCount(2);
        writes.Single(w => w.Entity == IntakeRunStore.RequestEntity).Fields.Keys.Should().Equal(IntakeRunStore.RequestIntakeStage);
        writes.Single(w => w.Entity == IntakeRunStore.RunEntity).Fields.Keys.Should().Equal(IntakeRunStore.RunState);
        bed.Run.Run(bed.RunId).State.Markers[IntakeRunStore.TriageCompletedMarker].Should().Be(IntakeApprovalService.TriageReviewKey(reviewId, Alice.ContactId));
        // Review finding 2: the executor only writes. The re-evaluation is the commit route's follow-up, after the record links the Signal.
        bed.Run.Triggers.Should().BeEmpty();
        bed.Run.Enqueued.Should().BeEmpty("no job, no Action dispatch, no outbound message");
        bed.Run.Harness.StepCalls.Should().BeEmpty();
        bed.Run.Door.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteTriageExecutor_TheClaimer_IsDone_ThroughTheRealPreflightAndWrite_AndNamesTheRequestAsWritten()
    {
        var bed = await ClaimedBy(Alice);
        var executor = new CompleteTriageExecutor(bed.Service());
        var request = ActionRequest(Alice);

        (await executor.PreflightAsync(request, CancellationToken.None)).Should().BeNull();
        var outcome = await executor.ExecuteAsync(request, CancellationToken.None);

        outcome.Status.Should().Be(DecisionActionStatus.Done);
        outcome.Warning.Should().BeNull();
        outcome.Written.Should().ContainSingle().Which.Should().Be(new DecisionRecordRef(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId) { Writer = DecisionRefWriter.Application },
            "the commit route's follow-up keys the re-evaluation on this landed write");
        executor.Code.Should().Be(DecisionActionCatalog.CompleteTriageCode);
        Stage(bed).Should().Be(IntakeRequestStages.InReview);
        bed.Run.Triggers.Should().BeEmpty("the executor sends no trigger (review finding 2)");
    }

    // ── Review finding 1: a write that lands and still times out ────────────────────────────────

    [Fact]
    public async Task CompleteTriageExecutor_AWriteThatLandsAndThenTimesOut_IsDone_SoTheCommitRecordsIt()
    {
        var bed = await ClaimedBy(Alice);
        var faulted = 0;
        bed.Run.Dataverse.TransactionFaultAfterCommit = () => Interlocked.Exchange(ref faulted, 1) == 0 ? new TimeoutException("no answer") : null;
        var transactions = bed.Run.Dataverse.Transactions.Count;

        var outcome = await new CompleteTriageExecutor(bed.Service()).ExecuteAsync(ActionRequest(Alice), CancellationToken.None);

        faulted.Should().Be(1, "the transaction committed and then timed out");
        outcome.Status.Should().Be(DecisionActionStatus.Done, "the request was read again and the completion had landed");
        outcome.PossiblyWritten.Should().BeEmpty();
        Stage(bed).Should().Be(IntakeRequestStages.InReview);
        bed.Run.Dataverse.Transactions.Skip(transactions).Should().ContainSingle("nothing is written a second time");
    }

    [Fact]
    public async Task CompleteTriageExecutor_ALandedWriteWhoseReReadAlsoFails_IsPossiblyWritten_AndARetryOfTheSameReview_IsDoneWithNothingWrittenAgain()
    {
        var bed = await ClaimedBy(Alice);
        var service = bed.Service();
        var executor = new CompleteTriageExecutor(service);
        var reviewId = Guid.NewGuid();
        var faulted = 0;
        bed.Run.Dataverse.TransactionFaultAfterCommit = () =>
        {
            if (Interlocked.Exchange(ref faulted, 1) != 0)
                return null;
            // The outage outlasts the write: the read that would tell whether it landed fails as well.
            bed.Run.Dataverse.RunReadGate = () => throw new TimeoutException("still no answer");
            return new TimeoutException("no answer");
        };

        var first = await executor.ExecuteAsync(ActionRequest(Alice, reviewId: reviewId), CancellationToken.None);

        first.Status.Should().Be(DecisionActionStatus.Failed);
        first.ReasonCode.Should().Be(DecisionActionReasons.WriteFailed);
        first.PossiblyWritten.Should().ContainSingle().Which.Id.Should().Be(IntakeRunTestBed.RequestId);
        Stage(bed).Should().Be(IntakeRequestStages.InReview, "the write landed");

        // Dataverse answers again; the commit route carries out the SAME review again (its outcome was not stored).
        bed.Run.Dataverse.RunReadGate = null;
        var before = bed.Run.Dataverse.Writes.Count;
        var retry = ActionRequest(Alice, reviewId: reviewId);

        (await executor.PreflightAsync(retry, CancellationToken.None)).Should().BeNull("a retry of the review whose write landed is let through");
        var again = await executor.ExecuteAsync(retry, CancellationToken.None);

        again.Status.Should().Be(DecisionActionStatus.Done);
        bed.WritesSince(before).Should().BeEmpty("the completion is not written twice");
    }

    [Fact]
    public async Task CompleteTriage_TheReReadingCheckFaults_IsUnavailableWithNothingWritten_AndTheStageDoesNotMove()
    {
        // Task 240: the check the write re-runs faults before anything is written (the same answer as approve's and reject's).
        var bed = await ClaimedBy(Alice);
        bed.Run.Dataverse.RunReadGate = () => throw new TimeoutException("no answer");
        var before = bed.Run.Dataverse.Writes.Count;

        var result = await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        result.Outcome.Should().Be(IntakeApprovalOutcome.Unavailable);
        result.NothingWritten.Should().BeTrue();
        bed.WritesSince(before).Should().BeEmpty();
        Stage(bed).Should().Be(IntakeRequestStages.NeedsTriage);
    }

    [Fact]
    public async Task CompleteTriageExecutor_AfterACompletion_ANewReviewOrAnotherPerson_IsStillRefusedCleanlyAtPreflight()
    {
        var bed = await ClaimedBy(Alice);
        var executor = new CompleteTriageExecutor(bed.Service());
        var reviewId = Guid.NewGuid();
        (await executor.ExecuteAsync(ActionRequest(Alice, reviewId: reviewId), CancellationToken.None)).Status.Should().Be(DecisionActionStatus.Done);
        var before = bed.Run.Dataverse.Writes.Count;

        // The same claimer under a NEW review (a second completion after the recorded one, the item still listed): 422.
        (await executor.PreflightAsync(ActionRequest(Alice), CancellationToken.None))!.ReasonCode.Should().Be(DecisionActionReasons.InvalidState);
        // Another member, even naming the first review's id: not the claimer, 403.
        (await executor.PreflightAsync(ActionRequest(Bob, reviewId: reviewId), CancellationToken.None))!.ReasonCode.Should().Be(DecisionActionReasons.NotAuthorized);
        // The claim moved to that member since (an edit on the form), and they name the first review's id: the stamp names who completed it.
        bed.SetClaimer(Bob.ContactId);
        (await executor.PreflightAsync(ActionRequest(Bob, reviewId: reviewId), CancellationToken.None))!.ReasonCode.Should().Be(DecisionActionReasons.InvalidState);
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteTriage_MustNotFire_ARequestInReviewForAnotherReason_IsNotTakenAsThisReviewsCompletion()
    {
        // In review is also the stage BEFORE a triage (and after a reject): with no stamp of this review on the run, it is not "already written".
        var bed = await ClaimedBy(Alice);
        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.InReview));
        var before = bed.Run.Dataverse.Writes.Count;

        var refusal = await new CompleteTriageExecutor(bed.Service()).PreflightAsync(ActionRequest(Alice), CancellationToken.None);

        refusal!.ReasonCode.Should().Be(DecisionActionReasons.InvalidState);
        bed.WritesSince(before).Should().BeEmpty();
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
    public async Task CompleteTriage_TheRunIsLeftAsItEnded_Completed()
    {
        var bed = await ClaimedBy(Alice);

        await bed.Service().CompleteTriageAsync(Http(Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None);

        bed.Run.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.Completed, "a triaged run ended Completed; completing the triage touches no run");
    }
}
