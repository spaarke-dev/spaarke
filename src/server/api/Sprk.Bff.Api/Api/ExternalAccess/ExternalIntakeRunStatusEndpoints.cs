// spaarke-intake-pipeline-r1 task 024 (spec FR-16, NFR-02) — the Front Door's run status of the caller's own service request.
//
// GET /api/v1/external/servicerequests/{id}/runs. Mounted UNDER the shared /api/v1/external group (ExternalAccessEndpoints), so it
// inherits the ExternalCollaboration policy (401 without a token), the CallerPrincipalAuthorizationFilter and the workforce ceiling
// filter; nothing about the group, its CIAM rules or the module registry changes here.
//
// Authorization (ADR-003, ADR-008): the route's ExternalIntakeRunStatusAuthorizationFilter runs before the handler and asks the
// EXISTING servicerequests requester scope of the message routes (ExternalMessageEndpoints.GetRecordRightsDecisionAsync, root
// "servicerequests"): the caller's contact must be the request's sprk_requestedby, through the "service-requests" module predicate,
// with the invoice rule for an invoice-linked request. App-only reads; no OBO on this plane (unified-access-control-r2 task 036 C).
// Another contact, no contact, an unknown id, a refusal that could not be decided and any read fault are all the same 404
// INTAKE_REQUEST_NOT_FOUND with no data. The handler is the internal route's (IntakeRunStatusEndpoints.ReadAsync): the same closed DTO,
// 503 INTAKE_STATUS_UNAVAILABLE for a read fault after authorization. Output document ids are only those the requester's own
// GET /servicerequests/{id}/documents would list (ExternalProjectDataEndpoints.ListedDocumentIdsAsync; uac-r2 ruling item 3). When that
// list is cut short (its row cap, or a narrowing, invoice-hiding or ancestor read failed part-way), EVERY run says
// outputsMayBeIncomplete: true (issue #3519), never a silent drop; the flag does not depend on which ids are missing, so it cannot tell the
// requester that an output exists which they may not see. A parent check that could not be made at all is the 503 above.
//
// Workforce ceiling (uac-r2 ruling (a)): ReadServiceRequestRuns, Read on sprk_servicerequest and on sprk_processingjob, this route only.
//
// Component Justification (CLAUDE.md §11): (1) Existing — the message routes' requester scope and the internal status route. (2) Extension
// — the scope is called, not copied, and the handler is shared; this file adds the route and its filter only. (3) Cost of doing nothing —
// a Front Door requester cannot see where their request is (FR-16).

using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>The Front Door run status of the caller's own service request (task 024). See the file header.</summary>
public static class ExternalIntakeRunStatusEndpoints
{
    /// <summary>
    /// Registers the run-status read on the shared external collaboration group. The group's policy, principal filter and ceiling
    /// filter are inherited; this adds the route and its requester filter only.
    /// </summary>
    public static RouteGroupBuilder MapExternalIntakeRunStatusEndpoints(this RouteGroupBuilder externalGroup)
    {
        externalGroup.MapGet("/servicerequests/{id:guid}/runs", GetRunsAsync)
            .WithName("GetExternalServiceRequestRuns")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadServiceRequestRuns)
            .AddEndpointFilter<ExternalIntakeRunStatusAuthorizationFilter>()
            .RequireRateLimiting("dataverse-query")
            .WithSummary("The intake runs of the caller's own service request, with their stages and statuses")
            .WithDescription(
                "The request's intake stage and every intake run (oldest first) with its status, current stage, the ten stages " +
                "(name, status, time) and its created and completed times. Output document ids only once a run is approved or returned, " +
                "and only those the requester's own document list of the request would show; when that list was cut short, every run " +
                "carries outputsMayBeIncomplete: true (omitted otherwise). " +
                "Only the request's requester (sprk_requestedby) may read it; anyone else, and an unknown id, gets 404 " +
                "INTAKE_REQUEST_NOT_FOUND. 503 INTAKE_STATUS_UNAVAILABLE when the status could not be read.")
            .Produces<IntakeRequestRunStatusDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return externalGroup;
    }

    private static Task<IResult> GetRunsAsync(
        Guid id,
        HttpContext httpContext,
        IntakeRunStatusService service,
        ExternalDataService data,
        ExternalModuleRegistry modules,
        IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<IntakeRunStatusService> logger,
        CancellationToken ct)
    {
        // The route's filter admitted this principal; without one, the one 404.
        if (httpContext.Items[CallerPrincipal.HttpContextItemsKey] is not CallerPrincipal principal)
        {
            return Task.FromResult(IntakeRunStatusEndpoints.NotFound(httpContext));
        }

        return IntakeRunStatusEndpoints.ReadAsync(id, httpContext, service, logger, ct,
            (requestId, _, token) => ListedOutputsAsync(requestId, principal, data, modules, privileges, hideInvoices, token));
    }

    /// <summary>
    /// uac-r2 ruling item 3: the output ids a requester may see are the ids their own <c>GET /servicerequests/{id}/documents</c> would list
    /// (<see cref="ExternalProjectDataEndpoints.ListedDocumentIdsAsync"/>: that route's workforce ceiling, parent check, query and invoice rule). A check that
    /// could not be made (the parent check) throws, so the route answers 503 rather than a partial list. Issue #3519: when that list was cut
    /// short (its row cap, or a narrowing, invoice-hiding or ancestor read failed part-way and dropped rows), the filter says so and every run
    /// is marked <c>outputsMayBeIncomplete</c> instead of silently showing fewer outputs; no run is singled out, so the flag cannot reveal
    /// an output the requester may not see.
    /// </summary>
    private static async Task<IntakeOutputFilterResult> ListedOutputsAsync(
        Guid requestId, CallerPrincipal principal, ExternalDataService data, ExternalModuleRegistry modules,
        IDataversePrivilegeChecker privileges, ExternalInvoiceHiding? hideInvoices, CancellationToken ct)
    {
        var listed = await ExternalProjectDataEndpoints.ListedDocumentIdsAsync(
                ExternalDataService.DocumentParentKind.ServiceRequest, requestId, principal, data, modules, privileges, hideInvoices, data.Logger, ct)
            .ConfigureAwait(false)
            ?? throw new ExternalDataService.DataverseUnavailableException("The request's documents could not be checked.");
        return new IntakeOutputFilterResult(listed.Ids, listed.Truncated);
    }

    /// <summary>
    /// Whether <paramref name="principal"/> is the requester of service request <paramref name="id"/>: Read from the servicerequests
    /// requester scope (<see cref="ExternalMessageEndpoints.GetRecordRightsDecisionAsync"/>). An undecided refusal and every fault are
    /// false (fail closed); only the caller's own cancellation propagates.
    /// </summary>
    internal static async Task<bool> IsRequesterAsync(
        Guid id,
        CallerPrincipal principal,
        ExternalModuleRegistry registry,
        Func<string, Guid, string[]?, CancellationToken, Task<IReadOnlyDictionary<string, object?>>> readRecord,
        ILogger logger,
        CancellationToken ct,
        NonSecureRootReader? readNonSecureRoots = null,
        LiveParentRootReader? readLiveParents = null,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        try
        {
            var (rights, _) = await ExternalMessageEndpoints.GetRecordRightsDecisionAsync(
                    ExternalMessageEndpoints.Roots["servicerequests"], id, principal, registry, readRecord, logger, ct,
                    readNonSecureRoots, readLiveParents, hideInvoices)
                .ConfigureAwait(false);
            return rights.HasFlag(Spaarke.Dataverse.AccessRights.Read);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Intake run status: the requester check of request {RequestId} faulted ({ExceptionType}); denying", id, ex.GetType().Name);
            return false;
        }
    }
}

/// <summary>
/// The external run-status route's authorization (ADR-003, ADR-008): the caller must be the request's requester
/// (<see cref="ExternalIntakeRunStatusEndpoints.IsRequesterAsync"/>), with the readers the message routes pass. Anything else is the
/// route's one 404; the handler is not reached. App-only reads only.
/// </summary>
public sealed class ExternalIntakeRunStatusAuthorizationFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        if (http.Items[CallerPrincipal.HttpContextItemsKey] is not CallerPrincipal principal
            || !http.Request.RouteValues.TryGetValue("id", out var raw)
            || !Guid.TryParse(raw?.ToString(), out var id)
            || services.GetService<ExternalModuleRegistry>() is not { } registry
            || services.GetService<RecordService>() is not { } records
            || services.GetService<ExternalDataService>() is not { } data)
        {
            return IntakeRunStatusEndpoints.NotFound(http);
        }

        var allowed = await ExternalIntakeRunStatusEndpoints.IsRequesterAsync(
                id, principal, registry, records.GetRecordAsync, data.Logger, http.RequestAborted,
                data.GetNonSecureRootsAsync, data.GetLiveParentRootsAsync, services.GetService<ExternalInvoiceHiding>())
            .ConfigureAwait(false);
        return allowed ? await next(context).ConfigureAwait(false) : IntakeRunStatusEndpoints.NotFound(http);
    }
}
