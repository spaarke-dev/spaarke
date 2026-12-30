using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

/// <summary>
/// Unit tests for FileIndexingService - RAG file indexing pipeline.
/// Tests all three entry points and error handling scenarios.
/// </summary>
public class FileIndexingServiceTests
{
    private readonly Mock<ISpeFileOperations> _speFileOperationsMock;
    private readonly Mock<ITextExtractor> _textExtractorMock;
    private readonly Mock<ITextChunkingService> _chunkingServiceMock;
    private readonly Mock<IRagService> _ragServiceMock;
    private readonly Mock<ILogger<FileIndexingService>> _loggerMock;

    public FileIndexingServiceTests()
    {
        _speFileOperationsMock = new Mock<ISpeFileOperations>();
        _textExtractorMock = new Mock<ITextExtractor>();
        _chunkingServiceMock = new Mock<ITextChunkingService>();
        _ragServiceMock = new Mock<IRagService>();
        _loggerMock = new Mock<ILogger<FileIndexingService>>();
    }

    /// <summary>The business-unit container the default request's pointer names (task 166 r1 pointer check).</summary>
    private const string TestDriveId = "test-drive-id";

    /// <summary>A real sprk_document id: the app-only path verifies the pointer of the row it names (task 166 r1).</summary>
    private static readonly string TestDocumentId = Guid.Parse("0d0d0d0d-0000-4000-8000-000000000166").ToString("D");

    private FileIndexingService CreateService(RecordContainerResolver? containerResolver = null)
    {
        return new FileIndexingService(
            _speFileOperationsMock.Object,
            _textExtractorMock.Object,
            _chunkingServiceMock.Object,
            _ragServiceMock.Object,
            _loggerMock.Object,
            containerResolver ?? TestRecordContainerResolver.ForBusinessUnitContainers(TestDriveId),
            new DocumentMatterTypeResolver(Mock.Of<Spaarke.Dataverse.IGenericEntityService>(), TestDocumentIndexParentResolver.Over(), NullLogger<DocumentMatterTypeResolver>.Instance));
    }

    private static FileIndexRequest CreateFileIndexRequest() => new()
    {
        DriveId = TestDriveId,
        ItemId = "test-item-id",
        FileName = "test-document.pdf",
        TenantId = "test-tenant-id",
        DocumentId = TestDocumentId
    };

    private static ContentIndexRequest CreateContentIndexRequest() => new()
    {
        Content = "This is test content for indexing.",
        FileName = "test-document.txt",
        TenantId = "test-tenant-id",
        SpeFileId = "test-spe-file-id",
        DocumentId = "test-doc-id"
    };

    #region IndexFileAppOnlyAsync Tests

    // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): the app-only download follows the named
    // sprk_document row's pointer, so the pointer's container is verified first and an unverifiable one refused.

    [Fact]
    public async Task IndexFileAppOnlyAsync_PointerIntoAContainerTheDocumentMayNotUse_RefusesWithoutDownloading()
    {
        var service = CreateService(TestRecordContainerResolver.ForBusinessUnitContainers("b!some-other-bu-container"));
        var request = CreateFileIndexRequest();

        var result = await service.IndexFileAppOnlyAsync(request);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Document storage could not be verified");
        _speFileOperationsMock.Verify(
            x => x.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexFileAppOnlyAsync_DocumentIdThatIsNotADocument_RefusesWithoutDownloading()
    {
        var service = CreateService();
        var request = CreateFileIndexRequest() with { DocumentId = "not-a-document-id" };

        var result = await service.IndexFileAppOnlyAsync(request);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Document storage could not be verified");
        _speFileOperationsMock.Verify(
            x => x.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexFileAppOnlyAsync_NoDocumentId_FollowsNoRowAndIsNotChecked()
    {
        // An orphan file the BFF itself uploaded, or the API-key service route: the pointer was built by the server,
        // not read off a row. Even a resolver that accepts NO container must not stop it.
        var service = CreateService(TestRecordContainerResolver.ForBusinessUnitContainers());
        var request = CreateFileIndexRequest() with { DocumentId = null };

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream?)null);

        var result = await service.IndexFileAppOnlyAsync(request);

        result.ErrorMessage.Should().Contain("not found");
        _speFileOperationsMock.Verify(
            x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IndexFileAppOnlyAsync_ValidFile_IndexesSuccessfully()
    {
        // Arrange
        var service = CreateService();
        var request = CreateFileIndexRequest();
        var fileContent = new MemoryStream("Test file content"u8.ToArray());
        var extractedText = "Extracted text from the document.";

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileContent);

        _textExtractorMock
            .Setup(x => x.ExtractAsync(It.IsAny<Stream>(), request.FileName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Succeeded(extractedText, TextExtractionMethod.DocumentIntelligence));

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(extractedText, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk>
            {
                new() { Content = extractedText, Index = 0, StartPosition = 0, EndPosition = extractedText.Length }
            });

        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult> { IndexResult.Success("chunk-id-0") });

        // Act
        var result = await service.IndexFileAppOnlyAsync(request);

        // Assert
        result.Success.Should().BeTrue();
        result.ChunksIndexed.Should().Be(1);
        result.ErrorMessage.Should().BeNull();
        result.SpeFileId.Should().Be(request.ItemId);
    }

    [Fact]
    public async Task IndexFileAppOnlyAsync_FileNotFound_ReturnsFailure()
    {
        // Arrange
        var service = CreateService();
        var request = CreateFileIndexRequest();

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream?)null);

        // Act
        var result = await service.IndexFileAppOnlyAsync(request);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("not found");
    }

    [Fact]
    public async Task IndexFileAppOnlyAsync_ExtractionFails_ReturnsFailure()
    {
        // Arrange
        var service = CreateService();
        var request = CreateFileIndexRequest();
        var fileContent = new MemoryStream("Test file content"u8.ToArray());

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileContent);

        _textExtractorMock
            .Setup(x => x.ExtractAsync(It.IsAny<Stream>(), request.FileName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Failed("Extraction failed", TextExtractionMethod.DocumentIntelligence));

        // Act
        var result = await service.IndexFileAppOnlyAsync(request);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Extraction failed");
    }

    #endregion

    #region IndexContentAsync Tests

    [Fact]
    public async Task IndexContentAsync_ValidContent_IndexesSuccessfully()
    {
        // Arrange
        var service = CreateService();
        var request = CreateContentIndexRequest();

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(request.Content, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk>
            {
                new() { Content = request.Content, Index = 0, StartPosition = 0, EndPosition = request.Content.Length }
            });

        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult> { IndexResult.Success("chunk-id-0") });

        // Act
        var result = await service.IndexContentAsync(request);

        // Assert
        result.Success.Should().BeTrue();
        result.ChunksIndexed.Should().Be(1);
        result.SpeFileId.Should().Be(request.SpeFileId);
    }

    [Fact]
    public async Task IndexContentAsync_EmptyContent_ReturnsFailure()
    {
        // Arrange
        var service = CreateService();
        var request = new ContentIndexRequest
        {
            Content = "   ", // Whitespace only
            FileName = "test.txt",
            TenantId = "test-tenant",
            SpeFileId = "test-spe-id"
        };

        // Act
        var result = await service.IndexContentAsync(request);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("empty");
    }

    [Fact]
    public async Task IndexContentAsync_MultipleChunks_IndexesAllChunks()
    {
        // Arrange
        var service = CreateService();
        var request = CreateContentIndexRequest();

        var chunks = new List<TextChunk>
        {
            new() { Content = "Chunk 1", Index = 0, StartPosition = 0, EndPosition = 7 },
            new() { Content = "Chunk 2", Index = 1, StartPosition = 7, EndPosition = 14 },
            new() { Content = "Chunk 3", Index = 2, StartPosition = 14, EndPosition = 21 }
        };

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(request.Content, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(chunks);

        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult>
            {
                IndexResult.Success("chunk-0"),
                IndexResult.Success("chunk-1"),
                IndexResult.Success("chunk-2")
            });

        // Act
        var result = await service.IndexContentAsync(request);

        // Assert
        result.Success.Should().BeTrue();
        result.ChunksIndexed.Should().Be(3);
    }

    [Fact]
    public async Task IndexContentAsync_PartialIndexFailure_ReturnsPartialFailure()
    {
        // Arrange
        var service = CreateService();
        var request = CreateContentIndexRequest();

        var chunks = new List<TextChunk>
        {
            new() { Content = "Chunk 1", Index = 0, StartPosition = 0, EndPosition = 7 },
            new() { Content = "Chunk 2", Index = 1, StartPosition = 7, EndPosition = 14 }
        };

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(request.Content, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(chunks);

        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult>
            {
                IndexResult.Success("chunk-0"),
                IndexResult.Failure("chunk-1", "Index error")
            });

        // Act
        var result = await service.IndexContentAsync(request);

        // Assert
        result.Success.Should().BeFalse();
        result.ChunksIndexed.Should().Be(1);
        result.ErrorMessage.Should().Contain("Failed to index 1 of 2 chunks");
    }

    #endregion

    #region IndexFileAsync (OBO) Tests

    [Fact(DisplayName = "Task 171: IndexFileAsync for a request that NAMES a document reads the file APP-ONLY (pointer-checked), never as the user")]
    public async Task IndexFileAsync_RequestNamingADocument_ReadsAppOnly()
    {
        var service = CreateService();
        var request = CreateFileIndexRequest();
        var httpContext = new DefaultHttpContext();
        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream("Test file content"u8.ToArray()));
        _textExtractorMock
            .Setup(x => x.ExtractAsync(It.IsAny<Stream>(), request.FileName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Succeeded("text", TextExtractionMethod.DocumentIntelligence));
        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync("text", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk> { new() { Content = "text", Index = 0, StartPosition = 0, EndPosition = 4 } });
        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult> { IndexResult.Success("chunk-id-0") });

        var result = await service.IndexFileAsync(request, httpContext);

        result.Success.Should().BeTrue();
        _speFileOperationsMock.Verify(
            x => x.DownloadFileAsUserAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never, "a document-backed index reads as the BFF after the caller was authorized on the document");
    }

    [Fact]
    public async Task IndexFileAsync_ValidFile_IndexesSuccessfully()
    {
        // Arrange — task 171: the OBO branch now serves ONLY a drive item named without a document (no record stands
        // behind it, so SPE's answer for the caller is the decision).
        var service = CreateService();
        var request = CreateFileIndexRequest() with { DocumentId = null };
        var httpContext = new DefaultHttpContext();
        var fileContent = new MemoryStream("Test file content"u8.ToArray());
        var extractedText = "Extracted text from the document.";

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsUserAsync(httpContext, request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileContent);

        _textExtractorMock
            .Setup(x => x.ExtractAsync(It.IsAny<Stream>(), request.FileName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Succeeded(extractedText, TextExtractionMethod.DocumentIntelligence));

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(extractedText, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk>
            {
                new() { Content = extractedText, Index = 0, StartPosition = 0, EndPosition = extractedText.Length }
            });

        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult> { IndexResult.Success("chunk-id-0") });

        // Act
        var result = await service.IndexFileAsync(request, httpContext);

        // Assert
        result.Success.Should().BeTrue();
        result.ChunksIndexed.Should().Be(1);
    }

    [Fact]
    public async Task IndexFileAsync_DownloadFails_ReturnsFailure()
    {
        // Arrange (no document named — the OBO branch, task 171)
        var service = CreateService();
        var request = CreateFileIndexRequest() with { DocumentId = null };
        var httpContext = new DefaultHttpContext();

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsUserAsync(httpContext, request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream?)null);

        // Act
        var result = await service.IndexFileAsync(request, httpContext);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("not found");
    }

    #endregion

    #region Error Handling Tests

    [Fact]
    public async Task IndexFileAppOnlyAsync_ExceptionThrown_ReturnsFailureWithMessage()
    {
        // Arrange
        var service = CreateService();
        var request = CreateFileIndexRequest();

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Network error"));

        // Act
        var result = await service.IndexFileAppOnlyAsync(request);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Network error");
    }

    [Fact]
    public async Task IndexContentAsync_NoChunksGenerated_ReturnsFailure()
    {
        // Arrange
        var service = CreateService();
        var request = CreateContentIndexRequest();

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(request.Content, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk>());

        // Act
        var result = await service.IndexContentAsync(request);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("No chunks");
    }

    #endregion

    #region SearchIndexName Thread-Through (multi-container-multi-index-r1 indexer-routing-fix Tier 3)

    [Fact]
    public async Task IndexFileAppOnlyAsync_WithoutSearchIndexName_PassesNullToRagService()
    {
        // NFR-02 regression: when SearchIndexName is not set on the request, the internal
        // pipeline MUST pass null to IRagService — which then falls through to the tenant
        // default chain. Existing callers that never set the value see byte-for-byte
        // backward-compat.

        // Arrange
        var service = CreateService();
        var request = CreateFileIndexRequest(); // SearchIndexName not set → null
        var fileContent = new MemoryStream("Test file content"u8.ToArray());
        var extractedText = "Extracted text.";

        _speFileOperationsMock
            .Setup(x => x.DownloadFileAsync(request.DriveId, request.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileContent);

        _textExtractorMock
            .Setup(x => x.ExtractAsync(It.IsAny<Stream>(), request.FileName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Succeeded(extractedText, TextExtractionMethod.DocumentIntelligence));

        _chunkingServiceMock
            .Setup(x => x.ChunkTextAsync(extractedText, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk>
            {
                new() { Content = extractedText, Index = 0, StartPosition = 0, EndPosition = extractedText.Length }
            });

        _ragServiceMock
            .Setup(x => x.IndexDocumentsBatchAsync(
                It.IsAny<IEnumerable<KnowledgeDocument>>(),
                (string?)null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IndexResult> { IndexResult.Success("chunk-id-0") });

        // Act
        await service.IndexFileAppOnlyAsync(request);

        // Assert — null was passed (tenant-default fall-through behavior)
        _ragServiceMock.Verify(
            x => x.IndexDocumentsBatchAsync(
                It.IsAny<IEnumerable<KnowledgeDocument>>(),
                (string?)null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Party names on the files index (spaarke-ai-platform-consolidation-r1 task 041, FR-19)

    // Every chunk carries the organization and people names the document profile stored on the sprk_document row, so precedent
    // search can filter by counterparty. The doubles are the seams (Dataverse, chunking, the search write); FileIndexingService and
    // ProfilePartyNames are real. Names are index content only (ADR-015): no log line may carry one.

    private const string OrganizationsStored = "Alpha Technologies Inc., Global Enterprises LLC";
    private const string PeopleStored = "Jane Doe, John Smith";

    private static ContentIndexRequest PartyRequest(string? documentId = null) => new()
    {
        Content = "Mutual NDA between the parties.",
        FileName = "nda.txt",
        TenantId = "tenant-041",
        SpeFileId = "spe-041",
        DocumentId = documentId ?? TestDocumentId,
        // A parent the caller sent keeps the matter-type resolver off the document row, so only the party read touches it.
        ParentEntity = new ParentEntityContext("matter", Guid.Parse("0d0d0d0d-0000-4000-8000-000000000041").ToString("D"), "M"),
    };

    private (FileIndexingService Service, Mock<Spaarke.Dataverse.IGenericEntityService> Party, Func<List<KnowledgeDocument>> Written) CreatePartyService(
        int chunkCount, ILogger<FileIndexingService>? logger = null)
    {
        var written = new List<KnowledgeDocument>();
        _chunkingServiceMock
            .Setup(c => c.ChunkTextAsync(It.IsAny<string?>(), It.IsAny<ChunkingOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Enumerable.Range(0, chunkCount)
                .Select(i => new TextChunk { Content = $"chunk {i}", Index = i, StartPosition = 0, EndPosition = 7 })
                .ToList());
        _ragServiceMock
            .Setup(r => r.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<KnowledgeDocument>, string?, CancellationToken>((docs, _, _) => { written.Clear(); written.AddRange(docs); })
            .ReturnsAsync(Enumerable.Range(0, chunkCount).Select(i => IndexResult.Success($"c{i}")).ToList());

        var party = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        var service = new FileIndexingService(
            _speFileOperationsMock.Object,
            _textExtractorMock.Object,
            _chunkingServiceMock.Object,
            _ragServiceMock.Object,
            logger ?? _loggerMock.Object,
            TestRecordContainerResolver.ForBusinessUnitContainers(TestDriveId),
            new DocumentMatterTypeResolver(Mock.Of<Spaarke.Dataverse.IGenericEntityService>(), TestDocumentIndexParentResolver.Over(), NullLogger<DocumentMatterTypeResolver>.Instance),
            party.Object);
        return (service, party, () => written);
    }

    private static void PartyRow(Mock<Spaarke.Dataverse.IGenericEntityService> party, string? organizations, string? people)
    {
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_document", Guid.Parse(TestDocumentId));
        if (organizations is not null) row["sprk_extractorganization"] = organizations;
        if (people is not null) row["sprk_extractpeople"] = people;
        party
            .Setup(d => d.RetrieveAsync("sprk_document", Guid.Parse(TestDocumentId), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
    }

    [Fact]
    public async Task IndexContentAsync_DocumentRowWithExtractedParties_EveryChunkCarriesBothLists()
    {
        var (service, party, written) = CreatePartyService(chunkCount: 3);
        PartyRow(party, OrganizationsStored, PeopleStored);

        var result = await service.IndexContentAsync(PartyRequest());

        result.Success.Should().BeTrue();
        written().Should().HaveCount(3);
        written().Should().OnlyContain(d =>
            d.Organizations != null && d.Organizations.SequenceEqual(new[] { "Alpha Technologies Inc.", "Global Enterprises LLC" })
            && d.People != null && d.People.SequenceEqual(new[] { "Jane Doe", "John Smith" }));
        party.Verify(
            d => d.RetrieveAsync("sprk_document", Guid.Parse(TestDocumentId),
                It.Is<string[]>(c => c.SequenceEqual(new[] { "sprk_extractorganization", "sprk_extractpeople" })), It.IsAny<CancellationToken>()),
            Times.Once, "one read of the two party columns per document, not per chunk");
        System.Text.Json.JsonSerializer.Serialize(written()[0]).Should()
            .Contain("\"organizations\":[\"Alpha Technologies Inc.\",\"Global Enterprises LLC\"]")
            .And.Contain("\"people\":[\"Jane Doe\",\"John Smith\"]");
    }

    [Fact]
    public async Task IndexContentAsync_EachChunkGetsItsOwnList()
    {
        var (service, party, written) = CreatePartyService(chunkCount: 2);
        PartyRow(party, OrganizationsStored, PeopleStored);

        await service.IndexContentAsync(PartyRequest());

        written()[0].Organizations.Should().NotBeSameAs(written()[1].Organizations, "a later writer changing one chunk must not change another");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("   ", " \r\n ")]
    [InlineData(",; ,", "[]")]
    public async Task IndexContentAsync_EmptyOrNullPartyColumns_ChunksCarryEmptyListsAndIndexingSucceeds(string? organizations, string? people)
    {
        var (service, party, written) = CreatePartyService(chunkCount: 2);
        PartyRow(party, organizations, people);

        var result = await service.IndexContentAsync(PartyRequest());

        result.Success.Should().BeTrue();
        written().Should().OnlyContain(d => d.Organizations != null && d.Organizations.Count == 0 && d.People != null && d.People.Count == 0);
        // Empty lists reach the wire: the write is merge-or-upload, so omitting them would keep the names a previous profile left.
        System.Text.Json.JsonSerializer.Serialize(written()[0]).Should().Contain("\"organizations\":[]").And.Contain("\"people\":[]");
    }

    [Fact]
    public async Task IndexContentAsync_OnlyOneColumnFilled_TheOtherIsEmpty()
    {
        var (service, party, written) = CreatePartyService(chunkCount: 1);
        PartyRow(party, OrganizationsStored, people: null);

        await service.IndexContentAsync(PartyRequest());

        written()[0].Organizations.Should().HaveCount(2);
        written()[0].People.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task IndexContentAsync_NoDocumentRow_LeavesBothFieldsUnsetAndOmitsThemFromTheWrite()
    {
        var (service, party, written) = CreatePartyService(chunkCount: 2);
        party
            .Setup(d => d.RetrieveAsync("sprk_document", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Microsoft.Xrm.Sdk.Entity)null!);

        var result = await service.IndexContentAsync(PartyRequest());

        result.Success.Should().BeTrue();
        written().Should().OnlyContain(d => d.Organizations == null && d.People == null);
        System.Text.Json.JsonSerializer.Serialize(written()[0]).Should().NotContain("organizations").And.NotContain("\"people\"");
    }

    [Fact]
    public async Task IndexContentAsync_PartyReadFails_StillIndexesLeavesFieldsUnsetAndLogsNoName()
    {
        var logger = new CapturingLogger<FileIndexingService>();
        var (service, party, written) = CreatePartyService(chunkCount: 2, logger);
        party
            .Setup(d => d.RetrieveAsync("sprk_document", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException($"Dataverse did not answer for {OrganizationsStored} / {PeopleStored}"));

        var result = await service.IndexContentAsync(PartyRequest());

        result.Success.Should().BeTrue("a failed party read must never fail indexing");
        written().Should().OnlyContain(d => d.Organizations == null && d.People == null);
        logger.Messages.Should().Contain(m => m.Contains("could not be read") && m.Contains(TestDocumentId) && m.Contains(nameof(TimeoutException)));
        logger.Messages.Should().NotContain(m => m.Contains("Alpha") || m.Contains("Global Enterprises") || m.Contains("Jane") || m.Contains("Smith"),
            "the exception text is never logged, and names are never logged (ADR-015)");
    }

    [Fact]
    public async Task IndexContentAsync_SuccessfulIndexWithParties_NoLogLineCarriesAName()
    {
        var logger = new CapturingLogger<FileIndexingService>();
        var (service, party, _) = CreatePartyService(chunkCount: 2, logger);
        PartyRow(party, OrganizationsStored, PeopleStored);

        var result = await service.IndexContentAsync(PartyRequest());

        result.Success.Should().BeTrue();
        logger.Messages.Should().NotBeEmpty("the indexing run logs its metrics");
        logger.Messages.Should().NotContain(m => m.Contains("Alpha") || m.Contains("Global Enterprises") || m.Contains("Jane") || m.Contains("Smith"));
    }

    [Fact]
    public async Task IndexContentAsync_DocumentIdIsNotARecordId_ReadsNothingAndLeavesFieldsUnset()
    {
        var (service, party, written) = CreatePartyService(chunkCount: 1);

        var result = await service.IndexContentAsync(PartyRequest(documentId: "test-doc-id"));

        result.Success.Should().BeTrue();
        written().Should().OnlyContain(d => d.Organizations == null && d.People == null);
        party.Verify(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexContentAsync_NoDocumentId_ReadsNothingAndLeavesFieldsUnset()
    {
        var (service, party, written) = CreatePartyService(chunkCount: 1);
        var request = PartyRequest() with { DocumentId = null };

        var result = await service.IndexContentAsync(request);

        result.Success.Should().BeTrue();
        written().Should().OnlyContain(d => d.Organizations == null && d.People == null);
        party.Verify(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexContentAsync_BuiltWithoutADataverseReader_IndexesWithFieldsUnset()
    {
        // The optional constructor argument: a caller built without one (older test doubles) indexes exactly as before.
        var service = CreateService();
        _chunkingServiceMock
            .Setup(c => c.ChunkTextAsync(It.IsAny<string?>(), It.IsAny<ChunkingOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TextChunk> { new() { Content = "c", Index = 0, StartPosition = 0, EndPosition = 1 } });
        List<KnowledgeDocument>? written = null;
        _ragServiceMock
            .Setup(r => r.IndexDocumentsBatchAsync(It.IsAny<IEnumerable<KnowledgeDocument>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<KnowledgeDocument>, string?, CancellationToken>((docs, _, _) => written = docs.ToList())
            .ReturnsAsync(new List<IndexResult> { IndexResult.Success("c0") });

        var result = await service.IndexContentAsync(PartyRequest());

        result.Success.Should().BeTrue();
        written.Should().NotBeNull().And.OnlyContain(d => d.Organizations == null && d.People == null);
    }

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("", new string[0])]
    [InlineData("Acme Corp", new[] { "Acme Corp" })]
    [InlineData("Acme Corp,Beta LLC", new[] { "Acme Corp", "Beta LLC" })]
    [InlineData("  Acme Corp ,  Beta LLC  ,", new[] { "Acme Corp", "Beta LLC" })]
    [InlineData("Acme Corp; Beta LLC\nGamma Ltd\r\nDelta SA", new[] { "Acme Corp", "Beta LLC", "Gamma Ltd", "Delta SA" })]
    [InlineData("Acme Corp, acme corp, ACME CORP, Beta LLC", new[] { "Acme Corp", "Beta LLC" })]
    [InlineData("[\"Acme Corp\", \"Beta LLC\", 7, null, \" Acme Corp \"]", new[] { "Acme Corp", "Beta LLC" })]
    [InlineData("[]", new string[0])]
    [InlineData("{\"a\":1}", new[] { "{\"a\":1}" })]
    public void ProfilePartyNames_Parse_SplitsTheStoredText(string? stored, string[] expected)
    {
        ProfilePartyNames.Parse(stored).Should().Equal(expected);
    }

    [Fact]
    public void ProfilePartyNames_Parse_MalformedJsonIsReadAsAList_NeverThrows()
    {
        var act = () => ProfilePartyNames.Parse("[Acme Corp, Beta LLC");

        act.Should().NotThrow();
        ProfilePartyNames.Parse("[Acme Corp, Beta LLC").Should().HaveCount(2);
    }

    /// <summary>Keeps every formatted message (and exception text) a component logs, to prove none carries a party name.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception) + (exception is null ? string.Empty : " | " + exception));
    }

    #endregion
}
