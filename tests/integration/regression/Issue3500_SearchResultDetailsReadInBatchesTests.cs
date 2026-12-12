// Regression anchor for GitHub issue #3500. A document search read each result's Dataverse details (dates, size, summary,
// TL;DR, SPE ids) with its own read, one after another. A search across all records draws up to 150 rows, so one search made
// up to 150 round trips before the access checks: up to 16 s on DEV. The details are now read in batches of 50 documents, one
// query per batch.
//
// The search client is the real Azure SDK client, so the SDK's own reading of the index's answer runs; only its HTTP transport
// is a fake. The Dataverse read is a mock that records each call, because the call count is the assertion.

using System.Net;
using System.Text;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;
using AppSearchOptions = Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3500_SearchResultDetailsReadInBatchesTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";

    private static string DocumentId(int n) => $"3500aaaa-0000-4000-8000-{n:D12}";

    private readonly List<Guid[]> _detailReads = [];
    private readonly HashSet<Guid> _deleted = [];
    private readonly Mock<IDataverseService> _dataverse = new();

    public Issue3500_SearchResultDetailsReadInBatchesTests()
    {
        _dataverse
            .Setup(d => d.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) =>
            {
                _detailReads.Add(ids.ToArray());
                return ids
                    .Where(id => !_deleted.Contains(id))
                    .Select(id => new DocumentEntity { Id = id.ToString(), Name = "Existing document", Tldr = $"tldr-{id}" })
                    .ToList();
            });
    }

    private SemanticSearchService CreateDocumentSearch(int indexRows)
    {
        var entries = Enumerable.Range(1, indexRows).Select(n =>
            "{\"@search.score\":" + (1.0 - n * 0.001).ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ",\"id\":\"chunk-" + n + "\",\"tenantId\":\"" + Tenant + "\",\"documentId\":\"" + DocumentId(n) + "\"," +
            "\"speFileId\":\"f-" + n + "\",\"fileName\":\"doc-" + n + ".pdf\",\"chunkIndex\":0,\"chunkCount\":1,\"content\":\"text\"," +
            "\"createdAt\":\"2026-11-01T00:00:00Z\",\"updatedAt\":\"2026-11-01T00:00:00Z\"}").ToArray();
        var searchClient = new SearchClient(
            new Uri("https://test-search.search.windows.net"),
            "spaarke-files-index",
            new Azure.AzureKeyCredential(Guid.NewGuid().ToString("N")),
            new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(new IndexWire(entries))), Retry = { MaxRetries = 0 } });
        var deployment = new Mock<IKnowledgeDeploymentService>();
        deployment.Setup(d => d.GetSearchClientAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(searchClient);

        var preprocessor = new Mock<IQueryPreprocessor>();
        preprocessor
            .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SemanticSearchRequest request, string _, CancellationToken _) => new QueryPreprocessorResult(request, request.Query, WasModified: false));
        var postprocessor = new Mock<IResultPostprocessor>();
        postprocessor
            .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchResponse>(), It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SemanticSearchResponse response, SemanticSearchRequest _, string _, CancellationToken _) => new ResultPostprocessorResult(response, WasModified: false));

        return new SemanticSearchService(
            deployment.Object,
            Mock.Of<IOpenAiClient>(),
            Mock.Of<IEmbeddingCache>(),
            preprocessor.Object,
            postprocessor.Object,
            _dataverse.Object,
            NullLogger<SemanticSearchService>.Instance);
    }

    // The deepest page a cross-record search draws: 3 x the limit of 50.
    private static SemanticSearchRequest MatchAll(int limit) => new()
    {
        Query = "*",
        Scope = SearchScope.All,
        Options = new AppSearchOptions { Limit = limit },
    };

    [Fact]
    public async Task DocumentSearch_APageOf150Rows_ReadsTheirDetailsInThreeQueries_NotOnePerRow()
    {
        var response = await CreateDocumentSearch(indexRows: 150).SearchAsync(MatchAll(150), Tenant);

        response.Results.Should().HaveCount(150);
        response.Results.Should().OnlyContain(r => r.Tldr == $"tldr-{r.DocumentId}", "every row still gets its details");
        _detailReads.Select(batch => batch.Length).Should().Equal(50, 50, 50);
        _dataverse.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DocumentSearch_ADocumentDeletedInDataverse_IsStillDroppedFromABatchedPage()
    {
        _deleted.Add(Guid.Parse(DocumentId(7)));

        var response = await CreateDocumentSearch(indexRows: 60).SearchAsync(MatchAll(60), Tenant);

        response.Results.Select(r => r.DocumentId).Should().HaveCount(59).And.NotContain(DocumentId(7));
        response.Metadata.TotalResults.Should().Be(59, "the count follows the page");
        _detailReads.Select(batch => batch.Length).Should().Equal(50, 10);
    }

    /// <summary>The index's wire: answers every search with the given entries.</summary>
    private sealed class IndexWire(string[] entries) : HttpMessageHandler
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
