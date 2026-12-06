using Microsoft.Extensions.Caching.Distributed;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Signals;

/// <summary>
/// <c>GET /api/v1/signals/worklist</c> (ontology platform R1 task 038; spec FR-24, FR-54; D-15): the ONE route the worklist
/// reads Signals through. Each lane's visible Signals grouped by core record, with the display columns a row needs.
/// </summary>
/// <remarks>
/// <para><b>Authorization (NFR-10, D-29).</b> <c>RequireAuthorization</c> on the group (no token: 401). The record-level
/// decision is <see cref="SignalReadService.ReadAsync"/>: the Signals, each row's core record and each Do-lane subject are read
/// AS THE CALLER through the caller-identity Dataverse client, and a row the caller cannot read (or, in the Do lane, that is not
/// their own work) is dropped without trace. A caller who cannot be resolved gets #1312's single 403; a fault is 503, never a
/// shorter list.</para>
/// <para><b>Placement justification (CLAUDE.md section 10; .claude/constraints/bff-extensions.md).</b> FR-24 makes the BFF the
/// only reader of <c>sprk_signal</c> for the Console: Signal read depth is Parent: Child BU, so a browser read (Xrm.WebApi or the
/// DataGrid) cannot apply the core-record check (D-15, #17). No AI-internal type is used beyond the identity service the
/// decision commit route already takes; the route and its service are registered unconditionally (SignalsModule), so there is no
/// asymmetric registration.</para>
/// <para><b>On-demand refresh</b> (<c>POST</c> / <c>GET /api/v1/signals/worklist/refresh</c>): a signed-in user asks for the check the
/// nightly job runs, now. The route never evaluates or writes anything itself and never as the caller: it starts the ONE
/// <see cref="SignalReevaluationJob"/> through <see cref="ScheduledJobHost.TriggerNowAsync"/> (the admin trigger's path), so the run takes
/// the job's lease (ADR-036 A1 rule 1) and writes as the evaluator identity (D-13). The cooldown and the run state are
/// <see cref="WorklistRefresh"/>'s. Placement: the BFF owns the scheduler and the evaluator, and the Console has no other way to reach them;
/// no new service or DI registration (static handlers over singletons already registered).</para>
/// </remarks>
public static class SignalReadEndpoints
{
    internal const string WorklistUnavailableReasonCode = "ontology.signal.worklist_unavailable";

    /// <summary>The Decide-lane page's cursor is not one the server wrote the shape of (task 015). MCP only: no REST route pages.</summary>
    internal const string CursorInvalidReasonCode = "ontology.worklist.cursor_invalid";

    public static void MapSignalReadEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/signals")
            .WithTags("Signals")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization();

        group.MapGet("/worklist", GetWorklistAsync)
            .WithName("GetSignalWorklist")
            .WithSummary("Get the caller's worklist: visible Signals per lane, grouped by core record and ordered")
            .WithDescription("set = lanes (default; Decide and Do, ordered severity, high priority, oldest, record number), closedToday, "
                + "suppressed, closedEarlier or decided (the Decision Record tab, task 045). Membership comes from the worklist grid configuration; a Signal whose core record the "
                + "caller cannot read is absent, and a Do-lane Signal is returned only when its subject is the caller's own work. "
                + "Each row carries its sentence; a Do-lane row also carries its subject reference; Not filed is the Do lane's last group. "
                + "403 when the caller cannot be resolved; 503 when the list cannot be read.")
            .Produces<WorklistResponse>(200)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/worklist/refresh", StartWorklistRefreshAsync)
            .WithName("StartSignalWorklistRefresh")
            .WithSummary("Check for new work items now: start the Signal re-evaluation the nightly job runs")
            .WithDescription("Any signed-in user. Starts the nightly Signal re-evaluation job out of band, under the job's own lease and as "
                + "the evaluator identity (never the caller). 202 with started=true and the run id when this call started it; 202 with "
                + "started=false and state=running when a run is already in progress (nightly, admin or another user's); 200 with "
                + "started=false while the 5-minute cooldown holds (nextRefreshAvailableOn says until when). Poll GET for the state. "
                + "409 when the job does not run on this host; 503 when the scheduler or the run state cannot be reached.")
            .Produces<WorklistRefreshStatus>(StatusCodes.Status200OK)
            .Produces<WorklistRefreshStatus>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/worklist/refresh", GetWorklistRefreshAsync)
            .WithName("GetSignalWorklistRefresh")
            .WithSummary("Where the on-demand check for new work items stands, and when items were last evaluated")
            .WithDescription("Any signed-in user. state = idle, running, completed or failed; lastEvaluatedOn is the last successful full "
                + "re-evaluation (nightly or on demand). 503 when the run state cannot be read.")
            .Produces<WorklistRefreshStatus>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>The route over <see cref="IDecisionCapability.ListDecideAsync"/> (task 013, B-1): only the <c>set</c> validation and the
    /// HTTP shaping (<see cref="DecisionResultMapper"/>) are here.</summary>
    internal static async Task<IResult> GetWorklistAsync(
        HttpContext httpContext,
        IDecisionCapability decisions,
        CancellationToken ct,
        string? set = null)
    {
        if (!TryParseSet(set, out var worklistSet))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["set"] = ["set must be one of: lanes, closedToday, suppressed, closedEarlier, decided."],
            });
        }

        var result = await decisions.ListDecideAsync(httpContext.User, ct, worklistSet);
        return DecisionResultMapper.ToHttp(result, httpContext);
    }

    /// <summary>
    /// <c>POST /api/v1/signals/worklist/refresh</c>: the cooldown first (a run in progress or a check in the last 5 minutes is answered
    /// with the current state and starts nothing), then the job's slot guard and enabled flag, then the admission lock (the cooldown is
    /// checked again under it), then the job's own trigger and lease.
    /// </summary>
    internal static async Task<IResult> StartWorklistRefreshAsync(
        HttpContext httpContext,
        ScheduledJobHost host,
        ScheduledJobHostOptions hostOptions,
        IBackgroundJobStore store,
        IDistributedCache cache,
        IScheduledJobLease admissionLock,
        TimeProvider timeProvider,
        ILogger<WorklistRefreshStatus> logger,
        CancellationToken ct)
    {
        // Logged with the run id only (who asked); the run itself never uses the caller's identity.
        var caller = CallerResolution.ResolveObjectId(httpContext.User);

        WorklistRefresh.Snapshot snapshot;
        try
        {
            snapshot = await WorklistRefresh.ReadAsync(cache, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Without the state the cooldown cannot hold: refuse rather than start a run per click.
            logger.LogError(ex, "Worklist refresh refused: its run state could not be read");
            return StateUnavailable();
        }

        var now = timeProvider.GetUtcNow();
        if (CooldownAnswer(snapshot, now) is { } early)
        {
            return early;
        }

        if (!hostOptions.RunScheduledJobs || !await IsJobEnabledAsync(store, ct).ConfigureAwait(false))
        {
            return Results.Problem(
                title: "Refresh Unavailable",
                detail: "Work items cannot be checked on demand here. They are checked by the nightly run.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reasonCode"] = WorklistRefresh.UnavailableReasonCode });
        }

        // Admission is atomic. Two clicks can read the same snapshot before either stores its ask; the job's lease alone only keeps their
        // runs from overlapping, so a fast run could end and a delayed click start a second full pass inside the cooldown. One click at a
        // time is admitted under the admission lock (an atomic set-if-absent across instances), and it reads the state again under it:
        // a click admitted since the first read has stored its ask by then, and the cooldown holds.
        ScheduledJobLeaseGrant admission;
        try
        {
            admission = await admissionLock.TryAcquireAsync(
                WorklistRefresh.AdmissionLockId, occurrenceUtc: null, WorklistRefresh.AdmissionLockDuration, ct).ConfigureAwait(false);
        }
        catch (ScheduledJobLeaseUnavailableException ex)
        {
            logger.LogError(ex, "Worklist refresh refused: the scheduler lease store is unavailable");
            return SchedulerUnavailable();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }

        if (admission.Status != ScheduledJobLeaseStatus.Granted)
        {
            // Another click is being admitted right now: it starts the run (or joins the one in progress) and stores its ask. This click
            // follows that run; it stores nothing, so it cannot overwrite the admitted ask.
            var joining = new WorklistRefresh.RefreshRequest(now, now - WorklistRefresh.JoinGrace, RunId: null);
            return Results.Accepted(value: WorklistRefresh.Describe(snapshot with { Request = joining }, now));
        }

        try
        {
            try
            {
                snapshot = await WorklistRefresh.ReadAsync(cache, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Worklist refresh refused: its run state could not be read");
                return StateUnavailable();
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }

            now = timeProvider.GetUtcNow();
            if (CooldownAnswer(snapshot, now) is { } admittedElsewhere)
            {
                return admittedElsewhere;
            }

            WorklistRefresh.RefreshRequest request;
            var started = false;
            Guid? runId = null;
            try
            {
                var trigger = await host.TriggerNowAsync(WorklistRefresh.JobId, parameters: null, ct).ConfigureAwait(false);
                started = true;
                runId = trigger.RunId;
                request = new WorklistRefresh.RefreshRequest(trigger.StartedAt, trigger.StartedAt, trigger.RunId);
                logger.LogInformation(
                    "Worklist refresh started job '{JobId}' runId={RunId} for caller {CallerOid}", WorklistRefresh.JobId, trigger.RunId, caller);
            }
            catch (ScheduledJobBusyException)
            {
                // ADR-036 A1 rule 1: a run already holds the lease (the nightly tick, an admin run, or another instance's check). This ask
                // joins it: the run that finishes next answers it.
                request = new WorklistRefresh.RefreshRequest(now, now - WorklistRefresh.JoinGrace, RunId: null);
                logger.LogInformation(
                    "Worklist refresh joined the run of job '{JobId}' already in progress for caller {CallerOid}", WorklistRefresh.JobId, caller);
            }
            catch (ScheduledJobLeaseUnavailableException ex)
            {
                logger.LogError(ex, "Worklist refresh refused: the scheduler lease store is unavailable");
                return SchedulerUnavailable();
            }
            catch (JobNotFoundException ex)
            {
                logger.LogError(ex, "Worklist refresh refused: job '{JobId}' is not registered", WorklistRefresh.JobId);
                return Results.Problem(
                    title: "Refresh Unavailable",
                    detail: "Work items cannot be checked on demand here. They are checked by the nightly run.",
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    extensions: new Dictionary<string, object?> { ["reasonCode"] = WorklistRefresh.UnavailableReasonCode });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }

            try
            {
                await WorklistRefresh.WriteRequestAsync(cache, request, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception first)
            {
                // The run is already started: one retry before giving up, since a transient store fault would otherwise lose the poll's view of it.
                try
                {
                    await WorklistRefresh.WriteRequestAsync(cache, request, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // The run goes on regardless; only the poll's view of it is lost (it then reads the finish without this ask).
                    logger.LogWarning(ex, "Worklist refresh: the ask could not be stored after a retry (first fault: {FirstFault}); the run continues", first.GetType().Name);
                }
            }

            var answer = WorklistRefresh.Describe(snapshot with { Request = request }, now, started, runId);
            return Results.Accepted(value: answer);
        }
        finally
        {
            try
            {
                await admissionLock.ReleaseAsync(WorklistRefresh.AdmissionLockId, admission.Token!, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The lock expires on its own (AdmissionLockDuration); until then a click follows the run instead of being admitted.
                logger.LogWarning(ex, "Worklist refresh: the admission lock could not be released; it expires on its own");
            }
        }
    }

    /// <summary><c>GET /api/v1/signals/worklist/refresh</c>: the state the Console polls, and the last-evaluated time it shows.</summary>
    internal static async Task<IResult> GetWorklistRefreshAsync(
        IDistributedCache cache,
        TimeProvider timeProvider,
        ILogger<WorklistRefreshStatus> logger,
        CancellationToken ct)
    {
        try
        {
            var snapshot = await WorklistRefresh.ReadAsync(cache, ct).ConfigureAwait(false);
            return Results.Ok(WorklistRefresh.Describe(snapshot, timeProvider.GetUtcNow()));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Worklist refresh state could not be read");
            return StateUnavailable();
        }
    }

    /// <summary>The job's definition on this host: an admin can disable it (<c>POST /api/admin/jobs/{jobId}/disable</c>); no definition is enabled.</summary>
    private static async Task<bool> IsJobEnabledAsync(IBackgroundJobStore store, CancellationToken ct)
    {
        var definitions = await store.LoadJobsAsync(ct).ConfigureAwait(false);
        var definition = definitions.FirstOrDefault(d => string.Equals(d.JobId, WorklistRefresh.JobId, StringComparison.Ordinal));
        return definition?.Enabled ?? true;
    }

    /// <summary>
    /// The answer that starts nothing: a run in progress (202) or the cooldown (200). Null when a check would start a run now.
    /// </summary>
    private static IResult? CooldownAnswer(WorklistRefresh.Snapshot snapshot, DateTimeOffset now)
    {
        var current = WorklistRefresh.Describe(snapshot, now);

        // A run can end without a recorded finish (host restart, a lost lease, MaxRunDuration), which would leave the ask "running" for
        // the whole RunningWindow. The job's lease is the source of truth: an ask older than the cooldown that still reads running goes on
        // to the trigger, which starts a new run if none holds the lease, or joins the one that does (busy).
        var staleRunning = current.State == WorklistRefresh.Running
            && snapshot.Request is { } pending
            && pending.RequestedOn + WorklistRefresh.Cooldown <= now;

        if (current.State == WorklistRefresh.Running && !staleRunning)
        {
            return Results.Accepted(value: current);
        }

        return !staleRunning && current.NextRefreshAvailableOn is not null ? Results.Ok(current) : null;
    }

    private static IResult SchedulerUnavailable() =>
        Results.Problem(
            title: "Scheduler Unavailable",
            detail: "Work items cannot be checked right now. Try again shortly.",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult StateUnavailable() =>
        Results.Problem(
            title: "Refresh Unavailable",
            detail: "The check for new work items cannot be reached right now. Try again shortly.",
            statusCode: StatusCodes.Status503ServiceUnavailable,
            extensions: new Dictionary<string, object?> { ["reasonCode"] = WorklistRefresh.StateUnavailableReasonCode });

    internal static bool TryParseSet(string? value, out WorklistSet set)
    {
        set = WorklistSet.Lanes;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        foreach (var candidate in Enum.GetValues<WorklistSet>())
        {
            if (string.Equals(SignalReadService.SetName(candidate), value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                set = candidate;
                return true;
            }
        }

        return false;
    }
}
