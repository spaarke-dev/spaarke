using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The completion of a general contract review (specialist-legal-agents-contracts-r2 task 020, FR-02, FR-09, FR-13): on the engine's
/// <c>review-segment</c> completion the completion handler sends the review's one follow-up job, and that job's handler reads <c>clauses.json</c>,
/// reloads the profile the run started with, builds the position plan, records one outcome per position in force and ends the run
/// (<see cref="ContractReviewRig.CompleteAndRunAsync"/> runs both, as the queue does; the job's own contract is in <c>ContractReviewJobTests</c>).
/// The real handlers, store, profile chain and staging run over in-memory boundaries
/// (<see cref="ContractReviewRig"/>); only the model-facing <see cref="IAgreementAi"/> is doubled. The segmentation is a small hand-written
/// synthetic <c>clauses.json</c> (the accelerator's <c>segment_clauses.py</c> is not run by this suite).
/// </summary>
public sealed class ContractReviewCompletionTests
{
    private const string RunTable = ContractRunDataverse.RunTable;
    private const string NodeTable = ContractRunDataverse.NodeRunTable;

    // ---------------------------------------------------------------------------------------------------------------------------
    // The outcomes: one per position in force, per type
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("nda", "mutual", "nda", 2)]
    [InlineData("nda", "disclosing", "nda", 1)]
    [InlineData("msa", "customer", "msa", 3)]
    [InlineData("msa", "supplier", "msa", 1)]
    [InlineData("svc", "provider", "services", 1)]
    [InlineData("lic", "licensee", "licensing", 1)]
    [InlineData("dpa", "processor", "dpa", 1)]
    public async Task Completion_RecordsExactlyOneOutcomePerPositionInForce_AndEndsTheRunCompleted(string practice, string side, string type, int expected)
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var inForce = await rig.PositionsInForceAsync(practice, side);
        inForce.Should().HaveCount(expected, "the synthetic firm profile writes this many positions for the practice and side");
        var (start, runId) = await rig.StartAsync(practice, side);
        rig.StageClauses(runId);

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2, "Completed");
        var view = await rig.ReadAsync(runId);
        view!.State.Should().Be(ContractReviewState.Completed);
        view.ContractType.Should().Be(type);
        view.Side.Should().Be(side);
        view.ReviewId.Should().Be(start.ReviewId);
        view.RouteCode.Should().Be(start.RouteCode, "the route code is on the finished review too");
        view.Outcomes.Should().HaveCount(inForce.Count, "one outcome for every position in force, none missing, none extra");
        view.Outcomes.Select(o => o.TopicId).Should().BeEquivalentTo(inForce.Select(p => p.TopicId));
        view.Outcomes.Select(o => o.Outcome).Should().OnlyContain(o => o == AgreementPositionOutcomeCodes.Meets || o == AgreementPositionOutcomeCodes.DeviatesEdited);
        view.FailureCode.Should().BeNull();
    }

    /// <summary>
    /// F4: the same completion over a REAL segmentation. Each fixture under <c>tests/fixtures/intake/agreement-contract-review/</c> is the output of the
    /// accelerator's <c>core/engines/segment_clauses.py --anchor-text</c> run on that practice's own synthetic golden contract (the clean copy of
    /// <c>practices/{type}/evals/corpus</c>; fictional parties, no tracked changes), unedited. The model-facing facade is still doubled; what the
    /// fixture adds is the true shape of <c>clauses.json</c> (anchor text, section keys, numbering) flowing through the staging read and the plan call.
    /// </summary>
    [Theory]
    [InlineData("nda", "mutual", "nda-01-bluefin-harbor-mutual")]
    [InlineData("msa", "customer", "msa-01-clean")]
    [InlineData("svc", "provider", "svc-01-clean")]
    [InlineData("lic", "licensee", "lic-01-clean")]
    [InlineData("dpa", "processor", "dpa-01-clean")]
    public async Task Completion_OnTheAcceleratorsSyntheticContract_RecordsAnOutcomeForEveryPositionInForce(string practice, string side, string fixture)
    {
        var segmentation = File.ReadAllText(Path.Combine(
            AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-contract-review", fixture + ".segmentation.json"));
        using var parsed = JsonDocument.Parse(segmentation);
        var sections = parsed.RootElement.GetProperty("sections").GetArrayLength();
        sections.Should().BeGreaterThan(10, "a whole contract, not a stub");
        var rig = new ContractReviewRig();
        AgreementPositionPlanRequest? seen = null;
        rig.FacadeAnswersEveryPosition();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Callback((AgreementPositionPlanRequest r, CancellationToken _) => seen = r)
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) => Task.FromResult(Plan(r)));
        var inForce = await rig.PositionsInForceAsync(practice, side);
        inForce.Should().NotBeEmpty();
        var (_, runId) = await rig.StartAsync(practice, side);
        rig.StageClauses(runId, segmentation);

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        var view = await rig.ReadAsync(runId);
        view!.State.Should().Be(ContractReviewState.Completed, view.FailureCode);
        view.Outcomes.Should().HaveCount(inForce.Count, "an outcome for every position in force, none missing, none extra");
        view.Outcomes.Select(o => o.TopicId).Should().BeEquivalentTo(inForce.Select(p => p.TopicId));
        seen.Should().NotBeNull();
        using var passed = JsonDocument.Parse(seen!.SegmentationJson);
        passed.RootElement.GetProperty("sections").GetArrayLength().Should().Be(sections, "the plan is built over the whole staged segmentation");
        seen.Positions.Select(p => p.TopicId).Should().Equal(inForce.Select(p => p.TopicId));
    }

    [Fact]
    public async Task Completion_AsksTheFacadeOnce_WithThePositionsTheRunStartedWith_TheStagedSegmentation_AndTheProfilesTier()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        AgreementPositionPlanRequest? seen = null;
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Callback((AgreementPositionPlanRequest r, CancellationToken _) => seen = r)
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) => Task.FromResult(Plan(r)));
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        var resolution = await rig.Profiles.Resolver.ResolveAsync(AgentProfileTestData.TenantPrincipal(AgentProfileTestData.CallerAOid), null, CancellationToken.None);

        await rig.CompleteAndRunAsync(runId);

        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        seen.Should().NotBeNull();
        seen!.ContractType.Should().Be("msa");
        seen.PartySide.Should().Be("customer");
        seen.ProfileVersion.Should().Be(resolution.Profile!.VersionHash, "the version the run recorded at start");
        seen.ModelTier.Should().Be(AiModelTier.Reasoning, "the profile's default tier, never a model name");
        seen.SubjectId.Should().Be(runId);
        seen.SegmentationJson.Should().Contain("This agreement lasts two years.");
        seen.Positions.Select(p => p.TopicId).Should().Equal("msa.term", "msa.liability", "msa.indemnity");
        seen.Positions.Should().OnlyContain(p => p.Side == "customer", "a review never measures a position written for the other side");
    }

    [Fact]
    public async Task Completion_NeverDispatchesAnotherEngineOperation_OrSchedulesAnything()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        var dispatches = rig.Dispatches;
        var timeouts = rig.Engine.Bed.Timeouts.Count;
        var engineRows = rig.DispatchRows;

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2);
        rig.Dispatches.Should().Be(dispatches, "the position plan is the whole of a review: no second engine operation");
        rig.Engine.Bed.Timeouts.Should().HaveCount(timeouts, "nothing new is scheduled");
        rig.DispatchRows.Should().Be(engineRows, "the follow-up marker is not a dispatch");
        rig.Engine.Bed.Continuations.Should().BeEmpty();
        rig.ReviewJobs.Should().ContainSingle("the one follow-up job of the run, and nothing else is sent through the sender");
        rig.Jobs.Verify(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Jobs.Verify(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Completion_RepeatedDelivery_IsIdempotent_NoSecondModelCall_NoSecondOutcomeSet()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);
        var rows = rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n).ToList();
        var first = await rig.ReadAsync(runId);
        var again = await rig.CompleteAndRunAsync(runId);
        var third = await rig.CompleteAndRunAsync(runId);

        again.Status.Should().Be(JobStatus.Completed);
        third.Status.Should().Be(JobStatus.Completed);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n).Should().Equal(rows);
        var final = await rig.ReadAsync(runId);
        final!.State.Should().Be(ContractReviewState.Completed);
        final.Outcomes.Should().BeEquivalentTo(first!.Outcomes);
        rig.Dispatches.Should().Be(1);
        rig.ReviewJobs.Should().ContainSingle("a redelivery after the end sends no second job");
        rig.MarkerRows.Should().Be(1);
    }

    [Fact]
    public async Task Completion_WhenARedeliveryFollowsAStoreFaultInTheMiddle_FinishesTheReview_WithoutDuplicatingOutcomes()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        (await rig.CompleteAsync(runId)).Status.Should().Be(JobStatus.Completed, "the completion only records the end and sends the job");
        var job = rig.ReviewJobs.Should().ContainSingle().Subject;
        // Writing the second outcome row fails: the job delivery is retried (never silently lost, never a half review).
        var created = 0;
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && ++created == 2;

        var failed = await rig.RunJobAsync(job);

        failed.Status.Should().Be(JobStatus.Failed, "a store fault is retried by the queue, not swallowed");
        rig.StatusOf(runId).Should().Be(1, "the run is still Running: it is neither Completed nor Failed on a fault that a retry can cure");
        rig.Dataverse.FailCreateWhen = null;

        var retried = await rig.RunJobAsync(job);

        retried.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2);
        var view = await rig.ReadAsync(runId);
        view!.Outcomes.Select(o => o.TopicId).Should().OnlyHaveUniqueItems().And.HaveCount(3);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // K2: a cancel between the dispatch and the completion
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Completion_ForARunCancelledAfterTheDispatch_StaysCancelled_NoModelCall_NoOutcomes_K2()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed, "the delivery is consumed: there is nothing to retry");
        rig.StatusOf(runId).Should().Be(4, "a completion never moves a cancelled run back to Running or on to Completed");
        rig.ReviewJobs.Should().BeEmpty("a cancelled run gets no follow-up job");
        rig.MarkerRows.Should().Be(0);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal));
        (await rig.ReadAsync(runId))!.State.Should().Be(ContractReviewState.Cancelled);
    }

    [Fact]
    public async Task Completion_WhoseRunIsCancelledWhileThePlanIsBeingBuilt_LeavesItCancelled_K2()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) =>
            {
                // The cancel lands during the (slow) model call: after the completion's own touch, before its closing write.
                rig.Dataverse.ChangeBehindTheBack(RunTable, r.SubjectId!.Value, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
                return Task.FromResult(Plan(r));
            });
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(4, "the closing write is conditional on the run still reading Running");
        rig.Dataverse.NodeRows(runId).Should().NotContain(
            r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal),
            "the outcome rows are conditional on the run still reading Running too: a cancel that landed during the model call leaves none");
        (await rig.ReadAsync(runId))!.State.Should().Be(ContractReviewState.Cancelled);
    }

    [Fact]
    public async Task Completion_ThatLosesTheRaceAtTheVeryLastWrite_DoesNotRevertTheCancel_K2()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        var conditional = 0;
        rig.Dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            // The continuation touches the run (1), then ends it (2): the cancel lands between the two, inside the very window of the write.
            if (entity == RunTable && ++conditional == 2)
            {
                rig.Dataverse.ChangeBehindTheBack(RunTable, id, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
            }
        };

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(4);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Failures end the run with a closed code
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Completion_WhenTheEngineReportsFailure_EndsTheRunFailed_AndNeverCallsTheModel()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();

        await rig.CompleteAndRunAsync(runId, engineOutcome: "failed");

        rig.StatusOf(runId).Should().Be(3);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Completion_WithNoClausesFile_EndsTheRunFailed_WithAClosedCode()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(NodeErrorCodes.InternalError);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Completion_WhenTheStartersProfileChangedMeanwhile_FailsTheReview_NeverMeasuresAgainstAnotherVersion()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        // A new version of the firm layer is activated between the start and the completion: same layer, different positions.
        var changed = ContractReviewRig.FirmBody();
        changed = changed with
        {
            Positions = [.. changed.Positions.Select(p => p.TopicId == "msa.term" ? p with { Text = "Initial term of ten years." } : p)],
        };
        rig.Profiles.Data.Replace(rig.Firm!.Value.VersionId, e => e["sprk_layerjson"] = JsonSerializer.Serialize(changed));

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Completion_WhenTheStartersProfileIsGone_FailsTheReview_Unavailable()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);
        rig.Profiles.Data.Remove(rig.Firm!.Value.ProfileId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Completion_WhenTheFacadeCompletionFails_EndsTheRunDependencyUnavailable_AndRecordsNoOutcomes()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementPositionPlan, "model call failed (test)"));
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(ToolErrorCodes.DependencyUnavailable);
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Completion_WhenTheAiSwitchIsOff_EndsTheRunUnavailable()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FeatureDisabledException("ai.agreement.disabled", "agreement review is disabled (test)"));
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task Completion_WhenTheFacadeRefusesItsOwnOutput_EndsTheRunFailed_InternalError_AfterOneMoreAsk()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AgreementAiException(AgreementAiException.OutputInvalid, ConsumerTypes.AgreementPositionPlan, "refused (test)"));
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed, "refused twice: the run ends, the delivery is not retried");
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(NodeErrorCodes.InternalError);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(AgreementAiException.OutputInvalid)]
    [InlineData(AgreementAiException.PlanInvalid)]
    public async Task Completion_WhenTheFirstAnswerIsRefused_AsksOnceMore_AndStoresTheSecondAnswer(string refusal)
    {
        var rig = new ContractReviewRig();
        var asked = new List<AgreementPositionPlanRequest>();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) =>
            {
                asked.Add(r);
                return asked.Count == 1
                    ? Task.FromException<AgreementPositionPlan>(new AgreementAiException(refusal, ConsumerTypes.AgreementPositionPlan, "refused (test)"))
                    : Task.FromResult(Plan(r));
            });
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(2);
        asked.Should().HaveCount(2);
        asked[1].Should().BeSameAs(asked[0], "the same document, positions and model tier are asked about again");
        rig.Dataverse.NodeRows(runId).Count(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal))
            .Should().Be(asked[0].Positions.Count);
    }

    [Fact]
    public async Task Completion_WhenTheStoreFaultsBeforeTheSecondAsk_IsRetried_AndTheRetryFinishesTheReview()
    {
        var rig = new ContractReviewRig();
        var asks = 0;
        var fault = false;
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) =>
            {
                fault = ++asks == 1;
                return fault
                    ? Task.FromException<AgreementPositionPlan>(new AgreementAiException(AgreementAiException.OutputInvalid, ConsumerTypes.AgreementPositionPlan, "refused (test)"))
                    : Task.FromResult(Plan(r));
            });
        rig.Dataverse.BeforeConditionalUpdate = (entity, _) =>
        {
            if (entity == RunTable && fault)
            {
                fault = false;
                throw new TimeoutException("the store is busy (test)");
            }
        };
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        var first = await rig.CompleteAndRunAsync(runId);

        first.Status.Should().Be(JobStatus.Failed, "a store fault is the delivery's to retry, never a refused plan");
        rig.StatusOf(runId).Should().Be(1);

        (await rig.RunJobAsync(rig.ReviewJobs.Single())).Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2);
        asks.Should().Be(2);
    }

    [Fact]
    public async Task Completion_WhenTheModelCallFails_IsNotAskedAgain()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementPositionPlan, "failed (test)"));
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(3);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Completion_WhenTheRunIsCancelledBeforeTheSecondAsk_IsNotAskedAgain_AndTheCancelStays()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) =>
            {
                rig.Dataverse.ChangeBehindTheBack(RunTable, r.SubjectId!.Value, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
                return Task.FromException<AgreementPositionPlan>(new AgreementAiException(AgreementAiException.OutputInvalid, ConsumerTypes.AgreementPositionPlan, "refused (test)"));
            });
        var (_, runId) = await rig.StartAsync();
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(4);
        rig.Ai.Verify(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Completion_WhenTheFacadeAnswersFewerOutcomesThanPositions_FailsTheRun_NeverStoresAPartialReview()
    {
        var rig = new ContractReviewRig();
        rig.Ai.Setup(a => a.BuildPositionPlanAsync(It.IsAny<AgreementPositionPlanRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementPositionPlanRequest r, CancellationToken _) => Task.FromResult(Plan(r, take: 1)));
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(3);
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Completion_WhenATopicIdIsTooLongToStoreAsARowName_EndsTheRunFailed_NotRetriedForever()
    {
        var rig = new ContractReviewRig(addProfile: false);
        var body = ContractReviewRig.FirmBody();
        rig.Profiles.AddFirm(body: body with
        {
            Positions = [.. body.Positions, new AgentPosition { TopicId = "msa." + new string('a', 250), Side = "customer", Text = "A position.", Source = "firm" }],
        });
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);

        var outcome = await rig.CompleteAndRunAsync(runId);

        outcome.Status.Should().Be(JobStatus.Completed, "a retry would hit the same bound: the delivery is consumed");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(NodeErrorCodes.InternalError);
        rig.Dataverse.NodeRows(runId).Should().NotContain(r => r.GetAttributeValue<string>("sprk_name").StartsWith("position:", StringComparison.Ordinal), "no partial review");
    }

    [Fact]
    public async Task Completion_OfAnEngineRunThatIsNotAReview_IsLeftAsItWas()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var runId = rig.Engine.NewRun();
        await rig.Engine.Dispatch.DispatchAsync(rig.Engine.Request(runId, ContractEngineOperations.ReviewSegment, 1), CancellationToken.None);
        rig.StageClauses(runId);

        await rig.CompleteAndRunAsync(runId);

        rig.StatusOf(runId).Should().Be(1, "a run that names no review type and side is not a general review: its completion stays task 014's");
        rig.ReviewJobs.Should().BeEmpty("only a general review has a follow-up job");
        rig.Ai.VerifyNoOtherCalls();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    private static AgreementPositionPlan Plan(AgreementPositionPlanRequest request, int? take = null) => new()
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
            .Take(take ?? int.MaxValue)
            .Select(p => new AgreementPositionOutcome(p.TopicId, request.PartySide, AgreementPositionOutcomeCodes.Meets))
            .ToList(),
    };
}
