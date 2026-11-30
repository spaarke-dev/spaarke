// Regression anchor for GitHub issue #3422 (and the server half of #3318). Paging a scope=all document search returned
// some documents on two or three pages and never returned others. A scope=all page is filled from a window of up to
// three pages of index rows, because rows the caller cannot open are dropped after the fetch, so a page can end well
// past offset + limit. A client that asked for offset + limit next re-read part of the same window. The response now
// says where the next page starts (metadata.nextOffset), and a search with no query text has a stable order.
//
// The route, its authorization filter, the per-row parent check and the real SemanticSearchService run unchanged. Only
// the index (a SearchClient double), embeddings, Dataverse document lookups and the access answers are faked. The index
// double returns equal-score rows in a different order on every call unless the request sorts them, as a real index
// may.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;
using AppSearchOptions = Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions;
using AzureSearchOptions = Azure.Search.Documents.SearchOptions;

namespace Spe.Integration.Tests.SemanticSearch;

public sealed class Issue3422_CrossRecordPagingTests : IClassFixture<Issue3422_CrossRecordPagingTests.RealSearchFixture>
{
    private const string Tenant = "tenant-3422";
    private const string MatterEntitySet = "sprk_matters";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly RealSearchFixture _fixture;

    public Issue3422_CrossRecordPagingTests(RealSearchFixture fixture)
    {
        _fixture = fixture;
        _fixture.Index.Reset();
        _fixture.Trim.Reset();
    }

    [Theory]
    [InlineData("*")]
    [InlineData("")]
    public async Task PagingAScopeAllSearch_ByNextOffset_ReturnsEachReadableDocumentExactlyOnce(string query)
    {
        // Forty documents of two chunks each, alternating between a matter the caller can read and one they cannot, so
        // every page drops rows and has to reach past offset + limit to fill itself.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);

        for (var i = 0; i < 40; i++)
        {
            _fixture.Index.AddDocument($"doc-{i:D2}", i % 2 == 0 ? readable : unreadable, chunks: 2);
        }

        var expected = Enumerable.Range(0, 40).Where(i => i % 2 == 0).Select(i => $"doc-{i:D2}").ToList();

        var pages = await PageToTheEndAsync(callerId, query, limit: 5);

        var served = pages.SelectMany(p => p.Results).Select(r => r.DocumentId!).ToList();
        served.Should().OnlyHaveUniqueItems("a document is served on one page only");
        served.Should().BeEquivalentTo(expected, "every document the caller can open is reached by paging");
        pages.Should().OnlyContain(p => p.Results.Count <= 5);
        pages[^1].Metadata.NextOffset.Should().BeNull("the last page says there is nothing more");
    }

    [Fact]
    public async Task APageWhoseWholeWindowHeldTooFewReadableDocuments_ContinuesAfterTheWindow()
    {
        // A page of five draws a window of fifteen rows. Only two of the first fifteen are readable, so the first page
        // checks its whole window and comes back short; the readable documents after the window must still be reached.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);

        for (var i = 0; i < 30; i++)
        {
            var isReadable = i is 3 or 9 || i >= 20;
            _fixture.Index.AddDocument($"doc-{i:D2}", isReadable ? readable : unreadable, chunks: 1);
        }

        var pages = await PageToTheEndAsync(callerId, "*", limit: 5);

        pages[0].Results.Select(r => r.DocumentId).Should().Equal(["doc-03", "doc-09"]);
        pages[0].Metadata.NextOffset.Should().Be(15, "the next page starts after the fifteen rows this page checked");
        pages.SelectMany(p => p.Results).Select(r => r.DocumentId).Should().Equal(
            new[] { "doc-03", "doc-09" }.Concat(Enumerable.Range(20, 10).Select(i => $"doc-{i:D2}")));
    }

    [Fact]
    public async Task APageCutShortByTheAccessCheckBudget_ContinuesAtTheFirstRowItDidNotCheck()
    {
        // Every row before the readable document has its own parent, so the first page spends its whole check budget
        // and stops. The readable document must still be reached on a later page, not skipped by a next offset that
        // jumps over the rows the first page never checked.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);

        for (var i = 0; i < 30; i++)
        {
            _fixture.Index.AddDocument($"doc-{i:D2}", Guid.NewGuid(), chunks: 1);
        }
        _fixture.Index.AddDocument("doc-30", readable, chunks: 1);

        var pages = await PageToTheEndAsync(callerId, "*", limit: 20);

        pages[0].Results.Should().BeEmpty("the first page ran out of checks before it reached the readable document");
        pages[0].Metadata.Warnings!.Select(w => w.Code).Should().Contain(SearchWarningCode.PartialResults);
        pages[0].Metadata.NextOffset.Should().Be(25, "the next page starts at the first row the first page did not check");
        pages.SelectMany(p => p.Results).Select(r => r.DocumentId).Should().Equal(["doc-30"]);
    }

    [Fact]
    public async Task WhenTheDocumentAccessCheckCannotRun_NoNextPageIsOffered()
    {
        // The rows were withheld, not shown. Offering a next page would let the client page past them unseen.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        for (var i = 0; i < 40; i++)
        {
            _fixture.Index.AddDocument($"doc-{i:D2}", readable, chunks: 1);
        }
        _fixture.Trim.Inner = new FailingTrim();

        var page = await SearchAsync(callerId, "*", limit: 5, offset: 0);

        page.Results.Should().BeEmpty();
        page.Metadata.NextOffset.Should().BeNull();
    }

    [Fact]
    public async Task ASearchWithNoQueryText_AsksTheIndexForAStableOrder()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        _fixture.Index.AddDocument("doc-00", readable, chunks: 1);

        await SearchAsync(callerId, "*", limit: 5, offset: 0);
        await SearchAsync(callerId, "indemnity", limit: 5, offset: 0);

        _fixture.Index.Calls[0].OrderBy.Should().Equal(["documentId asc"]);
        _fixture.Index.Calls[1].OrderBy.Should().BeEmpty("a query-text search is ranked by relevance");
    }

    private async Task<List<SemanticSearchResponse>> PageToTheEndAsync(string callerId, string query, int limit)
    {
        var pages = new List<SemanticSearchResponse>();
        int? offset = 0;

        while (offset is { } next)
        {
            pages.Count.Should().BeLessThan(50, "paging must end");
            var page = await SearchAsync(callerId, query, limit, next);
            pages.Add(page);

            if (page.Metadata.NextOffset is { } following)
            {
                following.Should().BeGreaterThan(next, "each page moves forward in the index");
            }

            offset = page.Metadata.NextOffset;
        }

        return pages;
    }

    private async Task<SemanticSearchResponse> SearchAsync(string callerId, string query, int limit, int offset)
    {
        var client = _fixture.CreateAuthenticatedClient(Tenant, callerId);
        var response = await client.PostAsJsonAsync("/api/ai/search", new SemanticSearchRequest
        {
            Query = query,
            Scope = SearchScope.All,
            Options = new AppSearchOptions { Limit = limit, Offset = offset, HybridMode = HybridSearchMode.KeywordOnly },
        }, Json);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SemanticSearchResponse>(Json))!;
    }

    private sealed class FailingTrim : IRetrievalAccessTrim
    {
        public bool CanEvaluate(string? callerObjectId) => true;

        public Task<RetrievalTrimResult<T>> TrimAsync<T>(
            IReadOnlyList<T> rows, Func<T, string?> documentIdOf, string? callerObjectId, CancellationToken cancellationToken = default)
            => Task.FromResult(new RetrievalTrimResult<T>([], RetrievalTrimOutcome.CheckFailed, rows.Count));

        public Task<RetrievalTrimResult<T>> TrimByRecordAsync<T>(
            IReadOnlyList<T> rows, Func<T, RetrievalRecordKey?> recordOf, string? callerObjectId, CancellationToken cancellationToken = default)
            => Task.FromResult(new RetrievalTrimResult<T>([], RetrievalTrimOutcome.CheckFailed, rows.Count));
    }

    /// <summary>
    /// A tenant's index: chunks in insertion order, the one-row-per-document filter honoured, Skip and Size honoured,
    /// and every row scored the same. Without a sort the rows come back rotated by a different amount on each call, as
    /// equal scores may on a real index.
    /// </summary>
    public sealed class FakeIndex
    {
        private readonly List<KnowledgeDocument> _rows = [];
        private int _call;

        public List<AzureSearchOptions> Calls { get; } = [];

        public void Reset()
        {
            _rows.Clear();
            Calls.Clear();
            _call = 0;
        }

        public void AddDocument(string documentId, Guid parentMatterId, int chunks)
        {
            for (var c = 0; c < chunks; c++)
            {
                _rows.Add(new KnowledgeDocument
                {
                    Id = $"{documentId}_{c}",
                    DocumentId = documentId,
                    TenantId = Tenant,
                    FileName = $"{documentId}.pdf",
                    Content = "x",
                    ChunkIndex = c,
                    ParentEntityType = "matter",
                    ParentEntityId = parentMatterId.ToString(),
                });
            }
        }

        public SearchClient CreateClient()
        {
            var client = new Mock<SearchClient>();
            client
                .Setup(c => c.SearchAsync<KnowledgeDocument>(It.IsAny<string>(), It.IsAny<AzureSearchOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, AzureSearchOptions options, CancellationToken _) =>
                {
                    Calls.Add(options);
                    var matching = options.Filter?.Contains(SearchFilterBuilder.FirstChunkClause, StringComparison.Ordinal) == true
                        ? _rows.Where(r => r.ChunkIndex is null or 0).ToList()
                        : _rows.ToList();

                    List<KnowledgeDocument> ordered;
                    if (options.OrderBy.SequenceEqual(["documentId asc"]))
                    {
                        ordered = matching.OrderBy(r => r.DocumentId, StringComparer.Ordinal).ThenBy(r => r.ChunkIndex).ToList();
                    }
                    else
                    {
                        var shift = matching.Count == 0 ? 0 : (++_call * 7) % matching.Count;
                        ordered = matching.Skip(shift).Concat(matching.Take(shift)).ToList();
                    }

                    var page = ordered.Skip(options.Skip ?? 0).Take(options.Size ?? 50)
                        .Select(r => SearchModelFactory.SearchResult(r, 1.0, null)).ToList();
                    return Response.FromValue(SearchModelFactory.SearchResults(page, matching.Count, null, null, null!), null!);
                });
            return client.Object;
        }
    }

    /// <summary>The authorization fixture with the real search service over <see cref="Index"/>.</summary>
    public sealed class RealSearchFixture : SemanticSearchAuthorizationTestFixture
    {
        public FakeIndex Index { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISemanticSearchService>();
                services.AddSingleton<ISemanticSearchService>(_ => CreateService());
            });
        }

        private SemanticSearchService CreateService()
        {
            var deployment = new Mock<IKnowledgeDeploymentService>();
            deployment
                .Setup(d => d.GetSearchClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Index.CreateClient());

            var preprocessor = new Mock<IQueryPreprocessor>();
            preprocessor
                .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SemanticSearchRequest request, string _, CancellationToken _) => new QueryPreprocessorResult(request, request.Query, WasModified: false));
            var postprocessor = new Mock<IResultPostprocessor>();
            postprocessor
                .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchResponse>(), It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SemanticSearchResponse response, SemanticSearchRequest _, string _, CancellationToken _) => new ResultPostprocessorResult(response, WasModified: false));

            // Every document in the index exists in Dataverse (GitHub #3351 drops one that does not).
            var documents = new Mock<IDocumentDataverseService>();
            documents
                .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string id, CancellationToken _) => new DocumentEntity { Id = id, Name = id });

            return new SemanticSearchService(
                deployment.Object,
                Mock.Of<IOpenAiClient>(),
                Mock.Of<IEmbeddingCache>(),
                preprocessor.Object,
                postprocessor.Object,
                documents.Object,
                NullLogger<SemanticSearchService>.Instance);
        }
    }
}
