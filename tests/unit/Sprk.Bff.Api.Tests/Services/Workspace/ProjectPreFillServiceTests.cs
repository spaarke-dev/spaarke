using System.Reflection;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Workspace;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Workspace;

/// <summary>
/// Unit tests for <see cref="ProjectPreFillService"/> — the Binding routing contract
/// (ai-architecture-redesign-r1 task 040) and the Action-only pre-fill path
/// (spaarke-ai-platform-consolidation-r1 task 065, FR-28).
///
/// <para>
/// Mirrors the test surface of <see cref="MatterPreFillServiceTests"/>:
/// </para>
/// <list type="bullet">
///   <item>Constructor injects <see cref="IConsumerRoutingService"/> — the ONLY
///         resolution source — and no playbook lookup or node-engine dependency.</item>
///   <item>The legacy typed-options config surface (WorkspaceOptions) is GONE from the
///         constructor and the service body (FR-P3-01 / NFR-08: no shims).</item>
///   <item>Source body calls <c>_consumerRouting.ResolveActionAsync(ConsumerTypes.ProjectPreFill, …)</c>
///         using the compile-time constant (code-review S-5 hardening).</item>
///   <item>A Binding with no Action returns the empty response, logs ACTION_NOT_CONFIGURED and
///         calls no AI (task 065); no extractable text still returns the empty response.</item>
///   <item>The 45-second timeout invariant (NFR-07 binding) remains in the source.</item>
/// </list>
///
/// <para>
/// Engine-versus-Action parity on recorded inputs lives in the seam test
/// <c>tests/integration/seam/Ai/EngineCallers/PrefillParityTests.cs</c>.
/// </para>
/// </summary>
public class ProjectPreFillServiceTests
{
    // ─── (a) FR-P3-01 — IConsumerRoutingService is the ONLY resolution source ────────────

    [Fact]
    public void ProjectPreFillService_Constructor_RequiresConsumerRoutingService_FRP301()
    {
        // FR-P3-01 — the sprk_playbookconsumer Binding routing table is the ONLY
        // playbook-resolution source, so IConsumerRoutingService MUST be a constructor
        // dependency (ADR-010 DI minimalism). The constant ConsumerTypes.ProjectPreFill
        // (compile-time typo defense per code-review S-5) is passed at the call site.
        var ctor = typeof(ProjectPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        var parameters = ctor.GetParameters();
        parameters.Should().Contain(p => p.ParameterType == typeof(IConsumerRoutingService),
            "FR-P3-01 — IConsumerRoutingService MUST be a constructor dependency " +
            "for sprk_playbookconsumer routing-table resolution");
    }

    [Fact]
    public void ProjectPreFillService_Constructor_HasNoPlaybookOrEngineDependency_Task065()
    {
        // Task 065 (FR-28): pre-fill runs only as the bound Action, so the playbook lookup that
        // fed the deleted node-engine path is gone, and the engine is never injected (ADR-013:
        // AI only through IWorkspacePrefillAi).
        var ctor = typeof(ProjectPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        ctor.GetParameters().Should().NotContain(
            p => p.ParameterType == typeof(IPlaybookLookupService)
                || p.ParameterType == typeof(IPlaybookOrchestrationService),
            "task 065 — pre-fill has no node-engine path left");
    }

    [Fact]
    public void ProjectPreFillService_Constructor_TakesNoStorageDependency_UploadsAreNeverStored()
    {
        // Task 227f: pre-fill extracts text in memory and stores nothing — the optional SPE staging container (configured
        // by no environment) was retired. A storage dependency coming back would mean uploads persisted somewhere again.
        var ctor = typeof(ProjectPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        ctor.GetParameters().Should().NotContain(
            p => p.ParameterType.Name == "SpeFileStore" || p.ParameterType.Name.EndsWith("SharePointEmbeddedOptions", StringComparison.Ordinal),
            "pre-fill uploads are never stored (task 227f)");
    }

    [Fact]
    public void ProjectPreFillService_Constructor_HasNoWorkspaceOptionsDependency_FRP301()
    {
        // FR-P3-01 hard cutover — the WorkspaceOptions typed-options fallback surface was
        // DELETED (NFR-08: no shims). The constructor MUST NOT carry any WorkspaceOptions
        // dependency; routing is the only source.
        var ctor = typeof(ProjectPreFillService)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single();

        ctor.GetParameters().Should().NotContain(
            p => p.ParameterType.FullName!.Contains("WorkspaceOptions"),
            "FR-P3-01 — the WorkspaceOptions config fallback was deleted; " +
            "the routing table is the ONLY playbook-resolution source");
    }

    // ─── (b) NFR-07 binding — 45s timeout invariant pinned in source ─────────────────────

    [Fact]
    public void ProjectPreFillService_PreservesFortyFiveSecondTimeout_NFR07()
    {
        // NFR-07 BINDING: the pre-fill flow's 45-second timeout MUST NOT change. The
        // cutover only touches the internal routing/lookup mechanism. Source-text check.
        var sourcePath = LocateProjectPreFillServiceSource();
        var source = File.ReadAllText(sourcePath);
        source.Should().Contain("TimeSpan.FromSeconds(45)",
            "NFR-07 BINDING — pre-fill flow 45s timeout invariant MUST be preserved");
    }

    // ─── (c) Source-text invariants — routing-only resolution ─────────────────────────────

    [Fact]
    public void ProjectPreFillService_Source_ResolvesActionViaConsumerRoutingOnly_FRP301()
    {
        // The service body MUST resolve the Binding's Action through
        // IConsumerRoutingService.ResolveActionAsync with the ConsumerTypes.ProjectPreFill
        // compile-time constant (NOT a literal string — code-review S-5 hardening), and MUST NOT
        // read any config fallback (FR-P3-01).
        var source = File.ReadAllText(LocateProjectPreFillServiceSource());
        source.Should().Contain("_consumerRouting",
            "service MUST hold an IConsumerRoutingService field");
        source.Should().Contain("ConsumerTypes.ProjectPreFill",
            "code-review S-5 — service MUST use the ConsumerTypes.ProjectPreFill constant, " +
            "not a literal string");
        source.Should().Contain(".ResolveActionAsync(",
            "service MUST resolve the bound Action through IConsumerRoutingService.ResolveActionAsync");
        source.Should().NotContain("_workspaceOptions",
            "FR-P3-01 — the WorkspaceOptions field was deleted with the config fallback");
        source.Should().NotContain("ProjectPreFillPlaybookId",
            "FR-P3-01 — no reference to the deleted config property may remain, " +
            "comments included (NFR-08 hard cutover)");
    }

    [Fact]
    public void ProjectPreFillService_Source_HasNoNodeEngineCall_Task065()
    {
        // Task 065 (FR-28, ADR-039): the node-engine fallback is deleted. The FR-07 ratchet keys
        // callers by outermost type, and WorkspacePrefillAi stays a caller for the AI summary
        // (WorkspaceAiService, r2), so this check is what keeps pre-fill off the engine.
        var source = File.ReadAllText(LocateProjectPreFillServiceSource());
        source.Should().NotContain("ExecutePlaybookAsync",
            "task 065 — project pre-fill must not call the node engine through the facade");
        source.Should().NotContain("ExtractFieldsViaPlaybookAsync",
            "task 065 — the engine path is deleted");
        source.Should().NotContain("PlaybookRunRequest",
            "task 065 — pre-fill builds no playbook run request");
    }

    // ─── (d) Behaviour — Action-only path (task 065) ─────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeFiles_NoActionBound_ReturnsEmpty_LogsNotConfigured_AndCallsNoAi_Task065(bool bindingHasEmptyGuid)
    {
        var h = new Harness(actionId: bindingHasEmptyGuid ? Guid.Empty : null);

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty(),
            "ProjectPreFillResponse has no reason field; the contract stays the plain empty result");
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning
                && e.Message.Contains(ProjectPreFillService.NotConfiguredReasonCode, StringComparison.Ordinal),
            "the stable not-configured reason code is the logged outcome");
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeFiles_NoExtractableText_ReturnsEmpty_AndResolvesNothing_Task065()
    {
        var h = new Harness(actionId: Guid.NewGuid(), extractedText: null);

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty());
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
                ConsumerTypes.ProjectPreFill, It.IsAny<string>(), "project-prefill-input", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonSerializer.SerializeToElement(new { projectName = "Synthetic Project", confidence = 0.7 }));

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.ProjectName.Should().Be("Synthetic Project");
        result.Confidence.Should().Be(0.7);
        result.PreFilledFields.Should().Equal("projectName");
        h.Ai.Verify(a => a.RunPrefillActionAsync(
                ConsumerTypes.ProjectPreFill, It.Is<string>(t => t.Contains(Harness.SyntheticText)), "project-prefill-input",
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        h.Ai.Verify(a => a.ExecutePlaybookAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never, "task 065 — no node-engine call");
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────────────────

    private static IFormFileCollection Upload()
    {
        var bytes = Encoding.UTF8.GetBytes("synthetic upload bytes");
        return new FormFileCollection { new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", "synthetic.docx") };
    }

    private sealed class Harness
    {
        public const string SyntheticText = "Synthetic brief for a project.";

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

        public ProjectPreFillService Service() => new(_textExtractor.Object, Routing.Object, Logger, Ai.Object);

        public void VerifyNoAiCall()
        {
            Ai.Verify(a => a.ExecutePlaybookAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
                Times.Never, "task 065 — no node-engine call");
            Ai.Verify(a => a.RunPrefillActionAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Never, "no Action is run");
        }
    }

    private sealed class ListLogger : ILogger<ProjectPreFillService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    private static string LocateProjectPreFillServiceSource()
    {
        var assemblyPath = typeof(ProjectPreFillServiceTests).Assembly.Location;
        var dir = new DirectoryInfo(Path.GetDirectoryName(assemblyPath)!);

        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "server")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("repo root must be locatable from the test assembly path");
        var source = Path.Combine(
            dir!.FullName,
            "src", "server", "api", "Sprk.Bff.Api",
            "Services", "Workspace", "ProjectPreFillService.cs");
        File.Exists(source).Should().BeTrue($"ProjectPreFillService.cs must exist at '{source}'");
        return source;
    }
}
