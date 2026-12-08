using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Signals;

/// <summary>
/// <c>POST /api/v1/signals/{signalId}/claim</c> (spaarke-intake-pipeline-r1 task 025, FR-11): the caller claims a Decide-lane Work Item
/// whose core record needs a claim before it is decided (today an intake request). The client names only the Signal; the core record is
/// the Signal's own link, read on the server. Replaces the retired <c>POST /api/v1/intake/requests/{requestId}/claim</c>.
/// </summary>
/// <remarks>
/// <para><b>Authorization (uac-r2 pin 1, D-29).</b> <c>RequireAuthorization</c> on the group; the record-level decision is
/// <see cref="IDecisionCapability.ClaimAsync"/>, which authorizes the Signal AS THE CALLER (<see cref="SignalCoreRecordAccess"/>, the same
/// check as the decision-plan and commit routes) and only then hands the Signal's core record to the narrow per-core-table
/// <see cref="IWorkItemClaimHandler"/>, whose own chain checks the core record as the caller (Read and Write) before membership, the
/// caller's contact, the kill switch and the state. Every failed record check, a Signal outside the Decide lane and a core table with no
/// handler answer the same uniform 404. This follows the Signals routes' self-authorizing capability idiom (no endpoint filter), like
/// the plan and commit routes.</para>
/// <para><b>Placement justification (CLAUDE.md section 10; .claude/constraints/bff-extensions.md).</b> The claim writes a Dataverse row
/// the BFF already owns (the intake claim chain); the route is a thin entry over <see cref="IDecisionCapability"/>, mapped unconditionally
/// with its services registered unconditionally (SignalsModule). No AI-internal type is used.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the intake claim route did this for one core table, addressed by
/// the request id. Extension: it is replaced, not duplicated (one route, the old one retired). Cost of doing nothing: the Console Worklist,
/// the Record Decisions dialog and Copilot each need host wiring and a core-record id to claim, so no surface can claim from the Work Item.</para>
/// </remarks>
public static class SignalClaimEndpoints
{
    public static void MapSignalClaimEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/signals")
            .WithTags("Signals")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization();

        group.MapPost("/{signalId:guid}/claim", ClaimAsync)
            .WithName("ClaimSignalWorkItem")
            .WithSummary("Claim a Decide-lane Work Item for the caller")
            .WithDescription("Claims the Work Item's core record for the caller, when it needs a claim before it is decided (today an intake "
                + "request). 404 when the Signal or its core record is not readable (and writable) by the caller, or the item needs no claim; "
                + "403 when the caller cannot work the item or cannot be resolved; 409 when someone else has claimed it or it is not waiting "
                + "for a decision; 503 when the claim is switched off or could not be made.")
            .Produces<SignalClaimResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> ClaimAsync(
        Guid signalId,
        HttpContext httpContext,
        IDecisionCapability decisions,
        CancellationToken ct) =>
        DecisionResultMapper.ToHttp(await decisions.ClaimAsync(httpContext, signalId, ct), httpContext);
}

/// <summary>A successful claim: the Work Item is now the caller's (<see cref="WorkItemClaimStates.Mine"/>).</summary>
public sealed record SignalClaimResponse(Guid SignalId, WorklistClaim Claim);
