using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.Intake;

/// <summary>
/// The internal run-status route of an intake request (spaarke-intake-pipeline-r1 task 024, FR-16), for the Console:
/// <c>GET /api/intake/requests/{requestId}/runs</c>. The external route (the Front Door's) is
/// <c>ExternalIntakeRunStatusEndpoints</c>; both answer the same <see cref="IntakeRequestRunStatusDto"/> through
/// <see cref="ReadAsync"/>.
/// </summary>
/// <remarks>
/// <para><b>Authorization (ADR-008, ADR-034).</b> The group requires an authenticated caller (401 without a token). The route's
/// <see cref="IntakeRunStatusAuthorizationFilter"/> runs before the handler: the caller must hold Read on the <c>sprk_servicerequest</c>,
/// asked as the caller (<see cref="IntakeRunStatusService.GetCallerRightsAsync"/>). No Read, an unknown id and a fault are all the same
/// 404 <c>INTAKE_REQUEST_NOT_FOUND</c>, with no data.</para>
/// <para><b>Errors (ADR-019).</b> Every non-2xx is a ProblemDetails with <c>errorCode</c> and <c>correlationId</c>. A read fault after
/// authorization is 503 <c>INTAKE_STATUS_UNAVAILABLE</c>; a request that is gone or is not an intake request is the 404.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — the admin run routes (<c>IntakeRunsAdminEndpoints</c>, SystemAdmin only, with
/// admin-attention text) and the Office job-status routes (Office rows only, FR-06b). (2) Extension — neither may serve a requester or a team
/// member: one is admin-only and shows attention text, the other must never return an intake run. (3) Cost of doing nothing — the Console
/// cannot show where an intake request is (FR-16).</para>
/// </remarks>
public static class IntakeRunStatusEndpoints
{
    /// <summary>The fixed detail of every 404, whatever its cause, so the route is no existence oracle.</summary>
    internal const string NotFoundDetail = "The requested record was not found.";

    public static IEndpointRouteBuilder MapIntakeRunStatusEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/intake/requests")
            .WithTags("Intake")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization();

        group.MapGet("/{requestId:guid}/runs", GetRunsAsync)
            .AddEndpointFilter<IntakeRunStatusAuthorizationFilter>()
            .WithName("GetIntakeRequestRuns")
            .WithSummary("The intake runs of a service request, with their stages and statuses")
            .WithDescription(
                "The request's intake stage and every intake run (oldest first) with its status, current stage, the ten stages " +
                "(name, status, time) and its created and completed times. Output document ids only once a run is approved or returned. " +
                "The caller must hold Read on the request; otherwise, and for an unknown id, 404 INTAKE_REQUEST_NOT_FOUND. " +
                "503 INTAKE_STATUS_UNAVAILABLE when the status could not be read.")
            .Produces<IntakeRequestRunStatusDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static Task<IResult> GetRunsAsync(
        Guid requestId,
        HttpContext http,
        IntakeRunStatusService service,
        ILogger<IntakeRunStatusService> logger,
        CancellationToken cancellationToken) =>
        // The output ids this caller may open: filed on the request and readable AS THE CALLER (review 2).
        ReadAsync(requestId, http, service, logger, cancellationToken,
            service.CallerReadableOutputs(TokenHelper.ExtractBearerTokenOrNull(http)));

    /// <summary>
    /// The handler both routes share, reached only after the route's filter allowed the caller: the status, 404 for a request that is gone or
    /// is not an intake request, 503 for a read fault (the output-id check's included).
    /// </summary>
    /// <param name="keepOutputs">The route's output-id rule (<see cref="IntakeRunStatusService.GetAsync"/>): the caller's readable outputs
    /// internally (<see cref="IntakeRunStatusService.CallerReadableOutputs"/>), the requester's own document list externally.</param>
    internal static async Task<IResult> ReadAsync(
        Guid requestId, HttpContext http, IntakeRunStatusService service, ILogger logger, CancellationToken ct,
        IntakeOutputDocumentFilter keepOutputs)
    {
        IntakeRequestRunStatusDto? status;
        try
        {
            status = await service.GetAsync(requestId, keepOutputs, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The exception text can carry query or row detail: log the type only.
            logger.LogWarning("Intake run status of request {RequestId} could not be read ({ExceptionType})", requestId, ex.GetType().Name);
            return Unavailable(http);
        }

        return status is null ? NotFound(http) : Results.Ok(status);
    }

    /// <summary>The one 404 of both routes: no access, an unknown id, a fault during authorization, a request that is not an intake request.</summary>
    internal static IResult NotFound(HttpContext http) =>
        Problem(http, StatusCodes.Status404NotFound, "Not Found", IntakeRunStatusService.RequestNotFoundCode, NotFoundDetail);

    internal static IResult Unavailable(HttpContext http) =>
        Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", IntakeRunStatusService.StatusUnavailableCode,
            "The status could not be read right now. Try again.");

    private static IResult Problem(HttpContext http, int status, string title, string code, string detail) =>
        Results.Problem(
            title: title,
            detail: detail,
            statusCode: status,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = code,
                ["correlationId"] = http.TraceIdentifier,
            });
}

/// <summary>
/// The internal run-status route's authorization (ADR-008, ADR-034): the caller's rights on the request, asked as the caller through
/// <see cref="IntakeRunStatusService.GetCallerRightsAsync"/> (None for no token and any fault), must include Read. Anything else is the
/// route's one 404; the handler is not reached.
/// </summary>
public sealed class IntakeRunStatusAuthorizationFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var service = http.RequestServices.GetService<IntakeRunStatusService>();
        if (service is null
            || !http.Request.RouteValues.TryGetValue("requestId", out var raw)
            || !Guid.TryParse(raw?.ToString(), out var requestId))
        {
            return IntakeRunStatusEndpoints.NotFound(http);
        }

        var rights = await service.GetCallerRightsAsync(TokenHelper.ExtractBearerTokenOrNull(http), requestId, http.RequestAborted).ConfigureAwait(false);
        if (!rights.HasFlag(AccessRights.Read))
        {
            return IntakeRunStatusEndpoints.NotFound(http);
        }

        return await next(context).ConfigureAwait(false);
    }
}
