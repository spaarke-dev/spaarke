using NodaTime;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (FR-21, FR-23; contract <c>notes/ip-fact-contract-v1.md</c> 1.4.0): <c>GET /api/ip/rights/{id}/facts</c>,
/// the fact read model of one right, in its own group behind authorization (ADR-008; root CLAUDE.md §9), mapped from
/// <see cref="IpEndpoints.MapIpEndpoints"/>. It serves the document the engine's port <see cref="IIpFactSource"/> reads, from the same
/// code (<see cref="IpFactSource"/>); there is no second adapter.
/// </summary>
/// <remarks>
/// <para><b>Authorization, in order.</b> The group requires an authenticated caller (401). The record filter
/// (<see cref="RecordRouteAccessAuthorizationFilterExtensions"/>, operation <c>read</c>, entity set <c>sprk_iprights</c>) asks the caller's
/// own Read on the right: a caller who cannot read the right, and an id that names no right, are the same 403 (nothing shows whether a
/// walled right exists; uac-r2 §3c). The handler then reads the right as the application and answers its document, or 404 when the right
/// is gone by then. A related right outside the right's own family that the caller cannot read is left out of <c>links</c> entirely.</para>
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
            .RequireAuthorization();

        group.MapGet("/{id:guid}/facts", GetFactsAsync)
            .AddRecordRouteAccessAuthorizationFilter("read", ResolveRightAsync)
            .WithName("GetIpRightFacts")
            .WithSummary("The fact document of one IP right (contract 1.4.0)")
            .WithDescription("Returns the IpRightFacts document of the right as of now: contractVersion, classification, office, status, dates, " +
                "classes, design items, parent and parent chain, designations, links, current ownership, family, numbers, filing plan, renewal " +
                "instruction and renewal state, and linksPending (true, with unavailableFacts, while the creating wizard run's links are not " +
                "yet written). Identifiers, codes, dates and counts only. The caller must be able to read the right: otherwise 403, the same " +
                "for an id that names no right. A linked right of another family the caller cannot read is left out of links.")
            .Produces<System.Text.Json.JsonElement>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    private static async Task<IResult> GetFactsAsync(Guid id, HttpContext httpContext, IpFactSource source, CancellationToken ct)
    {
        var result = await source.ReadAfterAccessCheckAsync(id, SystemClock.Instance.GetCurrentInstant(), httpContext.User, ct).ConfigureAwait(false);
        httpContext.Response.Headers.CacheControl = "no-store";
        return result.Status switch
        {
            IpFactReadStatus.Found => Results.Json(result.Document!.Value),
            IpFactReadStatus.NotFound => IpLookupEndpoints.Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound,
                "The right was not found.", httpContext.TraceIdentifier),
            _ => IpLookupEndpoints.Problem(StatusCodes.Status403Forbidden, "ip_facts_forbidden",
                "The right's facts cannot be read by this caller.", httpContext.TraceIdentifier),
        };
    }

    /// <summary>The record the route is authorized on: the right named in the route. A missing or malformed id throws, and a throw denies (one 403).</summary>
    private static ValueTask<(string EntitySet, Guid RecordId)?> ResolveRightAsync(EndpointFilterInvocationContext context) =>
        Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var id) && id != Guid.Empty
            ? ValueTask.FromResult<(string, Guid)?>((RightEntitySet, id))
            : throw new InvalidOperationException("The request names no right.");
}
