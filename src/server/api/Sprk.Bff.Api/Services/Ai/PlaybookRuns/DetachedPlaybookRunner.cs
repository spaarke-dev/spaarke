using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Identity.Client;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 030 — THE detached caller run (owner decision D-030-run-model; ADR-052 amendment 2026-11-26).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). In the BFF, beside the run record store it
// shares the run with: the run is per-request work a user started (ADR-052: the placement is unchanged; the amendment allows only this
// run to finish after its request). No queue, job, BackgroundService or other host; no package; one singleton DI registration (the
// in-process run table must outlive a request scope). It reuses the engine's own person-run entry (IPlaybookOrchestrationService
// .ExecuteAsync, the REST route's entry), task 007's authorization and task 005's record writer unchanged (ADR-039: no engine edit).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: Services/Compose/ComposeProfileDispatcher (the house precedent: a detached scope and HttpContext for a best-effort
//     profile, with the #3224 accessor defect); PlaybookRunEndpoints.ExecutePlaybook (runs inside its request).
//   Extension: ComposeProfileDispatcher is a Compose collaborator built by ComposeService, not a shared service, runs a profile not a
//     playbook, suppresses no ExecutionContext flow (#3224) and has no cap, pre-warm or run table; the amendment names ONE helper for
//     this work, and Compose moves onto it in a follow-up (#3224), not here.
//   Cost of doing nothing: a playbook run started from Copilot either dies with the MCP request (the stateless host ends it at the
//     reply) or runs on the request's disposed HttpContext, which is cross-user OBO (task 007 verifier, F1).
// =====================================================================================================================

/// <summary>
/// The one shared detached-run helper (ADR-052 amendment 2026-11-26): runs a JPS playbook run a user started after that user's request
/// has answered, acting as the user, and keeps its state in this process's memory for the user to read.
/// </summary>
/// <remarks>
/// <para><b>The seven conditions, where each is met.</b></para>
/// <list type="number">
/// <item><b>Which work:</b> row 1a, <see cref="StartAsCallerAsync"/>, a JPS playbook run the caller started; row 1b (task 032c),
/// <see cref="StartBindingRunAsCallerAsync"/>, a Binding's composite capability (a coded workflow) the caller started on ONE record they
/// may read and write. No timer, webhook or system entry.</item>
/// <item><b>One helper:</b> this class is the only production code that builds a detached <see cref="HttpContext"/> (ArchTest
/// <c>DetachedHttpContextGuardTests</c>, with the Compose and Decision baseline), and it builds it in one method
/// (<see cref="Detach"/>) for both rows.</item>
/// <item><b>Memory only:</b> the caller's bearer header lives on the detached context and the captured launch only. It is never logged,
/// cached, stored or put in an exception; log lines carry the outcome, reason code, latency and correlation id (NFR-05).</item>
/// <item><b>No leak into the original request:</b> <see cref="ExecutionContext.SuppressFlow"/> wraps the launch, so setting
/// <see cref="IHttpContextAccessor.HttpContext"/> inside the detached flow never clears the request's own holder (the #3224 defect).</item>
/// <item><b>Bounded:</b> <see cref="PlaybookRunLimits.MaxRunDuration"/> (on <see cref="TimeProvider"/>) and
/// <see cref="IHostApplicationLifetime.ApplicationStopping"/> cancel the run. The cap bounds the run; it does not keep the caller's
/// token valid (that token may have only minutes left at the start). Graph and Dataverse OBO tokens are obtained before the request
/// answers, and the run's later exchanges are answered from the caches that pre-warm fills (MSAL's per-assertion OBO cache; the Graph
/// Redis cache, TTL = the token's own expiry less 5 minutes, at most 55). A miss fails closed: a switch to another confidential client
/// in <c>OrderedCredentialClientProvider</c> starts with an empty cache, and a node may reach a Dataverse host other than the pre-warmed
/// one (<c>EnvironmentUrl</c> differing from <c>ServiceUrl</c>). An authentication failure ends the run as failed
/// (<see cref="AuthExpiredReasonCode"/>); nothing is retried, and nothing here calls the app-only entry. A caller may have at most
/// <see cref="PlaybookRunLimits.MaxConcurrentRunsPerCaller"/> runs running in this process (<see cref="RunLimitReasonCode"/>).</item>
/// <item><b>Authorized first:</b> task 007's method decides inside the request; the exact <c>documentIds</c> and <c>parameters</c>
/// instances it decided on are the run's, with <c>RunUserId</c> = its <c>RunUserId</c> and <c>StartedBy = Person</c>. Row 1b: the Binding
/// resolves (enabled, coded, work-product) and the caller holds Read and Write on the record (<c>CallerRecordAccessProbe</c>), inside the
/// request; the run acts on exactly that Binding row and record.</item>
/// <item><b>Visible:</b> this process's run table, then the engine's status read (task 005's durable record); a record left Running by a
/// lost run is mapped to interrupted by the status tool. Row 1b writes its own run record (Kind = Coded, the Binding and its Action,
/// regarding the record) on the run's own path, at the start and at the end; a run ended by the cap or a shutdown is recorded
/// cancelled.</item>
/// </list>
/// <para><b>Cancel (task 013, FR-04).</b> <see cref="CancelAsCallerAsync"/> checks the starter by <see cref="ReadAsCallerAsync"/>'s rule and
/// records the stop in the shared cache, so a cancel taken on any instance reaches the run. Row 1a: the engine reads it before each batch
/// of nodes (no new loop or timer here); its RunCancelled then ends the run <see cref="CancelledReasonCode"/>. Row 1b: read after the coded
/// workflow and before the save. Either way the step in flight finishes, its result is dropped, and the run's slot is released when it
/// ends.</para>
/// </remarks>
internal sealed partial class DetachedPlaybookRunner : IPlaybookRunAi
{
    /// <summary>The caller's delegated access could not be obtained at the start (pre-warm failed). Nothing ran.</summary>
    internal const string AuthUnavailableReasonCode = PlaybookRunReasonCodes.AuthUnavailable;

    /// <summary>The run's delegated access failed mid-run (expired assertion, consent or Conditional Access challenge).</summary>
    internal const string AuthExpiredReasonCode = PlaybookRunReasonCodes.AuthExpired;

    /// <summary>The run reached <see cref="PlaybookRunLimits.MaxRunDuration"/>.</summary>
    internal const string TimeLimitReasonCode = PlaybookRunReasonCodes.TimeLimit;

    /// <summary>The app shut down while the run was in flight.</summary>
    internal const string HostStoppingReasonCode = PlaybookRunReasonCodes.HostStopping;

    /// <summary>The engine did not accept the run within <see cref="PlaybookRunLimits.AcceptBudget"/>.</summary>
    internal const string NotAcceptedReasonCode = PlaybookRunReasonCodes.NotAccepted;

    /// <summary>The run failed (the engine's own terminal code when it names none).</summary>
    internal const string FailedReasonCode = PlaybookRunReasonCodes.Failed;

    /// <summary>The caller already has <see cref="PlaybookRunLimits.MaxConcurrentRunsPerCaller"/> runs running here. Nothing ran.</summary>
    internal const string RunLimitReasonCode = PlaybookRunReasonCodes.RunLimit;

    /// <summary>FR-04 (task 013): the run's starter cancelled it; it stopped between steps.</summary>
    internal const string CancelledReasonCode = PlaybookRunReasonCodes.Cancelled;

    /// <summary>Task 013: the outcome codes a cancel logs (with the run id and the run's phase only, ADR-015).</summary>
    internal const string CancelRequestedOutcome = "playbook_run_cancel_requested";

    internal const string CancelNotRunningOutcome = "playbook_run_cancel_not_running";

    internal const string CancelNotFoundOutcome = "playbook_run_cancel_not_found";

    internal const string CancelUnavailableOutcome = "playbook_run_cancel_unavailable";

    /// <summary>Task 037d: a start that did not start deleted the empty analysis it created (as the caller).</summary>
    internal const string EmptyAnalysisDeletedOutcome = "playbook_run_empty_analysis_deleted";

    /// <summary>Task 037d: that delete failed or timed out; the empty analysis stays (the caller's own record).</summary>
    internal const string EmptyAnalysisDeleteFailedOutcome = "playbook_run_empty_analysis_delete_failed";

    /// <summary>Task 037d: the bound on the cleanup delete, which runs on its own token (the caller's may be the cancelled one).</summary>
    internal static readonly TimeSpan EmptyAnalysisDeleteBudget = TimeSpan.FromSeconds(10);

    /// <summary>How long a finished run stays in the run table (the durable record answers after that).</summary>
    internal static readonly TimeSpan Retention = TimeSpan.FromHours(1);

    /// <summary>Task 032c: a Binding run's own record write failed; logged, and the run carries on (FR-13).</summary>
    internal const string RunRecordWriteFailedOutcome = "playbook_run_persist_failed";

    /// <summary>Task 032c: the bound on one run-record write of a Binding run (its own token: the run's may be the cancelled one).</summary>
    internal static readonly TimeSpan RunRecordWriteBudget = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<Guid, DetachedRun> _runs = new();
    private readonly Dictionary<string, int> _pendingStarts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Task 032c: Binding starts in flight, per caller and subject (guarded by <see cref="_pendingGate"/>). A second start of the same
    /// subject by the same caller waits for the first one's run id instead of starting its own.
    /// </summary>
    private readonly Dictionary<(Guid Caller, SubjectKey Subject), TaskCompletionSource<Guid?>> _pendingSubjects = new();

    private readonly Lock _pendingGate = new();
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly TimeProvider _time;
    private readonly IAnalysisStartAi _analyses;
    private readonly ILogger<DetachedPlaybookRunner> _logger;

    public DetachedPlaybookRunner(
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        TimeProvider time,
        IAnalysisStartAi analyses,
        ILogger<DetachedPlaybookRunner> logger)
    {
        _scopes = scopes;
        _lifetime = lifetime;
        _time = time;
        _analyses = analyses;
        _logger = logger;
    }

    /// <summary>The name of the analysis a Copilot run creates for its results (task 037a): fixed text and the start time, no record text.</summary>
    internal static string AnalysisNameOf(DateTimeOffset startedAt) =>
        $"Copilot playbook run {startedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC";

    /// <inheritdoc />
    public async Task<PlaybookRunStartResult> StartAsCallerAsync(
        HttpContext http,
        Guid playbookId,
        Guid[] documentIds,
        RunArguments? arguments,
        string? userContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(documentIds);
        Prune();
        // Task 061: the caller's own map instance is what 007's method decides on and what the engine substitutes.
        var parameters = arguments?.StringMap;

        // Condition 5: at most MaxConcurrentRunsPerCaller runs per caller in this process, checked before anything else. Starts still
        // in flight (authorizing, pre-warming, waiting for the accept) hold a reservation, taken atomically with the count, so starts
        // that arrive together cannot all pass. A run is briefly counted twice (reserved and running) between its accept and the
        // release below; that errs towards refusing.
        var requester = CallerResolution.ResolveObjectId(http.User);
        if (requester is { } reserving && !TryReserveStart(reserving))
        {
            _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, CorrelationId: {CorrelationId}", RunLimitReasonCode, http.TraceIdentifier);
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.RunLimit, null, null);
        }

        try
        {
            return await StartReservedAsync(http, playbookId, documentIds, parameters, userContext, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (requester is { } reserved)
            {
                ReleaseStart(reserved);
            }
        }
    }

    private bool TryReserveStart(string callerOid)
    {
        lock (_pendingGate)
        {
            _pendingStarts.TryGetValue(callerOid, out var pending);
            if (RunningCount(callerOid) + pending >= PlaybookRunLimits.MaxConcurrentRunsPerCaller)
            {
                return false;
            }

            _pendingStarts[callerOid] = pending + 1;
            return true;
        }
    }

    private void ReleaseStart(string callerOid)
    {
        lock (_pendingGate)
        {
            if (_pendingStarts.TryGetValue(callerOid, out var pending) && pending > 1)
            {
                _pendingStarts[callerOid] = pending - 1;
            }
            else
            {
                _pendingStarts.Remove(callerOid);
            }
        }
    }

    private async Task<PlaybookRunStartResult> StartReservedAsync(
        HttpContext http,
        Guid playbookId,
        Guid[] documentIds,
        IReadOnlyDictionary<string, string>? parameters,
        string? userContext,
        CancellationToken cancellationToken)
    {
        // Condition 6: authorized first, inside the request, by task 007's one method; no check of our own.
        var authorization = await PlaybookAuthorizationFilter
            .AuthorizePlaybookRunAsync(http, playbookId, documentIds, parameters, cancellationToken)
            .ConfigureAwait(false);
        if (!authorization.IsAllowed || authorization.RunUserId is not { } runUserId)
        {
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, authorization, null);
        }

        // Task 061: the arguments 007's method validated against the playbook's declaration (typed when declared), for the run record.
        var validatedArguments = authorization.ArgumentCheck?.Arguments;

        // Condition 1: capture what the run acts with while the request is alive (principal, bearer header, trace id).
        var bearer = http.Request.Headers.Authorization.ToString();
        var callerOid = CallerResolution.ResolveObjectId(http.User);
        if (callerOid is null || !bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.UserContextRequired, null);
        }

        // Condition 5: the delegated downstream tokens, obtained while the request is still authenticated.
        if (!await PrewarmAsync(http, cancellationToken).ConfigureAwait(false))
        {
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.AuthUnavailable, authorization, null);
        }

        // Task 037a (D-037-engine): the analysis that holds the run's results, created as the caller by the route's own create
        // (IAnalysisStartAi), on the run's first document (007 refuses an empty list), BEFORE the run starts. A refused create starts
        // nothing. The id comes only from this create: no caller argument reaches PlaybookRunRequest.AnalysisId.
        if (documentIds.Length == 0)
        {
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, authorization, null);
        }

        // Task 037 review K-1: with AI off the engine is the null engine, so no run can start; answer Unavailable (what the launch would
        // end in) BEFORE the create, so no empty analysis is left behind. The engine is resolved as ReadAsCallerAsync resolves it.
        if (http.RequestServices?.GetService<IPlaybookOrchestrationService>() is NullPlaybookOrchestrationService)
        {
            _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, CorrelationId: {CorrelationId}",
                nameof(PlaybookRunStartOutcome.Unavailable), http.TraceIdentifier);
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.Unavailable, authorization, null);
        }

        var analysis = await _analyses
            .StartAsCallerAsync(http, AnalysisNameOf(_time.GetUtcNow()), documentIds[0], playbookId, cancellationToken)
            .ConfigureAwait(false);
        if (analysis is not { Outcome: AnalysisStartOutcome.Created, AnalysisId: { } analysisId })
        {
            _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, AnalysisOutcome: {AnalysisOutcome}, ReasonCode: {ReasonCode}, CorrelationId: {CorrelationId}",
                nameof(PlaybookRunStartOutcome.AnalysisRefused), analysis.Outcome, analysis.ReasonCode, http.TraceIdentifier);
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.AnalysisRefused, authorization, null, analysis);
        }

        // Task 037d (D-037-cleanup): from here the analysis exists. Every exit that is not the Started return stops the run (when there
        // is one) and then deletes this analysis as the caller, so a start that does not start leaves nothing behind.
        Launch? launch = null;
        var started = false;
        try
        {
            launch = new Launch(
                new PlaybookRunRequest
                {
                    PlaybookId = playbookId,
                    DocumentIds = documentIds,         // the exact instance authorized above
                    LoadDocument = true,               // #5051: the run loads the text; reading it here could outlast AcceptBudget
                    Parameters = parameters,           // the exact instance authorized above
                    Arguments = validatedArguments,    // task 061: the same arguments, as validated (the run record's v1 input context)
                    UserContext = userContext,         // the caller's focus text (task 038): in memory with the request only; never logged here
                    RunUserId = runUserId,             // 007's resolved caller, never Parameters["userId"]
                    StartedBy = PlaybookRunStartedBy.Person,
                    AnalysisId = analysisId,           // task 037a: the analysis created above for this caller, and nothing else
                },
                http.User,
                bearer,
                http.TraceIdentifier,
                callerOid,
                _time,
                _lifetime.ApplicationStopping);

            // Condition 4: no ExecutionContext flow, so the detached flow's accessor write never touches this request's holder.
            var detachedLaunch = launch;
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(() => RunDetachedAsync(detachedLaunch));
            }

            Guid? runId;
            try
            {
                runId = await launch.Accepted.Task.WaitAsync(PlaybookRunLimits.AcceptBudget, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new PlaybookRunStartResult(PlaybookRunStartOutcome.NotAccepted, authorization, null, analysis);
            }

            // A caller who went away before the run was reported to anyone throws out of the wait above; the finally stops the run, so a
            // retry never leaves two runs, and deletes the analysis. The run id missing from the table is Unavailable (the finally cleans up).
            if (runId is { } id && _runs.TryGetValue(id, out var run))
            {
                started = true;
                return new PlaybookRunStartResult(PlaybookRunStartOutcome.Started, authorization, run.Snapshot(), analysis);
            }

            return new PlaybookRunStartResult(PlaybookRunStartOutcome.Unavailable, authorization, null, analysis);
        }
        finally
        {
            if (!started)
            {
                // The run is stopped BEFORE its analysis is deleted (Abandon is idempotent and harmless when the run already ended).
                launch?.Abandon();
                await DeleteEmptyAnalysisAsync(http, analysisId).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Task 037d (D-037-cleanup): deletes the analysis THIS start created, as the caller (the caller's OBO <see cref="IDataverseUserClient"/>
    /// on the request's services; never an app-only delete, ADR-028 A10), because the start did not end <see cref="PlaybookRunStartOutcome.Started"/>
    /// and so nothing will ever fill it. Never throws and never changes the start's answer: a failed delete is logged (outcome code, correlation
    /// id, analysis id, error type or Dataverse error code only; never message text, ADR-015) and the analysis stays, which is the caller's own
    /// empty record. The delete runs on its own bounded token, never the caller's (which may be the cancelled one) and never unbounded.
    /// </summary>
    private async Task DeleteEmptyAnalysisAsync(HttpContext http, Guid analysisId)
    {
        try
        {
            var dataverse = http.RequestServices?.GetService<IDataverseUserClient>();
            if (dataverse is null)
            {
                _logger.LogWarning("Detached playbook run left an empty analysis - Outcome: {Outcome}, AnalysisId: {AnalysisId}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                    EmptyAnalysisDeleteFailedOutcome, analysisId, "ClientUnavailable", http.TraceIdentifier);
                return;
            }

            using var bound = new CancellationTokenSource(EmptyAnalysisDeleteBudget, _time);
            var deleted = await dataverse
                .DeleteAsync($"{PlaybookRunResultsReader.AnalysisEntitySet}({analysisId:D})", bound.Token)
                .ConfigureAwait(false);
            if (deleted is { IsSuccess: true })
            {
                _logger.LogInformation("Detached playbook run deleted its empty analysis - Outcome: {Outcome}, AnalysisId: {AnalysisId}, CorrelationId: {CorrelationId}",
                    EmptyAnalysisDeletedOutcome, analysisId, http.TraceIdentifier);
                return;
            }

            _logger.LogWarning("Detached playbook run left an empty analysis - Outcome: {Outcome}, AnalysisId: {AnalysisId}, ErrorCode: {ErrorCode}, CorrelationId: {CorrelationId}",
                EmptyAnalysisDeleteFailedOutcome, analysisId, deleted?.ErrorCode ?? "NoResponse", http.TraceIdentifier);
        }
        catch (Exception ex)
        {
            // The exception type only (the bounded token's own cancel included): a message is not ours to vouch for.
            _logger.LogWarning("Detached playbook run left an empty analysis - Outcome: {Outcome}, AnalysisId: {AnalysisId}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                EmptyAnalysisDeleteFailedOutcome, analysisId, ex.GetType().Name, http.TraceIdentifier);
        }
    }

    /// <inheritdoc />
    public async Task<PlaybookRunStartResult> StartBindingRunAsCallerAsync(
        HttpContext http,
        string bindingConsumerType,
        string bindingConsumerCode,
        string hostEntity,
        Guid recordId,
        RunArguments? arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingConsumerType);
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingConsumerCode);
        Prune();

        var callerOid = CallerResolution.ResolveObjectId(http.User);
        if (callerOid is null || CallerResolution.ResolveObjectIdGuid(http.User) is not { } callerKey)
        {
            return NotStarted(http, PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.UserContextRequired);
        }

        // AI off: the null engine stands for the whole AI surface; no Binding run can start (as StartReservedAsync answers it).
        var services = http.RequestServices;
        if (services?.GetService<IPlaybookOrchestrationService>() is null or NullPlaybookOrchestrationService
            || services.GetService<IConsumerRoutingService>() is not { } routing
            || services.GetService<ICodedWorkflowRegistry>() is not { } workflows
            || services.GetService<IOutputRouter>() is null)
        {
            return NotStarted(http, PlaybookRunStartOutcome.Unavailable, null);
        }

        // Condition 6 (row 1b): authorized first, inside the request. The Binding must be an enabled coded composite whose output is saved
        // onto the record (work product), with a registered workflow; the caller must hold Read AND Write on that record.
        var binding = await routing
            .ResolveBindingAsync(bindingConsumerType, bindingConsumerCode, context: null, environment: null, cancellationToken)
            .ConfigureAwait(false);
        if (binding is not { ActionKind: ActionKind.Coded, Disposition: BindingDisposition.WorkProduct, ActionId: not null }
            || string.IsNullOrWhiteSpace(binding.WorkflowClass)
            || workflows.GetWorkflow(binding.WorkflowClass) is null)
        {
            return NotStarted(http, PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.PlaybookUnavailable);
        }

        // Task 061 (FR-24a): the arguments against the Binding's declared input schema, before the record's rights are asked.
        var argumentCheck = RunArgumentValidator.Validate(
            DurableWorkflows.RunArgumentDeclarations.FromActionInputSchema(binding.InputSchemaJson, out _), arguments);
        if (!argumentCheck.IsValid)
        {
            _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, Argument: {Argument}, Problem: {Problem}, CorrelationId: {CorrelationId}",
                nameof(PlaybookRunAuthorizationOutcome.ArgumentsInvalid), argumentCheck.ArgumentName, argumentCheck.Problem, http.TraceIdentifier);
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.ArgumentsInvalid(argumentCheck), null);
        }

        if (!await CallerCanReadAndWriteAsync(http, hostEntity, recordId, cancellationToken).ConfigureAwait(false))
        {
            return NotStarted(http, PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.RecordAccessDenied);
        }

        // In-flight dedupe and condition 5's per-caller cap, both under the one gate: a running run of this subject answers AlreadyRunning;
        // a start of it still in flight is waited for (its run is in the table before its reservation is released); otherwise this start
        // reserves the subject and a cap slot. Per caller and per instance, like the cap.
        var subject = new SubjectKey(binding.BindingId, recordId);
        var reservation = (callerKey, subject);
        while (true)
        {
            Task<Guid?>? inFlight = null;
            TaskCompletionSource<Guid?>? mine = null;
            lock (_pendingGate)
            {
                if (FindRunning(callerOid, subject) is { } running)
                {
                    _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, RunId: {RunId}, CorrelationId: {CorrelationId}",
                        nameof(PlaybookRunStartOutcome.AlreadyRunning), running.RunId, http.TraceIdentifier);
                    return new PlaybookRunStartResult(PlaybookRunStartOutcome.AlreadyRunning, null, running.Snapshot());
                }

                if (_pendingSubjects.TryGetValue(reservation, out var pending))
                {
                    inFlight = pending.Task;
                }
                else
                {
                    _pendingStarts.TryGetValue(callerOid, out var reserved);
                    if (RunningCount(callerOid) + reserved >= PlaybookRunLimits.MaxConcurrentRunsPerCaller)
                    {
                        _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, CorrelationId: {CorrelationId}", RunLimitReasonCode, http.TraceIdentifier);
                        return new PlaybookRunStartResult(PlaybookRunStartOutcome.RunLimit, null, null);
                    }

                    _pendingStarts[callerOid] = reserved + 1;
                    mine = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pendingSubjects[reservation] = mine;
                }
            }

            if (mine is null)
            {
                // Never faults: the owner only ever sets a result. Then look again: its run (when it started) is in the table now.
                await inFlight!.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            Guid? startedRunId = null;
            try
            {
                var result = await StartBindingReservedAsync(http, binding, hostEntity, recordId, subject, callerOid, argumentCheck.Arguments!, cancellationToken)
                    .ConfigureAwait(false);
                startedRunId = result.Outcome == PlaybookRunStartOutcome.Started ? result.Run?.RunId : null;
                return result;
            }
            finally
            {
                // Released before the waiters wake, so a waiter never finds this reservation again.
                lock (_pendingGate)
                {
                    _pendingSubjects.Remove(reservation);
                }

                ReleaseStart(callerOid);
                mine.TrySetResult(startedRunId);
            }
        }
    }

    private PlaybookRunStartResult NotStarted(HttpContext http, PlaybookRunStartOutcome outcome, PlaybookRunAuthorization? authorization)
    {
        _logger.LogInformation("Detached playbook run not started - Outcome: {Outcome}, ReasonCode: {ReasonCode}, CorrelationId: {CorrelationId}",
            outcome, authorization?.ReasonCode, http.TraceIdentifier);
        return new PlaybookRunStartResult(outcome, authorization, null);
    }

    /// <summary>
    /// Task 032c: the caller's Read AND Write on the record, as Dataverse reports them for the caller (<see cref="CallerRecordAccessProbe"/>,
    /// called, not edited). The record's table must be one the BFF authorizes records of (the one map,
    /// <see cref="SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet"/>); anything else is refused. An unanswered probe is
    /// <see cref="AccessRights.None"/>: refused (fail closed).
    /// </summary>
    private static async Task<bool> CallerCanReadAndWriteAsync(HttpContext http, string hostEntity, Guid recordId, CancellationToken cancellationToken)
    {
        if (recordId == Guid.Empty
            || !SemanticSearchAuthorizationFilter.TryResolveAuthorizableEntitySet(hostEntity, out var entitySet)
            || http.RequestServices?.GetService<CallerRecordAccessProbe>() is not { } probe)
        {
            return false;
        }

        const AccessRights required = AccessRights.Read | AccessRights.Write;
        var rights = await probe
            .GetCallerRightsAsync(TokenHelper.ExtractBearerTokenOrNull(http), entitySet, recordId, cancellationToken)
            .ConfigureAwait(false);
        return (rights & required) == required;
    }

    /// <summary>The caller's Binding run of <paramref name="subject"/> still running in this process's run table (call under the gate).</summary>
    private DetachedRun? FindRunning(string callerOid, SubjectKey subject) =>
        _runs.Values.FirstOrDefault(r => r.Phase == PlaybookRunPhase.Running
                                         && r.Subject?.Key == subject
                                         && PlaybookRunRecordStore.IsSameOid(r.StartedByOid, callerOid));

    private async Task<PlaybookRunStartResult> StartBindingReservedAsync(
        HttpContext http,
        Binding binding,
        string hostEntity,
        Guid recordId,
        SubjectKey subject,
        string callerOid,
        RunArguments arguments,
        CancellationToken cancellationToken)
    {
        // Condition 1: capture what the run acts with while the request is alive (principal, bearer header, trace id, tenant).
        var bearer = http.Request.Headers.Authorization.ToString();
        var tenantId = TenantResolution.ResolveTenantId(http.User);
        if (!bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(tenantId))
        {
            return NotStarted(http, PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.UserContextRequired);
        }

        // Condition 5: the delegated downstream tokens, obtained while the request is still authenticated.
        if (!await PrewarmAsync(http, cancellationToken).ConfigureAwait(false))
        {
            return new PlaybookRunStartResult(PlaybookRunStartOutcome.AuthUnavailable, null, null);
        }

        // The caller's Dataverse user, for the run record's sprk_triggeredby (never a caller argument).
        var probe = http.RequestServices?.GetService<CallerRecordAccessProbe>();
        var systemUserId = probe is null
            ? null
            : await probe.GetCallerSystemUserIdAsync(TokenHelper.ExtractBearerTokenOrNull(http), cancellationToken).ConfigureAwait(false);
        if (systemUserId is not { } runUserId || runUserId == Guid.Empty)
        {
            return NotStarted(http, PlaybookRunStartOutcome.Refused, PlaybookRunAuthorization.RunUserUnresolved);
        }

        // The run is in the table before this start's reservation is released (the dedupe and the cap both rely on it).
        var run = new DetachedRun(
            Guid.NewGuid(), Guid.Empty, callerOid, _time.GetUtcNow(), analysisId: null, documentIds: [], new RunSubject(subject, hostEntity))
        {
            TenantId = tenantId,
        };
        _runs[run.RunId] = run;

        var launch = new Launch(null, http.User, bearer, http.TraceIdentifier, callerOid, _time, _lifetime.ApplicationStopping);
        var target = new BindingTarget(binding, hostEntity, recordId, runUserId, tenantId, arguments);

        // Condition 4: no ExecutionContext flow, so the detached flow's accessor write never touches this request's holder.
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(() => RunBindingDetachedAsync(launch, run, target));
        }

        _logger.LogInformation("Detached playbook run started - Outcome: {Outcome}, RunId: {RunId}, BindingId: {BindingId}, CorrelationId: {CorrelationId}",
            nameof(PlaybookRunStartOutcome.Started), run.RunId, binding.BindingId, http.TraceIdentifier);
        return new PlaybookRunStartResult(PlaybookRunStartOutcome.Started, null, run.Snapshot());
    }

    /// <summary>
    /// Task 032c, the detached body of a Binding run (row 1b): a new scope, THE detached context (<see cref="Detach"/>), the Binding's coded
    /// workflow with the record as its server-set host record, then the output router into an in-memory run session whose host is the
    /// record, so the work-product persister saves the envelope onto the record as the caller. The run record is written at the start and
    /// at the end (coded, the Binding and its Action, regarding the record). Never throws.
    /// </summary>
    private async Task RunBindingDetachedAsync(Launch launch, DetachedRun run, BindingTarget target)
    {
        var token = launch.Token;
        var started = _time.GetTimestamp();

        // Task 032 review: the scope is created inside the try (as row 1a's is), so a provider already disposed at shutdown still ends the
        // run, records its end where it can and disposes the launch. It lives until after the end record, which is written through it.
        AsyncServiceScope? scope = null;
        IServiceProvider? services = null;
        try
        {
            scope = _scopes.CreateAsyncScope();
            services = scope.Value.ServiceProvider;
            await WriteBindingRunRecordAsync(services, run, target, launch, PlaybookRunState.Running, completedAt: null, errorCode: null)
                .ConfigureAwait(false);

            var detached = Detach(services, launch);

            // Inside the suppressed flow: this sets a holder that belongs to the detached flow alone (condition 4).
            var accessor = services.GetService<IHttpContextAccessor>();
            if (accessor is not null)
            {
                accessor.HttpContext = detached;
            }

            try
            {
                var workflowClass = target.Binding.WorkflowClass!;
                var workflow = services.GetRequiredService<ICodedWorkflowRegistry>().GetWorkflow(workflowClass)
                    ?? throw new InvalidOperationException("The Binding's coded workflow is not registered.");
                var router = services.GetRequiredService<IOutputRouter>();

                // The run session: in memory, the caller's tenant, the record as its host; it exists only so the router's ledger and the
                // work-product leg have the host record. No owner oid: the router also writes the summary app-side into the session ledger
                // (Redis/Cosmos), as it does for every routed output; that entry has no owner and no route returns an owner-less session (#863).
                // The run record is the only app-only DATAVERSE write; the ledger entry is not a Dataverse write.
                var host = new ChatHostContext(target.HostEntity, target.RecordId.ToString("D"));
                var opened = _time.GetUtcNow();
                var session = new ChatSession(Guid.NewGuid().ToString("N"), target.TenantId, null, null, opened, opened, [], HostContext: host);

                // The Console's coded leg (SessionDispatchOrchestrator): the same context shape, the host record from the server-held host.
                var result = await workflow
                    .ExecuteAsync(
                        new CodedWorkflowContext
                        {
                            ArgumentsJson = target.Arguments.ToArgumentsJson(), // task 061: "{}" when the run takes none
                            UserId = null,
                            HostRecord = SessionDispatchOrchestrator.ToCodedHostRecord(host),
                        },
                        token)
                    .ConfigureAwait(false);

                // FR-04 (task 013): between the step and the save, the starter's cancel (recorded from any instance) drops the result:
                // nothing is saved, and the run ends Cancelled (the finally records it).
                if (await PlaybookRunRecordStore.IsCancelRequestedAsync(detached, run.RunId, _logger).ConfigureAwait(false))
                {
                    run.EndBinding(PlaybookRunPhase.Cancelled, CancelledReasonCode, _time.GetUtcNow());
                    return;
                }

                var output = SessionDispatchOrchestrator.SerializeWorkflowResult(result, workflowClass);

                string? saveFailure = null;
                try
                {
                    await router.RouteAsync(session, target.Binding, output, sourceRefs: null, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested && !IsAuthenticationFailure(ex))
                {
                    // The output was produced but not saved onto the record: the run completed, and says so (Unsaved on read).
                    saveFailure = PlaybookRunReasonCodes.SaveFailed;
                    _logger.LogWarning("Detached playbook run did not save its output - Outcome: {Outcome}, RunId: {RunId}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                        PlaybookRunReasonCodes.SaveFailed, run.RunId, ex.GetType().Name, launch.CorrelationId);
                }

                services.GetService<Sprk.Bff.Api.Telemetry.AiTelemetry>()?.RecordCapabilityInvocation(
                    target.TenantId,
                    userId: null,
                    entryPath: Sprk.Bff.Api.Telemetry.AiMeteringContext.EntryPathCoded,
                    capability: target.Binding.Ucid ?? target.Binding.ConsumerType,
                    outcome: saveFailure is null ? "success" : "failed");

                run.EndBinding(PlaybookRunPhase.Completed, saveFailure, _time.GetUtcNow());
            }
            finally
            {
                if (accessor is not null)
                {
                    accessor.HttpContext = null;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            var (phase, reason) = launch.CancellationReason();
            run.EndBinding(phase, reason, _time.GetUtcNow());
        }
        catch (Exception ex) when (IsAuthenticationFailure(ex))
        {
            // Fail closed: the run ends here. Nothing is retried, and never as the app.
            run.EndBinding(PlaybookRunPhase.Failed, AuthExpiredReasonCode, _time.GetUtcNow());
            _logger.LogWarning("Detached playbook run ended - Outcome: {Outcome}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                AuthExpiredReasonCode, ex.GetType().Name, launch.CorrelationId);
        }
        catch (Exception ex)
        {
            run.EndBinding(PlaybookRunPhase.Failed, FailedReasonCode, _time.GetUtcNow());

            // Task 032 review: the workflow's own leading code (e.g. matter-summary.narrate-action-missing) says which failure it was; that
            // token only, never the rest of the message (NFR-05: a message can carry names or claim values).
            _logger.LogWarning("Detached playbook run ended - Outcome: {Outcome}, ErrorType: {ErrorType}, FailureCode: {FailureCode}, CorrelationId: {CorrelationId}",
                FailedReasonCode, ex.GetType().Name, SafeFailureCodeOf(ex), launch.CorrelationId);
        }
        finally
        {
            // Condition 7: the run's end is on its record; the cap and a shutdown are recorded cancelled.
            var view = run.Snapshot();
            var recorded = view.Phase switch
            {
                PlaybookRunPhase.Completed => PlaybookRunState.Completed,
                PlaybookRunPhase.Failed when view.ReasonCode is TimeLimitReasonCode => PlaybookRunState.Cancelled,
                PlaybookRunPhase.Failed => PlaybookRunState.Failed,
                _ => PlaybookRunState.Cancelled,
            };
            await WriteBindingRunRecordAsync(services, run, target, launch, recorded, view.CompletedAt ?? _time.GetUtcNow(), view.ReasonCode)
                .ConfigureAwait(false);

            _logger.LogInformation("Detached playbook run finished - Outcome: {Outcome}, ReasonCode: {ReasonCode}, ElapsedMs: {ElapsedMs}, CorrelationId: {CorrelationId}",
                view.Phase.ToString(), view.ReasonCode, (long)_time.GetElapsedTime(started).TotalMilliseconds, launch.CorrelationId);
            launch.Dispose();

            if (scope is { } created)
            {
                try
                {
                    await created.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Detached playbook run scope not disposed - RunId: {RunId}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                        run.RunId, ex.GetType().Name, launch.CorrelationId);
                }
            }
        }
    }

    [GeneratedRegex(@"^([a-z-]+\.[a-z-]+):")]
    private static partial Regex SafeFailureCodeRegex();

    /// <summary>
    /// Task 032 review: the leading code a coded workflow puts first in its exception message (<c>matter-summary.narrate-action-missing:</c>),
    /// or <c>null</c> when the message does not start with one. Only the code is returned: the text after it is never logged (NFR-05).
    /// </summary>
    internal static string? SafeFailureCodeOf(Exception ex) =>
        SafeFailureCodeRegex().Match(ex.Message) is { Success: true } match ? match.Groups[1].Value : null;

    /// <summary>
    /// Task 032c: writes a Binding run's record (<see cref="PlaybookRunKind.Coded"/>, the Binding and its Action, regarding the record, the
    /// caller's Dataverse user). Bounded by its own token (the run's may be the cancelled one); never throws: a failed write is logged with
    /// the error type only and the run carries on. No <paramref name="services"/> (the run's scope could not be created) is a failed write.
    /// </summary>
    private async Task WriteBindingRunRecordAsync(
        IServiceProvider? services,
        DetachedRun run,
        BindingTarget target,
        Launch launch,
        PlaybookRunState state,
        DateTimeOffset? completedAt,
        string? errorCode)
    {
        try
        {
            var store = (services ?? throw new ObjectDisposedException("The run's service scope could not be created."))
                            .GetService<PlaybookRunRecordStore>()
                        ?? throw new InvalidOperationException("The run record store is not registered.");
            using var bound = new CancellationTokenSource(RunRecordWriteBudget, _time);
            await store.WriteRunAsync(
                new PlaybookRunRecord
                {
                    RunId = run.RunId,
                    Kind = PlaybookRunKind.Coded,
                    // FR-14 (task 030): the caller started it (row 1b), so it is a person's run and its row carries the caller as its starter.
                    TriggerSource = PlaybookRunTriggerSource.Person,
                    State = state,
                    StartedAt = run.StartedAt,
                    CompletedAt = completedAt,
                    ErrorCode = errorCode,
                    TriggeredBy = target.SystemUserId,
                    OnBehalfOf = target.SystemUserId, // FR-24a (task 062): the caller, the same verified user as the starter; never a request value
                    CorrelationId = launch.CorrelationId,
                    Regarding = new PlaybookRunRegarding(target.HostEntity, target.RecordId),
                    ActionId = target.Binding.ActionId,
                    BindingId = target.Binding.BindingId,
                    Arguments = target.Arguments, // task 061: sprk_inputcontextjson v1
                },
                bound.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Detached playbook run record not written - Outcome: {Outcome}, RunId: {RunId}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                RunRecordWriteFailedOutcome, run.RunId, ex.GetType().Name, launch.CorrelationId);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// FR-15 (spaarke-ai-platform-consolidation-r1 task 031): the run-row read rule for a STATUS read (the view is state, counts, timings,
    /// reason code and failure category; never output or free text). The starter reads their run as before (this process's run table, else
    /// the durable record), unchanged. Anyone else is answered from the durable record only, by the store's one read decision
    /// (the engine's status read, <see cref="PlaybookRunRecordStore.GetOwnedCodedRunAsync"/>, both at
    /// <see cref="PlaybookRunReadScope.Status"/>): the person the run acts on behalf of (<c>sprk_onbehalfofuser</c>, task 062), an
    /// administrator, or, for a run no person started, a caller who can open its document or
    /// record. Everyone else gets the unknown-run <c>null</c>, so REST and MCP answer the same caller the same way. The results read
    /// (<see cref="ReadResultsAsCallerAsync"/>) and cancel do not widen with it.
    /// </remarks>
    public Task<PlaybookRunView?> ReadAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken) =>
        ReadAsync(http, runId, RunReadMode.Status, cancellationToken);

    /// <summary>Who a runner read lets see a run (FR-15, task 031).</summary>
    private enum RunReadMode
    {
        /// <summary>
        /// The status: the starter, the person the run acts on behalf of (<c>sprk_onbehalfofuser</c>, task 062), an administrator, or a
        /// document or record reader of a run no person started.
        /// </summary>
        Status,

        /// <summary>
        /// What the run produced (the results read): the starter, the person the run acts on behalf of (<c>sprk_onbehalfofuser</c>, task 062)
        /// and administrators only.
        /// </summary>
        StarterOrAdmin,

        /// <summary>An action only the starter may take: cancel.</summary>
        StarterOnly,
    }

    /// <summary>The run as <paramref name="http"/>'s caller may see it in <paramref name="mode"/>, else <c>null</c> (the unknown-run answer).</summary>
    private async Task<PlaybookRunView?> ReadAsync(HttpContext http, Guid runId, RunReadMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var callerOid = CallerResolution.ResolveObjectId(http.User);
        if (callerOid is null || runId == Guid.Empty)
        {
            return null;
        }

        Prune();
        if (_runs.TryGetValue(runId, out var live))
        {
            if (PlaybookRunRecordStore.IsSameOid(live.StartedByOid, callerOid))
            {
                return live.Snapshot();
            }

            // Another caller: the same null as an unknown id for a starter-only action. A read goes on to the durable record, where the one
            // read decision answers it (FR-15), so an administrator reads a run whichever instance holds it.
            if (mode == RunReadMode.StarterOnly)
            {
                return null;
            }
        }

        // The engine's own status read, as GET /api/ai/playbooks/runs/{runId}: in memory, then the durable record by the read rule.
        var engine = http.RequestServices?.GetService<IPlaybookOrchestrationService>();
        if (engine is null)
        {
            return null;
        }

        var status = await engine.GetRunStatusAsync(runId, cancellationToken).ConfigureAwait(false);
        if (status is null)
        {
            // Task 032c: not an engine run the engine knows; a coded Binding run that left the run table answers from its own record.
            var scope = mode == RunReadMode.Status ? PlaybookRunReadScope.Status : PlaybookRunReadScope.Full;
            return await ReadStoredCodedRunAsync(http, runId, scope, cancellationToken).ConfigureAwait(false) is { } coded
                   && (mode != RunReadMode.StarterOnly || PlaybookRunRecordStore.IsSameOid(coded.StartedByOid, callerOid))
                ? ViewOf(coded)
                : null;
        }

        // The starter's run, as before. Anyone else only on the store's read decision for this caller (FR-15), never on a status the engine
        // did not decide that way: a document or record reader for the status only, the on-behalf-of person (task 062) and an administrator
        // for the results too, and nobody but
        // the starter for a starter-only action. (The engine's read is the status read, so a document reader's results read still costs its
        // one access check before it is refused here.)
        if (!PlaybookRunRecordStore.IsSameOid(status.StartedByOid, callerOid) && !NonStarterMay(mode, status.ReadGrant))
        {
            return null;
        }

        var metrics = status.Metrics;
        return new PlaybookRunView(
            status.RunId,
            status.PlaybookId,
            PhaseOf(status.State),
            status.State == PlaybookRunState.Completed ? 100 : null,
            metrics?.CompletedNodes ?? 0,
            metrics?.FailedNodes ?? 0,
            metrics?.SkippedNodes ?? 0,
            ReasonCode: status.State == PlaybookRunState.Failed && status.FailureCode == PlaybookRunReasonCodes.TimedOut ? PlaybookRunReasonCodes.TimedOut : null,
            status.StartedAt,
            status.CompletedAt,
            FromDurableRecord: true,
            FailureCategory: status.FailureCategory);
    }

    /// <summary>FR-15: whether a read decision for a caller who did not start the run lets them see it in <paramref name="mode"/>.</summary>
    private static bool NonStarterMay(RunReadMode mode, PlaybookRunReadGrant grant) => mode switch
    {
        // Task 063f: an on-behalf-of person at Status scope (OnBehalfOfStatus) reads the status only; StarterOrAdmin refuses it.
        RunReadMode.Status => grant is PlaybookRunReadGrant.OnBehalfOf or PlaybookRunReadGrant.OnBehalfOfStatus
            or PlaybookRunReadGrant.Admin or PlaybookRunReadGrant.SubjectReader,
        RunReadMode.StarterOrAdmin => grant is PlaybookRunReadGrant.OnBehalfOf or PlaybookRunReadGrant.Admin,
        _ => false,
    };

    /// <inheritdoc />
    /// <remarks>
    /// Task 013 (FR-04, #3658). The owner rule is the starter's only (ADR-008: the run the request names is checked before anything is
    /// written; another caller's run and an unknown id are the same <c>null</c>). FR-15 (task 031) widened the READ to administrators and
    /// document readers (status only), and task 062 to the on-behalf-of person; a cancel stays the starter's: <see cref="ReadAsync"/> in <see cref="RunReadMode.StarterOnly"/>. The stop is recorded in shared
    /// state only (<see cref="PlaybookRunRecordStore.RequestCancelAsync"/>), even for a run in this process's table, so one path serves every
    /// instance: the run's own execution path reads it between steps. Logs carry the outcome code, run id, phase and correlation id only.
    /// </remarks>
    public async Task<PlaybookRunCancelResult?> CancelAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);

        var run = await ReadAsync(http, runId, RunReadMode.StarterOnly, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            _logger.LogInformation("Playbook run cancel - Outcome: {Outcome}, RunId: {RunId}, CorrelationId: {CorrelationId}",
                CancelNotFoundOutcome, runId, http.TraceIdentifier);
            return null;
        }

        if (run.Phase != PlaybookRunPhase.Running)
        {
            _logger.LogInformation("Playbook run cancel - Outcome: {Outcome}, RunId: {RunId}, Phase: {Phase}, CorrelationId: {CorrelationId}",
                CancelNotRunningOutcome, runId, run.Phase.ToString(), http.TraceIdentifier);
            return new PlaybookRunCancelResult(false, run);
        }

        // The run reads its stop under its OWN principal's tenant. When this instance holds the run, that tenant is known: a run that
        // carries none, or another tenant than the caller's, would never see the stop, so the cancel is a fault, not "Cancelled".
        // (A run held by another instance is read from its durable status, which has no tenant: see the task 013 notes, Known limits.)
        if (_runs.TryGetValue(runId, out var live)
            && !string.Equals(live.TenantId, TenantResolution.ResolveTenantId(http.User), StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Playbook run cancel - Outcome: {Outcome}, RunId: {RunId}, Phase: {Phase}, CorrelationId: {CorrelationId}",
                CancelUnavailableOutcome, runId, run.Phase.ToString(), http.TraceIdentifier);
            throw new InvalidOperationException($"{CancelUnavailableOutcome}: the stop of run {runId:D} cannot reach the run's tenant.");
        }

        if (!await PlaybookRunRecordStore.RequestCancelAsync(http, runId, cancellationToken).ConfigureAwait(false))
        {
            // No tenant claim or no cache: the stop cannot reach the run. A fault, not "not running" (the host answers "could not cancel").
            _logger.LogWarning("Playbook run cancel - Outcome: {Outcome}, RunId: {RunId}, Phase: {Phase}, CorrelationId: {CorrelationId}",
                CancelUnavailableOutcome, runId, run.Phase.ToString(), http.TraceIdentifier);
            throw new InvalidOperationException($"{CancelUnavailableOutcome}: the stop of run {runId:D} could not be recorded.");
        }

        _logger.LogInformation("Playbook run cancel - Outcome: {Outcome}, RunId: {RunId}, Phase: {Phase}, CorrelationId: {CorrelationId}",
            CancelRequestedOutcome, runId, run.Phase.ToString(), http.TraceIdentifier);
        return new PlaybookRunCancelResult(true, run);
    }

    /// <inheritdoc />
    public async Task<PlaybookRunResults?> ReadResultsAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var callerOid = CallerResolution.ResolveObjectId(http.User);
        if (callerOid is null)
        {
            return null;
        }

        // FR-15 (task 031): results are what the run produced, so the starter, the on-behalf-of person (task 062) and administrators only; a document or record reader of a run
        // no person started gets its status (ReadAsCallerAsync), never this. (This process's run table, then the engine's durable read.)
        var run = await ReadAsync(http, runId, RunReadMode.StarterOrAdmin, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return null;
        }

        // The run's link to its results: the run table when the run is still in it, else the record's regarding columns, which the server
        // wrote at the start (task 037a). Checked again on the record by the same read decision at Full scope (FR-15), so a link is read only
        // for the starter, the on-behalf-of person or an administrator; the results themselves are then read as the caller.
        PlaybookRunLink? link;
        if (_runs.TryGetValue(runId, out var live) && PlaybookRunRecordStore.IsSameOid(live.StartedByOid, callerOid))
        {
            // Task 032c: a Binding run's results are its record's saved value.
            if (live.Subject is { } subject)
            {
                return await PlaybookRunResultsReader
                    .ReadRecordSubjectAsync(http, run, subject.Key.BindingId, subject.HostEntity, subject.Key.RecordId, this, cancellationToken)
                    .ConfigureAwait(false);
            }

            link = new PlaybookRunLink(
                live.AnalysisId is { } analysisId ? new PlaybookRunRegarding(PlaybookRunRecordStore.AnalysisEntity, analysisId) : null,
                live.DocumentIds);
        }
        else
        {
            var store = http.RequestServices?.GetService<PlaybookRunRecordStore>();
            link = store is null ? null : await store.GetOwnedRunLinkAsync(runId, http.User, cancellationToken).ConfigureAwait(false);
            if (link is null
                && await ReadStoredCodedRunAsync(http, runId, PlaybookRunReadScope.Full, cancellationToken).ConfigureAwait(false)
                    is { Regarding: { } regarding } coded)
            {
                return await PlaybookRunResultsReader
                    .ReadRecordSubjectAsync(http, run, coded.BindingId, regarding.EntityLogicalName, regarding.RecordId, this, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return link is null
            ? null
            : await PlaybookRunResultsReader.ReadAsync(http, run, link, this, _logger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 032c: a coded Binding run from its durable record, as the store's read decision lets the caller read it at
    /// <paramref name="scope"/> (FR-15, task 031: the starter, the on-behalf-of person (task 062), an administrator, or, for the status only, a reader of the record a run no
    /// person started worked on), or <c>null</c>. #3178: a run still
    /// Running past <see cref="PlaybookRunLimits.StaleRunningAfter"/> with no update (a restart interrupted it) reads timed out, by the same rule
    /// as the playbook runs' shared read (<see cref="StoredRunStaleness"/>).
    /// </summary>
    private async Task<StoredCodedRun?> ReadStoredCodedRunAsync(
        HttpContext http, Guid runId, PlaybookRunReadScope scope, CancellationToken cancellationToken)
    {
        if (http.RequestServices?.GetService<PlaybookRunRecordStore>() is not { } store
            || await store.GetOwnedCodedRunAsync(runId, http.User, scope, cancellationToken).ConfigureAwait(false) is not { } coded)
        {
            return null;
        }

        // FR-14 (task 030): the staleness limit follows the run's trigger source (a caller's Binding run: Person, 60 minutes).
        return await store.AsReportedAsync(coded, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Task 032c: a stored coded run (a Binding run, an intake run) as a view: one step, no playbook.</summary>
    private static PlaybookRunView ViewOf(StoredCodedRun coded) =>
        new(
            coded.RunId,
            Guid.Empty,
            PhaseOf(coded.State),
            coded.State == PlaybookRunState.Completed ? 100 : null,
            coded.State == PlaybookRunState.Completed ? 1 : 0,
            coded.State == PlaybookRunState.Failed ? 1 : 0,
            SkippedNodes: 0,
            coded.ErrorCode,
            coded.StartedAt,
            coded.CompletedAt,
            FromDurableRecord: true,
            FailureCategory: coded.State == PlaybookRunState.Failed ? PlaybookFailureCategories.FromCode(coded.ErrorCode) : null);

    /// <inheritdoc />
    public string? RunConsoleLink(HttpContext http, Guid? documentId) =>
        http?.RequestServices?.GetService<HandoffUrlBuilder>()?.BuildConsoleUrl(documentId);

    private static PlaybookRunPhase PhaseOf(PlaybookRunState state) => state switch
    {
        PlaybookRunState.Completed => PlaybookRunPhase.Completed,
        PlaybookRunState.Failed => PlaybookRunPhase.Failed,
        PlaybookRunState.Cancelled => PlaybookRunPhase.Cancelled,
        _ => PlaybookRunPhase.Running,
    };

    /// <summary>
    /// Obtains the caller's delegated Graph and Dataverse tokens through the existing factories while the request is authenticated, so
    /// the run's later exchanges are answered from the caches those factories already keep (MSAL's OBO cache, keyed by the assertion;
    /// the Graph Redis cache, whose TTL follows the token's expiry). Correctness rests on these caches, not on the caller's token staying
    /// valid: an exchange that misses them later fails closed. Any failure here refuses the start: a run that cannot act as the caller
    /// does not start.
    /// </summary>
    private async Task<bool> PrewarmAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var graph = http.RequestServices?.GetService<IGraphClientFactory>();
        var dataverse = http.RequestServices?.GetService<IDataverseUserClient>();
        if (graph is null || dataverse is null)
        {
            _logger.LogWarning("Detached playbook run not started - Outcome: {Outcome}, CorrelationId: {CorrelationId}", AuthUnavailableReasonCode, http.TraceIdentifier);
            return false;
        }

        try
        {
            await graph.ForUserAsync(http, cancellationToken).ConfigureAwait(false);
            var whoAmI = await dataverse.GetAsync("WhoAmI", cancellationToken).ConfigureAwait(false);
            if (!whoAmI.IsSuccess)
            {
                _logger.LogWarning("Detached playbook run not started - Outcome: {Outcome}, ErrorCode: {ErrorCode}, CorrelationId: {CorrelationId}",
                    AuthUnavailableReasonCode, whoAmI.ErrorCode, http.TraceIdentifier);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The exception type only: an MSAL or HTTP message is never logged here (it is not ours to vouch for).
            _logger.LogWarning("Detached playbook run not started - Outcome: {Outcome}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                AuthUnavailableReasonCode, ex.GetType().Name, http.TraceIdentifier);
            return false;
        }
    }

    /// <summary>The detached body: a new scope, a detached HttpContext, the engine's person-run entry, drained to the end. Never throws.</summary>
    private async Task RunDetachedAsync(Launch launch)
    {
        DetachedRun? run = null;
        var token = launch.Token;
        var started = _time.GetTimestamp();
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var request = launch.Request!;
            var detached = Detach(scope.ServiceProvider, launch);

            // Inside the suppressed flow: this sets a holder that belongs to the detached flow alone (condition 4).
            var accessor = scope.ServiceProvider.GetService<IHttpContextAccessor>();
            if (accessor is not null)
            {
                accessor.HttpContext = detached;
            }

            try
            {
                // Task 037a: this scope's run records are regarding the analysis the start created (037-decisions §4: the analysis wins
                // over a record parameter). The store is scoped, so the link stays with this run.
                if (request.AnalysisId is { } analysisId)
                {
                    scope.ServiceProvider.GetService<PlaybookRunRecordStore>()?.LinkRunsToAnalysis(analysisId);
                }

                var engine = scope.ServiceProvider.GetRequiredService<IPlaybookOrchestrationService>();
                await foreach (var evt in engine.ExecuteAsync(request, detached, token).ConfigureAwait(false))
                {
                    run ??= Register(evt, launch);
                    run.Apply(evt, _time.GetUtcNow());
                    launch.Accepted.TrySetResult(run.RunId);
                }

                if (token.IsCancellationRequested)
                {
                    // The engine ended the stream itself on our token (RunCancelled, no exception): say which stop it was.
                    var (phase, reason) = launch.CancellationReason();
                    run?.End(phase, reason, _time.GetUtcNow(), overrideCancelled: true);
                }
                else if (run is { Phase: PlaybookRunPhase.Cancelled, ReasonCode: null })
                {
                    // FR-04 (task 013): a RunCancelled our token did not cause is the starter's cancel, which the engine read between
                    // steps from the shared stop (CancelAsCallerAsync, on this instance or another).
                    run.End(PlaybookRunPhase.Cancelled, CancelledReasonCode, _time.GetUtcNow(), overrideCancelled: true);
                }
                else
                {
                    // A stream that ended with no terminal event is not a completed run.
                    run?.End(PlaybookRunPhase.Failed, FailedReasonCode, _time.GetUtcNow(), overrideCancelled: false);
                }
            }
            finally
            {
                if (accessor is not null)
                {
                    accessor.HttpContext = null;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            var (phase, reason) = launch.CancellationReason();
            run?.End(phase, reason, _time.GetUtcNow(), overrideCancelled: true);
        }
        catch (Exception ex) when (IsAuthenticationFailure(ex))
        {
            // Fail closed: the run ends here. Nothing is retried, and never as the app.
            run?.End(PlaybookRunPhase.Failed, AuthExpiredReasonCode, _time.GetUtcNow(), overrideCancelled: true);
            _logger.LogWarning("Detached playbook run ended - Outcome: {Outcome}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                AuthExpiredReasonCode, ex.GetType().Name, launch.CorrelationId);
        }
        catch (Exception ex)
        {
            run?.End(PlaybookRunPhase.Failed, FailedReasonCode, _time.GetUtcNow(), overrideCancelled: true);
            _logger.LogWarning("Detached playbook run ended - Outcome: {Outcome}, ErrorType: {ErrorType}, CorrelationId: {CorrelationId}",
                FailedReasonCode, ex.GetType().Name, launch.CorrelationId);
        }
        finally
        {
            // A run that ended before the engine named it is reported to the waiting start as "no run".
            launch.Accepted.TrySetResult(run?.RunId);
            _logger.LogInformation("Detached playbook run finished - Outcome: {Outcome}, ReasonCode: {ReasonCode}, ElapsedMs: {ElapsedMs}, CorrelationId: {CorrelationId}",
                run?.Phase.ToString() ?? "NotStarted", run?.ReasonCode, (long)_time.GetElapsedTime(started).TotalMilliseconds, launch.CorrelationId);
            launch.Dispose();
        }
    }

    /// <summary>The caller's runs still running in this process's run table (the same oid key as <c>StartedByOid</c>).</summary>
    private int RunningCount(string callerOid) =>
        _runs.Values.Count(r => r.Phase == PlaybookRunPhase.Running && PlaybookRunRecordStore.IsSameOid(r.StartedByOid, callerOid));

    private DetachedRun Register(PlaybookStreamEvent first, Launch launch)
    {
        var run = new DetachedRun(
            first.RunId, first.PlaybookId, launch.CallerOid, _time.GetUtcNow(), launch.Request!.AnalysisId, launch.Request.DocumentIds)
        {
            TenantId = TenantResolution.ResolveTenantId(launch.User),
        };
        _runs[run.RunId] = run;
        return run;
    }

    /// <summary>
    /// THE detached <see cref="HttpContext"/> (condition 2): the only one production code builds outside the ratchet baseline, for both
    /// rows. A new scope's services, the caller's principal, the caller's bearer header (memory only, condition 3), the start's trace id,
    /// and the run's own token (never the request's).
    /// </summary>
    private static DefaultHttpContext Detach(IServiceProvider services, Launch launch)
    {
        var detached = new DefaultHttpContext
        {
            RequestServices = services,
            User = launch.User,
            TraceIdentifier = launch.CorrelationId,
            RequestAborted = launch.Token,
        };
        detached.Request.Headers.Authorization = launch.Bearer;
        return detached;
    }

    /// <summary>Drops finished runs older than <see cref="Retention"/> (and any entry older than the cap plus that), lazily, on use.</summary>
    private void Prune()
    {
        var now = _time.GetUtcNow();
        foreach (var (id, run) in _runs)
        {
            if (run.IsExpired(now))
            {
                _runs.TryRemove(id, out _);
            }
        }
    }

    /// <summary>
    /// An authentication failure: MSAL needs the user (consent, Conditional Access, claims challenge, an expired or revoked grant), or
    /// Entra refused the assertion (AADSTS500133, expired), anywhere in the exception chain.
    /// </summary>
    internal static bool IsAuthenticationFailure(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case MsalUiRequiredException:
                    return true;

                // Task 032 review: the caller's Dataverse client reports the same MSAL failures as data (OboExchangeFailed); a reader that
                // fails closed on one throws this, with the client's own classification (the caller's grant, or Entra's policy).
                case DataverseCallerTokenException { NeedsTheCaller: true }:
                    return true;
                case MsalServiceException service when !string.IsNullOrEmpty(service.Claims)
                                                      || string.Equals(service.ErrorCode, "invalid_grant", StringComparison.Ordinal)
                                                      || service.Message.Contains("AADSTS500133", StringComparison.Ordinal):
                    return true;
            }
        }

        return false;
    }

    /// <summary>Task 032c: the in-flight dedupe key of a Binding run: the Binding row and the record (per caller, per instance).</summary>
    internal readonly record struct SubjectKey(Guid BindingId, Guid RecordId);

    /// <summary>Task 032c: a Binding run's subject: its key and the record's table (logical name).</summary>
    internal sealed record RunSubject(SubjectKey Key, string HostEntity);

    /// <summary>
    /// Task 032c: what a Binding run acts with, fixed inside the request at its start: the exact Binding row authorized, the record, the
    /// caller's Dataverse user (the run record's <c>sprk_triggeredby</c>) and the caller's tenant (the run session's).
    /// </summary>
    private sealed record BindingTarget(Binding Binding, string HostEntity, Guid RecordId, Guid SystemUserId, string TenantId, RunArguments Arguments);

    /// <summary>What one start hands its detached flow, and the three ways the run can be stopped.</summary>
    private sealed class Launch : IDisposable
    {
        private readonly CancellationTokenSource _abandon = new();
        private readonly CancellationTokenSource _cap;
        private readonly CancellationToken _stopping;
        private readonly CancellationTokenSource _linked;

        public Launch(
            PlaybookRunRequest? request,
            ClaimsPrincipal user,
            string bearer,
            string correlationId,
            string callerOid,
            TimeProvider time,
            CancellationToken stopping)
        {
            Request = request;
            User = user;
            Bearer = bearer;
            CorrelationId = correlationId;
            CallerOid = callerOid;
            _stopping = stopping;
            _cap = new CancellationTokenSource(PlaybookRunLimits.MaxRunDuration, time);
            _linked = CancellationTokenSource.CreateLinkedTokenSource(_abandon.Token, _cap.Token, stopping);
        }

        /// <summary>The engine run's request (row 1a); <c>null</c> for a Binding run (row 1b), whose target travels with the run itself.</summary>
        public PlaybookRunRequest? Request { get; }

        public ClaimsPrincipal User { get; }

        /// <summary>The caller's Authorization header: memory only, on the detached context; never logged or stored.</summary>
        public string Bearer { get; }

        public string CorrelationId { get; }

        public string CallerOid { get; }

        public CancellationToken Token => _linked.Token;

        public TaskCompletionSource<Guid?> Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Abandon()
        {
            try
            {
                _abandon.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The run already ended.
            }
        }

        /// <summary>Why the run's token was cancelled: shutdown first, then the cap, else the start gave up on it.</summary>
        public (PlaybookRunPhase Phase, string Reason) CancellationReason() =>
            _stopping.IsCancellationRequested ? (PlaybookRunPhase.Cancelled, HostStoppingReasonCode)
            : _cap.IsCancellationRequested ? (PlaybookRunPhase.Failed, TimeLimitReasonCode)
            : (PlaybookRunPhase.Cancelled, NotAcceptedReasonCode);

        public void Dispose()
        {
            _linked.Dispose();
            _cap.Dispose();
            _abandon.Dispose();
        }
    }

    /// <summary>
    /// One run in this process's run table: counts, state and identifiers only (ADR-015), guarded by one lock. Task 037b: the analysis the
    /// start created and the run's document ids, so a run still in this table is linked to its results without a record read.
    /// </summary>
    private sealed class DetachedRun
    {
        private readonly object _gate = new();
        private int _nodeCount;
        private int _completed;
        private int _failed;
        private int _skipped;
        private DateTimeOffset? _completedAt;

        public DetachedRun(
            Guid runId, Guid playbookId, string startedByOid, DateTimeOffset startedAt, Guid? analysisId, Guid[] documentIds, RunSubject? subject = null)
        {
            RunId = runId;
            PlaybookId = playbookId;
            StartedByOid = startedByOid;
            StartedAt = startedAt;
            AnalysisId = analysisId;
            DocumentIds = documentIds;
            Subject = subject;
        }

        /// <summary>Task 032c: a Binding run's subject (its Binding and record), the in-flight dedupe key; <c>null</c> for an engine run.</summary>
        public RunSubject? Subject { get; }

        /// <summary>Task 037b: the analysis the start created for this run (server-set, never a caller argument).</summary>
        public Guid? AnalysisId { get; }

        /// <summary>Task 037b: the document ids the run was authorized and started on.</summary>
        public Guid[] DocumentIds { get; }

        public Guid RunId { get; }

        public Guid PlaybookId { get; }

        public string StartedByOid { get; }

        /// <summary>
        /// Task 013: the tenant of the principal the run acts as (null when it carries none). The run reads its starter's stop under this
        /// tenant, so a cancel recorded under another tenant (or for a run with none) would never reach it.
        /// </summary>
        public string? TenantId { get; init; }

        public DateTimeOffset StartedAt { get; }

        public PlaybookRunPhase Phase { get; private set; } = PlaybookRunPhase.Running;

        public string? ReasonCode { get; private set; }

        /// <summary>#3615: the run record's failure code the engine reported on its run-failed event (carries the failing node's code).</summary>
        private string? _failureCode;

        public void Apply(PlaybookStreamEvent evt, DateTimeOffset now)
        {
            lock (_gate)
            {
                switch (evt.Type)
                {
                    case PlaybookEventType.RunStarted:
                        _nodeCount = evt.Metrics?.TotalNodes ?? 0;
                        break;
                    case PlaybookEventType.NodeCompleted:
                        _completed++;
                        break;
                    case PlaybookEventType.NodeFailed:
                        _failed++;
                        break;
                    case PlaybookEventType.NodeSkipped:
                        _skipped++;
                        break;
                    case PlaybookEventType.RunCompleted:
                        TakeMetrics(evt.Metrics);
                        Finish(PlaybookRunPhase.Completed, null, now);
                        break;
                    case PlaybookEventType.RunFailed:
                        TakeMetrics(evt.Metrics);
                        _failureCode = evt.FailureCode;
                        Finish(PlaybookRunPhase.Failed, string.IsNullOrEmpty(evt.ErrorCode) ? FailedReasonCode : evt.ErrorCode, now);
                        break;
                    case PlaybookEventType.RunCancelled:
                        Finish(PlaybookRunPhase.Cancelled, null, now);
                        break;
                }
            }
        }

        /// <summary>
        /// Ends a run that is still running. <paramref name="overrideCancelled"/> also re-labels a run the engine reported cancelled
        /// without a reason (our own token stopped it: the cap, a shutdown, or an abandoned start).
        /// </summary>
        public void End(PlaybookRunPhase phase, string reason, DateTimeOffset now, bool overrideCancelled)
        {
            lock (_gate)
            {
                if (Phase == PlaybookRunPhase.Running || (overrideCancelled && Phase == PlaybookRunPhase.Cancelled && ReasonCode is null))
                {
                    Finish(phase, reason, now);
                }
            }
        }

        /// <summary>
        /// Task 032c: ends a Binding run that is still running, counted as its one step (the coded Action): completed or failed. A cancelled
        /// run counts neither.
        /// </summary>
        public void EndBinding(PlaybookRunPhase phase, string? reason, DateTimeOffset now)
        {
            lock (_gate)
            {
                if (Phase != PlaybookRunPhase.Running)
                {
                    return;
                }

                _nodeCount = 1;
                _completed = phase == PlaybookRunPhase.Completed ? 1 : 0;
                _failed = phase == PlaybookRunPhase.Failed ? 1 : 0;
                Finish(phase, reason, now);
            }
        }

        public bool IsExpired(DateTimeOffset now)
        {
            lock (_gate)
            {
                return _completedAt is { } done
                    ? now - done > Retention
                    : now - StartedAt > PlaybookRunLimits.MaxRunDuration + Retention;
            }
        }

        public PlaybookRunView Snapshot()
        {
            lock (_gate)
            {
                int? progress = Phase == PlaybookRunPhase.Completed
                    ? 100
                    : _nodeCount > 0 ? Math.Min(99, (_completed + _failed + _skipped) * 100 / _nodeCount) : null;
                return new PlaybookRunView(
                    RunId, PlaybookId, Phase, progress, _completed, _failed, _skipped, ReasonCode, StartedAt, _completedAt, FromDurableRecord: false,
                    // Task 013: a cancel the starter asked for is not a failure, so it has no category.
                    FailureCategory: Phase == PlaybookRunPhase.Failed
                                     || (Phase == PlaybookRunPhase.Cancelled && ReasonCode is not null and not CancelledReasonCode)
                        ? PlaybookFailureCategories.FromCode(_failureCode ?? ReasonCode)
                        : null);
            }
        }

        private void TakeMetrics(PlaybookRunMetrics? metrics)
        {
            if (metrics is null)
            {
                return;
            }

            _completed = metrics.CompletedNodes;
            _failed = metrics.FailedNodes;
            _skipped = metrics.SkippedNodes;
        }

        private void Finish(PlaybookRunPhase phase, string? reason, DateTimeOffset now)
        {
            Phase = phase;
            ReasonCode = reason;
            _completedAt = now;
        }
    }
}
