using System.Reflection;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Workspace;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Workspace;

/// <summary>
/// Unit tests for <see cref="MatterPreFillService"/> — the Binding routing contract
/// (ai-architecture-redesign-r1 task 040) and the Action-only pre-fill path
/// (spaarke-ai-platform-consolidation-r1 task 065, FR-28).
///
/// <list type="bullet">
///   <item>The constructor injects <see cref="IConsumerRoutingService"/> — the ONLY
///         resolution source — and no playbook lookup or node-engine dependency.</item>
///   <item>The legacy typed-options config surface (WorkspaceOptions) is GONE from the
///         constructor and the service body (FR-P3-01 / NFR-08: no shims, no deprecation
///         windows).</item>
///   <item>A Binding with no Action returns the empty ACTION_NOT_CONFIGURED response and calls
///         no AI (task 065); a bound Action runs through the facade's Action path only.</item>
///   <item>No extractable text still returns the NO_TEXT empty response.</item>
///   <item>The 45-second timeout invariant (NFR-07 binding) remains in the source —
///         pinned by a textual contract check.</item>
/// </list>
///
/// <para>
/// Engine-versus-Action parity on recorded inputs lives in the seam test
/// <c>tests/integration/seam/Ai/EngineCallers/PrefillParityTests.cs</c>.
/// </para>
/// </summary>
public class MatterPreFillServiceTests
{
    // ─── (a) FR-P3-01 — IConsumerRoutingService is the ONLY resolution source ────────────

    [Fact]
    public void MatterPreFillService_Constructor_HasNoPlaybookOrEngineDependency_Task065()
    {
        // Task 065 (FR-28): pre-fill runs only as the bound Action, so the playbook lookup that
        // fed the deleted node-engine path is gone, and the engine is never injected (ADR-013:
        // AI only through IWorkspacePrefillAi).
        var ctor = typeof(MatterPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        ctor.GetParameters().Should().NotContain(
            p => p.ParameterType == typeof(IPlaybookLookupService)
                || p.ParameterType == typeof(IPlaybookOrchestrationService),
            "task 065 — pre-fill has no node-engine path left");
    }

    [Fact]
    public void MatterPreFillService_Constructor_RequiresConsumerRoutingService_FRP301()
    {
        // FR-P3-01 — the sprk_playbookconsumer Binding routing table is the ONLY
        // playbook-resolution source, so IConsumerRoutingService MUST be a constructor
        // dependency (ADR-010 DI minimalism). The constant ConsumerTypes.MatterPreFill
        // (compile-time typo defense per code-review S-5) is passed at the call site.
        var ctor = typeof(MatterPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        var parameters = ctor.GetParameters();
        parameters.Should().Contain(p => p.ParameterType == typeof(IConsumerRoutingService),
            "FR-P3-01 — IConsumerRoutingService MUST be a constructor dependency " +
            "for sprk_playbookconsumer routing-table resolution");
    }

    [Fact]
    public void MatterPreFillService_Constructor_TakesNoStorageDependency_UploadsAreNeverStored()
    {
        // Task 227f: pre-fill extracts text in memory and stores nothing — the optional SPE staging container (configured
        // by no environment) was retired. A storage dependency coming back would mean uploads persisted somewhere again.
        var ctor = typeof(MatterPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        ctor.GetParameters().Should().NotContain(
            p => p.ParameterType.Name == "SpeFileStore" || p.ParameterType.Name.EndsWith("SharePointEmbeddedOptions", StringComparison.Ordinal),
            "pre-fill uploads are never stored (task 227f)");
    }

    [Fact]
    public void MatterPreFillService_Constructor_HasNoWorkspaceOptionsDependency_FRP301()
    {
        // FR-P3-01 hard cutover — the WorkspaceOptions typed-options fallback surface was
        // DELETED (NFR-08: no shims). The constructor MUST NOT carry any WorkspaceOptions
        // dependency; routing is the only source.
        var ctor = typeof(MatterPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        ctor.GetParameters().Should().NotContain(
            p => p.ParameterType.FullName!.Contains("WorkspaceOptions"),
            "FR-P3-01 — the WorkspaceOptions config fallback was deleted; " +
            "the routing table is the ONLY playbook-resolution source");
    }

    // ─── (b) Source-text invariants — Binding resolution, no engine path ─────────────────

    [Fact]
    public void MatterPreFillService_Source_ResolvesActionViaConsumerRoutingOnly_FRP301()
    {
        // The service body MUST resolve the Binding's Action through
        // IConsumerRoutingService.ResolveActionAsync with the ConsumerTypes.MatterPreFill
        // compile-time constant (NOT a literal string — code-review S-5 hardening), and MUST NOT
        // read any config fallback (FR-P3-01).
        var source = File.ReadAllText(LocateMatterPreFillServiceSource());
        source.Should().Contain("_consumerRouting",
            "service MUST hold an IConsumerRoutingService field");
        source.Should().Contain("ConsumerTypes.MatterPreFill",
            "code-review S-5 — service MUST use the ConsumerTypes.MatterPreFill constant, " +
            "not a literal string");
        source.Should().Contain(".ResolveActionAsync(",
            "service MUST resolve the bound Action through IConsumerRoutingService.ResolveActionAsync");
        source.Should().NotContain("_workspaceOptions",
            "FR-P3-01 — the WorkspaceOptions field was deleted with the config fallback");
        source.Should().NotContain("MatterPreFillPlaybookId",
            "FR-P3-01 — no reference to the deleted config property may remain, " +
            "comments included (NFR-08 hard cutover)");
        source.Should().NotContain("CONFIG_MISSING",
            "FR-P3-01 — the CONFIG_MISSING reason code died with the config fallback");
    }

    [Fact]
    public void MatterPreFillService_Source_HasNoNodeEngineCall_Task065()
    {
        // Task 065 (FR-28, ADR-039): the node-engine fallback is deleted. The FR-07 ratchet keys
        // callers by outermost type, and WorkspacePrefillAi stays a caller for the AI summary
        // (WorkspaceAiService, r2), so this check is what keeps pre-fill off the engine.
        var source = File.ReadAllText(LocateMatterPreFillServiceSource());
        source.Should().NotContain("ExecutePlaybookAsync",
            "task 065 — matter pre-fill must not call the node engine through the facade");
        source.Should().NotContain("ExtractFieldsViaPlaybookAsync",
            "task 065 — the engine path is deleted");
        source.Should().NotContain("PlaybookRunRequest",
            "task 065 — pre-fill builds no playbook run request");
    }

    // ─── (b2) Behaviour — Action-only path (task 065) ────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeFiles_NoActionBound_ReturnsNotConfigured_AndCallsNoAi_Task065(bool bindingHasEmptyGuid)
    {
        var h = new Harness(actionId: bindingHasEmptyGuid ? Guid.Empty : null);

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.MatterName.Should().BeNull();
        result.Confidence.Should().Be(0);
        result.PreFilledFields.Should().BeEmpty();
        result.DebugRawAiResponse.Should().Be(
            "ACTION_NOT_CONFIGURED: no Action bound to an enabled sprk_playbookconsumer row for consumerType 'matter-pre-fill'",
            "a Binding with no Action returns the stable not-configured reason code");
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning
            && e.Message.Contains(MatterPreFillService.NotConfiguredReasonCode, StringComparison.Ordinal));
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeFiles_NoExtractableText_ReturnsNoText_AndResolvesNothing_Task065()
    {
        var h = new Harness(actionId: Guid.NewGuid(), extractedText: null);

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.DebugRawAiResponse.Should().Be("NO_TEXT: could not extract text from uploaded files");
        result.PreFilledFields.Should().BeEmpty();
        h.Routing.Verify(
            r => r.ResolveActionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeFiles_ActionBound_RunsTheActionOnly_Task065()
    {
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                ConsumerTypes.MatterPreFill, It.IsAny<string>(), "matter-prefill-input", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonSerializer.SerializeToElement(new { matterName = "Synthetic Matter", confidence = 0.8 }));

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.MatterName.Should().Be("Synthetic Matter");
        result.Confidence.Should().Be(0.8);
        result.PreFilledFields.Should().Equal("matterName");
        h.Ai.Verify(a => a.RunPrefillActionAsync(
                ConsumerTypes.MatterPreFill, It.Is<string>(t => t.Contains(Harness.SyntheticText)), "matter-prefill-input",
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        h.Ai.Verify(a => a.ExecutePlaybookAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never, "task 065 — no node-engine call");
    }

    [Fact]
    public async Task AnalyzeFiles_ActionBound_AiDisabled_ReturnsTheExistingExceptionEmpty_Task065()
    {
        // With AI off the facade is not registered. The removed engine path surfaced RequireAi()'s
        // message as EXCEPTION: ...; the Action path now does the same.
        var h = new Harness(actionId: Guid.NewGuid());

        var result = await h.Service(withAi: false).AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.DebugRawAiResponse.Should().StartWith("EXCEPTION: Matter pre-fill requires AI features.");
        result.PreFilledFields.Should().BeEmpty();
    }

    // ─── (c) NFR-07 binding — 45s timeout invariant pinned in source ─────────────────────

    [Fact]
    public void MatterPreFillService_PreservesFortyFiveSecondTimeout_NFR07()
    {
        // NFR-07 BINDING: the pre-fill flow's 45-second timeout MUST NOT change. The
        // cutover only touches the internal playbook-ID resolution mechanism. We pin the
        // textual contract by reading the source file and asserting the timeout literal
        // is present. This is intentionally brittle — any change to the timeout MUST
        // be a deliberate, reviewed action that updates this test alongside the source.
        var sourcePath = LocateMatterPreFillServiceSource();
        var source = File.ReadAllText(sourcePath);
        source.Should().Contain("TimeSpan.FromSeconds(45)",
            "NFR-07 BINDING — pre-fill flow 45s timeout invariant MUST be preserved");
    }

    // ─── (d) Source-text invariants — no hardcoded playbook id ────────────────────────────

    [Fact]
    public void MatterPreFillService_Source_DoesNotContainHardcodedMatterPreFillGuid()
    {
        // FR-05 task 016 acceptance (still binding): the hardcoded 2d660cad-... GUID MUST
        // NOT appear in executable code (migration-history comments are allowed).
        var source = File.ReadAllText(LocateMatterPreFillServiceSource());
        source.Should().NotContain("Guid.Parse(\"2d660cad-d418-f111-8343-7ced8d1dc988\")",
            "FR-05 task 016 — hardcoded 'Create New Matter Pre-Fill' GUID MUST be removed " +
            "from executable code (migration history comments are allowed)");
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────────────────

    private static IFormFileCollection Upload()
    {
        var bytes = Encoding.UTF8.GetBytes("synthetic upload bytes");
        return new FormFileCollection { new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", "synthetic.pdf") };
    }

    private sealed class Harness
    {
        public const string SyntheticText = "Synthetic engagement letter for a matter.";

        private readonly Mock<ITextExtractor> _textExtractor = new();

        public Harness(Guid? actionId, string? extractedText = SyntheticText)
        {
            _textExtractor.Setup(t => t.IsSupported(It.IsAny<string>())).Returns(true);
            _textExtractor
                .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TextExtractionResult { Success = extractedText is not null, Text = extractedText });
            Routing
                .Setup(r => r.ResolveActionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(actionId);
        }

        public Mock<IConsumerRoutingService> Routing { get; } = new();

        public Mock<IWorkspacePrefillAi> Ai { get; } = new();

        public ListLogger Logger { get; } = new();

        public DefaultHttpContext HttpContext { get; } = new() { TraceIdentifier = "trace-065" };

        public MatterPreFillService Service(bool withAi = true) =>
            new(_textExtractor.Object, Routing.Object, Logger, withAi ? Ai.Object : null);

        public void VerifyNoAiCall()
        {
            Ai.Verify(a => a.ExecutePlaybookAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
                Times.Never, "task 065 — no node-engine call");
            Ai.Verify(a => a.RunPrefillActionAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Never, "no Action is run");
        }
    }

    private sealed class ListLogger : ILogger<MatterPreFillService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    private static string LocateMatterPreFillServiceSource()
    {
        // Resolve from the test assembly's parent directory tree. The test project lives
        // at tests/unit/Sprk.Bff.Api.Tests; the source lives at
        // src/server/api/Sprk.Bff.Api/Services/Workspace/MatterPreFillService.cs.
        var assemblyPath = typeof(MatterPreFillServiceTests).Assembly.Location;
        var dir = new DirectoryInfo(Path.GetDirectoryName(assemblyPath)!);

        // Walk up to the repo root (the worktree directory contains both `src` and `tests`).
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "server")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("repo root must be locatable from the test assembly path");
        var source = Path.Combine(
            dir!.FullName,
            "src", "server", "api", "Sprk.Bff.Api",
            "Services", "Workspace", "MatterPreFillService.cs");
        File.Exists(source).Should().BeTrue($"MatterPreFillService.cs must exist at '{source}'");
        return source;
    }
}
