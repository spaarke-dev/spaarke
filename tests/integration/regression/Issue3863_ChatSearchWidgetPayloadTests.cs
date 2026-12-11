using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Seam.Ai.Convergence;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression;

/// <summary>
/// GitHub #3863: the chat's Search Results tab showed result cards with no document name and no key, a relevance such as
/// "283%" (the semantic reranker's 0-4 score read as a 0-1 fraction), and, when the access check could not run, nothing at
/// all instead of the "couldn't confirm access" notice. These tests read the widget payload the way the client receives it
/// (serialized JSON): <c>results[].id</c>, <c>results[].title</c>, <c>results[].score</c> in [0, 1] and <c>warnings</c>.
/// Every test runs the REAL <see cref="RetrievalAccessTrim"/>; only the user-OBO Dataverse boundary and the index are simulated.
/// </summary>
public sealed class Issue3863_ChatSearchWidgetPayloadTests : TypedToolHandlerTestFixture
{
    private const string CallerOid = "0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0";
    private static readonly Guid ReadableDoc = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
    private static readonly Guid CallerSystemUserId = Guid.Parse("0a0a0a0a-0000-0000-0000-000000003863");

    private readonly ReadableDocumentsUserClient _userClient = new(ReadableDoc);
    private readonly Mock<IRagService> _rag = new();
    private readonly RetrievalAccessTrim _trim;
    private readonly HttpContextAccessor _accessor;

    public Issue3863_ChatSearchWidgetPayloadTests()
    {
        var callerResolver = new Mock<ICallerSystemUserResolver>();
        callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(CallerSystemUserId.ToString("D")));
        var identityResolver = new Mock<ISystemUserIdentityResolver>();
        identityResolver
            .Setup(r => r.IsExternalAsync(CallerSystemUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _accessor = new HttpContextAccessor { HttpContext = TestHttpContexts.Authenticated(CallerOid) };
        _trim = new RetrievalAccessTrim(
            _accessor, _userClient, callerResolver.Object, identityResolver.Object, new AppOnlyDocumentWorld().Narrowing,
            Sprk.Bff.Api.Tests.TestInfrastructure.ExternalVisibilitySeams.AllVisible,
            NullLogger<RetrievalAccessTrim>.Instance);
    }

    private void IndexReturns(params RagSearchResult[] rows) =>
        _rag.Setup(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RagSearchResponse { Query = "q", Results = rows, TotalCount = rows.Length });

    private static RagSearchResult Chunk(string id, string name, double score, double? semanticScore) => new()
    {
        Id = id,
        DocumentId = ReadableDoc.ToString("D"),
        DocumentName = name,
        Content = "Termination requires thirty days written notice.",
        ChunkIndex = 0,
        ChunkCount = 1,
        Score = score,
        SemanticScore = semanticScore,
    };

    private static ChatInvocationContext Chat(string? userId = CallerOid) => new()
    {
        ChatSessionId = Guid.NewGuid(),
        TenantId = "tenant-1",
        UserId = userId,
        ToolArgumentsJson = "{\"query\":\"termination notice\"}",
    };

    private DocumentSearchHandler Handler() => new(_rag.Object, _trim, _accessor, CreateLogger<DocumentSearchHandler>());

    private AnalysisTool ToolFor(string method) =>
        BuildAnalysisTool(nameof(DocumentSearchHandler), $"{{\"method\":\"{method}\"}}");

    /// <summary>The widget's Data as the client receives it: serialized JSON.</summary>
    private static JsonElement WidgetData(ToolResult result)
    {
        result.Metadata.Should().NotBeNull().And.ContainKey(ToolResultMetadataKeys.Widget);
        var widget = (ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!;
        widget.PaneType.Should().Be("output_pane");
        widget.WidgetType.Should().Be("SearchResults");
        return JsonSerializer.SerializeToElement(widget.Data);
    }

    private static bool HasWidget(ToolResult result) =>
        result.Metadata?.ContainsKey(ToolResultMetadataKeys.Widget) == true;

    // ── a) SearchDocuments ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_WidgetItemsCarryIdTitleAndAZeroToOneScore()
    {
        IndexReturns(Chunk("chunk-1", "Engagement letter.docx", score: 2.83, semanticScore: 3.0));

        var result = await Handler().ExecuteChatAsync(Chat(), ToolFor(DocumentSearchHandler.MethodSearchDocuments), CancellationToken.None);

        var item = WidgetData(result).GetProperty("results").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("id").GetString().Should().Be("chunk-1");
        item.GetProperty("title").GetString().Should().Be("Engagement letter.docx");
        item.GetProperty("score").GetDouble().Should().Be(0.75);
        item.GetProperty("chunkId").GetString().Should().Be("chunk-1", because: "existing widget fields stay");
        item.GetProperty("documentName").GetString().Should().Be("Engagement letter.docx");
        item.GetProperty("citationMarker").GetString().Should().Be("[1]");

        var text = result.Data!.Value.GetProperty("content").GetString();
        text.Should().Contain("Relevance: 75").And.NotContain("283", because: "the model is not told a reranker score is a percentage");
    }

    // ── a2) Knowledge retrieval: the same reranker score reached the model as "283%" ─────────────

    [Fact]
    public async Task KnowledgeRetrievalExecuteChatAsync_SearchKnowledgeBase_TellsTheModelAZeroToHundredPercentRelevance()
    {
        IndexReturns(Chunk("chunk-1", "Engagement letter.docx", score: 2.83, semanticScore: 3.0));
        var handler = new KnowledgeRetrievalHandler(_rag.Object, _trim, CreateLogger<KnowledgeRetrievalHandler>());
        var tool = BuildAnalysisTool(
            nameof(KnowledgeRetrievalHandler), $"{{\"method\":\"{KnowledgeRetrievalHandler.MethodSearchKnowledgeBase}\"}}");

        var result = await handler.ExecuteChatAsync(Chat(), tool, CancellationToken.None);

        var text = JsonSerializer.Serialize(result.Data);
        text.Should().Contain("Relevance: 75").And.NotContain("Relevance: 283");
    }

    // ── b) SearchDiscovery ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Consolidation-r1 task 050: discovery answers through the shared as-caller document search, whose rows are documents with a
    /// score the search service already normalised to [0, 1]. The card still carries a key, a title and a 0-1 score.
    /// </summary>
    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_WidgetItemsCarryIdTitleAndAZeroToOneScore()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\"}"), ToolFor(DocumentSearchHandler.MethodSearchDiscovery), CancellationToken.None);

        var data = WidgetData(result);
        data.GetProperty("isDiscovery").GetBoolean().Should().BeTrue();
        var items = data.GetProperty("results").EnumerateArray().ToArray();
        items.Should().HaveCount(5);
        items[0].GetProperty("id").GetString().Should().Be(DocumentSearchParityTests.D1.ToString("D"));
        items[0].GetProperty("documentId").GetString().Should().Be(DocumentSearchParityTests.D1.ToString("D"));
        items.Should().OnlyContain(i => !string.IsNullOrEmpty(i.GetProperty("title").GetString()));
        items.Should().OnlyContain(i => i.GetProperty("score").GetDouble() >= 0 && i.GetProperty("score").GetDouble() <= 1);
        items[0].GetProperty("citationMarker").GetString().Should().Be("[1]");
    }

    // ── c) the access check failed ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(DocumentSearchHandler.MethodSearchDocuments, false)]
    public async Task ExecuteChatAsync_WhenTheAccessCheckFailed_AttachesAnEmptyWidgetWithTheUnavailableWarning(
        string method, bool isDiscovery)
    {
        IndexReturns(Chunk("chunk-1", "Engagement letter.docx", score: 0.9, semanticScore: 3.0));
        _userClient.FailWithStatus = 429;

        var result = await Handler().ExecuteChatAsync(Chat(), ToolFor(method), CancellationToken.None);

        var data = WidgetData(result);
        data.GetProperty("query").GetString().Should().Be("termination notice");
        data.GetProperty("results").GetArrayLength().Should().Be(0);
        data.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().Equal("ACCESS_CHECK_UNAVAILABLE");
        data.TryGetProperty("isDiscovery", out _).Should().Be(isDiscovery);
        result.Metadata.Should().NotContainKey(ToolResultMetadataKeys.Citations);
        result.Data!.Value.GetProperty("message").GetString().Should().Contain("withheld");
        result.Data!.Value.GetProperty("resultCount").GetInt32().Should().Be(0);
    }

    /// <summary>Task 050: the shared method withholds the page when the document check fails; discovery shows the same notice.</summary>
    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_WhenTheAccessCheckFailed_AttachesAnEmptyWidgetWithTheUnavailableWarning()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.DocumentCheckFails);

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\"}"), ToolFor(DocumentSearchHandler.MethodSearchDiscovery), CancellationToken.None);

        var data = WidgetData(result);
        data.GetProperty("query").GetString().Should().Be("indemnity cap");
        data.GetProperty("results").GetArrayLength().Should().Be(0);
        data.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().Equal("ACCESS_CHECK_UNAVAILABLE");
        data.GetProperty("isDiscovery").GetBoolean().Should().BeTrue();
        result.Metadata.Should().NotContainKey(ToolResultMetadataKeys.Citations);
        result.Data!.Value.GetProperty("message").GetString().Should().Contain("withheld");
        result.Data!.Value.GetProperty("resultCount").GetInt32().Should().Be(0);
    }

    // ── d), e) negative controls ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteChatAsync_WithNoVerifiedCaller_AttachesNoWidget()
    {
        IndexReturns(Chunk("chunk-1", "Engagement letter.docx", score: 0.9, semanticScore: 3.0));

        var result = await Handler().ExecuteChatAsync(Chat(userId: null), ToolFor(DocumentSearchHandler.MethodSearchDocuments), CancellationToken.None);

        HasWidget(result).Should().BeFalse();
        result.Data!.Value.GetProperty("message").GetString().Should().Contain("no signed-in user");
    }

    [Fact]
    public async Task ExecuteAsync_PlaybookPathWhenTheAccessCheckFailed_AttachesNoWidget()
    {
        IndexReturns(Chunk("chunk-1", "Engagement letter.docx", score: 0.9, semanticScore: 3.0));
        _userClient.FailWithStatus = 429;
        var context = new ToolExecutionContext
        {
            AnalysisId = Guid.NewGuid(),
            TenantId = "tenant-1",
            Document = new DocumentContext { DocumentId = Guid.NewGuid(), Name = "x", ExtractedText = "x" },
            CallerObjectId = CallerOid,
        };
        var tool = BuildAnalysisTool(nameof(DocumentSearchHandler), "{\"method\":\"SearchDocuments\",\"query\":\"termination notice\"}");

        var result = await Handler().ExecuteAsync(context, tool, CancellationToken.None);

        HasWidget(result).Should().BeFalse();
        result.Data!.Value.GetProperty("message").GetString().Should().Contain("withheld");
    }
}
