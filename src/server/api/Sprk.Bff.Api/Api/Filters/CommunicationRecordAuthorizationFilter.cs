using System.Security.Claims;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// The communication routes whose record <see cref="CommunicationRecordAuthorizationFilter"/> authorizes. Each
/// value names ONE route: the id it authorizes, where that id comes from (route or bound body), the right it
/// requires and the answer a denial gets are all fixed by the value, never by request input.
/// </summary>
public enum CommunicationRecordRoute
{
    /// <summary><c>POST /api/communications/send</c> — every body id: attachments (Read), thread (visibility), inherit-from communication (visibility + AppendTo on each copied regarding record), associations (AppendTo), and the thread's own regarding record: AppendTo, and Read as well for a Message (#4319). A Message that names no thread needs Read + AppendTo on every record it names or inherits (#4641).</summary>
    Send,

    /// <summary><c>POST /api/communications/send-bulk</c> — attachments (Read) and associations (AppendTo), once for the whole request.</summary>
    SendBulk,

    /// <summary><c>POST /api/communications/template/render</c> — Read on the regarding record; the template readable by the caller.</summary>
    TemplateRender,

    /// <summary><c>POST /api/communications/{id}/archive</c> — visibility, AppendTo on the communication, Create on sprk_document.</summary>
    Archive,

    /// <summary><c>POST /api/communications/{id}/suggest-associations</c> — communication visibility (the candidates are trimmed in the handler).</summary>
    SuggestAssociations,

    /// <summary><c>POST /api/communications/{id}/confirm-affinity</c> — visibility, the typed regarding lookup equals the target, Write on the communication; every deny is the 200 no-op.</summary>
    ConfirmAffinity,

    /// <summary><c>POST /api/communications/threads</c> — Read + AppendTo on the body regarding record (#4641).</summary>
    CreateRecordThread,

    /// <summary><c>POST /api/communications/{communicationId}/create-task</c> — visibility, AppendTo on the regarding record, Create (and Assign) on sprk_event.</summary>
    CreateAdHocTask,

    /// <summary><c>POST /api/communications/proposals/{reviewLogId}/apply</c> — proposal visibility.</summary>
    ProposalApply,

    /// <summary><c>POST /api/communications/proposals/{reviewLogId}/dismiss</c> — proposal visibility.</summary>
    ProposalDismiss,

    /// <summary><c>POST /api/communications/proposals/{reviewLogId}/create-task/apply</c> — proposal visibility, AppendTo on its target, Create (and Assign) on sprk_event.</summary>
    ProposalCreateTaskApply,

    /// <summary><c>POST /api/communications/proposals/{reviewLogId}/undo</c> — proposal visibility.</summary>
    ProposalUndo,

    /// <summary><c>POST /api/communications/{communicationId}/tasks/{taskId}/undo</c> — communication visibility.</summary>
    TaskUndo,

    /// <summary><c>POST /api/communications/accounts/{id}/verify</c> — Write on the sprk_communicationaccount.</summary>
    AccountVerify,

    /// <summary><c>POST /api/communications/threads/{threadId}/rename</c> — Write on the thread.</summary>
    ThreadRename,

    /// <summary><c>PATCH /api/communications/threads/{threadId}/pin</c> — Write on the thread.</summary>
    ThreadPin,

    /// <summary><c>DELETE /api/communications/threads/{threadId}</c> — Write on the thread.</summary>
    ThreadDeactivate,

    /// <summary><c>DELETE /api/communications/{id}</c> — Write on the message.</summary>
    MessageDeactivate,

    /// <summary>
    /// <c>PATCH /api/communications/{id}/filing</c> (unified-access-control-r2 task 147 r1c, owner round 36 item 2) — the body
    /// names only filing columns (400 first, no I/O), then Write on the communication. AppendTo on each record it is moved
    /// under and F3 on a move out of a secure record are asked by the re-file core in the handler, as the caller.
    /// </summary>
    Refile,
}

/// <summary>
/// Adds <see cref="CommunicationRecordAuthorizationFilter"/> to a communication route (ADR-008: the per-record
/// decision is an endpoint filter in the route's own fluent chain, visible to RouteAuthorizationGuardTests).
/// </summary>
public static class CommunicationRecordAuthorizationFilterExtensions
{
    /// <summary>
    /// Authorizes, AS THE CALLER, the exact record(s) <paramref name="route"/> acts on before its handler runs.
    /// On routes that also carry the identity precondition <see cref="CommunicationAuthorizationFilter"/>, add this
    /// AFTER it.
    /// </summary>
    public static TBuilder AddCommunicationRecordAuthorizationFilter<TBuilder>(
        this TBuilder builder, CommunicationRecordRoute route) where TBuilder : IEndpointConventionBuilder
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var filter = new CommunicationRecordAuthorizationFilter(route);
            return await filter.InvokeAsync(context, next);
        });
    }
}

/// <summary>
/// What the send authorization answered (spaarkeai-mcp-bff-api-r2 task 040).
/// <see cref="UserContextRequired"/> is the zero value, so <c>default</c> is never <see cref="Allowed"/>.
/// </summary>
public enum CommunicationSendAccessOutcome
{
    /// <summary>No request context or no request services. Nothing was read (REST cannot reach it).</summary>
    UserContextRequired = 0,

    /// <summary>Refused: <see cref="CommunicationSendAccess.Status"/> and <see cref="CommunicationSendAccess.ReasonCode"/> say how REST answers.</summary>
    Refused = 1,

    /// <summary>The caller may send this request.</summary>
    Allowed = 2,
}

/// <summary>
/// The answer of <see cref="CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync"/>: allowed, or refused with the
/// HTTP status and machine-readable code <c>POST /api/communications/send</c> answers for the same input, so a non-HTTP host
/// (the MCP tool <c>spaarke_send_email</c>) renders it in its own error shape (ADR-019). The REST filter renders the exact
/// answer it always did (<see cref="Result"/> or <see cref="Exception"/>).
/// </summary>
public sealed record CommunicationSendAccess
{
    private CommunicationSendAccess(
        CommunicationSendAccessOutcome outcome, int status, string? reasonCode, string? detail, IResult? result, SdapProblemException? exception)
    {
        Outcome = outcome;
        Status = status;
        ReasonCode = reasonCode;
        Detail = detail;
        Result = result;
        Exception = exception;
    }

    public static readonly CommunicationSendAccess Allowed = new(CommunicationSendAccessOutcome.Allowed, 0, null, null, null, null);

    /// <summary>
    /// No request context (ADR-028 A10): 401 <see cref="DataverseUserClientErrorCodes.UserContextRequired"/>. A new value per call: its
    /// <see cref="Result"/> is a ProblemDetails result, which the HTTP pipeline may change while writing it, so it is never shared.
    /// </summary>
    public static CommunicationSendAccess UserContextRequired => new(
        CommunicationSendAccessOutcome.UserContextRequired,
        StatusCodes.Status401Unauthorized,
        DataverseUserClientErrorCodes.UserContextRequired,
        UnauthenticatedDetail,
        Results.Problem(
            title: "Unauthorized",
            detail: UnauthenticatedDetail,
            statusCode: StatusCodes.Status401Unauthorized),
        null);

    private const string UnauthenticatedDetail = "Authentication required to send communications.";

    public CommunicationSendAccessOutcome Outcome { get; }

    public bool IsAllowed => Outcome == CommunicationSendAccessOutcome.Allowed;

    /// <summary>0 when allowed; otherwise the HTTP status REST answers (401, 403, 400, or 503 for a Message whose record rights could not be read).</summary>
    public int Status { get; }

    /// <summary>
    /// <c>null</c> when allowed. Otherwise the code REST sends: <see cref="CommunicationRecordAuthorizationFilter.SendDenyReasonCode"/>
    /// (every record deny, a missing token, an unresolved caller), <c>ATTACHMENT_LIMIT_EXCEEDED</c> (400),
    /// <see cref="CommunicationRecordAuthorizationFilter.AccessCheckUnavailableCode"/> (503, a Message only),
    /// <see cref="CommunicationAuthorizationFilter.NotAuthorizedReasonCode"/> (no <c>oid</c>), or
    /// <see cref="DataverseUserClientErrorCodes.UserContextRequired"/> (not authenticated: the REST 401 body carries no code).
    /// </summary>
    public string? ReasonCode { get; }

    /// <summary>On a refusal, the <c>detail</c> text REST sends; <c>null</c> otherwise.</summary>
    public string? Detail { get; }

    /// <summary>The result the REST filter returns for this refusal (<c>null</c> when allowed or when <see cref="Exception"/> is set).</summary>
    internal IResult? Result { get; }

    /// <summary>The problem exception the REST filter rethrows for this refusal (the global handler renders it).</summary>
    internal SdapProblemException? Exception { get; }

    internal static CommunicationSendAccess Refused(
        int status, string reasonCode, string? detail, IResult? result, SdapProblemException? exception) =>
        new(CommunicationSendAccessOutcome.Refused, status, reasonCode, detail, result, exception);
}

/// <summary>
/// The per-record gate for the <c>/api/communications</c> routes (unified-access-control-r2 task 161, route
/// authorization sweep 2026-10-02, owner round 9). Each route used to check only that the caller was signed in,
/// then read or write — as the BFF's own identity — a record the caller chose. This filter asks Dataverse, AS THE
/// CALLER, about the exact record the handler is about to read, attach to or change, before the handler runs.
/// </summary>
/// <remarks>
/// <para><b>Composes existing decision seams; makes no decision of its own:</b>
/// <see cref="CommunicationThreadReadService"/> (impersonated visibility plus <c>ICommunicationAccessFilter</c>),
/// <see cref="CallerRecordAccessProbe"/> (RetrievePrincipalAccess and table privileges over OBO),
/// <see cref="AuthorizationService"/> (the document decision the download routes make) and
/// <see cref="IImpersonatedCommunicationQuery"/> (an impersonated read of the template).</para>
/// <para><b>Why the check is HERE and not in the services.</b> <c>CommunicationService.SendAsync</c> is also called
/// with no user by the registration emails and the AI email disposition, and <c>ReconstructEnvelopeAsync</c> by the
/// Job B/C apply paths. A caller check inside those services would break them or tempt an app-only fallback.</para>
/// <para><b>Unknown equals denied.</b> A route id that does not exist and one the caller may not use get the same
/// answer — the route's existing not-found body (a 403 for "exists but denied" would be an existence oracle). A
/// body id gets ONE 403 reasonCode per route, identical for unknown, denied and unparseable ids.
/// <c>confirm-affinity</c> keeps its never-fails contract: every deny is the 200 <c>RecordedSignals: 0</c> no-op.</para>
/// <para><b>Fail closed (ADR-003).</b> A missing token, an unresolved caller, a failed OBO exchange, a probe or query
/// fault, or any exception in a check denies with the route's deny answer. There is no app-only path. One exception to the answer, not
/// to the denial (#4641): when Dataverse does not answer the rights question for a new conversation on a record, or for a Message that
/// names no thread, the caller gets a 503 to try again, because they may well hold the rights.</para>
/// <para><b>Check as the user, write as the app (owner G5).</b> Where a handler then writes app-only because a
/// server invariant needs it, this filter has already established that the caller holds the right themselves. It
/// does not change who owns the rows the handlers create (task 146) or who a task is for (task 152).</para>
/// <para><b>Latency.</b> A denied or non-existent record pays <c>CallerRecordAccessProbe</c>'s not-found backoff
/// (~1.6 s); grants do not. None of these checks is cached.</para>
/// </remarks>
public sealed class CommunicationRecordAuthorizationFilter : IEndpointFilter
{
    // ── Entity SET names and privilege names. Each value was read from live metadata (spaarkedev1, read-only
    //    EntityDefinitions / privileges GETs, 2026-10-03, task-161 note §2) and is pinned by
    //    CommunicationRecordAuthorizationContractTests. Never derive a set by pluralizing a logical name: a wrong
    //    set fails closed as a deny indistinguishable from "no access", which hides the bug.
    public const string CommunicationEntitySet = "sprk_communications";
    public const string ThreadEntitySet = "sprk_communicationthreads";
    public const string CommunicationAccountEntitySet = "sprk_communicationaccounts";
    public const string TemplateEntitySet = "templates";

    /// <summary>The proposal table's LOGICAL name — read app-only, as the queue feed does; its row is never returned.</summary>
    public const string EmailReviewLogEntity = "sprk_emailreviewlog";

    /// <summary>
    /// The proposal's communication: a caller sees or applies a proposal only when they can see this message
    /// (<c>CanSeeCommunicationAsync</c>), so an app-only generic writer never writes it (#2253 fix round 4,
    /// <c>InheritedAccessPermission.AccessColumns</c>).
    /// </summary>
    internal const string ProposalCommunicationColumn = "sprk_communication";

    /// <summary>Create on <c>sprk_event</c>. Schema name <c>sprk_Event</c>, so the privilege is not all lower case.</summary>
    public const string CreateEventPrivilege = "prvCreatesprk_Event";

    /// <summary>Assign on <c>sprk_event</c> — needed while <c>TaskActionCore</c> writes <c>ownerid</c> from <c>AssignedTo</c>.</summary>
    public const string AssignEventPrivilege = "prvAssignsprk_Event";

    /// <summary>Create on <c>sprk_document</c> — the archive creates sprk_document rows.</summary>
    public const string CreateDocumentPrivilege = "prvCreatesprk_Document";

    /// <summary>
    /// <c>CommunicationService.MaxAttachmentCount</c> (a private constant there; this task does not edit that
    /// file). Above it the request gets that method's 400 BEFORE any rights query; parity pinned by a test.
    /// </summary>
    public const int MaxAttachmentCount = 150;

    // ── The ONE 403 reasonCode per body-id route.
    public const string SendDenyReasonCode = "sdap.access.deny.communication.send";
    public const string SendBulkDenyReasonCode = "sdap.access.deny.communication.send_bulk";
    public const string TemplateRenderDenyReasonCode = "sdap.access.deny.communication.template_render";
    public const string ThreadCreateDenyReasonCode = "sdap.access.deny.communication.thread_create";

    /// <summary>
    /// The 503 of a conversation or a Message whose caller's rights on its record were not answered this time (#4641): nothing was
    /// written, and trying again may work. It names no record. A right that IS answered and is missing is the route's 403.
    /// </summary>
    public const string AccessCheckUnavailableCode = "sdap.communication.access_check_unavailable";

    public const string CreateTaskDenyReasonCode = "sdap.access.deny.communication.create_task";
    public const string CreateTaskApplyDenyReasonCode = "sdap.access.deny.communication.create_task_apply";
    public const string ArchiveDenyReasonCode = "sdap.access.deny.communication.archive";

    /// <summary>Task 147 r1c: the filing route's one deny code (unknown, invisible and unwritable alike).</summary>
    public const string RefileDenyCode = "COMMUNICATION_REFILE_FORBIDDEN";

    private readonly CommunicationRecordRoute _route;

    public CommunicationRecordAuthorizationFilter(CommunicationRecordRoute route) => _route = route;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (_route == CommunicationRecordRoute.Send)
        {
            // The send route's checks are THE shared method (task 040), which spaarke_send_email also calls; this filter renders
            // its refusal exactly as before (an IResult returned, or the route's problem exception rethrown).
            var access = await AuthorizeSendAsCallerAsync(
                context.HttpContext,
                context.Arguments.OfType<SendCommunicationRequest>().FirstOrDefault(),
                context.HttpContext.RequestAborted);

            if (access.IsAllowed)
            {
                return await next(context);
            }

            if (access.Exception is not null)
            {
                throw access.Exception;
            }

            return access.Result;
        }

        var gate = new Gate(context.HttpContext, _route, context.Arguments, context.HttpContext.RequestAborted);

        // The request's SHAPE first: a regarding type outside the live-verified catalogue is a 400 that depends on
        // neither the caller nor any record, so it is answered before ANY Dataverse call — including the
        // caller-resolution lookup below (an app-only systemuser query).
        // Then the id-INDEPENDENT preconditions, so their answer cannot vary with whether a record exists: the
        // caller's own bearer token (every rights question is asked with it) and a resolvable Dataverse systemuser
        // (every impersonated question is asked as it). Either missing denies with the route's own deny answer.
        var denial = gate.CheckRequestShape() ?? await gate.CheckCallerPreconditionsAsync() ?? _route switch
        {
            CommunicationRecordRoute.SendBulk => await gate.AuthorizeSendBulkAsync(),
            CommunicationRecordRoute.TemplateRender => await gate.AuthorizeTemplateRenderAsync(),
            CommunicationRecordRoute.SuggestAssociations => await gate.AuthorizeVisibleCommunicationAsync("id"),
            CommunicationRecordRoute.TaskUndo => await gate.AuthorizeVisibleCommunicationAsync("communicationId"),
            CommunicationRecordRoute.Archive => await gate.AuthorizeArchiveAsync(),
            CommunicationRecordRoute.ConfirmAffinity => await gate.AuthorizeConfirmAffinityAsync(),
            CommunicationRecordRoute.CreateRecordThread => await gate.AuthorizeCreateRecordThreadAsync(),
            CommunicationRecordRoute.CreateAdHocTask => await gate.AuthorizeCreateAdHocTaskAsync(),
            CommunicationRecordRoute.ProposalApply
                or CommunicationRecordRoute.ProposalDismiss
                or CommunicationRecordRoute.ProposalUndo => await gate.AuthorizeVisibleProposalAsync(),
            CommunicationRecordRoute.ProposalCreateTaskApply => await gate.AuthorizeProposalCreateTaskApplyAsync(),
            CommunicationRecordRoute.AccountVerify => await gate.AuthorizeAccountVerifyAsync(),
            CommunicationRecordRoute.ThreadRename
                or CommunicationRecordRoute.ThreadPin
                or CommunicationRecordRoute.ThreadDeactivate => await gate.AuthorizeThreadWriteAsync(),
            // Task 158 part 3c (uac-r2's corrected condition a, NFR-01): the filing route's status-only body takes this same path as
            // a filing body, so an unknown, unreadable or Read-only caller gets the one 403 either way (no existence oracle).
            CommunicationRecordRoute.MessageDeactivate
                or CommunicationRecordRoute.Refile => await gate.AuthorizeMessageWriteAsync(),
            _ => Denial.Problem(new SdapProblemException("COMMUNICATION_ROUTE_UNDECLARED", "Forbidden", "Access denied", 403)),
        };

        if (denial is null)
        {
            return await next(context);
        }

        // A route-id deny reproduces the route's EXISTING not-found body. Throwing the same SdapProblemException the
        // handler or service throws makes the global handler render it identically (only the correlation id differs).
        if (denial.Exception is not null)
        {
            throw denial.Exception;
        }

        return denial.Result;
    }

    /// <summary>
    /// May the caller of <paramref name="http"/> send <paramref name="request"/>? THE send authorization of
    /// <c>POST /api/communications/send</c> — the route's filters call it, and so does a host that is not that route (the
    /// app-only MCP tool <c>spaarke_send_email</c>, spaarkeai-mcp-bff-api-r2 task 040), which adds no check of its own.
    /// </summary>
    /// <remarks>
    /// <para>In today's order: the identity precondition (<see cref="CommunicationAuthorizationFilter.CheckCallerIdentity"/>:
    /// authenticated, an Entra <c>oid</c>); the request shape (nothing for the send); the caller preconditions (a bearer token and a
    /// resolvable Dataverse systemuser); then the body checks — more than <see cref="MaxAttachmentCount"/> attachments is the 400
    /// before any query, every attachment readable as the download route decides, the thread visible, AppendTo on every
    /// association, on the thread's regarding record, and on every regarding record copied from the inherit-from
    /// communication.</para>
    /// <para>Fails closed, as the caller (ADR-028 A10): a null context or one with no request services is
    /// <see cref="CommunicationSendAccess.UserContextRequired"/> before any Dataverse call; a missing token, an unresolved caller or
    /// any fault in a check is the route's 403 <see cref="SendDenyReasonCode"/> (a 503 for a Message that names no thread whose rights
    /// Dataverse did not answer, #4641). There is no app-only path. Pass the request's own
    /// context (<c>IHttpContextAccessor.HttpContext</c>) only: the principal and the bearer token are read from it, never passed in,
    /// and never logged.</para>
    /// <para><paramref name="request"/> <c>null</c> means the route bound no body (REST answers its binding 400 before any filter):
    /// only the identity and caller preconditions apply. A host builds its own request and always passes one.</para>
    /// </remarks>
    internal static async Task<CommunicationSendAccess> AuthorizeSendAsCallerAsync(
        HttpContext? http, SendCommunicationRequest? request, CancellationToken ct)
    {
        if (http?.RequestServices is null)
        {
            return CommunicationSendAccess.UserContextRequired;
        }

        // An application token is not a user (ADR-028 A10; uac-r2 reviews of task 040): an application user has an oid and resolves
        // to a systemuser, so without this the identity and caller preconditions below would admit it. Classified by the canonical
        // CallerIdentity: idtyp=app, OR the structural sub == oid shape with no delegated scope (idtyp is an optional claim this
        // deployment does not configure, so on its own it misses a real app token). Refused as a missing user, before any Dataverse
        // call, from the principal only (never an argument). Only a positive Application is refused; Indeterminate keeps today's path.
        if (CallerIdentity.FromPrincipal(http.User).IsApplication)
        {
            return CommunicationSendAccess.UserContextRequired;
        }

        if (CommunicationAuthorizationFilter.CheckCallerIdentity(http.User) is { } identity)
        {
            return CommunicationSendAccess.Refused(identity.Status, identity.ReasonCode, Detail(identity.Result), identity.Result, null);
        }

        var gate = new Gate(
            http, CommunicationRecordRoute.Send, request is null ? Array.Empty<object?>() : new object?[] { request }, ct);
        var denial = gate.CheckRequestShape() ?? await gate.CheckCallerPreconditionsAsync() ?? await gate.AuthorizeSendAsync();

        return denial is null ? CommunicationSendAccess.Allowed : ToSendAccess(denial);
    }

    /// <summary>A send denial as the shared outcome: the status and code REST sends, plus the exact answer the filter renders.</summary>
    private static CommunicationSendAccess ToSendAccess(Denial denial)
    {
        if (denial.Exception is { } exception)
        {
            return CommunicationSendAccess.Refused(exception.StatusCode, exception.Code, exception.Detail, null, exception);
        }

        var result = denial.Result!;
        return CommunicationSendAccess.Refused(
            (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status403Forbidden,
            denial.ReasonCode ?? SendDenyReasonCode,
            Detail(result),
            result,
            null);
    }

    private static string? Detail(IResult result) =>
        (result as Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult)?.ProblemDetails.Detail;

    private static readonly object CallerRightsKey = new();

    /// <summary>
    /// The caller's rights on a record as this request's gate was answered (#4898), so a later step of the same request does not ask
    /// again; <c>null</c> when the gate did not ask or was not answered. Written by the gate alone, never from the request's content.
    /// </summary>
    internal static AccessRights? RightsAnsweredFor(HttpContext http, string entitySet, Guid recordId) =>
        http.Items.TryGetValue(CallerRightsKey, out var kept)
        && kept is Dictionary<(string EntitySet, Guid RecordId), AccessRights> answers
        && answers.TryGetValue((entitySet, recordId), out var rights)
            ? rights
            : null;

    private static void KeepRights(HttpContext http, (string EntitySet, Guid RecordId) target, AccessRights rights)
    {
        if (http.Items.TryGetValue(CallerRightsKey, out var kept) && kept is Dictionary<(string EntitySet, Guid RecordId), AccessRights> answers)
            answers[target] = rights;
        else
            http.Items[CallerRightsKey] = new Dictionary<(string EntitySet, Guid RecordId), AccessRights> { [target] = rights };
    }

    // =============================================================================================
    // Deny answers
    // =============================================================================================

    /// <summary>
    /// A denial: either a result to return, or the route's existing problem exception to rethrow. <see cref="ReasonCode"/> is the
    /// 403 code of a <see cref="Gate.Forbidden"/> result (read by <see cref="AuthorizeSendAsCallerAsync"/>; never rendered).
    /// </summary>
    private sealed record Denial(IResult? Result, SdapProblemException? Exception, string? ReasonCode = null)
    {
        public static Denial Of(IResult result, string? reasonCode = null) => new(result, null, reasonCode);

        public static Denial Problem(SdapProblemException exception) => new(null, exception);
    }

    /// <summary>The body <c>/archive</c> and <c>/suggest-associations</c> return for a missing communication (the service's own).</summary>
    internal static SdapProblemException CommunicationNotFound(Guid id) => new(
        code: "COMMUNICATION_NOT_FOUND",
        title: "Communication not found",
        detail: $"Communication with ID '{id}' does not exist.",
        statusCode: 404);

    /// <summary>The body every proposal route returns for an unknown <c>reviewLogId</c>.</summary>
    internal static SdapProblemException ProposalNotFound(Guid reviewLogId) => new(
        code: "PROPOSAL_NOT_FOUND",
        title: "Proposal Not Found",
        detail: $"No sprk_emailreviewlog proposal was found for id {reviewLogId}.",
        statusCode: 404);

    /// <summary>The body the verify route returns for a missing account.</summary>
    internal static SdapProblemException AccountNotFound(Guid id) => new(
        code: "ACCOUNT_NOT_FOUND",
        title: "Communication account not found",
        detail: $"Communication account with ID '{id}' does not exist.",
        statusCode: 404);

    /// <summary>One answer for every record (it says neither which one nor what is known about it).</summary>
    internal static SdapProblemException AccessCheckUnavailable() => new(
        code: AccessCheckUnavailableCode,
        title: "Access could not be checked",
        detail: "Nothing was sent or created: your access to the record could not be checked right now. Try again in a moment.",
        statusCode: StatusCodes.Status503ServiceUnavailable);

    /// <summary>The 400 <c>SendAsync</c> returns above <see cref="MaxAttachmentCount"/> attachments.</summary>
    internal static SdapProblemException AttachmentLimitExceeded(int requested) => new(
        code: "ATTACHMENT_LIMIT_EXCEEDED",
        title: "Too Many Attachments",
        detail: $"Maximum {MaxAttachmentCount} attachments allowed. Received {requested}.",
        statusCode: 400);

    private static SdapProblemException ValidationError(string detail) =>
        new(code: "VALIDATION_ERROR", title: "Validation Error", detail: detail, statusCode: 400);

    // =============================================================================================
    // The per-request evaluation
    // =============================================================================================

    /// <summary>
    /// One request's evaluation: resolves the seams lazily and fails closed when one is missing. Built from the request's
    /// context and its bound arguments (the filter's invocation arguments, or the request a host passes to
    /// <see cref="AuthorizeSendAsCallerAsync"/>), so it does not depend on an endpoint filter invocation.
    /// </summary>
    private sealed class Gate
    {
        private readonly IEnumerable<object?> _arguments;
        private readonly CommunicationRecordRoute _route;
        private readonly HttpContext _http;
        private readonly IServiceProvider _services;
        private readonly ILogger _logger;
        private readonly string? _token;
        private readonly CancellationToken _ct;
        private Guid? _callerSystemUserId;
        private IRecordRightsSource? _callerRights;

        public Gate(HttpContext http, CommunicationRecordRoute route, IEnumerable<object?> arguments, CancellationToken ct)
        {
            _arguments = arguments;
            _route = route;
            _http = http;
            _ct = ct;
            _services = _http.RequestServices;
            _logger = _services.GetService<ILogger<CommunicationRecordAuthorizationFilter>>()
                      ?? (ILogger)Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
            _token = TokenHelper.ExtractBearerTokenOrNull(_http);
        }

        private ClaimsPrincipal User => _http.User;

        private CancellationToken Ct => _ct;

        // ── Preconditions that do not depend on the record ───────────────────────────────────────

        /// <summary>
        /// The 400 a request gets for its shape alone — a missing regarding, or a regarding type with no live-verified
        /// entity set. It depends on neither the caller nor any record, so it is decided with NO Dataverse call.
        /// </summary>
        public Denial? CheckRequestShape() => _route switch
        {
            CommunicationRecordRoute.CreateRecordThread => RecordThreadTarget().Invalid,
            CommunicationRecordRoute.TemplateRender => TemplateRegardingTarget().Invalid,
            CommunicationRecordRoute.Refile => FilingShape(),
            _ => null,
        };

        /// <summary>Task 147 r1c: the filing route's body — only the regarding lookups and resolver fields (the shared rule); task
        /// 158 part 3b (uac-r2 condition a): or, its ONE alternative, the association status alone, a defined value or null.</summary>
        private Denial? FilingShape() =>
            ChildRecordEndpoints.CommunicationFilingShapeProblem(FilingBody) is { } problem
                ? Denial.Of(problem)
                : null;

        private JsonElement FilingBody => _arguments.OfType<JsonElement>().FirstOrDefault();

        /// <summary>The thread's regarding entity set, or the 400 the request gets for its shape.</summary>
        private (string? EntitySet, Denial? Invalid) RecordThreadTarget()
        {
            var request = Bound<CreateRecordThreadRequest>();
            var type = request?.RegardingEntityType?.Trim();
            if (string.IsNullOrWhiteSpace(type) || request!.RegardingRecordId == Guid.Empty)
            {
                // The handler's own 400, raised here so no Dataverse call is spent on an incomplete request.
                return (null, Denial.Problem(ValidationError("regardingEntityType and a non-empty regardingRecordId are required.")));
            }

            var entitySet = RegardingNameFields.EntitySetName(type.ToLowerInvariant());
            return entitySet is null
                ? (null, Denial.Problem(ValidationError($"'{type}' is not a supported regarding record type.")))
                : (entitySet, null);
        }

        /// <summary>
        /// The template's regarding entity set (null when the request names no regarding, or no template — the
        /// handler's 400), or the 400 a regarding type outside the catalogue gets.
        /// </summary>
        private (string? EntitySet, Denial? Invalid) TemplateRegardingTarget()
        {
            var request = Bound<CommunicationTemplateRenderRequest>();
            if (request is null
                || request.TemplateId == Guid.Empty
                || string.IsNullOrWhiteSpace(request.RegardingEntityType)
                || request.RegardingRecordId is not { } rid
                || rid == Guid.Empty)
            {
                return (null, null);
            }

            var type = request.RegardingEntityType.Trim();
            var entitySet = RegardingNameFields.EntitySetName(type.ToLowerInvariant());
            return entitySet is null
                ? (null, Denial.Problem(ValidationError($"'{type}' is not a supported regarding record type.")))
                : (entitySet, null);
        }

        /// <summary>
        /// No bearer token, or a caller that does not resolve to a Dataverse systemuser, denies — with the route's
        /// own deny answer, before any record is looked at, so the answer is the same for every id.
        /// </summary>
        public async Task<Denial?> CheckCallerPreconditionsAsync()
        {
            if (!string.IsNullOrWhiteSpace(_token)
                && await Safely("caller resolution", async () => await CallerSystemUserIdAsync() is not null))
            {
                return null;
            }

            _logger.LogWarning(
                "Communication record authorization DENIED on {Route}: no bearer token or no resolvable caller (fail closed)",
                _route);
            return RouteDenial();
        }

        /// <summary>The route's deny answer for a reason that does not depend on the record.</summary>
        private Denial RouteDenial() => _route switch
        {
            CommunicationRecordRoute.Send => Forbidden(SendDenyReasonCode),
            CommunicationRecordRoute.SendBulk => Forbidden(SendBulkDenyReasonCode),
            CommunicationRecordRoute.TemplateRender => Forbidden(TemplateRenderDenyReasonCode),
            CommunicationRecordRoute.CreateRecordThread => Forbidden(ThreadCreateDenyReasonCode),
            CommunicationRecordRoute.ConfirmAffinity => Denial.Of(TypedResults.Ok(RecordAffinityConfirmationResult.None)),
            CommunicationRecordRoute.Archive
                or CommunicationRecordRoute.SuggestAssociations => Denial.Problem(CommunicationNotFound(RouteGuid("id"))),
            CommunicationRecordRoute.CreateAdHocTask
                or CommunicationRecordRoute.TaskUndo => Denial.Problem(CommunicationNotFound(RouteGuid("communicationId"))),
            CommunicationRecordRoute.ProposalApply
                or CommunicationRecordRoute.ProposalDismiss
                or CommunicationRecordRoute.ProposalCreateTaskApply
                or CommunicationRecordRoute.ProposalUndo => Denial.Problem(ProposalNotFound(RouteGuid("reviewLogId"))),
            CommunicationRecordRoute.AccountVerify => Denial.Problem(AccountNotFound(RouteGuid("id"))),
            CommunicationRecordRoute.ThreadRename => ThreadWriteDenial("THREAD_RENAME_FORBIDDEN"),
            CommunicationRecordRoute.ThreadPin => ThreadWriteDenial("THREAD_PIN_FORBIDDEN"),
            CommunicationRecordRoute.ThreadDeactivate => ThreadWriteDenial("THREAD_DELETE_FORBIDDEN"),
            CommunicationRecordRoute.Refile => RefileDenial(),
            _ => MessageWriteDenial(),
        };

        // ── Route families ───────────────────────────────────────────────────────────────────────

        public async Task<Denial?> AuthorizeVisibleCommunicationAsync(string routeKey)
        {
            var id = RouteGuid(routeKey);
            return await CanSeeCommunicationAsync(id) ? null : Denial.Problem(CommunicationNotFound(id));
        }

        public async Task<Denial?> AuthorizeArchiveAsync()
        {
            var id = RouteGuid("id");
            if (!await CanSeeCommunicationAsync(id))
                return Denial.Problem(CommunicationNotFound(id));

            // The archive creates sprk_document rows that carry sprk_relatedcommunication (AppendTo on the
            // communication) — app-only, so the caller must be able to create a document themselves (G5).
            if (!await HasRightsAsync(CommunicationEntitySet, id, AccessRights.AppendTo)
                || !await HoldsPrivilegeAsync(CreateDocumentPrivilege))
                return Forbidden(ArchiveDenyReasonCode);

            return null;
        }

        public async Task<Denial?> AuthorizeConfirmAffinityAsync()
        {
            // NFR-04: this route never fails the user's confirmation. Every deny is EXACTLY what a non-existent
            // communication id answers today — 200 with zero signals recorded — so AffinityStore is never reached.
            var noOp = Denial.Of(TypedResults.Ok(RecordAffinityConfirmationResult.None));

            var id = RouteGuid("id");
            var request = Bound<RecordAffinityConfirmationRequest>();
            var field = string.IsNullOrWhiteSpace(request?.TargetEntityType)
                ? null
                : RegardingFieldMap.FieldFor(request.TargetEntityType.Trim());
            if (field is null || !Guid.TryParse(request!.TargetRecordId, out var targetId) || targetId == Guid.Empty)
                return noOp;

            // The learning signal is only honest when the human's regarding write really happened: the caller's
            // own read of the communication must show the typed lookup for that type set to that record.
            var lookupColumn = $"_{field}_value";
            var row = await ReadVisibleCommunicationAsync(id, new[] { lookupColumn });
            // Fix round 3e: through the one fail-closed lookup reader. A column the read did not return is unreadable, an explicit
            // null is not filed; neither shows the typed lookup set to the target, so both are the no-op.
            if (row is null || !Guid.TryParse(ExternalMultiRootRule.LookupOf(row, lookupColumn), out var filedTo) || filedTo != targetId)
                return noOp;

            return await HasRightsAsync(CommunicationEntitySet, id, AccessRights.Write) ? null : noOp;
        }

        public async Task<Denial?> AuthorizeCreateRecordThreadAsync()
        {
            // The shape was checked before the caller preconditions (CheckRequestShape); re-derived, never assumed.
            var (entitySet, invalid) = RecordThreadTarget();
            if (invalid is not null || entitySet is null)
                return invalid ?? Forbidden(ThreadCreateDenyReasonCode);

            // #4641: Read as well as AppendTo. A conversation is read through its record, so a caller with AppendTo alone would create one
            // they cannot use.
            return await ReadAndAppendToDenialAsync(
                [(entitySet, Bound<CreateRecordThreadRequest>()!.RegardingRecordId)], ThreadCreateDenyReasonCode);
        }

        public async Task<Denial?> AuthorizeCreateAdHocTaskAsync()
        {
            var communicationId = RouteGuid("communicationId");
            if (!await CanSeeCommunicationAsync(communicationId))
                return Denial.Problem(CommunicationNotFound(communicationId));

            var request = Bound<CreateAdHocTaskRequest>();
            var regardingEntity = request?.RegardingEntity?.Trim();
            if (request is null
                || string.IsNullOrWhiteSpace(regardingEntity)
                || request.RegardingRecordId is not { } regardingId
                || regardingId == Guid.Empty)
            {
                // Nothing to attach to: the handler (400) and the service (422) refuse before any write.
                return null;
            }

            return await AuthorizeTaskCreateAsync(regardingEntity, regardingId, request.AssignedTo, CreateTaskDenyReasonCode);
        }

        public async Task<Denial?> AuthorizeVisibleProposalAsync()
        {
            var reviewLogId = RouteGuid("reviewLogId");
            var proposal = await LoadProposalAsync(reviewLogId);
            return proposal is not null && await CanSeeCommunicationAsync(proposal.CommunicationId)
                ? null
                : Denial.Problem(ProposalNotFound(reviewLogId));
        }

        public async Task<Denial?> AuthorizeProposalCreateTaskApplyAsync()
        {
            var reviewLogId = RouteGuid("reviewLogId");
            var proposal = await LoadProposalAsync(reviewLogId);
            if (proposal is null || !await CanSeeCommunicationAsync(proposal.CommunicationId))
                return Denial.Problem(ProposalNotFound(reviewLogId));

            if (string.IsNullOrWhiteSpace(proposal.TargetEntity)
                || !Guid.TryParse(proposal.TargetRecordId, out var targetId)
                || targetId == Guid.Empty)
            {
                // A malformed proposal names no record: the service refuses it (422) before any write.
                return null;
            }

            var request = Bound<ApplyCreateTaskRequest>();
            return await AuthorizeTaskCreateAsync(proposal.TargetEntity, targetId, request?.AssignedTo, CreateTaskApplyDenyReasonCode);
        }

        public async Task<Denial?> AuthorizeAccountVerifyAsync()
        {
            // The verify overwrites the account's verification columns and acts on its mailbox — Write on the record.
            var id = RouteGuid("id");
            return await HasRightsAsync(CommunicationAccountEntitySet, id, AccessRights.Write)
                ? null
                : Denial.Problem(AccountNotFound(id));
        }

        public async Task<Denial?> AuthorizeThreadWriteAsync()
        {
            // A rename, pin or deactivate writes the SHARED thread record: Write on it (owner D1), not just Read.
            var threadId = RouteGuid("threadId");
            return await HasRightsAsync(ThreadEntitySet, threadId, AccessRights.Write) ? null : RouteDenial();
        }

        public async Task<Denial?> AuthorizeMessageWriteAsync()
        {
            // Task 156: THE Write-on-C rule (CommunicationWriteRule), asked with the caller's token; the delegated re-file of an
            // email document asks the same rule.
            var id = RouteGuid("id");
            return await Safely($"rights on {CommunicationEntitySet}", () =>
                    CommunicationWriteRule.MayWriteCommunicationAsync(CallerRights, id, Ct))
                ? null
                : RouteDenial();
        }

        /// <summary>The thread handlers' own visibility-deny body, so "cannot write" and "cannot see / does not exist" read alike.</summary>
        private static Denial ThreadWriteDenial(string code) => Denial.Problem(new SdapProblemException(
            code: code,
            title: "Forbidden",
            detail: "The thread does not exist or is not visible to the caller.",
            statusCode: 403));

        /// <summary>Task 147 r1c: the filing route's deny — the same words for a communication that does not exist, one the
        /// caller cannot see and one they cannot write (no existence oracle).</summary>
        private static Denial RefileDenial() => Denial.Problem(new SdapProblemException(
            code: RefileDenyCode,
            title: "Forbidden",
            detail: "The communication does not exist or is not visible to the caller, or the caller may not change it.",
            statusCode: 403));

        /// <summary>The message-deactivate handler's own visibility-deny body.</summary>
        private static Denial MessageWriteDenial() => Denial.Problem(new SdapProblemException(
            code: "MESSAGE_DELETE_FORBIDDEN",
            title: "Forbidden",
            detail: "The message does not exist or is not visible to the caller.",
            statusCode: 403));

        public async Task<Denial?> AuthorizeTemplateRenderAsync()
        {
            var request = Bound<CommunicationTemplateRenderRequest>();
            if (request is null || request.TemplateId == Guid.Empty)
            {
                // The handler's 400 — nothing to authorize.
                return null;
            }

            // The type allow-list was checked before the caller preconditions (CheckRequestShape); re-derived here.
            var (entitySet, invalid) = TemplateRegardingTarget();
            if (invalid is not null)
                return invalid;

            if (entitySet is not null
                && !await HasRightsAsync(entitySet, request.RegardingRecordId!.Value, AccessRights.Read))
                return Forbidden(TemplateRenderDenyReasonCode);

            // The template body is fetched app-only inside EmailTemplateService (G5: checked as the user, read as the
            // app). A template the caller cannot read gets EXACTLY the answer a non-existent one gets.
            return await CanReadTemplateAsync(request.TemplateId)
                ? null
                : Denial.Of(CommunicationTemplateEndpoints.TemplateNotFound(request.TemplateId));
        }

        public async Task<Denial?> AuthorizeSendAsync()
        {
            var request = Bound<SendCommunicationRequest>();
            if (request is null)
                return null; // nothing bound — the framework / handler reject the request

            return await AuthorizeSendBodyAsync(
                request.AttachmentDocumentIds,
                request.ThreadId,
                request.InheritRegardingFromCommunicationId,
                request.Associations,
                SendDenyReasonCode,
                isMessage: request.CommunicationType == CommunicationType.Message);
        }

        public async Task<Denial?> AuthorizeSendBulkAsync()
        {
            var request = Bound<BulkSendRequest>();
            if (request is null)
                return null;

            // Once for the WHOLE request, before the first per-recipient send: a deny is one 403, never a 207 with
            // per-recipient failures (which would still have sent to the recipients before the failing one). It names no thread,
            // so the Message thread rule (#4319, step 3b) never applies to it.
            return await AuthorizeSendBodyAsync(
                request.AttachmentDocumentIds, threadId: null, inheritFrom: null, request.Associations, SendBulkDenyReasonCode);
        }

        // ── Shared checks ───────────────────────────────────────────────────────────────────────

        private async Task<Denial?> AuthorizeSendBodyAsync(
            string[]? attachmentIds,
            Guid? threadId,
            Guid? inheritFrom,
            CommunicationAssociation[]? associations,
            string reasonCode,
            bool isMessage = false)
        {
            // SendAsync's own cap, BEFORE any rights query: 151 ids must not cost 151 Dataverse round trips.
            if (attachmentIds is { Length: > MaxAttachmentCount })
                return Denial.Problem(AttachmentLimitExceeded(attachmentIds.Length));

            // (1) Attachments: the decision the document download route makes (operation "read", then - task 188
            //     round 4b - THE external document narrowing, InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync).
            //     Emailing an attachment adds no capability only because the caller could download the same bytes, and
            //     the download route refuses a document the narrowing hides (an internal-only email's .eml, a
            //     Restricted document or one under a Restricted parent) to a caller who is not an internal systemuser;
            //     so the send refuses it too. An unparseable id, an unreadable or hidden attachment, and a narrowing
            //     fault all get the same body.
            var attachmentDocumentIds = new List<Guid>();
            foreach (var raw in (attachmentIds ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(raw, out var documentId) || documentId == Guid.Empty)
                    return Forbidden(reasonCode);
                attachmentDocumentIds.Add(documentId);
            }

            if (attachmentDocumentIds.Count > 0 && !await CanReadDocumentsAsync(attachmentDocumentIds.Distinct().ToList()))
                return Forbidden(reasonCode);

            // (2) The thread the message is stamped into (and its participants granted access to).
            if (threadId is { } tid && !await CanSeeThreadAsync(tid))
                return Forbidden(reasonCode);

            // (3) Associations and every regarding record copied from the inherit-from communication: AppendTo.
            var targets = new List<(string EntitySet, Guid RecordId)>();
            var alsoRead = new HashSet<(string EntitySet, Guid RecordId)>(); // #4319, #4654: the targets that need Read too
            foreach (var association in associations ?? Array.Empty<CommunicationAssociation>())
            {
                var set = string.IsNullOrWhiteSpace(association?.EntityType)
                    ? null
                    : RegardingNameFields.EntitySetName(association.EntityType.Trim().ToLowerInvariant());
                if (set is null || association!.EntityId == Guid.Empty)
                    return Forbidden(reasonCode);
                targets.Add((set, association.EntityId));
                if (isMessage)
                    alsoRead.Add((set, association.EntityId));
            }

            // (3b) A send into a thread is checked against the record the thread is filed under, whether or not it names a record of
            //      its own: the thread's anchor, read as the caller, in the priority order the send uses
            //      (CommunicationService.ApplyTargetThreadAsync). A thread that cannot be read is a deny (fail closed); a thread with no
            //      regarding adds no target; a record the send also names is one target (the rights query is over distinct records).
            //      An email needs AppendTo there: its sender has it in their mailbox. #4319: a MESSAGE needs Read as well, because it
            //      is read through that record, so a sender with AppendTo alone could not see their own message.
            //      Known limit: the thread may be filed under another record between this check and the join.
            if (threadId is { } regardingThreadId)
            {
                CommunicationThreadReadService.ThreadRegardingTarget? threadRegarding = null;
                var threadRead = await Safely("thread regarding read", async () =>
                {
                    threadRegarding = await Required<CommunicationThreadReadService>()
                        .ReadVisibleThreadRegardingAsync(regardingThreadId, User, Ct);
                    return threadRegarding is not null;
                });
                if (!threadRead)
                    return Forbidden(reasonCode);

                if (threadRegarding!.EntityType is { } threadRecordType && threadRegarding.RecordId is { } threadRecordId)
                {
                    var set = RegardingNameFields.EntitySetName(threadRecordType);
                    if (set is null)
                        return Forbidden(reasonCode); // a thread regarding we cannot address is never guessed
                    targets.Add((set, threadRecordId));
                    if (isMessage)
                        alsoRead.Add((set, threadRecordId));
                }
            }

            if (inheritFrom is { } sourceId)
            {
                // Every lookup that files a communication, the IP right and the IP family included (FilingRegardingFields). Those two are
                // not in RegardingFieldMap.All until #4023, so a source filed under one names a record this route cannot address: the
                // send is refused below, before anything is sent, also when the source is filed under another record as well.
                var lookupColumns = RegardingFieldMap.FilingRegardingFields.Select(field => $"_{field}_value").ToArray();
                var source = await ReadVisibleCommunicationAsync(sourceId, lookupColumns);
                if (source is null)
                    return Forbidden(reasonCode);

                foreach (var field in RegardingFieldMap.FilingRegardingFields)
                {
                    // Fix round 3e: a Web API row lists an empty lookup as an explicit JSON null (not filed: nothing to copy). A
                    // column the read did not return, or one that is not a GUID, is UNREADABLE: which record the send would be
                    // filed against is unknown, so it is denied like any other regarding we cannot address, never skipped.
                    var copied = ExternalMultiRootRule.LookupOf(source, $"_{field}_value");
                    if (copied is null)
                        continue;
                    if (!Guid.TryParse(copied, out var copiedId))
                        return Forbidden(reasonCode);
                    if (copiedId == Guid.Empty)
                        continue;

                    var entityLogicalName = RegardingFieldMap.All.FirstOrDefault(x => x.RegardingField == field).EntityLogicalName;
                    var set = RegardingNameFields.EntitySetName(entityLogicalName); // no set for a field that is not in the map (its name is null)
                    if (set is null)
                        return Forbidden(reasonCode); // a copied regarding we cannot address is never guessed
                    targets.Add((set, copiedId));
                }
            }

            // (4) #4641: a MESSAGE that names no thread is read through the records it is filed under, so its sender needs Read as well as
            //     AppendTo on every one of them, named or inherited (the same lists the send files it under). With no record there is
            //     nothing to ask. An email, a bulk send and a Message into a thread (#4319) keep the rule below.
            if (isMessage && threadId is null)
            {
                return await ReadAndAppendToDenialAsync(targets, reasonCode)
                    ?? await CoreRecordDenialAsync(associations, inheritsRecords: inheritFrom is not null, reasonCode);
            }

            // #4319, #4654: a MESSAGE into a thread needs Read as well as AppendTo on the thread's record and on every record it names. The
            // core record those belong to (an invoice's matter) is not asked here: a member of the thread's record may reply without
            // it, and the send makes sure its sender can read the filed message (CommunicationService.SendMessageAsync).
            return await HaveRightsOnAllAsync(targets, AccessRights.AppendTo, alsoRead) ? null : Forbidden(reasonCode);
        }

        /// <summary>
        /// #4641: the send also files a Message under the core record of its FIRST association (an invoice's matter;
        /// <c>CommunicationService.MapAssociationFieldsAsync</c>), so its sender needs Read and AppendTo there too. The same derivation
        /// answers here (<see cref="Services.Dataverse.CoreAncestorResolver"/>), asked only once the named records are allowed, so a
        /// record that does not exist and one the caller may not use stay one answer. A record copied from another communication needs
        /// no such step: that row already carries its core record. A derivation that was not answered is the 503; one that can never be
        /// answered (no such record, or more than one core record) is the route's 403.
        /// </summary>
        private async Task<Denial?> CoreRecordDenialAsync(
            CommunicationAssociation[]? associations, bool inheritsRecords, string reasonCode)
        {
            if (associations is not { Length: > 0 } || associations[0] is not { } primary)
                return null;

            Services.Dataverse.CoreAncestorResult? derived = null;
            await Safely("core record of the first association", async () =>
            {
                derived = await Required<Services.Dataverse.CoreAncestorResolver>().ResolveStampsAsync(
                    primary.EntityType.Trim().ToLowerInvariant(), primary.EntityId, Ct, Services.Dataverse.CoreAncestorIntent.ReadOnly);
                return derived.Succeeded;
            });

            if (derived is not { Succeeded: true })
                return derived is { IsPermanent: true } ? Forbidden(reasonCode) : NotAnswered();

            // #4654: whether the Message joins the named record's own thread, which its members read, not a core record's (an invoice
            // filed under a work assignment only): the named record comes before every other record the row will carry. Then, as in a
            // thread that is named, the send makes sure its sender can read it. A record copied from another communication may come
            // first, so with one this stays the strict check.
            var joinsItsOwnThread = !inheritsRecords
                && associations.Skip(1).Select(other => other.EntityType).Concat(derived.Stamps.Select(stamp => stamp.EntityType))
                    .All(other => RegardingFieldMap.ComesBefore(primary.EntityType, other));

            var targets = new List<(string EntitySet, Guid RecordId)>();
            foreach (var stamp in derived.Stamps)
            {
                if (joinsItsOwnThread)
                    continue;

                // The IP family is a core record too (a Task or an analysis under a family or a right carries it). It is addressed here only:
                // EntitySetName is the routes' allow-list of what a caller may NAME, and lists no IP table until #4023.
                var set = Services.Dataverse.FieldMapping.MappingSourceReadProbe.IsIpFamilySource(stamp.EntityType)
                    ? Services.Dataverse.FieldMapping.MappingSourceReadProbe.IpFamilyEntitySet
                    : RegardingNameFields.EntitySetName(stamp.EntityType);
                if (set is null)
                    return Forbidden(reasonCode); // a core record we cannot address is never guessed
                targets.Add((set, stamp.RecordId));
            }

            return await ReadAndAppendToDenialAsync(targets, reasonCode);
        }

        /// <summary>
        /// #4641: Read and AppendTo on every one of <paramref name="targets"/>, asked as the caller. <c>null</c> when all are held. A right
        /// that is answered and missing on any of them is the route's 403, whatever is known about the others; with none missing, one that
        /// was not answered is the 503 (<see cref="AccessCheckUnavailable"/>), never a 403 and never allowed. A record that does not exist
        /// and one the caller has no access to are one answer (the probe's authorization-gate question). Asked one after another: a body
        /// can name many records, and the first missing right ends it.
        /// </summary>
        private async Task<Denial?> ReadAndAppendToDenialAsync(
            IReadOnlyList<(string EntitySet, Guid RecordId)> targets, string reasonCode)
        {
            const AccessRights needed = AccessRights.Read | AccessRights.AppendTo;
            var unanswered = false;
            foreach (var (entitySet, recordId) in targets.Distinct())
            {
                if (recordId == Guid.Empty)
                    return Forbidden(reasonCode);

                AccessRights? rights = null;
                var answered = await Safely($"rights on {entitySet}", async () =>
                {
                    rights = await Required<CallerRecordAccessProbe>()
                        .GetCallerRightsForAuthorizationGateOrUnknownAsync(_token, entitySet, recordId, Ct);
                    return rights is not null;
                });

                if (!answered)
                {
                    unanswered = true;
                    continue;
                }

                KeepRights(_http, (entitySet, recordId), rights!.Value);
                if ((rights.Value & needed) != needed)
                    return Forbidden(reasonCode);
            }

            return unanswered ? NotAnswered() : null;
        }

        /// <summary>#4641: the 503 for a rights question Dataverse did not answer, logged without the record.</summary>
        private Denial NotAnswered()
        {
            _logger.LogWarning(
                "Communication record authorization on {Route} for caller {UserId} was not answered; nothing is written (503)",
                _route, CallerResolution.ResolveObjectId(User));
            return Denial.Problem(AccessCheckUnavailable());
        }

        /// <summary>Read and AppendTo on the regarding record, Create on sprk_event, and Assign when the owner is someone else.</summary>
        /// <remarks>Read as well as AppendTo (#3317, the owner's D-3181 rule extended, 2026-11-27): the create copies the regarding
        /// record's name onto the new task app-only (<c>TaskActionCore</c>, <c>sprk_regardingrecordname</c>) and the caller then reads that
        /// task back. AppendTo does not imply Read, so a caller who may attach to a record but not read it would learn its name. The
        /// deny is unchanged: the same 403 and reason code, also for a record that does not exist.</remarks>
        private async Task<Denial?> AuthorizeTaskCreateAsync(
            string regardingEntity, Guid regardingId, Guid? assignedTo, string reasonCode)
        {
            // A type outside the live-verified catalogue (e.g. sprk_communication, sprk_recordtype_ref, which
            // TaskActionCore also accepts) is denied, never guessed.
            var entitySet = RegardingNameFields.EntitySetName(regardingEntity.Trim().ToLowerInvariant());
            if (entitySet is null
                || !await HasRightsAsync(entitySet, regardingId, AccessRights.Read | AccessRights.AppendTo)
                || !await HoldsPrivilegeAsync(CreateEventPrivilege))
                return Forbidden(reasonCode);

            // Naming SOMEONE ELSE as the task's owner is an Assign. Kept at the sweep integration with task 146: 146 owns
            // a task filed under an ownership parent by that parent's team (the supplied owner is ignored), but under a
            // regarding that is NOT an ownership parent (a contact, an account, an organization) TaskActionCore still
            // takes the supplied owner's business unit for the owning team — so the supplied owner still decides where
            // the row lives. Naming oneself needs no Assign privilege.
            if (assignedTo is { } owner)
            {
                var caller = await CallerSystemUserIdAsync();
                if (caller is null)
                    return Forbidden(reasonCode);
                if (owner != caller.Value && !await HoldsPrivilegeAsync(AssignEventPrivilege))
                    return Forbidden(reasonCode);
            }

            return null;
        }

        private Denial Forbidden(string reasonCode)
        {
            _logger.LogWarning(
                "Communication record authorization DENIED on {Route} for caller {UserId}: {ReasonCode}",
                _route, CallerResolution.ResolveObjectId(User), reasonCode);
            return Denial.Of(ProblemDetailsHelper.Forbidden(reasonCode, traceId: _http.TraceIdentifier), reasonCode);
        }

        // ── Seams, each fail-closed: a missing seam or any fault answers "no" ────────────────────

        private Task<bool> CanSeeCommunicationAsync(Guid id) =>
            Safely("communication visibility", async () => await ReadVisibleCommunicationCoreAsync(id, null) is not null);

        private async Task<IReadOnlyDictionary<string, JsonElement>?> ReadVisibleCommunicationAsync(
            Guid id, IReadOnlyCollection<string> columns)
        {
            IReadOnlyDictionary<string, JsonElement>? row = null;
            await Safely("communication read", async () =>
            {
                row = await ReadVisibleCommunicationCoreAsync(id, columns);
                return row is not null;
            });
            return row;
        }

        private Task<IReadOnlyDictionary<string, JsonElement>?> ReadVisibleCommunicationCoreAsync(
            Guid id, IReadOnlyCollection<string>? columns) =>
            Required<CommunicationThreadReadService>().ReadVisibleCommunicationAsync(id, User, columns, Ct);

        private Task<bool> CanSeeThreadAsync(Guid threadId) =>
            Safely("thread visibility", () => Required<CommunicationThreadReadService>().CanCallerSeeThreadAsync(threadId, User, Ct));

        private Task<bool> HasRightsAsync(string entitySet, Guid recordId, AccessRights required) =>
            Safely($"rights on {entitySet}", () => CommunicationWriteRule.HoldsAsync(CallerRights, entitySet, recordId, required, Ct));

        /// <summary>The caller's rights, asked with their bearer token; the probe is resolved only when a question is asked (an
        /// empty id never resolves it, so a missing probe is logged only where it always was).</summary>
        private IRecordRightsSource CallerRights =>
            _callerRights ??= new CallerTokenRightsSource(Required<CallerRecordAccessProbe>, _token);

        /// <summary>The caller holds <paramref name="required"/> on every target, and Read as well on those in
        /// <paramref name="alsoRead"/>, all from one rights query.</summary>
        private Task<bool> HaveRightsOnAllAsync(
            IReadOnlyList<(string EntitySet, Guid RecordId)> targets, AccessRights required,
            IReadOnlySet<(string EntitySet, Guid RecordId)> alsoRead) =>
            Safely("rights on the body records", async () =>
            {
                var distinct = targets.Distinct().ToList();
                if (distinct.Count == 0)
                    return true;
                var rights = await Required<CallerRecordAccessProbe>().GetCallerRightsForRecordsAsync(_token, distinct, Ct);
                if (rights.Count != distinct.Count)
                    return false;
                for (var i = 0; i < distinct.Count; i++)
                    KeepRights(_http, distinct[i], rights[i]);
                return rights.Zip(distinct, (held, target) =>
                    {
                        var needed = alsoRead.Contains(target) ? required | AccessRights.Read : required;
                        return (held & needed) == needed;
                    }).All(holds => holds);
            });

        private Task<bool> HoldsPrivilegeAsync(string privilegeName) =>
            Safely($"privilege {privilegeName}", () =>
                Required<CallerRecordAccessProbe>().CallerHoldsPrivilegeAsync(_token, privilegeName, Ct));

        private Task<bool> CanReadDocumentsAsync(IReadOnlyCollection<Guid> documentIds) =>
            Safely("document read", async () =>
            {
                var userId = CallerResolution.ResolveObjectId(User);
                if (string.IsNullOrEmpty(userId))
                    return false;

                var result = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                    _http, Required<AuthorizationService>(), userId, documentIds, "read", _token,
                    "communication-send-attachments", _logger, Ct);
                return result.IsAllowed;
            });

        private Task<bool> CanReadTemplateAsync(Guid templateId) =>
            Safely("template read", async () =>
            {
                var caller = await CallerSystemUserIdAsync();
                if (caller is null)
                    return false;

                var rows = await Required<IImpersonatedCommunicationQuery>().QueryAsync(
                    TemplateEntitySet,
                    $"$select=templateid&$filter=templateid eq {templateId}&$top=1",
                    caller.Value,
                    Ct);
                return rows.Count > 0;
            });

        private async Task<Guid?> CallerSystemUserIdAsync()
        {
            if (_callerSystemUserId is { } known)
                return known;

            var resolution = await Required<ICallerSystemUserResolver>().ResolveAsync(User, Ct);
            if (resolution.IsResolved && Guid.TryParse(resolution.SystemUserId, out var id) && id != Guid.Empty)
            {
                _callerSystemUserId = id;
                return id;
            }

            return null;
        }

        /// <summary>The proposal's communication and target, read app-only (as the queue feed does); never returned.</summary>
        private async Task<ProposalRow?> LoadProposalAsync(Guid reviewLogId)
        {
            ProposalRow? proposal = null;
            await Safely("proposal load", async () =>
            {
                var row = await Required<IGenericEntityService>().RetrieveAsync(
                    EmailReviewLogEntity,
                    reviewLogId,
                    new[] { ProposalCommunicationColumn, "sprk_targetentity", "sprk_targetrecordid" },
                    Ct);

                var communication = row.GetAttributeValue<EntityReference>(ProposalCommunicationColumn);
                if (communication is null || communication.Id == Guid.Empty)
                    return false;

                proposal = new ProposalRow(
                    communication.Id,
                    row.GetAttributeValue<string>("sprk_targetentity")?.Trim(),
                    row.GetAttributeValue<string>("sprk_targetrecordid")?.Trim());
                return true;
            });
            return proposal;
        }

        private sealed record ProposalRow(Guid CommunicationId, string? TargetEntity, string? TargetRecordId);

        /// <summary>Runs one check; a missing seam or any fault (other than the request being aborted) is a "no".</summary>
        private async Task<bool> Safely(string what, Func<Task<bool>> check)
        {
            try
            {
                return await check();
            }
            catch (OperationCanceledException) when (Ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Communication record authorization: {Check} faulted on {Route}; denying (fail closed)", what, _route);
                return false;
            }
        }

        private T Required<T>() where T : notnull => _services.GetRequiredService<T>();

        private T? Bound<T>() where T : class => _arguments.OfType<T>().FirstOrDefault();

        private Guid RouteGuid(string key) =>
            _http.Request.RouteValues.TryGetValue(key, out var raw) && Guid.TryParse(raw?.ToString(), out var id)
                ? id
                : Guid.Empty;
    }
}
