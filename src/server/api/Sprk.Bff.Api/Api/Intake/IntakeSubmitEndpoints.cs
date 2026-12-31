using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.Intake;

/// <summary>The 200/201 body: the ids a repeat of the same key returns, and the request number when Dataverse has assigned one.</summary>
public sealed record IntakeSubmitResponse(Guid RequestId, Guid DocumentId, Guid RunId, string? RequestNumber);

/// <summary>
/// The Console door of the intake pipeline (spaarke-intake-pipeline-r1 task 022, FR-14): <c>POST /api/intake/requests</c> turns one file the
/// signed-in person uploaded into their chat session into one request and one run, once per <c>X-Idempotency-Key</c>.
/// </summary>
/// <remarks>
/// <para><b>Authorization (ADR-008, ADR-034).</b> The group requires an authenticated caller (401 without a token). The route's
/// <see cref="IntakeSubmitAuthorizationFilter"/> runs before the handler, in this order, and nothing is created before all of it passes:
/// the door switch (<c>IntakePipeline:Doors:Console</c>, ships off, ADR-032: 503 <c>INTAKE_DISABLED</c>), the <c>X-Idempotency-Key</c> header
/// (400 <c>INTAKE_IDEMPOTENCY_KEY_REQUIRED</c>), the request type (400 <c>INTAKE_REQUEST_TYPE_UNSUPPORTED</c>: absent or NDA only), and the
/// session: the caller must own it (the one lookup of <see cref="SessionOwnershipFilterExtensions"/>), else 404
/// <c>INTAKE_DOCUMENT_NOT_FOUND</c>. The handler then reads the file from the session's own upload cache (404 when it is not in the session
/// or its bytes have expired).</para>
/// <para><b>Errors (ADR-019).</b> Every non-2xx is a ProblemDetails with a stable <c>errorCode</c> and the <c>correlationId</c>; a body never
/// carries a file name, a file's text or an id the caller did not send: 400 <c>INTAKE_NOT_REVIEWABLE</c> (the chosen type's harness
/// cannot review the file's format, decided before anything is created), 403 <c>INTAKE_FORBIDDEN</c> (no internal user resolves),
/// 409 <c>INTAKE_IDEMPOTENCY_KEY_REUSED</c>, 422 <c>INTAKE_CONTAINER_REFUSED</c>, 500 <c>INTAKE_OWNER_UNRESOLVED</c>,
/// 503 <c>INTAKE_UNAVAILABLE</c> (the same key can be retried).</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing - the external create (<c>ExternalIntakeEndpoints</c>, a CIAM contact on the
/// external plane) and <c>IntakeRunStatusEndpoints</c> (a read). (2) Extension - the external create binds the caller to a contact and its
/// plane's gates, so an internal person cannot use it. (3) Cost of doing nothing - an attorney or business user cannot turn an uploaded NDA
/// into a request, so the Console door (FR-14) does not exist.</para>
/// </remarks>
public static class IntakeSubmitEndpoints
{
    public const string DisabledCode = "INTAKE_DISABLED";
    public const string KeyRequiredCode = "INTAKE_IDEMPOTENCY_KEY_REQUIRED";
    public const string KeyReusedCode = "INTAKE_IDEMPOTENCY_KEY_REUSED";
    public const string RequestTypeUnsupportedCode = "INTAKE_REQUEST_TYPE_UNSUPPORTED";
    public const string DocumentNotFoundCode = "INTAKE_DOCUMENT_NOT_FOUND";
    public const string ForbiddenCode = "INTAKE_FORBIDDEN";
    public const string ContainerRefusedCode = "INTAKE_CONTAINER_REFUSED";
    public const string OwnerUnresolvedCode = "INTAKE_OWNER_UNRESOLVED";
    public const string UnavailableCode = "INTAKE_UNAVAILABLE";

    /// <summary>400: the chosen request type's harness cannot review the file's format (NDA review: .docx only). Nothing was created.</summary>
    public const string NotReviewableCode = "INTAKE_NOT_REVIEWABLE";

    /// <summary>The header that names one click.</summary>
    public const string IdempotencyHeader = "X-Idempotency-Key";

    /// <summary>The longest key accepted (a GUID is 36).</summary>
    public const int MaxKeyLength = 128;

    /// <summary>The door's name in <c>IntakePipeline:Doors</c> (the kill-switch key).</summary>
    public const string DoorName = "Console";

    /// <summary>The Console's run pass: the run id is <c>RunIdFor(request, "console")</c>.</summary>
    public static readonly IntakeRunPass ConsolePass = new("Console", "console", "console-enqueued");

    /// <summary>What the filter hands the handler (<see cref="HttpContext.Items"/>).</summary>
    internal sealed record SubmitContext(ChatSession Session, Guid FileId, string Key, int? RequestType, string TenantId, string Oid);

    internal static readonly object SubmitContextKey = new();

    public static IEndpointRouteBuilder MapIntakeSubmitEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/intake/requests")
            .WithTags("Intake")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization();

        group.MapPost("/", SubmitAsync)
            .AddEndpointFilter<IntakeSubmitAuthorizationFilter>()
            .WithName("SubmitIntakeRequest")
            .WithSummary("Submit a chat-session file as one intake request (the Console door)")
            .WithDescription(
                "Body { sessionId, sessionFileId, requestType? }; header X-Idempotency-Key (one per click). Creates one request (channel Console, " +
                "owned by the caller's team), files the session file on it and starts one run: 201 the first time, 200 with the same ids on a repeat. " +
                "400 INTAKE_IDEMPOTENCY_KEY_REQUIRED / INTAKE_REQUEST_TYPE_UNSUPPORTED / INTAKE_NOT_REVIEWABLE; 403 INTAKE_FORBIDDEN; 404 INTAKE_DOCUMENT_NOT_FOUND; " +
                "409 INTAKE_IDEMPOTENCY_KEY_REUSED; 422 INTAKE_CONTAINER_REFUSED; 500 INTAKE_OWNER_UNRESOLVED; 503 INTAKE_DISABLED / INTAKE_UNAVAILABLE.")
            .Accepts<IntakeSubmitRequest>("application/json")
            .Produces<IntakeSubmitResponse>(StatusCodes.Status201Created)
            .Produces<IntakeSubmitResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> SubmitAsync(
        IntakeSubmitRequest body,
        HttpContext http,
        IntakeRequestSubmitService service,
        ITenantCache cache,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        if (http.Items[SubmitContextKey] is not SubmitContext gate)
        {
            // The filter did not run: refuse rather than act unchecked.
            return Problem(http, StatusCodes.Status500InternalServerError, "Internal Server Error", OwnerUnresolvedCode, "The request could not be checked.");
        }

        // Step 3: the file, from the session's own upload manifest and cache. A file not in the session, or whose bytes have expired (4 h), is one 404.
        var file = gate.Session.UploadedFiles?.FirstOrDefault(f => Guid.TryParse(f.FileId, out var id) && id == gate.FileId);
        if (file is null)
        {
            return NotFound(http);
        }

        byte[]? bytes;
        try
        {
            bytes = await cache.GetAsync<byte[]>(
                gate.TenantId, SessionUploadCacheKeys.BinaryResource, SessionUploadCacheKeys.CacheId(gate.Session.SessionId, file.FileId),
                SessionUploadCacheKeys.Version, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Exception type and correlation id only: the message can carry a cache key, which names a session and a file (ADR-015).
            logger.LogWarning(
                "Intake submit: the session upload cache could not be read ({ExceptionType}), correlation {CorrelationId}",
                ex.GetType().Name, http.TraceIdentifier);
            return Unavailable(http);
        }

        if (bytes is not { Length: > 0 })
        {
            return NotFound(http);
        }

        var result = await service.SubmitAsync(
            new IntakeSubmission(
                ConsolePass, IntakeChannels.Console, new IntakeSubmitCaller(gate.Oid, gate.TenantId), gate.Key, file.FileId, gate.RequestType,
                new IntakeSubmitFile(file.FileName, bytes, file.ContentType), new IntakeFileOrigin.OwnUpload()),
            http.TraceIdentifier, ct).ConfigureAwait(false);

        switch (result.Outcome)
        {
            case IntakeSubmitOutcome.Accepted:
                var number = await service.ReadRequestNumberAsync(result.RequestId, ct).ConfigureAwait(false);
                var response = new IntakeSubmitResponse(result.RequestId, result.DocumentId, result.RunId, number);
                return result.Created
                    ? Results.Created($"/api/intake/requests/{result.RequestId}/runs", response)
                    : Results.Ok(response);
            case IntakeSubmitOutcome.KeyReused:
                return Problem(http, StatusCodes.Status409Conflict, "Conflict", KeyReusedCode,
                    "This submission key was already used for a different document or request type.");
            case IntakeSubmitOutcome.NotReviewable:
                return Problem(http, StatusCodes.Status400BadRequest, "Bad Request", NotReviewableCode,
                    "Only Word (.docx) files can be reviewed for this request type. Submit it without a request type to send it to the legal team.");
            case IntakeSubmitOutcome.ContainerRefused:
                return Problem(http, StatusCodes.Status422UnprocessableEntity, "Unprocessable Entity", ContainerRefusedCode,
                    "This document cannot be submitted as a request: no storage is available for it. Contact your administrator.");
            case IntakeSubmitOutcome.OwnerUnresolved when result.RefusalCode == RecordOwnerRefusal.ActingUserUnresolved:
                return Problem(http, StatusCodes.Status403Forbidden, "Forbidden", ForbiddenCode, "You cannot submit requests.");
            case IntakeSubmitOutcome.OwnerUnresolved:
                return Problem(http, StatusCodes.Status500InternalServerError, "Internal Server Error", OwnerUnresolvedCode,
                    "The owning team could not be determined. Nothing was submitted; contact your administrator.");
            default:
                return Unavailable(http);
        }
    }

    internal static IResult NotFound(HttpContext http) =>
        Problem(http, StatusCodes.Status404NotFound, "Not Found", DocumentNotFoundCode, "The document was not found.");

    internal static IResult Unavailable(HttpContext http) =>
        Problem(http, StatusCodes.Status503ServiceUnavailable, "Service Unavailable", UnavailableCode,
            "The request could not be submitted right now. Try again.");

    internal static IResult Problem(HttpContext http, int status, string title, string code, string detail) =>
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
