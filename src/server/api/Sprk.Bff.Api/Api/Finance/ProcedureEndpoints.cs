using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Api.Finance;

/// <summary>Create a version. Both dates are optional on a Draft (half-open: [from, to)).</summary>
public sealed record ProcedureVersionCreateBody(DateOnly? EffectiveFrom, DateOnly? EffectiveTo);

/// <summary>Change a version's dates. A null member is left as it is; <see cref="ClearEffectiveTo"/> makes the version open-ended.</summary>
public sealed record ProcedureVersionDatesBody(DateOnly? EffectiveFrom, DateOnly? EffectiveTo, bool ClearEffectiveTo = false);

/// <summary>Publish a version from this date (else the version's own effective-from).</summary>
public sealed record ProcedureVersionPublishBody(DateOnly? EffectiveFrom);

/// <summary>
/// The drafting job of a Procedure Version was queued (task 116). <see cref="StatusUrl"/> is the Procedure's rule set read: a finished run shows
/// the version's not-converted list there (an empty list is <c>[]</c>).
/// </summary>
public sealed record ProcedureVersionDraftAccepted(Guid ProcedureVersionId, Guid RuleSetId, Guid JobId, string StatusUrl);

/// <summary>
/// Task 196 (owner option A): the answer of <c>GET /api/finance/procedures/permissions</c>, the Procedures list's create flag. Always true: the
/// route's filter has already asked <see cref="BillingAdminAuthorization.CreateProcedure"/> (POST /api/finance/procedures's own declaration),
/// so a caller who may not create never reaches the handler and gets the filter's refusal, which the page reads as false.
/// </summary>
public sealed record ProcedureCreatePermission(bool CanCreate);

/// <summary>A Procedure Version's source file was stored (task 116): <see cref="FileId"/> is the new Stored File, now the version's one Servable file.</summary>
public sealed record ProcedureVersionFileStored(Guid ProcedureVersionId, Guid FileId);

/// <summary>
/// The Procedure and Procedure Version API (ebilling-r1 task 081, EB-D-148; procedure model 3.1, 5.1, 7.2, 8.2 and 15 answers 1-2), ADR-001
/// (Minimal API), ADR-008 (endpoint filters) and ADR-019 (ProblemDetails with a stable <c>errorCode</c>).
/// </summary>
/// <remarks>
/// <para><b>Authorization, in order.</b> Step 0 on the group (task 099): a flagged-external caller, a caller with no systemuser row and a
/// flag-read fault are refused before any read, reads included (Procedures are internal-only). Then each route's own
/// <c>AddFinanceAuthorizationFilter</c> (<see cref="BillingAdminAuthorization"/>, as the caller, fail closed): Create needs Create on
/// <c>sprk_procedure</c>; a read needs the caller's Read on the Procedure; every other route needs the caller's Write on the Procedure AND
/// the billing-admin marker (I-P5), plus the privilege of the policy table it writes. Then the eBilling flag (<c>RequireEbillingEnabled</c>,
/// ADR-018): the flag never replaces authorization. The writes then run as the BFF application user (I-P2 field security).</para>
/// <para><b>Refusal shapes.</b> 401 unauthenticated; 403 step 0 or <c>sdap.access.deny.*</c>; 503 <c>ebilling.disabled</c>; then, from the
/// service: 400 <c>procedure.invalid</c> / <c>procedure.firm_required</c> / <c>procedure.publish_invalid</c> with <c>errors</c>; 404
/// <c>procedure.not_found</c> / <c>procedure.version_not_found</c>; 409 <c>procedure.scope_locked</c>, <c>procedure.version_overlap</c>,
/// <c>procedure.retired</c>, <c>procedure.draft_exists</c>, <c>procedure.version_not_draft</c>, <c>procedure.version_not_editable</c>,
/// <c>procedure.concurrent_edit</c>, <c>procedure.version_conflict</c>, <c>procedure.ruleset_missing</c>, <c>ruleset.no_draft_version</c> or
/// the owner reason code; 422 <c>procedure.too_many_rules</c>; 500 <c>procedure.write_failed</c>.</para>
/// <para><b>Task 116 (model 5.3, 7.2).</b> POST <c>…/versions/{versionId}/draft</c> queues the drafting job (202) and answers 400
/// <c>procedure.not_billing</c>, 409 <c>procedure_version.not_draft</c> / <c>ruleset.already_drafted</c> / <c>procedure.retired</c> /
/// <c>procedure.ruleset_missing</c> / <c>ruleset.retired</c>, 422 <c>ruleset.source_missing</c>, 503 <c>ruleset.draft_not_queued</c>; a redraft
/// also 404 <c>ruleset.not_found</c> (no Read on the rule set), 409 <c>ruleset.drafting_in_progress</c> / <c>ruleset.redraft_scope_mismatch</c> /
/// <c>ruleset.draft_changed</c>, 422 <c>ruleset.redraft_too_large</c>, 503 <c>ruleset.redraft_outcome_unknown</c> / <c>ruleset.redraft_not_queued</c>. PUT
/// <c>…/versions/{versionId}/file</c> stores the version's source file (multipart, replacing the earlier one) and answers 400
/// <c>procedure_version.file_missing</c>, 409 <c>procedure_version.not_draft</c> / <c>procedure.retired</c> / the owner code, 413
/// <c>procedure_version.file_too_large</c>, 500 <c>procedure_version.file_write_failed</c>, 503 <c>stored_file.store_not_configured</c>. On both,
/// a version of another Procedure is the unknown-id 404 <c>procedure.version_not_found</c>.</para>
/// <para><b>ISS-074 (#4284).</b> A queued, unfinished drafting run holds the version's pending key; a running one holds its run lock. POST
/// <c>…/versions/{versionId}/publish</c> answers 409 <c>ruleset.drafting_in_progress</c> while either is held and 503
/// <c>ruleset.drafting_state_unknown</c> when the cache cannot confirm it, nothing written. <c>/draft</c> answers the same 409 while a run
/// is queued or a publish holds the lock, and the same 503 when the pending key cannot be recorded, nothing queued.</para>
/// </remarks>
public static class ProcedureEndpoints
{
    internal const string Route = "/api/finance/procedures";

    internal const string CodeDraftNotQueued = "ruleset.draft_not_queued";
    internal const string CodeFileTooLarge = "procedure_version.file_too_large";
    internal const string CodeFileMissing = "procedure_version.file_missing";
    internal const string CodeFileWriteFailed = "procedure_version.file_write_failed";

    public static IEndpointRouteBuilder MapProcedureEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route)
            .RequireAuthorization()
            .RequireInternalFinanceCaller() // step 0 on every /api/finance route (section 5.3, task 099), reads included
            .WithTags("Finance");

        group.MapPost("/", CreateProcedure)
            .AddFinanceAuthorizationFilter(_ => BillingAdminAuthorization.CreateProcedure())
            .RequireEbillingEnabled()
            .WithName("CreateProcedure")
            .WithSummary("Create a Procedure (Billing area, Active) with its one Draft rule set")
            .Produces<ProcedureView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 196 (owner option A): the list's create flag. The same declaration as POST / above, so the flag and the route agree by construction.
        group.MapGet("/permissions", GetCreatePermission)
            .AddFinanceAuthorizationFilter(_ => BillingAdminAuthorization.CreateProcedure())
            .RequireEbillingEnabled()
            .WithName("GetProcedureCreatePermission")
            .WithSummary("Whether the caller may create a Procedure (200 canCreate true; any refusal means no)")
            .Produces<ProcedureCreatePermission>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{procedureId:guid}", GetProcedure)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.ReadProcedure)
            .RequireEbillingEnabled()
            .WithName("GetProcedure")
            .WithSummary("A Procedure with its versions")
            .Produces<ProcedureView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPatch("/{procedureId:guid}", UpdateProcedure)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.WriteProcedure)
            .RequireEbillingEnabled()
            .WithName("UpdateProcedure")
            .WithSummary("Change a Procedure (Applies to and Firm lock once a version has been in force)")
            .Produces<ProcedureView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{procedureId:guid}/versions", CreateVersion)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.CreateProcedureVersion)
            .RequireEbillingEnabled()
            .RequireRateCardCreateOnARateCardProcedure() // a Rate card Procedure's copy-forward also creates cards
            .WithName("CreateProcedureVersion")
            .WithSummary("Create the next version as a Draft, copying the rules of the version before it")
            .Produces<ProcedureVersionCreated>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPatch("/{procedureId:guid}/versions/{versionId:guid}", ChangeVersionDates)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.WriteProcedure)
            .RequireEbillingEnabled()
            .WithName("ChangeProcedureVersionDates")
            .WithSummary("Change a Draft or Active version's dates (versions in force never overlap)")
            .Produces<ProcedureVersionView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{procedureId:guid}/versions/{versionId:guid}/publish", PublishVersion)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.PublishProcedureVersion)
            .RequireEbillingEnabled()
            .WithName("PublishProcedureVersion")
            .WithSummary("Publish a Draft version, superseding the previous one, in one transaction")
            .Produces<ProcedureVersionPublished>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 116 (model 5.3): start drafting a Draft version's rules from its source file (ADR-004 job). DraftRules() plus Write on the Procedure.
        group.MapPost("/{procedureId:guid}/versions/{versionId:guid}/draft", DraftVersionRules)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.DraftProcedureVersion)
            .RequireEbillingEnabled()
            .WithName("DraftProcedureVersionRules")
            .WithSummary("Start drafting a Draft version's rules from its source file (a background job)")
            .WithDescription(
                "Returns 202 with a Location (the Procedure's rule set read) once the job is queued. The job proposes rules from the closed list of " +
                "eleven billing rule types; each is validated before it is stored as a Proposed rule under this version, and text that cannot be " +
                "converted is listed on the version. 409 ruleset.already_drafted once a run has finished; 422 ruleset.source_missing unless the " +
                "version has exactly one servable source file.")
            .Produces<ProcedureVersionDraftAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 116 (model 3.2, 4.2, 4.3): store a Draft version's source file through the file store, replacing the earlier one. 081's write check.
        group.MapPut("/{procedureId:guid}/versions/{versionId:guid}/file", PutVersionFile)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.WriteProcedure)
            .RequireEbillingEnabled()
            .DisableAntiforgery() // multipart upload; auth is the JWT + the caller's rights, not a form token
            .Accepts<IFormFile>("multipart/form-data")
            // Fix round 1: the body cap of the submission routes (the configurable ceiling plus the envelope), above Kestrel's 30 MB default.
            .WithMetadata(new RequestSizeLimitAttribute(InvoiceSubmissionHttp.MaxRequestBodyBytes))
            .WithName("PutProcedureVersionFile")
            .WithSummary("Store a Draft version's source file (replaces the earlier one)")
            .Produces<ProcedureVersionFileStored>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{procedureId:guid}/versions/{versionId:guid}/retire", RetireVersion)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.WriteProcedure)
            .RequireEbillingEnabled()
            .WithName("RetireProcedureVersion")
            .WithSummary("Retire one version (its rules stay enabled; nothing is closed or re-checked)")
            .Produces<ProcedureVersionView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{procedureId:guid}/retire-preview", PreviewRetire)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.WriteProcedure)
            .RequireEbillingEnabled()
            .WithName("PreviewRetireProcedure")
            .WithSummary("The retire confirmation: the warning and how many open invoices the caller can see are affected (writes nothing)")
            .Produces<ProcedureRetirePreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{procedureId:guid}/retire", RetireProcedure)
            .AddFinanceAuthorizationFilter(BillingAdminAuthorization.RetireProcedure)
            .RequireEbillingEnabled()
            .WithName("RetireProcedure")
            .WithSummary("Retire the Procedure: every rule Off and their open findings closed PolicyRetired")
            .Produces<ProcedureRetired>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Handlers
    // ═══════════════════════════════════════════════════════════════════════════

    private static async Task<IResult> CreateProcedure(ProcedureCreateRequest body, ProcedureService service, HttpContext http, CancellationToken ct)
    {
        var outcome = await service.CreateAsync(body, CallerOid(http), ct);
        return outcome.Kind == RuleSetOutcomeKind.Done
            ? Results.Created($"{Route}/{outcome.Value!.Id}", outcome.Value)
            : Map(outcome, http);
    }

    /// <summary>
    /// Task 196 (owner option A): the Procedures list's create flag. The route's filter runs step 0 and then
    /// <see cref="BillingAdminAuthorization.CreateProcedure"/> as the caller, the declaration POST <c>/api/finance/procedures</c> uses, so reaching
    /// this handler means the caller may create: 200 <c>{ canCreate: true }</c>. A caller the filter refuses gets its 403 (a fault its
    /// <c>system_failure</c> 403), never a 200; the page treats any non-200 as false. Returns no record data.
    /// </summary>
    /// <remarks>§11: <i>Existing</i> — nothing returns the create right; the list reads through Xrm.WebApi. <i>Extension</i> — no read route
    /// covers it (<c>GET /{procedureId}</c> needs a Procedure the caller can read). <i>Cost of doing nothing</i> — the list cannot know whether
    /// to show New.</remarks>
    private static IResult GetCreatePermission() => Results.Ok(new ProcedureCreatePermission(true));

    /// <summary>
    /// A Procedure with its versions. Task 196 (B1, uac-r2 condition 2): once the service has found the Procedure (its 404 first), each
    /// version carries its Servable Procedure-source Stored File's id and name, read as the application through the file store's existing
    /// per-version read (<see cref="StoredFileService.ReadRowsForProcedureVersionAsync"/>, task 116), which re-checks the parent on every row.
    /// One read per version (that read takes one version id; a Procedure has few versions). A read fault fails the GET, as a Procedure read
    /// fault does: a null file would wrongly say the version has no document. ISS-074 (ontology-r1 point C): each Draft version also says
    /// whether drafting is queued or running (<see cref="DraftingInProgressAsync"/>, a read that takes no lock). Task 196 (owner option A): the
    /// answer carries the caller's write flags (<see cref="WithCallerPermissionsAsync"/>), only on a 200; a refusal carries none.
    /// </summary>
    private static async Task<IResult> GetProcedure(
        Guid procedureId, ProcedureService service, StoredFileService files, IIdempotencyService locks, RuleSetService ruleSets,
        AuthorizationService authorization, HttpContext http, ILogger<ProcedureService> logger, CancellationToken ct)
    {
        var outcome = await service.GetAsync(procedureId, ct);
        if (outcome.Kind != RuleSetOutcomeKind.Done)
        {
            return Map(outcome, http);
        }

        var versions = new List<ProcedureVersionView>(outcome.Value!.Versions.Count);
        foreach (var version in outcome.Value.Versions)
        {
            var rows = await files.ReadRowsForProcedureVersionAsync(version.Id, StoredFilePurpose.ProcedureSource, ct);
            var drafting = version.Status == "Draft" ? await DraftingInProgressAsync(locks, version.Id, ct) : null;
            versions.Add(WithSourceFile(version, rows) with { DraftingInProgress = drafting });
        }

        return Results.Ok(await WithCallerPermissionsAsync(
            await WithReadableRateCardsAsync(outcome.Value with { Versions = versions }, http), procedureId, files, ruleSets, authorization, http, logger, ct));
    }

    /// <summary>
    /// ISS-083 (uac-r2): <paramref name="view"/> with only the rate cards the caller may Read, saying whether any was left out. When that could
    /// not be told, no card is listed (null, as when they could not be read).
    /// </summary>
    private static async Task<ProcedureView> WithReadableRateCardsAsync(ProcedureView view, HttpContext http)
    {
        var ids = view.Versions.SelectMany(v => v.RateCards ?? []).Select(c => c.Id).ToArray();
        if (view.Versions.All(v => v.RateCards is null))
        {
            return view;
        }

        var readable = await RateCardImportEndpoints.ReadableCardsAsync(http, ids);
        return view with
        {
            RateCardsHidden = readable is null ? null : ids.Any(id => !readable.Contains(id)),
            Versions = view.Versions.Select(v => v with { RateCards = readable is null ? null : v.RateCards?.Where(c => readable.Contains(c.Id)).ToArray() }).ToArray(),
        };
    }

    /// <summary>The write flags of a Procedure, by the name of the route each stands for (<c>WithName</c>); the guard test holds this table
    /// to the mapped write routes, so a new write route without a flag fails. <c>CreateProcedure</c>'s flag is the list's <c>canCreate</c>
    /// (<see cref="ProcedureCreatePermission"/>).</summary>
    internal static readonly IReadOnlyDictionary<string, string> FlagOfWriteRoute = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["CreateProcedure"] = nameof(ProcedureCreatePermission.CanCreate), // GET /permissions, the same declaration
        ["UpdateProcedure"] = nameof(ProcedurePermissions.CanEdit),
        ["CreateProcedureVersion"] = nameof(ProcedurePermissions.CanAddVersion),
        ["ChangeProcedureVersionDates"] = nameof(ProcedurePermissions.CanChangeVersion),
        ["PublishProcedureVersion"] = nameof(ProcedurePermissions.CanPublish),
        ["DraftProcedureVersionRules"] = nameof(ProcedureVersionView.CanDraft),
        ["PutProcedureVersionFile"] = nameof(ProcedureVersionView.CanUploadFile),
        ["RetireProcedureVersion"] = nameof(ProcedurePermissions.CanRetireVersion),
        ["PreviewRetireProcedure"] = nameof(ProcedurePermissions.CanRetire), // a subset of the retire's checks (WriteProcedure)
        ["RetireProcedure"] = nameof(ProcedurePermissions.CanRetire),
    };

    /// <summary>
    /// Task 196 (owner option A; uac-r2 conditions 1-3): <paramref name="view"/> with the caller's write flags. Each flag is the route's OWN
    /// declaration (<see cref="BillingAdminAuthorization"/>), built over this GET's own request (the <c>procedureId</c> route value is the same)
    /// and asked as the caller through <see cref="FinanceAuthorizationFilter.EvaluateCheckForCallerAsync"/>, plus the record-level checks the
    /// route itself makes: the rate card privileges (<see cref="BillingAdminAuthorization.RateCardCopyForwardChecks"/>) on a Rate card
    /// Procedure's add-version; <see cref="CallerVersionRightsAsync"/> on each Draft version's upload and draft; and, for draft,
    /// <see cref="CallerRejectRightsRefusalAsync"/> (per Procedure, asked once). Two rounds, as
    /// <see cref="ProcedureAssignmentEndpoints.WritePermissionsForCallerAsync"/>: first the Record check on the Procedure, which every
    /// declaration starts with, so a caller who may not write it is asked nothing more; then every other distinct check once. Fail closed: a
    /// check denied, faulted or not answered gives false, and any fault here gives every flag false (the GET still answers 200), logged at
    /// Warning. A non-Draft version's two flags are false. Never throws except on a cancelled request.
    /// </summary>
    /// <remarks>§11: <i>Existing</i> — <see cref="ProcedureAssignmentEndpoints.WritePermissionsForCallerAsync"/> (task 084g), the flags of the
    /// core record writes. <i>Extension</i> — its flags are the assignment routes' declarations on a core record; these are the Procedure
    /// routes' own declarations and their in-handler version and rule set checks, so it is followed, not widened. <i>Cost of doing nothing</i> —
    /// the Procedures page shows writes to callers the routes refuse (owner option A, task 196).</remarks>
    internal static async Task<ProcedureView> WithCallerPermissionsAsync(
        ProcedureView view, Guid procedureId, StoredFileService files, RuleSetService ruleSets, AuthorizationService authorization,
        HttpContext http, ILogger logger, CancellationToken ct)
    {
        try
        {
            var context = new DefaultEndpointFilterInvocationContext(http);
            var write = Declared(BillingAdminAuthorization.WriteProcedure(context));
            var addVersion = Declared(BillingAdminAuthorization.CreateProcedureVersion(context));
            if (addVersion is not null && view.Type == nameof(ProcedureType.RateCard))
            {
                addVersion = addVersion.Concat(BillingAdminAuthorization.RateCardCopyForwardChecks()).ToArray();
            }

            var publish = Declared(BillingAdminAuthorization.PublishProcedureVersion(context));
            var retire = Declared(BillingAdminAuthorization.RetireProcedure(context));
            var draft = Declared(BillingAdminAuthorization.DraftProcedureVersion(context));
            var isRateCard = view.Type == nameof(ProcedureType.RateCard);
            var importCards = isRateCard ? Declared(RateCardImportEndpoints.ResolveImportTargets(context)) : null;
            var manageCards = isRateCard ? Declared(RateCardImportEndpoints.ResolveManageTargets(context)) : null;
            var all = new[] { write, addVersion, publish, retire, draft, importCards, manageCards };

            var filterLogger = http.RequestServices.GetService<ILogger<FinanceAuthorizationFilter>>();
            var verdicts = new Dictionary<FinanceAuthorizationCheck, FinanceCheckVerdict>();
            var records = all.OfType<IReadOnlyList<FinanceAuthorizationCheck>>().SelectMany(c => c).Where(c => c.Path == FinanceCheckPath.Record).Distinct().ToArray();
            foreach (var record in records)
            {
                verdicts[record] = await FinanceAuthorizationFilter.EvaluateCheckForCallerAsync(http, record, filterLogger, ct);
            }

            if (records.Length == 0 || verdicts.Values.Any(v => v != FinanceCheckVerdict.Allowed))
            {
                return NoPermissions(view);
            }

            var rest = all.OfType<IReadOnlyList<FinanceAuthorizationCheck>>().SelectMany(c => c).Where(c => !verdicts.ContainsKey(c)).Distinct().ToArray();
            // Known limit (as WritePermissionsForCallerAsync, uac-r2 084g fix round 1): these checks run concurrently on ONE HttpContext and its
            // request scope, safe only while every scoped service on the path stays safe for concurrent use and nothing writes HttpContext.Items.
            var answers = await Task.WhenAll(rest.Select(c => FinanceAuthorizationFilter.EvaluateCheckForCallerAsync(http, c, filterLogger, ct)));
            foreach (var (check, answer) in rest.Zip(answers))
            {
                verdicts[check] = answer;
            }

            bool Holds(IReadOnlyList<FinanceAuthorizationCheck>? checks) =>
                checks is { Count: > 0 } && checks.All(c => verdicts[c] == FinanceCheckVerdict.Allowed);

            var canUpload = Holds(write);
            var canDraft = Holds(draft);
            bool? rejectRights = null;
            var versions = new List<ProcedureVersionView>(view.Versions.Count);
            foreach (var version in view.Versions)
            {
                if (version.Status != "Draft" || !(canUpload || canDraft))
                {
                    versions.Add(version with { CanUploadFile = false, CanDraft = false });
                    continue;
                }

                var versionRights = (await CallerVersionRightsAsync(files, version.Id, VersionNotFoundForFile, http, logger, ct)).Refusal is null;
                if (versionRights && canDraft && rejectRights is null)
                {
                    rejectRights = (await CallerRejectRightsRefusalAsync(procedureId, ruleSets, authorization, http, logger, ct)).Refusal is null;
                }

                versions.Add(version with
                {
                    CanUploadFile = canUpload && versionRights,
                    CanDraft = canDraft && versionRights && rejectRights == true,
                });
            }

            return view with
            {
                Versions = versions,
                Permissions = new ProcedurePermissions(
                    CanEdit: Holds(write), CanChangeVersion: Holds(write), CanRetireVersion: Holds(write), CanAddVersion: Holds(addVersion),
                    CanPublish: Holds(publish), CanRetire: Holds(retire),
                    // The card routes ask their table privileges, then Write on the Procedure (the declaration "write" starts with).
                    CanImportRateCards: Holds(write) && Holds(importCards), CanManageRateCards: Holds(write) && Holds(manageCards)),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Procedure {ProcedureId}: the caller's write permissions could not be computed; every flag is false", procedureId);
            return NoPermissions(view);
        }
    }

    /// <summary>A declaration's checks, or null when it rejects or names none (the filter would refuse: the flag is false).</summary>
    private static IReadOnlyList<FinanceAuthorizationCheck>? Declared(FinanceAuthorizationTargets targets) =>
        targets.Rejection is null && targets.Checks.Count > 0 ? targets.Checks : null;

    private static ProcedureView NoPermissions(ProcedureView view) => view with
    {
        Versions = view.Versions.Select(v => v with { CanUploadFile = false, CanDraft = false }).ToArray(),
        Permissions = ProcedurePermissions.None,
    };

    /// <summary>
    /// ISS-074 (ontology-r1 point C): the state publish refuses on, read without taking anything (<see cref="IIdempotencyService.IsProcessingLockHeldAsync"/>):
    /// true when the version's pending key or run lock is held, false when neither is, null when a read faulted and neither read said held.
    /// </summary>
    internal static async Task<bool?> DraftingInProgressAsync(IIdempotencyService locks, Guid versionId, CancellationToken ct)
    {
        var pending = await locks.IsProcessingLockHeldAsync(BillingRuleDraftJobHandler.PendingKeyFor(versionId), ct);
        var running = await locks.IsProcessingLockHeldAsync(BillingRuleDraftJobHandler.LockKeyFor(versionId), ct);
        return pending == true || running == true ? true
            : pending is null || running is null ? null
            : false;
    }

    /// <summary>
    /// Task 196 (B1): <paramref name="version"/> with its source file: of <paramref name="rows"/>, only a Servable Procedure-source row whose
    /// parent is THIS version (never another version's row, whatever the read returned), the newest by <c>createdon</c> when there are two;
    /// none leaves both fields null.
    /// </summary>
    internal static ProcedureVersionView WithSourceFile(ProcedureVersionView version, IReadOnlyList<StoredFileRow> rows)
    {
        var file = rows
            .Where(r => r.Purpose == StoredFilePurpose.ProcedureSource && r.Status == StoredFileStatus.Servable
                && r.Parent is { Kind: StoredFileParentKind.ProcedureVersion } p && p.Id == version.Id)
            .OrderByDescending(r => r.CreatedOn ?? DateTime.MinValue)
            .FirstOrDefault();
        return version with { FileId = file?.FileId, FileName = file?.Name };
    }

    private static async Task<IResult> UpdateProcedure(
        Guid procedureId, ProcedureUpdateRequest body, ProcedureService service, HttpContext http, CancellationToken ct) =>
        Map(await service.UpdateAsync(procedureId, body, ct), http);

    internal static async Task<IResult> CreateVersion(
        Guid procedureId, ProcedureVersionCreateBody? body, ProcedureService service, HttpContext http, CancellationToken ct)
    {
        // The Procedure type the privilege filter checked; the service refuses 409 if the Procedure reads as a Rate card now and the check
        // covered another type. No record of the check is a fault.
        if (!http.Items.TryGetValue(BillingAdminAuthorization.CheckedProcedureTypeItem, out var checkedItem) || checkedItem is not ProcedureType checkedType)
        {
            return ProblemDetailsHelper.Forbidden(FinanceAuthorizationFilter.SystemFailureReasonCode, traceId: http.TraceIdentifier);
        }

        var outcome = await service.CreateVersionAsync(procedureId, body?.EffectiveFrom, body?.EffectiveTo, CallerOid(http), checkedType, ct);
        return outcome.Kind == RuleSetOutcomeKind.Done
            ? Results.Created($"{Route}/{procedureId}", outcome.Value)
            : Map(outcome, http);
    }

    private static async Task<IResult> ChangeVersionDates(
        Guid procedureId, Guid versionId, ProcedureVersionDatesBody body, ProcedureService service, HttpContext http, CancellationToken ct)
    {
        var (person, refusal) = await CallerPersonAsync(http, ct);
        return refusal
            ?? Map(await service.ChangeDatesAsync(procedureId, versionId, body.EffectiveFrom, body.EffectiveTo, body.ClearEffectiveTo, person, ct), http);
    }

    private static async Task<IResult> RetireVersion(Guid procedureId, Guid versionId, ProcedureService service, HttpContext http, CancellationToken ct)
    {
        var (person, refusal) = await CallerPersonAsync(http, ct);
        return refusal ?? Map(await service.RetireVersionAsync(procedureId, versionId, person, ct), http);
    }

    internal static async Task<IResult> DraftVersionRules(
        Guid procedureId, Guid versionId, RuleSetService ruleSets, JobSubmissionService jobs, StoredFileService files,
        AuthorizationService authorization, IIdempotencyService locks, HttpContext http, ILogger<RuleSetService> logger, CancellationToken ct)
    {
        // The source, the version's state and a finished run are decided here, so the admin hears 404 / 409 / 422 now, not from a dead-lettered job.
        // Fix round 1: the route checks the caller's rights on the version before its other answers (an unknown version first, then those rights).
        // Fix round 2: the rights are asked for every id, an unknown one too, before the version is read, so both answers take the same path.
        // Fix round 3: the probe answers no rights for an unknown id too, so its no-Read 404 is returned before the version is read: an
        // unknown id and an unreadable version make the same reads. Only Read without Write (403) waits for the version read below, so a
        // version under another Procedure still answers 404.
        // Fix round 4 (K1): a probe FAULT is returned now too (403 system_failure), before the version is read, so during a fault every id,
        // known or not, gets the same answer from the same reads. Only Read without Write (a real answer) waits for the version read.
        var (denied, answerNow) = await CallerVersionRightsAsync(files, versionId, VersionNotFoundForDraft, http, logger, ct);
        if (answerNow)
        {
            return denied!;
        }

        // Fix round 5 (EB-D-216a): a redraft takes the drafts it supersedes out of review, so the caller must hold what a REJECT of them needs,
        // asked as the caller and before anything about the version's drafts is read (rights, then reads, then the transaction). The
        // privileges are DecideRule()'s, on the route's declaration; here, through the reject route's own calls, Read on the Procedure's rule
        // set (the version's uniform 404, its record too when it is record-scoped) and Write on that set's Procedure. Row-level rights on
        // draft rows are not the gate; the redraft asks the reject rights as the caller (EB-D-216a).
        var checkedRuleSet = await CallerRejectRightsRefusalAsync(procedureId, ruleSets, authorization, http, logger, ct);
        if (checkedRuleSet.Refusal is { } refused)
        {
            return refused;
        }

        var found = await ruleSets.GetDraftSourceAsync(procedureId, versionId, ct);
        if (found.Kind != RuleSetOutcomeKind.Done && found.StatusCode == StatusCodes.Status404NotFound)
        {
            return Map(found, http);
        }

        if (denied is not null)
        {
            return denied;
        }

        if (DraftSourceRefusal(found, checkedRuleSet.RuleSetId, versionId, http, logger) is { } sourceRefused)
        {
            return sourceRefused;
        }

        // ISS-074 (#4284; ontology-r1 condition A): this side's own key FIRST, then the other side's. The pending key says "a run is queued and
        // unfinished"; publish refuses while it is held. It is taken under the job's owner before the job is sent, so there is no window
        // between the queueing and the key, and only that job (or this route, when it queues nothing) releases it.
        var jobId = Guid.NewGuid();
        var pendingKey = BillingRuleDraftJobHandler.PendingKeyFor(versionId);
        var pendingOwner = BillingRuleDraftJobHandler.PendingOwnerFor(jobId);
        bool pendingTaken;
        try
        {
            // Taken for minutes and renewed below to its full length: a take that landed without its answer has no job behind it, and nobody
            // else could release it.
            pendingTaken = await locks.TryAcquireProcessingLockAsync(pendingKey, pendingOwner, RedraftLockDuration, ct);
        }
        catch (ProcessingLockUnavailableException ex)
        {
            logger.LogWarning(ex, "Procedure Version {ProcedureVersionId}: the drafting state could not be recorded; nothing was queued ({ReasonCode})",
                versionId, CodeDraftingStateUnknown);
            return DraftingStateUnknown("The drafting state could not be recorded. Nothing was queued; try again shortly.");
        }

        if (!pendingTaken)
        {
            logger.LogWarning("Procedure Version {ProcedureVersionId}: a drafting run is already queued; the draft was refused", versionId);
            return DraftingInProgress("Rules are already being drafted for this Procedure Version. Nothing was changed; try again when that run has finished.");
        }

        var queued = false;
        try
        {
            // The renewal reads the key back, so a key the store lost cannot leave publish blind to the queued run.
            if (!await locks.RenewProcessingLockAsync(pendingKey, pendingOwner, BillingRuleDraftJobHandler.PendingKeyDuration, ct))
            {
                logger.LogWarning("Procedure Version {ProcedureVersionId}: the drafting state could not be recorded; nothing was queued ({ReasonCode})",
                    versionId, CodeDraftingStateUnknown);
                return DraftingStateUnknown("The drafting state could not be recorded. Nothing was queued; try again shortly.");
            }

            // Fix round 5 (F2, fix b): the plan, the deactivation and the queueing run under the drafting job's own per-version lock (the same
            // key and store), so a run still storing its rules (its marker not yet written) cannot have part of its output deactivated under
            // it. ISS-074: publish holds the same lock through its write, so a /draft during a publish is refused here.
            var lockKey = BillingRuleDraftJobHandler.LockKeyFor(versionId);
            var lockOwner = $"redraft:{Guid.NewGuid():N}";
            if (!await locks.TryAcquireProcessingLockAsync(lockKey, lockOwner, RedraftLockDuration, ct))
            {
                logger.LogWarning("Procedure Version {ProcedureVersionId}: a drafting run or a publish holds the version's lock; the draft was refused", versionId);
                return DraftingInProgress("Rules are being drafted for this Procedure Version right now. Nothing was changed; try again when that run has finished.");
            }

            try
            {
                // Read it back as publish does. A read-back that is not confirmed (another owner now holds the key, or the store faulted) is not told apart
                // here, so it answers publish's mapping: 503 CodeDraftingStateUnknown, nothing queued; the finally blocks release both keys.
                if (!await locks.RenewProcessingLockAsync(lockKey, lockOwner, RedraftLockDuration, ct))
                {
                    logger.LogWarning("Procedure Version {ProcedureVersionId}: the drafting run lock could not be confirmed; nothing was queued ({ReasonCode})",
                        versionId, CodeDraftingStateUnknown);
                    return DraftingStateUnknown("Whether rules are still being drafted for this Procedure Version could not be checked. Nothing was queued; try again shortly.");
                }

                // ISS-074 (ontology-r1 condition A): re-read under both keys, so a version published since the read above is not queued.
                var current = await ruleSets.GetDraftSourceAsync(procedureId, versionId, ct);
                if (DraftSourceRefusal(current, checkedRuleSet.RuleSetId, versionId, http, logger) is { } nowRefused)
                {
                    return nowRefused;
                }

                var result = await PlanDeactivateAndQueueAsync(
                    procedureId, versionId, jobId, current.Value!, checkedRuleSet.RuleSetId!.Value, ruleSets, jobs, http, logger, ct);
                queued = result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status202Accepted };
                return result;
            }
            finally
            {
                await locks.ReleaseProcessingLockAsync(lockKey, lockOwner, CancellationToken.None);
            }
        }
        catch (ProcessingLockUnavailableException ex)
        {
            // Only the run lock's take above can throw it: nothing was read about the drafts, changed or queued.
            logger.LogWarning(ex, "Procedure Version {ProcedureVersionId}: the drafting run lock could not be asked for; nothing was queued ({ReasonCode})",
                versionId, CodeDraftingStateUnknown);
            return DraftingStateUnknown("Whether rules are still being drafted for this Procedure Version could not be checked. Nothing was queued; try again shortly.");
        }
        finally
        {
            if (!queued)
            {
                // Nothing was queued (a refusal, a queue fault, a cancellation): the key is this route's to release, owner-checked.
                await locks.ReleaseProcessingLockAsync(pendingKey, pendingOwner, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// The source read's refusals, in the order the route has always answered them: the read's own refusal, a version already drafted (409
    /// <c>ruleset.already_drafted</c>), and (fix round 5, EB-D-216a item 3) a version whose rule set is not the one the rights were checked on.
    /// </summary>
    private static IResult? DraftSourceRefusal(
        RuleSetOutcome<DraftSource> found, Guid? checkedRuleSetId, Guid versionId, HttpContext http, ILogger logger)
    {
        if (found.Kind != RuleSetOutcomeKind.Done)
        {
            return Map(found, http);
        }

        var source = found.Value!;
        if (source.AlreadyDrafted)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict, detail: "Rules have already been drafted for this Procedure Version.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = RuleSetService.CodeAlreadyDrafted });
        }

        return checkedRuleSetId != source.RuleSetId
            ? ScopeMismatch(versionId, source.RuleSetId, "the version's rule set is not the one the rights were checked on", http, logger)
            : null;
    }

    private static IResult DraftingInProgress(string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = CodeDraftingInProgress });

    private static IResult DraftingStateUnknown(string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = CodeDraftingStateUnknown });

    /// <summary>ISS-074 (#4284): publish refused while a drafting run is queued or running (409 <see cref="CodeDraftingInProgress"/>).</summary>
    internal const string PublishWhileDraftingDetail =
        "Rules are still being drafted for this Procedure Version. Nothing was published; publish when drafting has finished.";

    /// <summary>ISS-074 (#4284): the drafting state of the version could not be read or recorded (a cache fault); nothing was written (503).</summary>
    internal const string CodeDraftingStateUnknown = "ruleset.drafting_state_unknown";

    /// <summary>ISS-074: how long publish holds the version's run lock at most: a few reads and one transaction, as <see cref="RedraftLockDuration"/>.</summary>
    internal static readonly TimeSpan PublishLockDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// ISS-074 (#4284): publish under the version's drafting run lock, refused while a run is queued or running. Runs inside the handler,
    /// so step 0, the billing-admin filter and the caller's Write on the Procedure have all answered first (uac-r2 condition 1): only an
    /// authorized caller can hear the 409 or the 503. In this order (ontology-r1 condition A, uac-r2 condition 4): take the run lock
    /// (<see cref="BillingRuleDraftJobHandler.LockKeyFor"/>, this publish's own owner) FIRST, then read the pending key
    /// (<see cref="BillingRuleDraftJobHandler.PendingKeyFor"/>) without taking it (<see cref="IIdempotencyService.IsProcessingLockHeldAsync"/>).
    /// Either held: 409 <see cref="CodeDraftingInProgress"/>, nothing written. The run lock is read back with
    /// <see cref="IIdempotencyService.RenewProcessingLockAsync"/>; the take or the pending read getting no answer, or the read-back not
    /// confirmed, is 503 <see cref="CodeDraftingStateUnknown"/>, nothing written. The run lock is held through the publish write and released (owner-checked,
    /// never on the request's token) on every exit path. Before any of that, the version must be under this Procedure (review of c904322c37):
    /// a version that is not is the service's uniform 404 with no lock taken, so a caller with publish rights on one Procedure can never hold
    /// (or hear about) the run lock of another Procedure's version. Membership never changes, so the read opens no time-of-check gap.
    /// </summary>
    /// <remarks>Placed in the route, as the <c>/draft</c> route's lock is: <see cref="ProcedureService"/> holds no lock store, and the
    /// handler is the first point after the authorization filters. The read-only <see cref="IIdempotencyService.IsProcessingLockHeldAsync"/>
    /// (task 196, its §11 answers on the member) is shared with the GET's drafting flag.</remarks>
    private static async Task<IResult> PublishVersion(
        Guid procedureId, Guid versionId, ProcedureVersionPublishBody? body, ProcedureService service, IIdempotencyService locks,
        HttpContext http, ILogger<ProcedureService> logger, CancellationToken ct)
    {
        // The version under THIS Procedure first, before any lock: every outcome that is not Done (404 not a member, 409 not a Draft or retired) is answered here, so a cache fault cannot turn it into a 503.
        var member = await service.GetDraftVersionForFileAsync(procedureId, versionId, ct);
        if (member.Kind != RuleSetOutcomeKind.Done)
        {
            return Map(member, http);
        }

        var (person, refusal) = await CallerPersonAsync(http, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        var owner = $"publish:{Guid.NewGuid():N}";
        var runKey = BillingRuleDraftJobHandler.LockKeyFor(versionId);
        var runLockTaken = false;
        try
        {
            runLockTaken = await locks.TryAcquireProcessingLockAsync(runKey, owner, PublishLockDuration, ct);
            if (!runLockTaken)
            {
                logger.LogWarning("Procedure Version {ProcedureVersionId}: a drafting run holds the version's lock; the publish was refused", versionId);
                return DraftingInProgress(PublishWhileDraftingDetail);
            }

            if (!await locks.RenewProcessingLockAsync(runKey, owner, PublishLockDuration, ct))
            {
                logger.LogWarning("Procedure Version {ProcedureVersionId}: the drafting run lock could not be confirmed; the publish was refused ({ReasonCode})",
                    versionId, CodeDraftingStateUnknown);
                return DraftingStateUnknown("Whether rules are still being drafted for this Procedure Version could not be checked. Nothing was published; try again shortly.");
            }

            // The pending key is only read, never taken: a /draft that takes it after this read is then refused by the run lock held here.
            var pending = await locks.IsProcessingLockHeldAsync(BillingRuleDraftJobHandler.PendingKeyFor(versionId), ct);
            if (pending == true)
            {
                logger.LogWarning("Procedure Version {ProcedureVersionId}: a drafting run is queued; the publish was refused", versionId);
                return DraftingInProgress(PublishWhileDraftingDetail);
            }

            if (pending is null)
            {
                logger.LogWarning("Procedure Version {ProcedureVersionId}: the drafting pending key could not be confirmed; the publish was refused ({ReasonCode})",
                    versionId, CodeDraftingStateUnknown);
                return DraftingStateUnknown("Whether rules are still being drafted for this Procedure Version could not be checked. Nothing was published; try again shortly.");
            }

            var published = await service.PublishVersionAsync(procedureId, versionId, body?.EffectiveFrom, person, ct);
            if (published.CardDetail is { } fromCards)
            {
                return Results.Problem(
                    statusCode: published.StatusCode, detail: await RateCardImportEndpoints.DetailForAsync(http, published.Detail!, fromCards),
                    extensions: new Dictionary<string, object?> { ["errorCode"] = published.ErrorCode });
            }

            return Map(published, http);
        }
        catch (ProcessingLockUnavailableException ex)
        {
            // Only the run lock's take above can throw it: nothing was published.
            logger.LogWarning(ex, "Procedure Version {ProcedureVersionId}: the drafting run lock could not be asked for; the publish was refused ({ReasonCode})",
                versionId, CodeDraftingStateUnknown);
            return DraftingStateUnknown("Whether rules are still being drafted for this Procedure Version could not be checked. Nothing was published; try again shortly.");
        }
        finally
        {
            if (runLockTaken)
            {
                await locks.ReleaseProcessingLockAsync(runKey, owner, CancellationToken.None);
            }
        }
    }

    /// <summary>How long the redraft holds the drafting job's per-version lock at most: a few reads and one transaction, far below the job's own.</summary>
    internal static readonly TimeSpan RedraftLockDuration = TimeSpan.FromMinutes(5);

    /// <summary>Fix round 5 (F2): a drafting run holds the version's lock (409); nothing was read about its drafts or changed.</summary>
    internal const string CodeDraftingInProgress = "ruleset.drafting_in_progress";

    /// <summary>Fix round 5 (EB-D-216a): a draft the redraft would supersede is outside the rule set or Procedure Version it checked (409).</summary>
    internal const string CodeRedraftScopeMismatch = "ruleset.redraft_scope_mismatch";

    /// <summary>Fix round 5 (uac-r2 addition 3): the earlier drafts were deactivated, but the drafting job could not be queued (503).</summary>
    internal const string CodeRedraftNotQueued = "ruleset.redraft_not_queued";

    /// <summary>
    /// The redraft's writes, under the job's lock (fix rounds 4 and 5): plan the superseded drafts (only those made before the current source
    /// file); refuse the whole call if any of them lies outside the checked rule set or this Procedure Version; deactivate them all or none, as
    /// the application; then queue the run. Once the deactivation has been sent, the queueing runs on <see cref="CancellationToken.None"/>, so a
    /// client that disconnects never leaves inactive drafts with no run queued; a queue failure after it answers 503
    /// <see cref="CodeRedraftNotQueued"/> (a retry plans nothing and queues the run).
    /// </summary>
    private static async Task<IResult> PlanDeactivateAndQueueAsync(
        Guid procedureId, Guid versionId, Guid jobId, DraftSource source, Guid checkedRuleSetId, RuleSetService ruleSets, JobSubmissionService jobs,
        HttpContext http, ILogger logger, CancellationToken ct)
    {
        var plan = await ruleSets.PlanRedraftAsync(versionId, source.FileId, ct);
        if (plan.Kind != RuleSetOutcomeKind.Done)
        {
            return Map(plan, http);
        }

        // Every superseded draft is the checked rule set's, under this version (so under the route's Procedure, which GetDraftSourceAsync
        // confirmed). By construction they all are; a draft that is not refuses the whole call before anything is written.
        if (plan.Value!.Drafts.FirstOrDefault(d => d.RuleSetId != checkedRuleSetId || d.ProcedureVersionIds.Any(v => v != versionId)) is { } outside)
        {
            return ScopeMismatch(versionId, outside.RuleSetId,
                $"superseded draft {outside.PolicyId} is outside rule set {checkedRuleSetId} or Procedure Version {versionId} (Procedure {procedureId})", http, logger);
        }

        var deactivatedAny = false;
        if (plan.Value.Drafts.Count > 0)
        {
            var deactivated = await ruleSets.DeactivateSupersededDraftsAsync(versionId, plan.Value, ct);
            if (deactivated.Kind != RuleSetOutcomeKind.Done)
            {
                return Map(deactivated, http);
            }

            deactivatedAny = true;
        }

        var statusUrl = $"{RuleSetEndpoints.Route}/{source.RuleSetId}";
        try
        {
            await jobs.SubmitJobAsync(
                BillingRuleDraftJobHandler.BuildJob(jobId, versionId, CallerOid(http), http.TraceIdentifier), deactivatedAny ? CancellationToken.None : ct);
        }
        catch (Exception ex) when (deactivatedAny || ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Procedure Version {ProcedureVersionId}: the drafting job could not be queued ({ExceptionType}); earlier drafts deactivated: {Deactivated}",
                versionId, ex.GetType().Name, deactivatedAny);
            return deactivatedAny
                ? Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    detail: "The earlier drafts of this version were already replaced, but the drafting run could not be queued. Start drafting again to queue it.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = CodeRedraftNotQueued })
                : Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable, detail: "The drafting job could not be queued. Try again shortly.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = CodeDraftNotQueued });
        }

        logger.LogInformation("Procedure Version {ProcedureVersionId}: drafting job {JobId} queued", versionId, jobId);
        return Results.Accepted(statusUrl, new ProcedureVersionDraftAccepted(versionId, source.RuleSetId, jobId, statusUrl));
    }

    private static IResult ScopeMismatch(Guid versionId, Guid ruleSetId, string why, HttpContext http, ILogger logger)
    {
        logger.LogError("Procedure Version {ProcedureVersionId}: {ReasonCode}: {Why} (rule set {RuleSetId}); nothing was changed",
            versionId, CodeRedraftScopeMismatch, why, ruleSetId);
        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            detail: "An earlier draft of this version does not belong to its Procedure's rule set. Nothing was changed; contact support.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = CodeRedraftScopeMismatch });
    }

    /// <summary>
    /// Fix round 5 (EB-D-216a): the reject route's rights on the route Procedure's rule set, as the caller, before any draft state is read:
    /// <see cref="RuleSetEndpoints.CallerAccessToTheRuleSetRefusalAsync"/> (Read on the set, the uniform 404; its record too when record-scoped)
    /// and <see cref="BillingAdminAuthorization.CallerRightsOnTheRuleSetsProcedureRefusalAsync"/> (Write on the set's Procedure). The set is
    /// found app-only from the Procedure; a Procedure with no rule set has nothing to supersede and is answered by the source read (409
    /// <c>procedure.ruleset_missing</c>), so its rule set id is null. A fault finding the set is 403 <c>system_failure</c>.
    /// </summary>
    private static async Task<(Guid? RuleSetId, IResult? Refusal)> CallerRejectRightsRefusalAsync(
        Guid procedureId, RuleSetService ruleSets, AuthorizationService authorization, HttpContext http, ILogger logger, CancellationToken ct)
    {
        Guid? ruleSetId;
        try
        {
            ruleSetId = await ruleSets.ProcedureRuleSetIdAsync(procedureId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Procedure {ProcedureId}: its rule set could not be read for the redraft's rights; denying (fail closed)", procedureId);
            return (null, ProblemDetailsHelper.Forbidden(FinanceAuthorizationFilter.SystemFailureReasonCode, traceId: http.TraceIdentifier));
        }

        if (ruleSetId is not { } id)
        {
            return (null, null);
        }

        // Fix round 6 (NFR-01): the id in this URL is the VERSION's, so the set's uniform 404 is answered as the missing-version body (the
        // same bytes as an unknown version id); the set check logs its own line as before.
        var access = await RuleSetEndpoints.CallerAccessToTheRuleSetRefusalAsync(http, id, ruleSets, authorization, logger, ct);
        if (access is IStatusCodeHttpResult { StatusCode: StatusCodes.Status404NotFound })
        {
            return (id, VersionNotFound(VersionNotFoundForDraft, http));
        }

        var refusal = access
            ?? await BillingAdminAuthorization.CallerRightsOnTheRuleSetsProcedureRefusalAsync(http, id, "write", ruleSets, authorization, logger, ct);
        return (id, refusal);
    }

    /// <summary>
    /// In this order: the caller's Read on the version (no Read is the unknown-id 404, no answer 403 <c>system_failure</c>, for every id alike),
    /// the version under this Procedure (that same 404), the caller's Write on its Procedure (403; ISS-082; asked only for a version the caller
    /// can read, whose Procedure is read first, so its no answer, also 403 <c>system_failure</c>, comes only for such a version), the version's state (409), then the size (Content-Length before the body is buffered, the server's cap while it
    /// is read, the file's own length after). A drafted version's drafted state is reset before anything is staged (owner ruling 2026-11-10:
    /// a new file makes the version draftable again); if that fails, nothing is stored. The bytes go through
    /// <see cref="StoredFileService.ReplaceForCallerAsync"/> (step 0, the caller's right to change the version again, owner, stage, row, flip, the
    /// version re-read, then the earlier file Removed).
    /// </summary>
    internal static async Task<IResult> PutVersionFile(
        Guid procedureId, Guid versionId, ProcedureService procedures, StoredFileService files, IOptionsMonitor<EbillingOptions> ebilling,
        HttpContext http, ILogger<StoredFileService> logger, CancellationToken ct)
    {
        // Fix round 2: the caller's rights on the version are asked for every id (an unknown one too) before the version is read. ISS-082: no
        // Read and no answer are returned now, as /draft returns them, so a fault cannot tell a known id from an unknown one.
        var (denied, answerNow) = await CallerVersionRightsAsync(files, versionId, VersionNotFoundForFile, http, logger, ct);
        if (answerNow)
        {
            return denied!;
        }

        var target = await procedures.GetDraftVersionForFileAsync(procedureId, versionId, ct);
        if (target.Kind != RuleSetOutcomeKind.Done && target.StatusCode == StatusCodes.Status404NotFound)
        {
            return Map(target, http);
        }

        if (denied is not null)
        {
            return denied;
        }

        if (target.Kind != RuleSetOutcomeKind.Done)
        {
            return Map(target, http);
        }

        var request = http.Request;
        var maxMb = ebilling.CurrentValue.MaxSubmissionFileSizeMb;
        var maxBytes = (long)maxMb * 1024 * 1024;
        if (request.ContentLength > maxBytes + (1024 * 1024))
        {
            return FileTooLarge(maxMb);
        }

        // A chunked body has no Content-Length: the server stops reading it at the configured limit (the 413 below).
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap)
        {
            cap.MaxRequestBodySize = maxBytes + (1024 * 1024);
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return FileTooLarge(maxMb);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
        {
            return FileMissing("The request body is not valid multipart/form-data.");
        }
        catch (IOException ex) when (!ct.IsCancellationRequested && ex is not Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            // ISS-043: a truncated multipart body or part headers, or a body that is not multipart under a multipart content type, ends the
            // parser's stream early with an IOException. It is a client error too (the 400 above), unless the client abandoned the request
            // (its token is cancelled) or reset the connection (ConnectionResetException): those pass through like the cancellation they are,
            // never a 400 logged at Error. Fix round 1 (F1): the same IOException type is a server-side temp-disk fault when the parser
            // buffers a file part over 64 KB, so the 400 is logged at Warning with the exception type and HResult only (never the message,
            // which can echo request content).
            logger.LogWarning(
                "A multipart request body could not be read ({ExceptionType}, HResult 0x{HResult:X8}); answered 400.", ex.GetType().Name, ex.HResult);
            return FileMissing("The request body is not valid multipart/form-data.");
        }

        var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
        if (file is null || file.Length == 0)
        {
            return FileMissing("The source file is missing or empty.");
        }

        if (file.Length > maxBytes)
        {
            return FileTooLarge(maxMb);
        }

        // The stored media type is derived from the name, never the client's claimed Content-Type (RuleSetService.MimeTypeOf).
        var fileName = Path.GetFileName(file.FileName);
        var mediaType = RuleSetService.MimeTypeOf(fileName);
        var parent = new StoredFileParent(StoredFileParentKind.ProcedureVersion, versionId);

        // Fix round 2: what the store would refuse about the request itself (name, type, size, an unconfigured store) is answered before the
        // reset below, so such a request changes nothing. Fix round 3: a store that cannot stage now (the stage's own check) is refused here
        // too; a fault of that check stores nothing and resets nothing.
        string? early;
        try
        {
            early = await files.PrecheckUploadAsync(StoredFilePurpose.ProcedureSource, parent, fileName, mediaType, file.Length, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Procedure Version {ProcedureVersionId}: the file store check failed; nothing changed ({ExceptionType})", versionId, ex.GetType().Name);
            return FileWriteFailed();
        }

        if (early is not null)
        {
            logger.LogWarning("Procedure Version {ProcedureVersionId}: the source file was refused before anything changed ({Code})", versionId, early);
            return FileRefused(StoredFileCreateResult.Refused(early), maxMb, http);
        }

        // Owner ruling 2026-11-10 (reset and allow redraft): a drafted version is made draftable again BEFORE the new file is staged, so a
        // later fault leaves at worst an undrafted version that still has its old file, never a new file on a version marked drafted.
        bool stillDraft;
        try
        {
            stillDraft = await procedures.ResetDraftedStateIfDraftAsync(versionId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Procedure Version {ProcedureVersionId}: the drafted state could not be reset; no file stored ({ExceptionType})", versionId, ex.GetType().Name);
            return FileWriteFailed();
        }

        if (!stillDraft)
        {
            return NotDraft();
        }

        StoredFileCreateResult stored;
        try
        {
            await using var content = file.OpenReadStream();
            stored = await files.ReplaceForCallerAsync(
                http.User, TokenHelper.ExtractBearerTokenOrNull(http), StoredFilePurpose.ProcedureSource, parent, fileName, mediaType, content, ct,
                parentStillAccepts: token => procedures.RecheckDraftAfterNewFileAsync(versionId, token));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Procedure Version {ProcedureVersionId}: the source file could not be stored ({ExceptionType})", versionId, ex.GetType().Name);
            return FileWriteFailed();
        }

        if (stored.IsCreated)
        {
            logger.LogInformation("Procedure Version {ProcedureVersionId}: source file {FileId} stored", versionId, stored.FileId);
            return Results.Ok(new ProcedureVersionFileStored(versionId, stored.FileId!.Value));
        }

        logger.LogWarning("Procedure Version {ProcedureVersionId}: the source file was refused ({Code})", versionId, stored.RefusalCode);
        return FileRefused(stored, maxMb, http);
    }

    /// <summary>A refused caller write of the version's source file, as the route answers it (also the early refusals of fix round 2).</summary>
    private static IResult FileRefused(StoredFileCreateResult stored, int maxMb, HttpContext http) =>
        stored.RefusalCode switch
        {
            // The route found Write moments earlier, so the store's second refusal is a right that changed in between or an answer that was not
            // had: a system failure (retry), as the invoice upload answers it (StoredFileEndpoints.UploadRefused).
            StoredFileRefusal.CallerNotInternal or StoredFileRefusal.NoWriteOnParent =>
                ProblemDetailsHelper.Forbidden(FinanceAuthorizationFilter.SystemFailureReasonCode, traceId: http.TraceIdentifier),
            StoredFileRefusal.OwnerUnresolved => Results.Problem(
                statusCode: StatusCodes.Status409Conflict, detail: "The file could not be given an owner.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = stored.OwnerRefusalCode ?? StoredFileRefusal.OwnerUnresolved }),
            StoredFileRefusal.NotConfigured => Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable, detail: "The file store is not configured in this environment.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = StoredFileRefusal.NotConfigured }),
            StoredFileRefusal.InvalidRequest => FileMissing("The file name or type is not accepted."),
            StoredFileRefusal.ParentNoLongerAccepts => NotDraft(),
            StoredFileRefusal.SizeOutOfRange => FileTooLarge(maxMb),
            _ => FileWriteFailed(),
        };

    internal const string VersionNotFoundForDraft = "The Procedure Version was not found.";
    private const string VersionNotFoundForFile = "The version was not found in this Procedure.";

    /// <summary>
    /// Fix round 1: the caller's own right to change the version (Read on it and, ISS-082, Write on its Procedure), asked as the user (the file store's check, <see
    /// cref="StoredFileService.GetCallerRightsOnParentAsync"/>). No Read answers exactly as an unknown version does (<paramref
    /// name="notFoundDetail"/> is the route's own unknown-id text); Read without Write on its Procedure is 403; a question with no answer, or a
    /// fault, is 403 <c>system_failure</c>. Null: go on. <c>AnswerNow</c>: the refusal answers for every id alike (fix round 4, K1), so the
    /// route returns it before it reads the version: no Read and no answer do; Read without Write depends on the version, so a caller may
    /// still read it first.
    /// </summary>
    internal static async Task<(IResult? Refusal, bool AnswerNow)> CallerVersionRightsAsync(
        StoredFileService files, Guid versionId, string notFoundDetail, HttpContext http, ILogger logger, CancellationToken ct)
    {
        AccessRights? answer;
        try
        {
            answer = await files.GetCallerRightsOnParentAsync(
                TokenHelper.ExtractBearerTokenOrNull(http), new StoredFileParent(StoredFileParentKind.ProcedureVersion, versionId), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Procedure Version route: the caller's rights could not be read ({ExceptionType})", ex.GetType().Name);
            answer = null;
        }

        if (answer is not { } rights)
        {
            logger.LogWarning("Procedure Version {ProcedureVersionId}: the caller's rights got no answer; denying (fail closed)", versionId);
            return (ProblemDetailsHelper.Forbidden(FinanceAuthorizationFilter.SystemFailureReasonCode, traceId: http.TraceIdentifier), true);
        }

        if (!rights.HasFlag(AccessRights.Read))
        {
            return (VersionNotFound(notFoundDetail, http), true);
        }

        return rights.HasFlag(AccessRights.Write)
            ? (null, false)
            : (ProblemDetailsHelper.Forbidden(
                FinanceAuthorizationFilter.InsufficientRightsReasonCode, detail: "You need Write on this version's Procedure.", traceId: http.TraceIdentifier), false);
    }

    /// <summary>The unknown-version 404 (<c>procedure.version_not_found</c>) with the route's own text; the same body as no Read on it.</summary>
    internal static IResult VersionNotFound(string detail, HttpContext http) =>
        Map(RuleSetOutcome<ProcedureVersionView>.Refused(StatusCodes.Status404NotFound, ProcedureService.CodeVersionNotFound, detail), http);

    private static IResult NotDraft() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict, detail: "A file can be stored only on a Draft version.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = RuleSetService.CodeVersionNotDraft });

    private static async Task<IResult> PreviewRetire(Guid procedureId, ProcedureService service, HttpContext http, CancellationToken ct) =>
        Map(await service.PreviewRetireAsync(procedureId, TokenHelper.ExtractBearerTokenOrNull(http), ct), http);

    private static async Task<IResult> RetireProcedure(Guid procedureId, ProcedureService service, HttpContext http, CancellationToken ct)
    {
        var (person, refusal) = await CallerPersonAsync(http, ct);
        return refusal ?? Map(await service.RetireAsync(procedureId, TokenHelper.ExtractBearerTokenOrNull(http), person, ct), http);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Responses (ADR-019: ProblemDetails with a stable errorCode)
    // ═══════════════════════════════════════════════════════════════════════════

    private static IResult Map<T>(RuleSetOutcome<T> outcome, HttpContext http) where T : class =>
        outcome.Kind switch
        {
            RuleSetOutcomeKind.Done => Results.Ok(outcome.Value),
            RuleSetOutcomeKind.Invalid => Results.Problem(
                statusCode: outcome.StatusCode,
                title: outcome.ErrorCode == ProcedureService.CodePublishInvalid ? "Procedure version cannot be published" : "Procedure request is not valid",
                detail: $"{outcome.Errors.Count} problem(s) found; nothing was written.",
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = outcome.ErrorCode,
                    ["errors"] = outcome.Errors
                        .Select(e => (object)new { policyId = e.PolicyId, rule = e.RuleName, field = e.Field, message = e.Message, reason = e.Reason })
                        .ToArray(),
                }),
            RuleSetOutcomeKind.OwnerRefused => ProblemDetailsHelper.RecordOwnerRefused(outcome.OwnerRefusal!, "procedure", http.TraceIdentifier),
            _ => Results.Problem(
                statusCode: outcome.StatusCode, detail: outcome.Detail,
                extensions: new Dictionary<string, object?> { ["errorCode"] = outcome.ErrorCode }),
        };

    private static IResult FileTooLarge(int maxMb) =>
        Results.Problem(
            statusCode: StatusCodes.Status413PayloadTooLarge, title: "File too large", detail: $"The source file may be at most {maxMb} MB.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = CodeFileTooLarge });

    private static IResult FileMissing(string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = CodeFileMissing });

    private static IResult FileWriteFailed() =>
        Results.Problem(
            statusCode: StatusCodes.Status500InternalServerError,
            detail: "The source file could not be stored; the earlier file, if any, is unchanged. Try again; if it keeps failing, contact support.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = CodeFileWriteFailed });

    private static Guid? CallerOid(HttpContext http) =>
        Guid.TryParse(CallerResolution.ResolveObjectId(http.User), out var oid) ? oid : null;

    /// <summary>
    /// #4482: the signed-in person (their <c>systemuserid</c>) a publish, date change or retire is recorded under. The filter's own step 0 answers it
    /// (<see cref="FinanceAuthorizationFilter.EvaluateStepZeroAsync"/>), from the token, never from the request. A caller it cannot name is refused with
    /// the filter's own 403 before anything is written, so none of these changes is ever saved without its person.
    /// </summary>
    internal static async Task<(Guid Person, IResult? Refusal)> CallerPersonAsync(HttpContext http, CancellationToken ct)
    {
        var caller = await FinanceAuthorizationFilter.EvaluateStepZeroAsync(
            http.User, http.RequestServices, http.RequestServices.GetService<ILogger<ProcedureService>>(), ct);
        return caller.SystemUserId is { } person && person != Guid.Empty
            ? (person, null)
            : (Guid.Empty, ProblemDetailsHelper.Forbidden(
                caller.RefusalReasonCode ?? FinanceAuthorizationFilter.SystemFailureReasonCode, traceId: http.TraceIdentifier));
    }
}
