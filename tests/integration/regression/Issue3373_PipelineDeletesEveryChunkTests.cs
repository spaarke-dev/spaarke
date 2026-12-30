// Regression anchor for GitHub issue #3373, sibling defect. RagIndexingPipeline's session-file and discovery-index delete steps
// (the removal of old chunks in a re-index) each searched ONE page of 1,000 chunks and deleted only
// that page, so re-indexing a file with more than 1,000 chunks left the rest behind next to the new ones. They now page through every
// chunk and delete them all in batches the index accepts (at most 1,000 actions per request).
//
// The wire is the assertion: RagIndexingPipeline is real, its search client is the real Azure SDK client, and only the HTTP
// transport is a fake index (FakeChunkIndex) that honours skip/top, drops deleted rows from later searches and records what it is sent.

using Azure.Search.Documents.Indexes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3373_PipelineDeletesEveryChunkTests
{
    private const string Tenant = "a221a95e-6abc-4434-aecc-e48338a1b2f2";
    private const string Session = "session-1";
    private const string DocumentId = "doc-big";
    private const string DiscoveryIndex = "discovery-test";
    private const string SessionFilesIndex = "session-files-test";
    private const string OldPrefix = "old-chunk_";

    private static RagIndexingPipeline CreatePipeline(FakeChunkIndex index, int newChunkCount = 1)
    {
        var searchIndexClient = new Mock<SearchIndexClient>();
        searchIndexClient.Setup(c => c.GetSearchClient(DiscoveryIndex)).Returns(index.CreateSearchClient(DiscoveryIndex));
        searchIndexClient.Setup(c => c.GetSearchClient(SessionFilesIndex)).Returns(index.CreateSearchClient(SessionFilesIndex));

        var chunking = new Mock<ITextChunkingService>();
        chunking
            .Setup(c => c.ChunkTextAsync(It.IsAny<string>(), It.IsAny<ChunkingOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Enumerable.Range(0, newChunkCount)
                .Select(i => new TextChunk { Content = "new chunk", Index = i, StartPosition = 0, EndPosition = 9 })
                .ToList());

        var openAi = new Mock<IOpenAiClient>();
        openAi
            .Setup(o => o.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReadOnlyMemory<float>(new float[3072]));

        // The knowledge-index half of IndexDocumentAsync goes through IRagService (covered by Issue3373_DeleteAllSourceDocumentChunksTests).
        var rag = new Mock<IRagService>();
        rag.Setup(r => r.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        return new RagIndexingPipeline(
            chunking.Object,
            rag.Object,
            searchIndexClient.Object,
            openAi.Object,
            Options.Create(new AiSearchOptions { DiscoveryIndexName = DiscoveryIndex, SessionFilesIndexName = SessionFilesIndex }),
            NullLogger<RagIndexingPipeline>.Instance);
    }

    private static ParsedDocument Parsed() => new()
    {
        Text = "new chunk",
        Pages = 1,
        ParserUsed = DocumentParser.DocumentIntelligence,
        ExtractedAt = DateTimeOffset.UtcNow
    };

    private static void AssertEveryOldChunkRemoved(FakeChunkIndex index, int chunkCount)
    {
        index.DeletedIds.Should().HaveCount(chunkCount, "every old chunk is sent for deletion exactly once");
        index.DeletedIds.Distinct().Should().HaveCount(chunkCount);
        index.DeletedIds.Should().BeEquivalentTo(index.AllIds);
        index.DeleteBatchSizes.Should().OnlyContain(size => size <= 1000, "the index refuses a request of more than 1,000 actions");
        index.Rows.Should().NotContain(id => id.StartsWith(OldPrefix, StringComparison.Ordinal), "no old chunk is left next to the new one");
        index.Operations.LastIndexOf("search").Should().BeLessThan(index.Operations.IndexOf("delete"),
            "every id is collected before any is deleted: paging with skip over a set being deleted from would step over rows");
    }

    [Theory]
    [InlineData(2350)]
    [InlineData(1001)]
    [InlineData(1000)]
    [InlineData(37)]
    public async Task IndexSessionFile_ReindexingAFileWithManyChunks_WritesTheNewChunksThenRemovesEveryOldOne(int chunkCount)
    {
        var index = new FakeChunkIndex(chunkCount, OldPrefix);

        var result = await CreatePipeline(index).IndexSessionFileAsync(Parsed(), DocumentId, Tenant, Session, "file.docx", "spe-1");

        AssertEveryOldChunkRemoved(index, chunkCount);
        index.Filters.Should().OnlyContain(f =>
            f.Contains($"documentId eq '{DocumentId}'") && f.Contains($"tenantId eq '{Tenant}'") && f.Contains($"sessionId eq '{Session}'"));
        index.Operations[0].Should().Be("upload", "the new chunks are written before any earlier one is removed");
        index.Rows.Should().Equal($"{DocumentId}_s_0");
        result.KnowledgeChunksIndexed.Should().Be(1);
    }

    [Theory]
    [InlineData(2350)]
    [InlineData(1001)]
    [InlineData(1000)]
    [InlineData(37)]
    public async Task IndexDocument_ReindexingADocumentWithManyDiscoveryChunks_RemovesEveryOldChunkBeforeWritingTheNewOnes(int chunkCount)
    {
        var index = new FakeChunkIndex(chunkCount, OldPrefix);

        await CreatePipeline(index).IndexDocumentAsync(Parsed(), DocumentId, Tenant, "file.docx", "spe-1");

        AssertEveryOldChunkRemoved(index, chunkCount);
        index.Filters.Should().OnlyContain(f => f.Contains($"documentId eq '{DocumentId}'") && f.Contains($"tenantId eq '{Tenant}'"));
        index.Rows.Should().Equal($"{DocumentId}_d_0");
    }

    [Fact]
    public async Task IndexSessionFile_AWholePageOfRewrittenChunks_StillRemovesTheSurplusAfterIt()
    {
        // The first search page holds only chunks that were just written again; the surplus is on the next one.
        var index = new FakeChunkIndex(1200, $"{DocumentId}_s_");

        await CreatePipeline(index, newChunkCount: 1000).IndexSessionFileAsync(Parsed(), DocumentId, Tenant, Session, "file.docx", "spe-1");

        index.DeletedIds.Should().BeEquivalentTo(Enumerable.Range(1000, 200).Select(i => $"{DocumentId}_s_{i}"));
        index.Rows.Should().HaveCount(1000);
    }

    [Fact]
    public async Task IndexSessionFile_NoOldChunks_SendsNoDelete()
    {
        var index = new FakeChunkIndex(0, OldPrefix);

        await CreatePipeline(index).IndexSessionFileAsync(Parsed(), DocumentId, Tenant, Session, "file.docx", "spe-1");

        index.DeleteBatchSizes.Should().BeEmpty();
        index.Rows.Should().Equal($"{DocumentId}_s_0");
    }
}
