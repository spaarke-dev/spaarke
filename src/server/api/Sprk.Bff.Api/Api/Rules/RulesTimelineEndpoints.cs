using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Timeline;

namespace Sprk.Bff.Api.Api.Rules;

// The Timeline area of the docketing rules engine (spaarke-rules-engine-r1 task 420, FR-20, FR-37; design 8.8):
//   GET /api/rules/rights/{id}/timeline?includeProjected=   the right's recorded Actions and Tasks, and (when asked) the items the rules would create
//                                                           (projected, computed on read, never stored) and its possible next steps.
//   GET /api/rules/families/{id}/timeline?includeProjected= the family's members' timelines merged in date order.
// Authorization (ADR-008, ADR-003): the /api/rules group requires sign-in (401). Then, all AS THE CALLER and all failing closed:
//   1. internal callers only (both routes): the shared filter task 422 wrote and the closure routes use (RequireInternalCallerAsync; uac-r2): a contact, a flagged
//      sprk_isexternal or an unresolvable caller is a 403, and so is a lookup fault, BEFORE any fact or event is read (the engine is an internal docketing feature; these
//      routes return rule outcomes and projections).
//   2. the right is read AS THE CALLER: its facts through the fact source's
// own access check, its Actions and Tasks through the caller's own Dataverse security context (IDataverseUserClient), so a right the caller cannot read
// is the same uniform 404 as one that does not exist, and an event they cannot read is in no entry (uac-r2: an inaccessible record is absent everywhere).
// The family's members are listed as the caller too; a member the caller cannot read is left out with no count. Errors are ProblemDetails with a stable
// errorCode (ADR-019): 403 for a caller with no user context or no Read on events, 404 uniform, 422 and 503 with their codes. Reads only: nothing is
// written, no run is recorded, no job is queued. Logs carry ids, counts and codes only (ADR-015, ADR-044).
public static partial class RulesEndpoints
{
    static partial void RegisterTimelineRoutes(RouteGroupBuilder group)
    {
        group.MapGet("/rights/{id:guid}/timeline", GetRightTimeline)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .WithName("GetRulesRightTimeline")
            .WithSummary("The timeline of an IP right: its Actions and Tasks, the items the rules would create, and its possible next steps")
            .WithDescription("Internal users only. Returns the right's recorded Actions and Tasks in date order. With includeProjected=true it also returns the items the rules would create (marked Projected, computed on read within the horizon and step limit of the docketing settings, never stored) and the possible next steps of its open blocks. A right the caller cannot read, or that does not exist, is a 404.")
            .Produces<RightTimelineResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/families/{id:guid}/timeline", GetFamilyTimeline)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .WithName("GetRulesFamilyTimeline")
            .WithSummary("The timeline of an IP family: its members' timelines merged in date order")
            .WithDescription("Internal users only. Returns the timelines of the family's members that the caller may read, merged in date order; each entry names its right. A family the caller cannot read, one with no readable member, or one that does not exist is a 404. A family of more than 30 members the caller may read is a 422.")
            .Produces<FamilyTimelineResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> GetRightTimeline(
        Guid id, [FromQuery] bool? includeProjected, HttpContext http, ILogger<TimelineService> logger, CancellationToken ct)
    {
        if (!TryResolveTimeline(http, logger, out var service))
            return TimelineProblem(NotConfigured, http);

        var result = await service.GetRightAsync(id, includeProjected ?? false, http.User, ct);
        return result.Value is { } timeline ? Results.Ok(timeline) : TimelineProblem(result.Refusal!, http);
    }

    internal static async Task<IResult> GetFamilyTimeline(
        Guid id, [FromQuery] bool? includeProjected, HttpContext http, ILogger<TimelineService> logger, CancellationToken ct)
    {
        if (!TryResolveTimeline(http, logger, out var service))
            return TimelineProblem(NotConfigured, http);

        var result = await service.GetFamilyAsync(id, includeProjected ?? false, http.User, ct);
        return result.Value is { } timeline ? Results.Ok(timeline) : TimelineProblem(result.Refusal!, http);
    }

    private static readonly TimelineRefusal NotConfigured =
        new(StatusCodes.Status503ServiceUnavailable, TimelineCodes.NotConfigured, "The rules engine is not configured in this environment.");

    /// <summary>
    /// The service is built inside the handler, never as a handler parameter: its fact source is refused at construction in an environment that is not
    /// configured for it, and that must be a stable 503, not a 500 (the interactive routes' pattern).
    /// </summary>
    private static bool TryResolveTimeline(HttpContext http, ILogger logger, out TimelineService service)
    {
        try
        {
            service = http.RequestServices.GetRequiredService<TimelineService>();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("[RULES-TIMELINE] the timeline service cannot be built here ({ExceptionType}).", ex.GetType().Name);
            service = null!;
            return false;
        }
    }

    private static IResult TimelineProblem(TimelineRefusal refusal, HttpContext http)
    {
        if (refusal.UniformNotFound)
            return ProblemDetailsHelper.UniformRecordNotFound(http);

        return Results.Problem(
            statusCode: refusal.Status,
            detail: refusal.Detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = refusal.ErrorCode, ["traceId"] = http.TraceIdentifier });
    }
}
