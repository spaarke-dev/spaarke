// ebilling-r1 task 044 (2026-10-16) — FR-17 SPA channel, NFR-10 firm scope.
//
// POST /api/v1/external/{matters|projects|workassignments}/{id}/invoice-submissions  submit a PDF invoice (202)
// GET  /api/v1/external/invoice-submissions/{id}                                      one submission's status
// GET  /api/v1/external/invoice-submissions                                           the caller's firms' submissions (051 resume / flag probe)
// GET  /api/v1/external/invoices/{id}/files                                           an invoice's firm-visible files (task 093)
// GET  /api/v1/external/invoices/{id}/files/{fileId}/content                          one of those files' bytes (task 093)
//
// Mounted UNDER the shared /api/v1/external group (ExternalAccessEndpoints), so every route inherits the ExternalCollaboration
// policy and the group-level CallerPrincipalAuthorizationFilter. Each route then carries ExternalInvoiceSubmissionAuthorizationFilter
// (the core record and the firm, ADR-008) and, after it, RequireEbillingEnabled (ADR-018: the flag never replaces authorization).
// Workforce ceiling (uac-r2 task 186): each route declares its set with RequireWorkforceCeiling (WorkforceRoleCeilingGate). The group's
// ceiling filter runs BEFORE RequireEbillingEnabled, so with the flag off a workforce contact whose role lacks a privilege gets the
// ceiling's 403 instead of the flag's answer (known limit; the order is not changed).
// The write itself is InvoiceSubmissionService — the same operation the internal route calls (D-24).

using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Submission;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>The external (SPA) invoice submission routes. See the file header.</summary>
public static class ExternalInvoiceSubmissionEndpoints
{
    /// <summary>The status route of a submission on the external surface.</summary>
    internal static string StatusUrl(Guid submissionId) => $"/api/v1/external/invoice-submissions/{submissionId}";

    /// <summary>Registers the routes on the shared external collaboration group (its policy and principal filter are inherited).</summary>
    public static RouteGroupBuilder MapExternalInvoiceSubmissionEndpoints(this RouteGroupBuilder externalGroup)
    {
        // Three literal chains (not a loop): the RouteAuthorizationGuard scanner reads each route's path and attachments from its own chain.
        externalGroup.MapPost("/matters/{id:guid}/invoice-submissions", SubmitAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.Submit, InvoiceCoreRecordKind.Matter)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.SubmitInvoiceToMatter)
            .RequireEbillingEnabled()
            .DisableAntiforgery() // multipart upload; auth is the bearer token + the caller's record rights, not a form token
            .WithMetadata(new RequestSizeLimitAttribute(InvoiceSubmissionHttp.MaxRequestBodyBytes))
            .RequireRateLimiting("dataverse-query")
            .WithName("SubmitExternalInvoiceForMatter")
            .WithSubmitContract("matter");

        externalGroup.MapPost("/projects/{id:guid}/invoice-submissions", SubmitAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.Submit, InvoiceCoreRecordKind.Project)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.SubmitInvoiceToProject)
            .RequireEbillingEnabled()
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(InvoiceSubmissionHttp.MaxRequestBodyBytes))
            .RequireRateLimiting("dataverse-query")
            .WithName("SubmitExternalInvoiceForProject")
            .WithSubmitContract("project");

        externalGroup.MapPost("/workassignments/{id:guid}/invoice-submissions", SubmitAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.Submit, InvoiceCoreRecordKind.WorkAssignment)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.SubmitInvoiceToWorkAssignment)
            .RequireEbillingEnabled()
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(InvoiceSubmissionHttp.MaxRequestBodyBytes))
            .RequireRateLimiting("dataverse-query")
            .WithName("SubmitExternalInvoiceForWorkAssignment")
            .WithSubmitContract("work assignment");

        externalGroup.MapGet("/invoice-submissions/{id:guid}", GetAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.ReadOne)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadInvoiceSubmissionsWithInvoice)
            .RequireEbillingEnabled()
            .WithName("GetExternalInvoiceSubmission")
            .WithSummary("Read one of the caller's firm's invoice submissions")
            .Produces<InvoiceSubmissionView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        externalGroup.MapGet("/invoice-submissions", ListAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.List)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadInvoiceSubmissionsWithInvoice)
            .RequireEbillingEnabled()
            .WithName("ListExternalInvoiceSubmissions")
            .WithSummary("List the caller's firms' invoice submissions on records the caller can read, newest first")
            .Produces<IReadOnlyList<InvoiceSubmissionView>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // D-106 (task 051): the picker's link read. The guid constraint on {id} keeps "firm-records" from matching the read-one route.
        externalGroup.MapGet("/invoice-submissions/firm-records", FirmRecordsAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.FirmRecords)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ListInvoiceFirmRecords)
            .RequireEbillingEnabled()
            .RequireRateLimiting("dataverse-query")
            .WithName("ListExternalInvoiceFirmRecords")
            .WithSummary("Which of the caller's readable matters, projects and work assignments are linked to one of the caller's firms")
            .Produces<ExternalInvoiceFirmRecords>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ebilling-r1 task 093: the firm file routes. ONE gate (ExternalInvoiceSubmissionAccess.InvoiceFiles) decides the invoice and its
        // visible files for both routes; the content route serves only a file of that set. No upload route, no versions route.
        externalGroup.MapGet("/invoices/{id:guid}/files", ListInvoiceFilesAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.InvoiceFiles)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadInvoiceFiles)
            .RequireEbillingEnabled()
            .WithName("ListExternalInvoiceFiles")
            .WithSummary("List the firm-visible files of an invoice the caller can see")
            .WithDescription(
                "The invoice's own firm-uploaded Invoice PDF, with scanStatus Clean, NotScanned or Checking (a file whose malware scan has " +
                "no verdict yet). 404 for an unknown invoice and for one the caller may not see (never an empty list); 503 when any read faults. " +
                "403 (workforce_baseline_privilege_missing or workforce_baseline_unavailable) from the workforce role ceiling, before any record is read.")
            .Produces<ExternalCollectionResponse<ExternalInvoiceFileItem>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        externalGroup.MapGet("/invoices/{id:guid}/files/{fileId:guid}/content", GetInvoiceFileContentAsync)
            .AddExternalInvoiceSubmissionAuthorizationFilter(ExternalInvoiceSubmissionAccess.InvoiceFiles)
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadInvoiceFiles)
            .RequireEbillingEnabled()
            .WithName("GetExternalInvoiceFileContent")
            .WithSummary("Download a firm-visible file of an invoice the caller can see")
            .WithDescription(
                "Streams a file the list shows as Clean or NotScanned; 409 file_scan_pending while it is Checking; 404 for any other file " +
                "and for an invoice the caller may not see; 503 when any read faults. 403 (workforce_baseline_privilege_missing or " +
                "workforce_baseline_unavailable) from the workforce role ceiling, before any record is read.")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return externalGroup;
    }

    // ── Invoice files (task 093) ──

    /// <summary>The visible file set the gate decided for THIS route's invoice; <c>null</c> when the handler runs without it.</summary>
    private static ExternalInvoiceFileSet? InvoiceFiles(HttpContext http, Guid invoiceId) =>
        Scope(http) is { InvoiceFiles: { } set } && set.InvoiceId == invoiceId ? set : null;

    private static IResult ListInvoiceFilesAsync(Guid id, HttpContext http)
    {
        // A handler reached without the gate's decision refuses with the uniform 404 (fail closed, never an empty list).
        if (InvoiceFiles(http, id) is not { } set)
        {
            return ProblemDetailsHelper.UniformRecordNotFound(http);
        }

        return TypedResults.Ok(new ExternalCollectionResponse<ExternalInvoiceFileItem>
        {
            Value = set.Files.Select(f => new ExternalInvoiceFileItem(
                    f.Row.FileId,
                    f.Row.Name ?? string.Empty,
                    f.Row.ContentType,
                    f.Row.SizeBytes,
                    f.Row.CreatedOn is { } created ? DateTime.SpecifyKind(created, DateTimeKind.Utc) : null,
                    f.ScanStatus))
                .ToList(),
        });
    }

    private static async Task<IResult> GetInvoiceFileContentAsync(
        Guid id, Guid fileId, HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] StoredFileService service, ILogger<Program> logger,
        CancellationToken ct)
    {
        // Only a file of the gate's set: anything else (another invoice's, a supporting file, a malicious one, an unknown id) is the same 404.
        if (InvoiceFiles(http, id) is not { } set
            || Scope(http) is not { } scope
            || set.Files.FirstOrDefault(f => f.Row.FileId == fileId) is not { } file)
        {
            return ProblemDetailsHelper.UniformRecordNotFound(http);
        }

        if (file.Servable is not { } servable)
        {
            return StoredFileAccessFilter.ScanPending(http);
        }

        var principal = scope.Principal;
        var auditCaller = principal.SystemUserId is { } systemUserId
            ? (StoredFileAudit.CallerSystemUser, systemUserId, StoredFileAudit.RouteFirm)
            : (StoredFileAudit.CallerContact, principal.ContactId, StoredFileAudit.RouteFirm);
        return await StoredFileEndpoints.StreamServableAsync(
            http, servable, service, logger, StoredFileEndpoints.SafeContentType(servable.ContentType), downloadName: null, ct, auditCaller);
    }

    private static ExternalInvoiceSubmissionScope? Scope(HttpContext http) =>
        http.Items[ExternalInvoiceSubmissionScope.HttpContextItemsKey] as ExternalInvoiceSubmissionScope;

    private static IResult NoScope() =>
        InvoiceSubmissionHttp.Refused(StatusCodes.Status403Forbidden, InvoiceSubmissionErrors.RecordForbidden, "Your access could not be determined.");

    private static async Task<IResult> SubmitAsync(HttpContext http, InvoiceSubmissionService service, CancellationToken ct)
    {
        // The filter decided the record and the firm; a handler reached without that decision refuses (fail closed).
        if (Scope(http) is not { FirmId: { } firmId, CoreRecord: { } core } scope)
        {
            return NoScope();
        }

        var form = await InvoiceSubmissionHttp.ReadSubmissionFormAsync(http.Request, service, StatusUrl, ct);
        if (form.Refusal is { } refusal)
        {
            return refusal;
        }

        var outcome = await service.SubmitAsync(new InvoiceSubmissionRequest
        {
            FirmId = firmId,
            CoreRecord = core,
            Channel = InvoiceSubmissionChannel.Spa,
            FirmInvoiceNumber = form.FirmInvoiceNumber,
            PoNumber = form.PoNumber,
            File = form.File,
            ExternalCaller = scope.Principal,
            CorrelationId = http.TraceIdentifier,
        }, ct);

        // ebilling-r1 082c-3 (uac-r2 conditions, brief section 7): the advisory billing-terms pre-check runs only AFTER the submission's own
        // authorization passed and the submission was received, for the record and firm the filter decided (never a request field), and fails quiet.
        var warning = outcome.Kind == InvoiceSubmissionOutcomeKind.Received
            ? await service.PrecheckHoldWarningAsync(core, firmId, ct)
            : null;
        return InvoiceSubmissionHttp.ToResult(outcome, StatusUrl, http.TraceIdentifier, warning);
    }

    private static async Task<IResult> GetAsync(
        HttpContext http, InvoiceSubmissionService service,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceSubmissionHiding? hideSubmissions,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct)
    {
        if (Scope(http) is not { Submission: { } view } scope)
        {
            return NoScope();
        }

        // Task 097f (EB-D-180): the replaced-by-correction note, named only when the caller may see the correcting submission as they see this one.
        var shown = await service.WithReplacementNoteAsync([view], ReplacementGate(scope, hideSubmissions, logger, hideInvoices), ct);
        return Results.Ok(ExternalReadView(shown[0], view));
    }

    /// <summary>
    /// ebilling-r1 iss052 (#3082): the single read's answer. <see cref="ExternalView"/>, plus <c>invoiceId</c> when <paramref name="decided"/>
    /// (the submission the filter decided, <see cref="ExternalInvoiceSubmissionScope.Submission"/>) is Accepted and has an invoice.
    /// <para>No new check: this handler runs only after <see cref="ExternalInvoiceSubmissionAuthorizationFilter"/> put the submission on the
    /// scope, which it does only when <see cref="VisibleSubmissionsAsync"/> kept it, and for a submission with an invoice that decision includes
    /// the caller-aware invoice predicate (<see cref="ExternalInvoiceHiding"/>: D-70 firm match, (a')) for EXACTLY this invoice id. A hidden
    /// invoice is the uniform 404 and a failed decision the 503 before this runs, so neither reaches here. A Received, Processing, Rejected or
    /// Failed submission (a Rejected one has an invoice too, D-101) carries no id.</para>
    /// </summary>
    internal static InvoiceSubmissionView ExternalReadView(InvoiceSubmissionView shown, InvoiceSubmissionView decided) =>
        ExternalView(shown) with { OpenableInvoiceId = OpenableInvoiceOf(decided) };

    /// <summary>The invoice of an Accepted submission; null for every other status and for a submission with no invoice.</summary>
    internal static Guid? OpenableInvoiceOf(InvoiceSubmissionView view) =>
        view.Status == nameof(InvoiceSubmissionStatus.Accepted) && view.InvoiceId is { } id && id != Guid.Empty ? id : null;

    /// <summary>
    /// ebilling-r1 task 097f: which correcting submissions the external caller may be told, by the SAME rule that lets them see a submission
    /// at all (the single read's filter and the list): its firm is one of the caller's, they can read its core record, and the (a') decision
    /// (<see cref="VisibleSubmissionsAsync"/>, the one seam) keeps it. A decision that cannot be made names none (the caller treats the fault
    /// as "not named"; <see cref="InvoiceSubmissionService.WithReplacementNoteAsync"/> logs it).
    /// </summary>
    private static ReplacementReadGate ReplacementGate(
        ExternalInvoiceSubmissionScope scope, ExternalInvoiceSubmissionHiding? hideSubmissions, ILogger logger,
        ExternalInvoiceHiding? hideInvoices) =>
        async (replacements, ct) =>
        {
            var inScope = replacements
                .Where(r => r is { FirmId: { } firmId, CoreRecord: { } core }
                    && scope.FirmIds.Contains(firmId)
                    && scope.Principal.RightsOn(core.GrantRootType, core.RecordId).HasFlag(AccessRights.Read))
                .ToList();
            var visible = await VisibleSubmissionsAsync(scope.Principal, inScope, hideSubmissions, logger, ct, hideInvoices);
            return visible.Select(v => v.SubmissionId).ToHashSet();
        };

    /// <summary>
    /// ebilling-r1 task 098 review round 4b: the view an external caller is answered with. The submission's document link is read
    /// to decide the submission and is never returned to an external caller (no external client reads it).
    /// </summary>
    internal static InvoiceSubmissionView ExternalView(InvoiceSubmissionView view) => view with { DocumentId = null };

    /// <summary>The most record ids returned per kind (matters, projects, work assignments): the picker's own page is 200 rows per source.</summary>
    internal const int MaxFirmRecordsPerKind = 200;

    /// <summary>
    /// The most of the caller's readable records of one kind whose links are read (<c>GetReferencedOrganizationIdsAsync</c> reads 50 records per
    /// Dataverse request, so this bounds a call to 10 requests per kind however large the caller's access set is).
    /// </summary>
    internal const int MaxFirmRecordCandidatesPerKind = 500;

    /// <summary>
    /// The picker's link read (D-106): which of the caller's OWN readable matters, projects and work assignments the chosen firm is linked to.
    /// <para>
    /// <b>Scope.</b> The candidates are the caller's composed, Read-gated record sets on <see cref="CallerPrincipal"/> (the access model's
    /// post-veto answer, the same sets every other external read route scopes by), narrowed to the records the caller could submit on (Read and
    /// Create, the submit filter's own test), so a record the caller has no grant on is never read and never named, even when the firm is linked to
    /// it: the list is the INTERSECTION of "the caller can submit on it" and "the firm is one of its assigned law firms", never "every record of
    /// the firm". The firm itself was checked by the route filter against the caller's own ACTIVE memberships, and a
    /// systemuser was refused there, before anything is read.
    /// </para>
    /// <para>
    /// <b>Link.</b> The same definition the submit gate applies (<see cref="InvoiceSubmissionService.LinkOf"/>), batched. A record whose links
    /// could not be read is left out and <c>Partial</c> says so (fail closed).
    /// </para>
    /// <para>
    /// <b>Bounds.</b> At most <see cref="MaxFirmRecordCandidatesPerKind"/> readable records per kind are examined (in id order, so the answer is
    /// stable) and at most <see cref="MaxFirmRecordsPerKind"/> ids per kind are returned; either cut sets <c>Truncated</c>, so the list is never
    /// presented as complete when it is not.
    /// </para>
    /// </summary>
    private static async Task<IResult> FirmRecordsAsync(
        HttpContext http, ExternalParticipationService participations, CancellationToken ct)
    {
        if (Scope(http) is not { FirmId: { } firmId } scope)
        {
            return NoScope();
        }

        var principal = scope.Principal;
        var partial = false;
        var truncated = false;

        // Owner 2026-12-03 (#3159): for a workforce contact the route's ceiling holds only the part every kind shares, and each kind
        // is offered only when the role admits that kind's whole submit flow (WorkforceRoleCeilingGate.SubmitInvoiceFlowTo, the member
        // /me's canSubmitInvoice uses). A kind the role cannot submit to is left out, not refused, so a role that submits to projects
        // only can still pick a project. Nobody else is held to a ceiling (AdmitsAsync makes no role read for them); the role read is
        // the one the route's ceiling filter already made for the request.
        var privileges = WorkforceRoleCeilingGate.Applies(principal)
            ? http.RequestServices.GetRequiredService<IDataversePrivilegeChecker>()
            : null;

        async Task<bool> KindAdmittedAsync(InvoiceCoreRecordKind kind) =>
            privileges is null
            || await WorkforceRoleCeilingGate.AdmitsAsync(
                principal, privileges, WorkforceRoleCeilingGate.SubmitInvoiceFlowTo(new InvoiceCoreRecord(kind, Guid.Empty).EntityLogicalName), ct);

        async Task<IReadOnlyList<Guid>> LinkedAsync(InvoiceCoreRecordKind kind, IEnumerable<Guid> readable)
        {
            if (!await KindAdmittedAsync(kind))
            {
                return Array.Empty<Guid>(); // the role does not admit this kind's submit: never offered, never looked up
            }

            // Only records the caller could submit on (Read + Create, the submit filter's own test): a Read-only record would be offered and then refused.
            var rootType = new InvoiceCoreRecord(kind, Guid.Empty).GrantRootType;
            var candidates = readable
                .Where(id => id != Guid.Empty && principal.RightsOn(rootType, id).HasFlag(ExternalInvoiceSubmissionAuthorizationFilter.SubmitRights))
                .Distinct().Order().ToList();
            if (candidates.Count > MaxFirmRecordCandidatesPerKind)
            {
                truncated = true;
                candidates = candidates.GetRange(0, MaxFirmRecordCandidatesPerKind);
            }

            if (candidates.Count == 0)
            {
                return Array.Empty<Guid>();
            }

            IReadOnlyDictionary<Guid, ReferencedOrganizations> references;
            try
            {
                references = await participations.GetReferencedOrganizationIdsAsync(new InvoiceCoreRecord(kind, Guid.Empty).EntityLogicalName, candidates, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                partial = true; // none of this kind's links could be read: none is offered
                return Array.Empty<Guid>();
            }

            var linked = new List<Guid>();
            foreach (var id in candidates)
            {
                switch (InvoiceSubmissionService.LinkOf(references is not null && references.TryGetValue(id, out var record) ? record : null, firmId))
                {
                    case InvoiceFirmLink.Linked when linked.Count < MaxFirmRecordsPerKind:
                        linked.Add(id);
                        break;
                    case InvoiceFirmLink.Linked:
                        truncated = true;
                        break;
                    case InvoiceFirmLink.Unreadable:
                        partial = true;
                        break;
                }
            }

            return linked;
        }

        var matters = await LinkedAsync(InvoiceCoreRecordKind.Matter, principal.AccessibleMatterIds);
        var projects = await LinkedAsync(InvoiceCoreRecordKind.Project, principal.GetAccessibleProjectIds());
        var workAssignments = await LinkedAsync(InvoiceCoreRecordKind.WorkAssignment, principal.AccessibleWorkAssignmentIds);
        return Results.Ok(new ExternalInvoiceFirmRecords(firmId, matters, projects, workAssignments, partial, truncated));
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, InvoiceSubmissionService service,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceSubmissionHiding? hideSubmissions,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger,
        CancellationToken ct)
    {
        if (Scope(http) is not { } scope)
        {
            return NoScope();
        }

        var principal = scope.Principal;
        try
        {
            var views = await service.ListAsync(
                scope.FirmIds,
                principal.AccessibleMatterIds,
                principal.GetAccessibleProjectIds().ToList(),
                principal.AccessibleWorkAssignmentIds,
                ct);
            var visible = await VisibleSubmissionsAsync(principal, views, hideSubmissions, logger, ct, hideInvoices);
            // Task 097f (EB-D-180): the replaced-by-correction note on each visible Accepted submission whose invoice is Superseded.
            var shown = await service.WithReplacementNoteAsync(visible, ReplacementGate(scope, hideSubmissions, logger, hideInvoices), ct);
            return Results.Ok(shown.Select(ExternalView).ToList());
        }
        catch (SdapProblemException ex)
        {
            return InvoiceSubmissionHttp.ReadFault(ex);
        }
    }

    /// <summary>
    /// ebilling-r1 task 098 (model 9.1, (a')), review round 4b: THE decision of BOTH external submission reads (this list and the
    /// single read, <see cref="ExternalInvoiceSubmissionAuthorizationFilter"/>): the submissions of <paramref name="views"/> the
    /// caller may see, in order, decided in ONE call of the caller-aware seam (<see cref="ExternalInvoiceSubmissionHiding"/>:
    /// with an invoice, the invoice predicate; without one, the submission's own source). A withheld submission is omitted, never
    /// marked. No seam withholds every asked submission (fail closed; logged at Error, a registration defect). A failed read
    /// THROWS <see cref="InvoiceSubmissionService.ReadUnavailable"/> (EB-D-169: the routes answer a retryable 503, never 200
    /// <c>[]</c> and never the not-found 404); it never shows a row.
    /// <para>ebilling-r1 task 130-0 fix round 1 (uac-r2 parity condition): a submission also follows its invoice, as on the assistant
    /// plane. The invoices of the kept submissions are put to the caller-aware invoice seam (<paramref name="hideInvoices"/>,
    /// <see cref="ExternalInvoiceHiding"/>: a partner sees only invoices of its own firms) in ONE call, and a submission whose invoice
    /// is not visible is withheld. A submission with no invoice is unaffected. No seam withholds every submission with an invoice
    /// (fail closed); a faulted decision THROWS <see cref="InvoiceSubmissionService.ReadUnavailable"/>, as above (the single read
    /// reaches it only after its record check).</para>
    /// </summary>
    internal static async Task<IReadOnlyList<InvoiceSubmissionView>> VisibleSubmissionsAsync(
        CallerPrincipal principal, IReadOnlyList<InvoiceSubmissionView> views, ExternalInvoiceSubmissionHiding? hideSubmissions,
        ILogger logger, CancellationToken ct, ExternalInvoiceHiding? hideInvoices = null)
    {
        if (views.Count == 0)
            return views;

        if (hideSubmissions is null)
        {
            logger.LogError(
                "[EBILLING-SUBMIT] The submission decision (ExternalInvoiceSubmissionHiding) is not registered: {Count} submission(s) "
                + "withheld (fail closed).", views.Count);
            return Array.Empty<InvoiceSubmissionView>();
        }

        var decision = await hideSubmissions(principal, views, ct).ConfigureAwait(false);
        if (decision.AnyFaulted)
        {
            // EB-D-169: the decision could not be read. A retryable 503 for the whole page; no row is shown.
            throw InvoiceSubmissionService.ReadUnavailable();
        }

        var kept = views.Where(v => decision.IsVisible(v.SubmissionId)).ToList();
        if (kept.Count < views.Count)
        {
            logger.LogInformation(
                "[EBILLING-SUBMIT] {Withheld} of {Count} submission(s) withheld: decided by their invoice or their source ({Reasons}).",
                views.Count - kept.Count, views.Count, decision.HiddenSummary());
        }

        // Task 130-0 fix round 1: a submission also follows its invoice. Inline here, so this stays the ONE decision function of
        // both reads (ExternalInvoiceVisibilityGuardTests.TheSubmissionListAndRead_CallOneDecisionFunction).
        var invoices = kept.Select(v => v.InvoiceId).OfType<Guid>().Where(id => id != Guid.Empty).Distinct().ToList();
        if (invoices.Count == 0)
            return kept;
        if (hideInvoices is null)
        {
            logger.LogError(
                "[EBILLING-SUBMIT] The invoice decision (ExternalInvoiceHiding) is not registered: every submission with an invoice is withheld "
                + "(fail closed).");
            return kept.Where(v => v.InvoiceId is not { } id || id == Guid.Empty).ToList();
        }

        var invoiceDecision = await hideInvoices(principal, invoices, ct).ConfigureAwait(false);
        if (invoiceDecision.AnyFaulted) // task 130-0 fix round 3b: a whole-read fault or any invoice's own failed decision
        {
            // As the submission decision above: a retryable 503 for the whole page; no row is shown.
            throw InvoiceSubmissionService.ReadUnavailable();
        }

        var followed = kept.Where(v => v.InvoiceId is not { } id || id == Guid.Empty || invoiceDecision.IsVisible(id)).ToList();
        if (followed.Count < kept.Count)
        {
            logger.LogInformation(
                "[EBILLING-SUBMIT] {Withheld} of {Count} submission(s) withheld: their invoice is not visible to the caller ({Reasons}).",
                kept.Count - followed.Count, kept.Count, invoiceDecision.HiddenSummary());
        }

        return followed;
    }
}

/// <summary>
/// The body of <c>GET /api/v1/external/invoice-submissions/firm-records</c> (ebilling-r1 task 051, D-106): the ids, among the caller's own readable
/// records, that the named firm is linked to. <paramref name="Partial"/> is true when some record's links could not be read (those are left out).
/// <paramref name="Truncated"/> is true when the list was cut at its bound (too many readable records to examine, or more linked records than are
/// returned), so a linked record may be missing: a client must say so and never present the list as complete.
/// </summary>
public sealed record ExternalInvoiceFirmRecords(
    Guid FirmId, IReadOnlyList<Guid> Matters, IReadOnlyList<Guid> Projects, IReadOnlyList<Guid> WorkAssignments, bool Partial, bool Truncated);
