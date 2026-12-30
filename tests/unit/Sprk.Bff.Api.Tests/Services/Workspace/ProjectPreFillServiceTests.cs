using System.Reflection;
using System.Security.Claims;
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

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty(ProjectPreFillService.NotConfiguredReasonCode),
            "the response stays the empty result; only the not-serialized OutcomeCode names why (mcp-r3 task 023)");
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning
                && e.Message.Contains(ProjectPreFillService.NotConfiguredReasonCode, StringComparison.Ordinal),
            "the stable not-configured reason code is the logged outcome");
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeFiles_AiDisabled_ReturnsTheNotConfiguredEmpty_AndCallsNoAi()
    {
        // With AI off the facade is not registered. Until mcp-r3 task 023 fix round 1 this was the EXCEPTION empty (so the Copilot job
        // reported a failure); it is now the same not-configured code as a Binding with no Action. The route's answer is the same 200 empty.
        var h = new Harness(actionId: Guid.NewGuid());

        var result = await h.Service(withAi: false).AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty(ProjectPreFillService.NotConfiguredReasonCode));
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("AI features are disabled", StringComparison.Ordinal));
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeStagedFiles_TheAiCallThrows_LogsTheExceptionTypeOnly_NotTheMessageNorTheException()
    {
        // ADR-015 / owner rule 2026-12-13: no content in pre-fill logs. An AI error can echo its input (a content-filter error does).
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SENTINEL-EXCEPTION-021 the model echoed the document"));

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [StagedOf("synthetic.docx", UploadBytes)], "trace-021", CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty("EXCEPTION"), "the response code is unchanged");
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("InvalidOperationException", StringComparison.Ordinal));
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-EXCEPTION-021", StringComparison.Ordinal));
        h.Logger.Entries.Should().OnlyContain(e => e.Exception == null, "the exception object (message and stack) is never handed to the logger");
    }

    [Fact]
    public async Task AnalyzeFiles_NoExtractableText_ReturnsEmpty_AndResolvesNothing_Task065()
    {
        var h = new Harness(actionId: Guid.NewGuid(), extractedText: null);

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty("NO_TEXT"));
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

    [Fact]
    public async Task AnalyzeFiles_ActionBound_PassesTheTidClaimAndTraceIdentifierToTheAction()
    {
        // Characterises what the route adapts before delegating (mcp-r3 task 021).
        var h = new Harness(actionId: Guid.NewGuid());
        h.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("http://schemas.microsoft.com/identity/claims/tenantid", "tenant-021")]));
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonSerializer.SerializeToElement(new { projectName = "Synthetic Project" }));

        await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        h.Ai.Verify(a => a.RunPrefillActionAsync(
                ConsumerTypes.ProjectPreFill, It.IsAny<string>(), "project-prefill-input", "tenant-021", "trace-065", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task AnalyzeFiles_ActionTimesOut_ReturnsEmpty_AndLogsTheTimeout()
    {
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty("TIMEOUT"));
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning
            && e.Message.StartsWith("Linear Project Prefill request timed out after 45s.", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateFiles_RefusedFiles_ReturnsTheExistingMessages()
    {
        var files = new FormFileCollection
        {
            FormFileOf("empty.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", length: 0),
            FormFileOf("big.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", length: (10 * 1024 * 1024) + 1),
            FormFileOf("photo.png", "image/png", length: 5),
            FormFileOf("spoofed.pdf", "text/html", length: 5),
        };

        var errors = ProjectPreFillService.ValidateFiles(files);

        errors.Should().Equal(
            "File 'empty.docx' is empty.",
            $"File 'big.xlsx' exceeds the maximum allowed size of 10 MB ({10L:F1} MB uploaded).", // F1 follows the current culture, as the route does
            "File 'photo.png' has unsupported type '.png'. Only PDF, DOCX, XLSX, and EML files are accepted.",
            "File 'spoofed.pdf' has unsupported Content-Type 'text/html'.");
        ProjectPreFillService.ValidateFiles(new FormFileCollection()).Should().Equal("At least one file must be uploaded.");
    }

    // ─── (e) Staged-files entry point (mcp-r3 task 021) ─────────────────────────────────
    // Every test below builds the service with no HttpContext and no IHttpContextAccessor: the entry point
    // the Copilot pre-fill job (task 023) calls must run in a job scope with no request (ADR-052).

    [Fact]
    public async Task AnalyzeStagedFiles_SameBytesAsTheRoute_ReturnsTheSameResponse_AndPassesTenantAndTrace()
    {
        var aiOutput = JsonSerializer.SerializeToElement(new
        {
            projectName = "Synthetic Project",
            projectTypeName = "Synthetic Type",
            description = "Synthetic description",
            confidence = 0.7,
        });
        var route = new Harness(actionId: Guid.NewGuid());
        route.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "tenant-021")]));
        route.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(aiOutput);
        var staged = new Harness(actionId: Guid.NewGuid());
        staged.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(aiOutput);

        var viaRoute = await route.Service().AnalyzeFilesAsync(Upload(), "user-1", route.HttpContext, CancellationToken.None);
        var viaStaged = await staged.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [StagedOf("synthetic.docx", UploadBytes)], "trace-065", CancellationToken.None);

        viaStaged.Should().BeEquivalentTo(viaRoute);
        viaStaged.ProjectName.Should().Be("Synthetic Project");
        staged.ExtractorInputs.Should().BeEquivalentTo(route.ExtractorInputs, o => o.WithStrictOrdering());
        staged.ExtractorInputs.Should().ContainSingle().Which.Bytes.Should().Equal(UploadBytes);
        staged.Ai.Verify(a => a.RunPrefillActionAsync(
                ConsumerTypes.ProjectPreFill, It.Is<string>(t => t.Contains(Harness.SyntheticText)), "project-prefill-input",
                "tenant-021", "trace-065", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("not-configured")]
    [InlineData("no-text")]
    [InlineData("timeout")]
    public async Task AnalyzeStagedFiles_NotConfiguredNoTextOrTimeout_ReturnsEmpty_AndLogsTheOutcome(string outcome)
    {
        var h = new Harness(
            actionId: outcome == "not-configured" ? null : Guid.NewGuid(),
            extractedText: outcome == "no-text" ? null : Harness.SyntheticText);
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [StagedOf("synthetic.docx", UploadBytes)], "trace-021", CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty(outcome switch { "not-configured" => ProjectPreFillService.NotConfiguredReasonCode, "no-text" => "NO_TEXT", _ => "TIMEOUT" }));
        var expectedLog = outcome switch
        {
            "not-configured" => ProjectPreFillService.NotConfiguredReasonCode,
            "no-text" => "No text could be extracted from any uploaded files.",
            _ => "Linear Project Prefill request timed out after 45s.",
        };
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(expectedLog, StringComparison.Ordinal));
        if (outcome != "timeout")
        {
            h.VerifyNoAiCall();
        }
    }

    [Theory]
    [InlineData("success")]
    [InlineData("parse-failed-prose")]
    [InlineData("parse-failed-wrong-type")]
    public async Task AnalyzeStagedFiles_AnyOutcome_LogsNoFileNameAndNoExtractedText(string outcome)
    {
        // ADR-015 / NFR-05: the job's logs carry ids, counts and lengths, never a file name, document text or model output
        // (which echoes the document). parse-failed-prose is the model answering with text that is not an object;
        // parse-failed-wrong-type is an object whose projectName is not a string.
        var h = new Harness(actionId: Guid.NewGuid(), extractedText: "SENTINEL-TEXT-021-9c1d confidential project brief");
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiOutputFor(outcome));

        await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [StagedOf("SENTINEL-FILE-021-7f3a.docx", UploadBytes)], "trace-021", CancellationToken.None);

        h.Logger.Entries.Should().NotBeEmpty();
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-FILE-021", StringComparison.Ordinal));
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-TEXT-021", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("parse-failed-prose", "text", "$")]
    [InlineData("parse-failed-wrong-type", "object", "$.projectName")]
    public async Task AnalyzeStagedFiles_UnparseableResponse_LogsLengthShapeAndParsePosition_AndStillReturnsEmpty(
        string outcome, string expectedShape, string expectedPath)
    {
        // The parse-failure log stays useful without content: how long the response was, whether it looked like an
        // object, and where the parse stopped. The caller's empty response is unchanged.
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiOutputFor(outcome));

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [StagedOf("synthetic.docx", UploadBytes)], "trace-021", CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty("PARSE_FAILED"));
        var failure = h.Logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("Failed to parse AI JSON response", StringComparison.Ordinal)).Subject;
        failure.Message.Should().Contain("ResponseLength=").And.Contain($"ResponseShape={expectedShape}")
            .And.Contain($"ErrorPath={expectedPath}").And.Contain("ErrorLine=").And.Contain("ErrorBytePosition=").And.Contain("RequestId=");
    }

    /// <summary>What the bound Action returns for a sentinel case; the failing variants carry the sentinel.</summary>
    private static JsonElement AiOutputFor(string outcome) => outcome switch
    {
        "parse-failed-prose" => JsonSerializer.SerializeToElement("SENTINEL-TEXT-021-9c1d the model answered in prose"),
        "parse-failed-wrong-type" => JsonSerializer.SerializeToElement(new { projectName = 123, description = "SENTINEL-TEXT-021-9c1d" }),
        _ => JsonSerializer.SerializeToElement(new { projectName = "Synthetic Project", confidence = 0.5 }),
    };

    [Fact]
    public void AnalyzeStagedFilesAsync_Signature_TakesNoHttpContextNoFormFilesAndNoToken()
    {
        var method = typeof(ProjectPreFillService).GetMethod(nameof(ProjectPreFillService.AnalyzeStagedFilesAsync))!;

        method.GetParameters().Select(p => p.ParameterType).Should().Equal(
            typeof(string), typeof(string), typeof(IReadOnlyList<PreFillStagedFile>), typeof(string), typeof(CancellationToken));
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────────────────

    private static IFormFileCollection Upload()
    {
        var bytes = Encoding.UTF8.GetBytes("synthetic upload bytes");
        return new FormFileCollection { new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", "synthetic.docx") };
    }

    private static readonly byte[] UploadBytes = Encoding.UTF8.GetBytes("synthetic upload bytes");

    private static PreFillStagedFile StagedOf(string fileName, byte[] bytes) =>
        new(fileName, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", bytes);

    private static FormFile FormFileOf(string fileName, string contentType, long length) =>
        new(Stream.Null, 0, length, "files", fileName) { Headers = new HeaderDictionary(), ContentType = contentType };

    private sealed class Harness
    {
        public const string SyntheticText = "Synthetic brief for a project.";

        private readonly Mock<ITextExtractor> _textExtractor = new();

        public Harness(Guid? actionId, string? extractedText = SyntheticText)
        {
            _textExtractor.Setup(t => t.IsSupported(It.IsAny<string>())).Returns(true);
            _textExtractor
                .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<Stream, string, CancellationToken>((stream, fileName, _) =>
                {
                    using var copy = new MemoryStream();
                    stream.CopyTo(copy);
                    ExtractorInputs.Add((fileName, copy.ToArray()));
                })
                .ReturnsAsync(new TextExtractionResult { Success = extractedText is not null, Text = extractedText });
            Routing
                .Setup(r => r.ResolveActionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(actionId);
        }

        public Mock<IConsumerRoutingService> Routing { get; } = new();

        public Mock<IWorkspacePrefillAi> Ai { get; } = new();

        public ListLogger Logger { get; } = new();

        public DefaultHttpContext HttpContext { get; } = new() { TraceIdentifier = "trace-065" };

        /// <summary>The file name and bytes the text extractor was given, per call.</summary>
        public List<(string FileName, byte[] Bytes)> ExtractorInputs { get; } = [];

        public ProjectPreFillService Service(bool withAi = true) => new(_textExtractor.Object, Routing.Object, Logger, withAi ? Ai.Object : null);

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
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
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
