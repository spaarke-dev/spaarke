using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Workspace;

/// <summary>
/// Service that orchestrates matter AI pre-fill: extracts text from the uploaded files in memory,
/// runs the Action bound to the <c>matter-pre-fill</c> Binding for structured matter field extraction, and
/// returns a PreFillResponse.
/// </summary>
/// <remarks>
/// Follows refined ADR-013 (2026-05-20, task 046): AI analysis via the
/// <see cref="IWorkspacePrefillAi"/> public facade — no direct injection of
/// AI-internal orchestration or completion-client types. The extraction prompt and output
/// schema live on the bound Action (ACT-023) in Dataverse.
///
/// Uploaded files are not stored: text is extracted in memory. (An optional SPE staging container was configured by
/// no environment and was retired by customer-provisioning-orchestration-r1 task 227f.)
/// </remarks>
public sealed class MatterPreFillService
{
    /// <summary>
    /// Stable reason code (prefix of <see cref="PreFillResponse.DebugRawAiResponse"/>) for a <c>matter-pre-fill</c>
    /// Binding that names no Action, or no enabled Binding at all.
    /// </summary>
    public const string NotConfiguredReasonCode = "ACTION_NOT_CONFIGURED";

    private readonly ITextExtractor _textExtractor;
    private readonly IConsumerRoutingService _consumerRouting;
    private readonly IWorkspacePrefillAi? _prefillAi;
    private readonly ILogger<MatterPreFillService> _logger;

    // Pre-fill runs only as a prompted Action in request (spaarke-ai-platform-consolidation-r1
    // task 065, FR-28): the sprk_playbookconsumer Binding for ConsumerTypes.MatterPreFill names
    // the Action (sprk_action), resolved through IConsumerRoutingService.ResolveActionAsync and
    // run through IWorkspacePrefillAi.RunPrefillActionAsync (the PublicContracts facade that wraps
    // IActionResolver + IActionRunner per ADR-013 / BFF §10 bullet 3). The node-engine fallback
    // is gone (ADR-039): a Binding with no Action, or no enabled Binding, returns the empty
    // ACTION_NOT_CONFIGURED response — the operator must bind the Action on the Binding row.
    //
    // FR-05 (chat-routing-redesign-r1 task 016 / Pattern A — historical): the prior
    // hardcoded "Create New Matter Pre-Fill" playbook GUID
    // (2d660cad-d418-f111-8343-7ced8d1dc988) was removed in Phase 1.
    //
    // NFR-07 BINDING preserved: pre-fill flow signature, 45s timeout, useAiPrefill
    // consumer contract, and $choices output shape are unchanged.

    // Supported MIME types for the pre-fill endpoint.
    // .eml (message/rfc822): email-communication-intelligence-r2 task 064 (E1c) — an archived
    // email ingested from reconciliation into the session hands off as a raw .eml; the text
    // extractor parses it natively (DocumentIntelligenceOptions .eml = Native/Email).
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

    // JSON options for parsing the AI structured output
    private static readonly JsonSerializerOptions AiJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public MatterPreFillService(
        ITextExtractor textExtractor,
        IConsumerRoutingService consumerRouting,
        ILogger<MatterPreFillService> logger,
        IWorkspacePrefillAi? prefillAi = null)
    {
        _textExtractor = textExtractor ?? throw new ArgumentNullException(nameof(textExtractor));
        _consumerRouting = consumerRouting ?? throw new ArgumentNullException(nameof(consumerRouting));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _prefillAi = prefillAi; // Nullable: AI feature flags may be disabled. RequireAi() throws at use site.
    }

    /// <summary>
    /// Returns the AI facade or throws if AI features are disabled. Matter pre-fill has no
    /// non-AI fallback — when AI is disabled, the endpoint surface should treat the throw
    /// as the expected "feature disabled" signal (caller returns 503).
    /// </summary>
    private IWorkspacePrefillAi RequireAi() =>
        _prefillAi ?? throw new InvalidOperationException(
            "Matter pre-fill requires AI features. Set 'Analysis:Enabled=true' AND 'DocumentIntelligence:Enabled=true' to enable.");

    /// <summary>
    /// Validates the uploaded files against size and type constraints.
    /// Returns a list of validation errors (one per offending file). Empty list means all files are valid.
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

            // Also validate by Content-Type header (defence-in-depth)
            if (!string.IsNullOrEmpty(file.ContentType) &&
                !AllowedContentTypes.Contains(file.ContentType))
            {
                errors.Add($"File '{file.FileName}' has unsupported Content-Type '{file.ContentType}'.");
            }
        }

        return errors;
    }

    /// <summary>
    /// Extracts text from the uploaded documents in memory, runs the bound pre-fill Action for structured matter
    /// field extraction, and returns a PreFillResponse.
    ///
    /// On AI timeout or service unavailability, returns an empty PreFillResponse with confidence=0
    /// rather than propagating an error (graceful degradation as per spec). With no Action bound,
    /// returns the empty <see cref="NotConfiguredReasonCode"/> response without calling AI.
    /// </summary>
    public async Task<PreFillResponse> AnalyzeFilesAsync(
        IFormFileCollection files,
        string userId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid();

        _logger.LogInformation(
            "Matter AI pre-fill started. UserId={UserId}, FileCount={FileCount}, RequestId={RequestId}",
            userId, files.Count, requestId);

        // --- Step 1: Extract text from the files (in memory) ---
        var combinedText = await ExtractTextFromFilesAsync(files, requestId, cancellationToken);

        if (string.IsNullOrWhiteSpace(combinedText))
        {
            _logger.LogWarning(
                "No text could be extracted from any uploaded files. Returning empty pre-fill. " +
                "RequestId={RequestId}",
                requestId);
            return PreFillResponse.Empty("NO_TEXT: could not extract text from uploaded files");
        }

        _logger.LogInformation(
            "Text extraction complete. TotalChars={TotalChars}. RequestId={RequestId}",
            combinedText.Length, requestId);

        // --- Step 2: Run the bound pre-fill Action for structured extraction ---
        // Task 065 (FR-28): the Action named on the matter-pre-fill Binding is the only pre-fill
        // path. No Action bound (or no enabled Binding) is a configuration gap, not an engine run.
        var actionId = await _consumerRouting
            .ResolveActionAsync(ConsumerTypes.MatterPreFill, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (actionId is null || actionId.Value == Guid.Empty)
        {
            _logger.LogWarning(
                "Matter pre-fill not configured: no Action bound for consumerType '{ConsumerType}'. " +
                "Outcome={Outcome}. RequestId={RequestId}",
                ConsumerTypes.MatterPreFill, NotConfiguredReasonCode, requestId);
            return PreFillResponse.Empty(
                $"{NotConfiguredReasonCode}: no Action bound to an enabled sprk_playbookconsumer row for consumerType 'matter-pre-fill'");
        }

        return await ExtractFieldsViaLinearAsync(combinedText, requestId, httpContext, cancellationToken);
    }

    /// <summary>
    /// Linear AI Consumer path for Matter Prefill (R7 Wave 12 Phase D). Resolves + runs the
    /// bound Action via the <see cref="IWorkspacePrefillAi.RunPrefillActionAsync"/> facade
    /// (PublicContracts — ADR-013 / BFF §10 bullet 3) instead of injecting the Linear AI
    /// Consumer primitives directly. Emits the <see cref="PreFillResponse"/> contract by
    /// feeding the raw JSON through <see cref="ParseAiResponse"/> (which handles
    /// the direct-schema / entity-extraction / partial-JSON fallbacks the wizard client depends on).
    /// </summary>
    private async Task<PreFillResponse> ExtractFieldsViaLinearAsync(
        string documentText,
        Guid requestId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // Truncate to ~80KB (roughly 20K tokens) to avoid excessive token usage.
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
                "Invoking Linear Matter Prefill action. TextLength={TextLength}, RequestId={RequestId}",
                documentText.Length, requestId);

            var jsonElement = await RequireAi().RunPrefillActionAsync(
                ConsumerTypes.MatterPreFill,
                documentText,
                "matter-prefill-input",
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
                "Linear Matter Prefill extraction complete. ResponseLength={Length}, Confidence={Confidence}. " +
                "RequestId={RequestId}",
                preFillJson.Length, confidence, requestId);

            return ParseAiResponse(preFillJson, confidence, requestId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Linear Matter Prefill request timed out after 45s. RequestId={RequestId}", requestId);
            return PreFillResponse.Empty("TIMEOUT: linear prefill timed out after 45s");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Linear Matter Prefill call failed. RequestId={RequestId}", requestId);
            return PreFillResponse.Empty($"EXCEPTION: {ex.Message}");
        }
    }

    /// <summary>
    /// Extracts text from uploaded files, in memory.
    /// </summary>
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

    /// <summary>
    /// Parses the AI JSON response into a PreFillResponse.
    /// Handles multiple response formats from the AI pipeline:
    /// 1. Direct pre-fill schema: {"matterName":"...","matterDescription":"...",...}
    /// 2. Entity extraction: {"entities":[{"name":"Matter Name","value":"..."},...]}
    /// 3. rawResponse wrapper: {"rawResponse":"{...inner JSON...}"}
    /// </summary>
    private PreFillResponse ParseAiResponse(string aiResponse, double overallConfidence, Guid requestId)
    {
        var json = StripMarkdownCodeFences(aiResponse.Trim());

        // Unwrap rawResponse envelope if present
        json = UnwrapRawResponse(json);

        // Try direct pre-fill schema first (preferred format from JPS)
        AiPreFillResult? parsed = null;
        try
        {
            parsed = JsonSerializer.Deserialize<AiPreFillResult>(json, AiJsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex,
                "Direct JSON deserialization failed (may be truncated). Trying entity extraction. RequestId={RequestId}",
                requestId);
        }

        // If direct parse produced no useful fields, try entity extraction format
        if (parsed == null || !HasAnyField(parsed))
        {
            _logger.LogInformation(
                "Direct schema parse found no fields; trying entity extraction format. RequestId={RequestId}",
                requestId);
            parsed = TryParseEntityExtractionFormat(json, overallConfidence, requestId);
        }

        // If strict JSON parsing failed (truncated response), try regex-based extraction
        if (parsed == null)
        {
            _logger.LogInformation(
                "Entity extraction parse also failed; trying regex-based extraction from partial JSON. RequestId={RequestId}",
                requestId);
            parsed = TryExtractFromPartialJson(json, overallConfidence, requestId);
        }

        if (parsed == null)
        {
            _logger.LogWarning(
                "AI response could not be parsed by any method. First 500 chars: '{Response}'. RequestId={RequestId}",
                json.Length > 500 ? json[..500] : json, requestId);
            return PreFillResponse.Empty($"PARSE_FAILED: {(json.Length > 500 ? json[..500] : json)}");
        }

        var result = BuildPreFillResponse(parsed, overallConfidence, requestId);
        // Attach raw AI response for debugging
        return result with { DebugRawAiResponse = $"OK: {(json.Length > 500 ? json[..500] : json)}" };
    }

    /// <summary>
    /// Unwraps a {"rawResponse": "..."} envelope if present (GenericAnalysisHandler wraps output this way).
    /// </summary>
    private static string UnwrapRawResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("rawResponse", out var inner) && inner.ValueKind == JsonValueKind.String)
            {
                return inner.GetString() ?? json;
            }
        }
        catch (JsonException) { }
        return json;
    }

    /// <summary>
    /// Returns true if at least one pre-fill field has a non-null value.
    /// </summary>
    private static bool HasAnyField(AiPreFillResult result) =>
        !string.IsNullOrWhiteSpace(result.MatterTypeName) ||
        !string.IsNullOrWhiteSpace(result.PracticeAreaName) ||
        !string.IsNullOrWhiteSpace(result.MatterName) ||
        !string.IsNullOrWhiteSpace(result.MatterDescription);

    /// <summary>
    /// Parses entity extraction format into AiPreFillResult by mapping entity names to pre-fill fields.
    /// Handles: {"entities":[{"name":"Matter Name","value":"..."},...], "keyValuePairs":[...]}
    /// </summary>
    private AiPreFillResult? TryParseEntityExtractionFormat(string json, double confidence, Guid requestId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Extract from "entities" array
            if (root.TryGetProperty("entities", out var entities) && entities.ValueKind == JsonValueKind.Array)
            {
                foreach (var entity in entities.EnumerateArray())
                {
                    var name = entity.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var value = entity.TryGetProperty("value", out var v) ? v.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value))
                        fields.TryAdd(name, value);
                }
            }

            // Extract from "keyValuePairs" array
            if (root.TryGetProperty("keyValuePairs", out var kvPairs) && kvPairs.ValueKind == JsonValueKind.Array)
            {
                foreach (var kv in kvPairs.EnumerateArray())
                {
                    var key = kv.TryGetProperty("key", out var k) ? k.GetString() : null;
                    var value = kv.TryGetProperty("value", out var v) ? v.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                        fields.TryAdd(key, value);
                }
            }

            if (fields.Count == 0)
                return null;

            // Try to extract documentType for matter type inference
            var docType = root.TryGetProperty("documentType", out var dt) ? dt.GetString() : null;

            _logger.LogInformation(
                "Parsed entity extraction format: {FieldCount} fields, documentType='{DocType}'. RequestId={RequestId}",
                fields.Count, docType ?? "(none)", requestId);

            return new AiPreFillResult
            {
                MatterTypeName = MatchField(fields, "Matter Type", "matterType", "Type", "Category"),
                PracticeAreaName = MatchField(fields, "Practice Area", "practiceArea", "Area", "Practice"),
                MatterName = MatchField(fields, "Matter Name", "matterName", "Title", "Name", "Patent Title"),
                MatterDescription = MatchField(fields, "Description", "Summary", "Abstract", "matterDescription",
                    "Matter Description", "Document Summary"),
                AssignedAttorneyName = MatchField(fields, "Assigned Attorney", "Attorney", "assignedAttorney",
                    "Lead Attorney", "Responsible Attorney"),
                AssignedParalegalName = MatchField(fields, "Assigned Paralegal", "Paralegal", "assignedParalegal"),
                AssignedOutsideCounselName = MatchField(fields, "Outside Counsel", "outsideCounsel",
                    "assignedOutsideCounsel", "External Counsel"),
                Confidence = confidence
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Last-resort extraction from truncated/malformed JSON using regex.
    /// Extracts entity name/value pairs from the raw text even if JSON is incomplete.
    /// </summary>
    private AiPreFillResult? TryExtractFromPartialJson(string json, double confidence, Guid requestId)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Extract "name": "...", "value": "..." pairs from entity objects using regex
        var entityPattern = new Regex(
            @"""name""\s*:\s*""([^""]+)""\s*,\s*""(?:type|category)""\s*:\s*""[^""]*""\s*,\s*""value""\s*:\s*""([^""]+)""",
            RegexOptions.IgnoreCase);

        foreach (Match match in entityPattern.Matches(json))
        {
            var name = match.Groups[1].Value;
            var value = match.Groups[2].Value;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value))
                fields.TryAdd(name, value);
        }

        // Also try simple "key": "value" patterns for top-level fields
        var kvPattern = new Regex(
            @"""(documentType|matterTypeName|practiceAreaName|matterName|matterDescription)""\s*:\s*""([^""]+)""",
            RegexOptions.IgnoreCase);

        foreach (Match match in kvPattern.Matches(json))
        {
            fields.TryAdd(match.Groups[1].Value, match.Groups[2].Value);
        }

        if (fields.Count == 0)
            return null;

        _logger.LogInformation(
            "Regex extraction from partial JSON found {FieldCount} fields. RequestId={RequestId}",
            fields.Count, requestId);

        return new AiPreFillResult
        {
            MatterTypeName = MatchField(fields, "Matter Type", "matterType", "matterTypeName", "Type", "Category", "documentType"),
            PracticeAreaName = MatchField(fields, "Practice Area", "practiceArea", "practiceAreaName", "Area", "Practice"),
            MatterName = MatchField(fields, "Matter Name", "matterName", "Title", "Name", "Patent Title", "Subject"),
            MatterDescription = MatchField(fields, "Description", "Summary", "Abstract", "matterDescription",
                "Matter Description", "Document Summary"),
            AssignedAttorneyName = MatchField(fields, "Assigned Attorney", "Attorney", "assignedAttorney",
                "assignedAttorneyName", "Lead Attorney", "Responsible Attorney"),
            AssignedParalegalName = MatchField(fields, "Assigned Paralegal", "Paralegal", "assignedParalegal",
                "assignedParalegalName"),
            AssignedOutsideCounselName = MatchField(fields, "Outside Counsel", "outsideCounsel",
                "assignedOutsideCounselName", "External Counsel"),
            Confidence = confidence
        };
    }

    /// <summary>
    /// Matches a field by trying multiple possible key names against the field map.
    /// </summary>
    private static string? MatchField(Dictionary<string, string> fields, params string[] possibleKeys)
    {
        foreach (var key in possibleKeys)
        {
            if (fields.TryGetValue(key, out var value))
                return value;
        }
        return null;
    }

    /// <summary>
    /// Builds the PreFillResponse from a successfully parsed AiPreFillResult.
    /// </summary>
    private PreFillResponse BuildPreFillResponse(AiPreFillResult parsed, double overallConfidence, Guid requestId)
    {
        var preFilledFields = new List<string>();
        if (!string.IsNullOrWhiteSpace(parsed.MatterTypeName)) preFilledFields.Add("matterTypeName");
        if (!string.IsNullOrWhiteSpace(parsed.PracticeAreaName)) preFilledFields.Add("practiceAreaName");
        if (!string.IsNullOrWhiteSpace(parsed.MatterName)) preFilledFields.Add("matterName");
        if (!string.IsNullOrWhiteSpace(parsed.MatterDescription)) preFilledFields.Add("summary");
        if (!string.IsNullOrWhiteSpace(parsed.AssignedAttorneyName)) preFilledFields.Add("assignedAttorneyName");
        if (!string.IsNullOrWhiteSpace(parsed.AssignedParalegalName)) preFilledFields.Add("assignedParalegalName");
        if (!string.IsNullOrWhiteSpace(parsed.AssignedOutsideCounselName)) preFilledFields.Add("assignedOutsideCounselName");

        var confidence = Math.Clamp(parsed.Confidence ?? overallConfidence, 0.0, 1.0);

        _logger.LogInformation(
            "Pre-fill result: FieldCount={Fields}, Confidence={Confidence}. RequestId={RequestId}",
            preFilledFields.Count, confidence, requestId);

        return new PreFillResponse(
            MatterTypeName: NormalizeNullableString(parsed.MatterTypeName),
            PracticeAreaName: NormalizeNullableString(parsed.PracticeAreaName),
            MatterName: NormalizeNullableString(parsed.MatterName),
            Summary: NormalizeNullableString(parsed.MatterDescription),
            AssignedAttorneyName: NormalizeNullableString(parsed.AssignedAttorneyName),
            AssignedParalegalName: NormalizeNullableString(parsed.AssignedParalegalName),
            AssignedOutsideCounselName: NormalizeNullableString(parsed.AssignedOutsideCounselName),
            Confidence: confidence,
            PreFilledFields: [.. preFilledFields]);
    }

    private static string? NormalizeNullableString(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string StripMarkdownCodeFences(string text)
    {
        if (text.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
        {
            text = text[7..].TrimStart();
        }
        else if (text.StartsWith("```"))
        {
            text = text[3..].TrimStart();
        }

        if (text.EndsWith("```"))
        {
            text = text[..^3].TrimEnd();
        }

        return text;
    }

    // ─── Internal AI response model ───────────────────────────────────────────

    /// <summary>
    /// Internal DTO for deserializing the AI's structured JSON extraction response.
    /// Field names match the front-end IAiPrefillFields interface.
    /// </summary>
    private sealed class AiPreFillResult
    {
        [JsonPropertyName("matterTypeName")]
        public string? MatterTypeName { get; init; }

        [JsonPropertyName("practiceAreaName")]
        public string? PracticeAreaName { get; init; }

        [JsonPropertyName("matterName")]
        public string? MatterName { get; init; }

        [JsonPropertyName("matterDescription")]
        public string? MatterDescription { get; init; }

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
