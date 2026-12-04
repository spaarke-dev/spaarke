using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Signals;

/// <summary>
/// The claim route's mapping (spaarke-intake-pipeline-r1 task 025), in the one mapper. The Signal access answers are the decision-plan
/// route's (<see cref="ToHttp(SignalAccessOutcome, HttpContext)"/>: 401, the single 403, 503, else the uniform 404); the handler's NotFound
/// is the same uniform 404; its other refusals carry the handler's own reason code and fixed detail (no record text).
/// </summary>
public static partial class DecisionResultMapper
{
    /// <summary><c>POST /api/v1/signals/{signalId}/claim</c>.</summary>
    public static IResult ToHttp(SignalClaimResult result, HttpContext httpContext)
    {
        switch (result.Status)
        {
            case SignalClaimStatus.UserContextRequired:
                return Problem(UserContextRequiredProblem, httpContext);
            case SignalClaimStatus.NotAllowed:
                // Allowed never reaches here as NotAllowed; anything that is not a known refusal is the uniform 404.
                return result.Access == SignalAccessOutcome.Allowed ? RecordNotFound(httpContext) : ToHttp(result.Access, httpContext);
        }

        if (result.Claim is not { } claim)
        {
            return AccessUnavailable(httpContext);
        }

        return claim.Outcome switch
        {
            WorkItemClaimOutcome.Claimed => Results.Ok(new SignalClaimResponse(result.SignalId, new WorklistClaim(WorkItemClaimStates.Mine))),
            WorkItemClaimOutcome.NotFound => RecordNotFound(httpContext),
            WorkItemClaimOutcome.Forbidden => ClaimProblem(StatusCodes.Status403Forbidden, "Forbidden", claim, httpContext),
            WorkItemClaimOutcome.AlreadyClaimed or WorkItemClaimOutcome.WrongState => ClaimProblem(StatusCodes.Status409Conflict, "Conflict", claim, httpContext),
            _ => ClaimProblem(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", claim, httpContext),
        };
    }

    /// <summary>A handler refusal with its own code and fixed detail. A refusal without them (a handler defect) is the generic 503, never
    /// a guessed code.</summary>
    private static IResult ClaimProblem(int status, string title, WorkItemClaimResult claim, HttpContext httpContext) =>
        claim.ReasonCode is { } code && claim.Detail is { } detail
            ? Problem(new FixedProblem(status, title, detail, code), httpContext)
            : AccessUnavailable(httpContext);
}
