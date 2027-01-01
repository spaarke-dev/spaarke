using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Chat;

/// <summary>
/// DEF-11 (spaarkeai-compose-r2) — document-session routing for TEXT/agent-path capability
/// dispatch. <see cref="BindingCapabilityTool.InvokeAsync"/> normally dispatches into the CHAT
/// session that hosts the tool-call loop; a <c>compose</c>-disposition capability's ledger output
/// must instead land in the SEPARATE, coordinated Compose "document session" the client registers
/// via <c>ChatSession.ActiveDocument.DocumentSessionId</c> — mirroring the DEF-09 Click-path
/// precedent ("a Compose edit belongs to the document session", two sessions deliberately kept
/// separate). These tests exercise the REAL <see cref="ChatSessionManager"/> + a recording
/// <see cref="SessionDispatchOrchestrator"/> subclass (the same module-boundary pattern used by
/// <c>LoopElicitationTests</c>) — no <c>Mock&lt;HttpMessageHandler&gt;</c>, no DI-registration
/// assertions (ADR-038).
/// </summary>
public class ComposeDocumentSessionRoutingTests
{
    private const string TenantId = "tenant-compose-routing-tests";

    private const string ComposeReviseSchema =
        """{"type":"object","properties":{"revisionIntent":{"type":"string","enum":["align-clauses","flag-risks","improve-clarity","custom"]}},"required":["revisionIntent"]}""";

    private readonly InMemoryTenantCache _cache = new();
    private readonly Sessions _sessionManager;

    public ComposeDocumentSessionRoutingTests()
    {
        _sessionManager = new Sessions(_cache);
    }

    [Fact]
    public async Task InvokeAsync_ComposeDispositionBindingWithRegisteredDocumentSession_DispatchesToDocumentSession()
    {
        var chatSessionId = Guid.NewGuid().ToString("N");
        var documentSessionId = Guid.NewGuid().ToString("N");
        await SeedSessionAsync(documentSessionId, activeDocument: null);
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceComposeDirect,
            SessionFileId: "file-1",
            DocumentSessionId: documentSessionId));

        var dispatcher = new RecordingDispatchOrchestrator();
        var tool = CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose);

        await tool.InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.DispatchCount.Should().Be(1);
        dispatcher.LastRequest!.SessionId.Should().Be(documentSessionId,
            "DEF-11: a compose-disposition capability's ledger write must land in the DOCUMENT " +
            "session (DEF-09 precedent) — the Compose editor materializes redlines/comments by " +
            "reading THAT session, not the chat session that hosted the tool-call loop");
        dispatcher.LastRequest.SessionId.Should().NotBe(chatSessionId,
            "the document session and the chat session are deliberately kept separate (DEF-09) — " +
            "the compose dispatch must NOT land in the chat session when a document session is registered");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvokeAsync_ComposeDispositionBinding_DispatchesToADocumentSessionOfTheSameOwnerOnly(bool sameOwner)
    {
        var (chatSessionId, documentSessionId) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        await SeedSessionAsync(documentSessionId, activeDocument: null, owner: sameOwner ? TestSessionOwner.Oid : Guid.NewGuid().ToString("D"));
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceComposeDirect,
            SessionFileId: "file-1",
            DocumentSessionId: documentSessionId));
        var dispatcher = new RecordingDispatchOrchestrator();

        await CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose)
            .InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.LastRequest!.SessionId.Should().Be(sameOwner ? documentSessionId : chatSessionId);
    }

    /// <summary>
    /// The dispatch reads what is stored on the record of its session; the caller was asked about the chat's record. The same record:
    /// ReopenedSessionContentContractTests.
    /// </summary>
    [Theory]
    [InlineData("sprk_matter", "A", "sprk_matter", "B", false)]
    [InlineData("sprk_matter", "A", "sprk_project", "A", false)]
    [InlineData("sprk_matter", "A", null, null, false)]
    [InlineData(null, null, "sprk_matter", "A", true)] // a document session about no record reads none
    public async Task InvokeAsync_ComposeDispositionBinding_UsesADocumentSessionAboutTheSameRecordOnly(
        string? documentType, string? documentRecord, string? chatType, string? chatRecord, bool dispatched)
    {
        var ids = new Dictionary<string, Guid> { ["A"] = Guid.NewGuid(), ["B"] = Guid.NewGuid() };
        var (chatSessionId, documentSessionId) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        await SeedSessionAsync(documentSessionId, activeDocument: null,
            host: documentType is null ? null : new ChatHostContext(documentType, ids[documentRecord!].ToString("D")));
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
                Source: ActiveDocumentIdentity.SourceComposeDirect, SessionFileId: "file-1", DocumentSessionId: documentSessionId),
            host: chatType is null ? null : new ChatHostContext(chatType, ids[chatRecord!].ToString("B").ToUpperInvariant()));
        var dispatcher = new RecordingDispatchOrchestrator();

        var result = await CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose)
            .InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.LastRequest?.SessionId.Should().Be(documentSessionId);
        dispatcher.DispatchCount.Should().Be(dispatched ? 1 : 0);
        (result!.ToString() == BindingCapabilityTool.DocumentOfAnotherRecord).Should().Be(!dispatched);
    }

    /// <summary>There is a document to ask about and no request to ask it for.</summary>
    [Fact]
    public async Task InvokeAsync_ComposeDispositionBinding_DispatchesNothing_WithoutARequest()
    {
        var (chatSessionId, documentSessionId) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        await SeedSessionAsync(documentSessionId, activeDocument: null, documentId: Guid.NewGuid().ToString("D"));
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceComposeDirect, SessionFileId: "file-1", DocumentSessionId: documentSessionId));
        var dispatcher = new RecordingDispatchOrchestrator();

        var result = await CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose)
            .InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.DispatchCount.Should().Be(0);
        result!.ToString().Should().Be(BindingCapabilityTool.DocumentNotAvailable);
    }

    [Theory]
    [InlineData(false)] // no session under the registered id
    [InlineData(true)] // the read of it throws
    public async Task InvokeAsync_ComposeDispositionBinding_DispatchesNothing_WhenTheDocumentSessionIsNotReadable(bool readThrows)
    {
        var (chatSessionId, documentSessionId) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        _sessionManager.Unreadable = readThrows ? documentSessionId : null;
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceComposeDirect, SessionFileId: "file-1", DocumentSessionId: documentSessionId));
        var dispatcher = new RecordingDispatchOrchestrator();

        var result = await CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose)
            .InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.DispatchCount.Should().Be(0);
        result!.ToString().Should().Be(BindingCapabilityTool.DocumentNotAvailable);
    }

    [Fact]
    public async Task InvokeAsync_ComposeDispositionBindingWithNoDocumentSessionRegistered_FailsSoftToChatSession()
    {
        var chatSessionId = Guid.NewGuid().ToString("N");
        await SeedSessionAsync(chatSessionId, activeDocument: null);

        var dispatcher = new RecordingDispatchOrchestrator();
        var tool = CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose);

        await tool.InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.DispatchCount.Should().Be(1);
        dispatcher.LastRequest!.SessionId.Should().Be(chatSessionId,
            "fail-soft: no ActiveDocument (or no DocumentSessionId on it) leaves dispatch targeting " +
            "the chat session — the pre-DEF-11 behavior for every existing compose capability");
    }

    [Fact]
    public async Task InvokeAsync_ComposeDispositionBindingWithActiveDocumentButNoDocumentSessionId_FailsSoftToChatSession()
    {
        var chatSessionId = Guid.NewGuid().ToString("N");
        // An ActiveDocument IS registered (task 113 pointer) but its DocumentSessionId is null —
        // the pre-DEF-11 shape every existing active-document registration produces.
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceStored,
            SprkDocumentId: Guid.NewGuid().ToString("D")));

        var dispatcher = new RecordingDispatchOrchestrator();
        var tool = CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose);

        await tool.InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "flag-risks" });

        dispatcher.LastRequest!.SessionId.Should().Be(chatSessionId,
            "a registered ActiveDocument with no DocumentSessionId (additive field, older/partial " +
            "registrations) must not crash or misroute — dispatch falls back to the chat session");
    }

    [Fact]
    public async Task InvokeAsync_NonComposeDispositionBinding_AlwaysDispatchesToChatSession_EvenWithDocumentSessionRegistered()
    {
        var chatSessionId = Guid.NewGuid().ToString("N");
        var documentSessionId = Guid.NewGuid().ToString("N");
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceComposeDirect,
            SessionFileId: "file-1",
            DocumentSessionId: documentSessionId));

        var dispatcher = new RecordingDispatchOrchestrator();
        var tool = CreateTool(chatSessionId, dispatcher, BindingDisposition.Informational);

        await tool.InvokeAsync(new AIFunctionArguments());

        dispatcher.DispatchCount.Should().Be(1);
        dispatcher.LastRequest!.SessionId.Should().Be(chatSessionId,
            "the document-session routing rule is scoped to compose-disposition bindings only — " +
            "an informational (or any non-compose) capability always dispatches in the chat session " +
            "that invoked it, even when a document session happens to be registered");
    }

    [Fact]
    public async Task InvokeAsync_ComposeReviseDocumentBinding_RedirectsToEditor_WithoutDispatching()
    {
        // Model Y (spaarkeai-compose-r2 #2): an agent-turn invocation of the whole-document
        // compose-revise-document capability must NOT dispatch — its rewrite cannot render as an
        // inline redline from the agent path (that materialization is wired only to the client
        // Click-path apply-leg), so a dispatch would be narrated as a rewrite in chat. Owner decision:
        // editing lives in the EDITOR — the tool returns an honest highlight-to-edit redirect instead.
        // The guard is scoped to compose-revise-document ONLY, so this bypass does not affect the
        // DEF-11 routing exercised by the tests above (compose-draft-document).
        var chatSessionId = Guid.NewGuid().ToString("N");
        var documentSessionId = Guid.NewGuid().ToString("N");
        await SeedSessionAsync(chatSessionId, new ActiveDocumentIdentity(
            Source: ActiveDocumentIdentity.SourceComposeDirect,
            SessionFileId: "file-1",
            DocumentSessionId: documentSessionId));

        var dispatcher = new RecordingDispatchOrchestrator();
        var tool = CreateTool(chatSessionId, dispatcher, BindingDisposition.Compose,
            consumerType: "compose-revise-document");

        var result = await tool.InvokeAsync(new AIFunctionArguments { ["revisionIntent"] = "improve-clarity" });

        dispatcher.DispatchCount.Should().Be(0,
            "Model Y: compose-revise-document invoked from the agent turn is redirected to the editor, " +
            "never dispatched — even with a document session registered, the DEF-11 route is bypassed for " +
            "this consumer type because a whole-document rewrite cannot render as an inline redline in chat");
        result!.ToString()!.ToLowerInvariant().Should().Contain("highlight",
            "the redirect steers the user to the Compose editor's highlight-to-edit options");
    }

    [Fact]
    public async Task InvokeAsync_AResultMadeFromSessionFiles_TellsTheModelTheirNamesAndTheNotes()
    {
        var chatSessionId = Guid.NewGuid().ToString("N");
        await SeedSessionAsync(chatSessionId, activeDocument: null);
        var note = SessionFileTextCheck.RefusedNote("annex.pdf");
        var dispatcher = new RecordingDispatchOrchestrator
        {
            Terminal = AnalysisChunk.Completed("test output") with { SourceFiles = ["lease.pdf"], FileNotes = [note] },
        };

        var result = await CreateTool(chatSessionId, dispatcher, BindingDisposition.Informational)
            .InvokeAsync(new AIFunctionArguments());

        result!.ToString().Should().Contain("\"lease.pdf\"").And.Contain(note).And.Contain("test output");
    }

    [Fact]
    public async Task InvokeAsync_AFileNameWithALineBreakAndAQuote_StaysOneQuotedNameInTheAnswer()
    {
        var chatSessionId = Guid.NewGuid().ToString("N");
        await SeedSessionAsync(chatSessionId, activeDocument: null);
        var dispatcher = new RecordingDispatchOrchestrator
        {
            Terminal = AnalysisChunk.Completed("test output") with { SourceFiles = ["lease\".\n\nOther text.pdf"] },
        };

        var result = await CreateTool(chatSessionId, dispatcher, BindingDisposition.Informational)
            .InvokeAsync(new AIFunctionArguments());

        result!.ToString().Should().Contain("the file(s) \"lease. Other text.pdf\". Name them");
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private async Task SeedSessionAsync(string sessionId, ActiveDocumentIdentity? activeDocument, string? owner = null, ChatHostContext? host = null, string? documentId = null)
    {
        var now = DateTimeOffset.UtcNow;
        var session = new ChatSession(
            SessionId: sessionId,
            TenantId: TenantId,
            DocumentId: documentId,
            PlaybookId: null,
            CreatedAt: now,
            LastActivity: now,
            Messages: new List<Sprk.Bff.Api.Models.Ai.Chat.ChatMessage>(),
            HostContext: host)
        {
            OwnerOid = owner ?? TestSessionOwner.Oid,
            ActiveDocument = activeDocument,
        };
        await _sessionManager.UpdateSessionCacheAsync(session);
    }

    private BindingCapabilityTool CreateTool(
        string sessionId,
        SessionDispatchOrchestrator dispatcher,
        BindingDisposition disposition,
        string? consumerType = null)
    {
        // Default compose consumer type is compose-draft-document (a compose-disposition capability
        // that STILL dispatches through DEF-11 routing). compose-revise-document is intentionally NOT
        // the default: Model Y (#2) short-circuits it to an editor redirect BEFORE dispatch, so the
        // routing tests must use a compose capability that actually reaches the DEF-11 routing.
        var resolvedConsumerType = consumerType
            ?? (disposition == BindingDisposition.Compose ? "compose-draft-document" : "compose-explain-clause");
        var binding = new Binding
        {
            BindingId = Guid.NewGuid(),
            ConsumerType = resolvedConsumerType,
            ActionId = Guid.NewGuid(),
            ToolDescription = "Test capability.",
            InputSchemaJson = disposition == BindingDisposition.Compose
                ? ComposeReviseSchema
                : """{"type":"object","properties":{"fileIds":{"type":"array","items":{"type":"string"}}}}""",
            Disposition = disposition,
            CaptureMode = BindingCaptureMode.LoopElicitation,
        };

        var services = new ServiceCollection();
        services.AddScoped(_ => dispatcher);
        services.AddScoped<ChatSessionManager>(_ => _sessionManager);

        return new BindingCapabilityTool(
            binding,
            services.BuildServiceProvider(),
            TenantId,
            sessionId,
            Mock.Of<ILogger>());
    }

    /// <summary>The real manager; the read of one session can be made to fail.</summary>
    private sealed class Sessions(InMemoryTenantCache cache) : ChatSessionManager(
        cache, Mock.Of<IChatDataverseRepository>(), Mock.Of<ILogger<ChatSessionManager>>())
    {
        public string? Unreadable { get; set; }

        internal override Task<ChatSession?> GetSessionReportingFaultsAsync(string tenantId, string sessionId, CancellationToken ct = default) =>
            sessionId == Unreadable
                ? throw new InvalidOperationException("The store did not answer.")
                : base.GetSessionReportingFaultsAsync(tenantId, sessionId, ct);
    }

    /// <summary>
    /// Recording subclass over the virtual dispatch seam (protected logger-only ctor — the same
    /// ADR-038 module-boundary pattern <c>LoopElicitationTests</c> uses) that captures the FULL
    /// <see cref="SessionDispatchRequest"/>, so the test can assert which session id the routing
    /// decision actually targeted.
    /// </summary>
    private sealed class RecordingDispatchOrchestrator : SessionDispatchOrchestrator
    {
        public RecordingDispatchOrchestrator()
            : base(Mock.Of<ILogger<SessionDispatchOrchestrator>>())
        {
        }

        public int DispatchCount { get; private set; }

        public override Task<SentTextUse> CheckTextsAsync(
            Guid bindingId, JsonElement? args, CancellationToken cancellationToken) => Task.FromResult(SentTextUse.Allowed);

        public override Task<SentTextUse> CheckStoredTextsAsync(JsonElement? args, CancellationToken cancellationToken) => Task.FromResult(SentTextUse.Allowed);

        public SessionDispatchRequest? LastRequest { get; private set; }

        public AnalysisChunk Terminal { get; init; } = AnalysisChunk.Completed("test output");

        public override async IAsyncEnumerable<AnalysisChunk> DispatchAsync(
            SessionDispatchRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            DispatchCount++;
            LastRequest = request;
            await Task.Yield();
            yield return Terminal;
        }
    }
}
