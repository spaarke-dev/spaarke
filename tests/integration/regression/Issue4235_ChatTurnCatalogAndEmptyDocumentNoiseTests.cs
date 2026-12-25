// Regression test for GitHub #4234 / #4235 (spaarke-ai-platform-consolidation-r1 task 055).
//
// Two sources of per-turn warning/exception noise in every chat turn:
//   1. AgentToolCatalogProjector wrapped a Chat/Both catalog row whose handler is Playbook-only; the
//      ToolHandlerToAIFunctionAdapter ctor threw InvalidOperationException, caught and logged WITH the
//      exception on every turn. A data drift is now skipped with one exception-free warning.
//   2. A turn with no document passes an empty document id; DocumentContextService and the playbook branch
//      of PlaybookChatContextProvider still called IDocumentDataverseService.GetDocumentAsync, which threw
//      FormatException (Guid.Parse) and logged it as a warning. An empty id now skips the lookup.

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public class Issue4235_ChatTurnCatalogAndEmptyDocumentNoiseTests
{
    private const string ValidJsonSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": { "text": { "type": "string" } },
          "required": ["text"]
        }
        """;

    private static readonly Guid TestPlaybookId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TestActionId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // ── AgentToolCatalogProjector ─────────────────────────────────────────────────

    [Fact]
    public async Task ResolveToolsAsync_BothRowWithPlaybookOnlyHandler_IsSkippedWithoutAnyLoggedException()
    {
        var driftedRow = Row("drifted_both_tool", nameof(PlaybookOnlyHandler), ToolAvailabilityContext.Both);
        var goodRow = Row("good_chat_tool", nameof(ChatCapableHandler), ToolAvailabilityContext.Both);
        var logger = new RecordingLogger();

        var tools = await ResolveAsync(logger, [driftedRow, goodRow]);

        tools.Select(t => t.Name).Should().Equal(new[] { "good_chat_tool" },
            "a Chat/Both row whose handler is Playbook-only must not be projected, but a chat-capable " +
            "row in the same list still is");
        logger.Entries.Where(e => e.Exception is not null).Should().BeEmpty(
            "the drifted row is skipped by a guard, not by catching the adapter's InvalidOperationException " +
            "(no exception telemetry per chat turn)");
        logger.Entries.Should().NotContain(e => e.Exception is InvalidOperationException);
        logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("drifted_both_tool"))
            .Should().Be(1, "exactly one warning names the skipped row");
    }

    [Fact]
    public async Task ResolveToolsAsync_ChatOnlyRowWithPlaybookOnlyHandler_IsSkippedWithoutAnyLoggedException()
    {
        var driftedRow = Row("drifted_chat_tool", nameof(PlaybookOnlyHandler), ToolAvailabilityContext.Chat);
        var logger = new RecordingLogger();

        var tools = await ResolveAsync(logger, [driftedRow]);

        tools.Should().BeEmpty();
        logger.Entries.Where(e => e.Exception is not null).Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveToolsAsync_ChatCapableHandler_IsProjectedWithNoWarnings()
    {
        var goodRow = Row("good_chat_tool", nameof(ChatCapableHandler), ToolAvailabilityContext.Chat);
        var logger = new RecordingLogger();

        var tools = await ResolveAsync(logger, [goodRow]);

        tools.Should().ContainSingle().Which.Name.Should().Be("good_chat_tool");
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    // ── DocumentContextService ────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task InjectDocumentContextAsync_EmptyDocumentId_ReturnsEmptyAndNeverCallsDataverse(string documentId)
    {
        var docService = new Mock<IDocumentDataverseService>();
        var sut = CreateDocumentContextService(docService);

        var result = await sut.InjectDocumentContextAsync(documentId, httpContext: null);

        result.Should().NotBeNull();
        result.Should().Be(DocumentContextResult.Empty(documentId), "a turn with no document has no document context");
        docService.Verify(
            d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "an empty id is a normal state; looking it up throws FormatException (Guid.Parse) on every such turn");
    }

    [Fact]
    public async Task InjectDocumentContextAsync_GuidDocumentId_StillCallsDataverseOnce()
    {
        var docService = new Mock<IDocumentDataverseService>();
        var sut = CreateDocumentContextService(docService);
        var documentId = Guid.NewGuid().ToString();

        await sut.InjectDocumentContextAsync(documentId, httpContext: null);

        docService.Verify(
            d => d.GetDocumentAsync(documentId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ── PlaybookChatContextProvider (playbook branch) ─────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetContextAsync_PlaybookBranchWithEmptyDocumentId_SkipsLookupAndStillReturnsContext(string documentId)
    {
        var dataverse = new Mock<IDataverseService>();
        var sut = CreateProvider(dataverse);

        var context = await sut.GetContextAsync(documentId, "tenant-abc", TestPlaybookId);

        context.Should().NotBeNull();
        context.SystemPrompt.Should().NotBeNullOrEmpty("the playbook action's system prompt still builds the context");
        dataverse.Verify(
            d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the playbook branch must skip the document lookup for an empty id, as the generic branch does");
    }

    [Fact]
    public async Task GetContextAsync_PlaybookBranchWithGuidDocumentId_StillLooksUpTheDocumentOnce()
    {
        var dataverse = new Mock<IDataverseService>();
        var sut = CreateProvider(dataverse);
        var documentId = Guid.NewGuid().ToString();

        var context = await sut.GetContextAsync(documentId, "tenant-abc", TestPlaybookId);

        context.Should().NotBeNull();
        dataverse.Verify(
            d => d.GetDocumentAsync(documentId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private static AnalysisTool Row(string name, string handlerClass, ToolAvailabilityContext availability) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Description = "Issue 4235 fixture row.",
        HandlerClass = handlerClass,
        AvailableInContexts = availability,
        JsonSchema = ValidJsonSchema,
        OwnerType = ScopeOwnerType.System
    };

    private static async Task<IReadOnlyList<Microsoft.Extensions.AI.AIFunction>> ResolveAsync(
        ILogger logger, IReadOnlyList<AnalysisTool> rows)
    {
        var registry = new Mock<IToolHandlerRegistry>();
        registry.Setup(r => r.GetHandler(nameof(ChatCapableHandler))).Returns(new ChatCapableHandler());
        registry.Setup(r => r.GetHandler(nameof(PlaybookOnlyHandler))).Returns(new PlaybookOnlyHandler());

        var services = new ServiceCollection()
            .AddSingleton<AnalysisToolService>(new StubAnalysisToolService(rows))
            .AddSingleton(registry.Object)
            .BuildServiceProvider();

        var projector = new AgentToolCatalogProjector(logger);
        return await projector.ResolveToolsAsync(
            services,
            tenantId: "tenant-4235",
            sessionId: Guid.NewGuid().ToString(),
            knowledgeScope: null,
            capabilities: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            playbookId: Guid.Empty,
            documentId: string.Empty,
            analysisId: null,
            httpContext: null,
            sseWriter: null,
            citationContext: null);
    }

    private static DocumentContextService CreateDocumentContextService(Mock<IDocumentDataverseService> docService)
        => new(
            docService.Object,
            new Mock<ISpeFileOperations>().Object,
            new Mock<ITextExtractor>().Object,
            new Mock<IOpenAiClient>().Object,
            NullLogger.Instance,
            TestRecordContainerResolver.ForBusinessUnitContainers(c => c.StartsWith("drive-", StringComparison.Ordinal)));

    private static PlaybookChatContextProvider CreateProvider(Mock<IDataverseService> dataverse)
    {
        var playbooks = new Mock<IPlaybookService>();
        playbooks
            .Setup(p => p.GetPlaybookAsync(TestPlaybookId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlaybookResponse
            {
                Id = TestPlaybookId,
                Name = "Test Playbook",
                ActionIds = [TestActionId],
                SkillIds = [],
                KnowledgeIds = [],
                ToolIds = []
            });

        var scopes = new Mock<IScopeResolverService>();
        scopes
            .Setup(s => s.GetActionAsync(TestActionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction
            {
                Id = TestActionId,
                Name = "Test Action",
                SystemPrompt = "You are a legal assistant."
            });
        scopes
            .Setup(s => s.ResolvePlaybookScopesAsync(TestPlaybookId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedScopes([], [], []));

        return new PlaybookChatContextProvider(
            scopes.Object,
            playbooks.Object,
            dataverse.Object, // IDataverseService inherits IDocumentDataverseService
            NullLogger<PlaybookChatContextProvider>.Instance,
            new Mock<IMemoryItemStore>().Object);
    }

    /// <summary>Captures every log entry with its exception, so a test can assert none was logged.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CombineDocumentIds_EmptyPrimaryWithPinnedDocuments_LeavesThePrimaryOut(string primary)
    {
        // Multi-document mode: a session with pinned documents but no primary document. The empty
        // primary must not reach DocumentContextService (Guid.Parse would throw on every turn) nor
        // take a share of the token budget.
        var ids = SprkChatAgentFactory.CombineDocumentIds(primary, new[] { "pinned-1", " ", "pinned-2" });

        ids.Should().Equal("pinned-1", "pinned-2");
    }

    [Fact]
    public void CombineDocumentIds_PrimaryPresent_ComesFirst()
    {
        var primary = Guid.NewGuid().ToString();

        var ids = SprkChatAgentFactory.CombineDocumentIds(primary, new[] { "pinned-1" });

        ids.Should().Equal(primary, "pinned-1");
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
    }

    /// <summary>Stubs the Dataverse catalog read at the module boundary — no HTTP is issued.</summary>
    private sealed class StubAnalysisToolService : AnalysisToolService
    {
        private readonly IReadOnlyList<AnalysisTool> _rows;

        public StubAnalysisToolService(IReadOnlyList<AnalysisTool> rows)
            : base(
                new HttpClient(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dataverse:ServiceUrl"] = "https://stub.crm.dynamics.com",
                }).Build(),
                new Mock<Azure.Core.TokenCredential>().Object,
                NullLogger<AnalysisToolService>.Instance)
        {
            _rows = rows;
        }

        public override Task<ScopeListResult<AnalysisTool>> ListToolsAsync(
            ScopeListOptions options, CancellationToken cancellationToken)
            => Task.FromResult(new ScopeListResult<AnalysisTool>
            {
                Items = _rows.ToArray(),
                TotalCount = _rows.Count,
                Page = 1,
                PageSize = Math.Max(1, _rows.Count)
            });
    }

    private sealed class ChatCapableHandler : IToolHandler
    {
        public string HandlerId => nameof(ChatCapableHandler);

        public ToolHandlerMetadata Metadata { get; } = new(
            Name: nameof(ChatCapableHandler),
            Description: "Test double - opts into chat invocation.",
            Version: "1.0.0",
            SupportedInputTypes: new[] { "text/plain" },
            Parameters: Array.Empty<ToolParameterDefinition>());

        public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

        public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Both;

        public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
            ToolValidationResult.Success();

        public Task<ToolResult> ExecuteAsync(
            ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
            Task.FromResult(ToolResult.Ok(HandlerId, tool.Id, tool.Name, new { ok = true }));

        public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool) =>
            ToolValidationResult.Success();

        public Task<ToolResult> ExecuteChatAsync(
            ChatInvocationContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
            Task.FromResult(ToolResult.Ok(HandlerId, tool.Id, tool.Name, new { ok = true }));
    }

    private sealed class PlaybookOnlyHandler : IToolHandler
    {
        public string HandlerId => nameof(PlaybookOnlyHandler);

        public ToolHandlerMetadata Metadata { get; } = new(
            Name: nameof(PlaybookOnlyHandler),
            Description: "Test double - playbook-only, declines chat exposure.",
            Version: "1.0.0",
            SupportedInputTypes: new[] { "text/plain" },
            Parameters: Array.Empty<ToolParameterDefinition>());

        public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

        // Intentionally inherits the default Playbook-only InvocationContextKind.

        public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
            ToolValidationResult.Success();

        public Task<ToolResult> ExecuteAsync(
            ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
            Task.FromResult(ToolResult.Ok(HandlerId, tool.Id, tool.Name, new { ok = true }));
    }
}
