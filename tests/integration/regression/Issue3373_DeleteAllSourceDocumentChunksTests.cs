// Regression anchor for GitHub issue #3373. RagService.DeleteBySourceDocumentAsync found a source document's chunks with one
// search of 1,000 rows and deleted only what that page returned, so a document with more than 1,000 chunks kept every chunk past
// the first page while the method reported success. It now pages through every chunk of the document and deletes them all, in
// batches the index accepts (at most 1,000 actions per request).
//
// The wire is the assertion: RagService is real, the search client is the real Azure SDK client (so the SDK's own request and
// response handling runs), and only its HTTP transport is a fake index that honours skip/top on searches and records the
// delete batches it is sent.

using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3373_DeleteAllSourceDocumentChunksTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string SourceDocument = "doc-big";

    private static RagService CreateRag(FakeIndex index)
    {
        var searchClient = new SearchClient(
            new Uri("https://test-search.search.windows.net"),
            "spaarke-files-index",
            new Azure.AzureKeyCredential(Guid.NewGuid().ToString("N")),
            new SearchClientOptions { Transport = new HttpClientTransport(new HttpClient(index)), Retry = { MaxRetries = 0 } });

        var deployment = new Mock<IKnowledgeDeploymentService>();
        deployment.Setup(d => d.GetSearchClientAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(searchClient);

        return new RagService(
            deployment.Object,
            Mock.Of<IOpenAiClient>(),
            Mock.Of<IEmbeddingCache>(),
            Mock.Of<Sprk.Bff.Api.Services.Ai.Security.IPrivilegeGroupResolver>(),
            Options.Create(new AnalysisOptions()),
            new Mock<SearchIndexClient>(MockBehavior.Loose).Object,
            Options.Create(new AiSearchOptions { Endpoint = "https://test-search.search.windows.net", KnowledgeIndexName = "spaarke-files-index" }),
            NullLogger<RagService>.Instance);
    }

    [Theory]
    [InlineData(2350)]
    [InlineData(2000)]
    [InlineData(1001)]
    [InlineData(1000)]
    public async Task DeleteBySourceDocument_ADocumentWithMoreThanOnePageOfChunks_DeletesEveryChunkExactlyOnce(int chunkCount)
    {
        var index = new FakeIndex(chunkCount);

        var deleted = await CreateRag(index).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(chunkCount);
        index.DeletedIds.Should().HaveCount(chunkCount, "every chunk is sent for deletion exactly once");
        index.DeletedIds.Distinct().Should().HaveCount(chunkCount);
        index.DeletedIds.Should().BeEquivalentTo(index.AllIds);
        index.DeleteBatchSizes.Should().OnlyContain(size => size <= 1000, "the index refuses a request of more than 1,000 actions");
        index.Filters.Should().OnlyContain(f => f.Contains($"documentId eq '{SourceDocument}'") && f.Contains($"tenantId eq '{Tenant}'"));
    }

    [Fact]
    public async Task DeleteBySourceDocument_FewerThanOnePageOfChunks_DeletesThemInOneBatch()
    {
        var index = new FakeIndex(37);

        var deleted = await CreateRag(index).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(37);
        index.DeletedIds.Should().BeEquivalentTo(index.AllIds);
        index.DeleteBatchSizes.Should().Equal(37);
    }

    [Fact]
    public async Task DeleteBySourceDocument_NoChunks_ReturnsZeroWithoutSendingADelete()
    {
        var index = new FakeIndex(0);

        var deleted = await CreateRag(index).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(0);
        index.DeleteBatchSizes.Should().BeEmpty();
    }

    /// <summary>
    /// An index holding <c>chunkCount</c> chunks of one document. Searches honour skip/top; a delete request of more than
    /// 1,000 actions is refused (400), as the service does.
    /// </summary>
    private sealed class FakeIndex : HttpMessageHandler
    {
        public FakeIndex(int chunkCount) => AllIds = Enumerable.Range(0, chunkCount).Select(i => $"{SourceDocument}_{i}").ToList();

        public List<string> AllIds { get; }
        public List<string> DeletedIds { get; } = [];
        public List<int> DeleteBatchSizes { get; } = [];
        public List<string> Filters { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;

            if (path.Contains("search.index", StringComparison.OrdinalIgnoreCase))
            {
                var actions = root.GetProperty("value").EnumerateArray().ToList();
                if (actions.Count > 1000)
                {
                    return Respond(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Too many actions in the batch.\"}}");
                }

                DeleteBatchSizes.Add(actions.Count);
                var results = new List<string>();
                foreach (var action in actions)
                {
                    var id = action.GetProperty("id").GetString()!;
                    DeletedIds.Add(id);
                    results.Add($"{{\"key\":\"{id}\",\"status\":true,\"errorMessage\":null,\"statusCode\":200}}");
                }

                return Respond(HttpStatusCode.OK, $"{{\"value\":[{string.Join(",", results)}]}}");
            }

            // search.post.search
            if (root.TryGetProperty("filter", out var filter) && filter.ValueKind == JsonValueKind.String)
            {
                Filters.Add(filter.GetString()!);
            }

            var top = root.TryGetProperty("top", out var t) ? t.GetInt32() : 50;
            var skip = root.TryGetProperty("skip", out var s) ? s.GetInt32() : 0;
            var page = AllIds.Skip(skip).Take(top)
                .Select(id => $"{{\"@search.score\":1.0,\"id\":\"{id}\"}}");
            return Respond(HttpStatusCode.OK, $"{{\"value\":[{string.Join(",", page)}]}}");
        }

        private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
