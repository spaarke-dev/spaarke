using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Api.Workspace.Models;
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
    /// enabled Binding at all. <see cref="ProjectPreFillResponse"/> has no reason field, so the response is the plain
    /// empty result.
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

    // Reuse same file constraints as MatterPreFillService (incl. task 064 E1c .eml/message/rfc822).
    private static readonly HashSet<string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".docx", ".xlsx", ".eml" };

    private static readonly HashSet<string> AllowedContentTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "application/pdf",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "message/rfc822"
        };

    private const long MaxFileSizeBytes = 10 * 1024 * 1024; // 10 MB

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
    public static List<string> ValidateFiles(IFormFileCollection files)
    {
        var errors = new List<string>();

        if (files == null || files.Count == 0)
        {
            errors.Add("At least one file must be uploaded.");
            return errors;
        }

        foreach (var file in files)
        {
            if (file.Length == 0)
            {
                errors.Add($"File '{file.FileName}' is empty.");
                continue;
            }

            if (file.Length > MaxFileSizeBytes)
            {
                errors.Add($"File '{file.FileName}' exceeds the maximum allowed size of 10 MB " +
                            $"({file.Length / 1024 / 1024:F1} MB uploaded).");
            }

            var extension = Path.GetExtension(file.FileName)?.ToLowerInvariant() ?? string.Empty;
            if (!AllowedExtensions.Contains(extension))
            {
                errors.Add($"File '{file.FileName}' has unsupported type '{extension}'. " +
                            "Only PDF, DOCX, and XLSX files are accepted.");
                continue;
            }

            if (!string.IsNullOrEmpty(file.ContentType) &&
                !AllowedContentTypes.Contains(file.ContentType))
            {
                errors.Add($"File '{file.FileName}' has unsupported Content-Type '{file.ContentType}'.");
            }
        }

        return errors;
    }

    /// <summary>
    /// Extracts text from uploaded files, runs the bound pre-fill Action for structured project
    /// field extraction, and returns a ProjectPreFillResponse. With no Action bound, returns the
    /// empty response (logged as <see cref="NotConfiguredReasonCode"/>) without calling AI.
    /// </summary>
    public async Task<ProjectPreFillResponse> AnalyzeFilesAsync(
        IFormFileCollection files,
        string userId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid();

        _logger.LogInformation(
            "Project AI pre-fill started. UserId={UserId}, FileCount={FileCount}, RequestId={RequestId}",
            userId, files.Count, requestId);

        var combinedText = await ExtractTextFromFilesAsync(files, requestId, cancellationToken);

        if (string.IsNullOrWhiteSpace(combinedText))
        {
            _logger.LogWarning(
                "No text could be extracted from any uploaded files. Returning empty pre-fill. " +
                "RequestId={RequestId}",
                requestId);
            return ProjectPreFillResponse.Empty();
        }

        _logger.LogInformation(
            "Text extraction complete. TotalChars={TotalChars}. RequestId={RequestId}",
            combinedText.Length, requestId);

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
            return ProjectPreFillResponse.Empty();
        }

        return await ExtractFieldsViaLinearAsync(combinedText, requestId, httpContext, cancellationToken);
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
        HttpContext httpContext,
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

            var tenantId = httpContext.User?.FindFirst("tid")?.Value
                ?? httpContext.User?.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;

            _logger.LogInformation(
                "Invoking Linear Project Prefill action. TextLength={TextLength}, RequestId={RequestId}",
                documentText.Length, requestId);

            var jsonElement = await RequireAi().RunPrefillActionAsync(
                ConsumerTypes.ProjectPreFill,
                documentText,
                "project-prefill-input",
                tenantId,
                httpContext.TraceIdentifier,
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
            return ProjectPreFillResponse.Empty();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Linear Project Prefill call failed. RequestId={RequestId}", requestId);
            return ProjectPreFillResponse.Empty();
        }
    }

    private async Task<string> ExtractTextFromFilesAsync(
        IFormFileCollection files,
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var allExtractedText = new StringBuilder();
        var filesExtracted = 0;
        var filesFailed = 0;
        var filesSkipped = 0;

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file.FileName);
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
                return ProjectPreFillResponse.Empty();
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
            _logger.LogWarning(ex,
                "Failed to parse AI JSON response. Raw response (first 500 chars): '{Response}'. RequestId={RequestId}",
                aiResponse.Length > 500 ? aiResponse[..500] : aiResponse,
                requestId);
            return ProjectPreFillResponse.Empty();
        }
    }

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
