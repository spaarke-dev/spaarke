using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Shared state for a playbook execution run.
/// Passed between nodes and used for template variable substitution.
/// </summary>
/// <remarks>
/// <para>
/// PlaybookRunContext maintains:
/// </para>
/// <list type="bullet">
/// <item>Run metadata (IDs, timestamps)</item>
/// <item>Document context (extracted text, shared across nodes)</item>
/// <item>Node outputs (dictionary of outputVariable → NodeOutput)</item>
/// <item>User parameters (for template substitution)</item>
/// <item>Cancellation state</item>
/// </list>
/// <para>
/// Thread-safety: Uses ConcurrentDictionary for node outputs as nodes
/// may complete in parallel batches (Phase 3+).
/// </para>
/// </remarks>
public class PlaybookRunContext
{
    private readonly ConcurrentDictionary<string, NodeOutput> _nodeOutputs = new();
    private readonly CancellationTokenSource _cancellationSource;

    /// <summary>
    /// Creates a new run context for interactive (HTTP) execution.
    /// </summary>
    public PlaybookRunContext(
        Guid runId,
        Guid playbookId,
        Guid[] documentIds,
        HttpContext httpContext,
        string? userContext = null,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        RunId = runId;
        PlaybookId = playbookId;
        DocumentIds = documentIds;
        HttpContext = httpContext;
        UserContext = userContext;
        Parameters = parameters ?? new Dictionary<string, string>();
        TenantId = ExtractTenantId(httpContext);
        _cancellationSource = CancellationTokenSource.CreateLinkedTokenSource(
            httpContext.RequestAborted);
    }

    /// <summary>
    /// Creates a new run context for app-only (background) execution.
    /// No HttpContext required; uses app-only authentication.
    /// </summary>
    public PlaybookRunContext(
        Guid runId,
        Guid playbookId,
        Guid[] documentIds,
        string tenantId,
        CancellationToken externalCancellation,
        string? userContext = null,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        RunId = runId;
        PlaybookId = playbookId;
        DocumentIds = documentIds;
        HttpContext = null;
        UserContext = userContext;
        Parameters = parameters ?? new Dictionary<string, string>();
        TenantId = tenantId;
        _cancellationSource = CancellationTokenSource.CreateLinkedTokenSource(
            externalCancellation);
    }

    /// <summary>
    /// Unique identifier for this execution run.
    /// Used for correlation across all nodes and events.
    /// </summary>
    public Guid RunId { get; }

    /// <summary>
    /// The playbook being executed.
    /// </summary>
    public Guid PlaybookId { get; }

    /// <summary>
    /// Document IDs being analyzed.
    /// </summary>
    public Guid[] DocumentIds { get; }

    /// <summary>
    /// HTTP context for OBO authentication when accessing SPE.
    /// Null when running in app-only (background) mode.
    /// </summary>
    public HttpContext? HttpContext { get; }

    /// <summary>
    /// User-provided context or instructions.
    /// </summary>
    public string? UserContext { get; }

    /// <summary>
    /// Parameters passed to the playbook for template substitution.
    /// </summary>
    public IReadOnlyDictionary<string, string> Parameters { get; }

    /// <summary>
    /// Tenant ID for multi-tenant isolation.
    /// </summary>
    public string TenantId { get; }

    /// <summary>
    /// The Dataverse systemuserid of the user this playbook run targets.
    /// Null for document-only playbooks that don't target a specific user.
    /// </summary>
    public Guid? UserId { get; init; }

    /// <summary>Task 061: the run's validated arguments (<see cref="PlaybookRunRequest.Arguments"/>), for the run record only.</summary>
    public PublicContracts.RunArguments? Arguments { get; init; }

    /// <summary>
    /// The Entra object id (<c>oid</c>) of the HTTP caller who started this run, recorded by
    /// <see cref="PlaybookOrchestrationService.ExecuteAsync"/>; <c>null</c> for an app-only (scheduler) run.
    /// </summary>
    /// <remarks>
    /// The run routes compare it with the caller (<c>PlaybookRunRecordStore.IsSameOid</c>; null matches nobody). It is a
    /// SEPARATE property on purpose: <see cref="UserId"/> holds a Dataverse systemuserid that feeds the FetchXML
    /// <c>eq-userid</c> substitution, and an Entra oid there would run queries for no one (or the wrong one).
    /// </remarks>
    public string? StartedByOid { get; init; }

    /// <summary>
    /// Who started this run (#2257, owner round 123). On a <see cref="PlaybookRunStartedBy.Person"/> run, <see cref="UserId"/>
    /// is that person, and the playbook's record writes run AS them; a <see cref="PlaybookRunStartedBy.System"/> run writes
    /// app-only, whatever <see cref="UserId"/> it targets (a scheduler's per-user notification run). Defaults to Person, so a
    /// run with no user refuses to write instead of writing app-only by accident.
    /// </summary>
    public PlaybookRunStartedBy StartedBy { get; init; } = PlaybookRunStartedBy.Person;

    /// <summary>
    /// FR-14 (spaarke-ai-platform-consolidation-r1 task 030): why the run started, written on its run row. <see cref="PlaybookRuns.PlaybookRunTriggerSource.Person"/>
    /// for a person's run; the background entry's own source (schedule, app-only, system) for a <see cref="PlaybookRunStartedBy.System"/> run.
    /// </summary>
    public PlaybookRuns.PlaybookRunTriggerSource TriggerSource { get; init; } = PlaybookRuns.PlaybookRunTriggerSource.Person;

    /// <summary>
    /// User-specific preferences for notification delivery (e.g., quiet hours, channel opt-outs).
    /// Populated from the user's sprk_userpreferences record. Null when not applicable.
    /// </summary>
    public Dictionary<string, JsonElement>? UserPreferences { get; init; }

    /// <summary>
    /// When the run started.
    /// </summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// When the run completed (null if still running).
    /// </summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>
    /// Current run state.
    /// </summary>
    public PlaybookRunState State { get; private set; } = PlaybookRunState.Pending;

    /// <summary>
    /// Error message if the run failed.
    /// </summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>
    /// Currently executing node ID (for status reporting).
    /// </summary>
    public Guid? CurrentNodeId { get; set; }

    /// <summary>
    /// Extracted document context, populated after document processing.
    /// Shared across all nodes.
    /// </summary>
    public DocumentContext? Document { get; set; }

    /// <summary>#5051: <see cref="PlaybookRunRequest.LoadDocument"/>.</summary>
    public bool LoadDocument { get; init; }

    /// <summary>
    /// Cancellation token for this run.
    /// </summary>
    public CancellationToken CancellationToken => _cancellationSource.Token;

    /// <summary>
    /// Gets a read-only view of all node outputs.
    /// </summary>
    public IReadOnlyDictionary<string, NodeOutput> NodeOutputs => _nodeOutputs;

    // Metrics tracking
    private int _completedNodes;
    private int _failedNodes;
    private int _skippedNodes;
    private int _totalTokensIn;
    private int _totalTokensOut;

    /// <summary>
    /// Marks the run as started.
    /// </summary>
    public void MarkRunning()
    {
        State = PlaybookRunState.Running;
    }

    /// <summary>
    /// Marks the run as completed.
    /// </summary>
    public void MarkCompleted()
    {
        State = PlaybookRunState.Completed;
        CompletedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Marks the run as failed.
    /// </summary>
    /// <param name="error">The failure text the run routes return (already redacted by the caller).</param>
    /// <param name="failureCode">
    /// Stable code for the durable run record's <c>sprk_errorcode</c> (FR-13, task 005), e.g.
    /// <c>playbook_node_failed</c>. Not part of any response body.
    /// </param>
    public void MarkFailed(string error, string failureCode = "playbook_run_failed")
    {
        State = PlaybookRunState.Failed;
        ErrorMessage = error;
        FailureCode = failureCode;
        CompletedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Stable failure code of a <see cref="PlaybookRunState.Failed"/> run, written to the durable run record
    /// (FR-13, task 005). <c>null</c> unless the run failed. Not part of any response body.
    /// </summary>
    public string? FailureCode { get; private set; }

    // ── Durable run record bookkeeping (spaarkeai-mcp-bff-api-r2 task 005, FR-13) ─────────────────────
    // Owned by PlaybookOrchestrationService; never part of a response body.

    /// <summary>The run's <c>sprk_playbookrun</c> row has not been written yet.</summary>
    internal const int RunRecordNotWritten = 0;

    /// <summary>The run's <c>sprk_playbookrun</c> row exists; later writes update it.</summary>
    internal const int RunRecordWritten = 1;

    /// <summary>Creating the row failed; the run's later record writes are skipped.</summary>
    internal const int RunRecordUnavailable = 2;

    private int _runRecordState;
    private int _nodeSequence;

    /// <summary>
    /// The starting request's trace id, captured when the run starts (the same id the run's failure event carries).
    /// Captured, not read later: a run can outlive its request, and a pooled <see cref="HttpContext"/> must not be
    /// read after the request ends. <c>null</c> for an app-only run.
    /// </summary>
    internal string? CorrelationId { get; init; }

    /// <summary>Where the run's durable record stands (one of the <c>RunRecord*</c> constants).</summary>
    internal int RunRecordState
    {
        get => Volatile.Read(ref _runRecordState);
        set => Volatile.Write(ref _runRecordState, value);
    }

    /// <summary>The next node start sequence of this run (1, 2, 3, …), thread-safe for parallel batches.</summary>
    internal int NextNodeSequence() => Interlocked.Increment(ref _nodeSequence);

    /// <summary>
    /// Marks the run as cancelled.
    /// </summary>
    public void MarkCancelled()
    {
        State = PlaybookRunState.Cancelled;
        CompletedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Request cancellation of this run.
    /// </summary>
    public void Cancel()
    {
        _cancellationSource.Cancel();
        MarkCancelled();
    }

    /// <summary>
    /// Stores a node's output for downstream node access.
    /// </summary>
    /// <param name="output">The node output to store.</param>
    public void StoreNodeOutput(NodeOutput output)
    {
        _nodeOutputs[output.OutputVariable] = output;

        if (output.Success)
        {
            Interlocked.Increment(ref _completedNodes);
            if (output.Metrics.TokensIn.HasValue)
                Interlocked.Add(ref _totalTokensIn, output.Metrics.TokensIn.Value);
            if (output.Metrics.TokensOut.HasValue)
                Interlocked.Add(ref _totalTokensOut, output.Metrics.TokensOut.Value);
        }
        else
        {
            Interlocked.Increment(ref _failedNodes);
        }
    }

    /// <summary>
    /// Records that a node was skipped.
    /// </summary>
    public void RecordNodeSkipped()
    {
        Interlocked.Increment(ref _skippedNodes);
    }

    /// <summary>
    /// Gets a previous node's output by variable name.
    /// </summary>
    /// <param name="variableName">The output variable name.</param>
    /// <returns>The node output if found, otherwise null.</returns>
    public NodeOutput? GetOutput(string variableName)
    {
        return _nodeOutputs.TryGetValue(variableName, out var output) ? output : null;
    }

    /// <summary>
    /// Gets current run metrics.
    /// </summary>
    public PlaybookRunMetrics GetMetrics(int totalNodes)
    {
        return new PlaybookRunMetrics
        {
            TotalNodes = totalNodes,
            CompletedNodes = _completedNodes,
            FailedNodes = _failedNodes,
            SkippedNodes = _skippedNodes,
            TotalTokensIn = _totalTokensIn,
            TotalTokensOut = _totalTokensOut,
            Duration = (CompletedAt ?? DateTimeOffset.UtcNow) - StartedAt
        };
    }

    /// <summary>
    /// Gets the current run status.
    /// </summary>
    public PlaybookRunStatus GetStatus(int totalNodes)
    {
        return new PlaybookRunStatus
        {
            RunId = RunId,
            PlaybookId = PlaybookId,
            State = State,
            StartedAt = StartedAt,
            CompletedAt = CompletedAt,
            CurrentNodeId = CurrentNodeId,
            ErrorMessage = ErrorMessage,
            Metrics = GetMetrics(totalNodes),
            Outputs = NodeOutputs,
            StartedByOid = StartedByOid,
            FailureCode = State == PlaybookRunState.Failed ? FailureCode : null,
            FailureCategory = State == PlaybookRunState.Failed ? PlaybookFailureCategories.FromCode(FailureCode) : null
        };
    }

    /// <summary>
    /// Creates a NodeExecutionContext for a specific node.
    /// </summary>
    public NodeExecutionContext CreateNodeContext(
        PlaybookNodeDto node,
        AnalysisAction action,
        ResolvedScopes scopes,
        Nodes.ExecutorType actionType)
    {
        return new NodeExecutionContext
        {
            RunId = RunId,
            PlaybookId = PlaybookId,
            Node = node,
            Action = action,
            ExecutorType = actionType,
            Scopes = scopes,
            Document = Document,
            PreviousOutputs = NodeOutputs,
            Parameters = Parameters,
            TenantId = TenantId,
            UserContext = UserContext,
            UserId = UserId,
            StartedBy = StartedBy,
            CallerObjectId = StartedByOid,
            ModelDeploymentId = node.ModelDeploymentId,
            CorrelationId = RunId.ToString()
        };
    }

    private static string ExtractTenantId(HttpContext httpContext)
    {
        // Extract tenant ID from claims or default
        var tenantClaim = httpContext.User.FindFirst("tid")
            ?? httpContext.User.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid");
        return tenantClaim?.Value ?? "default";
    }
}

// Note: DocumentContext is defined in ToolExecutionContext.cs and reused here.
