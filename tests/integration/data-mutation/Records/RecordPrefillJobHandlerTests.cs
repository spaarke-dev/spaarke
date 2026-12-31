// RecordPrefillJobHandler + RecordPrefillQueue (spaarkeai-mcp-bff-api-r3 task 023, spec FR-03, FR-10; ADR-004, ADR-015, ADR-017, ADR-052).
// Real draft store, real pre-fill services, real idempotency service; doubles only at the module boundaries (see RecordPrefillHarness).
// TenantId boundary: tests/integration/tenant/Records/RecordPrefillJobTenantIsolationTests.cs. Redelivery: tests/integration/regression/Mcp/.
// Placement: the job writes stages and results into the Redis draft, so this is a data-mutation test (a KEEP path; tests/CLAUDE.md), not a
// grandfathered unit test. The shared set-up is tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/RecordPrefillHarness.cs.

using System.Text.Json;
using FluentAssertions;
using Azure.Messaging.ServiceBus;
using Moq;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Services.Workspace;
using Xunit;
using Sprk.Bff.Api.Tests.Shared.Records;
using static Sprk.Bff.Api.Tests.Shared.Records.RecordPrefillHarness;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Records;

public sealed class RecordPrefillJobHandlerTests
{
    private readonly RecordPrefillHarness _h = new();

    // ---- success: every stage reaches the draft -------------------------------------------------------------------

    [Theory]
    [InlineData(RecordFieldSets.Matter, "matter-pre-fill")]
    [InlineData(RecordFieldSets.Project, "project-pre-fill")]
    public async Task Process_CreateDraftWithAFile_WritesReadingExtractingDoneAndTheResult(string recordType, string consumerType)
    {
        var draft = await _h.CreateDraftAsync(recordType: recordType);
        var job = await _h.QueuedJobAsync(draft);

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        StagesOf(_h.Stages.History, draft.DraftId).Should().Equal(
            RecordPreFillStage.Queued, RecordPreFillStage.Queued, RecordPreFillStage.Reading, RecordPreFillStage.Extracting, RecordPreFillStage.Done);
        var read = await _h.ReadAsync(draft.DraftId);
        read!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
        read.PreFill.Fields.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["title"] = recordType == RecordFieldSets.Matter ? $"Matter {ModelSentinel}" : $"Project {ModelSentinel}",
            ["description"] = recordType == RecordFieldSets.Matter ? $"Described {ModelSentinel}" : $"Project described {ModelSentinel}",
            ["type"] = recordType == RecordFieldSets.Matter ? "Litigation" : "Review",
            ["practiceArea"] = "Employment",
        });
        read.Files.Should().HaveCount(1, "the draft's files and hints stay");
        read.Hints.Should().ContainKey("title");
        _h.AiCalls.Should().ContainSingle().Which.ConsumerType.Should().Be(consumerType);
        _h.ExtractorInputs.Should().ContainSingle().Which.Bytes.Should().Equal(1, 2, 3, 0);
        (await _h.Idempotency.IsEventProcessedAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId))).Should().BeTrue();
    }

    [Fact]
    public async Task Process_UsesTheTenantAndTraceTheJobCarries_NotAmbientValues()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);

        await _h.Handler().ProcessAsync(job, CancellationToken.None);

        var call = _h.AiCalls.Single();
        call.TenantId.Should().Be(TenantId);
        call.Trace.Should().Be("corr-023");
    }

    // ---- the closed outcome mapping; the draft stays readable and usable -----------------------------------------------

    [Theory]
    [InlineData(RecordFieldSets.Matter, "not-configured", RecordPreFillStage.NotConfigured, "not_configured")]
    [InlineData(RecordFieldSets.Project, "not-configured", RecordPreFillStage.NotConfigured, "not_configured")]
    [InlineData(RecordFieldSets.Matter, "no-text", RecordPreFillStage.NothingFound, "no_text")]
    [InlineData(RecordFieldSets.Project, "no-text", RecordPreFillStage.NothingFound, "no_text")]
    [InlineData(RecordFieldSets.Matter, "timeout", RecordPreFillStage.Failed, "timeout")]
    [InlineData(RecordFieldSets.Project, "timeout", RecordPreFillStage.Failed, "timeout")]
    [InlineData(RecordFieldSets.Matter, "exception", RecordPreFillStage.Failed, "exception")]
    [InlineData(RecordFieldSets.Project, "exception", RecordPreFillStage.Failed, "exception")]
    [InlineData(RecordFieldSets.Matter, "parse-failed", RecordPreFillStage.Failed, "parse_failed")]
    [InlineData(RecordFieldSets.Project, "parse-failed", RecordPreFillStage.Failed, "parse_failed")]
    [InlineData(RecordFieldSets.Matter, "no-fields", RecordPreFillStage.NothingFound, "no_fields")] // fix round 1: matter and project agree on a well-formed answer with no field
    [InlineData(RecordFieldSets.Project, "no-fields", RecordPreFillStage.NothingFound, "no_fields")]
    [InlineData(RecordFieldSets.Matter, "array-root", RecordPreFillStage.Failed, "parse_failed")] // a root that is not an object is a parse failure, not an exception
    [InlineData(RecordFieldSets.Project, "array-root", RecordPreFillStage.Failed, "parse_failed")]
    [InlineData(RecordFieldSets.Matter, "analysis-off", RecordPreFillStage.NotConfigured, "not_configured")] // each AI switch, with the stand-ins DI registers
    [InlineData(RecordFieldSets.Project, "analysis-off", RecordPreFillStage.NotConfigured, "not_configured")]
    [InlineData(RecordFieldSets.Matter, "document-intelligence-off", RecordPreFillStage.NotConfigured, "not_configured")]
    [InlineData(RecordFieldSets.Project, "document-intelligence-off", RecordPreFillStage.NotConfigured, "not_configured")]
    public async Task Process_EachPreFillOutcome_MapsToItsStage_AndTheJobCompletes(
        string recordType, string scenario, RecordPreFillStage stage, string reason)
    {
        Arrange(scenario, recordType);
        var draft = await _h.CreateDraftAsync(recordType: recordType);
        var job = await _h.QueuedJobAsync(draft);

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "a pre-fill that found nothing or failed is not retried; the form stays usable");
        var read = await _h.ReadAsync(draft.DraftId);
        read.Should().NotBeNull("the draft stays readable");
        read!.PreFill!.Stage.Should().Be(stage);
        read.PreFill.ReasonCode.Should().Be(reason);
        read.PreFill.Fields.Should().BeNull();
        read.Files.Should().HaveCount(1);
        read.Hints.Should().ContainKey("title");
        (await _h.Store.GetFileAsync(Owner, draft.DraftId, read.Files[0].FileId)).IsOk.Should().BeTrue();
    }

    private void Arrange(string scenario, string recordType = RecordFieldSets.Matter)
    {
        switch (scenario)
        {
            case "not-configured":
                _h.ActionId = null;
                break;
            case "no-text":
                _h.ExtractedText = null;
                break;
            case "timeout":
                _h.AiAnswer = _ => throw new OperationCanceledException();
                break;
            case "exception":
                _h.AiAnswer = _ => throw new InvalidOperationException("model call failed");
                break;
            case "parse-failed":
                // The facade's rawResponse envelope around prose (matter); a bare string is not JSON the project parser reads.
                _h.AiAnswer = _ => Task.FromResult(recordType == RecordFieldSets.Matter
                    ? JsonSerializer.SerializeToElement(new { rawResponse = $"the model answered in prose {ModelSentinel}" })
                    : JsonSerializer.SerializeToElement($"the model answered in prose {ModelSentinel}"));
                break;
            case "no-fields":
                _h.AiAnswer = _ => Task.FromResult(JsonSerializer.SerializeToElement(new { confidence = 0.4 }));
                break;
            case "array-root":
                _h.AiAnswer = _ => Task.FromResult(JsonSerializer.SerializeToElement(new[] { "x", "y" }));
                break;
            case "analysis-off":
                _h.AnalysisEnabled = false;
                break;
            case "document-intelligence-off":
                _h.DocumentIntelligenceEnabled = false;
                break;
        }
    }

    [Fact]
    public async Task Process_AFileEntryEvictedFromTheCache_FailsThePreFillAndKeepsTheDraft()
    {
        var draft = await _h.CreateDraftAsync();
        await _h.Cache.EvictAsync(Owner.TenantId, RecordDraftStore.FileResource, $"{Owner.Oid}:{draft.DraftId}:{draft.Files[0].FileId}");
        var job = await _h.QueuedJobAsync(draft);

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill.Should().BeEquivalentTo(
            new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.FilesMissing));
        _h.AiCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Process_ADraftWithNoFiles_EndsNothingFound_WithoutCallingTheAi()
    {
        var draft = await _h.CreateDraftAsync(files: 0);
        var job = RawJob(draft.DraftId, TenantId, Oid);

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.ReasonCode.Should().Be(RecordPrefillJobHandler.Reasons.NoFiles);
        _h.AiCallCount.Should().Be(0);
    }

    // ---- update proposals: the pre-fill fields only, never a write ---------------------------------------------------

    [Fact]
    public async Task Process_UpdateDraft_StoresProposalsForThePreFillFieldsOnly_AndKeepsTypedChanges()
    {
        var proposal = new RecordUpdateProposal(
            Guid.NewGuid().ToString("D"),
            "42",
            Changes: [new RecordDraftChange("title", "Old title", "Typed title", RecordChangeSource.Typed)],
            LookupChoices: [],
            FileProposals: []);
        var draft = await _h.CreateDraftAsync(RecordDraftKind.Update, proposal: proposal);
        var job = await _h.QueuedJobAsync(draft);
        job.Payload!.RootElement.GetProperty("kind").GetString().Should().Be("update");

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var read = await _h.ReadAsync(draft.DraftId);
        read!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
        read.PreFill.Fields.Should().BeNull("an update's result is its proposals, not a create draft's field values");
        read.Proposal!.RecordId.Should().Be(proposal.RecordId);
        read.Proposal.RowVersion.Should().Be("42");
        read.Proposal.Changes.Should().BeEquivalentTo(proposal.Changes, "typed changes are untouched");
        read.Proposal.FileProposals.Select(c => (c.Field, c.NewValue, c.Source, c.CurrentValue)).Should().BeEquivalentTo(
        [
            ("description", $"Described {ModelSentinel}", RecordChangeSource.File, (string?)null),
            ("type", "Litigation", RecordChangeSource.File, null),
            ("practiceArea", "Employment", RecordChangeSource.File, null),
        ], "the typed title wins; no second proposal for the same field");
        read.Proposal.FileProposals.Should().OnlyContain(c => c.Included);
    }

    [Theory]
    [InlineData("matter", 4_000, true)]
    [InlineData("matter", 4_001, false)]
    [InlineData("project", 5_000, true)]
    [InlineData("project", 5_001, false)]
    public async Task Process_UpdateDraft_NeverProposesAFileDescriptionLongerThanItsColumn(string recordType, int length, bool proposed)
    {
        // The card shows a file value whole and Save writes it whole, so a value the column cannot hold is not offered (Entity.xml: matter 4,000,
        // project 5,000 characters). The short title beside it is still proposed.
        var description = new string('d', length);
        _h.AiAnswer = _ => Task.FromResult(JsonSerializer.SerializeToElement(new
        {
            matterName = "Short title",
            matterDescription = description,
            projectName = "Short title",
            projectDescription = description,
            confidence = 0.8,
        }));
        var draft = await _h.CreateDraftAsync(
            RecordDraftKind.Update, recordType, proposal: new RecordUpdateProposal(Guid.NewGuid().ToString("D"), "42", [], [], []));

        await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(draft), CancellationToken.None);

        var read = await _h.ReadAsync(draft.DraftId);
        read!.Proposal!.FileProposals.Any(c => c.Field == "description").Should().Be(proposed);
        read.Proposal.FileProposals.Should().Contain(c => c.Field == "title" && c.NewValue == "Short title");
    }

    [Fact]
    public async Task Process_UpdateDraft_NeverProposesAFieldTheUserTypedEqualToItsCurrentValue()
    {
        // The title was typed equal to the current one, so no change was staged for it; the file's title must not come back as a proposal.
        var proposal = new RecordUpdateProposal(
            Guid.NewGuid().ToString("D"), "42", Changes: [], LookupChoices: [], FileProposals: [], PinnedFields: ["title"]);
        var draft = await _h.CreateDraftAsync(RecordDraftKind.Update, proposal: proposal);

        await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(draft), CancellationToken.None);

        var read = await _h.ReadAsync(draft.DraftId);
        read!.Proposal!.FileProposals.Select(c => c.Field).Should().BeEquivalentTo(["description", "type", "practiceArea"]);
        read.Proposal.PinnedFields.Should().Equal("title");
    }

    [Fact]
    public async Task Process_UpdateDraftWithNothingFound_LeavesTheProposalAsItWas()
    {
        _h.ExtractedText = null;
        var proposal = new RecordUpdateProposal("rec", "7", [], [], []);
        var draft = await _h.CreateDraftAsync(RecordDraftKind.Update, proposal: proposal);

        await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(draft), CancellationToken.None);

        var read = await _h.ReadAsync(draft.DraftId);
        read!.PreFill!.Stage.Should().Be(RecordPreFillStage.NothingFound);
        read.Proposal.Should().BeEquivalentTo(proposal);
    }

    [Fact]
    public async Task Process_UpdateDraftWithNoProposal_WritesFailedNoProposal_NotDone()
    {
        // The result of an update lives in Proposal.FileProposals; with no proposal the fields have nowhere to go, so "done" would drop them.
        var draft = await _h.CreateDraftAsync(RecordDraftKind.Update, proposal: null);

        var outcome = await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(draft), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var read = await _h.ReadAsync(draft.DraftId);
        read!.PreFill.Should().BeEquivalentTo(new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.NoProposal));
        read.Proposal.Should().BeNull();
        _h.Lines.Where(l => l.Contains("finished:")).Should().OnlyContain(l => l.Contains("Failed") && l.Contains("no_proposal"), "the log states what was written");
    }

    [Theory]
    [InlineData("SOME_NEW_CODE")]
    [InlineData("UNKNOWN")]
    [InlineData("ACTION_NOT_CONFIGURED_V2")]
    public void Map_AnUnknownNonOkCode_IsFailed_NeverNothingFound_AndReadsNoFields(string code)
    {
        var outcome = RecordPrefillJobHandler.Map(code, () => throw new InvalidOperationException("the fields must not be read for a failure code"));

        outcome.Stage.Should().Be(RecordPreFillStage.Failed);
        outcome.Reason.Should().Be(RecordPrefillJobHandler.Reasons.UnknownOutcome);
        outcome.Fields.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("OK")]
    public void Map_NoCodeOrOk_ReadsTheFields(string? code)
    {
        var outcome = RecordPrefillJobHandler.Map(code, () => new Dictionary<string, string?> { ["title"] = "T" });

        outcome.Stage.Should().Be(RecordPreFillStage.Done);
        outcome.Fields.Should().ContainKey("title");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("OK: {\"matterName\":\"x\"}", "OK")]
    [InlineData("NO_FIELDS: {}", "NO_FIELDS")]
    [InlineData("something unexpected: here", "UNKNOWN")]
    public void CodeOf_ADebugPrefix_IsItsUpperCaseCode_OrUnknown(string? debug, string? expected)
    {
        RecordPrefillJobHandler.CodeOf(debug).Should().Be(expected);
    }

    [Theory]
    [InlineData(RecordFieldSets.Matter)]
    [InlineData(RecordFieldSets.Project)]
    public void ThePreFillFieldKeys_AreEditableFieldsOfTheRecordType(string recordType)
    {
        var editable = RecordFieldSets.Get(recordType)!.EditableFields.Select(f => f.Key).ToList();

        editable.Should().Contain(["title", "description", "type", "practiceArea"]);
    }

    [Fact]
    public void ProjectPreFillResponse_OutcomeCode_IsNotPartOfTheRoutesJson()
    {
        // The Console route returns the response as JSON; the outcome code is for in-process callers (this job) only.
        var json = JsonSerializer.Serialize(ProjectPreFillResponse.Empty("TIMEOUT"), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        json.Should().NotContainEquivalentOf("outcome").And.NotContain("TIMEOUT");
        json.Should().Contain("\"projectName\":null");
    }

    // ---- a draft that is gone ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Process_AnExpiredDraft_EndsSuccess_WithNoWriteAndNoAiCall()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.Time.Advance(TimeSpan.FromHours(4) + TimeSpan.FromSeconds(1));
        var writesBefore = _h.Cache.Writes.Count;

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _h.Cache.Writes.Should().HaveCount(writesBefore);
        _h.AiCallCount.Should().Be(0);
        _h.Lines.Should().Contain(l => l.Contains("dropped") && l.Contains(draft.DraftId));
    }

    [Fact]
    public async Task Process_ADeletedDraft_EndsSuccess_WithNoWriteAndNoException()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        await _h.Store.DeleteAsync(Owner, draft.DraftId);
        var writesBefore = _h.Cache.Writes.Count;

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _h.Cache.Writes.Should().HaveCount(writesBefore);
        _h.AiCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Process_ADraftDeletedWhileTheAiRuns_EndsSuccess_AndTheDraftStaysGone()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.OnAi = () => _h.Store.DeleteAsync(Owner, draft.DraftId).GetAwaiter().GetResult();

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        (await _h.Store.GetAsync(Owner, draft.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound, "a stage write never brings a deleted draft back");
    }

    // ---- an unavailable store: fail per the processor's retry rules, never an unhandled exception -------------------------

    [Fact]
    public async Task Process_WhenTheStoreCannotBeRead_FailsTheJobForARetry_WithoutCallingTheAi()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.Cache.ThrowOnGet = true;

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        _h.AiCallCount.Should().Be(0);
        (await _h.Idempotency.IsEventProcessedAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId))).Should().BeFalse("a retry must run");
    }

    [Fact]
    public async Task Process_WhenTheResultWriteFails_FailsTheJobForARetry()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.OnAi = () => _h.Stages.FailNextMetaWrite();

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Extracting, "the retry finds a draft that is not finished");
        (await _h.Idempotency.IsEventProcessedAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId))).Should().BeFalse();
    }

    [Fact]
    public async Task Process_WhenTheResultWriteFailsOnTheFinalDelivery_LeavesTheDraftAtFailed()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        _h.OnAi = () => _h.Stages.FailNextMetaWrite();

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill.Should().BeEquivalentTo(
            new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.RetriesExhausted));
    }

    [Fact]
    public async Task Process_WhenTheHostIsStopping_FailsForARedelivery_AndWritesNoTerminalStage()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        using var stop = new CancellationTokenSource();
        _h.OnAi = stop.Cancel;

        var outcome = await _h.Handler().ProcessAsync(job, stop.Token);

        outcome.Status.Should().Be(JobStatus.Failed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Extracting);
        (await _h.Idempotency.IsEventProcessedAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId))).Should().BeFalse();
    }

    [Fact]
    public async Task Process_WhenTheHostIsStoppingOnTheFinalDelivery_LeavesTheDraftAtFailedRetriesExhausted()
    {
        // The final delivery is never redelivered: a stop must not leave the draft at "extracting" until it expires.
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        using var stop = new CancellationTokenSource();
        _h.OnAi = stop.Cancel;

        var outcome = await _h.Handler().ProcessAsync(job, stop.Token);

        outcome.Status.Should().Be(JobStatus.Failed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill.Should().BeEquivalentTo(
            new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.RetriesExhausted));
    }

    [Fact]
    public async Task Process_WhenTextExtractionThrows_FailsThePreFill_AndKeepsTheDraft()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.ExtractedText = null;
        var extractor = new Mock<ITextExtractor>();
        extractor.Setup(t => t.IsSupported(It.IsAny<string>())).Returns(true);
        extractor
            .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"cannot read {FileNameSentinel}: {TextSentinel}"));
        var handler = new RecordPrefillJobHandler(
            _h.Store,
            new MatterPreFillService(extractor.Object, _h.Routing.Object, _h.Log<MatterPreFillService>(), _h.Ai.Object),
            _h.Project(),
            _h.Idempotency,
            _h.Log<RecordPrefillJobHandler>());

        var outcome = await handler.ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.ReasonCode.Should().Be(RecordPrefillJobHandler.Reasons.Exception);
    }

    // ---- payload and idempotency --------------------------------------------------------------------------------------

    [Fact]
    public async Task Process_AnInvalidPayload_IsPoisoned_AndTouchesNothing()
    {
        var draft = await _h.CreateDraftAsync();
        var writesBefore = _h.Cache.Writes.Count;

        var noPayload = RawJob(draft.DraftId, TenantId, Oid);
        noPayload.Payload = null;
        var badId = RawJob("not-a-draft-id:with:colons", TenantId, Oid);
        var noOwner = RawJob(draft.DraftId, "", Oid);

        foreach (var job in new[] { noPayload, badId, noOwner })
        {
            (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);
        }

        _h.Cache.Writes.Should().HaveCount(writesBefore);
        _h.AiCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Process_ADraftAlreadyAtATerminalStage_CompletesWithoutTheAi_EvenWithoutTheMarker()
    {
        var draft = await _h.CreateDraftAsync();
        await _h.Store.UpdateAsync(Owner, draft.DraftId, d => d with { PreFill = new RecordPreFillState(RecordPreFillStage.Done, new Dictionary<string, string?> { ["title"] = "x" }) });

        var outcome = await _h.Handler().ProcessAsync(RawJob(draft.DraftId, TenantId, Oid), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _h.AiCallCount.Should().Be(0);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Fields.Should().Contain("title", "x");
    }

    [Fact]
    public async Task Process_WhenAnotherDeliveryHoldsTheDraftsLock_IsRetriedWithoutRunning()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        (await _h.Idempotency.TryAcquireProcessingLockAsync(
            RecordPrefillJobHandler.IdempotencyKey(draft.DraftId), "another-job", TimeSpan.FromMinutes(10))).Should().BeTrue();

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "#4300: a held lock does not prove the draft is filled, so the job is delivered again");
        _h.AiCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Process_ThePayloadKindDisagreeingWithTheDraft_UsesTheDraftsKind()
    {
        var draft = await _h.CreateDraftAsync();

        var outcome = await _h.Handler().ProcessAsync(RawJob(draft.DraftId, TenantId, Oid, kind: "update"), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Fields.Should().ContainKey("title", "a create draft gets field values");
    }

    // ---- the producer -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(RecordDraftKind.Create, "create")]
    [InlineData(RecordDraftKind.Update, "update")]
    public async Task Queue_WritesStageQueuedBeforeSubmitting_AndTheContractCarriesOnlyIdsKindAndTime(RecordDraftKind kind, string kindText)
    {
        var proposal = kind == RecordDraftKind.Update ? new RecordUpdateProposal("rec", "1", [], [], []) : null;
        var draft = await _h.CreateDraftAsync(kind, proposal: proposal);
        var submitted = new List<JobContract>();
        var stageAtSubmit = new List<RecordPreFillStage?>();
        var jobs = _h.Jobs(submitted);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback(() => stageAtSubmit.Add(_h.ReadAsync(draft.DraftId).GetAwaiter().GetResult()!.PreFill?.Stage))
            .Returns(Task.CompletedTask);

        var outcome = await _h.Queue(jobs).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.Queued);
        stageAtSubmit.Should().Equal(RecordPreFillStage.Queued);
        jobs.Verify(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()), Times.Once);
        var job = jobs.Invocations.Single().Arguments[0].Should().BeOfType<JobContract>().Subject;
        job.JobType.Should().Be("RecordPrefill");
        job.IdempotencyKey.Should().Be(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId));
        job.SubjectId.Should().Be(draft.DraftId);
        job.CorrelationId.Should().Be("corr-023");

        using var payload = JsonDocument.Parse(job.Payload!.RootElement.GetRawText());
        payload.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["draftId", "tenantId", "callerOid", "kind", "enqueuedAt"]);
        payload.RootElement.GetProperty("draftId").GetString().Should().Be(draft.DraftId);
        payload.RootElement.GetProperty("tenantId").GetString().Should().Be(TenantId);
        payload.RootElement.GetProperty("callerOid").GetString().Should().Be(Oid);
        payload.RootElement.GetProperty("kind").GetString().Should().Be(kindText);
        var wire = JsonSerializer.Serialize(job);
        foreach (var sentinel in new[] { FileNameSentinel, HintSentinel, "SENTINEL" })
        {
            wire.Should().NotContain(sentinel, "the contract carries ids only: no file name, hint or value (ADR-015)");
        }
    }

    [Theory]
    [InlineData("servicebus")]
    [InlineData("unauthorized")]
    public async Task Queue_WhenTheJobQueueRefuses_ReturnsQueueUnavailable_AndLeavesTheDraftReadableAtFailed(string fault)
    {
        var draft = await _h.CreateDraftAsync();
        var jobs = _h.Jobs([]);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(fault == "servicebus"
                ? new ServiceBusException($"the send was refused {FileNameSentinel}", ServiceBusFailureReason.ServiceBusy)
                : new UnauthorizedAccessException($"no sender role {FileNameSentinel}"));

        var outcome = await _h.Queue(jobs).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.QueueUnavailable);
        var read = await _h.ReadAsync(draft.DraftId);
        read!.PreFill.Should().BeEquivalentTo(
            new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.QueueUnavailable));
        read.Files.Should().HaveCount(1);
    }

    [Fact]
    public async Task Queue_ForADraftThatIsGone_ReturnsQueueUnavailable_AndSubmitsNothing()
    {
        var draft = await _h.CreateDraftAsync();
        await _h.Store.DeleteAsync(Owner, draft.DraftId);
        var submitted = new List<JobContract>();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.QueueUnavailable);
        submitted.Should().BeEmpty();
    }

    [Fact]
    public async Task Queue_WhenTheDraftStoreIsUnavailable_ReturnsQueueUnavailable_AndSubmitsNothing()
    {
        var draft = await _h.CreateDraftAsync();
        _h.Cache.ThrowOnGet = true;
        var submitted = new List<JobContract>();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.QueueUnavailable);
        submitted.Should().BeEmpty();
        _h.Lines.Should().Contain(l => l.Contains("[RecordPrefillQueue]") && l.Contains("could not mark draft"),
            "the failed attempt to leave the draft at Failed is logged, not silent");
    }

    [Fact]
    public async Task Queue_WhenTheStageWriteFailsOnce_LeavesTheDraftAtFailedQueueUnavailable_NotAQueuedStageWithNoJob()
    {
        // The stage write is refused (a Redis fault); the store then recovers. The draft must not keep a "queued" stage no job will move.
        var draft = await _h.CreateDraftAsync();
        _h.Stages.FailNextMetaWrite();
        var submitted = new List<JobContract>();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.QueueUnavailable);
        submitted.Should().BeEmpty();
        (await _h.ReadAsync(draft.DraftId))!.PreFill.Should().BeEquivalentTo(
            new RecordPreFillState(RecordPreFillStage.Failed, null, RecordPrefillJobHandler.Reasons.QueueUnavailable));
    }

    [Fact]
    public async Task Queue_AgainAfterTheJobRanToDone_KeepsTheResult_AndSubmitsNothing()
    {
        var draft = await _h.CreateDraftAsync();
        await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(draft), CancellationToken.None);
        var done = (await _h.ReadAsync(draft.DraftId))!.PreFill!;
        done.Stage.Should().Be(RecordPreFillStage.Done);
        var submitted = new List<JobContract>();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.AlreadyStarted);
        submitted.Should().BeEmpty();
        (await _h.ReadAsync(draft.DraftId))!.PreFill.Should().BeEquivalentTo(done, "the stage and its fields are not wiped back to queued");
        done.Fields.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData(RecordPreFillStage.Reading)]
    [InlineData(RecordPreFillStage.Extracting)]
    [InlineData(RecordPreFillStage.Done)]
    [InlineData(RecordPreFillStage.NothingFound)]
    [InlineData(RecordPreFillStage.NotConfigured)]
    [InlineData(RecordPreFillStage.Failed)]
    public async Task Queue_ForADraftPastQueued_ReturnsAlreadyStarted_ChangesNothing_AndSubmitsNothing(RecordPreFillStage stage)
    {
        var draft = await _h.CreateDraftAsync();
        var state = new RecordPreFillState(stage, stage == RecordPreFillStage.Done ? new Dictionary<string, string?> { ["title"] = "T" } : null, "r");
        await _h.Store.UpdateAsync(Owner, draft.DraftId, d => d with { PreFill = state });
        var submitted = new List<JobContract>();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.AlreadyStarted);
        submitted.Should().BeEmpty();
        (await _h.ReadAsync(draft.DraftId))!.PreFill.Should().BeEquivalentTo(state);
    }

    [Fact]
    public async Task Queue_ForADraftAlreadyQueued_SubmitsAgain_AndKeepsQueued()
    {
        // A queued draft has no result to lose; a second call is the caller retrying, and the per-draft idempotency key covers a duplicate job.
        var draft = await _h.CreateDraftAsync();
        await _h.QueuedJobAsync(draft);
        var submitted = new List<JobContract>();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.Queued);
        submitted.Should().ContainSingle();
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued);
    }

    // ---- ADR-015 / NFR-05: nothing from the files or the model in any log line --------------------------------------------

    [Theory]
    [InlineData("success")]
    [InlineData("not-configured")]
    [InlineData("analysis-off")]
    [InlineData("document-intelligence-off")]
    [InlineData("no-text")]
    [InlineData("timeout")]
    [InlineData("exception")]
    [InlineData("parse-failed")]
    [InlineData("extractor-throws")]
    [InlineData("ai-throws")]
    [InlineData("ai-throws-project")]
    [InlineData("expired")]
    [InlineData("store-unavailable")]
    [InlineData("queue-refused")]
    public async Task Logs_OnEveryPath_NeverCarryFileNamesHintsTextModelOutputOrExceptionMessages(string path)
    {
        Arrange(path);
        var draft = await _h.CreateDraftAsync();
        switch (path)
        {
            case "queue-refused":
                var jobs = _h.Jobs([]);
                jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new ServiceBusException($"refused {FileNameSentinel} {ExceptionSentinel}", ServiceBusFailureReason.ServiceBusy));
                await _h.Queue(jobs).QueueAsync(draft.DraftId, TenantId, Oid, "corr-023");
                break;
            case "extractor-throws":
                _h.ExtractorFault = new InvalidOperationException($"{FileNameSentinel} {TextSentinel} {ExceptionSentinel}");
                await RunAsync(draft);
                break;
            case "ai-throws":
                _h.AiAnswer = _ => throw new InvalidOperationException($"{ExceptionSentinel} {TextSentinel}");
                await RunAsync(draft);
                break;
            case "ai-throws-project":
                _h.AiAnswer = _ => throw new InvalidOperationException($"{ExceptionSentinel} {TextSentinel}");
                await RunAsync(await _h.CreateDraftAsync(recordType: RecordFieldSets.Project));
                break;
            case "expired":
                var queued = await _h.QueuedJobAsync(draft);
                _h.Time.Advance(TimeSpan.FromHours(5));
                await _h.Handler().ProcessAsync(queued, CancellationToken.None);
                break;
            case "store-unavailable":
                var job = await _h.QueuedJobAsync(draft);
                _h.Cache.ThrowOnGet = true;
                _h.Cache.ExceptionMessage = $"redis down {ExceptionSentinel}";
                await _h.Handler().ProcessAsync(job, CancellationToken.None);
                break;
            default:
                await RunAsync(draft);
                break;
        }

        _h.Lines.Should().NotBeEmpty();
        var all = string.Join('\n', _h.Lines);
        foreach (var sentinel in new[] { FileNameSentinel, HintSentinel, TextSentinel, ModelSentinel })
        {
            all.Should().NotContain(sentinel, $"path '{path}' must not log {sentinel}");
        }

        // The pre-fill services log the AI exception by type only (fix round 1); only the draft store (task 011's) still logs the cache's fault text.
        if (path is not "store-unavailable")
        {
            all.Should().NotContain(ExceptionSentinel);
        }

        // The exception messages of the unavailable store and the refused queue are the handler's and queue's to keep out.
        var own = string.Join('\n', _h.Lines.Where(l => l.StartsWith("[RecordPrefillJobHandler]") || l.StartsWith("[RecordPrefillQueue]")));
        own.Should().NotContain(ExceptionSentinel);
        own.Should().NotContain(FileNameSentinel);

        async Task RunAsync(RecordDraft d) => await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(d), CancellationToken.None);
    }
}
