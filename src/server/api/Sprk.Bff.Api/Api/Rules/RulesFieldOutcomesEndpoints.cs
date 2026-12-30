using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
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
// The service then reads the held change as the app and refuses a row that is not a held change, one a person created or last wrote (a filter only:
// it sees the LAST writer, so a later app-only write defeats it, task 422 K1) and one whose key names another row than the authorized targetId. The
// bound is the target Write check, the key's target = targetId, the stale check and the allow-list. Those three refusals come after filter 2 (the
// caller can already read the row), so they answer one 409 rules.field.held_change_not_acceptable with one body, never saying which (D-422-10); only
// the filters' refusals are the uniform 404/403. Logs carry ids and codes only (ADR-015). The route is mapped only where UpdateFieldHandler is a
// registered outcome handler (RulesModule.AddUpdateFieldOutcomeHandler).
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

    /// <summary>
    /// The <see cref="HttpContext.Items"/> key of the internal caller's <c>systemuserid</c>, set by <see cref="RequireInternalCallerAsync"/> on every
    /// route that carries it (the held-change accept, task 422; the closure routes, task 409a; the interactive preview and commit, task 408,
    /// uac-r2 pre-master ruling 2026-12-13).
    /// </summary>
    internal static readonly object InternalCallerItemKey = new();

    /// <summary>The acceptor of a held change: the internal caller (<see cref="InternalCallerItemKey"/>).</summary>
    internal static object HeldChangeAcceptorItemKey => InternalCallerItemKey;

    /// <summary>A Conflict from the field-write path without a code of its own: the row changed under the write.</summary>
    internal const string HeldChangeRowChangedCode = "engine_write.row_changed";

    /// <summary>
    /// The 409 errorCode for a held change the caller can read (filter 2 passed) that cannot be accepted: not a held change, not written by the engine
    /// alone, or naming another row. One code and one body for all three, so the answer never says which (task 422 D-422-10).
    /// </summary>
    internal const string HeldChangeNotAcceptableCode = "rules.field.held_change_not_acceptable";

    /// <summary>The 422 errorCode when the write path refused without a code.</summary>
    internal const string HeldChangeNotApplicableCode = "rules.field.held_change_not_applicable";

    /// <summary>The 500 errorCode for an outcome the acceptance never returns (a hold).</summary>
    internal const string HeldChangeAcceptFailedCode = "rules.field.held_change_accept_failed";

    /// <summary>
    /// Task 405h: what a person is told when the held change or the Task it is for is not verified (422 <see cref="ExecutorCodes.SealRefused"/>). One text
    /// for both.
    /// </summary>
    internal const string HeldChangeNotVerifiedText =
        "This held change cannot be applied: the rules engine cannot use the Task, because its record is not verified. Ask the rules administrator.";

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
            .WithDescription("Internal users only. The caller needs Read on the held-change Task and Write on the target row, both asked as the caller. A held change that does not exist or that the caller cannot read is the uniform 404. A row the caller can read that is not an acceptable held change (not a held change, not written by the engine, or naming another row) is a 409 held_change_not_acceptable; a closed held change, or one whose target value changed since it was raised, is a 409 too. Accepting again writes no new value. A held date of a renewal period's Task needs the version the caller was looking at (400 rules.renewal.version_required) and is a 409 rules.renewal.item_updated at another version, a 409 rules.renewal.item_out_of_date when what it was planned from has changed, a 409 rules.renewal.held_item_not_needed when the right was reinstated after the period, and a 503 rules.renewal.unavailable when that cannot be checked now.")
            .Produces<HeldChangeAcceptResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// Filter 1 (uac-r2 K1): only an internal user accepts a held change (task 422), closes an engine Task (task 409a; uac-r2 409a Q4: one filter
    /// for every route, so its wording names no single route) or previews and commits an Action's plan (task 408, uac-r2 pre-master ruling). The ONE definition of "external"
    /// (<see cref="CallerExternality.ClassifyCallerAsync"/>: flagged <c>sprk_isexternal</c>, or no active systemuser for the token's <c>oid</c>, which
    /// is every contact) refuses with a 403; a fault or timeout of the lookup refuses too. Publishes the caller's <c>systemuserid</c> for the handler.
    /// </summary>
    internal static async ValueTask<object?> RequireInternalCallerAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var logger = http.RequestServices.GetService<ILogger<AcceptHeldChangeService>>();

        // The ONE classification (task 604 uac-r2 K1): the MCP tools reach the same method through DecideInternalCallerAsync. Here every fault,
        // a cancellation included, is "could not tell" (rethrowCallerCancellation: false), as before.
        var decision = await ClassifyInternalCallerAsync(http, rethrowCallerCancellation: false, http.RequestAborted);
        if (decision.Access == InternalCallerAccess.Unverified)
        {
            // The decision only, never next(): a fault or a timeout is "could not tell", which is "not an internal caller".
            logger?.LogWarning("[RULES] Refused an internal-only rules route: the caller's externality could not be read ({ExceptionType}). CorrelationId: {CorrelationId}",
                decision.FaultType, http.TraceIdentifier);
            return ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
                InternalCallerUnverifiedDetail, http.TraceIdentifier);
        }

        if (decision.Access != InternalCallerAccess.Internal)
        {
            logger?.LogWarning("[RULES] Refused an internal-only rules route: the caller is not an internal user. CorrelationId: {CorrelationId}",
                http.TraceIdentifier);
            return ProblemDetailsHelper.Forbidden(InternalCallersOnlyReasonCode,
                InternalCallersOnlyDetail, http.TraceIdentifier);
        }

        var systemUserId = decision.SystemUserId;
        http.Items[InternalCallerItemKey] = systemUserId;
        return await next(context);
    }

    /// <summary>The detail of the internal-callers-only 403 (<see cref="RequireInternalCallerAsync"/>): fixed text, no record named.</summary>
    internal const string InternalCallersOnlyDetail = "Only internal users can use this feature.";

    /// <summary>The detail of the 403 when the caller's externality cannot be read (<see cref="RequireInternalCallerAsync"/>).</summary>
    internal const string InternalCallerUnverifiedDetail = "Whether you may use this feature could not be verified, so this operation is refused.";

    /// <summary>
    /// The reduction of the one externality verdict (<see cref="ClassifyInternalCallerAsync"/>): an internal caller is one that is not external and
    /// resolved to a non-empty <c>systemuserid</c>.
    /// </summary>
    internal static bool IsInternalCaller(CallerExternalityVerdict verdict, out Guid systemUserId)
    {
        systemUserId = verdict.SystemUserId ?? Guid.Empty;
        return !verdict.IsExternal && systemUserId != Guid.Empty;
    }

    /// <summary>What <see cref="ClassifyInternalCallerAsync"/> answered.</summary>
    internal enum InternalCallerAccess
    {
        /// <summary>An internal user: the rules routes admit them.</summary>
        Internal,

        /// <summary>A contact, a flagged <c>sprk_isexternal</c> or an unresolvable caller: the 403 <see cref="InternalCallersOnlyReasonCode"/>.</summary>
        NotInternal,

        /// <summary>The lookup faulted or timed out: "could not tell", the 403 <see cref="AuthorizationResult.SystemFailureReasonCode"/>.</summary>
        Unverified,
    }

    /// <summary>The answer of <see cref="ClassifyInternalCallerAsync"/>: the access, the internal caller's <c>systemuserid</c> (empty otherwise) and, for <see cref="InternalCallerAccess.Unverified"/>, the fault's exception type name (for the caller's own log line; never a message).</summary>
    internal readonly record struct InternalCallerDecision(InternalCallerAccess Access, Guid SystemUserId, string? FaultType);

    /// <summary>
    /// THE internal-caller classification of the rules surface, shared by the route filter (<see cref="RequireInternalCallerAsync"/>) and the read-only
    /// rules MCP tools (<see cref="DecideInternalCallerAsync"/>, spaarke-rules-engine-r1 task 604): the one externality definition
    /// (<see cref="CallerExternality.ClassifyCallerAsync"/>) over the request's own services, reduced by <see cref="IsInternalCaller"/>. A fault is
    /// <see cref="InternalCallerAccess.Unverified"/>, never admitted. With <paramref name="rethrowCallerCancellation"/> the caller's own cancellation
    /// propagates; without it (the filter) a cancellation is a fault like any other. It logs nothing: each caller logs its own line.
    /// </summary>
    internal static async Task<InternalCallerDecision> ClassifyInternalCallerAsync(HttpContext http, bool rethrowCallerCancellation, CancellationToken ct)
    {
        try
        {
            var callers = http.RequestServices.GetRequiredService<ICallerSystemUserResolver>();
            var identities = http.RequestServices.GetRequiredService<ISystemUserIdentityResolver>();
            var verdict = await CallerExternality.ClassifyCallerAsync(http.User, callers, identities, ct);
            return IsInternalCaller(verdict, out var systemUserId)
                ? new InternalCallerDecision(InternalCallerAccess.Internal, systemUserId, null)
                : new InternalCallerDecision(InternalCallerAccess.NotInternal, Guid.Empty, null);
        }
        catch (Exception ex) when (!rethrowCallerCancellation || ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new InternalCallerDecision(InternalCallerAccess.Unverified, Guid.Empty, ex.GetType().Name);
        }
    }

    /// <summary>
    /// The decision of <see cref="RequireInternalCallerAsync"/> for a caller that carries no endpoint filter (the read-only rules MCP tools,
    /// spaarke-rules-engine-r1 task 604): <see cref="ClassifyInternalCallerAsync"/>, the filter's own classification. Only the caller's own
    /// cancellation propagates.
    /// </summary>
    internal static async Task<InternalCallerAccess> DecideInternalCallerAsync(HttpContext http, CancellationToken ct)
    {
        var decision = await ClassifyInternalCallerAsync(http, rethrowCallerCancellation: true, ct);
        if (decision.Access == InternalCallerAccess.Unverified)
        {
            http.RequestServices.GetService<ILogger<AcceptHeldChangeService>>()?.LogWarning(
                "[RULES] Refused an internal-only rules tool: the caller's externality could not be read ({ExceptionType}). CorrelationId: {CorrelationId}",
                decision.FaultType, http.TraceIdentifier);
        }

        return decision.Access;
    }

    /// <summary>The 400 errorCode of a malformed version.</summary>
    internal const string HeldChangeInvalidRequestCode = "rules.field.invalid_request";

    internal static async Task<IResult> AcceptHeldChange(
        Guid targetId, Guid heldChangeId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] HeldChangeAcceptRequest? body, HttpContext http, CancellationToken ct)
    {
        // Set by filter 1; absent only if the route lost that filter, which must refuse rather than write as nobody.
        if (!http.Items.TryGetValue(HeldChangeAcceptorItemKey, out var acceptor) || acceptor is not Guid acceptedBy || acceptedBy == Guid.Empty)
        {
            return ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode,
                "Whether you may accept held changes could not be verified, so this operation is refused.", http.TraceIdentifier);
        }

        if (!TryResolveAcceptHeldChange(http, out var service))
            return HeldChangeProblem(StatusCodes.Status503ServiceUnavailable, HeldChangeNotConfiguredCode, "The rules engine is not configured in this environment.", http);

        if (body?.Version is { } version && !HeldRenewalItem.IsVersion(version))
            return HeldChangeProblem(StatusCodes.Status400BadRequest, HeldChangeInvalidRequestCode, "The version must be the row version of the held change.", http);

        var result = await service.AcceptAsync(heldChangeId, targetId, acceptedBy, body?.Version, ct);
        return HeldChangeAcceptResult(result, heldChangeId, targetId, http);
    }

    /// <summary>
    /// The answer for an acceptance's result. A row that vanished after the filters (<see cref="FieldWriteOutcome.NotFound"/>) is the filters' uniform 404.
    /// The refusals of a row the caller CAN read (filter 2 passed): not a held change (<see cref="AcceptHeldChangeService.NotAHeldChangeCode"/>), not written by
    /// the engine alone (<see cref="AcceptHeldChangeService.HeldChangeNotIntactCode"/>) and naming another row
    /// (<see cref="AcceptHeldChangeService.HeldChangeTargetMismatchCode"/>) are one 409 <see cref="HeldChangeNotAcceptableCode"/> with one body, so the answer
    /// never says which (task 422 D-422-10): a 404 would hide nothing the caller cannot already read, and would mislead.
    /// </summary>
    internal static IResult HeldChangeAcceptResult(FieldWriteResult result, Guid heldChangeId, Guid targetId, HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            FieldWriteOutcome.Written => Results.Ok(new HeldChangeAcceptResponse(heldChangeId, targetId, result.Field, result.Note)),
            FieldWriteOutcome.NotFound => ProblemDetailsHelper.UniformRecordNotFound(http),
            FieldWriteOutcome.Refused when result.Code is AcceptHeldChangeService.NotAHeldChangeCode or AcceptHeldChangeService.HeldChangeTargetMismatchCode
                or AcceptHeldChangeService.HeldChangeNotIntactCode =>
                HeldChangeProblem(StatusCodes.Status409Conflict, HeldChangeNotAcceptableCode, "This record is not a held change that can be accepted for this row.", http),
            FieldWriteOutcome.Refused when result.Code is AcceptHeldChangeService.HeldChangeClosedCode =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code, "This held change is already closed.", http),
            FieldWriteOutcome.Refused when result.Code is AcceptHeldChangeService.HeldChangeStaleCode =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code, "The value changed since this held change was raised, so it was not applied.", http),
            // Task 405n: a held date change of a renewal period.
            FieldWriteOutcome.Refused when result.Code is RenewalItemCodes.VersionRequired =>
                HeldChangeProblem(StatusCodes.Status400BadRequest, result.Code, RenewalItemCodes.VersionRequiredText, http),
            FieldWriteOutcome.Refused when result.Code is RenewalItemCodes.Updated =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code, RenewalItemCodes.UpdatedAcceptText, http, new Dictionary<string, object?>
                {
                    ["currentVersion"] = result.Now?.Version,
                    ["field"] = result.Field,
                    ["proposedDate"] = result.Now?.ProposedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                }),
            FieldWriteOutcome.Refused when result.Code is RenewalItemCodes.OutOfDate or RenewalItemCodes.NotNeeded or RenewalItemCodes.CannotTell or RenewalItemCodes.SourceActionDeleted =>
                HeldChangeProblem(StatusCodes.Status409Conflict, result.Code, RenewalItemCodes.RefusalTextOf(result.Code, heldDate: true), http, new Dictionary<string, object?>
                {
                    ["heldChangeId"] = result.Now?.Id,
                    ["heldChangeName"] = result.Now?.Name,
                }),
            FieldWriteOutcome.Refused when result.Code is RenewalItemCodes.Unavailable =>
                HeldChangeProblem(StatusCodes.Status503ServiceUnavailable, result.Code, RenewalItemCodes.RefusalTextOf(result.Code, heldDate: true), http),
            FieldWriteOutcome.Refused when result.Code is ExecutorCodes.SealRefused =>
                HeldChangeProblem(StatusCodes.Status422UnprocessableEntity, result.Code, HeldChangeNotVerifiedText, http),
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

    private static IResult HeldChangeProblem(int status, string errorCode, string detail, HttpContext http, IReadOnlyDictionary<string, object?>? more = null)
    {
        var extensions = new Dictionary<string, object?> { ["errorCode"] = errorCode, ["traceId"] = http.TraceIdentifier };
        foreach (var (name, value) in more ?? new Dictionary<string, object?>())
            extensions[name] = value;
        return Results.Problem(statusCode: status, detail: detail, extensions: extensions);
    }
}

/// <summary>An acceptance's optional body (task 405n).</summary>
/// <param name="Version">
/// The held change's row version (<c>versionnumber</c>, its digits) from the read the person was looking at. Required when the target is a Task of a renewal
/// period; optional otherwise. When given, the held change is accepted at that version only.
/// </param>
public sealed record HeldChangeAcceptRequest(string? Version);

/// <summary>An accepted held change: the held change, the row written and the field (a column name; never its value, ADR-015).</summary>
/// <param name="Note">
/// Task 405n: a code when a renewal date was accepted while the renewal switch is off and what it was planned from is no longer so
/// (<c>rules.renewal.item_out_of_date</c>), or that could not be checked (<c>rules.renewal.unavailable</c>). Omitted otherwise.
/// </param>
public sealed record HeldChangeAcceptResponse(
    Guid HeldChangeId, Guid TargetId, string Field,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Note = null);
