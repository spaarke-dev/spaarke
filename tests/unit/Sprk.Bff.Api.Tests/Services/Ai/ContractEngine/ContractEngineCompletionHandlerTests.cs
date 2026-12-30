using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Seam.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// <see cref="ContractEngineCompletionHandler"/> and <see cref="ContractEngineTimeoutJobHandler"/> (specialist-legal-agents-contracts-r2 task 014
/// part B): the outcome mapping, the duplicate no-op, the untrusted-completion refusals, the kill switch and the hard timeout.
/// </summary>
public sealed class ContractEngineCompletionHandlerTests
{
    private const string Run = ContractRunDataverse.RunTable;
    private const string Node = ContractRunDataverse.NodeRunTable;

    // ---------------------------------------------------------------------------------------------------------------------------
    // Outcome mapping
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Completed_ClosesTheDispatchRowCompleted_AndLeavesTheRunRunning(string operation)
    {
        var (rig, runId) = await Dispatched(operation);

        var outcome = await Handle(rig, runId, operation, "completed");

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Dataverse.NodeRows(runId).Should().ContainSingle().Which;
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(2);
        row.Contains("sprk_errormessage").Should().BeFalse();
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1, "no continuation yet: the run is not ended by a good completion");
    }

    [Theory]
    [InlineData("input_invalid", ToolErrorCodes.InvalidContent)]
    [InlineData("contract_error", NodeErrorCodes.InternalError)]
    [InlineData("plan_does_not_fit", NodeErrorCodes.InternalError)]
    public async Task ANonCompletedOutcome_ClosesTheRowFailedWithTheOutcomeAsItsCode_AndEndsTheRunFailed(string engineOutcome, string runCode)
    {
        var (rig, runId) = await Dispatched("markup");

        var outcome = await Handle(rig, runId, "markup", engineOutcome);

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Dataverse.NodeRows(runId).Single();
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(engineOutcome);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(runCode);
    }

    [Fact]
    public async Task AFailureToEndTheRun_AfterTheRowWasClosed_IsRetried()
    {
        var (rig, runId) = await Dispatched("markup");
        rig.Dataverse.BeforeConditionalUpdate = (entity, _) =>
        {
            if (entity == Run)
            {
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }
        };

        var outcome = await Handle(rig, runId, "markup", "contract_error");

        outcome.Status.Should().Be(JobStatus.Failed, "a retry is better than a run left waiting");
        rig.Bed.Run.Logs.AllText().Should().NotContain("Dataverse unavailable", "an exception message is never logged");
    }

    [Fact]
    public async Task ADuplicateCompletion_IsANoOp_AndANonCompletedOneAfterACompletedOneChangesNothing()
    {
        var (rig, runId) = await Dispatched("library-grid");
        await Handle(rig, runId, "library-grid", "completed");
        var writes = rig.Dataverse.ConditionalUpdates.Count;

        var again = await Handle(rig, runId, "library-grid", "completed");
        var late = await Handle(rig, runId, "library-grid", "contract_error");

        again.Status.Should().Be(JobStatus.Completed);
        late.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes, "nothing is written again");
        rig.Dataverse.StatusOf(Node, rig.Dataverse.NodeRows(runId).Single().Id).Should().Be(2);
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1);
    }

    [Theory]
    [InlineData("input_invalid", ToolErrorCodes.InvalidContent)]
    [InlineData("contract_error", NodeErrorCodes.InternalError)]
    public async Task ExportPlaybook_ANonCompletedOutcome_ClosesTheRowFailed_EndsTheRunFailed_AndSendsNoFollowUp(string engineOutcome, string runCode)
    {
        var (rig, runId) = await Dispatched("export-playbook");

        var outcome = await Handle(rig, runId, "export-playbook", engineOutcome);

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Dataverse.NodeRows(runId).Single();
        row.GetAttributeValue<string>("sprk_name").Should().Be("engine:export-playbook@1");
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(engineOutcome);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(runCode);
    }

    [Fact]
    public async Task ExportPlaybook_ADuplicateOrLateCompletion_ChangesNothing()
    {
        var (rig, runId) = await Dispatched("export-playbook");
        await Handle(rig, runId, "export-playbook", "completed");
        var writes = rig.Dataverse.ConditionalUpdates.Count;

        (await Handle(rig, runId, "export-playbook", "completed")).Status.Should().Be(JobStatus.Completed);
        (await Handle(rig, runId, "export-playbook", "contract_error")).Status.Should().Be(JobStatus.Completed);

        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes, "nothing is written again");
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1);
    }

    [Fact]
    public async Task ACompletionOfAnotherAttempt_FindsNoDispatchRow_AndIsPoisoned()
    {
        var (rig, runId) = await Dispatched("markup"); // attempt 1

        var outcome = await Handle(rig, runId, "markup", "completed", attempt: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NoDispatchRecorded);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1, "the row of attempt 1 is untouched");
    }

    [Fact]
    public async Task WhenTheRunHasEndedMeanwhile_TheCompletionIsANoOp_AndTheRowIsNeverCompleted()
    {
        var (rig, runId) = await Dispatched("markup");
        rig.Dataverse.ChangeBehindTheBack(Run, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(3) });

        var outcome = await Handle(rig, runId, "markup", "completed");

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "marked Failed, never Completed");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Untrusted completions
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    [InlineData("review-segment")]
    public async Task ACompletionNamingAnIntakeProcessingJobId_IsPoisoned_AndChangesNothing(string operation)
    {
        var rig = new ContractEngineRig();
        var intakeRunId = Guid.NewGuid();
        rig.Dataverse.Seed(new Entity("sprk_processingjob", intakeRunId) { ["sprk_status"] = new OptionSetValue(1) });
        // even a dispatch row with the right name must not be reachable through an id that is not a contract review run
        rig.Dataverse.SeedEngineRow(intakeRunId, EngineNodeRunName.Build(operation, 1));
        var before = rig.Dataverse.ConditionalUpdates.Count;

        var outcome = await Handle(rig, intakeRunId, operation, "completed");

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NotAReviewRun);
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(before);
        rig.Dataverse.UnconditionalUpdates.Should().BeEmpty();
        rig.Dataverse.StatusOf("sprk_processingjob", intakeRunId).Should().Be(1);
        rig.Dataverse.NodeRows(intakeRunId).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnknownRunId_IsPoisoned_WithTheSwitchOnOrOff(bool enabled)
    {
        var rig = new ContractEngineRig(enabled: enabled);

        var outcome = await Handle(rig, Guid.NewGuid(), "review-segment", "completed");

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NotAReviewRun);
    }

    [Fact]
    public async Task APlainRunWithNoReviewRef_IsNotAContractReviewRun()
    {
        var rig = new ContractEngineRig();
        var plain = rig.Dataverse.SeedPlainRun();
        rig.Dataverse.SeedEngineRow(plain, EngineNodeRunName.Build("markup", 1));

        var outcome = await Handle(rig, plain, "markup", "completed");

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Dataverse.NodeRows(plain).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1);
    }

    [Theory]
    [InlineData("segment")]
    [InlineData("redline")]
    [InlineData("doc-checks")]
    public async Task ANonContractOperation_IsPoisoned_BeforeAnyRunIsRead(string operation)
    {
        var (rig, runId) = await Dispatched("markup");
        var queries = rig.Dataverse.Queries.Count;

        var outcome = await Handle(rig, runId, operation, "completed");

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NotAContractOperation);
        rig.Dataverse.Queries.Count.Should().Be(queries);
    }

    [Fact]
    public async Task ASameNamedRowOnAnotherRun_IsNeverTheOneEnded()
    {
        var (rig, runId) = await Dispatched("markup");
        var otherRun = rig.NewRun();
        var otherRow = rig.Dataverse.SeedEngineRow(otherRun, EngineNodeRunName.Build("markup", 1));

        await Handle(rig, runId, "markup", "completed");

        rig.Dataverse.StatusOf(Node, otherRow).Should().Be(1);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The kill switch
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_TheOutputsAreNotUsed_TheRowIsClosedFailed_TheRunIsEndedUnavailable_AndTheMessageIsCompleted()
    {
        var (rig, runId) = await Dispatched("library-grid");
        rig.Options.Enabled = false;

        var outcome = await Handle(rig, runId, "library-grid", "completed");

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Dataverse.NodeRows(runId).Single();
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(ContractEngineCodes.Disabled);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task SwitchOff_ARedeliveredCompletion_ChangesNothingMore()
    {
        var (rig, runId) = await Dispatched("markup");
        rig.Options.Enabled = false;
        await Handle(rig, runId, "markup", "completed");
        var writes = rig.Dataverse.ConditionalUpdates.Count;

        var again = await Handle(rig, runId, "markup", "completed");

        again.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes);
    }

    [Fact]
    public async Task SwitchOff_AForeignRunIsStillPoisoned_NeverEnded()
    {
        var rig = new ContractEngineRig(enabled: false);
        var plain = rig.Dataverse.SeedPlainRun();

        var outcome = await Handle(rig, plain, "markup", "completed");

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Dataverse.StatusOf(Run, plain).Should().Be(1);
    }

    [Fact]
    public async Task WithNoRunRecordsOnTheStamp_SwitchOff_IsASuccess_AndSwitchOn_IsARetry()
    {
        var off = new ContractEngineRig(enabled: false, withRunStore: false);
        var on = new ContractEngineRig(enabled: true, withRunStore: false);

        (await Handle(off, Guid.NewGuid(), "markup", "completed")).Status.Should().Be(JobStatus.Completed);
        var retry = await Handle(on, Guid.NewGuid(), "markup", "completed");
        retry.Status.Should().Be(JobStatus.Failed);
        retry.ErrorMessage.Should().Be(ContractEngineCodes.RunStoreUnavailable);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The hard timeout
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Timeout_ARunningDispatch_IsClosedFailed_AndTheRunIsEndedTimedOut()
    {
        var (rig, runId) = await Dispatched("markup");

        var outcome = await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.Single().Job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Dataverse.NodeRows(runId).Single();
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(ContractEngineCodes.Timeout);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.TimedOut);
        PlaybookFailureCategories.FromCode(PlaybookRunReasonCodes.TimedOut).Should().Be(PlaybookFailureCategories.Transient);
    }

    [Fact]
    public async Task Timeout_ACompletedDispatch_IsANoOp()
    {
        var (rig, runId) = await Dispatched("markup");
        await Handle(rig, runId, "markup", "completed");
        var writes = rig.Dataverse.ConditionalUpdates.Count;

        var outcome = await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.Single().Job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(2);
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1);
    }

    [Fact]
    public async Task Timeout_AFiredTimeoutTwice_EndsTheRunOnce_AndALateCompletionThenChangesNothing()
    {
        var (rig, runId) = await Dispatched("library-grid");
        var job = rig.Bed.Timeouts.Single().Job;

        await rig.Timeout.ProcessAsync(job, CancellationToken.None);
        var writes = rig.Dataverse.ConditionalUpdates.Count;
        var second = await rig.Timeout.ProcessAsync(job, CancellationToken.None);
        var late = await Handle(rig, runId, "library-grid", "completed");

        second.Status.Should().Be(JobStatus.Completed);
        late.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
    }

    [Fact]
    public async Task Timeout_IsNotBehindTheKillSwitch_ARunNeverWaitsForever()
    {
        var (rig, runId) = await Dispatched("markup");
        rig.Options.Enabled = false;

        await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.Single().Job, CancellationToken.None);

        rig.Dataverse.StatusOf(Run, runId).Should().Be(3);
    }

    [Fact]
    public async Task Timeout_ForAnIntakeRunId_ChangesNothing()
    {
        var rig = new ContractEngineRig();
        var intakeRunId = Guid.NewGuid();
        rig.Dataverse.Seed(new Entity("sprk_processingjob", intakeRunId) { ["sprk_status"] = new OptionSetValue(1) });

        var outcome = await rig.Timeout.ProcessAsync(Timeout(rig, intakeRunId, "markup", 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.ConditionalUpdates.Should().BeEmpty();
        rig.Dataverse.UnconditionalUpdates.Should().BeEmpty();
        rig.Dataverse.StatusOf("sprk_processingjob", intakeRunId).Should().Be(1);
    }

    [Theory]
    [InlineData("segment")]
    [InlineData("redline")]
    public async Task Timeout_ForANonContractOperation_IsPoisoned(string operation)
    {
        var rig = new ContractEngineRig();

        var outcome = await rig.Timeout.ProcessAsync(Timeout(rig, Guid.NewGuid(), operation, 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.NotAContractOperation);
        rig.Dataverse.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task Timeout_AnInvalidPayload_IsPoisoned()
    {
        var rig = new ContractEngineRig();
        var job = Timeout(rig, Guid.NewGuid(), "markup", 1);
        job.Payload = System.Text.Json.JsonDocument.Parse("{\"runId\":\"not-a-guid\"}");

        var outcome = await rig.Timeout.ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(ContractEngineCodes.InvalidPayload);
    }

    [Fact]
    public void Timeout_HandlerJobType_IsTheContractOne_NotIntakes()
    {
        var rig = new ContractEngineRig();

        rig.Timeout.JobType.Should().Be("ContractEngineTimeout").And.NotBe(IntakeEngineJobTypes.Timeout);
    }

    [Fact]
    public async Task Logs_CarryIdsAndCodesOnly()
    {
        var (rig, runId) = await Dispatched("markup");
        await Handle(rig, runId, "markup", "contract_error");
        await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.Single().Job, CancellationToken.None);

        var logs = rig.Bed.Run.Logs.AllText();

        logs.Should().Contain(runId.ToString("D"));
        logs.Should().NotContain("CONFIDENTIAL").And.NotContain("clause");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // F2 / F3 / K7: parents that are not running, a run left Running by a failed write, the kill switch through production DI, races
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task K7_1_AGoodCompletion_ForAParentThatIsNotRunning_NeverCompletesTheRow_InAnyState(int parentState)
    {
        var (rig, runId) = await Dispatched("markup");
        rig.Dataverse.ChangeBehindTheBack(Run, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(parentState) });

        var outcome = await Handle(rig, runId, "markup", "completed");

        outcome.Status.Should().Be(JobStatus.Completed);
        var row = rig.Dataverse.NodeRows(runId).Single();
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(PlaybookRunRecordStore.ParentNotRunningCode);
        rig.Dataverse.StatusOf(Run, runId).Should().Be(parentState, "the parent run is not touched");
    }

    [Fact]
    public async Task F2_AGoodCompletion_ForAStaleRunningRun_IsParentNotRunning_TheRowIsFailed_AndTheRunIsEndedTimedOut()
    {
        var (rig, runId) = await Dispatched("markup");
        var now = rig.Bed.Run.Time.GetUtcNow().UtcDateTime;
        rig.Dataverse.ChangeBehindTheBack(Run, runId, new Dictionary<string, object> { ["modifiedon"] = now.AddMinutes(-90) });

        var outcome = await Handle(rig, runId, "markup", "completed");

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.TimedOut);
    }

    private static void FailTheFirstRunWrite(ContractEngineRig rig)
    {
        var thrown = false;
        rig.Dataverse.BeforeConditionalUpdate = (entity, _) =>
        {
            if (entity == Run && !thrown)
            {
                thrown = true;
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }
        };
    }

    [Theory]
    [InlineData("input_invalid", ToolErrorCodes.InvalidContent)]
    [InlineData("contract_error", NodeErrorCodes.InternalError)]
    public async Task F3_TheFirstRunUpdateFails_TheMessageIsRedelivered_TheRunEndsFailedWithTheRightCode(string engineOutcome, string runCode)
    {
        var (rig, runId) = await Dispatched("markup");
        FailTheFirstRunWrite(rig);

        var first = await Handle(rig, runId, "markup", engineOutcome);
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1, "the run is still Running after the failed write");
        var second = await Handle(rig, runId, "markup", engineOutcome);

        first.Status.Should().Be(JobStatus.Failed);
        second.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.StatusOf(Node, rig.Dataverse.NodeRows(runId).Single().Id).Should().Be(3);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(runCode);
    }

    [Fact]
    public async Task F3_TheKillSwitchPath_FirstRunUpdateFails_RedeliveryEndsTheRunUnavailable()
    {
        var (rig, runId) = await Dispatched("markup");
        rig.Options.Enabled = false;
        FailTheFirstRunWrite(rig);

        var first = await Handle(rig, runId, "markup", "completed");
        var second = await Handle(rig, runId, "markup", "completed");

        first.Status.Should().Be(JobStatus.Failed);
        second.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.Row(Run, runId)!.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task F3_TheTimeout_FirstRunUpdateFails_ARedeliveryEndsTheRunTimedOut()
    {
        var (rig, runId) = await Dispatched("markup");
        FailTheFirstRunWrite(rig);
        var job = rig.Bed.Timeouts.Single().Job;

        var firstAct = () => rig.Timeout.ProcessAsync(job, CancellationToken.None);
        await firstAct.Should().ThrowAsync<InvalidOperationException>();
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1);
        var second = await rig.Timeout.ProcessAsync(job, CancellationToken.None);

        second.Status.Should().Be(JobStatus.Completed);
        var run = rig.Dataverse.Row(Run, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.TimedOut);
    }

    [Fact]
    public async Task K7_3_TheKillSwitchOff_ThroughTheProductionRegistration_ClosesTheRow_AndEndsTheRunUnavailable()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        (await rig.Dispatch.DispatchAsync(rig.Request(runId, "library-grid"), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);
        var services = ContractEngineRegistrationTests.ProductionServices(new Dictionary<string, string?> { ["ContractAgents:EngineOperations:Enabled"] = "false" });
        services.AddLogging();
        services.AddSingleton(rig.Store); // the run records exist where the AI services are
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ContractEngineCompletionHandler>();
        var dispatch = new IntakeEngineDispatchId(runId, "library-grid", 1);

        var outcome = await handler.HandleAsync(rig.Bed.CompletionJob(runId, "library-grid", 1), new IntakeEngineCompletion(dispatch, "completed", null, 0), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<string>("sprk_errormessage").Should().Be(ContractEngineCodes.Disabled);
        rig.Dataverse.Row(Run, runId)!.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task K7_4_TimeoutThenCompletion_OneTerminalRowWrite_TheRunFailedTimedOut()
    {
        var (rig, runId) = await Dispatched("markup");

        await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.Single().Job, CancellationToken.None);
        var late = await Handle(rig, runId, "markup", "completed");

        late.Status.Should().Be(JobStatus.Completed);
        TerminalRowWrites(rig).Should().Be(1);
        rig.Dataverse.StatusOf(Node, rig.Dataverse.NodeRows(runId).Single().Id).Should().Be(3);
        rig.Dataverse.Row(Run, runId)!.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.TimedOut);
    }

    [Fact]
    public async Task K7_4_CompletionThenTimeout_OneTerminalRowWrite_TheRunStaysRunning()
    {
        var (rig, runId) = await Dispatched("markup");

        await Handle(rig, runId, "markup", "completed");
        await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.Single().Job, CancellationToken.None);

        TerminalRowWrites(rig).Should().Be(1);
        rig.Dataverse.StatusOf(Node, rig.Dataverse.NodeRows(runId).Single().Id).Should().Be(2);
        rig.Dataverse.StatusOf(Run, runId).Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K7_4_TheTwoRaceInsideTheirWrites_ExactlyOneTerminalRowWrite_AndAConsistentRun(bool timeoutStartsFirst)
    {
        var (rig, runId) = await Dispatched("markup");
        var job = rig.Bed.Timeouts.Single().Job;
        var raced = false;
        rig.Dataverse.BeforeConditionalUpdate = (entity, _) =>
        {
            if (entity != Node || raced)
            {
                return;
            }

            raced = true;
            // The other handler runs entirely between this one's read and its write, and wins.
            if (timeoutStartsFirst)
            {
                Handle(rig, runId, "markup", "completed").GetAwaiter().GetResult();
            }
            else
            {
                rig.Timeout.ProcessAsync(job, CancellationToken.None).GetAwaiter().GetResult();
            }
        };

        // the handler that starts first loses; the nested one wins
        var first = timeoutStartsFirst
            ? await rig.Timeout.ProcessAsync(job, CancellationToken.None)
            : await Handle(rig, runId, "markup", "completed");

        first.Status.Should().Be(JobStatus.Completed);
        TerminalRowWrites(rig).Should().Be(1, "exactly one terminal write on the row");
        var rowStatus = rig.Dataverse.StatusOf(Node, rig.Dataverse.NodeRows(runId).Single().Id);
        var run = rig.Dataverse.Row(Run, runId)!;
        if (rowStatus == 3)
        {
            run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "a Failed dispatch row never leaves the run Running");
            run.GetAttributeValue<string>("sprk_errorcode").Should().Be(PlaybookRunReasonCodes.TimedOut);
        }
        else
        {
            rowStatus.Should().Be(2);
            run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1);
        }
    }

    private static int TerminalRowWrites(ContractEngineRig rig) => rig.Dataverse.ConditionalUpdates.Count(u => u.Entity == Node);

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<(ContractEngineRig Rig, Guid RunId)> Dispatched(string operation)
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, operation), CancellationToken.None);
        result.Status.Should().Be(ContractEngineDispatchStatus.Dispatched);
        return (rig, runId);
    }

    private static Task<JobOutcome> Handle(ContractEngineRig rig, Guid runId, string operation, string engineOutcome, int attempt = 1)
    {
        var dispatch = new IntakeEngineDispatchId(runId, operation, attempt);
        var job = rig.Bed.CompletionJob(runId, operation, attempt, engineOutcome);
        return rig.Completion.HandleAsync(job, new IntakeEngineCompletion(dispatch, engineOutcome, null, 0), CancellationToken.None);
    }

    private static JobContract Timeout(ContractEngineRig rig, Guid runId, string operation, int attempt) =>
        IntakeEngineTimeoutJobHandler.CreateJob(new IntakeEngineDispatchId(runId, operation, attempt), "corr-1", rig.Bed.Run.Time.GetUtcNow(), ContractEngineJobTypes.Timeout);
}
