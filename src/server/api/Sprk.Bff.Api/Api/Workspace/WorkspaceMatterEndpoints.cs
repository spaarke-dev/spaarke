using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Workspace;

namespace Sprk.Bff.Api.Api.Workspace;

/// <summary>
/// Workspace Matter endpoints: Create Matter wizard pre-fill and related matter actions.
/// Registered as a separate class to avoid parallel-agent file conflicts with WorkspaceEndpoints.cs.
/// </summary>
/// <remarks>
/// Follows ADR-001: Minimal API pattern — MapPost with handler delegate.
/// Uploaded files are not stored: MatterPreFillService extracts their text in memory (task 227f retired the staging upload).
/// Follows ADR-008: Endpoint authorization filter per endpoint.
/// Follows ADR-013: AI document analysis rate-limited (uses existing "ai-stream" policy at 10 req/min).
/// </remarks>
public static class WorkspaceMatterEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Registers workspace matter endpoints under /api/workspace/matters.
    /// Call this from Program.cs after <c>app.UseAuthentication()</c> and <c>app.UseRateLimiter()</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapWorkspaceMatterEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/workspace/matters")
            .RequireAuthorization()
            .WithTags("Workspace Matters");

        // POST /api/workspace/matters/pre-fill
        // Accepts multipart/form-data with one or more file uploads.
        // Extracts text in memory (nothing is stored), runs AI extraction, returns pre-filled matter fields.
        group.MapPost("/pre-fill", HandlePreFill)
            .AddEndpointFilter<WorkspaceAuthorizationFilter>()
            .RequireRateLimiting("ai-stream")          // 10 req/min per user (ADR-013)
            .DisableAntiforgery()                       // Required for multipart/form-data in Minimal API
            .WithName("MatterPreFill")
            .WithSummary("AI pre-fill for Create Matter wizard")
            .WithDescription(
                "Accepts multipart/form-data uploads (PDF, DOCX, XLSX — max 10 MB each). " +
                "Text is extracted in memory (files are not stored), analyzed by the AI, and structured " +
                "matter field values are returned. Partial extraction is handled gracefully — " +
                "unextracted fields are null. Returns empty response (confidence=0) on AI timeout.")
            .Accepts<IFormFileCollection>("multipart/form-data")
            .Produces<PreFillResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // POST /api/workspace/matters/ai-summary  (SSE stream)
        // Generates a professional AI-drafted summary for a matter given name/type/practice area.
        // Task 239: the same route also drafts a Project Description when the body carries recordKind "project"
        // (the Create Project wizard's "Generate with AI"); no recordKind means a matter, exactly as before.
        group.MapPost("/ai-summary", HandleAiSummary)
            .AddEndpointFilter<WorkspaceAuthorizationFilter>()
            .RequireRateLimiting("ai-stream")
            .WithName("MatterAiSummary")
            .WithSummary("Generate AI draft summary for a matter or project (SSE stream)")
            .WithDescription(
                "Accepts JSON body {matterName, matterType, practiceArea} for a matter, or " +
                "{recordKind: \"project\", projectName, projectType, practiceArea} for a project. " +
                "Generates a professional summary using AI and streams progress events " +
                "followed by a result event with {summary: string}.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    /// <summary>
    /// POST /api/workspace/matters/pre-fill
    /// Validates uploaded files, delegates to MatterPreFillService for AI extraction,
    /// and returns a PreFillResponse with extracted matter field values.
    /// </summary>
    private static async Task<IResult> HandlePreFill(
        IFormFileCollection files,
        MatterPreFillService preFillService,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // UserId is guaranteed non-null by WorkspaceAuthorizationFilter (stored in Items)
        var userId = httpContext.Items["UserId"]?.ToString()
            ?? CallerResolution.ResolveObjectId(httpContext.User)
            ?? "unknown";

        logger.LogInformation(
            "Matter AI pre-fill request received. UserId={UserId}, FileCount={FileCount}, " +
            "CorrelationId={CorrelationId}",
            userId, files?.Count ?? 0, httpContext.TraceIdentifier);

        // --- File Validation ---
        var validationErrors = MatterPreFillService.ValidateFiles(files!);
        if (validationErrors.Count > 0)
        {
            logger.LogWarning(
                "File validation failed for pre-fill. UserId={UserId}, ErrorCount={ErrorCount}, " +
                "RefusalKinds={RefusalKinds}, CorrelationId={CorrelationId}",
                userId, validationErrors.Count, PreFillStagedFile.DescribeFormRefusalKinds(files), httpContext.TraceIdentifier);

            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid Files",
                detail: string.Join(" | ", validationErrors),
                type: "https://tools.ietf.org/html/rfc7231#section-6.5.1",
                extensions: new Dictionary<string, object?>
                {
                    ["correlationId"] = httpContext.TraceIdentifier,
                    ["errors"] = validationErrors
                });
        }

        // --- AI Analysis via MatterPreFillService ---
        try
        {
            var result = await preFillService.AnalyzeFilesAsync(files!, userId, httpContext, ct);

            logger.LogInformation(
                "Matter AI pre-fill complete. UserId={UserId}, FieldsExtracted={FieldCount}, " +
                "Confidence={Confidence}, CorrelationId={CorrelationId}",
                userId, result.PreFilledFields.Length, result.Confidence, httpContext.TraceIdentifier);

            return TypedResults.Ok(result);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Matter AI pre-fill failed. UserId={UserId}, CorrelationId={CorrelationId}",
                userId, httpContext.TraceIdentifier);

            return Results.Problem(
                detail: "An error occurred while analyzing the uploaded documents.",
                statusCode: StatusCodes.Status500InternalServerError,
                title: "Internal Server Error",
                type: "https://tools.ietf.org/html/rfc7231#section-6.6.1",
                extensions: new Dictionary<string, object?>
                {
                    ["correlationId"] = httpContext.TraceIdentifier
                });
        }
    }

    // =========================================================================
    // POST /api/workspace/matters/ai-summary  (SSE stream)
    // =========================================================================

    /// <summary>
    /// Body of POST /ai-summary. <c>RecordKind</c> is optional: absent or "matter" drafts a matter summary from
    /// MatterName/MatterType/PracticeArea (the original contract, unchanged); "project" drafts a Project Description
    /// from ProjectName/ProjectType/PracticeArea (task 239).
    /// </summary>
    internal record AiSummaryRequest(
        string MatterName,
        string MatterType,
        string PracticeArea,
        string? RecordKind = null,
        string? ProjectName = null,
        string? ProjectType = null);

    internal enum AiSummaryKind
    {
        Matter,
        Project
    }

    /// <summary>
    /// Resolves the record kind. Null, empty or "matter" is a matter (the pre-task-239 request shape);
    /// "project" is a project; anything else is unknown (the caller answers 400).
    /// </summary>
    internal static AiSummaryKind? ResolveAiSummaryKind(string? recordKind)
    {
        if (string.IsNullOrWhiteSpace(recordKind) || string.Equals(recordKind.Trim(), "matter", StringComparison.OrdinalIgnoreCase))
            return AiSummaryKind.Matter;
        if (string.Equals(recordKind.Trim(), "project", StringComparison.OrdinalIgnoreCase))
            return AiSummaryKind.Project;
        return null;
    }

    /// <summary>Longest value accepted for any prompt field (name, type, practice area); the values go into the AI prompt.</summary>
    internal const int MaxAiSummaryFieldLength = 500;

    /// <summary>
    /// Returns the 400 detail for an invalid request, or null when it is valid.
    /// A matter needs matterName (unchanged); a project needs projectName; an unknown recordKind is refused;
    /// every prompt field is capped at <see cref="MaxAiSummaryFieldLength"/> characters.
    /// </summary>
    internal static string? ValidateAiSummaryRequest(AiSummaryRequest? request)
    {
        var kind = ResolveAiSummaryKind(request?.RecordKind);
        if (kind is null)
            return "recordKind must be 'matter' or 'project'.";
        if (kind == AiSummaryKind.Project)
        {
            if (string.IsNullOrWhiteSpace(request?.ProjectName))
                return "projectName is required.";
            return TooLong("projectName", request.ProjectName)
                ?? TooLong("projectType", request.ProjectType)
                ?? TooLong("practiceArea", request.PracticeArea);
        }
        if (string.IsNullOrWhiteSpace(request?.MatterName))
            return "matterName is required.";
        return TooLong("matterName", request.MatterName)
            ?? TooLong("matterType", request.MatterType)
            ?? TooLong("practiceArea", request.PracticeArea);
    }

    private static string? TooLong(string field, string? value) =>
        value is not null && value.Length > MaxAiSummaryFieldLength
            ? $"{field} must be {MaxAiSummaryFieldLength} characters or fewer."
            : null;

    /// <summary>Builds the prompt for a validated request. The matter prompt is byte-for-byte what it was before task 239.</summary>
    internal static string BuildAiSummaryPrompt(AiSummaryRequest request, AiSummaryKind kind) =>
        kind == AiSummaryKind.Project ? BuildProjectPrompt(request) : BuildMatterPrompt(request);

    private static string BuildMatterPrompt(AiSummaryRequest request) =>
        $"""
        You are a legal assistant helping draft professional matter summaries for a law firm.
        Generate a concise, professional summary (2-3 paragraphs) for a legal matter with the following details:
        - Matter Name: {ModelFileName.IfNamed(request.MatterName)}
        - Matter Type: {ModelFileName.IfNamed(request.MatterType) ?? "Not specified"}
        - Practice Area: {ModelFileName.IfNamed(request.PracticeArea) ?? "Not specified"}

        The summary should:
        1. Open with the nature and purpose of the matter
        2. Describe the key legal work and objectives
        3. Note any important considerations or typical next steps for this type of matter

        Write in clear, professional language suitable for internal distribution to legal staff and partners.
        Do not use placeholder text, hypothetical examples, or state that you are an AI.
        Respond with only the summary text — no headings, labels, or JSON.
        """;

    private static string BuildProjectPrompt(AiSummaryRequest request) =>
        $"""
        You are a legal assistant helping draft professional project descriptions for a law firm.
        Generate a concise, professional description (2-3 paragraphs) for a legal project with the following details:
        - Project Name: {ModelFileName.IfNamed(request.ProjectName)}
        - Project Type: {ModelFileName.IfNamed(request.ProjectType) ?? "Not specified"}
        - Practice Area: {ModelFileName.IfNamed(request.PracticeArea) ?? "Not specified"}

        The description should:
        1. Open with the nature and purpose of the project
        2. Describe the key work and objectives
        3. Note any important considerations, scope boundaries or typical next steps for this type of project

        Write in clear, professional language suitable for internal distribution to legal staff and partners.
        Do not use placeholder text, hypothetical examples, or state that you are an AI.
        Respond with only the description text — no headings, labels, or JSON.
        """;

    internal static async Task HandleAiSummary(
        AiSummaryRequest request,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct,
        IBriefingAi? briefingAi = null)
    {
        var response = httpContext.Response;
        var isProject = ResolveAiSummaryKind(request?.RecordKind) == AiSummaryKind.Project;
        var recordLabel = isProject ? "Project" : "Matter";

        // Fail fast when AI is disabled — the AI summary has no non-AI fallback.
        if (briefingAi is null)
        {
            response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            response.ContentType = "application/problem+json";
            await response.WriteAsync(
                JsonSerializer.Serialize(new
                {
                    title = "Service Unavailable",
                    status = 503,
                    detail = $"{recordLabel} AI summary requires AI features. Set 'Analysis:Enabled=true' AND 'DocumentIntelligence:Enabled=true' to enable."
                }, JsonOptions), ct);
            return;
        }

        var validationError = ValidateAiSummaryRequest(request);
        if (validationError is not null)
        {
            response.StatusCode = StatusCodes.Status400BadRequest;
            response.ContentType = "application/problem+json";
            await response.WriteAsync(
                JsonSerializer.Serialize(new { title = "Bad Request", status = 400, detail = validationError }, JsonOptions), ct);
            return;
        }

        var kind = isProject ? AiSummaryKind.Project : AiSummaryKind.Matter;
        var recordLower = recordLabel.ToLowerInvariant();

        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers.Connection = "keep-alive";
        response.Headers["X-Accel-Buffering"] = "no";
        httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        if (isProject)
        {
            logger.LogInformation(
                "Project AI summary SSE request. ProjectName={ProjectName}, CorrelationId={CorrelationId}",
                request!.ProjectName, httpContext.TraceIdentifier);
        }
        else
        {
            logger.LogInformation(
                "Matter AI summary SSE request. MatterName={MatterName}, CorrelationId={CorrelationId}",
                request!.MatterName, httpContext.TraceIdentifier);
        }

        try
        {
            // Steps advance quickly since there is no document to extract
            await WriteSSEAsync(response, AnalysisStreamChunk.Progress("document_loaded", $"Loading {recordLower} details..."), ct);
            await WriteSSEAsync(response, AnalysisStreamChunk.Progress("extracting_text", $"Reading {recordLower} information..."), ct);
            await WriteSSEAsync(response, AnalysisStreamChunk.Progress("context_ready", "Preparing summary prompt..."), ct);
            await WriteSSEAsync(response, AnalysisStreamChunk.Progress("analyzing", "Generating summary..."), ct);

            var prompt = BuildAiSummaryPrompt(request, kind);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            var summaryText = await briefingAi.GenerateNarrativeAsync(prompt, cancellationToken: timeoutCts.Token);

            var resultJson = JsonSerializer.Serialize(new { summary = summaryText.Trim() }, JsonOptions);
            await WriteSSEAsync(response, AnalysisStreamChunk.Result(resultJson), ct);
            await WriteSSEAsync(response, AnalysisStreamChunk.Progress("delivering", "Delivering summary..."), ct);

            await response.WriteAsync("data: [DONE]\n\n", ct);
            await response.Body.FlushAsync(ct);

            logger.LogInformation(
                "{RecordLabel} AI summary complete. CharCount={CharCount}, CorrelationId={CorrelationId}",
                recordLabel, summaryText.Length, httpContext.TraceIdentifier);
        }
        catch (FeatureDisabledException ex)
        {
            // Task 011 Phase 1b Tier 2 (D-09 §2 L1): kill switch engaged — surface as SSE error
            // since the response is already committed as text/event-stream. Use stable errorCode
            // for client-side discrimination.
            logger.LogDebug(
                "{RecordLabel} AI summary called while AI feature disabled. ErrorCode={ErrorCode}, CorrelationId={CorrelationId}",
                recordLabel, ex.ErrorCode, httpContext.TraceIdentifier);
            await WriteSSEAsync(response, AnalysisStreamChunk.FromError($"[{ex.ErrorCode}] {ex.Message}"), CancellationToken.None);
            await response.WriteAsync("data: [DONE]\n\n", CancellationToken.None);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("{RecordLabel} AI summary timed out. CorrelationId={CorrelationId}", recordLabel, httpContext.TraceIdentifier);
            await WriteSSEAsync(response, AnalysisStreamChunk.FromError("Summary generation timed out. Please try again."), CancellationToken.None);
            await response.WriteAsync("data: [DONE]\n\n", CancellationToken.None);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "{RecordLabel} AI summary SSE failed. CorrelationId={CorrelationId}", recordLabel, httpContext.TraceIdentifier);
            await WriteSSEAsync(response, AnalysisStreamChunk.FromError("An error occurred while generating the summary."), CancellationToken.None);
            await response.WriteAsync("data: [DONE]\n\n", CancellationToken.None);
        }
    }

    private static async Task WriteSSEAsync(HttpResponse response, AnalysisStreamChunk chunk, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(chunk, JsonOptions);
        await response.WriteAsync($"data: {json}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }
}
