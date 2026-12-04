using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;
// Alias to avoid ambiguity with Azure.Search.Documents.SearchOptions
using AppSearchOptions = Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions;

namespace Sprk.Bff.Api.Tests.Services.Ai.SemanticSearch;

/// <summary>
/// Unit tests for SemanticSearchService.
/// Tests hybrid search modes, embedding fallback, result enrichment, and timing metrics.
/// </summary>
public class SemanticSearchServiceTests
{
    private readonly Mock<IKnowledgeDeploymentService> _deploymentServiceMock;
    private readonly Mock<IOpenAiClient> _openAiClientMock;
    private readonly Mock<IEmbeddingCache> _embeddingCacheMock;
    private readonly Mock<IQueryPreprocessor> _queryPreprocessorMock;
    private readonly Mock<IResultPostprocessor> _resultPostprocessorMock;
    private readonly Mock<IDataverseService> _dataverseServiceMock;
    private readonly Mock<ILogger<SemanticSearchService>> _loggerMock;

    private const string TestTenantId = "test-tenant-123";
    private const string TestEntityType = "matter";
    private const string TestEntityId = "00000000-0000-0000-0000-000000000001";

    // Test embedding (3072 dimensions like text-embedding-3-large)
    private readonly ReadOnlyMemory<float> _testEmbedding;

    public SemanticSearchServiceTests()
    {
        _deploymentServiceMock = new Mock<IKnowledgeDeploymentService>();
        _openAiClientMock = new Mock<IOpenAiClient>();
        _embeddingCacheMock = new Mock<IEmbeddingCache>();
        _queryPreprocessorMock = new Mock<IQueryPreprocessor>();
        _resultPostprocessorMock = new Mock<IResultPostprocessor>();
        _dataverseServiceMock = new Mock<IDataverseService>();
        _loggerMock = new Mock<ILogger<SemanticSearchService>>();

        // Create a test embedding vector (3072 dimensions for text-embedding-3-large)
        var embedding = new float[3072];
        for (int i = 0; i < embedding.Length; i++)
        {
            embedding[i] = (float)(i % 10) / 10f;
        }
        _testEmbedding = new ReadOnlyMemory<float>(embedding);

        // Setup default preprocessor behavior (pass-through)
        _queryPreprocessorMock
            .Setup(x => x.ProcessAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SemanticSearchRequest req, string tenant, CancellationToken ct) =>
                new QueryPreprocessorResult(req, req.Query, WasModified: false));

        // GitHub #3351: a search result is enriched from Dataverse, and a result whose document no longer exists there is DROPPED (the
        // index still holds chunks of deleted documents). GitHub #3500: the details are read in batches. By default every document
        // exists; a test marks one deleted (absent from the read) or hung (its batch's read never completes).
        _dataverseServiceMock
            .Setup(x => x.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyCollection<Guid> ids, CancellationToken ct) => ReadDetails(ids, ct));

        // Setup default postprocessor behavior (pass-through)
        _resultPostprocessorMock
            .Setup(x => x.ProcessAsync(It.IsAny<SemanticSearchResponse>(), It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SemanticSearchResponse resp, SemanticSearchRequest req, string tenant, CancellationToken ct) =>
                new ResultPostprocessorResult(resp, WasModified: false));
    }

    // The document the single-row index mock returns.
    private const string TestDocumentId = "6f1c2a9e-0000-4000-8000-000000000123";

    // The Dataverse side of the enrichment read (GitHub #3500).
    private readonly HashSet<Guid> _deletedDocuments = new();
    private readonly HashSet<Guid> _hungDocuments = new();
    private readonly List<Guid[]> _detailReads = new();

    private Task<IReadOnlyList<DocumentEntity>> ReadDetails(IReadOnlyCollection<Guid> ids, CancellationToken _)
    {
        _detailReads.Add(ids.ToArray());
        if (ids.Any(_hungDocuments.Contains))
        {
            return new TaskCompletionSource<IReadOnlyList<DocumentEntity>>().Task;
        }

        IReadOnlyList<DocumentEntity> documents = ids
            .Where(id => !_deletedDocuments.Contains(id))
            .Select(id => new DocumentEntity
            {
                Id = id.ToString(),
                Name = "Existing document",
                Tldr = $"tldr-{id}",
                CreatedBy = "Creator",
            })
            .ToList();
        return Task.FromResult(documents);
    }

    private static string DocId(int n) => $"6f1c2a9e-0000-4000-8000-{n:D12}";

    private static string[] DocIds(int count) => Enumerable.Range(1, count).Select(DocId).ToArray();

    private SemanticSearchService CreateService()
    {
        return new SemanticSearchService(
            _deploymentServiceMock.Object,
            _openAiClientMock.Object,
            _embeddingCacheMock.Object,
            _queryPreprocessorMock.Object,
            _resultPostprocessorMock.Object,
            _dataverseServiceMock.Object,
            _loggerMock.Object);
    }

    private SemanticSearchRequest CreateValidRequest(string? hybridMode = null)
    {
        return new SemanticSearchRequest
        {
            Query = "test search query",
            Scope = SearchScope.Entity,
            EntityType = TestEntityType,
            EntityId = TestEntityId,
            Options = hybridMode != null
                ? new AppSearchOptions { HybridMode = hybridMode }
                : null
        };
    }

    #region SearchAsync - Input Validation Tests

    [Fact]
    public async Task SearchAsync_NullRequest_ThrowsArgumentNullException()
    {
        // Arrange
        var service = CreateService();

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await service.SearchAsync(null!, TestTenantId));
    }

    [Fact]
    public async Task SearchAsync_NullTenantId_ThrowsArgumentException()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        // Act & Assert - ArgumentNullException derives from ArgumentException
        await Assert.ThrowsAnyAsync<ArgumentException>(
            async () => await service.SearchAsync(request, null!));
    }

    [Fact]
    public async Task SearchAsync_EmptyTenantId_ThrowsArgumentException()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await service.SearchAsync(request, string.Empty));
    }

    [Fact]
    public async Task SearchAsync_WhitespaceTenantId_ThrowsArgumentException()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await service.SearchAsync(request, "   "));
    }

    #endregion

    #region SearchAsync - RRF Hybrid Mode Tests

    [Fact]
    public async Task SearchAsync_RrfMode_GeneratesEmbedding()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.Rrf);

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert - Embedding should be generated for RRF mode
        _openAiClientMock.Verify(
            x => x.GenerateEmbeddingAsync(request.Query!, It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SearchAsync_RrfModeDefault_GeneratesEmbedding()
    {
        // Arrange
        var service = CreateService();
        // No hybridMode specified - defaults to RRF
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.Entity,
            EntityType = TestEntityType,
            EntityId = TestEntityId
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert - Embedding should be generated (default is RRF)
        _openAiClientMock.Verify(
            x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SearchAsync_RrfMode_ExecutedModeIsRrf()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.Rrf);

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.ExecutedMode.Should().Be(HybridSearchMode.Rrf);
    }

    #endregion

    #region SearchAsync - VectorOnly Mode Tests

    [Fact]
    public async Task SearchAsync_VectorOnlyMode_GeneratesEmbedding()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.VectorOnly);

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert - Embedding should be generated for vector-only mode
        _openAiClientMock.Verify(
            x => x.GenerateEmbeddingAsync(request.Query!, It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SearchAsync_VectorOnlyMode_ExecutedModeIsVectorOnly()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.VectorOnly);

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.ExecutedMode.Should().Be(HybridSearchMode.VectorOnly);
    }

    #endregion

    #region SearchAsync - KeywordOnly Mode Tests

    [Fact]
    public async Task SearchAsync_KeywordOnlyMode_SkipsEmbedding()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.KeywordOnly);

        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert - Embedding should NOT be generated for keyword-only mode
        _openAiClientMock.Verify(
            x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchAsync_KeywordOnlyMode_ExecutedModeIsKeywordOnly()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.KeywordOnly);

        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.ExecutedMode.Should().Be(HybridSearchMode.KeywordOnly);
    }

    [Fact]
    public async Task SearchAsync_KeywordOnlyMode_EmbeddingDurationIsZero()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.KeywordOnly);

        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.EmbeddingDurationMs.Should().Be(0);
    }

    #endregion

    #region SearchAsync - Embedding Fallback Tests

    [Fact]
    public async Task SearchAsync_EmbeddingFails_FallsBackToKeywordOnly()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.Rrf);

        // Setup embedding to throw exception
        _embeddingCacheMock
            .Setup(x => x.GetEmbeddingForContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReadOnlyMemory<float>?)null);

        _openAiClientMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("OpenAI service unavailable"));

        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert - Should fall back to keyword-only
        result.Metadata.ExecutedMode.Should().Be(HybridSearchMode.KeywordOnly);
    }

    [Fact]
    public async Task SearchAsync_EmbeddingFails_ReturnsEmbeddingFallbackWarning()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.Rrf);

        // Setup embedding to throw exception
        _embeddingCacheMock
            .Setup(x => x.GetEmbeddingForContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReadOnlyMemory<float>?)null);

        _openAiClientMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("OpenAI service unavailable"));

        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert - Should have EMBEDDING_FALLBACK warning
        result.Metadata.Warnings.Should().NotBeNullOrEmpty();
        result.Metadata.Warnings!.Should().Contain(w => w.Code == SearchWarningCode.EmbeddingFallback);
    }

    [Fact]
    public async Task SearchAsync_EmbeddingFails_WarningHasCorrectMessage()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.VectorOnly);

        // Setup embedding to throw exception
        _embeddingCacheMock
            .Setup(x => x.GetEmbeddingForContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReadOnlyMemory<float>?)null);

        _openAiClientMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("OpenAI service unavailable"));

        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        var warning = result.Metadata.Warnings!.First(w => w.Code == SearchWarningCode.EmbeddingFallback);
        warning.Message.Should().Contain("keyword");
    }

    #endregion

    #region SearchAsync - Embedding Cache Tests

    [Fact]
    public async Task SearchAsync_CacheHit_DoesNotCallOpenAi()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.Rrf);

        SetupMockEmbeddingCacheHit();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert - Should NOT call OpenAI when cache hits
        _openAiClientMock.Verify(
            x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchAsync_CacheMiss_CachesGeneratedEmbedding()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest(HybridSearchMode.Rrf);

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert - Should cache the generated embedding
        _embeddingCacheMock.Verify(
            x => x.SetEmbeddingForContentAsync(request.Query!, It.IsAny<ReadOnlyMemory<float>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region SearchAsync - Result Enrichment Tests

    [Fact]
    public async Task SearchAsync_ReturnsResultsWithDocumentInfo()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClientWithResults();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Results.Should().NotBeEmpty();
        result.Results[0].DocumentId.Should().NotBeNullOrEmpty();
        result.Results[0].Name.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SearchAsync_ResultsIncludeScores()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClientWithResults();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Results.Should().NotBeEmpty();
        result.Results[0].CombinedScore.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task SearchAsync_ResultsIncludeParentEntityInfo()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClientWithResults();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Results.Should().NotBeEmpty();
        result.Results[0].ParentEntityType.Should().NotBeNullOrEmpty();
        result.Results[0].ParentEntityId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SearchAsync_ReturnsTotalResultsCount()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClientWithResults();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.TotalResults.Should().BeGreaterThan(0);
        result.Metadata.ReturnedResults.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task SearchAsync_ADocumentDeletedInDataverse_IsDroppedFromTheResultsWithoutAWarning()
    {
        // Arrange: the index still holds a chunk of the document, but Dataverse no longer has it.
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClientWithResults();
        _deletedDocuments.Add(Guid.Parse(TestDocumentId));

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Results.Should().BeEmpty("a document that no longer exists is not a result");
        result.Metadata.ReturnedResults.Should().Be(0);
        result.Metadata.TotalResults.Should().Be(0, "the count follows the page");
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never,
            "a missing document is an answer, not a fault");
    }

    #endregion

    #region SearchAsync - Enrichment reads: batched (GitHub #3500), time-limited (GitHub #3488)

    // A Dataverse read that never completes and never looks at its token — the shape of the hung SDK call that held one
    // search for the Dataverse client's whole 4-minute timeout.
    private static readonly TimeSpan EnrichmentTestLimit = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan TestHangGuard = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan EnrichmentTestBudget = TimeSpan.FromSeconds(10);

    private SemanticSearchService CreateServiceWithEnrichmentLimit(int batchSize = SemanticSearchService.EnrichmentBatchSize) =>
        CreateServiceWithEnrichmentLimits(EnrichmentTestLimit, EnrichmentTestBudget, batchSize);

    private SemanticSearchService CreateServiceWithEnrichmentLimits(
        TimeSpan perRead, TimeSpan total, int batchSize = SemanticSearchService.EnrichmentBatchSize) => new(
        _deploymentServiceMock.Object,
        _openAiClientMock.Object,
        _embeddingCacheMock.Object,
        _queryPreprocessorMock.Object,
        _resultPostprocessorMock.Object,
        _dataverseServiceMock.Object,
        _loggerMock.Object,
        perRead,
        total,
        batchSize);

    private void VerifyWarning(Func<string, bool> message, Times times, string because) =>
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => message(state.ToString()!)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times,
            because);

    private int DetailReadCount =>
        _dataverseServiceMock.Invocations.Count(i => i.Method.Name == nameof(IDocumentDataverseService.GetDocumentSearchDetailsAsync));

    private static SemanticSearchRequest RequestForUpTo(int limit) => new()
    {
        Query = "test search query",
        Scope = SearchScope.Entity,
        EntityType = TestEntityType,
        EntityId = TestEntityId,
        Options = new AppSearchOptions { Limit = limit },
    };

    [Fact]
    public void ThePublicConstructor_WiresTheDefaultEnrichmentLimits()
    {
        var service = CreateService();

        service.EnrichmentLimits.Should().Be((TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task SearchAsync_APageOf120Rows_ReadsTheirDetailsInThreeQueriesInsteadOfOnePerRow()
    {
        // Arrange: the deepest cross-record pool is 150 rows; one read per row was up to 16 s on DEV (#3500).
        var ids = DocIds(120);
        var service = CreateService();
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(ids);

        // Act
        var result = await service.SearchAsync(RequestForUpTo(150), TestTenantId).WaitAsync(TestHangGuard);

        // Assert: every row has its details, from three batched reads of at most 50 documents and no single-document reads.
        result.Results.Select(r => r.DocumentId).Should().Equal(ids);
        result.Results.Should().OnlyContain(r => r.Tldr == $"tldr-{r.DocumentId}" && r.CreatedBy == "Creator");
        _detailReads.Select(batch => batch.Length).Should().Equal(50, 50, 20);
        _dataverseServiceMock.Verify(x => x.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SearchAsync_ManyEnrichmentReadsThatNeverComplete_StopReadingWhenTheBudgetIsSpent()
    {
        // Arrange: twelve rows in six batches, every read hangs. A per-read limit alone would take 6 x 100 ms; the budget stops
        // it at 250 ms.
        var ids = DocIds(12);
        var service = CreateServiceWithEnrichmentLimits(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(250), batchSize: 2);
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(ids);
        _hungDocuments.UnionWith(ids.Select(Guid.Parse));

        // Act
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId).WaitAsync(TestHangGuard);

        // Assert: every row is returned without its details, at most three reads were started, and the rest are one warning.
        result.Results.Select(r => r.DocumentId).Should().Equal(ids);
        result.Results.Should().OnlyContain(r => r.Tldr == null);
        // Three reads fill the budget (100 + 100 + 50 ms). The third is capped by the budget, and its timeout ends the reads
        // even when a timer fired a few milliseconds before the stopwatch reached the budget (Tier 2 once saw five reads).
        DetailReadCount.Should().BeLessThanOrEqualTo(3);
        VerifyWarning(m => m.Contains("enrichment stopped after 250 ms"), Times.Once(), "the unread rows are one summary warning");
    }

    [Fact]
    public async Task SearchAsync_AnEnrichmentReadThatTimesOut_HasItsTokenCancelled()
    {
        // Arrange: the read never completes; the test keeps the token it was handed.
        var service = CreateServiceWithEnrichmentLimit();
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(DocId(1));
        var readToken = CancellationToken.None;
        _dataverseServiceMock
            .Setup(x => x.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyCollection<Guid> _, CancellationToken ct) =>
            {
                readToken = ct;
                return new TaskCompletionSource<IReadOnlyList<DocumentEntity>>().Task;
            });

        // Act
        await service.SearchAsync(CreateValidRequest(), TestTenantId).WaitAsync(TestHangGuard);

        // Assert: the abandoned read is told to stop, so a read that checks its token frees its Dataverse slot.
        readToken.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task SearchAsync_AnEnrichmentReadThatEndsInItsOwnCancellation_KeepsItsRowsAndEnrichesTheNextBatch()
    {
        // Arrange: the first batch's read itself ends cancelled (not by the caller), e.g. an HTTP client's own timeout.
        var cancelled = DocId(1);
        var next = DocId(2);
        var service = CreateServiceWithEnrichmentLimit(batchSize: 1);
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(cancelled, next);
        _dataverseServiceMock
            .Setup(x => x.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyCollection<Guid> ids, CancellationToken ct) => ids.Contains(Guid.Parse(cancelled))
                ? Task.FromCanceled<IReadOnlyList<DocumentEntity>>(new CancellationToken(canceled: true))
                : ReadDetails(ids, ct));

        // Act
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId).WaitAsync(TestHangGuard);

        // Assert
        result.Results.Select(r => r.DocumentId).Should().Equal(cancelled, next);
        result.Results.Single(r => r.DocumentId == cancelled).Tldr.Should().BeNull();
        result.Results.Single(r => r.DocumentId == next).Tldr.Should().Be($"tldr-{next}");
        VerifyWarning(m => m.Contains("timed out"), Times.Once(),
            "a read that ends cancelled without the caller is handled as a timed-out read");
    }

    [Fact]
    public async Task SearchAsync_AnEnrichmentReadThatNeverCompletes_ReturnsTheRowsWithoutDataverseDetails()
    {
        // Arrange
        var hung = DocId(1);
        var service = CreateServiceWithEnrichmentLimit();
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(hung);
        _hungDocuments.Add(Guid.Parse(hung));

        // Act: the guard turns a hang into a failure instead of a stuck test run.
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId)
            .WaitAsync(TestHangGuard);

        // Assert
        result.Results.Should().ContainSingle("a slow read must not remove the row");
        var row = result.Results[0];
        row.DocumentId.Should().Be(hung);
        row.Tldr.Should().BeNull();
        row.Summary.Should().BeNull();
        row.CreatedBy.Should().BeNull();
        result.Metadata.TotalResults.Should().Be(1);
        VerifyWarning(m => m.Contains("timed out") && !m.Contains("TestDocument"), Times.Once(),
            "the timed-out read is logged by count only, with no file names");
    }

    [Fact]
    public async Task SearchAsync_AnEnrichmentReadThatNeverCompletes_DoesNotStopTheOtherBatchesBeingEnriched()
    {
        // Arrange: the hung batch is in the middle.
        var (a, hung, c) = (DocId(1), DocId(2), DocId(3));
        var service = CreateServiceWithEnrichmentLimit(batchSize: 1);
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(a, hung, c);
        _hungDocuments.Add(Guid.Parse(hung));

        // Act
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId)
            .WaitAsync(TestHangGuard);

        // Assert
        result.Results.Select(r => r.DocumentId).Should().Equal(a, hung, c);
        result.Results.Single(r => r.DocumentId == a).Tldr.Should().Be($"tldr-{a}");
        result.Results.Single(r => r.DocumentId == hung).Tldr.Should().BeNull();
        result.Results.Single(r => r.DocumentId == c).Tldr.Should().Be($"tldr-{c}");
    }

    [Fact]
    public async Task SearchAsync_AnEnrichmentReadThatFails_KeepsItsRowsWithoutDataverseDetails()
    {
        // Arrange
        var ids = DocIds(3);
        var service = CreateServiceWithEnrichmentLimit();
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(ids);
        _dataverseServiceMock
            .Setup(x => x.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse is unavailable"));

        // Act
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId).WaitAsync(TestHangGuard);

        // Assert: a failed read is not "these documents were deleted".
        result.Results.Select(r => r.DocumentId).Should().Equal(ids);
        result.Results.Should().OnlyContain(r => r.Tldr == null);
        VerifyWarning(m => m.Contains("Failed to read Dataverse metadata for 3 documents"), Times.Once(), "one warning per failed read");
    }

    [Fact]
    public async Task SearchAsync_ADocumentIdThatIsNotAGuid_KeepsItsRowWithoutAnEnrichmentRead()
    {
        // Arrange: no Dataverse document can have this id, so it is neither read nor taken as deleted.
        var service = CreateServiceWithEnrichmentLimit();
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments("not-a-guid");

        // Act
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId).WaitAsync(TestHangGuard);

        // Assert
        result.Results.Select(r => r.DocumentId).Should().Equal("not-a-guid");
        DetailReadCount.Should().Be(0);
    }

    [Fact]
    public async Task SearchAsync_TheCallerCancellingDuringAHungEnrichmentRead_EndsTheSearchWithCancellation()
    {
        // Arrange: the caller gives up once the hung read has started, well inside the per-read limit.
        var service = CreateServiceWithEnrichmentLimits(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(25));
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(DocId(1));
        using var callerCts = new CancellationTokenSource();
        _dataverseServiceMock
            .Setup(x => x.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                callerCts.CancelAfter(TimeSpan.FromMilliseconds(50));
                return new TaskCompletionSource<IReadOnlyList<DocumentEntity>>().Task;
            });

        // Act
        var act = async () => await service.SearchAsync(CreateValidRequest(), TestTenantId, callerCts.Token)
            .WaitAsync(TestHangGuard);

        // Assert: cancellation, not rows kept as if their read had timed out.
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchAsync_TheCallerCancellingDuringTheFirstBatch_StopsWithNoFurtherReadsOrWarnings(bool readObservesCancellation)
    {
        // Arrange: the caller cancels while batch 1 of 3 is being read. The read either observes it (throws) or finishes anyway.
        var service = CreateServiceWithEnrichmentLimit(batchSize: 1);
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(DocIds(3));
        using var callerCts = new CancellationTokenSource();
        _dataverseServiceMock
            .Setup(x => x.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            {
                callerCts.Cancel();
                return readObservesCancellation
                    ? Task.FromCanceled<IReadOnlyList<DocumentEntity>>(ct)
                    : ReadDetails(ids, ct);
            });

        // Act
        var act = async () => await service.SearchAsync(CreateValidRequest(), TestTenantId, callerCts.Token)
            .WaitAsync(TestHangGuard);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        DetailReadCount.Should().Be(1);
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never,
            "the caller's cancellation is not a fault of any row");
    }

    [Fact]
    public async Task SearchAsync_ADeletedDocumentIsStillDropped_WhileAHungReadKeepsItsRows()
    {
        // Arrange: batch 1 reads a and the deleted document; batch 2 hangs.
        var (a, gone, hung) = (DocId(1), DocId(2), DocId(3));
        var service = CreateServiceWithEnrichmentLimit(batchSize: 2);
        SetupMockEmbedding();
        SetupMockSearchClientWithDocuments(a, gone, hung);
        _deletedDocuments.Add(Guid.Parse(gone));
        _hungDocuments.Add(Guid.Parse(hung));

        // Act
        var result = await service.SearchAsync(CreateValidRequest(), TestTenantId)
            .WaitAsync(TestHangGuard);

        // Assert: absent from a read that completed (the document is gone) drops the row; only a timeout or fault keeps it.
        result.Results.Select(r => r.DocumentId).Should().Equal(a, hung);
        result.Metadata.TotalResults.Should().Be(2);
    }

    #endregion

    #region SearchAsync - Scope=All Tests

    [Fact]
    public async Task SearchAsync_AllScope_ReturnsSuccessResponse()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Should().NotBeNull();
        result.Metadata.Should().NotBeNull();
    }

    [Fact]
    public async Task SearchAsync_AllScope_AppliedFiltersScopeIsAll()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.AppliedFilters.Should().NotBeNull();
        result.Metadata.AppliedFilters!.Scope.Should().Be(SearchScope.All);
        result.Metadata.AppliedFilters.EntityType.Should().BeNull();
        result.Metadata.AppliedFilters.EntityId.Should().BeNull();
    }


    [Fact]
    public async Task CountAsync_AllScope_ReturnsCount()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All
        };

        SetupMockSearchClientForCount(15);

        // Act
        var result = await service.CountAsync(request, TestTenantId);

        // Assert
        result.Count.Should().Be(15);
        result.AppliedFilters!.Scope.Should().Be(SearchScope.All);
    }

    #endregion

    #region SearchAsync - EntityTypes Filter Tests

    [Fact]
    public async Task SearchAsync_AllScope_WithEntityTypesFilter_ReturnsSuccess()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All,
            Filters = new SearchFilters
            {
                EntityTypes = new List<string> { "matter", "project" }
            }
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Should().NotBeNull();
        result.Metadata.AppliedFilters!.Scope.Should().Be(SearchScope.All);
        result.Metadata.AppliedFilters.EntityTypes.Should().NotBeNull();
        result.Metadata.AppliedFilters.EntityTypes.Should().Contain("matter");
        result.Metadata.AppliedFilters.EntityTypes.Should().Contain("project");
    }

    [Fact]
    public async Task SearchAsync_AllScope_WithSingleEntityType_ReturnsAppliedFilter()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All,
            Filters = new SearchFilters
            {
                EntityTypes = new List<string> { "invoice" }
            }
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.AppliedFilters!.EntityTypes.Should().HaveCount(1);
        result.Metadata.AppliedFilters.EntityTypes.Should().Contain("invoice");
    }

    [Fact]
    public async Task SearchAsync_AllScope_WithNullEntityTypes_NoEntityTypeFilter()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All,
            Filters = new SearchFilters
            {
                EntityTypes = null
            }
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.AppliedFilters!.EntityTypes.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_AllScope_WithEmptyEntityTypes_NoEntityTypeFilter()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All,
            Filters = new SearchFilters
            {
                EntityTypes = new List<string>()
            }
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Should().NotBeNull();
        result.Metadata.AppliedFilters!.EntityTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task CountAsync_AllScope_WithEntityTypesFilter_ReturnsCount()
    {
        // Arrange
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.All,
            Filters = new SearchFilters
            {
                EntityTypes = new List<string> { "matter", "contact" }
            }
        };

        SetupMockSearchClientForCount(7);

        // Act
        var result = await service.CountAsync(request, TestTenantId);

        // Assert
        result.Count.Should().Be(7);
        result.AppliedFilters!.EntityTypes.Should().Contain("matter");
        result.AppliedFilters.EntityTypes.Should().Contain("contact");
    }

    #endregion

    #region SearchAsync - Applied Filters Tests

    [Fact]
    public async Task SearchAsync_EntityScope_ReturnsAppliedFilters()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.AppliedFilters.Should().NotBeNull();
        result.Metadata.AppliedFilters!.Scope.Should().Be(SearchScope.Entity);
        result.Metadata.AppliedFilters.EntityType.Should().Be(TestEntityType);
        result.Metadata.AppliedFilters.EntityId.Should().Be(TestEntityId);
    }

    [Fact]
    public async Task SearchAsync_DocumentIdsScope_ReturnsDocumentIdCount()
    {
        // Arrange
        var service = CreateService();
        var documentIds = new List<string> { "doc1", "doc2", "doc3" };
        var request = new SemanticSearchRequest
        {
            Query = "test query",
            Scope = SearchScope.DocumentIds,
            DocumentIds = documentIds
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert
        result.Metadata.AppliedFilters.Should().NotBeNull();
        result.Metadata.AppliedFilters!.Scope.Should().Be(SearchScope.DocumentIds);
        result.Metadata.AppliedFilters.DocumentIdCount.Should().Be(3);
    }

    #endregion

    #region SearchAsync - Preprocessor and Postprocessor Tests

    [Fact]
    public async Task SearchAsync_CallsQueryPreprocessor()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert
        _queryPreprocessorMock.Verify(
            x => x.ProcessAsync(request, TestTenantId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SearchAsync_CallsResultPostprocessor()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert
        _resultPostprocessorMock.Verify(
            x => x.ProcessAsync(It.IsAny<SemanticSearchResponse>(), request, TestTenantId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region CountAsync Tests

    [Fact]
    public async Task CountAsync_NullRequest_ThrowsArgumentNullException()
    {
        // Arrange
        var service = CreateService();

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await service.CountAsync(null!, TestTenantId));
    }

    [Fact]
    public async Task CountAsync_NullTenantId_ThrowsArgumentException()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        // Act & Assert - ArgumentNullException derives from ArgumentException
        await Assert.ThrowsAnyAsync<ArgumentException>(
            async () => await service.CountAsync(request, null!));
    }

    [Fact]
    public async Task CountAsync_ReturnsCount()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockSearchClientForCount(42);

        // Act
        var result = await service.CountAsync(request, TestTenantId);

        // Assert
        result.Count.Should().Be(42);
    }

    [Fact]
    public async Task CountAsync_DoesNotGenerateEmbedding()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockSearchClientForCount(10);

        // Act
        await service.CountAsync(request, TestTenantId);

        // Assert - Count should not generate embedding
        _openAiClientMock.Verify(
            x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CountAsync_ReturnsAppliedFilters()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockSearchClientForCount(10);

        // Act
        var result = await service.CountAsync(request, TestTenantId);

        // Assert
        result.AppliedFilters.Should().NotBeNull();
        result.AppliedFilters!.Scope.Should().Be(SearchScope.Entity);
    }

    [Fact]
    public async Task CountAsync_UsesCorrectTenant()
    {
        // Arrange
        var service = CreateService();
        var request = CreateValidRequest();

        SetupMockSearchClientForCount(10);

        // Act
        await service.CountAsync(request, TestTenantId);

        // Assert
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(TestTenantId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region SearchIndexName Thread-Through Tests (multi-container-multi-index-r1 FR-BFF-07 part 1, NFR-02)

    // ---------------------------------------------------------------------------------------
    // These tests pin down task 013's contract: SemanticSearchService MUST thread
    // `SemanticSearchRequest.SearchIndexName` through to the resolver call.
    //
    //   * When non-null/non-empty: 3-arg overload is called with the explicit index name.
    //   * When null or whitespace: 2-arg overload is called UNCHANGED (NFR-02 backward-compat).
    //
    // The two overloads exist for a specific reason — see IKnowledgeDeploymentService XML
    // doc comments (lines 86–91): Moq's expression-tree Setup/Verify APIs cannot reference
    // methods with optional arguments (CS0854), so the legacy 2-arg call site must be
    // preserved exactly when no explicit index is supplied.
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task SearchAsync_WithExplicitSearchIndexName_PassesIndexNameToResolver()
    {
        // Arrange
        var service = CreateService();
        const string explicitIndexName = "spaarke-file-index";

        var request = new SemanticSearchRequest
        {
            Query = "test search query",
            Scope = SearchScope.Entity,
            EntityType = TestEntityType,
            EntityId = TestEntityId,
            SearchIndexName = explicitIndexName
        };

        SetupMockEmbedding();

        var searchClientMock = new Mock<SearchClient>();
        var emptyResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: new List<SearchResult<KnowledgeDocument>>(),
            totalCount: 0,
            facets: null,
            coverage: null,
            rawResponse: null!);
        searchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(),
                It.IsAny<Azure.Search.Documents.SearchOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(emptyResults, null!));

        // Set up ONLY the 3-arg overload — the production code must select it because the
        // request carries a non-empty SearchIndexName.
        _deploymentServiceMock
            .Setup(x => x.GetSearchClientAsync(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchClientMock.Object);

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert: the 3-arg overload received the exact value as the 2nd arg.
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(
                TestTenantId,
                explicitIndexName,
                It.IsAny<CancellationToken>()),
            Times.Once);

        // And the 2-arg overload was NOT called (proves the branch picked the explicit path).
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchAsync_WithoutSearchIndexName_UsesLegacyTwoArgOverload()
    {
        // Arrange — NFR-02: callers omitting SearchIndexName must hit the existing 2-arg
        // overload UNCHANGED so legacy test fixtures (and production callers) continue to
        // work as today.
        var service = CreateService();
        var request = CreateValidRequest(); // No SearchIndexName set → null.

        SetupMockEmbedding();
        SetupMockSearchClient(); // Sets up ONLY the 2-arg overload.

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert: the 2-arg overload was called with TestTenantId.
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(TestTenantId, It.IsAny<CancellationToken>()),
            Times.Once);

        // And the 3-arg overload was NOT called.
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchAsync_WithWhitespaceSearchIndexName_UsesLegacyTwoArgOverload()
    {
        // Arrange — whitespace-only values are treated as "no index supplied" per the
        // KnowledgeDeploymentService contract (it uses IsNullOrWhiteSpace internally).
        // The service-side thread-through MUST mirror that semantic so the legacy path is
        // selected for whitespace input.
        var service = CreateService();
        var request = new SemanticSearchRequest
        {
            Query = "test search query",
            Scope = SearchScope.Entity,
            EntityType = TestEntityType,
            EntityId = TestEntityId,
            SearchIndexName = "   "
        };

        SetupMockEmbedding();
        SetupMockSearchClient();

        // Act
        await service.SearchAsync(request, TestTenantId);

        // Assert
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(TestTenantId, It.IsAny<CancellationToken>()),
            Times.Once);
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CountAsync_WithExplicitSearchIndexName_PassesIndexNameToResolver()
    {
        // Arrange — CountAsync mirrors SearchAsync's thread-through so the count and search
        // paths agree on which physical index is being queried.
        var service = CreateService();
        const string explicitIndexName = "spaarke-file-index";

        var request = new SemanticSearchRequest
        {
            Query = "test search query",
            Scope = SearchScope.Entity,
            EntityType = TestEntityType,
            EntityId = TestEntityId,
            SearchIndexName = explicitIndexName
        };

        var searchClientMock = new Mock<SearchClient>();
        var countResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: new List<SearchResult<KnowledgeDocument>>(),
            totalCount: 42,
            facets: null,
            coverage: null,
            rawResponse: null!);
        searchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(),
                It.IsAny<Azure.Search.Documents.SearchOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(countResults, null!));

        _deploymentServiceMock
            .Setup(x => x.GetSearchClientAsync(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchClientMock.Object);

        // Act
        await service.CountAsync(request, TestTenantId);

        // Assert
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(
                TestTenantId,
                explicitIndexName,
                It.IsAny<CancellationToken>()),
            Times.Once);
        _deploymentServiceMock.Verify(
            x => x.GetSearchClientAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region Associated-Only Parent-Id Regression Tests (unified-access-control-r2 task 070)

    // ---------------------------------------------------------------------------------------
    // REGRESSION: every associated-only row must carry the parent id the query was keyed by.
    //
    // MapDocumentEntityToSearchResult used to recover the parent from a switch over the entity
    // type covering only `matter` / `project` / `invoice`, returning (null, null) otherwise —
    // while SearchAssociatedOnlyAsync's dispatch also accepts `workassignment` and every
    // `sprk_`-prefixed logical name ("both occur in the wild"). Rows for those five values came
    // back with ParentEntityId == null.
    //
    // That was harmless until task 070 began authorizing RESULTS by parent id: a null parent
    // correctly fails closed, so the endpoint dropped every row and answered HTTP 200 with an
    // empty list — a Matter form silently showing no documents for five of the eight accepted
    // entity types.
    //
    // The document these tests hand back carries matter/project/invoice lookup ids pointing at an
    // UNRELATED record (StaleLookupParentId). That divergence is the instrument: it makes the
    // *source* of ParentEntityId observable. The contract is that the id comes from the parent the
    // query was keyed by — SearchAssociatedOnlyAsync queries BY that FK, so every returned row is
    // a child of it by construction — and never from the row's own lookup fields. Re-deriving from
    // the row is precisely the shape of the defect, so any return to it turns all eight cases red.
    // ---------------------------------------------------------------------------------------

    /// <summary>The parent record the associated-only query is keyed by.</summary>
    private static readonly Guid AssociatedOnlyParentId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>
    /// An unrelated record id planted in the document's own lookup fields. Nothing may map it into
    /// <c>ParentEntityId</c>; see the region comment.
    /// </summary>
    private const string StaleLookupParentId = "99999999-9999-9999-9999-999999999999";

    private const string TestMatterName = "Acme Holdings v. Widget Co.";
    private const string TestProjectName = "Q3 Data Migration";
    private const string TestInvoiceName = "INV-2026-0042";

    [Theory]
    [InlineData("matter")]
    [InlineData("sprk_matter")]
    [InlineData("project")]
    [InlineData("sprk_project")]
    [InlineData("invoice")]
    [InlineData("sprk_invoice")]
    [InlineData("workassignment")]
    [InlineData("sprk_workassignment")]
    public async Task SearchAsync_AssociatedOnlyForAnyDispatchedEntityType_PopulatesParentEntityIdWithRequestedParent(
        string entityType)
    {
        // Arrange
        var service = CreateService();
        SetupAssociatedOnlyDocuments(entityType, AssociatedOnlyParentId, CreateAssociatedDocument());
        var request = CreateAssociatedOnlyRequest(entityType, AssociatedOnlyParentId);

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert — the row survives (only the lookup query this entityType dispatches to was given
        // documents, so reaching the response also proves the dispatch chose the right one), and it
        // carries the parent the caller asked about, which is what result-level authorization keys on.
        result.Results.Should().ContainSingle();
        result.Results[0].ParentEntityId.Should().Be(AssociatedOnlyParentId.ToString());
        result.Results[0].ParentEntityType.Should().Be(entityType);
    }

    [Theory]
    [InlineData("matter", TestMatterName)]
    [InlineData("sprk_matter", TestMatterName)]
    [InlineData("project", TestProjectName)]
    [InlineData("sprk_project", TestProjectName)]
    [InlineData("invoice", TestInvoiceName)]
    [InlineData("sprk_invoice", TestInvoiceName)]
    // Work assignments have no display-name lookup on DocumentEntity. The documented trade-off is
    // that an unmapped type loses the friendly NAME, not the row — so null name, row still present.
    [InlineData("workassignment", null)]
    [InlineData("sprk_workassignment", null)]
    public async Task SearchAsync_AssociatedOnlyForAnyDispatchedEntityType_ResolvesParentDisplayNameFromMatchingLookup(
        string entityType, string? expectedParentName)
    {
        // Arrange
        var service = CreateService();
        SetupAssociatedOnlyDocuments(entityType, AssociatedOnlyParentId, CreateAssociatedDocument());
        var request = CreateAssociatedOnlyRequest(entityType, AssociatedOnlyParentId);

        // Act
        var result = await service.SearchAsync(request, TestTenantId);

        // Assert — sourcing the id from the query key must not have cost the display name. Anchors
        // the other half of the fix: the type switch still selects which lookup holds the name.
        result.Results.Should().ContainSingle();
        result.Results[0].ParentEntityName.Should().Be(expectedParentName);
        result.Results[0].Name.Should().Be("Engagement Letter.pdf");
    }

    /// <summary>
    /// A document as the associated-only path receives it from Dataverse, with one deliberate
    /// distortion: its own matter/project/invoice lookup ids point at an unrelated record so the
    /// origin of <c>ParentEntityId</c> is observable. See the region comment.
    /// </summary>
    private static DocumentEntity CreateAssociatedDocument() => new()
    {
        Id = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
        Name = "Engagement Letter.pdf",
        FileName = "Engagement Letter.pdf",
        DocumentType = "contract",
        CreatedOn = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Utc),
        ModifiedOn = new DateTime(2026, 8, 2, 12, 0, 0, DateTimeKind.Utc),
        MatterId = StaleLookupParentId,
        MatterName = TestMatterName,
        ProjectId = StaleLookupParentId,
        ProjectName = TestProjectName,
        InvoiceId = StaleLookupParentId,
        InvoiceName = TestInvoiceName
    };

    private static SemanticSearchRequest CreateAssociatedOnlyRequest(string entityType, Guid parentId) => new()
    {
        Scope = SearchScope.Entity,
        EntityType = entityType,
        EntityId = parentId.ToString(),
        AssociatedOnly = true
    };

    /// <summary>
    /// Points every parent-lookup query at an empty result, then gives documents to ONLY the query
    /// <paramref name="entityType"/> should dispatch to — and only for <paramref name="parentId"/>.
    /// </summary>
    private void SetupAssociatedOnlyDocuments(string entityType, Guid parentId, params DocumentEntity[] documents)
    {
        _dataverseServiceMock
            .Setup(x => x.GetDocumentsByMatterAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DocumentEntity>());
        _dataverseServiceMock
            .Setup(x => x.GetDocumentsByProjectAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DocumentEntity>());
        _dataverseServiceMock
            .Setup(x => x.GetDocumentsByInvoiceAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DocumentEntity>());
        _dataverseServiceMock
            .Setup(x => x.GetDocumentsByWorkAssignmentAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DocumentEntity>());

        switch (entityType.ToLowerInvariant())
        {
            case "matter" or "sprk_matter":
                _dataverseServiceMock
                    .Setup(x => x.GetDocumentsByMatterAsync(
                        parentId, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(documents);
                break;
            case "project" or "sprk_project":
                _dataverseServiceMock
                    .Setup(x => x.GetDocumentsByProjectAsync(
                        parentId, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(documents);
                break;
            case "invoice" or "sprk_invoice":
                _dataverseServiceMock
                    .Setup(x => x.GetDocumentsByInvoiceAsync(
                        parentId, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(documents);
                break;
            case "workassignment" or "sprk_workassignment":
                _dataverseServiceMock
                    .Setup(x => x.GetDocumentsByWorkAssignmentAsync(
                        parentId, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(documents);
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(entityType), entityType,
                    "Test setup does not know which lookup query this entityType dispatches to.");
        }
    }

    #endregion

    #region Helper Methods

    private void SetupMockEmbedding()
    {
        // Setup cache as miss (returns null)
        _embeddingCacheMock
            .Setup(x => x.GetEmbeddingForContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReadOnlyMemory<float>?)null);

        _openAiClientMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_testEmbedding);
    }

    private void SetupMockEmbeddingCacheHit()
    {
        // Setup cache as hit (returns cached embedding)
        _embeddingCacheMock
            .Setup(x => x.GetEmbeddingForContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_testEmbedding);
    }

    private void SetupMockSearchClient()
    {
        var searchClientMock = new Mock<SearchClient>();

        // Create empty search results
        var searchResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: new List<SearchResult<KnowledgeDocument>>(),
            totalCount: 0,
            facets: null,
            coverage: null,
            rawResponse: null!);

        var responseMock = Response.FromValue(searchResults, null!);

        searchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(),
                It.IsAny<Azure.Search.Documents.SearchOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(responseMock);

        _deploymentServiceMock
            .Setup(x => x.GetSearchClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchClientMock.Object);
    }

    private void SetupMockSearchClientWithResults()
    {
        var searchClientMock = new Mock<SearchClient>();

        // Create test document
        var testDocument = new KnowledgeDocument
        {
            Id = "chunk-1",
            DocumentId = TestDocumentId,
            TenantId = TestTenantId,
            SpeFileId = "file-123",
            FileName = "TestDocument.pdf",
            DocumentType = "contract",
            FileType = "pdf",
            Content = "Test content for searching",
            ParentEntityType = TestEntityType,
            ParentEntityId = TestEntityId,
            ParentEntityName = "Test Matter",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        // Create search result
        var searchResult = SearchModelFactory.SearchResult<KnowledgeDocument>(
            testDocument,
            score: 0.95,
            highlights: new Dictionary<string, IList<string>>
            {
                ["content"] = new List<string> { "Test <em>content</em> for searching" }
            });

        var searchResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: new List<SearchResult<KnowledgeDocument>> { searchResult },
            totalCount: 1,
            facets: null,
            coverage: null,
            rawResponse: null!);

        var responseMock = Response.FromValue(searchResults, null!);

        searchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(),
                It.IsAny<Azure.Search.Documents.SearchOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(responseMock);

        _deploymentServiceMock
            .Setup(x => x.GetSearchClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchClientMock.Object);
    }

    // One index row per document id, in the order given.
    private void SetupMockSearchClientWithDocuments(params string[] documentIds)
    {
        var searchClientMock = new Mock<SearchClient>();

        var rows = documentIds.Select((id, i) => SearchModelFactory.SearchResult<KnowledgeDocument>(
            new KnowledgeDocument
            {
                Id = $"chunk-{id}",
                DocumentId = id,
                TenantId = TestTenantId,
                FileName = "TestDocument.pdf",
                FileType = "pdf",
                Content = "Test content for searching",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            },
            score: 0.95 - i * 0.01,
            highlights: null)).ToList();

        var searchResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: rows,
            totalCount: rows.Count,
            facets: null,
            coverage: null,
            rawResponse: null!);

        searchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(),
                It.IsAny<Azure.Search.Documents.SearchOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(searchResults, null!));

        _deploymentServiceMock
            .Setup(x => x.GetSearchClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchClientMock.Object);
    }

    private void SetupMockSearchClientForCount(long count)
    {
        var searchClientMock = new Mock<SearchClient>();

        // Create empty search results with count
        var searchResults = SearchModelFactory.SearchResults<KnowledgeDocument>(
            values: new List<SearchResult<KnowledgeDocument>>(),
            totalCount: count,
            facets: null,
            coverage: null,
            rawResponse: null!);

        var responseMock = Response.FromValue(searchResults, null!);

        searchClientMock
            .Setup(x => x.SearchAsync<KnowledgeDocument>(
                It.IsAny<string>(),
                It.IsAny<Azure.Search.Documents.SearchOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(responseMock);

        _deploymentServiceMock
            .Setup(x => x.GetSearchClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchClientMock.Object);
    }

    #endregion
}
