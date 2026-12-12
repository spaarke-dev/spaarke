// Regression anchor for GitHub issue #3462. A document search WITH query text pages by index row (chunk). A document has
// several chunks with different scores, so its chunks fall into different page windows and the same document came back on
// more than one page (DEV: 83 rows but 56 distinct documents, 22 documents on two or three pages). A page after the first
// now first reads which documents the rows before it hold (a keys-only query with the same ranking) and skips those
// documents. A search with no query text already returned one row per document and is unchanged.
//
// The service tests run the real SemanticSearchService over a SearchClient double that serves a fixed ranking. The route
// tests run the real route, authorization filter and cursor paging over the Issue3422 harness.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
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

public sealed class Issue3462_QueryTextPagingReturnsEachDocumentOnceTests
    : IClassFixture<Issue3422_CrossRecordPagingTests.RealSearchFixture>
{
    private const string Tenant = "tenant-3422"; // the harness fixture's tenant
    private const string MatterEntitySet = "sprk_matters";
    private const string MatterId = "00000000-0000-0000-0000-000000000001";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Issue3422_CrossRecordPagingTests.RealSearchFixture _fixture;

    public Issue3462_QueryTextPagingReturnsEachDocumentOnceTests(Issue3422_CrossRecordPagingTests.RealSearchFixture fixture)
    {
        _fixture = fixture;
        _fixture.Index.Reset();
        _fixture.Trim.Reset();
        _fixture.Clock.Reset();
    }

    // ---- the service, over a fixed ranking --------------------------------------------------------------------------------

    /// <summary>Document A has chunks at index rows 0 and 25; documents B.. fill the rest. Row 25 is in page 2's window.</summary>
    private static RankedIndex IndexWithDocumentAAtRows0And25()
    {
        var rows = new List<string?>();
        for (var i = 0; i < 60; i++)
        {
            rows.Add(i is 0 or 25 ? "doc-A" : $"doc-{i:D2}");
        }
        return new RankedIndex(rows);
    }

    [Fact]
    public async Task ARepeatedDocument_IsReturnedOnItsFirstPageAndNotOnALaterOne()
    {
        var index = IndexWithDocumentAAtRows0And25();
        var service = index.CreateService();

        var first = await service.SearchAsync(Request(limit: 20, offset: 0), Tenant);
        var second = await service.SearchAsync(Request(limit: 20, offset: 25), Tenant);

        first.Results.Select(r => r.DocumentId).Should().Contain("doc-A");
        second.Results.Select(r => r.DocumentId).Should().NotContain("doc-A", "doc-A was on page 1");
        second.Results.Should().HaveCount(19, "rows 25..44 hold twenty rows, one of them a repeat of doc-A");
        second.Metadata.NextOffset.Should().Be(45, "the repeat row still counts as a row read");
        second.Results.Should().OnlyContain(r => r.IndexPosition >= 26 && r.IndexPosition < 45);
    }

    [Fact]
    public async Task ADocumentWhoseOnlyRowsAreInThePage_StillAppears_AndNoDocumentAbsentFromThePrefixIsDropped()
    {
        var index = IndexWithDocumentAAtRows0And25();
        var service = index.CreateService();

        var second = await service.SearchAsync(Request(limit: 20, offset: 25), Tenant);

        var expected = Enumerable.Range(26, 19).Select(i => $"doc-{i:D2}");
        second.Results.Select(r => r.DocumentId).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ThePrefixKeyRule_IsTheSameAsThePageRule()
    {
        // Row 0: key differs only in case. Row 1: no documentId, a speFileId. Row 2: no key at all (ignored).
        var index = new RankedIndex(
        [
            new RankedRow("DOC-A", null),
            new RankedRow(null, "file-1"),
            new RankedRow(null, null),
            new RankedRow("doc-B", null),
            new RankedRow("doc-a", null),    // repeat of row 0 in another case
            new RankedRow(null, "FILE-1"),   // repeat of row 1
            new RankedRow(null, null),       // no key: shown on its own, as before
            new RankedRow("doc-C", null),
        ]);
        var service = index.CreateService();

        var page = await service.SearchAsync(Request(limit: 20, offset: 4), Tenant);

        page.Results.Select(r => r.DocumentId).Should().BeEquivalentTo(["doc-C", null]);
        page.Results.Should().HaveCount(2);
    }

    [Fact]
    public async Task ThePrefixQuery_IsTheSameSearchAsThePageQuery_WithKeysOnly()
    {
        var index = IndexWithDocumentAAtRows0And25();
        var service = index.CreateService(withEmbedding: true);

        await service.SearchAsync(Request(limit: 7, offset: 14, hybridMode: HybridSearchMode.Rrf), Tenant);

        index.Calls.Should().HaveCount(2);
        var (prefixText, prefix, _) = index.Calls[0];
        var (pageText, page, _) = index.Calls[1];

        prefixText.Should().Be("agreement").And.Be(pageText);
        prefix.Filter.Should().Be(page.Filter);
        prefix.SearchFields.Should().Equal(page.SearchFields).And.NotBeEmpty();
        prefix.QueryType.Should().Be(SearchQueryType.Semantic).And.Be(page.QueryType);
        prefix.SemanticSearch.SemanticConfigurationName.Should().Be(page.SemanticSearch.SemanticConfigurationName);
        prefix.OrderBy.Should().BeEmpty("orderBy cannot be combined with semantic ranking").And.Equal(page.OrderBy);

        var prefixVector = prefix.VectorSearch.Queries.Should().ContainSingle().Subject.Should().BeOfType<VectorizedQuery>().Subject;
        var pageVector = page.VectorSearch.Queries.Should().ContainSingle().Subject.Should().BeOfType<VectorizedQuery>().Subject;
        pageVector.KNearestNeighborsCount.Should().Be(14);
        prefixVector.KNearestNeighborsCount.Should().Be(14, "the prefix ranks with the page query's neighbour count, not its own size");
        prefixVector.Fields.Should().Equal(pageVector.Fields);

        prefix.Skip.Should().Be(0);
        prefix.Size.Should().Be(14);
        prefix.IncludeTotalCount.Should().NotBe(true);
        prefix.HighlightFields.Should().BeEmpty();
        prefix.SemanticSearch.QueryCaption.Should().BeNull();
        prefix.Select.Should().BeEquivalentTo("documentId", "speFileId");

        page.Skip.Should().Be(14);
        page.Size.Should().Be(7);
        page.IncludeTotalCount.Should().BeTrue();
        page.HighlightFields.Should().Equal(["content"]);
        page.Select.Should().BeEmpty();

        page.SessionId.Should().NotBeNullOrEmpty("a ranked search asks for one replica, so its pages rank alike");
        page.SessionId.Should().NotStartWith("_");
        prefix.SessionId.Should().Be(page.SessionId, "the prefix must be ranked by the same replica as the page");
    }

    [Fact]
    public async Task EveryPageOfOneRankedSearch_AsksForTheSameReplica_AndAnotherSearchForItsOwn()
    {
        var index = IndexWithDocumentAAtRows0And25();
        var service = index.CreateService();

        await service.SearchAsync(Request(limit: 20, offset: 0), Tenant);
        await service.SearchAsync(Request(limit: 20, offset: 20), Tenant);
        await service.SearchAsync(Request(limit: 20, offset: 0, query: "payment terms"), Tenant);

        var sessions = index.Calls.Select(c => c.Options.SessionId).ToList();
        sessions.Should().HaveCount(4);
        sessions.Take(3).Distinct().Should().ContainSingle("page 1, page 2's prefix and page 2 belong to one search");
        sessions[3].Should().NotBe(sessions[0], "a different search is its own session");
    }

    [Fact]
    public async Task APrefixLongerThanOneRequestMayReturn_IsReadInChunks()
    {
        var index = new RankedIndex(Enumerable.Range(0, 2600).Select(i => (string?)$"d{i:D4}").ToList());

        await index.CreateService().SearchAsync(Request(limit: 20, offset: 2500), Tenant);

        index.Calls.Select(c => (c.Options.Skip, c.Options.Size)).Should().Equal(
            (0, 1000), (1000, 1000), (2000, 500), (2500, 20));
        index.Calls.Select(c => c.Options.SessionId).Distinct().Should().ContainSingle()
            .Which.Should().NotBeNullOrEmpty("every prefix chunk and the page ask for the same replica");
    }

    [Fact]
    public async Task APrefixThatReachesTheEndOfTheResults_StopsReading()
    {
        var index = new RankedIndex(Enumerable.Range(0, 1200).Select(i => (string?)$"d{i:D4}").ToList());

        var page = await index.CreateService().SearchAsync(Request(limit: 20, offset: 2500), Tenant);

        index.Calls.Select(c => (c.Options.Skip, c.Options.Size)).Should().Equal((0, 1000), (1000, 1000), (2500, 20));
        page.Results.Should().BeEmpty();
    }

    [Fact]
    public async Task AFirstPage_RunsNoPrefixQuery()
    {
        var index = IndexWithDocumentAAtRows0And25();

        await index.CreateService().SearchAsync(Request(limit: 20, offset: 0), Tenant);

        index.Calls.Should().ContainSingle();
    }

    [Theory]
    [InlineData("*")]
    [InlineData("")]
    public async Task ASearchWithNoQueryText_RunsNoPrefixQuery_OnAnyPage(string query)
    {
        var index = IndexWithDocumentAAtRows0And25();

        await index.CreateService().SearchAsync(Request(limit: 20, offset: 20, query: query), Tenant);

        index.Calls.Should().ContainSingle();
        index.Calls[0].Options.OrderBy.Should().Equal(["documentId asc"], "the no-query path is unchanged");
        index.Calls[0].Options.Select.Should().BeEmpty();
        index.Calls[0].Options.SessionId.Should().BeNull("the sorted no-query path is unchanged");
    }

    [Fact]
    public async Task AFailedPrefixQuery_FailsTheSearch_AndNoPageIsQueried()
    {
        var index = IndexWithDocumentAAtRows0And25();
        index.FailWhen = o => o.Select.Count > 0;

        var act = () => index.CreateService().SearchAsync(Request(limit: 20, offset: 25), Tenant);

        await act.Should().ThrowAsync<RequestFailedException>();
        index.Calls.Should().ContainSingle("the page is not returned when its repeats cannot be ruled out");
    }

    [Fact]
    public async Task ThePrefixQuery_TakesTheCallersToken()
    {
        var index = IndexWithDocumentAAtRows0And25();
        using var cts = new CancellationTokenSource();

        await index.CreateService().SearchAsync(Request(limit: 20, offset: 25), Tenant, cts.Token);

        index.Calls.Should().HaveCount(2);
        index.Calls.Should().OnlyContain(c => c.Token == cts.Token);
    }

    [Fact]
    public async Task ARowOfAnEarlierPage_IsNeverEnrichedFromDataverse()
    {
        // Dataverse document ids are GUIDs; only those are read from Dataverse (#3500). Document A is at rows 0 and 25.
        static string Id(int n) => $"00000000-0000-4000-8000-{n:D12}";
        var documentA = Id(999);
        var index = new RankedIndex(Enumerable.Range(0, 60).Select(i => (string?)(i is 0 or 25 ? documentA : Id(i))).ToList());

        var page = await index.CreateService().SearchAsync(Request(limit: 20, offset: 25), Tenant);

        page.Results.Should().HaveCount(19);
        index.EnrichedIds.Should().BeEquivalentTo(page.Results.Select(r => r.DocumentId));
        index.EnrichedIds.Should().NotContain(documentA);
    }

    private static SemanticSearchRequest Request(
        int limit, int offset, string query = "agreement", string hybridMode = HybridSearchMode.KeywordOnly) => new()
        {
            Query = query,
            Scope = SearchScope.Entity,
            EntityType = "matter",
            EntityId = MatterId,
            Options = new AppSearchOptions { Limit = limit, Offset = offset, HybridMode = hybridMode },
        };

    // ---- the route, with cursor paging over the Issue3422 harness ---------------------------------------------------------

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    public async Task PagingAScopeAllQueryTextSearch_ByNextCursor_ReturnsEachReadableDocumentExactlyOnce(int limit)
    {
        // Sixty documents ranked by their first chunk, then a second chunk of thirty of them scattered through the rest of
        // the ranking, so a later page holds rows of documents an earlier page showed. Two thirds are readable.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        string DocumentOf(int i) => $"doc-{i:D2}";
        Guid ParentOf(int i) => i % 3 == 0 ? unreadable : readable;

        for (var i = 0; i < 60; i++)
        {
            _fixture.Index.AddRow(DocumentOf(i), ParentOf(i), chunkIndex: 0);
        }
        for (var i = 0; i < 30; i++)
        {
            var d = (i * 7) % 60;
            _fixture.Index.AddRow(DocumentOf(d), ParentOf(d), chunkIndex: 1);
        }

        var expected = Enumerable.Range(0, 60).Where(i => i % 3 != 0).Select(DocumentOf).ToList();

        var pages = await PageToTheEndAsync(callerId, "agreement", limit);

        var served = pages.SelectMany(p => p.Results).Select(r => r.DocumentId!).ToList();
        served.Should().OnlyHaveUniqueItems("a document is served on one page only");
        served.Should().BeEquivalentTo(expected, "every readable document is reached, none twice");
        pages.Sum(p => p.Results.Count).Should().Be(served.Distinct().Count(), "rows equal distinct documents");
        pages.Should().OnlyContain(p => p.Results.Count <= limit);
    }

    [Fact]
    public async Task AFailedPrefixQuery_FailsTheRouteRequest_WithNoRows()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        for (var i = 0; i < 40; i++)
        {
            _fixture.Index.AddRow($"doc-{i:D2}", readable, chunkIndex: 0);
        }
        var first = await SearchAsync(callerId, "agreement", limit: 5);
        first.Metadata.NextCursor.Should().NotBeNull();
        _fixture.Index.FailWhen = o => o.Select.Count > 0;

        var response = await PostAsync(callerId, CrossRecordRequest("agreement", 5, first.Metadata.NextCursor));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError, "the cursor was valid; the prefix read failed");
        (await response.Content.ReadAsStringAsync()).Should().NotContain("doc-");
    }

    [Fact]
    public async Task ARouteSearchWithNoQueryText_RunsNoPrefixQuery()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        for (var i = 0; i < 40; i++)
        {
            _fixture.Index.AddRow($"doc-{i:D2}", readable, chunkIndex: 0);
        }

        var pages = await PageToTheEndAsync(callerId, "*", limit: 5);

        pages.Should().HaveCountGreaterThan(1);
        _fixture.Index.Calls.Should().HaveCount(pages.Count, "one index query per page");
        _fixture.Index.Calls.Should().OnlyContain(c => c.Select.Count == 0);
    }

    private async Task<List<SemanticSearchResponse>> PageToTheEndAsync(string callerId, string query, int limit)
    {
        var pages = new List<SemanticSearchResponse>();
        string? cursor = null;

        do
        {
            pages.Count.Should().BeLessThan(50, "paging must end");
            pages.Add(await SearchAsync(callerId, query, limit, cursor));
            cursor = pages[^1].Metadata.NextCursor;
        }
        while (cursor is not null);

        return pages;
    }

    private async Task<SemanticSearchResponse> SearchAsync(string callerId, string query, int limit, string? cursor = null)
    {
        var response = await PostAsync(callerId, CrossRecordRequest(query, limit, cursor));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SemanticSearchResponse>(Json))!;
    }

    private static SemanticSearchRequest CrossRecordRequest(string query, int limit, string? cursor = null) => new()
    {
        Query = query,
        Scope = SearchScope.All,
        Options = new AppSearchOptions { Limit = limit, Cursor = cursor, HybridMode = HybridSearchMode.KeywordOnly },
    };

    private Task<HttpResponseMessage> PostAsync(string callerId, SemanticSearchRequest request) =>
        _fixture.CreateAuthenticatedClient(Tenant, callerId).PostAsJsonAsync("/api/ai/search", request, Json);

    // ---- doubles ----------------------------------------------------------------------------------------------------------

    private sealed record RankedRow(string? DocumentId, string? SpeFileId);

    /// <summary>
    /// An index that ranks rows in the order given (the same on every call), honours Skip and Size, and records each
    /// request with the text and token it came with.
    /// </summary>
    private sealed class RankedIndex
    {
        private readonly List<RankedRow> _rows;

        public RankedIndex(IEnumerable<string?> documentIds)
            : this(documentIds.Select(id => new RankedRow(id, null)))
        {
        }

        public RankedIndex(IEnumerable<RankedRow> rows) => _rows = rows.ToList();

        public List<(string Text, AzureSearchOptions Options, CancellationToken Token)> Calls { get; } = [];

        public List<string> EnrichedIds { get; } = [];

        public Func<AzureSearchOptions, bool>? FailWhen { get; set; }

        public SemanticSearchService CreateService(bool withEmbedding = false)
        {
            var client = new Mock<SearchClient>();
            client
                .Setup(c => c.SearchAsync<KnowledgeDocument>(It.IsAny<string>(), It.IsAny<AzureSearchOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string text, AzureSearchOptions options, CancellationToken token) =>
                {
                    Calls.Add((text, options, token));
                    if (FailWhen?.Invoke(options) == true)
                    {
                        throw new RequestFailedException(503, "The index is unavailable.");
                    }

                    var page = _rows.Select((r, i) => (Row: r, Position: i))
                        .Skip(options.Skip ?? 0).Take(options.Size ?? 50)
                        .Select(x => SearchModelFactory.SearchResult(
                            new KnowledgeDocument
                            {
                                Id = $"row-{x.Position}",
                                DocumentId = x.Row.DocumentId,
                                SpeFileId = x.Row.SpeFileId,
                                TenantId = Tenant,
                                FileName = "f.pdf",
                                Content = "x",
                            },
                            2.0 - x.Position * 0.001,
                            null))
                        .ToList();
                    return Response.FromValue(SearchModelFactory.SearchResults(page, _rows.Count, null, null, null!), null!);
                });

            var deployment = new Mock<IKnowledgeDeploymentService>();
            deployment
                .Setup(d => d.GetSearchClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(client.Object);

            var preprocessor = new Mock<IQueryPreprocessor>();
            preprocessor
                .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SemanticSearchRequest request, string _, CancellationToken _) => new QueryPreprocessorResult(request, request.Query, WasModified: false));
            var postprocessor = new Mock<IResultPostprocessor>();
            postprocessor
                .Setup(p => p.ProcessAsync(It.IsAny<SemanticSearchResponse>(), It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SemanticSearchResponse response, SemanticSearchRequest _, string _, CancellationToken _) => new ResultPostprocessorResult(response, WasModified: false));

            var embeddings = new Mock<IEmbeddingCache>();
            if (withEmbedding)
            {
                embeddings
                    .Setup(e => e.GetEmbeddingForContentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((ReadOnlyMemory<float>?)new ReadOnlyMemory<float>(new float[] { 0.1f, 0.2f, 0.3f }));
            }

            var documents = new Mock<IDocumentDataverseService>();
            documents
                .Setup(d => d.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                {
                    EnrichedIds.AddRange(ids.Select(id => id.ToString()));
                    return ids.Select(id => new DocumentEntity { Id = id.ToString(), Name = id.ToString() }).ToList();
                });

            return new SemanticSearchService(
                deployment.Object,
                Mock.Of<IOpenAiClient>(),
                embeddings.Object,
                preprocessor.Object,
                postprocessor.Object,
                documents.Object,
                NullLogger<SemanticSearchService>.Instance);
        }
    }
}
