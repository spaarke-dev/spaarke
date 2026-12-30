using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Workspace;

/// <summary>
/// Service that orchestrates project AI pre-fill: extracts text from the uploaded files in memory,
/// runs the Action bound to the <c>project-pre-fill</c> Binding for structured project field extraction, and
/// returns a ProjectPreFillResponse.
/// </summary>
/// <remarks>
/// Follows the same pattern as MatterPreFillService but uses the project Action (ACT-024)
/// and returns ProjectPreFillResponse with project field names.
///
/// Per refined ADR-013 (2026-05-20, task 046), AI execution flows through the
/// <see cref="IWorkspacePrefillAi"/> public facade — no direct injection of
/// AI-internal orchestration types.
/// </remarks>
public sealed class ProjectPreFillService
{
    /// <summary>
    /// Stable reason code (logged as the outcome) for a <c>project-pre-fill</c> Binding that names no Action, or no
    /// enabled Binding at all. The response is the empty result; its <see cref="ProjectPreFillResponse.OutcomeCode"/> (not
    /// serialized) carries this code for the Copilot pre-fill job (mcp-r3 task 023).
    /// </summary>
    public const string NotConfiguredReasonCode = "ACTION_NOT_CONFIGURED";

    private readonly ITextExtractor _textExtractor;
    private readonly IConsumerRoutingService _consumerRouting;
    private readonly IWorkspacePrefillAi? _prefillAi;
    private readonly ILogger<ProjectPreFillService> _logger;

    // Pre-fill runs only as a prompted Action in request (spaarke-ai-platform-consolidation-r1
    // task 065, FR-28): the sprk_playbookconsumer Binding for ConsumerTypes.ProjectPreFill names
    // the Action (sprk_action), resolved through IConsumerRoutingService.ResolveActionAsync and
    // run through the IWorkspacePrefillAi.RunPrefillActionAsync PublicContracts facade (ADR-013 /
    // BFF §10 bullet 3). See MatterPreFillService for the parallel implementation — no AI-internal
    // primitive is injected into this CRUD service. The node-engine fallback is gone (ADR-039):
    // a Binding with no Action, or no enabled Binding, returns the empty response and logs
    // ACTION_NOT_CONFIGURED — the operator must bind the Action on the Binding row. Hardening
    // (code-review S-5): use the ConsumerTypes.ProjectPreFill compile-time constant — never a
    // literal string.
    //
    // FR-05 (chat-routing-redesign-r1 task 017 / Pattern A — historical): the prior
    // hardcoded "Create New Project Pre-Fill" playbook GUID
    // (fc343e9c-3460-f111-ab0b-7c1e521b425f) was removed in Phase 1.
    //
    // NFR-07 BINDING preserved: pre-fill flow signature, 45s timeout, useAiPrefill
    // consumer contract, and $choices output shape are unchanged.

    // File rules (size, extensions, content types) live in PreFillStagedFile, shared with
    // MatterPreFillService and the Copilot staged-files path (mcp-r3 task 021).

    private static readonly JsonSerializerOptions AiJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ProjectPreFillService(
        ITextExtractor textExtractor,
        IConsumerRoutingService consumerRouting,
        ILogger<ProjectPreFillService> logger,
        IWorkspacePrefillAi? prefillAi = null)
    {
        _textExtractor = textExtractor ?? throw new ArgumentNullException(nameof(textExtractor));
        _consumerRouting = consumerRouting ?? throw new ArgumentNullException(nameof(consumerRouting));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _prefillAi = prefillAi; // Nullable: AI feature flags may be disabled. RequireAi() throws at use site.
    }

    /// <summary>
    /// Returns the AI facade or throws if AI features are disabled. Project pre-fill has no
    /// non-AI fallback — when AI is disabled, the endpoint surface should treat the throw
    /// as the expected "feature disabled" signal (caller returns 503).
    /// </summary>
    private IWorkspacePrefillAi RequireAi() =>
        _prefillAi ?? throw new InvalidOperationException(
            "Project pre-fill requires AI features. Set 'Analysis:Enabled=true' AND 'DocumentIntelligence:Enabled=true' to enable.");

    /// <summary>
    /// Validates the uploaded files against size and type constraints.
    /// </summary>
    /// <remarks>The per-file rule is <see cref="PreFillStagedFile.ValidateStagedFiles"/>'s; the messages are the route's 400 text.</remarks>
    public static List<string> ValidateFiles(IFormFileCollection files) => PreFillStagedFile.ValidateFormFiles(files);

    /// <summary>
    /// Extracts text from uploaded files, runs the bound pre-fill Action for structured project
    /// field extraction, and returns a ProjectPreFillResponse. With no Action bound, returns the
    /// empty response (logged as <see cref="NotConfiguredReasonCode"/>) without calling AI.
    /// </summary>
    /// <remarks>
    /// The Console route's entry point. It adapts the request (uploads read into memory, the <c>tid</c> claim,
    /// <see cref="HttpContext.TraceIdentifier"/>) and delegates to <see cref="AnalyzeStagedFilesAsync"/>, so the
    /// route and the Copilot pre-fill job (mcp-r3 task 023) run one path.
    /// </remarks>
    public async Task<ProjectPreFillResponse> AnalyzeFilesAsync(
        IFormFileCollection files,
        string userId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var stagedFiles = await PreFillStagedFile.FromFormFilesAsync(files, cancellationToken);

        var tenantId = httpContext.User?.FindFirst("tid")?.Value
            ?? httpContext.User?.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;

        return await AnalyzeStagedFilesAsync(tenantId, userId, stagedFiles, httpContext.TraceIdentifier, cancellationToken);
    }

    /// <summary>
    /// Extracts text from files already in memory, runs the bound pre-fill Action for structured project field
    /// extraction, and returns a ProjectPreFillResponse. Needs no request, no user token and no
    /// <see cref="HttpContext"/>, so it runs inside a job handler scope (ADR-052; mcp-r3 task 023).
    /// With no extractable text, no Action bound (logged as <see cref="NotConfiguredReasonCode"/>), an AI
    /// timeout (45 s) or an AI failure, returns the empty response.
    /// </summary>
    /// <param name="tenantId">The caller's tenant id, for model-deployment resolution; null when unknown.</param>
    /// <param name="callerOid">The caller's opaque object id; logged as <c>UserId</c>, never resolved.</param>
    /// <param name="files">The files, checked by the caller (<see cref="PreFillStagedFile.ValidateStagedFiles"/>).</param>
    /// <param name="traceId">Correlation id carried to the Action's run context.</param>
    /// <param name="cancellationToken">The caller's token; the 45 s cap is linked to it.</param>
    /// <remarks>
    /// Logs carry the request id, counts, text lengths and the opaque caller id; no file name, no extracted text and no
    /// model output (ADR-015). An unparseable AI response is logged by length, shape (<c>object</c>,
    /// <c>object-unterminated</c>, <c>text</c>, …) and parse position only.
    /// </remarks>
    public async Task<ProjectPreFillResponse> AnalyzeStagedFilesAsync(
        string? tenantId,
        string callerOid,
        IReadOnlyList<PreFillStagedFile> files,
        string traceId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);

        var requestId = Guid.NewGuid();

        _logger.LogInformation(
            "Project AI pre-fill started. UserId={UserId}, FileCount={FileCount}, RequestId={RequestId}",
            callerOid, files.Count, requestId);

        var combinedText = await ExtractTextFromFilesAsync(files, requestId, cancellationToken);

        if (string.IsNullOrWhiteSpace(combinedText))
        {
            // Text extraction is off in this environment (NullTextExtractor): not configured, not "nothing found".
            if (PreFillStagedFile.NoneSupportedBy(_textExtractor, files))
            {
                _logger.LogWarning(
                    "Project pre-fill not configured: text extraction reads none of the uploaded file types. Outcome={Outcome}. RequestId={RequestId}",
                    NotConfiguredReasonCode, requestId);
                return ProjectPreFillResponse.Empty(NotConfiguredReasonCode);
            }

            _logger.LogWarning(
                "No text could be extracted from any uploaded files. Returning empty pre-fill. " +
                "RequestId={RequestId}",
                requestId);
            return ProjectPreFillResponse.Empty("NO_TEXT");
        }

        _logger.LogInformation(
            "Text extraction complete. TotalChars={TotalChars}. RequestId={RequestId}",
            combinedText.Length, requestId);

        // No facade was passed. DI always registers one (NullWorkspacePrefillAi when AI is off, handled where it throws below), so this is
        // the constructor's optional parameter only. The same answer as a Binding with no
        // Action (mcp-r3 task 023 fix round 1), so the Copilot job reports not_configured rather than a failure.
        if (_prefillAi is null)
        {
            _logger.LogWarning(
                "Project pre-fill not configured: AI features are disabled. Outcome={Outcome}. RequestId={RequestId}",
                NotConfiguredReasonCode, requestId);
            return ProjectPreFillResponse.Empty(NotConfiguredReasonCode);
        }

        // Task 065 (FR-28): the Action named on the project-pre-fill Binding is the only pre-fill
        // path (see MatterPreFillService). No Action bound (or no enabled Binding) is a
        // configuration gap, not an engine run.
        var actionId = await _consumerRouting
            .ResolveActionAsync(ConsumerTypes.ProjectPreFill, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (actionId is null || actionId.Value == Guid.Empty)
        {
            _logger.LogWarning(
                "Project pre-fill not configured: no Action bound for consumerType '{ConsumerType}'. " +
                "Outcome={Outcome}. RequestId={RequestId}",
                ConsumerTypes.ProjectPreFill, NotConfiguredReasonCode, requestId);
            return ProjectPreFillResponse.Empty(NotConfiguredReasonCode);
        }

        return await ExtractFieldsViaLinearAsync(combinedText, requestId, tenantId, traceId, cancellationToken);
    }

    /// <summary>
    /// Linear AI Consumer path for Project Prefill (R7 Wave 12 Phase D). Mirrors
    /// MatterPreFillService.ExtractFieldsViaLinearAsync: resolves + runs the bound Action via
    /// the <see cref="IWorkspacePrefillAi.RunPrefillActionAsync"/> PublicContracts facade
    /// (ADR-013 / BFF §10 bullet 3). Feeds the raw structured output through
    /// ParseAiResponse so wizard fallback logic is preserved.
    /// </summary>
    private async Task<ProjectPreFillResponse> ExtractFieldsViaLinearAsync(
        string documentText,
        Guid requestId,
        string? tenantId,
        string traceId,
        CancellationToken cancellationToken)
    {
        const int maxTextChars = 80_000;
        if (documentText.Length > maxTextChars)
        {
            _logger.LogDebug(
                "Truncating combined text from {Original} to {Truncated} chars. RequestId={RequestId}",
                documentText.Length, maxTextChars, requestId);
            documentText = documentText[..maxTextChars] + "\n\n[... content truncated ...]";
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));

            _logger.LogInformation(
                "Invoking Linear Project Prefill action. TextLength={TextLength}, RequestId={RequestId}",
                documentText.Length, requestId);

            var jsonElement = await RequireAi().RunPrefillActionAsync(
                ConsumerTypes.ProjectPreFill,
                documentText,
                "project-prefill-input",
                tenantId,
                traceId,
                timeoutCts.Token);
            var preFillJson = jsonElement.GetRawText();

            var confidence = 0.0;
            if (jsonElement.ValueKind == JsonValueKind.Object
                && jsonElement.TryGetProperty("confidence", out var confElement)
                && confElement.ValueKind == JsonValueKind.Number)
            {
                confidence = confElement.GetDouble();
            }

            _logger.LogInformation(
                "Linear Project Prefill extraction complete. ResponseLength={Length}, Confidence={Confidence}. RequestId={RequestId}",
                preFillJson.Length, confidence, requestId);

            return ParseAiResponse(preFillJson, confidence, requestId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Linear Project Prefill request timed out after 45s. RequestId={RequestId}", requestId);
            return ProjectPreFillResponse.Empty("TIMEOUT");
        }
        catch (FeatureDisabledException)
        {
            // How AI off looks in a running environment: DI registers NullWorkspacePrefillAi, which throws this (ADR-032).
            _logger.LogWarning(
                "Project pre-fill not configured: AI features are disabled. Outcome={Outcome}. RequestId={RequestId}",
                NotConfiguredReasonCode, requestId);
            return ProjectPreFillResponse.Empty(NotConfiguredReasonCode);
        }
        catch (Exception ex)
        {
            // The exception TYPE only (ADR-015, owner rule 2026-12-13): its message and stack can carry what the AI call echoed.
            _logger.LogError(
                "Linear Project Prefill call failed: {ExceptionType}. RequestId={RequestId}", ex.GetType().Name, requestId);
            return ProjectPreFillResponse.Empty("EXCEPTION");
        }
    }

    private async Task<string> ExtractTextFromFilesAsync(
        IReadOnlyList<PreFillStagedFile> files,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var allExtractedText = new StringBuilder();
        var filesExtracted = 0;
        var filesFailed = 0;
        var filesSkipped = 0;

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file.FileName ?? string.Empty);
            var extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;

            using var fileStream = file.OpenReadStream();

            if (!_textExtractor.IsSupported(extension))
            {
                filesSkipped++;
                continue;
            }

            // In memory only. The optional SPE staging container was configured by no environment and was retired
            // (customer-provisioning-orchestration-r1 task 227f).
            var extractionResult = await _textExtractor.ExtractAsync(fileStream, fileName, cancellationToken);

            if (extractionResult.Success && !string.IsNullOrWhiteSpace(extractionResult.Text))
            {
                allExtractedText.AppendLine($"===== Document: {fileName} =====");
                allExtractedText.AppendLine(extractionResult.Text);
                allExtractedText.AppendLine();
                filesExtracted++;
            }
            else
            {
                filesFailed++;
            }
        }

        _logger.LogDebug(
            "Text extraction batch complete: {Extracted} succeeded, {Failed} failed, {Skipped} unsupported out of {Total} files. RequestId={RequestId}",
            filesExtracted, filesFailed, filesSkipped, files.Count, requestId);

        return allExtractedText.ToString();
    }

    private ProjectPreFillResponse ParseAiResponse(string aiResponse, double overallConfidence, Guid requestId)
    {
        var json = StripMarkdownCodeFences(aiResponse.Trim());

        try
        {
            var parsed = JsonSerializer.Deserialize<AiProjectPreFillResult>(json, AiJsonOptions);
            if (parsed == null)
            {
                _logger.LogWarning(
                    "AI response deserialized to null. RequestId={RequestId}", requestId);
                return ProjectPreFillResponse.Empty("PARSE_FAILED");
            }

            // Coalesce: playbook may emit "projectDescription" or "description"
            var description = parsed.ProjectDescription ?? parsed.Description;

            var preFilledFields = new List<string>();
            if (!string.IsNullOrWhiteSpace(parsed.ProjectTypeName)) preFilledFields.Add("projectTypeName");
            if (!string.IsNullOrWhiteSpace(parsed.PracticeAreaName)) preFilledFields.Add("practiceAreaName");
            if (!string.IsNullOrWhiteSpace(parsed.ProjectName)) preFilledFields.Add("projectName");
            if (!string.IsNullOrWhiteSpace(description)) preFilledFields.Add("description");
            if (!string.IsNullOrWhiteSpace(parsed.AssignedAttorneyName)) preFilledFields.Add("assignedAttorneyName");
            if (!string.IsNullOrWhiteSpace(parsed.AssignedParalegalName)) preFilledFields.Add("assignedParalegalName");
            if (!string.IsNullOrWhiteSpace(parsed.AssignedOutsideCounselName)) preFilledFields.Add("assignedOutsideCounselName");

            var confidence = Math.Clamp(parsed.Confidence ?? overallConfidence, 0.0, 1.0);

            return new ProjectPreFillResponse(
                ProjectTypeName: NormalizeNullableString(parsed.ProjectTypeName),
                PracticeAreaName: NormalizeNullableString(parsed.PracticeAreaName),
                ProjectName: NormalizeNullableString(parsed.ProjectName),
                Description: NormalizeNullableString(description),
                AssignedAttorneyName: NormalizeNullableString(parsed.AssignedAttorneyName),
                AssignedParalegalName: NormalizeNullableString(parsed.AssignedParalegalName),
                AssignedOutsideCounselName: NormalizeNullableString(parsed.AssignedOutsideCounselName),
                Confidence: confidence,
                PreFilledFields: [.. preFilledFields]);
        }
        catch (JsonException ex)
        {
            // Content-free diagnostics only (ADR-015): the exception is not passed to the logger and its Message is
            // never logged, because System.Text.Json quotes the offending character in it. Line, byte position and an
            // allowlisted path say where the parse stopped.
            _logger.LogWarning(
                "Failed to parse AI JSON response. ResponseLength={ResponseLength}, ResponseShape={ResponseShape}, " +
                "ErrorPath={ErrorPath}, ErrorLine={ErrorLine}, ErrorBytePosition={ErrorBytePosition}. RequestId={RequestId}",
                json.Length, DescribeResponseShape(json), SafeErrorPath(ex.Path), ex.LineNumber, ex.BytePositionInLine, requestId);
            return ProjectPreFillResponse.Empty("PARSE_FAILED");
        }
    }

    /// <summary>
    /// Describes the response's shape without its content, for parse-failure logs (ADR-015): <c>empty</c>,
    /// <c>object</c> / <c>array</c> (closed by its matching bracket), <c>object-unterminated</c> /
    /// <c>array-unterminated</c> (the usual truncation signature) or <c>text</c> (not JSON at all).
    /// </summary>
    private static string DescribeResponseShape(string json)
    {
        var trimmed = json.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return "empty";
        }

        return trimmed[0] switch
        {
            '{' => trimmed[^1] == '}' ? "object" : "object-unterminated",
            '[' => trimmed[^1] == ']' ? "array" : "array-unterminated",
            _ => "text",
        };
    }

    // A JsonException path is logged only when it is exactly one of the DTO's own property names; the path of
    // arbitrary model output could carry document-derived keys.
    private static readonly HashSet<string> KnownErrorPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "$",
        "$.projectTypeName",
        "$.practiceAreaName",
        "$.projectName",
        "$.projectDescription",
        "$.description",
        "$.assignedAttorneyName",
        "$.assignedParalegalName",
        "$.assignedOutsideCounselName",
        "$.confidence",
    };

    private static string SafeErrorPath(string? path) =>
        path is not null && KnownErrorPaths.TryGetValue(path, out var known) ? known : "(other)";

    private static string? NormalizeNullableString(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string StripMarkdownCodeFences(string text)
    {
        if (text.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            text = text[7..].TrimStart();
        else if (text.StartsWith("```"))
            text = text[3..].TrimStart();

        if (text.EndsWith("```"))
            text = text[..^3].TrimEnd();

        return text;
    }

    private sealed class AiProjectPreFillResult
    {
        [JsonPropertyName("projectTypeName")]
        public string? ProjectTypeName { get; init; }

        [JsonPropertyName("practiceAreaName")]
        public string? PracticeAreaName { get; init; }

        [JsonPropertyName("projectName")]
        public string? ProjectName { get; init; }

        [JsonPropertyName("projectDescription")]
        public string? ProjectDescription { get; init; }

        [JsonPropertyName("description")]
        public string? Description { get; init; }

        [JsonPropertyName("assignedAttorneyName")]
        public string? AssignedAttorneyName { get; init; }

        [JsonPropertyName("assignedParalegalName")]
        public string? AssignedParalegalName { get; init; }

        [JsonPropertyName("assignedOutsideCounselName")]
        public string? AssignedOutsideCounselName { get; init; }

        [JsonPropertyName("confidence")]
        public double? Confidence { get; init; }
    }
}
