using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Jobs.Handlers;

/// <summary>
/// Unit tests for RagIndexingJobHandler.
///
/// Verifies:
/// - Successful pipeline call emits JobOutcome.Completed
/// - Idempotency key format: rag-index-{driveId}-{itemId} when not pre-set
/// - Idempotency check prevents duplicate processing
/// - Exception from pipeline produces a failure/poisoned outcome
/// </summary>
public class RagIndexingJobHandlerTests
{
    private readonly Mock<IFileIndexingService> _fileIndexingServiceMock;
    private readonly Mock<IIdempotencyService> _idempotencyServiceMock;
    private readonly Mock<IDataverseService> _dataverseServiceMock;
    private readonly Mock<ISearchIndexNameResolver> _searchIndexNameResolverMock;
    private readonly Mock<ILogger<RagIndexingJobHandler>> _loggerMock;
    private readonly RagIndexingJobHandler _handler;

    private const string TestTenantId = "tenant-abc";
    private const string TestDriveId = "drive-001";
    private const string TestItemId = "item-001";
    private const string TestDocumentId = "doc-001";
    private const string TestFileName = "contract.pdf";

    public RagIndexingJobHandlerTests()
    {
        _fileIndexingServiceMock = new Mock<IFileIndexingService>();
        _idempotencyServiceMock = new Mock<IIdempotencyService>();
        _dataverseServiceMock = new Mock<IDataverseService>();
        _searchIndexNameResolverMock = new Mock<ISearchIndexNameResolver>();
        _loggerMock = new Mock<ILogger<RagIndexingJobHandler>>();

        // FR-26 / G-9: the single canonical tenant-default index. The handler stamps this on the
        // Dataverse tracking field when no per-record index resolves (replacing the deprecated
        // Analysis:SharedIndexName read).
        _searchIndexNameResolverMock
            .Setup(x => x.GetDefaultIndexName())
            .Returns("spaarke-files-index");

        // RagTelemetry is a concrete class — create a real instance.
        // Its methods are not virtual so cannot be mocked; telemetry
        // behaviour is verified through integration tests (see note in
        // AppOnlyDocumentAnalysisJobHandlerTests).
        var telemetry = new RagTelemetry();

        _handler = new RagIndexingJobHandler(
            _fileIndexingServiceMock.Object,
            _idempotencyServiceMock.Object,
            _dataverseServiceMock.Object,
            _searchIndexNameResolverMock.Object,
            TestDocumentIndexParentResolver.Over(_dataverseServiceMock.Object),
            telemetry,
            new global::Sprk.Bff.Api.Services.NotificationService(_bellEntitiesMock.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<global::Sprk.Bff.Api.Services.NotificationService>.Instance),
            _loggerMock.Object,
            TestMigrationGuard.Over(_dataverseServiceMock.Object));
    }

    // bff-performance-r1 FR-02: the Dataverse calls of the index-failed bell (the uploader's systemuser lookup, the appnotification).
    private readonly Mock<IGenericEntityService> _bellEntitiesMock = new();

    #region Helper Methods

    private static JobContract CreateJobContract(
        string? driveId = null,
        string? itemId = null,
        string? documentId = null,
        string? idempotencyKey = null)
    {
        var payload = new RagIndexingJobPayload
        {
            TenantId = TestTenantId,
            DriveId = driveId ?? TestDriveId,
            ItemId = itemId ?? TestItemId,
            FileName = TestFileName,
            DocumentId = documentId ?? TestDocumentId,
            Source = "UnitTest",
            EnqueuedAt = DateTimeOffset.UtcNow
        };

        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = documentId ?? TestDocumentId,
            CorrelationId = Guid.NewGuid().ToString(),
            IdempotencyKey = idempotencyKey ?? string.Empty,
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload))
        };
    }

    private void SetupSuccessfulIdempotencyFlow(string idempotencyKey = "")
    {
        _idempotencyServiceMock
            .Setup(x => x.IsEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _idempotencyServiceMock
            .Setup(x => x.TryAcquireProcessingLockAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _idempotencyServiceMock
            .Setup(x => x.MarkEventAsProcessedAsync(
                It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _idempotencyServiceMock
            .Setup(x => x.ReleaseProcessingLockAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    #endregion

    #region JobType Tests

    [Fact]
    public void JobType_ReturnsCorrectValue()
    {
        _handler.JobType.Should().Be("RagIndexing");
    }

    [Fact]
    public void JobTypeName_Constant_HasExpectedValue()
    {
        RagIndexingJobHandler.JobTypeName.Should().Be("RagIndexing");
    }

    #endregion

    #region Successful Pipeline Call

    [Fact]
    public async Task ProcessAsync_SuccessfulIndexing_CallsFileIndexingService()
    {
        // Arrange
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(
                chunksIndexed: 5,
                duration: TimeSpan.FromSeconds(1)));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — FileIndexingService was called with correct parameters
        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(
                It.Is<FileIndexRequest>(r =>
                    r.DriveId == TestDriveId &&
                    r.ItemId == TestItemId &&
                    r.TenantId == TestTenantId &&
                    r.FileName == TestFileName),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Data onboarding task 016 (FR-19, design §9.3): the payload's document is read for its guard columns first. A document of an
    // unreleased batch, or one migrated without its content, is not indexed; the job completes without a processed marker.
    [Theory]
    [InlineData(Spaarke.Dataverse.Onboarding.ImportBatchStatus.Loaded, false, false)]
    [InlineData(Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released, true, false)]
    [InlineData(Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released, false, true)]
    public async Task ProcessAsync_MigrationGuard_IndexesOnlyAReleasedDocumentWithItsContent(
        Spaarke.Dataverse.Onboarding.ImportBatchStatus status, bool contentNotMigrated, bool indexed)
    {
        var documentId = Guid.NewGuid();
        var batch = Guid.NewGuid();
        _dataverseServiceMock.WithBatch(batch, status);
        _dataverseServiceMock.WithColumns("sprk_document", "sprk_importbatch", "sprk_contentnotmigrated"); // task 012 applied
        _dataverseServiceMock
            .Setup(d => d.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_document", documentId)
            {
                ["sprk_importbatch"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_importbatch", batch),
                ["sprk_contentnotmigrated"] = contentNotMigrated,
            });
        SetupSuccessfulIdempotencyFlow();
        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 1, duration: TimeSpan.FromSeconds(1)));

        var result = await _handler.ProcessAsync(CreateJobContract(documentId: documentId.ToString()), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()),
            indexed ? Times.Once() : Times.Never());
        if (!indexed)
        {
            _idempotencyServiceMock.Verify(
                x => x.MarkEventAsProcessedAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    // Owner decision 2026-12-14 (tolerant reads; the BFF may deploy before task 012): where the document table has neither guard
    // column, the guard reads no row and the job indexes as it did before task 016. Before, the guard's retrieve named both columns,
    // faulted, and every per-document index job failed, was retried and was dead-lettered.
    [Fact]
    public async Task ProcessAsync_MigrationGuard_WhereTask012sColumnsAreAbsent_IndexesAsBefore()
    {
        var documentId = Guid.NewGuid();
        _dataverseServiceMock.WithColumns("sprk_document"); // task 012 not applied: neither column exists
        _dataverseServiceMock // the handler's own document reads (parent decision) answer as for a native document
            .Setup(d => d.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_document", documentId));
        _dataverseServiceMock // a read that names a guard column faults, as Dataverse does where the column is absent
            .Setup(d => d.RetrieveAsync("sprk_document", documentId, It.Is<string[]>(c => c.Contains("sprk_importbatch")), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault>(
                new Microsoft.Xrm.Sdk.OrganizationServiceFault { ErrorCode = unchecked((int)0x80041103), Message = "'sprk_document' entity doesn't contain attribute with Name = 'sprk_importbatch'" },
                "'sprk_document' entity doesn't contain attribute with Name = 'sprk_importbatch'"));
        SetupSuccessfulIdempotencyFlow();
        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 1, duration: TimeSpan.FromSeconds(1)));

        var result = await _handler.ProcessAsync(CreateJobContract(documentId: documentId.ToString()), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed, result.ErrorMessage);
        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _dataverseServiceMock.Verify(
            d => d.RetrieveAsync("sprk_document", documentId, It.Is<string[]>(c => c.Contains("sprk_importbatch")), It.IsAny<CancellationToken>()), Times.Never,
            "no guard column exists, so the guard reads no row");
    }

    [Fact]
    public async Task ProcessAsync_SuccessfulIndexing_ReturnsJobOutcomeSucceeded()
    {
        // Arrange
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(
                chunksIndexed: 10,
                duration: TimeSpan.FromSeconds(2)));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — JobOutcome.Success maps to JobStatus.Completed
        result.Should().NotBeNull();
        result.Status.Should().Be(JobStatus.Completed);
        result.JobId.Should().Be(job.JobId);
        result.JobType.Should().Be(RagIndexingJobHandler.JobTypeName);
    }

    // ebilling-r1 task 028 (FR-16): a file the indexing service deliberately skipped (E-Billing Output Files container)
    // completes the job — no retry, no dead letter — but the document is NOT stamped as indexed.

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]   // control: an indexed file is stamped
    public async Task ProcessAsync_SkippedFile_CompletesWithoutStampingTheDocumentAsIndexed(bool skipped, int stamps)
    {
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();
        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(skipped
                ? FileIndexingResult.Skip(FileIndexingService.NonIndexedContainerReason, TestDocumentId, TestItemId)
                : FileIndexingResult.Succeeded(chunksIndexed: 3, duration: TimeSpan.FromSeconds(1)));

        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        _dataverseServiceMock.Verify(
            x => x.UpdateDocumentAsync(TestDocumentId, It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()),
            Times.Exactly(stamps));
    }

    #endregion

    #region Idempotency Key Format

    [Fact]
    public async Task ProcessAsync_NoIdempotencyKey_BuildsKeyFromDriveIdAndItemId()
    {
        // Arrange — no pre-set idempotency key, handler should build it as rag-index-{driveId}-{itemId}
        var driveId = "drive-xyz";
        var itemId = "item-xyz";
        var job = CreateJobContract(driveId: driveId, itemId: itemId, idempotencyKey: string.Empty);
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(
                chunksIndexed: 3,
                duration: TimeSpan.FromSeconds(1)));

        // Act
        await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — idempotency service called with the rag-index-{driveId}-{itemId} key
        var expectedKey = $"rag-index-{driveId}-{itemId}";

        _idempotencyServiceMock.Verify(
            x => x.IsEventProcessedAsync(
                expectedKey,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WithPreSetIdempotencyKey_UsesProvidedKey()
    {
        // Arrange — when AnalysisOrchestrationService sets the key to "{tenantId}:{documentId}"
        var customKey = $"{TestTenantId}:{TestDocumentId}";
        var job = CreateJobContract(idempotencyKey: customKey);
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(
                chunksIndexed: 3,
                duration: TimeSpan.FromSeconds(1)));

        // Act
        await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — the pre-set key is used as-is (handler does not override when key is non-empty)
        _idempotencyServiceMock.Verify(
            x => x.IsEventProcessedAsync(customKey, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Idempotency — Duplicate Prevention

    [Fact]
    public async Task ProcessAsync_AlreadyProcessed_ReturnsSuccessWithoutCallingPipeline()
    {
        // Arrange — mark as already processed
        var job = CreateJobContract();

        _idempotencyServiceMock
            .Setup(x => x.IsEventProcessedAsync(
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — success returned, indexing service never called
        result.Status.Should().Be(JobStatus.Completed);

        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region Failure Scenarios

    [Fact]
    public async Task ProcessAsync_InvalidPayload_ReturnsPoisonedOutcome()
    {
        // Arrange — job with null payload (cannot parse driveId/itemId)
        var job = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = "test",
            CorrelationId = Guid.NewGuid().ToString(),
            Attempt = 1,
            Payload = null
        };

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert
        result.Status.Should().Be(JobStatus.Poisoned);
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ProcessAsync_PipelineThrowsHttpRequestException_ReturnsFailedOutcome()
    {
        // Arrange — transient HTTP error should produce a retryable failure
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Service temporarily unavailable"));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — HTTP errors are transient → retryable → JobStatus.Failed
        result.Status.Should().Be(JobStatus.Failed);
        result.ErrorMessage.Should().Contain("temporarily unavailable");
    }

    [Fact]
    public async Task ProcessAsync_PipelineThrowsPermanentException_ReturnsPoisonedOutcome()
    {
        // Arrange — non-retryable exception should produce a poisoned (dead-letter) outcome
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Unexpected configuration error"));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — non-HTTP exceptions are permanent → dead-lettered → JobStatus.Poisoned
        result.Status.Should().Be(JobStatus.Poisoned);
        result.ErrorMessage.Should().Contain("Unexpected configuration error");
    }

    [Fact]
    public async Task ProcessAsync_IndexingFails_StorageNotVerified_ReturnsPoisonedOutcome()
    {
        // Arrange — the file is not in a container its record may use: no redelivery changes that
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Failed(FileIndexingResult.StorageUnverifiedError));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — a permanent failure (dead-lettered at once), not retried as transient
        result.Status.Should().Be(JobStatus.Poisoned);
    }

    [Fact]
    public async Task ProcessAsync_IndexingFails_PermanentError_ReturnsPoisonedOutcome()
    {
        // Arrange — pipeline returns failure with "not found" message → permanent
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Failed("Document not found in SharePoint Embedded"));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — "not found" is a permanent failure
        result.Status.Should().Be(JobStatus.Poisoned);
        result.ErrorMessage.Should().Contain("not found");
    }

    [Fact]
    public void DescribeRuntime_NamesTheRunningRuntimeAndAspNetCore()
    {
        var described = global::Sprk.Bff.Api.Infrastructure.DI.StartupDiagnostics.DescribeRuntime();

        described.Should().StartWith(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        described.Should().Contain("; Microsoft.AspNetCore.App ").And.NotContain("+").And.NotContain("unknown");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // #4300: the lock's store gave no answer
    public async Task ProcessAsync_LockNotAcquired_IsRetried_WithoutProcessing(bool storeFault)
    {
        // Arrange — another instance holds the processing lock
        var job = CreateJobContract();

        _idempotencyServiceMock
            .Setup(x => x.IsEventProcessedAsync(
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _idempotencyServiceMock
            .Setup(x => x.TryAcquireProcessingLockAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Returns(storeFault
                ? Task.FromException<bool>(new ProcessingLockUnavailableException("Redis is not connected"))
                : Task.FromResult(false)); // Lock held by another instance

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — a retry, never done or poisoned: the holder may be a dead attempt, or fail later (#4300)
        result.Status.Should().Be(JobStatus.Failed);

        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region Lock Release

    [Fact]
    public async Task ProcessAsync_IndexingFails_StillReleasesProcessingLock()
    {
        // Arrange
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Failed("Transient error"));

        // Act
        await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — lock is always released in the finally block
        _idempotencyServiceMock.Verify(
            x => x.ReleaseProcessingLockAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Search-Index Lifecycle Dual-Write (R3 FR-3H3.2 / AC-H3.2 — task 062)

    /// <summary>
    /// R3 FR-3H3.2 / AC-H3.2: when indexing completes successfully, the handler MUST
    /// dual-write — set the new <c>SearchIndexCompletedOn</c> lifecycle marker AND keep
    /// the legacy <c>SearchIndexed</c>=true + <c>SearchIndexedOn</c> for the duration of
    /// R3 + one sprint per spec assumption line 366.
    ///
    /// The dual-write lives at three writer call-sites; this test covers the background
    /// (Service Bus) path. The other two (RagEndpoints.IndexFile, RagEndpoints.SendToIndex)
    /// are covered by the model-contract tests in
    /// <c>DataverseEntitySchemaTests.BuildEntity_OnCompletion_DualWritesNewAndLegacyFields</c>.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_SuccessfulIndexing_DualWritesNewAndLegacySearchIndexFields()
    {
        // Arrange
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 5, duration: TimeSpan.FromSeconds(1)));

        UpdateDocumentRequest? capturedUpdate = null;
        _dataverseServiceMock
            .Setup(x => x.UpdateDocumentAsync(
                It.IsAny<string>(),
                It.IsAny<UpdateDocumentRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, UpdateDocumentRequest, CancellationToken>((_, req, _) => capturedUpdate = req)
            .Returns(Task.CompletedTask);

        var before = DateTime.UtcNow;

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        var after = DateTime.UtcNow;

        // Assert
        result.Status.Should().Be(JobStatus.Completed);

        capturedUpdate.Should().NotBeNull(
            "the handler MUST call IDocumentDataverseService.UpdateDocumentAsync after successful indexing");

        // New canonical lifecycle marker (R3+)
        capturedUpdate!.SearchIndexCompletedOn.Should().NotBeNull(
            "AC-H3.2: completed doc has sprk_searchindexcompletedon set");
        capturedUpdate.SearchIndexCompletedOn!.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(after,
            "SearchIndexCompletedOn should be stamped at UtcNow during the handler execution window");

        // Legacy dual-write (preserved during R3 transition per spec line 366)
        capturedUpdate.SearchIndexed.Should().BeTrue(
            "AC-H3.2: completed doc still has sprk_searchindexed=true (dual-write transition)");
        capturedUpdate.SearchIndexedOn.Should().Be(capturedUpdate.SearchIndexCompletedOn,
            "legacy SearchIndexedOn MUST mirror the new SearchIndexCompletedOn during dual-write");

        // Index routing (FR-26 / G-9): when no per-record index resolves, the stamp is the single
        // canonical tenant default from ISearchIndexNameResolver.GetDefaultIndexName()
        // (AiSearch:KnowledgeIndexName) — NOT the deprecated Analysis:SharedIndexName.
        capturedUpdate.SearchIndexName.Should().Be("spaarke-files-index",
            "the completion writer stamps the canonical default index resolved via the resolver");

        // Queuedon MUST NOT be set on completion — that was stamped at enqueue time
        capturedUpdate.SearchIndexQueuedOn.Should().BeNull(
            "completion writer does not re-stamp queuedon — that was set at the enqueue site");
    }

    /// <summary>
    /// R3 FR-3H3.2 failure semantics: when indexing fails (transient or permanent), the
    /// handler MUST NOT write the completion fields — the document remains in its previous
    /// state (either queued or untouched), and the next retry attempt has a fresh chance
    /// to complete. This preserves the contract that <c>SearchIndexCompletedOn</c> is
    /// stamped only on confirmed success, fixing the long-standing pitfall.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_IndexingFailure_DoesNotWriteCompletionFields()
    {
        // Arrange — failure path
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Failed("Transient downstream error"));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — failure outcome, no completion writes
        result.Status.Should().NotBe(JobStatus.Completed,
            "transient failure should result in JobStatus.Failed (retryable) — not Completed");

        _dataverseServiceMock.Verify(
            x => x.UpdateDocumentAsync(
                It.IsAny<string>(),
                It.IsAny<UpdateDocumentRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Never,
            "on indexing failure the handler MUST NOT stamp SearchIndexCompletedOn — that would lie about completion");
    }

    /// <summary>
    /// R3 FR-3H3.2: when the Dataverse update itself throws (e.g., entity locked,
    /// transient network blip), the handler MUST swallow the exception and still report
    /// the job as successful — indexing did succeed, the Dataverse tracking-field update
    /// is non-critical. Mirrors the existing try/catch around the legacy SearchIndexed=true
    /// write; the new dual-write must preserve this resilience guarantee.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_DataverseUpdateFails_StillReportsSuccessfulOutcome()
    {
        // Arrange
        var job = CreateJobContract();
        SetupSuccessfulIdempotencyFlow();

        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(
                It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 5, duration: TimeSpan.FromSeconds(1)));

        _dataverseServiceMock
            .Setup(x => x.UpdateDocumentAsync(
                It.IsAny<string>(),
                It.IsAny<UpdateDocumentRequest>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse entity locked"));

        // Act
        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        // Assert — indexing succeeded; Dataverse update failure is non-fatal
        result.Status.Should().Be(JobStatus.Completed,
            "Dataverse tracking write is non-critical — indexing succeeded so the job outcome is Completed");
    }

    #endregion

    #region Parent recovery (#1510, unified-access-control-r2 task 177)

    private static readonly Guid FiledDocument = Guid.Parse("4d000000-0000-4000-8000-0000000017b1");
    private static readonly Guid FiledProject = Guid.Parse("4d000000-0000-4000-8000-0000000017b2");

    private static JobContract ParentlessJobFor(Guid documentId)
    {
        var payload = new RagIndexingJobPayload
        {
            TenantId = TestTenantId,
            DriveId = TestDriveId,
            ItemId = TestItemId,
            FileName = TestFileName,
            DocumentId = documentId.ToString("D"),
            Source = "DocumentRelocation",
        };
        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = documentId.ToString("D"),
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
        };
    }

    private Func<FileIndexRequest?> CaptureIndexRequest()
    {
        FileIndexRequest? captured = null;
        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .Callback<FileIndexRequest, CancellationToken>((r, _) => captured = r)
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 2, duration: TimeSpan.FromSeconds(1)));
        return () => captured;
    }

    /// <summary>#1510 probe: a payload with no parent but a document id is indexed under the document row's parent.</summary>
    [Fact]
    public async Task Issue1510_APayloadWithNoParent_IsIndexedUnderTheParentTheDocumentRowNames()
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", FiledDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_document", FiledDocument)
            {
                ["sprk_project"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_project", FiledProject) { Name = "Harbor Expansion" },
            });

        var result = await _handler.ProcessAsync(ParentlessJobFor(FiledDocument), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        indexed()!.ParentEntity.Should().Be(new ParentEntityContext("project", FiledProject.ToString(), "Harbor Expansion"));
    }

    /// <summary>
    /// GitHub #3223: the row cannot be read (Dataverse throttled or timed out), so nothing was decided about the parent. Writing
    /// "no parent" from that would un-file the document with the job reported as a success and nothing retrying: the job
    /// FAILS (retryable) and nothing is written to the index.
    /// </summary>
    [Fact]
    public async Task Issue3223_AnUnreadableDocumentRow_FailsTheJobForRetry_AndWritesNothing()
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", FiledDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Dataverse unavailable"));

        var result = await _handler.ProcessAsync(ParentlessJobFor(FiledDocument), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Failed, "a failed outcome is what the job runner retries; Completed would never be retried");
        indexed().Should().BeNull("the index is not written when the parent is undecided");
        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>GitHub #3223: a decided "no parent" (the row names no record) replaces the parent the chunks carry.</summary>
    [Fact]
    public async Task Issue3223_ADocumentRowThatNamesNoRecord_ReplacesTheParentWithNone()
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", FiledDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_document", FiledDocument));

        var result = await _handler.ProcessAsync(ParentlessJobFor(FiledDocument), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        indexed()!.ParentEntity.Should().BeNull();
        indexed()!.ReplaceParentEntity.Should().BeTrue("the row was read and names no record: that is a decided answer");
    }

    /// <summary>GitHub #3223: a decided parent replaces the old one.</summary>
    [Fact]
    public async Task Issue3223_ADecidedParent_ReplacesTheOldOne()
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", FiledDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_document", FiledDocument)
            {
                ["sprk_project"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_project", FiledProject) { Name = "Harbor Expansion" },
            });

        await _handler.ProcessAsync(ParentlessJobFor(FiledDocument), CancellationToken.None);

        indexed()!.ReplaceParentEntity.Should().BeTrue();
    }

    /// <summary>
    /// GitHub #3223: a payload that names neither a document nor a parent decided nothing about the parent, so a re-index of
    /// the same item must leave the parent the chunks already carry (the queue route is reachable with such a payload).
    /// </summary>
    [Fact]
    public async Task Issue3223_APayloadWithNeitherADocumentNorAParent_LeavesTheStoredParentAlone()
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        var payload = new RagIndexingJobPayload
        {
            TenantId = TestTenantId,
            DriveId = TestDriveId,
            ItemId = TestItemId,
            FileName = TestFileName,
            Source = "UnitTest",
        };
        var job = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = TestItemId,
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
        };

        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        indexed()!.ParentEntity.Should().BeNull();
        indexed()!.ReplaceParentEntity.Should().BeFalse("nothing decided the parent, so an index write must not clear it");
    }

    /// <summary>GitHub #3223: a parent named in the payload is a decided answer and replaces the old one.</summary>
    [Fact]
    public async Task Issue3223_AParentNamedInThePayload_ReplacesTheOldOne()
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        var payload = new RagIndexingJobPayload
        {
            TenantId = TestTenantId,
            DriveId = TestDriveId,
            ItemId = TestItemId,
            FileName = TestFileName,
            Source = "UnitTest",
            ParentEntity = new ParentEntityContext("matter", FiledProject.ToString(), "Acme"),
        };
        var job = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = TestItemId,
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
        };

        await _handler.ProcessAsync(job, CancellationToken.None);

        indexed()!.ReplaceParentEntity.Should().BeTrue();
    }

    #endregion

    #region Index-failed bell (bff-performance-r1 FR-02)

    private static readonly Guid AttachedDocument = Guid.Parse("03000000-0000-4000-8000-0000000000d1");
    private static readonly Guid UploaderObjectId = Guid.Parse("03000000-0000-4000-8000-0000000000e1");
    private static readonly Guid UploaderSystemUserId = Guid.Parse("03000000-0000-4000-8000-0000000000f1");

    /// <summary>The job the attach route queues: a document id, no parent, the uploader; delivered for the given logical time.</summary>
    private static JobContract AttachQueuedJob(int deliveryCount, string? uploaderObjectId)
    {
        var payload = new RagIndexingJobPayload
        {
            TenantId = TestTenantId,
            DriveId = TestDriveId,
            ItemId = TestItemId,
            FileName = TestFileName,
            DocumentId = AttachedDocument.ToString("D"),
            Source = "DocumentAttach",
            UploaderObjectId = uploaderObjectId,
        };
        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = AttachedDocument.ToString("D"),
            IdempotencyKey = $"rag-index-{TestDriveId}-{TestItemId}",
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
            DeliveryCount = deliveryCount,
        };
    }

    /// <summary>Records the order of the bell marker and the appnotification create; the index itself fails (retryable).</summary>
    private List<string> ArrangeFailingIndexWithBellRecorder(bool bellAlreadyRaised = false, bool documentExists = true)
    {
        // Task 030 review: the bell path reads whether the document still exists (one read).
        _dataverseServiceMock
            .Setup(x => x.GetDocumentAsync(AttachedDocument.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documentExists ? new DocumentEntity { Id = AttachedDocument.ToString("D"), Name = "brief" } : null);
        var steps = new List<string>();
        var bellKey = RagIndexingJobHandler.IndexFailedBellKeyFor(AttachedDocument.ToString("D"));
        _idempotencyServiceMock.Setup(x => x.IsEventProcessedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, CancellationToken _) => key == bellKey && bellAlreadyRaised);
        _idempotencyServiceMock.Setup(x => x.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _idempotencyServiceMock.Setup(x => x.MarkEventAsProcessedAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Callback((string key, TimeSpan? _, CancellationToken _) => steps.Add($"mark:{key}"))
            .Returns(Task.CompletedTask);
        // The parent is decided (the row names no record), so the failure is the index's own.
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", AttachedDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("sprk_document", AttachedDocument));
        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Failed("Transient downstream error"));
        _bellEntitiesMock
            .Setup(x => x.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection([new Microsoft.Xrm.Sdk.Entity("systemuser", UploaderSystemUserId)]));
        _bellEntitiesMock
            .Setup(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Microsoft.Xrm.Sdk.Entity e, CancellationToken _) => steps.Add($"create:{e.LogicalName}"))
            .ReturnsAsync(Guid.NewGuid());
        return steps;
    }

    /// <summary>
    /// FR-02: the final failed delivery of an attach-queued index sends ONE bell of the new kind to the uploader, with fixed
    /// text, the marker written before the create. Rows: delivery 5 is the final one (JobContract.MaxDeliveryCount); delivery 2
    /// will be retried, so it sends none ("exactly one" on the final delivery); a payload without an uploader (every other
    /// producer) sends none, so bulk and background re-indexes never bell anyone.
    /// </summary>
    [Theory]
    [InlineData(5, true, 1)]
    [InlineData(2, true, 0)]
    [InlineData(5, false, 0)]
    public async Task FinalFailure_OfAnAttachQueuedIndex_BellsTheUploaderOnce_MarkerFirst(int delivery, bool namesUploader, int bells)
    {
        var steps = ArrangeFailingIndexWithBellRecorder();
        Microsoft.Xrm.Sdk.Entity? bell = null;
        _bellEntitiesMock
            .Setup(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Microsoft.Xrm.Sdk.Entity e, CancellationToken _) => { bell = e; steps.Add($"create:{e.LogicalName}"); })
            .ReturnsAsync(Guid.NewGuid());

        var result = await _handler.ProcessAsync(
            AttachQueuedJob(delivery, namesUploader ? UploaderObjectId.ToString("D") : null), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Failed, "the bell never changes the job's outcome");
        _bellEntitiesMock.Verify(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Exactly(bells));
        if (bells == 0)
        {
            return;
        }

        var bellKey = RagIndexingJobHandler.IndexFailedBellKeyFor(AttachedDocument.ToString("D"));
        steps.Should().Equal(new[] { $"mark:{bellKey}", "create:appnotification" }, "the marker is set before the bell is created");
        bell!.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("ownerid").Id.Should().Be(UploaderSystemUserId);
        bell.GetAttributeValue<string>("title").Should().Be(RagIndexingJobHandler.IndexFailedBellTitle);
        bell.GetAttributeValue<string>("body").Should().Be(RagIndexingJobHandler.IndexFailedBellBody);
        bell.GetAttributeValue<string>("data").Should().Contain("\"kind\":\"document-index-failed\"");
        (bell.GetAttributeValue<string>("title") + bell.GetAttributeValue<string>("body"))
            .Should().NotContain(TestFileName).And.NotContain(AttachedDocument.ToString("D"), "fixed text names no file or record");
    }

    /// <summary>FR-02 negative: a redelivered final failure (the bell's marker is already set) sends no second bell.</summary>
    [Fact]
    public async Task FinalFailure_Redelivered_SendsNoSecondBell()
    {
        ArrangeFailingIndexWithBellRecorder(bellAlreadyRaised: true);

        var result = await _handler.ProcessAsync(AttachQueuedJob(6, UploaderObjectId.ToString("D")), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Failed);
        _bellEntitiesMock.Verify(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Task 030 review K1: a POISONED index (a permanent failure: no redelivery follows, whatever the delivery count) of an
    /// attach-queued file sends the uploader the one bell on its first delivery, marker first.
    /// </summary>
    [Fact]
    public async Task PoisonedIndex_OfAnAttachQueuedFile_BellsTheUploaderOnce()
    {
        var steps = ArrangeFailingIndexWithBellRecorder();
        _fileIndexingServiceMock
            .Setup(x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileIndexingResult.Failed("Text extraction failed: the file is not supported"));

        var result = await _handler.ProcessAsync(AttachQueuedJob(1, UploaderObjectId.ToString("D")), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Poisoned);
        _bellEntitiesMock.Verify(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Once);
        steps.Should().Equal(
            $"mark:{RagIndexingJobHandler.IndexFailedBellKeyFor(AttachedDocument.ToString("D"))}", "create:appnotification");
    }

    /// <summary>
    /// Task 030 review F1: the document was deleted after the attach, so its index fails to the end; no bell tells the uploader
    /// to "Send to Index" a document that no longer exists, and no marker is spent.
    /// </summary>
    [Fact]
    public async Task FinalFailure_ForADocumentThatNoLongerExists_SendsNoBell()
    {
        var steps = ArrangeFailingIndexWithBellRecorder(documentExists: false);

        var result = await _handler.ProcessAsync(AttachQueuedJob(5, UploaderObjectId.ToString("D")), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Failed);
        _bellEntitiesMock.Verify(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        steps.Should().BeEmpty("no bell, so no bell marker");
    }

    private static System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> DataverseFault(int errorCode) =>
        new(new Microsoft.Xrm.Sdk.OrganizationServiceFault { ErrorCode = errorCode, Message = "dataverse said no" }, "dataverse said no");

    /// <summary>
    /// Data onboarding task 016 review: the guard's row read throws a Dataverse fault (not a transient exception type, so the
    /// outer catch would poison the job: dead-letter it and ring the index-failed bell on a native document). It is a retryable
    /// failure instead: failed, never poisoned, nothing indexed, no bell on a delivery that will be retried.
    /// </summary>
    [Fact]
    public async Task MigrationGuard_RowReadFault_FailsRetryably_NotPoisoned_AndSendsNoBell()
    {
        ArrangeFailingIndexWithBellRecorder(); // the bell path is armed: a poisoned job would ring it
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", AttachedDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(DataverseFault(unchecked((int)0x80040216))); // not ObjectDoesNotExist

        var result = await _handler.ProcessAsync(AttachQueuedJob(1, UploaderObjectId.ToString("D")), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Failed);
        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _bellEntitiesMock.Verify(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Data onboarding task 016 review: the document row is gone (Dataverse "Does Not Exist" on the guard's read), so there is
    /// nothing to index. The job completes quietly: not retried, not poisoned, no index call, no bell, even on the final delivery
    /// of a job that names an uploader.
    /// </summary>
    [Fact]
    public async Task MigrationGuard_MissingRow_CompletesQuietly_NoIndex_NoBell()
    {
        ArrangeFailingIndexWithBellRecorder(); // the bell path is armed: a poisoned job would ring it
        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", AttachedDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("wrapped", DataverseFault(-2147220969))); // 0x80040217 ObjectDoesNotExist

        var result = await _handler.ProcessAsync(AttachQueuedJob(5, UploaderObjectId.ToString("D")), CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        _fileIndexingServiceMock.Verify(
            x => x.IndexFileAppOnlyAsync(It.IsAny<FileIndexRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _bellEntitiesMock.Verify(x => x.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _idempotencyServiceMock.Verify(
            x => x.MarkEventAsProcessedAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Task 030 review F1: an attach-queued index is the file's first, and its document row names no record. The job must not
    /// clear the parent on the chunks (the wizard's own index of the same file may have written it, #3299): no replace.
    /// A row that names a record still replaces (rows two and three), and without the flag the #3223 rule is unchanged (row four).
    /// </summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public async Task AFirstIndex_OfADocumentThatNamesNoRecord_LeavesTheParentAlone(bool firstIndex, bool rowNamesARecord, bool replaces)
    {
        SetupSuccessfulIdempotencyFlow();
        var indexed = CaptureIndexRequest();
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_document", FiledDocument);
        if (rowNamesARecord)
        {
            row["sprk_project"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_project", FiledProject) { Name = "Harbor Expansion" };
        }

        _dataverseServiceMock
            .Setup(x => x.RetrieveAsync("sprk_document", FiledDocument, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
        var payload = new RagIndexingJobPayload
        {
            TenantId = TestTenantId,
            DriveId = TestDriveId,
            ItemId = TestItemId,
            FileName = TestFileName,
            DocumentId = FiledDocument.ToString("D"),
            Source = "DocumentAttach",
            FirstIndex = firstIndex,
        };
        var job = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = RagIndexingJobHandler.JobTypeName,
            SubjectId = FiledDocument.ToString("D"),
            Attempt = 1,
            MaxAttempts = 3,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(payload)),
        };

        var result = await _handler.ProcessAsync(job, CancellationToken.None);

        result.Status.Should().Be(JobStatus.Completed);
        indexed()!.ReplaceParentEntity.Should().Be(replaces);
        if (!rowNamesARecord)
        {
            indexed()!.ParentEntity.Should().BeNull();
        }
    }

    #endregion
}
