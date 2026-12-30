using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 tasks 021a and 021c-5: the Front Door submit's store interactions that the submit route's contract tests
/// cannot reach (<c>ExternalIntakeClassificationEndpointsContractTests</c> covers the route: its gates, 202, the same and a different set).
/// Here the REAL <see cref="FrontDoorIntake"/> and <see cref="IntakeRunStore"/> run over <see cref="IntakeRunTestBed"/>'s in-memory
/// Dataverse, with faults placed between the request columns, the run create, the send, the marker and the hold.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>): each test pins a write-order rule of the door.</remarks>
public sealed class FrontDoorIntakeTests
{
    private static readonly Guid Requester = Guid.Parse("021c5000-0000-4000-8000-00000000c0a1");
    private static readonly Guid First = Guid.Parse("021c5000-0000-4000-8000-0000000000d1");
    private static readonly Guid Second = Guid.Parse("021c5000-0000-4000-8000-0000000000d2");
    private static readonly Guid Other = Guid.Parse("021c5000-0000-4000-8000-0000000000d3");
    private const string SecretNote = "REQUESTER-NOTE-TEXT this one is the signed copy";

    private static FrontDoorIntake Door(IntakeRunTestBed bed) =>
        new(bed.Store, bed.Jobs.Object, bed.CreateClassifier(), bed.Time, bed.Logs.CreateLogger<FrontDoorIntake>());

    private static Guid RunId => IntakeRunStore.RunIdFor(IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey);

    private static CallerPrincipal Caller => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Requester,
        SystemUserId = null,
        Email = "staff@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    /// <summary>A request as the create route leaves it (no intake stage, no channel) and three uploads of the requester, oldest first.</summary>
    private static IntakeRunTestBed Bed()
    {
        var bed = new IntakeRunTestBed(intakeStage: null);
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request.Attributes.Remove(IntakeRunStore.RequestChannel);
        bed.Dataverse.Seed(request);
        var minute = 0;
        foreach (var documentId in new[] { First, Second, Other })
        {
            bed.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, documentId)
            {
                ["statecode"] = new OptionSetValue(0),
                ["createdon"] = new DateTime(2026, 12, 2, 9, minute++, 0, DateTimeKind.Utc),
                [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
                [IntakeRunStore.DocumentCreatedByContact] = new EntityReference("contact", Requester),
            });
        }

        return bed;
    }

    private static Task<bool?> AllListedMayBeUsed(Guid _, CancellationToken __) => Task.FromResult<bool?>(true);

    private static Task<FrontDoorSubmitResult> Submit(
        IntakeRunTestBed bed, Guid[] subjects, FrontDoorSubjectAssertion[]? assertions = null, CancellationToken ct = default,
        Func<Guid, CancellationToken, Task<bool?>>? mayUseListed = null) =>
        Door(bed).SubmitAsync(IntakeRunTestBed.RequestId, Caller, subjects, assertions ?? [], "trace-1", mayUseListed ?? AllListedMayBeUsed, ct);

    private static void SendFails(IntakeRunTestBed bed, Action? before = null) =>
        bed.Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback(() => before?.Invoke())
            .ThrowsAsync(new InvalidOperationException("SYNTHETIC-QUEUE-FAULT-TEXT"));

    private static void SendSucceeds(IntakeRunTestBed bed) =>
        bed.Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, CancellationToken _) => bed.Enqueued.Add(job))
            .Returns(Task.CompletedTask);

    [Fact]
    public async Task Submit_TwoTickedDocuments_OpensTheRequest_CreatesTheCurrentRun_AndSendsItOnce()
    {
        var bed = Bed();

        var result = await Submit(bed, [Second, First]);

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        var run = bed.Run(RunId);
        run.Status.Should().Be((int)ProcessingJobStatus.Pending, "the orchestrator, not the door, starts the run");
        run.State.SubjectDocumentIds.Should().Equal([Second, First], "the subjects, in tick order");
        run.State.ContentDocumentIds.Should().Equal([Second, First, Other], "the ticked documents, then the requester's other upload, listed only");
        run.State.Markers.Should().Contain(FrontDoorIntake.EnqueuedMarker, FrontDoorIntake.EnqueueKey(IntakeRunTestBed.RequestId));

        var request = (await bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!;
        request.IntakeStage.Should().Be(IntakeRequestStages.Submitted, "the intake columns are written at Submit");
        request.Channel.Should().Be(IntakeChannels.FrontDoor);
        request.CurrentRunId.Should().Be(RunId, "the run is the request's current run from its create on");
        bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId).GetAttributeValue<bool?>(IntakeStatusNotifier.RequestSendEmailUpdates)
            .Should().Be(IntakeChannels.DefaultSendEmailUpdates(IntakeChannels.FrontDoor));

        var job = bed.Enqueued.Should().ContainSingle().Subject;
        job.JobType.Should().Be(IntakeRunJobHandler.JobTypeName);
        job.IdempotencyKey.Should().Be(FrontDoorIntake.EnqueueKey(IntakeRunTestBed.RequestId));
    }

    [Fact]
    public async Task Submit_TheSameSetAgainInAnotherOrder_ReturnsTheSameRun_AndSendsNothingMore()
    {
        var bed = Bed();
        await Submit(bed, [First, Second]);

        var again = await Submit(bed, [Second, First]);

        again.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        bed.Enqueued.Should().ContainSingle("the run is sent once per request");
        bed.Run(RunId).State.SubjectDocumentIds.Should().Equal([First, Second], "the first submit's order stands");
    }

    [Fact]
    public async Task Submit_ADifferentSetOnceARunExists_IsAlreadySubmitted_AndChangesNothing()
    {
        var bed = Bed();
        await Submit(bed, [First]);
        var writes = bed.Dataverse.Writes.Count;

        var other = await Submit(bed, [First, Second]);

        other.Outcome.Should().Be(FrontDoorSubmitOutcome.AlreadySubmitted);
        bed.Dataverse.Writes.Should().HaveCount(writes, "nothing is written for a refused set");
        bed.Enqueued.Should().ContainSingle();
        bed.Run(RunId).State.SubjectDocumentIds.Should().Equal(First);
    }

    [Fact]
    public async Task Submit_ARequestAlreadyInThePipelineOnAnotherChannel_IsAlreadySubmitted_AndCreatesNoRun()
    {
        var bed = Bed();
        var request = bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.Submitted);
        request[IntakeRunStore.RequestChannel] = new OptionSetValue(IntakeChannels.Console);
        bed.Dataverse.Seed(request);

        var result = await Submit(bed, [First]);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.AlreadySubmitted);
        (await bed.Store.ReadRunAsync(RunId, CancellationToken.None)).Should().BeNull();
        bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_ARunWhoseMarkerWasLostAfterTheSend_IsSentOnceMoreAndMarked()
    {
        // A crash between the send and the marker leaves a Pending run with no marker: the same submit again sends it once more (one
        // harmless extra job; the run's claim makes it idempotent) and writes the marker, so a third submit sends nothing.
        var bed = Bed();
        await bed.Store.CreateRunAsync(IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey, [First], IntakeRunTestBed.CorrelationId, null,
            CancellationToken.None, new IntakeRunSeed([First]));

        await Submit(bed, [First]);
        await Submit(bed, [First]);

        bed.Enqueued.Should().ContainSingle().Which.SubjectId.Should().Be(RunId.ToString("D"));
        bed.Run(RunId).State.Markers.Should().ContainKey(FrontDoorIntake.EnqueuedMarker);
        (await bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!.CurrentRunId.Should().Be(RunId);
    }

    [Fact]
    public async Task Submit_TheSendFails_HoldsTheRunForTheAdminReDrive_AndIsAccepted()
    {
        var bed = Bed();
        SendFails(bed);

        var result = await Submit(bed, [First]);

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId), "the run is accounted for: an administrator re-drives it");
        var run = bed.Run(RunId);
        run.Status.Should().Be((int)ProcessingJobStatus.Pending, "held, never Failed");
        run.State.Held!.Code.Should().Be(IntakeRunCodes.EnqueueFailed);
        run.State.Claim.Should().BeNull("the hold releases the claim it took");
        run.State.Markers.Should().NotContainKey(FrontDoorIntake.EnqueuedMarker);
        bed.Logs.AllText().Should().Contain(IntakeRunCodes.EnqueueFailed).And.NotContain("SYNTHETIC-QUEUE-FAULT-TEXT", "logs carry ids and codes only");

        // A repeated submit does not send it behind the administrator's back; the run re-drive (task 023) accepts it.
        SendSucceeds(bed);
        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
        bed.Enqueued.Should().BeEmpty();
        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true))
            .Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
    }

    [Fact]
    public async Task Submit_TheSendFailsAfterADeliveryClaimedTheRun_DoesNotHoldIt()
    {
        // The send threw, but the message had arrived: a delivery already claimed the run. Holding it would stop a live run.
        var bed = Bed();
        var delivery = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        SendFails(bed, () => bed.Store.TryClaimAsync(bed.Run(RunId), delivery, CancellationToken.None).GetAwaiter().GetResult());

        var result = await Submit(bed, [First]);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
        var run = bed.Run(RunId);
        run.State.Held.Should().BeNull();
        run.State.Claim!.Owner.Should().Be(delivery, "the delivery's claim is untouched");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().BeNull();
    }

    [Fact]
    public async Task Submit_TheSendFailsAndTheHoldsClaimIsRefusedOnTheRowVersionAlone_ReReadsOnceAndHoldsTheRun()
    {
        // The hold's claim is refused because another writer bumped the row (a concurrent submit whose own hold write failed and whose
        // release succeeded), not because a delivery took the run: nobody claimed it, and it was never sent. Answering "accounted for"
        // without holding it would leave a Pending, unsent, unheld run the admin re-drive cannot take. The hold re-reads once and retries.
        var bed = Bed();
        var reads = 0;
        SendFails(bed, () => bed.Dataverse.RunReadGate = () =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
                var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
                state.Markers["concurrent-writer"] = "concurrent-writer";
                row[IntakeRunStore.RunState] = state.Serialize();
                bed.Dataverse.Seed(row);
            }

            return Task.CompletedTask;
        });

        var result = await Submit(bed, [First]);

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        var run = bed.Run(RunId);
        run.State.Held!.Code.Should().Be(IntakeRunCodes.EnqueueFailed, "the refusal was a version conflict, so the hold was retried on the fresh row");
        run.State.Claim.Should().BeNull("the hold releases the claim it took");
        bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_TheSendAndEveryRunWriteFail_IsUnavailable_AndTheNextSubmitSendsTheRun()
    {
        // 021a review: the hold could not even take its claim, so nothing accounts for the run. The submit must not answer 202 for it:
        // the requester's retry (the same set) is what sends it.
        var bed = Bed();
        SendFails(bed);
        bed.Dataverse.RunWriteHook = (_, _) => new TimeoutException("synthetic Dataverse timeout");

        var result = await Submit(bed, [First]);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        bed.RunStatus(RunId).Should().Be((int)ProcessingJobStatus.Pending, "created, never Failed");
        bed.Run(RunId).State.Held.Should().BeNull("the hold write failed");
        bed.Run(RunId).State.Claim.Should().BeNull("the hold never took a claim");
        bed.Logs.AllText().Should().Contain(IntakeRunCodes.EnqueueFailed).And.NotContain("SYNTHETIC-QUEUE-FAULT-TEXT");

        bed.Dataverse.RunWriteHook = null;
        SendSucceeds(bed);
        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
        bed.Enqueued.Should().ContainSingle("not held and not marked: the retry sends it, nothing is lost");
    }

    [Fact]
    public async Task Submit_OnlyTheHoldWriteFails_ReleasesTheHoldsClaim_IsUnavailable_AndTheNextSubmitSendsTheRun()
    {
        // 021a review finding 1: the hold took the claim, then its fenced write failed. A claim left behind would make every later
        // submit treat the run as under way (nothing sent) and the re-drive answer NOT_HELD until the lease ran out.
        var bed = Bed();
        SendFails(bed);
        bed.Dataverse.RunWriteHook = (state, _) => state.Held is not null ? new TimeoutException("synthetic Dataverse timeout") : null;

        var result = await Submit(bed, [First]);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        var run = bed.Run(RunId);
        run.State.Held.Should().BeNull("the hold write failed");
        run.State.Claim.Should().BeNull("the hold released the claim it took");

        bed.Dataverse.RunWriteHook = null;
        SendSucceeds(bed);
        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
        bed.Enqueued.Should().ContainSingle("the released run awaits its first send, so the retry sends it");
    }

    [Fact]
    public async Task Submit_TheRunCreateLandsButTheCallerTimesOut_HoldsTheRun_MakesItCurrent_AndIsAccepted()
    {
        // 021a review finding 2: Dataverse committed the create, then the caller's token ran out. Without the hold the run would sit
        // Pending, never sent and not re-drivable (the re-drive takes held runs only).
        var bed = Bed();
        using var caller = new CancellationTokenSource();
        bed.Dataverse.Mock
            .Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == IntakeRunStore.RunEntity), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                bed.Dataverse.Seed(entity);
                caller.Cancel();
                throw new OperationCanceledException(caller.Token);
            });

        var result = await Submit(bed, [First], ct: caller.Token);

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        bed.Run(RunId).State.Held!.Code.Should().Be(IntakeRunCodes.EnqueueFailed);
        bed.Run(RunId).State.Claim.Should().BeNull();
        bed.Enqueued.Should().BeEmpty();
        (await bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!.CurrentRunId.Should().Be(RunId);
        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true))
            .Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
    }

    [Fact]
    public async Task Submit_AConcurrentSubmitWithOtherDocumentsCreatedTheRunAndThisOneTimesOut_IsUnavailable_AndLeavesThatRunAlone()
    {
        // #4546: the run at the id holds the other submit's documents. Accepted would drop this submit's documents without a word.
        var bed = Bed();
        using var caller = new CancellationTokenSource();
        bed.Dataverse.Mock
            .Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == IntakeRunStore.RunEntity), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                entity[IntakeRunStore.RunState] = entity.GetAttributeValue<string>(IntakeRunStore.RunState).Replace($"{First:D}", $"{Second:D}");
                bed.Dataverse.Seed(entity);
                caller.Cancel();
                throw new OperationCanceledException(caller.Token);
            });

        var result = await Submit(bed, [First], ct: caller.Token);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        bed.Run(RunId).State.SubjectDocumentIds.Should().Equal(Second);
        bed.Run(RunId).State.Held.Should().BeNull();
        bed.Run(RunId).State.Claim.Should().BeNull();
        bed.Enqueued.Should().BeEmpty();
        (await bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!.CurrentRunId.Should().BeNull();

        // The retry gets the honest answer.
        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.AlreadySubmitted);
    }

    [Fact]
    public async Task Submit_TheRequestCannotBeRead_IsUnavailable_AndWritesNothing()
    {
        var bed = Bed();
        bed.Dataverse.Mock.Setup(s => s.RetrieveAsync(IntakeRunStore.RequestEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("synthetic Dataverse timeout"));

        var result = await Submit(bed, [First]);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        bed.Enqueued.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_NoOwnerResolvesForTheRun_IsOwnerUnresolved_AndCreatesAndSendsNothing()
    {
        var bed = Bed();
        bed.Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution(
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerOutcome.Refused, null, "synthetic_refusal", "test"));

        var result = await Submit(bed, [First]);

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.OwnerUnresolved);
        bed.Enqueued.Should().BeEmpty();
        bed.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.RunEntity);
        bed.RequestStage().Should().Be(IntakeRequestStages.Submitted, "the request stays Submitted with no run");
    }

    // ── Task 021 review ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Submit_TwoInterleavedSubmitsWithDifferentSets_TheLaterCreateIsAlreadySubmitted_AndSendsNothing()
    {
        // Both submits read "no run" before either created it; the second create finds the first's row. Before the fix both answered 202
        // and both sent, the second for a set the run does not hold.
        var bed = Bed();
        FrontDoorSubmitResult? first = null;
        var resolutions = 0;
        bed.Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref resolutions) == 1)
                {
                    // The other submit runs to the end between this submit's checks and its create.
                    first = Submit(bed, [First, Second]).GetAwaiter().GetResult();
                }
            })
            .ReturnsAsync(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(IntakeRunTestBed.RunOwnerTeamId));

        var later = await Submit(bed, [First]);

        first.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        later.Outcome.Should().Be(FrontDoorSubmitOutcome.AlreadySubmitted, "the run holds the other submit's set");
        bed.Enqueued.Should().ContainSingle("only the submit whose set the run holds sends it");
        bed.Run(RunId).State.SubjectDocumentIds.Should().Equal([First, Second]);
    }

    [Fact]
    public async Task Submit_TwoInterleavedSubmitsWithTheSameSet_BothAreAccepted_WithTheOneRun()
    {
        // Must-not-fire control: the same set (in another order) is the same submit, so the later one is accepted for the same run.
        var bed = Bed();
        FrontDoorSubmitResult? first = null;
        var resolutions = 0;
        bed.Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref resolutions) == 1)
                {
                    first = Submit(bed, [Second, First]).GetAwaiter().GetResult();
                }
            })
            .ReturnsAsync(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(IntakeRunTestBed.RunOwnerTeamId));

        var later = await Submit(bed, [First, Second]);

        first.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        later.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        bed.Enqueued.Should().ContainSingle("the run was marked sent by the first; the second sends nothing more");
    }

    [Fact]
    public async Task Submit_TheHoldWriteAndItsReleaseBothFail_TheClaimBlocksUntilTheLease_ThenTheNextSubmitSendsTheRun()
    {
        // A double fault: the send fails, the hold's fenced write fails, and the release of the hold's claim fails too. The claim is left
        // behind; within its lease a repeated submit must not send (a live delivery could hold it), after the lease it must.
        var bed = Bed();
        SendFails(bed);
        bed.Dataverse.RunWriteHook = (state, _) => state.Held is not null || state.Claim is null
            ? new TimeoutException("synthetic Dataverse timeout")
            : null;

        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        bed.Run(RunId).State.Claim.Should().NotBeNull("the release failed: the hold's claim is still there");

        bed.Dataverse.RunWriteHook = null;
        SendSucceeds(bed);
        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
        bed.Enqueued.Should().BeEmpty("within the lease the claim may be a live delivery's");

        bed.Time.Advance(IntakeRunStore.ClaimLease);
        (await Submit(bed, [First])).Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
        bed.Enqueued.Should().ContainSingle("a claim older than the lease is no one's: the run still awaits its first send");
        bed.Run(RunId).State.Markers.Should().ContainKey(FrontDoorIntake.EnqueuedMarker);
    }

    [Fact]
    public async Task Submit_MakingTheNewRunCurrentFaults_StillSendsTheRun_AndDoesNotHoldIt()
    {
        // The post-create current-run write is best effort: the Receive stage makes the run current anyway. Before the fix the fault
        // reached the outer catch and the run was held for an administrator although nothing stopped its send.
        var bed = Bed();
        bed.Dataverse.Mock
            .Setup(s => s.UpdateIfRowVersionMatchesAsync(IntakeRunStore.RequestEntity, It.IsAny<Guid>(), It.IsAny<string>(),
                It.Is<Dictionary<string, object>>(f => f.ContainsKey(IntakeRunStore.RequestCurrentRun)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("synthetic Dataverse timeout"));

        var result = await Submit(bed, [First]);

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        bed.Enqueued.Should().ContainSingle("the run is sent");
        var run = bed.Run(RunId);
        run.State.Held.Should().BeNull("a run whose send went is not held");
        run.State.Markers.Should().ContainKey(FrontDoorIntake.EnqueuedMarker);
        (await bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!.CurrentRunId
            .Should().BeNull("not current until the Receive stage writes it");
        bed.Logs.AllText().Should().Contain(nameof(TimeoutException)).And.NotContain("synthetic Dataverse timeout", "ids and the exception type only");
    }

    [Fact]
    public async Task Submit_ListsOnlyTheRequestersOwnUploads_NeverAnotherContactsAnOutputOrAPersonStampedDocument()
    {
        // The same request also holds, oldest of all: a document another contact uploaded, a run output (no creator stamp) and a document
        // stamped with a person (systemuser) creator. A contact requester's listing applies the creator rule: none of them is content.
        var bed = Bed();
        var byOtherContact = Guid.Parse("021c5000-0000-4000-8000-0000000000e1");
        var output = Guid.Parse("021c5000-0000-4000-8000-0000000000e2");
        var personStamped = Guid.Parse("021c5000-0000-4000-8000-0000000000e3");
        foreach (var (id, column, creator) in new[]
        {
            (byOtherContact, IntakeRunStore.DocumentCreatedByContact, (EntityReference?)new EntityReference("contact", Guid.Parse("021c5000-0000-4000-8000-00000000c0a2"))),
            (output, (string?)null, (EntityReference?)null),
            (personStamped, IntakeRunStore.DocumentCreatedByPerson, new EntityReference("systemuser", Guid.Parse("021c5000-0000-4000-8000-00000000b0a1"))),
        })
        {
            var row = new Entity(IntakeRunStore.DocumentEntity, id)
            {
                ["statecode"] = new OptionSetValue(0),
                ["createdon"] = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc),
                [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            };
            if (column is not null)
            {
                row[column] = creator;
            }

            bed.Dataverse.Seed(row);
        }

        await Submit(bed, [Second]);

        bed.Run(RunId).State.ContentDocumentIds.Should().Equal([Second, First, Other], "the ticked document, then the requester's own uploads only");
    }

    [Fact]
    public async Task Submit_AListedDocumentTheRequesterMayNotUse_IsNeverContentOrSubject_AndTheOthersStillAre()
    {
        // The requester's third upload (Other) was later restricted: the readable check refuses it, so it is left out of the run; the other
        // listed upload (First) is still listed.
        var bed = Bed();
        var asked = new List<Guid>();

        var result = await Submit(bed, [Second], mayUseListed: (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult<bool?>(id != Other);
        });

        result.Should().Be(FrontDoorSubmitResult.Accepted(RunId));
        var state = bed.Run(RunId).State;
        state.ContentDocumentIds.Should().Equal([Second, First]);
        state.ContentDocumentIds.Should().NotContain(Other);
        state.SubjectDocumentIds.Should().Equal(Second).And.NotContain(Other);
        asked.Should().BeEquivalentTo([First, Other], "only the requester's other uploads are asked about, never the ticked one");
        bed.Logs.AllText().Should().Contain("1 listed documents left out");
    }

    [Fact]
    public async Task Submit_AListedDocumentThatCannotBeChecked_IsUnavailable_AndCreatesNoRun()
    {
        var bed = Bed();
        var attempts = 0;

        var result = await Submit(bed, [Second], mayUseListed: (id, _) =>
        {
            attempts++;
            return Task.FromResult<bool?>(id == Other ? null : true);
        });

        result.Outcome.Should().Be(FrontDoorSubmitOutcome.Unavailable);
        attempts.Should().BeGreaterThan(0);
        (await bed.Store.ReadRunAsync(RunId, CancellationToken.None)).Should().BeNull("no run is created for an undecided listing");
        bed.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.RunEntity);
        bed.Enqueued.Should().BeEmpty();
        (await bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!.CurrentRunId.Should().BeNull();

        // The same submit retried once the check can be decided makes the run.
        (await Submit(bed, [Second])).Outcome.Should().Be(FrontDoorSubmitOutcome.Accepted);
    }

    [Fact]
    public async Task Submit_WithARequesterNote_StoresItBoundedOnTheRun_AndNeverLogsIt()
    {
        var bed = Bed();
        var longNote = SecretNote + new string('x', FrontDoorIntake.MaxAssertionReasonLength - SecretNote.Length);

        await Submit(bed, [First, Second], [new(First, longNote), new(Second, "  "), new(Other, SecretNote)]);

        var reasons = bed.Run(RunId).State.AssertionReasons!;
        reasons.Keys.Should().Equal([First], "a blank note is no note, and a note on an unticked document is not stored");
        reasons[First].Should().Be(longNote[..IntakeRunState.MaxStoredAssertionReasonLength], "the stored note is bounded");
        bed.Logs.AllText().Should().NotContain("REQUESTER-NOTE-TEXT", "a requester's note is data, never logged");
    }
}
