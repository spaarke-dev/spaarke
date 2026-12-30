using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Configuration;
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

    /// <summary>
    /// Stable reason code (prefix of <see cref="PreFillResponse.DebugRawAiResponse"/>) for a model answer that is well-formed JSON but
    /// holds no pre-fill field (every field null or absent): "nothing found", not a parse failure. The project service answers the same
    /// case as an empty response with no code, which the Copilot pre-fill job (mcp-r3 task 023) maps to the same outcome.
    /// </summary>
    public const string NoFieldsReasonCode = "NO_FIELDS";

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

    // File rules (size, extensions, content types) live in PreFillStagedFile, shared with
    // ProjectPreFillService and the Copilot staged-files path (mcp-r3 task 021).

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
    /// <remarks>The per-file rule is <see cref="PreFillStagedFile.ValidateStagedFiles"/>'s; the messages are the route's 400 text.</remarks>
    public static List<string> ValidateFiles(IFormFileCollection files) => PreFillStagedFile.ValidateFormFiles(files);

    /// <summary>
    /// Extracts text from the uploaded documents in memory, runs the bound pre-fill Action for structured matter
    /// field extraction, and returns a PreFillResponse.
    ///
    /// On AI timeout or service unavailability, returns an empty PreFillResponse with confidence=0
    /// rather than propagating an error (graceful degradation as per spec). With no Action bound,
    /// returns the empty <see cref="NotConfiguredReasonCode"/> response without calling AI.
    /// </summary>
    /// <remarks>
    /// The Console route's entry point. It adapts the request (uploads read into memory, the <c>tid</c> claim,
    /// <see cref="HttpContext.TraceIdentifier"/>) and delegates to <see cref="AnalyzeStagedFilesAsync"/>, so the
    /// route and the Copilot pre-fill job (mcp-r3 task 023) run one path.
    /// </remarks>
    public async Task<PreFillResponse> AnalyzeFilesAsync(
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
    /// Extracts text from files already in memory, runs the bound pre-fill Action for structured matter field
    /// extraction, and returns a PreFillResponse. Needs no request, no user token and no
    /// <see cref="HttpContext"/>, so it runs inside a job handler scope (ADR-052; mcp-r3 task 023).
    ///
    /// On AI timeout (45 s) or service unavailability, returns an empty PreFillResponse with confidence=0
    /// (<c>TIMEOUT: …</c> / <c>EXCEPTION: …</c>). With no Action bound, returns the empty
    /// <see cref="NotConfiguredReasonCode"/> response without calling AI; with no extractable text,
    /// the <c>NO_TEXT: …</c> response.
    /// </summary>
    /// <param name="tenantId">The caller's tenant id, for model-deployment resolution; null when unknown.</param>
    /// <param name="callerOid">The caller's opaque object id; logged as <c>UserId</c>, never resolved.</param>
    /// <param name="files">The files, checked by the caller (<see cref="PreFillStagedFile.ValidateStagedFiles"/>).</param>
    /// <param name="traceId">Correlation id carried to the Action's run context.</param>
    /// <param name="cancellationToken">The caller's token; the 45 s cap is linked to it.</param>
    /// <remarks>
    /// Logs carry the request id, counts, text lengths and the opaque caller id; no file name, no extracted text and no
    /// model output (ADR-015). An unparseable AI response is logged by length, shape (<c>object</c>,
    /// <c>object-unterminated</c>, <c>text</c>, …) and parse position only. <see cref="PreFillResponse.DebugRawAiResponse"/>
    /// still carries up to 500 characters of it to the caller, as before; it is a response field and is never logged.
    /// </remarks>
    public async Task<PreFillResponse> AnalyzeStagedFilesAsync(
        string? tenantId,
        string callerOid,
        IReadOnlyList<PreFillStagedFile> files,
        string traceId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);

        var requestId = Guid.NewGuid();

        _logger.LogInformation(
            "Matter AI pre-fill started. UserId={UserId}, FileCount={FileCount}, RequestId={RequestId}",
            callerOid, files.Count, requestId);

        // --- Step 1: Extract text from the files (in memory) ---
        var combinedText = await ExtractTextFromFilesAsync(files, requestId, cancellationToken);

        if (string.IsNullOrWhiteSpace(combinedText))
        {
            // Text extraction is off in this environment (NullTextExtractor): not configured, not "nothing found".
            if (PreFillStagedFile.NoneSupportedBy(_textExtractor, files))
            {
                _logger.LogWarning(
                    "Matter pre-fill not configured: text extraction reads none of the uploaded file types. Outcome={Outcome}. RequestId={RequestId}",
                    NotConfiguredReasonCode, requestId);
                return PreFillResponse.Empty($"{NotConfiguredReasonCode}: text extraction is disabled (DocumentIntelligence:Enabled)");
            }

            _logger.LogWarning(
                "No text could be extracted from any uploaded files. Returning empty pre-fill. " +
                "RequestId={RequestId}",
                requestId);
            return PreFillResponse.Empty("NO_TEXT: could not extract text from uploaded files");
        }

        _logger.LogInformation(
            "Text extraction complete. TotalChars={TotalChars}. RequestId={RequestId}",
            combinedText.Length, requestId);

        // No facade was passed. DI always registers one (NullWorkspacePrefillAi when AI is off, handled where it throws below), so this is
        // the constructor's optional parameter only. Answered like a Binding with
        // no Action (mcp-r3 task 023 fix round 1), so the Copilot job reports not_configured rather than a failure. No AI call, no routing call.
        if (_prefillAi is null)
        {
            _logger.LogWarning(
                "Matter pre-fill not configured: AI features are disabled. Outcome={Outcome}. RequestId={RequestId}",
                NotConfiguredReasonCode, requestId);
            return PreFillResponse.Empty(
                $"{NotConfiguredReasonCode}: AI features are disabled (Analysis:Enabled and DocumentIntelligence:Enabled)");
        }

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

        return await ExtractFieldsViaLinearAsync(combinedText, requestId, tenantId, traceId, cancellationToken);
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
        string? tenantId,
        string traceId,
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

            _logger.LogInformation(
                "Invoking Linear Matter Prefill action. TextLength={TextLength}, RequestId={RequestId}",
                documentText.Length, requestId);

            var jsonElement = await RequireAi().RunPrefillActionAsync(
                ConsumerTypes.MatterPreFill,
                documentText,
                "matter-prefill-input",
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
        catch (FeatureDisabledException)
        {
            // How AI off looks in a running environment: DI registers NullWorkspacePrefillAi, which throws this (ADR-032).
            _logger.LogWarning(
                "Matter pre-fill not configured: AI features are disabled. Outcome={Outcome}. RequestId={RequestId}",
                NotConfiguredReasonCode, requestId);
            return PreFillResponse.Empty($"{NotConfiguredReasonCode}: AI features are disabled (Analysis:Enabled and DocumentIntelligence:Enabled)");
        }
        catch (Exception ex)
        {
            // The exception TYPE only (ADR-015, owner rule 2026-12-13): its message and stack can carry what the AI call echoed.
            _logger.LogError(
                "Linear Matter Prefill call failed: {ExceptionType}. RequestId={RequestId}", ex.GetType().Name, requestId);
            return PreFillResponse.Empty($"EXCEPTION: {ex.Message}");
        }
    }

    /// <summary>
    /// Extracts text from the files, in memory.
    /// </summary>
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
        var directParse = "no-fields";
        try
        {
            parsed = JsonSerializer.Deserialize<AiPreFillResult>(json, AiJsonOptions);
        }
        catch (JsonException ex)
        {
            directParse = "json-error";
            // Content-free diagnostics only (ADR-015): the exception is not passed to the logger and its Message is
            // never logged, because System.Text.Json quotes the offending character in it. Line, byte position and an
            // allowlisted path say where the parse stopped.
            _logger.LogWarning(
                "Direct JSON deserialization failed (may be truncated). Trying entity extraction. " +
                "ResponseLength={ResponseLength}, ResponseShape={ResponseShape}, ErrorPath={ErrorPath}, " +
                "ErrorLine={ErrorLine}, ErrorBytePosition={ErrorBytePosition}. RequestId={RequestId}",
                json.Length, DescribeResponseShape(json), SafeErrorPath(ex.Path), ex.LineNumber, ex.BytePositionInLine, requestId);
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
            // The response's DebugRawAiResponse (below) carries the model's text back to the caller; the log does not (ADR-015).
            // A response that parsed as JSON but holds no pre-fill field is "nothing found", not a parse failure (the project service
            // answers it that way); the log line is the same either way.
            var wellFormedButEmpty = directParse == "no-fields";
            _logger.LogWarning(
                "AI response could not be parsed by any method. ResponseLength={ResponseLength}, ResponseShape={ResponseShape}, " +
                "DirectParse={DirectParse}, EntityExtraction=no-fields, PartialJsonExtraction=no-fields. RequestId={RequestId}",
                json.Length, DescribeResponseShape(json), directParse, requestId);
            return PreFillResponse.Empty(
                $"{(wellFormedButEmpty ? NoFieldsReasonCode : "PARSE_FAILED")}: {(json.Length > 500 ? json[..500] : json)}");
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

            // TryGetProperty throws on a root that is not an object (a string or an array is a model answer, not an envelope).
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("rawResponse", out var inner) && inner.ValueKind == JsonValueKind.String)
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
    /// The element's string value, or null when it is not a JSON string. A model can return a number, object or
    /// boolean where a string is expected; <see cref="JsonElement.GetString"/> throws on those, which would turn a
    /// well-formed response into an EXCEPTION response. Such a value is treated as absent.
    /// </summary>
    private static string? StringOrNull(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() : null;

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

            // TryGetProperty throws InvalidOperationException on a root that is a string or an array: not this format.
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Extract from "entities" array
            if (root.TryGetProperty("entities", out var entities) && entities.ValueKind == JsonValueKind.Array)
            {
                foreach (var entity in entities.EnumerateArray())
                {
                    if (entity.ValueKind != JsonValueKind.Object)
                        continue; // a non-object element (e.g. "entities":["x"]) is skipped, not an exception
                    var name = entity.TryGetProperty("name", out var n) ? StringOrNull(n) : null;
                    var value = entity.TryGetProperty("value", out var v) ? StringOrNull(v) : null;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value))
                        fields.TryAdd(name, value);
                }
            }

            // Extract from "keyValuePairs" array
            if (root.TryGetProperty("keyValuePairs", out var kvPairs) && kvPairs.ValueKind == JsonValueKind.Array)
            {
                foreach (var kv in kvPairs.EnumerateArray())
                {
                    if (kv.ValueKind != JsonValueKind.Object)
                        continue;
                    var key = kv.TryGetProperty("key", out var k) ? StringOrNull(k) : null;
                    var value = kv.TryGetProperty("value", out var v) ? StringOrNull(v) : null;
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                        fields.TryAdd(key, value);
                }
            }

            if (fields.Count == 0)
                return null;

            // Try to extract documentType for matter type inference
            var docType = root.TryGetProperty("documentType", out var dt) ? StringOrNull(dt) : null;

            // The model's documentType string echoes the document, so only whether it was given is logged (ADR-015).
            // Nothing below uses its value, and no known-value set exists to normalise it against.
            _logger.LogInformation(
                "Parsed entity extraction format: {FieldCount} fields, DocumentTypePresent={DocumentTypePresent}. RequestId={RequestId}",
                fields.Count, !string.IsNullOrWhiteSpace(docType), requestId);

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
        "$.matterTypeName",
        "$.practiceAreaName",
        "$.matterName",
        "$.matterDescription",
        "$.assignedAttorneyName",
        "$.assignedParalegalName",
        "$.assignedOutsideCounselName",
        "$.confidence",
    };

    private static string SafeErrorPath(string? path) =>
        path is not null && KnownErrorPaths.TryGetValue(path, out var known) ? known : "(other)";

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
