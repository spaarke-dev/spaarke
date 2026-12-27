using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>
/// The per-candidate authorization of the review queue routes (task 501; ADR-008, ADR-003). Every form decides from the candidate the route's
/// <c>{id}</c> names, AS THE CALLER, and fails closed.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Read</b> (<see cref="ICandidateAccess"/>): no candidate, a caller who cannot read its right and a check that faults (the check throws;
/// this filter denies) all answer the one uniform 404.</item>
/// <item><b>Write</b> (every disposition): also the fixed-entity-set decision of the record routes
/// (<see cref="RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync"/> over <see cref="CallerRecordAccessProbe"/>) on the candidate's right:
/// Read without Write is a 403; anything else not known to allow is the same uniform 404.</item>
/// <item><b>Confirm and correct</b> also need what an ordinary create of an event under the right needs
/// (<see cref="RecordRouteAccessAuthorizationFilter.DecideDeclaredTargetAsync"/> with <see cref="EventsCapability.CreateEventPrivilege"/> and
/// <see cref="EventsCapability.AttachRegardingOperation"/>, the decision of <c>IEventsCapability.CreateAsync</c>), and every fact value readable by
/// the caller (<see cref="CandidateFactVisibility"/>): the stored facts and, for a correction, each fact it names with a span (a value typed
/// without one is accepted). A withheld value is a 403 <see cref="ReviewQueueCodes.SourceWithheld"/>.</item>
/// <item>A candidate store that does not answer is a 503 <see cref="GateCodes.Unavailable"/>.</item>
/// </list>
/// The candidate that passed is left for the handler (<see cref="AuthorizedCandidate"/>).
/// </remarks>
internal static class CandidateAuthorization
{
    /// <summary>The entity set of the right a candidate is matched to.</summary>
    internal const string RightEntitySet = "sprk_iprights";

    private const string RouteKey = "id";
    private const string CandidateItemKey = "rules.review.candidate";

    /// <summary>The caller must be able to read the candidate's right.</summary>
    internal static RouteHandlerBuilder RequireReadableCandidate(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter((context, next) => AuthorizeAsync(context, next, CandidateNeed.Read));

    /// <summary>The caller must be able to read and write the candidate's right (reassign, dismiss).</summary>
    internal static RouteHandlerBuilder RequireWritableCandidate(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter((context, next) => AuthorizeAsync(context, next, CandidateNeed.Write));

    /// <summary>The caller must be able to confirm or correct the candidate: write, create an event under the right, and see every value.</summary>
    internal static RouteHandlerBuilder RequireConfirmableCandidate(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter((context, next) => AuthorizeAsync(context, next, CandidateNeed.Confirm));

    /// <summary>The candidate the route's filter authorized, or null when no filter ran.</summary>
    internal static DocketCandidate? AuthorizedCandidate(HttpContext http) =>
        http.Items.TryGetValue(CandidateItemKey, out var value) ? value as DocketCandidate : null;

    /// <summary>The 503 of a candidate store (or a collaborator behind it) that does not answer.</summary>
    internal static IResult Unavailable(HttpContext http) => Results.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        detail: "The review queue is not available. Nothing was changed.",
        extensions: new Dictionary<string, object?> { ["errorCode"] = GateCodes.Unavailable, ["traceId"] = http.TraceIdentifier });

    /// <summary>What a route needs of the caller, each including the one before.</summary>
    private enum CandidateNeed
    {
        Read,
        Write,
        Confirm,
    }

    private static async ValueTask<object?> AuthorizeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next, CandidateNeed need)
    {
        var http = context.HttpContext;
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var logger = services.GetService<ILogger<ReviewQueueService>>();

        if (!Guid.TryParse(http.Request.RouteValues[RouteKey]?.ToString(), out var candidateId) || candidateId == Guid.Empty)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        DocketCandidate? candidate;
        try
        {
            candidate = await services.GetRequiredService<ICandidateStore>().FindAsync(candidateId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning("[RULES-REVIEW] candidate {CandidateId}: the store did not answer ({ExceptionType}). CorrelationId: {CorrelationId}",
                candidateId, ex.GetType().Name, http.TraceIdentifier);
            return Unavailable(http);
        }

        if (candidate is null)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        bool readable;
        try
        {
            readable = await services.GetRequiredService<ICandidateAccess>().CanCallerReadAsync(candidate.RightId, http.User, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning("[RULES-REVIEW] candidate {CandidateId}: the read check faulted ({ExceptionType}); denying. CorrelationId: {CorrelationId}",
                candidateId, ex.GetType().Name, http.TraceIdentifier);
            readable = false;
        }

        if (!readable)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        if (need >= CandidateNeed.Write)
        {
            var decision = await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(
                http, services.GetRequiredService<CallerRecordAccessProbe>(), "write", RightEntitySet, candidate.RightId,
                services.GetService<ILogger<RecordRouteAccessAuthorizationFilter>>(), ct).ConfigureAwait(false);
            switch (decision.Access)
            {
                case RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed:
                    break;
                case RecordRouteAccessAuthorizationFilter.RouteRecordAccess.InsufficientRights:
                    return ProblemDetailsHelper.Forbidden(
                        RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode,
                        RecordRouteAccessAuthorizationFilter.InsufficientRightsDetail, http.TraceIdentifier);
                default:
                    return ProblemDetailsHelper.UniformRecordNotFound(http);
            }
        }

        if (need == CandidateNeed.Confirm && await RefuseConfirmAsync(context, candidate, ct).ConfigureAwait(false) is { } refusal)
            return refusal;

        http.Items[CandidateItemKey] = candidate;
        return await next(context);
    }

    /// <summary>
    /// The check of an ordinary create of an event under <paramref name="rightId"/>, as the caller of <paramref name="http"/>: the Create privilege on
    /// <c>sprk_event</c>, and Read and AppendTo on the right. The confirm and correct routes and the dispositions (task 500b) both ask it here.
    /// </summary>
    internal static Task<RecordRouteAccessAuthorizationFilter.DeclaredTargetAccess> DecideRecordAsync(HttpContext http, Guid rightId, CancellationToken ct) =>
        RecordRouteAccessAuthorizationFilter.DecideDeclaredTargetAsync(
            http, http.RequestServices.GetRequiredService<CallerRecordAccessProbe>(), EventsCapability.AttachRegardingOperation,
            () => new ValueTask<(string EntitySet, Guid RecordId)?>((RightEntitySet, rightId)),
            EventsCapability.CreateEventPrivilege, http.RequestServices.GetService<ILogger<RecordRouteAccessAuthorizationFilter>>(), ct);

    /// <summary>The two checks confirm and correct add, or null when both allow.</summary>
    private static async Task<IResult?> RefuseConfirmAsync(EndpointFilterInvocationContext context, DocketCandidate candidate, CancellationToken ct)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;

        var create = await DecideRecordAsync(http, candidate.RightId, ct).ConfigureAwait(false);
        if (create != RecordRouteAccessAuthorizationFilter.DeclaredTargetAccess.Allowed)
        {
            return create == RecordRouteAccessAuthorizationFilter.DeclaredTargetAccess.InsufficientPrivilege
                ? ProblemDetailsHelper.Forbidden(RecordRouteAccessAuthorizationFilter.InsufficientPrivilegeReasonCode,
                    RecordRouteAccessAuthorizationFilter.InsufficientPrivilegeDetail, http.TraceIdentifier)
                : ProblemDetailsHelper.Forbidden(RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode,
                    RecordRouteAccessAuthorizationFilter.InsufficientRightsDetail, http.TraceIdentifier);
        }

        // A correction's own spans are asked too, so nobody states a value against a part they cannot read. A null entry is the handler's 400.
        var named = context.Arguments.OfType<CandidateCorrectionRequest>().FirstOrDefault()?.Facts?.Where(f => f?.Span is not null).ToList() ?? [];
        var visibility = services.GetRequiredService<CandidateFactVisibility>();
        var stored = await visibility.StoredReadableAsync(candidate, RulesEndpoints.ReviewerOf(http), http, ct).ConfigureAwait(false);
        var stated = await visibility.ReadableAsync(named, http, ct).ConfigureAwait(false);
        return stored.Concat(stated).All(shown => shown)
            ? null
            : Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                detail: "Some values of this candidate come from a source you cannot read, so you cannot confirm or correct it.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = ReviewQueueCodes.SourceWithheld, ["traceId"] = http.TraceIdentifier });
    }
}
