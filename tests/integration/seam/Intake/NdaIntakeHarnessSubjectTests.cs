using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using Xunit.Abstractions;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021c-2 (design 021c §3, "NDA harness"): the NDA harness keys every record, upload and staged plan it
/// makes per subject with <see cref="IntakeSubjectKeys.Scope"/>, so one run can review several subject documents. Subject 0 keeps
/// the ids and paths of a run with one subject; subjects 1 and 2 get their own, and no two (role, subject) pairs share one.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): the subject-0 literals pin the ids of outputs already filed on requests (the Front Door Return accepts a
/// document only at <see cref="NdaIntakeHarness.OutputDocumentIdFor"/>), and the two-subject run guards a collision that would make
/// subject 1 adopt subject 0's records instead of filing its own. Synthetic NDA fixtures only (NFR-10).
/// </remarks>
public sealed class NdaIntakeHarnessSubjectTests
{
    private readonly ITestOutputHelper _output;

    public NdaIntakeHarnessSubjectTests(ITestOutputHelper output) => _output = output;

    private static readonly Guid FixedRunId = Guid.Parse("021c2000-0000-4000-8000-000000000001");
    private static readonly Guid SecondDraftId = Guid.Parse("01500000-0000-4000-8000-0000000000d3");

    private static readonly string[] Roles = [NdaIntakeHarness.RedlineRole, NdaIntakeHarness.ExternalRole, NdaIntakeHarness.CleanRole];

    // ── ids and paths ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void OutputDocumentIdFor_SubjectZero_IsThePreChangeIdOfEachRole()
    {
        // Literals computed with the formula before task 021c-2 (SHA-256 of "intake-nda|{run:N}|document:{role}", version 5 bits).
        NdaIntakeHarness.OutputDocumentIdFor(FixedRunId, NdaIntakeHarness.RedlineRole).Should().Be(Guid.Parse("c690988b-09d6-5310-8e3f-eb9aa2f687e2"));
        NdaIntakeHarness.OutputDocumentIdFor(FixedRunId, NdaIntakeHarness.ExternalRole).Should().Be(Guid.Parse("7bf27965-0679-54cd-ab95-aca3f82f443a"));
        NdaIntakeHarness.OutputDocumentIdFor(FixedRunId, NdaIntakeHarness.CleanRole).Should().Be(Guid.Parse("f62a3d7a-8e7d-5956-b6d8-edbe20cd9851"));
        NdaIntakeHarness.OutputDocumentIdFor(FixedRunId, NdaIntakeHarness.CleanRole, subject: 0).Should().Be(Guid.Parse("f62a3d7a-8e7d-5956-b6d8-edbe20cd9851"));

        // The analysis and its clause table at subject 0 (the harness keys them Scope("analysis", 0) = "analysis").
        NdaIntakeHarness.DeterministicId(FixedRunId, IntakeSubjectKeys.Scope("analysis", 0)).Should().Be(Guid.Parse("41033c1c-3c03-5f01-9548-967e642b4ef9"));
        NdaIntakeHarness.DeterministicId(FixedRunId, IntakeSubjectKeys.Scope("clause-table", 0)).Should().Be(Guid.Parse("fe9a0db0-3502-5a2b-906d-2653b0394015"));
    }

    [Fact]
    public void UploadNameAndPlanBlob_SubjectZero_AreThePreChangePaths()
    {
        NdaIntakeHarness.UploadName(FixedRunId, NdaIntakeHarness.RedlineRole).Should().Be("021c2000000040008000000000000001_redline.docx");
        NdaIntakeHarness.UploadName(FixedRunId, NdaIntakeHarness.ExternalRole, subject: 0).Should().Be("021c2000000040008000000000000001_external.docx");
        var sha = new string('a', 64);
        NdaIntakeHarness.PlanBlob(FixedRunId, IntakeSubjectKeys.Scope(NdaIntakeHarness.EditPlanBlobName, 0), sha)
            .Should().Be($"021c2000-0000-4000-8000-000000000001/in/nda/edit-plan-{sha}.json")
            .And.Be(NdaIntakeHarness.EditPlanBlob(FixedRunId, sha));
    }

    [Fact]
    public void OutputDocumentIdForAndUploadName_SubjectsOneAndTwo_DifferFromSubjectZeroAndFromEachOther_AcrossEveryRoleAndRecord()
    {
        var ids = new List<Guid>();
        var uploads = new List<string>();
        for (var subject = 0; subject < 3; subject++)
        {
            ids.AddRange(Roles.Select(role => NdaIntakeHarness.OutputDocumentIdFor(FixedRunId, role, subject)));
            ids.Add(NdaIntakeHarness.DeterministicId(FixedRunId, IntakeSubjectKeys.Scope("analysis", subject)));
            ids.Add(NdaIntakeHarness.DeterministicId(FixedRunId, IntakeSubjectKeys.Scope("clause-table", subject)));
            uploads.AddRange(Roles.Select(role => NdaIntakeHarness.UploadName(FixedRunId, role, subject)));
        }

        ids.Should().HaveCount(15).And.OnlyHaveUniqueItems("no (record, subject) pair shares an id");
        uploads.Should().OnlyHaveUniqueItems("no (role, subject) pair shares an upload path");
        NdaIntakeHarness.UploadName(FixedRunId, NdaIntakeHarness.RedlineRole, 1).Should().Be("021c2000000040008000000000000001_redline@1.docx");

        // The plan blob of subject 1 is not subject 0's: subject 0's reader refuses it, subject 1's reads its hash.
        var sha = new string('b', 64);
        var subjectOne = NdaIntakeHarness.PlanBlob(FixedRunId, IntakeSubjectKeys.Scope(NdaIntakeHarness.EditPlanBlobName, 1), sha);
        NdaIntakeHarness.RecordedPlanHash(FixedRunId, subjectOne).Should().BeNull("subject 0 never reads subject 1's plan");
        NdaIntakeHarness.RecordedPlanHash(FixedRunId, IntakeSubjectKeys.Scope(NdaIntakeHarness.EditPlanBlobName, 1), subjectOne).Should().Be(sha);
        NdaIntakeHarness.RecordedPlanHash(FixedRunId, IntakeSubjectKeys.Scope(NdaIntakeHarness.EditPlanBlobName, 2), subjectOne).Should().BeNull();
    }

    // ── a run with two subjects through the real harness ────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_TwoFixedSubjects_FilesTwoAnalysesTwoClauseTablesAndSixOutputs_AndARedeliveryCreatesNothing()
    {
        var bed = new NdaBed("nda-01");
        bed.Run.SeedDocument(SecondDraftId);
        var runId = await bed.Run.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDraftId]);
        bed.Run.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDraftId);

        await DriveToApprovalAsync(bed, runId);

        var state = bed.Run.Run(runId).State;
        state.Held.Should().BeNull();
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        var outputs = state.Outputs!;

        // Six outputs, each at its (role, subject) id; subject 0's are the ids of a run with one subject.
        var expected = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in Roles)
        {
            expected[role] = NdaIntakeHarness.DeterministicId(runId, "document:" + role);
            expected[role + "@1"] = NdaIntakeHarness.DeterministicId(runId, "document:" + role + "@1");
        }

        outputs.DocumentIdsByRole.Should().BeEquivalentTo(expected);
        outputs.OutputDocumentId.Should().Be(expected[NdaIntakeHarness.RedlineRole], "the run shows subject 0's redline");
        foreach (var (key, id) in outputs.DocumentIdsByRole)
        {
            bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, id).GetAttributeValue<string>("sprk_graphitemid")
                .Should().Be($"item:{runId:N}_{key}.docx", $"the {key} output is its own upload, at its own path");
        }

        // Two analyses and two clause tables: subject 1's is of the second draft, under subject 1's analysis.
        var analysis0 = NdaIntakeHarness.DeterministicId(runId, "analysis");
        var analysis1 = NdaIntakeHarness.DeterministicId(runId, "analysis@1");
        outputs.ResultIdsByKind.Should().BeEquivalentTo(new Dictionary<string, Guid>
        {
            [NdaIntakeHarness.AnalysisKind] = analysis0,
            [NdaIntakeHarness.ClauseTableKind] = NdaIntakeHarness.DeterministicId(runId, "clause-table"),
            [NdaIntakeHarness.AnalysisKind + "@1"] = analysis1,
            [NdaIntakeHarness.ClauseTableKind + "@1"] = NdaIntakeHarness.DeterministicId(runId, "clause-table@1"),
        });
        bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisEntity, analysis0)
            .GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("sprk_documentid").Id.Should().Be(IntakeRunTestBed.DocumentId);
        bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisEntity, analysis1)
            .GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("sprk_documentid").Id.Should().Be(SecondDraftId);
        bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisOutputEntity, NdaIntakeHarness.DeterministicId(runId, "clause-table@1"))
            .GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("sprk_analysisid").Id.Should().Be(analysis1);

        // Each subject staged its own plan blob.
        state.Steps["edit-plan"].Reference.Should().StartWith($"{runId:D}/in/nda/edit-plan-");
        state.Steps["edit-plan@1"].Reference.Should().StartWith($"{runId:D}/in/nda/edit-plan@1-");

        var created = Creates(bed);
        created.Should().Be((6, 2, 2));
        var uploads = bed.Uploads.Count;

        // A redelivery while the run waits for approval creates and uploads nothing more.
        (await bed.Advance(runId, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);
        Creates(bed).Should().Be(created);
        bed.Uploads.Should().HaveCount(uploads);
        bed.Run.Run(runId).State.Outputs.Should().BeEquivalentTo(outputs);
    }

    // ── the engine reads each subject's own draft (task 021c-2b) ────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_TwoFixedSubjects_StagesTwoDifferentSources_AndEachSubjectsDispatchesNameTheirOwn()
    {
        var bed = new NdaBed("nda-01");
        var secondDraft = System.Text.Encoding.UTF8.GetBytes("SYNTHETIC-SECOND-DRAFT-BYTES");
        bed.DraftBytesOf[SecondDraftId] = secondDraft;
        bed.Run.SeedDocument(SecondDraftId);
        var runId = await bed.Run.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDraftId]);
        bed.Run.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDraftId);

        await DriveToApprovalAsync(bed, runId);

        // Two staged sources, one per subject, each holding its own subject's bytes (the second never reads the first's blob).
        var sources = bed.Blobs.Names.Select(n => n.Name).Where(n => n.StartsWith($"{runId:D}/in/source", StringComparison.Ordinal)).ToList();
        sources.Should().BeEquivalentTo($"{runId:D}/in/source.docx", $"{runId:D}/in/source@1.docx");
        bed.Blobs.Get(EngineBed.Container, $"{runId:D}/in/source.docx")!.Content.Should().Equal(bed.Draft);
        bed.Blobs.Get(EngineBed.Container, $"{runId:D}/in/source@1.docx")!.Content.Should().Equal(secondDraft);

        // Every dispatch (segment and redline, per subject) names its subject: none for subject 0, "subject": 1 for subject 1.
        var sent = bed.Requests
            .Where(r => r.Job.JobType == IntakeEngineJobTypes.Request)
            .Select(r => (Operation: r.Job.Payload!.RootElement.GetProperty("operation").GetString()!,
                          Subject: r.Job.Payload!.RootElement.TryGetProperty("subject", out var s) ? s.GetInt32() : 0,
                          r.Job.IdempotencyKey))
            .ToList();
        sent.Select(s => (s.Operation, s.Subject)).Should().BeEquivalentTo(new[]
        {
            (IntakeEngineOperations.Segment, 0), (IntakeEngineOperations.Redline, 0),
            (IntakeEngineOperations.Segment, 1), (IntakeEngineOperations.Redline, 1),
        });

        // The run-wide attempt numbering keeps every key (and so every output prefix and marker) apart across subjects.
        sent.Select(s => s.IdempotencyKey).Should().OnlyHaveUniqueItems();
        sent.Select(s => IntakeEngineDispatchId.TryParseKey(s.IdempotencyKey, out var id) ? id.OutPrefix : null)
            .Should().OnlyHaveUniqueItems().And.NotContainNulls();
    }

    // ── state size at the subject cap (design 021c §3, "State size") ──────────────────────────────────────────────

    [Fact]
    public async Task Serialize_AThreeSubjectRunWithTwentyFiveRefusedEdits_FitsTheStateColumn()
    {
        // A real three-subject run (the default cap, owner Q2) with three more documents listed only, on a drive id as long as an SPE
        // one, then everything a later stage adds: 25 stored refused edits with their subject, the approval with every output's
        // version, the markers and two failed status emails. Built from the run, not by hand, so a new state field is counted.
        var container = "b!" + new string('x', 64);
        var bed = new NdaBed("nda-01")
        {
            SourceDrive = "drive:" + container,
            Container = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, container),
            DraftContainer = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, container),
        };
        var subjects = new[] { IntakeRunTestBed.DocumentId, SecondDraftId, Guid.Parse("01500000-0000-4000-8000-0000000000d4") };
        var listed = Enumerable.Range(5, 3).Select(i => Guid.Parse($"01500000-0000-4000-8000-0000000000d{i}")).ToArray();
        foreach (var id in subjects.Skip(1).Concat(listed))
        {
            bed.Run.SeedDocument(id);
        }

        var runId = await bed.Run.CreateRunAsync(content: subjects.Concat(listed).ToArray());
        bed.Run.FixSubjects(runId, subjects);
        await DriveToApprovalAsync(bed, runId);

        var state = bed.Run.Run(runId).State;
        state.Outputs!.DocumentIdsByRole.Should().HaveCount(9);
        state.Outputs = state.Outputs with
        {
            RefusedEditCount = 75,
            RefusedEdits = Enumerable.Range(0, IntakePersistedOutputs.MaxStoredRefusedEdits)
                .Select(i => new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 100 + i, "para_not_found", "nda.confidentiality-obligations", i % 3))
                .ToList(),
        };
        state.ApprovedOn = bed.Run.Time.GetUtcNow();
        state.ApprovedVersions = state.Outputs.DocumentIdsByRole.Values.ToDictionary(id => id, _ => "123.0");
        foreach (var marker in new[] { "approve", "return", "record", "return-release", "return-message" })
        {
            state.Markers[marker] = $"intake:{runId:D}:{marker}:{Guid.NewGuid():D}";
        }

        state.StatusEmailFailures = new()
        {
            [IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.AwaitingApproval)] = "intake.status_email.send_failed",
            [IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.Returned)] = "intake.status_email.send_failed",
        };

        // Task 021c-5: every subject asserted by the requester with the longest note the route accepts, all quotes, stored at its bound.
        state.AssertedSubjectIds = subjects.ToList();
        state.AssertionReasons = subjects.ToDictionary(
            id => id, _ => IntakeRunState.BoundReason(new string('"', FrontDoorIntake.MaxAssertionReasonLength))!);

        var length = state.Serialize().Length;
        _output.WriteLine($"Three-subject run state: {length} characters of {IntakeRunStore.MaxStateLength}.");
        length.Should().BeLessThan(IntakeRunStore.MaxStateLength);
    }

    // ── state size: the realistic worst case of a Front Door run at the subject cap (task 021 review F1) ─────────────

    /// <summary>The state column's size on an environment whose column has not been enlarged (Memo 10 000).</summary>
    private const int LegacyColumnLength = 10_000;

    /// <summary>
    /// What every write of the worst case must fit: the legacy column less a 400-character margin. Measured 2026-12-03 at the full
    /// structural worst case (three subjects and three listed documents): the heaviest write, the record with the hold kept, is about 9 580 (9 480 before the state was written without HTML-safe escaping).
    /// </summary>
    private const int LegacyColumnBudget = LegacyColumnLength - 400;

    [Fact]
    public async Task RunWrites_AThreeSubjectFrontDoorRunAtItsWorstCase_EachFitTheLegacyColumnWithMargin()
    {
        // The worst case a real Front Door run reaches at the subject cap: three ticked subjects, each with a refused first redline and an
        // accepted rewrite (so a repair pass), the most listed documents the door keeps (FrontDoorIntake.MaxListedDocuments), a
        // classification for every document, every subject asserted with a note at
        // its stored bound (all quotes, so every character is escaped), the real markers (frontdoor-enqueued, approve, approve-continued,
        // return, return-msg, record), two failed status emails, 25 stored refused edits of 60, and the delivery's claim. Built through the
        // real store, harness and job handler (an SPE-length drive id), so a new state field is counted. Measured at the four writes that
        // carry the most: the approval, the Return marker writes, the hold at Return, and the record after the re-drive.
        var container = "b!" + new string('x', 64);
        var bed = new NdaBed("nda-02-refused")
        {
            FirstPass = "note-first",
            PrecheckRefused = [NdaIntakeHarnessSeamTests.NoteRefusal("nda-02-refused", "note-first", 3)],
            SourceDrive = "drive:" + container,
            Container = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, container),
            DraftContainer = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, container),
        };
        bed.Replan = request => NdaIntakeHarnessSeamTests.Rewritten(bed, "repair-placed", request, 19);
        var door = new MessageDoor { HoldWith = IntakeRunCodes.ReturnMessageFailed };
        bed.Door = door;

        var subjects = new[] { IntakeRunTestBed.DocumentId, SecondDraftId, Guid.Parse("01500000-0000-4000-8000-0000000000d4") };
        var listed = Enumerable.Range(5, FrontDoorIntake.MaxListedDocuments)
            .Select(i => Guid.Parse($"01500000-0000-4000-8000-0000000000d{i}")).ToArray();
        foreach (var id in subjects.Skip(1).Concat(listed))
        {
            bed.Run.SeedDocument(id);
        }

        var note = IntakeRunState.BoundReason(new string('"', IntakeRunState.MaxStoredAssertionReasonLength))!;
        var seed = new IntakeRunSeed(
            subjects,
            subjects.ToDictionary(id => id, IntakeClassification? (_) => new IntakeClassification(true, "nda", 0.41))
                .Concat(listed.ToDictionary(id => id, IntakeClassification? (_) => new IntakeClassification(false, null, 0.07)))
                .ToDictionary(),
            subjects,
            subjects.ToDictionary(id => id, _ => note));
        var store = bed.Run.Store;
        var runId = await store.CreateRunAsync(
            IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey, [.. subjects, .. listed], IntakeRunTestBed.CorrelationId, null, CancellationToken.None, seed);
        await store.MarkContinuationEnqueuedAsync(runId, FrontDoorIntake.EnqueuedMarker, FrontDoorIntake.EnqueueKey(IntakeRunTestBed.RequestId), CancellationToken.None);

        await DriveToApprovalAsync(bed, runId, firstPass: "note-first", repair: "repair-placed");
        var reached = bed.Run.Run(runId).State;
        reached.Steps.Keys.Should().Contain([NdaIntakeHarness.RepairStep, NdaIntakeHarness.RepairStep + "@1", NdaIntakeHarness.RepairStep + "@2"], "every subject ran a repair pass");
        reached.Outputs!.DocumentIdsByRole.Should().HaveCount(9);

        // What the run stores at Persist when the review leaves 60 edits by hand (20 per subject: the final engine pass refused 5, the
        // pre-check 15), and the two status emails that could not be sent. The stored list is the run's (IntakeRunJobHandler.FairShare): in
        // subject order, each subject's own order (the harness lists the engine's refusals, then the pre-check's), 9 + 8 + 8 of them, every
        // one with its subject, on the longest codes and topic ids of the pinned standard.
        var codes = new[] { AgreementRefusalCodes.NothingAfterHeading, AgreementRefusalCodes.InExistingMarkup, AgreementRefusalCodes.OldNotInFind, AgreementRefusalCodes.ParaNotFound };
        var topics = new[] { "nda.exclusion-independent-development", "nda.data-use-licence-back", "nda.compelled-disclosure", "nda.governing-law-venue" };
        var stored = new List<IntakeRefusedEdit>();
        foreach (var (subject, quota) in new[] { (0, 9), (1, 8), (2, 8) })
        {
            stored.AddRange(Enumerable.Range(0, 20)
                .Select(i => new IntakeRefusedEdit(
                    i < 5 ? IntakeRefusedEdit.Sources.Engine : IntakeRefusedEdit.Sources.Precheck,
                    i < 5 ? 3 * i + 1 : 20 + i - 5, codes[i % codes.Length], topics[(i + subject) % topics.Length], subject))
                .Take(quota));
        }

        stored.Should().HaveCount(IntakePersistedOutputs.MaxStoredRefusedEdits);
        RewriteState(bed, runId, s =>
        {
            s.Outputs = s.Outputs! with { RefusedEditCount = 60, RefusedEdits = stored };
            s.StatusEmailFailures = new()
            {
                [IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.AwaitingApproval)] = "intake.status_email.send_failed",
                [IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.Returned)] = "intake.status_email.send_failed",
            };
        });

        // 1. The approval (every output's version and the approver), then the approval's continuation marker.
        var mark = bed.Run.Dataverse.Writes.Count;
        var run = bed.Run.Run(runId);
        var request = (await store.ReadApprovalRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))! with
        {
            ClaimedByContactId = Guid.Parse("01500000-0000-4000-8000-0000000000c1"),
            // Counted too, though only an Email request's approval stores who it goes to: no door's state is heavier than this one.
            Channel = IntakeChannels.Email,
            RequestedByContactId = Guid.Parse("01500000-0000-4000-8000-0000000000c2"),
        };
        bed.Run.Dataverse.Seed(new Microsoft.Xrm.Sdk.Entity("contact", request.RequestedByContactId!.Value) { ["emailaddress1"] = "requester@example.com" });
        var versions = run.State.Outputs!.DocumentIdsByRole.Values.ToDictionary(id => id, _ => "123.0");
        (await store.RecordApprovalAsync(
            run, request, versions, IntakeApprovalFingerprint.OfFiles(versions.Keys.Select(id => (id, "drive", "item"))), CancellationToken.None)).Should().Be(IntakeApprovalWriteResult.Written);
        await store.MarkContinuationEnqueuedAsync(runId, IntakeApprovalService.ApprovalContinuedMarker, IntakeApprovalService.ReturnKey(runId), CancellationToken.None);
        var approval = StateWrites(bed, runId, ref mark);

        // 2 and 3. Return: the return marker, the door's message marker, then the door cannot post and the run is held.
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Poisoned, "a held delivery ends poisoned");
        var returnDelivery = StateWrites(bed, runId, ref mark);
        var hold = returnDelivery.Where(j => j.Contains("\"held\"", StringComparison.Ordinal)).ToList();
        var returnMarkers = returnDelivery.Where(j => j.Contains(FrontDoorReturn.MessageMarker, StringComparison.Ordinal) && !j.Contains("\"held\"", StringComparison.Ordinal)).ToList();
        hold.Should().NotBeEmpty("the door held the run");
        returnMarkers.Should().NotBeEmpty("the door wrote its marker before the send");

        // 4. An administrator re-drives; the door posts and the run records.
        (await store.RecordRedriveAsync(runId, CancellationToken.None, requireHeld: true)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Marked);
        door.HoldWith = null;
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        bed.Run.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        var record = StateWrites(bed, runId, ref mark).Where(j => j.Contains("\"record\"", StringComparison.Ordinal)).ToList();
        record.Should().NotBeEmpty();

        // The record write as it would be had the hold not been cleared on the re-drive: the most the state ever carries at once.
        var recordWithHold = System.Text.Json.Nodes.JsonNode.Parse(record.MaxBy(j => j.Length)!)!.AsObject();
        recordWithHold["held"] = System.Text.Json.Nodes.JsonNode.Parse(hold[0])!["held"]!.DeepClone();
        // Written with the state serializer's own relaxed encoder: the default one would write each quote of the notes as six characters
        // instead of the two the stored state takes, and measure a state the run never writes.
        var heaviest = recordWithHold.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var measured = new (string Write, int Length)[]
        {
            ("approval", approval.Max(j => j.Length)),
            ("return marker writes", returnMarkers.Max(j => j.Length)),
            ("hold", hold.Max(j => j.Length)),
            ("record", record.Max(j => j.Length)),
            ("record (hold kept)", heaviest.Length),
        };
        foreach (var (write, length) in measured)
        {
            _output.WriteLine($"{write}: {length} characters (budget {LegacyColumnBudget}, column {IntakeRunStore.MaxStateLength})");
        }

        // The same state with an administrator's decision on it: the two decision columns of the hold, who finished it without documents and
        // the released marker. It fits the column that is not enlarged, without the margin.
        var decided = IntakeRunState.Parse(heaviest);
        var by = Guid.Empty.ToString("D");
        var at = new DateTimeOffset(2026, 12, 28, 15, 58, 32, TimeSpan.Zero).AddTicks(1_234_567);
        decided.Held = decided.Held! with { AwaitsDecision = true, DecidedBy = by, DecidedAt = at };
        decided.WithoutDocuments = new IntakeWithoutDocuments(by, at);
        decided.Markers[IntakeDoorReturnBase.ReleasedMarker] = "1";
        var decision = decided.Serialize().Length;
        _output.WriteLine($"decision (hold kept): {decision} characters (column not enlarged {LegacyColumnLength})");
        decision.Should().BeGreaterThan(heaviest.Length).And.BeLessThan(LegacyColumnLength);

        foreach (var (property, value) in recordWithHold)
        {
            _output.WriteLine($"  {property}: {value?.ToJsonString().Length ?? 0}");
        }

        foreach (var (write, length) in measured)
        {
            length.Should().BeLessThanOrEqualTo(LegacyColumnBudget, $"the {write} write fits a column that is not enlarged, with margin");
            length.Should().BeLessThan(IntakeRunStore.MaxStateLength, $"the {write} write fits the column");
        }
    }

    /// <summary>The state JSON of every run write since <paramref name="mark"/>, in order; moves the mark to the end.</summary>
    private static List<string> StateWrites(NdaBed bed, Guid runId, ref int mark)
    {
        var writes = bed.Run.Dataverse.Writes.Skip(mark)
            .Where(w => w.Entity == IntakeRunStore.RunEntity && w.Id == runId && w.Fields.ContainsKey(IntakeRunStore.RunState))
            .Select(w => (string)w.Fields[IntakeRunStore.RunState]!)
            .ToList();
        mark = bed.Run.Dataverse.Writes.Count;
        return writes;
    }

    /// <summary>Changes the stored state as a later stage would have written it (read and written back in the stored form).</summary>
    private static void RewriteState(NdaBed bed, Guid runId, Action<IntakeRunState> change)
    {
        var row = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        change(state);
        var copy = new Microsoft.Xrm.Sdk.Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        copy[IntakeRunStore.RunState] = state.Serialize();
        bed.Run.Dataverse.Seed(copy);
    }

    /// <summary>A Front Door double that writes its message marker before the send, as the real door does, then holds or returns.</summary>
    private sealed class MessageDoor : IIntakeDoorReturn
    {
        public int Channel => IntakeChannels.FrontDoor;

        public string? HoldWith { get; set; }

        public async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
        {
            await context.WriteMarkerAsync(FrontDoorReturn.MessageMarker, FrontDoorReturn.MessageKey(context.RunId), cancellationToken);
            return HoldWith is { } code ? IntakeDoorReturnOutcome.Held(code, "message_outcome_unknown") : IntakeDoorReturnOutcome.Returned;
        }
    }

    /// <summary>
    /// Delivers the run and plays the engine for each external step it waits on (the step's own dispatch attempt), until it stores its
    /// outputs. Subjects run one after the other: one step awaited at a time. <paramref name="firstPass"/> and <paramref name="repair"/>
    /// name the fixture folders of each subject's first redline and its repair pass.
    /// </summary>
    private static async Task DriveToApprovalAsync(NdaBed bed, Guid runId, string? firstPass = null, string? repair = null)
    {
        for (var delivery = 0; delivery < 20; delivery++)
        {
            (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
            var state = bed.Run.Run(runId).State;
            state.Held.Should().BeNull();
            if (state.Outputs is not null)
            {
                return;
            }

            var awaiting = state.Awaiting!.Step;
            var attempt = state.DispatchAttempts[awaiting];
            switch (IntakeSubjectKeys.Split(awaiting).Name)
            {
                case IntakeEngineOperations.Segment:
                    await bed.CompleteSegmentAsync(runId, attempt);
                    break;
                case IntakeEngineOperations.Redline:
                    await bed.CompleteRedlineAsync(runId, check: "passed", attempt: attempt, folder: firstPass);
                    break;
                case NdaIntakeHarness.RepairStep when repair is not null:
                    await bed.CompleteRedlineAsync(runId, check: "passed", attempt: attempt, folder: repair);
                    break;
                default:
                    throw new InvalidOperationException($"unexpected awaited step {awaiting}");
            }
        }

        throw new InvalidOperationException("the run did not reach approval");
    }

    private static (int Documents, int Analyses, int ClauseTables) Creates(NdaBed bed) => (
        bed.Documents.Invocations.Count(i => i.Method.Name == nameof(IDocumentDataverseService.CreateDocumentAsync)),
        bed.Analyses.Invocations.Count(i => i.Method.Name == nameof(IAnalysisDataverseService.CreateAnalysisAsync)),
        bed.Analyses.Invocations.Count(i => i.Method.Name == nameof(IAnalysisDataverseService.CreateAnalysisOutputAsync)));
}
