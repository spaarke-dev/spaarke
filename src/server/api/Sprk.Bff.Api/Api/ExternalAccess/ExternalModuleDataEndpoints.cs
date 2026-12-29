// spaarke-SPA-external-access-platform-r2 Task 015 (2026-08-06) — FR-22 BffDataverseClient widget-data seam.
//
// The per-module READ-DATA endpoint group that satisfies the client-side read-only BffDataverseClient
// (IDataverseClient) contract for the dual-plane external module-host platform (ADR-028 A3). It is
// mounted UNDER the shared /api/v1/external group, so it inherits — unchanged — the ExternalCollaboration
// dual-scheme policy AND the group-level CallerPrincipalAuthorizationFilter (the generalized resolver).
// Every handler therefore receives a plane-agnostic CallerPrincipal on HttpContext.Items and NEVER
// branches on plane / scheme / iss / tid.
//
// The routes carry the /api/dataverse/* suffix BffDataverseClient appends to its bffBaseUrl, so a widget
// consumes this group by pointing its BffDataverseClient at bffBaseUrl = {host}/api/v1/external — with
// NO fork of the client (R2 FR-22 / task 015 acceptance criterion #4).
//
// Tier-2 scoping (R2 NFR-08): the data-returning reads (fetch, record) are scoped by the requested
// module's registered Tier-2 predicate (ExternalModuleRegistry). A non-participant caller receives an
// empty result (fetch) or 403 (record) — being authenticated does NOT reveal all records. Schema/view
// reads (metadata, savedquery, savedqueries) return no record data and are app-only.
//
// View scope (unified-access-control-r2 task 157 · finding F1): the savedquery / savedqueries routes return ONLY the
// views an external module's grid is registered to use (ExternalModuleDescriptor.SavedQueryIds, the same module
// registry the column allow-lists live on), and 404 for every other view, the entity's internal MDA views included.
// An unregistered id, a registered id whose view belongs to another entity, an unknown id and an entity with no module
// all get the same 404. Owner decisions C6 / C9: a contact gets only what it is granted.
//
// No joins on the read seam (unified-access-control-r2 task 011 · spec FR-10 · finding A-17): the fetch
// guard admits a caller-submitted FetchXML only when it is a SINGLE-ENTITY read of the module's own
// entity with NO <link-entity> at any depth. Before FR-10 the guard tested only the SET OF ENTITY NAMES,
// which a SELF-join cannot perturb — so `<link-entity name='{module.RecordEntity}'>` passed, and because
// Tier-2 scoping filters PRIMARY rows only, its aliased columns carried OUT-OF-SCOPE rows of the same
// entity out to the client. Joins are now refused structurally, not scoped. See EvaluateFetchXmlGuard.
//
// Column scope (unified-access-control-r2 task 134 · defect C6): row scope alone was not enough. The
// caller authors the FetchXML / $select, and the reads execute app-only — which BYPASSES field-level
// security — so before task 134 a granted contact could project any column of an in-scope row, including
// the SPE pointers sprk_graphdriveid / sprk_graphitemid / sprk_filepath. Every module now declares a
// column allow-list (ExternalModuleDescriptor.ReadableColumns) and this file enforces it TWICE:
//   1. BEFORE execution — EvaluateFetchXmlGuard's third signal refuses all-attributes, any alias or
//      aggregate, and any non-allow-listed column in an attribute / condition / order position; the
//      /record handler refuses a $select naming one. Refused, never silently rewritten.
//   2. AFTER execution and after Tier-2 ScopeRows — StripToReadableColumns drops every key (and
//      @formattedValues entry) not on the list, as defence in depth against anything step 1 missed.
// The stripping lives HERE, not in FetchService / RecordService, because those are shared with the
// internal /api/dataverse surface.
//
// Broker-only (ADR-028 A1/A2/A3 · NFR-02): all reads execute APP-ONLY via the existing Dataverse read
// services — no OBO / no caller-token exchange, keyed on record id. No Graph pointer reaches the client
// BECAUSE of the column scope above: no module allow-list may contain a pointer column
// (ExternalModuleRegistry.PointerColumns, enforced at startup), so the guard refuses a request for one
// and the strip removes one Dataverse returns unasked. ADR-008: authorization via the inherited group
// filter (no global middleware). ADR-019: ProblemDetails on every failure.

using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FetchXml;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Sprk.Bff.Api.Services.Dataverse.Privileges;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>
/// Maps the per-module read-data endpoints consumed by the read-only <c>BffDataverseClient</c> over the
/// generalized module-host read seam (FR-22 · ADR-028 A3). See file header for the full contract.
/// </summary>
public static class ExternalModuleDataEndpoints
{
    /// <summary>Deny code when the requested entity has no registered external module (fail-closed).</summary>
    public const string DenyModuleNotRegistered = "sdap.external.module.not_registered";

    /// <summary>Deny code when a record-scoped read targets a record outside the module's Tier-2 set.</summary>
    public const string DenyRecordNotAccessible = "sdap.external.module.record_not_in_accessible_set";

    /// <summary>Error code when the caller-submitted FetchXML cannot be parsed (fail-closed).</summary>
    public const string ErrorFetchXmlMalformed = "DV_FETCHXML_MALFORMED";

    /// <summary>Error code when the FetchXML names an entity other than the module's own.</summary>
    public const string ErrorFetchXmlEntityMismatch = "DV_FETCHXML_ENTITY_MISMATCH";

    /// <summary>
    /// Error code when the FetchXML contains a <c>&lt;link-entity&gt;</c> join. Distinct from
    /// <see cref="ErrorFetchXmlEntityMismatch"/> because a SELF-join names no foreign entity yet is
    /// equally exfiltrating (finding A-17 / spec FR-10).
    /// </summary>
    public const string ErrorFetchXmlLinkEntityNotPermitted = "DV_FETCHXML_LINK_ENTITY_NOT_PERMITTED";

    /// <summary>
    /// Error code when the FetchXML reads, filters on or sorts by a column outside the module's
    /// <see cref="ExternalModuleDescriptor.ReadableColumns"/>, or uses <c>all-attributes</c>, an alias or an
    /// aggregate (task 134 / defect C6). Distinct from the entity and join codes: a different refusal reason.
    /// </summary>
    public const string ErrorFetchXmlColumnNotPermitted = "DV_FETCHXML_COLUMN_NOT_PERMITTED";

    /// <summary>
    /// Error code when a <c>/record</c> <c>$select</c> names a column outside the module's allow-list, or the
    /// module declares no allow-list (task 134). Same <c>*_COLUMN_NOT_PERMITTED</c> family as
    /// <see cref="ErrorFetchXmlColumnNotPermitted"/>.
    /// </summary>
    public const string ErrorRecordColumnNotPermitted = "DV_RECORD_COLUMN_NOT_PERMITTED";

    /// <summary>Error code when the guard reaches an unmodelled verdict — fail-closed, never admitted.</summary>
    public const string ErrorFetchXmlGuardIndeterminate = "DV_FETCHXML_GUARD_INDETERMINATE";

    /// <summary>
    /// The synthetic key FetchService adds to every projected row. Kept by the strip: ScopeRows needs it,
    /// and it carries the entity name the caller already asked for (no column data).
    /// </summary>
    internal const string LogicalNameKey = "@logicalName";

    /// <summary>The synthetic key under which FetchService nests each row's formatted (display) values.</summary>
    internal const string FormattedValuesKey = "@formattedValues";

    /// <summary>
    /// Registers the module read-data endpoints on the shared external collaboration group. The group's
    /// dual-scheme policy + CallerPrincipalAuthorizationFilter are inherited; this method adds routes only
    /// (no handler or filter changes elsewhere).
    /// </summary>
    public static RouteGroupBuilder MapExternalModuleDataEndpoints(this RouteGroupBuilder externalGroup)
    {
        // Full path prefix: /api/v1/external/api/dataverse — the /api/dataverse/* suffix is what
        // BffDataverseClient appends to its bffBaseUrl, so a widget with bffBaseUrl={host}/api/v1/external
        // consumes this group unchanged (no client fork).
        var data = externalGroup.MapGroup("/api/dataverse").WithTags("External Module Data");

        // POST /fetch — Tier-2-scoped FetchXML read (rows). App-only; result filtered to the module's
        // accessible record set. Non-participant → empty result.
        data.MapPost("/fetch", ExecuteScopedFetchAsync)
            .WithName("ExternalModuleFetch")
            .WorkforceCeilingInHandler("Read on the requested module's table, decided at the seam before the read (the table is in the body).")
            .ReadsRootTypesOfFetchedModule()
            .WithSummary("Execute a module read (FetchXML), Tier-2-scoped to the caller's accessible records")
            .Produces<FetchResponseDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // GET /record/{entity}/{id} — single-record read, Tier-2-gated (record ∈ accessible set) BEFORE
        // any Dataverse read. App-only.
        data.MapGet("/record/{entityLogicalName}/{id:guid}", GetScopedRecordAsync)
            .WithName("ExternalModuleRecord")
            .WorkforceCeilingInHandler("Read on the requested module's table, decided at the seam before the read.")
            .ReadsRootTypesOfRouteModule("entityLogicalName")
            .WithSummary("Read one module record by id, denied unless it is in the caller's Tier-2 set")
            .Produces<IReadOnlyDictionary<string, object?>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // GET /metadata/{entity} — projected entity metadata (schema; no record data). App-only passthrough.
        data.MapGet("/metadata/{entityLogicalName}", GetMetadataAsync)
            .WithName("ExternalModuleMetadata")
            .ExemptFromWorkforceCeiling("Schema only (column metadata); no record data. The rows are read through /fetch, which is checked.")
            .ReadsNoRootTypes()
            .WithSummary("Projected entity metadata for a module DataGrid (schema only)")
            .Produces<EntityMetadataDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // GET /savedquery/{id} — saved query payload (view definition; no record data). App-only. Only a view a module
        // grid is registered to use (task 157, F1); 404 otherwise.
        data.MapGet("/savedquery/{savedQueryId:guid}", GetSavedQueryAsync)
            .WithName("ExternalModuleSavedQuery")
            .ExemptFromWorkforceCeiling("A registered view definition; no record data. The rows are read through /fetch, which is checked.")
            .ReadsNoRootTypes()
            .WithSummary("Saved query payload for a module DataGrid (a registered view only)")
            .Produces<SavedQueryDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // GET /savedqueries/{entity} — the entity's views that its module grid is registered to use (task 157, F1).
        // App-only. 404 when the entity has no module or its module registers no view.
        data.MapGet("/savedqueries/{entityLogicalName}", GetSavedQueriesAsync)
            .WithName("ExternalModuleSavedQueries")
            .ExemptFromWorkforceCeiling("Registered view definitions; no record data. The rows are read through /fetch, which is checked.")
            .ReadsNoRootTypes()
            .WithSummary("Registered saved queries for a module entity (view definitions only)")
            .Produces<IReadOnlyList<SavedQuerySummaryDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return externalGroup;
    }

    // =========================================================================
    // Handlers
    // =========================================================================

    private static async Task<IResult> ExecuteScopedFetchAsync(
        [FromBody] FetchRequestDto request,
        HttpContext httpContext,
        ExternalModuleRegistry registry,
        FetchService fetchService,
        IFetchXmlEntityExtractor entityExtractor,
        ExternalDataService dataService,
        IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var principal = GetCallerPrincipal(httpContext);
        if (principal is null) return MissingContextResult();

        return await WithWorkforceCeilingAsync(
            request?.EntityName, principal, registry, privileges, logger, ct,
            bound => ExecuteScopedFetchCoreAsync(
                request, bound, registry, entityExtractor, fetchService.ExecuteAsync, dataService.GetNonSecureRootsAsync,
                dataService.NarrowDocumentsAsync, logger, ct, dataService.GetLiveParentRootsAsync, hideInvoices,
                dataService.ReadModuleDocumentAncestorLinksAsync,
                // D-57 (#3734): the documents of the caller's own service requests, resolved here, once, for this request only.
                PerRequestScope(registry, privileges, dataService.GetServiceRequestsRequestedByAsync, hideInvoices, logger)))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// D-57 (#3734): the production <see cref="PerRequestScopeResolver"/> of the module fetch. Only
    /// <see cref="ScopeDimensionSource.CallerServiceRequests"/> is known; any other source throws, which the pipeline answers
    /// as an empty, truncated dimension (fail closed).
    /// </summary>
    internal static PerRequestScopeResolver PerRequestScope(
        ExternalModuleRegistry registry,
        IDataversePrivilegeChecker privileges,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<ExternalDataService.RequestedServiceRequestsRead>> readRequestedBy,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger) =>
        (source, principal, ct) => source == ScopeDimensionSource.CallerServiceRequests
            ? ResolveCallerServiceRequestIdsAsync(principal, registry, privileges, readRequestedBy, hideInvoices, logger, ct)
            : throw new InvalidOperationException($"No per-request scope resolver for {source}.");

    /// <summary>
    /// D-57 (#3734, uac-r2 ruling 2026-12-05): the service requests whose documents <c>GET /servicerequests/{id}/documents</c>
    /// would list for <paramref name="principal"/>, as the gates of that route decide them before its query:
    /// <list type="number">
    ///   <item>its workforce ceiling (<see cref="WorkforceRoleCeilingGate.ReadServiceRequestDocuments"/>, the set its
    ///   <c>ReadCeiling(ServiceRequest)</c> declares), through <see cref="WorkforceRoleCeilingGate.AdmitsAsync"/> as
    ///   <c>ListedDocumentIdsAsync</c> asks it; below the ceiling the set is empty, not a fault; and its binding of a
    ///   systemuser's linked-contact term (<see cref="WorkforceRoleCeilingGate.PrincipalForRouteAsync"/>): where that binding
    ///   would drop anything, the set is empty and truncated (review F1, gate K);</item>
    ///   <item>its requester gate: the Service Requests module's OWN predicate (<c>sprk_requestedby</c> = the caller's contact;
    ///   CIAM partners only with the partner switch on; no contact, nothing), applied to the rows read here through
    ///   <see cref="ExternalModuleDescriptor.ScopeRows"/>, as the notification feed applies it;</item>
    ///   <item>its invoice gate: a request linked to an invoice the caller may not see admits none of its documents
    ///   (<see cref="ExternalDataService.HideInvoiceLinkedRowsAsync{T}"/> over the same <c>InvoiceLinksOf</c> the route's
    ///   <c>GetServiceRequestInvoiceLinksAsync</c> reads).</item>
    /// </list>
    /// The documents themselves then go through the module's own per-row steps (secure roots, related twins, live parents,
    /// narrowing, ancestor chain, invoice-linked hide), which are the route's. <c>Truncated</c> when the request read was cut
    /// short or failed (the production read answers a Dataverse fault empty and truncated) or an invoice decision faulted. A read
    /// that throws is answered by the pipeline (fail closed); a cancelled request is rethrown.
    /// </summary>
    internal static async Task<PerRequestScopeIds> ResolveCallerServiceRequestIdsAsync(
        CallerPrincipal principal,
        ExternalModuleRegistry registry,
        IDataversePrivilegeChecker privileges,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<ExternalDataService.RequestedServiceRequestsRead>> readRequestedBy,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        CancellationToken ct)
    {
        var none = new PerRequestScopeIds(new HashSet<Guid>(), Truncated: false);
        if (!await WorkforceRoleCeilingGate.AdmitsAsync(principal, privileges, WorkforceRoleCeilingGate.ReadServiceRequestDocuments, ct)
                .ConfigureAwait(false))
            return none;

        // D-57 review F1 (#3154 linked-contact parity): the route's filter binds ITS principal to ReadServiceRequestDocuments
        // (WorkforceCeilingEndpointFilter), which drops what only a systemuser's A9-linked WorkforceHome contact gives when the
        // role does not meet that set. This principal was bound to ReadModuleRecords(sprk_document) instead and may still hold
        // it, so a document on the request that is also filed on a secure root readable only through the linked contact would
        // be listed here and withheld by the route. When the route's binding would drop anything, this path admits NOTHING and
        // the list is marked truncated (gate K). The module may then list fewer of these rows than the route, never more.
        var routeBound = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(
                principal, privileges, WorkforceRoleCeilingGate.ReadServiceRequestDocuments, ct)
            .ConfigureAwait(false);
        if (!ReferenceEquals(routeBound, principal))
        {
            logger.LogInformation(
                "[EXT-MODULE] Documents fetch: the service-request path admits nothing for systemuser {SystemUserId} (its linked contact's term is not used on GET /servicerequests/{{id}}/documents).",
                principal.SystemUserId);
            // D-57 gate K (uac-r2): this drop can withhold request documents the route would list (one whose other roots the
            // route's binding still reads), so the list says "may be incomplete" rather than silently showing fewer rows. Below
            // the ceiling (above) stays untruncated: that is a plain "no right".
            return new PerRequestScopeIds(new HashSet<Guid>(), Truncated: true);
        }

        var serviceRequests = registry.FindByEntity(ServiceRequestEntity);
        if (serviceRequests is null)
            return none;

        var own = await AdmittedOwnServiceRequestsAsync(
                principal, serviceRequests, readRequestedBy, hideInvoices, logger, "module documents: caller service requests", ct)
            .ConfigureAwait(false);

        var ids = own.Visible.Select(r => r.Id).ToHashSet();
        logger.LogInformation(
            "[EXT-MODULE] Documents fetch: {Admitted} of {Read} own service request(s) admit their documents (read truncated={ReadTruncated}, invoice truncated={InvoiceTruncated}).",
            ids.Count, own.Read, own.ReadTruncated, own.InvoiceTruncated);
        // A request read that failed or was cut short (GetServiceRequestsRequestedByAsync answers a Dataverse fault empty and
        // truncated, it does not throw) and an invoice decision that faulted both mark the list truncated. An invoice fault hides
        // only the requests linked to an invoice, as GET /servicerequests/{id}/documents and the notification feed hide them.
        return new PerRequestScopeIds(ids, own.Truncated);
    }

    /// <summary>
    /// D-57 review F2: the caller's OWN service requests as the Service Requests module admits them, the one answer the module
    /// documents fetch (<see cref="ResolveCallerServiceRequestIdsAsync"/>) and the notification feed share. Each caller keeps its
    /// own gate before this (the feed its table ceiling, the documents path the route's ceiling and binding).
    /// <list type="number">
    ///   <item>the requester ids are the module's own dimensions over <paramref name="principal"/> (none: nothing is read);</item>
    ///   <item>the rows read are put through the module's OWN predicate (<see cref="ExternalModuleDescriptor.ScopeRows"/>), not
    ///   the query: <c>sprk_requestedby</c> = the caller's contact, CIAM partners only with the partner switch on;</item>
    ///   <item>a request linked to an invoice the caller may not see is dropped
    ///   (<see cref="ExternalDataService.HideInvoiceLinkedRowsAsync{T}"/>, an unreadable link hides).</item>
    /// </list>
    /// Logs carry counts only.
    /// </summary>
    internal static async Task<AdmittedOwnServiceRequests> AdmittedOwnServiceRequestsAsync(
        CallerPrincipal principal,
        ExternalModuleDescriptor serviceRequests,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<ExternalDataService.RequestedServiceRequestsRead>> readRequestedBy,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        string surface,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(serviceRequests);
        ArgumentNullException.ThrowIfNull(readRequestedBy);

        var requesterIds = serviceRequests.EffectiveDimensions
            .SelectMany(d => d.AccessibleIds(principal))
            .Where(id => id != Guid.Empty)
            .ToHashSet();
        if (requesterIds.Count == 0)
            return AdmittedOwnServiceRequests.None; // the module grants this caller nothing: no read

        var own = await readRequestedBy(requesterIds, ct).ConfigureAwait(false);

        // The module's own predicate decides, not the query (as on the service-requests grid and the thread read).
        var rows = own.Requests.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>(
            StringComparer.OrdinalIgnoreCase)
        {
            [LogicalNameKey] = ServiceRequestEntity,
            ["sprk_requestedby"] = r.RequestedBy,
            ["sprk_servicerequestid"] = r.Id,
        }).ToList();
        var admitted = serviceRequests.ScopeRows(principal, rows)
            .Select(r => ExternalModuleDescriptor.TryGetAttributeId(r, "sprk_servicerequestid", out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToHashSet();

        // ebilling-r1 task 130-0b F3b fix round 1 (F2): a request follows the child rule. One linked to an invoice the caller may
        // not see is dropped; a decision that could not be made drops every linked request and says truncated.
        var (visible, invoiceTruncated) = await ExternalDataService.HideInvoiceLinkedRowsAsync(
                principal, own.Requests.Where(r => admitted.Contains(r.Id)).ToList(),
                r => r.InvoiceLinks ?? new[] { ExternalDocumentNarrowing.UnreadableLink },
                hideInvoices, logger, surface, ct)
            .ConfigureAwait(false);

        return new AdmittedOwnServiceRequests(visible, own.Requests.Count, own.Truncated, invoiceTruncated);
    }

    /// <summary>D-57 review F2: <see cref="AdmittedOwnServiceRequestsAsync"/>'s answer. <c>Read</c>: the rows the request read
    /// returned; <c>ReadTruncated</c>: that read failed or was cut short; <c>InvoiceTruncated</c>: an invoice decision faulted.</summary>
    internal sealed record AdmittedOwnServiceRequests(
        IReadOnlyList<ExternalDataService.RequestedServiceRequest> Visible, int Read, bool ReadTruncated, bool InvoiceTruncated)
    {
        /// <summary>Nothing read (the module grants the caller no requester id).</summary>
        public static AdmittedOwnServiceRequests None { get; } =
            new(Array.Empty<ExternalDataService.RequestedServiceRequest>(), 0, ReadTruncated: false, InvoiceTruncated: false);

        /// <summary>The answer may be missing requests the caller is entitled to.</summary>
        public bool Truncated => ReadTruncated || InvoiceTruncated;
    }

    /// <summary>The columns of <paramref name="module"/> a caller's FetchXML may read but not filter or sort on: the invoice review
    /// detail (082c-2 R4-1) and, D-57, the per-request dimensions' columns. <c>null</c> when there are none.</summary>
    private static IReadOnlySet<string>? UnfilterableColumns(ExternalModuleDescriptor module)
    {
        var columns = (ExternalInvoiceReviewDetail.UnfilterableColumns(module.RecordEntity) ?? Enumerable.Empty<string>())
            .Concat(module.PerRequestAttributes)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return columns.Count == 0 ? null : columns;
    }

    /// <summary>The Service Requests module's table (D-57).</summary>
    private const string ServiceRequestEntity = "sprk_servicerequest";

    /// <summary>
    /// D-57 (#3734): resolves the module's per-request dimensions ONCE for this fetch (lazily: a module without one reads
    /// nothing). No resolver (a pipeline driven without the request path) resolves them empty. A resolver that throws is a
    /// fault: that dimension is empty, the response says truncated, and the other dimensions are unaffected. Logs carry the
    /// module, the attribute and counts only.
    /// </summary>
    private static async Task<(IReadOnlyDictionary<string, IReadOnlySet<Guid>> Ids, bool Truncated)> ResolvePerRequestDimensionsAsync(
        ExternalModuleDescriptor module, CallerPrincipal principal, PerRequestScopeResolver? resolve, ILogger logger, CancellationToken ct)
    {
        var ids = new Dictionary<string, IReadOnlySet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var truncated = false;
        foreach (var dimension in module.EffectiveDimensions.Where(d => d.Source != ScopeDimensionSource.Principal))
        {
            if (resolve is null)
            {
                ids[dimension.Attribute] = new HashSet<Guid>();
                continue;
            }

            try
            {
                var resolved = await resolve(dimension.Source, principal, ct).ConfigureAwait(false);
                ids[dimension.Attribute] = resolved.Ids ?? new HashSet<Guid>();
                truncated |= resolved.Truncated || resolved.Ids is null;
            }
            catch (RootTypeNotComposedException)
            {
                throw; // #4817 rule 3: fails the request, never an empty, hidden or truncated answer
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "[EXT-MODULE] Fetch module={Module}: the {Attribute} scope could not be resolved; it admits no row and the response is flagged truncated (fail closed).",
                    module.Name, dimension.Attribute);
                ids[dimension.Attribute] = new HashSet<Guid>();
                truncated = true;
            }
        }

        return (ids, truncated);
    }

    /// <summary>
    /// D-57 (#3734): a per-request dimension's link is returned only when it names one of the ids resolved for the caller (an
    /// admitted service request of their own). Any other value (another contact's request, an unreadable one) is removed with
    /// its display value, whether or not the caller's FetchXML named the column. Rows are otherwise unchanged.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyDictionary<string, object?>> RedactPerRequestLinks(
        ExternalModuleDescriptor module,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyDictionary<string, IReadOnlySet<Guid>> perRequestIds)
    {
        var attributes = module.PerRequestAttributes;
        if (attributes.Count == 0)
            return rows;

        return rows.Select(row =>
        {
            var hidden = attributes
                .Where(a => row.ContainsKey(a)
                            && !(ExternalModuleDescriptor.TryGetAttributeId(row, a, out var id)
                                 && perRequestIds.TryGetValue(a, out var ids) && ids.Contains(id)))
                .ToList();
            if (hidden.Count == 0)
                return row;

            var copy = row.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var attribute in hidden)
                copy.Remove(attribute);
            if (copy.TryGetValue(FormattedValuesKey, out var raw) && raw is IEnumerable<KeyValuePair<string, string>> formatted)
            {
                var kept = formatted.Where(f => !hidden.Contains(f.Key, StringComparer.OrdinalIgnoreCase))
                    .ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase);
                if (kept.Count > 0)
                    copy[FormattedValuesKey] = kept;
                else
                    copy.Remove(FormattedValuesKey);
            }

            return (IReadOnlyDictionary<string, object?>)copy;
        }).ToList();
    }

    /// <summary>
    /// D-57 gate F4 (uac-r2): the columns a row admitted ONLY through a per-request dimension may carry, per module table: the
    /// columns <c>GET /servicerequests/{id}/documents</c> (<see cref="Dtos.ExternalDocumentDto"/>) shows that caller. <c>Values</c>
    /// are returned as read, with their display value (the document's id, name, type label and created date). <c>IdsOnly</c> are
    /// lookups the route returns as an id and never as a name (the creator stamps, <c>_sprk_createdby*_value</c>). The
    /// per-request attribute itself is kept as <see cref="RedactPerRequestLinks"/> left it (the caller's own request). Anything
    /// else is removed (fail closed): the project, matter and work-assignment links (no principal dimension admits such a row,
    /// so none of them names a record the caller holds; the route has no matter or work-assignment link and no root name),
    /// <c>sprk_filetype</c> and <c>modifiedon</c> (not on the route), and any column added to the readable set later. A table
    /// with no entry keeps only its per-request attributes.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (IReadOnlySet<string> Values, IReadOnlySet<string> IdsOnly)> RequestOnlyRowColumns =
        new Dictionary<string, (IReadOnlySet<string>, IReadOnlySet<string>)>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_document"] = (
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_documentid", "sprk_documentname", "sprk_documenttype", "createdon" },
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_createdbyperson", "sprk_createdbycontact" }),
        };

    /// <summary>
    /// D-57 gate F4 (uac-r2): a row the module admits ONLY through a per-request dimension (no principal dimension of
    /// <paramref name="module"/> admits its <paramref name="scoped"/> row, read before the strip) returns no column value the
    /// route behind that dimension would not show the caller (<see cref="RequestOnlyRowColumns"/>): no link to an internal record
    /// the caller does not hold, no root name, no creator name. A row also admitted through a project, matter or work assignment
    /// is returned unchanged. <paramref name="projected"/> is the stripped and link-redacted copy of <paramref name="scoped"/>
    /// (same order and count). Runs after <see cref="RedactPerRequestLinks"/>.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyDictionary<string, object?>> RedactRequestOnlyRows(
        ExternalModuleDescriptor module,
        CallerPrincipal principal,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> scoped,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> projected)
    {
        var perRequest = module.PerRequestAttributes;
        if (perRequest.Count == 0)
            return projected;

        var principalSets = module.EffectiveDimensions
            .Where(d => d.Source == ScopeDimensionSource.Principal)
            .Select(d => (d.Attribute, Ids: d.AccessibleIds(principal)))
            .ToList();
        var (values, idsOnly) = RequestOnlyRowColumns.TryGetValue(module.RecordEntity, out var columns)
            ? columns
            : ((IReadOnlySet<string>)new HashSet<string>(), (IReadOnlySet<string>)new HashSet<string>());
        var keepWithDisplay = new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
        keepWithDisplay.UnionWith(perRequest);

        return projected.Select((row, i) =>
        {
            var admittedByPrincipal = principalSets.Any(set => set.Ids.Count > 0
                && ExternalModuleDescriptor.TryGetAttributeId(scoped[i], set.Attribute, out var id) && set.Ids.Contains(id));
            if (admittedByPrincipal)
                return row;

            var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in row)
            {
                if (string.Equals(key, LogicalNameKey, StringComparison.Ordinal) || keepWithDisplay.Contains(key))
                    copy[key] = value;
                else if (idsOnly.Contains(key) && TryIdOnly(value, out var id))
                    copy[key] = id;
            }

            if (row.TryGetValue(FormattedValuesKey, out var raw) && raw is IEnumerable<KeyValuePair<string, string>> formatted)
            {
                var kept = formatted.Where(f => keepWithDisplay.Contains(f.Key))
                    .ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase);
                if (kept.Count > 0)
                    copy[FormattedValuesKey] = kept;
            }

            return (IReadOnlyDictionary<string, object?>)copy;
        }).ToList();

        // A lookup as its id only: an entity reference loses its name, a { id, logicalName, name } map becomes its id, a GUID (or
        // GUID string) is kept. Any other shape is not returned (fail closed).
        static bool TryIdOnly(object? raw, out object? id)
        {
            id = raw switch
            {
                null => null,
                Microsoft.Xrm.Sdk.EntityReference er => new Microsoft.Xrm.Sdk.EntityReference(er.LogicalName, er.Id),
                Guid g => g,
                string text when Guid.TryParse(text, out var parsed) => parsed,
                IReadOnlyDictionary<string, object?> map => RootLinkIdOf(map),
                _ => null,
            };
            return id is not null || raw is null;
        }
    }

    /// <summary>What a row with no ancestors decides on (F3b).</summary>
    private static readonly InvoiceLinks.RowInvoiceLinks NoAncestors = new(Array.Empty<Guid>(), false);

    /// <summary>What a row whose parent chain cannot be decided decides on (F3b): the unreadable link, so the row is hidden.</summary>
    private static readonly InvoiceLinks.RowInvoiceLinks NoAncestorsUndecidable =
        new(new[] { ExternalDocumentNarrowing.UnreadableLink }, true);

    private static async Task<(List<InvoiceLinks.RowInvoiceLinks> Chains, bool Failed)> ReadChainsAsync(
        ModuleDocumentChainReader read, string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string idAttribute,
        CancellationToken ct)
    {
        var (chains, failed) = await read(table, rows, idAttribute, ct).ConfigureAwait(false);
        // A reader that answers the wrong number of rows decides nothing: every row is undecidable (fail closed).
        return chains.Count == rows.Count
            ? (chains.ToList(), failed)
            : (rows.Select(_ => NoAncestorsUndecidable).ToList(), true);
    }

    /// <summary>
    /// The workforce ceiling (unified-access-control-r2 task 186) at the module-data seam: a workforce-contact caller
    /// reading ANY module (review round 1 F1: service requests, projects, matters, work assignments, documents, invoices
    /// and the grid configuration the grids read) also needs Read on that module's table
    /// (<see cref="ExternalModuleDescriptor.RecordEntity"/>) in the Workforce role. Decided before the pipeline reads
    /// anything; the Tier-2 scope still applies after it (both must pass). An entity with no module is not checked here:
    /// the pipeline refuses it before any read.
    /// <para>#3154 part 5a: a licensed user's A9-linked WorkforceHome contact term is bound to the SAME requirement before the
    /// pipeline reads anything (<see cref="WorkforceRoleCeilingGate.PrincipalForRouteAsync"/>), as that contact signing in itself
    /// is refused by it. The route filter binds that term per ROOT table only, so without this a matter held only through the
    /// linked contact would still return its document or invoice rows where the role reads <c>sprk_matter</c> but not the
    /// module's table. Unmet, every linked-only right goes (Read included); the user's own rights are untouched. A caller
    /// without a linked term (a plain systemuser, a contact, a partner) is handed to <paramref name="pipeline"/> unchanged.</para>
    /// </summary>
    /// <param name="pipeline">The module pipeline, run on the principal it may decide on.</param>
    internal static async Task<IResult> WithWorkforceCeilingAsync(
        string? entityLogicalName,
        CallerPrincipal principal,
        ExternalModuleRegistry registry,
        IDataversePrivilegeChecker privileges,
        ILogger logger,
        CancellationToken ct,
        Func<CallerPrincipal, Task<IResult>> pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);

        var module = string.IsNullOrWhiteSpace(entityLogicalName) ? null : registry.FindByEntity(entityLogicalName);
        if (module is null)
            return await pipeline(principal).ConfigureAwait(false);

        var required = WorkforceRoleCeilingGate.ReadModuleRecords(module.RecordEntity);
        if (await WorkforceRoleCeilingGate.DenyAsync(principal, privileges, required, logger, ct).ConfigureAwait(false) is { } denied)
            return denied;

        var bound = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(principal, privileges, required, ct).ConfigureAwait(false);
        return await pipeline(bound).ConfigureAwait(false);
    }

    /// <summary>
    /// The module fetch pipeline: module lookup → FetchXML guard (entity, join, COLUMN) → Tier-2 scope
    /// injection → app-only execution → <c>ScopeRows</c> → (task 188) document narrowing → column strip. Separated from
    /// the route handler only so the pipeline can be driven with a test double for <paramref name="executeFetch"/> (the
    /// shared <see cref="FetchService"/> needs a live ServiceClient). The handler passes
    /// <c>FetchService.ExecuteAsync</c> unchanged; there is no other caller.
    /// </summary>
    /// <param name="narrowDocuments">Task 188: the document narrowing a documents module's rows go through
    /// (<see cref="ExternalDataService.NarrowDocumentsAsync"/>). Required, so a caller cannot leave it out.</param>
    /// <param name="hideInvoices">ebilling-r1 task 098: the invoice (a′) predicate an invoice-family module's rows go through.
    /// None given hides every such row and says truncated (fail closed).</param>
    internal static async Task<IResult> ExecuteScopedFetchCoreAsync(
        FetchRequestDto? request,
        CallerPrincipal principal,
        ExternalModuleRegistry registry,
        IFetchXmlEntityExtractor entityExtractor,
        Func<FetchRequestDto, CancellationToken, Task<FetchResponseDto>> executeFetch,
        NonSecureRootReader readNonSecureRoots,
        DocumentNarrower narrowDocuments,
        ILogger logger,
        CancellationToken ct,
        LiveParentRootReader? readLiveParents = null,
        ExternalInvoiceHiding? hideInvoices = null,
        ModuleDocumentChainReader? readDocumentChains = null,
        PerRequestScopeResolver? resolvePerRequestScope = null)
    {
        ArgumentNullException.ThrowIfNull(readNonSecureRoots);
        ArgumentNullException.ThrowIfNull(narrowDocuments);
        if (request is null || string.IsNullOrWhiteSpace(request.EntityName) ||
            string.IsNullOrWhiteSpace(request.FetchXml))
        {
            return ProblemDetailsHelper.ValidationError("EntityName and FetchXml are required.");
        }

        var module = registry.FindByEntity(request.EntityName);
        if (module is null)
        {
            // No module owns this entity → the caller may not read it via this seam. Fail-closed.
            logger.LogWarning(
                "[EXT-MODULE] Fetch denied — no external module registered for entity {Entity}.",
                request.EntityName);
            return ProblemDetailsHelper.Forbidden(DenyModuleNotRegistered);
        }

        // SECURITY (broker over-read defense) — see EvaluateFetchXmlGuard for the full contract. The
        // app-only ServiceClient runs with full app privilege, so a caller-supplied FetchXML is admitted
        // ONLY when it is a single-entity read of the module's own entity with NO join of any kind that
        // reads, filters on and sorts by ONLY the module's allow-listed columns (task 134). It runs BEFORE
        // scoping, so every caller — including one with an empty accessible set — gets the same refusal.
        // 082c-2 fix round 4 (R4-1): an invoice module's review detail is readable but returned only while In Review, so a filter or sort on it
        // would be a value oracle for the rows it is nulled on. Only the invoice module passes a set; every other module passes none.
        // D-57 (#3734): a per-request dimension's column is readable (returned only for the caller's own ids) but never a filter or
        // sort, so a caller cannot use it to probe which of its rows hang under a request it does not own.
        var guard = EvaluateFetchXmlGuard(
            request.FetchXml, module.RecordEntity, module.ReadableColumns, entityExtractor,
            UnfilterableColumns(module));
        if (!guard.IsAllowed)
        {
            return RejectFetchXml(guard, module, logger);
        }

        // Compute the caller's Tier-2 accessible sets for this module's scope dimensions ONCE (a pure
        // read of the already-resolved principal — task 028 polymorphic OR scoping). A child module has
        // one dimension per typed parent lookup (project/matter/work-assignment); a root/config module
        // has one. Keep only the non-empty dimensions. If EVERY dimension is empty the caller can see
        // nothing in this module: return 0 rows WITHOUT querying Dataverse (matches ScopeRows' fail-closed
        // contract, and avoids emitting an invalid empty `IN ()` condition).
        // D-57 (#3734): a per-request dimension (the documents of the caller's own service requests) is resolved here, once
        // for this request, and the SAME ids feed the injected filter and ScopeRows below. A fault empties only that dimension.
        var (perRequestIds, perRequestTruncated) = await ResolvePerRequestDimensionsAsync(
            module, principal, resolvePerRequestScope, logger, ct).ConfigureAwait(false);
        var scopeDimensions = module.AccessibleSets(principal, perRequestIds)
            .Select(d => new Tier2ScopeFilterInjector.ScopeFilterDimension(d.Attribute, d.Ids))
            .Where(d => d.AccessibleIds.Count > 0)
            .ToList();

        // NFR-03 (task 036): rows scoped through an accessible set known to be incomplete may be missing records the caller
        // can read, so the response says so. #4817 rule 9: the sets asked are the root types this module reads (its statement,
        // else all three), the ones composed for this request; a set the module does not read says nothing about its rows. The
        // per-request dimensions carry their own flag, and so do the narrowing and invoice steps below.
        var truncatedRootTypes = module.RootTypesRead.Where(principal.IsRootSetTruncated).Order().ToList();
        var scopeTruncated = truncatedRootTypes.Count > 0 || perRequestTruncated;
        if (scopeTruncated)
        {
            // D-57 review F2: the per-request dimensions' flag is logged on its own, so a request-path-only truncation does not read
            // as a truncated root set with no root types.
            logger.LogWarning(
                "[EXT-MODULE] Fetch module={Module} entity={Entity}: the caller's accessible set is truncated (root types: [{RootTypes}]; " +
                "per-request dimensions truncated={PerRequestTruncated}); the response is flagged truncated (NFR-03).",
                module.Name, module.RecordEntity, string.Join(",", truncatedRootTypes.Select(ExternalGrantRoot.LogicalNameFor)), perRequestTruncated);
        }

        if (scopeDimensions.Count == 0)
        {
            logger.LogInformation(
                "[EXT-MODULE] Fetch module={Module} entity={Entity}: caller has empty accessible set (all dimensions) — 0 rows (no query).",
                module.Name, module.RecordEntity);
            return Results.Ok(new FetchResponseDto(
                Array.Empty<IReadOnlyDictionary<string, object?>>(), MoreRecords: false, PagingCookie: null)
            {
                Truncated = scopeTruncated,
            });
        }

        try
        {
            // Push the Tier-2 record scope INTO the FetchXML as a server-side <filter type='or'> across
            // the non-empty scope dimensions BEFORE execution, so Dataverse returns ONLY rows that roll
            // up to an accessible root. This replaces the prior "fetch one unfiltered page, then drop
            // non-matching rows in memory" approach, which silently returned 0 rows whenever the
            // accessible records fell outside the first page of a large/sparse table (e.g. sprk_document:
            // 49 project-linked of 828 total → page 1 was almost all null-project rows). See
            // notes/grid-widget-empty-diagnosis.md. ScopeRows below is retained as defense-in-depth.
            var scopedFetchXml = Tier2ScopeFilterInjector.Inject(request.FetchXml, scopeDimensions);

            // Fix round for r3 task 039 (K3, F1): a module whose multi-root rule reads root links the caller's FetchXML may
            // not name (the related twins, and any scope dimension the grid left out) has the server project ALL of them,
            // AFTER the column guard. Dataverse omits a null attribute, so a link the query did not read looks "not filed"
            // and ScopeRows would let a row filed to a hidden root through: the projection must cover every attribute the
            // rule reads (RootRuleAttributes). The ones the caller did not ask for are removed from the response below.
            // Task 188: a documents module also projects what the document narrowing reads (NarrowingAttributes), for the
            // same reason, and strips them the same way.
            IReadOnlyList<string> serverProjected = Array.Empty<string>();
            var ruleAttributes = (module.RequireReadOnSecureRoots ? module.RootRuleAttributes : Enumerable.Empty<string>())
                .Concat(module.NarrowingAttributes)
                .Concat(module.FileStateAttributes) // R3 ISS-011: read to derive hasFile, never returned (not readable columns)
                .Concat(InvoiceFamilyKeyAttributes(module)) // task 098: the row id the (a′) predicate is keyed on
                .Concat(ExternalInvoiceVisibility.IsInvoiceLinkedChildTable(module.RecordEntity) // task 130-0 fix round 1: the invoices a child row belongs to
                    ? InvoiceLinks.LinkColumnsOf(module.RecordEntity)
                    : Array.Empty<string>())
                .Concat(InvoiceAncestorAttributes(module)) // F3b fix round 1 (K1): the rows it is filed under, whatever the narrowing projects
                .Concat(ExternalInvoiceReviewDetail.RequiredAttributes(module.RecordEntity)) // 082c-2 fix round 3 (U1): the status the review detail is judged on
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ruleAttributes.Count > 0)
                scopedFetchXml = Tier2ScopeFilterInjector.EnsureProjected(
                    scopedFetchXml, ruleAttributes, out serverProjected);
            var scopedRequest = request with { FetchXml = scopedFetchXml };

            // App-only execution (broker-only, no OBO), then Tier-2 scope the rows to the caller's set
            // (defense-in-depth — the server-side filter above is the primary control). The column strip
            // runs AFTER ScopeRows, which needs the scope attributes (and @logicalName) still present.
            var result = await executeFetch(scopedRequest, ct).ConfigureAwait(false);
            // Owner decision 2026-10-12 (option B): ScopeRows is synchronous, so the secure flags of the linked roots the
            // caller cannot read are read here first, once for the whole page (ExternalMultiRootRule.ReadFlagsAsync).
            // Task 187 (owner round 99, D-123): the live roots of each row's other parents (a document's related event,
            // communication, to-do, invoice ...) are resolved in one bounded batch first, and join the rule.
            var liveParents = module.RequireReadOnSecureRoots
                ? await ExternalMultiRootRule.ReadLiveParentsAsync(
                    readLiveParents, result.Entities.Select(module.LiveParents), logger, ct).ConfigureAwait(false)
                : LiveParentRoots.Empty;
            var secureRootFlags = module.RequireReadOnSecureRoots
                ? await ExternalMultiRootRule.ReadFlagsAsync(
                    readNonSecureRoots, principal,
                    result.Entities.Select(row => (IEnumerable<(ExternalGrantRootType, string?)>)module.RuleInput(row, liveParents)),
                    logger, ct).ConfigureAwait(false)
                : SecureRootFlags.None;
            var scoped = module.ScopeRows(principal, result.Entities, secureRootFlags, liveParents, perRequestIds);
            // Task 188 (D7, #2126): THE document narrowing, after the root rule (own or ancestor Restricted, or an
            // internal-only / non-Open communication on the bounded parent walk). A failed read hides every row and the
            // response says truncated; so does a row hidden past the walk's bound (#2669, NFR-03).
            var narrowingTruncated = false;
            if (module.NarrowsDocuments && scoped.Count > 0)
            {
                var candidates = scoped.Select(ExternalDocumentNarrowing.FromFetch).ToList();
                var narrowing = await narrowDocuments(principal, candidates, ct).ConfigureAwait(false);
                var narrowed = scoped.Where((_, i) => narrowing.IsVisible(candidates[i])).ToList();
                if (narrowed.Count != scoped.Count)
                {
                    logger.LogInformation(
                        "[EXT-MODULE] Fetch module={Module}: {Hidden} of {Total} document(s) hidden by the document narrowing ({Reasons}).",
                        module.Name, scoped.Count - narrowed.Count, scoped.Count,
                        narrowing.HiddenSummary(candidates));
                    var pastBound = ExternalDocumentNarrowing.ReportHiddenPastBound(narrowing, candidates, principal, logger);
                    narrowingTruncated = narrowing.Faulted || pastBound;
                }

                scoped = narrowed;
            }

            // ebilling-r1 task 098 (model 9.1, (a′)): an invoice whose Submit Invoice source is isolated is hidden from a caller
            // who is not an internal systemuser. Applied after the root rule and before the strip; a fault hides every row and
            // the response says truncated.
            var invoiceTruncated = false;
            if (ExternalInvoiceVisibility.IsInvoiceFamilyTable(module.RecordEntity) && scoped.Count > 0)
            {
                (scoped, invoiceTruncated) = await HideInvoiceRowsAsync(module, scoped, principal, hideInvoices, logger, ct)
                    .ConfigureAwait(false);
            }

            // ebilling-r1 task 130-0 fix round 1: a CHILD row (a document ...) that belongs to an invoice the caller may not see is hidden,
            // even when it is also filed under a record the caller can read (one seam call for the page; a fault hides every
            // invoice-linked row and the response says truncated). Which columns are invoice links comes from InvoiceLinks.
            var invoiceLinkedTruncated = false;
            if (ExternalInvoiceVisibility.IsInvoiceLinkedChildTable(module.RecordEntity) && scoped.Count > 0)
            {
                // F3b: a child document is decided by EVERY invoice link up its parent document chain too (one batched read per hop,
                // InvoiceLinks.MaxWalkHops). A chain that cannot be decided carries the unreadable link, so the row is hidden; a chain read
                // that fails does the same and the response says truncated. No reader wired: a row that has a parent is undecidable.
                // F3b fix round 1: every parent edge of the table (a document's parent document and its related communication, event,
                // to-do, agreement and service request), each projected by the rule attributes above (FetchXML omits a null attribute).
                var chains = Enumerable.Repeat(NoAncestors, scoped.Count).ToList();
                var chainReadFailed = false;
                if (InvoiceLinks.Descendants.TryGetValue(module.RecordEntity, out var chained))
                {
                    if (readDocumentChains is not null)
                    {
                        (chains, chainReadFailed) = await ReadChainsAsync(
                            readDocumentChains, module.RecordEntity, scoped, InvoiceLinks.Tables[module.RecordEntity].IdColumn, ct)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        chains = scoped.Select(row => chained.Parents.Any(edge => row.TryGetValue(edge.Column, out var raw) && raw is not null)
                            ? NoAncestorsUndecidable
                            : NoAncestors).ToList();
                        chainReadFailed = chains.Any(chain => chain.ChainUndecidable);
                    }
                }

                var (kept, hiddenForFault) = await ExternalDataService.HideInvoiceLinkedRowsAsync(
                        principal, Enumerable.Range(0, scoped.Count).ToList(),
                        index => ExternalDataService.InvoiceLinksOf(module.RecordEntity, scoped[index])
                            .Concat(chains[index].Invoices).Distinct().ToList(),
                        hideInvoices, logger, $"module {module.Name}", ct)
                    .ConfigureAwait(false);
                invoiceLinkedTruncated = hiddenForFault || (chainReadFailed && kept.Count < scoped.Count);
                scoped = kept.Select(index => scoped[index]).ToList();
            }

            // 082c-2 fix round 3 (uac-r2 U1): the invoice's review detail is returned only while the row's statuscode is In Review (the status was
            // projected server-side above, and is removed below unless the caller asked for it). Before the strip, which drops the status.
            if (ExternalInvoiceReviewDetail.Applies(module.RecordEntity))
            {
                scoped = scoped.Select(ExternalInvoiceReviewDetail.Project).ToList();
            }

            // The response carries the readable columns the CALLER requested: a root column the server projected only for
            // the rule (serverProjected) is not one of them, even when it is on the module's readable list. The documents
            // module also carries the derived key `hasFile` (R3 ISS-011), added below after the strip; the record route
            // (GetScopedRecordCoreAsync) does not add it, and the SPA reads a missing value as "has a file".
            // D-57 (#3734): a per-request dimension's column is returned even when only the server projected it (grid 3af4102c does
            // not name it), so the SPA can open a request-admitted row through the request's own routes; RedactPerRequestLinks then
            // keeps it only where it names one of the caller's admitted requests.
            var returnable = new HashSet<string>(module.ReadableColumns, StringComparer.OrdinalIgnoreCase);
            returnable.ExceptWith(serverProjected.Except(module.PerRequestAttributes, StringComparer.OrdinalIgnoreCase));
            // D-57 gate F4: a row admitted only through the request dimension then carries no column the request's own documents
            // route would not show the caller (no unheld root link, no root or creator name).
            var projected = RedactRequestOnlyRows(
                module, principal, scoped,
                RedactPerRequestLinks(module, StripRowsToReadableColumns(scoped, module, returnable, logger), perRequestIds));

            // R3 ISS-011 (#1886): a documents module row says whether it has a file. Derived from the pointers read above and
            // already stripped from `projected`; only the boolean is added (the strip keeps the rows' order and count).
            if (module.NarrowsDocuments)
            {
                projected = projected
                    .Select((row, i) =>
                    {
                        var withFlag = row.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                        withFlag[ExternalModuleDescriptor.HasFileKey] = ExternalModuleDescriptor.HasFileOf(scoped[i]);
                        return (IReadOnlyDictionary<string, object?>)withFlag;
                    })
                    .ToList();
            }

            // ebilling-r1 task 130-0 fix round 1 (uac-r2 ruling on roots): a ROOT row is decided by its grant and never hidden by an
            // invoice link; the link it returns is blanked when that invoice is not visible to the caller (or the decision faults).
            projected = await RedactRootInvoiceLinksAsync(module.RecordEntity, projected, principal, hideInvoices, logger, ct)
                .ConfigureAwait(false);

            logger.LogInformation(
                "[EXT-MODULE] Fetch module={Module} entity={Entity}: {Returned}/{Total} rows after Tier-2 scope (server-side filtered).",
                module.Name, module.RecordEntity, projected.Count, result.Entities.Count);

            // Paging metadata intentionally NOT propagated: R1 BffDataverseClient sends pagingCookie
            // undefined and does not page this surface. With server-side scoping the returned page now
            // holds only accessible rows; per-module config `behavior.pageSize` is sized to cover a
            // realistic per-caller accessible set in one page. Documented in
            // notes/grid-widget-empty-diagnosis.md.
            return Results.Ok(new FetchResponseDto(projected, MoreRecords: false, PagingCookie: null)
            {
                Truncated = scopeTruncated || narrowingTruncated || invoiceTruncated || invoiceLinkedTruncated,
            });
        }
        catch (FetchXmlParseException)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                detail: "FetchXML payload could not be parsed.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_FETCHXML_MALFORMED" });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (RootTypeNotComposedException)
        {
            throw; // #4817 rule 3: fails the request, never an empty, hidden or truncated answer
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[EXT-MODULE] Fetch failed for module {Module}.", module.Name);
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError, title: "Internal Server Error",
                detail: "An unexpected error occurred executing the module read.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_FETCH_INTERNAL_ERROR" });
        }
    }

    /// <summary>
    /// F3b fix round 1 (K1): the parent edge attributes of a module whose table is decided through its parent edges too
    /// (<see cref="InvoiceLinks.Descendants"/>), projected server-side on every fetch. FetchXML omits a null attribute, so the chain
    /// reader reads an absent one as "no parent": without this projection a fetch that did not name a parent column (or a module
    /// whose narrowing projects only some of them) would decide a child of another firm's invoice work as unfiled. Only for a CHILD
    /// module's table (<see cref="ExternalInvoiceVisibility.IsInvoiceLinkedChildTable"/>): a root is never hidden by an invoice link
    /// (its link is redacted instead) and the invoice family is decided by the invoice predicate itself (<see cref="HideInvoiceRowsAsync"/>).
    /// </summary>
    internal static IReadOnlyList<string> InvoiceAncestorAttributes(ExternalModuleDescriptor module) =>
        ExternalInvoiceVisibility.IsInvoiceLinkedChildTable(module.RecordEntity)
            ? InvoiceLinks.ParentEdgesOf(module.RecordEntity).Select(edge => edge.Column).ToArray()
            : Array.Empty<string>();

    /// <summary>
    /// ebilling-r1 task 130-0 fix round 1 (uac-r2 ruling on roots): a root is decided by its grant; its invoice link is shown only when
    /// that invoice is visible. For a root table with invoice links (<see cref="InvoiceLinks.IsRootWithInvoiceLink"/>), every invoice
    /// the returned rows link to is put to <paramref name="hideInvoices"/> in ONE call; every form of a link whose invoice is not
    /// visible is blanked (the lookup under its logical name and its <c>_col_value</c> form, their annotations, and the
    /// <c>{col}name</c> display column). No seam, a throw, a faulted decision and a value that is not a lookup id blank the link
    /// (fail closed). The row itself is always returned. Any other table, or rows that return no link, are unchanged and cause no call.
    /// </summary>
    internal static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> RedactRootInvoiceLinksAsync(
        string table,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        CallerPrincipal principal,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        CancellationToken ct)
    {
        if (!InvoiceLinks.IsRootWithInvoiceLink(table) || rows.Count == 0)
            return rows;

        var columns = InvoiceLinks.LinkColumnsOf(table);
        // Per row, per link column the row returns: the invoice it names (UnreadableLink when it is not a lookup id).
        var links = rows
            .Select(row => columns
                .Select(column => (Column: column, Raw: LinkValueOf(row, column)))
                .Where(link => link.Raw is not null)
                .Select(link => (link.Column, Invoice: RootLinkIdOf(link.Raw) ?? ExternalDocumentNarrowing.UnreadableLink))
                .ToList())
            .ToList();
        var asked = links.SelectMany(l => l).Select(l => l.Invoice)
            .Where(id => id != ExternalDocumentNarrowing.UnreadableLink).Distinct().ToList();
        if (links.All(l => l.Count == 0))
            return rows;

        InvoiceVisibilityResult? decision = null;
        if (asked.Count > 0 && hideInvoices is not null)
        {
            try
            {
                decision = await hideInvoices(principal, asked, ct).ConfigureAwait(false);
            }
            catch (RootTypeNotComposedException)
            {
                throw; // #4817 rule 3: fails the request, never an empty, hidden or truncated answer
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[EXT-MODULE] {Entity}: the invoice decision for {Count} linked invoice(s) failed; the links are blanked (fail closed).",
                    table, asked.Count);
            }
        }
        else if (asked.Count > 0)
        {
            logger.LogError("[EXT-MODULE] {Entity}: no invoice predicate is configured; {Count} invoice link(s) are blanked (fail closed).",
                table, asked.Count);
        }

        // Fix round 3b: a decision with any fault (a whole-read fault or one invoice's own failed decision) blanks every link (fail closed).
        bool Shown(Guid invoice) => decision is { AnyFaulted: false } && decision.IsVisible(invoice);
        var blanked = 0;
        var result = rows
            .Select((row, i) =>
            {
                var hiddenLinks = links[i].Where(l => !Shown(l.Invoice)).ToList();
                if (hiddenLinks.Count == 0)
                    return row;
                // Task 130-0 fix round 2: the forms come from THE root redaction set (RootInvoiceLinkRedaction, 130-0b). Every form
                // of the table's invoice link is blanked; the regarding pair and its resolver columns only when the pair names the
                // hidden invoice (a pair that names another record is left alone). An annotation is matched by its column.
                var hidden = new HashSet<string>(RootInvoiceLinkRedaction.LinkFormsOf(table), StringComparer.OrdinalIgnoreCase);
                // Invariant: the RegardingForms are stripped ONLY when the regarding pair names a hidden invoice; a pair that names any
                // other record is returned as read.
                if (LinkValueOf(row, Sprk.Bff.Api.Services.Access.SecureRootInheritance.PairIdColumn) is { } pairRaw
                    && RootLinkIdOf(pairRaw) is { } pairId && hiddenLinks.Any(l => l.Invoice == pairId))
                    hidden.UnionWith(RootInvoiceLinkRedaction.RegardingForms);
                blanked += hiddenLinks.Count;
                var copy = row.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                foreach (var key in row.Keys.Where(k => hidden.Contains(RootInvoiceLinkRedaction.ColumnOf(k))))
                    copy[key] = null;
                return (IReadOnlyDictionary<string, object?>)copy;
            })
            .ToList();
        if (blanked > 0)
        {
            logger.LogInformation(
                "[EXT-MODULE] {Entity}: {Blanked} invoice link(s) blanked on {Rows} root row(s): the invoice is not visible to the caller ({Reasons}).",
                table, blanked, rows.Count, decision?.HiddenSummary() ?? "no decision");
        }

        return result;

        static object? LinkValueOf(IReadOnlyDictionary<string, object?> row, string column) =>
            row.TryGetValue(column, out var raw) && raw is not null ? raw
            : row.TryGetValue($"_{column}_value", out var value) && value is not null ? value
            : null;
    }

    /// <summary>A root link value as the module reads project it: a GUID, an entity reference, a GUID string, or a
    /// <c>{ id, logicalName, name }</c> map (<see cref="RecordService"/>); <c>null</c> for anything else.</summary>
    private static Guid? RootLinkIdOf(object? raw) => raw switch
    {
        Guid g when g != Guid.Empty => g,
        Microsoft.Xrm.Sdk.EntityReference er when er.Id != Guid.Empty => er.Id,
        string text when Guid.TryParse(text, out var parsed) && parsed != Guid.Empty => parsed,
        IReadOnlyDictionary<string, object?> map when map.TryGetValue("id", out var id) => RootLinkIdOf(id),
        _ => null,
    };

    /// <summary>Task 098: the primary id of an <c>sprk_invoice</c> module, projected server-side so the (a′) predicate can key
    /// every row (none for any other module).</summary>
    private static IEnumerable<string> InvoiceFamilyKeyAttributes(ExternalModuleDescriptor module) =>
        string.Equals(module.RecordEntity, ExternalInvoiceVisibility.InvoiceTable, StringComparison.OrdinalIgnoreCase)
            ? new[] { ExternalInvoiceVisibility.InvoiceIdField }
            : Array.Empty<string>();

    /// <summary>
    /// Task 098 (model 9.1, (a′)): the rows of an invoice-family module that the invoice predicate leaves visible to
    /// <paramref name="principal"/>, and whether the answer may be missing rows because a read failed. Fail closed: no
    /// predicate, a row without a readable id, a family module other than the invoices module (none is registered; the taint
    /// closure would need the row's invoice) and a failed read all hide the row. Logs carry counts only.
    /// </summary>
    private static async Task<(IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, bool Truncated)> HideInvoiceRowsAsync(
        ExternalModuleDescriptor module,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        CallerPrincipal principal,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        CancellationToken ct)
    {
        if (hideInvoices is null
            || !string.Equals(module.RecordEntity, ExternalInvoiceVisibility.InvoiceTable, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogError(
                "[EXT-MODULE] Fetch module={Module}: the invoice (a') predicate is not available for {Entity}; hiding all {Count} row(s) "
                + "(fail closed).", module.Name, module.RecordEntity, rows.Count);
            return (Array.Empty<IReadOnlyDictionary<string, object?>>(), true);
        }

        var ids = rows
            .Select(row => ExternalModuleDescriptor.TryGetAttributeId(row, ExternalInvoiceVisibility.InvoiceIdField, out var id) ? id : Guid.Empty)
            .ToList();
        var decision = await hideInvoices(principal, ids.Where(id => id != Guid.Empty).Distinct().ToList(), ct).ConfigureAwait(false);
        var visible = rows.Where((_, i) => decision.IsVisible(ids[i])).ToList();
        if (visible.Count != rows.Count)
        {
            logger.LogInformation(
                "[EXT-MODULE] Fetch module={Module}: {Hidden} of {Total} invoice(s) hidden by the (a') predicate ({Reasons}).",
                module.Name, rows.Count - visible.Count, rows.Count, decision.HiddenSummary());
        }

        // Task 130-0 fix round 3b: one notion of a fault (a whole-read fault or any invoice's own failed decision).
        return (visible, decision.AnyFaulted && visible.Count != rows.Count);
    }

    private static async Task<IResult> GetScopedRecordAsync(
        string entityLogicalName,
        Guid id,
        [FromQuery(Name = "$select")] string? select,
        HttpContext httpContext,
        ExternalModuleRegistry registry,
        RecordService recordService,
        IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var principal = GetCallerPrincipal(httpContext);
        if (principal is null) return MissingContextResult();

        return await WithWorkforceCeilingAsync(
            entityLogicalName, principal, registry, privileges, logger, ct,
            bound => GetScopedRecordCoreAsync(
                entityLogicalName, id, select, bound, registry, recordService.GetRecordAsync, logger, ct, hideInvoices))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The module single-record pipeline: module lookup → <c>$select</c> column check → Tier-2 record gate
    /// → app-only read → column strip. Separated from the route handler only so it can be driven with a
    /// test double for <paramref name="readRecord"/> (the shared <see cref="RecordService"/> needs a live
    /// ServiceClient). The handler passes <c>RecordService.GetRecordAsync</c> unchanged.
    /// </summary>
    /// <param name="hideInvoices">ebilling-r1 task 130-0 fix round 1: the caller-aware invoice seam a root's invoice link is decided by
    /// (<see cref="RedactRootInvoiceLinksAsync"/>). None given blanks every returned invoice link (fail closed).</param>
    internal static async Task<IResult> GetScopedRecordCoreAsync(
        string entityLogicalName,
        Guid id,
        string? select,
        CallerPrincipal principal,
        ExternalModuleRegistry registry,
        Func<string, Guid, string[]?, CancellationToken, Task<IReadOnlyDictionary<string, object?>>> readRecord,
        ILogger logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        if (string.IsNullOrWhiteSpace(entityLogicalName) || id == Guid.Empty)
        {
            return ProblemDetailsHelper.ValidationError("A valid entity logical name and record id are required.");
        }

        var module = registry.FindByEntity(entityLogicalName);
        if (module is null)
        {
            return ProblemDetailsHelper.Forbidden(DenyModuleNotRegistered);
        }

        // ── Column scope (task 134) — validated before the Tier-2 gate, mirroring /fetch's guard-before-
        // scoping order: a pure input check, identical for every caller, that reads nothing. REFUSED, never
        // silently narrowed: a dropped column would be indistinguishable from a null value to the caller.
        var selectFields = ParseSelect(select);
        var readable = module.ReadableColumns;
        var refused = readable is null || readable.Count == 0
            ? selectFields ?? new[] { "(default projection)" }
            : selectFields?.Where(f => !readable.Contains(f)).ToArray() ?? Array.Empty<string>();
        if (refused.Length > 0)
        {
            logger.LogWarning(
                "[EXT-MODULE] Record read denied for module {Module} ({Entity}) — $select names column(s) " +
                "outside the module allow-list: [{Columns}].",
                module.Name, module.RecordEntity, string.Join(",", refused));
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                detail: $"Column(s) [{string.Join(",", refused)}] are not readable on '{module.RecordEntity}' " +
                        "through this surface.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorRecordColumnNotPermitted });
        }

        // ── Tier-2 gate — deny anything outside the caller's accessible set before any read ──
        if (!module.IsRecordAccessible(principal, id))
        {
            logger.LogWarning(
                "[EXT-MODULE] DENY record read module={Module} {Entity} {RecordId}: not in Tier-2 set.",
                module.Name, entityLogicalName, id);
            return ProblemDetailsHelper.Forbidden(DenyRecordNotAccessible);
        }

        try
        {
            // No $select ⇒ RecordService projects primary id + primary name, both on every module's list
            // (Register refuses a list missing the primary id or the declared PrimaryNameAttribute;
            // ExternalModuleColumnAllowListTests pins each declaration to live metadata). The strip is
            // defence in depth either way.
            // 082c-2 fix round 3 (uac-r2 U1): an invoice's review detail is returned only while its statuscode is In Review. A caller who asked for
            // the detail but not the status still gets it judged on the real status: the status is read too, and removed unless asked for.
            var readSelect = selectFields;
            IReadOnlySet<string> returnable = module.ReadableColumns;
            if (ExternalInvoiceReviewDetail.Applies(module.RecordEntity) && ExternalInvoiceReviewDetail.NeedsStatusRead(selectFields))
            {
                readSelect = selectFields!.Append(ExternalInvoiceReviewDetail.StatusColumn).ToArray();
                var withoutStatus = new HashSet<string>(returnable, StringComparer.OrdinalIgnoreCase);
                withoutStatus.Remove(ExternalInvoiceReviewDetail.StatusColumn);
                returnable = withoutStatus;
            }

            var record = await readRecord(entityLogicalName, id, readSelect, ct).ConfigureAwait(false);
            if (ExternalInvoiceReviewDetail.Applies(module.RecordEntity))
            {
                record = ExternalInvoiceReviewDetail.Project(record);
            }

            var stripped = StripToReadableColumns(record, returnable, keepLogicalName: false, out _);
            // ebilling-r1 task 130-0 fix round 1: a root's invoice link is shown only when that invoice is visible to the caller.
            var redacted = await RedactRootInvoiceLinksAsync(
                    module.RecordEntity, new[] { stripped }, principal, hideInvoices, logger, ct)
                .ConfigureAwait(false);
            return Results.Ok(redacted[0]);
        }
        catch (RootTypeNotComposedException)
        {
            throw; // #4817 rule 3: fails the request, never an empty, hidden or truncated answer
        }
        catch (RecordNotFoundException)
        {
            // Task 130-0 fix round 3b: a record that is in the caller's set but no longer exists answers exactly as a record
            // outside the set does (the Tier-2 gate above): one status and one body for every refusal on this route.
            logger.LogInformation(
                "[EXT-MODULE] Record read refused for module={Module} {Entity} {RecordId}: the record is not available.",
                module.Name, entityLogicalName, id);
            return ProblemDetailsHelper.Forbidden(DenyRecordNotAccessible);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[EXT-MODULE] Record read failed for module {Module}.", module.Name);
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError, title: "Internal Server Error",
                detail: "An unexpected error occurred reading the record.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_RECORD_INTERNAL_ERROR" });
        }
    }

    private static async Task<IResult> GetMetadataAsync(
        string entityLogicalName,
        HttpContext httpContext,
        ExternalModuleRegistry registry,
        MetadataService metadataService,
        CancellationToken ct)
    {
        if (GetCallerPrincipal(httpContext) is null) return MissingContextResult();
        if (string.IsNullOrWhiteSpace(entityLogicalName))
        {
            return ProblemDetailsHelper.ValidationError("Entity logical name is required.");
        }

        // Fail-closed like fetch/record: schema is only readable for an entity that has a registered
        // module — an external caller cannot enumerate metadata for arbitrary Dataverse entities.
        if (registry.FindByEntity(entityLogicalName) is null)
        {
            return ProblemDetailsHelper.Forbidden(DenyModuleNotRegistered);
        }

        try
        {
            var dto = await metadataService.GetMetadataAsync(entityLogicalName, ct).ConfigureAwait(false);
            return Results.Ok(dto);
        }
        catch (InvalidOperationException)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "Not Found",
                detail: $"Entity '{entityLogicalName}' was not found in Dataverse metadata.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_METADATA_ENTITY_NOT_FOUND" });
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Bad Request", detail: ex.Message,
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_METADATA_INVALID_ENTITY" });
        }
    }

    private static Task<IResult> GetSavedQueryAsync(
        Guid savedQueryId,
        HttpContext httpContext,
        ExternalModuleRegistry registry,
        SavedQueryService savedQueryService,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        if (GetCallerPrincipal(httpContext) is null) return Task.FromResult(MissingContextResult());

        return GetSavedQueryCoreAsync(savedQueryId, registry, savedQueryService.GetSavedQueryAsync, logger, ct);
    }

    /// <summary>Error code for every refused or absent view on the external savedquery routes (one answer for all).</summary>
    internal const string ErrorSavedQueryNotFound = "DV_SAVEDQUERY_NOT_FOUND";

    /// <summary>
    /// The by-id view read (task 157, F1): only a view an external module grid is registered to use
    /// (<see cref="ExternalModuleDescriptor.SavedQueryIds"/>), checked BEFORE any Dataverse read, and only when the loaded
    /// view belongs to that module's entity. Every other outcome is the same 404. Separated from the route handler only
    /// so it can be driven with a test double for <paramref name="loadSavedQuery"/> (the shared
    /// <see cref="SavedQueryService"/> needs a live ServiceClient); the handler passes
    /// <c>SavedQueryService.GetSavedQueryAsync</c> unchanged.
    /// </summary>
    internal static async Task<IResult> GetSavedQueryCoreAsync(
        Guid savedQueryId,
        ExternalModuleRegistry registry,
        Func<Guid, CancellationToken, Task<SavedQueryDto?>> loadSavedQuery,
        ILogger logger,
        CancellationToken ct)
    {
        // A view no module grid is registered to use is not available here — the entity's internal MDA views
        // included. Refused before any read, with the same 404 as an absent id (an unknown and a denied id look alike).
        var module = registry.FindBySavedQueryId(savedQueryId);
        if (module is null)
        {
            logger.LogInformation(
                "[EXT-MODULE] Saved query {SavedQueryId} refused — no external module grid is registered to use it.",
                savedQueryId);
            return SavedQueryNotFound();
        }

        try
        {
            var dto = await loadSavedQuery(savedQueryId, ct).ConfigureAwait(false);
            if (dto is null)
            {
                return SavedQueryNotFound();
            }

            // Defence in depth against a mis-registered id: the view must target the registering module's own entity.
            if (!string.Equals(dto.EntityName, module.RecordEntity, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning(
                    "[EXT-MODULE] Saved query {SavedQueryId} refused — registered by module {Module} ({ModuleEntity}) but " +
                    "it targets '{Entity}'. Fix the module's SavedQueryIds.",
                    savedQueryId, module.Name, module.RecordEntity, dto.EntityName);
                return SavedQueryNotFound();
            }

            return Results.Ok(dto);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[EXT-MODULE] Failed to load savedquery {SavedQueryId}.", savedQueryId);
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError, title: "Internal Server Error",
                detail: "Failed to load saved query",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_INTERNAL_ERROR" });
        }
    }

    private static Task<IResult> GetSavedQueriesAsync(
        string entityLogicalName,
        HttpContext httpContext,
        ExternalModuleRegistry registry,
        SavedQueryService savedQueryService,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        if (GetCallerPrincipal(httpContext) is null) return Task.FromResult(MissingContextResult());

        return GetSavedQueriesCoreAsync(
            entityLogicalName, registry, savedQueryService.GetSavedQueriesForEntityAsync, logger, ct);
    }

    /// <summary>
    /// The per-entity view list (task 157, F1): ONLY the entity's views that its module grid is registered to use. An
    /// entity with no module, or whose module registers no view (every module today: their grids are inline), gets a
    /// 404 with no Dataverse read. Separated from the route handler for the same reason as
    /// <see cref="GetSavedQueryCoreAsync"/>; the handler passes <c>SavedQueryService.GetSavedQueriesForEntityAsync</c>.
    /// </summary>
    internal static async Task<IResult> GetSavedQueriesCoreAsync(
        string entityLogicalName,
        ExternalModuleRegistry registry,
        Func<string, CancellationToken, Task<IReadOnlyList<SavedQuerySummaryDto>>> listSavedQueries,
        ILogger logger,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entityLogicalName))
        {
            return ProblemDetailsHelper.ValidationError("Entity logical name is required.");
        }

        var module = registry.FindByEntity(entityLogicalName);
        if (module is null || module.SavedQueryIds.Count == 0)
        {
            logger.LogInformation(
                "[EXT-MODULE] Saved-query list for '{Entity}' refused — no external module grid is registered to use a " +
                "view of it.", entityLogicalName);
            return SavedQueryNotFound();
        }

        try
        {
            var summaries = await listSavedQueries(entityLogicalName, ct).ConfigureAwait(false);
            IReadOnlyList<SavedQuerySummaryDto> registered = summaries
                .Where(summary => module.SavedQueryIds.Contains(summary.Id))
                .ToList();
            return Results.Ok(registered);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[EXT-MODULE] Failed to list savedqueries for {Entity}.", entityLogicalName);
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError, title: "Internal Server Error",
                detail: "Failed to list saved queries",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "DV_INTERNAL_ERROR" });
        }
    }

    /// <summary>The one 404 every refused, unregistered or absent view gets on the external savedquery routes.</summary>
    private static IResult SavedQueryNotFound() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound, title: "Not Found", detail: "Saved query not found",
            extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorSavedQueryNotFound });

    // =========================================================================
    // FetchXML guard (spec FR-10 · finding A-17)
    // =========================================================================

    // Internal (not public) because IFetchXmlEntityExtractor is internal — CS0051 otherwise. The BFF
    // declares InternalsVisibleTo("Sprk.Bff.Api.Tests"), so tests call the real guard unchanged.
    /// <summary>Why the FetchXML guard admitted or refused a caller-submitted fetch.</summary>
    internal enum FetchXmlGuardVerdict
    {
        /// <summary>Single-entity read of the module's own entity, no joins. The ONLY admitting value.</summary>
        Allowed = 0,

        /// <summary>Unparseable / structurally invalid FetchXML — refused (ADR-003 fail-closed).</summary>
        Malformed = 1,

        /// <summary>References an entity other than the module's own — refused.</summary>
        EntityMismatch = 2,

        /// <summary>Contains a <c>&lt;link-entity&gt;</c> join (self-join included) — refused per FR-10.</summary>
        LinkEntityNotPermitted = 3,

        /// <summary>
        /// Reads, filters on or sorts by a column outside the module allow-list, or uses
        /// <c>all-attributes</c>, an alias, an aggregate or an unrecognised element — refused (task 134 / C6).
        /// </summary>
        ColumnNotPermitted = 4,
    }

    /// <summary>
    /// Guard outcome plus the entity names the FetchXML referenced (for logging only), and — for
    /// <see cref="FetchXmlGuardVerdict.ColumnNotPermitted"/> — which position and name tripped the column
    /// signal (echoes the caller's own input; carries no record data).
    /// </summary>
    internal readonly record struct FetchXmlGuardResult(
        FetchXmlGuardVerdict Verdict,
        IReadOnlySet<string> ReferencedEntities,
        string? ColumnViolation = null)
    {
        /// <summary>True ONLY for <see cref="FetchXmlGuardVerdict.Allowed"/> — every other verdict refuses.</summary>
        public bool IsAllowed => Verdict == FetchXmlGuardVerdict.Allowed;
    }

    private static readonly IReadOnlySet<string> NoReferencedEntities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The FetchXML join element. Matched by LOCAL NAME, case-insensitively (see remarks).</summary>
    private const string LinkEntityElementName = "link-entity";

    /// <summary>
    /// The single authority deciding whether a caller-submitted FetchXML may execute on the external
    /// module read seam. Public (not a private lambda) so tests exercise the REAL decision rather than a
    /// transcription of it — a transcribed predicate cannot detect a change in what production does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three independent refusal signals, all required, evaluated in this order (the third added by
    /// task 134 — see <see cref="FindColumnViolation"/>):
    /// </para>
    /// <list type="number">
    ///   <item><b>Entity identity</b> (pre-existing): every entity named by the FetchXML must equal the
    ///   module's own <c>RecordEntity</c>. Unchanged so the cross-entity protection cannot regress, and
    ///   ordered FIRST so a cross-entity join keeps reporting
    ///   <see cref="ErrorFetchXmlEntityMismatch"/> exactly as before.</item>
    ///   <item><b>Structural join detection</b> (FR-10 / A-17, NEW): refuse when ANY
    ///   <c>&lt;link-entity&gt;</c> element is present at any depth. This is the signal the entity-name
    ///   set structurally cannot carry — a SELF-join contributes only the module's own name, so the
    ///   referenced set of an exfiltrating self-join is byte-identical to that of a benign single-entity
    ///   read. Tier-2 scoping filters PRIMARY rows only, so aliased columns pulled through a self-join
    ///   are extra attributes ON an in-scope row and are never scope-checked, and
    ///   <c>FetchService.ProjectEntity</c> serializes <c>AliasedValue</c> straight to the client.</item>
    ///   <item><b>Column scope</b> (task 134 / defect C6, NEW): every column the fetch READS
    ///   (<c>attribute name=</c>), FILTERS ON (<c>condition attribute=</c> / <c>valueof=</c> — a filter on
    ///   a hidden column is a value oracle) or SORTS BY (<c>order attribute=</c>) must be on
    ///   <paramref name="readableColumns"/>; <c>all-attributes</c>, any <c>alias</c> (it would carry a
    ///   column out under another key), any aggregate / group-by, and any element this guard does not
    ///   model are refused. Ordered LAST so a fetch that is also cross-entity or a join keeps reporting
    ///   the more fundamental refusal, and so this signal only ever inspects a join-free document.</item>
    /// </list>
    /// <para>
    /// <b>Posture: reject, do not scope</b> (FR-10 wording). No per-module join allow-list is offered —
    /// no consumer needs one today (root CLAUDE.md §11: new surface requires a concrete cost-of-doing-
    /// nothing), and a scoped join is materially harder to get right than a refusal. Adding one later is
    /// an additive change to this one method.
    /// </para>
    /// <para>
    /// <b>Join detection is deliberately broader than the extractor's.</b> It matches the element's
    /// LOCAL name, case-insensitively, ignoring XML namespace — so a hypothetical
    /// <c>&lt;Link-Entity&gt;</c> or namespace-qualified variant cannot slip past a guard that the
    /// extractor's exact-name <c>Descendants("link-entity")</c> lookup would miss. Strictly more
    /// conservative: any fetch Dataverse would itself reject is simply refused earlier, and no
    /// single-entity read is affected. Comments and text nodes are not elements, so a literal
    /// "link-entity" inside a comment or value is not a false positive.
    /// </para>
    /// <para>
    /// ADR-003 fail-closed: every parse failure, empty referenced set, and unmodelled state refuses.
    /// There is no permissive fallback anywhere in this method.
    /// </para>
    /// </remarks>
    internal static FetchXmlGuardResult EvaluateFetchXmlGuard(
        string? fetchXml,
        string moduleRecordEntity,
        IReadOnlySet<string>? readableColumns,
        IFetchXmlEntityExtractor entityExtractor,
        IReadOnlySet<string>? unfilterableColumns = null)
    {
        ArgumentNullException.ThrowIfNull(entityExtractor);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleRecordEntity);

        if (string.IsNullOrWhiteSpace(fetchXml))
        {
            return new FetchXmlGuardResult(FetchXmlGuardVerdict.Malformed, NoReferencedEntities);
        }

        // ── (1) Entity identity — UNCHANGED predicate, so cross-entity rejection cannot regress ──
        IReadOnlySet<string> referenced;
        try
        {
            referenced = entityExtractor.ExtractEntities(fetchXml);
        }
        catch (FetchXmlParseException)
        {
            return new FetchXmlGuardResult(FetchXmlGuardVerdict.Malformed, NoReferencedEntities);
        }

        if (referenced.Count == 0 ||
            referenced.Any(e => !string.Equals(e, moduleRecordEntity, StringComparison.OrdinalIgnoreCase)))
        {
            return new FetchXmlGuardResult(FetchXmlGuardVerdict.EntityMismatch, referenced);
        }

        // ── (2) Structural join detection — the A-17 blind spot the name set cannot express ──
        XDocument document;
        try
        {
            // XDocument.Parse prohibits DTD processing by default on .NET, so no external-entity vector.
            document = XDocument.Parse(fetchXml);
        }
        catch (XmlException)
        {
            // Fail closed: the extractor parsed it but we cannot, so we cannot prove the fetch join-free.
            return new FetchXmlGuardResult(FetchXmlGuardVerdict.Malformed, referenced);
        }

        if (ContainsLinkEntity(document))
        {
            return new FetchXmlGuardResult(FetchXmlGuardVerdict.LinkEntityNotPermitted, referenced);
        }

        // ── (3) Column scope — task 134 / C6: rows are scoped above, columns here ──
        var columnViolation = FindColumnViolation(document, readableColumns, unfilterableColumns);
        return columnViolation is null
            ? new FetchXmlGuardResult(FetchXmlGuardVerdict.Allowed, referenced)
            : new FetchXmlGuardResult(FetchXmlGuardVerdict.ColumnNotPermitted, referenced, columnViolation);
    }

    /// <summary>True when a <c>&lt;link-entity&gt;</c> element occurs at ANY depth (namespace- and case-agnostic).</summary>
    private static bool ContainsLinkEntity(XDocument document) =>
        document.Descendants().Any(element =>
            string.Equals(element.Name.LocalName, LinkEntityElementName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>&lt;attribute&gt;</c> XML attributes that make it an aggregate / group-by projection. Dataverse
    /// returns those under an alias key, never the column's own name, so they are refused outright.
    /// </summary>
    private static readonly string[] AggregateMarkers =
        { "aggregate", "groupby", "dategrouping", "rowaggregate", "distinct" };

    /// <summary>
    /// The column signal of <see cref="EvaluateFetchXmlGuard"/>: returns a description of the FIRST column
    /// violation in the (already join-free) document, or <c>null</c> when every element is modelled and
    /// every column it names is on <paramref name="readableColumns"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Elements are matched by LOCAL name, case-insensitively, for the same reason join detection is: a
    /// casing or namespace variant must not slip past. The walk is an ALLOW-list of element kinds —
    /// <c>fetch</c>, <c>entity</c>, <c>attribute</c>, <c>filter</c>, <c>condition</c>, <c>value</c>,
    /// <c>order</c> — so an element this method does not understand (including <c>all-attributes</c>) is
    /// refused rather than assumed harmless (ADR-003). XML attribute names (<c>name</c>, <c>attribute</c>,
    /// <c>alias</c>, …) are matched exactly, as Dataverse does; a misspelt one simply leaves the column
    /// unresolved, which is refused.
    /// </para>
    /// <para>
    /// A missing allow-list (<c>null</c> or empty) refuses every fetch: registration forbids it, and this
    /// method must not be the place a missing list turns into "all columns".
    /// </para>
    /// </remarks>
    private static string? FindColumnViolation(XDocument document, IReadOnlySet<string>? readableColumns, IReadOnlySet<string>? unfilterableColumns = null)
    {
        if (readableColumns is null || readableColumns.Count == 0)
        {
            return "module declares no readable columns";
        }

        foreach (var element in document.Descendants())
        {
            var kind = element.Name.LocalName.ToLowerInvariant();
            switch (kind)
            {
                case "fetch":
                    if (string.Equals((string?)element.Attribute("aggregate"), "true", StringComparison.OrdinalIgnoreCase))
                    {
                        return "aggregate fetch (<fetch aggregate='true'>)";
                    }
                    break;

                case "entity":
                case "filter":
                case "value":
                    break;

                case "attribute":
                    {
                        var name = (string?)element.Attribute("name");
                        if (element.Attribute("alias") is not null)
                        {
                            return $"aliased attribute '{name}'";
                        }
                        var marker = AggregateMarkers.FirstOrDefault(m => element.Attribute(m) is not null);
                        if (marker is not null)
                        {
                            return $"aggregate attribute '{name}' ({marker}=)";
                        }
                        if (!IsReadable(name, readableColumns))
                        {
                            return $"attribute '{name}'";
                        }
                        break;
                    }

                case "condition":
                    {
                        if (element.Attribute("entityname") is not null)
                        {
                            // Names a link-entity alias — there are none on this surface, so it is not modelled.
                            return "condition with entityname=";
                        }
                        var name = (string?)element.Attribute("attribute");
                        if (!IsReadable(name, readableColumns) || IsUnfilterable(name, unfilterableColumns))
                        {
                            return $"condition on '{name}'";
                        }
                        var valueOf = element.Attribute("valueof");
                        if (valueOf is not null && (!IsReadable(valueOf.Value, readableColumns) || IsUnfilterable(valueOf.Value, unfilterableColumns)))
                        {
                            return $"condition valueof '{valueOf.Value}'";
                        }
                        break;
                    }

                case "order":
                    {
                        if (element.Attribute("alias") is not null || element.Attribute("entityname") is not null)
                        {
                            return "order by alias or entityname";
                        }
                        var name = (string?)element.Attribute("attribute");
                        if (!IsReadable(name, readableColumns) || IsUnfilterable(name, unfilterableColumns))
                        {
                            return $"order by '{name}'";
                        }
                        break;
                    }

                case "all-attributes":
                    return "all-attributes";

                default:
                    return $"unrecognised element <{element.Name.LocalName}>";
            }
        }

        return null;
    }

    /// <summary>
    /// 082c-2 fix round 4 (R4-1): a readable column that may be read but not filtered or sorted on (its returned value is shaped per row, so a
    /// filter or sort is an oracle for the value the row hides). Compared case-insensitively; <c>null</c> set means none.
    /// </summary>
    private static bool IsUnfilterable(string? column, IReadOnlySet<string>? unfilterableColumns) =>
        unfilterableColumns is not null && !string.IsNullOrWhiteSpace(column)
        && unfilterableColumns.Any(c => string.Equals(c, column.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A column is readable only if it is named (non-blank) and on the module's allow-list.</summary>
    private static bool IsReadable(string? column, IReadOnlySet<string> readableColumns) =>
        !string.IsNullOrWhiteSpace(column) && readableColumns.Contains(column);

    /// <summary>
    /// Maps a refusing <see cref="FetchXmlGuardResult"/> to its ProblemDetails response (ADR-019).
    /// Every arm refuses; the <c>default</c> arm exists so that adding a verdict without updating this
    /// switch fails CLOSED with a 500 rather than falling through to an admit.
    /// </summary>
    private static IResult RejectFetchXml(
        FetchXmlGuardResult guard,
        ExternalModuleDescriptor module,
        ILogger logger)
    {
        switch (guard.Verdict)
        {
            case FetchXmlGuardVerdict.Malformed:
                logger.LogWarning(
                    "[EXT-MODULE] Fetch denied for module {Module} — FetchXML could not be parsed.",
                    module.Name);
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                    detail: "FetchXML payload could not be parsed.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorFetchXmlMalformed });

            case FetchXmlGuardVerdict.EntityMismatch:
                logger.LogWarning(
                    "[EXT-MODULE] Fetch denied — FetchXML for module {Module} references entities [{Entities}]; " +
                    "only '{ModuleEntity}' is permitted.",
                    module.Name, string.Join(",", guard.ReferencedEntities), module.RecordEntity);
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                    detail: $"The module read may reference only entity '{module.RecordEntity}'. " +
                            "Cross-entity joins (<link-entity>) are not permitted on this surface.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorFetchXmlEntityMismatch });

            case FetchXmlGuardVerdict.LinkEntityNotPermitted:
                // A-17: the referenced-entity set alone would have ADMITTED this fetch.
                logger.LogWarning(
                    "[EXT-MODULE] Fetch denied — FetchXML for module {Module} ({ModuleEntity}) contains a " +
                    "<link-entity> join. Joins are not permitted on the external read seam: Tier-2 scoping " +
                    "filters primary rows only, so aliased join columns would carry out-of-scope data.",
                    module.Name, module.RecordEntity);
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                    detail: "Joins (<link-entity>) are not permitted on this surface, including a self-join " +
                            $"to '{module.RecordEntity}'. Submit a single-entity read.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["errorCode"] = ErrorFetchXmlLinkEntityNotPermitted,
                    });

            case FetchXmlGuardVerdict.ColumnNotPermitted:
                // Task 134 / C6: app-only execution bypasses field-level security, so the column scope is
                // enforced here or nowhere.
                logger.LogWarning(
                    "[EXT-MODULE] Fetch denied — FetchXML for module {Module} ({ModuleEntity}) is outside the " +
                    "module column allow-list: {Violation}.",
                    module.Name, module.RecordEntity, guard.ColumnViolation);
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                    detail: $"The module read may read, filter on and sort by only the readable columns of " +
                            $"'{module.RecordEntity}'; all-attributes, aliases and aggregates are not permitted. " +
                            $"Refused: {guard.ColumnViolation}.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["errorCode"] = ErrorFetchXmlColumnNotPermitted,
                    });

            default:
                // Unreachable by construction (callers check IsAllowed first). Fail CLOSED anyway — a
                // permissive default is the exact failure mode this project keeps re-encountering.
                logger.LogError(
                    "[EXT-MODULE] Fetch denied for module {Module} — unmodelled guard verdict {Verdict}. " +
                    "Refusing (fail-closed).",
                    module.Name, guard.Verdict);
                return Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError, title: "Internal Server Error",
                    detail: "The module read could not be authorized.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = ErrorFetchXmlGuardIndeterminate });
        }
    }

    // =========================================================================
    // Column strip (task 134 · defence in depth)
    // =========================================================================

    /// <summary>
    /// Strips every scoped fetch row to the module's readable columns, logging (Debug) when anything was
    /// removed. Runs AFTER <c>ScopeRows</c>, which still needs the scope attributes and <c>@logicalName</c>.
    /// </summary>
    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> StripRowsToReadableColumns(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        ExternalModuleDescriptor module,
        IReadOnlySet<string> returnable,
        ILogger logger)
    {
        var projected = new List<IReadOnlyDictionary<string, object?>>(rows.Count);
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            projected.Add(StripToReadableColumns(row, returnable, keepLogicalName: true, out var dropped));
            removed.UnionWith(dropped);
        }

        if (removed.Count > 0)
        {
            // Debug, not Warning: Dataverse legitimately returns some columns unasked (e.g. a currency
            // lookup next to a money field). The guard is the control; this is the backstop.
            logger.LogDebug(
                "[EXT-MODULE] Fetch module={Module}: stripped non-readable key(s) [{Keys}] from the result.",
                module.Name, string.Join(",", removed));
        }

        return projected;
    }

    /// <summary>
    /// Returns a copy of <paramref name="row"/> holding ONLY keys on <paramref name="readableColumns"/>,
    /// plus the synthetic <c>@logicalName</c> when <paramref name="keepLogicalName"/> is set. The nested
    /// <c>@formattedValues</c> map is filtered the same way (a display value is a column value too) and
    /// dropped when nothing readable remains; any other shape under that key is dropped outright. Aliased
    /// keys are never columns, so they are always removed. A missing allow-list strips everything
    /// (fail-closed).
    /// </summary>
    internal static IReadOnlyDictionary<string, object?> StripToReadableColumns(
        IReadOnlyDictionary<string, object?> row,
        IReadOnlySet<string>? readableColumns,
        bool keepLogicalName,
        out IReadOnlyList<string> removedKeys)
    {
        ArgumentNullException.ThrowIfNull(row);
        var kept = new Dictionary<string, object?>(row.Count, StringComparer.OrdinalIgnoreCase);
        var removed = new List<string>();

        foreach (var (key, value) in row)
        {
            if (keepLogicalName && string.Equals(key, LogicalNameKey, StringComparison.Ordinal))
            {
                kept[key] = value;
            }
            else if (string.Equals(key, FormattedValuesKey, StringComparison.Ordinal))
            {
                if (value is IEnumerable<KeyValuePair<string, string>> formatted && readableColumns is not null)
                {
                    var keptFormatted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (formattedKey, formattedValue) in formatted)
                    {
                        if (readableColumns.Contains(formattedKey))
                        {
                            keptFormatted[formattedKey] = formattedValue;
                        }
                        else
                        {
                            removed.Add($"{FormattedValuesKey}.{formattedKey}");
                        }
                    }
                    if (keptFormatted.Count > 0)
                    {
                        kept[key] = keptFormatted;
                    }
                }
                else
                {
                    removed.Add(key);
                }
            }
            else if (readableColumns is not null && readableColumns.Contains(key))
            {
                kept[key] = value;
            }
            else
            {
                removed.Add(key);
            }
        }

        removedKeys = removed;
        return kept;
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    // Principal-agnostic caller (teams-app-r1 task 025 · ADR-028 A3): the group-level
    // CallerPrincipalAuthorizationFilter resolves EITHER plane to a CallerPrincipal on HttpContext.Items.
    private static CallerPrincipal? GetCallerPrincipal(HttpContext httpContext) =>
        httpContext.Items[CallerPrincipal.HttpContextItemsKey] as CallerPrincipal;

    private static IResult MissingContextResult() =>
        Results.Problem(
            statusCode: StatusCodes.Status500InternalServerError,
            title: "Internal Server Error",
            detail: "Authentication context not available — ensure AddCallerPrincipalAuthorizationFilter is applied");

    private static string[]? ParseSelect(string? select)
    {
        if (string.IsNullOrWhiteSpace(select))
        {
            return null;
        }

        var fields = select
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .ToArray();

        return fields.Length == 0 ? null : fields;
    }
}
