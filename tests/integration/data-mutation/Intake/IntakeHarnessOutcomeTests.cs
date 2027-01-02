using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The two ways a harness that needs no approval ends a run (rules engine task 511), through the REAL orchestrator over
/// <see cref="IntakeRunTestBed"/>: items it could not place end the run in manual triage after Persist, with one Work Item line per document;
/// nothing to return ends it Returned without a release. A repeat never files, tells or raises twice, and results that do not fit together
/// are held before anything is stored.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>).</remarks>
public sealed class IntakeHarnessOutcomeTests
{
    private static readonly Guid SecondDocument = Guid.Parse("01300000-0000-4000-8000-0000000000d7");

    private static IntakeHarnessPersistResult Filed(int candidates, params IntakeUnplacedItem[] unplaced) => new()
    {
        ResultIdsByKind = Enumerable.Range(1, candidates).ToDictionary(n => $"docket-candidate-{n}", _ => Guid.NewGuid()),
        ApprovalRequired = false,
        UnplacedItems = unplaced,
    };

    private static IntakeHarnessPersistResult AllFiled(int candidates) => Filed(candidates) with { NothingToReturn = true };

    private static IntakeRunTestBed Bed(params IntakeHarnessPersistResult[] bySubject)
    {
        var bed = new IntakeRunTestBed();
        bed.Harness.ResultOf = (subject, _) => bySubject[subject];
        return bed;
    }

    /// <summary>A run of one document, or of two when the bed answers for two.</summary>
    private static async Task<Guid> RunAsync(IntakeRunTestBed bed, bool two = false)
    {
        if (!two)
        {
            return await bed.CreateRunAsync();
        }

        bed.SeedDocument(SecondDocument);
        var runId = await bed.CreateRunAsync("two", IntakeRunTestBed.DocumentId, SecondDocument);
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDocument);
        return runId;
    }

    private static Task<JobOutcome> DeliverAsync(IntakeRunTestBed bed, Guid runId, int deliveryCount = 1) =>
        bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: deliveryCount), CancellationToken.None);

    private static IEnumerable<string?> Lines(IntakeRunTestBed bed) => bed.TriggerContexts.Should().ContainSingle().Subject.Select(e => e.Text);

    // ── Items for a person ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ItemsThatWereNotPlaced_EndTheRunInTriage_WithOneLineThatNamesTheDocumentTheItemsAndWhy()
    {
        var bed = Bed(Filed(3,
            new(5, "right-not-found"), new(2, "right-not-found"), new(4, "no-office-date"), new(6, "right-ambiguous"),
            new(7, "action-unresolved"), new(8, "already-decided"), new(9, "not-read-whole")));
        var runId = await RunAsync(bed);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.Dataverse.Writes[^1].Fields[IntakeRunStore.RunCurrentStage].Should().Be("Persist", "the run ends at the stage that decided it");
        bed.Door.Keys.Should().BeEmpty();
        bed.Triggers.Should().ContainSingle().Which.Should().Be(
            (SignalTriggerKind.IntakeNeedsTriage, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, runId));
        bed.TriggerContextPolicies.Should().Equal("POL-INTAKE-TRIAGE");
        var line = bed.TriggerContexts.Single().Should().ContainSingle().Subject;
        line.Ref.Should().Be($"sprk_document:{IntakeRunTestBed.DocumentId:D}", "a reader sees the text only when they can read that document");
        line.Text.Should().Be(
            "Submitted document: 3 items were sent to docketing review. Not placed: item 2, 5 (the IP right was not found, ask whoever dockets for you); "
            + "item 6 (more than one IP right matches); item 7 (the action could not be determined); item 4 (no office date); "
            + "item 8 (this was already decided). The document could not be read to the end. Check it yourself.");
        bed.Logs.AllText().Should().Contain(IntakeRunCodes.TriageUnplacedItems).And.NotContain(IntakeRunTestBed.SecretDocumentText);
    }

    [Theory]
    [InlineData(0, "Submitted document: no item was sent to docketing review. Not placed: item 1 (no office date).")]
    [InlineData(1, "Submitted document: 1 item was sent to docketing review. Not placed: item 1 (no office date).")]
    public async Task TheLine_CountsWhatWasFiled(int filed, string line)
    {
        var bed = Bed(Filed(filed, new IntakeUnplacedItem(1, "no-office-date")));

        await DeliverAsync(bed, await RunAsync(bed));

        Lines(bed).Should().Equal(line);
    }

    [Fact]
    public async Task ADocumentNotReadToTheEnd_WithEverythingElsePlaced_StillEndsInTriage()
    {
        var bed = Bed(Filed(2, new IntakeUnplacedItem(3, "not-read-whole")));

        await DeliverAsync(bed, await RunAsync(bed));

        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        Lines(bed).Should().Equal("Submitted document: 2 items were sent to docketing review. The document could not be read to the end. Check it yourself.");
    }

    [Fact]
    public async Task TwoDocuments_OneWithAnItemLeft_EndInTriage_WithALineForEach_ThatNamesItsOwnDocument()
    {
        var bed = Bed(AllFiled(2), Filed(1, new IntakeUnplacedItem(2, "right-not-found")));

        await DeliverAsync(bed, await RunAsync(bed, two: true));

        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        Lines(bed).Should().Equal(
            "Submitted document 1: 2 items were sent to docketing review.",
            "Submitted document 2: 1 item was sent to docketing review. Not placed: item 2 (the IP right was not found, ask whoever dockets for you).");
        bed.TriggerContexts.Single().Select(e => e.Ref).Should().Equal(
            $"sprk_document:{IntakeRunTestBed.DocumentId:D}", $"sprk_document:{SecondDocument:D}");
    }

    [Fact]
    public async Task MoreItemsThanTheRunStores_AreCountedExactly_AndNotReadToTheEndIsNeverCutOff()
    {
        var items = Enumerable.Range(1, 40).Select(n => new IntakeUnplacedItem(n, "no-office-date")).Append(new IntakeUnplacedItem(41, "not-read-whole")).ToArray();
        var bed = Bed(Filed(100, items));
        var runId = await RunAsync(bed);

        await DeliverAsync(bed, runId);

        var outputs = bed.Run(runId).State.Outputs!;
        outputs.UnplacedCounts.Should().Equal(41);
        outputs.UnplacedItems.Should().HaveCount(IntakePersistedOutputs.MaxStoredUnplacedItems);
        Lines(bed).Single().Should().EndWith("24 (no office date); 16 more. The document could not be read to the end. Check it yourself.");
        bed.Run(runId).State.Serialize(runId).Length.Should().BeLessThan(IntakeRunStore.MaxStateLength / 2, "100 candidates and the longest list fit with room to spare");
    }

    // ── Nothing to return ──────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EverythingFiled_EndsTheRunReturned_WithoutAnApprovalOrAWorkItem(bool two)
    {
        var bed = two ? Bed(AllFiled(1), AllFiled(2)) : Bed(AllFiled(2));
        var runId = await RunAsync(bed, two);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.Triggers.Should().BeEmpty();
        bed.Door.NothingToReturn.Should().Equal([true], "the door is asked once, and told that there is nothing to release");
        bed.Run(runId).State.Outputs!.ResultIdsByKind.Should().HaveCount(two ? 3 : 2);
    }

    // ── Repeats ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeliveryRightAfterTheOutcomeWasStored_EndsTheSameWay_WithoutFilingAgain(bool unplaced)
    {
        var bed = Bed(unplaced ? Filed(1, new IntakeUnplacedItem(2, "right-not-found")) : AllFiled(1));
        var runId = await RunAsync(bed);
        bed.Dataverse.CrashAfter(state => state.IsCompleted(IntakeRunStage.Persist));
        try
        {
            await DeliverAsync(bed, runId);
        }
        catch (Exception)
        {
            // The process ended right after the write.
        }

        bed.Run(runId).State.IsCompleted(IntakeRunStage.Persist).Should().BeTrue();
        bed.RequestStage().Should().Be(IntakeRequestStages.InReview, "nothing after the write was done yet");
        bed.Time.Advance(TimeSpan.FromHours(1));

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.Harness.PersistCalls.Should().Be(1);
        bed.RequestStage().Should().Be(unplaced ? IntakeRequestStages.NeedsTriage : IntakeRequestStages.Returned);
        bed.Triggers.Should().HaveCount(unplaced ? 1 : 0);
        bed.Door.Keys.Should().HaveCount(unplaced ? 0 : 1);
    }

    [Fact]
    public async Task ATriggerThatWasNotQueued_IsRetried_AndTheRetrySendsTheSameLine()
    {
        var bed = Bed(Filed(1, new IntakeUnplacedItem(2, "right-not-found")));
        bed.QueueWithContext(queued: false);
        var runId = await RunAsync(bed);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Failed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "never Completed without its trigger");
        bed.QueueWithContext(queued: true);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.Harness.PersistCalls.Should().Be(1);
        Lines(bed).Should().Equal("Submitted document: 1 item was sent to docketing review. Not placed: item 2 (the IP right was not found, ask whoever dockets for you).");
    }

    [Fact]
    public async Task ATriggerNotQueuedOnTheLastDelivery_HoldsTheRunAtPersist_AndARedriveCompletesIt()
    {
        var bed = Bed(Filed(1, new IntakeUnplacedItem(2, "right-not-found")));
        bed.QueueWithContext(queued: false);
        var runId = await RunAsync(bed);

        (await DeliverAsync(bed, runId, deliveryCount: 5)).Status.Should().Be(JobStatus.Poisoned);
        bed.Run(runId).State.Held!.Stage.Should().Be("Persist");
        bed.QueueWithContext(queued: true);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);
        bed.Triggers.Should().ContainSingle();
    }

    [Theory]
    [InlineData("triage")]
    [InlineData("status")]
    public async Task ADeliveryThatEndedLater_RaisesTheSameTriageAgain_AndFilesNothingAgain(string endedAt)
    {
        var bed = Bed(Filed(1, new IntakeUnplacedItem(2, "right-not-found")));
        var runId = await RunAsync(bed);
        var failures = 0;
        bed.Dataverse.RunWriteHook = (_, fields) =>
        {
            var last = fields.TryGetValue(IntakeRunStore.RunStatus, out var status) && status is OptionSetValue { Value: (int)ProcessingJobStatus.Completed };
            var marker = fields.TryGetValue(IntakeRunStore.RunState, out var json) && IntakeRunState.Parse(json as string).Markers.ContainsKey(IntakeRunStore.TriageStagedAfterPersistMarker);
            return (endedAt == "status" ? last : marker) && failures++ == 0 ? new TimeoutException("Test: the write timed out.") : null;
        };

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Failed);
        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.Harness.PersistCalls.Should().Be(1);
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Triggers.Distinct().Should().ContainSingle("a repeat sends the same key");
        bed.TriggerContexts.Select(lines => lines.Single().Text).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task ARunThatWasSortedOnceBeforeItRead_GoesToTriageAgain_ForTheItemsNobodyHasSeen()
    {
        var bed = Bed(Filed(1, new IntakeUnplacedItem(2, "right-not-found")));
        var runId = await RunAsync(bed);
        (await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None))
            .Should().BeTrue();
        (await bed.Store.RaiseNeedsTriageAsync(IntakeRunTestBed.RequestId, runId, null, CancellationToken.None)).Should().BeTrue();
        (await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: false, "sorted", CancellationToken.None))
            .Should().BeTrue();

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.TriggerContexts.Should().ContainSingle();
    }

    [Theory]
    [InlineData(IntakeRequestStages.NeedsTriage, true)]
    [InlineData(IntakeRequestStages.Submitted, false)]
    public async Task ANewRunOfARequestThatWaitedForTriage_HasTheOldItemJudgedAgain(int stage, bool judged)
    {
        var bed = new IntakeRunTestBed(intakeStage: stage);
        var runId = await bed.CreateRunAsync();

        await DeliverAsync(bed, runId);

        bed.Triggers.Count(t => t.Kind == SignalTriggerKind.IntakeNeedsTriage).Should().Be(judged ? 1 : 0);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    // ── Results that do not fit together ───────────────────────────────────────────────────────────────────────

    public static TheoryData<string, IntakeHarnessPersistResult[]> Faults()
    {
        var item = new IntakeUnplacedItem(1, "right-not-found");
        var returns = new IntakeHarnessReturnPayload { DocumentRoles = ["external"] };
        return new()
        {
            { "outcome_needs_approval", [Filed(1, item) with { ApprovalRequired = true }] },
            { "outcome_needs_approval", [AllFiled(1) with { ApprovalRequired = true }] },
            { "nothing_to_return_with_documents", [AllFiled(1) with { ReturnPayload = returns }] },
            { "unplaced_item_invalid", [Filed(1, new IntakeUnplacedItem(0, "right-not-found"))] },
            { "unplaced_item_invalid", [Filed(1, item, item)] },
            { "unplaced_item_invalid", [Filed(1, new IntakeUnplacedItem(1, "a sentence from the document"))] },
            { "unplaced_item_invalid", [Filed(1, new IntakeUnplacedItem(1, "not-read-whole"), new IntakeUnplacedItem(2, "no-office-date"))] },
            { "unplaced_items_beside_a_return", [Filed(1, item) with { ReturnPayload = returns }] },
            { "unplaced_items_beside_a_return", [Filed(1, item), Filed(1) with { ApprovalRequired = true }] },
            { "unplaced_items_beside_a_return", [Filed(1, item) with { OutputDocumentId = Guid.NewGuid() }] },
            { "document_without_outcome", [Filed(0), Filed(1, item)] },
            { "nothing_to_return_with_documents", [AllFiled(1) with { OutputDocumentId = Guid.NewGuid() }] },
            { "nothing_to_return_with_documents", [AllFiled(1) with { DocumentIdsByRole = new Dictionary<string, Guid> { ["report"] = Guid.NewGuid() } }] },
            { "nothing_to_return_with_documents", [AllFiled(1) with { RefusedEdits = [new("plan", 1, "text_not_found", "topic")] }] },
            { "nothing_to_return_not_every_document", [AllFiled(1), Filed(1)] },
        };
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task ResultsThatDoNotFitTogether_HoldTheRun_AndStoreNoOutcome(string detail, IntakeHarnessPersistResult[] bySubject)
    {
        var bed = Bed(bySubject);
        var runId = await RunAsync(bed, two: bySubject.Length == 2);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Poisoned);

        var state = bed.Run(runId).State;
        state.Held!.Code.Should().Be(IntakeRunCodes.HarnessContract);
        state.Outputs.Should().BeNull();
        state.IsCompleted(IntakeRunStage.Persist).Should().BeFalse();
        var message = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage);
        message.Should().Contain(detail).And.NotContain("a sentence from the document");
        bed.Triggers.Should().BeEmpty();
        bed.Door.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task AHeldRun_CallsTheCorrectedHarnessAgain_AndEnds()
    {
        var bed = Bed(AllFiled(1) with { ApprovalRequired = true });
        var runId = await RunAsync(bed);
        await DeliverAsync(bed, runId);
        bed.Harness.ResultOf = (_, _) => AllFiled(1);

        (await DeliverAsync(bed, runId)).Status.Should().Be(JobStatus.Completed);

        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
    }

    // ── Every other harness ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AHarnessThatSaysNeither_StoresNothingNew_AndWaitsForApproval()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();

        await DeliverAsync(bed, runId);

        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState)
            .Should().NotContain("nothingToReturn").And.NotContain("unplaced");
    }
}
