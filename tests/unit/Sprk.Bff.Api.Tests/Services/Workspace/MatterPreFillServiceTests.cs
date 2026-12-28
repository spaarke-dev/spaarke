using System.Reflection;
using System.Security.Claims;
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
    public async Task AnalyzeFiles_AiDisabled_ReturnsTheNotConfiguredEmpty_AndCallsNoAi()
    {
        // With AI off the facade is not registered. Until mcp-r3 task 023 fix round 1 this surfaced RequireAi()'s message as
        // "EXCEPTION: ..." (so the Copilot job reported a failure); it is now the same not-configured code as a Binding with no
        // Action. The route's HTTP answer is the same 200 empty response; DebugRawAiResponse is read by no client.
        var h = new Harness(actionId: Guid.NewGuid());

        var result = await h.Service(withAi: false).AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.DebugRawAiResponse.Should().StartWith($"{MatterPreFillService.NotConfiguredReasonCode}: ");
        result.PreFilledFields.Should().BeEmpty();
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("AI features are disabled", StringComparison.Ordinal));
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeFiles_ActionBound_PassesTheTidClaimAndTraceIdentifierToTheAction()
    {
        // Characterises what the route adapts before delegating (mcp-r3 task 021): the tenant comes
        // from the tid claim and the correlation id from HttpContext.TraceIdentifier.
        var h = new Harness(actionId: Guid.NewGuid());
        h.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "tenant-021")]));
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonSerializer.SerializeToElement(new { matterName = "Synthetic Matter" }));

        await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        h.Ai.Verify(a => a.RunPrefillActionAsync(
                ConsumerTypes.MatterPreFill, It.IsAny<string>(), "matter-prefill-input", "tenant-021", "trace-065", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task AnalyzeFiles_ActionTimesOut_ReturnsTheTimeoutEmpty()
    {
        // The 45 s cap cancels the linked token; the Action surfaces that as OperationCanceledException
        // while the caller's token is still live. Simulated without waiting 45 s.
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var result = await h.Service().AnalyzeFilesAsync(Upload(), "user-1", h.HttpContext, CancellationToken.None);

        result.DebugRawAiResponse.Should().Be("TIMEOUT: linear prefill timed out after 45s");
        result.PreFilledFields.Should().BeEmpty();
        result.Confidence.Should().Be(0);
    }

    [Fact]
    public void ValidateFiles_RefusedFiles_ReturnsTheExistingMessages()
    {
        // Characterises the Console route's 400 messages, which must not change when the per-file rule
        // is shared with ValidateStagedFiles (mcp-r3 task 021).
        var files = new FormFileCollection
        {
            FormFileOf("empty.pdf", "application/pdf", length: 0),
            FormFileOf("big.pdf", "application/pdf", length: (10 * 1024 * 1024) + 1),
            FormFileOf("notes.txt", "text/plain", length: 5),
            FormFileOf("spoofed.pdf", "image/png", length: 5),
            FormFileOf("ok.eml", "message/rfc822", length: 5),
            FormFileOf("noheader.docx", "", length: 5),
        };

        var errors = MatterPreFillService.ValidateFiles(files);

        errors.Should().Equal(
            "File 'empty.pdf' is empty.",
            $"File 'big.pdf' exceeds the maximum allowed size of 10 MB ({10L:F1} MB uploaded).", // F1 follows the current culture, as the route does
            "File 'notes.txt' has unsupported type '.txt'. Only PDF, DOCX, XLSX, and EML files are accepted.",
            "File 'spoofed.pdf' has unsupported Content-Type 'image/png'.");
        MatterPreFillService.ValidateFiles(new FormFileCollection()).Should().Equal("At least one file must be uploaded.");
    }

    // ─── (b3) Staged-files entry point (mcp-r3 task 021) ─────────────────────────────────
    // Every test below builds the service with no HttpContext and no IHttpContextAccessor: the entry point
    // the Copilot pre-fill job (task 023) calls must run in a job scope with no request (ADR-052).

    [Fact]
    public async Task AnalyzeStagedFiles_SameBytesAsTheRoute_ReturnsTheSameResponse_AndPassesTenantAndTrace()
    {
        var aiOutput = JsonSerializer.SerializeToElement(new
        {
            matterName = "Synthetic Matter",
            practiceAreaName = "Synthetic Area",
            matterDescription = "Synthetic description",
            confidence = 0.8,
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
            "tenant-021", "oid-1", [StagedOf("synthetic.pdf", "application/pdf", UploadBytes)], "trace-065", CancellationToken.None);

        viaStaged.Should().BeEquivalentTo(viaRoute);
        viaStaged.MatterName.Should().Be("Synthetic Matter");
        staged.ExtractorInputs.Should().BeEquivalentTo(route.ExtractorInputs, o => o.WithStrictOrdering());
        staged.ExtractorInputs.Should().ContainSingle().Which.Bytes.Should().Equal(UploadBytes);
        staged.Ai.Verify(a => a.RunPrefillActionAsync(
                ConsumerTypes.MatterPreFill, It.Is<string>(t => t.Contains(Harness.SyntheticText)), "matter-prefill-input",
                "tenant-021", "trace-065", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeStagedFiles_NoActionBound_ReturnsNotConfigured_AndCallsNoAi(bool bindingHasEmptyGuid)
    {
        var h = new Harness(actionId: bindingHasEmptyGuid ? Guid.Empty : null);

        var result = await h.Service().AnalyzeStagedFilesAsync("tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.DebugRawAiResponse.Should().Be(
            "ACTION_NOT_CONFIGURED: no Action bound to an enabled sprk_playbookconsumer row for consumerType 'matter-pre-fill'");
        result.PreFilledFields.Should().BeEmpty();
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeStagedFiles_NoExtractableText_ReturnsNoText_AndResolvesNothing()
    {
        var h = new Harness(actionId: Guid.NewGuid(), extractedText: null);

        var result = await h.Service().AnalyzeStagedFilesAsync("tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.DebugRawAiResponse.Should().Be("NO_TEXT: could not extract text from uploaded files");
        h.Routing.Verify(
            r => r.ResolveActionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        h.VerifyNoAiCall();
    }

    [Fact]
    public async Task AnalyzeStagedFiles_ActionTimesOut_ReturnsTheTimeoutEmpty()
    {
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var result = await h.Service().AnalyzeStagedFilesAsync("tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.DebugRawAiResponse.Should().Be("TIMEOUT: linear prefill timed out after 45s");
        result.PreFilledFields.Should().BeEmpty();
    }

    [Theory]
    [InlineData("success")]
    [InlineData("not-configured")]
    [InlineData("timeout")]
    [InlineData("parse-failed-prose")]
    [InlineData("parse-failed-truncated")]
    [InlineData("parse-failed-no-fields")]
    [InlineData("document-type")]
    public async Task AnalyzeStagedFiles_AnyOutcome_LogsNoFileNameAndNoExtractedText(string outcome)
    {
        // ADR-015 / NFR-05: the job's logs carry ids, counts and lengths, never a file name, document text or model output
        // (which echoes the document). The parse-failed-* outcomes are the model answering in prose, truncated
        // mid-string, and with an object that holds no pre-fill field; document-type is the entity format whose
        // documentType value echoes the document.
        const string sentinelFile = "SENTINEL-FILE-021-7f3a.pdf";
        const string sentinelText = "SENTINEL-TEXT-021-9c1d confidential engagement terms";
        var h = new Harness(actionId: outcome == "not-configured" ? null : Guid.NewGuid(), extractedText: sentinelText);
        var run = h.Ai.Setup(a => a.RunPrefillActionAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()));
        if (outcome == "timeout")
        {
            run.ThrowsAsync(new OperationCanceledException());
        }
        else
        {
            run.ReturnsAsync(AiOutputFor(outcome));
        }

        await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [StagedOf(sentinelFile, "application/pdf", UploadBytes)], "trace-021", CancellationToken.None);

        h.Logger.Entries.Should().NotBeEmpty();
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-FILE-021", StringComparison.Ordinal));
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-TEXT-021", StringComparison.Ordinal));
        h.Logger.Entries.Should().Contain(e => e.Message.Contains("UserId=oid-1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("parse-failed-prose", "text", "json-error", "PARSE_FAILED")]
    [InlineData("parse-failed-truncated", "object-unterminated", "json-error", "PARSE_FAILED")]
    // Fix round 1 (mcp-r3 task 023): a well-formed object with no pre-fill field is NO_FIELDS (the project service's "nothing found"),
    // not PARSE_FAILED. This row used to pin the asymmetry (PARSE_FAILED).
    [InlineData("parse-failed-no-fields", "object", "no-fields", "NO_FIELDS")]
    public async Task AnalyzeStagedFiles_UnparseableResponse_LogsLengthShapeAndParseStep_AndReturnsItsCode(
        string outcome, string expectedShape, string expectedDirectParse, string expectedCode)
    {
        // The parse-failure log stays useful without content: how long the response was, whether it looked like JSON,
        // which step failed and where. Truncated or non-JSON stays PARSE_FAILED; well-formed with no field is NO_FIELDS.
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiOutputFor(outcome));

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.DebugRawAiResponse.Should().StartWith($"{expectedCode}: ");
        var failure = h.Logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("AI response could not be parsed by any method", StringComparison.Ordinal)).Subject;
        failure.Message.Should().Contain("ResponseLength=").And.Contain($"ResponseShape={expectedShape}")
            .And.Contain($"DirectParse={expectedDirectParse}").And.Contain("RequestId=");
        if (expectedDirectParse == "json-error")
        {
            h.Logger.Entries.Should().Contain(e => e.Message.Contains("Direct JSON deserialization failed", StringComparison.Ordinal)
                && e.Message.Contains("ErrorLine=") && e.Message.Contains("ErrorBytePosition=") && e.Message.Contains("ErrorPath="));
        }
    }

    [Theory]
    [InlineData("\"SENTINEL-TEXT-021-9c1d the model answered with a bare string\"")]
    [InlineData("[\"SENTINEL-TEXT-021-9c1d\",\"y\"]")]
    [InlineData("{\"rawResponse\":\"[\\\"SENTINEL-TEXT-021-9c1d\\\"]\"}")]
    [InlineData("{\"rawResponse\":\"\\\"SENTINEL-TEXT-021-9c1d\\\"\"}")]
    public async Task AnalyzeStagedFiles_ResponseRootIsAStringOrArray_ReturnsParseFailed_NotAnException(string responseJson)
    {
        // TryGetProperty throws InvalidOperationException on a root that is not an object (both the rawResponse unwrap and the
        // entity-extraction format called it unguarded), which surfaced as EXCEPTION. A non-object answer is unparseable: PARSE_FAILED.
        var h = new Harness(actionId: Guid.NewGuid());
        using var doc = JsonDocument.Parse(responseJson);
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(doc.RootElement.Clone());

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.DebugRawAiResponse.Should().StartWith("PARSE_FAILED: ");
        result.PreFilledFields.Should().BeEmpty();
        h.Logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        h.Logger.Entries.Should().Contain(e => e.Message.Contains("AI response could not be parsed by any method", StringComparison.Ordinal)
            && e.Message.Contains("ResponseShape=", StringComparison.Ordinal));
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-TEXT-021", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnalyzeStagedFiles_TheAiCallThrows_LogsTheExceptionTypeOnly_NotTheMessageNorTheException()
    {
        // ADR-015 / owner rule 2026-12-13: no content in pre-fill logs. An AI error can echo its input (a content-filter error does).
        // The response code is unchanged (EXCEPTION).
        var h = new Harness(actionId: Guid.NewGuid());
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SENTINEL-EXCEPTION-021 the model echoed the document"));

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.DebugRawAiResponse.Should().StartWith("EXCEPTION: ", "the response code is unchanged");
        h.Logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("InvalidOperationException", StringComparison.Ordinal));
        h.Logger.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-EXCEPTION-021", StringComparison.Ordinal));
        h.Logger.Entries.Should().OnlyContain(e => e.Exception == null, "the exception object (message and stack) is never handed to the logger");
    }

    [Theory]
    [InlineData("42")]
    [InlineData("{\"kind\":\"nda\"}")]
    [InlineData("[\"nda\"]")]
    [InlineData("true")]
    [InlineData("null")]
    public async Task AnalyzeStagedFiles_EntityFormatWithNonStringDocumentType_ParsesTheFields_NotAnException(string documentTypeJson)
    {
        // A well-formed response whose documentType is not a string is the model's quirk, not a failure: the type is
        // treated as absent and the entity fields still pre-fill. (JsonElement.GetString throws on a non-string.)
        var h = new Harness(actionId: Guid.NewGuid());
        using var doc = JsonDocument.Parse(
            "{\"documentType\":" + documentTypeJson + ",\"entities\":[{\"name\":\"Matter Name\",\"value\":\"Synthetic Matter\"}]}");
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(doc.RootElement.Clone());

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.MatterName.Should().Be("Synthetic Matter");
        result.DebugRawAiResponse.Should().StartWith("OK: ");
        h.Logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        h.Logger.Entries.Should().Contain(e => e.Message.Contains("DocumentTypePresent=False", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("entities", "[\"x\",42,{\"name\":\"Matter Name\",\"value\":\"Synthetic Matter\"}]")]
    [InlineData("keyValuePairs", "[null,[\"k\"],{\"key\":\"Matter Name\",\"value\":\"Synthetic Matter\"}]")]
    public async Task AnalyzeStagedFiles_EntityFormatWithNonObjectListElements_SkipsThem_AndParsesTheRest(string list, string elementsJson)
    {
        // JsonElement.TryGetProperty throws on a non-object element; such elements are the model's quirk and are skipped.
        var h = new Harness(actionId: Guid.NewGuid());
        using var doc = JsonDocument.Parse("{\"documentType\":\"nda\",\"" + list + "\":" + elementsJson + "}");
        h.Ai.Setup(a => a.RunPrefillActionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(doc.RootElement.Clone());

        var result = await h.Service().AnalyzeStagedFilesAsync(
            "tenant-021", "oid-1", [SyntheticStaged()], "trace-021", CancellationToken.None);

        result.MatterName.Should().Be("Synthetic Matter");
        result.DebugRawAiResponse.Should().StartWith("OK: ");
        h.Logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    /// <summary>What the bound Action returns for a <c>AnalyzeStagedFiles_*</c> sentinel case; every variant carries the sentinel.</summary>
    private static JsonElement AiOutputFor(string outcome) => outcome switch
    {
        // The facade's rawResponse envelope around text that is not JSON.
        "parse-failed-prose" => JsonSerializer.SerializeToElement(new { rawResponse = "SENTINEL-TEXT-021-9c1d the model answered in prose" }),
        // The envelope around JSON cut off inside a string value.
        "parse-failed-truncated" => JsonSerializer.SerializeToElement(new { rawResponse = "{\"matterName\": \"SENTINEL-TEXT-021-9c1d unfini" }),
        // A well-formed object with no pre-fill field.
        "parse-failed-no-fields" => JsonSerializer.SerializeToElement(new { note = "SENTINEL-TEXT-021-9c1d" }),
        // Entity extraction format whose documentType value echoes the document.
        "document-type" => JsonSerializer.SerializeToElement(new
        {
            documentType = "SENTINEL-TEXT-021-9c1d",
            entities = new[] { new { name = "Matter Name", value = "Synthetic Matter" } },
        }),
        _ => JsonSerializer.SerializeToElement(new { matterName = "Synthetic Matter", confidence = 0.5 }),
    };

    [Fact]
    public void AnalyzeStagedFilesAsync_Signature_TakesNoHttpContextNoFormFilesAndNoToken()
    {
        var method = typeof(MatterPreFillService).GetMethod(nameof(MatterPreFillService.AnalyzeStagedFilesAsync))!;

        method.GetParameters().Select(p => p.ParameterType).Should().Equal(
            typeof(string), typeof(string), typeof(IReadOnlyList<PreFillStagedFile>), typeof(string), typeof(CancellationToken));
        method.GetParameters().Select(p => p.Name).Should().NotContain(n => n!.Contains("token", StringComparison.OrdinalIgnoreCase)
            && n != "cancellationToken");
    }

    [Fact]
    public void ValidateStagedFiles_RefusedFiles_UseTheRouteRules_AndTheRouteMessages()
    {
        var big = new byte[(10 * 1024 * 1024) + 1];
        var staged = new[]
        {
            StagedOf("empty.pdf", "application/pdf", []),
            StagedOf("big.pdf", "application/pdf", big),
            StagedOf("notes.txt", "text/plain", UploadBytes),
            StagedOf("spoofed.pdf", "image/png", UploadBytes),
            StagedOf("ok.eml", "message/rfc822", UploadBytes),
            StagedOf("noheader.docx", "", UploadBytes),
            StagedOf("exactly-10mb.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", new byte[10 * 1024 * 1024]),
        };
        var asUploads = new FormFileCollection();
        asUploads.AddRange(staged.Select(s => FormFileOf(s.FileName, s.ContentType, s.Content.Length)));

        var problems = PreFillStagedFile.ValidateStagedFiles(staged);

        problems.Select(p => (p.Index, p.Refusal)).Should().Equal(
            (0, PreFillFileRefusal.Empty),
            (1, PreFillFileRefusal.TooLarge),
            (2, PreFillFileRefusal.TypeNotAllowed),
            (3, PreFillFileRefusal.ContentTypeNotAllowed));
        problems.Select(p => p.Message).Should().Equal(MatterPreFillService.ValidateFiles(asUploads),
            "one rule for the Console route and Copilot");
        PreFillStagedFile.ValidateStagedFiles([]).Should().BeEmpty("set-level rules (at least one, at most five, 30 MB) are the caller's");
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

    private static readonly byte[] UploadBytes = Encoding.UTF8.GetBytes("synthetic upload bytes");

    private static PreFillStagedFile StagedOf(string fileName, string contentType, byte[] bytes) => new(fileName, contentType, bytes);

    private static PreFillStagedFile SyntheticStaged() => StagedOf("synthetic.pdf", "application/pdf", UploadBytes);

    private static FormFile FormFileOf(string fileName, string contentType, long length) =>
        new(Stream.Null, 0, length, "files", fileName) { Headers = new HeaderDictionary(), ContentType = contentType };

    private sealed class Harness
    {
        public const string SyntheticText = "Synthetic engagement letter for a matter.";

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
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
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
