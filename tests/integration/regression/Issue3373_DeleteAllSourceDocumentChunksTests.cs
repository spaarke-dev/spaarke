// Regression anchor for GitHub issue #3373. RagService.DeleteBySourceDocumentAsync found a source document's chunks with one
// search of 1,000 rows and deleted only what that page returned, so a document with more than 1,000 chunks kept every chunk past
// the first page while the method reported success. It now pages through every chunk of the document and deletes them all, in
// batches the index accepts (at most 1,000 actions per request).
//
// The wire is the assertion: RagService is real, the search client is the real Azure SDK client (so the SDK's own request and
// response handling runs), and only its HTTP transport is a fake index (FakeChunkIndex) that honours skip/top on searches,
// drops deleted rows from later searches and records the delete batches it is sent. Every case runs both without the resilient
// client and with the real ResilientSearchClient, which production always injects (TelemetryModule), because each client
// has its own search and delete branches in RagService.

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Azure.Search.Documents.Indexes;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Resilience;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3373_DeleteAllSourceDocumentChunksTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string SourceDocument = "doc-big";
    private const string IdPrefix = SourceDocument + "_";

    private static RagService CreateRag(FakeChunkIndex index, bool useResilientClient, ILogger<RagService>? logger = null)
    {
        var searchClient = index.CreateSearchClient("spaarke-files-index");

        var deployment = new Mock<IKnowledgeDeploymentService>();
        deployment.Setup(d => d.GetSearchClientAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(searchClient);

        IResilientSearchClient? resilient = useResilientClient
            ? new ResilientSearchClient(
                Options.Create(new AiSearchResilienceOptions()),
                Mock.Of<ICircuitBreakerRegistry>(),
                NullLogger<ResilientSearchClient>.Instance)
            : null;

        return new RagService(
            deployment.Object,
            Mock.Of<IOpenAiClient>(),
            Mock.Of<IEmbeddingCache>(),
            Mock.Of<Sprk.Bff.Api.Services.Ai.Security.IPrivilegeGroupResolver>(),
            Options.Create(new AnalysisOptions()),
            new Mock<SearchIndexClient>(MockBehavior.Loose).Object,
            Options.Create(new AiSearchOptions { Endpoint = "https://test-search.search.windows.net", KnowledgeIndexName = "spaarke-files-index" }),
            logger ?? NullLogger<RagService>.Instance,
            resilient);
    }

    [Theory]
    [InlineData(2350, false)]
    [InlineData(2350, true)]
    [InlineData(2000, false)]
    [InlineData(2000, true)]
    [InlineData(1001, false)]
    [InlineData(1001, true)]
    [InlineData(1000, false)]
    [InlineData(1000, true)]
    public async Task DeleteBySourceDocument_ADocumentWithMoreThanOnePageOfChunks_DeletesEveryChunkExactlyOnce(int chunkCount, bool useResilientClient)
    {
        var index = new FakeChunkIndex(chunkCount, IdPrefix);

        var deleted = await CreateRag(index, useResilientClient).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(chunkCount);
        index.DeletedIds.Should().HaveCount(chunkCount, "every chunk is sent for deletion exactly once");
        index.DeletedIds.Distinct().Should().HaveCount(chunkCount);
        index.DeletedIds.Should().BeEquivalentTo(index.AllIds);
        index.DeleteBatchSizes.Should().OnlyContain(size => size <= 1000, "the index refuses a request of more than 1,000 actions");
        index.Filters.Should().OnlyContain(f => f.Contains($"documentId eq '{SourceDocument}'") && f.Contains($"tenantId eq '{Tenant}'"));
        index.Rows.Should().BeEmpty("a search for the document finds nothing once the call returns");
        index.Operations.LastIndexOf("search").Should().BeLessThan(index.Operations.IndexOf("delete"),
            "every id is collected before any is deleted: paging with skip over a set being deleted from would step over rows");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteBySourceDocument_FewerThanOnePageOfChunks_DeletesThemInOneBatch(bool useResilientClient)
    {
        var index = new FakeChunkIndex(37, IdPrefix);

        var deleted = await CreateRag(index, useResilientClient).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(37);
        index.DeletedIds.Should().BeEquivalentTo(index.AllIds);
        index.DeleteBatchSizes.Should().Equal(37);
        index.Rows.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteBySourceDocument_NoChunks_ReturnsZeroWithoutSendingADelete(bool useResilientClient)
    {
        var index = new FakeChunkIndex(0, IdPrefix);

        var deleted = await CreateRag(index, useResilientClient).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(0);
        index.DeleteBatchSizes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteBySourceDocument_TheIndexRefusesSomeKeys_ReturnsTotalMinusRefusedAndWarns(bool useResilientClient)
    {
        // One refused key in each of the two delete batches (1000 + 500) and one more in the second.
        var refused = new[] { $"{IdPrefix}0", $"{IdPrefix}1200", $"{IdPrefix}1499" };
        var index = new FakeChunkIndex(1500, IdPrefix, refused);
        var logger = new ListLogger<RagService>();

        var deleted = await CreateRag(index, useResilientClient, logger).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        deleted.Should().Be(1500 - refused.Length, "only the deletes the index accepted are counted");
        index.DeleteBatchSizes.Should().Equal(1000, 500);
        index.Rows.Should().BeEquivalentTo(refused, "the refused chunks are the only ones still in the index");
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("1497") && e.Message.Contains("1500"),
            "a delete that left chunks behind is a warning naming both counts");
    }

    [Fact]
    public async Task DeleteBySourceDocument_EveryDeleteAccepted_LogsInformationNotWarning()
    {
        var index = new FakeChunkIndex(5, IdPrefix);
        var logger = new ListLogger<RagService>();

        await CreateRag(index, useResilientClient: true, logger).DeleteBySourceDocumentAsync(SourceDocument, Tenant);

        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("5/5"));
    }
}
