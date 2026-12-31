// Regression anchor for GitHub issue #3657, criterion 7 (spaarke-ai-platform-consolidation-r1 task 043, owner decision 2026-12-09):
// the document profile writes the party names (organizations, people) that the files index stamps on every chunk, and on the app-only
// upload paths the first index is queued with the upload, before the profile exists. Those chunks kept empty party lists for good.
// The owner chose that a finished profile queues ONE re-index of its document itself (no new column, no comparison of two times).
//
// Pinned here: a profile job that completes queues exactly one app-only RagIndexing job for the document, under a key that differs
// from the upload's own index key (RagIndexingJobHandler marks a key processed for 7 days, so the same key would be a no-op) and is
// the same for a redelivery of that profile job but new for the next profile request; a profile that does not complete (Failed,
// NotSupported, any other failure) queues nothing; a fault of the re-index (the queue, the document read) never fails the profile;
// the seam's own switches and skips still apply; and the handler's logs carry identifiers and the exception type only (ADR-015).
//
// The handler and the enqueuer are real. Doubles sit at their boundaries only: the profile service (IAppOnlyAnalysisService), the
// idempotency store, the document row, and the Service Bus wire (JobSubmissionService mocked at its own method, as the enqueuer's own
// tests do).

using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3657_ProfileCompletionReindexTests
{
    private const string FileName = "privileged-settlement-terms.pdf";
    private const string Drive = "drive-3657";
    private const string Item = "item-3657";
    private const string Tenant = "tenant-3657";
    private static readonly Guid DocumentId = Guid.Parse("9a000000-3657-4000-8000-0000000000a1");

    /// <summary>The key of the index job the upload queued for the same file (<c>PostUploadIndexingEnqueuer</c>, no discriminator).</summary>
    private static readonly string UploadIndexKey = $"rag-index-{Drive}-{Item}";

    private readonly Mock<IAppOnlyAnalysisService> _analysis = new();
    private readonly Mock<IIdempotencyService> _idempotency = new();
    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<IFileIndexingService> _inline = new();
    private readonly Mock<JobSubmissionService> _queue;
    private readonly CapturingLogger<AppOnlyDocumentAnalysisJobHandler> _log = new();
    private readonly PostUploadIndexingOptions _options = new();
    private readonly Dictionary<string, string?> _config = new() { ["TENANT_ID"] = Tenant };
    private readonly List<JobContract> _queued = [];
    private readonly List<string> _events = [];

    public Issue3657_ProfileCompletionReindexTests()
    {
        var sbOptions = Options.Create(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        _queue = new Mock<JobSubmissionService>(MockBehavior.Strict, sbOptions, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((job, _) =>
            {
                _queued.Add(job);
                _events.Add("queued");
            })
            .Returns(Task.CompletedTask);

        _idempotency.Setup(x => x.IsEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _idempotency.Setup(x => x.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _idempotency.Setup(x => x.MarkEventAsProcessedAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("marked"))
            .Returns(Task.CompletedTask);
        _idempotency.Setup(x => x.ReleaseProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        ProfileCompletes();
        DocumentRowIs(Document());
    }

    // ── fixtures ────────────────────────────────────────────────────────────────────────────────────────────────────

    // The document's first index has completed (the order this re-index exists for: the upload's index ran before the profile). A
    // document with no completed index queues no re-index (GitHub #3667); that order is pinned in Issue3667_ProfileReindexDoubleIndexTests.
    private static DocumentEntity Document(long? size = 2048, string? mime = "application/pdf", string fileName = FileName) => new()
    {
        Id = DocumentId.ToString(),
        Name = fileName,
        FileName = fileName,
        FileSize = size,
        MimeType = mime,
        GraphDriveId = Drive,
        GraphItemId = Item,
        Status = DocumentStatus.Active,
        SearchIndexCompletedOn = new DateTime(2026, 12, 11, 14, 17, 10, DateTimeKind.Utc),
    };

    private void DocumentRowIs(DocumentEntity? row) =>
        _documents.Setup(d => d.GetDocumentAsync(DocumentId.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync(row);

    private void ProfileCompletes() =>
        _analysis.Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Success(DocumentId, profileUpdate: null));

    private void ProfileReturns(string error) =>
        _analysis.Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppOnlyDocumentAnalysisResult.Failed(DocumentId, error));

    private PostUploadIndexingEnqueuer Enqueuer() =>
        new(
            _inline.Object,
            _queue.Object,
            _documents.Object,
            TestDocumentIndexParentResolver.Over(),
            Mock.Of<ISearchIndexNameResolver>(r => r.GetDefaultIndexName() == "spaarke-files-index"),
            Options.Create(_options),
            NullLogger<PostUploadIndexingEnqueuer>.Instance);

    private IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(_config).Build();

    private AppOnlyDocumentAnalysisJobHandler CreateSut() =>
        new(
            _analysis.Object,
            _idempotency.Object,
            new Mock<DocumentTelemetry>().Object,
            _log,
            new Sprk.Bff.Api.Services.Office.OfficeJobStatusService(
                Mock.Of<IProcessingJobService>(),
                Mock.Of<Sprk.Bff.Api.Services.Office.IJobStatusService>(),
                TimeProvider.System,
                NullLogger<Sprk.Bff.Api.Services.Office.OfficeJobStatusService>.Instance),
            _documents.Object,
            Enqueuer(),
            Configuration());

    private static JobContract ProfileJob(Guid? jobId = null, Guid? requestId = null) => new()
    {
        JobId = jobId ?? Guid.NewGuid(),
        JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
        SubjectId = DocumentId.ToString(),
        CorrelationId = "corr-3657-profile",
        IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(DocumentId, requestId),
        Attempt = 1,
        MaxAttempts = 3,
        Payload = JsonDocument.Parse(JsonSerializer.Serialize(new AppOnlyDocumentAnalysisPayload
        {
            DocumentId = DocumentId,
            Source = "ExternalUpload",
            EnqueuedAt = DateTimeOffset.UtcNow,
        })),
    };

    private static RagIndexingJobPayload Payload(JobContract job) =>
        JsonSerializer.Deserialize<RagIndexingJobPayload>(job.Payload!.RootElement.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private static string ReindexKey(JobContract profileJob) => $"{UploadIndexKey}-version-profile-{profileJob.JobId:N}";

    // ── a completed profile queues one re-index ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_AProfileThatCompletes_QueuesExactlyOneReindexWithTheProfileJobsKey()
    {
        var job = ProfileJob();

        var outcome = await CreateSut().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var queued = _queued.Should().ContainSingle("one profile completion queues one re-index").Subject;
        queued.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
        queued.IdempotencyKey.Should().Be(ReindexKey(job));
        queued.IdempotencyKey.Should().NotBe(UploadIndexKey, "the upload's own key is marked processed for 7 days, so the same key would be a no-op");
        queued.SubjectId.Should().Be(DocumentId.ToString());
        queued.CorrelationId.Should().Be("corr-3657-profile");
        queued.MaxAttempts.Should().Be(3);

        var payload = Payload(queued);
        payload.TenantId.Should().Be(Tenant);
        payload.DriveId.Should().Be(Drive);
        payload.ItemId.Should().Be(Item);
        payload.DocumentId.Should().Be(DocumentId.ToString());
        payload.FileName.Should().Be(FileName);
        payload.Source.Should().Be(AppOnlyDocumentAnalysisJobHandler.ReindexSource);
        payload.ParentEntity.Should().BeNull("the index job recovers the parent from the document row");
    }

    [Fact]
    public async Task ProcessAsync_AProfileThatCompletes_QueuesTheReindexBeforeTheProcessedMarker()
    {
        // A crash between the send and the marker redelivers the job, which repeats the same key; the other order would lose the re-index.
        await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        _events.Should().Equal("queued", "marked");
    }

    [Fact]
    public async Task ProcessAsync_AProfileThatCompletes_SendsNothingElseAndReadsTheDocumentOnce()
    {
        await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        _queued.Should().HaveCount(1);
        _documents.Verify(d => d.GetDocumentAsync(DocumentId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        _inline.VerifyNoOtherCalls(); // the app-only path never indexes inline
    }

    [Fact]
    public void ReindexDiscriminator_IsTheProfileJobsOwnId()
    {
        var jobId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        AppOnlyDocumentAnalysisJobHandler.ReindexDiscriminator(jobId).Should().Be("profile-11111111222233334444555555555555");
    }

    // ── a profile that does not complete queues nothing ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Document has no file reference")]            // the service stamped NotSupported
    [InlineData("File type '.xyz' not supported")]            // the service stamped NotSupported
    [InlineData("Document not found")]                        // never reached the status
    [InlineData("Document storage could not be verified")]    // the service stamped Failed
    [InlineData("Failed to download file")]                   // Failed (transient)
    [InlineData("Text extraction failed")]                    // Failed
    [InlineData("action produced no mappable profile fields")] // Failed
    public async Task ProcessAsync_AProfileThatFailsOrIsNotSupported_QueuesNothing(string error)
    {
        ProfileReturns(error);

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().NotBe(JobStatus.Completed);
        _queued.Should().BeEmpty();
        _documents.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _events.Should().NotContain("marked", "a profile that did not complete is not marked processed");
    }

    [Fact]
    public async Task ProcessAsync_TheProfileThrows_QueuesNothing()
    {
        _analysis.Setup(a => a.AnalyzeDocumentAsync(DocumentId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("model refused"));

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().NotBe(JobStatus.Completed);
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_AProfileTheMarkerAlreadyCovers_RunsNoProfileAndQueuesNothing()
    {
        // A redelivery after a finished delivery: the handler stops at the marker, so the profile does not run again and nothing is queued twice.
        _idempotency.Setup(x => x.IsEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
        _analysis.Verify(a => a.AnalyzeDocumentAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── the key: redelivery repeats it, the next profile request has its own ───────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_ARedeliveredProfileJob_SendsTheSameKey()
    {
        // A crash after the send and before the marker: the same job is delivered again, re-profiles, and queues again under the same key
        // (the index handler's marker drops the second one).
        var job = ProfileJob();
        var sut = CreateSut();

        await sut.ProcessAsync(job, CancellationToken.None);
        await sut.ProcessAsync(job, CancellationToken.None);

        _queued.Should().HaveCount(2);
        _queued.Select(q => q.IdempotencyKey).Distinct().Should().ContainSingle().Which.Should().Be(ReindexKey(job));
    }

    [Fact]
    public async Task ProcessAsync_ALaterProfileOfTheSameDocument_SendsADifferentKey()
    {
        // A re-profile (a version save, a Generate Profile request, an automatic profile after the marker expired) is a new job: it must
        // not meet the earlier re-index's 7-day marker.
        var first = ProfileJob();
        var second = ProfileJob(requestId: Guid.NewGuid());
        var sut = CreateSut();

        await sut.ProcessAsync(first, CancellationToken.None);
        await sut.ProcessAsync(second, CancellationToken.None);

        _queued.Select(q => q.IdempotencyKey).Should().Equal(ReindexKey(first), ReindexKey(second));
        _queued.Select(q => q.IdempotencyKey).Should().NotContain(UploadIndexKey);
    }

    // ── a fault of the re-index never fails the profile ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_TheQueueRefusesTheReindex_TheProfileStillCompletesAndIsMarkedProcessed()
    {
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Service Bus rejected {FileName}"));

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "the profile result stands");
        _events.Should().Equal("marked");
        _idempotency.Verify(x => x.ReleaseProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("[ProfileReindex]"));
    }

    [Fact]
    public async Task ProcessAsync_TheDocumentCannotBeRead_TheProfileStillCompletes()
    {
        _documents.Setup(d => d.GetDocumentAsync(DocumentId.ToString(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse timed out reading privileged-settlement-terms"));

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
        _events.Should().Equal("marked");
    }

    [Fact]
    public async Task ProcessAsync_TheReindexFaults_LogsIdentifiersAndTheExceptionTypeOnly()
    {
        _queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Service Bus rejected {FileName}"));
        var job = ProfileJob();

        await CreateSut().ProcessAsync(job, CancellationToken.None);

        _log.Entries.Should().NotBeEmpty();
        _log.Entries.Should().OnlyContain(
            e => !e.Message.Contains(FileName) && !e.Message.Contains("rejected") && e.Exception == null,
            "no file name, no exception message and no exception object may reach a log (ADR-015)");
        var warning = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject;
        warning.Message.Should().Contain("InvalidOperationException").And.Contain(DocumentId.ToString()).And.Contain(job.JobId.ToString());
    }

    [Fact]
    public async Task ProcessAsync_AQueuedReindex_LogsItsIdentifiersOnly()
    {
        await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        _log.Entries.Should().OnlyContain(e => !e.Message.Contains(FileName));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("Queued re-index job") && e.Message.Contains(DocumentId.ToString()));
    }

    // ── the seam's own switches and skips still apply ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_PostUploadIndexingIsSwitchedOff_QueuesNothingAndTheProfileStands()
    {
        _options.PostUploadEnqueueEnabled = false;

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0L, "application/pdf", "empty.pdf")]                 // EmptyFile
    [InlineData(300L * 1024 * 1024, "application/pdf", "huge.pdf")]  // FileTooLarge (default cap 200 MB)
    [InlineData(2048L, "video/mp4", "recording.mp4")]                // NonIndexableContentType
    public async Task ProcessAsync_TheSeamSkipsTheFile_QueuesNothingAndTheProfileStands(long size, string mime, string fileName)
    {
        DocumentRowIs(Document(size, mime, fileName));

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_TheDocumentRowHasNoFilePointer_QueuesNothingAndTheProfileStands()
    {
        var row = Document();
        row.GraphItemId = null;
        DocumentRowIs(row);

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_TheDocumentRowIsGone_QueuesNothingAndTheProfileStands()
    {
        DocumentRowIs(null);

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_NoTenantIsConfigured_QueuesNothingAndTheProfileStands()
    {
        _config.Clear();

        var outcome = await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("no tenant"));
    }

    [Fact]
    public async Task ProcessAsync_TheTenantComesFromAzureAdWhenTenantIdIsUnset()
    {
        _config.Clear();
        _config["AzureAd:TenantId"] = "tenant-from-azuread";

        await CreateSut().ProcessAsync(ProfileJob(), CancellationToken.None);

        Payload(_queued.Should().ContainSingle().Subject).TenantId.Should().Be("tenant-from-azuread");
    }

    [Fact]
    public async Task ProcessAsync_AHandlerBuiltWithoutTheIndexingSeam_StillCompletesTheProfile()
    {
        // The handler's other tests construct it with five arguments.
        var sut = new AppOnlyDocumentAnalysisJobHandler(
            _analysis.Object,
            _idempotency.Object,
            new Mock<DocumentTelemetry>().Object,
            _log,
            new Sprk.Bff.Api.Services.Office.OfficeJobStatusService(
                Mock.Of<IProcessingJobService>(),
                Mock.Of<Sprk.Bff.Api.Services.Office.IJobStatusService>(),
                TimeProvider.System,
                NullLogger<Sprk.Bff.Api.Services.Office.OfficeJobStatusService>.Instance));

        var outcome = await sut.ProcessAsync(ProfileJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        _queued.Should().BeEmpty();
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
