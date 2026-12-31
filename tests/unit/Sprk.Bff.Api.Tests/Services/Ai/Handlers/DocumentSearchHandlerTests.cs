using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.Seam.Ai.Convergence;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Ai.Sessions.ModelFileNameTests;

namespace Sprk.Bff.Api.Tests.Services.Ai.Handlers;

/// <summary>
/// Unit tests for <see cref="DocumentSearchHandler"/> (R6 Wave 8 — replaces the legacy
/// hardcoded <c>DocumentSearch chat-tools</c> class previously registered on
/// <see cref="Chat.SprkChatAgentFactory"/>).
/// </summary>
/// <remarks>
/// Covers: 4-point contract; 2-method dispatch via sprk_configuration.method discriminator
/// (SearchDocuments / SearchDiscovery); chat + playbook execution paths; Wave 7b metadata
/// plumbing (citations + widget envelopes for both methods); ChatKnowledgeScope filter
/// (RagKnowledgeSourceIds for SearchDocuments; host scope for SearchDiscovery, which since consolidation-r1 task 050
/// answers through SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync over the shared
/// <see cref="DocumentSearchWorld"/>: real AuthorizationService, real trim, simulated index and Dataverse wire);
/// ADR-015 telemetry hygiene (no query content at Information level; query content allowed
/// at Debug level only — sentinel scan still enforces no excerpt content anywhere);
/// tenantId enforcement (ADR-014); IRagService failure → ToolResult.Error; cancellation;
/// chat-context dispatch via the ToolHandlerToAIFunctionAdapter.
/// </remarks>
public sealed class DocumentSearchHandlerTests : TypedToolHandlerTestFixture
{
    private const string ValidJsonSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "query": { "type": "string" },
            "topK": { "type": "integer" }
          },
          "required": ["query"]
        }
        """;

    private static readonly Assembly BffAssembly = typeof(IToolHandler).Assembly;

    private readonly Mock<IRagService> _ragServiceMock = new();

    private DocumentSearchHandler CreateHandler() => new(
        _ragServiceMock.Object,
        PermitAllRetrievalAccessTrim.Instance,
        new HttpContextAccessor(),
        CreateLogger<DocumentSearchHandler>());

    private const string Filed = "indemnity cap";

    private static AnalysisTool BuildDocumentSearchTool(string method) =>
        BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: $"{{\"method\":\"{method}\"}}",
            toolType: ToolType.Custom);

    private static RagSearchResponse BuildRagResponse(params (string id, string docName, string content)[] hits)
    {
        return new RagSearchResponse
        {
            Query = "fixture",
            Results = hits.Select(h => new RagSearchResult
            {
                Id = h.id,
                DocumentName = h.docName,
                Content = h.content,
                ChunkIndex = 0,
                ChunkCount = 1,
                Score = 0.9
            }).ToList(),
            TotalCount = hits.Length,
            SearchDurationMs = 10,
            EmbeddingDurationMs = 5
        };
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // 4-point contract tests
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void HandlerType_IsRegisteredInDi()
    {
        var services = BuildToolFrameworkServiceCollection();

        var registeredImplementations = services
            .Where(d => d.ServiceType == typeof(IToolHandler) && d.ImplementationType is not null)
            .Select(d => d.ImplementationType!)
            .ToList();

        registeredImplementations.Should().Contain(
            typeof(DocumentSearchHandler),
            because: "the handler must be auto-discovered via assembly scan (R6 Pillar 2: no manual DI lines)");
    }

    [Fact]
    public void Handler_IsDiscoverableByHandlerClassName()
    {
        var handler = CreateHandler();

        handler.HandlerId.Should().Be(
            nameof(DocumentSearchHandler),
            because: "R6 Pillar 2 binding: HandlerId == nameof(handler class) so sprk_handlerclass routes to this handler at runtime");
    }

    [Fact]
    public void Metadata_IsValid()
    {
        var handler = CreateHandler();
        var metadata = handler.Metadata;

        metadata.Should().NotBeNull();
        metadata.Name.Should().NotBeNullOrWhiteSpace();
        metadata.Description.Should().NotBeNullOrWhiteSpace();
        metadata.Version.Should().MatchRegex(@"^\d+\.\d+\.\d+$");
    }

    [Fact]
    public void SupportedToolTypes_IsNonEmpty()
    {
        var handler = CreateHandler();

        handler.SupportedToolTypes.Should().NotBeNullOrEmpty();
        handler.SupportedToolTypes.Should().Contain(ToolType.Custom);
    }

    [Fact]
    public void SupportedInvocationContexts_IsBoth()
    {
        var handler = CreateHandler();

        handler.SupportedInvocationContexts.Should().Be(
            InvocationContextKind.Both,
            because: "R6 Wave 8 FR-12: DocumentSearchHandler must be invocable from both playbook and chat function calling");
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // Validate (playbook) — tenantId enforcement
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Validate_Succeeds_WithValidContext()
    {
        var handler = CreateHandler();
        var ctx = BuildToolExecutionContext();
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = handler.Validate(ctx, tool);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_Fails_WhenTenantIdIsMissing()
    {
        var handler = CreateHandler();
        var ctx = BuildToolExecutionContext(tenantId: "");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = handler.Validate(ctx, tool);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("TenantId", StringComparison.OrdinalIgnoreCase));
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ValidateChat — argument shape per method
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void ValidateChat_Succeeds_WithQuery_SearchDocuments()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"contracts\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = handler.ValidateChat(ctx, tool);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateChat_Succeeds_WithQuery_SearchDiscovery()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"acquisitions\"}");
        var tool = BuildDocumentSearchTool("SearchDiscovery");

        var result = handler.ValidateChat(ctx, tool);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateChat_Fails_WhenQueryMissing()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = handler.ValidateChat(ctx, tool);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("query", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidateChat_Fails_WhenTenantIdMissing()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(
            toolArgumentsJson: "{\"query\":\"x\"}",
            tenantId: "");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = handler.ValidateChat(ctx, tool);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("TenantId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidateChat_Fails_WhenMethodUnsupported()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"x\"}");
        var tool = BuildDocumentSearchTool("DropTheIndex");

        var result = handler.ValidateChat(ctx, tool);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("method", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidateChat_Fails_WhenJsonMalformed()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{not json");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = handler.ValidateChat(ctx, tool);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("malformed", StringComparison.OrdinalIgnoreCase));
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ExecuteChatAsync — SearchDocuments: citations + widget
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_ReturnsCitationsAndWidget()
    {
        var response = BuildRagResponse(
            ("c-1", "Policy.pdf", "First excerpt."),
            ("c-2", "Policy.pdf", "Second excerpt."));

        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"compliance\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Metadata.Should().NotBeNull();
        result.Metadata!.Should().ContainKey(ToolResultMetadataKeys.Citations);
        result.Metadata!.Should().ContainKey(ToolResultMetadataKeys.Widget);

        var citations = result.Metadata![ToolResultMetadataKeys.Citations] as IReadOnlyList<ToolResultCitation>
                        ?? (result.Metadata![ToolResultMetadataKeys.Citations] as IEnumerable<ToolResultCitation>)?.ToList();
        citations.Should().NotBeNull();
        citations!.Should().HaveCount(2);
        citations![0].ChunkId.Should().Be("c-1");
        citations![0].SourceName.Should().Be("Policy.pdf");

        var widget = result.Metadata![ToolResultMetadataKeys.Widget] as ToolResultWidget;
        widget.Should().NotBeNull();
        widget!.PaneType.Should().Be("output_pane");
        widget.WidgetType.Should().Be("SearchResults");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_ForwardsKnowledgeScopeIds_ToRagOptions()
    {
        var scopeIds = new[] { "ks-1", "ks-2" };
        RagSearchOptions? capturedOptions = null;

        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .Callback<string, RagSearchOptions, CancellationToken>((_, opts, _) => capturedOptions = opts)
            .ReturnsAsync(BuildRagResponse(("c1", "D.pdf", "x")));

        var handler = CreateHandler();
        var baseCtx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"x\"}");
        var ctx = baseCtx with
        {
            KnowledgeScope = new ChatKnowledgeScope(
                RagKnowledgeSourceIds: scopeIds,
                InlineContent: null,
                SkillInstructions: null,
                ActiveDocumentId: null)
        };
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        capturedOptions.Should().NotBeNull();
        capturedOptions!.KnowledgeSourceIds.Should().BeEquivalentTo(scopeIds,
            because: "R6 Wave 8: ChatInvocationContext.KnowledgeScope.RagKnowledgeSourceIds must filter SearchDocuments");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_NoKnowledgeScope_DoesNotSetIds()
    {
        RagSearchOptions? capturedOptions = null;
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .Callback<string, RagSearchOptions, CancellationToken>((_, opts, _) => capturedOptions = opts)
            .ReturnsAsync(BuildRagResponse(("c1", "D.pdf", "x")));

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"x\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        capturedOptions!.KnowledgeSourceIds.Should().BeNull(
            because: "standalone chat (no playbook) must search tenant-wide");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_ReturnsEmptySummary_WhenNoResults()
    {
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse());

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"nothing\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>();
        payload!.ResultCount.Should().Be(0);
        payload.Message.Should().Contain("No relevant documents");
    }

    // A search that finds nothing must still reach the Console's Search Results tab (as an empty list), or the tab keeps the
    // previous search's hits and never shows its empty state.
    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_NoResults_EmitsTheSearchResultsWidgetWithZeroRows()
    {
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse());

        var result = await CreateHandler().ExecuteChatAsync(
            BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"nothing\"}"),
            BuildDocumentSearchTool("SearchDocuments"), CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Metadata.Should().ContainKey(ToolResultMetadataKeys.Widget);
        var widget = (ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!;
        widget.PaneType.Should().Be("output_pane");
        widget.WidgetType.Should().Be("SearchResults");
        var data = JsonSerializer.SerializeToElement(widget.Data);
        data.GetProperty("query").GetString().Should().Be("nothing");
        data.GetProperty("results").GetArrayLength().Should().Be(0);
        data.TryGetProperty("isDiscovery", out _).Should().BeFalse("SearchDocuments never sets isDiscovery");

        // The model-facing content is unchanged.
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!;
        payload.ResultCount.Should().Be(0);
        payload.Message.Should().Be("No relevant documents found for the given query.");
        result.Summary.Should().Be("No relevant documents found.");
    }

    [Fact]
    public async Task ExecuteAsync_PlaybookContext_SearchDocuments_NoResults_EmitsNoWidget()
    {
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse());

        var tool = BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: JsonSerializer.Serialize(new { method = "SearchDocuments", query = "nothing" }));

        var result = await CreateHandler().ExecuteAsync(BuildToolExecutionContext(), tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        (result.Metadata?.ContainsKey(ToolResultMetadataKeys.Widget) ?? false).Should().BeFalse(
            "a playbook run has no SSE channel, so no widget is emitted even when nothing is found");
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ExecuteChatAsync — SearchDiscovery (task 050: the shared as-caller document search)
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_ReturnsDocumentCitationsAndWidget()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        var result = await world.Handler(CreateLogger<DocumentSearchHandler>())
            .ExecuteChatAsync(world.Chat("{\"query\":\"indemnity cap\"}"), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeTrue();
        var expected = new[] { DocumentSearchParityTests.D1, DocumentSearchParityTests.D3, DocumentSearchParityTests.D2, DocumentSearchParityTests.D4, DocumentSearchParityTests.D6 }
            .Select(d => d.ToString("D")).ToArray();

        var citations = (ToolResultCitation[])result.Metadata![ToolResultMetadataKeys.Citations]!;
        citations.Select(c => c.ChunkId).Should().Equal(expected, because: "a discovery hit is a document, so the citation key is its id");
        citations.Should().OnlyContain(c => !c.Excerpt!.Contains('<'), "highlight markup is removed");

        var widget = (ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!;
        widget.PaneType.Should().Be("output_pane");
        widget.WidgetType.Should().Be("SearchResults");
        var data = JsonSerializer.SerializeToElement(widget.Data);
        data.GetProperty("isDiscovery").GetBoolean().Should().BeTrue();
        var items = data.GetProperty("results").EnumerateArray().ToArray();
        items.Select(i => i.GetProperty("id").GetString()).Should().Equal(expected);
        items.Should().OnlyContain(i => i.GetProperty("score").GetDouble() >= 0 && i.GetProperty("score").GetDouble() <= 1);
        items.Should().OnlyContain(i => !string.IsNullOrEmpty(i.GetProperty("title").GetString()));
        JsonSerializer.Serialize(result.Metadata).Should().NotContain("drive-").And.NotContain("item-", "SPE pointers are stripped by the shared method");

        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!;
        payload.Method.Should().Be("SearchDiscovery");
        payload.ResultCount.Should().Be(5);
        payload.TotalCount.Should().Be(5, "no index total is exposed (#1533)");
        payload.Content.Should().Contain("Document ID: " + expected[0]).And.Contain("[5]");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_MatterHost_IsScopeEntity_WithTheCanonicalId()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        var host = "{" + DocumentSearchParityTests.MatterA.ToString().ToUpperInvariant() + "}";
        // scope=entity passes the index total through (less the rows the trim removed); here it counts 7 matches beyond the page.
        world.IndexTotalExtra = 7;

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\"}", "sprk_matter", host), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        var sent = world.NewRequests.Should().ContainSingle().Subject;
        sent.Scope.Should().Be(SearchScope.Entity);
        sent.EntityType.Should().Be("matter");
        sent.EntityId.Should().Be(DocumentSearchParityTests.MatterA.ToString("D"));
        sent.Options!.Limit.Should().Be(10, because: "the default discovery topK is 10");
        world.Access.Calls.Should().Contain(c => c.Id == DocumentSearchParityTests.MatterA, "the host's Read is checked as the caller");

        // #1533: the index total counts documents beyond the page, secure ones included; only the rows shown are counted.
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!;
        var shown = new[] { DocumentSearchParityTests.D1, DocumentSearchParityTests.D2, DocumentSearchParityTests.D6 };
        ((ToolResultCitation[])result.Metadata![ToolResultMetadataKeys.Citations]!).Select(c => c.ChunkId)
            .Should().Equal(shown.Select(d => d.ToString("D")));
        payload.ResultCount.Should().Be(shown.Length);
        payload.TotalCount.Should().Be(shown.Length, "the index total (here 7 more) is never exposed (#1533)");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_document")]
    [InlineData("sprk_analysisoutput")]
    public async Task ExecuteChatAsync_SearchDiscovery_NoOrUnboundHost_IsScopeAll(string? hostType)
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\"}", hostType, hostType is null ? null : Guid.NewGuid().ToString()),
            BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeTrue();
        var sent = world.NewRequests.Should().ContainSingle().Subject;
        sent.Scope.Should().Be(SearchScope.All);
        sent.EntityType.Should().BeNull();
        sent.EntityId.Should().BeNull();
        sent.Options!.Limit.Should().Be(30, because: "scope=all reads the shared method's 3x candidate pool for a page of 10");
    }

    [Theory]
    [InlineData(50, 20)]
    [InlineData(0, 1)]
    [InlineData(3, 3)]
    public async Task ExecuteChatAsync_SearchDiscovery_TopK_IsClampedToOneToTwenty(int topK, int expectedLimit)
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        await world.Handler().ExecuteChatAsync(
            world.Chat($"{{\"query\":\"indemnity cap\",\"topK\":{topK}}}", "sprk_matter", DocumentSearchParityTests.MatterA.ToString()),
            BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        world.NewRequests.Single().Options!.Limit.Should().Be(expectedLimit);
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_HostTheCallerCannotRead_ReturnsTheDenialReason()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalPartial);

        var result = await world.Handler(CreateLogger<DocumentSearchHandler>()).ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\"}", "sprk_matter", DocumentSearchParityTests.MatterB.ToString()),
            BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(SearchErrorCodes.EntityAccessDenied);
        result.ErrorMessage.Should().Be("You do not have access to this record.");
        result.Metadata.Should().BeNull("a refusal carries no citation and no widget");
        world.NewRequests.Should().BeEmpty("nothing is searched for a host the caller cannot read");
        AssertTelemetryRespectsAdr015("indemnity cap");
    }

    [Theory]
    [InlineData(1001)]
    [InlineData(5000)]
    public async Task ExecuteChatAsync_SearchDiscovery_OverLongQuery_IsAValidationError_NotASearch(int length)
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat(JsonSerializer.Serialize(new { query = new string('q', length) })), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed);
        result.ErrorMessage.Should().Contain("1000");
        world.NewRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"query\":\"   \"}")]
    [InlineData("{\"query\":\"\"}")]
    [InlineData("{}")]
    public async Task ExecuteChatAsync_SearchDiscovery_EmptyQuery_IsAValidationError_NotASearch(string arguments)
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        var result = await world.Handler().ExecuteChatAsync(world.Chat(arguments), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed);
        world.NewRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_ShortPageWithWithheldRows_SaysTheResultsMayBeIncomplete()
    {
        // No parent readable, a page of 1: the 3-row candidate pool comes back full and every row is withheld → PARTIAL_RESULTS.
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.NoAccess);

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\",\"topK\":1}"), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeTrue();
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!;
        payload.ResultCount.Should().Be(0);
        payload.Message.Should().Contain("may be missing");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_NoResults_EmitsTheDiscoverySearchResultsWidgetWithZeroRows()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        world.ExtraPages["nothing matches"] = [];

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"nothing matches\"}"), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Metadata.Should().ContainKey(ToolResultMetadataKeys.Widget);
        var widget = (ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!;
        widget.PaneType.Should().Be("output_pane");
        widget.WidgetType.Should().Be("SearchResults");
        var data = JsonSerializer.SerializeToElement(widget.Data);
        data.GetProperty("query").GetString().Should().Be("nothing matches");
        data.GetProperty("isDiscovery").GetBoolean().Should().BeTrue();
        data.GetProperty("results").GetArrayLength().Should().Be(0);
        data.TryGetProperty("warnings", out _).Should().BeFalse("nothing was withheld, so there is no warning");

        // The model-facing content is unchanged.
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!;
        payload.ResultCount.Should().Be(0);
        payload.Message.Should().Be("No documents discovered matching the given query.");
        result.Summary.Should().Be("No documents discovered.");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_NoResultsWithWithheldRows_CarriesThePartialResultsWarningInTheWidget()
    {
        // The same short-page case as above: every row withheld → empty list, PARTIAL_RESULTS warning kept on the widget.
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.NoAccess);

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"indemnity cap\",\"topK\":1}"), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        var widget = (ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!;
        var data = JsonSerializer.SerializeToElement(widget.Data);
        data.GetProperty("results").GetArrayLength().Should().Be(0);
        data.GetProperty("isDiscovery").GetBoolean().Should().BeTrue();
        data.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().Contain(SearchWarningCode.PartialResults);
    }

    [Fact]
    public async Task ExecuteAsync_PlaybookContext_SearchDiscovery_NoResults_EmitsNoWidget()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        world.ExtraPages["nothing matches"] = [];
        var tool = BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: JsonSerializer.Serialize(new { method = "SearchDiscovery", query = "nothing matches" }));
        var context = BuildToolExecutionContext() with { CallerObjectId = DocumentSearchWorld.CallerOid };

        var result = await world.Handler().ExecuteAsync(context, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        (result.Metadata?.ContainsKey(ToolResultMetadataKeys.Widget) ?? false).Should().BeFalse(
            "a playbook run has no SSE channel, so no widget is emitted even when nothing is found");
    }

    [Fact]
    public async Task ExecuteAsync_PlaybookContext_SearchDiscovery_RunsAsTheRunPrincipal_NoWidget()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalPartial);
        var tool = BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: JsonSerializer.Serialize(new { method = "SearchDiscovery", query = Filed }));
        var context = BuildToolExecutionContext() with { CallerObjectId = DocumentSearchWorld.CallerOid };

        var result = await world.Handler().ExecuteAsync(context, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        ((ToolResultCitation[])result.Metadata![ToolResultMetadataKeys.Citations]!).Select(c => c.ChunkId)
            .Should().Equal(new[] { DocumentSearchParityTests.D1, DocumentSearchParityTests.D4, DocumentSearchParityTests.D6 }.Select(d => d.ToString("D")));
        result.Metadata.Should().NotContainKey(ToolResultMetadataKeys.Widget);
    }

    [Fact]
    public async Task ExecuteAsync_PlaybookContext_SearchDiscovery_WithNoRunPrincipal_IsWithheld_WithoutASearch()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        var tool = BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: JsonSerializer.Serialize(new { method = "SearchDiscovery", query = Filed }));
        var context = BuildToolExecutionContext() with { CallerObjectId = null };

        var result = await world.Handler().ExecuteAsync(context, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!.Message.Should().Contain("withheld");
        world.NewRequests.Should().BeEmpty();
        world.OldRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_SharedMethodThrows_IsAnInternalError()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        // A query no index page answers: the simulated index throws, as a failing index would.
        var result = await world.Handler().ExecuteChatAsync(
            world.Chat("{\"query\":\"no such page\"}"), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ToolErrorCodes.InternalError);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ADR-014 tenant isolation — tenantId always forwarded to IRagService
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_PassesTenantIdToRagService()
    {
        RagSearchOptions? capturedOptions = null;
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .Callback<string, RagSearchOptions, CancellationToken>((_, opts, _) => capturedOptions = opts)
            .ReturnsAsync(BuildRagResponse(("c", "D.pdf", "x")));

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(
            toolArgumentsJson: "{\"query\":\"x\"}",
            tenantId: "tenant-special-1");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        capturedOptions!.TenantId.Should().Be("tenant-special-1",
            because: "ADR-014: tenant scoping must be enforced on every IRagService call");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_SearchesTheTenantOfTheCallersToken()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);

        await world.Handler().ExecuteChatAsync(world.Chat("{\"query\":\"indemnity cap\"}"), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        world.NewTenants.Should().Equal(DocumentSearchWorld.TenantId);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ExecuteAsync (playbook) — reads args from Configuration; no widget
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteAsync_PlaybookContext_SearchDocuments_FromConfig()
    {
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse(("c1", "D.pdf", "x")));

        var handler = CreateHandler();
        var ctx = BuildToolExecutionContext();
        var tool = BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: JsonSerializer.Serialize(new
            {
                method = "SearchDocuments",
                query = "policy"
            }));

        var result = await handler.ExecuteAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        // Playbook path: citations metadata present, but NO widget (no SSE channel).
        result.Metadata.Should().ContainKey(ToolResultMetadataKeys.Citations);
        result.Metadata!.Should().NotContainKey(ToolResultMetadataKeys.Widget);
    }

    [Fact]
    public async Task ExecuteAsync_PlaybookContext_DefaultsToSearchDocuments_WhenConfigEmpty()
    {
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse(("c1", "D.pdf", "x")));

        var handler = CreateHandler();
        var ctx = BuildToolExecutionContext();
        var tool = BuildAnalysisTool(
            handlerClass: nameof(DocumentSearchHandler),
            configuration: JsonSerializer.Serialize(new { query = "compliance" }));

        var result = await handler.ExecuteAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        var payload = result.GetData<DocumentSearchHandler.DocumentSearchPayload>();
        payload!.Method.Should().Be("SearchDocuments");
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDocuments_NamesTheDocumentInOneForm()
    {
        var response = BuildRagResponse(("c-1", Name, "Excerpt."));
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response with { Results = [response.Results[0] with { KnowledgeSourceName = Name }] });

        var result = await CreateHandler().ExecuteChatAsync(
            BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"rent\"}"),
            BuildDocumentSearchTool("SearchDocuments"), CancellationToken.None);

        result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!.Content
            .Should().Contain($"Source [1]: {Shown} (").And.Contain($"Knowledge Source: {Shown}");
        ((ToolResultCitation[])result.Metadata![ToolResultMetadataKeys.Citations]!)[0].SourceName.Should().Be(Shown);
        var row = JsonSerializer.SerializeToElement(((ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!).Data)
            .GetProperty("results")[0];
        new[] { "title", "documentName", "knowledgeSourceName" }.Select(n => row.GetProperty(n).GetString()).Should().AllBe(Shown);
        ShouldNameTheFileThisWay(AsTheModelGetsIt(result));
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_NamesTheParentRecordOnOneLineWithoutDoubleQuotes()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        world.ParentName = Name;

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat(JsonSerializer.Serialize(new { query = Filed })), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        var content = result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!.Content;
        content.Should().Contain($"Filed under: matter {Shown}");
        ShouldNameTheFileThisWay(content);
    }

    [Fact]
    public async Task ExecuteChatAsync_SearchDiscovery_NamesTheDocumentInOneForm()
    {
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        world.Names[DocumentSearchParityTests.D1] = Name;

        var result = await world.Handler().ExecuteChatAsync(
            world.Chat(JsonSerializer.Serialize(new { query = Filed })), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.GetData<DocumentSearchHandler.DocumentSearchPayload>()!.Content.Should().Contain($"Source [1]: {Shown} (Score:");
        ((ToolResultCitation[])result.Metadata![ToolResultMetadataKeys.Citations]!)[0].SourceName.Should().Be(Shown);
        var row = JsonSerializer.SerializeToElement(((ToolResultWidget)result.Metadata![ToolResultMetadataKeys.Widget]!).Data)
            .GetProperty("results")[0];
        new[] { "title", "documentName" }.Select(n => row.GetProperty(n).GetString()).Should().AllBe(Shown);
        row.GetProperty("documentId").GetString().Should().Be(DocumentSearchParityTests.D1.ToString("D"));
        ShouldNameTheFileThisWay(AsTheModelGetsIt(result));
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // IRagService failures
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteChatAsync_ReturnsError_WhenRagServiceThrows()
    {
        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Search index unavailable"));

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"x\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ToolErrorCodes.InternalError);
    }

    [Fact]
    public async Task ExecuteChatAsync_ReturnsCancelled_WhenTokenCancelled()
    {
        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{\"query\":\"x\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await handler.ExecuteChatAsync(ctx, tool, cts.Token);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ToolErrorCodes.Cancelled);
    }

    [Fact]
    public async Task ExecuteChatAsync_ReturnsValidationError_WhenQueryMissing()
    {
        var handler = CreateHandler();
        // Bypass ValidateChat by going straight to Execute with empty query in JSON
        // (the dispatcher's own validation surfaces the error).
        var ctx = BuildChatInvocationContext(toolArgumentsJson: "{}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed);
        result.ErrorMessage.Should().Contain("query");
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ADR-015 telemetry — query content must NEVER leak above Debug;
    // excerpt content must NEVER appear in logs at any level
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Telemetry_RespectsAdr015_SearchDocuments_DoesNotLogExcerptContent()
    {
        const string secretExcerpt = "EXCERPT-WITH-PRIVILEGED-CONTENT-Trade-Secret-Formula-XJ7K";

        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse(("c1", "Policy.pdf", secretExcerpt)));

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(
            toolArgumentsJson: "{\"query\":\"benign query\"}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        // ADR-015 binding: excerpts must NEVER appear in logs at any level
        AssertTelemetryRespectsAdr015(secretExcerpt);
    }

    [Fact]
    public async Task Telemetry_RespectsAdr015_SearchDiscovery_DoesNotLogQueryOrExcerptOrNames()
    {
        const string secretQuery = "QUERY-CONTAINING-CLIENT-NAME-SmithVJonesCase-DocketX";
        await using var world = DocumentSearchWorld.For(DocumentSearchParityTests.CallerProfile.InternalAll);
        world.ExtraPages[secretQuery] = DocumentSearchParityTests.IndexPages[Filed];

        var result = await world.Handler(CreateLogger<DocumentSearchHandler>()).ExecuteChatAsync(
            world.Chat(JsonSerializer.Serialize(new { query = secretQuery })), BuildDocumentSearchTool("SearchDiscovery"), CancellationToken.None);

        result.Success.Should().BeTrue();
        AssertTelemetryRespectsAdr015(secretQuery);
        AssertTelemetryRespectsAdr015("Synthetic");
        AssertTelemetryRespectsAdr015("Document d05");
    }

    [Fact]
    public async Task Telemetry_RespectsAdr015_QueryTextOnlyAllowedAtDebugLevel()
    {
        // The handler emits queryLen at Debug level (allowed); the query text itself must
        // never appear at any level. This test asserts the structural rule by inspecting the
        // handler source-of-truth via the level distribution of captured messages.
        // (The sentinel-substring scan is the canonical assertion — see the two tests above.)
        const string secretQuery = "QUERY-CONTAINING-CLIENT-NAME-AcmeCorpInc-MatterX2026";

        _ragServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildRagResponse(("c", "D.pdf", "harmless content")));

        var handler = CreateHandler();
        var ctx = BuildChatInvocationContext(
            toolArgumentsJson: $"{{\"query\":\"{secretQuery}\"}}");
        var tool = BuildDocumentSearchTool("SearchDocuments");

        await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        // The secret query text must not appear at Information level. (At Debug level the
        // handler logs only queryLen — never the query itself — so the sentinel must not
        // appear at ANY captured level.)
        var infoMessages = CapturedLogMessages
            .Where(m => m.LogLevel == Microsoft.Extensions.Logging.LogLevel.Information)
            .Select(m => m.FormattedMessage);

        foreach (var msg in infoMessages)
        {
            msg.Should().NotContain(secretQuery,
                "ADR-015: query text must NEVER appear in Information-level telemetry");
        }

        AssertTelemetryRespectsAdr015(secretQuery);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // Chat-context dispatch via the ToolHandlerToAIFunctionAdapter (FR-11 wiring)
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Adapter_WrapsDocumentSearchHandler_ExposesRowMetadataToLLM()
    {
        // Proves the adapter accepts DocumentSearchHandler as a chat-available handler.
        var row = new AnalysisTool
        {
            Id = Guid.NewGuid(),
            Name = "search_documents",
            Description = "Targeted search over the knowledge index.",
            HandlerClass = nameof(DocumentSearchHandler),
            AvailableInContexts = ToolAvailabilityContext.Both,
            Configuration = "{\"method\":\"SearchDocuments\"}",
            JsonSchema = ValidJsonSchema,
            OwnerType = ScopeOwnerType.System
        };
        var handler = CreateHandler();

        Func<ChatInvocationContext> contextFactory = () => new ChatInvocationContext
        {
            ChatSessionId = Guid.NewGuid(),
            TenantId = DefaultTenantId,
            ToolArgumentsJson = "{\"query\":\"compliance\"}"
        };

        // Act + Assert — must not throw
        var adapter = new ToolHandlerToAIFunctionAdapter(
            row, handler, contextFactory, NullLogger.Instance);

        adapter.Name.Should().Be("search_documents");
        adapter.Description.Should().Be("Targeted search over the knowledge index.");
        adapter.JsonSchema.ValueKind.Should().Be(JsonValueKind.Object,
            because: "FR-10: the LLM consumes JsonSchema from the Dataverse row");
    }

    [Fact]
    public void Adapter_WrapsDocumentSearchHandler_DiscoveryRow_AlsoAccepted()
    {
        // Same handler, second row (SearchDiscovery) — proves the multi-method dispatch
        // pattern works at the adapter boundary (mirrors KnowledgeRetrievalHandler shape).
        var row = new AnalysisTool
        {
            Id = Guid.NewGuid(),
            Name = "search_discovery",
            Description = "Broad discovery search.",
            HandlerClass = nameof(DocumentSearchHandler),
            AvailableInContexts = ToolAvailabilityContext.Both,
            Configuration = "{\"method\":\"SearchDiscovery\"}",
            JsonSchema = ValidJsonSchema,
            OwnerType = ScopeOwnerType.System
        };
        var handler = CreateHandler();

        Func<ChatInvocationContext> contextFactory = () => new ChatInvocationContext
        {
            ChatSessionId = Guid.NewGuid(),
            TenantId = DefaultTenantId,
            ToolArgumentsJson = "{\"query\":\"acquisitions\"}"
        };

        var adapter = new ToolHandlerToAIFunctionAdapter(
            row, handler, contextFactory, NullLogger.Instance);

        adapter.Name.Should().Be("search_discovery");
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // DI bootstrap helper (shared with other handler tests)
    // ═════════════════════════════════════════════════════════════════════════════

    private static IServiceCollection BuildToolFrameworkServiceCollection()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddToolFramework(configuration);
        return services;
    }
}
