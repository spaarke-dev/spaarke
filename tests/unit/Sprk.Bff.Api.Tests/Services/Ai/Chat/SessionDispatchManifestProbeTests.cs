using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Chat;

/// <summary>
/// G-P2 UAT round-1 finding 4 (2026-07-06): the LOOP capability path (and every other
/// caller of the ONE dispatch seam) hits the same upload → manifest-write → cache
/// propagation race the Event path fixed at G-P1 Defect 3. A fresh upload followed by
/// an immediate "summarize this document" resolved ZERO target files and the capability
/// honestly reported the file as missing.
///
/// These tests prove <see cref="SessionDispatchOrchestrator.DispatchAsync"/> now runs
/// the SAME bounded wait-briefly-or-degrade manifest readiness probe
/// (<see cref="EventRulesOptions.ReadinessProbeAttempts"/> ×
/// <see cref="EventRulesOptions.ReadinessProbeDelayMs"/>) before degrading to the
/// zero-file error. Probe delay is 0 in tests (deterministic — no wall-clock waits).
/// </summary>
public class SessionDispatchManifestProbeTests
{
    private const string TenantId = "tenant-probe";
    private const string SessionId = "session-probe";
    private static readonly Guid BindingId = Guid.Parse("651194cd-3670-f111-ab0e-70a8a590c51c");
    private static readonly Guid ActionId = Guid.Parse("eeb05bfd-1260-f111-ab0b-70a8a59455f4");

    // ─────────────────────────────────────────────────────────────────────────
    // Session-manager double: returns a scripted sequence of manifest states
    // (subclass pattern per TestableChatSessionManager / FakeChatSessionManager)
    // ─────────────────────────────────────────────────────────────────────────

    private sealed class SequencedChatSessionManager : ChatSessionManager
    {
        private readonly Queue<ChatSession?> _reads = new();
        private ChatSession? _last;

        public int ReadCount { get; private set; }

        public SequencedChatSessionManager(params ChatSession?[] reads)
            : base(
                cache: Mock.Of<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>(),
                dataverseRepository: Mock.Of<IChatDataverseRepository>(),
                logger: Mock.Of<ILogger<ChatSessionManager>>())
        {
            foreach (var read in reads)
            {
                _reads.Enqueue(read);
            }
        }

        public override Task<ChatSession?> GetSessionAsync(
            string tenantId, string sessionId, CancellationToken ct = default)
        {
            ReadCount++;
            if (_reads.Count > 0)
            {
                _last = _reads.Dequeue();
            }
            return Task.FromResult(_last);
        }

        internal override Task<ChatSession?> GetSessionReportingFaultsAsync(
            string tenantId, string sessionId, CancellationToken ct = default) =>
            GetSessionAsync(tenantId, sessionId, ct);

        public ChatSession? Saved { get; private set; }

        internal override Task UpdateSessionCacheAsync(
            ChatSession session, CancellationToken ct = default, bool awaitCosmosWrite = false)
        {
            Saved = session;
            return Task.CompletedTask;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Probe resolves the fresh file: requested id appears on a re-read → executes
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_RequestedFileAppearsOnProbeReRead_ExecutesAgainstFreshManifest()
    {
        var withoutFreshFile = BuildSession("file-old");
        var withFreshFile = BuildSession("file-old", "file-fresh");
        var sessions = new SequencedChatSessionManager(withoutFreshFile, withFreshFile);
        var (orchestrator, textSource) = BuildOrchestrator(sessions, probeAttempts: 3);

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, BuildArgs("file-fresh"))));

        chunks.Should().NotContain(c => c.Error != null,
            "the probe must resolve the just-uploaded file instead of degrading to the missing-file error");
        textSource.Verify(
            t => t.FetchAsync(
                TenantId, SessionId,
                It.Is<IReadOnlyList<ChatSessionFile>>(f => f.Count == 1 && f[0].FileId == "file-fresh"),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "execution targets the file resolved by the probe's fresh manifest read");
    }

    [Fact]
    public async Task DispatchAsync_AFileThatIsWaitedFor_TheResultBelongsToTheStartAndToWhatItWasReadFrom()
    {
        var before = BuildSession() with { DocumentId = "doc-start" };
        var after = BuildSession("file-fresh") with { DocumentId = "doc-later" };
        var sessions = new SequencedChatSessionManager(before, after);
        var request = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var (orchestrator, _) = BuildOrchestrator(sessions, probeAttempts: 1, request,
            new OutputRouter(sessions, Mock.Of<ILogger<OutputRouter>>(), httpContextAccessor: request));

        await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(TenantId, SessionId, BindingId, BuildArgs("file-fresh"))));

        sessions.Saved!.Outputs.Should().ContainSingle().Which.DocumentRef.Should().Be(
            SessionLedger.Join([SessionLedger.DocumentRefOf(before), SessionLedger.DocumentRefOf(after)]));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Bounded degrade: file never appears → honest error after ≤ attempts re-reads
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_RequestedFileNeverAppears_DegradesToErrorAfterBoundedProbe()
    {
        const int attempts = 3;
        var sessions = new SequencedChatSessionManager(BuildSession("file-old"));
        var (orchestrator, _) = BuildOrchestrator(sessions, probeAttempts: attempts);

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, BuildArgs("file-ghost"))));

        var refused = chunks.Should().ContainSingle(c => c.Error != null).Subject;
        refused.Error.Should().Contain("No session files were available",
            "wait-briefly-or-degrade: an id that never lands still gets the honest error");
        JsonSerializer.SerializeToElement(refused).GetProperty("errorCode").GetString()
            .Should().Be("dispatch.files-required", "the Console chooses its text by this code");
        sessions.ReadCount.Should().Be(1 + attempts,
            "the probe is BOUNDED — initial read + at most ReadinessProbeAttempts re-reads");
    }

    [Theory]
    [InlineData(false, "dispatch.files-without-text")]
    [InlineData(true, null)]
    public async Task DispatchAsync_FileTextNotThere_OnlyAnEmptyTextHasACode(bool readFails, string? expected)
    {
        var (orchestrator, textSource) = BuildOrchestrator(new SequencedChatSessionManager(BuildSession("file-A")), probeAttempts: 1);
        var fetch = textSource.Setup(t => t.FetchAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<ChatSessionFile>>(), It.IsAny<CancellationToken>()));
        if (readFails) fetch.ThrowsAsync(new InvalidOperationException("Synthetic"));
        else fetch.ReturnsAsync(new SessionFileText { ExtractedText = " ", DisplayName = "scan.pdf", ChunkCount = 0 });

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, BuildArgs("file-A"))));

        var refused = JsonSerializer.SerializeToElement(chunks.Should().ContainSingle(c => c.Error != null).Subject);
        (refused.TryGetProperty("errorCode", out var code) ? code.GetString() : null).Should().Be(expected);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Default-all (FR-08) with an empty manifest also probes: the fresh upload may
    // simply not be visible yet
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_DefaultAllWithEmptyManifest_ProbesUntilManifestNonEmpty()
    {
        var emptySession = BuildSession();
        var withFile = BuildSession("file-fresh");
        var sessions = new SequencedChatSessionManager(emptySession, emptySession, withFile);
        var (orchestrator, textSource) = BuildOrchestrator(sessions, probeAttempts: 4);

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, Args: null)));

        chunks.Should().NotContain(c => c.Error != null);
        textSource.Verify(
            t => t.FetchAsync(
                TenantId, SessionId,
                It.Is<IReadOnlyList<ChatSessionFile>>(f => f.Count == 1 && f[0].FileId == "file-fresh"),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "FR-08 default-all resolves against the manifest state the probe observed");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // No-probe fast path: complete resolution on the first read never re-reads
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_ResolutionCompleteOnFirstRead_DoesNotProbe()
    {
        var sessions = new SequencedChatSessionManager(BuildSession("file-A"));
        var (orchestrator, _) = BuildOrchestrator(sessions, probeAttempts: 5);

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, BuildArgs("file-A"))));

        chunks.Should().NotContain(c => c.Error != null);
        // Reads on the common path (file already visible, NO probe re-reads): (1) the initial DispatchAsync
        // session load, (2) the ContextBinder fingerprint write (AppendContextFingerprintAsync re-fetches
        // to avoid clobbering concurrent ledger writes — ADR-043 E-10), (3) the
        // PendingPlanManager.ResolveElicitationOnDispatchAsync ledger check (FR-P2-03). No probe latency.
        sessions.ReadCount.Should().Be(3,
            "the common path adds NO probe re-reads; the fingerprint write + elicitation check each read once");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Active-document scoping (spaarkeai-compose-r2 "summarize this document" fix):
    // with NO explicit fileIds, the default targets the session's ACTIVE document —
    // not every file in the session. FR-08 default-all is preserved ONLY when no
    // active document is registered.
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_NoFileIdsWithActiveDocument_ScopesToActiveFileOnly()
    {
        // Two files uploaded (A, B); the active document is B. A bare "summarize this
        // document" carries no explicit fileIds, so it must resolve to [B] ONLY.
        var session = BuildSessionWithActive(activeSessionFileId: "file-B", "file-A", "file-B");
        var sessions = new SequencedChatSessionManager(session);
        var (orchestrator, textSource) = BuildOrchestrator(sessions, probeAttempts: 3);

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, Args: null)));

        chunks.Should().NotContain(c => c.Error != null);
        textSource.Verify(
            t => t.FetchAsync(
                TenantId, SessionId,
                It.Is<IReadOnlyList<ChatSessionFile>>(f => f.Count == 1 && f[0].FileId == "file-B"),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the default (no explicit fileIds) scopes to the session's ACTIVE document, not all files");
    }

    [Fact]
    public async Task DispatchAsync_NoFileIdsNoActiveDocument_ResolvesToAllFiles_Fr08Preserved()
    {
        // Same two files, but NO active document registered → FR-08 default-all: both files.
        var session = BuildSessionWithActive(activeSessionFileId: null, "file-A", "file-B");
        var sessions = new SequencedChatSessionManager(session);
        var (orchestrator, textSource) = BuildOrchestrator(sessions, probeAttempts: 3);

        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(
            TenantId, SessionId, BindingId, Args: null)));

        chunks.Should().NotContain(c => c.Error != null);
        textSource.Verify(
            t => t.FetchAsync(
                TenantId, SessionId,
                It.Is<IReadOnlyList<ChatSessionFile>>(f =>
                    f.Count == 2 && f[0].FileId == "file-A" && f[1].FileId == "file-B"),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "with no active document, FR-08 default-all still resolves to the full manifest");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // The terminal chunk names the files the result was made from, and the newer files that are not used
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_OverSessionFiles_TheResultNamesTheFileUsed()
    {
        var (orchestrator, _) = BuildOrchestrator(new SequencedChatSessionManager(BuildSession("file-A")), probeAttempts: 1);

        var result = await TerminalResult(orchestrator, BuildArgs("file-A"));

        Strings(result, "sourceFiles").Should().Equal("file-A.pdf");
        result.TryGetProperty("fileNotes", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(SessionFileCheckState.Refused, 1, true)]
    [InlineData(SessionFileCheckState.NotInFull, 1, true)]
    [InlineData(SessionFileCheckState.Passed, 1, false)]
    [InlineData(SessionFileCheckState.Refused, -1, false)]
    [InlineData(null, 1, false)]
    public async Task DispatchAsync_AnotherFileInTheSession_HasANoteOnlyWhenItIsNewerAndNotUsable(
        SessionFileCheckState? otherState, int otherMinutesLater, bool noted)
    {
        var uploaded = DateTimeOffset.UtcNow;
        var files = BuildSession("file-A", "file-B").UploadedFiles!;
        var session = BuildSession() with
        {
            UploadedFiles =
            [
                files[0] with { UploadedAt = uploaded },
                files[1] with
                {
                    UploadedAt = uploaded.AddMinutes(otherMinutesLater),
                    TextCheck = otherState is { } state ? new SessionFileCheck("hash", state) : null,
                },
            ],
        };
        var (orchestrator, _) = BuildOrchestrator(new SequencedChatSessionManager(session), probeAttempts: 1);

        var result = await TerminalResult(orchestrator, BuildArgs("file-A"));

        Strings(result, "sourceFiles").Should().Equal("file-A.pdf");
        result.TryGetProperty("fileNotes", out _).Should().Be(noted);
        if (noted)
        {
            Strings(result, "fileNotes").Should().Equal(otherState == SessionFileCheckState.Refused
                ? SessionFileTextCheck.RefusedNote("file-B.pdf")
                : SessionFileTextCheck.NotInFullNote("file-B.pdf"));
        }
    }

    [Theory]
    [InlineData(SessionFileUse.Allowed)]
    [InlineData(SessionFileUse.Refused)]
    [InlineData(SessionFileUse.NotInFull)]
    [InlineData(SessionFileUse.NotReached)]
    public async Task DispatchAsync_AFileTheTextSourceTookNoTextFrom_IsNotNamedAsUsed(SessionFileUse found)
    {
        var uploaded = DateTimeOffset.UtcNow;
        var files = BuildSession("file-A", "file-B").UploadedFiles!;
        var session = BuildSession() with
        {
            UploadedFiles = [files[0] with { UploadedAt = uploaded }, files[1] with { UploadedAt = uploaded.AddMinutes(1) }],
        };
        var (orchestrator, textSource) = BuildOrchestrator(new SequencedChatSessionManager(session), probeAttempts: 1);
        textSource
            .Setup(t => t.FetchAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<ChatSessionFile>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionFileText
            {
                ExtractedText = "lorem ipsum",
                DisplayName = "session-files-combined",
                UnusedFiles = new Dictionary<string, SessionFileUse> { ["file-B"] = found },
            });

        var result = await TerminalResult(orchestrator, args: null);

        Strings(result, "sourceFiles").Should().Equal("file-A.pdf");
        // The session's entry of file-B holds no result: the note comes from what the text source found.
        result.TryGetProperty("fileNotes", out _).Should().Be(found != SessionFileUse.Allowed);
        if (found != SessionFileUse.Allowed)
        {
            Strings(result, "fileNotes").Should().Equal(SessionFileTextCheck.LeftOutNote("file-B.pdf", found));
        }
    }

    [Fact]
    public async Task DispatchAsync_NotOverSessionFiles_TheResultHasNoFileFields()
    {
        var (orchestrator, textSource) = BuildOrchestrator(
            new SequencedChatSessionManager(BuildSession("file-A")), probeAttempts: 1,
            inputSchemaJson: """{"type":"object","properties":{"selectionText":{"type":"string"}}}""");

        var result = await TerminalResult(orchestrator, JsonSerializer.SerializeToElement(new { selectionText = "a clause" }));

        textSource.Invocations.Should().BeEmpty();
        result.TryGetProperty("sourceFiles", out _).Should().BeFalse();
        result.TryGetProperty("fileNotes", out _).Should().BeFalse();
    }

    private static async Task<JsonElement> TerminalResult(SessionDispatchOrchestrator orchestrator, JsonElement? args)
    {
        var chunks = await Drain(orchestrator.DispatchAsync(new SessionDispatchRequest(TenantId, SessionId, BindingId, args)));
        return JsonSerializer.SerializeToElement(chunks.Should().ContainSingle(c => c.Type == "complete").Subject);
    }

    private static IEnumerable<string?> Strings(JsonElement chunk, string name) =>
        chunk.GetProperty(name).EnumerateArray().Select(item => item.GetString());

    // ─────────────────────────────────────────────────────────────────────────
    // Builders
    // ─────────────────────────────────────────────────────────────────────────

    private static (SessionDispatchOrchestrator Orchestrator, Mock<ISessionFileTextSource> TextSource)
        BuildOrchestrator(
            ChatSessionManager sessions, int probeAttempts, IHttpContextAccessor? request = null, IOutputRouter? outputRouter = null,
            string? inputSchemaJson = null)
    {
        var routing = new Mock<IConsumerRoutingService>();
        routing
            .Setup(c => c.GetBindingByIdAsync(BindingId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Binding
            {
                BindingId = BindingId,
                ConsumerType = "chat-summarize",
                ActionId = ActionId,
                ActionKind = ActionKind.Prompted,
                Disposition = BindingDisposition.Informational,
                InputSchemaJson = inputSchemaJson,
            });

        var scopeResolver = new Mock<IScopeResolverService>();
        scopeResolver
            .Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = ActionId, Name = "Summarize (probe test)" });

        var actionRunner = new Mock<IActionRunner>();
        // ADR-043 E-10: the dispatch seam now runs the action over a ContextBinder-resolved BoundInputs.
        actionRunner
            .Setup(r => r.RunAsync(
                It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(),
                It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonSerializer.SerializeToElement(new { summary = "probe-test summary" }));

        var textSource = new Mock<ISessionFileTextSource>();
        textSource
            .Setup(t => t.FetchAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<ChatSessionFile>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionFileText
            {
                ExtractedText = "lorem ipsum",
                DisplayName = "probe.pdf",
                ChunkCount = 1,
            });

        var router = new Mock<IOutputRouter>();
        router
            .Setup(r => r.RouteToStoredSessionAsync(
                It.IsAny<ChatSession>(), It.IsAny<Binding>(), It.IsAny<JsonElement>(),
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<Func<ChatSession, ChatSession>?>(), It.IsAny<CancellationToken>()))
            .Returns((ChatSession s, Binding b, JsonElement output, IReadOnlyList<string>? _, Func<ChatSession, ChatSession>? _, CancellationToken _) =>
                Task.FromResult(new RoutedOutput
                {
                    Entry = new SessionOutput
                    {
                        Key = SessionLedger.BuildOutputKey(b.BindingId.ToString(), 1),
                        BindingId = b.BindingId.ToString(),
                        UcId = b.Ucid ?? b.ConsumerType,
                        Turn = 1,
                        Disposition = "informational",
                        Payload = output.Clone(),
                        CreatedAt = DateTimeOffset.UtcNow,
                    },
                    Session = s,
                }));

        var pendingPlanManager = new PendingPlanManager(
            new InMemoryTenantCache(), sessions, Mock.Of<ILogger<PendingPlanManager>>());

        var contextBinder = new ContextBinder(sessions, Mock.Of<ILogger<ContextBinder>>());

        var orchestrator = new SessionDispatchOrchestrator(
            sessions,
            routing.Object,
            scopeResolver.Object,
            actionRunner.Object,
            contextBinder,
            Mock.Of<Sprk.Bff.Api.Services.Ai.ICodedWorkflowRegistry>(),
            textSource.Object,
            outputRouter ?? router.Object,
            pendingPlanManager,
            FakeFileCheck.SentTextsUnchecked,
            Options.Create(new EventRulesOptions
            {
                // Bounded + deterministic: 0 ms delay (no wall-clock waits in tests —
                // the probe's Task.Delay(0) yields without sleeping).
                ReadinessProbeAttempts = probeAttempts,
                ReadinessProbeDelayMs = 0,
            }),
            new Sprk.Bff.Api.Telemetry.AiTelemetry(),
            Mock.Of<ILogger<SessionDispatchOrchestrator>>(),
            httpContextAccessor: request);

        return (orchestrator, textSource);
    }

    private static ChatSession BuildSession(params string[] fileIds)
        => BuildSessionWithActive(activeSessionFileId: null, fileIds);

    private static ChatSession BuildSessionWithActive(string? activeSessionFileId, params string[] fileIds)
    {
        var files = fileIds
            .Select(id => new ChatSessionFile(
                FileId: id, FileName: $"{id}.pdf", ContentType: "application/pdf",
                SizeBytes: 1024, SearchDocumentIdsCsv: $"doc-{id}-1",
                UploadedAt: DateTimeOffset.UtcNow))
            .ToList();

        return new ChatSession(
            SessionId: SessionId,
            TenantId: TenantId,
            DocumentId: null,
            PlaybookId: null,
            CreatedAt: DateTimeOffset.UtcNow,
            LastActivity: DateTimeOffset.UtcNow,
            Messages: Array.Empty<ChatMessage>(),
            UploadedFiles: files.Count > 0 ? files : null)
        {
            OwnerOid = TestSessionOwner.Oid,
            ActiveDocument = string.IsNullOrEmpty(activeSessionFileId)
                ? null
                : new ActiveDocumentIdentity(
                    Source: ActiveDocumentIdentity.SourceComposeDirect,
                    SessionFileId: activeSessionFileId),
        };
    }

    private static JsonElement? BuildArgs(params string[] fileIds)
        => JsonSerializer.SerializeToElement(new { fileIds });

    private static async Task<List<AnalysisChunk>> Drain(IAsyncEnumerable<AnalysisChunk> stream)
    {
        var chunks = new List<AnalysisChunk>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }
        return chunks;
    }
}
