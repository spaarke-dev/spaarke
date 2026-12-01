using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Jobs;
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
            document.GetAttributeValue<string>("sprk_graphdriveid").Should().Be(NdaBed.RequestDrive, "the request's resolved container");
            document.GetAttributeValue<bool>("sprk_hasfile").Should().BeTrue();
            document.GetAttributeValue<string>("sprk_filename").Should().EndWith(".docx");

            var upload = bed.Uploads.Single(u => u.ItemId == document.GetAttributeValue<string>("sprk_graphitemid"));
            upload.Bytes.Should().Equal(bed.Fixture(file), $"the {role} document is the engine's {file}, byte for byte (ADR-049 Path C)");
            upload.Path.Should().NotContain("/").And.StartWith($"{runId:N}_{role}_");
        }

        // The analysis: regarding the request, of the draft, stamped; the clause table under it, stamped, codes only.
        var analysisId = outputs.ResultIdsByKind[NdaIntakeHarness.AnalysisKind];
        var analysis = bed.Run.Dataverse.Get(NdaIntakeHarness.AnalysisEntity, analysisId);
        analysis.GetAttributeValue<EntityReference>("sprk_regardingservicerequest").Id.Should().Be(IntakeRunTestBed.RequestId);
        analysis.GetAttributeValue<EntityReference>("sprk_documentid").Id.Should().Be(IntakeRunTestBed.DocumentId);
        analysis.GetAttributeValue<string>("sprk_sourcestandard").Should().Be(NdaBed.Stamp);
        var table = ClauseTable(bed, outputs);
        table["standard"]!["stamp"]!.GetValue<string>().Should().Be(NdaBed.Stamp);
        table["standard"]!["version"]!.GetValue<string>().Should().Be("1.2");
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
    // FR-09 (b), (e): prior markup
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nda02_EveryPriorRevisionAndCommentIsKeptInTheRedlineAndExternal_AndCleanAcceptsEveryRevision()
    {
        var bed = new NdaBed(Nda02);
        var runId = await bed.RunToApprovalAsync();
        var outputs = bed.Run.Run(runId).State.Outputs!;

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
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 7, AgreementRefusalCodes.NotUnique, "term"),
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
        foreach (var secret in secrets)
        {
            logs.Should().NotContain(secret);
            state.Should().NotContain(secret);
            table.Should().NotContain(secret);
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
    public async Task APlanStagedButNotYetStoredOnTheRunIsReused_WithoutASecondAiCall()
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

        bed.EditPlanRequests.Should().ContainSingle("the staged plan is the plan: no second model call, no second plan");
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

    [Fact]
    public void TheHarnessIsKeyedNda_AndDeclaresItsEngineStepsByOperation()
    {
        var harness = new NdaBed(Nda01).Harness;

        harness.Key.Should().Be("nda");
        harness.Steps.Select(s => (s.Name, s.External)).Should().Equal(
            ("target", false), ("segment", true), ("edit-plan", false), ("redline", true), ("outputs", false));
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
    public const string DraftDrive = "drive-of-the-draft";
    public const string RequestContainer = "container-of-the-request";
    public const string RequestDrive = "drive:" + RequestContainer;

    private readonly string _case;
    private readonly List<(JobContract Job, string Queue)> _requests = new();

    public NdaBed(string fixtureCase)
    {
        _case = fixtureCase;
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
        Completion = new IntakeEngineCompletionJobHandler(Run.Store, jobs.Object, Run.Logs.CreateLogger<IntakeEngineCompletionJobHandler>());

        Run.TextReader
            .Setup(r => r.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => SourceFileName is null ? null : new IntakeSourceFile(id, DraftDrive, "item-of-the-draft", SourceFileName));
        Run.TextReader
            .Setup(r => r.OpenSourceAsync(It.IsAny<IntakeSourceFile>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Draft));

        Run.AgreementAi
            .Setup(a => a.BuildEditPlanAsync(It.IsAny<AgreementEditPlanRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementEditPlanRequest request, CancellationToken _) =>
            {
                EditPlanRequests.Add(request);
                if (AiDisabled)
                {
                    throw new FeatureDisabledException("ai", "off");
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

        Spe.Setup(s => s.ResolveDriveIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string container, CancellationToken _) => "drive:" + container);
        Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), ConflictBehavior.Replace, It.IsAny<CancellationToken>()))
            .Returns(async (string drive, string path, Stream content, ConflictBehavior _, CancellationToken ct) =>
            {
                if (FailUploadOf is { } role && path.Contains($"_{role}_", StringComparison.Ordinal))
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

        Documents.Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (CreateDocumentRequest request, CancellationToken ct) =>
            {
                // What DataverseServiceClientImpl.CreateDocumentAsync writes, staged by its own stagers.
                var row = new Entity(IntakeRunStore.DocumentEntity, request.Id!.Value)
                {
                    ["sprk_documentname"] = request.Name,
                    ["ownerid"] = new EntityReference("team", request.OwningTeamId!.Value),
                };
                DataverseServiceClientImpl.StageDocumentFilePointer(row, request);
                DataverseServiceClientImpl.StageDocumentIntakeFields(row, request);
                await Run.Dataverse.Object.CreateAsync(row, ct);
                return request.Id.Value.ToString();
            });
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
    public InMemoryBlobGateway Blobs { get; } = new();
    public IntakeEngineStaging Staging { get; }
    public IntakeEngineDispatcher Dispatcher { get; }
    public IntakeEngineCompletionJobHandler Completion { get; }
    public Mock<ISpeFileOperations> Spe { get; } = new();
    public Mock<IDocumentDataverseService> Documents { get; } = new();
    public NdaIntakeHarness Harness { get; }

    public string PlanJson { get; }
    public JsonArray PlanEdits { get; }
    public byte[] Draft { get; }
    public string? SourceFileName { get; init; } = DraftFileName;
    public IReadOnlyList<AgreementRefusedEdit> PrecheckRefused { get; init; } = Array.Empty<AgreementRefusedEdit>();
    public bool AiDisabled { get; init; }
    public Func<Guid, ContainerDecision> Container { get; init; } = _ => new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, RequestContainer);

    /// <summary>Engine outputs replaced by the test (file name → bytes) before they are "written".</summary>
    public Dictionary<string, byte[]> Replace { get; } = new(StringComparer.Ordinal);

    /// <summary>When set, the first upload for that role throws once.</summary>
    public string? FailUploadOf { get; set; }

    public List<AgreementEditPlanRequest> EditPlanRequests { get; } = new();
    public List<(string DriveId, string Path, string ItemId, byte[] Bytes)> Uploads { get; } = new();
    public IReadOnlyList<(JobContract Job, string Queue)> Requests => _requests;

    public byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "nda-harness", _case, name));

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

    /// <summary>The whole run with a passed check: it ends waiting for approval.</summary>
    public async Task<Guid> RunToApprovalAsync()
    {
        var runId = await RunToRedlineAsync();
        await CompleteRedlineAsync(runId, check: "passed");
        (await Advance(runId)).Status.Should().Be(JobStatus.Completed);
        Run.Run(runId).State.Held.Should().BeNull();
        return runId;
    }

    /// <summary>The engine's segment: clauses.json under the dispatch's prefix, then its completion.</summary>
    public async Task CompleteSegmentAsync(Guid runId)
    {
        var dispatch = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Segment, 1);
        Blobs.Seed(EngineBed.Container, dispatch.Output(NdaIntakeHarness.ClausesFile), Fixture(NdaIntakeHarness.ClausesFile));
        (await Completion.ProcessAsync(CompletionJob(runId, IntakeEngineOperations.Segment, "completed", null), CancellationToken.None))
            .Status.Should().Be(JobStatus.Completed);
    }

    /// <summary>The engine's redline: the three .docx files and the two reports (or the test's replacements), then its completion.</summary>
    public async Task CompleteRedlineAsync(Guid runId, string check)
    {
        var dispatch = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Redline, 1);
        foreach (var name in new[] { "redline-internal.docx", "redline-external.docx", "clean.docx", NdaIntakeHarness.CheckReportFile, NdaIntakeHarness.RefusedReportFile })
        {
            Blobs.Seed(EngineBed.Container, dispatch.Output(name), Replace.TryGetValue(name, out var replaced) ? replaced : Fixture(name));
        }

        await Completion.ProcessAsync(CompletionJob(runId, IntakeEngineOperations.Redline, "completed", check), CancellationToken.None);
    }

    public Task<JobOutcome> Advance(Guid runId) => CreateRunHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

    private static JobContract CompletionJob(Guid runId, string operation, string outcome, string? check)
    {
        var payload = new Dictionary<string, object?>
        {
            ["operation"] = operation,
            ["runId"] = runId.ToString("D"),
            ["dispatchAttempt"] = 1,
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
            IdempotencyKey = $"IntakeEngine:{runId:D}:{operation}:1",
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
            Run.Store, registry, Run.AgreementAi.Object, Run.TextReader.Object, [Run.Door], Run.Options, Run.Signals.Object, Run.Time,
            Run.Logs.CreateLogger<IntakeRunJobHandler>());
    }

    /// <summary>The real harness; only the request's container decision is the test's (<see cref="RecordContainerResolver"/> is sealed).</summary>
    private sealed class TestNdaHarness(NdaBed bed) : NdaIntakeHarness(
        bed.Run.TextReader.Object,
        new RecordContainerResolver(new Mock<ISecurableEntityRegistry>().Object, bed.Run.Dataverse.Object, NullLogger<RecordContainerResolver>.Instance),
        bed.Spe.Object,
        bed.Dispatcher,

        bed.Staging,
        bed.Run.AgreementAi.Object,
        bed.Documents.Object,
        bed.Run.Dataverse.Object,
        bed.Run.Ownership.Object,
        bed.Run.Time,
        bed.Run.Logs.CreateLogger<NdaIntakeHarness>())
    {
        protected internal override Task<ContainerDecision> ResolveRequestContainerAsync(Guid requestId, CancellationToken ct) =>
            Task.FromResult(bed.Container(requestId));
    }
}
