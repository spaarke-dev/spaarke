using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Events;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

namespace Sprk.Bff.Api.Api.Rules;

// The Closures area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 409a adds its routes; FR-19, FR-23, design 8.7):
//   POST /api/rules/tasks/{taskId}/close   quick-close one engine Task with a catalog outcome; closes its firstCompletes siblings by block in the
//                                          same all-or-nothing write and records the Task type's completion Action (task 403's keyed claim).
//   POST /api/rules/tasks/{taskId}/close/preview what that close would bring, from the checks of a close with a list; writes nothing (task 408b-2; same filters).
//   POST /api/rules/tasks/close-bulk       quick-close up to Rules:Closures:BulkCap Tasks (default 200), each authorized and answered on its own.
//   POST /api/rules/tasks/{taskId}/confirm confirm a held Confirm-gated item into its Task from its run's stored plan (task 409b, design D2; same filters).
// Authorization (ADR-008, ADR-003; notes/task-409-closure-endpoints.md): the /api/rules group requires sign-in (401). Then, all AS THE CALLER and all
// failing closed:
//   1. internal callers only (every route): task 422's filter, shared (RequireInternalCallerAsync; uac-r2 409a Q4): the one externality definition
//      (CallerExternality.ClassifyCallerAsync): a contact, a flagged sprk_isexternal or an unresolvable caller is a 403, and so is a lookup fault or
//      timeout. It publishes the caller's systemuserid (the closer).
//   2. close, its preview and confirm: RecordRouteAccessAuthorizationFilter("write", sprk_events, taskId): no Read, an absent row or a probe fault (a timeout included) is the
//      uniform 404; Read without Write is a 403.
//      close-bulk: the SAME decision (RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync) per item in the handler: no Read is that item's
//      notFound, Read without Write its forbidden; a refused item is never written, and the others go on.
//   3. a close that would also close firstCompletes siblings needs the caller's Write on each of them too (the same decision); one refusal or fault
//      writes nothing (403 rules.closure.sibling_not_writable, naming no sibling).
//   4. a close (single, bulk item, or a repeat) and a confirm need the caller's Read and Write on the row's source Action (the same decision; task
//      409c), asked before the origin check, the right seam and any write; an absent Action, no Read, no Write or a fault is one 403
//      rules.closure.source_action_not_writable, naming no Action. A bulk close remembers a refusal (never an allow) per Action for the request.
// The service then confirms the right, app-only and before any write (ClosureRight, task 408b B1): the one stamped on the row itself must be trusted (503
// rules.closure.right_unavailable), be its source Action's too (422 rules.closure.right_link_mismatch, or rules.closure.source_action_unproven when that Action
// cannot be verified and does not say which Action it came from; both whatever right the body names) and be the body's (the uniform 404). Errors are ProblemDetails with a
// stable errorCode (ADR-019); logs carry ids and codes only (ADR-015).
public static partial class RulesEndpoints
{
    /// <summary><c>sprk_event</c>'s entity SET: the Task and its siblings are rows of it.</summary>
    internal const string ClosureTaskEventSet = "sprk_events";

    /// <summary>The operation asked of the caller on each row a close writes.</summary>
    internal const string ClosureWriteOperation = "write";

    /// <summary>
    /// The closer: the internal caller's <c>systemuserid</c>, published by the shared internal-caller filter (<see cref="RequireInternalCallerAsync"/>,
    /// task 422's, uac-r2 409a Q4) under <see cref="InternalCallerItemKey"/>.
    /// </summary>
    internal static object CloserItemKey => InternalCallerItemKey;

    static partial void RegisterClosuresRoutes(RouteGroupBuilder group)
    {
        group.MapPost("/tasks/{taskId:guid}/close", CloseTask)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ClosureWriteOperation, ClosureTaskEventSet, "taskId")
            .WithName("CloseRulesTask")
            .WithSummary("Quick-close an engine Task with a catalog outcome")
            .WithDescription("Internal users only; the caller needs Write on the Task, Read and Write on the Action the Task was raised by, and Write on every sibling the close closes by block, all asked as the caller. Records the outcome, the status and the closer in one write, closes firstCompletes siblings as Closed by block, and records the Task type's completion Action once. Closing again with the same outcome retries the completion (a 503, or a 409 rules.closure.finish_changed: the Task may be closed); a completion refused for good is a 422 rules.closure.completion_refused; another outcome on a closed Task is a 409. A Task that no longer names its Action (deleted or removed) is a 422 rules.closure.source_action_deleted; nothing is written. A Task and an Action that are not about the same right are a 422 rules.closure.right_link_mismatch; nothing is written. An Action that no longer names the Action it came from and cannot be verified is a 422 rules.closure.source_action_unproven; nothing is written. A write that ended without an answer is a 503 rules.closure.close_unconfirmed; the same close again finds out and never closes the Task twice. While renewals are switched on, a renewal due or grace Task is closed as Completed with a completedDate, the date the period was paid (400 rules.closure.completed_date_required without one). A request that names Tasks in leaveOut is a 422 rules.closure.leave_out_not_available; where leaveOut is taken, one for a Task that is closed already with the same outcome is a 409 rules.closure.leave_out_already_closed and changes nothing.")
            .Produces<TaskCloseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/tasks/{taskId:guid}/close/preview", PreviewClose)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ClosureWriteOperation, ClosureTaskEventSet, "taskId")
            .WithName("PreviewRulesTaskClose")
            .WithSummary("What closing an engine Task would bring")
            .WithDescription("Internal users only; the caller needs what a close with leaveOut needs: Write on the Task, Read and Write on the Action the Task was raised by, Write on the right, and Write on every sibling the close closes by block. Writes nothing. Body: outcome, rightId and completedDate, as the close takes them. 200: the plan of the Action that the close would record, made now from what the caller can read, in the form of the review queue's preview (tasks, stays, laterTasks, unavailableFacts); empty when the outcome records no Action. canLeaveOut false: leaveOut is refused here. A close names in leaveOut the taskId and dueDate of this answer, with the same outcome and completedDate."
                + $" 409 {ClosureCodes.AlreadyClosed} for a closed Task and {ClosureCodes.LeaveOutTooLate} when its next steps are recorded already, 400 {ClosureCodes.LeaveOutNotAccepted} for a renewal task or a notice, 503 {ClosureCodes.LeaveOutUnavailable} when the plan cannot be made now; the other refusals are those of the close.")
            .Produces<TaskChoicePreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/tasks/close-bulk", CloseTasksInBulk)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .WithName("CloseRulesTasksInBulk")
            .WithSummary("Quick-close many engine Tasks, each authorized and answered on its own")
            .WithDescription("Internal users only; at most Rules:Closures:BulkCap items (400 over it). Each item needs the caller's Write on its Task and Read and Write on the Action the Task was raised by, asked as the caller: a Task the caller cannot read is that item's notFound; a Task they can read but not write, or an Action they cannot change, is its forbidden; none of these is written. A decision task is refused (400 for that item). The other items are closed as the single close does. An item with leaveOut is not closed: a 400 rules.closure.leave_out_not_accepted for that item, after its access checks.")
            .Produces<TaskBulkCloseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/tasks/{taskId:guid}/confirm", ConfirmTask)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ClosureWriteOperation, ClosureTaskEventSet, "taskId")
            .WithName("ConfirmRulesTask")
            .WithSummary("Confirm a held Confirm-gated item into its Task")
            .WithDescription("Internal users only; the caller needs Write on the item and Read and Write on the Action the item was raised by, asked as the caller. Turns a Pending Confirm: item into the Task its rules run's stored plan describes, in one write, and records who confirmed it. Confirming again is a 200 no-op that creates nothing twice. An item and an Action that are not about the same right are a 422 rules.closure.right_link_mismatch. An Action that no longer names the Action it came from and cannot be verified is a 422 rules.closure.source_action_unproven. A run that did not store its plan is a 409 (fails closed); the values come from the stored plan, never from the request. An item of a renewal period needs the version the caller was looking at (400 rules.renewal.version_required); any other item may name it. An item that is at another version is a 409 rules.renewal.item_updated with its new version and dates. An item whose renewal plan is out of date is a 409 rules.renewal.item_out_of_date, one whose right was reinstated after its period a 409 rules.renewal.held_item_not_needed, and a period that already has the Task a 409 rules.renewal.period_task_exists or rules.renewal.period_task_unproven. A request with leaveOut is a 400 rules.closure.leave_out_not_accepted.")
            .Produces<TaskConfirmResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> ConfirmTask(Guid taskId, [FromBody] TaskConfirmRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } confirmer)
            return CloserUnknown(http);
        if (!TryResolveClosures(http, out var service))
            return ClosureProblem(new ClosureRefusal(StatusCodes.Status503ServiceUnavailable, ClosureCodes.NotConfigured, "The rules engine is not configured in this environment."), http);

        var result = await service.ConfirmAsync(taskId, body, await ClosureCallerAsync(http, confirmer, ct), ct);
        return result.Value is { } confirmed ? Results.Ok(confirmed) : ClosureProblem(result.Refusal!, http);
    }

    internal static async Task<IResult> CloseTask(Guid taskId, [FromBody] TaskCloseRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } closer)
            return CloserUnknown(http);
        if (!TryResolveClosures(http, out var service))
            return ClosureProblem(new ClosureRefusal(StatusCodes.Status503ServiceUnavailable, ClosureCodes.NotConfigured, "The rules engine is not configured in this environment."), http);

        var caller = await ClosureCallerAsync(http, closer, ct);
        var result = await service.CloseAsync(taskId, body, caller, bulk: false, http.TraceIdentifier, ct);
        return result.Value is { } closed ? Results.Ok(closed) : ClosureProblem(result.Refusal!, http);
    }

    internal static async Task<IResult> PreviewClose(Guid taskId, [FromBody] TaskClosePreviewRequest? body, HttpContext http, CancellationToken ct)
    {
        if (Closer(http) is not { } closer)
            return CloserUnknown(http);
        if (!TryResolveClosures(http, out var service))
            return ClosureProblem(new ClosureRefusal(StatusCodes.Status503ServiceUnavailable, ClosureCodes.NotConfigured, "The rules engine is not configured in this environment."), http);

        var (refusal, preview) = await service.PreviewAsync(taskId, body, await ClosureCallerAsync(http, closer, ct), ct);
        return preview is not null ? Results.Ok(preview) : ClosureProblem(refusal!, http);
    }

    /// <summary>
    /// How long one bulk item may take up to its write; from there the close has its own limit (<see cref="ClosureService.DefaultAfterWriteLimit"/>).
    /// </summary>
    private static readonly TimeSpan BulkItemLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The bulk close. Each item's Task is authorized AS THE CALLER here, with the route filter's own decision
    /// (<see cref="RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync"/> over <see cref="CallerRecordAccessProbe"/>), before the item is
    /// closed; an item that is refused is answered and never written, and the others go on (no all-or-nothing).
    /// </summary>
    internal static async Task<IResult> CloseTasksInBulk(
        [FromBody] TaskBulkCloseRequest? body, HttpContext http, IOptions<ClosureOptions> options, CancellationToken ct)
    {
        if (Closer(http) is not { } closer)
            return CloserUnknown(http);

        var items = body?.Items;
        if (items is null || items.Count == 0 || items.Any(i => i is null || i.TaskId is not { } id || id == Guid.Empty)
            || items.Select(i => i.TaskId).Distinct().Count() != items.Count)
        {
            return ClosureProblem(new ClosureRefusal(StatusCodes.Status400BadRequest, ClosureCodes.InvalidRequest, "The request needs one item per Task, each naming its taskId once."), http);
        }

        var cap = options.Value.BulkCap;
        if (items.Count > cap)
            return ClosureProblem(new ClosureRefusal(StatusCodes.Status400BadRequest, ClosureCodes.BulkOverCap, $"A bulk close names at most {cap} tasks."), http);

        if (!TryResolveClosures(http, out var service))
            return ClosureProblem(new ClosureRefusal(StatusCodes.Status503ServiceUnavailable, ClosureCodes.NotConfigured, "The rules engine is not configured in this environment."), http);

        var probe = http.RequestServices.GetRequiredService<CallerRecordAccessProbe>();
        var logger = http.RequestServices.GetService<ILogger<RecordRouteAccessAuthorizationFilter>>();
        var caller = await ClosureCallerAsync(http, closer, ct);
        var results = new List<TaskBulkCloseItemResult>(items.Count);
        foreach (var item in items)
        {
            // Task 405b (uac-r2 item 7): a cancelled request stops before the NEXT Task, never in the middle of one, so an item runs on its own bounded token.
            ct.ThrowIfCancellationRequested();
            using var itemLimit = new CancellationTokenSource(BulkItemLimit);
            var taskId = item.TaskId!.Value;
            try
            {
                results.Add(await CloseBulkItemAsync(http, probe, logger, service, caller, item, taskId, itemLimit.Token));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // uac-r2 409a F2: a fault answers this item (503) and the others go on; the earlier items' closes stand, each its own write.
                http.RequestServices.GetService<ILogger<ClosureService>>()?
                    .LogError("[RULES-CLOSE] Bulk item {TaskId} faulted ({ExceptionType}); the other items go on.", taskId, ex.GetType().Name);
                results.Add(new TaskBulkCloseItemResult(taskId, "failed", StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable, null));
            }
        }

        var succeeded = results.Count(r => r.Result == "succeeded");
        return Results.Ok(new TaskBulkCloseResponse(results, succeeded, results.Count - succeeded));
    }

    /// <summary>One bulk item: the caller's Write on its Task (the route filter's own decision), then the close.</summary>
    private static async Task<TaskBulkCloseItemResult> CloseBulkItemAsync(
        HttpContext http, CallerRecordAccessProbe probe, ILogger<RecordRouteAccessAuthorizationFilter>? logger, ClosureService service, ClosureCaller caller,
        TaskBulkCloseItem item, Guid taskId, CancellationToken ct)
    {
        var access = await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(
            http, probe, ClosureWriteOperation, ClosureTaskEventSet, taskId, logger, ct);
        if (access.Access == RecordRouteAccessAuthorizationFilter.RouteRecordAccess.InsufficientRights)
            return new TaskBulkCloseItemResult(taskId, "forbidden", StatusCodes.Status403Forbidden, RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode, null);

        // No Read, an absent row and a probe fault: one answer, the same as a Task that does not exist (no existence signal).
        if (access.Access != RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed)
            return new TaskBulkCloseItemResult(taskId, "notFound", StatusCodes.Status404NotFound, ClosureCodes.NotFound, null);

        var closed = await service.CloseAsync(taskId, new TaskCloseRequest(item.Outcome, item.RightId, item.CompletedDate, item.LeaveOut), caller, bulk: true, http.TraceIdentifier, ct);
        return closed.Value is { } value
            ? new TaskBulkCloseItemResult(taskId, "succeeded", StatusCodes.Status200OK, null, value)
            : ItemRefused(taskId, closed.Refusal!);
    }

    private static TaskBulkCloseItemResult ItemRefused(Guid taskId, ClosureRefusal refusal) => refusal switch
    {
        { UniformNotFound: true } => new TaskBulkCloseItemResult(taskId, "notFound", StatusCodes.Status404NotFound, ClosureCodes.NotFound, null),
        { Status: StatusCodes.Status403Forbidden } => new TaskBulkCloseItemResult(taskId, "forbidden", refusal.Status, refusal.ErrorCode, null),
        _ => new TaskBulkCloseItemResult(taskId, "failed", refusal.Status, refusal.ErrorCode, null, refusal.ReasonCode),
    };

    /// <summary>The person closing: their systemuserid (set by filter 1), today in their time zone, and their own Write check on another row.</summary>
    private static async Task<ClosureCaller> ClosureCallerAsync(HttpContext http, Guid closer, CancellationToken ct)
    {
        var services = http.RequestServices;
        var logger = services.GetService<ILogger<ClosureService>>() ?? (ILogger)Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var today = await EventCompletionDate.ForCallerAsync(
            http.User, services.GetRequiredService<ICallerSystemUserResolver>(), services.GetRequiredService<IGenericEntityService>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System, logger, ct);
        var probe = services.GetRequiredService<CallerRecordAccessProbe>();
        var filterLogger = services.GetService<ILogger<RecordRouteAccessAuthorizationFilter>>();
        async Task<bool> MayAsync(string operation, Guid rowId, CancellationToken token, string entitySet = ClosureTaskEventSet) =>
            (await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(http, probe, operation, entitySet, rowId, filterLogger, token))
                .Access == RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed;
        return new ClosureCaller(closer, today, (rowId, token) => MayAsync(ClosureWriteOperation, rowId, token))
        {
            CanRead = (rowId, token) => MayAsync(HeldChangeReadOperation, rowId, token),
            CanWriteRight = (rightId, token) => MayAsync(ClosureWriteOperation, rightId, token, CandidateAuthorization.RightEntitySet),
            User = http.User,
        };
    }

    private static Guid? Closer(HttpContext http) =>
        http.Items.TryGetValue(CloserItemKey, out var value) && value is Guid closer && closer != Guid.Empty ? closer : null;

    /// <summary>Filter 1 did not run (the route lost it): refuse rather than close as nobody.</summary>
    private static IResult CloserUnknown(HttpContext http) =>
        ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
            "Whether you may close tasks could not be verified, so this operation is refused.", http.TraceIdentifier);

    /// <summary>The service is built after the route filters have answered, so an environment that cannot build it answers 503 to an authorized caller.</summary>
    private static bool TryResolveClosures(HttpContext http, out ClosureService service)
    {
        try
        {
            service = http.RequestServices.GetRequiredService<ClosureService>();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetService<ILogger<ClosureService>>()?
                .LogError("[RULES-CLOSE] the closure service cannot be built here ({ExceptionType}).", ex.GetType().Name);
            service = null!;
            return false;
        }
    }

    internal static IResult ClosureProblem(ClosureRefusal refusal, HttpContext http)
    {
        if (refusal.UniformNotFound)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        var extensions = new Dictionary<string, object?> { ["errorCode"] = refusal.ErrorCode, ["traceId"] = http.TraceIdentifier };
        if (refusal.ReasonCode is not null)
            extensions["reasonCode"] = refusal.ReasonCode;
        foreach (var (name, value) in refusal.Extensions ?? new Dictionary<string, object?>())
            extensions[name] = value;
        return Results.Problem(statusCode: refusal.Status, detail: refusal.Detail, extensions: extensions);
    }
}
