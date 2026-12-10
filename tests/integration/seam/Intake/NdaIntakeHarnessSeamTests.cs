using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// The NDA harness (spaarke-intake-pipeline-r1 task 015, FR-09) through the REAL orchestrator, dispatcher, staging store and
/// completion handler, over in-memory Dataverse and blob storage. The engine is played by the files it really writes for the
/// SYNTHETIC corpus (<c>tests/fixtures/intake/nda-harness/</c>, made by <c>generate_fixtures.py</c> from the accelerator's corpus and
/// golden plan, skip-and-report mode; NFR-10: no answer key, no real NDA). Doubles: Dataverse, blob storage, Service Bus, SPE, the AI
/// facade, the content reader and the request's container decision (ADR-038 seam).
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): the prior-markup assertions guard a data-loss outcome (a counterparty revision lost from a returned
/// copy), and carry a seeding proof (notes/015-nda-harness.md): with one counterparty revision removed from the external fixture,
/// <see cref="Nda02_EveryPriorRevisionAndCommentIsKeptInTheRedlineAndExternal_AndCleanAcceptsEveryRevision"/> fails.
/// </remarks>
public sealed class NdaIntakeHarnessSeamTests
{
    private const string Nda01 = "nda-01";
    private const string Nda02 = "nda-02-refused";
    private const string Nda02Summarised = "nda-02-summarised";

    // ---------------------------------------------------------------------------------------------------------------------------
    // FR-09 (a), (d): the clean NDA end to end
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nda01_FilesThreeOutputsAndTheClauseTableOnTheRequest_StampsTheStandard_AndWaitsForApproval()
    {
        var bed = new NdaBed(Nda01);

        var runId = await bed.RunToApprovalAsync();

        var run = bed.Run.Run(runId);
        run.State.Held.Should().BeNull();
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval, "approval is required (FR-11)");
        var outputs = run.State.Outputs!;
        outputs.ApprovalRequired.Should().BeTrue();
        outputs.DocumentIdsByRole.Keys.Should().BeEquivalentTo(NdaIntakeHarness.RedlineRole, NdaIntakeHarness.ExternalRole, NdaIntakeHarness.CleanRole);
        outputs.ReturnDocumentRoles.Should().Equal(NdaIntakeHarness.ExternalRole, NdaIntakeHarness.CleanRole);
        foreach (var (role, id) in outputs.DocumentIdsByRole)
        {
            // Task 021b: the Front Door Return accepts an output only at this id, so it must be the id the harness created.
            id.Should().Be(NdaIntakeHarness.OutputDocumentIdFor(runId, role), $"the {role} output is created at OutputDocumentIdFor");
        }

        outputs.OutputDocumentId.Should().Be(outputs.DocumentIdsByRole[NdaIntakeHarness.RedlineRole]);
        bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<EntityReference>(IntakeRunStore.RunOutputDocument).Id
            .Should().Be(outputs.OutputDocumentId!.Value);
        outputs.SourceStandard.Should().Be(NdaBed.Stamp, "the run carries the pinned standard version (NFR-09)");
        outputs.RefusedEditCount.Should().Be(0);

        // Every output is a document on the request, stamped, owned, pointing at the bytes the engine wrote for its role.
        foreach (var (role, file, _) in NdaIntakeHarness.Outputs)
        {
            var document = bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, outputs.DocumentIdsByRole[role]);
            document.GetAttributeValue<EntityReference>("sprk_relatedservicerequest").Id.Should().Be(IntakeRunTestBed.RequestId);
            document.GetAttributeValue<string>("sprk_sourcestandard").Should().Be(NdaBed.Stamp);
            document.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(IntakeRunTestBed.RunOwnerTeamId);
            document.GetAttributeValue<string>("sprk_graphdriveid").Should().Be(NdaBed.DraftDrive, "the container the draft is in");
            document.GetAttributeValue<bool>("sprk_hasfile").Should().BeTrue();
            document.GetAttributeValue<string>("sprk_filename").Should().EndWith(".docx");

            var upload = bed.Uploads.Single(u => u.ItemId == document.GetAttributeValue<string>("sprk_graphitemid"));
            upload.Bytes.Should().Equal(bed.Fixture(file), $"the {role} document is the engine's {file}, byte for byte (ADR-049 Path C)");
            upload.Path.Should().Be($"{runId:N}_{role}.docx", "the upload path is the run and the role only, never the requester's file name");
        }

        // The analysis: regarding the request (the ADR-024 field set, through the canonical writer), of the draft, stamped; the clause
        // table under it, codes only.
        var analysisId = outputs.ResultIdsByKind[NdaIntakeHarness.AnalysisKind];
        var analysis = bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisEntity, analysisId);
        analysis.GetAttributeValue<EntityReference>("sprk_regardingservicerequest").Id.Should().Be(IntakeRunTestBed.RequestId);
        analysis.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(IntakeRunTestBed.RequestId.ToString("D"));
        analysis.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Id.Should().Be(NdaBed.RecordTypeRefId);
        analysis.GetAttributeValue<EntityReference>("sprk_documentid").Id.Should().Be(IntakeRunTestBed.DocumentId);
        analysis.GetAttributeValue<string>("sprk_sourcestandard").Should().Be(NdaBed.Stamp);
        analysis.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(IntakeRunTestBed.RunOwnerTeamId);
        var table = ClauseTable(bed, outputs);
        table["standard"]!["stamp"]!.GetValue<string>().Should().Be(NdaBed.Stamp);
        table["standard"]!["version"]!.GetValue<string>().Should().Be("1.3");
        table["editsPlanned"]!.GetValue<int>().Should().Be(bed.PlanEdits.Count);
        table["editsApplied"]!.GetValue<int>().Should().Be(bed.PlanEdits.Count);
        table["rows"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()).Should().OnlyContain(s => s == "applied");
        bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisOutputEntity, outputs.ResultIdsByKind[NdaIntakeHarness.ClauseTableKind])
            .GetAttributeValue<EntityReference>("sprk_analysisid").Id.Should().Be(analysisId);

        // The engine ran the plan the AI wrote on the draft that was submitted, and the AI was given the engine's clause list.
        bed.Blobs.Get(EngineBed.Container, $"{runId:D}/in/source.docx")!.Content.Should().Equal(bed.Draft);
        Encoding.UTF8.GetString(bed.Blobs.Get(EngineBed.Container, $"{runId:D}/in/redline/1/plan.json")!.Content).Should().Be(bed.PlanJson);
        bed.EditPlanRequests.Single().SegmentationJson.Should().Be(Encoding.UTF8.GetString(bed.Fixture("clauses.json")));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Review F1-1: outputs restricted until return
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryOutputIsCreatedRestricted_TheExternalListHidesIt_AndTheApproversTeamOwnsIt()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToApprovalAsync();
        var outputs = bed.Run.Run(runId).State.Outputs!;

        foreach (var (role, id) in outputs.DocumentIdsByRole)
        {
            var document = bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, id);
            var create = bed.Run.Dataverse.Writes.Single(w => w.Entity == IntakeRunStore.DocumentEntity && w.Id == id && w.Fields.ContainsKey("ownerid"));
            create.Fields["sprk_accesspermission"].Should().BeOfType<OptionSetValue>()
                .Which.Value.Should().Be(InheritedAccessPermission.Restricted, $"the {role} output is Restricted in the create itself, not a later update");
            create.Fields["sprk_accessinheritance"].Should().BeOfType<string>().Which.Should().NotBeNullOrWhiteSpace("an own narrowing carries its record");

            (await ExternalReasonAsync(document)).Should().Be(DocumentNarrowingReason.OwnRestricted,
                $"the external requester's documents list (ExternalDocumentNarrowing) hides the {role} output before approval");
            document.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(IntakeRunTestBed.RunOwnerTeamId,
                "the request's owner team (the approvers) owns it; Restricted narrows only the external plane");
        }

        // Must not fire: on the same decision the submitted draft, which has no own narrowing, stays visible to its requester.
        (await ExternalReasonAsync(bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, IntakeRunTestBed.DocumentId)))
            .Should().Be(DocumentNarrowingReason.Visible);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Review F1-3: the owner questions name their parents (the ownership double refuses a question with none)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheOutputsOwnerQuestionNamesTheRequestAndTheDraft_AndTheAnalysisQuestionNamesBoth()
    {
        var bed = new NdaBed(Nda01);
        await bed.RunToApprovalAsync();
        var request = new RecordOwnershipParent(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        var draft = new RecordOwnershipParent(IntakeRunStore.DocumentEntity, IntakeRunTestBed.DocumentId);

        var documentQuestions = bed.Run.OwnershipQuestions.Where(q => q.ChildEntityLogicalName == IntakeRunStore.DocumentEntity).ToList();
        documentQuestions.Should().HaveCount(2, "the outputs step's pre-check and Persist ask the same question");
        documentQuestions.Should().OnlyContain(q => q.Parents.Contains(request) && q.SecureOnlyParents.Contains(draft),
            "an output is never owned more widely than the draft it was made from (secure-if-any)");

        bed.Run.OwnershipQuestions.Where(q => q.ChildEntityLogicalName == NdaIntakeHarness.AnalysisEntity)
            .Should().HaveCount(2).And.OnlyContain(q => q.Parents.Contains(request) && q.Parents.Contains(draft));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // FR-09 (b), (e): prior markup
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nda02_EveryPriorRevisionAndCommentIsKeptInTheRedlineAndExternal_AndCleanAcceptsEveryRevision()
    {
        var bed = new NdaBed(Nda02);
        var runId = await bed.RunToApprovalAsync();

        AssertPriorMarkupKept(bed, bed.Run.Run(runId).State.Outputs!);
    }

    /// <summary>
    /// Every prior revision and comment of the draft is in the filed redline and external redline, the reviewer's new revisions are the
    /// same in both (the external copy loses none and accepts none), and the clean copy has no revision.
    /// </summary>
    private static void AssertPriorMarkupKept(NdaBed bed, IntakePersistedOutputs outputs)
    {
        var source = Markup.Of(bed.Draft);
        source.Revisions.Should().NotBeEmpty("the synthetic draft carries counterparty revisions");
        source.Comments.Should().NotBeEmpty("and a counterparty comment");
        var redline = Markup.Of(bed.UploadedBytes(outputs, NdaIntakeHarness.RedlineRole));
        var external = Markup.Of(bed.UploadedBytes(outputs, NdaIntakeHarness.ExternalRole));
        var clean = Markup.Of(bed.UploadedBytes(outputs, NdaIntakeHarness.CleanRole));

        foreach (var (key, count) in source.Revisions)
        {
            redline.Revisions.GetValueOrDefault(key).Should().Be(count, $"the redline keeps every prior {key}");
            external.Revisions.GetValueOrDefault(key).Should().Be(count, $"the external redline keeps every prior {key}");
        }

        foreach (var (author, count) in source.Comments)
        {
            redline.Comments.GetValueOrDefault(author).Should().Be(count, $"the redline keeps every comment by {author}");
            external.Comments.GetValueOrDefault(author).Should().Be(count, $"the external redline keeps every comment by {author}");
        }

        var reviewer = AgreementEditPlanRequest.DefaultAuthor;
        redline.Revisions.GetValueOrDefault($"ins|{reviewer}").Should().BePositive("the new edits are tracked changes");
        external.Revisions.Where(r => r.Key.EndsWith(reviewer, StringComparison.Ordinal))
            .Should().BeEquivalentTo(redline.Revisions.Where(r => r.Key.EndsWith(reviewer, StringComparison.Ordinal)),
                "the external redline loses none of the new edits and accepts none");
        clean.Revisions.Should().BeEmpty("the Clean copy accepts every revision from every side (owner 2026-11-26)");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // FR-09 (f) as re-scoped for task 015a: skip mode, refused edits listed, never a failed run
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nda02_ARefusedEditIsListedOnTheRunAndAsAManualRow_TheOthersAreApplied_AndTheRunDoesNotFail()
    {
        var bed = new NdaBed(Nda02) { PrecheckRefused = [new AgreementRefusedEdit(7, AgreementRefusalCodes.NotUnique, "term")] };
        var runId = await bed.RunToApprovalAsync();

        bed.Run.RunStatus(runId).Should().NotBe((int)ProcessingJobStatus.Failed);
        var outputs = bed.Run.Run(runId).State.Outputs!;
        var refusedIndex = bed.PlanEdits.Count - 1; // the generator appends one edit the engine cannot place
        var refusedTopic = bed.PlanEdits[refusedIndex]!["topic"]!.GetValue<string>();
        outputs.RefusedEditCount.Should().Be(2);
        outputs.RefusedEdits.Should().BeEquivalentTo(new[]
        {
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.NotUnique, "term"),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, refusedIndex, "not_found", refusedTopic),
        });

        var table = ClauseTable(bed, outputs);
        var rows = table["rows"]!.AsArray();
        rows.Should().HaveCount(bed.PlanEdits.Count);
        rows.Where(r => r!["status"]!.GetValue<string>() == "manual").Should().ContainSingle()
            .Which!["edit"]!.GetValue<int>().Should().Be(refusedIndex);
        rows[refusedIndex]!["code"]!.GetValue<string>().Should().Be("not_found");
        table["editsApplied"]!.GetValue<int>().Should().Be(bed.PlanEdits.Count - 1, "every other edit is applied");
        table["precheckRefused"]!.AsArray().Should().ContainSingle().Which!["code"]!.GetValue<string>().Should().Be(AgreementRefusalCodes.NotUnique);

        // The engine's own "Changes to make by hand" row is in the attorney's redline (the harness files the engine's file as is).
        Markup.Text(bed.UploadedBytes(outputs, NdaIntakeHarness.RedlineRole)).Should().Contain("by hand");
    }

    [Fact]
    public async Task NoClausePlanOrFileNameTextReachesTheLogsTheRunOrTheClauseTable()
    {
        var bed = new NdaBed(Nda02);
        var runId = await bed.RunToApprovalAsync();

        var secrets = bed.PlanEdits
            .SelectMany(e => new[] { "find", "after", "old", "replace", "insert", "comment" }.Select(k => e![k]?.GetValue<string>()))
            .Concat(JsonNode.Parse(bed.Fixture("clauses.json"))!["sections"]!.AsArray().Select(s => s!["text"]?.GetValue<string>()))
            .OfType<string>().Where(s => s.Length >= 16).Distinct().ToList();
        secrets.Should().NotBeEmpty();
        secrets.Add(Path.GetFileNameWithoutExtension(NdaBed.DraftFileName));

        var logs = bed.Run.Logs.AllText();
        var state = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState);
        var table = ClauseTable(bed, bed.Run.Run(runId).State.Outputs!).ToJsonString();
        var uploadPaths = string.Join("\n", bed.Uploads.Select(u => u.Path));
        foreach (var secret in secrets)
        {
            logs.Should().NotContain(secret);
            state.Should().NotContain(secret);
            table.Should().NotContain(secret);
            uploadPaths.Should().NotContain(secret, "the SPE upload path (which Graph and its logs see) is the run and the role only");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // FR-09 (c): a failed check
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFailedCheckHoldsTheRun_FilesNothing_AndSendsNothingForApproval()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();

        // The completion handler holds the run (task 014); nothing delivers a held run again until an administrator re-drives it.
        await bed.CompleteRedlineAsync(runId, check: "failed");

        var run = bed.Run.Run(runId);
        run.State.Held!.Code.Should().Be(IntakeEngineCodes.CheckFailed);
        run.State.Outputs.Should().BeNull();
        bed.Run.RequestStage().Should().NotBe(IntakeRequestStages.AwaitingApproval);
        bed.Run.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.DocumentEntity || w.Entity == NdaIntakeHarness.AnalysisEntity);
        bed.Uploads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("check-report.json", """{"ok": false, "checks": [{"name": "existing_revisions", "ok": false}]}""", IntakeEngineCodes.CheckFailed)]
    [InlineData("check-report.json", """{"ok": true, "checks": [{"name": "clean", "ok": false}]}""", IntakeEngineCodes.CheckFailed)]
    [InlineData("check-report.json", """{"ok": true, "checks": []}""", IntakeEngineCodes.CheckFailed)]
    [InlineData("refused-report.json", """{"engine": "ooxml_redline", "report_version": 1, "edits_total": 3, "edits_applied": 3, "refused": [], "bookmarks_refused": []}""", IntakeEngineCodes.ContractError)]
    [InlineData("refused-report.json", """{"engine": "ooxml_redline", "report_version": 1, "edits_total": 19, "edits_applied": 18, "refused": [{"edit": 0, "code": "made_up"}], "bookmarks_refused": []}""", IntakeEngineCodes.ContractError)]
    [InlineData("refused-report.json", """{"engine": "ooxml_redline", "report_version": 1, "edits_total": 19, "edits_applied": 19, "refused": [], "bookmarks_refused": []}""", IntakeEngineCodes.ContractError)]
    [InlineData("refused-report.json", """{"engine": "ooxml_redline", "report_version": 1, "edits_total": 19, "edits_applied": 19, "refused": [], "bookmarks_refused": [], "notes_total": 1, "notes_refused": []}""", IntakeEngineCodes.ContractError)]
    [InlineData("refused-report.json", """{"engine": "ooxml_redline", "report_version": 1, "edits_total": 19, "edits_applied": 19, "refused": [], "bookmarks_refused": [], "notes_total": 0, "notes_refused": [{"note": 0, "code": "para_not_found"}]}""", IntakeEngineCodes.ContractError)]
    public async Task AReportThatDoesNotHoldUpHoldsTheRunBeforeAnythingIsFiled(string file, string content, string code)
    {
        var bed = new NdaBed(Nda01);
        bed.Replace[file] = Encoding.UTF8.GetBytes(content);
        var runId = await bed.RunToRedlineAsync();

        await bed.CompleteRedlineAsync(runId, check: "passed");
        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(code);
        bed.Run.Run(runId).State.Outputs.Should().BeNull();
        bed.Uploads.Should().BeEmpty();
        bed.Run.RequestStage().Should().NotBe(IntakeRequestStages.AwaitingApproval);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // FR-07b / FR-07a: idempotent Persist and a resumed Analyse
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APersistInterruptedPartWay_ThenRedelivered_CompletesTheMissingRecordsAndCreatesNothingTwice()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.FailUploadOf = NdaIntakeHarness.CleanRole; // the third upload faults once: two documents exist, the rest do not

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed);
        bed.Run.Dataverse.Writes.Count(w => w.Entity == IntakeRunStore.DocumentEntity && w.Fields.ContainsKey("ownerid")).Should().Be(2);

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        var outputs = bed.Run.Run(runId).State.Outputs!;
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        CreatesOf(bed, IntakeRunStore.DocumentEntity).Should().BeEquivalentTo(outputs.DocumentIdsByRole.Values, "each document is created once");
        CreatesOf(bed, NdaIntakeHarness.AnalysisEntity).Should().ContainSingle();
        CreatesOf(bed, NdaIntakeHarness.AnalysisOutputEntity).Should().ContainSingle();
    }

    [Fact]
    public async Task PersistCalledAgainAfterItCompleted_CreatesNoSecondDocumentOrAnalysis_AndAnswersTheSameIds()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToApprovalAsync();
        var run = bed.Run.Run(runId);
        var writes = bed.Run.Dataverse.Writes.Count;
        var uploads = bed.Uploads.Count;

        var again = await bed.Harness.PersistAsync(bed.HarnessRequest(runId), run.State.Steps, CancellationToken.None);

        again.DocumentIdsByRole.Should().BeEquivalentTo(run.State.Outputs!.DocumentIdsByRole);
        again.ResultIdsByKind.Should().BeEquivalentTo(run.State.Outputs.ResultIdsByKind);
        bed.Run.Dataverse.Writes.Count.Should().Be(writes, "nothing is created or updated again");
        bed.Uploads.Count.Should().Be(uploads, "nothing is uploaded again");
    }

    [Fact]
    public async Task AResumeAfterTheEditPlanWasStoredDoesNotCallTheAiAgain()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.StartAsync();
        await bed.CompleteSegmentAsync(runId);
        bed.Run.Dataverse.CrashAfter(state => state.Steps.ContainsKey(NdaIntakeHarness.EditPlanStep));

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "the delivery crashed right after the plan was stored");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        bed.EditPlanRequests.Should().ContainSingle("a stored step never runs again (FR-07a)");
        bed.Run.Run(runId).State.Awaiting!.Step.Should().Be(IntakeEngineOperations.Redline);
    }

    [Fact]
    public async Task APlanStagedButWhoseHashTheRunNeverRecorded_IsNotTrusted_TheFacadeIsCalledAgain()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.StartAsync();
        await bed.CompleteSegmentAsync(runId);
        var refused = false;
        bed.Run.Dataverse.RunWriteHook = (state, _) =>
            !refused && state.Steps.ContainsKey(NdaIntakeHarness.EditPlanStep) && (refused = true) ? new TimeoutException("lost") : null;

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "the plan was staged but storing the step result failed");
        bed.Run.Run(runId).State.Steps.Should().NotContainKey(NdaIntakeHarness.EditPlanStep);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        bed.EditPlanRequests.Should().HaveCount(2, "a plan blob with no hash recorded on the run is never used: the step asks the facade again");
        var stored = bed.Run.Run(runId).State.Steps[NdaIntakeHarness.EditPlanStep].Reference;
        NdaIntakeHarness.RecordedPlanHash(runId, stored).Should().NotBeNull("the stored result records the plan's SHA-256");
        bed.Run.Run(runId).State.Awaiting!.Step.Should().Be(IntakeEngineOperations.Redline);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Review F1-2: BFF-owned target state, the plan's recorded hash, the draft from its recorded source only
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATargetBlobPlantedInStagingIsNeverRead_TheRunUsesItsOwnStoredTarget()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.Run.CreateRunAsync();
        var other = Guid.Parse("01500000-0000-4000-8000-0000000000e9");
        bed.Blobs.Seed(EngineBed.Container, $"{runId:D}/in/nda/target.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            version = 1,
            sourceDocumentId = other,
            sourceFileName = "planted.docx",
            outputDriveId = "drive-planted",
            containerFrom = "request",
        })));

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        await bed.CompleteSegmentAsync(runId);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        await bed.CompleteRedlineAsync(runId, check: "passed");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        bed.Run.Run(runId).State.Held.Should().BeNull();

        bed.Run.TextReader.Verify(r => r.LocateSourceAsync(other, It.IsAny<CancellationToken>()), Times.Never());
        bed.Uploads.Should().HaveCount(3).And.OnlyContain(u => u.DriveId == NdaBed.DraftDrive);
        bed.EditPlanRequests.Single().FileName.Should().Be(NdaBed.DraftFileName);
        var target = bed.Run.Run(runId).State.Steps[NdaIntakeHarness.TargetStep];
        target.Reference.Should().Be($"doc={IntakeRunTestBed.DocumentId:D};from=request;drive={Uri.EscapeDataString(NdaBed.DraftDrive)}");
    }

    [Fact]
    public async Task AStoredTargetWhoseDraftIsNoLongerTheRequestsContentHoldsTheStep()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.StartAsync();
        await bed.CompleteSegmentAsync(runId);
        var request = bed.HarnessRequest(runId) with
        {
            Content = [new IntakeContentReference { DocumentId = Guid.Parse("01500000-0000-4000-8000-0000000000e8") }],
        };

        var outcome = await bed.Harness.RunStepAsync(
            bed.Harness.Steps.Single(s => s.Name == NdaIntakeHarness.EditPlanStep), request, bed.Run.Run(runId).State.Steps, CancellationToken.None);

        outcome.Kind.Should().Be(IntakeHarnessStepOutcomeKind.Held);
        outcome.HoldCode.Should().Be(IntakeRunCodes.HarnessContract);
        bed.EditPlanRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ADraftThatIsGoneByTheOutputsStepHoldsTheRun_NothingIsFiled()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.SourceGone = true;

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.SourceUnavailable);
        bed.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task ADraftThatMovedSinceTheTargetStepHoldsTheRun_NothingIsFiled()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.SourceDrive = "drive:" + NdaBed.OtherContainer;

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.OutputContainerRefused);
        bed.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task APlanBlobChangedAfterItsHashWasRecordedHoldsTheRun_NothingIsFiled()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        var blob = bed.Run.Run(runId).State.Steps[NdaIntakeHarness.EditPlanStep].Reference;
        var tampered = JsonNode.Parse(bed.Blobs.Get(EngineBed.Container, blob)!.Content)!;
        tampered["editCount"] = 0;
        bed.Blobs.Seed(EngineBed.Container, blob, Encoding.UTF8.GetBytes(tampered.ToJsonString()));

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.PlanIntegrity);
        bed.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task APlanBlobPlantedAtTheContentAddressBeforeTheStepHoldsTheRun()
    {
        // The plan's blob name is the run plus the SHA-256 of its bytes; a first bed learns it, a second plants other bytes there.
        var learn = new NdaBed(Nda01);
        var learnedRun = await learn.RunToRedlineAsync();
        var name = learn.Run.Run(learnedRun).State.Steps[NdaIntakeHarness.EditPlanStep].Reference;

        var bed = new NdaBed(Nda01);
        var runId = await bed.StartAsync();
        runId.Should().Be(learnedRun, "the run id is deterministic for the same request and pass");
        await bed.CompleteSegmentAsync(runId);
        bed.Blobs.Seed(EngineBed.Container, name, Encoding.UTF8.GetBytes("""{"version":1,"planJson":"{}"}"""));

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.PlanIntegrity);
        bed.Requests.Should().ContainSingle("the redline is never dispatched with a plan that is not the facade's");
    }

    [Theory]
    [InlineData(AgreementAiException.BindingMissing)]
    [InlineData(AgreementAiException.PlanInvalid)]
    public async Task AnEditPlanRefusalThatARetryCannotChangeHoldsWithItsCode_WithoutRepeatingTheAiCall(string reason)
    {
        var bed = new NdaBed(Nda01) { AiRefusal = reason };
        var runId = await bed.StartAsync();
        await bed.CompleteSegmentAsync(runId);

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(reason);
        bed.EditPlanRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task AnEditPlanCompletionFaultIsRetried_NotHeld()
    {
        var bed = new NdaBed(Nda01) { AiRefusal = AgreementAiException.CompletionFailed };
        var runId = await bed.StartAsync();
        await bed.CompleteSegmentAsync(runId);

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed);

        bed.Run.Run(runId).State.Held.Should().BeNull("a failed model call may succeed on the next delivery");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Review F1-4: a row already at one of the run's ids is checked for provenance and never adopted
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("created-by-a-person")]
    [InlineData("another-request")]
    [InlineData("another-drive")]
    [InlineData("an-item-this-run-did-not-upload")]
    [InlineData("an-item-with-the-wrong-name")]
    [InlineData("an-item-uploaded-by-a-person")]
    [InlineData("not-restricted")]
    [InlineData("restricted-without-its-own-narrowing-record")]
    public async Task ADocumentPlantedAtAnOutputsIdHoldsTheRun_NothingIsFiled(string planted)
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        var id = PlantExternalOutput(
            bed, runId, restricted: planted != "not-restricted", record: planted != "restricted-without-its-own-narrowing-record",
            createdBy: planted == "created-by-a-person" ? NdaBed.PersonUserId : NdaBed.BffUserId,
            request: planted == "another-request" ? Guid.Parse("01500000-0000-4000-8000-0000000000e7") : IntakeRunTestBed.RequestId,
            drive: planted == "another-drive" ? "drive:" + NdaBed.OtherContainer : NdaBed.DraftDrive);
        var uploadName = $"{runId:N}_{NdaIntakeHarness.ExternalRole}.docx";
        switch (planted)
        {
            case "an-item-this-run-did-not-upload":
                break; // no item at all
            case "an-item-with-the-wrong-name":
                bed.Uploads.Add((NdaBed.DraftDrive, "not-this-runs-name.docx", PlantedItem, Array.Empty<byte>()));
                break;
            case "an-item-uploaded-by-a-person":
                bed.Uploads.Add((NdaBed.DraftDrive, uploadName, PlantedItem, Array.Empty<byte>()));
                bed.ItemsUploadedByAPerson.Add(PlantedItem);
                break;
            default:
                // Every other case points at an item that IS this run's upload for the role, so only the named difference refuses.
                bed.Uploads.Add((NdaBed.DraftDrive, uploadName, PlantedItem, Array.Empty<byte>()));
                if (planted == "another-drive")
                {
                    bed.Uploads.Add(("drive:" + NdaBed.OtherContainer, uploadName, PlantedItem, Array.Empty<byte>()));
                }

                break;
        }

        var uploads = bed.Uploads.Count;
        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.ExistingRecordRefused);
        bed.Uploads.Should().HaveCount(uploads, "nothing is uploaded");
        bed.Run.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.DocumentEntity || w.Entity == NdaIntakeHarness.AnalysisEntity);
        bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, id).Contains("sprk_hasfile").Should().BeFalse("the planted row is left as it is");
    }

    [Theory]
    [InlineData("an-item-with-the-wrong-name")]
    [InlineData("an-item-uploaded-by-a-person")]
    [InlineData("not-restricted")]
    [InlineData("an-own-restricted-without-the-until-return-marker")] // task 021b: a person's narrowing is not the harness's hold
    public async Task ADocumentPlantedAfterTheOutputsStepWithoutProvenance_IsNotAdoptedOrUpdatedByPersist(string planted)
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.Run.Dataverse.CrashAfter(state => state.Steps.ContainsKey(NdaIntakeHarness.OutputsStep));
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "the delivery crashed right after the outputs step was stored");
        var id = PlantExternalOutput(
            bed, runId, restricted: planted != "not-restricted", untilReturn: planted != "an-own-restricted-without-the-until-return-marker");
        var uploadName = planted == "an-item-with-the-wrong-name" ? "not-this-runs-name.docx" : $"{runId:N}_{NdaIntakeHarness.ExternalRole}.docx";
        bed.Uploads.Add((NdaBed.DraftDrive, uploadName, PlantedItem, Array.Empty<byte>()));
        if (planted == "an-item-uploaded-by-a-person")
        {
            bed.ItemsUploadedByAPerson.Add(PlantedItem);
        }

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "Persist refuses the row and the delivery fails (retried, then held)");

        bed.Run.Run(runId).State.Outputs.Should().BeNull();
        bed.Run.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.DocumentEntity && w.Id == id, "the row is not updated");
        bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, id).Contains("sprk_hasfile").Should().BeFalse();
    }

    [Fact]
    public async Task ADocumentThisRunCreatedWhoseFileStepWasInterrupted_IsAdoptedAndUpdated_NotCreatedASecondTime_AndStaysRestricted()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        // What an interrupted earlier delivery leaves: this run's row at the id (BFF-created, this request, the decided drive, its own
        // upload), Restricted, with no file metadata yet.
        var id = PlantExternalOutput(bed, runId);
        bed.Uploads.Add((NdaBed.DraftDrive, $"{runId:N}_{NdaIntakeHarness.ExternalRole}.docx", PlantedItem, Array.Empty<byte>()));

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        var outputs = bed.Run.Run(runId).State.Outputs!;
        bed.Run.Run(runId).State.Held.Should().BeNull();
        outputs.DocumentIdsByRole[NdaIntakeHarness.ExternalRole].Should().Be(id, "the row at the deterministic id is the output");
        CreatesOf(bed, IntakeRunStore.DocumentEntity).Should().BeEquivalentTo(
            outputs.DocumentIdsByRole.Where(r => r.Key != NdaIntakeHarness.ExternalRole).Select(r => r.Value),
            "the other two are created once; the adopted row is not created a second time");
        bed.Run.Dataverse.Writes.Where(w => w.Entity == IntakeRunStore.DocumentEntity && w.Id == id).Should().ContainSingle()
            .Which.Fields["sprk_hasfile"].Should().Be(true, "the adopted row gets its file metadata in one update");
        bed.Uploads.Count(u => u.Path.EndsWith($"_{NdaIntakeHarness.ExternalRole}.docx", StringComparison.Ordinal))
            .Should().Be(1, "no second item is uploaded for the adopted row");

        var row = bed.Run.Dataverse.Get(IntakeRunStore.DocumentEntity, id);
        row.GetAttributeValue<bool>("sprk_hasfile").Should().BeTrue();
        row.GetAttributeValue<OptionSetValue>("sprk_accesspermission").Value.Should().Be(InheritedAccessPermission.Restricted);
        (await ExternalReasonAsync(row)).Should().Be(DocumentNarrowingReason.OwnRestricted, "the adopted output is still hidden from the requester");
    }

    private const string PlantedItem = "item:planted";

    /// <summary>
    /// Seeds a document row at the external output's deterministic id as an earlier delivery of this run leaves it (BFF-created, this
    /// request, the decided drive, Restricted with its own-narrowing record, no file metadata), or as the named difference makes it.
    /// </summary>
    private static Guid PlantExternalOutput(
        NdaBed bed, Guid runId, bool restricted = true, bool record = true, bool untilReturn = true, Guid? createdBy = null, Guid? request = null, string? drive = null)
    {
        var id = NdaIntakeHarness.DeterministicId(runId, "document:" + NdaIntakeHarness.ExternalRole);
        var row = new Entity(IntakeRunStore.DocumentEntity, id)
        {
            ["createdby"] = new EntityReference("systemuser", createdBy ?? NdaBed.BffUserId),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, request ?? IntakeRunTestBed.RequestId),
            ["sprk_graphdriveid"] = drive ?? NdaBed.DraftDrive,
            ["sprk_graphitemid"] = PlantedItem,
        };
        if (restricted)
        {
            row["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Restricted);
            if (record)
            {
                // Task 021b: the shape RestrictUntilReturn writes (the until-return hold), or a plain own narrowing a person could set.
                var create = new CreateDocumentRequest { Name = "planted", ContainerId = NdaBed.DraftDrive };
                NdaIntakeHarness.RestrictUntilReturn(create);
                row["sprk_accessinheritance"] = untilReturn
                    ? create.AccessInheritanceRecord!
                    : Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing(InheritedAccessPermission.Restricted).Serialize();
            }
        }

        bed.Run.Dataverse.Seed(row);
        return id;
    }

    [Theory]
    [InlineData(NdaIntakeHarness.AnalysisEntity, "analysis")]
    [InlineData(NdaIntakeHarness.AnalysisOutputEntity, "clause-table")]
    public async Task AnAnalysisRowPlantedAtTheRunsIdHoldsTheRun_NothingIsFiled(string table, string role)
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.Run.Dataverse.Seed(new Entity(table, NdaIntakeHarness.DeterministicId(runId, role))
        {
            ["createdby"] = new EntityReference("systemuser", NdaBed.PersonUserId),
            ["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            ["sprk_documentid"] = new EntityReference(IntakeRunStore.DocumentEntity, IntakeRunTestBed.DocumentId),
            ["sprk_analysisid"] = new EntityReference(NdaIntakeHarness.AnalysisEntity, NdaIntakeHarness.DeterministicId(runId, "analysis")),
        });

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.ExistingRecordRefused);
        bed.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task ARowPlantedAfterTheOutputsStep_IsNotAdoptedByPersist()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.Run.Dataverse.CrashAfter(state => state.Steps.ContainsKey(NdaIntakeHarness.OutputsStep));
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "the delivery crashed right after the outputs step was stored");
        var analysisId = NdaIntakeHarness.DeterministicId(runId, "analysis");
        bed.Run.Dataverse.Seed(new Entity(NdaIntakeHarness.AnalysisEntity, analysisId)
        {
            ["createdby"] = new EntityReference("systemuser", NdaBed.PersonUserId),
            ["sprk_regardingservicerequest"] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            ["sprk_documentid"] = new EntityReference(IntakeRunStore.DocumentEntity, IntakeRunTestBed.DocumentId),
        });

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "Persist refuses the row and the delivery fails (retried, then held)");

        bed.Run.Run(runId).State.Outputs.Should().BeNull();
        bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisEntity, analysisId).GetAttributeValue<EntityReference>("createdby").Id
            .Should().Be(NdaBed.PersonUserId, "the planted row is left as it is");
        CreatesOf(bed, NdaIntakeHarness.AnalysisOutputEntity).Should().BeEmpty("no clause table is filed under a row this run did not write");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The output container (owner decision 2026-12-01, item 3)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhenTheRequestsContainerCannotBeVerified_TheOutputsGoToTheDraftsOwnDrive()
    {
        var bed = new NdaBed(Nda01)
        {
            Container = _ => throw new SdapProblemException(RecordContainerResolver.AncestorUnverifiableCode, "Cannot resolve", statusCode: 409),
        };

        var runId = await bed.RunToApprovalAsync();

        bed.Uploads.Should().HaveCount(3).And.OnlyContain(u => u.DriveId == NdaBed.DraftDrive);
    }

    [Fact]
    public async Task WhenTheRequestResolvesToNoContainer_TheOutputsGoToTheDraftsOwnDrive()
    {
        var bed = new NdaBed(Nda01) { Container = _ => new ContainerDecision(ContainerDecisionOutcome.Unresolved, null) };

        await bed.RunToApprovalAsync();

        bed.Uploads.Should().HaveCount(3).And.OnlyContain(u => u.DriveId == NdaBed.DraftDrive);
    }

    [Theory]
    [InlineData("fail-closed")]
    [InlineData("secure_record_container_missing")]
    [InlineData("container_ancestor_ambiguous")]
    public async Task ARefusedContainerHoldsTheRunBeforeAnythingIsSent(string refusal)
    {
        var bed = new NdaBed(Nda01)
        {
            Container = _ => refusal == "fail-closed"
                ? new ContainerDecision(ContainerDecisionOutcome.FailClosed, null)
                : throw new SdapProblemException(refusal, "Refused", statusCode: refusal == "secure_record_container_missing" ? 403 : 409),
        };

        var runId = await bed.Run.CreateRunAsync();
        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.OutputContainerRefused);
        bed.Requests.Should().BeEmpty("nothing is staged or sent to the engine");
        bed.Blobs.Names.Should().BeEmpty();
    }

    [Theory]
    [InlineData("draft-secure")]
    [InlineData("draft-fail-closed")]
    [InlineData("draft-refused")]
    [InlineData("draft-in-another-container")]
    [InlineData("request-in-another-container")]
    public async Task ADraftDecisionThatIsSecureRefusedOrDisagreesHoldsTheRunBeforeAnythingIsSent(string decision)
    {
        var bed = new NdaBed(Nda01);
        switch (decision)
        {
            case "draft-secure":
                bed.DraftContainer = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, NdaBed.DraftContainerId);
                break;
            case "draft-fail-closed":
                bed.DraftContainer = _ => new ContainerDecision(ContainerDecisionOutcome.FailClosed, null);
                break;
            case "draft-refused":
                // Not the unverifiable refusal: that one is excused for a draft held only by this run's request (below).
                bed.DraftContainer = _ => throw new SdapProblemException(RecordContainerResolver.AncestorAmbiguousCode, "Cannot resolve", statusCode: 409);
                break;
            case "draft-in-another-container":
                bed.DraftContainer = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, NdaBed.OtherContainer);
                break;
            default:
                bed.Container = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, NdaBed.OtherContainer);
                break;
        }

        var runId = await bed.Run.CreateRunAsync();
        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.OutputContainerRefused);
        bed.Requests.Should().BeEmpty("nothing is staged or sent to the engine");
        bed.Blobs.Names.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // A Front Door draft is filed on the run's own request through sprk_relatedservicerequest, and the resolver HOLDS that column on
    // a document (container_ancestor_unverifiable; pinned against the real resolver in ChildRecordContainerResolutionTests.IntakeDraft).
    // The refusal is excused for the DRAFT's decision only when the stored row shows that one link and nothing else; the request's
    // own decision is then the authority and must be a positive one.
    // ---------------------------------------------------------------------------------------------------------------------------

    private static ContainerDecision DraftHeldUnverifiable(Guid _) =>
        throw new SdapProblemException(RecordContainerResolver.AncestorUnverifiableCode, "Cannot resolve", statusCode: 409);

    private static async Task AssertHeldBeforeAnythingIsSentAsync(NdaBed bed)
    {
        var runId = await bed.Run.CreateRunAsync();
        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.OutputContainerRefused);
        bed.Requests.Should().BeEmpty("nothing is staged or sent to the engine");
        bed.Blobs.Names.Should().BeEmpty();
    }

    [Fact]
    public async Task ADraftHeldOnlyByThisRunsRequest_IsExcused_AndTheOutputsGoToTheDraftsDrive()
    {
        var bed = new NdaBed(Nda01) { DraftContainer = DraftHeldUnverifiable };

        await bed.RunToApprovalAsync();

        bed.Uploads.Should().HaveCount(3).And.OnlyContain(u => u.DriveId == NdaBed.DraftDrive);
    }

    [Fact]
    public async Task ADraftHeldOnlyByThisRunsRequest_WhenTheRequestDecidesAnotherDrive_HoldsTheRun()
    {
        var bed = new NdaBed(Nda01)
        {
            DraftContainer = DraftHeldUnverifiable,
            Container = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, NdaBed.OtherContainer),
        };

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    [Theory]
    [InlineData("unverifiable")]
    [InlineData("refused")]
    [InlineData("unresolved")]
    [InlineData("fail-closed")]
    public async Task ADraftHeldOnlyByThisRunsRequest_WhenTheRequestIsNotPositivelyDecided_HoldsTheRun(string request)
    {
        var bed = new NdaBed(Nda01)
        {
            DraftContainer = DraftHeldUnverifiable,
            Container = _ => request switch
            {
                "unverifiable" => throw new SdapProblemException(RecordContainerResolver.AncestorUnverifiableCode, "Cannot resolve", statusCode: 409),
                "refused" => throw new SdapProblemException(RecordContainerResolver.AncestorAmbiguousCode, "Refused", statusCode: 409),
                "unresolved" => new ContainerDecision(ContainerDecisionOutcome.Unresolved, null),
                _ => new ContainerDecision(ContainerDecisionOutcome.FailClosed, null),
            },
        };

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    /// <summary>Every column a document can link a record through, other than the one the run's request uses (derived, not listed).</summary>
    public static TheoryData<string, string?> EveryOtherDocumentLink()
    {
        var data = new TheoryData<string, string?>();
        foreach (var link in DocumentLinkFields.All.Where(f => f.LogicalName != IntakeRunStore.DocumentRequest))
        {
            data.Add(link.LogicalName, link.TargetEntityLogicalName);
        }

        data.Add("sprk_parentdocument", IntakeRunStore.DocumentEntity);
        data.Add("sprk_canonicaldocument", IntakeRunStore.DocumentEntity);
        data.Add("sprk_regardingrecordid", null); // the id-only polymorphic pair
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryOtherDocumentLink))]
    public async Task ADraftHeldByThisRunsRequestAndAnyOtherLink_IsNotExcused_AndHoldsTheRun(string column, string? target)
    {
        var bed = new NdaBed(Nda01) { DraftContainer = DraftHeldUnverifiable };
        bed.SetDraftColumn(column, target is null ? Guid.NewGuid().ToString() : (object)new EntityReference(target, Guid.NewGuid()));

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    /// <summary>
    /// The target step alone, run directly: the orchestrator's own content gate (the draft must be filed on the request) pre-empts a
    /// draft filed elsewhere, so the harness's own check is exercised here, as defence in depth.
    /// </summary>
    private static async Task AssertTargetStepHeldAsync(NdaBed bed)
    {
        var outcome = await bed.Harness.RunStepAsync(
            bed.Harness.Steps[0], bed.HarnessRequest(Guid.NewGuid()), new Dictionary<string, IntakeHarnessResultReference>(), CancellationToken.None);

        outcome.Kind.Should().Be(IntakeHarnessStepOutcomeKind.Held);
        outcome.HoldCode.Should().Be(NdaIntakeCodes.OutputContainerRefused);
        bed.Requests.Should().BeEmpty("nothing is staged or sent to the engine");
    }

    [Theory]
    [InlineData("another-request")]
    [InlineData("no-request")]
    [InlineData("request-link-wrong-table")]
    public async Task ADraftNotFiledOnThisRunsRequestAlone_IsNotExcused_AndHoldsTheTargetStep(string filing)
    {
        var bed = new NdaBed(Nda01) { DraftContainer = DraftHeldUnverifiable };
        bed.SetDraftColumn(
            IntakeRunStore.DocumentRequest,
            filing switch
            {
                "another-request" => new EntityReference(IntakeRunStore.RequestEntity, NdaBed.OtherRequestId),
                "request-link-wrong-table" => new EntityReference("sprk_matter", IntakeRunTestBed.RequestId),
                _ => null,
            });

        await AssertTargetStepHeldAsync(bed);
    }

    [Theory]
    [InlineData("secure")]
    [InlineData("flag-absent")]
    public async Task ADraftWhoseOwnSecureFlagIsSetOrUnreadable_IsNotExcused_AndHoldsTheRun(string flag)
    {
        var bed = new NdaBed(Nda01) { DraftContainer = DraftHeldUnverifiable, DocumentIsSecurable = true };
        if (flag == "secure")
        {
            bed.SetDraftColumn("sprk_issecure", true);
            bed.SetDraftColumn("sprk_containerid", NdaBed.OtherContainer);
        }

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    [Fact]
    public async Task ADraftHeldOnlyByThisRunsRequest_WhoseOwnFlagIsNotSecure_IsExcused()
    {
        var bed = new NdaBed(Nda01) { DraftContainer = DraftHeldUnverifiable, DocumentIsSecurable = true };
        bed.SetDraftColumn("sprk_issecure", false);

        await bed.RunToApprovalAsync();

        bed.Uploads.Should().HaveCount(3).And.OnlyContain(u => u.DriveId == NdaBed.DraftDrive);
    }

    [Theory]
    [InlineData("container_ancestor_ambiguous", 409)]
    [InlineData("container_ancestor_stale", 409)]
    [InlineData("container_ancestor_unresolved", 409)]
    [InlineData("container_record_not_found", 404)]
    [InlineData("secure_record_container_missing", 403)]
    public async Task AnotherRefusalOfTheDraft_IsNotExcused_EvenWhenItIsHeldOnlyByThisRunsRequest(string code, int status)
    {
        var bed = new NdaBed(Nda01)
        {
            DraftContainer = _ => throw new SdapProblemException(code, "Refused", statusCode: status),
        };

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    [Fact]
    public async Task AFaultReadingTheDraftsRow_IsRetried_NotHeld()
    {
        var bed = new NdaBed(Nda01) { DraftContainer = DraftHeldUnverifiable };
        bed.Run.Dataverse.Mock
            .Setup(s => s.RetrieveAsync(
                IntakeRunStore.DocumentEntity, IntakeRunTestBed.DocumentId,
                It.Is<string[]>(c => c.Contains("sprk_matter") && c.Contains(IntakeRunStore.DocumentRequest)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Dataverse timed out"));
        var runId = await bed.Run.CreateRunAsync();

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed);

        bed.Run.Run(runId).State.Held.Should().BeNull("a transient fault is retried, never turned into a hold");
    }

    // The same, end to end through the REAL resolver (only Dataverse rows are doubled): the draft is filed on its request, so the
    // resolver holds it, the harness excuses that, and the request's own resolution decides.

    [Fact]
    public async Task ADraftFiledOnItsRequest_ThroughTheRealResolver_ProceedsOnTheRequestsDecision()
    {
        var bed = new NdaBed(Nda01);
        bed.UseRealContainers();

        await bed.RunToApprovalAsync();

        bed.Uploads.Should().HaveCount(3).And.OnlyContain(u => u.DriveId == NdaBed.DraftDrive);
    }

    [Fact]
    public async Task ADraftFiledOnItsRequest_WhenTheRequestRegardsASecureMatterOnAnotherDrive_HoldsThroughTheRealResolver()
    {
        var bed = new NdaBed(Nda01);
        bed.UseRealContainers(secureMatterContainer: NdaBed.OtherContainer);

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    [Fact]
    public async Task ADraftWithASecondLink_ThroughTheRealResolver_HoldsTheRun()
    {
        var bed = new NdaBed(Nda01);
        bed.UseRealContainers();
        bed.SetDraftColumn("sprk_matter", new EntityReference("sprk_matter", NdaBed.MatterId));

        await AssertHeldBeforeAnythingIsSentAsync(bed);
    }

    [Fact]
    public async Task ADraftFiledOnAnotherRequest_ThroughTheRealResolver_HoldsTheTargetStep()
    {
        var bed = new NdaBed(Nda01);
        bed.UseRealContainers();
        bed.SetDraftColumn(IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, NdaBed.OtherRequestId));

        await AssertTargetStepHeldAsync(bed);
    }

    [Fact]
    public async Task AContainerDecisionThatChangesAfterTheTargetStepHoldsTheRunBeforePersist()
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.Container = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, NdaBed.OtherContainer);

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.OutputContainerRefused);
        bed.Uploads.Should().BeEmpty("the container is decided again before anything is filed");
    }

    [Fact]
    public async Task ATransientContainerFaultIsRetried_NotHeld()
    {
        var bed = new NdaBed(Nda01)
        {
            Container = _ => throw new SdapProblemException("container_ancestor_unresolved", "Try again", statusCode: 503),
        };
        var runId = await bed.Run.CreateRunAsync();

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed);

        bed.Run.Run(runId).State.Held.Should().BeNull("a 503 is retryable");
    }

    [Theory]
    [InlineData("draft.pdf", NdaIntakeCodes.SourceNotDocx)]
    [InlineData(null, NdaIntakeCodes.SourceUnavailable)]
    public async Task ADraftThatIsNotAUsableDocxHoldsTheRun(string? fileName, string code)
    {
        var bed = new NdaBed(Nda01) { SourceFileName = fileName };
        var runId = await bed.Run.CreateRunAsync();

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(code);
        bed.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IntakeRunStore.DocumentEntity)]
    [InlineData(NdaIntakeHarness.AnalysisEntity)]
    public async Task OutputsOrAnAnalysisWithNoOwnerHoldTheRunBeforePersist(string refusedFor)
    {
        var bed = new NdaBed(Nda01);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.Run.Ownership
            .Setup(o => o.ResolveOwnerAsync(
                It.Is<RecordOwnershipContext>(c => c.ChildEntityLogicalName == refusedFor), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "record_owner_unresolved", "test"));

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(NdaIntakeCodes.OwnerUnresolved);
        bed.Uploads.Should().BeEmpty("nothing is filed when any output row would have no owner");
        bed.Run.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.DocumentEntity || w.Entity == NdaIntakeHarness.AnalysisEntity);
    }

    [Fact]
    public async Task TheAiKillSwitchHoldsTheRunAtTheEditPlan()
    {
        var bed = new NdaBed(Nda01) { AiDisabled = true };
        var runId = await bed.StartAsync();
        await bed.CompleteSegmentAsync(runId);

        await bed.Advance(runId);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(IntakeRunCodes.AiDisabled);
        bed.Requests.Should().ContainSingle("the redline is never dispatched");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Task 015b: the one rewrite of every refused edit (repair-plan)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nda01_APrecheckRefusalOnAListedParaTravelsAsANoteFromTheFirstPass_OneOnAnUnlistedParaDoesNot()
    {
        var bed = new NdaBed(Nda01)
        {
            FirstPass = "precheck-first",
            PrecheckRefused = [NoteRefusal(Nda01, "precheck-first", 4), UnlistedRefusal(9)],
        };

        var runId = await bed.RunToApprovalAsync();

        JsonNode.DeepEquals(bed.StagedRedlinePlan(runId, 1), JsonNode.Parse(bed.Fixture("precheck-first", "plan.json")))
            .Should().BeTrue("the first pass sends the plan plus one note for the refusal whose para is a key of the closed list, none for the other");
        bed.Run.Run(runId).State.Held.Should().BeNull();
        bed.UploadedBytes(bed.Run.Run(runId).State.Outputs!, NdaIntakeHarness.RedlineRole)
            .Should().Equal(bed.Fixture("precheck-first", "redline-internal.docx"), "the first-pass outputs carry the note's by-hand comment");

        // Both pre-check refusals go to the one rewrite, numbered after the first plan's edits (N1 + j).
        var replan = bed.ReplanRequests.Should().ContainSingle().Subject;
        replan.RefusedEdits.Select(r => (r.Index, r.Code)).Should().Equal((19, AgreementRefusalCodes.NotFound), (20, AgreementRefusalCodes.NotFound));
        replan.RefusedEdits.Should().OnlyContain(r => r.Content != null, "the pre-check refusals' content is kept in the plan blob for the rewrite");
        JsonNode.DeepEquals(JsonNode.Parse(replan.KeptPlanJson), JsonNode.Parse(bed.PlanJson)).Should().BeTrue("the engine refused nothing");
        replan.SegmentationJson.Should().Be(Encoding.UTF8.GetString(bed.Fixture("clauses.json")));
        bed.Run.Run(runId).State.Steps[NdaIntakeHarness.RepairPlanStep].Reference.Should().Be("no_rewrite");
    }

    [Fact]
    public async Task Nda02_AnEngineRefusalGetsExactlyOneRewriteCall_AgainstTheKeptPlan_AndTheRepairPlanIsStoredContentAddressed()
    {
        var bed = new NdaBed(Nda02);
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);

        var runId = await bed.RunToApprovalAsync();

        var replan = bed.ReplanRequests.Should().ContainSingle("exactly one rewrite call").Subject;
        var refused = replan.RefusedEdits.Should().ContainSingle().Subject;
        (refused.Index, refused.Code).Should().Be((19, "not_found"), "an engine refusal keeps its plan index");
        refused.Content!.Para.Should().Be(bed.PlanEdits[19]!["para"]!.GetValue<string>());
        JsonNode.Parse(replan.KeptPlanJson)!["edits"]!.AsArray().Should().HaveCount(19, "the refused edit is removed from the kept plan");

        var stored = bed.Run.Run(runId).State.Steps[NdaIntakeHarness.RepairPlanStep];
        stored.Kind.Should().Be(NdaIntakeHarness.RepairPlanKind);
        var sha = NdaIntakeHarness.RecordedPlanHash(runId, NdaIntakeHarness.RepairPlanBlobName, stored.Reference);
        sha.Should().NotBeNull("the reference is this run's content-addressed repair plan blob");
        var blob = bed.Blobs.Get(EngineBed.Container, stored.Reference)!.Content;
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(blob)).ToLowerInvariant().Should().Be(sha);
        var repair = JsonNode.Parse(blob)!;
        JsonNode.DeepEquals(JsonNode.Parse(repair["planJson"]!.GetValue<string>()), JsonNode.Parse(bed.PlanWithoutNotes("repair-placed"))).Should().BeTrue();
        repair["replaced"]!.AsArray().Select(i => i!.GetValue<int>()).Should().Equal(19);
        repair["stillRefused"]!.AsArray().Should().BeEmpty();
    }

    [Fact]
    public async Task AResumeOrRedeliveryAfterTheRepairPlanWasStored_MakesNoSecondRewriteCall()
    {
        var bed = new NdaBed(Nda02);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        bed.Run.Dataverse.CrashAfter(state => state.Steps.ContainsKey(NdaIntakeHarness.RepairPlanStep));

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed, "the delivery crashed right after the repair plan was stored");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed, "a redelivery of the finished run");

        bed.ReplanRequests.Should().ContainSingle("a stored repair plan is never computed again");
        bed.Run.Run(runId).State.Outputs.Should().NotBeNull();
    }

    [Theory]
    [InlineData("binding", "repair_skipped:" + AgreementAiException.BindingMissing)]
    [InlineData("plan", "repair_skipped:" + AgreementAiException.PlanInvalid)]
    [InlineData("disabled", "repair_skipped:disabled")]
    [InlineData("request", "repair_skipped:request_invalid")]
    [InlineData("output", "repair_skipped:output_invalid")]
    public async Task ARewriteAnswerARetryCannotChangeSkipsTheRepair_TheFirstPassOutputsStand_AndTheRunIsNotHeld(string fault, string token)
    {
        var bed = new NdaBed(Nda02)
        {
            ReplanFault = fault switch
            {
                "binding" => new AgreementAiException(AgreementAiException.BindingMissing, ConsumerTypes.AgreementEditReplan, "refused"),
                "plan" => new AgreementAiException(AgreementAiException.PlanInvalid, ConsumerTypes.AgreementEditReplan, "refused"),
                "disabled" => new FeatureDisabledException("ai", "off"),
                "output" => new AgreementAiException(AgreementAiException.OutputInvalid, ConsumerTypes.AgreementEditReplan, "refused"),
                _ => new ArgumentException("refused before the model call"),
            },
        };

        var runId = await bed.RunToApprovalAsync();

        var run = bed.Run.Run(runId);
        run.State.Held.Should().BeNull("refused edits never hold the run");
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        run.State.Steps[NdaIntakeHarness.RepairPlanStep].Reference.Should().Be(token);
        bed.ReplanRequests.Should().ContainSingle("the answer is recorded, never asked again");
        run.State.Steps[NdaIntakeHarness.RepairStep].Kind.Should().Be(NdaIntakeHarness.RepairNotNeededKind, "redline.repair completes without a dispatch");
        bed.UploadedBytes(run.State.Outputs!, NdaIntakeHarness.RedlineRole).Should().Equal(bed.Fixture("redline-internal.docx"), "the first-pass outputs stand");
        bed.Requests.Count(r => r.Job.JobType == IntakeEngineJobTypes.Request).Should().Be(2, "segment and redline only; no repair pass");
    }

    [Fact]
    public async Task ATransientRewriteFaultIsRetried_NotHeld()
    {
        var bed = new NdaBed(Nda02)
        {
            ReplanFault = new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementEditReplan, "failed"),
            ReplanFaultOnce = true,
        };
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Failed);
        bed.Run.Run(runId).State.Held.Should().BeNull("a failed model call may succeed on the next delivery");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        bed.ReplanRequests.Should().HaveCount(2, "the failed call produced nothing; the retry is the one rewrite");
        bed.Run.Run(runId).State.Outputs.Should().NotBeNull();
    }

    [Fact]
    public async Task ARewriteFaultOnEveryDelivery_IsRetriedUntilTheLast_ThenSkipsTheRepair_AndTheRunIsNeverHeld()
    {
        var bed = new NdaBed(Nda02)
        {
            ReplanFault = new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementEditReplan, "failed"),
        };
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");

        for (var delivery = 1; delivery < 5; delivery++)
        {
            (await bed.Advance(runId, delivery)).Status.Should().Be(JobStatus.Failed, $"delivery {delivery} retries");
            bed.Run.Run(runId).State.Held.Should().BeNull();
            bed.Run.Run(runId).State.Steps.Should().NotContainKey(NdaIntakeHarness.RepairPlanStep, "nothing is recorded before the last delivery");
        }

        (await bed.Advance(runId, 5)).Status.Should().Be(JobStatus.Completed, "the last delivery has no retry left");

        var run = bed.Run.Run(runId);
        run.State.Held.Should().BeNull("a fault in an optional repair never holds the run");
        run.State.Steps[NdaIntakeHarness.RepairPlanStep].Reference.Should().Be("repair_skipped:completion_failed");
        bed.ReplanRequests.Should().HaveCount(5, "one call per delivery, no more");
        bed.UploadedBytes(run.State.Outputs!, NdaIntakeHarness.RedlineRole).Should().Equal(bed.Fixture("redline-internal.docx"), "the first-pass outputs stand");
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task AnUnrelatedFault_OnTheLastDelivery_StillHoldsAsBefore_OnlyTheRewriteHasAnOutcomeToFallBackTo()
    {
        var bed = new NdaBed(Nda02) { ReplanFault = new InvalidOperationException("a bug") };
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");

        await bed.Advance(runId, 5);

        bed.Run.Run(runId).State.Held!.Code.Should().Be(IntakeRunCodes.Exhausted);
    }

    [Fact]
    public async Task NoRefusedEdit_MeansNoRewriteCall()
    {
        var bed = new NdaBed(Nda01);

        var runId = await bed.RunToApprovalAsync();

        bed.ReplanRequests.Should().BeEmpty();
        bed.Run.Run(runId).State.Steps[NdaIntakeHarness.RepairPlanStep].Reference.Should().Be("none");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Task 015b: the one repair pass (redline.repair) and the final state
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nda02_AnEngineRefusalWhoseRewritePlaces_IsInTheFinalOutputs_WithNoManualRow_FromOneRepairPassOnTheOriginalDraft()
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);

        var runId = await bed.RunThroughRepairAsync("repair-placed");

        // The pre-check refusal travels as a note from the first pass; one rewrite call covers both refused edits.
        JsonNode.DeepEquals(bed.StagedRedlinePlan(runId, 1), JsonNode.Parse(bed.Fixture("note-first", "plan.json"))).Should().BeTrue();
        bed.ReplanRequests.Should().ContainSingle().Which.RefusedEdits.Select(r => r.Index).Should().Equal(19, 20);

        // One repair pass: attempt 2, the merged plan plus the note for the edit still refused, on the draft as submitted.
        JsonNode.DeepEquals(bed.StagedRedlinePlan(runId, 2), JsonNode.Parse(bed.Fixture("repair-placed", "plan.json"))).Should().BeTrue();
        bed.EngineRuns().Should().Equal(("segment", 1), ("redline", 1), ("redline", 2));
        bed.Blobs.Get(EngineBed.Container, $"{runId:D}/in/source.docx")!.Content.Should().Equal(bed.Draft, "the repair pass runs on the ORIGINAL draft");

        // The repair pass's outputs are filed, byte for byte.
        var outputs = bed.Run.Run(runId).State.Outputs!;
        foreach (var (role, file, _) in NdaIntakeHarness.Outputs)
        {
            bed.UploadedBytes(outputs, role).Should().Equal(bed.Fixture("repair-placed", file), $"the {role} output is the repair pass's");
        }

        // The rewritten edit placed: no manual row for it. The pre-check refusal whose rewrite did not pass stays manual, numbered Nf + 0.
        outputs.RefusedEdits.Should().Equal(new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.NotFound, "nda.housekeeping"));
        var table = ClauseTable(bed, outputs);
        table["rows"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()).Should().HaveCount(20).And.OnlyContain(s => s == "applied");
        table["precheckRefused"]!.AsArray().Should().ContainSingle().Which!["edit"]!.GetValue<int>().Should().Be(20);
        table["repair"]!.GetValue<string>().Should().Be("repair_pass");
        bed.Run.Run(runId).State.Held.Should().BeNull();
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task Nda01_APrecheckRefusalTakesTheSamePath_OneRewriteThenTheRepairPass_AndWhenItPlacesNothingIsLeftByHand()
    {
        var bed = new NdaBed(Nda01) { FirstPass = "precheck-first", PrecheckRefused = [NoteRefusal(Nda01, "precheck-first", 4)] };
        bed.Replan = request => Rewritten(bed, "precheck-repair", request, 19);

        var runId = await bed.RunThroughRepairAsync("precheck-repair");

        bed.ReplanRequests.Should().ContainSingle().Which.RefusedEdits.Should().ContainSingle().Which.Index.Should().Be(19);
        JsonNode.DeepEquals(bed.StagedRedlinePlan(runId, 2), JsonNode.Parse(bed.Fixture("precheck-repair", "plan.json")))
            .Should().BeTrue("the rewrite is merged into the plan; no note is left");
        var state = bed.Run.Run(runId).State;
        state.Outputs!.RefusedEditCount.Should().Be(0);
        bed.UploadedBytes(state.Outputs, NdaIntakeHarness.RedlineRole).Should().Equal(bed.Fixture("precheck-repair", "redline-internal.docx"));
        IntakeRefusedEditsView.From(state).Should().BeNull("the approval item shows no by-hand list");
    }

    [Fact]
    public async Task Nda02_AnEditStillRefusedAfterTheRepair_IsAByHandCommentInTheInternalRedlineOnly_AndAManualRow_AndTheItemListsIt()
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-refused", request, 19);

        var runId = await bed.RunThroughRepairAsync("repair-refused");

        var state = bed.Run.Run(runId).State;
        state.Held.Should().BeNull("a refused edit never fails or holds the run");
        bed.Run.RunStatus(runId).Should().NotBe((int)ProcessingJobStatus.Failed);
        var outputs = state.Outputs!;
        var topic = bed.PlanEdits[19]!["topic"]!.GetValue<string>();
        outputs.RefusedEdits.Should().Equal(
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 19, "not_found", topic),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.NotFound, "nda.housekeeping"));
        var table = ClauseTable(bed, outputs);
        table["rows"]![19]!["status"]!.GetValue<string>().Should().Be("manual");
        table["rows"]![19]!["code"]!.GetValue<string>().Should().Be("not_found");
        table["precheckRefused"]!.AsArray().Should().ContainSingle().Which!["edit"]!.GetValue<int>().Should().Be(20);

        // The by-hand comments (the still-refused rewrite and the note) are in the internal redline, and in no other copy.
        Markup.ByHandComments(bed.UploadedBytes(outputs, NdaIntakeHarness.RedlineRole)).Should().Be(2);
        Markup.ByHandComments(bed.UploadedBytes(outputs, NdaIntakeHarness.ExternalRole)).Should().Be(0, "the external copy never carries one");
        Markup.ByHandComments(bed.UploadedBytes(outputs, NdaIntakeHarness.CleanRole)).Should().Be(0, "the clean copy never carries one");

        // The approval item shows the final list: index, code and topic only, by index.
        var item = IntakeRefusedEditsView.From(state)!;
        item.Count.Should().Be(2);
        item.Edits.Should().Equal(new DecisionPlanRefusedEdit(19, "not_found", topic), new DecisionPlanRefusedEdit(20, AgreementRefusalCodes.NotFound, "nda.housekeeping"));

        // No clause, plan or note text in the logs, the run state or the clause table (ADR-015).
        var secrets = new[] { "repair-refused", "note-first" }
            .SelectMany(folder =>
            {
                var plan = JsonNode.Parse(bed.Fixture(folder, "plan.json"))!;
                return plan["edits"]!.AsArray().Concat(plan["notes"]!.AsArray())
                    .SelectMany(e => new[] { "para", "find", "after", "old", "replace", "insert", "comment" }.Select(k => e![k]?.GetValue<string>()));
            })
            .OfType<string>().Where(s => s.Length >= 16).Distinct().ToList();
        secrets.Should().NotBeEmpty();
        var logs = bed.Run.Logs.AllText();
        var stateText = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState);
        var tableText = table.ToJsonString();
        foreach (var secret in secrets)
        {
            logs.Should().NotContain(secret);
            stateText.Should().NotContain(secret);
            tableText.Should().NotContain(secret);
        }
    }

    [Fact]
    public async Task Nda02_PriorMarkupIsStillPreservedInTheRedlineAndExternalAfterTheRepairPass()
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);

        var runId = await bed.RunThroughRepairAsync("repair-placed");

        var outputs = bed.Run.Run(runId).State.Outputs!;
        bed.UploadedBytes(outputs, NdaIntakeHarness.ExternalRole).Should().Equal(bed.Fixture("repair-placed", "redline-external.docx"));
        AssertPriorMarkupKept(bed, outputs);
    }

    [Fact]
    public async Task NoSecondRepairPass_ARedeliveredOrResumedRepairStepMakesNoAiCallAndNoSecondDispatch()
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");

        // The repair is dispatched; redeliveries while it runs wait for it, they do not send it again.
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        bed.Run.Run(runId).State.Awaiting!.Step.Should().Be(NdaIntakeHarness.RepairStep);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        bed.EngineRuns().Should().Equal(("segment", 1), ("redline", 1), ("redline", 2));

        // Its completion continues the run; a duplicate completion and further deliveries change nothing.
        await bed.CompleteRedlineAsync(runId, check: "passed", attempt: 2, folder: "repair-placed");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        await bed.CompleteRedlineAsync(runId, check: "passed", attempt: 2, folder: "repair-placed");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        bed.Run.Run(runId).State.Outputs.Should().NotBeNull();
        bed.ReplanRequests.Should().ContainSingle("exactly one rewrite");
        bed.EngineRuns().Should().Equal(new[] { ("segment", 1), ("redline", 1), ("redline", 2) }, "exactly one repair pass, never a loop");
    }

    [Fact]
    public async Task Nda02_AnEngineRefusedEditWithASummaryRow_ThatIsRewritten_GivesARepairPlanNumbered1ToK_AndTheRepairPassCompletes_WithNoHold()
    {
        // The engine refuses edit 2 (summary row n=2). The facade is the REAL assembler: the kept plan has the gap (1, 3, 4, ...), and the
        // merged plan must not (the engine's summary table exits 3 on it: plan_does_not_fit, a held run).
        var bed = new NdaBed(Nda02Summarised);
        var rewrite = JsonNode.Parse(bed.Fixture("repair", "plan.json"))!["edits"]!.AsArray().Last()!;
        bed.Replan = request =>
        {
            var row = rewrite["summary"]!;
            var item = new JsonObject
            {
                ["refused_index"] = 2,
                ["topic"] = rewrite["topic"]!.GetValue<string>(),
                ["para"] = rewrite["para"]!.GetValue<string>(),
                ["find"] = rewrite["find"]!.GetValue<string>(),
                ["old"] = null,
                ["replace"] = null,
                ["after"] = null,
                ["insert"] = null,
                ["comment"] = rewrite["comment"]!.GetValue<string>(),
                ["summaryRow"] = new JsonObject
                {
                    ["section"] = row["section"]!.GetValue<string>(),
                    ["issue"] = row["issue"]!.GetValue<string>(),
                    ["revision"] = row["revision"]!.GetValue<string>(),
                    ["priority"] = row["priority"]!.GetValue<string>(),
                },
            };
            using var output = JsonDocument.Parse(new JsonObject { ["edits"] = new JsonArray(item) }.ToJsonString());
            return AgreementEditPlanAssembler.AssembleReplan(
                output.RootElement, AgreementSegmentation.Parse(request.SegmentationJson), JsonNode.Parse(request.KeptPlanJson)!.AsObject(), request.RefusedEdits);
        };

        var runId = await bed.RunThroughRepairAsync("repair");

        var replan = bed.ReplanRequests.Should().ContainSingle().Subject;
        replan.RefusedEdits.Select(r => (r.Index, r.Code)).Should().Equal((2, "not_found"));
        SummaryNumbers(JsonNode.Parse(replan.KeptPlanJson)!).Should().Equal(
            Enumerable.Range(1, 13).Where(n => n != 2), "the kept plan lost the refused edit's summary row: its numbers have a gap");

        var staged = bed.StagedRedlinePlan(runId, 2)!;
        SummaryNumbers(staged).Should().Equal(Enumerable.Range(1, 13), "the repair plan is numbered 1..k in plan order, as the engine requires");
        JsonNode.DeepEquals(staged, JsonNode.Parse(bed.Fixture("repair", "plan.json"))).Should().BeTrue();

        var state = bed.Run.Run(runId).State;
        state.Held.Should().BeNull();
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        state.Steps[NdaIntakeHarness.RepairStep].Kind.Should().Be(IntakeEngineResultKinds.RedlinePassed, "the repair pass completed");
        state.Outputs!.RefusedEditCount.Should().Be(0, "the rewrite placed");
        foreach (var (role, file, _) in NdaIntakeHarness.Outputs)
        {
            bed.UploadedBytes(state.Outputs, role).Should().Equal(bed.Fixture("repair", file), $"the {role} output is the repair pass's");
        }
    }

    private static IEnumerable<int> SummaryNumbers(JsonNode plan) =>
        plan["edits"]!.AsArray().Where(e => e!["summary"] is not null).Select(e => e!["summary"]!["n"]!.GetValue<int>());

    /// <summary>The first pass's outputs and refused list stand: the final state of a run whose repair could not complete.</summary>
    private static void AssertFirstPassStands(NdaBed bed, Guid runId, string firstFolder, string repairToken)
    {
        var state = bed.Run.Run(runId).State;
        state.Held.Should().BeNull("a repair that cannot complete never holds the run");
        bed.Run.RunStatus(runId).Should().NotBe((int)ProcessingJobStatus.Failed);
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        var outputs = state.Outputs!;
        foreach (var (role, file, _) in NdaIntakeHarness.Outputs)
        {
            bed.UploadedBytes(outputs, role).Should().Equal(bed.Fixture(firstFolder, file), $"the {role} output is the first pass's");
        }

        var topic = bed.PlanEdits[19]!["topic"]!.GetValue<string>();
        outputs.RefusedEdits.Should().Equal(
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 19, "not_found", topic),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.NotFound, "nda.housekeeping"));
        var table = ClauseTable(bed, outputs);
        table["repair"]!.GetValue<string>().Should().Be(repairToken);
        table["rows"]![19]!["status"]!.GetValue<string>().Should().Be("manual");
        bed.EngineRuns().Should().Equal(new[] { ("segment", 1), ("redline", 1), ("redline", 2) }, "one repair dispatch, never a second");
    }

    [Theory]
    [InlineData("failed", "completed", "repair_skipped:check_failed")]
    [InlineData(null, "plan_does_not_fit", "repair_skipped:plan_does_not_fit")]
    [InlineData(null, "contract_error", "repair_skipped:contract_error")]
    [InlineData(null, "input_invalid", "repair_skipped:input_invalid")]
    public async Task ARepairPassThatDoesNotEndInAPassedCheck_FallsBackToTheFirstPass_NeverHoldsOrFails_AndDispatchesNoSecondPass(
        string? check, string outcome, string token)
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        bed.Run.Run(runId).State.Awaiting!.Step.Should().Be(NdaIntakeHarness.RepairStep);

        await bed.CompleteRedlineAsync(runId, check: check, attempt: 2, folder: "repair-placed", outcome: outcome);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        bed.Run.Run(runId).State.Steps[NdaIntakeHarness.RepairStep].Reference.Should().Be(token);
        AssertFirstPassStands(bed, runId, "note-first", token);
        bed.ReplanRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task ARepairPassThatTimesOut_FallsBackToTheFirstPass_NeverHolds()
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        await bed.Advance(runId);
        bed.Timeouts.Last().Job.IdempotencyKey.Should().Be($"IntakeEngineTimeout:{runId:D}:redline:2");

        (await bed.Timeout.ProcessAsync(bed.Timeouts.Last().Job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        AssertFirstPassStands(bed, runId, "note-first", "repair_skipped:timeout");
    }

    [Theory]
    [InlineData("check-report.json", "{\"ok\":false,\"checks\":[{\"ok\":false}]}")] // a report that shows a failed check, behind a completion that said passed
    [InlineData("refused-report.json", "{}")] // not the report the engine writes for the plan that was sent
    public async Task ARepairPassWhoseOutputsDoNotHoldUp_IsNeverAccepted_TheFirstPassStands_AndTheRunIsNotHeld(string file, string content)
    {
        var bed = new NdaBed(Nda02) { FirstPass = "note-first", PrecheckRefused = [NoteRefusal(Nda02, "note-first", 3)] };
        bed.Replan = request => Rewritten(bed, "repair-placed", request, 19);
        bed.ReplaceRepair[file] = System.Text.Encoding.UTF8.GetBytes(content);
        var runId = await bed.RunToRedlineAsync();
        await bed.CompleteRedlineAsync(runId, check: "passed");
        await bed.Advance(runId);
        await bed.CompleteRedlineAsync(runId, check: "passed", attempt: 2, folder: "repair-placed");

        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);

        var state = bed.Run.Run(runId).State;
        state.Steps[NdaIntakeHarness.OutputsStep].Reference.Should().Be(new IntakeEngineDispatchId(runId, IntakeEngineOperations.Redline, 1).OutPrefix, "the stored outputs are the first pass's");
        AssertFirstPassStands(bed, runId, "note-first", "repair_skipped:output_invalid");
    }

    /// <summary>A pre-check refusal carrying the fixture folder's note: its para, comment and topic, and a synthetic find.</summary>
    internal static AgreementRefusedEdit NoteRefusal(string fixtureCase, string folder, int index)
    {
        var note = JsonNode.Parse(File.ReadAllBytes(Path.Combine(
            AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "nda-harness", fixtureCase, folder, "plan.json")))!["notes"]![0]!;
        var para = note["para"]!.GetValue<string>();
        var topic = note["topic"]!.GetValue<string>();
        var edit = new JsonObject
        {
            ["topic"] = topic,
            ["para"] = para,
            ["find"] = "SYNTHETIC QUOTE NOT IN THE DRAFT",
            ["old"] = null,
            ["replace"] = null,
            ["after"] = null,
            ["insert"] = null,
            ["comment"] = note["comment"]!.GetValue<string>(),
            ["summaryRow"] = null,
        };
        return new AgreementRefusedEdit(index, AgreementRefusalCodes.NotFound, topic) { Content = new AgreementEditContent(para, edit.ToJsonString()) };
    }

    /// <summary>A pre-check refusal whose para is not a key of the closed list (para_not_found): manual row only, never a note.</summary>
    private static AgreementRefusedEdit UnlistedRefusal(int index) =>
        new(index, AgreementRefusalCodes.NotFound, "nda.housekeeping")
        {
            Content = new AgreementEditContent("SYNTHETIC PARA NOT IN THE LIST", """{"topic":"nda.housekeeping","para":"SYNTHETIC PARA NOT IN THE LIST","find":"x","comment":"y"}"""),
        };

    /// <summary>The facade's answer when the refused edits at <paramref name="rewritten"/> got a rewrite: the folder's notes-free plan.</summary>
    internal static AgreementReplanResult Rewritten(NdaBed bed, string folder, AgreementReplanRequest request, params int[] rewritten)
    {
        var plan = bed.PlanWithoutNotes(folder);
        return new AgreementReplanResult
        {
            PlanJson = plan,
            EditCount = JsonNode.Parse(plan)!["edits"]!.AsArray().Count,
            Replacements = request.RefusedEdits.Where(r => rewritten.Contains(r.Index)).Select(r => new AgreementEditReplacement(r.Index, r.TopicId)).ToList(),
            StillRefused = request.RefusedEdits.Where(r => !rewritten.Contains(r.Index)).ToList(),
        };
    }

    [Fact]
    public void TheHarnessIsKeyedNda_AndDeclaresItsEngineStepsByOperation()
    {
        var harness = new NdaBed(Nda01).Harness;

        harness.Key.Should().Be("nda");
        harness.Steps.Select(s => (s.Name, s.External)).Should().Equal(
            ("target", false), ("segment", true), ("edit-plan", false), ("redline", true), ("repair-plan", false), ("redline.repair", true),
            ("outputs", false));
        harness.CanHandle(new IntakeHarnessRoute("nda", null)).Should().BeTrue();
        harness.CanHandle(new IntakeHarnessRoute("nda", "nda")).Should().BeTrue();
        harness.CanHandle(new IntakeHarnessRoute("nda", "msa")).Should().BeFalse("a classified non-NDA goes to manual triage (FR-10)");
    }

    // ---------------------------------------------------------------------------------------------------------------------------

    private static JsonNode ClauseTable(NdaBed bed, IntakePersistedOutputs outputs) =>
        JsonNode.Parse(bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisOutputEntity, outputs.ResultIdsByKind[NdaIntakeHarness.ClauseTableKind])
            .GetAttributeValue<string>("sprk_value"))!;

    private static IEnumerable<Guid> CreatesOf(NdaBed bed, string entity) =>
        bed.Run.Dataverse.Writes.Where(w => w.Entity == entity && w.Fields.ContainsKey("ownerid")).Select(w => w.Id);

    /// <summary>
    /// What the external plane decides for a document row (<see cref="ExternalDocumentNarrowing"/>, the decision behind the external
    /// requester's <c>/servicerequests/{id}/documents</c> list). A row that decides on its own columns needs no read.
    /// </summary>
    private static async Task<DocumentNarrowingReason> ExternalReasonAsync(Entity row)
    {
        var narrowing = ExternalDocumentNarrowing.FromEntity(row);
        var decision = await ExternalDocumentNarrowing.DecideAsync(new[] { narrowing }, NoRead, CancellationToken.None);
        return decision.ReasonFor(narrowing);
    }

    private static Task<IReadOnlyList<Dictionary<string, JsonElement>>> NoRead(string set, string odata, CancellationToken ct) =>
        throw new InvalidOperationException($"No read was expected ({set}).");
}

/// <summary>Tracked changes by "kind|author" and comments by author, read from a .docx (the test's reading of the engine's files).</summary>
internal sealed record Markup(IReadOnlyDictionary<string, int> Revisions, IReadOnlyDictionary<string, int> Comments)
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static Markup Of(byte[] docx)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        var body = Part(zip, "word/document.xml")!;
        var revisions = body.Descendants().Where(e => e.Name == W + "ins" || e.Name == W + "del")
            .GroupBy(e => $"{e.Name.LocalName}|{(string?)e.Attribute(W + "author")}")
            .ToDictionary(g => g.Key, g => g.Count());
        var comments = (Part(zip, "word/comments.xml")?.Descendants(W + "comment") ?? Enumerable.Empty<XElement>())
            .GroupBy(e => (string?)e.Attribute(W + "author") ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Count());
        return new Markup(revisions, comments);
    }

    /// <summary>The engine's by-hand comments (task 015b-1: text starting "Change to make by hand: ") in a .docx.</summary>
    public static int ByHandComments(byte[] docx)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        return (Part(zip, "word/comments.xml")?.Descendants(W + "comment") ?? Enumerable.Empty<XElement>())
            .Count(c => string.Concat(c.Descendants(W + "t").Select(t => t.Value)).StartsWith("Change to make by hand: ", StringComparison.Ordinal));
    }

    public static string Text(byte[] docx)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        return string.Concat(Part(zip, "word/document.xml")!.Descendants(W + "t").Select(t => t.Value));
    }

    private static XDocument? Part(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        return XDocument.Load(stream);
    }
}

/// <summary>
/// The arrangement: the task 013 run bed, the task 014 engine plumbing over an in-memory container, and the NDA harness with its
/// boundaries doubled. The engine's part is played by <see cref="CompleteSegmentAsync"/> / <see cref="CompleteRedlineAsync"/>: they put
/// the fixture files where the engine job writes them and deliver its completion.
/// </summary>
internal sealed class NdaBed
{
    public const string DraftFileName = "SYNTHETIC-DRAFT-NAME-015.docx";

    /// <summary>The container the draft's file is in; the request and the draft both resolve to it unless a test says otherwise.</summary>
    public const string DraftContainerId = "container-of-the-draft";
    public const string DraftDrive = "drive:" + DraftContainerId;
    public const string OtherContainer = "container-of-something-else";

    /// <summary>The BFF identity: its application (client) id and its application user, which the platform stamps as createdby.</summary>
    public static readonly Guid BffAppId = Guid.Parse("01500000-0000-4000-8000-0000000000b1");
    public static readonly Guid BffUserId = Guid.Parse("01500000-0000-4000-8000-0000000000b2");

    /// <summary>A person (a system user with no application id).</summary>
    public static readonly Guid PersonUserId = Guid.Parse("01500000-0000-4000-8000-0000000000b3");

    public static readonly Guid RecordTypeRefId = Guid.Parse("01500000-0000-4000-8000-0000000000c1");

    private readonly string _case;
    private readonly List<(JobContract Job, string Queue)> _requests = new();

    public NdaBed(string fixtureCase)
    {
        _case = fixtureCase;
        Run.Dataverse.Seed(new Entity("systemuser", BffUserId) { ["applicationid"] = BffAppId });
        Run.Dataverse.Seed(new Entity("systemuser", PersonUserId) { ["azureactivedirectoryobjectid"] = Guid.NewGuid() });
        Run.Dataverse.CreatedBy = new EntityReference("systemuser", BffUserId);
        PlanJson = JsonNode.Parse(Fixture("plan.json"))!.ToJsonString();
        PlanEdits = JsonNode.Parse(PlanJson)!["edits"]!.AsArray();
        Draft = File.ReadAllBytes(Path.Combine(AuthoredActionMirror.RepoRoot(), "src", "accelerators", "practices", "nda", "evals", "corpus",
            JsonNode.Parse(PlanJson)!["agreement"]!["file_name"]!.GetValue<string>()));

        var jobs = new Mock<JobSubmissionService>(
            MockBehavior.Loose,
            Options.Create(new ServiceBusOptions { QueueName = "sdap-jobs" }),
            NullLogger<JobSubmissionService>.Instance,
            new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, string queue, CancellationToken _) => _requests.Add((job, queue)))
            .Returns(Task.CompletedTask);
        Staging = new IntakeEngineStaging(Blobs, EngineBed.Container, Run.Logs.CreateLogger<IntakeEngineStaging>());
        Dispatcher = new IntakeEngineDispatcher(Staging, jobs.Object, Run.Options, Run.Time, Run.Logs.CreateLogger<IntakeEngineDispatcher>());
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, DateTimeOffset _, CancellationToken _) => Timeouts.Add((job, Run.Time.GetUtcNow())))
            .Returns(Task.CompletedTask);
        Completion = new IntakeEngineCompletionJobHandler(Run.Store, jobs.Object, Run.Logs.CreateLogger<IntakeEngineCompletionJobHandler>());
        Timeout = new IntakeEngineTimeoutJobHandler(Run.Store, jobs.Object, Run.Logs.CreateLogger<IntakeEngineTimeoutJobHandler>());

        Run.TextReader
            .Setup(r => r.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) =>
                SourceFileName is null || SourceGone ? null : new IntakeSourceFile(id, SourceDrive, "item-of-the-draft", SourceFileName));
        Run.TextReader
            .Setup(r => r.OpenSourceAsync(It.IsAny<IntakeSourceFile>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IntakeSourceFile file, CancellationToken _) =>
                new MemoryStream(DraftBytesOf.TryGetValue(file.DocumentId, out var own) ? own : Draft));

        Run.AgreementAi
            .Setup(a => a.BuildEditPlanAsync(It.IsAny<AgreementEditPlanRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementEditPlanRequest request, CancellationToken _) =>
            {
                EditPlanRequests.Add(request);
                if (AiDisabled)
                {
                    throw new FeatureDisabledException("ai", "off");
                }

                if (AiRefusal is { } reason)
                {
                    throw new AgreementAiException(reason, ConsumerTypes.AgreementEditPlan, "refused");
                }

                return new AgreementEditPlan
                {
                    PlanJson = PlanJson,
                    StandardName = PinnedNdaStandard.Name,
                    StandardVersion = PinnedNdaStandard.Version,
                    TopicIds = PlanEdits.Select(e => e!["topic"]!.GetValue<string>()).Distinct().ToList(),
                    EditCount = PlanEdits.Count,
                    RefusedEdits = PrecheckRefused,
                    UnplaceableFindings = Array.Empty<AgreementUnplaceableFinding>(),
                };
            });

        // Task 015b: the one rewrite. By default the model writes no rewrite (every refused edit comes back as it was).
        Run.AgreementAi
            .Setup(a => a.ReplanRefusedEditsAsync(It.IsAny<AgreementReplanRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementReplanRequest request, CancellationToken _) =>
            {
                ReplanRequests.Add(request);
                if (ReplanFault is { } fault)
                {
                    ReplanFault = ReplanFaultOnce ? null : fault;
                    throw fault;
                }

                return Replan?.Invoke(request) ?? new AgreementReplanResult
                {
                    PlanJson = request.KeptPlanJson,
                    EditCount = JsonNode.Parse(request.KeptPlanJson)!["edits"]!.AsArray().Count,
                    Replacements = Array.Empty<AgreementEditReplacement>(),
                    StillRefused = request.RefusedEdits,
                };
            });

        Spe.Setup(s => s.ResolveDriveIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string container, CancellationToken _) => "drive:" + container);
        Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), ConflictBehavior.Replace, It.IsAny<CancellationToken>()))
            .Returns(async (string drive, string path, Stream content, ConflictBehavior _, CancellationToken ct) =>
            {
                if (FailUploadOf is { } role && path.EndsWith($"_{role}.docx", StringComparison.Ordinal))
                {
                    FailUploadOf = null;
                    throw new IOException("the upload faulted");
                }

                using var buffer = new MemoryStream();
                await content.CopyToAsync(buffer, ct);
                var itemId = "item:" + path; // path-keyed: a replace at the same path is the same item
                Uploads.Add((drive, path, itemId, buffer.ToArray()));
                return new FileHandleDto(itemId, path, null, buffer.Length, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, $"https://spe.test/{itemId}");
            });

        Spe.Setup(s => s.GetItemCreatorAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string drive, string item, CancellationToken _) =>
                Uploads.FindLast(u => u.DriveId == drive && u.ItemId == item) is { Path: { } path }
                    ? ItemsUploadedByAPerson.Contains(item)
                        ? new SpeItemCreator(path, PersonUserId.ToString(), null) // uploaded by a person
                        : new SpeItemCreator(path, null, BffAppId.ToString()) // uploaded app-only by the BFF identity
                    : null);

        Documents.Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (CreateDocumentRequest request, CancellationToken ct) =>
            {
                // What DataverseServiceClientImpl.CreateDocumentAsync writes, staged by every one of its own stagers in its order.
                // Its body cannot run here: it creates through a ServiceClient that only connects to a live org (the reason
                // DocumentCreateStagesCommunicationFieldsGuardTests pins the stager calls in it by source scan).
                var row = new Entity(IntakeRunStore.DocumentEntity, request.Id!.Value)
                {
                    ["sprk_documentname"] = request.Name,
                    ["ownerid"] = new EntityReference("team", request.OwningTeamId!.Value),
                };
                RecordCreatorPersonColumn.StampIfKnown(row, request.CreatedByPersonId);
                DataverseServiceClientImpl.StageDocumentCommunicationFields(row, request);
                DataverseServiceClientImpl.StageDocumentAssociation(row, request);
                DataverseServiceClientImpl.StageDocumentParent(row, request);
                DataverseServiceClientImpl.StageDocumentFilePointer(row, request);
                DataverseServiceClientImpl.StageDocumentIntakeFields(row, request);
                await Run.Dataverse.Object.CreateAsync(row, ct);
                return request.Id.Value.ToString();
            });

        // The analysis writer: its real row builders (DataverseServiceClientImpl.BuildAnalysisForCreateAsync /
        // BuildAnalysisOutputForCreate), then the create; only the ServiceClient is replaced by the in-memory Dataverse.
        Analyses.Setup(a => a.CreateAnalysisAsync(It.IsAny<AnalysisCreateRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (AnalysisCreateRequest request, CancellationToken ct) =>
            {
                var row = await DataverseServiceClientImpl.BuildAnalysisForCreateAsync(
                    request,
                    (_, _) => Task.FromResult<Entity?>(new Entity("sprk_recordtype_ref", RecordTypeRefId) { ["sprk_recorddisplayname"] = "Service Request" }),
                    (table, id, columns, token) => Run.Dataverse.Object.RetrieveAsync(table, id, columns, token),
                    NullLogger.Instance,
                    ct);
                return await Run.Dataverse.Object.CreateAsync(row, ct);
            });
        Analyses.Setup(a => a.CreateAnalysisOutputAsync(It.IsAny<AnalysisOutputEntity>(), It.IsAny<CancellationToken>()))
            .Returns((AnalysisOutputEntity output, CancellationToken ct) =>
                Run.Dataverse.Object.CreateAsync(DataverseServiceClientImpl.BuildAnalysisOutputForCreate(output), ct));
        Documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Returns((string id, UpdateDocumentRequest update, CancellationToken ct) => Run.Dataverse.Object.UpdateAsync(
                IntakeRunStore.DocumentEntity, Guid.Parse(id),
                new Dictionary<string, object>
                {
                    ["sprk_filename"] = update.FileName!,
                    ["sprk_filesize"] = update.FileSize!,
                    ["sprk_mimetype"] = update.MimeType!,
                    ["sprk_hasfile"] = update.HasFile!,
                }, ct));

        Harness = new TestNdaHarness(this);
    }

    public static string Stamp => $"{PinnedNdaStandard.Name} v{PinnedNdaStandard.Version}";

    public IntakeRunTestBed Run { get; } = new();

    /// <summary>The door the run returns through; null is the bed's recording door (task 021 F1: a door that writes its marker).</summary>
    public IIntakeDoorReturn? Door { get; set; }

    public InMemoryBlobGateway Blobs { get; } = new();
    public IntakeEngineStaging Staging { get; }
    public IntakeEngineDispatcher Dispatcher { get; }
    public IntakeEngineCompletionJobHandler Completion { get; }
    public IntakeEngineTimeoutJobHandler Timeout { get; }

    /// <summary>The hard timeouts the dispatcher scheduled, in order.</summary>
    public List<(JobContract Job, DateTimeOffset DueAt)> Timeouts { get; } = new();
    public Mock<ISpeFileOperations> Spe { get; } = new();
    public Mock<IDocumentDataverseService> Documents { get; } = new();
    public Mock<IAnalysisDataverseService> Analyses { get; } = new();
    public NdaIntakeHarness Harness { get; }

    public string PlanJson { get; }
    public JsonArray PlanEdits { get; }
    public byte[] Draft { get; }

    /// <summary>Task 021c-2b: the bytes of a document that is not the default <see cref="Draft"/> (a run's second subject); read by document id.</summary>
    public Dictionary<Guid, byte[]> DraftBytesOf { get; } = new();
    public string? SourceFileName { get; init; } = DraftFileName;

    /// <summary>When set, the draft can no longer be located (deleted, or its pointer refused at read).</summary>
    public bool SourceGone { get; set; }

    /// <summary>The drive the located draft's file is in.</summary>
    public string SourceDrive { get; set; } = DraftDrive;

    public IReadOnlyList<AgreementRefusedEdit> PrecheckRefused { get; init; } = Array.Empty<AgreementRefusedEdit>();
    public bool AiDisabled { get; init; }

    /// <summary>When set, the edit-plan facade throws <see cref="AgreementAiException"/> with this reason.</summary>
    public string? AiRefusal { get; init; }

    /// <summary>The request's container decision.</summary>
    public Func<Guid, ContainerDecision> Container { get; set; } = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, DraftContainerId);

    /// <summary>The draft's own container decision.</summary>
    public Func<Guid, ContainerDecision> DraftContainer { get; set; } = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, DraftContainerId);

    /// <summary>Engine outputs replaced by the test (file name → bytes) before they are "written".</summary>
    public Dictionary<string, byte[]> Replace { get; } = new(StringComparer.Ordinal);

    /// <summary>Engine outputs of a repair pass (attempt 2 and later) replaced by the test.</summary>
    public Dictionary<string, byte[]> ReplaceRepair { get; } = new(StringComparer.Ordinal);

    /// <summary>When set, the first upload for that role throws once.</summary>
    public string? FailUploadOf { get; set; }

    public List<AgreementEditPlanRequest> EditPlanRequests { get; } = new();

    /// <summary>Task 015b: every <see cref="IAgreementAi.ReplanRefusedEditsAsync"/> request (the one rewrite).</summary>
    public List<AgreementReplanRequest> ReplanRequests { get; } = new();

    /// <summary>The rewrite's answer; null = the model writes no rewrite.</summary>
    public Func<AgreementReplanRequest, AgreementReplanResult>? Replan { get; set; }

    /// <summary>When set, the rewrite call throws it (once when <see cref="ReplanFaultOnce"/>).</summary>
    public Exception? ReplanFault { get; set; }

    public bool ReplanFaultOnce { get; set; }

    /// <summary>The fixture sub-folder whose engine outputs play the FIRST redline pass (null = the case folder itself).</summary>
    public string? FirstPass { get; init; }
    public List<(string DriveId, string Path, string ItemId, byte[] Bytes)> Uploads { get; } = new();

    /// <summary>Item ids whose creator the SPE double answers as a person (a user object id, no application) instead of the BFF identity.</summary>
    public HashSet<string> ItemsUploadedByAPerson { get; } = new(StringComparer.Ordinal);
    public IReadOnlyList<(JobContract Job, string Queue)> Requests => _requests;

    public byte[] Fixture(string name) => Fixture(null, name);

    /// <summary>A fixture file of the case, or of one of its repair-pass sub-folders (task 015b-3b).</summary>
    public byte[] Fixture(string? folder, string name) => File.ReadAllBytes(FixturePath(folder, name));

    public string FixturePath(string? folder, string name) =>
        folder is null
            ? Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "nda-harness", _case, name)
            : Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "nda-harness", _case, folder, name);

    /// <summary>The notes-free plan of a fixture folder (what the facade returns: the plan without the engine-only <c>notes</c>).</summary>
    public string PlanWithoutNotes(string? folder)
    {
        var plan = JsonNode.Parse(Fixture(folder, "plan.json"))!.AsObject();
        plan.Remove("notes");
        return plan.ToJsonString();
    }

    public byte[] UploadedBytes(IntakePersistedOutputs outputs, string role)
    {
        var itemId = Run.Dataverse.Get(IntakeRunStore.DocumentEntity, outputs.DocumentIdsByRole[role]).GetAttributeValue<string>("sprk_graphitemid");
        return Uploads.Last(u => u.ItemId == itemId).Bytes;
    }

    public IntakeHarnessRequest HarnessRequest(Guid runId) => new()
    {
        RequestId = IntakeRunTestBed.RequestId,
        RunId = runId,
        Route = new IntakeHarnessRoute("nda", "nda"),
        Content = [new IntakeContentReference { DocumentId = IntakeRunTestBed.DocumentId }],
        CorrelationId = IntakeRunTestBed.CorrelationId,
    };

    /// <summary>Creates the run and delivers it once: target completes and the segment is dispatched.</summary>
    public async Task<Guid> StartAsync()
    {
        var runId = await Run.CreateRunAsync();
        (await Advance(runId)).Status.Should().Be(JobStatus.Completed);
        Run.Run(runId).State.Awaiting!.Step.Should().Be(IntakeEngineOperations.Segment);
        return runId;
    }

    /// <summary>Through the segment and the edit plan: the redline is dispatched and the run waits for it.</summary>
    public async Task<Guid> RunToRedlineAsync()
    {
        var runId = await StartAsync();
        await CompleteSegmentAsync(runId);
        (await Advance(runId)).Status.Should().Be(JobStatus.Completed);
        Run.Run(runId).State.Awaiting!.Step.Should().Be(IntakeEngineOperations.Redline);
        return runId;
    }

    /// <summary>
    /// The whole run with a repair pass: the first redline passes, the repair plan is written and the repair dispatched (attempt 2), the
    /// repair pass's outputs (the <paramref name="repairFolder"/> fixture) pass, and the run ends waiting for approval.
    /// </summary>
    public async Task<Guid> RunThroughRepairAsync(string repairFolder)
    {
        var runId = await RunToRedlineAsync();
        await CompleteRedlineAsync(runId, check: "passed");
        (await Advance(runId)).Status.Should().Be(JobStatus.Completed);
        Run.Run(runId).State.Awaiting!.Step.Should().Be(NdaIntakeHarness.RepairStep);
        await CompleteRedlineAsync(runId, check: "passed", attempt: 2, folder: repairFolder);
        (await Advance(runId)).Status.Should().Be(JobStatus.Completed);
        Run.Run(runId).State.Held.Should().BeNull();
        return runId;
    }

    /// <summary>The engine dispatches requested, as (operation, attempt), in order.</summary>
    public IReadOnlyList<(string Operation, int Attempt)> EngineRuns() =>
        _requests.Where(r => r.Job.JobType == IntakeEngineJobTypes.Request)
            .Select(r => r.Job.Payload!.RootElement)
            .Select(p => (p.GetProperty("operation").GetString()!, p.GetProperty("dispatchAttempt").GetInt32()))
            .ToList();

    /// <summary>The whole run with a passed check: it ends waiting for approval.</summary>
    public async Task<Guid> RunToApprovalAsync()
    {
        var runId = await RunToRedlineAsync();
        await CompleteRedlineAsync(runId, check: "passed");
        (await Advance(runId)).Status.Should().Be(JobStatus.Completed);
        Run.Run(runId).State.Held.Should().BeNull();
        return runId;
    }

    /// <summary>The engine's segment: clauses.json under the dispatch's prefix, then its completion (task 021c-2: of any attempt).</summary>
    public async Task CompleteSegmentAsync(Guid runId, int attempt = 1)
    {
        var dispatch = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Segment, attempt);
        Blobs.Seed(EngineBed.Container, dispatch.Output(NdaIntakeHarness.ClausesFile), Fixture(NdaIntakeHarness.ClausesFile));
        (await Completion.ProcessAsync(CompletionJob(runId, IntakeEngineOperations.Segment, "completed", null, attempt), CancellationToken.None))
            .Status.Should().Be(JobStatus.Completed);
    }

    /// <summary>
    /// The engine's redline: the three .docx files and the two reports (or the test's replacements), then its completion. Attempt 1 is the
    /// first pass (outputs of <see cref="FirstPass"/>); a later attempt is the repair pass, played by <paramref name="folder"/>.
    /// </summary>
    public async Task CompleteRedlineAsync(Guid runId, string? check, int attempt = 1, string? folder = null, string outcome = "completed")
    {
        folder ??= attempt == 1 ? FirstPass : null;
        var dispatch = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Redline, attempt);
        foreach (var name in new[] { "redline-internal.docx", "redline-external.docx", "clean.docx", NdaIntakeHarness.CheckReportFile, NdaIntakeHarness.RefusedReportFile })
        {
            Blobs.Seed(EngineBed.Container, dispatch.Output(name),
                (attempt == 1 ? Replace : ReplaceRepair).TryGetValue(name, out var replaced) ? replaced : Fixture(folder, name));
        }

        await Completion.ProcessAsync(CompletionJob(runId, IntakeEngineOperations.Redline, outcome, check, attempt), CancellationToken.None);
    }

    /// <summary>The plan bytes the harness staged for the engine under a redline attempt (null when none was staged).</summary>
    public JsonNode? StagedRedlinePlan(Guid runId, int attempt) =>
        Blobs.Get(EngineBed.Container, $"{runId:D}/in/redline/{attempt}/plan.json") is { } blob ? JsonNode.Parse(blob.Content) : null;

    public Task<JobOutcome> Advance(Guid runId, int deliveryCount = 1) =>
        CreateRunHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: deliveryCount), CancellationToken.None);

    private static JobContract CompletionJob(Guid runId, string operation, string outcome, string? check, int attempt = 1)
    {
        var payload = new Dictionary<string, object?>
        {
            ["operation"] = operation,
            ["runId"] = runId.ToString("D"),
            ["dispatchAttempt"] = attempt,
            ["outcome"] = outcome,
        };
        if (check is not null)
        {
            payload["checkOutcome"] = check;
        }

        return new JobContract
        {
            JobType = IntakeEngineJobTypes.Completed,
            SubjectId = runId.ToString("D"),
            CorrelationId = IntakeRunTestBed.CorrelationId,
            IdempotencyKey = $"IntakeEngine:{runId:D}:{operation}:{attempt}",
            Payload = JsonSerializer.SerializeToDocument(payload),
            Attempt = 1,
            MaxAttempts = 1,
            DeliveryCount = 1,
        };
    }

    private IntakeRunJobHandler CreateRunHandler()
    {
        var routing = new Mock<IConsumerRoutingService>();
        routing
            .Setup(r => r.ResolveBindingAsync(ConsumerTypes.IntakeHarness, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string? code, IRoutingContext? _, string? _, CancellationToken _) =>
                code == "nda" ? new Binding { BindingId = Guid.NewGuid(), ConsumerType = ConsumerTypes.IntakeHarness, ConsumerCode = "nda" } : null);
        var registry = new IntakeHarnessRegistry([Harness], routing.Object, NullLogger<IntakeHarnessRegistry>.Instance);

        return new IntakeRunJobHandler(
            Run.Store, registry, Run.CreateClassifier(), [Door ?? Run.Door], Run.Options, Run.Signals.Object, Run.Time,
            Run.Logs.CreateLogger<IntakeRunJobHandler>());
    }

    /// <summary>Task 022 follow-up: the two container decisions come from the REAL resolver over the bed's Dataverse (see <see cref="UseRealContainers"/>).</summary>
    public bool RealContainers { get; set; }

    /// <summary>Whether the document table carries <c>sprk_issecure</c> in this world (it is not securable by default).</summary>
    public bool DocumentIsSecurable { get; set; }

    public static readonly Guid BusinessUnitId = Guid.Parse("01500000-0000-4000-8000-0000000000c2");
    public static readonly Guid MatterId = Guid.Parse("01500000-0000-4000-8000-0000000000c3");
    public static readonly Guid OtherRequestId = Guid.Parse("01500000-0000-4000-8000-0000000000c4");

    /// <summary>
    /// Both container decisions are the real resolver's: the request is owned by a business unit whose container is the draft's, and
    /// (when <paramref name="secureMatterContainer"/> is set) regards a SECURE matter that owns that container instead. Only
    /// Dataverse rows are doubled; the draft row is the one the run bed seeded (filed on the request through its one link).
    /// </summary>
    public void UseRealContainers(string? secureMatterContainer = null)
    {
        RealContainers = true;

        // The run bed models the request's columns the run store reads; the resolver also reads the owning unit and the request's links.
        var requestColumns = new HashSet<string>(Run.Dataverse.ColumnAllowList.GetValueOrDefault(IntakeRunStore.RequestEntity) ?? new HashSet<string>(), StringComparer.Ordinal);
        requestColumns.Add("owningbusinessunit");
        requestColumns.UnionWith(RecordContainerResolver.ChildAncestorLinks.For(IntakeRunStore.RequestEntity)!.AllColumns);
        Run.Dataverse.ColumnAllowList[IntakeRunStore.RequestEntity] = requestColumns;

        Run.Dataverse.Seed(new Entity("businessunit", BusinessUnitId) { ["sprk_containerid"] = DraftContainerId });
        var request = Run.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId);
        if (secureMatterContainer is not null)
        {
            request["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId);
            Run.Dataverse.Seed(new Entity("sprk_matter", MatterId) { ["sprk_issecure"] = true, ["sprk_containerid"] = secureMatterContainer });
        }

        Run.Dataverse.Seed(request);
    }

    /// <summary>Sets one column on the stored draft row (the row the run bed seeded).</summary>
    public void SetDraftColumn(string column, object? value)
    {
        var row = Run.Dataverse.Get(IntakeRunStore.DocumentEntity, IntakeRunTestBed.DocumentId);
        if (value is null)
        {
            row.Attributes.Remove(column);
        }
        else
        {
            row[column] = value;
        }

        Run.Dataverse.Seed(row);
    }

    private static readonly HashSet<string> KnownEntities = new(StringComparer.Ordinal)
    {
        IntakeRunStore.DocumentEntity, IntakeRunStore.RequestEntity, "businessunit", "sprk_matter", "sprk_project", "sprk_workassignment",
    };

    /// <summary>The org's catalog as the real registry answers it (<see cref="TestEntityCatalog"/>): the roots, and the document when set.</summary>
    private ISecurableEntityRegistry Registry()
    {
        var registry = new Mock<ISecurableEntityRegistry>();
        registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, CancellationToken _) => Task.FromResult(TestEntityCatalog.Classify(
                entity,
                name => name is "sprk_matter" or "sprk_project" or "sprk_workassignment" || (DocumentIsSecurable && name == IntakeRunStore.DocumentEntity),
                KnownEntities.Contains)));
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestEntityCatalog.EverySecurableTableOwnsAContainer);
        return registry.Object;

    }

    /// <summary>
    /// The real harness; the two container decisions are the test's unless <see cref="RealContainers"/> (<see cref="RecordContainerResolver"/>
    /// is sealed). The resolver itself is real and configured with the BFF identity, so its provenance rules (row creator, item
    /// uploader) run.
    /// </summary>
    private sealed class TestNdaHarness(NdaBed bed) : NdaIntakeHarness(
        bed.Run.TextReader.Object,
        new RecordContainerResolver(
            bed.Registry(),
            bed.Run.Dataverse.Object,
            NullLogger<RecordContainerResolver>.Instance,
            configuration: new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAd:ClientId"] = BffAppId.ToString() })
                .Build()),
        bed.Spe.Object,
        bed.Dispatcher,
        bed.Staging,
        bed.Run.AgreementAi.Object,
        bed.Documents.Object,
        bed.Analyses.Object,
        bed.Run.Dataverse.Object,
        bed.Run.Ownership.Object,
        bed.Run.Time,
        bed.Run.Logs.CreateLogger<NdaIntakeHarness>())
    {
        protected internal override Task<ContainerDecision> ResolveRequestContainerAsync(Guid requestId, CancellationToken ct) =>
            bed.RealContainers ? base.ResolveRequestContainerAsync(requestId, ct) : Task.FromResult(bed.Container(requestId));

        protected internal override Task<ContainerDecision> ResolveDraftContainerAsync(Guid documentId, CancellationToken ct) =>
            bed.RealContainers ? base.ResolveDraftContainerAsync(documentId, ct) : Task.FromResult(bed.DraftContainer(documentId));
    }
}
