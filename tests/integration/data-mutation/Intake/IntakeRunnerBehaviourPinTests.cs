using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 063c, written before the intake runner's code moves behind the shared core: the
/// behaviours intake relies on that no intake test pinned (intake-pipeline-r1 phase1-close-063-notes section 1). Real handler,
/// store, starter and approval service over <see cref="IntakeRunTestBed"/>'s in-memory Dataverse. Values that live rows hold
/// (ids, marker keys and values, the claim owner's form, the column size) are written out as literals, never taken from the code
/// under test.
/// </summary>
/// <remarks>Maintain-class (ADR-038): environments hold runs written by this code; the move must read and continue them.</remarks>
public sealed class IntakeRunnerBehaviourPinTests
{
    private static readonly Guid OtherRequestId = Guid.Parse("063c0000-0000-4000-8000-0000000000a2");

    // ── 1. Deterministic ids ────────────────────────────────────────────────────────────────────────

    // Independent derivation of every literal below (Python, not this code): b = SHA-256(UTF-8 name)[0:16];
    // b[7] = (b[7] & 0x0F) | 0x50; b[8] = (b[8] & 0x3F) | 0x80; uuid.UUID(bytes_le=b) (the .NET Guid(byte[]) layout).
    // Names: "intake-run|013000000000400080000000000000a1|{passKey}".
    [Theory]
    [InlineData("frontdoor", "570627bf-879e-50c8-8096-f7351c9355c3")]
    [InlineData("console", "e5c03771-4366-508a-9eaa-26c41aee5fff")]
    public async Task CreateRunAsync_FixedRequestAndPassKey_WritesTheRowUnderTheGoldenId(string passKey, string golden)
    {
        var bed = new IntakeRunTestBed();

        var runId = await bed.CreateRunAsync(passKey);

        runId.Should().Be(Guid.Parse(golden));
        bed.Dataverse.Writes.Should().ContainSingle(w => w.Entity == IntakeRunStore.RunEntity).Which.Id.Should().Be(Guid.Parse(golden));
    }

    // DurableRunCoreDomainTests (063b) pins the core's NameGuid and compares intake's to it; these pin intake's own helper, which
    // the move replaces, against literals of its own.
    [Theory]
    [InlineData("intake-run|013000000000400080000000000000a1|email", "047a464c-e8ef-59f6-9ace-99c98df7f356")]
    [InlineData("intake-document|063c000000004000800000000000d001|caf\u00e9-\u540d\u524d.docx", "e5f9d381-024c-542d-aba7-f08925d2b584")]
    public void NameGuid_FixedName_IsTheGoldenId(string name, string golden) =>
        IntakeRunStore.NameGuid(name).Should().Be(Guid.Parse(golden));

    // Names: "intake-request|{tenantId}|{objectId}|{key}" and "intake-document|{requestId:N}|{sourceKey}" (the Console door).
    [Fact]
    public void ConsoleDoorIds_FixedCallerKeyAndSource_AreTheGoldenIds()
    {
        var caller = new IntakeSubmitCaller(ObjectId: "00000000-0000-4000-8000-0000000063c2", TenantId: "00000000-0000-4000-8000-0000000063c1");

        var requestId = IntakeRequestSubmitService.RequestIdFor(caller, "click-063c");

        requestId.Should().Be(Guid.Parse("c28464b7-184a-5243-874c-0f4ebaa357a6"));
        IntakeRequestSubmitService.DocumentIdFor(requestId, "file-063c").Should().Be(Guid.Parse("b63077cd-aa29-5d05-a11a-853dd4bcc49f"));
    }

    // ── 2. Marker keys and values as the row stores them ────────────────────────────────────────────

    /// <summary>The id of the bed's default run ("intake-run|013000000000400080000000000000a1|front-door-submit"), derived as above.</summary>
    private const string DefaultRunId = "cdfbbeab-6428-5f70-b9c4-724b7991816d";

    [Fact]
    public async Task ApprovedRun_ProcessedToCompletion_StoresTheApproveContinuedReturnAndRecordMarkersUnderTheseKeys()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        await bed.Service().ApproveAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None);

        var outcome = await bed.Run.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(bed.RunId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.Run.RunStatus(bed.RunId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.RunId.Should().Be(Guid.Parse(DefaultRunId));
        StoredMarkers(bed.Run, bed.RunId).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["approve"] = "intake-approve:cdfbbeab64285f70b9c4724b7991816d",
            ["approve-continued"] = "intake-return:cdfbbeab64285f70b9c4724b7991816d",
            ["return"] = "intake-return:cdfbbeab64285f70b9c4724b7991816d",
            ["record"] = "intake-record:cdfbbeab64285f70b9c4724b7991816d",
        });
    }

    [Fact]
    public async Task TriagedRun_StoresTheTriageMarkerUnderThisKeyAndValue()
    {
        var bed = new IntakeRunTestBed(confidence: 0.50);
        var runId = await bed.CreateRunAsync();

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        runId.Should().Be(Guid.Parse(DefaultRunId));
        StoredMarkers(bed, runId).Should().Contain("triage", "intake-triage:cdfbbeab64285f70b9c4724b7991816d");
    }

    // The doors' own pass values, through a real submit: live rows hold them, and they decide whether a run is sent again.
    [Fact]
    public async Task FrontDoorSubmit_StoresTheRunTheMarkerAndTheSendKeyUnderTheseLiterals()
    {
        var requester = Guid.Parse("063c0000-0000-4000-8000-0000000000e1");
        var document = Guid.Parse("063c0000-0000-4000-8000-0000000000d2");
        var bed = new IntakeRunTestBed(intakeStage: null);
        bed.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, document)
        {
            ["statecode"] = new OptionSetValue(0),
            ["createdon"] = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            [IntakeRunStore.DocumentCreatedByContact] = new EntityReference("contact", requester),
        });
        var caller = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = requester,
            SystemUserId = null,
            Email = "staff@customer.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
        };
        var door = new FrontDoorIntake(bed.Store, bed.Jobs.Object, bed.CreateClassifier(), bed.Time, bed.Logs.CreateLogger<FrontDoorIntake>());

        var result = await door.SubmitAsync(
            IntakeRunTestBed.RequestId, caller, [document], [], "trace-1", (_, _) => Task.FromResult<bool?>(true), CancellationToken.None);

        var runId = Guid.Parse("570627bf-879e-50c8-8096-f7351c9355c3"); // passKey "frontdoor", derived in section 1
        const string key = "intake-run:013000000000400080000000000000a1:frontdoor";
        result.Should().Be(FrontDoorSubmitResult.Accepted(runId));
        StoredMarkers(bed, runId).Should().BeEquivalentTo(new Dictionary<string, string> { ["frontdoor-enqueued"] = key });
        bed.Enqueued.Should().ContainSingle().Which.IdempotencyKey.Should().Be(key);
    }

    // Names: "intake-request|{tenantId}|{objectId}|{key}" of the submit world's caller and key; "intake-run|{requestId:N}|console".
    [Fact]
    public async Task ConsoleSubmit_StoresTheRunTheMarkerAndTheSendKeyUnderTheseLiterals()
    {
        var world = new IntakeSubmitTestWorld();

        var result = await world.Submit();

        var runId = Guid.Parse("bf685310-9848-5432-ac43-dc72d149ed9c");
        const string key = "intake-run:eb865eef7b5650c8bfbe1f8900984fff:console";
        result.Outcome.Should().Be(IntakeSubmitOutcome.Accepted);
        result.RunId.Should().Be(runId);
        StoredMarkers(world.Bed, runId).Should().BeEquivalentTo(new Dictionary<string, string> { ["console-enqueued"] = key });
        world.Bed.Enqueued.Where(j => j.JobType == IntakeRunJobHandler.JobTypeName).Should().ContainSingle().Which.IdempotencyKey.Should().Be(key);
        IntakeSubmitEndpoints.ConsolePass.EnqueueKey(IntakeRunTestBed.RequestId).Should().Be("intake-run:013000000000400080000000000000a1:console");
    }

    // ── 3. A row that is not this request's intake run; an invalid payload ──────────────────────────

    [Theory]
    [InlineData(ProcessingJobType.DocumentSave, ProcessingJobStatus.Pending, false)] // an Office row
    [InlineData(ProcessingJobType.DocumentSave, ProcessingJobStatus.Completed, false)] // identity is checked before "terminal"
    [InlineData(ProcessingJobType.IntakeRun, ProcessingJobStatus.Pending, true)] // another request's intake run
    public async Task ProcessAsync_RowIsNotThisRequestsIntakeRun_IsPoisonedAndWritesNothing(
        ProcessingJobType jobType, ProcessingJobStatus status, bool jobNamesAnotherRequest)
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        SetColumns(bed, runId,
            (IntakeRunStore.RunJobType, new OptionSetValue((int)jobType)),
            (IntakeRunStore.RunStatus, new OptionSetValue((int)status)));
        var job = jobNamesAnotherRequest
            ? IntakeRunJobHandler.CreateJob(OtherRequestId, runId, IntakeRunTestBed.CorrelationId)
            : IntakeRunTestBed.Job(runId);
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_OtherRowWhoseStateColumnIsNotAnIntakeState_IsRetriedNotPoisonedAndWritesNothing()
    {
        // As the code is: the row is parsed before its job type is checked, so a state column of another shape is a read fault
        // (retried, even on the final delivery, until the queue dead-letters it), not the Poisoned answer of the identity check.
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        SetColumns(bed, runId,
            (IntakeRunStore.RunJobType, new OptionSetValue((int)ProcessingJobType.DocumentSave)),
            (IntakeRunStore.RunState, "[1,2]"));
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(
            IntakeRunTestBed.Job(runId, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        bed.Dataverse.Writes.Count.Should().Be(writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("\"not an object\"")]
    [InlineData("""{"requestId":"01300000-0000-4000-8000-0000000000a1","runId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"runId":"063c0000-0000-4000-8000-0000000000b1"}""")]
    [InlineData("""{"requestId":"not-a-guid","runId":"063c0000-0000-4000-8000-0000000000b1"}""")]
    public async Task ProcessAsync_InvalidPayload_IsPoisonedAndWritesNothing(string? payload)
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var job = IntakeRunTestBed.Job(runId);
        job.Payload = payload is null ? null : JsonDocument.Parse(payload);
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        bed.Dataverse.Writes.Count.Should().Be(writes);
    }

    // ── 4. The hold write faults on the final delivery ──────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_FinalDeliveryAndTheHoldWriteFaults_IsStillPoisoned()
    {
        var bed = new IntakeRunTestBed();
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("synthetic AI fault"));
        var runId = await bed.CreateRunAsync();
        var holdWritesRefused = 0;
        bed.Dataverse.RunWriteHook = (_, fields) =>
        {
            if (fields.TryGetValue(IntakeRunStore.RunErrorCode, out var code) && code is string)
            {
                holdWritesRefused++;
                return new TimeoutException("synthetic hold-write fault");
            }

            return null;
        };

        var outcome = await bed.CreateHandler().ProcessAsync(
            IntakeRunTestBed.Job(runId, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        holdWritesRefused.Should().Be(1);
        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be("intake.retries_exhausted");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
        var run = bed.Run(runId);
        run.State.Held.Should().BeNull("the hold did not land");
        run.State.Claim.Should().BeNull("the delivery still releases its claim");
    }

    // ── 5. A row at the run's id that is not this request's intake run ──────────────────────────────

    [Theory]
    [InlineData(true)] // the row is another request's
    [InlineData(false)] // the row is another job type
    public async Task TryCreateRunAsync_RowAtTheRunIdIsNotThisRequestsIntakeRun_ThrowsAndLeavesTheRowAsItWas(bool otherRequest)
    {
        var (bed, runId) = await ForeignRowAtTheRunIdAsync(otherRequest);
        var before = RowValues(bed, runId);
        var writes = bed.Dataverse.Writes.Count;

        var tryCreate = () => bed.Store.TryCreateRunAsync(IntakeRunTestBed.RequestId, "frontdoor", [IntakeRunTestBed.DocumentId],
            IntakeRunTestBed.CorrelationId, initiatedBy: null, CancellationToken.None);
        var create = () => bed.CreateRunAsync("frontdoor");

        await tryCreate.Should().ThrowAsync<InvalidOperationException>().WithMessage("*is not this request's intake run*");
        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("*is not this request's intake run*");
        RowValues(bed, runId).Should().Equal(before);
        bed.Dataverse.Writes.Count.Should().Be(writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResubmitAsync_ExistingRunIsNotThisRequestsIntakeRun_IsUnavailableAndWritesAndSendsNothing(bool otherRequest)
    {
        var (bed, runId) = await ForeignRowAtTheRunIdAsync(otherRequest);
        var writes = bed.Dataverse.Writes.Count;

        var result = await Starter(bed).ResubmitAsync(
            FrontDoorPass, IntakeRunTestBed.RequestId, runId, bed.Run(runId), _ => true, IntakeRunTestBed.CorrelationId, CancellationToken.None);

        result.Outcome.Should().Be(IntakeRunStartOutcome.Unavailable);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.Enqueued.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateAndSendAsync_RowAtTheRunIdIsNotThisRequestsIntakeRun_IsUnavailableAndWritesAndSendsNothing(
        bool otherRequest)
    {
        // #4546: the create refuses the row, and the fault path must not count it as this submit's run.
        var (bed, runId) = await ForeignRowAtTheRunIdAsync(otherRequest);
        var before = RowValues(bed, runId);
        var writes = bed.Dataverse.Writes.Count;

        var result = await Starter(bed).CreateAndSendAsync(
            FrontDoorPass, IntakeRunTestBed.RequestId, [IntakeRunTestBed.DocumentId], new IntakeRunSeed([IntakeRunTestBed.DocumentId]),
            initiatedBy: null, _ => true, IntakeRunTestBed.CorrelationId, CancellationToken.None);

        result.Should().Be(IntakeRunStartResult.Unavailable(runId));
        RowValues(bed, runId).Should().Equal(before);
        bed.Dataverse.Writes.Count.Should().Be(writes, "the request's current run is not changed either");
        bed.Enqueued.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(IntakeRunCodes.ReplyWaitsForOpenReview, 0)]
    public async Task ResubmitAsync_AnotherLiveRunIsCurrent_SendsTheUnsentRun_UnlessItMustBeCurrent(string? holdUnlessCurrent, int sent)
    {
        // Task 040: a reply whose earlier attempt created the run and stopped, while another reply took the request's current run.
        var bed = new IntakeRunTestBed();
        var current = await bed.CreateRunAsync("other");
        (await bed.Store.MakeCurrentRunAsync(IntakeRunTestBed.RequestId, current, CancellationToken.None)).Should().BeTrue();
        var runId = await bed.CreateRunAsync(FrontDoorPass.PassKey);

        var result = await Starter(bed).ResubmitAsync(
            FrontDoorPass, IntakeRunTestBed.RequestId, runId, bed.Run(runId), _ => true, IntakeRunTestBed.CorrelationId, CancellationToken.None, holdUnlessCurrent);

        result.Should().Be(IntakeRunStartResult.Accepted(runId));
        bed.Enqueued.Should().HaveCount(sent);
        (bed.Run(runId).State.Held?.Code).Should().Be(holdUnlessCurrent);
    }

    [Fact]
    public async Task MakeCurrentRunAsync_RefusingEndedRequests_WritesNothingOnAClosedOne()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync("reply");
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.Closed);
        bed.Dataverse.Seed(request);

        var result = await Starter(bed).ResubmitAsync(FrontDoorPass, IntakeRunTestBed.RequestId, runId, bed.Run(runId), _ => true,
            IntakeRunTestBed.CorrelationId, CancellationToken.None, IntakeRunCodes.ReplyWaitsForOpenReview);

        result.Should().Be(IntakeRunStartResult.Accepted(runId));
        bed.Enqueued.Should().BeEmpty();
        bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId).Contains(IntakeRunStore.RequestCurrentRun).Should().BeFalse();
    }

    // ── 6. The state column's size ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WriteRunAsync_StateOfExactly20000CharactersIsWrittenAndOneMoreThrowsAndWritesNothing()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var owner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        (await bed.Store.TryClaimAsync(bed.Run(runId), owner, CancellationToken.None)).Should().NotBeNull();

        Task Pad(int length, Dictionary<string, object>? fields = null) =>
            bed.Store.WriteRunAsync(runId, owner, s => s.Markers["pad"] = new string('x', length), fields, release: false, CancellationToken.None);

        await Pad(0);
        var room = 20_000 - RawState(bed, runId).Length;
        await Pad(room);
        var full = RawState(bed, runId);
        var writes = bed.Dataverse.Writes.Count;

        var over = () => Pad(room + 1, new Dictionary<string, object> { [IntakeRunStore.RunErrorCode] = "synthetic.code" });

        full.Length.Should().Be(20_000);
        await over.Should().ThrowAsync<InvalidOperationException>().WithMessage("*20001 characters*");
        RawState(bed, runId).Should().Be(full, "nothing is cut to fit");
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).Contains(IntakeRunStore.RunErrorCode).Should().BeFalse();
    }

    [Fact]
    public async Task CreateRunAsync_StateOver20000Characters_ThrowsAndCreatesNoRow()
    {
        var bed = new IntakeRunTestBed();
        var content = Enumerable.Range(1, 600).Select(i => Guid.Parse($"063c0000-0000-4000-8000-{i:D12}")).ToArray();

        var create = () => bed.CreateRunAsync("frontdoor", content);

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("*the column holds 20000*");
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    // ── 7. A heartbeat fault other than claim loss ──────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_OneHeartbeatFaultsDuringALongStep_TheStepIsNotCancelledAndTheNextBeatLands()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var beat = IntakeRunStore.ClaimHeartbeat(bed.Options.CurrentValue.ClaimHeartbeatSeconds);
        var inAi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<AgreementClassifyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementClassifyRequest _, CancellationToken token) =>
            {
                token.Register(() => cancelled.TrySetResult());
                inAi.TrySetResult();
                return answer.Task.WaitAsync(token);
            });

        var delivery = Task.Run(() => bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None));
        await inAi.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.Dataverse.RunWriteHook = (_, fields) =>
        {
            if (fields.Count != 1)
            {
                return null; // not a heartbeat (a heartbeat writes the state column alone)
            }

            if (faulted.TrySetResult())
            {
                return new TimeoutException("synthetic heartbeat fault");
            }

            landed.TrySetResult();
            return null;
        };
        bed.Time.Advance(beat);
        await faulted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        bed.Time.Advance(beat);
        var first = await Task.WhenAny(landed.Task, cancelled.Task).WaitAsync(TimeSpan.FromSeconds(30));

        first.Should().BeSameAs(landed.Task, "the fault is swallowed: the step keeps running and the next beat refreshes the claim");
        cancelled.Task.IsCompleted.Should().BeFalse();
        answer.SetResult(IntakeRunTestBed.Classified());
        (await delivery.WaitAsync(TimeSpan.FromSeconds(30))).Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    // ── 8. A deleted run row ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(JobContract.MaxDeliveryCount)]
    public async Task ProcessAsync_RunRowDoesNotExist_IsASuccessWithNoWrite(int deliveryCount)
    {
        var bed = new IntakeRunTestBed();
        var deleted = Guid.Parse("063c0000-0000-4000-8000-0000000000b8");

        var outcome = await bed.CreateHandler().ProcessAsync(
            IntakeRunTestBed.Job(deleted, deliveryCount: deliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.Dataverse.Writes.Should().BeEmpty();
        bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_RunRowDeletedBetweenTheReadAndTheClaim_IsASuccessWithNoWrite()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row.RowVersion = "1"; // older than the stored version: the conditional claim is refused
        var reads = 0;
        bed.Dataverse.Mock
            .Setup(s => s.RetrieveAsync(IntakeRunStore.RunEntity, runId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++reads == 1
                ? Task.FromResult(row)
                : Task.FromException<Entity>(new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969 }, "does not exist")));
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        reads.Should().Be(2);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.ClassifyCalls.Should().Be(0);
    }

    // ── 9. The claim owner's form and the job-id prefix ─────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_TheClaimStoredDuringADelivery_IsTheJobIdADotAndANonceThatChangesPerDelivery()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var jobId = Guid.Parse("063c0000-0000-4000-8000-0000000000c9");
        var owners = new List<string>();
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => owners.Add(JsonNode.Parse(RawState(bed, runId))!["claim"]!["owner"]!.GetValue<string>()))
            .ThrowsAsync(new TimeoutException("synthetic AI fault"));

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 1), CancellationToken.None);
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 2), CancellationToken.None);

        owners.Should().HaveCount(2).And.OnlyHaveUniqueItems()
            .And.OnlyContain(o => Regex.IsMatch(o, "^063c00000000400080000000000000c9\\.[0-9a-f]{32}$"));
    }

    [Theory]
    [InlineData(true, 1, JobStatus.Completed)] // same job-id prefix, another nonce: taken after one minute
    [InlineData(false, 1, JobStatus.Failed)] // another job's claim of the same age is live
    [InlineData(false, 14, JobStatus.Failed)]
    [InlineData(false, 15, JobStatus.Completed)] // and is taken after the fifteen-minute lease
    public async Task ProcessAsync_StoredClaim_IsTakenOverByItsJobIdPrefix(bool sameJob, int ageMinutes, JobStatus expected)
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var jobId = Guid.Parse("063c0000-0000-4000-8000-0000000000c9");
        var holder = sameJob ? "063c00000000400080000000000000c9" : "063c00000000400080000000000000ca";
        var state = JsonNode.Parse(RawState(bed, runId))!.AsObject();
        state["claim"] = new JsonObject
        {
            ["owner"] = $"{holder}.00000000000000000000000000000001",
            ["at"] = bed.Time.GetUtcNow(),
        };
        SetColumns(bed, runId, (IntakeRunStore.RunState, state.ToJsonString()));
        bed.Time.Advance(TimeSpan.FromMinutes(ageMinutes));

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId), CancellationToken.None);

        outcome.Status.Should().Be(expected);
        bed.ClassifyCalls.Should().Be(expected == JobStatus.Completed ? 1 : 0);
    }

    // ── Arrangement ─────────────────────────────────────────────────────────────────────────────────

    private static readonly IntakeRunPass FrontDoorPass = new("Front Door", "frontdoor", "frontdoor-enqueued");

    private static IntakeRunStarter Starter(IntakeRunTestBed bed) =>
        new(bed.Store, bed.Jobs.Object, bed.Time, bed.Logs.CreateLogger<IntakeRunStarter>());

    /// <summary>A row at the id this request's Front Door pass would use, which is another request's or another job type.</summary>
    private static async Task<(IntakeRunTestBed Bed, Guid RunId)> ForeignRowAtTheRunIdAsync(bool otherRequest)
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync("frontdoor");
        SetColumns(bed, runId, otherRequest
            ? (IntakeRunStore.RunRequest, new EntityReference(IntakeRunStore.RequestEntity, OtherRequestId))
            : (IntakeRunStore.RunJobType, new OptionSetValue((int)ProcessingJobType.DocumentSave)));
        return (bed, runId);
    }

    private static void SetColumns(IntakeRunTestBed bed, Guid runId, params (string Column, object Value)[] columns)
    {
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        foreach (var (column, value) in columns)
        {
            row[column] = value;
        }

        bed.Dataverse.Seed(row);
    }

    private static Dictionary<string, object> RowValues(IntakeRunTestBed bed, Guid runId) =>
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).Attributes.ToDictionary(a => a.Key, a => a.Value);

    private static string RawState(IntakeRunTestBed bed, Guid runId) =>
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>("sprk_stagestatus");

    private static Dictionary<string, string> StoredMarkers(IntakeRunTestBed bed, Guid runId) =>
        JsonNode.Parse(RawState(bed, runId))!["markers"]!.AsObject().ToDictionary(m => m.Key, m => m.Value!.GetValue<string>());
}
