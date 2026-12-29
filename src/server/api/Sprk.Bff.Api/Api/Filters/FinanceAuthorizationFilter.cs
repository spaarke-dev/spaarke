using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// Extension methods for adding <see cref="FinanceAuthorizationFilter"/> to finance (and scorecard)
/// routes. Follows ADR-008: the per-resource decision is an endpoint filter in each route's own fluent
/// chain, so RouteAuthorizationGuardTests Rule A can see it.
/// </summary>
/// <remarks>
/// <para><b>Each route declares exactly what it authorizes</b> (unified-access-control-r2 task 130,
/// defect C8). The filter used to walk a fallback chain — route matterId → documentId → invoiceId → id →
/// query matterId → documentId → invoiceId — and evaluate whatever it found first against
/// <c>sprk_documents</c>. That made three separate defects:</para>
/// <list type="bullet">
///   <item>the summary route checked a MATTER id as if it were a document, so it denied every caller;</item>
///   <item>confirm/reject read their ids from the BODY, which the chain never looked at, so a caller could
///   append <c>?documentId=&lt;a document I can write&gt;</c> and have the handler act on a different
///   body id;</item>
///   <item>invoice search authorized an optional <c>?documentId=</c> and then ran a tenant-wide search.</item>
/// </list>
/// <para>Now a route supplies either a fixed (route key, entity set, operation) or a resolver that reads the
/// SAME source its handler binds and returns the full list of checks. There is no fallback: a route whose
/// declaration yields no check is denied.</para>
/// <para><b>Not finance-only.</b> It is the one filter that authorizes several BODY-declared ids per route, so
/// the analysis routes (task 162) reuse it rather than adding another filter (CLAUDE.md §11).
/// (<c>POST /api/ai/document-intelligence/associate-record</c>, its first non-finance user under task 146 r1, was deleted
/// by task 164.)</para>
/// </remarks>
public static class FinanceAuthorizationFilterExtensions
{
    /// <summary>
    /// Authorizes <paramref name="operation"/> on the record of the FIXED entity set
    /// <paramref name="entitySetName"/> whose id is the route value <paramref name="routeKey"/>.
    /// </summary>
    /// <param name="builder">The endpoint convention builder.</param>
    /// <param name="operation">The <see cref="OperationAccessPolicy"/> key (e.g. "finance.read").</param>
    /// <param name="entitySetName">
    /// A constant entity SET name — use one of the <see cref="FinanceAuthorizationFilter"/> constants. The
    /// entity type is fixed by the route, never taken from request input, and never pluralized.
    /// </param>
    /// <param name="routeKey">The route parameter the handler binds (e.g. "matterId").</param>
    /// <param name="denial">How a denial is rendered — see <see cref="FinanceDenial"/>.</param>
    public static TBuilder AddFinanceAuthorizationFilter<TBuilder>(
        this TBuilder builder,
        string operation,
        string entitySetName,
        string routeKey,
        FinanceDenial denial = FinanceDenial.Forbidden) where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);

        return builder.AddFinanceAuthorizationFilter(
            context => FinanceAuthorizationTargets.FromRoute(context, routeKey, entitySetName, operation),
            denial);
    }

    /// <summary>
    /// Authorizes every check the <paramref name="resolveTargets"/> declaration returns for this request.
    /// Use for routes whose ids come from the request BODY or QUERY: the resolver reads the same source the
    /// handler binds, validates it, and names each (entity set, id, operation) the handler acts on.
    /// </summary>
    public static TBuilder AddFinanceAuthorizationFilter<TBuilder>(
        this TBuilder builder,
        Func<EndpointFilterInvocationContext, FinanceAuthorizationTargets> resolveTargets,
        FinanceDenial denial = FinanceDenial.Forbidden) where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(resolveTargets);

        // The marker lets FinanceStepZeroCoverageGuardTests see, from the route table, that this route runs the filter that
        // honours FinanceInternalCallersOnly (a flag on a route without the filter would be inert).
        builder.WithMetadata(FinanceAuthorizationFilterAttached.Instance);

        return builder.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var authService = services.GetRequiredService<AuthorizationService>();
            // Only the Privilege path uses the probe; GetService so a route that never asks one does not
            // depend on it. A Privilege check with no probe denies (see EvaluateAsync).
            var filter = new FinanceAuthorizationFilter(
                authService, resolveTargets, denial, services.GetService<CallerRecordAccessProbe>());
            return await filter.InvokeAsync(context, next);
        });
    }

    /// <summary>
    /// Switches on step 0 (procedure-and-file-model section 5.3; ebilling-r1 task 099) for every route of
    /// <paramref name="builder"/>: <see cref="FinanceAuthorizationFilter"/> refuses a caller whose systemuser is flagged
    /// <c>sprk_isexternal</c>, has no row, or whose flag cannot be read, BEFORE the route's target declaration runs and
    /// before any record check, answering with the route's own denial. Set once per <c>/api/finance</c> route group
    /// (owner 2026-10-21: every <c>/api/finance</c> route); FinanceStepZeroCoverageGuardTests fails a route without it.
    /// </summary>
    public static TBuilder RequireInternalFinanceCaller<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(FinanceInternalCallersOnly.Instance);
}

/// <summary>
/// Endpoint metadata: the route admits internal callers only, so <see cref="FinanceAuthorizationFilter"/> runs step 0
/// (procedure-and-file-model section 5.3). Add it with
/// <see cref="FinanceAuthorizationFilterExtensions.RequireInternalFinanceCaller{TBuilder}"/>.
/// </summary>
public sealed class FinanceInternalCallersOnly
{
    public static readonly FinanceInternalCallersOnly Instance = new();

    private FinanceInternalCallersOnly()
    {
    }
}

/// <summary>
/// Endpoint metadata implemented by the marker of every filter that honours <see cref="FinanceInternalCallersOnly"/> by running
/// step 0 (<see cref="FinanceAuthorizationFilter.EvaluateStepZeroAsync"/>) before any record read: today
/// <see cref="FinanceAuthorizationFilterAttached"/> and the file download's <c>StoredFileAccessFilterAttached</c> (ebilling-r1
/// task 090). FinanceStepZeroCoverageGuardTests requires it on every <c>/api/finance</c> route; a marker may implement it only when
/// its filter runs step 0 first, and its own tests prove that (task 090: StoredFileEndpointsTests).
/// </summary>
public interface IFinanceStepZeroFilter
{
}

/// <summary>Endpoint metadata: the route runs <see cref="FinanceAuthorizationFilter"/> (read by the step-0 coverage guard).</summary>
public sealed class FinanceAuthorizationFilterAttached : IFinanceStepZeroFilter
{
    public static readonly FinanceAuthorizationFilterAttached Instance = new();

    private FinanceAuthorizationFilterAttached()
    {
    }
}

/// <summary>
/// The step-0 verdict for the request, under <see cref="FinanceAuthorizationFilter.StepZeroVerdictKey"/>. Only
/// <see cref="Internal"/> is ever stored, and only when step 0 ran and passed and the filter let the request through; a
/// refused request and an unflagged route carry no item. Read by task 113 (the banner is computed only for internal callers).
/// </summary>
public enum FinanceStepZeroVerdict
{
    Internal = 1,
}

/// <summary>The answer of <see cref="FinanceAuthorizationFilter.EvaluateStepZeroAsync"/>: admitted with the caller's systemuser, or refused with a reason.</summary>
public sealed record FinanceStepZeroResult
{
    private FinanceStepZeroResult(string? refusalReasonCode, Guid? systemUserId)
    {
        RefusalReasonCode = refusalReasonCode;
        SystemUserId = systemUserId;
    }

    /// <summary><c>null</c> when the caller is internal; otherwise the 403 reason code.</summary>
    public string? RefusalReasonCode { get; }

    /// <summary>The internal caller's <c>systemuserid</c>; <c>null</c> on a refusal.</summary>
    public Guid? SystemUserId { get; }

    /// <summary>True when step 0 admitted the caller.</summary>
    public bool IsInternal => RefusalReasonCode is null;

    internal static FinanceStepZeroResult Internal(Guid systemUserId) => new(null, systemUserId);

    internal static FinanceStepZeroResult Refused(string reasonCode) => new(reasonCode, null);
}

/// <summary>How a <see cref="FinanceAuthorizationFilter"/> denial is rendered.</summary>
public enum FinanceDenial
{
    /// <summary>
    /// 403 ProblemDetails carrying a machine-readable <c>reasonCode</c> (ADR-003 / ADR-019). A question Dataverse did not answer is
    /// <c>system_failure</c> (retry), never the reason of a missing right (#4351, #4489).
    /// </summary>
    Forbidden,

    /// <summary>
    /// The uniform 404 from <see cref="FinanceAuthorizationFilter.UniformRecordNotFound"/> — IDENTICAL for an
    /// absent record and for one the caller may not read, so the status is not an existence oracle. Used by
    /// the recalculate routes, whose handlers return the same response for a record that disappears between
    /// the check and the compute.
    /// </summary>
    UniformNotFound,

    /// <summary>
    /// The uniform 404 for a GENUINE denial only (no table privilege, a step-0 refusal of an external caller or of a caller with no
    /// systemuser row, no Read), and the route's 503 (<c>ebilling.submission.record_unavailable</c>, the submission read fault) for
    /// EVERY system-failure outcome: a step-0 flag or lookup read fault, a table-privilege read that has no complete answer
    /// (<see cref="CallerPrivilegeAnswer.Faulted"/>), a record-rights answer Dataverse did not complete (<see cref="AccessSnapshot.Faulted"/>,
    /// task 095g) whose rights do not hold the operation, a target declaration or check that threw, a missing probe or caller resolver.
    /// For a route whose 404 means "no match" (<c>GET /api/finance/invoice-submissions?internetMessageId=</c>, ebilling-r1 task 095a
    /// review F1, uac-r2 binding): it must NEVER answer the no-match 404 when it could not decide. Opt-in: every other route keeps
    /// <see cref="UniformNotFound"/> (404 for a fault too) or <see cref="Forbidden"/> (403 <c>system_failure</c>).
    /// </summary>
    UniformNotFoundFailClosed,

    /// <summary>
    /// <see cref="Forbidden"/>'s 403 with its <c>reasonCode</c> for exactly two reasons, a step-0 refusal (<c>internal_callers_only</c>)
    /// and a system failure (<c>system_failure</c>: a step-0 fault, a check that threw, a record-rights answer Dataverse did not complete
    /// (<see cref="AccessSnapshot.Faulted"/>) whose rights do not hold the operation, a table-privilege question with no complete answer);
    /// the uniform 404 for EVERY other denial (the caller holds no such rights on the record, it does not exist, no resolvable id, a table
    /// privilege not held, any reason added later). Task 123 fix
    /// round 1 inverted it to this allow-list of 403s, so a new deny reason can never expose itself. For a route whose wire contract tells
    /// "no such record" (404, do not retry) apart from "could not decide" (403 <c>system_failure</c>, retry): the internal supporting-file
    /// upload <c>POST /api/finance/invoices/{invoiceId}/files</c> (ebilling-r1 task 123, <c>projects/ebilling-r1/notes/123-upload-contract.md</c>),
    /// the only route that uses it. Opt-in: every other route keeps its mode.
    /// </summary>
    UniformNotFoundForRecord,
}

/// <summary>The answer of <see cref="FinanceAuthorizationFilter.EvaluateCheckForCallerAsync"/> for one check (ebilling-r1 task 084g).</summary>
/// <remarks><see cref="Faulted"/> is the zero value, so <c>default</c> is never <see cref="Allowed"/>.</remarks>
public enum FinanceCheckVerdict
{
    /// <summary>No answer: no caller, a missing service, a check that threw, or a system failure.</summary>
    Faulted = 0,

    /// <summary>Answered, and the caller does not hold it.</summary>
    Denied = 1,

    /// <summary>Answered, and the caller holds it.</summary>
    Allowed = 2,
}

/// <summary>Which authorization path a <see cref="FinanceAuthorizationCheck"/> takes.</summary>
public enum FinanceCheckPath
{
    /// <summary>
    /// The existing document path: <see cref="AuthorizationService.AuthorizeAsync"/> with the rule chain,
    /// against <c>sprk_documents</c>. Used for Write on a document (confirm / reject).
    /// </summary>
    Document,

    /// <summary>
    /// The entity-generic path: <see cref="AuthorizationService.GetCallerRecordAccessAsync"/> against the
    /// named entity set, then <see cref="OperationAccessPolicy.HasRequiredRights"/>.
    /// </summary>
    Record,

    /// <summary>
    /// A TABLE privilege the caller must hold (e.g. Create on <c>sprk_invoice</c>), asked of Dataverse as the
    /// caller through <see cref="CallerRecordAccessProbe.CallerPrivilegeAnswerAsync"/>. There is no record id:
    /// it answers "could this user create one", for a record the app is about to create on their behalf
    /// (task 130, owner decision G5). Build with <see cref="FinanceAuthorizationCheck.CallerPrivilege"/>.
    /// </summary>
    Privilege,
}

/// <summary>One (entity set, id, operation) the caller must be authorized for before the handler runs.</summary>
public sealed record FinanceAuthorizationCheck
{
    public required FinanceCheckPath Path { get; init; }

    /// <summary>A constant entity SET name (one of the <see cref="FinanceAuthorizationFilter"/> constants).</summary>
    public required string EntitySetName { get; init; }

    /// <summary>The record asked about. <see cref="Guid.Empty"/> only on the <see cref="FinanceCheckPath.Privilege"/> path.</summary>
    public required Guid RecordId { get; init; }

    /// <summary>
    /// The <see cref="OperationAccessPolicy"/> key that names the required rights — or, on the
    /// <see cref="FinanceCheckPath.Privilege"/> path, the Dataverse privilege name (which never reaches the policy).
    /// </summary>
    public required string Operation { get; init; }

    /// <summary>Where the id came from (e.g. "body.matterId") — logged on deny, never returned.</summary>
    public required string Source { get; init; }

    /// <summary>
    /// A check that the CALLER holds the Dataverse table privilege <paramref name="privilegeName"/> (any depth),
    /// e.g. <c>prvCreatesprk_analysis</c>. <paramref name="entitySetName"/>
    /// names the table the privilege governs, for the deny log only.
    /// </summary>
    public static FinanceAuthorizationCheck CallerPrivilege(string privilegeName, string entitySetName, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(privilegeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySetName);

        return new FinanceAuthorizationCheck
        {
            Path = FinanceCheckPath.Privilege,
            EntitySetName = entitySetName,
            RecordId = Guid.Empty,
            Operation = privilegeName,
            Source = source,
        };
    }
}

/// <summary>
/// The result of a route's authorization declaration: the checks to run, or a validation rejection
/// (400) that is returned BEFORE any Dataverse call.
/// </summary>
public sealed class FinanceAuthorizationTargets
{
    private FinanceAuthorizationTargets() { }

    public IReadOnlyList<FinanceAuthorizationCheck> Checks { get; private init; } = Array.Empty<FinanceAuthorizationCheck>();

    public IResult? Rejection { get; private init; }

    public static FinanceAuthorizationTargets Authorize(params FinanceAuthorizationCheck[] checks) =>
        new() { Checks = checks };

    public static FinanceAuthorizationTargets Reject(IResult rejection) =>
        new() { Rejection = rejection ?? throw new ArgumentNullException(nameof(rejection)) };

    /// <summary>
    /// A single Record-path check on the route value <paramref name="routeKey"/>. An unreadable or empty id
    /// yields NO check, which the filter denies — never a pass-through.
    /// </summary>
    internal static FinanceAuthorizationTargets FromRoute(
        EndpointFilterInvocationContext context, string routeKey, string entitySetName, string operation) =>
        context.HttpContext.Request.RouteValues.TryGetValue(routeKey, out var raw) && Guid.TryParse(raw?.ToString(), out var id)
            ? ForRecord(entitySetName, id, operation, "route." + routeKey)
            : Authorize();

    /// <summary>
    /// A single Record-path check on <paramref name="entitySetName"/>(<paramref name="recordId"/>): the declaration
    /// <see cref="FromRoute"/> makes once it has read the route value, and the one
    /// <see cref="FinanceAuthorizationFilter.AuthorizeMatterFinanceReadAsync"/> makes from its argument. An empty id yields NO
    /// check, which the filter denies (<see cref="FinanceAuthorizationFilter.NoTargetReasonCode"/>).
    /// </summary>
    internal static FinanceAuthorizationTargets ForRecord(string entitySetName, Guid recordId, string operation, string source) =>
        recordId == Guid.Empty
            ? Authorize()
            : Authorize(new FinanceAuthorizationCheck
            {
                Path = FinanceCheckPath.Record,
                EntitySetName = entitySetName,
                RecordId = recordId,
                Operation = operation,
                Source = source,
            });
}

/// <summary>What <see cref="FinanceAuthorizationFilter.AuthorizeMatterFinanceReadAsync"/> decided.</summary>
/// <remarks><see cref="UserContextRequired"/> is the zero value, so <c>default</c> is never <see cref="Allowed"/>.</remarks>
public enum MatterFinanceReadOutcome
{
    /// <summary>No request context, or no signed-in caller with a resolvable Entra <c>oid</c>. Nothing was read.</summary>
    UserContextRequired = 0,

    /// <summary>Refused, with the <c>reasonCode</c> the REST summary route's 403 carries for the same caller and matter.</summary>
    Refused = 1,

    /// <summary>The caller may read this matter's finance summary.</summary>
    Allowed = 2,
}

/// <summary>
/// The answer of <see cref="FinanceAuthorizationFilter.AuthorizeMatterFinanceReadAsync"/>: an outcome and the machine-readable
/// <c>reasonCode</c> of a refusal. It carries no <see cref="IResult"/> and no ProblemDetails, so a non-HTTP host (the MCP tool,
/// spaarkeai-mcp-bff-api-r2 task 033) renders it in its own error shape (ADR-019).
/// </summary>
public sealed record MatterFinanceReadAuthorization
{
    private MatterFinanceReadAuthorization(MatterFinanceReadOutcome outcome, string? reasonCode)
    {
        Outcome = outcome;
        ReasonCode = reasonCode;
    }

    /// <summary>The caller may read the matter's finance summary.</summary>
    public static readonly MatterFinanceReadAuthorization Allowed = new(MatterFinanceReadOutcome.Allowed, null);

    /// <summary>No request context or no signed-in caller (ADR-028 A10): <see cref="DataverseUserClientErrorCodes.UserContextRequired"/>.</summary>
    public static readonly MatterFinanceReadAuthorization UserContextRequired =
        new(MatterFinanceReadOutcome.UserContextRequired, DataverseUserClientErrorCodes.UserContextRequired);

    public MatterFinanceReadOutcome Outcome { get; }

    /// <summary>
    /// <c>null</c> when allowed. On a refusal, the <c>reasonCode</c> REST returns: a step-0 code
    /// (<see cref="FinanceAuthorizationFilter.InternalCallersOnlyReasonCode"/>, <see cref="FinanceAuthorizationFilter.SystemFailureReasonCode"/>)
    /// or a record-check code (<see cref="FinanceAuthorizationFilter.InsufficientRightsReasonCode"/>,
    /// <see cref="FinanceAuthorizationFilter.NoTargetReasonCode"/>, <see cref="FinanceAuthorizationFilter.SystemFailureReasonCode"/>).
    /// </summary>
    public string? ReasonCode { get; }

    public bool IsAllowed => Outcome == MatterFinanceReadOutcome.Allowed;

    internal static MatterFinanceReadAuthorization Refused(string reasonCode) => new(MatterFinanceReadOutcome.Refused, reasonCode);
}

/// <summary>
/// Endpoint filter that authorizes finance and scorecard operations AS THE CALLER, on exactly the record(s)
/// the route's handler acts on, before any Dataverse read or write. Fails closed (ADR-003): a missing
/// token, an unresolvable caller, a rights fault, or any exception denies. There is no app-only path.
/// Follows ADR-008 (endpoint filter) and ADR-019 (ProblemDetails with a reasonCode).
/// </summary>
public class FinanceAuthorizationFilter : IEndpointFilter
{
    // ── Entity SET names. Every finance route has a FIXED entity type, so these are per-route constants
    //    (the ProvisionProjectEndpoint.ProjectEntitySet precedent), NOT a logical-name → set map. Each value
    //    was read from live EntityDefinitions metadata (spaarkedev1, 2026-09-30) and is pinned by
    //    FinanceEndpointsAuthorizationContractTests. Never derive one by pluralizing a logical name: a
    //    wrong set fails closed as a deny that is indistinguishable from "no access", which hides the bug.
    public const string MatterEntitySet = "sprk_matters";
    public const string ProjectEntitySet = "sprk_projects";
    public const string DocumentEntitySet = "sprk_documents";

    /// <summary>sprk_invoice.sprk_vendororg targets <c>sprk_organization</c>; its set name per live metadata.</summary>
    public const string VendorOrganizationEntitySet = "sprk_organizations";

    /// <summary><c>sprk_invoice</c>'s set name per live metadata (spaarkedev1, 2026-10-01).</summary>
    public const string InvoiceEntitySet = "sprk_invoices";

    /// <summary>
    /// <c>sprk_workassignment</c>'s set name (ebilling-r1 task 044; the same value <c>DecisionActionExecutors.WorkAssignmentSet</c>,
    /// <c>RegardingNameFields</c> and <c>ImpersonatedRootSetSource</c> use).
    /// </summary>
    public const string WorkAssignmentEntitySet = "sprk_workassignments";

    /// <summary><c>sprk_invoicesubmission</c>'s set name (ebilling-r1 task 044; the value <c>SecureChildLineage</c> uses).</summary>
    public const string InvoiceSubmissionEntitySet = "sprk_invoicesubmissions";

    /// <summary>Record-path deny reason (same code OperationAccessRule uses for the document path).</summary>
    public const string InsufficientRightsReasonCode = "sdap.access.deny.insufficient_rights";

    /// <summary>The check itself faulted — denied, never allowed (ADR-003).</summary>
    public const string SystemFailureReasonCode = AuthorizationResult.SystemFailureReasonCode;

    /// <summary>The caller lacks a TABLE privilege the operation needs (e.g. Create on sprk_invoice).</summary>
    public const string InsufficientPrivilegeReasonCode = "sdap.access.deny.insufficient_privilege";

    /// <summary>The route declared no resolvable id — denied rather than passed through.</summary>
    public const string NoTargetReasonCode = "sdap.access.deny.no_target";

    /// <summary>
    /// The ONE reasonCode of the uniform 404 — forwards to <see cref="ProblemDetailsHelper.RecordUnavailableReasonCode"/>
    /// (moved there by task 159 so the events surface shares it; value unchanged).
    /// </summary>
    public const string RecordUnavailableReasonCode = ProblemDetailsHelper.RecordUnavailableReasonCode;

    /// <summary>
    /// Step 0 refused the caller: its systemuser is flagged <c>sprk_isexternal</c> or has no active row (section 5.3). A
    /// fault reading either is <see cref="SystemFailureReasonCode"/>. On a UniformNotFound route neither reaches the body.
    /// </summary>
    public const string InternalCallersOnlyReasonCode = "sdap.access.deny.internal_callers_only";

    /// <summary>The <see cref="HttpContext.Items"/> key of the request's <see cref="FinanceStepZeroVerdict"/>.</summary>
    public static readonly object StepZeroVerdictKey = new();

    /// <summary>True only when step 0 ran on this request and classed the caller internal (task 113 reads it).</summary>
    public static bool StepZeroClassedInternal(HttpContext httpContext) =>
        httpContext.Items.TryGetValue(StepZeroVerdictKey, out var verdict) && verdict is FinanceStepZeroVerdict.Internal;

    private readonly AuthorizationService _authorizationService;
    private readonly Func<EndpointFilterInvocationContext, FinanceAuthorizationTargets> _resolveTargets;
    private readonly FinanceDenial _denial;
    private readonly CallerRecordAccessProbe? _probe;

    public FinanceAuthorizationFilter(
        AuthorizationService authorizationService,
        Func<EndpointFilterInvocationContext, FinanceAuthorizationTargets> resolveTargets,
        FinanceDenial denial,
        CallerRecordAccessProbe? probe = null)
    {
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _resolveTargets = resolveTargets ?? throw new ArgumentNullException(nameof(resolveTargets));
        _denial = denial;
        _probe = probe;
    }

    /// <summary>
    /// The uniform "not found" response shared by the recalculate filter denial AND the recalculate handlers'
    /// <see cref="KeyNotFoundException"/> branch, so the three cases (absent, unreadable, deleted between check
    /// and compute) are byte-identical apart from the correlation id. It never contains the requested id.
    /// Forwards to <see cref="ProblemDetailsHelper.UniformRecordNotFound"/> (moved there by task 159, bytes unchanged).
    /// </summary>
    public static IResult UniformRecordNotFound(HttpContext httpContext) =>
        ProblemDetailsHelper.UniformRecordNotFound(httpContext);

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var logger = httpContext.RequestServices.GetService<ILogger<FinanceAuthorizationFilter>>();

        // Entra `oid`, not `sub` — see CallerResolution (UAT 2026-08-26 / D-6 class). A caller with no
        // resolvable identity is unauthenticated for this purpose; that answer does not depend on the record,
        // so a 401 here is not an existence oracle.
        var userId = CallerResolution.ResolveObjectId(httpContext.User);
        if (string.IsNullOrEmpty(userId))
        {
            return Results.Problem(
                statusCode: 401,
                title: "Unauthorized",
                detail: "User identity not found",
                type: "https://tools.ietf.org/html/rfc7235#section-3.1");
        }

        var stepZero = httpContext.GetEndpoint()?.Metadata.GetMetadata<FinanceInternalCallersOnly>() is not null;
        var decision = await DecideAsync(httpContext, userId, stepZero, () => _resolveTargets(context), logger, httpContext.RequestAborted);

        // A validation rejection (400) is returned BEFORE any rights query (see DecideAsync).
        if (decision.Rejection is not null)
        {
            return decision.Rejection;
        }

        if (decision.DenyReason is not null)
        {
            return Deny(httpContext, decision.DenyReason);
        }

        if (stepZero)
        {
            httpContext.Items[StepZeroVerdictKey] = FinanceStepZeroVerdict.Internal;
        }

        return await next(context);
    }

    /// <summary>The filter's decision for one request: allowed (both null), a validation rejection, or a deny reason code.</summary>
    private readonly record struct FinanceDecision(string? DenyReason, IResult? Rejection);

    /// <summary>
    /// The filter's decision, shared by <see cref="InvokeAsync"/> (every route that runs this filter) and
    /// <see cref="AuthorizeMatterFinanceReadAsync"/> (the summary route's rule for a non-HTTP host), so the two cannot differ:
    /// step 0 when <paramref name="stepZero"/>, then the target declaration, then each check through <see cref="EvaluateAsync"/>.
    /// Renders nothing; the caller maps a deny reason to its own response. Throws only when <paramref name="ct"/> is cancelled: nothing is allowed. <paramref name="userId"/> is the resolved Entra oid.
    /// </summary>
    private async Task<FinanceDecision> DecideAsync(
        HttpContext httpContext, string userId, bool stepZero, Func<FinanceAuthorizationTargets> resolveTargets, ILogger? logger,
        CancellationToken ct)
    {
        // Step 0 (section 5.3; task 099): on a route flagged internal-callers-only, refuse a flagged-external caller, a
        // caller with no systemuser row and a caller whose flag cannot be read — BEFORE the target declaration runs (it may
        // read records) and before any check, with the route's own Deny(). The log carries the reason only.
        if (stepZero)
        {
            var refusal = await RunStepZeroAsync(httpContext, userId, logger, ct);
            if (refusal is not null)
            {
                if (refusal == SystemFailureReasonCode)
                {
                    ct.ThrowIfCancellationRequested(); // the caller went away: a cancellation, not a system failure
                }

                logger?.LogWarning("Finance authorization DENIED at step 0 for caller {UserId}: reason {Reason}", userId, refusal);
                return new FinanceDecision(refusal, null);
            }
        }

        FinanceAuthorizationTargets targets;
        try
        {
            targets = resolveTargets();
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Finance authorization: the route's target declaration threw for caller {UserId}; denying", userId);
            return new FinanceDecision(SystemFailureReasonCode, null);
        }

        // A validation rejection (400) is returned BEFORE any rights query — an empty or missing id must not
        // spend a Dataverse round trip, and must not be turned into a 403 by filter ordering.
        if (targets.Rejection is not null)
        {
            return new FinanceDecision(null, targets.Rejection);
        }

        if (targets.Checks.Count == 0)
        {
            logger?.LogWarning("Finance authorization DENIED for caller {UserId}: the route declared no resolvable target", userId);
            return new FinanceDecision(NoTargetReasonCode, null);
        }

        // Fail closed: a null token is forwarded as null, and both paths deny on it (AuthorizeAsync returns
        // no_caller_token; GetCallerRecordAccessAsync returns AccessRights.None). There is no app-only branch.
        var callerToken = TokenHelper.ExtractBearerTokenOrNull(httpContext);

        foreach (var check in targets.Checks)
        {
            string? denyReason;
            try
            {
                denyReason = await EvaluateAsync(check, userId, callerToken, httpContext, logger, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // the caller went away: a cancellation, not a system failure, and not logged as one. A timeout is a fault, below.
            }
            catch (Exception ex)
            {
                logger?.LogError(ex,
                    "Finance authorization check faulted for caller {UserId} on {EntitySet}({RecordId}) [{Source}] " +
                    "operation {Operation}; denying (fail closed)",
                    userId, check.EntitySetName, check.RecordId, check.Source, check.Operation);
                denyReason = SystemFailureReasonCode;
            }

            if (denyReason == SystemFailureReasonCode)
            {
                ct.ThrowIfCancellationRequested(); // the document path answers a cancelled read as a system failure
            }

            if (denyReason is not null)
            {
                logger?.LogWarning(
                    "Finance authorization DENIED: caller {UserId} on {EntitySet}({RecordId}) [{Source}] " +
                    "operation {Operation} reason {Reason}",
                    userId, check.EntitySetName, check.RecordId, check.Source, check.Operation, denyReason);
                return new FinanceDecision(denyReason, null);
            }
        }

        return new FinanceDecision(null, null);
    }

    /// <summary>
    /// The operation the matter finance summary route authorizes (<c>GET /api/finance/matters/{matterId}/summary</c>,
    /// <c>FinanceEndpoints</c>). The route keeps its literal for the route guards that read it; <c>MatterFinanceReadSharedMethodTests</c>
    /// proves the route and <see cref="AuthorizeMatterFinanceReadAsync"/> answer every case alike.
    /// </summary>
    internal const string MatterFinanceReadOperation = "finance.read";

    /// <summary>
    /// May the caller of <paramref name="httpContext"/> read the finance summary of matter <paramref name="matterId"/>? THE rule of
    /// <c>GET /api/finance/matters/{matterId}/summary</c> for a host that is not that route (the MCP finance tool,
    /// spaarkeai-mcp-bff-api-r2 task 033, spec FR-11): step 0 (procedure-and-file-model section 5.3, the route group's
    /// <see cref="FinanceAuthorizationFilterExtensions.RequireInternalFinanceCaller{TBuilder}"/>), then
    /// <see cref="MatterFinanceReadOperation"/> on <see cref="MatterEntitySet"/>(<paramref name="matterId"/>), through the same
    /// <see cref="DecideAsync"/> and <see cref="EvaluateAsync"/> the route's filter runs, in the route's
    /// <see cref="FinanceDenial.Forbidden"/> mode, as the caller. A refusal carries the <c>reasonCode</c> the route's 403 carries.
    /// <para>Fails closed (ADR-028 A10): a null context, a principal with no authenticated identity, or one with no Entra <c>oid</c> is
    /// <see cref="MatterFinanceReadAuthorization.UserContextRequired"/> before any Dataverse call (REST answers each of these with a
    /// 401 that carries no reasonCode); a missing <see cref="AuthorizationService"/> is <see cref="SystemFailureReasonCode"/>. Never falls back to app-only.
    /// Does not set <see cref="StepZeroVerdictKey"/> (that item is for the REST pipeline). Never throws once its services resolve (a DI failure or disposed <c>RequestServices</c> still throws, and nothing is read): a fault, a cancelled request
    /// included, is a refusal.</para>
    /// </summary>
    public static async Task<MatterFinanceReadAuthorization> AuthorizeMatterFinanceReadAsync(
        HttpContext? httpContext, Guid matterId, CancellationToken ct)
    {
        if (httpContext?.User is not { } user || !user.Identities.Any(i => i.IsAuthenticated) || httpContext.RequestServices is not { } services)
        {
            return MatterFinanceReadAuthorization.UserContextRequired;
        }

        var userId = CallerResolution.ResolveObjectId(user);
        if (string.IsNullOrEmpty(userId))
        {
            return MatterFinanceReadAuthorization.UserContextRequired;
        }

        var logger = services.GetService<ILogger<FinanceAuthorizationFilter>>();
        var authorizationService = services.GetService<AuthorizationService>();
        if (authorizationService is null)
        {
            logger?.LogError("Matter finance read: AuthorizationService is not registered; refusing caller {UserId}", userId);
            return MatterFinanceReadAuthorization.Refused(SystemFailureReasonCode);
        }

        var filter = new FinanceAuthorizationFilter(
            authorizationService, static _ => FinanceAuthorizationTargets.Authorize(), FinanceDenial.Forbidden,
            services.GetService<CallerRecordAccessProbe>());
        FinanceDecision decision;
        try
        {
            decision = await filter.DecideAsync(
                httpContext, userId, stepZero: true,
                () => FinanceAuthorizationTargets.ForRecord(MatterEntitySet, matterId, MatterFinanceReadOperation, "matterId"),
                logger, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return MatterFinanceReadAuthorization.Refused(SystemFailureReasonCode); // this method never throws on a cancelled request
        }

        // The declaration never rejects; a rejection here would be a new code path, so it is refused rather than allowed.
        return decision.DenyReason is null && decision.Rejection is null
            ? MatterFinanceReadAuthorization.Allowed
            : MatterFinanceReadAuthorization.Refused(decision.DenyReason ?? SystemFailureReasonCode);
    }

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 031: THIS filter's decision (<see cref="DecideAsync"/>, in the <see cref="FinanceDenial.Forbidden"/>
    /// mode, without step 0) over checks another filter declared — <see cref="AnalysisAuthorizationFilter"/>'s create mode — so that
    /// route and its MCP tool (<c>spaarke_start_analysis</c>) are answered by one evaluation and render the same 403. Returns <c>null</c>
    /// when every check allows, otherwise the <c>reasonCode</c> the route's 403 carries. <paramref name="userId"/> is the caller's
    /// resolved Entra oid (the caller has already been identified). The analysis declaration never carries a rejection; one here
    /// would be a new code path, so it is refused as <see cref="SystemFailureReasonCode"/>, never allowed. Step 0 is not run: no
    /// analysis route carries <see cref="FinanceInternalCallersOnly"/> (the filter would have read it from the endpoint), and the MCP
    /// route does not either.
    /// </summary>
    internal static async Task<string?> DecideDeclaredChecksAsync(
        AuthorizationService authorizationService, HttpContext httpContext, string userId, FinanceAuthorizationTargets targets,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(authorizationService);
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(targets);

        var services = httpContext.RequestServices;
        var filter = new FinanceAuthorizationFilter(
            authorizationService, static _ => FinanceAuthorizationTargets.Authorize(), FinanceDenial.Forbidden,
            services?.GetService<CallerRecordAccessProbe>());
        var decision = await filter.DecideAsync(
            httpContext, userId, stepZero: false, () => targets, services?.GetService<ILogger<FinanceAuthorizationFilter>>(), ct);

        return decision.Rejection is not null ? SystemFailureReasonCode : decision.DenyReason;
    }

    /// <summary>
    /// Step 0 over the one definition (<see cref="CallerExternality.IsExternalCallerAsync"/>). Returns <c>null</c> when the
    /// caller is internal (<c>sprk_isexternal</c> false or blank), otherwise the deny reason. Fails closed: a missing
    /// resolver, a lookup fault or a flag-read fault is <see cref="SystemFailureReasonCode"/>, never internal.
    /// </summary>
    private static async Task<string?> RunStepZeroAsync(
        HttpContext httpContext, string userId, ILogger? logger, CancellationToken ct) =>
        (await EvaluateStepZeroAsync(httpContext.User, httpContext.RequestServices, logger, ct)).RefusalReasonCode;

    /// <summary>
    /// Step 0 (procedure-and-file-model section 5.3) for <paramref name="user"/>, for Finance code that is not this filter: the
    /// file download's filter and <c>StoredFileService.UploadForCallerAsync</c> (ebilling-r1 task 090). The SAME definition the
    /// filter runs (<see cref="CallerExternality.ClassifyCallerAsync"/>), exposed here so no type under Services/Finance or
    /// Api/Finance references a Services.Ai type (ADR-013). Fails closed exactly as the filter does: missing resolvers, a lookup
    /// fault, a flag-read fault and a cancelled request each refuse with <see cref="SystemFailureReasonCode"/>; a flagged caller or
    /// one with no active row refuses with <see cref="InternalCallersOnlyReasonCode"/>. Never throws.
    /// </summary>
    public static async Task<FinanceStepZeroResult> EvaluateStepZeroAsync(
        System.Security.Claims.ClaimsPrincipal? user, IServiceProvider services, ILogger? logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        var userId = CallerResolution.ResolveObjectId(user);
        try
        {
            var callerResolver = services.GetService<ICallerSystemUserResolver>();
            var identityResolver = services.GetService<ISystemUserIdentityResolver>();
            if (callerResolver is null || identityResolver is null)
            {
                logger?.LogError("Finance authorization step 0: the caller resolvers are not registered; denying caller {UserId}", userId);
                return FinanceStepZeroResult.Refused(SystemFailureReasonCode);
            }

            var verdict = await CallerExternality.ClassifyCallerAsync(user, callerResolver, identityResolver, ct);
            return verdict.IsExternal || verdict.SystemUserId is not { } systemUserId
                ? FinanceStepZeroResult.Refused(InternalCallersOnlyReasonCode)
                : FinanceStepZeroResult.Internal(systemUserId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The client went away: still refused (fail closed), but not a fault worth an Error log.
            return FinanceStepZeroResult.Refused(SystemFailureReasonCode);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Finance authorization step 0 faulted for caller {UserId}; denying (fail closed)", userId);
            return FinanceStepZeroResult.Refused(SystemFailureReasonCode);
        }
    }

    /// <summary>
    /// The Record path's decision, AS THE CALLER: the caller's rights on <paramref name="entitySetName"/>(<paramref name="recordId"/>)
    /// (<see cref="AuthorizationService.GetCallerRecordAccessAsync"/>) against <paramref name="operation"/>'s required rights. The ONE
    /// definition of it: the filter's Record check and a handler that must put a SECOND record to the caller (the correction prefill's
    /// replacement invoice, ebilling-r1 task 097e) both call it, so the two cannot differ. A thrown fault propagates; the filter denies on it,
    /// a handler decides what its own fault means. The answer is held exactly when the snapshot's rights satisfy the operation, faulted or
    /// not: a degraded answer that still carries the rights is held (<see cref="CallerRecordVerdictAsync"/>).
    /// </summary>
    internal static async Task<bool> CallerHoldsRightsAsync(
        AuthorizationService authorizationService, string userId, string entitySetName, Guid recordId, string operation, string? callerToken,
        CancellationToken ct) =>
        await CallerRecordVerdictAsync(authorizationService, userId, entitySetName, recordId, operation, callerToken, ct)
            .ConfigureAwait(false) == FinanceCheckVerdict.Allowed;

    /// <summary>
    /// The Record path's decision with the fault told apart (ebilling-r1 task 095g, reviews 1 and 2). The rights decide first:
    /// <see cref="FinanceCheckVerdict.Allowed"/> when the snapshot's rights satisfy <paramref name="operation"/>, WHATEVER
    /// <see cref="AccessSnapshot.Faulted"/> says. The source can return a degraded but genuine answer marked faulted (Read, when the full
    /// rights question went unanswered and the record is still readable), and a request it satisfies gets exactly the rights it always did.
    /// Only an answer that is not held is split: <see cref="FinanceCheckVerdict.Faulted"/> when the snapshot is faulted, otherwise
    /// <see cref="FinanceCheckVerdict.Denied"/>. The one question and the one allow rule: <see cref="CallerHoldsRightsAsync"/> and the
    /// filter's Record check (in every mode) both go through it.
    /// </summary>
    internal static async Task<FinanceCheckVerdict> CallerRecordVerdictAsync(
        AuthorizationService authorizationService, string userId, string entitySetName, Guid recordId, string operation, string? callerToken,
        CancellationToken ct)
    {
        var snapshot = await authorizationService.GetCallerRecordAccessAsync(userId, entitySetName, recordId, callerToken, ct).ConfigureAwait(false);
        if (OperationAccessPolicy.HasRequiredRights(snapshot.AccessRights, operation))
        {
            return FinanceCheckVerdict.Allowed;
        }

        return snapshot.Faulted ? FinanceCheckVerdict.Faulted : FinanceCheckVerdict.Denied;
    }

    /// <summary>
    /// The check half of this filter, for code that is not this filter (ebilling-r1 task 084g, EB-D-221: the record read routes report the
    /// caller's write permissions). It evaluates ONE check for the caller of <paramref name="httpContext"/> through the same
    /// <see cref="EvaluateAsync"/> the filter's loop runs: the caller's own token, the same Record, Privilege and Document paths and the
    /// same allow rule, no app-only branch. <see cref="EvaluateAsync"/> decides alike in every <see cref="FinanceDenial"/> mode and reports a
    /// question with no complete answer as a system failure, so a fault can be told apart and logged. It does not run step 0 or a target declaration and renders no response; the
    /// caller's route has run step 0 already.
    /// Never throws except on a cancelled request: no caller, a missing service, a check that threw or a system failure is
    /// <see cref="FinanceCheckVerdict.Faulted"/>, logged at Warning.
    /// <para><b>A record-rights answer Dataverse did not complete</b> (084g fix round 1, review A2). The production rights source does not
    /// throw on a fault: it returns a snapshot with <see cref="AccessSnapshot.Faulted"/> set, carrying no rights or a degraded Read.
    /// <see cref="CallerRecordVerdictAsync"/> reports a faulted answer that does not satisfy the operation as
    /// <see cref="FinanceCheckVerdict.Faulted"/>; the filter denies on it as a system failure (task 095g, #4489). The evaluator also runs on an <see cref="AuthorizationService"/> over the same registered
    /// <see cref="IAccessDataSource"/>, seen through a decorator that only notes whether a snapshot came back faulted, so ANY faulted answer
    /// (one the degraded rights satisfy included, and one on the Document path) is <see cref="FinanceCheckVerdict.Faulted"/> here: this
    /// evaluator reports permissions, and a degraded answer cannot say which the caller holds. Every question and answer is the registered
    /// source's own, so the record decision is still <see cref="CallerRecordVerdictAsync"/>'s.</para>
    /// </summary>
    internal static async Task<FinanceCheckVerdict> EvaluateCheckForCallerAsync(
        HttpContext httpContext, FinanceAuthorizationCheck check, ILogger? logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(check);

        var userId = CallerResolution.ResolveObjectId(httpContext.User);
        var services = httpContext.RequestServices;
        var accessSource = services.GetService<IAccessDataSource>();
        if (string.IsNullOrEmpty(userId) || accessSource is null || services.GetService<AuthorizationService>() is null)
        {
            logger?.LogWarning(
                "Finance check {Operation} on {EntitySet} [{Source}] could not run (caller resolved: {HasCaller}); answered as faulted",
                check.Operation, check.EntitySetName, check.Source, !string.IsNullOrEmpty(userId));
            return FinanceCheckVerdict.Faulted;
        }

        var observed = new FaultObservingAccessDataSource(accessSource);
        var authService = new AuthorizationService(
            observed, services.GetServices<IAuthorizationRule>(),
            services.GetService<ILogger<AuthorizationService>>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthorizationService>.Instance);
        var evaluator = new FinanceAuthorizationFilter(
            authService, static _ => FinanceAuthorizationTargets.Authorize(), FinanceDenial.UniformNotFoundFailClosed,
            services.GetService<CallerRecordAccessProbe>());
        string? reason;
        try
        {
            reason = await evaluator.EvaluateAsync(check, userId, TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext, logger, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex,
                "Finance check {Operation} on {EntitySet} [{Source}] faulted for caller {UserId}; answered as faulted",
                check.Operation, check.EntitySetName, check.Source, userId);
            return FinanceCheckVerdict.Faulted;
        }

        if (reason == SystemFailureReasonCode || observed.SawFaultedSnapshot)
        {
            logger?.LogWarning(
                "Finance check {Operation} on {EntitySet} [{Source}] had no answer for caller {UserId}; answered as faulted",
                check.Operation, check.EntitySetName, check.Source, userId);
            return FinanceCheckVerdict.Faulted;
        }

        return reason is null ? FinanceCheckVerdict.Allowed : FinanceCheckVerdict.Denied;
    }

    /// <summary>
    /// <see cref="EvaluateCheckForCallerAsync"/>'s view of the registered rights source: every call passes straight through, and a snapshot
    /// that comes back <see cref="AccessSnapshot.Faulted"/> is noted. One instance per evaluated check, so nothing is shared.
    /// </summary>
    private sealed class FaultObservingAccessDataSource(IAccessDataSource inner) : IAccessDataSource
    {
        public bool SawFaultedSnapshot { get; private set; }

        public async Task<AccessSnapshot> GetUserAccessAsync(string userId, string resourceId, string? userAccessToken = null, CancellationToken ct = default) =>
            Note(await inner.GetUserAccessAsync(userId, resourceId, userAccessToken, ct).ConfigureAwait(false));

        public async Task<AccessSnapshot> GetRecordAccessAsync(string userId, string entitySetName, Guid recordId, string? userAccessToken, CancellationToken ct = default) =>
            Note(await inner.GetRecordAccessAsync(userId, entitySetName, recordId, userAccessToken, ct).ConfigureAwait(false));

        private AccessSnapshot Note(AccessSnapshot snapshot)
        {
            if (snapshot.Faulted)
            {
                SawFaultedSnapshot = true;
            }

            return snapshot;
        }
    }

    /// <summary>Returns <c>null</c> when allowed, otherwise the deny reason code.</summary>
    private async Task<string?> EvaluateAsync(
        FinanceAuthorizationCheck check, string userId, string? callerToken, HttpContext httpContext, ILogger? logger,
        CancellationToken ct)
    {
        if (check.Path == FinanceCheckPath.Privilege)
        {
            // Fail closed: no probe registered is a configuration fault, never an allow.
            var probe = _probe;
            if (probe is null)
            {
                return SystemFailureReasonCode;
            }

            // A fault is not a "no" (#4351): it is refused as a system failure, in every mode; Deny() renders it per mode.
            return await probe.CallerPrivilegeAnswerAsync(callerToken, check.Operation, ct) switch
            {
                CallerPrivilegeAnswer.Held => null,
                CallerPrivilegeAnswer.NotHeld => InsufficientPrivilegeReasonCode,
                _ => SystemFailureReasonCode,
            };
        }

        if (check.RecordId == Guid.Empty)
        {
            return NoTargetReasonCode;
        }

        switch (check.Path)
        {
            case FinanceCheckPath.Document:
                {
                    // Task 188 round 4b (F1-2): the caller's own rights on the document, then THE external document
                    // narrowing (InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync). A document it hides from a caller who
                    // is not an internal systemuser denies with the reason an unreadable one gets; an internal caller (the
                    // ebilling confirm and reject writes) makes no narrowing call. On an /api/finance route the external branch is
                    // unreachable (step 0 has already refused every caller who is not an internal systemuser); it stays as defence in
                    // depth, for a route that runs this filter without step 0.
                    var result = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                        httpContext, _authorizationService, userId, new[] { check.RecordId }, check.Operation, callerToken,
                        "finance-document-check", logger, ct);

                    // A deny on an answer Dataverse did not complete is a system failure, as on the Record path (#4489).
                    return result.IsAllowed ? null : result.AnswerIncomplete ? SystemFailureReasonCode : result.ReasonCode;
                }

            case FinanceCheckPath.Record:
                {
                    var verdict = await CallerRecordVerdictAsync(
                        _authorizationService, userId, check.EntitySetName, check.RecordId, check.Operation, callerToken, ct);
                    return verdict switch
                    {
                        FinanceCheckVerdict.Allowed => null,

                        // An answer Dataverse did not complete, and that does not hold the operation's rights, is a system failure and not a
                        // missing right, in every mode (095g, task 123, #4489); Deny() renders it per mode. A degraded answer that holds
                        // the rights was Allowed above.
                        FinanceCheckVerdict.Faulted => SystemFailureReasonCode,
                        _ => InsufficientRightsReasonCode,
                    };
                }

            default:
                return NoTargetReasonCode;
        }
    }

    private IResult Deny(HttpContext httpContext, string reasonCode) => _denial switch
    {
        FinanceDenial.UniformNotFound => UniformRecordNotFound(httpContext),

        // Only a genuine denial is the no-match 404; any system failure is the route's 503 (see FinanceDenial.UniformNotFoundFailClosed).
        FinanceDenial.UniformNotFoundFailClosed => reasonCode == SystemFailureReasonCode
            ? InvoiceSubmissionHttp.ReadFault(InvoiceSubmissionService.ReadUnavailable())
            : UniformRecordNotFound(httpContext),

        // Task 123 (fix round 1, inverted): only a step-0 refusal and a system failure keep their 403 reasonCode; every other denial,
        // a reason added later included, is the uniform 404, so no new reason can ever expose itself on this route.
        FinanceDenial.UniformNotFoundForRecord => reasonCode is InternalCallersOnlyReasonCode or SystemFailureReasonCode
            ? ProblemDetailsHelper.Forbidden(reasonCode, traceId: httpContext.TraceIdentifier)
            : UniformRecordNotFound(httpContext),

        _ => ProblemDetailsHelper.Forbidden(reasonCode, traceId: httpContext.TraceIdentifier),
    };
}
