using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Provenance;

namespace Sprk.Bff.Api.Api.Rules;

// The Provenance area of the docketing rules engine (spaarke-rules-engine-r1 task 419, FR-27, FR-39, NFR-07):
//   GET /api/rules/tasks/{id}/provenance   where one Task came from: the stamp, the controlled-English explanation, the sources and the
//                                          assurance tier. Internal callers only FIRST (RequireInternalCallerAsync, the closure and interactive
//                                          routes' filter; uac-r2 pre-master route pass K2: a contact, a flagged sprk_isexternal or an unresolvable
//                                          caller is the uniform 403 and nothing is read, even a Task they can read), then the caller must be able
//                                          to read the Task (the shared record-route filter, as GET /api/v1/events/{id}); one that cannot gets the
//                                          uniform 404, byte-identical to an absent id.
//   GET /api/rules/reports/by-version      per rule version, how many Tasks it created and how many are still open. Aggregate only; the
//                                          existing administrator policy "SystemAdmin" and the docketing administrator marker (task 418, uac-r2 pass 1 item 5);
//                                          the counts are the CALLER's own (uac-r2 absent-record rules): see ReportByVersionService.
// 401 from authentication, 403 for a caller who is not allowed, ProblemDetails with a stable errorCode on every other refusal (ADR-019).
// Logs carry ids and codes only (ADR-044, ADR-015).
public static partial class RulesEndpoints
{
    /// <summary><c>sprk_event</c>'s entity SET and the Read operation the Task route asks as the caller (the events route's own constants).</summary>
    private const string ProvenanceEventSet = "sprk_events";

    private const string ProvenanceReadOperation = "read";

    static partial void RegisterProvenanceRoutes(RouteGroupBuilder group)
    {
        group.MapGet("/tasks/{id:guid}/provenance", GetTaskProvenance)
            .AddEndpointFilter(RequireInternalCallerAsync)
            .AddRecordRouteAccessAuthorizationFilter(ProvenanceReadOperation, ProvenanceEventSet, "id")
            .WithName("GetRulesTaskProvenance")
            .WithSummary("Where a Task came from: the stamp, the rule in controlled English, its sources and its assurance tier")
            .WithDescription("Internal users only. An engine Task answers its stamp (rule key, version, release, hash, engine and calendar versions, source Action, run), the rule version rendered in controlled English from the stored release, the authorities it cites and its assurance tier (always labelled draft - not counsel-verified in R1). A Task that is not an engine Task answers its origin (source: manual, system, workflow, external, migration) and no explanation. A Task the caller may not read, or that does not exist, is the same 404.")
            .Produces<TaskProvenanceResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/reports/by-version", GetReportByVersion)
            .RequireAuthorization("SystemAdmin")
            .RequireDocketingAdministrator()
            .WithName("GetRulesReportByVersion")
            .WithSummary("Per rule version: the Tasks it created and how many are still open")
            .WithDescription("Aggregate only, for administrators. One row per (rule key, version, release). The counts are the caller's own: a Task the caller may not read is in no count. Optional ruleKey narrows the report to one rule.")
            .Produces<ByVersionReportResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static async Task<IResult> GetTaskProvenance(Guid id, HttpContext http, ProvenanceService provenance, CancellationToken ct)
    {
        var result = await provenance.GetAsync(id, ct);
        return result.Outcome switch
        {
            ProvenanceOutcome.Found => Results.Ok(result.Provenance),
            ProvenanceOutcome.NotFound => ProblemDetailsHelper.UniformRecordNotFound(http),
            ProvenanceOutcome.Unavailable => ProvenanceProblem(StatusCodes.Status503ServiceUnavailable, result.ErrorCode!, "The rule's release cannot be read now. Try again.", http),
            _ => ProvenanceProblem(StatusCodes.Status500InternalServerError, result.ErrorCode!, "The rule that created this Task cannot be shown.", http),
        };
    }

    internal static async Task<IResult> GetReportByVersion(HttpContext http, ReportByVersionService report, [FromQuery] string? ruleKey, CancellationToken ct)
    {
        if (ruleKey is not null && !ReportByVersionService.IsRuleKey(ruleKey))
        {
            return ProvenanceProblem(StatusCodes.Status400BadRequest, ProvenanceErrors.RuleKeyInvalid, "ruleKey is not a rule key.", http);
        }

        var result = await report.ReportAsync(ruleKey, ct);
        return result.Outcome switch
        {
            ReportOutcome.Ok => Results.Ok(result.Report),
            // Review K4: 413 describes the REQUEST's size; this is a valid request whose answer is too large, so 422 with the stable code and no counts.
            ReportOutcome.TooLarge => ProvenanceProblem(StatusCodes.Status422UnprocessableEntity, result.ErrorCode!, "More Tasks are readable than one report covers. Narrow it with ruleKey.", http),
            _ => ProvenanceProblem(StatusCodes.Status503ServiceUnavailable, result.ErrorCode!, "The report cannot be read now. Try again.", http),
        };
    }

    private static IResult ProvenanceProblem(int status, string errorCode, string detail, HttpContext http) =>
        Results.Problem(
            statusCode: status,
            detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode, ["traceId"] = http.TraceIdentifier });
}
