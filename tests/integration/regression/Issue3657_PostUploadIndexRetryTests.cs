// Regression anchor for GitHub issue #3657 (spaarke-ai-platform-consolidation-r1 task 043, FR-21). A failed post-upload index attempt
// was logged and dropped: PostUploadIndexingEnqueuer.EnqueueIfApplicableAsync indexes inline, and when that returned a failure or threw
// it returned Failed and nothing else, so the document stayed out of search until a user pressed Send to Index.
//
// Pinned here: a failed or throwing inline attempt for a document now hands the file to RagIndexingJobHandler as one retryable
// RagIndexing job, while the caller's result and the upload are unchanged; the retry's idempotency key is per document item and per
// attempt (the item's 7-day completion marker from an earlier index must not turn it into a no-op); a retry that cannot be queued
// either also leaves the upload alone (the unindexed-document catch-up finds the document by its missing completion stamp); and the
// failure logs carry identifiers and the exception type only (ADR-015).
//
// The enqueuer is real. Doubles sit at its boundaries only: the inline indexer, and the Service Bus wire (JobSubmissionService mocked
// at its own method, as the enqueuer's own tests do).

using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3657_PostUploadIndexRetryTests
{
    private const string FileName = "privileged-settlement-terms.pdf";
    private const string DocumentId = "9a000000-3657-4000-8000-000000000001";

    private readonly Mock<IFileIndexingService> _inline = new();
    private readonly Mock<JobSubmissionService> _queue;
    private readonly Mock<IDocumentDataverseService> _documents = new(MockBehavior.Strict);
    private readonly CapturingLogger<PostUploadIndexingEnqueuer> _log = new();
    private readonly List<JobContract> _queued = [];
    private readonly List<bool> _tokenCancelledAtSubmit = [];
    private readonly List<(string DocumentId, UpdateDocumentRequest Update)> _stamps = [];
    private readonly PostUploadIndexingOptions _options = new();

    public Issue3657_PostUploadIndexRetryTests()
    {
        var sbOptions = Options.Create(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        _queue = new Mock<JobSubmissionService>(MockBehavior.Strict, sbOptions, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, ct) =>
            {
                _queued.Add(job);
                _tokenCancelledAtSubmit.Add(ct.IsCancellationRequested);
            })
            .Returns(Task.CompletedTask);
        StampsAccepted();
    }

    private void StampsAccepted() =>
        _documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback<string, UpdateDocumentRequest, CancellationToken>((id, update, _) => _stamps.Add((id, update)))
            .Returns(Task.CompletedTask);

    private PostUploadIndexingEnqueuer CreateSut() =>
        new(
            _inline.Object,
            _queue.Object,
            _documents.Object,
            TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"),
            Options.Create(_options),
            _log);

    private static PostUploadIndexingRequest Request(
        string? documentId = DocumentId,
        string correlationId = "corr-3657-a",
        long? size = 2048) =>
        new(
            TenantId: "tenant-3657",
            DriveId: "drive-abc",
            ItemId: "item-xyz",
            FileName: FileName,
            FileSizeBytes: size,
            ContentType: "application/pdf",
            DocumentId: documentId,
            ParentEntity: null,
            Source: "ComposeSave",
            CorrelationId: correlationId);

    private void InlineReturnsFailure(string message = "extraction error") =>
        _inline.Setup(s => s.IndexFileAsync(It.IsAny<FileIndexRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileIndexingResult { Success = false, ErrorMessage = message });

    private void InlineThrows(Exception exception) =>
        _inline.Setup(s => s.IndexFileAsync(It.IsAny<FileIndexRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);

    private Task<PostUploadIndexingResult> IndexAsync(PostUploadIndexingRequest request, CancellationToken ct = default) =>
        CreateSut().EnqueueIfApplicableAsync(request, new DefaultHttpContext(), ct);

    private static RagIndexingJobPayload Payload(JobContract job) =>
        JsonSerializer.Deserialize<RagIndexingJobPayload>(job.Payload!.RootElement.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    // ── the retry job ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheInlineAttemptReturnsAFailure_QueuesOneRetryJobAndTheResultIsUnchanged()
    {
        InlineReturnsFailure("extraction error");

        var result = await IndexAsync(Request());

        result.JobSubmitted.Should().BeFalse("the caller's result still says the inline attempt failed (Compose reads it)");
        result.FailureReason.Should().Be("extraction error");

        var job = _queued.Should().ContainSingle().Subject;
        job.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
        job.SubjectId.Should().Be(DocumentId);
        job.MaxAttempts.Should().Be(3);
        job.CorrelationId.Should().Be("corr-3657-a");
        var payload = Payload(job);
        payload.TenantId.Should().Be("tenant-3657");
        payload.DocumentId.Should().Be(DocumentId);
        payload.DriveId.Should().Be("drive-abc");
        payload.ItemId.Should().Be("item-xyz");
        payload.Source.Should().Be(PostUploadIndexingEnqueuer.RetrySource);

        // The producer-side lifecycle stamp: queued, never completed (only the indexing job stamps completion).
        var (stampedDocument, stamp) = _stamps.Should().ContainSingle().Subject;
        stampedDocument.Should().Be(DocumentId);
        stamp.SearchIndexQueuedOn.Should().NotBeNull();
        stamp.SearchIndexCompletedOn.Should().BeNull();
        stamp.SearchIndexed.Should().BeNull();
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheQueuedStampCannotBeWritten_TheRetryStandsAndTheUploadIsUnaffected()
    {
        InlineReturnsFailure();
        _documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse refused privileged-settlement-terms"));

        var result = await IndexAsync(Request());

        result.FailureReason.Should().Be("extraction error");
        _queued.Should().ContainSingle();
        var warning = _log.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.Contains("could not be stamped queued")).Should().ContainSingle().Subject;
        warning.Message.Should().Contain("InvalidOperationException").And.Contain(DocumentId).And.NotContain("privileged");
        warning.Exception.Should().BeNull();
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheInlineAttemptThrows_QueuesOneRetryJobAndTheUploadIsUnaffected()
    {
        InlineThrows(new InvalidOperationException("token expired"));

        var result = await IndexAsync(Request());

        result.JobSubmitted.Should().BeFalse();
        result.FailureReason.Should().Be("InvalidOperationException");
        _queued.Should().ContainSingle().Which.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheRetryKeyIsPerAttempt_NotTheItemsKeyAndStableForTheSameAttempt()
    {
        InlineReturnsFailure();

        await IndexAsync(Request(correlationId: "corr-1"));
        await IndexAsync(Request(correlationId: "corr-1"));
        await IndexAsync(Request(correlationId: "corr-2"));

        _queued.Select(j => j.IdempotencyKey).Should().Equal(
            "rag-index-drive-abc-item-xyz-version-retry-corr-1",
            "rag-index-drive-abc-item-xyz-version-retry-corr-1",
            "rag-index-drive-abc-item-xyz-version-retry-corr-2");
        _queued.Select(j => j.IdempotencyKey).Should().NotContain("rag-index-drive-abc-item-xyz",
            "the item's own key was marked by an earlier index and would turn the retry into a no-op for 7 days");
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheCallerSentNoCorrelationId_TheRetryKeyIsStillUniquePerAttempt()
    {
        InlineReturnsFailure();

        await IndexAsync(Request(correlationId: ""));
        await IndexAsync(Request(correlationId: ""));

        var keys = _queued.Select(j => j.IdempotencyKey).ToList();
        keys.Should().OnlyHaveUniqueItems("a key without an attempt id would be the item's own, already marked by an earlier index");
        keys.Should().OnlyContain(k => k.StartsWith("rag-index-drive-abc-item-xyz-version-retry-") && k != "rag-index-drive-abc-item-xyz");
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheCallersTokenIsAlreadyCancelled_TheRetryIsStillQueuedUnderItsOwnBudget()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        InlineThrows(new OperationCanceledException(cancelled.Token));

        var result = await IndexAsync(Request(), cancelled.Token);

        result.FailureReason.Should().Be("OperationCanceledException");
        _queued.Should().ContainSingle();
        _tokenCancelledAtSubmit.Should().Equal([false], "a client that disconnected must not be the reason the retry is lost");
    }

    // ── no retry ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheRequestNamesNoDocument_QueuesNoRetryAndSaysWhy()
    {
        // A queued job reads app-only, so it needs the document row; an OBO-only attempt cannot be repeated by it, and the
        // catch-up has no row to find.
        InlineReturnsFailure();

        var result = await IndexAsync(Request(documentId: null));

        result.FailureReason.Should().Be("extraction error");
        _queued.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("No retry job"));
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheInlineAttemptSucceeds_QueuesNoRetry()
    {
        _inline.Setup(s => s.IndexFileAsync(It.IsAny<FileIndexRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileIndexingResult { Success = true, ChunksIndexed = 4, Duration = TimeSpan.FromSeconds(1) });

        var result = await IndexAsync(Request());

        result.JobSubmitted.Should().BeTrue();
        _queued.Should().BeEmpty();
        _stamps.Should().ContainSingle().Which.Update.SearchIndexQueuedOn.Should().BeNull("the one write is the inline attempt's own completion stamp");
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheFileIsNotIndexableAtAll_QueuesNoRetry()
    {
        var result = await IndexAsync(Request(size: 0));

        result.SkipReason.Should().Be("EmptyFile");
        _queued.Should().BeEmpty();
        _inline.Verify(s => s.IndexFileAsync(It.IsAny<FileIndexRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── the retry cannot be queued either ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EnqueueIfApplicableAsync_TheRetryCannotBeQueuedEither_TheUploadSucceedsAndTheDocumentIsLeftUnstamped()
    {
        InlineThrows(new TimeoutException("search timed out"));
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("queue unavailable", ServiceBusFailureReason.ServiceCommunicationProblem));

        var result = await IndexAsync(Request());   // an exception here would fail the upload

        result.JobSubmitted.Should().BeFalse();
        result.FailureReason.Should().Be("TimeoutException", "the caller still gets the inline attempt's reason");
        // Nothing was queued, so nothing is stamped: no completion stamp and no queued stamp, which is what the catch-up selects.
        _stamps.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("left for the unindexed-document catch-up"));
    }

    // ── logs: identifiers and exception types only (ADR-015) ────────────────────────────────────────────────────────

    [Fact]
    public async Task EnqueueIfApplicableAsync_AThrownFailureAndARefusedRetry_LogIdentifiersAndExceptionTypesOnly()
    {
        InlineThrows(new InvalidOperationException("Cannot read page 3 of 'Privileged Settlement Terms'"));
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("queue says: privileged-settlement-terms", ServiceBusFailureReason.ServiceBusy));

        await IndexAsync(Request());

        var failures = _log.Entries.Where(e => e.Level >= LogLevel.Warning).ToList();
        failures.Should().NotBeEmpty();
        foreach (var entry in failures)
        {
            entry.Message.Should().NotContain(FileName, "file names are not logged on failures");
            entry.Message.Should().NotContain("privileged", "exception messages can carry file text");
            entry.Message.Should().NotContain("page 3");
            entry.Exception.Should().BeNull("the exception object carries its message");
        }

        var all = string.Join("\n", failures.Select(f => f.Message));
        all.Should().Contain("InvalidOperationException");
        all.Should().Contain("ServiceBusException");
        all.Should().Contain(DocumentId);
        all.Should().Contain("item-xyz");
        all.Should().Contain("corr-3657-a");
    }

    [Fact]
    public async Task EnqueueIfApplicableAsync_AReturnedFailure_LogsNoneOfItsMessage()
    {
        InlineReturnsFailure("page 3 of Privileged Settlement Terms could not be read");

        var result = await IndexAsync(Request());

        result.FailureReason.Should().Contain("Privileged", "the caller gets the reason; the log does not");
        _log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)
            .Should().OnlyContain(m => !m.Contains("Privileged") && !m.Contains(FileName));
    }

    [Fact]
    public async Task EnqueueAppOnlyIfApplicableAsync_TheQueueRefuses_LogsIdentifiersAndTheExceptionTypeOnly()
    {
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Service Bus rejected privileged-settlement-terms"));

        var result = await CreateSut().EnqueueAppOnlyIfApplicableAsync(Request(), CancellationToken.None);

        result.FailureReason.Should().Be("InvalidOperationException");
        var warning = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject;
        warning.Message.Should().NotContain(FileName).And.NotContain("rejected");
        warning.Message.Should().Contain("InvalidOperationException").And.Contain(DocumentId);
        warning.Exception.Should().BeNull();
    }

    // ── the logger ──────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
