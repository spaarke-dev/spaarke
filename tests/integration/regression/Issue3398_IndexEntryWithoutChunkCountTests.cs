// Regression anchor for GitHub issue #3398. POST /api/ai/search with query "*" and scope=all answered 500 whenever the page reached
// one index entry in spaarke-files-index whose chunkCount is null (Find Similar's upload path writes such entries: no chunk numbers,
// no content, no file id). The index model read chunkCount as a required int, so reading that one entry threw ("The JSON value could
// not be converted to System.Int32. Path: $.chunkCount") and the whole page failed with it. chunkIndex had the same fault and was made
// nullable earlier; chunkCount now is too.
// RAG search and reference retrieval read the same model, so they failed the same way whenever such an entry ranked in.
//
// The wire is the assertion: each service is real, the search client is the real Azure SDK client (so the SDK's own JSON reading runs),
// and only its HTTP transport is a fake that answers with the entries an index holds.

using System.Net;
using System.Text;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;
using AppSearchOptions = Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3398_IndexEntryWithoutChunkCountTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";

    // An entry as the index returns one written today: chunk numbers present.
    private const string CurrentEntry =
        "{\"@search.score\":1.0,\"id\":\"f-current_0\",\"tenantId\":\"" + Tenant + "\",\"documentId\":\"doc-current\",\"speFileId\":\"f-current\"," +
        "\"fileName\":\"current.pdf\",\"chunkIndex\":0,\"chunkCount\":3,\"content\":\"current text\"," +
        "\"createdAt\":\"2026-11-01T00:00:00Z\",\"updatedAt\":\"2026-11-01T00:00:00Z\"}";

    // An entry shaped like the ones Find Similar's upload path writes: the index returns chunk numbers, content and file id as null.
    private const string EntryWithNullChunkNumbers =
        "{\"@search.score\":0.9,\"id\":\"f-legacy\",\"tenantId\":\"" + Tenant + "\",\"documentId\":\"doc-legacy\",\"speFileId\":null," +
        "\"fileName\":\"legacy.pdf\",\"chunkIndex\":null,\"chunkCount\":null,\"content\":null," +
        "\"tags\":[\"temporary\",\"find-similar-upload\"]," +
        "\"createdAt\":\"2025-01-01T00:00:00Z\",\"updatedAt\":\"2025-01-01T00:00:00Z\"}";

    private readonly IndexWire _wire = new(CurrentEntry, EntryWithNullChunkNumbers);
    private readonly Mock<IOpenAiClient> _openAi = new();

    public Issue3398_IndexEntryWithoutChunkCountTests()
    {
        _openAi
            .Setup(o => o.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new float[] { 0.1f, 0.2f, 0.3f });
    }

    private SearchClient CreateSearchClient(string indexName) => new(
        new Uri("https://test-search.search.windows.net"),
        indexName,
        new Azure.AzureKeyCredential(Guid.NewGuid().ToString("N")),
        new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(_wire)), Retry = { MaxRetries = 0 } });

    private IKnowledgeDeploymentService Deployment()
    {
        var deployment = new Mock<IKnowledgeDeploymentService>();
        deployment.Setup(d => d.GetSearchClientAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(CreateSearchClient("spaarke-files-index"));
        return deployment.Object;
    }

    // ── document search (POST /api/ai/search) ───────────────────────────────────────────────────────────────────────────

    private SemanticSearchService CreateDocumentSearch()
    {
        var preprocessor = new Mock<IQueryPreprocessor>();
        preprocessor
            .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SemanticSearchRequest request, string _, CancellationToken _) => new QueryPreprocessorResult(request, request.Query, WasModified: false));
        var postprocessor = new Mock<IResultPostprocessor>();
        postprocessor
            .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchResponse>(), It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SemanticSearchResponse response, SemanticSearchRequest _, string _, CancellationToken _) => new ResultPostprocessorResult(response, WasModified: false));

        // Every document exists in Dataverse (GitHub #3351 drops results whose document does not). This index's document ids are
        // not GUIDs, so since #3500 they are not read from Dataverse at all and the rows are kept as they are.
        var dataverse = new Mock<IDataverseService>();
        dataverse
            .Setup(d => d.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                (IReadOnlyList<DocumentEntity>)ids.Select(id => new DocumentEntity { Id = id.ToString(), Name = "Existing document" }).ToList());

        return new SemanticSearchService(
            Deployment(),
            _openAi.Object,
            Mock.Of<IEmbeddingCache>(),
            preprocessor.Object,
            postprocessor.Object,
            dataverse.Object,
            NullLogger<SemanticSearchService>.Instance);
    }

    [Fact]
    public async Task DocumentSearch_MatchAll_ReturnsAPageThatReachesAnEntryWithNullChunkNumbers()
    {
        var request = new SemanticSearchRequest
        {
            Query = "*",
            Scope = SearchScope.All,
            Options = new AppSearchOptions { Limit = 20, HybridMode = HybridSearchMode.Rrf },
        };

        var response = await CreateDocumentSearch().SearchAsync(request, Tenant);

        response.Results.Select(r => r.DocumentId).Should().BeEquivalentTo(["doc-current", "doc-legacy"],
            "an entry with no chunk numbers is a document like any other, not a reason to fail the page");
    }

    // ── RAG search (POST /api/ai/rag/search, chat retrieval) ────────────────────────────────────────────────────────────

    private RagService CreateRag() => new(
        Deployment(),
        _openAi.Object,
        Mock.Of<IEmbeddingCache>(),
        Mock.Of<Sprk.Bff.Api.Services.Ai.Security.IPrivilegeGroupResolver>(),
        Options.Create(new AnalysisOptions()),
        new Mock<SearchIndexClient>(MockBehavior.Loose).Object,
        Options.Create(new AiSearchOptions { Endpoint = "https://test-search.search.windows.net", KnowledgeIndexName = "spaarke-files-index" }),
        NullLogger<RagService>.Instance);

    [Fact]
    public async Task RagSearch_ReturnsAnEntryWithNullChunkNumbersAsChunkZeroOfAnUnknownCount()
    {
        var response = await CreateRag().SearchAsync("legacy text", new RagSearchOptions { TenantId = Tenant });

        var legacy = response.Results.Should().ContainSingle(r => r.DocumentId == "doc-legacy").Subject;
        legacy.ChunkIndex.Should().Be(0);
        legacy.ChunkCount.Should().Be(0, "an unknown count reads as 0, the same way an unknown chunk index does");
        response.Results.Should().ContainSingle(r => r.DocumentId == "doc-current").Which.ChunkCount.Should().Be(3);
    }

    // ── reference retrieval (action grounding) ──────────────────────────────────────────────────────────────────────────

    private ReferenceRetrievalService CreateReferences()
    {
        var aiSearch = new AiSearchOptions { Endpoint = "https://test-search.search.windows.net" };
        var indexClient = new Mock<SearchIndexClient>(MockBehavior.Loose);
        indexClient.Setup(i => i.GetSearchClient(aiSearch.RagReferencesIndexName)).Returns(CreateSearchClient(aiSearch.RagReferencesIndexName));
        var tenantCache = new Mock<ITenantCache>();
        tenantCache
            .Setup(c => c.GetAsync<ReferenceSearchResponse>(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReferenceSearchResponse?)null);

        return new ReferenceRetrievalService(
            indexClient.Object,
            _openAi.Object,
            Mock.Of<IEmbeddingCache>(),
            tenantCache.Object,
            Options.Create(aiSearch),
            NullLogger<ReferenceRetrievalService>.Instance);
    }

    [Fact]
    public async Task ReferenceSearch_ReturnsAnEntryWithNullChunkNumbersInsteadOfFailing()
    {
        var response = await CreateReferences().SearchReferencesAsync("legacy text", new ReferenceSearchOptions { TenantId = Tenant, MinScore = 0 });

        response.Results.Should().HaveCount(2, "both entries are read");
        response.Results.Should().ContainSingle(r => r.Id == "f-legacy").Which.ChunkCount.Should().Be(0);
        response.Results.Should().ContainSingle(r => r.Id == "f-current_0").Which.ChunkCount.Should().Be(3);
    }

    /// <summary>The index's wire: answers every search with the given entries.</summary>
    private sealed class IndexWire(params string[] entries) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = $"{{\"@odata.count\":{entries.Length},\"value\":[{string.Join(",", entries)}]}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
