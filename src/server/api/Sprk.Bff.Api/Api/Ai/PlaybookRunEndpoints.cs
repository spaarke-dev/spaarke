using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// Playbook execution endpoints following ADR-001 (Minimal API) and ADR-008 (endpoint filters).
/// Provides validation, execution with SSE streaming, and run status operations.
/// </summary>
public static class PlaybookRunEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// The execute route's 400 text for a missing <c>documentIds</c>. One constant, used by the handler AND by
    /// <see cref="PlaybookAuthorizationFilter"/>'s run mode, which returns the same 400 before any rights query.
    /// </summary>
    public const string DocumentIdsRequiredMessage = "DocumentIds is required and must not be empty";

    public static IEndpointRouteBuilder MapPlaybookRunEndpoints(this IEndpointRouteBuilder app)
    {
        var playbookGroup = app.MapGroup("/api/ai/playbooks/{id:guid}")
            .RequireAuthorization()
            .WithTags("AI Playbook Execution");

        var runsGroup = app.MapGroup("/api/ai/playbooks/runs")
            .RequireAuthorization()
            .WithTags("AI Playbook Execution");

        // POST /api/ai/playbooks/{id}/validate - Validate playbook graph
        playbookGroup.MapPost("/validate", ValidatePlaybook)
            .AddPlaybookAccessAuthorizationFilter()
            .WithName("ValidatePlaybook")
            .WithSummary("Validate a playbook's node graph")
            .WithDescription("Checks for cycles, missing dependencies, and invalid configurations before execution.")
            .Produces<PlaybookValidationResult>()
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404);

        // POST /api/ai/playbooks/{id}/execute - Execute playbook with SSE streaming
        // unified-access-control-r2 task 164 (sweep #29): the run decision — the playbook-use decision (one uniform
        // 404 for unknown / denied / fault) and the caller's own Read (or Write, when the run can write them) on
        // every DocumentIds entry (one uniform 403) — runs BEFORE the handler writes SSE headers. The route's {id}
        // is a PLAYBOOK id and is never authorized as a document (do not add AddAiAuthorizationFilter here).
        // Fix round 1 (owner round 16 item 3): the caller's Parameters pass the shared PlaybookParameterPolicy (400),
        // record parameters are authorized as the caller (403), and the run acts for the caller's systemuserid.
        playbookGroup.MapPost("/execute", ExecutePlaybook)
            .AddPlaybookRunAuthorizationFilter()
            .RequireRateLimiting("ai-stream")
            .WithName("ExecuteNodePlaybook")
            .WithSummary("Execute a playbook with SSE streaming")
            .WithDescription("Executes the playbook's node graph, streaming progress events via Server-Sent Events.")
            .Produces(200, contentType: "text/event-stream")
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404)
            .ProducesProblem(429)
            .ProducesProblem(500);

        // GET /api/ai/playbooks/runs/{runId} - Get run status
        runsGroup.MapGet("/{runId:guid}", GetRunStatus)
            .WithName("GetPlaybookRunStatus")
            .WithSummary("Get the status of a playbook run")
            .WithDescription("Returns the current state, progress, and outputs of a playbook execution.")
            .Produces<PlaybookRunStatus>()
            .ProducesProblem(401)
            .ProducesProblem(404);

        // GET /api/ai/playbooks/runs/{runId}/stream - Reconnect to run stream
        runsGroup.MapGet("/{runId:guid}/stream", StreamRunStatus)
            .RequireRateLimiting("ai-stream")
            .WithName("StreamPlaybookRun")
            .WithSummary("Stream events for an active playbook run")
            .WithDescription("Reconnects to an active run's SSE stream. Returns immediately if run is complete.")
            .Produces(200, contentType: "text/event-stream")
            .ProducesProblem(401)
            .ProducesProblem(404);

        // POST /api/ai/playbooks/runs/{runId}/cancel - Cancel a running playbook
        runsGroup.MapPost("/{runId:guid}/cancel", CancelRun)
            .WithName("CancelPlaybookRun")
            .WithSummary("Cancel a running playbook execution")
            .WithDescription("Requests cancellation of an active playbook execution the caller started; it stops between steps.")
            .Produces<CancelRunResult>()
            .ProducesProblem(401)
            .ProducesProblem(404);

        // GET /api/ai/playbooks/{id}/runs - Get run history for a playbook
        playbookGroup.MapGet("/runs", GetRunHistory)
            .AddPlaybookAccessAuthorizationFilter()
            .WithName("GetPlaybookRunHistory")
            .WithSummary("Get execution history for a playbook")
            .WithDescription("Returns a paginated list of execution runs for the specified playbook.")
            .Produces<Models.Ai.PlaybookRunHistoryResponse>()
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404);

        // GET /api/ai/playbooks/runs/{runId}/detail - Get detailed run information
        runsGroup.MapGet("/{runId:guid}/detail", GetRunDetail)
            .WithName("GetPlaybookRunDetail")
            .WithSummary("Get detailed information for a specific run")
            .WithDescription("Returns detailed run information including node-level execution metrics.")
            .Produces<Models.Ai.PlaybookRunDetail>()
            .ProducesProblem(401)
            .ProducesProblem(404);

        return app;
    }

    /// <summary>
    /// Validate a playbook's node graph before execution.
    /// POST /api/ai/playbooks/{id}/validate
    /// </summary>
    private static async Task<IResult> ValidatePlaybook(
        Guid id,
        IPlaybookOrchestrationService orchestrationService,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");

        try
        {
            var result = await orchestrationService.ValidateAsync(id, cancellationToken);
            logger.LogDebug("Validated playbook {PlaybookId}: IsValid={IsValid}",
                id, result.IsValid);
            return Results.Ok(result);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to validate playbook {PlaybookId}", id);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to validate playbook");
        }
    }

    /// <summary>
    /// Execute a playbook with SSE streaming.
    /// POST /api/ai/playbooks/{id}/execute
    /// </summary>
    private static async Task ExecutePlaybook(
        Guid id,
        ExecutePlaybookRequest request,
        IPlaybookOrchestrationService orchestrationService,
        HttpContext context,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");
        var cancellationToken = context.RequestAborted;
        var response = context.Response;

        // Validate request
        if (request.DocumentIds == null || request.DocumentIds.Length == 0)
        {
            await ProblemDetailsHelper.FromLegacyError(StatusCodes.Status400BadRequest, DocumentIdsRequiredMessage)
                .ExecuteAsync(context);
            return;
        }

        // Set SSE headers
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers.Connection = "keep-alive";

        logger.LogInformation(
            "Starting playbook execution - PlaybookId: {PlaybookId}, Documents: [{DocumentIds}], TraceId: {TraceId}",
            id, string.Join(",", request.DocumentIds), context.TraceIdentifier);

        // The run id is learned from the first event; until then the error event carries Guid.Empty.
        var runId = Guid.Empty;
        var terminalWritten = false;

        try
        {
            var runRequest = new PlaybookRunRequest
            {
                PlaybookId = id,
                DocumentIds = request.DocumentIds,
                // #5051: the run-mode filter authorized these documents as the caller; the run loads the text a node reads.
                LoadDocument = true,
                UserContext = request.UserContext,
                Parameters = request.Parameters,
                // Owner round 16 item 3 (task 164): the run acts for the authenticated caller - the systemuserid the
                // run-mode filter resolved (WhoAmI over OBO) - never for a caller-supplied userId.
                RunUserId = PlaybookAuthorizationFilter.GetRunUserId(context),
                // Task 061 (FR-24a): the arguments the run-mode filter validated, for the run record (sprk_inputcontextjson v1).
                Arguments = PlaybookAuthorizationFilter.GetRunArguments(context),
            };

            await foreach (var evt in orchestrationService.ExecuteAsync(runRequest, context, cancellationToken))
            {
                runId = evt.RunId;
                await WriteSSEAsync(response, evt, cancellationToken);
                terminalWritten |= evt.Done;
            }

            logger.LogInformation("Playbook execution completed for PlaybookId: {PlaybookId}, TraceId: {TraceId}",
                id, context.TraceIdentifier);
        }
        // Only the CLIENT going away is silent. A cancellation the client did not ask for (an upstream timeout) is a
        // failure and falls through to the terminal error event below instead of ending the stream with nothing.
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Client disconnected during playbook execution, PlaybookId: {PlaybookId}, TraceId: {TraceId}",
                id, context.TraceIdentifier);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error during playbook execution, PlaybookId: {PlaybookId}, TraceId: {TraceId}",
                id, context.TraceIdentifier);

            // ADR-019 (task 164): fixed text - the exception message stays in the server log above. Exactly one
            // terminal event ends the stream: none is added when the run already ended with its own
            // (completed / failed / cancelled).
            if (!cancellationToken.IsCancellationRequested && !terminalWritten)
            {
                await TryWriteTerminalErrorAsync(
                    response, PlaybookStreamEvent.BuildRunFailedEvent(runId, id, context.TraceIdentifier), logger);
            }
        }
    }

    /// <summary>
    /// Get the status of a playbook run.
    /// GET /api/ai/playbooks/runs/{runId}
    /// </summary>
    private static async Task<IResult> GetRunStatus(
        Guid runId,
        IPlaybookOrchestrationService orchestrationService,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");

        try
        {
            var status = await orchestrationService.GetRunStatusAsync(runId, cancellationToken);
            if (status == null)
            {
                return ProblemDetailsHelper.FromLegacyError(StatusCodes.Status404NotFound, $"Run {runId} not found");
            }

            logger.LogDebug("Retrieved status for run {RunId}: {State}", runId, status.State);
            return Results.Ok(status);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get status for run {RunId}", runId);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to get run status");
        }
    }

    /// <summary>
    /// Stream events for an active playbook run (reconnection endpoint).
    /// GET /api/ai/playbooks/runs/{runId}/stream
    /// </summary>
    private static async Task StreamRunStatus(
        Guid runId,
        IPlaybookOrchestrationService orchestrationService,
        HttpContext context,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");
        var cancellationToken = context.RequestAborted;
        var response = context.Response;
        var knownPlaybookId = Guid.Empty;
        var sseCommitted = false;

        try
        {
            // Check if run exists
            var status = await orchestrationService.GetRunStatusAsync(runId, cancellationToken);
            if (status == null)
            {
                await ProblemDetailsHelper.FromLegacyError(StatusCodes.Status404NotFound, $"Run {runId} not found")
                    .ExecuteAsync(context);
                return;
            }

            knownPlaybookId = status.PlaybookId;

            // If run is complete, return immediately with final status
            if (status.State is PlaybookRunState.Completed or PlaybookRunState.Failed or PlaybookRunState.Cancelled)
            {
                logger.LogDebug("Run {RunId} already complete ({State}), returning status", runId, status.State);
                response.StatusCode = StatusCodes.Status200OK;
                await response.WriteAsJsonAsync(status, cancellationToken);
                return;
            }

            // Set SSE headers for active run and commit to the stream: from here a failure can no longer become an
            // HTTP error, so it ends in the terminal error event below.
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-cache";
            response.Headers.Connection = "keep-alive";
            await response.StartAsync(cancellationToken);
            sseCommitted = true;

            logger.LogInformation("Client reconnecting to run {RunId}", runId);

            // For Phase 1, we don't have reconnection support
            // Just return the current status as a "snapshot" event
            var snapshotEvent = new PlaybookStreamEvent
            {
                Type = PlaybookEventType.RunStarted,
                RunId = runId,
                PlaybookId = status.PlaybookId,
                Metrics = status.Metrics
            };
            await WriteSSEAsync(response, snapshotEvent, cancellationToken);

            // Note: Full reconnection support would require storing events
            // and replaying from a checkpoint. This is Phase 2 scope.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Client disconnected from run stream {RunId}", runId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error streaming run {RunId}, TraceId: {TraceId}", runId, context.TraceIdentifier);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (sseCommitted)
            {
                // The status and content type are already on the wire and cannot be changed: end the stream with
                // the one terminal error event (ADR-019) rather than closing it silently.
                await TryWriteTerminalErrorAsync(
                    response, PlaybookStreamEvent.BuildRunFailedEvent(runId, knownPlaybookId, context.TraceIdentifier), logger);
            }
            else if (response.HasStarted)
            {
                // The already-complete path wrote its JSON status and failed part-way: the response is on the wire, so a
                // ProblemDetails write would throw. The error is logged above; there is nothing more to send.
                logger.LogWarning("Run status response for {RunId} had already started; not writing a problem body", runId);
            }
            else
            {
                // A failure before anything was written is a plain HTTP error.
                await ProblemDetailsHelper.FromLegacyError(
                        StatusCodes.Status500InternalServerError, "Stream error", context.TraceIdentifier)
                    .ExecuteAsync(context);
            }
        }
    }

    /// <summary>
    /// Cancel a running playbook execution.
    /// POST /api/ai/playbooks/runs/{runId}/cancel
    /// </summary>
    /// <remarks>
    /// spaarke-ai-platform-consolidation-r1 task 013 (FR-04, #3658): through <see cref="IPlaybookRunAi.CancelAsCallerAsync"/>, from any
    /// instance and for any run the caller started (a REST streaming run or a detached run). The owner check is the facade's (ADR-008):
    /// a run the caller did not start, or an unknown id, is the same 404. The run stops between steps. The engine's own
    /// <see cref="IPlaybookOrchestrationService.CancelAsync"/> is not called here: its run map is per request scope, so it never held a
    /// run another request started.
    /// </remarks>
    private static async Task<IResult> CancelRun(
        Guid runId,
        [FromServices] IPlaybookRunAi runs,
        HttpContext context,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");

        try
        {
            var cancel = await runs.CancelAsCallerAsync(context, runId, cancellationToken);
            if (cancel is null)
            {
                return ProblemDetailsHelper.FromLegacyError(StatusCodes.Status404NotFound, $"Run {runId} not found");
            }

            if (!cancel.Cancelled)
            {
                // The run exists but has already finished.
                return Results.Ok(new CancelRunResult
                {
                    Cancelled = false,
                    Message = $"Run is not active (current state: {cancel.Run.Phase})"
                });
            }

            logger.LogInformation("Cancel requested for run {RunId}", runId);
            return Results.Ok(new CancelRunResult
            {
                Cancelled = true,
                Message = "Cancellation requested"
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to cancel run {RunId}", runId);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to cancel run");
        }
    }

    /// <summary>
    /// Get execution history for a playbook.
    /// GET /api/ai/playbooks/{id}/runs
    /// </summary>
    private static async Task<IResult> GetRunHistory(
        Guid id,
        int? page,
        int? pageSize,
        string? state,
        IPlaybookOrchestrationService orchestrationService,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");

        try
        {
            var response = await orchestrationService.GetRunHistoryAsync(
                id,
                page ?? 1,
                pageSize ?? 20,
                state,
                cancellationToken);

            logger.LogDebug(
                "Retrieved run history for playbook {PlaybookId}: {Count} runs",
                id, response.Items.Length);

            return Results.Ok(response);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get run history for playbook {PlaybookId}", id);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to get run history");
        }
    }

    /// <summary>
    /// Get detailed information for a specific run.
    /// GET /api/ai/playbooks/runs/{runId}/detail
    /// </summary>
    private static async Task<IResult> GetRunDetail(
        Guid runId,
        IPlaybookOrchestrationService orchestrationService,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("PlaybookRunEndpoints");

        try
        {
            var detail = await orchestrationService.GetRunDetailAsync(runId, cancellationToken);
            if (detail == null)
            {
                return ProblemDetailsHelper.FromLegacyError(StatusCodes.Status404NotFound, $"Run {runId} not found");
            }

            logger.LogDebug(
                "Retrieved run detail for {RunId}: {NodeCount} nodes",
                runId, detail.NodeDetails.Length);

            return Results.Ok(detail);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get detail for run {RunId}", runId);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to get run detail");
        }
    }

    /// <summary>
    /// Writes the terminal error event of a stream that has already started. A failure to write it (the client is
    /// gone, the connection is torn) is logged and swallowed: there is nobody left to tell, and it must not replace
    /// the original failure.
    /// </summary>
    private static async Task TryWriteTerminalErrorAsync(
        HttpResponse response,
        PlaybookStreamEvent errorEvent,
        ILogger logger)
    {
        try
        {
            await WriteSSEAsync(response, errorEvent, CancellationToken.None);
        }
        catch (Exception writeEx)
        {
            logger.LogWarning(writeEx, "Could not write the terminal error event, CorrelationId: {CorrelationId}",
                errorEvent.CorrelationId);
        }
    }

    /// <summary>
    /// Write a playbook stream event in SSE format.
    /// </summary>
    private static async Task WriteSSEAsync(
        HttpResponse response,
        PlaybookStreamEvent evt,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(evt, JsonOptions);
        var sseData = $"data: {json}\n\n";

        await response.WriteAsync(sseData, cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }
}

/// <summary>
/// Request model for executing a playbook.
/// </summary>
public record ExecutePlaybookRequest
{
    /// <summary>
    /// Document IDs to process.
    /// </summary>
    public Guid[]? DocumentIds { get; init; }

    /// <summary>
    /// Optional user-provided context or instructions.
    /// </summary>
    public string? UserContext { get; init; }

    /// <summary>
    /// Optional parameters for template substitution.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Parameters { get; init; }
}

/// <summary>
/// Result of a cancel operation.
/// </summary>
public record CancelRunResult
{
    /// <summary>
    /// Whether cancellation was successfully requested.
    /// </summary>
    public bool Cancelled { get; init; }

    /// <summary>
    /// Message describing the result.
    /// </summary>
    public string? Message { get; init; }
}
