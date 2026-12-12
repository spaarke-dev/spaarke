using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using System.Security.Claims;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Visualization;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// Extension methods for adding VisualizationAuthorizationFilter to endpoints.
/// </summary>
public static class VisualizationAuthorizationFilterExtensions
{
    /// <summary>
    /// Adds visualization authorization to an endpoint.
    /// Reads documentId from route parameter and verifies read access.
    /// </summary>
    /// <param name="builder">The endpoint convention builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static TBuilder AddVisualizationAuthorizationFilter<TBuilder>(
        this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var authService = context.HttpContext.RequestServices.GetRequiredService<IAiAuthorizationService>();
            var logger = context.HttpContext.RequestServices.GetService<ILogger<VisualizationAuthorizationFilter>>();
            var visualizationService = context.HttpContext.RequestServices.GetService<IVisualizationService>();
            var filter = new VisualizationAuthorizationFilter(
                authService, logger, VisualizationAuthorizationSubject.SourceDocument, visualizationService);
            return await filter.InvokeAsync(context, next);
        });
    }

    /// <summary>
    /// Adds visualization authorization to a route whose subject is content the caller UPLOADS rather
    /// than a stored document: there is no prior resource to authorize, so the filter establishes the
    /// caller preconditions the row check depends on and publishes the same per-row obligation the
    /// document-keyed route publishes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this route needed one at all (word-add-in-r1 task 032, finding F-b).</b>
    /// <c>POST /api/ai/visualization/related-from-content</c> carried NO authorization filter — only the
    /// group's <c>RequireAuthorization()</c>, which answers "are you anyone?". It holds an embedding of
    /// the caller's file (in the tenant cache, for the caller only, since GitHub #3405) and mints an upload id
    /// to be fed to <c>GET /related/{documentId}</c>, so it is the ENTRY to the similarity surface whose
    /// exit leaked rows. Its absence also kept the whole file out of the
    /// <c>RouteAuthorizationGuardTests</c> census: a file cannot be classified <c>RouteLevelGate</c>
    /// while one of its routes has no gate, so the gap concealed itself.
    /// </para>
    /// <para>
    /// <b>What it can and cannot decide.</b> Content creation has no pre-existing record — the same shape
    /// waived on <c>OBOEndpoints</c>'s upload trio and on Compose's <c>create-on-save</c>. So this filter
    /// decides the two things that ARE decidable, and that the row check would otherwise discover only as
    /// a uniform silent denial: a resolvable caller <c>oid</c>, and a bearer token, without which access
    /// can only be evaluated app-only — which
    /// <see cref="Spaarke.Core.Auth.AuthorizationService.GetCallerRecordAccessAsync"/> refuses by design.
    /// </para>
    /// </remarks>
    public static TBuilder AddVisualizationContentAuthorizationFilter<TBuilder>(
        this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var authService = context.HttpContext.RequestServices.GetRequiredService<IAiAuthorizationService>();
            var logger = context.HttpContext.RequestServices.GetService<ILogger<VisualizationAuthorizationFilter>>();
            var filter = new VisualizationAuthorizationFilter(
                authService, logger, VisualizationAuthorizationSubject.UploadedContent);
            return await filter.InvokeAsync(context, next);
        });
    }
}

/// <summary>
/// What a visualization route's filter is able to authorize BEFORE the handler runs.
/// </summary>
public enum VisualizationAuthorizationSubject
{
    /// <summary>A stored <c>sprk_document</c> named in the route, authorized before the handler runs.</summary>
    SourceDocument,

    /// <summary>A file the caller uploads. Nothing stored exists yet, so only caller preconditions are decidable.</summary>
    UploadedContent,
}

/// <summary>
/// The authorization decision for a visualization request, published for the ENDPOINT to enforce at ROW
/// level. Placed in <see cref="HttpContext.Items"/> under <see cref="HttpContextItemsKey"/>.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately the same shape as <see cref="RecordSearchAuthorization"/>, for the reason that record
/// search has it: a filter runs BEFORE the handler and so cannot authorize rows that do not exist yet.
/// The similarity surface's subject IS the result set — "which documents resemble this one" — and those
/// rows' readability can only be evaluated once the search has produced them.
/// </para>
/// <para>
/// The filter therefore authorizes what it can and carries the obligation forward. A route that receives
/// this decision and does not perform the row check MUST refuse rather than serve the unfiltered answer;
/// see the forcing function in <c>VisualizationEndpoints</c>.
/// </para>
/// </remarks>
public sealed record VisualizationAuthorization
{
    public static readonly object HttpContextItemsKey = new();

    /// <summary>
    /// Every document row returned MUST be authorized against its own record before it may be served.
    /// </summary>
    /// <remarks>
    /// An explicit flag rather than something inferred, so "permit" stays a positive assertion and a
    /// decision that carries nothing permits nothing. No branch sets it false: BOTH visualization routes
    /// publish the same obligation, on purpose, so they cannot drift apart the way they had before task
    /// 032 — one carried a source-document gate, the other carried no filter at all.
    /// </remarks>
    public bool RequiresPerRowDocumentAuthorization { get; init; }

    /// <summary>What the filter authorized up front, recorded for the handler's diagnostics.</summary>
    public required VisualizationAuthorizationSubject Subject { get; init; }

    /// <summary>
    /// Set when the route's id is an upload the CALLER made (GitHub #3405), not a stored document: the handler then compares
    /// against the upload. Never set for anyone else's upload, which is refused.
    /// </summary>
    public Guid? UploadId { get; init; }
}

/// <summary>
/// What a similar-documents access decision answered (spaarke-ai-platform-consolidation-r1 task 040, FR-18). One value per
/// distinct answer of <c>GET /api/ai/visualization/related/{documentId}</c>'s filter and handler.
/// </summary>
/// <remarks><see cref="UserContextRequired"/> is the zero value, so <c>default</c> is never <see cref="Allowed"/>.</remarks>
public enum VisualizationAccessOutcome
{
    /// <summary>No request context, no authenticated identity or no request services. Nothing was read (REST cannot reach it: the route requires authentication).</summary>
    UserContextRequired = 0,

    /// <summary>No Entra <c>oid</c> (REST: 401).</summary>
    MissingCallerIdentity = 1,

    /// <summary>No bearer token, so access cannot be evaluated as the caller (REST: 401).</summary>
    MissingCallerToken = 2,

    /// <summary>The source document id is empty (REST: 400).</summary>
    InvalidDocumentId = 3,

    /// <summary>The caller may not read the source document, or it does not exist (REST: 403).</summary>
    DocumentAccessDenied = 4,

    /// <summary>The source-document check threw (REST: 500 "Authorization check failed").</summary>
    AccessCheckFailed = 5,

    /// <summary>No <c>tid</c> claim, checked after the source document is authorized (REST: the handler's 401).</summary>
    MissingTenantIdentity = 6,

    /// <summary>Allowed. On the search phase, <see cref="VisualizationAccess.Response"/> holds the rows the caller may see.</summary>
    Allowed = 7,
}

/// <summary>
/// The answer of a similar-documents access decision: an outcome, the <c>detail</c> text REST sends for a refusal, and, when
/// allowed, the graph trimmed to the documents the caller may read. It carries no <see cref="IResult"/>, so a non-HTTP host
/// renders it in its own error shape (ADR-019).
/// </summary>
public sealed record VisualizationAccess
{
    private VisualizationAccess(VisualizationAccessOutcome outcome, string? detail)
    {
        Outcome = outcome;
        Detail = detail;
    }

    /// <summary>No request context or no signed-in caller (ADR-028 A10). Nothing was read.</summary>
    public static readonly VisualizationAccess UserContextRequired = new(VisualizationAccessOutcome.UserContextRequired, null);

    /// <summary>No tenant claim on the caller's token: the handler's 401.</summary>
    internal static readonly VisualizationAccess MissingTenantIdentity = new(
        VisualizationAccessOutcome.MissingTenantIdentity,
        "Tenant identity ('tid' claim) not found in authentication token.");

    public VisualizationAccessOutcome Outcome { get; }

    /// <summary>On a refusal, the <c>detail</c> text REST sends for the same input; <c>null</c> otherwise.</summary>
    public string? Detail { get; }

    /// <summary>When the search phase is allowed: the graph with every neighbour the caller cannot read removed, and recomputed counts.</summary>
    public DocumentGraphResponse? Response { get; private init; }

    public bool IsAllowed => Outcome == VisualizationAccessOutcome.Allowed;

    /// <summary>The request phase's decision, for the REST filter to publish on <see cref="HttpContext.Items"/>.</summary>
    internal VisualizationAuthorization? Authorization { get; private init; }

    internal static VisualizationAccess Refused(VisualizationAccessOutcome outcome, string detail) => new(outcome, detail);

    internal static VisualizationAccess RequestAllowed(VisualizationAuthorization authorization) =>
        new(VisualizationAccessOutcome.Allowed, null) { Authorization = authorization };

    internal static VisualizationAccess RowsAllowed(DocumentGraphResponse response) =>
        new(VisualizationAccessOutcome.Allowed, null) { Response = response };
}

/// <summary>
/// Authorization filter for document visualization endpoints.
/// Validates user has read access to the source document before returning related documents.
/// </summary>
/// <remarks>
/// <para>
/// Follows ADR-008: Use endpoint filters for resource-level authorization.
/// Uses IAiAuthorizationService for FullUAC authorization via RetrievePrincipalAccess.
/// </para>
///
/// <para>
/// <strong>Authorization Flow:</strong>
/// <list type="number">
/// <item>Extract documentId from route parameter</item>
/// <item>Call IAiAuthorizationService.AuthorizeAsync to verify read access</item>
/// <item>Return 403 Forbidden if user lacks access</item>
/// <item>Proceed to endpoint if authorized</item>
/// </list>
/// </para>
///
/// <para>
/// <strong>Route Parameter:</strong>
/// Expects documentId as a Guid route parameter (e.g., /api/ai/visualization/related/{documentId})
/// </para>
/// </remarks>
public class VisualizationAuthorizationFilter : IEndpointFilter
{
    private readonly IAiAuthorizationService _authorizationService;
    private readonly ILogger<VisualizationAuthorizationFilter>? _logger;
    private readonly VisualizationAuthorizationSubject _subject;
    private readonly IVisualizationService? _visualizationService;

    /// <param name="authorizationService">Document access, evaluated as the caller.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="subject">What this route's filter authorizes.</param>
    /// <param name="visualizationService">
    /// Recognises an id that is an upload rather than a stored document (GitHub #3405). Without it every id is treated as a
    /// document, so an upload id is refused by the document check.
    /// </param>
    public VisualizationAuthorizationFilter(
        IAiAuthorizationService authorizationService,
        ILogger<VisualizationAuthorizationFilter>? logger = null,
        VisualizationAuthorizationSubject subject = VisualizationAuthorizationSubject.SourceDocument,
        IVisualizationService? visualizationService = null)
    {
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _logger = logger;
        _subject = subject;
        _visualizationService = visualizationService;
    }

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;

        // Reads the route's id and asks DecideRequestAsync (the ONE owner of the request-level decision, which
        // GetRelatedDocumentsAsCallerAsync also runs); maps its answer to this route's responses. It checks nothing itself.
        var documentId = _subject == VisualizationAuthorizationSubject.SourceDocument
            ? ExtractDocumentId(context)
            : Guid.Empty;

        var decision = await DecideRequestAsync(httpContext, documentId, httpContext.RequestAborted);
        if (decision is not { Outcome: VisualizationAccessOutcome.Allowed, Authorization: { } authorization })
        {
            return ToProblem(decision);
        }

        // Publish the decision so the endpoint enforces it per row (its forcing function refuses without it).
        httpContext.Items[VisualizationAuthorization.HttpContextItemsKey] = authorization;

        if (_subject == VisualizationAuthorizationSubject.UploadedContent)
        {
            return await next(context);
        }

        try
        {
            return await next(context);
        }
        catch (Exception ex)
        {
            // Kept from before task 040: on the document route the handler ran inside this filter's try, so an exception that
            // escapes the handler still gets this response rather than the global handler's.
            _logger?.LogError(ex,
                "[VISUALIZATION-AUTH] Authorization check failed with exception: DocumentId={DocumentId}, UserId={UserId}",
                documentId,
                CallerResolution.ResolveObjectId(httpContext.User));

            return ToProblem(VisualizationAccess.Refused(VisualizationAccessOutcome.AccessCheckFailed, AccessCheckFailedDetail));
        }
    }

    /// <summary>
    /// Documents similar to <paramref name="documentId"/>, as the caller of <paramref name="httpContext"/>: THE rule of
    /// <c>GET /api/ai/visualization/related/{documentId}</c> for a host that is not that route (NDA review, intake precedent search;
    /// spaarke-ai-platform-consolidation-r1 task 040, FR-18). The request-level decision this route's filter makes
    /// (<see cref="DecideRequestAsync"/>: caller <c>oid</c>, bearer token, Read on the source document as the caller), then the
    /// result-level enforcement its handler applies (<see cref="VisualizationEndpoints.FindAndAuthorizeRelatedAsync"/>: tenant from
    /// the token, the options, the per-neighbour Read check, hub and edge trimming, count recomputation, <c>PARTIAL_RESULTS</c>,
    /// <c>countOnly</c>), with the same Dataverse questions in the same order. <paramref name="findRelated"/> runs the similarity
    /// search itself (source id, options, cancellation); it is called at most once, and only after the source document is
    /// authorized.
    /// <para>Fails closed (ADR-028 A10): a null context, a principal with no authenticated identity or no request services is
    /// <see cref="VisualizationAccess.UserContextRequired"/> before any Dataverse or search call. Never falls back to app-only: a
    /// principal without a bearer token is <see cref="VisualizationAccessOutcome.MissingCallerToken"/>. A missing
    /// <see cref="IAiAuthorizationService"/> registration throws, as the route's own resolution does. An exception from
    /// <paramref name="findRelated"/> (for example <see cref="KeyNotFoundException"/> when the source has no embedding) reaches the
    /// host, which maps it as the route's handler does.</para>
    /// <para>Route-only, not included: an id the caller UPLOADED for comparison (GitHub #3405). Here every id is a stored
    /// <c>sprk_document</c>, so an upload id takes the document check and is refused.</para>
    /// <para>Pass the request's own context (<c>IHttpContextAccessor.HttpContext</c>) only: the principal and the bearer token in its
    /// <c>Authorization</c> header are read separately and must come from the same validated token. No token is passed by the
    /// caller, and none is logged. Nothing is written to <see cref="HttpContext.Items"/>.</para>
    /// </summary>
    public static async Task<VisualizationAccess> GetRelatedDocumentsAsCallerAsync(
        HttpContext? httpContext,
        Guid documentId,
        VisualizationQueryParameters? query,
        Func<Guid, VisualizationOptions, CancellationToken, Task<DocumentGraphResponse>> findRelated,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(findRelated);

        if (httpContext?.User is not { } user
            || !user.Identities.Any(i => i.IsAuthenticated)
            || httpContext.RequestServices is not { } services)
        {
            return VisualizationAccess.UserContextRequired;
        }

        var logger = services.GetService<ILogger<VisualizationAuthorizationFilter>>();
        var authorizationService = services.GetRequiredService<IAiAuthorizationService>();

        // No IVisualizationService: held uploads stay route-only, so every id is checked as a stored document.
        var filter = new VisualizationAuthorizationFilter(
            authorizationService, logger, VisualizationAuthorizationSubject.SourceDocument, visualizationService: null);

        var decision = await filter.DecideRequestAsync(httpContext, documentId, cancellationToken);
        if (!decision.IsAllowed)
        {
            return decision;
        }

        return await VisualizationEndpoints.FindAndAuthorizeRelatedAsync(
            httpContext,
            documentId,
            query ?? new VisualizationQueryParameters(),
            findRelated,
            authorizationService,
            (ILogger?)logger ?? NullLogger.Instance,
            cancellationToken);
    }

    /// <summary>
    /// <see cref="GetRelatedDocumentsAsCallerAsync(HttpContext?, Guid, VisualizationQueryParameters?, Func{Guid, VisualizationOptions, CancellationToken, Task{DocumentGraphResponse}}, CancellationToken)"/>
    /// over <see cref="IVisualizationService.GetRelatedDocumentsAsync"/>, the search the route's own handler uses for a stored
    /// document. The service is resolved from <c>httpContext.RequestServices</c> only inside the search delegate, which runs once and
    /// only after the source document is authorized: a null context, no authenticated identity or any refusal resolves nothing.
    /// </summary>
    public static Task<VisualizationAccess> GetRelatedDocumentsAsCallerAsync(
        HttpContext? httpContext,
        Guid documentId,
        VisualizationQueryParameters? query,
        CancellationToken cancellationToken) =>
        GetRelatedDocumentsAsCallerAsync(
            httpContext,
            documentId,
            query,
            (sourceId, options, ct) =>
                httpContext!.RequestServices.GetRequiredService<IVisualizationService>().GetRelatedDocumentsAsync(sourceId, options, ct), // Allowed implies a non-null context.
            cancellationToken);

    private const string AccessCheckFailedDetail = "Authorization check failed";

    /// <summary>
    /// The request-level decision: the ONE implementation, behind both this filter and
    /// <see cref="GetRelatedDocumentsAsCallerAsync(HttpContext?, Guid, VisualizationQueryParameters?, Func{Guid, VisualizationOptions, CancellationToken, Task{DocumentGraphResponse}}, CancellationToken)"/>.
    /// In order: the caller's <c>oid</c>, the bearer token, then (uploaded content: nothing stored to check) the source id, the
    /// caller's own held upload (only when this instance has an <see cref="IVisualizationService"/>), and Read on the source
    /// document as the caller.
    /// </summary>
    private async Task<VisualizationAccess> DecideRequestAsync(HttpContext httpContext, Guid documentId, CancellationToken ct)
    {
        var user = httpContext.User;

        // Extract Azure AD Object ID from claims.
        // DataverseAccessDataSource requires the 'oid' claim to lookup user in Dataverse.
        // Fallback chain matches other authorization filters in the codebase.
        var userId = CallerResolution.ResolveObjectId(user);

        if (string.IsNullOrEmpty(userId))
        {
            _logger?.LogWarning("[VISUALIZATION-AUTH] Authorization failed: User identity not found in claims");
            return VisualizationAccess.Refused(VisualizationAccessOutcome.MissingCallerIdentity, "User identity not found");
        }

        // The caller's bearer token, checked HERE rather than left to fail downstream. Access is
        // evaluated AS THE CALLER; without a token AuthorizationService returns AccessRights.None by
        // design and never falls back to app-only, so a tokenless request would otherwise present as a
        // uniform "you may read nothing" rather than as the missing credential it is.
        if (string.IsNullOrEmpty(TokenHelper.ExtractBearerTokenOrNull(httpContext)))
        {
            _logger?.LogWarning(
                "[VISUALIZATION-AUTH] Authorization failed for caller {UserId}: no bearer token, so access "
                + "cannot be evaluated as the caller. Refusing rather than evaluating app-only.", userId);

            return VisualizationAccess.Refused(
                VisualizationAccessOutcome.MissingCallerToken,
                "A caller bearer token is required to evaluate access.");
        }

        if (_subject == VisualizationAuthorizationSubject.UploadedContent)
        {
            // Nothing stored exists yet to authorize against — see AddVisualizationContentAuthorizationFilter.
            // The obligation is published all the same, so this route's handler is bound by the same
            // fail-closed check as the document-keyed one and the two cannot drift.
            _logger?.LogInformation(
                "[VISUALIZATION-AUTH] Content upload authorized for caller {UserId}; any rows served from "
                + "the resulting similarity surface will be authorized per row.", userId);

            return VisualizationAccess.RequestAllowed(RowObligation());
        }

        if (documentId == Guid.Empty)
        {
            _logger?.LogWarning("[VISUALIZATION-AUTH] Authorization failed: Invalid or missing documentId in route");
            return VisualizationAccess.Refused(
                VisualizationAccessOutcome.InvalidDocumentId,
                "Document identifier not found or invalid in request");
        }

        try
        {
            // GitHub #3405: the id may be a file the CALLER uploaded for comparison rather than a stored document. The lookup is
            // keyed by the caller's tenant and object id (both from the validated token), so it finds only the caller's own held
            // uploads. Every other id (another user's upload, an expired one, one never issued, or a stored document) takes the
            // same document check below and gets the same answer. The rows the comparison returns are still authorized one by one
            // by the handler.
            if (await IsCallersHeldUploadAsync(user, documentId, userId, ct))
            {
                return VisualizationAccess.RequestAllowed(RowObligation(uploadId: documentId));
            }

            var result = await _authorizationService.AuthorizeAsync(
                user,
                [documentId],
                httpContext,
                ct);

            if (!result.Success)
            {
                _logger?.LogWarning(
                    "[VISUALIZATION-AUTH] Document access DENIED: DocumentId={DocumentId}, UserId={UserId}, Reason={Reason}",
                    documentId,
                    userId,
                    result.Reason);

                return VisualizationAccess.Refused(
                    VisualizationAccessOutcome.DocumentAccessDenied,
                    result.Reason ?? "Access denied to document");
            }

            _logger?.LogDebug(
                "[VISUALIZATION-AUTH] Document access GRANTED: DocumentId={DocumentId}, UserId={UserId}",
                documentId,
                userId);

            // Read on the SOURCE says nothing about the neighbours the similarity search will return.
            // Publishing the obligation is what makes that gap the handler's problem instead of nobody's.
            return VisualizationAccess.RequestAllowed(RowObligation());
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex,
                "[VISUALIZATION-AUTH] Authorization check failed with exception: DocumentId={DocumentId}, UserId={UserId}",
                documentId,
                userId);

            return VisualizationAccess.Refused(VisualizationAccessOutcome.AccessCheckFailed, AccessCheckFailedDetail);
        }
    }

    /// <summary>
    /// Maps a request-level refusal to the response this route has always sent for it (status, title, <c>detail</c>, type).
    /// </summary>
    private static IResult ToProblem(VisualizationAccess decision) => decision.Outcome switch
    {
        VisualizationAccessOutcome.MissingCallerIdentity or VisualizationAccessOutcome.MissingCallerToken => Results.Problem(
            statusCode: 401,
            title: "Unauthorized",
            detail: decision.Detail,
            type: "https://tools.ietf.org/html/rfc7235#section-3.1"),
        VisualizationAccessOutcome.InvalidDocumentId => Results.Problem(
            statusCode: 400,
            title: "Bad Request",
            detail: decision.Detail,
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.1"),
        VisualizationAccessOutcome.DocumentAccessDenied => Results.Problem(
            statusCode: 403,
            title: "Forbidden",
            detail: decision.Detail,
            type: "https://tools.ietf.org/html/rfc7231#section-6.5.3"),

        // AccessCheckFailed, and fail closed for any outcome the filter does not produce.
        _ => Results.Problem(
            statusCode: 500,
            title: "Internal Server Error",
            detail: AccessCheckFailedDetail,
            type: "https://tools.ietf.org/html/rfc7231#section-6.6.1"),
    };

    /// <summary>
    /// True when <paramref name="id"/> is an upload the caller made and it is still held (GitHub #3405).
    /// </summary>
    /// <remarks>
    /// A cache fault answers false: the id then takes the stored-document check, so a stored document is still served (as it was
    /// before uploads were recognised here) and an upload is refused like any id the caller cannot read. Failing the whole
    /// request instead would take every stored-document lookup down with the cache.
    /// </remarks>
    private async Task<bool> IsCallersHeldUploadAsync(ClaimsPrincipal user, Guid id, string userId, CancellationToken cancellationToken)
    {
        var tenantId = TenantResolution.ResolveTenantId(user);
        if (_visualizationService is null || string.IsNullOrWhiteSpace(tenantId))
        {
            return false;
        }

        try
        {
            return await _visualizationService.IsUploadHeldForAsync(id, tenantId, userId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(
                "[VISUALIZATION-AUTH] Upload lookup failed ({ExceptionType}); treating the id as a stored document.",
                ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// The per-row obligation the endpoint's fail-closed check asserts on; the filter publishes it, the shared method passes it on.
    /// </summary>
    private VisualizationAuthorization RowObligation(Guid? uploadId = null) => new()
    {
        RequiresPerRowDocumentAuthorization = true,
        Subject = _subject,
        UploadId = uploadId
    };

    /// <summary>
    /// Extract documentId from route parameter or endpoint arguments.
    /// </summary>
    private static Guid ExtractDocumentId(EndpointFilterInvocationContext context)
    {
        // Try route values first (e.g., /api/ai/visualization/related/{documentId})
        var routeValues = context.HttpContext.Request.RouteValues;
        if (routeValues.TryGetValue("documentId", out var routeValue) &&
            routeValue is string stringValue &&
            Guid.TryParse(stringValue, out var routeGuid))
        {
            return routeGuid;
        }

        // Try endpoint arguments (bound parameters)
        foreach (var argument in context.Arguments)
        {
            if (argument is Guid guid && guid != Guid.Empty)
            {
                return guid;
            }
        }

        return Guid.Empty;
    }
}
