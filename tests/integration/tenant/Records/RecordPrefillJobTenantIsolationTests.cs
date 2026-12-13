// RecordPrefill job: whose draft the job may touch (spaarkeai-mcp-bff-api-r3 task 023, FR-03, FR-15; ADR-052, ADR-028 A10).
// The job reads the files of the draft keyed by the PAYLOAD's tenant + oid + draft id and writes only into that draft. A payload whose
// tenant or oid does not own the draft id finds no draft: no read of another caller's files, no AI call, no write.

using FluentAssertions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Tests.Shared.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Records.RecordPrefillHarness;

namespace Sprk.Bff.Api.Tests.Tenant.Records;

public sealed class RecordPrefillJobTenantIsolationTests
{
    private readonly RecordPrefillHarness _h = new();

    [Theory]
    [InlineData("other-oid")]
    [InlineData("other-tenant")]
    [InlineData("other-both")]
    public async Task Process_APayloadWhoseCallerDoesNotOwnTheDraft_DropsQuietly_ReadingAndWritingNothing(string who)
    {
        var draft = await _h.CreateDraftAsync();
        var tenant = who == "other-oid" ? TenantId : OtherTenant;
        var oid = who == "other-tenant" ? Oid : OtherOid;
        var job = RawJob(draft.DraftId, tenant, oid);
        var before = await _h.ReadAsync(draft.DraftId);
        var writesBefore = _h.Cache.Writes.Count;

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _h.AiCallCount.Should().Be(0, "the other caller's files were never read");
        _h.ExtractorInputs.Should().BeEmpty();
        _h.Cache.Writes.Should().HaveCount(writesBefore, "no write at all");
        (await _h.ReadAsync(draft.DraftId)).Should().BeEquivalentTo(before, "the owner's draft is untouched");
        (await _h.Idempotency.IsEventProcessedAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId))).Should().BeFalse(
            "a foreign payload must not mark the owner's draft processed");
        _h.Lines.Should().Contain(l => l.Contains("dropped"));
    }

    [Fact]
    public async Task Process_TwoCallersEachWithADraft_RunsEachOnTheirOwnFilesAndTenant()
    {
        var mine = await _h.CreateDraftAsync();
        var otherOwner = RecordDraftOwner.TryCreate(OtherTenant, OtherOid)!;
        var theirs = await _h.CreateDraftAsync(owner: otherOwner);

        await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(mine), CancellationToken.None);
        await _h.Handler().ProcessAsync(await _h.QueuedJobAsync(theirs, otherOwner), CancellationToken.None);

        _h.AiCalls.Select(c => c.TenantId).Should().BeEquivalentTo([TenantId, OtherTenant]);
        (await _h.ReadAsync(mine.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
        (await _h.ReadAsync(theirs.DraftId, otherOwner))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
        (await _h.Store.GetAsync(otherOwner, mine.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await _h.Store.GetAsync(Owner, theirs.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
    }

    [Fact]
    public async Task Queue_ForACallerWhoDoesNotOwnTheDraft_QueuesNothing_AndWritesNothing()
    {
        var draft = await _h.CreateDraftAsync();
        var submitted = new List<JobContract>();
        var contentWritesBefore = ContentWrites();

        var outcome = await _h.Queue(_h.Jobs(submitted)).QueueAsync(draft.DraftId, TenantId, OtherOid, "corr-023");

        outcome.Should().Be(RecordPrefillQueueOutcome.QueueUnavailable);
        submitted.Should().BeEmpty();
        ContentWrites().Should().Be(contentWritesBefore, "no draft entry was written (the store's short lock is not draft content)");
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued);
    }

    private int ContentWrites() => _h.Cache.Writes.Count(w => w.Resource != RecordDraftStore.LockResource);
}
