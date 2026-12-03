using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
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

        // Task 021c-5: every subject asserted by the requester with a 1000-character note, stored at its bound.
        state.AssertedSubjectIds = subjects.ToList();
        state.AssertionReasons = subjects.ToDictionary(
            id => id, _ => IntakeRunState.BoundReason(new string('"', FrontDoorIntake.MaxAssertionReasonLength))!);

        var length = state.Serialize().Length;
        _output.WriteLine($"Three-subject run state: {length} characters of {IntakeRunStore.MaxStateLength}.");
        length.Should().BeLessThan(IntakeRunStore.MaxStateLength);
    }

    /// <summary>
    /// Delivers the run and plays the engine for each external step it waits on (the step's own dispatch attempt), until it stores its
    /// outputs. Subjects run one after the other: one step awaited at a time.
    /// </summary>
    private static async Task DriveToApprovalAsync(NdaBed bed, Guid runId)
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
                    await bed.CompleteRedlineAsync(runId, check: "passed", attempt: attempt);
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
