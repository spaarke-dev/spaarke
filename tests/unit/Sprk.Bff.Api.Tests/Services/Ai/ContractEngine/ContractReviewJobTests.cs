using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The general contract review's ONE follow-up job (specialist-legal-agents-contracts-r2 task 020; owner decision 2026-12-09, intake-r1 and
/// consolidation-r1 conditions): the completion handler records the end of the <c>review-segment</c> dispatch and sends exactly one job
/// (<see cref="ContractReviewJob.JobType"/>, key <c>contract-review-{runId}</c>), then a marker; <see cref="ContractReviewJobHandler"/> runs the position
/// plan and ends the run. The real handlers, sender, store, profile chain and staging run over in-memory boundaries (<see cref="ContractReviewRig"/>); the
/// queue is a doubled <see cref="JobSubmissionService"/> that records what it is asked to send. The "handler never sends" guard is
/// <c>ContractReviewJobNeverSendsGuardTests</c> (IL); the last test here is its behavioural twin.
/// </summary>
public sealed class ContractReviewJobTests
{
    private const string RunTable = ContractRunDataverse.RunTable;
    private const string NodeTable = ContractRunDataverse.NodeRunTable;
    private static readonly string MarkerName = EngineNodeRunName.Build(ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt);

    // ---------------------------------------------------------------------------------------------------------------------------
    // The run-record writer's copies of intake's operation codes (it may not name intake's namespace: consolidation 063a)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void RunRecordCopiesOfTheEngineOperations_EqualIntakesCodes()
    {
        ReviewRunContext.ReviewSegmentOperation.Should().Be(ContractEngineOperations.ReviewSegment);
        ReviewRunContext.MarkupOperation.Should().Be(ContractEngineOperations.Markup);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The completion: one job, the right key, the marker after the send
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Completion_SendsExactlyOneFollowUpJob_OfTheContractReviewType_WithTheRunsKey_AndBuildsNoPlan()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        var outcome = await rig.CompleteAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        var job = rig.ReviewJobs.Should().ContainSingle().Subject;
        job.JobType.Should().Be("ContractReview").And.Be(ContractReviewJob.JobType);
        job.IdempotencyKey.Should().Be($"contract-review-{runId:D}");
        job.SubjectId.Should().Be(runId.ToString("D"));
        job.IsFinalDelivery.Should().BeFalse();
        var dispatch = ContractReviewJob.ParsePayload(job.Payload);
        dispatch.Should().NotBeNull();
        dispatch!.Value.RunId.Should().Be(runId);
        dispatch.Value.Operation.Should().Be(ContractEngineOperations.ReviewSegment);
        dispatch.Value.DispatchAttempt.Should().Be(1);
        rig.MarkerRows.Should().Be(1, "the marker is written once the job was sent");
        rig.StatusOf(runId).Should().Be(1, "the completion does not end the run: the job does");
        rig.Ai.VerifyNoOtherCalls();
        rig.Jobs.Verify(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Completion_TheJobCarriesIdsOnly_NeverContent()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        await rig.CompleteAsync(runId);

        var job = rig.ReviewJobs.Single();
        var wire = job.Payload!.RootElement.GetRawText() + job.SubjectId + job.CorrelationId + job.IdempotencyKey;
        wire.Should().NotContain("This agreement").And.NotContain("Liability").And.NotContain("msa.");
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("This agreement");
    }

    [Fact]
    public async Task RedeliveryAfterTheMarker_SendsNothing()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        rig.MarkerRows.Should().Be(1);

        var again = await rig.CompleteAsync(runId);
        var third = await rig.CompleteAsync(runId);

        again.Status.Should().Be(JobStatus.Completed);
        third.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().ContainSingle("the marker says the job was sent: one job per run");
        rig.MarkerRows.Should().Be(1);
    }

    [Fact]
    public async Task RedeliveryWithTheEndRecordedButNoMarker_SendsAgain_WithTheSameKey_AndThenWritesTheMarker()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        // The first delivery sent the job but the marker write failed: the end is recorded, there is no marker.
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && e.GetAttributeValue<string>("sprk_name") == MarkerName;

        var first = await rig.CompleteAsync(runId);

        first.Status.Should().Be(JobStatus.Failed, "a fault after the send is retried: the marker is what stops a second send");
        rig.ReviewJobs.Should().ContainSingle();
        rig.MarkerRows.Should().Be(0);
        rig.Dataverse.FailCreateWhen = null;

        var second = await rig.CompleteAsync(runId);

        second.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().HaveCount(2, "no marker: the job is sent again, never lost");
        rig.ReviewJobs.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("the same key, so the queue drops the duplicate");
        rig.ReviewJobs.Select(j => j.JobId).Distinct().Should().ContainSingle();
        rig.MarkerRows.Should().Be(1);

        await rig.CompleteAsync(runId);

        rig.ReviewJobs.Should().HaveCount(2, "with the marker written, nothing more is sent");
    }

    [Fact]
    public async Task WhenTheSendFails_TheDeliveryIsRetried_NoMarkerIsWritten_AndTheRetrySends()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Engine.ReviewJobFault = new InvalidOperationException("the queue is down (test)");

        var failed = await rig.CompleteAsync(runId);

        failed.Status.Should().Be(JobStatus.Failed);
        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0, "the marker is written AFTER the send, never before it");
        rig.StatusOf(runId).Should().Be(1);
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("the queue is down", "an exception message is never logged");
        rig.Engine.ReviewJobFault = null;

        var retried = await rig.CompleteAsync(runId);

        retried.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().ContainSingle();
        rig.MarkerRows.Should().Be(1);
    }

    [Fact]
    public async Task ACompletionForACancelledRun_SendsNothing_AndWritesNoMarker()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });

        var outcome = await rig.CompleteAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0);
        rig.StatusOf(runId).Should().Be(4);
    }

    [Fact]
    public async Task ACompletionForAStaleRun_SendsNothing()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        var now = rig.Engine.Bed.Run.Time.GetUtcNow().UtcDateTime;
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["modifiedon"] = now.AddMinutes(-90), ["sprk_startedon"] = now.AddMinutes(-90) });

        var outcome = await rig.CompleteAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("contract_error")]
    [InlineData("input_invalid")]
    public async Task ANonCompletedEngineOutcome_SendsNothing_AndEndsTheRunFailed(string engineOutcome)
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();

        await rig.CompleteAsync(runId, engineOutcome);

        rig.ReviewJobs.Should().BeEmpty();
        rig.StatusOf(runId).Should().Be(3);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The kill switch and the stamp that cannot send
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task KillSwitchOff_TheCompletionRecordsTheEnd_SendsNothing_AndFailsTheRunClosed()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Engine.Options.Enabled = false;

        var outcome = await rig.CompleteAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed, "the message is consumed");
        rig.ReviewJobs.Should().BeEmpty("nothing is sent while the switch is off");
        rig.MarkerRows.Should().Be(0);
        var dispatchRow = rig.Dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == EngineNodeRunName.Build(ContractEngineOperations.ReviewSegment, 1));
        dispatchRow.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "the dispatch ends: it is recorded, but the output is not used");
        dispatchRow.GetAttributeValue<string>("sprk_errormessage").Should().Be(ContractEngineCodes.Disabled);
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task KillSwitchTurnedOff_AfterTheSendFailed_TheRedeliveryEndsTheRun_NeverLeavesItRunningForNothing()
    {
        // Second adversarial review F1: delivery 1 closes the review-segment row Completed, then the send faults; the switch goes off before
        // the redelivery, so no job will ever be sent. The redelivery must end the run, though the row's end is already recorded Completed.
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Engine.ReviewJobFault = new InvalidOperationException("the queue is down (test)");
        (await rig.CompleteAsync(runId)).Status.Should().Be(JobStatus.Failed);
        rig.StatusOf(runId).Should().Be(1, "the first delivery leaves the run Running for its retry");
        rig.Engine.ReviewJobFault = null;
        rig.Engine.Options.Enabled = false;

        var redelivered = await rig.CompleteAsync(runId);

        redelivered.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0);
        rig.StatusOf(runId).Should().Be(3, "a run no job will ever continue is ended, not left Running");
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task KillSwitchOff_ARedeliveredCompletion_SendsNothingMore()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Engine.Options.Enabled = false;
        await rig.CompleteAsync(runId);

        var again = await rig.CompleteAsync(runId);

        again.Status.Should().Be(JobStatus.Completed);
        rig.ReviewJobs.Should().BeEmpty();
    }

    [Fact]
    public async Task OnAStampWithNoJobSender_TheCompletionEndsTheRunClosed_NeverLeavesItWaiting()
    {
        var rig = new ContractReviewRig(withReviewJobSender: false);
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        var outcome = await rig.CompleteAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed, "a retry would find the same stamp");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.MarkerRows.Should().Be(0);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The job's handler: the plan, the outcomes, the conditional end
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Job_RunsThePlan_RecordsTheOutcomes_AndEndsTheRunCompleted()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (start, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        rig.StatusOf(runId).Should().Be(1);

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2, "Completed");
        var view = await rig.ReadAsync(runId);
        view!.State.Should().Be(ContractReviewState.Completed);
        view.ReviewId.Should().Be(start.ReviewId);
        view.Outcomes.Select(o => o.TopicId).Should().Equal("msa.term", "msa.liability", "msa.indemnity");
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Job_Redelivered_IsIdempotent_NoSecondModelCall_NoSecondOutcomeSet()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        await rig.RunJobAsync(job);
        var rows = rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n).ToList();

        var again = await rig.RunJobAsync(job);

        again.Status.Should().Be(JobStatus.Completed);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n).Should().Equal(rows);
        rig.StatusOf(runId).Should().Be(2);
    }

    [Fact]
    public async Task Job_ForACancelledRun_DoesNothing_AndCompletesTheMessage()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
        var writes = rig.Dataverse.ConditionalUpdates.Count;
        var creates = rig.Dataverse.Created.Count;

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed, "nothing to retry");
        rig.StatusOf(runId).Should().Be(4, "a cancel is never overwritten (K2)");
        rig.Ai.VerifyNoOtherCalls();
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes);
        rig.Dataverse.UnconditionalUpdates.Should().BeEmpty();
        rig.Dataverse.Created.Count.Should().Be(creates, "no row is written for a cancelled run");
        (await rig.ReadAsync(runId))!.State.Should().Be(ContractReviewState.Cancelled);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Job_ForAnEndedRun_DoesNothing_AndCompletesTheMessage(int endedState)
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(endedState) });

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(endedState);
        rig.Ai.VerifyNoOtherCalls();
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Job_ForAStaleRun_DoesNothing_AndCompletesTheMessage()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        var now = rig.Engine.Bed.Run.Time.GetUtcNow().UtcDateTime;
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["modifiedon"] = now.AddMinutes(-90), ["sprk_startedon"] = now.AddMinutes(-90) });

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Ai.VerifyNoOtherCalls();
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Job_WhoseRunIsCancelledDuringTheModelCall_WritesNoRows_AndLeavesTheCancel()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) =>
            {
                rig.Dataverse.ChangeBehindTheBack(RunTable, r.SubjectId!.Value, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
                return Task.FromResult(Plan(r));
            });
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);

        var outcome = await rig.RunJobAsync(rig.ReviewJobs.Single());

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(4);
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal));
    }

    // ---- the plan call's total time limit (dev run of 2026-12-30: one call took 516 s, a silent retry included; the job's lock is renewed for 10 minutes) ----

    [Fact]
    public void ThePlanTimeout_LeavesAtLeastAMinuteOfTheLockTheProcessorRenews()
    {
        // The processor's limit is a literal in its StartProcessing call; this reads it, so a change there fails here.
        var processor = File.ReadAllText(Path.Combine(RepoRoot(), "src/server/api/Sprk.Bff.Api/Services/Jobs/ServiceBusJobProcessor.cs"));
        var minutes = System.Text.RegularExpressions.Regex.Match(processor, @"MaxAutoLockRenewalDuration = TimeSpan\.FromMinutes\((\d+)\)").Groups[1].Value;

        ContractReviewContinuation.JobLockRenewal.Should().Be(TimeSpan.FromMinutes(int.Parse(minutes, System.Globalization.CultureInfo.InvariantCulture)));
        ContractReviewContinuation.PlanTimeout.Should().BeLessThanOrEqualTo(ContractReviewContinuation.JobLockRenewal - TimeSpan.FromMinutes(1));

        static string RepoRoot()
        {
            var at = new DirectoryInfo(AppContext.BaseDirectory);
            while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "src", "server", "api")))
            {
                at = at.Parent;
            }

            return at?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found above the test output.");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a cancel during the library's second attempt reaches us as the facade's CompletionFailed: still the deadline, never a model failure
    public async Task Job_WhosePlanCallOutlastsTheDeadline_EndsTheRunTimedOut_AndTheMessageIsNotDeliveredAgain(bool failsInstead)
    {
        var (rig, runId, asked) = await WaitingForThePlanAsync(failsInstead);
        var job = rig.RunJobAsync(rig.ReviewJobs.Single());
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        rig.Engine.Bed.Run.Time.Advance(ContractReviewContinuation.PlanTimeout - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        job.IsCompleted.Should().BeFalse("a second before the deadline the call is still waited for");
        rig.Engine.Bed.Run.Time.Advance(TimeSpan.FromSeconds(1));
        var outcome = await job.WaitAsync(TimeSpan.FromSeconds(10));

        outcome.Status.Should().Be(JobStatus.Completed, "a second delivery would pay for the model again");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Job_StoppedByTheHostDuringThePlanCall_IsNeitherTimedOutNorFailed_AndTheRunStaysRunning(bool failsInstead)
    {
        var (rig, runId, asked) = await WaitingForThePlanAsync(failsInstead);
        using var host = new CancellationTokenSource();
        var job = rig.RunJobAsync(rig.ReviewJobs.Single(), host.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await host.CancelAsync();

        await FluentActions.Awaiting(() => job.WaitAsync(TimeSpan.FromSeconds(10))).Should().ThrowAsync<OperationCanceledException>();
        rig.StatusOf(runId).Should().Be(1, "the next delivery continues it");
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("the position plan failed").And.NotContain("did not finish within");
    }

    /// <summary>A review whose facade call never answers: it ends only when its token is cancelled.</summary>
    private static async Task<(ContractReviewRig Rig, Guid RunId, TaskCompletionSource Asked)> WaitingForThePlanAsync(bool failsInstead)
    {
        var rig = new ContractReviewRig();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (AgreementPositionPlanRequest _, CancellationToken token) =>
            {
                asked.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException) when (failsInstead)
                {
                    throw new AgreementAiException(AgreementAiException.CompletionFailed, "agreement-position-plan", "the call failed (test)");
                }

                throw new InvalidOperationException("unreachable");
            });
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        return (rig, runId, asked);
    }

    [Fact]
    public async Task Job_WhoseRunIsNotAContractReview_IsPoisoned_AndChangesNothing()
    {
        var rig = new ContractReviewRig();
        var plain = rig.Dataverse.SeedPlainRun();

        var outcome = await rig.RunJobAsync(JobFor(plain));

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NotAReviewRun);
        rig.Dataverse.ConditionalUpdates.Should().BeEmpty();
        rig.Dataverse.UnconditionalUpdates.Should().BeEmpty();
        rig.StatusOf(plain).Should().Be(1);
    }

    [Fact]
    public async Task Job_ForAnUnknownRun_IsPoisoned()
    {
        var rig = new ContractReviewRig();

        var outcome = await rig.RunJobAsync(JobFor(Guid.NewGuid()));

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NotAReviewRun);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"runId\":\"not-a-guid\"}")]
    [InlineData("{\"runId\":\"00000000-0000-0000-0000-000000000000\",\"operation\":\"review-segment\",\"dispatchAttempt\":1}")]
    [InlineData("{\"runId\":\"0a0a0a0a-0020-4020-8020-000000000009\",\"operation\":\"library-grid\",\"dispatchAttempt\":1}")]
    [InlineData("{\"runId\":\"0a0a0a0a-0020-4020-8020-000000000009\",\"operation\":\"anything-else\",\"dispatchAttempt\":1}")]
    [InlineData("{\"runId\":\"0a0a0a0a-0020-4020-8020-000000000009\",\"operation\":\"review-segment\",\"dispatchAttempt\":0}")]
    public async Task Job_WithAnInvalidPayload_IsPoisoned_BeforeAnyRunIsRead(string? payload)
    {
        var rig = new ContractReviewRig();
        var job = new JobContract { JobType = ContractReviewJob.JobType, Payload = payload is null ? null : JsonDocument.Parse(payload) };

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.InvalidPayload);
        rig.Dataverse.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task Job_KillSwitchOff_MakesNoModelCall_AndEndsTheRunFailedClosed()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        rig.Engine.Options.Enabled = false;

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed, "no retry loop");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Job_WithTheSwitchOff_AndNoRunStoreOnTheStamp_IsASuccess_AndWithItOn_IsARetry()
    {
        var off = new ContractEngineRig(enabled: false, withRunStore: false);
        var on = new ContractEngineRig(enabled: true, withRunStore: false);
        var job = JobFor(Guid.NewGuid());

        (await off.ReviewJob.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        var retry = await on.ReviewJob.ProcessAsync(job, CancellationToken.None);
        retry.Status.Should().Be(JobStatus.Failed);
        retry.ErrorMessage.Should().Be(ContractEngineCodes.RunStoreUnavailable);
    }

    [Fact]
    public async Task Job_ThroughTheProductionRegistration_ReadsTheKillSwitchPerDelivery_AndEndsTheRunUnavailable()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var services = ContractEngineRegistrationTests.ProductionServices(new Dictionary<string, string?> { ["ContractAgents:EngineOperations:Enabled"] = "false" });
        services.AddLogging();
        services.AddSingleton(rig.Store); // the run records exist where the AI services are
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        // The handler's own dependencies resolve from the production registration (options, provider, clock, logger).
        var handler = ActivatorUtilities.CreateInstance<ContractReviewJobHandler>(scope.ServiceProvider);
        var outcome = await handler.ProcessAsync(JobFor(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.Row(RunTable, runId)!.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        rig.Dataverse.Row(RunTable, runId)!.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task Job_AStoreFault_IsRetried_AndTheRetryFinishesTheReview()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        FailTheFirstRunWrite(rig);

        var first = await rig.RunJobAsync(job);

        first.Status.Should().Be(JobStatus.Failed);
        rig.StatusOf(runId).Should().Be(1, "still Running: a retry can cure it");
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("Dataverse unavailable", "an exception message is never logged");

        var second = await rig.RunJobAsync(job);

        second.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2);
    }

    [Fact]
    public async Task Job_AStoreFault_OnTheFinalDelivery_EndsTheRunFailed_WithAClosedCode_BeforeTheMessageIsDeadLettered()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        var job = rig.ReviewJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        job.IsFinalDelivery.Should().BeTrue();
        FailTheFirstRunWrite(rig);

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Failed, "the processor dead-letters a failed final delivery");
        rig.StatusOf(runId).Should().Be(3, "the run must not wait out the stale rule behind a dead-lettered message");
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(ToolErrorCodes.DependencyUnavailable);
    }

    [Fact]
    public async Task Job_TheFirstDeliveryFault_DoesNotEndTheRun()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        await rig.CompleteAsync(runId);
        FailTheFirstRunWrite(rig);

        await rig.RunJobAsync(rig.ReviewJobs.Single());

        rig.StatusOf(runId).Should().Be(1);
    }

    [Fact]
    public void Job_TypeIsTheContractReviewOne_NotIntakesAndNotTheEngineTimeout()
    {
        var rig = new ContractEngineRig();

        rig.ReviewJob.JobType.Should().Be("ContractReview").And.Be(ContractReviewJob.JobType);
        rig.ReviewJob.JobType.Should().NotBe(rig.Timeout.JobType).And.NotBe(IntakeEngineJobTypes.Timeout).And.NotBe(IntakeEngineJobTypes.Completed);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The handler never sends (the behavioural twin of ContractReviewJobNeverSendsGuardTests)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Job_NeverSendsSubmitsOrSchedulesAnything_OnAnyPath()
    {
        // The paths: a good run; a failed plan; a cancelled run; an ended run; a switch off; a poisoned payload; a fault.
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, goodRun) = await rig.StartAsync("msa", "customer", Guid.NewGuid());
        rig.StageClauses(goodRun);
        await rig.CompleteAsync(goodRun);
        var (_, failedRun) = await rig.StartAsync("nda", "mutual", Guid.NewGuid());
        await rig.CompleteAsync(failedRun); // no clauses: the plan step ends the run failed
        var (_, cancelledRun) = await rig.StartAsync("svc", "provider", Guid.NewGuid());
        rig.StageClauses(cancelledRun);
        await rig.CompleteAsync(cancelledRun);
        rig.Dataverse.ChangeBehindTheBack(RunTable, cancelledRun, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
        var (_, faultRun) = await rig.StartAsync("lic", "licensee", Guid.NewGuid());
        rig.StageClauses(faultRun);
        await rig.CompleteAsync(faultRun);
        var jobs = rig.ReviewJobs.ToList();
        jobs.Should().HaveCount(4, "one job per run");
        var sentBefore = rig.Jobs.Invocations.Count;
        var queued = rig.Engine.Bed.Requests.Count + rig.Engine.Bed.Timeouts.Count + rig.Engine.Bed.Continuations.Count;

        // A store fault first (the hook fires once, on the first conditional run write), then every other path.
        FailTheFirstRunWrite(rig);
        (await rig.RunJobAsync(jobs[3])).Status.Should().Be(JobStatus.Failed);
        foreach (var job in jobs)
        {
            (await rig.RunJobAsync(job)).Status.Should().Be(JobStatus.Completed);
        }

        (await rig.RunJobAsync(jobs[0])).Status.Should().Be(JobStatus.Completed); // redelivered
        rig.Engine.Options.Enabled = false;
        (await rig.RunJobAsync(jobs[0])).Status.Should().Be(JobStatus.Completed);
        (await rig.RunJobAsync(new JobContract { JobType = ContractReviewJob.JobType })).Status.Should().Be(JobStatus.Poisoned);

        rig.Jobs.Invocations.Count.Should().Be(sentBefore, "the handler made no call to the submission service on any path");
        (rig.Engine.Bed.Requests.Count + rig.Engine.Bed.Timeouts.Count + rig.Engine.Bed.Continuations.Count).Should().Be(queued);
        rig.Jobs.Verify(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Jobs.Verify(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Jobs.Verify(j => j.SubmitCommunicationJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    private static JobContract JobFor(Guid runId) => new()
    {
        JobType = ContractReviewJob.JobType,
        SubjectId = runId.ToString("D"),
        IdempotencyKey = ContractReviewJob.IdempotencyKey(runId),
        Payload = JsonDocument.Parse($"{{\"runId\":\"{runId:D}\",\"operation\":\"review-segment\",\"dispatchAttempt\":1}}"),
    };

    /// <summary>The first conditional run write (the continuation's touch) throws, once: a store fault that a retry cures.</summary>
    private static void FailTheFirstRunWrite(ContractReviewRig rig)
    {
        var thrown = false;
        rig.Dataverse.BeforeConditionalUpdate = (entity, _) =>
        {
            if (entity == RunTable && !thrown)
            {
                thrown = true;
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }
        };
    }

    private static AgreementPositionPlan Plan(AgreementPositionPlanRequest request) => new()
    {
        Plan = new AgreementEditPlan
        {
            PlanJson = "{}",
            StandardName = AgreementPositionPlanRequest.StandardName,
            StandardVersion = request.ProfileVersion,
            TopicIds = [],
            EditCount = 0,
            RefusedEdits = [],
            UnplaceableFindings = [],
        },
        PositionOutcomes = request.Positions
            .Select(p => new AgreementPositionOutcome(p.TopicId, request.PartySide, AgreementPositionOutcomeCodes.Meets))
            .ToList(),
    };
}
