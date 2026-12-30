using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Interactive;

namespace Sprk.Bff.Api.Api.Rules;

// The Interactive area of the docketing rules engine (spaarke-rules-engine-r1 task 408, FR-16, NFR-02; design 8.5):
//   POST /api/rules/actions/{actionId}/preview  evaluate the Action now and explain each intent; writes nothing.
//   POST /api/rules/actions/{actionId}/commit   execute the previewed plan, keyed by its plan hash; a changed plan is a 409.
// Authorization (ADR-008, ADR-003): the /api/rules group requires sign-in (401); each route then admits internal users only (the closure routes'
// shared filter, RequireInternalCallerAsync, uac-r2 pre-master ruling 2026-12-13: a contact, a flagged sprk_isexternal or an unresolvable caller, and
// a lookup fault or timeout, are a 403 before any record is asked about), then asks Dataverse, AS THE CALLER, for Write on the Action's own sprk_event
// row before anything is read or evaluated (RecordRouteAccessAuthorizationFilter: no Read, an absent row and a probe fault are the uniform 404; Read
// without Write is a 403; it fails closed). The right's facts are read as the caller too, so a right they cannot read is the same
// uniform 404 (uac-r2: an inaccessible record is absent everywhere). Errors are ProblemDetails with a stable errorCode (ADR-019); logs carry ids only.
// The request shape is checked inside the service, AFTER the filter, so a 400 never tells a caller anything about a record they cannot see.
public static partial class RulesEndpoints
{
    static partial void RegisterInteractiveRoutes(RouteGroupBuilder group)
    {
        group.MapPost("/actions/{actionId:guid}/preview", PreviewAction)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter("write", ActionEntitySet, "actionId")
            .WithName("PreviewRulesAction")
            .WithSummary("Preview the plan the rules engine would apply for an Action")
            .WithDescription("Evaluates the Action against the applied release as the caller and returns the plan hash (the commit key), the as-of date and each intent with its explanation. Writes nothing. Internal users only; the caller needs Write on the Action; a right or Action the caller cannot read is a 404.")
            .Produces<InteractivePreviewResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/actions/{actionId:guid}/commit", CommitAction)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter("write", ActionEntitySet, "actionId")
            .WithName("CommitRulesAction")
            .WithSummary("Execute the previewed plan of an Action")
            .WithDescription("Evaluates again and executes the plan only if it hashes to the planHash of the preview (409 otherwise); the plan is applied by the same executor as the background path (atomic claims, gates), so committing twice creates nothing new. Internal users only; the caller needs Write on the Action.")
            .Produces<InteractiveCommitResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary><c>sprk_event</c>'s entity SET: the Action is a row of it.</summary>
    internal const string ActionEntitySet = "sprk_events";

    internal static async Task<IResult> PreviewAction(
        Guid actionId, [FromBody] InteractivePreviewRequest? body, HttpContext http, ILogger<InteractiveRulesService> logger, CancellationToken ct)
    {
        if (!TryResolveInteractive(http, logger, out var service))
            return InteractiveProblem(new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.NotConfigured, "The rules engine is not configured in this environment."), http);

        var result = await service.PreviewAsync(actionId, body, http.User, ct);
        return result.Value is { } preview ? Results.Ok(preview) : InteractiveProblem(result.Refusal!, http);
    }

    internal static async Task<IResult> CommitAction(
        Guid actionId, [FromBody] InteractiveCommitRequest? body, HttpContext http, ILogger<InteractiveRulesService> logger, CancellationToken ct)
    {
        if (!TryResolveInteractive(http, logger, out var service))
            return InteractiveProblem(new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.NotConfigured, "The rules engine is not configured in this environment."), http);

        var result = await service.CommitAsync(actionId, body, http.User, http.TraceIdentifier, ct);
        return result.Value is { } commit ? Results.Ok(commit) : InteractiveProblem(result.Refusal!, http);
    }

    /// <summary>
    /// The service is built after the route filter has answered (never as a handler parameter, which the framework binds BEFORE the filter runs): its
    /// fact source is refused at construction in an environment that is not configured for it, and that must not turn a 403 or 404 into a 500.
    /// </summary>
    private static bool TryResolveInteractive(HttpContext http, ILogger logger, out InteractiveRulesService service)
    {
        try
        {
            service = http.RequestServices.GetRequiredService<InteractiveRulesService>();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("[RULES-INTERACTIVE] the interactive rules service cannot be built here ({ExceptionType}).", ex.GetType().Name);
            service = null!;
            return false;
        }
    }

    private static IResult InteractiveProblem(InteractiveRefusal refusal, HttpContext http)
    {
        if (refusal.UniformNotFound)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        var extensions = new Dictionary<string, object?> { ["errorCode"] = refusal.ErrorCode, ["traceId"] = http.TraceIdentifier };
        if (refusal.ReasonCode is not null)
            extensions["reasonCode"] = refusal.ReasonCode;
        return Results.Problem(statusCode: refusal.Status, detail: refusal.Detail, extensions: extensions);
    }
}
