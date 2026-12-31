using NodaTime;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using static Sprk.Bff.Api.Api.Rules.RulesEndpoints;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (FR-21, FR-23; contract <c>notes/ip-fact-contract-v1.md</c>, at
/// <see cref="IpFactReadModel.ContractVersion"/>): <c>GET /api/ip/rights/{id}/facts</c>,
/// the fact read model of one right, in its own group behind authorization (ADR-008; root CLAUDE.md §9), mapped from
/// <see cref="IpEndpoints.MapIpEndpoints"/>. It serves the document the engine's port <see cref="IIpFactSource"/> reads, from the same
/// code (<see cref="IpFactSource"/>); there is no second adapter.
/// </summary>
/// <remarks>
/// <para><b>Authorization, in order.</b> The group requires an authenticated caller (401) who is an internal user (403 for any other, whatever the right;
/// <see cref="RequireInternalCallerAsync"/>, as on every group under <c>/api/ip</c>). The record filter, in its fixed-entity-set form
/// (<see cref="RecordRouteAccessAuthorizationFilterExtensions"/>, operation <c>read</c>, entity set <c>sprk_iprights</c>, route key <c>id</c>),
/// asks the caller's own Read on the right: a caller who cannot read the right, an id that names no right and a probe fault are ONE answer, the
/// uniform 404 (<see cref="ProblemDetailsHelper.UniformRecordNotFound"/>; nothing shows whether a walled right exists; uac-r2 §3c). The handler
/// then reads the right as the application, and REQUIRES the filter's published answer for this right (<see cref="IpFactSource.ReadAfterAccessCheckAsync"/>):
/// without it, or when a related read is refused (no person, the family unreadable, a question unanswered), it answers the same uniform 404,
/// byte for byte. For an internal user, a right the caller cannot read is therefore never a 403. Every related right the document would show (an ancestor, a child or
/// designation, the other end of a link) is held to its own Read check, in the same family or another; what the caller cannot read is absent, as
/// if it did not exist. The renewal facts follow the caller's rights on the renewal rows (<see cref="IpFactSource"/>).</para>
/// <para><b>Always the current moment.</b> The route reads <c>as of now</c>; a point-in-time read is the engine's port, which takes
/// <c>asOf</c>. The answer is <c>Cache-Control: no-store</c>: a document carries a right's identifiers and dates for one caller.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>IpEndpoints</c> (typed writes, a different group and verb) and
/// <c>IpLookupEndpoints</c> (pickers). Extension: neither returns a right's facts; a group of its own keeps one authorization shape per
/// file (the route guard reads the group in this file). Cost of doing nothing: no HTTP reader for the contract's document (FR-21).</para>
/// </remarks>
public static class IpFactEndpoints
{
    private const string RightEntitySet = "sprk_iprights";

    public static void MapIpFactEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/ip/rights")
            .WithTags("IP")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization()
            .AddEndpointFilter(RequireInternalCallerAsync);

        group.MapGet("/{id:guid}/facts", GetFactsAsync)
            .AddRecordRouteAccessAuthorizationFilter("read", RightEntitySet, "id")
            .WithName("GetIpRightFacts")
            .WithSummary($"The fact document of one IP right (contract {IpFactReadModel.ContractVersion})")
            .WithDescription("Internal users only (403 otherwise). Returns the IpRightFacts document of the right as of now: contractVersion, classification, office, status, dates, " +
                "classes, design items, parent and parent chain, designations, links, current ownership, family, numbers, filing plan, renewal " +
                "instruction and renewal state, whether priority is claimed, and linksPending (true while the creating wizard run's links are not yet written). " +
                "unavailableFacts names the facts the document cannot give, and is present only when there is one: links and " +
                "dates.earliestPriority while linksPending is true; renewal when the right's renewal history cannot be read, and " +
                "parent.lastPaidPeriod and parent.lastPaidOn when the parent's cannot (these three are then absent, never null); " +
                "dates.nextRenewal (then null) with renewal, or when the caller cannot read that date; " +
                "renewal.reinstatement when the right's latest reinstatement record is not one to be used; " +
                "and priorityClaim when what is stated is not known, or nothing says that priority is claimed while the links that would are not all written. Identifiers, codes, dates and counts only. The caller must be able to read the right: otherwise 404, the same " +
                "for an id that names no right. A related right (parent, child, designation, link end) the caller cannot read is absent, as if " +
                "it did not exist.")
            .Produces<System.Text.Json.JsonElement>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    private static async Task<IResult> GetFactsAsync(Guid id, HttpContext httpContext, IpFactSource source, CancellationToken ct)
    {
        var result = await source.ReadAfterAccessCheckAsync(id, SystemClock.Instance.GetCurrentInstant(), httpContext, ct).ConfigureAwait(false);
        if (result.Status != IpFactReadStatus.Found)
        {
            // The filter's own body, byte for byte: an unknown right, a right the caller cannot read, a right that is gone after the check and a
            // refused related read are one answer (uac-r2 §3c).
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Json(result.Document!.Value);
    }
}
