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

namespace Sprk.Bff.Api.Api.Rules;

// The Closures area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 409a adds its routes; FR-19, FR-23, design 8.7):
//   POST /api/rules/tasks/{taskId}/close   quick-close one engine Task with a catalog outcome; closes its firstCompletes siblings by block in the
//                                          same all-or-nothing write and records the Task type's completion Action (task 403's keyed claim).
//   POST /api/rules/tasks/close-bulk       quick-close up to Rules:Closures:BulkCap Tasks (default 200), each authorized and answered on its own.
// Authorization (ADR-008, ADR-003; notes/task-409-closure-endpoints.md): the /api/rules group requires sign-in (401). Then, all AS THE CALLER and all
// failing closed:
//   1. internal callers only (both routes): the one externality definition (CallerExternality.ClassifyCallerAsync): a contact, a flagged
//      sprk_isexternal or an unresolvable caller is a 403, and so is a lookup fault or timeout. It publishes the caller's systemuserid (the closer).
//   2. close: RecordRouteAccessAuthorizationFilter("write", sprk_events, taskId): no Read, an absent row or a probe fault (a timeout included) is the
//      uniform 404; Read without Write is a 403.
//      close-bulk: the SAME decision (RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync) per item in the handler: no Read is that item's
//      notFound, Read without Write its forbidden; a refused item is never written, and the others go on.
//   3. a close that would also close firstCompletes siblings needs the caller's Write on each of them too (the same decision); one refusal or fault
//      writes nothing (403 rules.closure.sibling_not_writable, naming no sibling).
// The service then confirms the body's right is the Task's source Action's own through the interactive commit's seam (ActionRightSource): with the
// production source every close is 503 rules.closure.unavailable before any write (decision B2, as task 408). Errors are ProblemDetails with a
// stable errorCode (ADR-019); logs carry ids and codes only (ADR-015).
public static partial class RulesEndpoints
{
    /// <summary><c>sprk_event</c>'s entity SET: the Task and its siblings are rows of it.</summary>
    internal const string ClosureTaskEventSet = "sprk_events";

    /// <summary>The operation asked of the caller on each row a close writes.</summary>
    internal const string ClosureWriteOperation = "write";

    /// <summary>The 403 reasonCode for a caller who is not an internal user (the value step 0 of the Finance routes answers).</summary>
    internal const string ClosureInternalCallersOnlyReasonCode = FinanceAuthorizationFilter.InternalCallersOnlyReasonCode;

    /// <summary>The <see cref="HttpContext.Items"/> key of the internal caller's <c>systemuserid</c>, set by <see cref="RequireInternalCloserAsync"/>.</summary>
    internal static readonly object CloserItemKey = new();

    static partial void RegisterClosuresRoutes(RouteGroupBuilder group)
    {
        group.MapPost("/tasks/{taskId:guid}/close", CloseTask)
            .AddEndpointFilter(RequireInternalCloserAsync)
            .AddRecordRouteAccessAuthorizationFilter(ClosureWriteOperation, ClosureTaskEventSet, "taskId")
            .WithName("CloseRulesTask")
            .WithSummary("Quick-close an engine Task with a catalog outcome")
            .WithDescription("Internal users only; the caller needs Write on the Task (and on every sibling the close closes by block), asked as the caller. Records the outcome, the status and the closer in one write, closes firstCompletes siblings as Closed by block, and records the Task type's completion Action once. Closing again with the same outcome retries the completion; another outcome on a closed Task is a 409.")
            .Produces<TaskCloseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/tasks/close-bulk", CloseTasksInBulk)
            .AddEndpointFilter(RequireInternalCloserAsync)
            .WithName("CloseRulesTasksInBulk")
            .WithSummary("Quick-close many engine Tasks, each authorized and answered on its own")
            .WithDescription("Internal users only; at most Rules:Closures:BulkCap items (400 over it). Each item needs the caller's Write on its Task, asked as the caller: a Task the caller cannot read is that item's notFound, one they can read but not write its forbidden, and neither is written. A decision task is refused (400 for that item). The other items are closed as the single close does.")
            .Produces<TaskBulkCloseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// Filter 1: only an internal user closes engine Tasks. The ONE definition of "external" (<see cref="CallerExternality.ClassifyCallerAsync"/>:
    /// flagged <c>sprk_isexternal</c>, or no active systemuser for the token's <c>oid</c>, which is every contact) refuses with a 403; a fault or
    /// timeout of the lookup refuses too. Publishes the caller's <c>systemuserid</c> (the closer). Task 422's filter logic, copied (not referenced)
    /// while that branch is under review; one shared filter can replace both.
    /// </summary>
    internal static async ValueTask<object?> RequireInternalCloserAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var logger = http.RequestServices.GetService<ILogger<ClosureService>>();

        CallerExternalityVerdict verdict;
        try
        {
            var callers = http.RequestServices.GetRequiredService<ICallerSystemUserResolver>();
            var identities = http.RequestServices.GetRequiredService<ISystemUserIdentityResolver>();
            verdict = await CallerExternality.ClassifyCallerAsync(http.User, callers, identities, http.RequestAborted);
        }
        catch (Exception ex)
        {
            // The decision only, never next(): a fault or a timeout is "could not tell", which is "not an internal caller".
            logger?.LogWarning("[RULES-CLOSE] Refused a close: the caller's externality could not be read ({ExceptionType}). CorrelationId: {CorrelationId}",
                ex.GetType().Name, http.TraceIdentifier);
            return ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
                "Whether you may close tasks could not be verified, so this operation is refused.", http.TraceIdentifier);
        }

        if (verdict.IsExternal || verdict.SystemUserId is not { } systemUserId || systemUserId == Guid.Empty)
        {
            logger?.LogWarning("[RULES-CLOSE] Refused a close: the caller is not an internal user. CorrelationId: {CorrelationId}", http.TraceIdentifier);
            return ProblemDetailsHelper.Forbidden(ClosureInternalCallersOnlyReasonCode, "Only internal users can close tasks.", http.TraceIdentifier);
        }

        http.Items[CloserItemKey] = systemUserId;
        return await next(context);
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
            var taskId = item.TaskId!.Value;
            var access = await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(
                http, probe, ClosureWriteOperation, ClosureTaskEventSet, taskId, logger, ct);
            if (access.Access == RecordRouteAccessAuthorizationFilter.RouteRecordAccess.InsufficientRights)
            {
                results.Add(new TaskBulkCloseItemResult(taskId, "forbidden", StatusCodes.Status403Forbidden, RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode, null));
                continue;
            }

            if (access.Access != RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed)
            {
                // No Read, an absent row and a probe fault: one answer, the same as a Task that does not exist (no existence signal).
                results.Add(new TaskBulkCloseItemResult(taskId, "notFound", StatusCodes.Status404NotFound, ClosureCodes.NotFound, null));
                continue;
            }

            var closed = await service.CloseAsync(taskId, new TaskCloseRequest(item.Outcome, item.RightId, item.CompletedDate), caller, bulk: true, http.TraceIdentifier, ct);
            results.Add(closed.Value is { } value
                ? new TaskBulkCloseItemResult(taskId, "succeeded", StatusCodes.Status200OK, null, value)
                : ItemRefused(taskId, closed.Refusal!));
        }

        var succeeded = results.Count(r => r.Result == "succeeded");
        return Results.Ok(new TaskBulkCloseResponse(results, succeeded, results.Count - succeeded));
    }

    private static TaskBulkCloseItemResult ItemRefused(Guid taskId, ClosureRefusal refusal) => refusal switch
    {
        { UniformNotFound: true } => new TaskBulkCloseItemResult(taskId, "notFound", StatusCodes.Status404NotFound, ClosureCodes.NotFound, null),
        { Status: StatusCodes.Status403Forbidden } => new TaskBulkCloseItemResult(taskId, "forbidden", refusal.Status, refusal.ErrorCode, null),
        _ => new TaskBulkCloseItemResult(taskId, "failed", refusal.Status, refusal.ErrorCode, null),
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
        return new ClosureCaller(closer, today, async (rowId, token) =>
            (await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(http, probe, ClosureWriteOperation, ClosureTaskEventSet, rowId, filterLogger, token))
                .Access == RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed);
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
        return Results.Problem(statusCode: refusal.Status, detail: refusal.Detail, extensions: extensions);
    }
}
