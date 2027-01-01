using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.Chat.SseEventTypes;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Schemas;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Orchestrates playbook execution supporting both Legacy and NodeBased modes.
/// </summary>
/// <remarks>
/// <para>
/// This service:
/// </para>
/// <list type="bullet">
/// <item>Detects playbook mode (Legacy vs NodeBased) based on node presence</item>
/// <item>For Legacy: Delegates to existing <see cref="IAnalysisOrchestrationService"/></item>
/// <item>For NodeBased: Uses <see cref="ExecutionGraph"/> and <see cref="INodeExecutorRegistry"/></item>
/// </list>
/// <para>
/// Phase 3 parallel execution:
/// </para>
/// <list type="bullet">
/// <item>Nodes in same batch execute in parallel (independent nodes)</item>
/// <item>Throttled by maxParallelNodes to prevent overwhelming AI services</item>
/// <item>Rate limit handling with exponential backoff per ADR-016</item>
/// </list>
/// </remarks>
public class PlaybookOrchestrationService : IPlaybookOrchestrationService
{
    // Throttling configuration (per ADR-016)
    private const int DefaultMaxParallelNodes = 3;
    private const int MaxRateLimitRetries = 3;
    private static readonly TimeSpan BaseRetryDelay = TimeSpan.FromSeconds(2);

    private readonly INodeService _nodeService;
    private readonly INodeExecutorRegistry _executorRegistry;
    private readonly IScopeResolverService _scopeResolver;
    private readonly IAnalysisOrchestrationService _legacyOrchestrator;
    private readonly IInsightsActionRouter _insightsRouter;
    private readonly ITemplateEngine _templateEngine;
    private readonly ILogger<PlaybookOrchestrationService> _logger;

    /// <summary>
    /// R6 Pillar 6c (FR-37 / task 063) — optional context.* event emitter for
    /// <c>context.playbook_node_executing</c> / <c>context.playbook_node_completed</c>
    /// emission at the orchestration WRAPPER level (NFR-08 BINDING: NOT inside any of the
    /// 11 production node executors). Optional so existing test fixtures construct cleanly.
    /// </summary>
    private readonly Sprk.Bff.Api.Services.Ai.Telemetry.IContextEventEmitter? _contextEventEmitter;

    // In-memory run tracking. This service is Scoped, so the map holds only the runs this request started; a run
    // started by another request (or before a restart) is read from the durable record (FR-13, task 005).
    private readonly ConcurrentDictionary<Guid, PlaybookRunContext> _activeRuns = new();

    /// <summary>Outcome code logged when a durable run record write fails (FR-13). The run is not affected.</summary>
    internal const string PersistFailedOutcome = "playbook_run_persist_failed";

    /// <summary>Outcome code logged when a durable run record read fails; the run reads as not found (FR-13).</summary>
    internal const string ReadFailedOutcome = "playbook_run_read_failed";

    /// <summary>#3178: logged (run id only) when a read finds a stored Running run past its staleness limit and reports it timed out.</summary>
    internal const string StaleRunOutcome = "playbook_run_timed_out";

    /// <summary>Upper bound on one durable run record call, so a slow Dataverse cannot stall a run or a status read.</summary>
    private static readonly TimeSpan RunRecordCallTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// FR-13 (task 005): the durable run record. Optional so existing test fixtures construct without it; null means no
    /// persistence and no stored-run reads (the in-memory behaviour before FR-13).
    /// </summary>
    private readonly PlaybookRuns.PlaybookRunRecordStore? _runRecordStore;

    /// <summary>FR-13 (task 005): the request whose caller a stored run is read for (owner scope).</summary>
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly TimeProvider _time;

    public PlaybookOrchestrationService(
        INodeService nodeService,
        INodeExecutorRegistry executorRegistry,
        IScopeResolverService scopeResolver,
        IAnalysisOrchestrationService legacyOrchestrator,
        IInsightsActionRouter insightsRouter,
        ITemplateEngine templateEngine,
        ILogger<PlaybookOrchestrationService> logger,
        Sprk.Bff.Api.Services.Ai.Telemetry.IContextEventEmitter? contextEventEmitter = null,
        PlaybookRuns.PlaybookRunRecordStore? runRecordStore = null,
        IHttpContextAccessor? httpContextAccessor = null,
        TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _nodeService = nodeService;
        _executorRegistry = executorRegistry;
        _scopeResolver = scopeResolver;
        _legacyOrchestrator = legacyOrchestrator;
        _insightsRouter = insightsRouter ?? throw new ArgumentNullException(nameof(insightsRouter));
        _templateEngine = templateEngine ?? throw new ArgumentNullException(nameof(templateEngine));
        _logger = logger;
        _contextEventEmitter = contextEventEmitter;
        _runRecordStore = runRecordStore;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PlaybookStreamEvent> ExecuteAsync(
        PlaybookRunRequest request,
        HttpContext httpContext,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();

        _logger.LogInformation(
            "Starting playbook execution - RunId: {RunId}, PlaybookId: {PlaybookId}, Documents: {DocumentCount}",
            runId, request.PlaybookId, request.DocumentIds.Length);

        // #2257 (owner round 123, "run as the user"): an HTTP run is always a person's, and its record writes run AS that
        // person. The run routes' filter already resolved them (request.RunUserId); every other HTTP entry (analysis
        // execute, Insights ask, workspace pre-fill and summary, the Console's re-analysis tool) is resolved here, the same
        // way — WhoAmI over the request's own OBO token — never from a caller value. Unresolved stays null, and a writing
        // node then refuses to write (it never falls back to app-only). A System marker is not honoured on this path.
        if (request.StartedBy != PlaybookRunStartedBy.Person)
        {
            _logger.LogWarning(
                "Playbook {PlaybookId} was started over HTTP with StartedBy={StartedBy}; an HTTP run is always a person's run",
                request.PlaybookId, request.StartedBy);
        }

        var runUserId = request.RunUserId;
        if (runUserId is null && httpContext.RequestServices is not null)
        {
            runUserId = await Sprk.Bff.Api.Api.Filters.PlaybookAuthorizationFilter
                .ResolveCallerSystemUserIdAsync(httpContext, cancellationToken)
                .ConfigureAwait(false);
        }

        // Create run context. StartedByOid (task 164, sweep #78): the HTTP caller's Entra oid, recorded so the
        // run routes can tell who started the run. NOT UserId, which is a Dataverse
        // systemuserid for the eq-userid substitution: on the HTTP path it is the authenticated caller's systemuserid,
        // resolved server-side by the entry route (request.RunUserId — owner round 16 item 3), never a caller value.
        var context = new PlaybookRunContext(
            runId,
            request.PlaybookId,
            request.DocumentIds,
            httpContext,
            request.UserContext,
            request.Parameters)
        {
            StartedByOid = Sprk.Bff.Api.Infrastructure.Authentication.CallerResolution.ResolveObjectId(httpContext.User),
            UserId = runUserId is { } resolved && resolved != Guid.Empty ? resolved : null,
            Arguments = request.Arguments,
            StartedBy = PlaybookRunStartedBy.Person,
            TriggerSource = PlaybookRuns.PlaybookRunTriggerSource.Person,
            CorrelationId = httpContext.TraceIdentifier,
            LoadDocument = request.LoadDocument
        };

        // If the caller pre-loaded the document context, attach it so all nodes share it.
        if (request.Document != null)
        {
            context.Document = request.Document;
        }

        // The context already names its starter (StartedByOid, init-only), so the run has one from the first moment it can be found.
        _activeRuns[runId] = context;

        // Use a channel to handle events from try/catch blocks
        var channel = Channel.CreateUnbounded<PlaybookStreamEvent>();

        // Start execution in background
        var executionTask = ExecuteInternalAsync(request, context, channel.Writer, cancellationToken);

        // Read events from channel and yield them
        await foreach (var evt in channel.Reader.ReadAllAsync(cancellationToken))
        {
            yield return evt;
        }

        // Ensure execution task completed
        await executionTask;

        // Schedule cleanup after 1 hour
        ScheduleCleanup(runId);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PlaybookStreamEvent> ExecuteAppOnlyAsync(
        PlaybookRunRequest request,
        string tenantId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();

        _logger.LogInformation(
            "Starting app-only playbook execution - RunId: {RunId}, PlaybookId: {PlaybookId}, Documents: {DocumentCount}",
            runId, request.PlaybookId, request.DocumentIds.Length);

        // Extract userId from parameters (set by PlaybookSchedulerJob when fanning out per-user).
        // Without this, QueryDataverseNodeExecutor.ResolveUserId() returns null and the
        // FetchXml 'eq-userid' substitution is skipped — Dataverse then evaluates as the
        // BFF service principal (MI), returning 0 records. R3's PlaybookSchedulerJob passes
        // userId via Parameters["userId"] but did not wire it into context.UserId here.
        //
        // #2257 (owner round 123): that per-user target applies only to a System run, which writes app-only whatever user it
        // targets. A Person run on this path acts for request.RunUserId alone — a parameter never becomes the identity a
        // write runs as — and with no RunUserId it refuses to write.
        Guid? userId = null;
        if (request.StartedBy == PlaybookRunStartedBy.Person)
        {
            userId = request.RunUserId is { } person && person != Guid.Empty ? person : null;
        }
        else if (request.Parameters is not null
            && request.Parameters.TryGetValue("userId", out var userIdStr)
            && Guid.TryParse(userIdStr, out var parsedUserId))
        {
            userId = parsedUserId;
        }

        // Create run context without HttpContext (app-only mode)
        var context = new PlaybookRunContext(
            runId,
            request.PlaybookId,
            request.DocumentIds,
            tenantId,
            cancellationToken,
            request.UserContext,
            request.Parameters)
        {
            UserId = userId,
            Arguments = request.Arguments,
            StartedBy = request.StartedBy,
            TriggerSource = TriggerSourceOf(request)
        };

        if (request.Document != null)
        {
            context.Document = request.Document;
        }

        _activeRuns[runId] = context;

        var channel = Channel.CreateUnbounded<PlaybookStreamEvent>();

        var executionTask = ExecuteAppOnlyInternalAsync(request, context, channel.Writer, cancellationToken);

        await foreach (var evt in channel.Reader.ReadAllAsync(cancellationToken))
        {
            yield return evt;
        }

        await executionTask;
        ScheduleCleanup(runId);
    }

    private async Task ExecuteAppOnlyInternalAsync(
        PlaybookRunRequest request,
        PlaybookRunContext context,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var nodes = await _nodeService.GetNodesAsync(request.PlaybookId, cancellationToken);

            if (nodes.Length == 0)
            {
                _logger.LogError(
                    "App-only execution requires node-based playbook. Playbook {PlaybookId} has no nodes.",
                    request.PlaybookId);

                context.MarkFailed("App-only execution requires a node-based playbook (no nodes found).", "playbook_has_no_nodes");
                await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                    context.RunId, context.PlaybookId,
                    "App-only execution requires a node-based playbook. Configure nodes in the Playbook Builder.",
                    failureCode: context.FailureCode),
                    CancellationToken.None);
                return;
            }

            _logger.LogInformation(
                "App-only mode: Playbook {PlaybookId} has {NodeCount} nodes — using node-based execution",
                request.PlaybookId, nodes.Length);

            await ExecuteNodeBasedModeAsync(context, nodes, writer, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || context.CancellationToken.IsCancellationRequested)
        {
            context.MarkCancelled();
            await writer.WriteAsync(PlaybookStreamEvent.RunCancelled(
                context.RunId, context.PlaybookId), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "App-only playbook execution failed - RunId: {RunId}", context.RunId);
            var failureDetail = ProblemDetailsHelper.Explain("The playbook run failed.", ex);
            context.MarkFailed(failureDetail, "playbook_run_exception");
            await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                context.RunId, context.PlaybookId, failureDetail, failureCode: context.FailureCode), CancellationToken.None);
        }
        finally
        {
            // FR-13 (task 005): the run's final state reaches its durable record before the stream ends, so a client
            // that waits for the end of the stream reads the final state. Never throws (see PersistRunAsync).
            await PersistRunAsync(context, "complete", isFinal: true);
            writer.Complete();
        }
    }

    private async Task ExecuteInternalAsync(
        PlaybookRunRequest request,
        PlaybookRunContext context,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        // spaarkeai-mcp-bff-api-r2 task 037a (D-037-engine (b), ADR-039 Path C, owner-approved): a run that carries an AnalysisId saves its
        // Deliver Output to that analysis once, when it ends and before its terminal event is read, through the Analysis wrapper's own save
        // (AnalysisResultPersistence.SaveNodeRunAsync). No AnalysisId: this writer. Task 037 review F-B: built once, so a node run that ends
        // by an exception (the RunFailed below) saves its streamed text too; a cancelled run is not saved, as the wrapper does not.
        var nodeRunWriter = NodeRunAnalysisSave.SavingWriter(writer, request.AnalysisId, context.HttpContext?.RequestServices, context.RunId, _logger);
        try
        {
            // Load nodes to detect mode
            var nodes = await _nodeService.GetNodesAsync(request.PlaybookId, cancellationToken);

            if (nodes.Length == 0)
            {
                // Legacy mode - delegate to existing orchestrator
                _logger.LogInformation(
                    "Playbook {PlaybookId} has no nodes - using Legacy mode",
                    request.PlaybookId);

                await ExecuteLegacyModeAsync(request, context, writer, cancellationToken);
            }
            else
            {
                // NodeBased mode - use new orchestration
                _logger.LogInformation(
                    "Playbook {PlaybookId} has {NodeCount} nodes - using NodeBased mode",
                    request.PlaybookId, nodes.Length);

                await ExecuteNodeBasedModeAsync(context, nodes, nodeRunWriter, cancellationToken);
            }
        }
        // Only a cancellation the CALLER asked for is a cancelled run: the SSE request token, or the run context's own token
        // (the Stop button: POST /runs/{id}/cancel -> context.Cancel()). Any other OperationCanceledException (an upstream
        // HTTP timeout surfaces as a TaskCanceledException) is a failure: it falls through to the RunFailed path below
        // instead of ending the stream as RunCancelled, which the Analysis bridge drops (a silent "success").
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || context.CancellationToken.IsCancellationRequested)
        {
            context.MarkCancelled();
            await writer.WriteAsync(PlaybookStreamEvent.RunCancelled(
                context.RunId, context.PlaybookId), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Playbook execution failed - RunId: {RunId}", context.RunId);
            context.MarkFailed(ProblemDetailsHelper.Explain("The playbook run failed.", ex), "playbook_run_exception");
            // ADR-019: this event goes to the caller's SSE stream. The exception stays in the log above; the stream
            // gets the fixed text, the stable code and the trace id that finds the log entry.
            await nodeRunWriter.WriteAsync(PlaybookStreamEvent.BuildRunFailedEvent(
                context.RunId, context.PlaybookId, context.HttpContext?.TraceIdentifier ?? context.RunId.ToString(), context.FailureCode),
                CancellationToken.None);
        }
        finally
        {
            // FR-13 (task 005): the run's final state reaches its durable record before the stream ends, so a client
            // that waits for the end of the stream reads the final state. Never throws (see PersistRunAsync).
            await PersistRunAsync(context, "complete", isFinal: true);
            writer.Complete();
        }
    }

    /// <inheritdoc />
    public async Task<PlaybookValidationResult> ValidateAsync(
        Guid playbookId,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        try
        {
            var nodes = await _nodeService.GetNodesAsync(playbookId, cancellationToken);

            if (nodes.Length == 0)
            {
                // Legacy mode - no graph validation needed
                return PlaybookValidationResult.Success(
                    ["Playbook uses Legacy mode (no nodes defined)"]);
            }

            // Build execution graph to validate
            var graph = new ExecutionGraph(nodes);

            // Check for cycles (throws if cycle detected)
            if (!graph.IsValid())
            {
                errors.Add("Playbook contains circular dependencies");
                return PlaybookValidationResult.Failure(errors.ToArray());
            }

            // Validate each node
            foreach (var node in nodes)
            {
                if (IsRemovedStep(node))
                {
                    (node.IsActive ? errors : warnings).Add(
                        $"Node '{node.Name}' is the Send Email step, which is no longer available. Remove the step.");
                }

                // Check action exists
                var action = await _scopeResolver.GetActionAsync(node.ActionId, cancellationToken);
                if (action == null)
                {
                    errors.Add($"Node '{node.Name}' references non-existent action");
                    continue;
                }

                // Check dependencies are valid
                foreach (var depId in node.DependsOn)
                {
                    if (!nodes.Any(n => n.Id == depId))
                    {
                        errors.Add($"Node '{node.Name}' depends on non-existent node {depId}");
                    }
                }

                if (IsReservedOutputVariable(node.OutputVariable))
                {
                    errors.Add($"Node '{node.Name}' uses the reserved outputVariable '{node.OutputVariable}' (the per-item root of CreateNotification)");
                }

                // Check output variable is unique
                var duplicateOutputs = nodes
                    .Where(n => n.Id != node.Id && n.OutputVariable == node.OutputVariable)
                    .ToList();
                if (duplicateOutputs.Count > 0)
                {
                    errors.Add($"Output variable '{node.OutputVariable}' is used by multiple nodes");
                }
            }

            // Validate JPS prompt schemas on AI nodes
            await ValidatePromptSchemasAsync(nodes, graph, errors, warnings, cancellationToken);

            // Warn about disabled nodes
            var disabledNodes = nodes.Where(n => !n.IsActive).ToList();
            if (disabledNodes.Count > 0)
            {
                warnings.Add($"{disabledNodes.Count} node(s) are disabled and will be skipped");
            }

            if (errors.Count > 0)
            {
                return PlaybookValidationResult.Failure(errors.ToArray());
            }

            return PlaybookValidationResult.Success(warnings.ToArray());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating playbook {PlaybookId}", playbookId);
            return PlaybookValidationResult.Failure(ProblemDetailsHelper.Explain("Validation failed.", ex));
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// FR-13 (task 005): the in-memory run when the current caller started it (<see cref="FindRunStartedByCaller"/>), else the durable record when the run-row read rule
    /// lets the caller read it (FR-15, task 031: <see cref="ReadOwnedStoredRunAsync"/>; the status for a document or record reader of a
    /// run no person started, the detail for the starter, the <c>sprk_onbehalfofuser</c> person (task 062) and administrators only), else <c>null</c>.
    /// </remarks>
    public async Task<PlaybookRunStatus?> GetRunStatusAsync(
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (FindRunStartedByCaller(runId) is { } context)
        {
            // Approximate node count from stored outputs
            var nodeCount = context.NodeOutputs.Count;
            return context.GetStatus(nodeCount);
        }

        var stored = await ReadOwnedStoredRunAsync(runId, PlaybookRuns.PlaybookRunReadScope.Status, cancellationToken).ConfigureAwait(false);
        return stored?.ToStatus(_time.GetUtcNow());
    }

    /// <inheritdoc />
    /// <remarks>
    /// The starter's only (<see cref="FindRunStartedByCaller"/>), as <c>IPlaybookRunAi.CancelAsCallerAsync</c>, which the cancel route calls.
    /// Server code stops a run it started itself with the token it passed to the run.
    /// </remarks>
    public Task<bool> CancelAsync(
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (FindRunStartedByCaller(runId) is { } context)
        {
            if (context.State == PlaybookRunState.Running)
            {
                context.Cancel();
                _logger.LogInformation("Cancelled playbook run {RunId}", runId);
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }

    /// <inheritdoc />
    public Task<Models.Ai.PlaybookRunHistoryResponse> GetRunHistoryAsync(
        Guid playbookId,
        int page = 1,
        int pageSize = 20,
        string? stateFilter = null,
        CancellationToken cancellationToken = default)
    {
        // This playbook's runs that the caller started (IsSameOid: no caller, or a run no person started, matches nothing).
        var callerOid = Sprk.Bff.Api.Infrastructure.Authentication.CallerResolution.ResolveObjectId(_httpContextAccessor?.HttpContext?.User);
        var runs = _activeRuns.Values.Where(r => r.PlaybookId == playbookId && callerOid is not null && PlaybookRuns.PlaybookRunRecordStore.IsSameOid(r.StartedByOid, callerOid));

        // Apply state filter
        if (!string.IsNullOrWhiteSpace(stateFilter) &&
            Enum.TryParse<PlaybookRunState>(stateFilter, ignoreCase: true, out var state))
        {
            runs = runs.Where(r => r.State == state);
        }

        // Order by start time descending (most recent first)
        var orderedRuns = runs
            .OrderByDescending(r => r.StartedAt)
            .ToList();

        var totalCount = orderedRuns.Count;

        // Apply pagination
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var skip = (Math.Max(1, page) - 1) * normalizedPageSize;

        var pageItems = orderedRuns
            .Skip(skip)
            .Take(normalizedPageSize)
            .Select(r => ConvertToRunSummary(r))
            .ToArray();

        var response = new Models.Ai.PlaybookRunHistoryResponse
        {
            Items = pageItems,
            TotalCount = totalCount,
            Page = page,
            PageSize = normalizedPageSize
        };

        _logger.LogDebug(
            "Retrieved run history for playbook {PlaybookId}: {Count} of {Total} runs (page {Page})",
            playbookId, pageItems.Length, totalCount, page);

        return Task.FromResult(response);
    }

    /// <inheritdoc />
    /// <remarks>
    /// FR-13 (task 005): the in-memory run when the current caller started it (<see cref="FindRunStartedByCaller"/>), else the durable record when the run-row read rule
    /// lets the caller read it (FR-15, task 031: <see cref="ReadOwnedStoredRunAsync"/>; the status for a document or record reader of a
    /// run no person started, the detail for the starter, the <c>sprk_onbehalfofuser</c> person (task 062) and administrators only), else <c>null</c>.
    /// </remarks>
    public async Task<Models.Ai.PlaybookRunDetail?> GetRunDetailAsync(
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (FindRunStartedByCaller(runId) is not { } context)
        {
            // FR-15: the detail (node names, timings, node errors) is the starter's, the on-behalf-of person's and administrators' only.
            var stored = await ReadOwnedStoredRunAsync(runId, PlaybookRuns.PlaybookRunReadScope.Full, cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                return null;
            }

            var storedDetail = stored.ToDetail(_time.GetUtcNow());
            _logger.LogDebug(
                "Retrieved stored run detail for {RunId}: {NodeCount} nodes",
                runId, storedDetail.NodeDetails.Length);
            return storedDetail;
        }

        var summary = ConvertToRunSummary(context);
        var nodeDetails = context.NodeOutputs.Values
            .Select(output => new Models.Ai.NodeRunDetail
            {
                NodeId = output.NodeId,
                NodeName = output.OutputVariable, // Use output variable as proxy for name
                OutputVariable = output.OutputVariable,
                Success = output.Success,
                DurationMs = output.Metrics.DurationMs,
                TokensIn = output.Metrics.TokensIn,
                TokensOut = output.Metrics.TokensOut,
                Confidence = output.Confidence,
                ErrorMessage = ProblemDetailsHelper.Redact(output.ErrorMessage),
                OutputPreview = TruncateOutput(output.TextContent)
            })
            .ToArray();

        var detail = new Models.Ai.PlaybookRunDetail
        {
            RunId = summary.RunId,
            PlaybookId = summary.PlaybookId,
            State = summary.State,
            StartedAt = summary.StartedAt,
            CompletedAt = summary.CompletedAt,
            DurationMs = summary.DurationMs,
            TotalNodes = summary.TotalNodes,
            CompletedNodes = summary.CompletedNodes,
            FailedNodes = summary.FailedNodes,
            SkippedNodes = summary.SkippedNodes,
            TotalTokensIn = summary.TotalTokensIn,
            TotalTokensOut = summary.TotalTokensOut,
            ErrorMessage = summary.ErrorMessage,
            DocumentIds = context.DocumentIds,
            UserContext = context.UserContext,
            NodeDetails = nodeDetails
        };

        _logger.LogDebug(
            "Retrieved run detail for {RunId}: {NodeCount} nodes",
            runId, nodeDetails.Length);

        return detail;
    }

    #region Private Methods - Run History Helpers

    private static Models.Ai.PlaybookRunSummary ConvertToRunSummary(PlaybookRunContext context)
    {
        var nodeCount = context.NodeOutputs.Count;
        var metrics = context.GetMetrics(nodeCount);

        return new Models.Ai.PlaybookRunSummary
        {
            RunId = context.RunId,
            PlaybookId = context.PlaybookId,
            State = context.State.ToString(),
            StartedAt = context.StartedAt,
            CompletedAt = context.CompletedAt,
            DurationMs = context.CompletedAt.HasValue
                ? (long)(context.CompletedAt.Value - context.StartedAt).TotalMilliseconds
                : null,
            TotalNodes = metrics.TotalNodes,
            CompletedNodes = metrics.CompletedNodes,
            FailedNodes = metrics.FailedNodes,
            SkippedNodes = metrics.SkippedNodes,
            TotalTokensIn = metrics.TotalTokensIn,
            TotalTokensOut = metrics.TotalTokensOut,
            ErrorMessage = context.ErrorMessage
        };
    }

    private static string? TruncateOutput(string? value, int maxLength = 200)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        if (value.Length <= maxLength)
            return value;

        return value[..maxLength] + "...";
    }

    #endregion

    /// <summary>
    /// The in-memory run <paramref name="runId"/> when the current HTTP caller started it, else <c>null</c>: every route for a playbook run
    /// asks for its starter.
    /// </summary>
    /// <remarks>
    /// The stored-run rule's own starter comparison (<see cref="PlaybookRuns.PlaybookRunRecordStore.IsSameOid"/>) on
    /// <see cref="PlaybookRunContext.StartedByOid"/>. Its other readers (the on-behalf-of person, an administrator, a subject reader) are
    /// decided from the run row, so a read goes on to <see cref="ReadOwnedStoredRunAsync"/> for them, as the detached runner's read does. A run
    /// with no known starter (an app-only run) and a request with no caller match nothing here.
    /// </remarks>
    private PlaybookRunContext? FindRunStartedByCaller(Guid runId) =>
        Sprk.Bff.Api.Infrastructure.Authentication.CallerResolution.ResolveObjectId(_httpContextAccessor?.HttpContext?.User) is { } callerOid
        && _activeRuns.TryGetValue(runId, out var context)
        && PlaybookRuns.PlaybookRunRecordStore.IsSameOid(context.StartedByOid, callerOid)
            ? context
            : null;

    #region Private Methods - Durable Run Record (FR-13, task 005)

    /// <summary>
    /// Reads the durable record of a run <see cref="FindRunStartedByCaller"/> did not answer, for the current HTTP caller as the run-row read rule allows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Reader scope.</b> This service is Scoped and <see cref="_activeRuns"/> is an instance field, so before FR-13 a
    /// status or detail request could only ever see a run its own request started. The route ledger credits the status, stream
    /// and detail routes to the handler's decision (<c>RouteAuthorizationGuardTests.Ledger.cs</c>, task 031: the store's
    /// <c>DecideReadAsync</c>); cancel stays caller-scoped. The durable record is returned by the store's one read decision (FR-15, spaarke-ai-platform-consolidation-r1
    /// task 031; <see cref="PlaybookRuns.PlaybookRunRecordStore.GetOwnedRunAsync(Guid, System.Security.Claims.ClaimsPrincipal, PlaybookRuns.PlaybookRunReadScope, CancellationToken)"/>),
    /// given the request's principal and never its token: the run's starter (unchanged), the person it acts on behalf of
    /// (<c>sprk_onbehalfofuser</c>, task 062; full scope, never cancel), an administrator, or, for the STATUS read
    /// (<paramref name="scope"/> <see cref="PlaybookRuns.PlaybookRunReadScope.Status"/>) of a run no person started, a caller who can open
    /// the document or record the run worked on (without the run's free-text error). The detail read
    /// (<see cref="PlaybookRuns.PlaybookRunReadScope.Full"/>) stays the starter's, the on-behalf-of person's and administrators'. Any other caller, a request with no
    /// caller, and a person's run read by someone else get <c>null</c>, which the routes already answer with the same 404 as an unknown
    /// run id.
    /// </para>
    /// <para>
    /// <b>Failure.</b> A failed or timed-out read throws (<see cref="ReadFailedOutcome"/> in the message), which the run
    /// routes answer with their existing 500. It does not read as not found: a 404 is a terminal answer that would tell
    /// the owner, during a Dataverse fault, that their run does not exist. The read fails before ownership or existence
    /// is known, so the 500 says nothing about either.
    /// </para>
    /// </remarks>
    private async Task<PlaybookRuns.StoredPlaybookRun?> ReadOwnedStoredRunAsync(
        Guid runId, PlaybookRuns.PlaybookRunReadScope scope, CancellationToken cancellationToken)
    {
        if (_runRecordStore is null)
        {
            return null;
        }

        var caller = _httpContextAccessor?.HttpContext?.User;
        if (caller is null || Sprk.Bff.Api.Infrastructure.Authentication.CallerResolution.ResolveObjectId(caller) is null)
        {
            return null;
        }

        try
        {
            var stored = await BoundedAsync(
                ct => _runRecordStore.GetOwnedRunAsync(runId, caller, scope, ct), cancellationToken).ConfigureAwait(false);

            // #3178: the one read-time staleness rule, shared by the REST status and detail routes and the MCP status tool (both read here).
            // A Running run with no update past the limit was lost (a restart, a failed final write): it reads Failed, timed out. The row
            // is not rewritten, and no background worker looks for such runs (ADR-052).
            // FR-14 (task 030): the limit follows the run's trigger source, so a legitimate long run no person started is not reported lost.
            // The store owns the rule: for a run no person started it also asks the run's durable row, bounded there.
            if (stored is null)
            {
                return null;
            }

            var reported = await _runRecordStore.AsReportedAsync(stored, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            if (reported.State != stored.State && reported.ErrorCode == PlaybookRunReasonCodes.TimedOut)
            {
                _logger.LogDebug(
                    "Stored playbook run read as timed out - Outcome: {Outcome}, RunId: {RunId}", StaleRunOutcome, runId);
            }

            return reported;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Wrapped (not logged here) so the route's own error log carries the outcome code once.
            throw new InvalidOperationException(
                $"{ReadFailedOutcome}: the durable record of run {runId:D} could not be read ({ex.GetType().Name}).", ex);
        }
    }

    /// <summary>
    /// Runs one durable run record call with a hard upper bound of <see cref="RunRecordCallTimeout"/>: the call's token is
    /// cancelled at the bound, and the wait ends at the bound even if the Dataverse client ignores its token (the call is
    /// then abandoned). Throws <see cref="TimeoutException"/> at the bound.
    /// </summary>
    private static async Task<T> BoundedAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RunRecordCallTimeout);
        return await call(timeout.Token).WaitAsync(RunRecordCallTimeout, cancellationToken).ConfigureAwait(false);
    }

    private static Task BoundedAsync(Func<CancellationToken, Task> call) =>
        BoundedAsync(async ct => { await call(ct).ConfigureAwait(false); return true; }, CancellationToken.None);

    /// <summary>
    /// Writes the run's current state to its durable record (an upsert keyed by the run id). Never throws and never
    /// changes the run, its events or its in-memory state.
    /// </summary>
    /// <remarks>
    /// <para>
    /// FR-14 (task 030, #3660): every run kind is recorded, with its trigger source. A person's run always is; a run no person
    /// started (the scheduler's per-user fan-out, app-only analysis, a background job) only while the System-run switch is on
    /// (<see cref="PlaybookRuns.PlaybookRunRecordStore.Records"/>, off by default; NFR-02). A run that is not recorded writes
    /// nothing, node rows included.
    /// </para>
    /// <para>
    /// If the start write fails, the run's node rows are skipped (their parent row may not exist), but the final write
    /// (<paramref name="isFinal"/>) is always attempted: it is an upsert, so it lands whether the start write failed,
    /// timed out after Dataverse committed it, or succeeded. A Dataverse outage or missing columns therefore cost two
    /// failed calls per run.
    /// </para>
    /// </remarks>
    private async Task PersistRunAsync(PlaybookRunContext context, string operation, bool isFinal = false)
    {
        if (_runRecordStore is null || !_runRecordStore.Records(context.TriggerSource))
        {
            return;
        }

        var recordState = context.RunRecordState;
        if (recordState == PlaybookRunContext.RunRecordUnavailable && !isFinal)
        {
            return;
        }

        var record = BuildRunRecord(context);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await BoundedAsync(ct => _runRecordStore.WriteRunAsync(record, ct)).ConfigureAwait(false);
            if (recordState == PlaybookRunContext.RunRecordNotWritten)
            {
                context.RunRecordState = PlaybookRunContext.RunRecordWritten;
            }
        }
        catch (Exception ex)
        {
            if (recordState == PlaybookRunContext.RunRecordNotWritten)
            {
                context.RunRecordState = PlaybookRunContext.RunRecordUnavailable;
            }

            _logger.LogWarning(
                "Playbook run record write failed; the run continues - Outcome: {Outcome}, Operation: {Operation}, RunId: {RunId}, PlaybookId: {PlaybookId}, ErrorType: {ErrorType}, ElapsedMs: {ElapsedMs}",
                PersistFailedOutcome, operation, context.RunId, context.PlaybookId, ex.GetType().Name, stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Writes one <c>sprk_playbooknoderun</c> row for a node the run reached. Never throws. A node that stored an output
    /// is Completed or Failed; a node skipped before it produced one (its output never entered the run) is Skipped.
    /// </summary>
    private async Task PersistNodeRunAsync(
        PlaybookRunContext context,
        PlaybookNodeDto node,
        NodeOutput output,
        int sequence,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt)
    {
        if (_runRecordStore is null || context.RunRecordState != PlaybookRunContext.RunRecordWritten)
        {
            return;
        }

        var storedInRun = ReferenceEquals(context.GetOutput(node.OutputVariable), output);
        var outcome = !storedInRun
            ? PlaybookRuns.PlaybookNodeRunOutcome.Skipped
            : output.Success ? PlaybookRuns.PlaybookNodeRunOutcome.Completed : PlaybookRuns.PlaybookNodeRunOutcome.Failed;

        var record = new PlaybookRuns.PlaybookNodeRunRecord
        {
            RunId = context.RunId,
            NodeId = node.Id,
            Name = node.OutputVariable,
            Outcome = outcome,
            Sequence = sequence,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            DurationMs = output.Metrics.DurationMs,
            TokensIn = output.Metrics.TokensIn,
            TokensOut = output.Metrics.TokensOut,
            Confidence = output.Confidence,
            ErrorMessage = output.Success ? null : output.ErrorMessage,
        };

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await BoundedAsync(ct => _runRecordStore.CreateNodeRunAsync(record, ct)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Playbook node run record write failed; the run continues - Outcome: {Outcome}, Operation: {Operation}, RunId: {RunId}, PlaybookId: {PlaybookId}, NodeId: {NodeId}, ErrorType: {ErrorType}, ElapsedMs: {ElapsedMs}",
                PersistFailedOutcome, "node", context.RunId, context.PlaybookId, node.Id, ex.GetType().Name, stopwatch.ElapsedMilliseconds);
        }
    }

    private static PlaybookRuns.PlaybookRunRecord BuildRunRecord(PlaybookRunContext context)
    {
        var metrics = context.GetMetrics(context.NodeOutputs.Count);

        return new PlaybookRuns.PlaybookRunRecord
        {
            RunId = context.RunId,
            PlaybookId = context.PlaybookId,
            // This service runs the node engine: its rows are Engine runs. It sets none of the Action, Binding or
            // parent-run references (those belong to prompted and coded runs, written by their own callers).
            Kind = PlaybookRuns.PlaybookRunKind.Engine,
            State = context.State,
            StartedAt = context.StartedAt,
            CompletedAt = context.CompletedAt,
            ErrorMessage = context.ErrorMessage,
            ErrorCode = context.State == PlaybookRunState.Failed ? context.FailureCode : null,
            // FR-14 (task 030): the run's starter, only when a person started it. A System run's UserId is the user it targets (the
            // scheduler's per-user notification run), never its starter, so its row has no sprk_triggeredby and no owner read returns it.
            TriggerSource = context.TriggerSource,
            TriggeredBy = context.StartedBy == PlaybookRunStartedBy.Person ? context.UserId : null,
            // FR-24a (task 062): a person's run acts on behalf of that person (the same verified user). The scheduler's and intake's
            // on-behalf-of users come from their own server-side producers (tasks 064 and 063); no request field feeds this.
            OnBehalfOf = context.StartedBy == PlaybookRunStartedBy.Person ? context.UserId : null,
            // The same correlation id the run's failure event carries (BuildRunFailedEvent): the request's trace id,
            // captured at start; the run id for an app-only run.
            CorrelationId = context.CorrelationId ?? context.RunId.ToString("D"),
            Regarding = ResolveRegarding(context.Parameters),
            DocumentIds = context.DocumentIds,
            // Task 061: sprk_inputcontextjson v1 - the validated arguments, else the parameters typed by the global allow-list.
            Arguments = context.Arguments ?? PublicContracts.RunArguments.FromStringMap(context.Parameters),
            Summary = BuildSummary(context.State, metrics),
        };
    }

    /// <summary>
    /// FR-14 (task 030): the trigger source of a run started on the app-only entry. A person's run is
    /// <see cref="PlaybookRuns.PlaybookRunTriggerSource.Person"/>; a System run takes its background entry's own source, and one that names
    /// none (or names Person, which a run with no person cannot be) is <see cref="PlaybookRuns.PlaybookRunTriggerSource.System"/>.
    /// </summary>
    internal static PlaybookRuns.PlaybookRunTriggerSource TriggerSourceOf(PlaybookRunRequest request) =>
        request.StartedBy == PlaybookRunStartedBy.Person
            ? PlaybookRuns.PlaybookRunTriggerSource.Person
            : request.TriggerSource is { } source && source != PlaybookRuns.PlaybookRunTriggerSource.Person && Enum.IsDefined(source)
                ? source
                : PlaybookRuns.PlaybookRunTriggerSource.System;

    /// <summary>
    /// The run's record subject: the first record-identity parameter (<see cref="PlaybookParameterPolicy.RecordIdentityParameters"/>)
    /// that holds a GUID — the same parameters the run route authorizes as records. <c>null</c> when the run has none.
    /// </summary>
    private static PlaybookRuns.PlaybookRunRegarding? ResolveRegarding(IReadOnlyDictionary<string, string> parameters)
    {
        foreach (var (parameterName, entityLogicalName) in PlaybookParameterPolicy.RecordIdentityParameters)
        {
            foreach (var (key, value) in parameters)
            {
                if (string.Equals(key, parameterName, StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParse(value, out var recordId)
                    && recordId != Guid.Empty)
                {
                    return new PlaybookRuns.PlaybookRunRegarding(entityLogicalName, recordId);
                }
            }
        }

        return null;
    }

    /// <summary>A short summary built from counts only — never document content, prompts or model output (ADR-015).</summary>
    private static string BuildSummary(PlaybookRunState state, PlaybookRunMetrics metrics) =>
        $"{state}. Nodes: {metrics.CompletedNodes} completed, {metrics.FailedNodes} failed, {metrics.SkippedNodes} skipped. "
        + $"Tokens: {metrics.TotalTokensIn} in, {metrics.TotalTokensOut} out.";

    #endregion

    /// <summary>
    /// FR-04 (spaarke-ai-platform-consolidation-r1 task 013, #3658): whether the run's starter has cancelled it, from any instance
    /// (<see cref="PlaybookRuns.PlaybookRunRecordStore.IsCancelRequestedAsync"/>). Only a person's run with a caller context can be
    /// cancelled by its starter (the cancel checks the starter first); an app-only run never is. Never throws.
    /// </summary>
    private Task<bool> StarterCancelledAsync(PlaybookRunContext context) =>
        context.HttpContext is { } http && context.StartedBy == PlaybookRunStartedBy.Person
            ? PlaybookRuns.PlaybookRunRecordStore.IsCancelRequestedAsync(http, context.RunId, _logger)
            : Task.FromResult(false);

    #region Private Methods - Cleanup

    private void ScheduleCleanup(Guid runId)
    {
        // Remove from cache after 1 hour
        Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromHours(1));
            _activeRuns.TryRemove(runId, out _);
        });
    }

    #endregion

    #region Private Methods - Legacy Mode

    /// <summary>
    /// Executes playbook in Legacy mode by delegating to existing orchestrator.
    /// Wraps AnalysisStreamChunk events as PlaybookStreamEvent.
    /// </summary>
    private async Task ExecuteLegacyModeAsync(
        PlaybookRunRequest request,
        PlaybookRunContext context,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;

        // Write start event
        await writer.WriteAsync(PlaybookStreamEvent.RunStarted(
            context.RunId, context.PlaybookId, 1), cancellationToken);

        // FR-13 (task 005): a legacy run is Running from here, as a node-based run is (it used to stay Pending until it
        // ended), and its durable record starts now.
        context.MarkRunning();
        await PersistRunAsync(context, "start");

        // Create legacy request
        var legacyRequest = new PlaybookExecuteRequest
        {
            PlaybookId = request.PlaybookId,
            DocumentIds = request.DocumentIds,
            AdditionalContext = request.UserContext,
            // spaarkeai-mcp-bff-api-r2 task 037a (D-037-engine (a), #3285): the server-created analysis the wrapper writes to.
            // null (every entry but the Copilot start): the wrapper mints its own id, as before.
            AnalysisId = request.AnalysisId
        };

        var tokenUsage = new TokenUsage(0, 0);

        if (context.HttpContext is null)
        {
            context.MarkFailed("Legacy mode requires HttpContext — use node-based playbook for app-only execution", "legacy_requires_http_context");
            await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                context.RunId, context.PlaybookId,
                "Legacy mode requires HttpContext. Configure nodes in the Playbook Builder for app-only execution.",
                failureCode: context.FailureCode),
                cancellationToken);
            return;
        }

        await foreach (var chunk in _legacyOrchestrator.ExecutePlaybookAsync(
            legacyRequest, context.HttpContext, cancellationToken))
        {
            // Convert AnalysisStreamChunk to PlaybookStreamEvent
            switch (chunk.Type)
            {
                case "metadata":
                    // Already sent RunStarted
                    break;

                case "chunk":
                    if (!string.IsNullOrEmpty(chunk.Content))
                    {
                        await writer.WriteAsync(PlaybookStreamEvent.NodeProgress(
                            context.RunId, context.PlaybookId, Guid.Empty, chunk.Content), cancellationToken);
                    }
                    break;

                case "done":
                    if (chunk.TokenUsage != null)
                    {
                        tokenUsage = chunk.TokenUsage;
                    }
                    break;

                case "error":
                    var legacyError = ProblemDetailsHelper.Redact(chunk.Error) ?? "Unknown error";
                    context.MarkFailed(legacyError, "legacy_run_error");
                    await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                        context.RunId, context.PlaybookId, legacyError, failureCode: context.FailureCode), cancellationToken);
                    return;
            }
        }

        // Write completion
        context.MarkCompleted();
        var metrics = new PlaybookRunMetrics
        {
            TotalNodes = 1,
            CompletedNodes = 1,
            TotalTokensIn = tokenUsage.Input,
            TotalTokensOut = tokenUsage.Output,
            Duration = DateTimeOffset.UtcNow - startedAt
        };

        await writer.WriteAsync(PlaybookStreamEvent.RunCompleted(
            context.RunId, context.PlaybookId, metrics), cancellationToken);
    }

    #endregion

    #region Private Methods - NodeBased Mode

    /// <summary>
    /// Executes playbook in NodeBased mode using ExecutionGraph.
    /// Phase 3: Executes nodes in parallel within batches, respecting dependencies.
    /// </summary>
    private async Task ExecuteNodeBasedModeAsync(
        PlaybookRunContext context,
        PlaybookNodeDto[] nodes,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        context.MarkRunning();

        // Every node run comes through here, whoever started it. Disabled steps are left out of a run, so they do not stop it.
        if (nodes.Any(n => n.IsActive && IsRemovedStep(n)))
        {
            _logger.LogWarning("Playbook {PlaybookId} has an active step that is no longer available; run {RunId} did not start", context.PlaybookId, context.RunId);
            context.MarkFailed(RemovedStepMessage, PlaybookFailureCategories.RemovedStepCode);
            await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                context.RunId, context.PlaybookId, RemovedStepMessage, failureCode: context.FailureCode), cancellationToken);
            return;
        }

        // Build execution graph
        var graph = new ExecutionGraph(nodes);
        var totalNodes = graph.NodeCount;

        _logger.LogDebug(
            "Built execution graph for playbook {PlaybookId}: {NodeCount} active nodes",
            context.PlaybookId, totalNodes);

        // Write start event
        await writer.WriteAsync(PlaybookStreamEvent.RunStarted(
            context.RunId, context.PlaybookId, totalNodes), cancellationToken);

        // FR-13 (task 005): the durable record of the run starts now (state Running).
        await PersistRunAsync(context, "start");

        // #5051: the document a node reads, when the entry left the loading to the run. Unreadable: the run fails and says so, instead
        // of a node failing as if the playbook were set up wrongly.
        if (context.LoadDocument && context.Document is null && PlaybookDocumentNeed.ReadsTheDocument(nodes)
            && await LoadDocumentAsync(context).ConfigureAwait(false) is { } loadFailure)
        {
            // FR-04: a run its starter stopped while the document was read ends cancelled, as between nodes.
            if (await StarterCancelledAsync(context).ConfigureAwait(false))
            {
                context.MarkCancelled();
                await writer.WriteAsync(PlaybookStreamEvent.RunCancelled(context.RunId, context.PlaybookId), cancellationToken);
                return;
            }

            context.MarkFailed(DocumentUnreadableMessage, loadFailure);
            await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                context.RunId, context.PlaybookId, DocumentUnreadableMessage, context.GetMetrics(totalNodes),
                failureCode: context.FailureCode), cancellationToken);
            return;
        }

        // Get execution batches for parallel processing
        var batches = graph.GetExecutionBatches();

        _logger.LogDebug(
            "Execution batches for playbook {PlaybookId}: {BatchCount} batches",
            context.PlaybookId, batches.Count);

        // Create semaphore for throttling parallel execution
        using var throttle = new SemaphoreSlim(DefaultMaxParallelNodes, DefaultMaxParallelNodes);

        // Execute batches sequentially (nodes within batch execute in parallel)
        var batchNumber = 0;
        var stoppedByStarter = false;
        foreach (var batch in batches)
        {
            batchNumber++;

            if (context.CancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation(
                    "Playbook execution cancelled before batch {BatchNumber}",
                    batchNumber);
                break;
            }

            // FR-04 (task 013, #3658): the starter's cancel, recorded in shared state from any instance, is read between steps. The
            // batch in flight has finished; no further node starts.
            if (await StarterCancelledAsync(context).ConfigureAwait(false))
            {
                stoppedByStarter = true;
                break;
            }

            _logger.LogDebug(
                "Executing batch {BatchNumber}/{TotalBatches} with {NodeCount} nodes: {Nodes}",
                batchNumber, batches.Count, batch.Count,
                string.Join(", ", batch.Select(n => n.Name)));

            // Execute all nodes in this batch in parallel (with throttling)
            var batchTasks = batch.Select(async node =>
            {
                // Acquire throttle slot
                await throttle.WaitAsync(context.CancellationToken);
                NodeOutput output;
                int nodeSequence;
                DateTimeOffset nodeStartedAt;
                try
                {
                    // FR-04 (task 013, #3658): a node queued behind the throttle reads the starter's stop once it holds a slot, so a
                    // batch wider than the throttle starts no further node after a cancel (null = not started; no node row).
                    if (await StarterCancelledAsync(context).ConfigureAwait(false))
                    {
                        return (NodeOutput?)null;
                    }

                    context.CurrentNodeId = node.Id;
                    nodeSequence = context.NextNodeSequence();
                    nodeStartedAt = DateTimeOffset.UtcNow;
                    output = await ExecuteNodeWithRetryAsync(context, node, graph, writer, cancellationToken);
                }
                finally
                {
                    throttle.Release();
                }

                // FR-13 (task 005): one durable row per node the run reached. Never throws.
                await PersistNodeRunAsync(context, node, output, nodeSequence, nodeStartedAt, DateTimeOffset.UtcNow);
                return (NodeOutput?)output;
            });

            // Wait for all nodes in batch to complete
            var results = await Task.WhenAll(batchTasks);

            // Check for failures in this batch (a node the starter's stop kept from starting is not a failure). When several
            // nodes failed, the run carries a real failure before a user's lack of read access (#4179): a scheduler counts a
            // no-read-access run as skipped, so that code must never hide another node's fault.
            var failedNode = batch.Zip(results, (node, result) => new { node, result })
                .Where(x => x.result is not null)
                .Select(x => new { x.node, result = x.result! })
                .Where(x => !x.result.Success)
                .OrderBy(x => x.result.ErrorCode == NodeErrorCodes.QueryNoReadAccess ? 1 : 0)
                .FirstOrDefault();

            if (failedNode != null)
            {
                // TRACKED: GitHub #233 - Check sprk_continueonerror field per node
                _logger.LogWarning(
                    "Node {NodeName} in batch {BatchNumber} failed - stopping playbook execution",
                    failedNode.node.Name, batchNumber);

                var failureDetail = $"Node '{failedNode.node.Name}' failed: {ProblemDetailsHelper.Redact(failedNode.result.ErrorMessage)}";
                context.MarkFailed(failureDetail, PlaybookFailureCategories.NodeFailedCode(failedNode.result.ErrorCode));

                await writer.WriteAsync(PlaybookStreamEvent.RunFailed(
                    context.RunId,
                    context.PlaybookId,
                    failureDetail,
                    context.GetMetrics(totalNodes),
                    failureCode: context.FailureCode), cancellationToken);

                return;
            }

            // FR-04: the stop kept a queued node of this batch from starting; no later batch starts either.
            if (results.Any(r => r is null))
            {
                stoppedByStarter = true;
                break;
            }
        }

        // Check final state. FR-04: a cancel that arrived during the last batch drops that batch's result (no Completed, so the
        // run's output is not delivered or saved).
        if (stoppedByStarter
            || context.CancellationToken.IsCancellationRequested
            || await StarterCancelledAsync(context).ConfigureAwait(false))
        {
            context.MarkCancelled();
            await writer.WriteAsync(PlaybookStreamEvent.RunCancelled(
                context.RunId, context.PlaybookId), cancellationToken);
        }
        else
        {
            context.MarkCompleted();
            await writer.WriteAsync(PlaybookStreamEvent.RunCompleted(
                context.RunId,
                context.PlaybookId,
                context.GetMetrics(totalNodes)), cancellationToken);
        }
    }

    private const string RemovedStepMessage =
        "This playbook contains the Send Email step, which is no longer available. Remove the step to run the playbook.";

    /// <summary>A step type that was removed from the product and whose number stays reserved.</summary>
    private static bool IsRemovedStep(PlaybookNodeDto node) => node.SprkExecutortype == ExecutorType.SendEmail;

    private const string DocumentUnreadableMessage = "The document's text could not be read, so the playbook did not run.";

    /// <summary>
    /// #5051: loads the run's one document (row and text) into <see cref="PlaybookRunContext.Document"/> through the Analysis path's own
    /// loader. Returns <c>null</c> when loaded, else the run's failure code (<see cref="PlaybookFailureCategories"/>).
    /// </summary>
    private async Task<string?> LoadDocumentAsync(PlaybookRunContext context)
    {
        // The run authorization refused several documents already (PlaybookRunAuthorization.SingleDocumentRequired).
        if (context.DocumentIds.Distinct().ToArray() is not [var documentId])
        {
            return PlaybookFailureCategories.DocumentUnreadableCode;
        }

        // From the run's own request services, as the engine's other per-run services are (no constructor dependency).
        var loader = context.HttpContext!.RequestServices.GetRequiredService<AnalysisDocumentLoader>();
        var document = await loader.GetDocumentAsync(documentId.ToString(), context.CancellationToken).ConfigureAwait(false);
        if (document is null)
        {
            _logger.LogWarning("Playbook run {RunId}: document {DocumentId} was not found", context.RunId, documentId);
            return PlaybookFailureCategories.DocumentUnreadableCode;
        }

        var read = await loader.ReadDocumentTextAsync(document, context.CancellationToken).ConfigureAwait(false);

        // The loader reports a cancelled read as unreadable; a cancelled run is not a failed one.
        context.CancellationToken.ThrowIfCancellationRequested();
        if (!read.IsDocumentText || string.IsNullOrWhiteSpace(read.Text))
        {
            _logger.LogWarning("Playbook run {RunId}: document {DocumentId} has no readable text (read fault: {IsFault})", context.RunId, documentId, read.IsFault);
            return read.IsFault ? PlaybookFailureCategories.DocumentReadFailedCode : PlaybookFailureCategories.DocumentUnreadableCode;
        }

        context.Document = new DocumentContext
        {
            DocumentId = documentId,
            Name = document.Name ?? "Unknown",
            FileName = document.FileName,
            ExtractedText = read.Text,
            Metadata = new Dictionary<string, object?>
            {
                ["GraphDriveId"] = document.GraphDriveId,
                ["GraphItemId"] = document.GraphItemId,
            },
        };
        return null;
    }

    /// <summary>
    /// Executes a node with retry logic for rate limit (429) responses.
    /// Implements exponential backoff per ADR-016.
    /// </summary>
    private async Task<NodeOutput> ExecuteNodeWithRetryAsync(
        PlaybookRunContext context,
        PlaybookNodeDto node,
        ExecutionGraph graph,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        var retryCount = 0;

        while (true)
        {
            try
            {
                // #4179: a node's 429 reaches this retry only while a retry is left; the last attempt's 429 is a failed node
                // (RATE_LIMIT_EXCEEDED), never an exception out of the batch. The retry runs the whole node again, so an
                // executor that rethrows a 429 must not have performed a side effect yet (INodeExecutor remarks).
                return await ExecuteNodeAsync(
                    context, node, graph, writer, cancellationToken, rethrowRateLimit: retryCount < MaxRateLimitRetries);
            }
            catch (HttpRequestException ex) when (IsRateLimitError(ex) && retryCount < MaxRateLimitRetries)
            {
                retryCount++;
                var delay = CalculateBackoffDelay(retryCount, ex);

                _logger.LogWarning(
                    "Node {NodeName} hit rate limit (attempt {RetryCount}/{MaxRetries}), retrying after {Delay}ms",
                    node.Name, retryCount, MaxRateLimitRetries, delay.TotalMilliseconds);

                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Checks if an exception is a rate limit (429) error.
    /// </summary>
    private static bool IsRateLimitError(HttpRequestException ex)
    {
        return ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
    }

    /// <summary>
    /// Calculates exponential backoff delay with jitter.
    /// Respects Retry-After header if present in the exception.
    /// </summary>
    private static TimeSpan CalculateBackoffDelay(int retryCount, HttpRequestException ex)
    {
        // Check for Retry-After header in exception data
        if (ex.Data.Contains("Retry-After") && ex.Data["Retry-After"] is int retryAfterSeconds)
        {
            return TimeSpan.FromSeconds(retryAfterSeconds);
        }

        // Exponential backoff: 2^retryCount * baseDelay (2s, 4s, 8s)
        var exponentialDelay = TimeSpan.FromSeconds(Math.Pow(2, retryCount) * BaseRetryDelay.TotalSeconds);

        // Add jitter (0-25% of delay) to prevent thundering herd
        var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(0, (int)(exponentialDelay.TotalMilliseconds * 0.25)));

        return exponentialDelay + jitter;
    }

    /// <summary>
    /// Wave C1 task 020 — Gap #2 helper per design-a5 §7.2. Extracts the <c>selectedBranch</c>
    /// from a branching gate's <see cref="NodeOutput"/> structured data. Returns the downstream
    /// node name on the selected branch, or null when the upstream is not a branching gate
    /// (no <c>selectedBranch</c> property in its structured data).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Branching gates today:
    /// <see cref="Sprk.Bff.Api.Services.Ai.Nodes.EvidenceSufficiencyResult.SelectedBranch"/> and
    /// <see cref="Sprk.Bff.Api.Services.Ai.Nodes.ConditionResult.SelectedBranch"/>. Both expose
    /// the property under the JSON name <c>"selectedBranch"</c> via default record serialization.
    /// </para>
    /// <para>
    /// Reads from <see cref="NodeOutput.StructuredData"/> via case-insensitive property lookup
    /// (the JSON serializer uses PascalCase or camelCase depending on options; we accept both).
    /// </para>
    /// </remarks>
    private static string? TryExtractSelectedBranch(NodeOutput depOutput)
    {
        if (depOutput.StructuredData is null) return null;
        var data = depOutput.StructuredData.Value;
        if (data.ValueKind != System.Text.Json.JsonValueKind.Object) return null;

        // Try common casings: "selectedBranch" (camelCase JSON output) and "SelectedBranch" (record name).
        if (data.TryGetProperty("selectedBranch", out var camelCase) &&
            camelCase.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            return camelCase.GetString();
        }
        if (data.TryGetProperty("SelectedBranch", out var pascalCase) &&
            pascalCase.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            return pascalCase.GetString();
        }

        return null;
    }

    /// <summary>
    /// Extracts the __actionType value from a node's ConfigJson.
    /// Returns null if ConfigJson is missing or doesn't contain the field.
    /// </summary>
    /// <remarks>
    /// R7 task 025 (2026-06-28, FR-08): PRESERVED — sole remaining caller is
    /// <see cref="CollectDownstreamNodeInfo"/> for <c>$choices</c> option-set
    /// resolution on downstream UpdateRecord nodes. This is NOT structural
    /// dispatch fallback (which was deleted) — it's payload introspection
    /// for cross-node option-set hydration. Spec FR-08 scope is the dispatch
    /// ladder; this helper survives that scope per task 024 caller audit.
    /// </remarks>
    private static ExecutorType? ExtractActionTypeFromConfig(string? configJson)
    {
        if (string.IsNullOrEmpty(configJson))
            return null;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(configJson);
            if (doc.RootElement.TryGetProperty("__actionType", out var actionTypeProp) &&
                actionTypeProp.TryGetInt32(out var actionTypeInt))
            {
                return (ExecutorType)actionTypeInt;
            }
        }
        catch
        {
            // Invalid JSON — fall through to null
        }

        return null;
    }

    /// <summary>
    /// Executes a single node and writes events to the channel.
    /// Returns the node output (success or failure).
    /// </summary>
    private async Task<NodeOutput> ExecuteNodeAsync(
        PlaybookRunContext runContext,
        PlaybookNodeDto node,
        ExecutionGraph graph,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken,
        bool rethrowRateLimit = false)
    {
        _logger.LogDebug("Executing node {NodeId}: {NodeName}", node.Id, node.Name);

        // Write start event
        await writer.WriteAsync(PlaybookStreamEvent.NodeStarted(
            runContext.RunId, runContext.PlaybookId, node.Id, node.Name), cancellationToken);

        // R6 Pillar 6c (FR-37 / task 063) — context.playbook_node_executing emission.
        // ADR-015 audit: playbookId / nodeId are deterministic GUIDs; nodeType is enum-like.
        // NFR-08 BINDING: this emission is AT THE WRAPPER LEVEL — the 11 production node
        // executors are NOT touched. Per-node wrapper timer started here for the matching
        // completed event below.
        var nodeStopwatch = System.Diagnostics.Stopwatch.StartNew();
        _contextEventEmitter?.PlaybookNodeExecuting(
            playbookId: runContext.PlaybookId,
            nodeId: node.Id,
            nodeType: node.NodeType.ToString(),
            sessionId: null,
            tenantId: null);

        // R6 Pillar 6c — local helper for context.playbook_node_completed emission.
        // Called below at each return site (the inner try-catch has multiple return paths;
        // a finally block on a freshly-opened try would force restructuring the entire
        // existing try/catch — calling this helper inline keeps the change surgical).
        // ADR-015 audit: decision is enum-like; durationMs is numeric; no payload.
        void EmitNodeCompleted(string decision)
        {
            nodeStopwatch.Stop();
            _contextEventEmitter?.PlaybookNodeCompleted(
                playbookId: runContext.PlaybookId,
                nodeId: node.Id,
                decision: decision,
                durationMs: nodeStopwatch.ElapsedMilliseconds,
                sessionId: null,
                tenantId: null);
        }

        try
        {
            // Wave C1 task 020 — Gap #2 patch: branch-aware dependency resolution per design-a5 §7.2.
            // When an upstream EvidenceSufficiencyNode (or ConditionNode) emits a selectedBranch,
            // downstream nodes NOT on the selected branch are skipped — even if all their upstream
            // dependencies succeeded. Without this patch, a "gated-off" node (e.g., layer2Extract
            // in universal-ingest@v1 when checkLayer2Gate=insufficient) would execute because
            // the existing AND-only dependency check treats EvidenceSufficiencyNode's "success-with-
            // insufficient-verdict" as a successful upstream.
            //
            // Semantics: an upstream's selectedBranch is the NAME of the downstream node on the
            // selected branch (see EvidenceSufficiencyNode line 158-160:
            //   selectedBranch = sufficient ? config.SufficientBranch : config.InsufficientBranch
            //   where SufficientBranch / InsufficientBranch hold downstream node names).
            // We skip the current node when ALL of:
            //   1) The upstream returned a selectedBranch (i.e., upstream is a branching gate);
            //   2) The current node's name != selectedBranch.
            // If a node has MULTIPLE upstreams and at least ONE branching gate selected it, run it
            // (handles emitObservations which has groundingVerify [sufficient path] + checkLayer2Gate
            // [insufficient path] as upstreams). Implementation: track whether at least one branching
            // upstream selected this node; only skip if every branching upstream rejected it.
            //
            // Backward compatibility: nodes whose upstreams have no selectedBranch (most existing
            // playbooks) behave unchanged — branchingDepCount stays 0 and the skip branch is bypassed.
            int branchingDepCount = 0;
            int branchingDepsSelectingThisNode = 0;
            foreach (var depId in node.DependsOn)
            {
                var depNode = graph.GetNode(depId);
                if (depNode == null) continue;

                var depOutput = runContext.GetOutput(depNode.OutputVariable);
                if (depOutput == null || !depOutput.Success) continue;  // existing failure path handles below

                var selectedBranch = TryExtractSelectedBranch(depOutput);
                if (selectedBranch is null) continue;

                branchingDepCount++;
                if (string.Equals(selectedBranch, node.Name, StringComparison.OrdinalIgnoreCase))
                    branchingDepsSelectingThisNode++;
            }

            if (branchingDepCount > 0 && branchingDepsSelectingThisNode == 0)
            {
                var skipReason = $"Branch not selected: {branchingDepCount} upstream branching gate(s) routed to a different branch";
                runContext.RecordNodeSkipped();

                _logger.LogDebug(
                    "Skipping node {NodeName}: {Reason}",
                    node.Name, skipReason);

                await writer.WriteAsync(PlaybookStreamEvent.NodeSkipped(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, skipReason), cancellationToken);

                EmitNodeCompleted("skipped"); // R6 Pillar 6c (FR-37 / task 063)

                // Return a skip output (treated as success for flow control — matches existing
                // dependency-failure-skip semantics; downstream nodes see this as "Ok(null)").
                return NodeOutput.Ok(node.Id, node.OutputVariable, null, skipReason);
            }

            // Check if dependencies failed
            foreach (var depId in node.DependsOn)
            {
                var depNode = graph.GetNode(depId);
                if (depNode != null)
                {
                    var depOutput = runContext.GetOutput(depNode.OutputVariable);
                    if (depOutput != null && !depOutput.Success)
                    {
                        var skipReason = $"Dependency '{depNode.Name}' failed";
                        runContext.RecordNodeSkipped();

                        _logger.LogDebug(
                            "Skipping node {NodeName}: {Reason}",
                            node.Name, skipReason);

                        await writer.WriteAsync(PlaybookStreamEvent.NodeSkipped(
                            runContext.RunId, runContext.PlaybookId, node.Id, node.Name, skipReason), cancellationToken);

                        EmitNodeCompleted("skipped"); // R6 Pillar 6c (FR-37 / task 063)

                        // Return a skip output (treated as success for flow control)
                        return NodeOutput.Ok(node.Id, node.OutputVariable, null, skipReason);
                    }
                }
            }

            // R7 Wave 2 task 024 (FR-07) — SINGLE-HOP DISPATCH.
            // Dispatch reads `node.SprkExecutortype` (sprk_executortype Choice column) DIRECTLY.
            // The legacy 3-layer chain (`node.actionid` → `Action.actiontypeid` → `lookup_row.executoractiontype`)
            // and structural fallback ladder have been removed. Per FR-19, all
            // production nodes are backfilled (Wave 5 task 054); a null sprk_executortype
            // indicates an unmigrated row and MUST throw rather than silently fall back —
            // silent fallback would defeat the refactor.
            //
            // Action FK is still required for prompt-driven executors (AiAnalysis, AiCompletion,
            // AiEmbedding) via per-executor `Validate()`; it carries the SystemPrompt + OutputSchema.
            // The orchestrator resolves it as payload, not as dispatch source.
            //
            // R7 task 025 (FR-08, 2026-06-28): structural fallback ladder helpers
            // (IsDeployedStartNode / IsDeployedLoadKnowledgeNode / IsDeployedReturnResponseNode)
            // DELETED. ExtractActionTypeFromConfig PRESERVED — sole remaining caller is
            // CollectDownstreamNodeInfo for $choices option-set hydration (payload introspection,
            // not dispatch).
            //
            // R7 task 026 (FR-09, 2026-06-28): Action.ExecutorType override branch
            // ("Action ActionType is canonical regardless of NodeType" — Insights Engine
            // r2 Wave B legacy) was inline-deleted by task 024 when ExecuteNodeAsync moved
            // to single-hop dispatch. No standalone code block remains to delete; closure
            // confirmed.

            ExecutorType actionType;
            if (node.SprkExecutortype.HasValue)
            {
                actionType = node.SprkExecutortype.Value;
            }
            else
            {
                var errorMsg = $"Node '{node.Name}' (id={node.Id}) has null sprk_executortype — backfill required per FR-19. Single-hop dispatch (FR-07) does not fall back to Action lookup.";
                var errorOutput = NodeOutput.Error(node.Id, node.OutputVariable, errorMsg, NodeErrorCodes.InvalidConfiguration);
                runContext.StoreNodeOutput(errorOutput);

                await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, errorMsg), cancellationToken);

                EmitNodeCompleted("failed"); // R6 Pillar 6c (FR-37 / task 063)

                return errorOutput;
            }

            // ISS-018 (#1452): `item` is reserved for the executor-scoped root CreateNotification binds per item. A node
            // whose output were named `item` would put `item` into every later Layer 1 context, so Layer 1 would render
            // CreateNotification's per-item templates early again (blank titles, null regardingId). Refuse the name.
            if (IsReservedOutputVariable(node.OutputVariable))
            {
                var errorMsg = $"Node '{node.Name}' (id={node.Id}) uses the reserved outputVariable '{node.OutputVariable}' (the per-item root of CreateNotification); rename it.";
                var errorOutput = NodeOutput.Error(node.Id, node.OutputVariable, errorMsg, NodeErrorCodes.InvalidConfiguration);
                runContext.StoreNodeOutput(errorOutput);

                await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, errorMsg), cancellationToken);

                EmitNodeCompleted("failed");

                return errorOutput;
            }

            // Resolve scopes (skills, knowledge, tools) for AI nodes only.
            // Structural nodes (Control / Output / Workflow) have no resolved scopes.
            // Use NodeType as the coarse category indicator until Wave 8 collapses it into ExecutorType.
            ResolvedScopes scopes = node.NodeType == NodeType.AIAnalysis
                ? await _scopeResolver.ResolveNodeScopesAsync(node.Id, runContext.CancellationToken)
                : new ResolvedScopes([], [], []);

            // Resolve Action payload (SystemPrompt + OutputSchema) when Action FK is set.
            // Prompt-driven executors validate the Action presence in their own Validate().
            AnalysisAction action;
            if (node.ActionId != Guid.Empty)
            {
                var resolved = await _scopeResolver.GetActionAsync(
                    node.ActionId, runContext.CancellationToken);

                if (resolved == null)
                {
                    var errorMsg = $"Action {node.ActionId} not found for node '{node.Name}'";
                    var errorOutput = NodeOutput.Error(node.Id, node.OutputVariable, errorMsg, NodeErrorCodes.InvalidConfiguration);
                    runContext.StoreNodeOutput(errorOutput);

                    await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                        runContext.RunId, runContext.PlaybookId, node.Id, node.Name, errorMsg), cancellationToken);

                    EmitNodeCompleted("failed"); // R6 Pillar 6c (FR-37 / task 063)

                    return errorOutput;
                }

                action = resolved;
            }
            else
            {
                // Structural nodes (Start, Condition, ReturnResponse, DeliverOutput, etc.) without
                // an Action FK get a synthetic AnalysisAction shell so the existing NodeExecutionContext
                // contract (Action non-null) is preserved. Per-executor Validate() enforces FR-13
                // invariants (e.g., StartNodeExecutor.Validate does NOT require an Action; AiCompletionNodeExecutor.Validate
                // DOES require one). The ExecutorType field carries the dispatch type for diagnostic display only —
                // dispatch itself comes from `node.SprkExecutortype` above.
                action = new AnalysisAction
                {
                    Id = Guid.Empty,
                    Name = node.Name,
                    ExecutorType = actionType
                };

                _logger.LogDebug(
                    "Structural node '{NodeName}' (NodeType={NodeType}, ExecutorType={ExecutorType}) — no Action FK, no scopes",
                    node.Name, node.NodeType, actionType);
            }

            // Get executor for action type
            var executor = _executorRegistry.GetExecutor(actionType);
            if (executor == null)
            {
                var errorMsg = $"No executor registered for action type '{actionType}'";
                var errorOutput = NodeOutput.Error(node.Id, node.OutputVariable, errorMsg, NodeErrorCodes.InternalError);
                runContext.StoreNodeOutput(errorOutput);

                await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, errorMsg), cancellationToken);

                EmitNodeCompleted("failed"); // R6 Pillar 6c (FR-37 / task 063)

                return errorOutput;
            }

            // Collect downstream node info for $choices resolution in JPS prompts.
            // For AI analysis nodes, look at dependent nodes (nodes that consume this node's output)
            // and collect UpdateRecord-type nodes with their ConfigJson (which contains fieldMappings).
            var downstreamNodes = CollectDownstreamNodeInfo(node, graph);

            // Insights Engine r2 Wave D4 (task 033) — per-(area, type) routing for universal-ingest@v1.
            // Layer 1 (layer1Classify): if parameters.practiceAreaHint is set AND a per-area action row
            // INS-L1C-<AREA>@v1 exists, swap the resolved action for the per-area variant. Fall back to
            // the generic action row otherwise — preserves the "every matter classifies" invariant per
            // design-a3 §2.5.
            //
            // Layer 2 (layer2Extract): consult the sprk_practicearea_documenttype matrix for
            // (practiceAreaHint, layer1.documentTypeCode). Outcomes:
            //   - per-pair action: swap action, run executor against per-pair prompt
            //   - NULL sprk_layer2actioncode (gate-fail by design, e.g., CTRNS × NDA): skip the node,
            //     emit Layer-1-only Observation (handled by setting branchSkipped flag below)
            //   - no matrix row (unmapped pair): fall back to generic INS-L2X@v1
            //   - missing inputs: PassThrough (no change)
            //
            // Routing decisions are cached in-process (15-min sliding TTL) per InsightsActionRouter.
            // The routing happens BEFORE template substitution so the substituted prompt + parameters
            // reach the executor as a single coherent payload.
            (action, var insightsL2GateFail) = await ApplyInsightsRoutingAsync(
                node, action, runContext, cancellationToken).ConfigureAwait(false);

            if (insightsL2GateFail)
            {
                // Structured Layer 2 gate-fail per design-a3 §2.5 step 4 (CTRNS × NDA pattern).
                // Surface as a successful skip so emitObservations downstream still runs with
                // Layer-1-only output. Mirrors the dependency-failure-skip semantics already
                // used by the branch-aware skip path.
                var skipReason = "Insights Layer 2 routing: matrix row carries NULL sprk_layer2actioncode (intentional per-pair gate-fail)";
                _logger.LogInformation(
                    "Insights Layer 2 gate-fail for node '{NodeName}' (runId={RunId}, playbookId={PlaybookId}) — {SkipReason}. Universal-ingest will emit Layer-1-only Observation downstream.",
                    node.Name, runContext.RunId, runContext.PlaybookId, skipReason);

                var skipOutput = NodeOutput.Ok(node.Id, node.OutputVariable, null, skipReason);
                runContext.RecordNodeSkipped();
                runContext.StoreNodeOutput(skipOutput);

                await writer.WriteAsync(PlaybookStreamEvent.NodeSkipped(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, skipReason), cancellationToken);

                EmitNodeCompleted("skipped"); // R6 Pillar 6c (FR-37 / task 063) — Insights L2 gate-fail

                return skipOutput;
            }

            // Apply {{paramName}} template substitution to ConfigJson before the executor
            // runs. Variables come from runContext.Parameters (populated by the caller +
            // enriched by InsightsOrchestrator with matterId/projectId/invoiceId derived from
            // Subject). Per Insights Engine r2 Wave B (2026-06-02 smoke trace): without this
            // substitution, playbook nodes like resolveLiveFacts received the literal
            // "matter:{{matterId}}" and failed at LiveFactResolver. Centralizing the fix here
            // applies it to every node executor uniformly (LiveFact / IndexRetrieve /
            // ReturnInsightArtifact all use {{matterId}} in synthesis playbooks).

            // R7 Wave 11 task 114: fan-out iteration detection BEFORE Layer 1 template
            // resolution. If the node's RAW configJson declares iteration.iterateOver +
            // iteration.itemAlias, run the executor N times (one per element of iterateOver)
            // with a per-iteration overlay context. Outputs collected into an ordered
            // array; aggregated into a single composite NodeOutput. Per ADR-037 +
            // SPAARKE-PLAYBOOK-LLM-OUTPUT-PATTERN.md. Sequential v1 (parallelism deferred).
            // Detection-on-RAW-configJson is intentional: the iteration metadata is itself
            // templated (`iterateOver: "{{channelRegistry.channels}}"`), so we must read it
            // before Layer 1 rewrites it into a resolved string.
            if (TryExtractIterationConfig(node.ConfigJson, out var iterateOverExpr, out var itemAlias))
            {
                var compositeOutput = await ExecuteFanOutIterationAsync(
                    runContext, node, action, scopes, actionType, executor, downstreamNodes,
                    iterateOverExpr!, itemAlias!, writer, cancellationToken).ConfigureAwait(false);

                runContext.StoreNodeOutput(compositeOutput);

                if (compositeOutput.Success)
                {
                    _logger.LogInformation(
                        "Fan-out node {NodeName} completed: {Iterations} iterations, total duration: {Duration}ms",
                        node.Name, compositeOutput.ToolResults.Count, compositeOutput.Metrics.DurationMs);
                    await writer.WriteAsync(PlaybookStreamEvent.NodeCompleted(
                        runContext.RunId, runContext.PlaybookId, node.Id, node.Name, compositeOutput), cancellationToken);
                }
                else
                {
                    await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                        runContext.RunId, runContext.PlaybookId, node.Id, node.Name,
                        ProblemDetailsHelper.Redact(compositeOutput.ErrorMessage) ?? "Iteration failed"), cancellationToken);
                }

                EmitNodeCompleted(compositeOutput.Success ? "completed" : "failed");
                await ScanForUnrenderedTemplatesAsync(runContext, node, compositeOutput, writer, cancellationToken).ConfigureAwait(false);
                return compositeOutput;
            }

            var substitutedNode = ApplyConfigJsonTemplates(node, runContext, actionType);

            // Create node execution context with streaming callback for per-token SSE events
            var nodeContext = runContext.CreateNodeContext(substitutedNode, action, scopes, actionType) with
            {
                DownstreamNodes = downstreamNodes,
                OnTokenReceived = async text =>
                {
                    await writer.WriteAsync(PlaybookStreamEvent.NodeProgress(
                        runContext.RunId, runContext.PlaybookId, node.Id, text), cancellationToken);
                }
            };

            // Validate before execution
            var validation = executor.Validate(nodeContext);
            if (!validation.IsValid)
            {
                var errors = string.Join("; ", validation.Errors);
                var errorOutput = NodeOutput.Error(node.Id, node.OutputVariable, $"Validation failed: {errors}", NodeErrorCodes.ValidationFailed);
                runContext.StoreNodeOutput(errorOutput);

                await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, $"Validation failed: {errors}"), cancellationToken);

                EmitNodeCompleted("failed"); // R6 Pillar 6c (FR-37 / task 063)

                return errorOutput;
            }

            // Execute the node
            _logger.LogDebug("Calling executor for node {NodeName}", node.Name);
            var output = await executor.ExecuteAsync(nodeContext, runContext.CancellationToken);

            // Store output for downstream nodes
            runContext.StoreNodeOutput(output);

            // Write completion event
            if (output.Success)
            {
                _logger.LogInformation(
                    "Node {NodeName} completed successfully - Duration: {Duration}ms, Tokens: {TokensIn}/{TokensOut}",
                    node.Name,
                    output.Metrics.DurationMs,
                    output.Metrics.TokensIn,
                    output.Metrics.TokensOut);

                await writer.WriteAsync(PlaybookStreamEvent.NodeCompleted(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name, output), cancellationToken);

                // FR-53 / chat-routing-redesign-r1 task 114a — per-section SSE streaming.
                // When the completed node is a DeliverComposite node, re-iterate the composed
                // section list and emit `section_started` → `section_data` → `section_completed`
                // for each section, keyed by section name (NOT schema position). The emission
                // is APPENDED to (not REPLACING) the standard `NodeCompleted` event — so all
                // existing consumers see unchanged behavior.
                //
                // Backward-compat invariant: emits ONLY for actionType == DeliverComposite.
                // Existing NodeType.Output → DeliverOutput path emits ZERO section events. (The legacy
                // `FieldDelta` stream it once fed was deleted: the engine path on 2026-07-07, the
                // parser on 2026-10-12.)
                if (actionType == ExecutorType.DeliverComposite)
                {
                    await EmitDeliverCompositeSectionEventsAsync(
                        runContext, node, output, writer, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                _logger.LogWarning(
                    "Node {NodeName} failed: {Error}",
                    node.Name, output.ErrorMessage);

                await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                    runContext.RunId, runContext.PlaybookId, node.Id, node.Name,
                    ProblemDetailsHelper.Redact(output.ErrorMessage) ?? "Unknown error"), cancellationToken);
            }

            // R3 FR-3H1.4 / AC-H1.2 — scan NodeOutput for literal `{{` substrings
            // (unrendered Handlebars templates). Non-fatal: logs warning + emits a
            // PlaybookStreamEvent of type UnrenderedTemplateDetected so the UI / SSE
            // consumers surface the leak. Output already stored + emitted above; this
            // is observation only and does NOT mutate or block the stream.
            await ScanForUnrenderedTemplatesAsync(runContext, node, output, writer, cancellationToken)
                .ConfigureAwait(false);

            // R6 Pillar 6c (FR-37 / task 063) — wrapper-level completion emission.
            // NFR-08 BINDING: this is at the WRAPPER, not inside the executor.
            EmitNodeCompleted(output.Success ? "success" : "failed");

            return output;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Node {NodeName} was cancelled", node.Name);
            EmitNodeCompleted("cancelled"); // R6 Pillar 6c (FR-37 / task 063)
            throw;
        }
        catch (HttpRequestException ex) when (rethrowRateLimit && IsRateLimitError(ex))
        {
            // #4179: throttled (429). Left to ExecuteNodeWithRetryAsync, which runs the node again from the same run context
            // (so as the same user) after its back-off. Before this, every node exception was caught here and the retry never ran.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Node {NodeName} threw exception", node.Name);

            // The node's error text is stored (run detail) and streamed (NodeFailed): the exception type and a redacted
            // message, never a secret value.
            var nodeError = ProblemDetailsHelper.Explain("The node threw an unexpected error.", ex);

            // #4179: a 429 that outlasted the rate-limit retries is throttling (transient), not an internal fault.
            var errorOutput = NodeOutput.Error(
                node.Id,
                node.OutputVariable,
                nodeError,
                ex is HttpRequestException throttled && IsRateLimitError(throttled)
                    ? ToolErrorCodes.RateLimitExceeded
                    : NodeErrorCodes.InternalError);

            runContext.StoreNodeOutput(errorOutput);

            await writer.WriteAsync(PlaybookStreamEvent.NodeFailed(
                runContext.RunId, runContext.PlaybookId, node.Id, node.Name, nodeError), cancellationToken);

            EmitNodeCompleted("failed"); // R6 Pillar 6c (FR-37 / task 063) — exception path

            return errorOutput;
        }
    }

    /// <summary>
    /// Collects downstream node info for <c>$choices</c> resolution.
    /// Examines nodes that depend on the given node and returns info for
    /// UpdateRecord-type nodes that may contain fieldMappings with option sets.
    /// </summary>
    /// <param name="node">The current node being executed.</param>
    /// <param name="graph">The execution graph containing all nodes and edges.</param>
    /// <returns>
    /// List of downstream node info, or null if no relevant downstream nodes exist.
    /// </returns>
    private static IReadOnlyList<DownstreamNodeInfo>? CollectDownstreamNodeInfo(
        PlaybookNodeDto node,
        ExecutionGraph graph)
    {
        var dependentIds = graph.GetDependents(node.Id);
        if (dependentIds.Count == 0)
            return null;

        List<DownstreamNodeInfo>? result = null;

        foreach (var dependentId in dependentIds)
        {
            var dependentNode = graph.GetNode(dependentId);
            if (dependentNode is null)
                continue;

            // Only collect nodes that are likely UpdateRecord type.
            // Check ConfigJson for __actionType == UpdateRecord (22).
            var dependentActionType = ExtractActionTypeFromConfig(dependentNode.ConfigJson);
            if (dependentActionType != Nodes.ExecutorType.UpdateRecord)
                continue;

            // Only include if ConfigJson exists (it should contain fieldMappings)
            if (string.IsNullOrWhiteSpace(dependentNode.ConfigJson))
                continue;

            result ??= new List<DownstreamNodeInfo>();
            result.Add(new DownstreamNodeInfo(
                dependentNode.OutputVariable,
                dependentNode.ConfigJson));
        }

        return result;
    }

    /// <summary>
    /// R3 FR-3H1.4 / AC-H1.2 — scans a completed node's <see cref="NodeOutput"/>
    /// for literal <c>{{</c> substrings, indicating a Handlebars template that
    /// leaked into the output unrendered. When detected, logs a structured warning
    /// AND emits a <see cref="PlaybookEventType.UnrenderedTemplateDetected"/> stream
    /// event with sample text + correlation IDs. Non-fatal — does NOT throw;
    /// downstream nodes still see the output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Scanned string fields (in order):
    /// <see cref="NodeOutput.TextContent"/>, <see cref="NodeOutput.ErrorMessage"/>,
    /// every entry in <see cref="NodeOutput.Warnings"/>, and the serialized
    /// <see cref="NodeOutput.StructuredData"/>.
    /// </para>
    /// <para>
    /// One warning + one stream event per node — the warning identifies every
    /// field that contained <c>{{</c>; the stream event sample is taken from the
    /// first such field, capped at 200 chars. Sample text is logged so operators
    /// can identify which template token leaked.
    /// </para>
    /// <para>
    /// CorrelationId: <see cref="PlaybookRunContext.RunId"/> per NFR-08 (matches
    /// the run-scoped trace identifier surfaced on every PlaybookStreamEvent).
    /// HttpContext.TraceIdentifier is also logged when present.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Emits per-section SSE stream events for a completed
    /// <see cref="NodeType.DeliverComposite"/> node (FR-53 /
    /// chat-routing-redesign-r1 task 114a). For each
    /// <see cref="CompositeSectionResult"/> in the composite payload (in completion
    /// order), emits three events: <c>section_started</c> → <c>section_data</c> →
    /// <c>section_completed</c>, all keyed by the section's name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Approach A (orchestrator-emits)</b>: keeps the executor
    /// (<see cref="DeliverCompositeNodeExecutor"/>) pure (returns structured data) and
    /// localizes streaming concern to the orchestrator (ADR-013 separation of concerns).
    /// </para>
    /// <para>
    /// <b>Phase A emission</b>: composite sections today are non-streaming (the upstream
    /// executor produces consolidated content). One emission per section per lifecycle
    /// stage — total of 3*N events for an N-section composite payload. A future
    /// incremental-streaming phase (when individual composite-feeding nodes start
    /// emitting partial outputs) emits multiple <c>section_data</c> events per section,
    /// all sharing the same <c>SectionName</c>.
    /// </para>
    /// <para>
    /// <b>Empty-sections safety</b>: when the composite produces zero sections (per
    /// FR-52 "a partial composite is still a valid composite"), no <c>section_*</c>
    /// events are emitted — the <c>NodeCompleted</c> event already in the stream is
    /// sufficient. The frontend handles a composite payload with zero sections.
    /// </para>
    /// <para>
    /// <b>ADR-015 tier-1 telemetry</b>: logs <c>(sectionCount, sectionNames=[...],
    /// totalLatencyMs)</c> — section names are deterministic configuration identifiers
    /// (safe). Section <i>content</i> is NEVER logged — it flows on the SSE wire which
    /// is the canonical record.
    /// </para>
    /// <para>
    /// <b>Malformed-payload safety</b>: if <see cref="NodeOutput.StructuredData"/>
    /// cannot be deserialized to a <see cref="CompositeOutputPayload"/>, logs a warning
    /// and returns (no events emitted). Emission is best-effort; downstream consumers
    /// rely on the <c>NodeCompleted</c> event for canonical success signaling.
    /// </para>
    /// </remarks>
    private async Task EmitDeliverCompositeSectionEventsAsync(
        PlaybookRunContext runContext,
        PlaybookNodeDto node,
        NodeOutput output,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        // Deserialize the composite payload from NodeOutput.StructuredData.
        // The executor (DeliverCompositeNodeExecutor) places a CompositeOutputPayload here.
        CompositeOutputPayload? payload;
        try
        {
            payload = output.GetData<CompositeOutputPayload>();
        }
        catch (JsonException ex)
        {
            // Defensive: if a future change produces malformed StructuredData, surface a
            // warning + skip emission rather than aborting the run. The NodeCompleted
            // event is already on the stream — consumers can still proceed.
            _logger.LogWarning(ex,
                "DeliverComposite node {NodeId} ({NodeName}): failed to deserialize CompositeOutputPayload " +
                "from NodeOutput.StructuredData — skipping per-section SSE emission. RunId={RunId}",
                node.Id, node.Name, runContext.RunId);
            return;
        }

        if (payload is null || payload.Sections is null || payload.Sections.Count == 0)
        {
            // Empty composite per FR-52 is valid — no section events to emit. NodeCompleted
            // already signals overall success.
            _logger.LogDebug(
                "DeliverComposite node {NodeId} ({NodeName}): composite payload has zero sections — " +
                "no per-section SSE events to emit. RunId={RunId}",
                node.Id, node.Name, runContext.RunId);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var totalSections = payload.Sections.Count;
        var sectionNames = new List<string>(totalSections);

        for (var i = 0; i < totalSections; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var section = payload.Sections[i];
            sectionNames.Add(section.SectionName);

            // section_started — announce the section's start with position metadata.
            var startedData = new SectionStartedSseEventData(
                SectionName: section.SectionName,
                DisplayLabel: section.DisplayLabel,
                SectionIndex: i,
                TotalSections: totalSections);

            await writer.WriteAsync(PlaybookStreamEvent.SectionStarted(
                runContext.RunId, runContext.PlaybookId, node.Id, node.Name, startedData),
                cancellationToken).ConfigureAwait(false);

            // section_data — emit one consolidated content event for Phase A. Future
            // incremental phases emit multiple deltas per section, all sharing the same
            // SectionName.
            var dataData = new SectionDataSseEventData(
                SectionName: section.SectionName,
                TextDelta: section.TextContent,
                StructuredData: section.StructuredData);

            await writer.WriteAsync(PlaybookStreamEvent.SectionData(
                runContext.RunId, runContext.PlaybookId, node.Id, node.Name, dataData),
                cancellationToken).ConfigureAwait(false);

            // section_completed — finalize with idempotent re-emission of the section's
            // final state so frontends that drop the intermediate section_data event still
            // render correctly.
            var completedData = new SectionCompletedSseEventData(
                SectionName: section.SectionName,
                FinalText: section.TextContent,
                FinalStructuredData: section.StructuredData,
                SourceNodeId: section.SourceNodeId == Guid.Empty ? null : section.SourceNodeId);

            await writer.WriteAsync(PlaybookStreamEvent.SectionCompleted(
                runContext.RunId, runContext.PlaybookId, node.Id, node.Name, completedData),
                cancellationToken).ConfigureAwait(false);
        }

        stopwatch.Stop();

        // ADR-015 tier-1 telemetry: section names are deterministic configuration identifiers
        // (safe to log); section content is NOT duplicated into logs (SSE wire is canonical).
        _logger.LogInformation(
            "DeliverComposite node {NodeId} ({NodeName}) per-section SSE emission completed: " +
            "sectionCount={SectionCount}, sectionNames=[{SectionNames}], totalLatencyMs={LatencyMs}, " +
            "RunId={RunId}",
            node.Id, node.Name, totalSections, string.Join(",", sectionNames),
            stopwatch.ElapsedMilliseconds, runContext.RunId);
    }

    private async Task ScanForUnrenderedTemplatesAsync(
        PlaybookRunContext runContext,
        PlaybookNodeDto node,
        NodeOutput output,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        // Lazy: build a list of (fieldName, value) pairs we will scan.
        // Keep allocation minimal — most outputs have only TextContent populated.
        List<(string Field, string Value)>? offenders = null;

        void Check(string fieldName, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            if (value.IndexOf("{{", StringComparison.Ordinal) < 0)
                return;
            offenders ??= new List<(string, string)>(capacity: 2);
            offenders.Add((fieldName, value));
        }

        Check(nameof(NodeOutput.TextContent), output.TextContent);
        Check(nameof(NodeOutput.ErrorMessage), output.ErrorMessage);

        // Warnings list — index in the message so operators can locate the entry.
        if (output.Warnings.Count > 0)
        {
            for (var i = 0; i < output.Warnings.Count; i++)
            {
                Check($"{nameof(NodeOutput.Warnings)}[{i}]", output.Warnings[i]);
            }
        }

        // StructuredData — serialize once to scan; cheaper than walking JSON tokens
        // for the common path (no leaks) since the call is bounded by NodeOutput size
        // which is already capped by upstream contracts (CHAT-ATTACHMENT-POLICY etc.).
        if (output.StructuredData is JsonElement structured && structured.ValueKind != JsonValueKind.Undefined && structured.ValueKind != JsonValueKind.Null)
        {
            // GetRawText avoids re-serializing; quotes around JSON strings won't
            // produce false-positive "{{" because the literal is a 2-char sequence
            // (JSON cannot embed it as escape — `{` is not escapable inside strings).
            string raw;
            try
            {
                raw = structured.GetRawText();
            }
            catch (InvalidOperationException)
            {
                // Disposed JsonDocument or otherwise unreadable — skip silently.
                raw = string.Empty;
            }
            Check(nameof(NodeOutput.StructuredData), raw);
        }

        if (offenders is null)
            return;

        // Build sample from first offender, capped at 200 chars per task spec.
        var firstField = offenders[0].Field;
        var firstValue = offenders[0].Value;
        var sample = firstValue.Length <= 200 ? firstValue : firstValue[..200];
        var fieldList = string.Join(", ", offenders.Select(o => o.Field));

        var httpTraceId = runContext.HttpContext?.TraceIdentifier;

        _logger.LogWarning(
            "Unrendered template detected in node {NodeName} (NodeId={NodeId}, RunId={RunId}, CorrelationId={CorrelationId}, HttpTraceId={HttpTraceId}). " +
            "Field(s) containing '{{{{': {Fields}. Sample (first 200 chars of {SampleField}): {TemplateSample}",
            node.Name,
            node.Id,
            runContext.RunId,
            runContext.RunId,
            httpTraceId,
            fieldList,
            firstField,
            sample);

        await writer.WriteAsync(
            PlaybookStreamEvent.UnrenderedTemplateDetected(
                runContext.RunId,
                runContext.PlaybookId,
                node.Id,
                node.Name,
                sample),
            cancellationToken).ConfigureAwait(false);
    }

    #endregion

    #region Private Methods - JPS Validation

    /// <summary>
    /// Detects whether a system prompt is in JSON Prompt Schema (JPS) format.
    /// A prompt is JPS if it starts with '{' and contains "$schema".
    /// </summary>
    private static bool IsJpsPrompt(string? systemPrompt)
    {
        if (string.IsNullOrWhiteSpace(systemPrompt))
            return false;

        var trimmed = systemPrompt.TrimStart();
        return trimmed.StartsWith('{') && trimmed.Contains("\"$schema\"", StringComparison.Ordinal);
    }

    /// <summary>
    /// Validates JPS prompt schemas on AI analysis nodes before playbook execution.
    /// Checks schema parseability, required fields, structured output compatibility,
    /// and $choices downstream node resolution.
    /// </summary>
    /// <remarks>
    /// Per ADR-015: only logs field names and node IDs — never prompt content.
    /// Flat text prompts are skipped (no JPS validation applied).
    /// </remarks>
    private async Task ValidatePromptSchemasAsync(
        PlaybookNodeDto[] nodes,
        ExecutionGraph graph,
        List<string> errors,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        // Only validate AI analysis nodes that have an action
        var aiNodes = nodes.Where(n => n.IsActive && n.NodeType == NodeType.AIAnalysis && n.ActionId != Guid.Empty).ToList();
        if (aiNodes.Count == 0)
            return;

        foreach (var node in aiNodes)
        {
            // Load the action to get the system prompt
            var action = await _scopeResolver.GetActionAsync(node.ActionId, cancellationToken);
            if (action == null)
            {
                // Already handled by existing validation — skip here
                continue;
            }

            // Skip flat text prompts — JPS validation only applies to JPS schemas
            if (!IsJpsPrompt(action.SystemPrompt))
                continue;

            _logger.LogDebug(
                "Validating JPS schema for node {NodeId} ({NodeName})",
                node.Id, node.Name);

            // (a) Schema parseable: verify it deserializes to a valid PromptSchema
            PromptSchema? schema;
            try
            {
                schema = JsonSerializer.Deserialize<PromptSchema>(action.SystemPrompt, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = false
                });
            }
            catch (JsonException ex)
            {
                errors.Add($"Node '{node.Name}': JPS schema is not valid JSON — {ProblemDetailsHelper.Redact(ex.Message)}");
                continue;
            }

            if (schema == null)
            {
                errors.Add($"Node '{node.Name}': JPS schema deserialized to null");
                continue;
            }

            // (b) Required fields: verify instruction.task is not null/empty
            if (string.IsNullOrWhiteSpace(schema.Instruction.Task))
            {
                errors.Add($"Node '{node.Name}': JPS schema is missing required 'instruction.task' field");
            }

            // (c) Structured output compatible: if structuredOutput=true, verify output.fields is not empty
            if (schema.Output is { StructuredOutput: true })
            {
                if (schema.Output.Fields == null || schema.Output.Fields.Count == 0)
                {
                    errors.Add($"Node '{node.Name}': JPS schema has structuredOutput=true but output.fields is empty — at least one output field is required for structured decoding");
                }
            }

            // (d) $choices resolvable: if any output field has $choices, verify the downstream node exists
            if (schema.Output?.Fields != null)
            {
                foreach (var field in schema.Output.Fields)
                {
                    if (string.IsNullOrEmpty(field.Choices))
                        continue;

                    // $choices format: "downstream:{outputVariable}.{fieldName}"
                    if (field.Choices.StartsWith("downstream:", StringComparison.OrdinalIgnoreCase))
                    {
                        var reference = field.Choices["downstream:".Length..];
                        var dotIndex = reference.IndexOf('.');
                        var targetOutputVariable = dotIndex > 0 ? reference[..dotIndex] : reference;

                        // Check if a downstream node with that output variable exists in the graph
                        var dependentIds = graph.GetDependents(node.Id);
                        var targetExists = false;

                        foreach (var depId in dependentIds)
                        {
                            var depNode = graph.GetNode(depId);
                            if (depNode != null &&
                                string.Equals(depNode.OutputVariable, targetOutputVariable, StringComparison.OrdinalIgnoreCase))
                            {
                                targetExists = true;
                                break;
                            }
                        }

                        if (!targetExists)
                        {
                            // Warning, not error — downstream node may not be directly dependent
                            // or may be resolved at runtime through indirect graph paths
                            warnings.Add(
                                $"Node '{node.Name}': output field '{field.Name}' has $choices reference " +
                                $"'downstream:{targetOutputVariable}' but no direct downstream node with " +
                                $"outputVariable '{targetOutputVariable}' was found in the graph");
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Universal-ingest@v1 Layer 1 node name (per <c>universal-ingest.playbook.json</c>).
    /// Detection point for per-area Layer 1 routing.
    /// </summary>
    private const string UniversalIngestLayer1NodeName = "layer1Classify";

    /// <summary>
    /// Universal-ingest@v1 Layer 2 node name (per <c>universal-ingest.playbook.json</c>).
    /// Detection point for per-(area, type) Layer 2 routing.
    /// </summary>
    private const string UniversalIngestLayer2NodeName = "layer2Extract";

    /// <summary>
    /// Universal-ingest@v1 Layer 1 output variable name (consumed by Layer 2 routing
    /// to read the <c>document_type_code</c> classification result).
    /// </summary>
    private const string UniversalIngestLayer1OutputVariable = "layer1";

    /// <summary>
    /// Apply Insights Engine r2 Wave D4 (task 033) per-(area, type) routing to the
    /// universal-ingest@v1 playbook's Layer 1 and Layer 2 nodes. Returns the (possibly
    /// swapped) action plus a flag indicating whether the node should be skipped
    /// with a structured Layer 2 gate-fail.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Routing is identified by <see cref="PlaybookNodeDto.Name"/> matching the canonical
    /// universal-ingest node names. Other playbooks (including future Insights variants
    /// that don't follow this naming) flow through unchanged — routing is OPT-IN by
    /// node name, never silently applied.
    /// </para>
    /// <para>
    /// <b>Layer 1 routing</b>: reads <c>parameters.practiceAreaHint</c>, asks the router
    /// for the per-area action; on miss, returns the orchestrator's default action.
    /// </para>
    /// <para>
    /// <b>Layer 2 routing</b>: reads <c>parameters.practiceAreaHint</c> + extracts the
    /// <c>document_type_code</c> from the upstream <c>layer1</c> node output, asks the
    /// router for the matrix lookup. Returns one of:
    /// <list type="bullet">
    ///   <item>PassThrough — inputs missing, action unchanged</item>
    ///   <item>UsePerPairAction — swap action to per-pair variant</item>
    ///   <item>GateFailNullActionCode — gate-fail flag set; caller emits Skip output</item>
    ///   <item>FallbackToGeneric — unmapped pair, action unchanged</item>
    /// </list>
    /// </para>
    /// </remarks>
    private async Task<(AnalysisAction Action, bool GateFailLayer2)> ApplyInsightsRoutingAsync(
        PlaybookNodeDto node,
        AnalysisAction action,
        PlaybookRunContext runContext,
        CancellationToken cancellationToken)
    {
        // Identify the universal-ingest L1/L2 nodes by name. Other playbooks (and
        // synthesis playbooks like predict-matter-cost@v1) pass through unchanged.
        if (string.IsNullOrEmpty(node.Name))
        {
            return (action, false);
        }

        var practiceAreaHint = TryGetParameter(runContext.Parameters, "practiceAreaHint");

        if (string.Equals(node.Name, UniversalIngestLayer1NodeName, StringComparison.Ordinal))
        {
            var routed = await _insightsRouter.ResolveLayer1ActionAsync(
                practiceAreaHint, action, cancellationToken).ConfigureAwait(false);
            return (routed, false);
        }

        if (string.Equals(node.Name, UniversalIngestLayer2NodeName, StringComparison.Ordinal))
        {
            // Read the Layer 1 output to extract the document_type_code. When unavailable
            // (sanitize short-circuited OR a prior node failed before Layer 1 ran), fall
            // through to the default action — the orchestrator's branch-aware skip handles
            // the rest.
            var documentTypeHint = TryGetParameter(runContext.Parameters, "documentTypeHint")
                ?? ExtractDocumentTypeFromLayer1Output(runContext);

            var routing = await _insightsRouter.ResolveLayer2ActionAsync(
                practiceAreaHint, documentTypeHint, action, cancellationToken).ConfigureAwait(false);

            return routing.Decision switch
            {
                InsightsLayer2RoutingDecision.GateFailNullActionCode => (action, true),
                InsightsLayer2RoutingDecision.UsePerPairAction => (routing.Action, false),
                _ => (action, false)
            };
        }

        return (action, false);
    }

    /// <summary>
    /// Safe lookup of a string parameter from the run context's parameter dictionary.
    /// Returns null when missing or empty; never throws.
    /// </summary>
    private static string? TryGetParameter(IReadOnlyDictionary<string, string>? parameters, string key)
    {
        if (parameters is null) return null;
        return parameters.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;
    }

    /// <summary>
    /// Extract <c>document_type_code</c> from the upstream <c>layer1</c> node's structured
    /// output. The Layer 1 prompt emits a JSON object shape
    /// <c>{ document_type_code, signals { ... }, confidence, rationale }</c> per
    /// design-a3 §5.1. Returns null when the layer1 output is absent or malformed —
    /// caller falls back to the default action.
    /// </summary>
    private string? ExtractDocumentTypeFromLayer1Output(PlaybookRunContext runContext)
    {
        var layer1Output = runContext.GetOutput(UniversalIngestLayer1OutputVariable);
        if (layer1Output is null || !layer1Output.Success || layer1Output.StructuredData is null)
        {
            return null;
        }

        try
        {
            var root = layer1Output.StructuredData.Value;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // Try canonical key first (design-a3 §5.1), then a couple of common
            // case variants in case prompt authors emit camelCase.
            if (TryReadStringProperty(root, "document_type_code", out var v1)) return v1;
            if (TryReadStringProperty(root, "documentTypeCode", out var v2)) return v2;
            if (TryReadStringProperty(root, "classification", out var v3)) return v3;

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex,
                "PlaybookOrchestrationService.ExtractDocumentTypeFromLayer1Output: malformed layer1 output; falling back to default Layer 2 action.");
            return null;
        }
    }

    private static bool TryReadStringProperty(JsonElement root, string propertyName, out string? value)
    {
        if (root.TryGetProperty(propertyName, out var element)
            && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return !string.IsNullOrWhiteSpace(value);
        }
        value = null;
        return false;
    }

    /// <summary>
    /// R7 Wave 11 task 114: detects fan-out iteration metadata in a node's RAW configJson
    /// (BEFORE Layer 1 template resolution rewrites it). Returns true + outputs the
    /// iterateOver template expression + itemAlias when the node has
    /// <c>iteration.iterateOver</c> + <c>iteration.itemAlias</c> declared.
    /// </summary>
    /// <remarks>
    /// Detection-on-RAW is intentional: the iteration metadata is itself templated
    /// (<c>iterateOver: "{{channelRegistry.channels}}"</c>), so we must read it BEFORE
    /// Layer 1 rewrites it into a resolved string. Defensive: missing iteration block,
    /// missing keys, or malformed JSON → returns false (single-call path).
    /// </remarks>
    private static bool TryExtractIterationConfig(
        string? configJson,
        out string? iterateOverExpr,
        out string? itemAlias)
    {
        iterateOverExpr = null;
        itemAlias = null;

        if (string.IsNullOrWhiteSpace(configJson) || !configJson.Contains("iteration", StringComparison.Ordinal))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            if (!doc.RootElement.TryGetProperty("iteration", out var iteration)
                || iteration.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!iteration.TryGetProperty("iterateOver", out var iterOver) || iterOver.ValueKind != JsonValueKind.String)
                return false;

            if (!iteration.TryGetProperty("itemAlias", out var alias) || alias.ValueKind != JsonValueKind.String)
                return false;

            iterateOverExpr = iterOver.GetString();
            itemAlias = alias.GetString();
            return !string.IsNullOrWhiteSpace(iterateOverExpr) && !string.IsNullOrWhiteSpace(itemAlias);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// R7 Wave 11 task 114 (ADR-037 fan-out semantic): runs the node's executor N times,
    /// one per element of the resolved iterateOver collection. Per iteration the configJson
    /// is rendered against a context overlay where <paramref name="itemAlias"/> binds the
    /// current iteration's item. Per-iteration NodeOutputs are aggregated into a single
    /// composite NodeOutput whose StructuredData is a JsonElement-array — downstream nodes
    /// reference the aggregate via <c>{{node.OutputVariable}}</c> as if it were a single
    /// node's output containing an array. Sequential execution v1 (parallelism deferred).
    /// </summary>
    private async Task<NodeOutput> ExecuteFanOutIterationAsync(
        PlaybookRunContext runContext,
        PlaybookNodeDto node,
        AnalysisAction action,
        ResolvedScopes scopes,
        ExecutorType actionType,
        INodeExecutor executor,
        IReadOnlyList<DownstreamNodeInfo>? downstreamNodes,
        string iterateOverExpr,
        string itemAlias,
        ChannelWriter<PlaybookStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;

        // 1. Resolve the iterateOver expression. Wrap in {{ }} if missing, then auto-wrap
        //    with the json helper (Option D pattern) so the rendered output is JSON-parseable
        //    array text even when iterateOver references a bare variable like
        //    `{{channelRegistry.channels}}` (which would otherwise stringify as Dictionary garbage).
        var wrappedExpr = iterateOverExpr.Contains("{{", StringComparison.Ordinal)
            ? iterateOverExpr
            : "{{" + iterateOverExpr + "}}";
        if (IsPureTemplate(wrappedExpr))
        {
            wrappedExpr = AutoWrapWithJsonHelper(wrappedExpr);
        }
        var baseContext = PlaybookTemplateContextBuilder.Build(runContext);
        string resolvedIterateOver;
        try
        {
            resolvedIterateOver = _templateEngine.Render(wrappedExpr, baseContext);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Fan-out node {NodeName}: failed to render iterateOver expression '{Expr}'; treating as empty iteration",
                node.Name, iterateOverExpr);
            return NodeOutput.Ok(
                node.Id,
                node.OutputVariable,
                data: Array.Empty<object>(),
                metrics: NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }

        // 2. Parse the rendered iterateOver as JSON to recover the array.
        var iterationItems = TryParseIterationItems(resolvedIterateOver, node.Name);

        // 3. Strip the iteration block from configJson so the executor doesn't see it.
        var configWithoutIteration = StripIterationBlock(node.ConfigJson);

        // 4. Per-iteration execution.
        var perIterationOutputs = new List<JsonElement?>();
        var failedIterations = new List<string>();
        var iterIndex = 0;
        foreach (var item in iterationItems)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Build overlay context: base + { [itemAlias]: currentItem }
            var overlay = new Dictionary<string, object?>(baseContext, StringComparer.Ordinal)
            {
                [itemAlias] = item
            };

            string renderedConfigJson;
            try
            {
                // Task 164 (owner round 16 item 3): a query-text executor renders position-aware, so its query text
                // receives escaped values here too; every other executor keeps the flat render it always had.
                if (HasQueryTextPositions(actionType))
                {
                    PlaybookParameterPolicy.EnsureTypedParametersValid(runContext.Parameters);
                    renderedConfigJson = RenderConfigJsonStructurally(
                        configWithoutIteration ?? "{}", overlay, _templateEngine, actionType);
                }
                else
                {
                    renderedConfigJson = _templateEngine.Render(configWithoutIteration ?? string.Empty, overlay);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Fan-out node {NodeName}: failed to render configJson for iteration {Index}; skipping",
                    node.Name, iterIndex);
                failedIterations.Add($"iteration[{iterIndex}]: render failed");
                iterIndex++;
                continue;
            }

            var iterationNode = node with { ConfigJson = renderedConfigJson };
            var iterationNodeContext = runContext.CreateNodeContext(iterationNode, action, scopes, actionType) with
            {
                DownstreamNodes = downstreamNodes
            };

            var validation = executor.Validate(iterationNodeContext);
            if (!validation.IsValid)
            {
                failedIterations.Add($"iteration[{iterIndex}]: validation failed: {string.Join("; ", validation.Errors)}");
                iterIndex++;
                continue;
            }

            NodeOutput iterationOutput;
            try
            {
                iterationOutput = await executor.ExecuteAsync(iterationNodeContext, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Fan-out node {NodeName} iteration {Index} threw; recording failure",
                    node.Name, iterIndex);
                failedIterations.Add($"iteration[{iterIndex}]: {ex.GetType().Name}: {ex.Message}");
                iterIndex++;
                continue;
            }

            perIterationOutputs.Add(iterationOutput.StructuredData);
            if (!iterationOutput.Success)
            {
                failedIterations.Add($"iteration[{iterIndex}]: {iterationOutput.ErrorMessage}");
            }
            iterIndex++;
        }

        // 5. Aggregate per-iteration outputs into a single composite NodeOutput.
        var arrayData = perIterationOutputs
            .Select(je => je is JsonElement v && v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.Undefined
                ? TemplateEngine.ConvertJsonElement(v)
                : null)
            .ToArray();

        var allSucceeded = failedIterations.Count == 0;
        var metrics = NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow);

        if (allSucceeded)
        {
            return NodeOutput.Ok(
                nodeId: node.Id,
                outputVariable: node.OutputVariable,
                data: arrayData,
                metrics: metrics,
                toolResults: PadToolResults(perIterationOutputs.Count));
        }
        else
        {
            var errMsg = $"Fan-out completed with {failedIterations.Count}/{iterIndex} failed iteration(s): " +
                         string.Join(" | ", failedIterations.Take(3));
            return NodeOutput.Error(node.Id, node.OutputVariable, errMsg, NodeErrorCodes.InternalError, metrics);
        }
    }

    /// <summary>
    /// Parses the rendered iterateOver value into an enumeration of items.
    /// Accepts JSON-array text (from <c>{{json X}}</c> or raw collection rendering).
    /// Defensive: malformed / non-array / null → empty enumeration.
    /// </summary>
    private IEnumerable<object?> TryParseIterationItems(string? renderedValue, string nodeName)
    {
        if (string.IsNullOrWhiteSpace(renderedValue))
            return Array.Empty<object?>();

        try
        {
            using var doc = JsonDocument.Parse(renderedValue);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                return doc.RootElement.EnumerateArray()
                    .Select(e => TemplateEngine.ConvertJsonElement(e))
                    .ToList();
            }
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex,
                "Fan-out node {NodeName}: iterateOver rendered to non-JSON string; treating as empty iteration",
                nodeName);
        }
        return Array.Empty<object?>();
    }

    /// <summary>
    /// Returns a copy of the configJson with the <c>iteration</c> top-level property removed,
    /// so executors don't receive iteration metadata in their configJson.
    /// </summary>
    private static string? StripIterationBlock(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
            return configJson;

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return configJson;

            using var stream = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "iteration", StringComparison.Ordinal))
                        continue;
                    prop.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return configJson; // defensive: malformed → pass through unchanged
        }
    }

    /// <summary>
    /// Placeholder ToolResults list sized to per-iteration count (used to signal iteration
    /// count to log lines that read ToolResults.Count without semantic meaning).
    /// </summary>
    private static IReadOnlyList<ToolResult> PadToolResults(int count)
        => count <= 0 ? Array.Empty<ToolResult>() : new ToolResult[count];

    /// <summary>
    /// Resolve Handlebars-style placeholders (<c>{{X}}</c>, <c>{{X.Y.Z}}</c>, custom helpers)
    /// in the node's ConfigJson against the merged playbook run context (Parameters +
    /// NodeOutputs + run metadata). Returns a NEW <see cref="PlaybookNodeDto"/> record with the
    /// rendered ConfigJson; never mutates the input. Missing references render as empty string
    /// (graceful per Handlebars configuration).
    /// </summary>
    /// <remarks>
    /// <para>
    /// R7 Wave 11 (FR-15 / task 111 / Option B, 2026-06-29): Layer 1 of the two-layer architecture.
    /// Replaces the prior literal <c>Replace</c> loop with <see cref="ITemplateEngine.Render"/>
    /// against a merged context built by <see cref="PlaybookTemplateContextBuilder"/>. Every
    /// executor's configJson now benefits uniformly — no per-executor template-resolution code.
    /// </para>
    /// <para>
    /// Pre-Wave-11 behavior preserved: <c>{{paramName}}</c> against Parameters still substitutes
    /// (Handlebars handles flat <c>{{key}}</c> natively against the merged context dict).
    /// </para>
    /// <para>
    /// Per Insights Engine r2 Wave B (2026-06-02): the original centralized substitution prevented
    /// playbook nodes like <c>resolveLiveFacts</c> from receiving literal
    /// <c>"matter:{{matterId}}"</c> and failing at <c>LiveFactResolver.ParseMatterSubject</c>.
    /// Option B (R7 task 111) extends that fix to support <c>{{nodeName.field.subfield}}</c>
    /// references against prior node outputs, enabling the DAILY-BRIEFING-NARRATE playbook's
    /// rich template expressions to resolve end-to-end. Bug being closed: <c>/narrate</c> HTTP 200
    /// with empty content (LLM nodes saw literal <c>{{json start}}</c> as their input).
    /// </para>
    /// </remarks>
    private PlaybookNodeDto ApplyConfigJsonTemplates(
        PlaybookNodeDto node,
        PlaybookRunContext runContext,
        ExecutorType executorType)
    {
        if (string.IsNullOrEmpty(node.ConfigJson) || !node.ConfigJson.Contains("{{", StringComparison.Ordinal))
            return node;

        // Task 164 (owner round 16 item 3) — the substitution point of a query-text executor: the declared typed keys
        // are type-checked here, whatever the entry path, and its query-text positions render with escaped values
        // (RenderConfigJsonStructurally). A config that is not JSON cannot be rendered position-aware, so it fails the
        // node instead of falling back to the flat (unescaped) render.
        var hasQueryText = HasQueryTextPositions(executorType);
        if (hasQueryText)
        {
            PlaybookParameterPolicy.EnsureTypedParametersValid(runContext.Parameters);
        }

        var context = PlaybookTemplateContextBuilder.Build(runContext);

        // R7 Wave 11 Option D (operator-approved 2026-06-29): JSON-aware substitution.
        // The configJson is parsed as a JSON tree. For each STRING value:
        //   - Pure-template value (entire string is one `{{...}}` expression):
        //     render via Handlebars, then try parse the rendered result as JSON. If the
        //     rendered output is a valid JSON value (array/object/number/bool/null),
        //     replace this property's value with the native JSON shape instead of a
        //     string. This eliminates the "string-encoded array" problem at quoted
        //     template positions like `"allowList": "{{distinct (concat ...)}}"`.
        //   - Mixed value (template + literal text):
        //     render normally; the result stays a string (existing behavior).
        // Net effect: the engine produces VALID configJson of the correct shape, every
        // time, with no executor-side workarounds. Future narrative consumers benefit.
        // See docs/architecture/SPAARKE-PLAYBOOK-LLM-OUTPUT-PATTERN.md §3 (Layer 1).
        string rendered;
        try
        {
            rendered = RenderConfigJsonStructurally(node.ConfigJson, context, _templateEngine, executorType);
        }
        catch (JsonException ex) when (!hasQueryText)
        {
            // configJson is not valid JSON — fall back to flat string substitution
            // (preserves the previous behavior for non-JSON configJson values).
            _logger.LogWarning(ex,
                "ApplyConfigJsonTemplates: configJson is not valid JSON for node {NodeId}; falling back to flat string substitution",
                node.Id);
            rendered = _templateEngine.Render(node.ConfigJson, context);
        }

        return node with { ConfigJson = rendered };
    }

    /// <summary>
    /// The node-config positions whose RENDERED text is executed as a query, by executor type and JSON property name
    /// (unified-access-control-r2 task 164, owner round 16 item 3). Every value Layer 1 substitutes into one of these is
    /// escaped for the position's language first (<see cref="PlaybookTemplateContextBuilder.EscapeForQueryText"/>), so a
    /// parameter — or a node output — cannot change the query's structure, whatever its key.
    /// </summary>
    /// <remarks>
    /// A CLOSED list, found by reading every executor: <see cref="ExecutorType.QueryDataverse"/>'s <c>fetchXml</c> runs as
    /// FetchXML (<c>QueryDataverseNodeExecutor</c>), and <see cref="ExecutorType.IndexRetrieve"/>'s <c>filter</c> is
    /// appended to the AI Search OData filter unsanitized (<c>IndexRetrieveNode.BuildFilter</c>). Every other executor
    /// either escapes its own query values (<c>IndexRetrieveNode</c>'s artifactType / predicate / subjectScope,
    /// <c>RagService</c>'s parent-entity filter) or parses its ids (<c>UpdateRecordNodeExecutor</c>'s recordId,
    /// <c>Guid.TryParse</c>). <c>QueryTextPositionsTests</c> pins the list against the executors' config schemas: a schema
    /// field described as FetchXML or OData that is not listed here fails the build.
    /// </remarks>
    internal static readonly IReadOnlyDictionary<ExecutorType, IReadOnlyDictionary<string, PlaybookTemplateContextBuilder.QueryTextLanguage>> QueryTextPositions =
        new Dictionary<ExecutorType, IReadOnlyDictionary<string, PlaybookTemplateContextBuilder.QueryTextLanguage>>
        {
            [ExecutorType.QueryDataverse] = new Dictionary<string, PlaybookTemplateContextBuilder.QueryTextLanguage>(StringComparer.OrdinalIgnoreCase)
            {
                ["fetchXml"] = PlaybookTemplateContextBuilder.QueryTextLanguage.FetchXml,
            },
            [ExecutorType.IndexRetrieve] = new Dictionary<string, PlaybookTemplateContextBuilder.QueryTextLanguage>(StringComparer.OrdinalIgnoreCase)
            {
                ["filter"] = PlaybookTemplateContextBuilder.QueryTextLanguage.OData,
            },
        };

    /// <summary>True when <paramref name="executorType"/> has at least one <see cref="QueryTextPositions">query-text position</see>.</summary>
    internal static bool HasQueryTextPositions(ExecutorType executorType) => QueryTextPositions.ContainsKey(executorType);

    /// <summary>
    /// R7 Wave 11 Option D (operator-approved 2026-06-29): JSON-aware template substitution.
    /// Walks the parsed configJson tree depth-first; for each string value that is a
    /// "pure template" (entire string is a single <c>{{...}}</c> expression), renders the
    /// template via the engine and parses the result as JSON if possible — so an
    /// IEnumerable helper result becomes a native JSON array, an object helper result
    /// becomes a native JSON object, etc. Mixed values (text-with-template) render as
    /// strings per the existing behavior.
    /// </summary>
    /// <param name="executorType">
    /// The node's executor. When it has <see cref="QueryTextPositions">query-text positions</see>, a string property named by
    /// one of them — at any depth, including inside a nested JSON-string config — renders against a context whose values
    /// are escaped for that position's language (task 164). <c>null</c> renders every position unescaped (no query text).
    /// </param>
    internal static string RenderConfigJsonStructurally(
        string configJson,
        Dictionary<string, object?> context,
        ITemplateEngine templateEngine,
        ExecutorType? executorType = null)
    {
        using var sourceDoc = JsonDocument.Parse(configJson);
        using var stream = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            var positions = executorType is { } type && QueryTextPositions.TryGetValue(type, out var found) ? found : null;
            WriteJsonElementWithTemplateExpansion(
                writer, sourceDoc.RootElement, context, templateEngine, executorType, positions,
                new Dictionary<PlaybookTemplateContextBuilder.QueryTextLanguage, Dictionary<string, object?>>());
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Recursive depth-first walker. For Object/Array nodes, descends into children.
    /// For String nodes, expands templates per the pure-vs-mixed rule described above.
    /// For other scalar nodes (Number/Bool/Null), writes verbatim.
    /// </summary>
    private static void WriteJsonElementWithTemplateExpansion(
        Utf8JsonWriter writer,
        JsonElement element,
        Dictionary<string, object?> context,
        ITemplateEngine templateEngine,
        ExecutorType? executorType,
        IReadOnlyDictionary<string, PlaybookTemplateContextBuilder.QueryTextLanguage>? queryTextPositions,
        Dictionary<PlaybookTemplateContextBuilder.QueryTextLanguage, Dictionary<string, object?>> escapedContexts)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject())
                {
                    writer.WritePropertyName(prop.Name);

                    // Task 164: a query-text position renders against values escaped for its language. Only a STRING
                    // value is a query text; the escaped context is built once per language per render.
                    var propertyContext = context;
                    if (queryTextPositions is not null
                        && prop.Value.ValueKind == JsonValueKind.String
                        && queryTextPositions.TryGetValue(prop.Name, out var language))
                    {
                        if (!escapedContexts.TryGetValue(language, out var escaped))
                        {
                            escaped = PlaybookTemplateContextBuilder.EscapeForQueryText(context, language);
                            escapedContexts[language] = escaped;
                        }

                        propertyContext = escaped;
                    }

                    WriteJsonElementWithTemplateExpansion(
                        writer, prop.Value, propertyContext, templateEngine, executorType, queryTextPositions, escapedContexts);
                }
                writer.WriteEndObject();
                return;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteJsonElementWithTemplateExpansion(
                        writer, item, context, templateEngine, executorType, queryTextPositions, escapedContexts);
                }
                writer.WriteEndArray();
                return;

            case JsonValueKind.String:
                var raw = element.GetString() ?? string.Empty;
                if (!raw.Contains("{{", StringComparison.Ordinal))
                {
                    writer.WriteStringValue(raw);
                    return;
                }

                // ISS-018 (#1452, D-77): a template over an EXECUTOR-SCOPED root (`item`, bound only inside
                // CreateNotification's own per-item loop over itemNotification) cannot render here: the root is not in
                // the Layer 1 context, so it rendered empty or null BEFORE the loop ran (blank titles, a null
                // regardingId that defeats dedup). Such a LEAF string is left verbatim for the executor, which renders
                // it per item with the full context. Checked per leaf string (a nested-JSON wrapper string is rendered
                // structurally below, so its other leaves still render), and only for the executor that binds the root.
                if (IsPureTemplate(raw))
                {
                    if (ReferencesUnboundExecutorScope(raw, context, executorType))
                    {
                        writer.WriteStringValue(raw);
                        return;
                    }

                    // R7 Wave 11 Option D auto-wrap: source authors write natural Handlebars
                    // (`{{tldrResult}}`, `{{start.channels}}`, `{{distinct (concat …)}}`).
                    // The engine wraps with the `json` helper so the rendered output is
                    // ALWAYS JSON-parseable text — scalars become JSON scalars, objects
                    // become JSON objects, arrays become JSON arrays. No source-author
                    // burden to remember when to use {{json X}} vs {{X}}.
                    //
                    // After wrap+render+parse, the property value is the native JSON shape
                    // (object/array/number/bool/null/string), not Dictionary.ToString() garbage.
                    var wrappedTemplate = AutoWrapWithJsonHelper(raw);
                    var renderedJson = templateEngine.Render(wrappedTemplate, context);
                    if (TryParseAsJson(renderedJson, out var parsedElement))
                    {
                        WriteJsonElementVerbatim(writer, parsedElement!.Value);
                        return;
                    }
                    // Should be rare: the json helper failed to produce parseable JSON.
                    // Fall through to render-as-string for graceful degradation.
                }

                // Nested JSON-as-a-string (Playbook Builder "wrapper" configJson format).
                // When a string value is ITSELF a JSON object/array that carries templates —
                // the canvas stores each node's real config as a JSON string under an outer
                // `configJson` property — render it STRUCTURALLY so any substituted value is
                // escaped at THIS (inner) nesting level. Writing the result back with
                // WriteStringValue then re-escapes it for the outer level, so the string stays
                // valid JSON at BOTH levels. Without this, a multi-line / quote-bearing value
                // (e.g. an AI summary) is escaped only at the OUTER level; the node executor's
                // ParseConfig re-parses the inner string and throws
                // "'0x0A' is invalid within a JSON string. Path: $.fieldMappings[0].value".
                // See docs/architecture/DOCUMENT-PROFILE-AND-AI-EXECUTION-MODELS.md Part 4 /
                // .claude/FAILURE-MODES.md AP-10 / GitHub #919.
                var trimmedForNestedJson = raw.TrimStart();
                if (trimmedForNestedJson.StartsWith("{", StringComparison.Ordinal)
                    || trimmedForNestedJson.StartsWith("[", StringComparison.Ordinal))
                {
                    try
                    {
                        var renderedNested = RenderConfigJsonStructurally(raw, context, templateEngine, executorType);
                        writer.WriteStringValue(renderedNested);
                        return;
                    }
                    catch (JsonException)
                    {
                        // Not actually JSON (e.g. a mixed string that merely starts with '{{') —
                        // fall through to flat string rendering below.
                    }
                }

                if (ReferencesUnboundExecutorScope(raw, context, executorType))
                {
                    writer.WriteStringValue(raw);
                    return;
                }

                var renderedString = templateEngine.Render(raw, context);
                writer.WriteStringValue(renderedString);
                return;

            case JsonValueKind.Null:
                writer.WriteNullValue();
                return;

            default:
                // Number / True / False — write verbatim.
                element.WriteTo(writer);
                return;
        }
    }

    /// <summary>
    /// Template roots that only one executor binds, inside its own per-item loop (ISS-018, #1452): CreateNotification
    /// binds <c>item</c> while iterating the upstream query's items (<c>itemNotification</c>). For that executor Layer 1
    /// leaves a leaf string that uses the root verbatim, unless the render context binds it (a fan-out overlay whose
    /// alias is <c>item</c>) or the string binds it itself (<c>{{#each xs as |item|}}</c>). Other executors render as before.
    /// </summary>
    private static readonly IReadOnlyDictionary<ExecutorType, string[]> ExecutorScopedTemplateRoots =
        new Dictionary<ExecutorType, string[]> { [ExecutorType.CreateNotification] = ["item"] };

    /// <summary>
    /// True when <paramref name="outputVariable"/> is an executor-scoped template root (<c>item</c>) — reserved, because a
    /// node output with that name would bind the root in every later Layer 1 context (ISS-018).
    /// </summary>
    internal static bool IsReservedOutputVariable(string? outputVariable) =>
        outputVariable is not null
        && ExecutorScopedTemplateRoots.Values.Any(roots => roots.Contains(outputVariable.Trim(), StringComparer.Ordinal));

    private static readonly System.Text.RegularExpressions.Regex MustacheExpression = new(
        @"\{\{(.*?)\}\}",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// True when <paramref name="executorType"/> has executor-scoped roots and a Handlebars expression in
    /// <paramref name="raw"/> uses one of them as a path root — <c>{{item.x}}</c>, <c>{{lookup item 'm.x'}}</c>,
    /// <c>{{#if item.y}}</c>; not text inside quotes, not a later path segment like <c>{{q.item}}</c> — that neither
    /// <paramref name="context"/> nor a block parameter in <paramref name="raw"/> binds.
    /// </summary>
    internal static bool ReferencesUnboundExecutorScope(
        string raw, IReadOnlyDictionary<string, object?> context, ExecutorType? executorType)
    {
        if (executorType is not { } type || !ExecutorScopedTemplateRoots.TryGetValue(type, out var roots))
        {
            return false;
        }

        foreach (var root in roots)
        {
            // Static Regex.IsMatch uses the framework's pattern cache; the root list is tiny and fixed.
            if (context.ContainsKey(root)
                || System.Text.RegularExpressions.Regex.IsMatch(raw, @"\bas\s*\|[^|]*\b" + root + @"\b[^|]*\|"))
            {
                continue;
            }

            var rootPattern = @"(?<![\w.'""@/|])" + root + @"(?![\w'""|])";
            foreach (System.Text.RegularExpressions.Match expression in MustacheExpression.Matches(raw))
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(StripQuoted(expression.Groups[1].Value), rootPattern))
                {
                    return true;
                }
            }
        }

        return false;

        static string StripQuoted(string expression) =>
            System.Text.RegularExpressions.Regex.Replace(expression, @"'[^']*'|""[^""]*""", "''");
    }

    /// <summary>
    /// R7 Wave 11 Option D auto-wrap: takes a pure-template string (e.g. <c>"{{tldrResult}}"</c>
    /// or <c>"{{distinct (concat ...)}}"</c>) and wraps it with the <c>{{json …}}</c> helper
    /// so the rendered output is always JSON-parseable text — regardless of whether the
    /// inner expression returns a scalar, object, array, or helper-composed result.
    /// </summary>
    /// <remarks>
    /// Detection: if the inner expression already uses the json helper (e.g.
    /// <c>"{{json start}}"</c>), returns the original unchanged. Otherwise wraps the inner
    /// expression: <c>"{{json &lt;inner&gt;}}"</c>. The json helper accepts any value
    /// (variable, helper-call, scalar) and produces JSON-encoded text.
    /// </remarks>
    private static string AutoWrapWithJsonHelper(string pureTemplate)
    {
        var trimmed = pureTemplate.Trim();
        // Strip the outer {{ and }}; inner is what's between them.
        var inner = trimmed.Substring(2, trimmed.Length - 4).Trim();
        if (inner.StartsWith("json ", StringComparison.Ordinal) || inner.StartsWith("json(", StringComparison.Ordinal))
        {
            return pureTemplate; // already wrapped
        }
        // If inner contains whitespace at top level (helper call like `distinct X` or
        // `join '\n' X Y`), wrap with parens to make it a subexpression — `{{json (inner)}}`
        // — so the inner helper's return value becomes the first arg to json.
        // For single-token variable references like `tldrResult` or `start.channels`, no
        // parens needed — Handlebars treats `{{json varName}}` as json(varName).
        var needsParens = ContainsTopLevelWhitespace(inner);
        return needsParens
            ? "{{json (" + inner + ")}}"
            : "{{json " + inner + "}}";
    }

    /// <summary>
    /// Returns true if <paramref name="expr"/> contains whitespace at the top level
    /// (not inside nested parens or quotes). Used to distinguish helper-call expressions
    /// (e.g. <c>distinct X</c>) from variable references (e.g. <c>start.channels</c>).
    /// </summary>
    private static bool ContainsTopLevelWhitespace(string expr)
    {
        var parenDepth = 0;
        var inSingle = false;
        var inDouble = false;
        foreach (var c in expr)
        {
            if (inSingle) { if (c == '\'') inSingle = false; continue; }
            if (inDouble) { if (c == '"') inDouble = false; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '(') { parenDepth++; continue; }
            if (c == ')') { parenDepth--; continue; }
            if (parenDepth == 0 && char.IsWhiteSpace(c)) return true;
        }
        return false;
    }

    /// <summary>
    /// Tests whether a string value is a "pure template" — the entire value (after
    /// trimming whitespace) is a single Handlebars expression. Detection rule:
    /// trimmed string starts with <c>{{</c> and ends with <c>}}</c>, AND there is
    /// exactly ONE outermost <c>{{…}}</c> span (no literal text interleaved).
    /// </summary>
    /// <remarks>
    /// We approximate by counting brace pairs: trimmed `{{X}}` is pure;
    /// `{{X}}{{Y}}` is mixed (two top-level templates) — render as string.
    /// `prefix{{X}}` is mixed (literal prefix) — render as string.
    /// </remarks>
    private static bool IsPureTemplate(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.StartsWith("{{", StringComparison.Ordinal)) return false;
        if (!trimmed.EndsWith("}}", StringComparison.Ordinal)) return false;
        // Walk to find the matching outermost `}}` for the leading `{{`. If it's at the
        // END of the trimmed string, this is a pure template; otherwise mixed.
        var depth = 0;
        var i = 0;
        while (i < trimmed.Length - 1)
        {
            if (trimmed[i] == '{' && trimmed[i + 1] == '{')
            {
                depth++;
                i += 2;
                continue;
            }
            if (trimmed[i] == '}' && trimmed[i + 1] == '}')
            {
                depth--;
                i += 2;
                if (depth == 0)
                {
                    return i == trimmed.Length;
                }
                continue;
            }
            i++;
        }
        return false;
    }

    /// <summary>
    /// Attempts to parse <paramref name="value"/> as a JSON document. Returns true and
    /// sets <paramref name="parsed"/> to the (cloned, detached) RootElement when the value
    /// is a valid JSON value (array, object, number, bool, null). Bare strings without
    /// surrounding quotes are NOT considered JSON here — they fall through to the
    /// string-render path.
    /// </summary>
    private static bool TryParseAsJson(string value, out JsonElement? parsed)
    {
        parsed = null;
        var trimmed = value.Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;
        // Cheap pre-check: only object/array/number/bool/null shapes — bare strings
        // (no quotes) should remain as strings (caller writes them as JSON string values).
        var first = trimmed[0];
        if (first != '{' && first != '[' && first != '-'
            && !(first >= '0' && first <= '9')
            && !trimmed.StartsWith("true", StringComparison.Ordinal)
            && !trimmed.StartsWith("false", StringComparison.Ordinal)
            && !trimmed.StartsWith("null", StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            parsed = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes a JsonElement verbatim to the writer (handles all ValueKinds).
    /// </summary>
    private static void WriteJsonElementVerbatim(Utf8JsonWriter writer, JsonElement element)
    {
        element.WriteTo(writer);
    }

    #endregion
}
