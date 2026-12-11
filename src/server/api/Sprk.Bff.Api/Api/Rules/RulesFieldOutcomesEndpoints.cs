using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Api.Rules;

// The FieldOutcomes area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 422 adds its first route):
//   POST /api/rules/events/{targetId}/held-changes/{heldChangeId}/accept   a person accepts a held field change (a SYS.HELD_FIELD_CHANGE engine
//                                                                         Task, task 404): the proposed value is written to the target row through
//                                                                         the one field-write path (AcceptHeldChangeService, the only caller).
// Authorization (uac-r2 K1, 2026-12-11; ADR-008, ADR-003): the /api/rules group requires sign-in (401). Then three endpoint filters, in order, before the
// handler runs, all AS THE CALLER and all failing closed:
//   1. internal callers only: the one externality definition (CallerExternality.ClassifyCallerAsync): a contact, an external (sprk_isexternal) or
//      unresolvable caller is a 403; a lookup fault or timeout is a 403 too. It publishes the caller's systemuserid (the acceptedBy of the write).
//   2. Read on the held-change Task: RecordRouteAccessAuthorizationFilter("read", sprk_events, heldChangeId): no Read, an absent row and a probe fault
//      (a timeout included: the probe's HttpClient gives up after 15 s, ExternalAccessModule) are the uniform 404.
//   3. Write on the TARGET row: RecordRouteAccessAuthorizationFilter("write", sprk_events, targetId): no Read, absent or a fault is the uniform 404;
//      Read without Write is a 403.
// The service then reads the held change as the app and refuses one not created and last modified by the app alone (a forged or edited row, uac-r2
// second pass) and one whose key names another row than the authorized targetId. "No such held change" (an unknown id, a row that is not a held
// change, a row the app did not write alone) and "a held change for another row" are the SAME uniform 404 (no existence signal). Logs carry ids and
// codes only (ADR-015). The route is mapped only where UpdateFieldHandler is a registered outcome handler (RulesModule.AddUpdateFieldOutcomeHandler).
// The held Task is not closed here: the person's complete route closes it (task 404 K2).
public static partial class RulesEndpoints
{
    /// <summary><c>sprk_event</c>'s entity SET: both the held change and its target are rows of it.</summary>
    internal const string HeldChangeEventSet = "sprk_events";

    /// <summary>The operation asked of the caller on the held-change Task.</summary>
    internal const string HeldChangeReadOperation = "read";

    /// <summary>The operation asked of the caller on the target row.</summary>
    internal const string HeldChangeTargetWriteOperation = "write";

    /// <summary>The 403 reasonCode for a caller who is not an internal user (the value step 0 of the Finance routes answers).</summary>
    internal const string InternalCallersOnlyReasonCode = FinanceAuthorizationFilter.InternalCallersOnlyReasonCode;

    /// <summary>The <see cref="HttpContext.Items"/> key of the internal caller's <c>systemuserid</c>, set by <see cref="RequireInternalCallerAsync"/>.</summary>
    internal static readonly object HeldChangeAcceptorItemKey = new();

    /// <summary>A Conflict from the field-write path without a code of its own: the row changed under the write.</summary>
    internal const string HeldChangeRowChangedCode = "engine_write.row_changed";

    /// <summary>The 422 errorCode when the write path refused without a code.</summary>
    internal const string HeldChangeNotApplicableCode = "rules.field.held_change_not_applicable";

    /// <summary>The 500 errorCode for an outcome the acceptance never returns (a hold).</summary>
    internal const string HeldChangeAcceptFailedCode = "rules.field.held_change_accept_failed";

    /// <summary>The 503 errorCode when the acceptance cannot be built in this environment.</summary>
    internal const string HeldChangeNotConfiguredCode = "rules.field.not_configured";

    static partial void RegisterFieldOutcomesRoutes(RouteGroupBuilder group)
    {
        // uac-r2 (task 422 second pass): the accept route exists only where UpdateFieldHandler is a registered outcome handler, the same one
        // registration (RulesModule.AddUpdateFieldOutcomeHandler). Not in R1 (D-404-1), so the route is not mapped today.
        if (((IEndpointRouteBuilder)group).ServiceProvider.GetService<RulesModule.UpdateFieldOutcomeHandlerRegistered>() is null)
            return;

        group.MapPost("/events/{targetId:guid}/held-changes/{heldChangeId:guid}/accept", AcceptHeldChange)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(HeldChangeReadOperation, HeldChangeEventSet, "heldChangeId")
            .AddRecordRouteAccessAuthorizationFilter(HeldChangeTargetWriteOperation, HeldChangeEventSet, "targetId")
            .WithName("AcceptRulesHeldFieldChange")
            .WithSummary("Accept a held field change: write its proposed value to the target row")
            .WithDescription("Internal users only. The caller needs Read on the held-change Task and Write on the target row, both asked as the caller. A held change that does not exist, that the caller cannot read, or that names another row is the same 404. A held change that is closed, or whose target value changed since it was raised, is a 409. Accepting again changes nothing.")
            .Produces<HeldChangeAcceptResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// Filter 1 (uac-r2 K1): only an internal user accepts a held change. The ONE definition of "external"
    /// (<see cref="CallerExternality.ClassifyCallerAsync"/>: flagged <c>sprk_isexternal</c>, or no active systemuser for the token's <c>oid</c>, which
    /// is every contact) refuses with a 403; a fault or timeout of the lookup refuses too. Publishes the caller's <c>systemuserid</c> for the handler.
    /// </summary>
    internal static async ValueTask<object?> RequireInternalCallerAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var logger = http.RequestServices.GetService<ILogger<AcceptHeldChangeService>>();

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
            logger?.LogWarning("[RULES-FIELD] Refused a held-change acceptance: the caller's externality could not be read ({ExceptionType}). CorrelationId: {CorrelationId}",
                ex.GetType().Name, http.TraceIdentifier);
            return ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
                "Whether you may accept held changes could not be verified, so this operation is refused.", http.TraceIdentifier);
        }

        if (verdict.IsExternal || verdict.SystemUserId is not { } systemUserId || systemUserId == Guid.Empty)
        {
            logger?.LogWarning("[RULES-FIELD] Refused a held-change acceptance: the caller is not an internal user. CorrelationId: {CorrelationId}",
                http.TraceIdentifier);
            return ProblemDetailsHelper.Forbidden(InternalCallersOnlyReasonCode,
                "Only internal users can accept held changes.", http.TraceIdentifier);
        }

        http.Items[HeldChangeAcceptorItemKey] = systemUserId;
        return await next(context);
    }

    internal static async Task<IResult> AcceptHeldChange(Guid targetId, Guid heldChangeId, HttpContext http, CancellationToken ct)
    {
        // Set by filter 1; absent only if the route lost that filter, which must refuse rather than write as nobody.
        if (!http.Items.TryGetValue(HeldChangeAcceptorItemKey, out var acceptor) || acceptor is not Guid acceptedBy || acceptedBy == Guid.Empty)
        {
            return ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
                "Whether you may accept held changes could not be verified, so this operation is refused.", http.TraceIdentifier);
        }

        if (!TryResolveAcceptHeldChange(http, out var service))
            return HeldChangeProblem(StatusCodes.Status503ServiceUnavailable, HeldChangeNotConfiguredCode, "The rules engine is not configured in this environment.", http);

        var result = await service.AcceptAsync(heldChangeId, targetId, acceptedBy, ct);
        return HeldChangeAcceptResult(result, heldChangeId, targetId, http);
    }

    /// <summary>
    /// The answer for an acceptance's result. "No such held change" (<see cref="FieldWriteOutcome.NotFound"/>, <see cref="AcceptHeldChangeService.NotAHeldChangeCode"/>,
    /// and a held change not written by this application alone, <see cref="AcceptHeldChangeService.HeldChangeNotIntactCode"/>) and "a held change for another
    /// row" (<see cref="AcceptHeldChangeService.HeldChangeTargetMismatchCode"/>) are the uniform 404 the route filters answer for a row the caller cannot read,
    /// so none of them can be told apart (uac-r2 K1).
    /// </summary>
    internal static IResult HeldChangeAcceptResult(FieldWriteResult result, Guid heldChangeId, Guid targetId, HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            FieldWriteOutcome.Written => Results.Ok(new HeldChangeAcceptResponse(heldChangeId, targetId, result.Field)),
            FieldWriteOutcome.NotFound => ProblemDetailsHelper.UniformRecordNotFound(http),
            FieldWriteOutcome.Refused when result.Code is AcceptHeldChangeService.NotAHeldChangeCode or AcceptHeldChangeService.HeldChangeTargetMismatchCode
                or AcceptHeldChangeService.HeldChangeNotIntactCode =>
                ProblemDetailsHelper.UniformRecordNotFound(http),
            FieldWriteOutcome.Refused when result.Code is AcceptHeldChangeService.HeldChangeClosedCode =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code, "This held change is already closed.", http),
            FieldWriteOutcome.Refused when result.Code is AcceptHeldChangeService.HeldChangeStaleCode =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code, "The value changed since this held change was raised, so it was not applied.", http),
            FieldWriteOutcome.Conflict =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code ?? HeldChangeRowChangedCode, "The record changed while the held change was applied. Try again.", http),
            FieldWriteOutcome.Refused =>
                HeldChangeProblem(StatusCodes.Status422UnprocessableEntity, result.Code ?? HeldChangeNotApplicableCode, "This held change cannot be applied to the record.", http),
            _ => HeldChangeProblem(StatusCodes.Status500InternalServerError, HeldChangeAcceptFailedCode, "The held change was not applied.", http),
        };
    }

    /// <summary>
    /// The service is built after the route filters have answered (never as a handler parameter, which the framework binds BEFORE the filters run), so an
    /// environment that cannot build the field-write path answers 503 to an authorized caller and never turns a 403 or 404 into a 500.
    /// </summary>
    private static bool TryResolveAcceptHeldChange(HttpContext http, out AcceptHeldChangeService service)
    {
        try
        {
            service = http.RequestServices.GetRequiredService<AcceptHeldChangeService>();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetService<ILogger<AcceptHeldChangeService>>()?
                .LogError("[RULES-FIELD] the held-change acceptance cannot be built here ({ExceptionType}).", ex.GetType().Name);
            service = null!;
            return false;
        }
    }

    private static IResult HeldChangeProblem(int status, string errorCode, string detail, HttpContext http) =>
        Results.Problem(
            statusCode: status,
            detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode, ["traceId"] = http.TraceIdentifier });
}

/// <summary>An accepted held change: the held change, the row written and the field (a column name; never its value, ADR-015).</summary>
public sealed record HeldChangeAcceptResponse(Guid HeldChangeId, Guid TargetId, string Field);
