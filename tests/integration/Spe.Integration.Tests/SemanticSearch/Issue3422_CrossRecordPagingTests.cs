// Regression anchor for GitHub issue #3422 (and the server half of #3318). Paging a scope=all document search returned
// some documents on two or three pages and never returned others. A scope=all page is filled from a window of up to
// three pages of index rows, because rows the caller cannot open are dropped after the fetch, so a page can end well
// past offset + limit. A client that asked for offset + limit next re-read part of the same window. The response now
// carries an opaque cursor for the next page (metadata.nextCursor), bound to the caller and the search, and a search
// with no query text has a stable order.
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
        _fixture.Clock.Reset();
    }

    [Theory]
    [InlineData("*")]
    [InlineData("")]
    public async Task PagingAScopeAllSearch_ByNextCursor_ReturnsEachReadableDocumentExactlyOnce(string query)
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
        pages[^1].Metadata.NextCursor.Should().BeNull("the last page says there is nothing more");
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
        _fixture.Index.Calls[1].Skip.Should().Be(15, "the next page starts after the fifteen rows this page checked");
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
        pages[0].Metadata.StoppedEarly.Should().BeTrue("the page is empty because checking stopped");
        pages[0].Metadata.NextCursor.Should().NotBeNull("the client may still continue");
        _fixture.Index.Calls[1].Skip.Should().Be(25, "the next page starts at the first row the first page did not check");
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

        var page = await SearchAsync(callerId, "*", limit: 5);

        page.Results.Should().BeEmpty();
        page.Metadata.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task ASearchWithNoQueryText_AsksTheIndexForAStableOrder()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        _fixture.Index.AddDocument("doc-00", readable, chunks: 1);

        await SearchAsync(callerId, "*", limit: 5);
        await SearchAsync(callerId, "indemnity", limit: 5);

        _fixture.Index.Calls[0].OrderBy.Should().Equal(["documentId asc"]);
        _fixture.Index.Calls[1].OrderBy.Should().BeEmpty("a query-text search is ranked by relevance");
    }

    [Theory]
    [InlineData(HybridSearchMode.Rrf)]
    [InlineData(HybridSearchMode.KeywordOnly)]
    public async Task ASearchWithNoQueryText_NeverSortsAndRanksSemanticallyInOneRequest(string hybridMode)
    {
        // The index refuses a sort combined with semantic ranking (400). An empty query (the page's Refresh and first
        // load) is sorted, so it must not ask for semantic ranking or highlights.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        _fixture.Index.AddDocument("doc-00", readable, chunks: 1);

        await SearchAsync(callerId, "", limit: 5, cursor: null, hybridMode);
        await SearchAsync(callerId, "*", limit: 5, cursor: null, hybridMode);

        _fixture.Index.Calls.Should().HaveCount(2).And.OnlyContain(c =>
            c.OrderBy.Count == 1 && c.QueryType != SearchQueryType.Semantic && c.HighlightFields.Count == 0);
    }

    [Fact]
    public async Task PagingAQueryTextSearch_WhoseScoresDisagreeWithTheIndexOrder_ReturnsEachDocumentOnceAndEnds()
    {
        // Later rows score higher than earlier ones, the opposite of the index's ranking. Choosing rows by score would
        // leave the earlier rows unchecked behind a next offset that never moves forward.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        for (var i = 0; i < 30; i++)
        {
            _fixture.Index.AddDocument($"doc-{i:D2}", readable, chunks: 1, score: 0.1 * (i + 1));
        }

        var pages = await PageToTheEndAsync(callerId, "lease", limit: 5);

        var served = pages.SelectMany(p => p.Results).Select(r => r.DocumentId!).ToList();
        served.Should().OnlyHaveUniqueItems();
        served.Should().BeEquivalentTo(Enumerable.Range(0, 30).Select(i => $"doc-{i:D2}"));
        pages[0].Results.Select(r => r.CombinedScore).Should().BeInDescendingOrder("a page is shown best score first");
    }

    [Fact]
    public async Task AnIndexThatRefusesTheSort_IsSearchedWithoutIt()
    {
        // An index created before documentId was sortable answers 400 to the sort. The search still answers.
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        _fixture.Index.AddDocument("doc-00", readable, chunks: 1);
        _fixture.Index.RefuseSort = true;

        var page = await SearchAsync(callerId, "*", limit: 5);

        page.Results.Select(r => r.DocumentId).Should().Equal(["doc-00"]);
        _fixture.Index.Calls.Select(c => c.OrderBy.Count).Should().Equal([1, 0]);
    }

    [Fact]
    public async Task ACrossRecordPageWithHiddenRows_GivesAnOpaqueCursorAndNoIndexPosition()
    {
        var (callerId, _) = AlternatingIndex();

        var page = await SearchAsync(callerId, "*", limit: 5);

        page.Results.Should().HaveCount(5);
        page.Metadata.NextOffset.Should().BeNull();
        page.Metadata.NextCursor.Should().NotBeNullOrEmpty();
        var payload = System.Buffers.Text.Base64Url.DecodeFromChars(page.Metadata.NextCursor);
        System.Text.Encoding.UTF8.GetString(payload).Should().NotContain("Offset", "the cursor's content is not readable");
    }

    [Fact]
    public async Task ACursorIsRefused_ForAnotherCaller()
    {
        var (callerId, readable) = AlternatingIndex();
        var otherCaller = Guid.NewGuid().ToString();
        _fixture.Access.GrantRecord(otherCaller, MatterEntitySet, readable, AccessRights.Read);
        var cursor = (await SearchAsync(callerId, "*", limit: 5)).Metadata.NextCursor;

        await ShouldBeRefusedAsync(await PostAsync(otherCaller, CrossRecordRequest("*", 5, cursor)), SearchErrorCodes.InvalidCursor);
    }

    [Theory]
    [InlineData("lease", 5, null)]
    [InlineData("*", 10, null)]
    [InlineData("*", 5, "pdf")]
    public async Task ACursorIsRefused_ForAnotherSearch(string query, int limit, string? fileType)
    {
        var (callerId, _) = AlternatingIndex();
        var cursor = (await SearchAsync(callerId, "*", limit: 5)).Metadata.NextCursor;

        var other = CrossRecordRequest(query, limit, cursor);
        if (fileType is not null)
        {
            other = other with { Filters = new SearchFilters { FileTypes = [fileType] } };
        }

        await ShouldBeRefusedAsync(await PostAsync(callerId, other), SearchErrorCodes.InvalidCursor);
    }

    [Fact]
    public async Task ACursorIsRefused_WhenAlteredOrMalformed()
    {
        var (callerId, _) = AlternatingIndex();
        var cursor = (await SearchAsync(callerId, "*", limit: 5)).Metadata.NextCursor!;
        var altered = (cursor[^1] == 'A' ? cursor[..^1] + "B" : cursor[..^1] + "A");

        await ShouldBeRefusedAsync(await PostAsync(callerId, CrossRecordRequest("*", 5, altered)), SearchErrorCodes.InvalidCursor);
        await ShouldBeRefusedAsync(await PostAsync(callerId, CrossRecordRequest("*", 5, "not a cursor")), SearchErrorCodes.InvalidCursor);
    }

    [Fact]
    public async Task ACursorIsRefused_AfterItExpires()
    {
        var (callerId, _) = AlternatingIndex();
        var cursor = (await SearchAsync(callerId, "*", limit: 5)).Metadata.NextCursor;

        _fixture.Clock.Advance(TimeSpan.FromMinutes(16));

        await ShouldBeRefusedAsync(await PostAsync(callerId, CrossRecordRequest("*", 5, cursor)), SearchErrorCodes.InvalidCursor);
    }

    [Fact]
    public async Task ACrossRecordSearch_DoesNotTakeAnOffset()
    {
        var (callerId, _) = AlternatingIndex();
        var request = CrossRecordRequest("*", 5);

        await ShouldBeRefusedAsync(
            await PostAsync(callerId, request with { Options = request.Options! with { Offset = 15 } }), SearchErrorCodes.InvalidOffset);

        var cursor = (await SearchAsync(callerId, "*", limit: 5)).Metadata.NextCursor;
        await ShouldBeRefusedAsync(
            await PostAsync(callerId, request with { Options = request.Options! with { Offset = 15, Cursor = cursor } }),
            SearchErrorCodes.InvalidCursor);
        _fixture.Index.Calls.Should().HaveCount(1, "a refused request never reaches the index");
    }

    [Fact]
    public async Task ASearchWithinARecord_TakesNoCursor_AndStillPagesByOffset()
    {
        var (callerId, readable) = AlternatingIndex();
        var cursor = (await SearchAsync(callerId, "*", limit: 5)).Metadata.NextCursor;
        var withinRecord = new SemanticSearchRequest
        {
            Query = "*",
            Scope = SearchScope.Entity,
            EntityType = "matter",
            EntityId = readable.ToString(),
            Options = new AppSearchOptions { Limit = 5 },
        };

        await ShouldBeRefusedAsync(
            await PostAsync(callerId, withinRecord with { Options = withinRecord.Options! with { Cursor = cursor } }),
            SearchErrorCodes.InvalidCursor);

        var response = await PostAsync(callerId, withinRecord);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var page = (await response.Content.ReadFromJsonAsync<SemanticSearchResponse>(Json))!;
        page.Metadata.NextCursor.Should().BeNull();
        page.Metadata.NextOffset.Should().Be(5);
    }

    private async Task<List<SemanticSearchResponse>> PageToTheEndAsync(string callerId, string query, int limit)
    {
        var pages = new List<SemanticSearchResponse>();
        string? cursor = null;

        do
        {
            pages.Count.Should().BeLessThan(50, "paging must end");
            var skipBefore = _fixture.Index.Calls.Count > 0 ? _fixture.Index.Calls[^1].Skip ?? 0 : -1;
            var page = await SearchAsync(callerId, query, limit, cursor);
            pages.Add(page);

            page.Metadata.NextOffset.Should().BeNull("a cross-record page gives no index position");
            (_fixture.Index.Calls[^1].Skip ?? 0).Should().BeGreaterThan(skipBefore, "each page moves forward in the index");

            cursor = page.Metadata.NextCursor;
        }
        while (cursor is not null);

        return pages;
    }

    private async Task<SemanticSearchResponse> SearchAsync(
        string callerId, string query, int limit, string? cursor = null, string hybridMode = HybridSearchMode.KeywordOnly)
    {
        var response = await PostAsync(callerId, CrossRecordRequest(query, limit, cursor, hybridMode));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SemanticSearchResponse>(Json))!;
    }

    private static SemanticSearchRequest CrossRecordRequest(
        string query, int limit, string? cursor = null, string hybridMode = HybridSearchMode.KeywordOnly) => new()
        {
            Query = query,
            Scope = SearchScope.All,
            Options = new AppSearchOptions { Limit = limit, Cursor = cursor, HybridMode = hybridMode },
        };

    private Task<HttpResponseMessage> PostAsync(string callerId, SemanticSearchRequest request) =>
        _fixture.CreateAuthenticatedClient(Tenant, callerId).PostAsJsonAsync("/api/ai/search", request, Json);

    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    /// <summary>Forty one-chunk documents, every other one in a matter the caller can read: every page drops rows.</summary>
    private (string CallerId, Guid Readable) AlternatingIndex()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        for (var i = 0; i < 40; i++)
        {
            _fixture.Index.AddDocument($"doc-{i:D2}", i % 2 == 0 ? readable : unreadable, chunks: 1);
        }

        return (callerId, readable);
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
        private readonly Dictionary<string, double> _scores = [];
        private int _call;

        /// <summary>When set, a request that sorts is refused with 400, as by an index whose documentId is not sortable.</summary>
        public bool RefuseSort { get; set; }

        /// <summary>When set, a request it returns true for fails with 503 (after it is recorded in <see cref="Calls"/>).</summary>
        public Func<AzureSearchOptions, bool>? FailWhen { get; set; }

        public List<AzureSearchOptions> Calls { get; } = [];

        public void Reset()
        {
            _rows.Clear();
            Calls.Clear();
            _scores.Clear();
            _call = 0;
            RefuseSort = false;
            FailWhen = null;
        }

        /// <summary>One chunk row at the next position of the index (rows are returned in the order added).</summary>
        public void AddRow(string documentId, Guid parentMatterId, int chunkIndex, double score = 1.0)
        {
            _scores[$"{documentId}_{chunkIndex}"] = score;
            _rows.Add(new KnowledgeDocument
            {
                Id = $"{documentId}_{chunkIndex}",
                DocumentId = documentId,
                TenantId = Tenant,
                FileName = $"{documentId}.pdf",
                Content = "x",
                ChunkIndex = chunkIndex,
                ParentEntityType = "matter",
                ParentEntityId = parentMatterId.ToString(),
            });
        }

        public void AddDocument(string documentId, Guid parentMatterId, int chunks, double score = 1.0)
        {
            for (var c = 0; c < chunks; c++)
            {
                _scores[$"{documentId}_{c}"] = score;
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
                .ReturnsAsync((string text, AzureSearchOptions options, CancellationToken _) =>
                {
                    Calls.Add(Snapshot(options));
                    if (FailWhen?.Invoke(options) == true)
                    {
                        throw new RequestFailedException(503, "The index is unavailable.");
                    }
                    if (RefuseSort && options.OrderBy.Count > 0)
                    {
                        throw new RequestFailedException(400, "The field 'documentId' is not sortable.");
                    }
                    var matching = options.Filter?.Contains(SearchFilterBuilder.FirstChunkClause, StringComparison.Ordinal) == true
                        ? _rows.Where(r => r.ChunkIndex is null or 0).ToList()
                        : _rows.ToList();

                    List<KnowledgeDocument> ordered;
                    if (options.OrderBy.SequenceEqual(["documentId asc"]))
                    {
                        ordered = matching.OrderBy(r => r.DocumentId, StringComparer.Ordinal).ThenBy(r => r.ChunkIndex).ToList();
                    }
                    else if (text != "*")
                    {
                        // A ranked query: the index's own ranking, which the row scores need not agree with once the
                        // service normalises them (the semantic ranker reranks only the top rows; scores are clamped).
                        ordered = matching;
                    }
                    else
                    {
                        var shift = matching.Count == 0 ? 0 : (++_call * 7) % matching.Count;
                        ordered = matching.Skip(shift).Concat(matching.Take(shift)).ToList();
                    }

                    var page = ordered.Skip(options.Skip ?? 0).Take(options.Size ?? 50)
                        .Select(r => SearchModelFactory.SearchResult(r, _scores[r.Id!], null)).ToList();
                    return Response.FromValue(SearchModelFactory.SearchResults(page, matching.Count, null, null, null!), null!);
                });
            return client.Object;
        }

        // The service clears OrderBy before a retry, so record what each call asked for at the time.
        private static AzureSearchOptions Snapshot(AzureSearchOptions options)
        {
            var copy = new AzureSearchOptions
            {
                Filter = options.Filter,
                Size = options.Size,
                Skip = options.Skip,
                QueryType = options.QueryType,
                IncludeTotalCount = options.IncludeTotalCount,
            };
            foreach (var field in options.Select)
            {
                copy.Select.Add(field);
            }
            foreach (var order in options.OrderBy)
            {
                copy.OrderBy.Add(order);
            }
            foreach (var field in options.HighlightFields)
            {
                copy.HighlightFields.Add(field);
            }
            return copy;
        }
    }

    /// <summary>The real clock, moved forward by <see cref="Advance"/> until <see cref="Reset"/>.</summary>
    public sealed class TestClock : TimeProvider
    {
        private TimeSpan _ahead;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _ahead;

        public void Advance(TimeSpan by) => _ahead += by;

        public void Reset() => _ahead = TimeSpan.Zero;
    }

    /// <summary>The authorization fixture with the real search service over <see cref="Index"/>.</summary>
    public sealed class RealSearchFixture : SemanticSearchAuthorizationTestFixture
    {
        public FakeIndex Index { get; } = new();

        /// <summary>The time the route sees, so a test can make a cursor expire.</summary>
        public TestClock Clock { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISemanticSearchService>();
                services.AddSingleton<ISemanticSearchService>(_ => CreateService());
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Clock);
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

            // Every document in the index exists in Dataverse (GitHub #3351 drops one that does not). Ids that are not GUIDs are
            // not read from Dataverse at all since #3500; their rows are kept as they are.
            var documents = new Mock<IDocumentDataverseService>();
            documents
                .Setup(d => d.GetDocumentSearchDetailsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                    (IReadOnlyList<DocumentEntity>)ids.Select(id => new DocumentEntity { Id = id.ToString(), Name = "Existing document" }).ToList());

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
