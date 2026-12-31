// RecordPrefill job: a redelivered message never runs the pre-fill AI twice for the same draft (spaarkeai-mcp-bff-api-r3 task 023,
// FR-03 c; ADR-004). Service Bus is at-least-once: a lost completion, a lock that expired mid-run and a retry copy all deliver the
// same job again. Each test drives the REAL handler over the REAL pre-fill services; only the AI facade, extractor, queue send and
// cache are doubles (see RecordPrefillHarness).
//
// Seeding proof for the per-draft key (recorded in the task notes): replacing RecordPrefillJobHandler.IdempotencyKey with a key that
// differs per call fails the marker, concurrent-delivery and separate-drafts tests below.

using FluentAssertions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Tests.Shared.Records;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression.Mcp;

public sealed class RecordPrefillJobIdempotencyTests
{
    private readonly RecordPrefillHarness _h = new();

    [Fact]
    public async Task Redelivery_OfAFinishedJob_RunsTheAiOnce_AndLeavesTheDraftAsTheFirstRunWroteIt()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);

        var first = await _h.Handler().ProcessAsync(job, CancellationToken.None);
        var afterFirst = await _h.ReadAsync(draft.DraftId);
        var second = await _h.Handler().ProcessAsync(job, CancellationToken.None);
        var retryCopy = await _h.Handler().ProcessAsync(job.CreateRetry(), CancellationToken.None);

        new[] { first, second, retryCopy }.Should().OnlyContain(o => o.Status == JobStatus.Completed);
        _h.AiCallCount.Should().Be(1);
        (await _h.ReadAsync(draft.DraftId)).Should().BeEquivalentTo(afterFirst, "the redelivery writes nothing");
    }

    [Fact]
    public async Task Redelivery_WhenTheDraftsKeyIsAlreadyMarkedProcessed_SkipsTheAi_AndTouchesNothing()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        await _h.Idempotency.MarkEventAsProcessedAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId), TimeSpan.FromHours(1));
        var writesBefore = _h.Cache.Writes.Count;

        var outcome = await _h.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _h.AiCallCount.Should().Be(0);
        _h.Cache.Writes.Should().HaveCount(writesBefore);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued);
    }

    [Fact]
    public async Task Redelivery_WhileTheFirstDeliveryIsStillRunning_RunsTheAiOnce()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        var inAi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gated = _h.AiAnswer;
        var calls = 0;
        _h.AiAnswer = async ct =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                inAi.TrySetResult();
                await release.Task; // only the first delivery waits: a duplicate that reaches the AI must fail the test, not hang it
            }

            return await gated(ct);
        };

        var firstRun = _h.Handler().ProcessAsync(job, CancellationToken.None);
        await inAi.Task;
        var duplicate = await _h.Handler().ProcessAsync(job, CancellationToken.None);
        release.SetResult();
        var first = await firstRun;

        duplicate.Status.Should().Be(JobStatus.Failed, "a refused lock is a retry, never done (#4300): the holder may be a dead delivery");
        first.Status.Should().Be(JobStatus.Completed);
        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed, "the retry finds the first delivery's marker");
        _h.AiCallCount.Should().Be(1);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
    }

    [Theory]
    [InlineData("held")]
    [InlineData("no answer")]
    public async Task ARefusedOrUnavailableLock_IsRetried_AndOnTheFinalDeliveryTheDraftSaysFailed(string why)
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        if (why == "held")
            (await _h.Idempotency.TryAcquireProcessingLockAsync(RecordPrefillJobHandler.IdempotencyKey(draft.DraftId), "another-job", TimeSpan.FromMinutes(5))).Should().BeTrue();
        _h.LockRedis.Down = why == "no answer";

        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued, "a retry is coming");

        job.DeliveryCount = JobContract.MaxDeliveryCount;
        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "the processor dead-letters it");
        _h.AiCallCount.Should().Be(0);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Failed);
    }

    [Fact]
    public async Task ATakeThatLandedWithoutAnAnswer_DoesNotCostTheRedeliveryItsPreFill()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.LockRedis.LoseAnswerOf = LockRedis.Take;

        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        _h.AiCallCount.Should().Be(1);
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
    }

    [Fact]
    public async Task ALockAnotherJobTookMeanwhile_IsLeftToIt_WhenTheFirstJobFinishes()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        var key = RecordPrefillJobHandler.IdempotencyKey(draft.DraftId);
        var gated = _h.AiAnswer;
        _h.AiAnswer = async ct =>
        {
            // This job's lock expires while the AI runs, and another job takes the key.
            await _h.Idempotency.ReleaseProcessingLockAsync(key, job.JobId.ToString("N"), CancellationToken.None);
            (await _h.Idempotency.TryAcquireProcessingLockAsync(key, "another-job", TimeSpan.FromMinutes(5), CancellationToken.None)).Should().BeTrue();
            return await gated(ct);
        };

        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        (await _h.Idempotency.IsProcessingLockHeldAsync(key, CancellationToken.None)).Should().BeTrue("the lock belongs to the other job now");
    }

    [Fact]
    public async Task Redelivery_OfOneDraftsJob_DoesNotSkipAnotherDraftsJob()
    {
        var first = await _h.CreateDraftAsync();
        var second = await _h.CreateDraftAsync();
        var firstJob = await _h.QueuedJobAsync(first);
        var secondJob = await _h.QueuedJobAsync(second);

        await _h.Handler().ProcessAsync(firstJob, CancellationToken.None);
        await _h.Handler().ProcessAsync(firstJob, CancellationToken.None);
        await _h.Handler().ProcessAsync(secondJob, CancellationToken.None);

        _h.AiCallCount.Should().Be(2, "one run per draft");
        (await _h.ReadAsync(second.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
    }

    [Fact]
    public async Task Redelivery_AfterAFailedAttemptThatWroteNoResult_RunsAgain()
    {
        var draft = await _h.CreateDraftAsync();
        var job = await _h.QueuedJobAsync(draft);
        _h.Cache.ThrowOnGet = true;
        (await _h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        _h.Cache.ThrowOnGet = false;

        var retry = await _h.Handler().ProcessAsync(job.CreateRetry(), CancellationToken.None);

        retry.Status.Should().Be(JobStatus.Completed);
        _h.AiCallCount.Should().Be(1, "a retry of a job that never reached the AI is not a duplicate");
        (await _h.ReadAsync(draft.DraftId))!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
    }
}
