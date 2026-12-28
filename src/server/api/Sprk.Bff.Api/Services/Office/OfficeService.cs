using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Office.Errors;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Membership.Events;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Services.Office;

/// <summary>
/// Thin orchestrator for Office add-in operations.
/// Delegates to focused services: OfficeEmailEnricher, OfficeDocumentPersistence,
/// OfficeJobQueue, and OfficeStorageUploader.
/// </summary>
/// <remarks>
/// <para>
/// This service orchestrates the Office add-in backend workflows:
/// - Save: enriches content, uploads to SPE, persists to Dataverse, queues finalization
/// - Job status: queries Dataverse/in-memory store for job progress
/// - SSE streaming: real-time job status updates via Redis pub/sub
/// - Quick-create and To Do: record creation
/// - Search and matter types: delegated to <see cref="OfficeSearchService"/>, which owns every Dataverse
///   read this add-in makes (task 059)
/// </para>
/// <para>
/// Per ADR-001, heavy processing (SPE upload, AI processing) is delegated to background workers.
/// This service focuses on fast job creation (target: &lt;3 seconds response time).
/// </para>
/// <para>Internal (task 018b): its constructor takes the internal <c>RecordCreationService</c>; the DI container builds it
/// through <see cref="IOfficeService"/>, and every test reaches it through InternalsVisibleTo.</para>
/// </remarks>
internal class OfficeService : IOfficeService, IOfficeSubmissionEmailSave
{
    // Task 060 (#1084): the save's job record (create, transitions, the idempotency lookup, the status read and the SSE
    // stream), stored on the Dataverse row instead of a static in-memory dictionary.
    private readonly OfficeJobStatusService _jobs;
    private readonly OfficeEmailEnricher _emailEnricher;
    private readonly OfficeDocumentPersistence _documentPersistence;
    private readonly OfficeJobQueue _jobQueue;
    private readonly OfficeStorageUploader _storageUploader;
    private readonly EmailProcessingOptions _emailProcessingOptions;
    private readonly RecordContainerResolver _containerResolver;

    /// <summary>
    /// Write-path invariant I-6 (task 080): the BU default owner team every record created here is owned by.
    /// Required, not optional (ADR-032) — it is registered unconditionally, and a missing one must fail at
    /// startup rather than quietly re-open app-user ownership, the defect it exists to remove.
    /// </summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownershipResolver;
    private readonly IMembershipEventPublisher _membershipEventPublisher;
    // FR-B3 (task 043): routes a user-saved EMAIL through the SAME Association Engine as mailbox capture so a
    // hand-filed email is associated + triaged (an intelligence-bearing sprk_communication), not merely a
    // sprk_document archive. Required (task 059): CommunicationModule registers it unconditionally. CaptureAsync
    // is itself best-effort (NFR-04) and never throws out of the save.
    private readonly EmailUploadCaptureService _emailUploadCapture;
    // Task 121: files an existing, unfiled communication the save reconciled to (owner 2026-10-09).
    private readonly ReconciledEmailFiling _reconciledEmailFiling;
    // Task 059: the Office add-in's Dataverse READS — the "File to" entity search (impersonated, task 062), the
    // matter-type list, and the sprk_recordtype_ref lookup the To Do writer below stamps. Extracted so this
    // class issues no Dataverse read of its own; the IOfficeService search members delegate to it.
    private readonly OfficeSearchService _search;
    // Slice 3 (#10): generic Dataverse create for the add-in inline "New record" (before ebilling-r1 task 096, the Invoice leg) and the To Do writer.
    // Required (task 059): registered unconditionally as a singleton (→ IDataverseService, GraphModule.cs).
    private readonly IGenericEntityService _genericEntityService;
    // Field mapping task 018b (FR-13 part 2, FR-12): the Matter and Project quick-create legs create through the ONE server
    // create, as the CALLER (ADR-028: WhoAmI and every payload check under their own token; the create app-only). Required
    // (ADR-032): every registration below is unconditional (OfficeModule, SpaarkeCore, ExternalAccessModule).
    private readonly Sprk.Bff.Api.Services.RecordCreation.RecordCreationService _recordCreation;

    // The caller's Dataverse (OBO, a typed HttpClient registered by SpaarkeCore): the principal the create is checked as.
    private readonly IDataverseUserClient _callerDataverse;

    // The caller's Read probe on the field-mapping source (FR-04), asked under the request's bearer token.
    private readonly Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe _callerAccess;
    private readonly Microsoft.AspNetCore.Http.IHttpContextAccessor _http;
    // Task 067 (finding F5): resolves the calling user's Dataverse systemuserid so the job row can record
    // WHO asked for it (sprk_initiatedby). Reused, not reinvented (CLAUDE.md §11) — this is the same
    // ICallerSystemUserResolver the Communication read path and task 062's picker already depend on,
    // TryAdd-registered inline by CommunicationModule, which Program.cs composes unconditionally. Required
    // (task 059). A caller it cannot resolve still records no creator, and an unrecorded creator is REFUSED by
    // the ownership checks, so the degradation direction is closed, never open.
    private readonly ICallerSystemUserResolver _callerSystemUserResolver;
    private readonly ILogger<OfficeService> _logger;

    // FR-08's Generate Profile request, on the job queue (task 068, #1086). It replaced OfficeProfileDispatcher, whose
    // Task.Run behind the 202 lost the profile on a restart, and the three optional parameters that built it.
    private readonly OfficeProfileQueue _profileQueue;

    /// <summary>Task 138 (#2209): what a re-save of an already-saved email adds (read-only).</summary>
    private readonly EmailAttachmentAddPlanner _attachmentAddPlanner;

    /// <summary>Task 138: the caller's current rights on the existing .eml an email re-save adds attachments under.</summary>
    private readonly Spaarke.Core.Auth.IAuthorizationService _authorizationService;

    // Task 083 (#1044 writer half): the caller's linked CONTACT (task 141's link,
    // systemuser.sprk_primarycontact / contact.sprk_externalobjectid), used to default CreateTodoAsync's
    // sprk_assignedto when the request names no assignee. Required, not optional (ADR-032): registered
    // unconditionally as a singleton by MembershipModule, so an absent one is a startup fault.
    private readonly Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService _identity;

    // Task 155b-2 (#3879): the create-time filing of an email's documents (EmailDocumentFilingMirror.CreateFiling) — the email
    // save's .eml under an existing communication is planned, refused or filed by the same decision task 158's create paths use.
    // Required (ADR-032): CommunicationModule registers it unconditionally (scoped).
    private readonly EmailDocumentFilingMirror _filingMirror;

    // Task 161 A: this environment's Secure Record owner team, for an attachments add whose children's team is not the add's
    // resolved owner's (SecureChildShareSynchronizer.ResolveSecureOwnerTeamForCopyGateAsync, as the field-mapping copy gates ask).
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;

    // Task 162 (#4105): the canonical a Document create's bytes copy, looked up BEFORE the upload by the hash of those bytes
    // (ContentDedupDetector.FindCanonicalForHashAsync), so a copy of a secure document can be placed before anything is written.
    // Already registered (scoped, ADR-010); no new registration.
    private readonly Sprk.Bff.Api.Services.Documents.ContentDedupDetector _dedupDetector;

    public OfficeService(
        OfficeJobStatusService jobs,
        OfficeEmailEnricher emailEnricher,
        OfficeDocumentPersistence documentPersistence,
        OfficeJobQueue jobQueue,
        OfficeStorageUploader storageUploader,
        IOptions<EmailProcessingOptions> emailProcessingOptions,
        IMembershipEventPublisher membershipEventPublisher,
        RecordContainerResolver containerResolver,
        Sprk.Bff.Api.Services.RecordCreation.RecordCreationService recordCreation,
        IDataverseUserClient callerDataverse,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        Microsoft.AspNetCore.Http.IHttpContextAccessor http,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownershipResolver,
        OfficeSearchService search,
        EmailUploadCaptureService emailUploadCapture,
        ReconciledEmailFiling reconciledEmailFiling,
        IGenericEntityService genericEntityService,
        ICallerSystemUserResolver callerSystemUserResolver,
        OfficeProfileQueue profileQueue,
        Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService identity,
        EmailAttachmentAddPlanner attachmentAddPlanner,
        Spaarke.Core.Auth.IAuthorizationService authorizationService,
        EmailDocumentFilingMirror filingMirror,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        Sprk.Bff.Api.Services.Documents.ContentDedupDetector dedupDetector,
        ILogger<OfficeService> logger)
    {
        _configuration = configuration
            ?? throw new ArgumentNullException(nameof(configuration));
        _dedupDetector = dedupDetector
            ?? throw new ArgumentNullException(nameof(dedupDetector));
        _authorizationService = authorizationService
            ?? throw new ArgumentNullException(nameof(authorizationService));
        _filingMirror = filingMirror
            ?? throw new ArgumentNullException(nameof(filingMirror));
        _attachmentAddPlanner = attachmentAddPlanner
            ?? throw new ArgumentNullException(nameof(attachmentAddPlanner));
        _containerResolver = containerResolver
            ?? throw new ArgumentNullException(nameof(containerResolver));
        // Required, not optional (ADR-032): an absent registration must fail at startup, not surface as a 403
        // "permission" message on every Matter quick-create.
        _recordCreation = recordCreation
            ?? throw new ArgumentNullException(nameof(recordCreation));
        _callerDataverse = callerDataverse
            ?? throw new ArgumentNullException(nameof(callerDataverse));
        _callerAccess = callerAccess
            ?? throw new ArgumentNullException(nameof(callerAccess));
        _http = http
            ?? throw new ArgumentNullException(nameof(http));
        _ownershipResolver = ownershipResolver
            ?? throw new ArgumentNullException(nameof(ownershipResolver));
        _identity = identity
            ?? throw new ArgumentNullException(nameof(identity));
        _jobs = jobs;
        _emailEnricher = emailEnricher;
        _documentPersistence = documentPersistence;
        _jobQueue = jobQueue;
        _storageUploader = storageUploader;
        _emailProcessingOptions = emailProcessingOptions.Value;
        _membershipEventPublisher = membershipEventPublisher;
        _emailUploadCapture = emailUploadCapture;
        _reconciledEmailFiling = reconciledEmailFiling
            ?? throw new ArgumentNullException(nameof(reconciledEmailFiling));
        _search = search;
        _genericEntityService = genericEntityService;
        _callerSystemUserResolver = callerSystemUserResolver;
        _profileQueue = profileQueue;
        _logger = logger;
    }

    /// <summary>
    /// The Office save's owner-event publish (POST /office/save; R3 task 082, UAC-r2 task 152 / ADR-034 A3): the saved
    /// <c>sprk_document</c> is owned by the business-unit default owner TEAM the save resolved (task 080), so the event
    /// names that team — <c>PersonIdType = Team</c>, <c>PersonId = owningTeamId</c>, the key
    /// <c>MembershipReconciliationJob</c> builds for the same row — never the caller's AAD oid. Should the save ever
    /// hold no team, the owner is read back from the row. Fire-and-forget (ADR-034 Q2): never throws.
    /// </summary>
    /// <remarks>
    /// Extracted from <see cref="SaveAsync"/> (task 152 verifier round 1, item 7) so the site's own decisions — which
    /// table, which owner, the read-back fallback — run in a test. <see cref="SaveAsync"/> depends on a dozen concrete
    /// collaborators (SPE upload, job store, persistence) and has no unit harness; it passes exactly
    /// (<c>documentId</c>, <c>owningTeamId</c>) here.
    /// </remarks>
    internal static Task<MembershipChangedEvent?> PublishSavedDocumentOwnerAsync(
        IMembershipEventPublisher publisher,
        IGenericEntityService dataverse,
        Guid documentId,
        Guid? owningTeamId,
        string correlationId,
        ILogger logger,
        CancellationToken cancellationToken)
        => MembershipOwnerEvents.PublishOwnerAddedAsync(
            publisher,
            dataverse,
            "sprk_document",
            documentId,
            // The team this save resolved; should it ever be absent, the owner is read back from the row.
            owningTeamId is { } savedTeamId ? new Microsoft.Xrm.Sdk.EntityReference("team", savedTeamId) : null,
            correlationId,
            logger,
            cancellationToken);

    /// <inheritdoc />
    public async Task<GenerateProfileResult> GenerateProfileAsync(
        Guid documentId,
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        // Issue #3136: the request now has a job row the pane reads, so it records who asked, exactly as the save does
        // (task 067): the creator OID ownership reads, and the caller's systemuser for sprk_initiatedby when it resolves.
        // Resolved before anything is queued; an unresolved caller leaves sprk_initiatedby unset and ownership still reads
        // the OID in the row's view.
        Guid? initiatedBy = null;
        var callerResolution = await _callerSystemUserResolver.ResolveAsync(httpContext.User, cancellationToken);
        if (callerResolution.IsResolved
            && Guid.TryParse(callerResolution.SystemUserId, out var systemUserId)
            && systemUserId != Guid.Empty)
        {
            initiatedBy = systemUserId;
        }

        return await _profileQueue.QueueAsync(
            documentId,
            httpContext.TraceIdentifier,
            CallerResolution.ResolveObjectId(httpContext.User),
            initiatedBy);
    }

    /// <summary>
    /// Decides which SPE container this save writes into. Server-side, always — task 085.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With a <c>TargetEntity</c>, the container is derived from that record through task 076's
    /// <see cref="RecordContainerResolver"/>. That record is the one
    /// <c>AddEntityAccessFilter</c> already authorized the caller against, so the authorization key
    /// and the write destination become a single value. The resolver refuses (rather than falling
    /// back) when a secure record has no container of its own, which is why this method does not catch
    /// <see cref="SdapProblemException"/>: swallowing it would turn a correct fail-closed refusal into
    /// what reads like a misconfiguration.
    /// </para>
    /// <para>
    /// <b>Without a <c>TargetEntity</c> there is no record</b>, so the container is derived from the
    /// ACTING USER's business unit — task 076's
    /// <see cref="RecordContainerResolver.ResolveForActingUserAsync"/>, the owner-sanctioned answer for
    /// content that exists before its owning record does. The configured
    /// <c>EmailProcessing:DefaultContainerId</c> is the LAST resort, and is still fail-closed when unset.
    /// </para>
    ///
    /// <para><b>⚠️ CORRECTED 2026-09-21 (spaarkeai-word-add-in-r1 task 065).</b> This paragraph used to
    /// read <i>"Every shipped add-in path sends a <c>TargetEntity</c>, so this branch exists for the
    /// contract rather than for traffic."</i> <b>That was false, and had been since task 037.</b> Three
    /// shipped paths send no target, and together they are the save spine's mainline rather than an edge:
    /// <list type="number">
    /// <item>the <b>Word ribbon quick-save</b> (FR-17, task 037) — <c>buildDocumentSaveRequest</c> in
    /// <c>quickSaveHelpers.ts</c> sends no <c>targetEntity</c> at all, because a Word ribbon click carries
    /// no Spaarke context and there is no document-side association prediction to stand in for one;</item>
    /// <item>every <b>FR-11 version save</b> (task 023) — <c>useSaveFlow.ts</c> sets
    /// <c>sentEntity = versionTarget ? null : selectedEntity</c> BY OWNER DECISION (D-4/D-5): a version
    /// save re-associates nothing, and sending a target would add an unrelated
    /// <see cref="Api.Filters.EntityAccessFilter"/> check that could refuse a legitimate version save.
    /// That one is authorized instead by <c>OfficeVersionSaveAuthorizationFilter</c>, on the document;</item>
    /// <item>every <b>pane save with no "Related to" selected</b> — <c>useSaveFlow.ts</c> attaches
    /// <c>targetEntity</c> only <c>if (sentEntity?.id)</c>.</item>
    /// </list>
    /// Roughly 80 of the ~85 <c>POST /office/save</c> bodies in the test corpus are in this shape too.
    /// <b>So this branch is the traffic, not the contract</b>, and anything that makes it fail closed is a
    /// save outage rather than a tightening.
    /// </para>
    ///
    /// <para><b>What this does NOT do.</b> Deriving a container is a PLACEMENT decision, not an
    /// authorization one. A save with no target still passes <see cref="Api.Filters.EntityAccessFilter"/>
    /// untouched and no per-record check runs anywhere in the path (finding F4). Narrowing the destination
    /// from one tenant-wide container to one per business unit reduces the blast radius; it does not close
    /// F4. Closing F4 means requiring <c>TargetEntity</c>, which task 065 ESCALATED rather than shipped —
    /// see <c>projects/spaarkeai-word-add-in-r1/notes/065-require-target-entity.md</c>.</para>
    ///
    /// <para><b>Why a fallback and not a refusal when the acting user cannot be resolved.</b>
    /// <see cref="RecordContainerResolver.ResolveForActingUserAsync"/> throws
    /// <see cref="SdapProblemException"/> for a caller who maps to no Dataverse user, or to more than one,
    /// or to one with no business unit. Those are CALLER-IDENTITY failures, not isolation failures: this
    /// branch is only reached when there is no record, and <c>ResolveForActingUserAsync</c>'s own contract
    /// states that <c>FailClosed</c> is unreachable here by construction because nothing on this path
    /// CAN be secure. Letting such a caller fall through to the configured default is therefore exactly
    /// today's behaviour for that caller — strictly non-regressive — whereas refusing would convert an
    /// unprovisioned or duplicated user record into a total quick-save outage. The RECORD branch above
    /// keeps its no-catch posture, for the opposite reason: there a refusal IS the isolation guarantee.</para>
    /// </remarks>
    /// <param name="request">The save being placed.</param>
    /// <param name="actingUserObjectId">
    /// The caller's Entra <c>oid</c>, as <c>OfficeAuthFilter</c> resolved it. Used only on the no-record
    /// branch, and only as a LOOKUP KEY into <c>systemuser.azureactivedirectoryobjectid</c> — never
    /// compared against a <c>systemuserid</c>.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The container, and whether it is a SECURE record's own (the resolver's
    /// <see cref="ContainerDecisionOutcome.ResolvedSecure"/>); a business-unit or configured default container is not
    /// (task 155f C2).</returns>
    private async Task<(string ContainerId, bool IsSecure)> ResolveContainerAsync(
        SaveRequest request,
        string? actingUserObjectId,
        CancellationToken ct)
    {
        if (request.TargetEntity is { } target && target.EntityId != Guid.Empty)
        {
            // The LOGICAL name, not the wire spelling. The save endpoint accepts only the friendly types
            // ("matter", "project", …), while RecordContainerResolver and ISecurableEntityRegistry are keyed on
            // logical names. Passed through as-is, "project" was never securable, so a save filed to a SECURE
            // project skipped the secure branch, resolved Unresolved, and landed in the tenant-wide default
            // container — irreversibly, because SPE permissions are additive-only. Found by task 080's review;
            // mapped through the same alias table the ownership resolver uses, so the two cannot disagree.
            var targetLogicalName = DocumentAssociationMap.ToLogicalName(target.EntityType) ?? target.EntityType;

            var decision = await _containerResolver
                .ResolveForRecordAsync(targetLogicalName, target.EntityId, ct)
                .ConfigureAwait(false);

            // FailClosed means the record is SECURE and has no container of its own. Falling through to
            // the configured default here would put a secure record's content in the shared container —
            // the precise failure this project exists to prevent, and irreversible in SPE because
            // permissions there are additive-only. Refuse instead.
            if (decision.Outcome == ContainerDecisionOutcome.FailClosed)
            {
                throw new InvalidOperationException(
                    $"The storage container for secure record {target.EntityType} {target.EntityId} could "
                    + "not be determined. Refusing rather than writing its content into a shared "
                    + "container, which SPE cannot subsequently un-share.");
            }

            if (!string.IsNullOrWhiteSpace(decision.ContainerId))
            {
                _logger.LogDebug(
                    "Office save container derived from {EntityType} {EntityId} (outcome: {Outcome})",
                    target.EntityType, target.EntityId, decision.Outcome);

                return (decision.ContainerId!, decision.Outcome == ContainerDecisionOutcome.ResolvedSecure);
            }

            // Unresolved: a non-secure record with no container and no business-unit default. Falling
            // through to the configured default is safe here precisely BECAUSE the record is not
            // secure — the outcome enum guarantees Unresolved is unreachable for a secure record.
            _logger.LogDebug(
                "No container resolved for {EntityType} {EntityId} (outcome: {Outcome}); using the "
                + "configured default.",
                target.EntityType, target.EntityId, decision.Outcome);
        }
        else
        {
            // ══ NO RECORD (task 065) ══════════════════════════════════════════════════════════════
            // The Word ribbon quick-save and every pane save with no "Related to" selected arrive here.
            // (An FR-11 VERSION save does not: it writes to the target document's own drive and never
            // calls this method at all — see the call site.) Ask for the acting user's business-unit
            // container BEFORE reaching for the tenant-wide default. Deliberately NOT reached for a
            // target-bearing save: see the remarks — a record's container follows the RECORD, and letting
            // the uploader's business unit win there is the isolation failure task 076 closed.
            try
            {
                var actingUserDecision = await _containerResolver
                    .ResolveForActingUserAsync(actingUserObjectId, ct)
                    .ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(actingUserDecision.ContainerId))
                {
                    _logger.LogDebug(
                        "Office save has no target entity; container derived from the acting user's "
                        + "business unit (outcome: {Outcome}).",
                        actingUserDecision.Outcome);

                    return (actingUserDecision.ContainerId!, false);
                }

                // A business unit with no sprk_containerid stamped is a legitimate configuration state
                // (3 of 6 live units, verified 2026-08-27), not an error. Fall through.
                _logger.LogInformation(
                    "Office save has no target entity and the acting user's business unit has no "
                    + "container stamped; using the configured default.");
            }
            catch (SdapProblemException ex)
            {
                // Caller identity, not isolation — see the remarks. Logged at Warning rather than
                // swallowed silently, because a tenant where this fires for everyone has an unprovisioned
                // -user problem worth seeing, and the fallback hides it from the user by design.
                _logger.LogWarning(
                    "Office save has no target entity and the acting user's container could not be "
                    + "derived ({Code}); using the configured default. This is not an isolation decision "
                    + "— nothing on the no-record branch can be secure.",
                    ex.Code);
            }
        }

        var configured = _emailProcessingOptions.DefaultContainerId;
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "No storage container could be determined for this save. Neither the target record (if "
                + "one was named) nor the acting user's business unit yielded one, and "
                + "EmailProcessing:DefaultContainerId is not configured. Refusing rather than guessing "
                + "a container.");
        }

        return (configured, false);
    }

    /// <inheritdoc />
    public Task<SaveResponse> SaveAsync(
        SaveRequest request,
        string userId,
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
        => SaveCoreAsync(request, userId, httpContext, submission: null, cancellationToken);

    /// <inheritdoc />
    async Task<SubmissionEmailSaveOutcome> IOfficeSubmissionEmailSave.SaveEmailForSubmissionAsync(
        SaveRequest request, IReadOnlyList<string> markedSha256, string userId, HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(markedSha256);
        if (request.ContentType != SaveContentType.Email || request.Email is null
            || request.Email.SelectedAttachmentFileNames is not { Count: 0 } || request.Email.SelectedAttachments is not null
            || request.IdempotencyKey is not null)
        {
            // Model §9.1 step 1 (uac-r2 F2-a): the submission's save never makes attachment Documents, and its duplicate key is the
            // server's own. The caller sets both; anything else is a defect, refused before any write.
            throw new ArgumentException(
                "A submission save is an Email save with SelectedAttachmentFileNames = [] and no body idempotency key (task 095).",
                nameof(request));
        }

        var state = new SubmissionSaveState { MarkedSha256 = markedSha256 };
        var response = await SaveCoreAsync(request, userId, httpContext, state, cancellationToken);
        return new SubmissionEmailSaveOutcome
        {
            Response = response,
            Refusal = state.Refusal,
            EmlDocumentId = state.EmlDocumentId,
            CommunicationId = state.CommunicationId,
            ContentDuplicate = state.ContentDuplicate,
            EmlParts = state.EmlParts,
        };
    }

    /// <summary>
    /// The save. <paramref name="submission"/> is null for every <c>/office/save</c> request; the from-email submission
    /// (ebilling-r1 task 095, <see cref="IOfficeSubmissionEmailSave"/>) passes its state, which changes exactly: the attachment list
    /// the <c>.eml</c> is built from stays the one the submission validated; an email whose communication cannot be identified is
    /// refused before the job row; the <c>.eml</c> is created own-Restricted with the submission marker; and the state records the
    /// <c>.eml</c>, its communication and its parts.
    /// </summary>
    private async Task<SaveResponse> SaveCoreAsync(
        SaveRequest request,
        string userId,
        HttpContext httpContext,
        SubmissionSaveState? submission,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Save requested for {ContentType} by user {UserId}",
            request.ContentType,
            userId);

        // DEBUG: Log email body info
        if (request.ContentType == SaveContentType.Email && request.Email != null)
        {
            _logger.LogInformation(
                // Task 130: no subject — email content stays out of the logs (ids and sizes only).
                "[EMAIL BODY DEBUG] HasBody={HasBody}, BodyLength={BodyLength}",
                !string.IsNullOrEmpty(request.Email.Body),
                request.Email.Body?.Length ?? 0);
        }

        // Fetch email body and attachments from Graph API if missing
        if (request.ContentType == SaveContentType.Email && request.Email != null)
        {
            // Task 145 (review S7): the selection names attachments by their Office ids in THIS request. Resolved to names and
            // hashes before the Graph read, which can replace the request's attachments (and their ids) with the mailbox's own list.
            request = request with { Email = EmailAttachmentAddPlanner.WithSelectionResolved(request.Email) };
            var sentEmail = request.Email;
            request = await _emailEnricher.EnrichEmailFromGraphAsync(request, httpContext, cancellationToken);

            if (submission is not null && request.Email is { } enriched)
            {
                // Task 095: the submission validated the marks and their bytes against the attachments it was SENT. A Graph read
                // (an empty body) may replace that list, so the .eml is built from the sent list, and no attachment Document is made.
                request = request with
                {
                    Email = enriched with
                    {
                        Attachments = sentEmail.Attachments,
                        SelectedAttachmentFileNames = new List<string>(),
                        SelectedAttachments = null,
                    },
                };
            }
        }

        // Fetch attachment content from Graph API if missing (single attachment save). Task 130: the same read also yields
        // the PARENT email, whose communication the attachment's document is created linked to (captured below).
        EmailMetadata? attachmentParentEmail = null;
        if (request.ContentType == SaveContentType.Attachment && request.Attachment != null)
        {
            (request, attachmentParentEmail) =
                await _emailEnricher.EnrichAttachmentFromGraphAsync(request, httpContext, cancellationToken);

            // Task 143: Graph could not read the parent (its id is an RFC Message-ID, or the mailbox is not the caller's own —
            // a guest's), so the parent is the email the request itself describes, when that email IS the parent.
            attachmentParentEmail ??= ParentEmailOfTheRequest(request);
        }

        // Declared outside the try (task 039, finding 2) so the outer catch can mark THIS save's ProcessingJob
        // Failed. A job left Queued/Running by a save that threw was answered as the "duplicate" of every retry.
        // jobRecord (task 060) is the save's view of that job, which the catch records as Failed.
        var jobId = Guid.Empty;
        JobStatusResponse? jobRecord = null;

        try
        {
            // Step 1: The save's idempotency key — the ONE source that decides whether this save runs (task 039,
            // finding 1): the BODY key when the client sends one, else the server's own key (content-aware for
            // every Document save). The X-Idempotency-Key header never reaches here — it only names the response
            // cache in IdempotencyFilter, which is bound to the body for Document saves.
            var idempotencyKey = ResolveIdempotencyKey(request);

            // Step 2: Check for existing job with this idempotency key. Task 060 (#1084): this read never worked in
            // production (`dynamic` over another assembly's anonymous type threw, and was swallowed into "no duplicate").
            //
            // Task 121: a save is the duplicate only of the CALLER's own job — the lookup finds the caller's newest job
            // under the key. An email key names the message by its RFC Message-ID, which is the same in every recipient's
            // mailbox (the pane used to send a mailbox-specific item id; Quick Save always sent the Message-ID), so two
            // recipients saving one email to the same record share a key. Answering the second with the first user's job
            // left that user with a job they may not read (GetAsync proves ownership) and no document; and a newer job of
            // another user must not hide the caller's own (A, B, then A again is A's duplicate). IdempotencyFilter's
            // response cache is per user already. A row that records no initiator is nobody's duplicate (the save runs;
            // content dedup still applies).
            var existingJob = await _jobs.FindExistingAsync(idempotencyKey, userId, cancellationToken);

            // Task 047: a key names CONTENT, not a moment. For a version save, a Completed job under this key is the
            // duplicate only while the document still holds exactly this content. Otherwise B, then A, then B again
            // was answered with the first B save's job and never written.
            if (existingJob is not null && !await IsStillTheSameOperationAsync(request, existingJob, cancellationToken))
            {
                existingJob = null;
            }

            // Task 138 (#2209): an email already saved to this record, re-saved naming attachments not yet saved under its
            // .eml, adds exactly those. The key is unchanged (a selection in it would make a second .eml); what is missing is
            // read from the stored .eml and its existing children, never taken from the client. Nothing missing → the
            // duplicate answer below, exactly as before. The save then runs the ordinary email path (capture, filing,
            // communication, owner) and, in place of the upload and the create, queues an attachments-only finalization.
            EmailAttachmentAddPlanner.Plan? attachmentAdd = null;
            IReadOnlyList<string>? attachmentsNotStored = null;
            // Task 141 review: names the stored .eml holds that no save ever creates a document for (EmailAttachmentAddPlanner.Plan.NotSaveable).
            IReadOnlyList<string>? attachmentsNotSaveable = null;

            // Task 141 review: set when this save is an add that NAMES its saved email. Such an add runs no capture and no
            // filing or confirm step, and its children take the .eml row's own communication (see below).
            var namedEmailAdd = false;

            // Task 155h: a key-matched re-save's 155 decision when its .eml is filed like a Resolved communication (Governing set);
            // null otherwise. It places the add and names the record the response reports (EmailFiledTo); the children still copy
            // the .eml row's own filing (task 155e F3).
            EmailSaveFiling? resaveFiling = null;
            Guid? resaveCommunicationId = null;

            // Task 141: an add-attachments save that NAMES the saved email (Email.SavedDocumentId). It needs no earlier job under
            // this key (the first save may be another user's, or left none, or the pane may not resend the key's target), so it is
            // never answered with a key-matched job. The route's filter has already required "write" on that exact document
            // (OfficeVersionSaveAuthorizationFilter, the version save's gate: the request names it), and EntityAccessFilter the
            // target record. What to add is the planner's answer from the stored .eml and its children, as in task 138. Every
            // outcome returns or goes to the attachments-only branch below: this path never builds, uploads or creates a .eml.
            if (submission is null && SavedEmailAttachmentAddDocumentId(request) is { } savedEmailId)
            {
                existingJob = null;
                var (refusal, plan) = await PlanNamedEmailAttachmentAddAsync(request, savedEmailId, userId, cancellationToken);
                if (refusal is not null)
                {
                    return refusal;
                }

                if (plan is null)
                {
                    // Every name asked for is already saved under the .eml: nothing to add, no job, nothing written. The answer
                    // names the saved email, so the pane completes on it.
                    return SavedEmailAnswer(savedEmailId, notStored: null, notSaveable: null);
                }

                if (plan.AttachmentNames.Count == 0)
                {
                    // Only names the stored .eml does not hold, or names no save creates: nothing can be added (never from the
                    // request's bytes).
                    return SavedEmailAnswer(savedEmailId, plan.NotStored, plan.NotSaveable);
                }

                attachmentAdd = plan;
                attachmentsNotStored = plan.NotStored.Count > 0 ? plan.NotStored : null;
                attachmentsNotSaveable = plan.NotSaveable.Count > 0 ? plan.NotSaveable : null;
                namedEmailAdd = true;
                _logger.LogInformation(
                    "Email attachments add names .eml document {DocumentId}: adding {Count} attachment(s)",
                    plan.EmlDocumentId, plan.AttachmentNames.Count);
            }
            else if (existingJob is not null)
            {
                // The request COULD add (an Email save naming attachments, found against a Completed job that made its own
                // .eml): the duplicate answer leans on the earlier save, but an add WRITES now, so the caller's CURRENT rights
                // decide, fail closed, BEFORE the app reads anything about that .eml (no download, no child listing, no filing
                // read: a caller refused here learns nothing from what is stored). The target record was checked on THIS request
                // by EntityAccessFilter (entity.associate_document), as for a fresh save. What a fresh save does not need, and
                // an add does, is the existing .eml: "write" on it (the version save's operation on an existing document),
                // through the one document-grant helper.
                if (GetEmailAttachmentAddCandidate(request, existingJob, submission) is { } candidate)
                {
                    var denied = await AuthorizeEmailAttachmentAddAsync(candidate.Id, userId, httpContext, cancellationToken);
                    if (denied is not null)
                    {
                        return denied;
                    }

                    var resaveFaulted = false;

                    // Task 155h: an .eml whose communication C is a Resolved email was filed like C (task 155b-2), not to the pick.
                    // The add runs the first save's ONE decision over the .eml row's own C (read app-only, after the rights check
                    // above; never the request's Message-ID): a refusal is this save's answer, as for a first save; Filed places
                    // the add by C's filing and C's container; kept on the pick (D3, F1) adds as before. No C: as before. A read
                    // that faults: the duplicate answer, as the planner's own faults are.
                    try
                    {
                        resaveCommunicationId = await _attachmentAddPlanner.CommunicationOfEmlAsync(candidate.Id, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(
                            ex,
                            "Email re-save: could not read the communication of .eml document {DocumentId}; answering as a duplicate",
                            candidate.Id);
                        resaveFaulted = true;
                    }

                    if (resaveCommunicationId is { } resaveCommunication)
                    {
                        var decided = await DecideEmailSaveFilingAsync(
                            request, resaveCommunication, reconciledToExisting: true, userId, httpContext, cancellationToken);
                        if (decided.Refusal is { } resaveRefusal)
                        {
                            return resaveRefusal;
                        }

                        resaveFiling = decided.Governing is not null ? decided : null;
                    }

                    var plan = resaveFaulted
                        ? null
                        : await PlanEmailAttachmentAddAsync(
                            request, candidate, existingJob, idempotencyKey, cancellationToken, resaveFiling?.AtCreate?.Targets);

                    // Names the selection asked for that the stored .eml does not hold are reported on either answer (an add or
                    // the duplicate one); a plan with no name to add is only that report.
                    attachmentsNotStored = plan is { NotStored.Count: > 0 } ? plan.NotStored : null;
                    attachmentsNotSaveable = plan is { NotSaveable.Count: > 0 } ? plan.NotSaveable : null;
                    attachmentAdd = plan is { AttachmentNames.Count: > 0 } ? plan : null;
                }

                if (attachmentAdd is not null)
                {
                    // A fresh save derives its container from the record (or the caller's business unit) now, refusing
                    // what it cannot place. The add runs the same derivation, with the same refusals; if the record's
                    // documents now belong elsewhere than the .eml (e.g. the record became secure), nothing is added
                    // there: the answer is the duplicate one, as before this task. Task 155h: an .eml filed like its Resolved
                    // communication takes the Filed path's own derivation (the governing record's container, F2, C2), whose
                    // refusal is this save's answer.
                    string currentContainer;
                    bool besideArchivedEml;
                    if (resaveFiling is not null)
                    {
                        var (filedContainerId, containerRefusal) = await ResolveFiledContainerAsync(
                            request, resaveFiling, resaveCommunicationId, userId, cancellationToken);
                        if (containerRefusal is not null)
                        {
                            return containerRefusal;
                        }

                        // Task 171: an email Spaarke stored itself keeps its .eml in the archive, not in the governing record's
                        // container; its attachments are kept with it.
                        besideArchivedEml = !string.Equals(filedContainerId, attachmentAdd.DriveId, StringComparison.Ordinal)
                            && await IsEmlInItsCommunicationsArchiveAsync(
                                request, attachmentAdd, resaveCommunicationId, userId, cancellationToken);
                        currentContainer = besideArchivedEml ? attachmentAdd.DriveId : filedContainerId!;
                    }
                    else
                    {
                        // Task 161 F-A / A, over the .eml row's own C (155h): a mismatch is the duplicate answer.
                        (currentContainer, besideArchivedEml) = await AttachmentAddExpectedContainerAsync(
                            request, attachmentAdd, resaveCommunicationId, userId, cancellationToken);
                    }

                    if (!string.Equals(currentContainer, attachmentAdd.DriveId, StringComparison.Ordinal))
                    {
                        _logger.LogWarning(
                            "Email re-save: the record's documents are no longer kept where .eml document {DocumentId} is; "
                            + "no attachment is added there",
                            attachmentAdd.EmlDocumentId);
                        attachmentAdd = null;
                    }
                    else
                    {
                        attachmentAdd = attachmentAdd with { BesideArchivedEml = besideArchivedEml };
                    }
                }

                if (attachmentAdd is not null)
                {
                    _logger.LogInformation(
                        "Email re-save of job {JobId} adds {Count} attachment(s) under .eml document {DocumentId}",
                        existingJob.JobId, attachmentAdd.AttachmentNames.Count, attachmentAdd.EmlDocumentId);
                    existingJob = null;
                }
            }

            if (existingJob is not null)
            {
                _logger.LogInformation(
                    "Duplicate save detected, returning existing job {JobId}",
                    existingJob.JobId);

                // Task 143 (owner A1): an earlier save of these bytes that resolved to an EXISTING document through content
                // de-dup (its job's phase says so) is still a content duplicate on a re-save, so the answer says so
                // (`ContentDuplicate`) and the pane reports "Already in Spaarke" rather than counting it saved. This path never
                // names the existing document (`ExistingDocument` stays unset): that identity is read only through the
                // job-status gate, and nothing here reads or returns it.
                var isContentDuplicateJob = request.ContentType == SaveContentType.Attachment
                    && string.Equals(existingJob.CurrentPhase, ContentDuplicatePhase, StringComparison.Ordinal);

                return new SaveResponse
                {
                    Success = true,
                    Duplicate = true,
                    ContentDuplicate = isContentDuplicateJob,
                    JobId = existingJob.JobId,
                    StatusUrl = $"/api/office/jobs/{existingJob.JobId}",
                    StreamUrl = $"/api/office/jobs/{existingJob.JobId}/stream",
                    AttachmentsNotStored = attachmentsNotStored,
                    AttachmentsNotSaveable = attachmentsNotSaveable
                };
            }

            // FR-B3 (task 043): route a user-saved EMAIL through the SAME capture engine as mailbox intake —
            // create/reconcile the canonical sprk_communication and run association + triage + provenance — so a
            // hand-filed email is intelligence-bearing, not merely a sprk_document archive. Runs AFTER the
            // idempotency early-return (a genuine replay already captured) and BEFORE document creation so
            // OfficeDocumentPersistence's cross-path link (FR-C4) resolves the canonical this produces. Message-
            // level dedup is structural (FR-C1 alternate key) inside CaptureAsync — no second dedup mechanism.
            // CaptureAsync is internally best-effort/non-fatal (NFR-04): it never throws out of the save.
            //
            // Task 130 (#2126): the capture's communication id is KEPT and handed to the document create, which links
            // the document to it in the create itself — no re-resolve by Message-ID unless the capture produced none.
            Guid? emailCommunicationId = null;
            // Task 155b-2: the capture reconciled the email to a communication that already existed (only then can it be filed
            // elsewhere than the pick). Task 155g: for an attachment saved on its own, its parent email's capture.
            var emailReconciledToExisting = false;
            // Task 131 (#2171): what the filing below did, reported on the success response. Null = nothing to report.
            EmailFilingOutcome? emailFiling = null;
            if (namedEmailAdd)
            {
                // Task 141 review: an add that names its saved email runs NO capture and NO filing or confirm step. The email
                // was captured and filed when it was saved (or by mailbox capture); the add only creates children of the .eml
                // that already exists, and the user asked for nothing else. The request's metadata is never used to capture,
                // file or confirm any email here (the planner has also refused a request that describes a different email).
                // The children take the .eml row's own communication: the planner read it with the row's filing.
                emailCommunicationId = attachmentAdd!.CommunicationId;
            }
            else if (request.ContentType == SaveContentType.Email)
            {
                var capture = await _emailUploadCapture.CaptureWithOutcomeAsync(request, userId, cancellationToken);
                emailCommunicationId = capture?.CommunicationId;
                emailReconciledToExisting = capture?.ReconciledToExisting == true;

                // Task 121 (owner 2026-10-09, "file it if unfiled"): the email may already have been captured — from a
                // mailbox, or saved by someone else — and so reconciled to an existing communication, which the capture
                // leaves as it is. When that communication is filed to nothing and the caller may change it, it is filed
                // to the record picked for THIS save. Never moved when already filed; nothing filed by an unfiled save.
                // Best-effort: it never fails the save; a refusal or failure is reported in SaveResponse.EmailFiling (task 131).
                emailFiling = ToEmailFilingOutcome(await _reconciledEmailFiling.FileIfUnfiledAsync(
                    request, capture, TokenHelper.ExtractBearerTokenOrNull(httpContext), cancellationToken));

                if (submission is not null)
                {
                    // Task 095 (model §9.1 F1-c): the submission's .eml is created linked to its communication or not at all. The
                    // capture is best-effort and returns none on a fault, so the Message-ID lookup decides; still none is refused
                    // here, BEFORE the job row and the upload (never task 130's save-Restricted fallback).
                    if (emailCommunicationId is not { } captured || captured == Guid.Empty)
                    {
                        var (found, unavailable) = await _documentPersistence.FindCommunicationForSubmissionAsync(
                            OfficeEmailEnricher.ResolveRfcMessageId(request.Email!), cancellationToken);
                        emailCommunicationId = found;
                        if (found is null)
                        {
                            submission.Refusal = unavailable
                                ? SubmissionEmailSaveRefusal.CommunicationUnavailable
                                : SubmissionEmailSaveRefusal.NoCommunication;
                            _logger.LogWarning(
                                "Submission save refused before any write: no communication for the email ({Refusal})", submission.Refusal);
                            return new SaveResponse
                            {
                                Success = false,
                                Error = new SaveError
                                {
                                    Code = OfficeErrorCodes.DataverseError,
                                    Message = "The email could not be identified, so nothing was saved.",
                                    Retryable = unavailable,
                                },
                            };
                        }
                    }

                    submission.CommunicationId = emailCommunicationId;
                }
            }
            else if (request.ContentType == SaveContentType.Attachment
                     && attachmentParentEmail is { } parentEmail
                     && !string.IsNullOrWhiteSpace(parentEmail.InternetMessageId))
            {
                // Task 130: a single attachment saved on its own belongs to its parent email's communication. The SAME
                // capture an email save runs, over the SAME request shape — the canonical when the email was already
                // captured (race-proof on the Message-ID alternate key, so a second save reuses the row), else the one
                // it creates now. A parent without a Message-ID is not captured (it would have no dedup key); the
                // document create then looks the communication up by the parent's RFC Message-ID (ParentEmailId only
                // when it has that shape — an Exchange item id is never a lookup key), else is Restricted.
                // Owner decision 2026-10-20 (task 130): saving one attachment files its parent email to the record
                // exactly as saving the email itself would — a new capture is filed through rung 0 (TargetEntity), and
                // an already-captured, unfiled email is filed by ReconciledEmailFiling (task 121's rule), never moved
                // when already filed.
                var parentSave = new SaveRequest
                {
                    ContentType = SaveContentType.Email,
                    Email = parentEmail,
                    TargetEntity = request.TargetEntity,
                };
                var parentCapture = await _emailUploadCapture.CaptureWithOutcomeAsync(parentSave, userId, cancellationToken);
                emailCommunicationId = parentCapture?.CommunicationId;
                // Task 155g (owner 2026-12-09, "Yes, follow email"): the attachment follows its parent email's C as the .eml does.
                emailReconciledToExisting = parentCapture?.ReconciledToExisting == true;

                emailFiling = ToEmailFilingOutcome(await _reconciledEmailFiling.FileIfUnfiledAsync(
                    parentSave, parentCapture, TokenHelper.ExtractBearerTokenOrNull(httpContext), cancellationToken));
            }

            // Task 130: an attachment's parent RFC Message-ID, as the parent itself reported it — the lookup key when the
            // capture produced nothing (ParentEmailId is an Exchange item id whenever Graph read it).
            var emailMessageIdFallback = attachmentParentEmail is { } parentForLookup
                ? OfficeEmailEnricher.ResolveRfcMessageId(parentForLookup)
                : null;

            // ══ RECORD OWNERSHIP (task 080, write-path invariant I-6) ═════════════════════════════════
            // The sprk_document this save creates is owned by a business unit's DEFAULT OWNER TEAM — the team of
            // the record it is filed against, or the acting user's when it is filed against nothing (owner
            // decisions 2026-09-22 / 2026-09-25). Left unset, Dataverse makes the app user the owner, which sits
            // in the ROOT business unit, so no child-BU user could ever read their own saved document.
            //
            // UAC task 194b R4-2: resolved AFTER the email capture and BEFORE the job row, the upload and the document
            // row. An email-derived document is created linked to its email's communication, and the owner question
            // is asked over BOTH lookups the document is written with (the association and sprk_relatedcommunication,
            // in sprk_document's order — the reconciler's question), so a secure communication next to an ordinary
            // association is seen here, not at the next sweep. The capture's id is reused; only a save the capture
            // produced no id for reads the communication by Message-ID (ResolveEmailCommunicationAsync), and that id
            // is handed to the create as final. A read that fails refuses the save — never a question about the
            // association alone. A refusal writes no job row, upload or document (the capture, best-effort and
            // idempotent on the Message-ID, has run, as mailbox intake would run it). A version save is skipped: it
            // creates no document, and its row keeps the owner it already has.
            Guid? owningTeamId = null;
            Guid? createdByPersonId = null;
            var emailCommunicationResolved = false;
            // Task 155b-2: what this email save decided for its .eml under the communication (task 155g: or a standalone attachment
            // save for its document); null for every other save.
            EmailSaveFiling? emailSaveFiling = null;
            // Task 155b-2 (D4): the record the .eml was filed to when it is not the pick; reported on the success response.
            EmailFiledToReference? emailFiledTo = null;
            // Task 155e (F3): an attachments add's copy of its .eml's own filing, carried to the worker for the new children; null
            // for every other save, and for an add whose .eml has no filing or whose children are linked to no communication.
            Workers.Office.Messages.EmailFilingDecisionPayload? copiedEmlFiling = null;
            // Task 161 (ISS-048, #3988): the owner the created document gets, for the regular container path's secure-owner check
            // below; null for a version save (it creates no document).
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution? createdDocumentOwner = null;
            // FR-02 (task 014): on a Document CREATE the sprk_document id must be known BEFORE the bytes are uploaded, because
            // the stamp goes INTO those bytes. Task 162: minted with the stamp below, before the owner question (the stamp decides
            // whether the bytes can be a byte-identical copy), and handed to the row create, so the stored file and its record
            // cannot disagree about which document this is. Null for Email/Attachment and for a version save (which already knows
            // its target row).
            Guid? preAssignedDocumentId = null;
            // Task 162 (#4105): a Document create's stamp result, computed once here and reused by the Document arm below (no
            // second decode or stamp); null for every other save and for content that is absent or not Base64. A Corrupt package
            // has a result here (Outcome Corrupt), which the arm refuses after its job row.
            OfficeDocumentStamp.StampResult? documentCreateStamp = null;
            // Task 162: the canonical this create's bytes copy, found BEFORE the upload and readable by the caller; null when there
            // is none, the caller may not read it (the copy is then an independent document), or the bytes were stamped.
            Guid? preUploadCanonicalId = null;
            // Task 162 fix round 1 (item 12, uac-r2 K2): a canonical was found before the upload, the caller's rights on it could not
            // be read, and it is decided NOT secure: the save goes on unlinked. Logged with the job id once the job row exists.
            var copyUnlinkedRightsUndecided = false;
            if (!IsVersionSave(request))
            {
                // Task 141 review: a named add's communication is the .eml row's own link, final even when it is none: no lookup
                // by the request's Message-ID. Task 155h (uac-r2 K2): a key-matched add whose .eml row names its own C was decided
                // over that C, so its children link to that C (and copy the .eml's filing under it), never to the C the request's
                // Message-ID reconciles to.
                var (communicationResolved, relatedCommunicationId) = namedEmailAdd
                    ? (true, emailCommunicationId)
                    : attachmentAdd is not null && resaveCommunicationId is { } resaveLink
                        ? (true, (Guid?)resaveLink)
                        : await _documentPersistence
                            .ResolveEmailCommunicationAsync(request, emailCommunicationId, emailMessageIdFallback, cancellationToken);
                if (!communicationResolved)
                {
                    // 194b V-fix (verifier B F1/F2): a read that FAILED is transient, not a refusal: the retryable
                    // OFFICE_014 (502), which the add-in offers to retry. OFFICE_022 stays for an owner the rule refuses.
                    return new SaveResponse
                    {
                        Success = false,
                        Error = new SaveError
                        {
                            Code = OfficeErrorCodes.DataverseError,
                            Message = "This email's record could not be read to assign the item an owner, so it was not "
                                      + "saved. Try again.",
                            Retryable = true
                        }
                    };
                }

                emailCommunicationId = relatedCommunicationId;
                emailCommunicationResolved = true;

                // Task 155b-2 (#3879): an email save's .eml under its communication C. A Resolved C's filing is the .eml's
                // (refused, before anything is written, when the caller may not file to every record of it or it cannot be
                // decided); otherwise the .eml stays on the pick (owner D3) with the Access Permission its parents give it (M6).
                // Task 155g (owner 2026-12-09, "Yes, follow email"): an attachment saved on its own follows its parent email's C
                // exactly as the .eml does, through the same decision.
                if (request.ContentType is SaveContentType.Email or SaveContentType.Attachment
                    && submission is null && attachmentAdd is null && !namedEmailAdd
                    && relatedCommunicationId is { } filingCommunicationId && filingCommunicationId != Guid.Empty)
                {
                    emailSaveFiling = await DecideEmailSaveFilingAsync(
                        request, filingCommunicationId, emailReconciledToExisting, userId, httpContext, cancellationToken);
                    if (emailSaveFiling.Refusal is { } filingRefusal)
                    {
                        return filingRefusal;
                    }
                }

                // Task 162 (#4105): a Document create's canonical, learned BEFORE the upload from the bytes that will be uploaded, so
                // the owner question below includes it and the container block can place a copy of a secure document in the
                // canonical's secure container. Only bytes the stamp leaves unchanged can equal a stored canonical: a stamped
                // package is unique, so it runs no lookup. Refused (undecided) before any write; a canonical the caller may not
                // read is no canonical (nothing in the answer reveals it).
                if (request.ContentType == SaveContentType.Document
                    && DecodeDocumentContentOrNull(request.Document) is { } createBytes)
                {
                    preAssignedDocumentId = Guid.NewGuid();
                    documentCreateStamp = OfficeDocumentStamp.Stamp(createBytes, preAssignedDocumentId.Value);
                    if (documentCreateStamp.Outcome is OfficeDocumentStamp.StampOutcome.PassedThrough
                        or OfficeDocumentStamp.StampOutcome.Unsupported)
                    {
                        // Fix round 1 (item 11, uac-r2 K1): a save with NO target record passes the endpoint's per-record gate
                        // untouched, so nothing has yet proven the caller's token can be exchanged. Proven FIRST and for every such
                        // save, before the hash lookup: otherwise only a save whose bytes match a canonical would reach a rights
                        // read and fail on a broken exchange, and the answer would tell a match from a non-match. A save WITH a
                        // target is refused by that gate when the exchange fails (EntityAccessFilter: no rights, 403).
                        if (request.TargetEntity is null
                            && !await CallerTokenExchangeSucceedsAsync(httpContext, cancellationToken))
                        {
                            _logger.LogWarning(
                                "Office save: the caller's token could not be exchanged before the canonical lookup; nothing was saved.");
                            return CopyAccessUndecided();
                        }

                        var (canonical, canonicalRefusal, unlinkedRightsUndecided) = await PreUploadCanonicalAsync(
                            documentCreateStamp.Bytes, request, relatedCommunicationId, userId, httpContext, cancellationToken);
                        if (canonicalRefusal is not null)
                        {
                            return canonicalRefusal;
                        }

                        preUploadCanonicalId = canonical;
                        copyUnlinkedRightsUndecided = unlinkedRightsUndecided;
                    }
                }

                var documentOwner = await _ownershipResolver.ResolveOwnerAsync(
                    OfficeDocumentPersistence.DocumentOwnershipOf(
                        request.TargetEntity?.EntityType,
                        request.TargetEntity?.EntityId,
                        relatedCommunicationId,
                        // The oid is enough: the resolver keys systemuser on azureactivedirectoryobjectid, the same
                        // key OfficeAuthFilter resolved and RecordContainerResolver uses for this save's container.
                        Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null,
                        // Task 162: the canonical found before the upload, so this is the owner the created row gets.
                        canonicalDocumentId: preUploadCanonicalId) with
                    {
                        // Task 146 c1-r1 (owner round 13 item 9): the saving user asked for every document this save
                        // creates app-only — recorded as their creator person (carried to the worker with the team).
                        RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId),
                    },
                    cancellationToken);

                // Task 155b-2: an .eml (task 155g: or a standalone attachment) filed like its Resolved communication takes the owner
                // the plan resolved for the DOCUMENT with that filing staged (the question the mirror asks later), not the pick's.
                var filedOwner = emailSaveFiling?.FiledOwner;
                var owner = filedOwner ?? documentOwner;
                createdDocumentOwner = owner;
                owningTeamId = owner.IsOwned ? owner.OwningTeamId : null;
                createdByPersonId = owner.CreatedByPerson;

                // Task 155e (F3): an attachments add (tasks 138 and 141) files its new children as their .eml is filed: the .eml
                // row's own filing lookups, owner team and Access Permission with its record, read once with the row by the
                // planner. No decision about C is made here (no plan, no rights probe, no after-create step). The worker carries
                // the copy only for children linked to a communication, so it is made only then; an .eml with no filing adds as
                // before.
                if (attachmentAdd is not null && relatedCommunicationId is { } addCommunicationId && addCommunicationId != Guid.Empty)
                {
                    copiedEmlFiling = EmailFilingAtCreate.CopyOfEmlFiling(attachmentAdd.Filing);
                    if (copiedEmlFiling is not null && attachmentAdd.Filing is { OwningTeamId: { } emlTeamId })
                    {
                        owningTeamId = emlTeamId;
                    }
                }

                if (owningTeamId is null)
                {
                    // Fail-closed, never app-owned: an app-owned row is invisible to its own author, which is the
                    // defect this exists to remove. The resolver has already logged which link in the chain broke.
                    return new SaveResponse
                    {
                        Success = false,
                        Error = new SaveError
                        {
                            Code = OfficeErrorCodes.RecordOwnerUnresolved,
                            Message = filedOwner is not null
                                ? SaveOwnerRefusalMessage(null, filedToRecord: true)
                                : SaveOwnerRefusalMessage(documentOwner.RefusalCode, request.TargetEntity is not null),
                            Retryable = false
                        }
                    };
                }
            }

            // Step 3: Determine job type based on content type
            var jobType = request.ContentType switch
            {
                SaveContentType.Email => JobType.EmailSave,
                SaveContentType.Attachment => JobType.AttachmentSave,
                SaveContentType.Document => JobType.DocumentSave,
                _ => throw new ArgumentOutOfRangeException(nameof(request.ContentType))
            };

            // ══ FR-11 VERSION SAVE (spaarkeai-word-add-in-r1 task 023) ════════════════════════════════
            // A Document save naming an existing sprk_document writes a NEW SPE VERSION of that document's
            // own drive item and refreshes that row — it never creates a second row. Scoped by IsVersionSave
            // on the CONTENT TYPE explicitly, so Email and Attachment saves never read the field, whatever
            // their body carries. The endpoint filter has already required "write" on the target (ADR-008);
            // this is the existence + pointer read that follows it, and every refusal returns HERE — before a
            // ProcessingJob row, an SPE write, or a document row can exist.
            OfficeDocumentPersistence.VersionTarget? versionTarget = null;
            if (IsVersionSave(request))
            {
                var (target, refusal) = await ResolveVersionTargetAsync(request.Document!, cancellationToken);
                if (refusal is not null)
                {
                    return new SaveResponse { Success = false, Error = refusal };
                }

                versionTarget = target;
            }

            // Step 4: Create a new ProcessingJob record in Dataverse (jobId is declared above the try — task 039)
            _logger.LogInformation(
                "Creating ProcessingJob for {ContentType} save with association {AssociationType}:{AssociationId}",
                request.ContentType,
                request.TargetEntity?.EntityType,
                request.TargetEntity?.EntityId);

            // ══ SERVER-DERIVED CONTAINER (task 085) ═══════════════════════════════════════════════
            // Derived HERE, before the payload is built, so the job record and the upload below cannot
            // disagree. Previously the payload carried request.ContainerId — a client-chosen container
            // that outlived the request inside the ProcessingJob row.
            //
            // With a TargetEntity, the container comes from the SAME record the caller was authorized
            // against (AddEntityAccessFilter), via task 076's resolver: the authorization key and the
            // write destination are now one value, so no code path can let them disagree. The resolver
            // is also secure-aware — a secure record's own container wins over any business-unit
            // default, which is the isolation guarantee a client-supplied id could always defeat.
            //
            // Without a TargetEntity there is no record to derive from, so the ACTING USER's
            // business-unit container applies (RecordContainerResolver.ResolveForActingUserAsync),
            // with EmailProcessing:DefaultContainerId as the last resort — server-side either way, and
            // still fail-closed when both are unavailable. See ResolveContainerAsync's remarks.
            //
            // ⚠️ CORRECTED 2026-09-21 (task 065). This comment used to end: "Office save always carries
            // a TargetEntity from the shipped add-in, so its no-record branch is contract-only". THAT
            // WAS FALSE, and had been since task 037 — the Word ribbon quick-save, every FR-11 version
            // save's sibling create, and every pane save with no "Related to" selected all send no
            // target. The no-record branch is this route's MAINLINE traffic. The corrected claim, and
            // the enumeration behind it, are in ResolveContainerAsync's remarks.
            //
            // What did NOT change: acting-user resolution is still deliberately kept AWAY from a save
            // that names a record. RecordContainerResolver §"Why the RECORD's business unit and not the
            // ACTING USER's" is right about that case — users sit in the Operations subtree while secure
            // records are owned in Secure Record, so acting-user resolution applied to a RECORD writes
            // a secure record's content into the general Operations container. Task 076's owner sanction
            // covers exactly the no-record shape, which is the one the branch below now uses, and it is
            // the same call OBOEndpoints and ComposeService already make — no new component (CLAUDE.md §11).
            //
            // ⚠️ And it is a PLACEMENT change, not an authorization one: a no-target save still passes
            // EntityAccessFilter untouched (finding F4). See notes/065-require-target-entity.md.
            //
            // FR-11 (task 023): a VERSION save writes to the target document's OWN drive — the destination is
            // an item that already exists, so a container derived from TargetEntity could only disagree with it.
            // Task 138: an attachments add writes into the existing .eml's own drive, where its first children are.
            // Task 155b-2: an .eml filed like its Resolved communication goes to the container of the communication's governing
            // record, where its other documents are, never the pick's. Task 155g: so does an attachment saved on its own.
            // Task 155e F2: a C with no governing record places the .eml with the first record of its filing (a service request, an
            // organization), as a save resolves a record's container; one that yields none refuses here, before any write.
            // Task 155f C2: on the whole Filed path, a secure owner with a container that is not secure refuses here too.
            string derivedContainerId;
            // Task 162: the regular path's own container decision was a secure record's own container (the copy guard after the
            // upload does not refuse a secure owner there, as the placement below does not move it).
            var pickContainerIsSecure = false;
            // Task 162 gate F1 (option A): the secure record that claims the canonical's container, when the copy is placed there
            // (verified above through ResolveOwningRecordAsync and the canonical's pointer check). Never from the request. The
            // create links the copy to it (sprk_related{type}), so the copy passes the same pointer check.
            Sprk.Bff.Api.Infrastructure.Dataverse.OwningSecureRecord? canonicalSecureContainerRecord = null;
            if (versionTarget is not null)
            {
                derivedContainerId = versionTarget.DriveId!;
            }
            else if (attachmentAdd is not null)
            {
                derivedContainerId = attachmentAdd.DriveId;
            }
            else if (emailSaveFiling is { Governing: not null } filedLike)
            {
                var (filedContainerId, containerRefusal) = await ResolveFiledContainerAsync(
                    request, filedLike, emailCommunicationId, userId, cancellationToken);
                if (containerRefusal is not null)
                {
                    return containerRefusal;
                }

                derivedContainerId = filedContainerId!;
            }
            else
            {
                bool containerIsSecure;
                (derivedContainerId, containerIsSecure) = await ResolveContainerAsync(request, userId, cancellationToken);
                pickContainerIsSecure = containerIsSecure;

                // Task 161 (ISS-048, #3988; uac-r2 2026-12-11, option P): the pick (D3), a Word document save, a standalone
                // attachment kept on the pick, or a save with no record. The owner was resolved over the document's record AND its
                // communication, so it can be secure through either one, while this container follows the pick (or the caller's
                // business unit) alone. A SECURE owner is never placed in a container that is not a secure record's own (SPE
                // permissions are additive-only): the document stays filed to the pick, and is STORED in the secure container of
                // the communication its owner was derived from, else refused before any write. The owner is the one the created
                // document gets (an attachments add, whose team may be the .eml's, never reaches here).
                if (createdDocumentOwner is { IsSecureOwner: true } && !containerIsSecure && preUploadCanonicalId is { } canonical)
                {
                    // Task 162 (#4105; uac-r2 2026-12-11, option (a)): the secure owner comes with a canonical the caller may Read
                    // (checked before the upload). The copy stays filed to the pick and is STORED in the canonical ROW's own
                    // container, read server-side and accepted only as a secure record's own. Anything else refuses before any
                    // write.
                    //
                    // Fix round 1 (item 10c): a copy WITH a communication C as well is refused outright. It is not reachable:
                    // a canonical is looked up only for a Document save, and a Document save resolves no communication
                    // (OfficeDocumentPersistence.ResolveEmailCommunicationAsync answers none for it), so there is no tested
                    // path on which to choose between C's secure container and the canonical's. Refused before any write.
                    if (emailCommunicationId is { } copyCommunication && copyCommunication != Guid.Empty)
                    {
                        _logger.LogWarning(
                            "Office save refused: the copy of canonical {CanonicalId} has a secure owner and also a communication "
                            + "{CommunicationId} (not expected for a Document save); nothing was saved.",
                            canonical, copyCommunication);
                        return SecureCopyPlacementRefusal();
                    }

                    var (canonicalContainerId, secureRecord, canonicalPlacementRefusal) = await ResolveCanonicalSecureContainerAsync(
                        request, createdDocumentOwner, canonical, httpContext, cancellationToken);
                    if (canonicalPlacementRefusal is not null)
                    {
                        return canonicalPlacementRefusal;
                    }

                    derivedContainerId = canonicalContainerId!;
                    canonicalSecureContainerRecord = secureRecord;
                }
                else if (createdDocumentOwner is { IsSecureOwner: true } && !containerIsSecure)
                {
                    // Task 161 B (uac-r2): C's container is used only for a caller who may Read C, asked as the caller (M5's
                    // primitive), before any write.
                    if (await CallerReadOfCommunicationRefusalAsync(emailCommunicationId, httpContext, cancellationToken)
                        is { } readRefusal)
                    {
                        return readRefusal;
                    }

                    var (secureContainerId, placementRefusal) = await ResolveSecureOwnerContainerAsync(
                        request, createdDocumentOwner, emailCommunicationId, cancellationToken);
                    if (placementRefusal is not null)
                    {
                        return placementRefusal;
                    }

                    derivedContainerId = secureContainerId!;
                }
            }

            // The request's METADATA for sprk_payload, never its content (task 060, #1084): the content's base64 made
            // Dataverse refuse the create for 27 of 40 saves in 60 days, and those saves ran with no job row.
            var payload = OfficeJobStatusService.BuildPayload(request, derivedContainerId);

            // Task 067 (finding F5): record WHO asked for this job, at CREATE time, in sprk_initiatedby.
            //
            // Task 060: the save's own view (written with the row) also records the creator OID the save
            // authenticated, and ownership reads that first; sprk_initiatedby is the creator for rows written
            // before it. An unresolved caller yields null here, the property is skipped by the create mapper, and
            // the row records no systemuser. Resolved BEFORE the create, so a resolver hiccup cannot be mistaken
            // for a failed create.
            Guid? initiatedBySystemUserId = null;
            var callerResolution = await _callerSystemUserResolver
                .ResolveAsync(httpContext.User, cancellationToken);

            if (callerResolution.IsResolved
                && Guid.TryParse(callerResolution.SystemUserId, out var resolvedSystemUserId)
                && resolvedSystemUserId != Guid.Empty)
            {
                initiatedBySystemUserId = resolvedSystemUserId;
            }
            else
            {
                _logger.LogWarning(
                    "Could not resolve a Dataverse systemuser for the caller ({Reason}); this job's row will record " +
                    "no sprk_initiatedby. Ownership still reads the creator OID the save's view records (task 060).",
                    callerResolution.UnresolvedReason ?? "unknown");
            }

            // The save's view of its job: what the pane polls. Persisted with the row and with every transition below
            // (task 060), so any instance, before or after a restart, answers the same.
            var correlationId = Guid.NewGuid().ToString();
            jobRecord = new JobStatusResponse
            {
                JobId = Guid.Empty, // the row's id, set once it exists
                Status = JobStatus.Queued,
                JobType = jobType,
                Progress = 0,
                CurrentPhase = "Queued",
                CompletedPhases = new List<CompletedPhase>(),
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = userId
            };

            try
            {
                // FR-11 (task 023): a version save is named as one, so each revision's job row — which also carries
                // Document.IsNewVersion/VersionComment in its payload — is identifiable. Every other save keeps the
                // identical "{ContentType} Save - …" name.
                jobId = await _jobs.CreateAsync(
                    jobRecord,
                    $"{(versionTarget is not null ? "Document Version" : attachmentAdd is not null ? "Email Attachments" : request.ContentType.ToString())} Save - {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
                    idempotencyKey,
                    payload,
                    initiatedBySystemUserId,
                    cancellationToken);

                _logger.LogInformation(
                    "ProcessingJob {JobId} created in Dataverse for {ContentType}",
                    jobId,
                    request.ContentType);
            }
            catch (Exception ex)
            {
                // Task 060: refused, no longer downgraded to an in-memory job. A job with no row has no durable status
                // and no idempotency (ADR-017: no orphaned jobs), and nothing has been written yet: no SPE upload, no
                // document row. The only production cause, the oversized payload, is gone (BuildPayload above).
                _logger.LogError(ex, "Failed to create ProcessingJob in Dataverse; the save is refused before any write");
                jobRecord = null; // no row to record against
                return new SaveResponse
                {
                    Success = false,
                    Error = new SaveError
                    {
                        Code = OfficeErrorCodes.DataverseError,
                        Message = "The save could not be started, so nothing was saved. Try again.",
                        Retryable = true
                    }
                };
            }

            jobRecord = jobRecord with { JobId = jobId };

            if (copyUnlinkedRightsUndecided)
            {
                LogCopyUnlinkedRightsUndecided(jobId);
            }

            // Step 5: Upload content to SPE and queue finalization job
            // Following existing document flow per architecture docs:
            // 1. Create Document → 2. Upload to SPE → 3. Associate Document to SPE → 4. Trigger AI
            Stream? contentStream = null;
            string fileName;
            // Task 046 (b) / 020: the name the document is SHOWN under (sprk_documentname). Null means "the
            // stored file name"; Email (task 046 (b)), Document (task 020, FR-06) and, since task 143's review,
            // Attachment all set it explicitly below.
            string? documentName = null;
            long fileSize = 0;
            // FR-02 (task 014): preAssignedDocumentId is declared and minted with the create's stamp above (task 162).

            try
            {
                if (attachmentAdd is not null)
                {
                    // Task 138: no .eml is built, uploaded or created — it exists. The worker creates the missing children
                    // under it through its own child create, with the owner team and the communication this save resolved
                    // above (the same questions the first save asked). Its message key is this job's own, so the first
                    // save's "already processed" mark does not skip it and a redelivery of this message is still skipped.
                    //
                    // The queued state is recorded BEFORE the message is queued, never after: the worker records its own
                    // outcome (AttachmentsAdded / AttachmentsIncomplete) on this same row, and a save that recorded the
                    // queued state afterwards would overwrite a worker that finished first. If the queue call throws, the
                    // catch-all below records this job Failed, so a retry is not the "duplicate" of a save that never queued.
                    jobRecord = jobRecord with
                    {
                        Status = JobStatus.Completed,
                        Progress = 100,
                        CurrentPhase = EmailAttachmentAddPlanner.AttachmentsQueuedPhase,
                        CompletedAt = DateTimeOffset.UtcNow,
                        Result = DocumentResult(attachmentAdd.EmlDocumentId, attachmentAdd.ItemId, attachmentAdd.DriveId, webUrl: null)
                    };
                    await _jobs.RecordAsync(jobRecord, null, cancellationToken);

                    await _jobQueue.QueueUploadFinalizationAsync(
                        jobId,
                        EmailAttachmentAddPlanner.AddJobMessageKey(idempotencyKey, jobId),
                        correlationId,
                        userId,
                        request with
                        {
                            Email = attachmentAdd.NamedEmail
                                // Task 141 review (F4): a named add's children carry the .eml ROW's message id and
                                // conversation index, never the request's (the payload's message id is the stored one,
                                // OfficeEmailEnricher.ResolveStoredMessageId, so the item id is cleared with it).
                                ? request.Email! with
                                {
                                    SelectedAttachmentFileNames = attachmentAdd.AttachmentNames.ToList(),
                                    // Task 145: the parts to add by name and content, read from the stored .eml.
                                    SelectedAttachments = RequestPicksOf(attachmentAdd),
                                    InternetMessageId = attachmentAdd.EmlMessageId,
                                    ExchangeItemId = null,
                                    ConversationId = attachmentAdd.EmlConversationIndex,
                                }
                                : request.Email! with
                                {
                                    SelectedAttachmentFileNames = attachmentAdd.AttachmentNames.ToList(),
                                    SelectedAttachments = RequestPicksOf(attachmentAdd),
                                },
                        },
                        attachmentAdd.DriveId,
                        attachmentAdd.ItemId,
                        attachmentAdd.EmlFileName,
                        attachmentAdd.EmlFileSize,
                        attachmentAdd.EmlDocumentId,
                        isVersionSave: false,
                        owningTeamId,
                        cancellationToken,
                        createdByPersonId,
                        relatedCommunicationId: emailCommunicationId,
                        attachmentsOnly: true,
                        besideArchivedEml: attachmentAdd.BesideArchivedEml,
                        emailFilingDecision: copiedEmlFiling);

                    // The job landed on the saved email (recorded above): a later re-save finds this job under the same
                    // key, with the same result as the first save's, and the pane completes on the .eml document.
                    // Task 155h: an add under an .eml filed like its Resolved communication names that record, as the first save
                    // does (EmailFiledToAsync: omitted when it is the pick or its name cannot be read).
                    return new SaveResponse
                    {
                        Success = true,
                        Duplicate = false,
                        JobId = jobId,
                        StatusUrl = $"/api/office/jobs/{jobId}",
                        StreamUrl = $"/api/office/jobs/{jobId}/stream",
                        EmailFiling = emailFiling,
                        EmailFiledTo = resaveFiling is null
                            ? null
                            : await EmailFiledToAsync(request, resaveFiling, cancellationToken),
                        AttachmentsAdded = attachmentAdd.AttachmentNames,
                        AttachmentsNotStored = attachmentsNotStored,
                        AttachmentsNotSaveable = attachmentsNotSaveable
                    };
                }

                // Build file content based on content type
                switch (request.ContentType)
                {
                    case SaveContentType.Email when request.Email != null:
                        // Build .eml file from email metadata using MimeKit
                        contentStream = OfficeEmailEnricher.BuildEmlFromMetadata(request.Email);
                        if (submission is not null)
                        {
                            // Task 095 (model §9.1 step 2): the parts of the .eml exactly as uploaded, so the submission names each
                            // marked attachment by the ordinal, name and SHA-256 the job will find when it reads the .eml back.
                            submission.EmlParts = EmlMimeParts.Read(contentStream, cancellationToken);
                            contentStream.Position = 0;

                            // 095 review F1: every marked part must be in the .eml byte-for-byte (MIME may rewrite a part, or carry
                            // it as something the reader does not see as an attachment). Checked here, after the build and BEFORE
                            // the upload and the document create; the job row is recorded Failed so a retry is not its duplicate.
                            if (!submission.PreservesEveryMarkedPart())
                            {
                                submission.Refusal = SubmissionEmailSaveRefusal.AttachmentNotPreserved;
                                _logger.LogWarning(
                                    "Submission save refused before the upload: the built .eml does not carry every marked part (job {JobId})", jobId);
                                jobRecord = jobRecord with
                                {
                                    Status = JobStatus.Failed,
                                    CurrentPhase = "AttachmentNotPreserved",
                                    CompletedAt = DateTimeOffset.UtcNow
                                };
                                await _jobs.RecordAsync(jobRecord, "A marked attachment was not preserved in the built .eml", cancellationToken);
                                await contentStream.DisposeAsync();
                                return new SaveResponse
                                {
                                    Success = false,
                                    Error = new SaveError
                                    {
                                        Code = OfficeErrorCodes.InternalError,
                                        Message = "A marked attachment could not be kept unchanged in the saved email, so nothing was saved.",
                                        Retryable = false
                                    }
                                };
                            }
                        }

                        // Task 046 (b): a SYSTEM-DERIVED name is stored with a short unique suffix, because the
                        // path-keyed Replace upload below would otherwise let a second same-subject, same-date
                        // email overwrite the first. A name the user typed is stored exactly as today.
                        // sprk_documentname keeps the readable name either way.
                        (documentName, fileName) = OfficeEmailEnricher.GenerateEmlNames(request.Email);
                        fileSize = contentStream.Length;
                        break;

                    case SaveContentType.Attachment when request.Attachment != null:
                        // Decode base64 attachment content
                        if (!string.IsNullOrEmpty(request.Attachment.ContentBase64))
                        {
                            var bytes = Convert.FromBase64String(request.Attachment.ContentBase64);
                            contentStream = new MemoryStream(bytes);
                            fileSize = bytes.Length;
                        }
                        else
                        {
                            throw new InvalidOperationException("Attachment content is required for attachment saves");
                        }
                        // SANITIZED — see the note on the Document branch below. The client-supplied
                        // attachment name becomes the SPE upload path verbatim, and any '/' in it makes
                        // Graph create a folder.
                        //
                        // Task 143 review (F1): an attachment's name comes from the email, never typed in the pane, so it is
                        // SYSTEM-DERIVED (owner decision B2, 2026-09-14/15) and is STORED with task 046 (b)'s short unique
                        // suffix, as the .eml's is. Containers are business-unit scoped and flat, so a common name ("Exhibit
                        // A.pdf", "image001.png") was otherwise refused 409 OFFICE_020 for a different attachment saved before.
                        // A byte-identical save is still answered by the content dedup after the upload, as a system-named
                        // .eml's is.
                        fileName = OfficeEmailEnricher.WithUniqueSuffix(SpeUploadPath.SanitizeFileName(request.Attachment.FileName));

                        // The name the document is SHOWN under (sprk_documentname) is the attachment's own file name,
                        // unsanitized and unsuffixed, as the worker names an .eml's attachment children (CreateDocumentRequest.Name
                        // = attachment.FileName). Task 141's name rule (EmailAttachmentAddPlanner.SavedNamesOf: documentname or
                        // filename, case-insensitive) therefore still finds it by that name, also when the sanitizer changed it.
                        documentName = string.IsNullOrWhiteSpace(request.Attachment.FileName)
                            ? fileName
                            : request.Attachment.FileName;
                        break;

                    case SaveContentType.Document when request.Document != null:
                        // Decode base64 document content
                        if (!string.IsNullOrEmpty(request.Document.ContentBase64))
                        {
                            // Task 162 fix round 1 (item 10a): a create already decoded and stamped its content before the owner
                            // question; only the other saves decode here.
                            var bytes = documentCreateStamp is null
                                ? Convert.FromBase64String(request.Document.ContentBase64)
                                : documentCreateStamp.Bytes;

                            // ══ FR-02 (task 014) — STAMP THE IDENTITY INTO THE UPLOADED BYTES ════════════════
                            // The user's OPEN document in Word is never touched: the stamp goes into the copy
                            // already in flight to the server, so Word never reports unsaved changes and never
                            // prompts. Forward-only BY CONSTRUCTION (owner decision 2026-09-04) — this is the
                            // only write, and it acts on bytes the client just sent; nothing already stored is
                            // ever rewritten, so there is no backfill, migration or stamp-on-read to find.
                            //
                            // Task 162: a CREATE was stamped once already, before the owner question (its id minted there), and
                            // that result is reused here; the Corrupt refusal below stays here, with its job row.
                            OfficeDocumentStamp.StampResult stamp;
                            if (versionTarget is not null)
                            {
                                stamp = OfficeDocumentStamp.Stamp(bytes, versionTarget.DocumentId);
                            }
                            else if (documentCreateStamp is not null)
                            {
                                stamp = documentCreateStamp;
                            }
                            else
                            {
                                preAssignedDocumentId = Guid.NewGuid();
                                stamp = OfficeDocumentStamp.Stamp(bytes, preAssignedDocumentId.Value);
                            }

                            if (stamp.Outcome == OfficeDocumentStamp.StampOutcome.Corrupt)
                            {
                                // Refused BEFORE any SPE write, so nothing partial is stored. Note what does NOT
                                // land here: a PDF, an EML, an arbitrary binary and a readable non-Word zip are
                                // all pass-throughs, not errors. Only "carries a zip signature but is not a
                                // readable package" is refused — bytes no reader could open.
                                _logger.LogWarning(
                                    "Document save refused: the uploaded bytes carry a zip signature but could not be "
                                    + "read as an Office package (job {JobId}). Nothing was written to storage.",
                                    jobId);

                                jobRecord = jobRecord with
                                {
                                    Status = JobStatus.Failed,
                                    CurrentPhase = "CorruptDocument",
                                    CompletedAt = DateTimeOffset.UtcNow
                                };
                                await _jobs.RecordAsync(jobRecord, stamp.Reason, cancellationToken);

                                return new SaveResponse
                                {
                                    Success = false,
                                    Error = new SaveError
                                    {
                                        Code = OfficeErrorCodes.CorruptDocumentPackage,
                                        Message = "This file could not be read as a Word document, so nothing was saved.",
                                        Details = stamp.Reason,
                                        Retryable = false
                                    }
                                };
                            }

                            if (stamp.Outcome == OfficeDocumentStamp.StampOutcome.Unsupported)
                            {
                                // A MISSING stamp is a normal, recoverable state (task 019 condition 3), never
                                // corruption: the save proceeds unstamped and identity falls back to task 012's
                                // Graph path. Logged so an unhandled package shape is discoverable rather than silent.
                                _logger.LogWarning(
                                    "Document stored WITHOUT an identity stamp: {Reason} (job {JobId}). Identity for "
                                    + "this document falls back to the URL/Graph path.",
                                    stamp.Reason, jobId);
                            }

                            bytes = stamp.Bytes;
                            contentStream = new MemoryStream(bytes);
                            // The STAMPED length: sprk_filesize must describe the bytes actually stored, and the
                            // finalization payload carries this same value downstream.
                            fileSize = bytes.Length;
                        }
                        else
                        {
                            throw new InvalidOperationException("Document content is required for document saves");
                        }
                        // ══ SANITIZED 2026-08-28 — THIS IS THE FOLDER-MINTING DEFECT, ROOT CAUSE ══════
                        // The add-in's "Document Name" box is free text (SaveFlow.tsx) and its value
                        // arrives here as request.Document.FileName with NO client-side cleaning. It then
                        // becomes the SPE upload path verbatim (OfficeStorageUploader → UploadSmallAsync →
                        // Drives[id].Root.ItemWithPath(path)), and Graph creates EVERY '/'-delimited
                        // segment of an upload path as a folder.
                        //
                        // So a user typing a date — "New Word Document from Word Web Add In 8/24/2026" —
                        // produced a folder "New Word Document from Word Web Add In 8", containing a
                        // folder "24", containing an extension-less file "2026". That is the origin of the
                        // mystery folders in SPE Admin: not Word Online writing directly to the container,
                        // and not a folder prefix in our code, but OUR OWN app-only upload of a filename
                        // with slashes in it. Confirmed against production sprk_document rows (created by
                        // the BFF service identities, in the reported container) — the app-only upload is
                        // also why SPE Admin showed no human creator, which is what made it look external.
                        //
                        // The EMAIL branch above never had this bug because GenerateEmlFileName sanitizes.
                        // The asymmetry was the defect; the document and attachment branches now use the
                        // same sanitizer. Removing the hardcoded folder prefixes elsewhere in this change
                        // does NOT subsume this — a filename is a path, so it needs its own guard.
                        fileName = SpeUploadPath.SanitizeFileName(request.Document.FileName);

                        // Task 020 (FR-06): the readable name (sprk_documentname) is the user-facing
                        // Document Name the pane sends as document.title — independent of the sanitized SPE
                        // upload path above (the inverted-mapping UAT defect this task closes: the record list
                        // showed .docx filenames instead of the names users typed). Falls back to the sanitized
                        // file name only when Title is absent/blank, so sprk_documentname is never empty.
                        documentName = !string.IsNullOrWhiteSpace(request.Document.Title)
                            ? request.Document.Title
                            : fileName;
                        break;

                    default:
                        throw new InvalidOperationException($"Unsupported content type: {request.ContentType}");
                }

                // Task 085: the container was derived from the AUTHORIZED RECORD above, before the job
                // payload was built. This site used to read request.ContainerId and only fall back to
                // config — which is how a caller chose the destination of an app-only MI write.
                var containerId = derivedContainerId;

                // FR-11 (task 023): the version path leaves HERE — after the Document branch above has decoded
                // the bytes and sanitized the name (the folder-minting fix stays on this path too) — and never
                // reaches the path-keyed upload or CreateDocumentWithSpePointersAsync below.
                if (versionTarget is not null)
                {
                    return await CompleteVersionSaveAsync(
                        versionTarget, request, userId, httpContext, jobId, jobRecord, idempotencyKey,
                        correlationId, contentStream, fileName, fileSize, initiatedBySystemUserId, cancellationToken);
                }

                // ══ TASK 025 (spaarkeai-word-add-in-r1) — REFUSE-BEFORE-UPLOAD, DOCUMENT CREATES ══════
                // D1: a same-name Document create used to land on the SAME SPE item as an existing
                // document (ConflictBehavior.Replace, path-keyed), overwriting its bytes, and then fail
                // creating a SECOND row on sprk_graphitemid_uk — so the FIRST document's content was
                // silently replaced by a save that itself errored. ConflictBehavior.Fail makes Graph
                // refuse the PUT atomically on a collision: no bytes move, the existing item is provably
                // untouched. This is a FIXED value chosen from exactly two states — Fail (the default:
                // refuse and ask) or Rename (the pane's explicit "Keep both" retry, AllowRename) — never a
                // resolver. Mirrors OBOEndpoints' own default-to-Fail posture and the shipped
                // external-upload precedent (ExternalProjectDataEndpoints.UploadDocument) — no new
                // collision-detection mechanism, the same Graph-native conflictBehavior two other callers
                // already use.
                //
                // ══ TASK 054 — THE SAME REFUSAL NOW COVERS EMAIL AND ATTACHMENT ══════════════════
                // Task 025 scoped Fail to Document because a BLANKET Fail regressed
                // OfficeImmutableSaveFileSafetyTests: an immutable capture's safety net is content-hash
                // dedup running AFTER the upload, and that suite pins a same-name, byte-identical
                // Attachment save as a SUCCESSFUL suppressed duplicate, which a bare refusal turns into a
                // 409. So a typed-name Email/Attachment collision kept overwriting the first document's
                // file (the 2026-09-15 owner decision's unimplemented half).
                //
                // The conflict is one of ORDERING, and it is resolved in ResolveNameCollisionAsync, not
                // here: a name alone cannot separate "the same capture saved twice" (a duplicate suppress
                // is right to collapse) from "two different emails that share a typed name" (two documents
                // that must become two files) — only the CONTENT can, and it is compared there against the
                // already-stored file BEFORE anything is written. Every content type therefore asks SPE to
                // refuse first; what a refusal MEANS is decided below.
                var conflictBehavior = request.ContentType == SaveContentType.Document
                    && request.Document?.AllowRename == true
                        ? ConflictBehavior.Rename
                        : ConflictBehavior.Fail;

                var upload = await _storageUploader.UploadToSpeAsync(
                    containerId,
                    fileName,
                    contentStream,
                    cancellationToken,
                    conflictBehavior);

                if (upload.IsNameCollision)
                {
                    // Reachable for EVERY content type since task 054 (Document, Email and Attachment all
                    // ask for Fail above). Nothing was written: SPE refused the PUT before any bytes
                    // moved, so the existing item (and its owning sprk_document row, if any) is provably
                    // untouched. Extracted to its own method (task 025 code-review, root CLAUDE.md §11.5):
                    // the ENTIRE collision-resolution contract — reclaim-if-orphaned, continue-if-the-same
                    // -immutable-content, refuse-otherwise — is auditable in one place, mirroring the
                    // existing ResolveVersionTargetAsync (Target, Refusal) shape.
                    var collisionUploadError = upload.Error;
                    SaveError? refusal;
                    (refusal, upload) = await ResolveNameCollisionAsync(
                        upload, containerId, fileName, contentStream, request.ContentType,
                        request.TargetEntity, cancellationToken);

                    if (refusal is not null)
                    {
                        jobRecord = jobRecord with
                        {
                            Status = JobStatus.Failed,
                            CurrentPhase = "NameCollision",
                            CompletedAt = DateTimeOffset.UtcNow
                        };
                        await _jobs.RecordAsync(jobRecord, collisionUploadError, cancellationToken);

                        return new SaveResponse { Success = false, Error = refusal };
                    }
                }

                if (!upload.Success || string.IsNullOrEmpty(upload.DriveId) || string.IsNullOrEmpty(upload.ItemId))
                {
                    jobRecord = jobRecord with
                    {
                        Status = JobStatus.Failed,
                        CurrentPhase = "UploadFailed",
                        CompletedAt = DateTimeOffset.UtcNow
                    };
                    await _jobs.RecordAsync(jobRecord, upload.Error, cancellationToken);

                    return new SaveResponse
                    {
                        Success = false,
                        Error = new SaveError
                        {
                            Code = "OFFICE_012",
                            Message = "Failed to upload file to storage",
                            Details = upload.Error,
                            Retryable = true
                        }
                    };
                }

                var driveId = upload.DriveId;
                var itemId = upload.ItemId;
                var webUrl = upload.WebUrl;
                // Task 025: the name the item ACTUALLY holds in SPE — equal to `fileName` under Fail/Replace
                // (the only paths that ran before this task), but DIFFERENT under Rename, where Graph chose
                // a non-colliding name. The Dataverse row's stored file name must track SPE, never the name
                // that was merely requested.
                var storedFileName = upload.FileName ?? fileName;

                // Update job status to uploading complete
                jobRecord = jobRecord with
                {
                    Status = JobStatus.Running,
                    Progress = 30,
                    CurrentPhase = "FileUploaded"
                };
                await _jobs.RecordAsync(jobRecord, null, cancellationToken);

                // ══ UAC task 194b V-fix 3 (coordinator ruling, option a) — AN EDITABLE COPY'S CANONICAL IS IN ITS OWNER QUESTION ══
                // An editable save byte-identical to an existing canonical is created LINKED to it (sprk_canonicaldocument), and
                // that link is a Secure-only parent (RecordOwnershipResolver.IsSecureOnlyParent): a copy of Secure content is
                // Secure. The identity can only be read from the uploaded item, so it is read here, after the upload and before
                // the create, and the owner question is asked again WITH the canonical (the one asked above, before anything
                // was written, did not have it). The create then links exactly that canonical, owned as this answer says — never
                // re-owned afterwards. An ordinary canonical never moves the copy: it is not the primary. A refusal writes no
                // document and removes the upload this save made.
                //
                // Task 162 (#4105; uac-r2 2026-12-11): the canonical is normally known BEFORE the upload (PreUploadCanonicalAsync)
                // and placed for (option (a)); this read stays as the backstop. The same canonical proceeds as before. A different
                // one, or one the step before the upload did not find, is linked only for a caller who may Read it (no Read: the
                // document is created unlinked, with the owner asked before the upload; undecided: unlinked when the canonical is
                // decided not secure, else refused; fix round 1 item 12), and a secure owner
                // for it is accepted only in that canonical's own secure container (or a secure pick's), else refused with this
                // request's own upload removed. The create links exactly the identity checked here: it is always passed.
                EditableContentIdentity? editableIdentity = null;
                if (OfficeDocumentPersistence.IsEditableContent(request.ContentType))
                {
                    editableIdentity = await _documentPersistence.ResolveEditableContentIdentityAsync(driveId, itemId, cancellationToken);
                    var foundBeforeUpload = preUploadCanonicalId;
                    if (editableIdentity.CanonicalDocumentId is null && foundBeforeUpload is { } acceptedButNotFound)
                    {
                        // The hash glitch (uac-r2): the step before the upload accepted a canonical (Read, container verified) and
                        // placed and owned the copy for it; SPE's own hash (or a failed identity read) finds none. Task 162 gate pass 1:
                        // fail closed. A secure-owned, unlinked row would escape every sweep that walks canonical links, so the save is
                        // undecided: this request's own upload is removed, the job recorded Failed, and the save refuses retryable,
                        // naming nothing. Ids and a code only.
                        _logger.LogWarning(
                            "office_copy_canonical_not_found_after_upload: job {JobId}; the save is refused and its upload removed.", jobId);
                        await DeleteOwnCopyUploadAsync(
                            driveId, itemId, upload.ETag, upload.CreatedByThisUpload, editableIdentity.CanonicalHash,
                            acceptedButNotFound, jobId);
                        jobRecord = jobRecord with
                        {
                            Status = JobStatus.Failed,
                            CurrentPhase = "CopyAccessUndecided",
                            CompletedAt = DateTimeOffset.UtcNow
                        };
                        await _jobs.RecordAsync(
                            jobRecord, "The content's canonical was not found after the upload", CancellationToken.None);
                        return CopyAccessUndecided();
                    }

                    // Task 162 gate pass 1 (K2-fix): the step before the upload accepted canonical A and placed and owned the copy for
                    // it (A's secure container included); SPE's own hash now finds a DIFFERENT canonical B. The copy must never take B's
                    // owner while it sits in A's container, and which one the content belongs to cannot be decided here: undecided.
                    // This request's own upload is removed, the job recorded Failed, and the save refuses retryable, naming nothing.
                    if (foundBeforeUpload is { } acceptedBeforeUpload
                        && editableIdentity.CanonicalDocumentId is { } canonicalNowFound
                        && canonicalNowFound != acceptedBeforeUpload)
                    {
                        _logger.LogWarning(
                            "office_copy_canonical_changed_after_upload: job {JobId}; the save is refused and its upload removed.", jobId);
                        await DeleteOwnCopyUploadAsync(
                            driveId, itemId, upload.ETag, upload.CreatedByThisUpload, editableIdentity.CanonicalHash,
                            acceptedBeforeUpload, jobId);
                        jobRecord = jobRecord with
                        {
                            Status = JobStatus.Failed,
                            CurrentPhase = "CopyAccessUndecided",
                            CompletedAt = DateTimeOffset.UtcNow
                        };
                        await _jobs.RecordAsync(
                            jobRecord, "The content's canonical differs before and after the upload", CancellationToken.None);
                        return CopyAccessUndecided();
                    }

                    // Fix round 1 (C-2): once SPE's own hash has found a canonical, the reads that decide what becomes of this request's
                    // upload (the caller's rights, the owner question, the canonical's container) are UNDECIDED if any of them throws or
                    // is cancelled (a caller who disconnects mid-decision included): the own upload is removed (the removal does not run
                    // on the request's token), the job is recorded Failed and the save refuses retryable, naming nothing. Never widened
                    // to a save where no canonical was found.
                    if (editableIdentity.CanonicalDocumentId is { } canonicalFoundAfterUpload)
                    {
                        var uploadHash = editableIdentity.CanonicalHash;
                        try
                        {
                            if (canonicalFoundAfterUpload != foundBeforeUpload)
                            {
                                var canonicalRead = await CallerReadOfCanonicalAsync(canonicalFoundAfterUpload, httpContext, cancellationToken);
                                if (canonicalRead is null)
                                {
                                    // Fix round 1 (item 12, uac-r2 K2): the caller's rights cannot be read. A canonical decided NOT
                                    // secure (the owner question with it as a Secure-only parent, decision D2) is no canonical: the
                                    // document is created unlinked, owned as asked before the upload, in the container it already
                                    // has. A secure canonical, or one whose secure status cannot be decided, refuses retryable with
                                    // the own upload removed.
                                    var security = await CanonicalSecurityAsync(
                                        request, emailCommunicationId, userId, canonicalFoundAfterUpload, cancellationToken);
                                    if (security != CanonicalSecurity.NotSecure)
                                    {
                                        await DeleteOwnCopyUploadAsync(driveId, itemId, upload.ETag, upload.CreatedByThisUpload, uploadHash, canonicalFoundAfterUpload, jobId);
                                        jobRecord = jobRecord with
                                        {
                                            Status = JobStatus.Failed,
                                            CurrentPhase = "CopyAccessUndecided",
                                            CompletedAt = DateTimeOffset.UtcNow
                                        };
                                        await _jobs.RecordAsync(
                                            jobRecord, "The caller's rights on the content's canonical could not be read", CancellationToken.None);
                                        return CopyAccessUndecided();
                                    }

                                    if (!copyUnlinkedRightsUndecided)
                                    {
                                        LogCopyUnlinkedRightsUndecided(jobId);
                                        copyUnlinkedRightsUndecided = true;
                                    }

                                    editableIdentity = editableIdentity with { CanonicalDocumentId = null };
                                }
                                else if (canonicalRead == false)
                                {
                                    // Never linked to a canonical the caller may not read: an independent document, owned as asked
                                    // before the upload. The hash is still stamped.
                                    editableIdentity = editableIdentity with { CanonicalDocumentId = null };
                                }
                            }

                            if (editableIdentity.CanonicalDocumentId is { } canonicalId)
                            {
                                var copyOwner = await _ownershipResolver.ResolveOwnerAsync(
                                    OfficeDocumentPersistence.DocumentOwnershipOf(
                                        request.TargetEntity?.EntityType,
                                        request.TargetEntity?.EntityId,
                                        emailCommunicationId,
                                        Guid.TryParse(userId, out var copyCallerObjectId) ? copyCallerObjectId : null,
                                        canonicalDocumentId: canonicalId) with
                                    {
                                        RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId),
                                    },
                                    cancellationToken);
                                if (!copyOwner.IsOwned)
                                {
                                    await DeleteOwnCopyUploadAsync(driveId, itemId, upload.ETag, upload.CreatedByThisUpload, uploadHash, canonicalId, jobId);

                                    jobRecord = jobRecord with
                                    {
                                        Status = JobStatus.Failed,
                                        CurrentPhase = "OwnerUnresolved",
                                        CompletedAt = DateTimeOffset.UtcNow
                                    };
                                    await _jobs.RecordAsync(jobRecord, copyOwner.Reason, cancellationToken);

                                    return new SaveResponse
                                    {
                                        Success = false,
                                        Error = new SaveError
                                        {
                                            Code = OfficeErrorCodes.RecordOwnerUnresolved,
                                            Message = "This document is identical to an existing document, and an owner could not be "
                                                      + "assigned with that document taken into account, so it was not saved.",
                                            Retryable = false
                                        }
                                    };
                                }

                                // Task 162 (rule 4): a copy whose owner is secure is kept only in a secure container: the pick's own,
                                // or the canonical's own (the upload's drive is its row's verified drive and a secure record claims
                                // it). Anything else: this request's own upload is removed, no row. Fix round 1 (item 5): asked for
                                // EVERY canonical, the one accepted before the upload included (its owner answer may have changed).
                                if (copyOwner.IsSecureOwner && !pickContainerIsSecure
                                    && !await IsCanonicalsSecureContainerAsync(canonicalId, driveId, cancellationToken))
                                {
                                    await DeleteOwnCopyUploadAsync(driveId, itemId, upload.ETag, upload.CreatedByThisUpload, uploadHash, canonicalId, jobId);
                                    jobRecord = jobRecord with
                                    {
                                        Status = JobStatus.Failed,
                                        CurrentPhase = "SecureCopyPlacement",
                                        CompletedAt = DateTimeOffset.UtcNow
                                    };
                                    await _jobs.RecordAsync(jobRecord, "A secure copy's container is not its canonical's secure container", cancellationToken);
                                    return SecureCopyPlacementRefusal();
                                }

                                owningTeamId = copyOwner.OwningTeamId;
                                createdByPersonId = copyOwner.CreatedByPerson;
                            }
                        }
                        catch (Exception ex)
                        {
                            // C-2: a fault or a cancellation in a decision read. The removal and the refusal never throw, so nothing
                            // above has removed the upload yet when this runs. Ids and a code only.
                            _logger.LogWarning(
                                ex, "office_copy_decision_undecided: job {JobId}; the decision after the upload could not be made.", jobId);
                            await DeleteOwnCopyUploadAsync(driveId, itemId, upload.ETag, upload.CreatedByThisUpload, uploadHash, canonicalFoundAfterUpload, jobId);
                            jobRecord = jobRecord with
                            {
                                Status = JobStatus.Failed,
                                CurrentPhase = "CopyAccessUndecided",
                                CompletedAt = DateTimeOffset.UtcNow
                            };
                            await _jobs.RecordAsync(
                                jobRecord, "The decision about the content's canonical could not be made", CancellationToken.None);
                            return CopyAccessUndecided();
                        }
                    }
                }

                // Create Document record with SPE pointers
                var (documentId, wasContentDuplicate, relatedCommunicationId) = await _documentPersistence.CreateDocumentWithSpePointersAsync(
                    request,
                    driveId,
                    itemId,
                    webUrl,
                    storedFileName,
                    documentName ?? fileName,
                    fileSize,
                    userId,
                    cancellationToken,
                    // FR-02 (task 014): the id already stamped into the uploaded bytes becomes this row's
                    // primary key, so the stored file self-identifies as the record that owns it.
                    preAssignedDocumentId,
                    // Task 080: resolved (or refused) before anything was written — see RECORD OWNERSHIP above.
                    owningTeamId,
                    createdByPersonId,
                    // Task 130: the email's communication — the document is created linked to it (or Restricted). 194b
                    // R4-2: resolved above for the owner question, so final (no second lookup).
                    emailCommunicationId: emailCommunicationId,
                    jobId: jobId,
                    emailMessageIdFallback: emailMessageIdFallback,
                    emailCommunicationResolved: emailCommunicationResolved,
                    // V-fix 3: the identity the owner question above was asked with, so the create links exactly that canonical.
                    editableContentIdentity: editableIdentity,
                    // Task 162 gate F1 (option A): only when the copy was placed in its canonical's secure container AND links that
                    // same canonical (the guards above refuse any other canonical after the upload): S, the record that claims it.
                    secureContainerRecord: canonicalSecureContainerRecord is not null
                                           && editableIdentity?.CanonicalDocumentId is { } linkedCanonical
                                           && linkedCanonical == preUploadCanonicalId
                        ? canonicalSecureContainerRecord
                        : null,
                    // Task 095: the from-email submission's .eml is own-Restricted and marked in this create.
                    submissionNarrowing: submission is not null,
                    // Task 155b-2: the communication's filing (a Resolved C) and the .eml's Access Permission, in this create (task
                    // 155g: or the standalone attachment's).
                    emailFilingAtCreate: emailSaveFiling?.AtCreate);

                if (submission is not null)
                {
                    submission.ContentDuplicate = wasContentDuplicate;
                    submission.EmlDocumentId = wasContentDuplicate ? null : documentId;
                }

                // Task 155b-2: the create helper's steps after a create it planned (the re-filed-meanwhile check and the secure
                // sharee mirror for a filed .eml or standalone attachment; the look at C after a create planned while C was not yet confirmed). Never
                // throws. Nothing was created for a content duplicate.
                if (!wasContentDuplicate && emailSaveFiling is { Plan: { } createPlan } && emailCommunicationId is { } plannedFor)
                {
                    await _filingMirror.AtCreate.AfterCreateAsync(documentId, plannedFor, emailSaveFiling.Current, createPlan);
                    emailFiledTo = await EmailFiledToAsync(request, emailSaveFiling, cancellationToken);
                }

                // FR-C3 (email-communication-intelligence-r2, R-3): the content is byte-identical to an existing
                // canonical document (returned as `documentId`). No second document was created — and there is
                // nothing new to finalize: the canonical already carries its Email/Attachment artifacts + AI, so
                // re-running finalization would only duplicate them and re-spend AI on identical bytes. Skip the
                // whole downstream pipeline, clean up the upload (gate-after-write), and complete the job. The
                // detector already notified the user (the notification names no other document). Cleanup is best-effort (never fails the save).
                // The `finally` below still disposes the content stream.
                //
                // Task 046: the upload is deleted ONLY when no sprk_document points at it. The create upload above is
                // path-keyed under ConflictBehavior.Replace, so a name that already exists in the container lands on
                // THAT existing item — the canonical's own file (the detector's canonical lookup does not exclude the
                // probed item's row) or another document's. "The item this request just uploaded" is then not a
                // transient blob, and deleting it destroyed that document's file while this save reported success.
                // The guard sits here, in the caller that deletes, not in the shared ContentDedupDetector: the
                // detector's answer (the canonical for this content) is right; the delete assumed the rest.
                if (wasContentDuplicate)
                {
                    var uploadIsTransient = await _documentPersistence.IsUploadUnreferencedAsync(
                        itemId, documentId, cancellationToken);
                    if (uploadIsTransient)
                    {
                        await _storageUploader.DeleteFromSpeAsync(driveId, itemId, cancellationToken);
                    }

                    jobRecord = jobRecord with
                    {
                        Status = JobStatus.Completed,
                        Progress = 100,
                        CurrentPhase = ContentDuplicatePhase,
                        CompletedAt = DateTimeOffset.UtcNow,
                        // Task 039 (finding 3): names the canonical this save resolved to. No file id: the upload was
                        // either deleted or is some document's own file, and the canonical's file is not re-read here.
                        Result = DocumentResult(documentId, speFileId: null, driveId: null, webUrl: null)
                    };
                    await _jobs.RecordAsync(jobRecord, null, cancellationToken);

                    _logger.LogInformation(
                        "ProcessingJob {JobId} completed: content duplicate of canonical document {DocumentId}; finalization skipped, upload cleanup attempted: {CleanupAttempted}.",
                        jobId, documentId, uploadIsTransient);

                    // Task 143 (owner A1): an Attachment save says it is already in Spaarke, and names the existing document.
                    // The name is read app-only here; the ENDPOINT withholds it and the id unless the caller holds Read on
                    // that document and the external narrowing shows it (ADR-008), as the collision refusal's identity is.
                    var isAttachmentDuplicate = request.ContentType == SaveContentType.Attachment;
                    var existingName = isAttachmentDuplicate
                        ? await _documentPersistence.FindDocumentNameAsync(documentId, cancellationToken)
                        : null;

                    return new SaveResponse
                    {
                        Success = true,
                        Duplicate = false, // NOT an idempotent job replay — this is a content dedup (the detector notified the user; it names no other document)
                        JobId = jobId,
                        StatusUrl = $"/api/office/jobs/{jobId}",
                        StreamUrl = $"/api/office/jobs/{jobId}/stream",
                        EmailFiling = emailFiling,
                        ContentDuplicate = isAttachmentDuplicate,
                        ExistingDocument = existingName is null
                            ? null
                            : new ExistingDocumentReference { Id = documentId, Name = existingName }
                    };
                }

                // R3 task 082 — FR-2P2.6 + Q2 fire-and-forget membership event.
                // Per event-source-inventory §3B (line 64), POST /office/save creates a sprk_document owned by the
                // business-unit default owner TEAM resolved above (RECORD OWNERSHIP). UAC-r2 task 152 (ADR-034 A3):
                // the event states that real owner — PersonIdType=Team, PersonId=owningTeamId — the same key
                // MembershipReconciliationJob builds for this row, instead of the caller's AAD oid as a User.
                // When MembershipEventPublisherOptions.Enabled=false (default), the Null peer logs + returns
                // (ADR-032 P2). The Task is discarded explicitly: fire-and-forget, never throws.
                _ = PublishSavedDocumentOwnerAsync(
                    _membershipEventPublisher,
                    _genericEntityService,
                    documentId,
                    owningTeamId,
                    correlationId,
                    _logger,
                    cancellationToken);

                // Update job status to records created
                jobRecord = jobRecord with
                {
                    Progress = 50,
                    CurrentPhase = "RecordsCreated"
                };
                await _jobs.RecordAsync(jobRecord, null, cancellationToken);

                // ALWAYS queue finalization job - it creates EmailArtifact/AttachmentArtifact records
                // and optionally triggers AI processing based on TriggerAiProcessing flag in payload
                await _jobQueue.QueueUploadFinalizationAsync(
                    jobId,
                    idempotencyKey,
                    correlationId,
                    userId,
                    request,
                    driveId,
                    itemId,
                    fileName,
                    fileSize,
                    documentId,
                    isVersionSave: false,
                    owningTeamId,
                    cancellationToken,
                    createdByPersonId,
                    // Task 130: the email's communication, so the worker creates the attachment children linked to it —
                    // null for an email-derived save whose document was created Restricted (its children are too).
                    relatedCommunicationId: relatedCommunicationId,
                    // Task 155c: the filing and Access Permission decided above for the .eml, carried so the attachment children
                    // (and the worker's fallback create) take exactly it; never decided again in the worker. Task 155g: a standalone
                    // attachment's decision is carried the same way, for the worker's fallback create of its document.
                    emailFilingDecision: relatedCommunicationId is not null && emailSaveFiling?.AtCreate is { } decided
                        ? decided.ToPayload(emailSaveFiling.Current)
                        : null);

                // Mark job as complete - background workers will process asynchronously
                // User sees immediate success while AI processing continues in background. The save's view (task 060)
                // keeps that answer even while the finalization workers move the row's pipeline columns again.
                jobRecord = jobRecord with
                {
                    Status = JobStatus.Completed,
                    Progress = 100,
                    CurrentPhase = "Complete",
                    CompletedAt = DateTimeOffset.UtcNow,
                    Result = DocumentResult(documentId, itemId, driveId, webUrl) // task 039 (finding 3)
                };
                await _jobs.RecordAsync(jobRecord, null, cancellationToken);

                _logger.LogInformation(
                    "ProcessingJob {JobId} completed, file uploaded to SPE, document {DocumentId} created. Background workers queued for finalization.",
                    jobId,
                    documentId);
            }
            finally
            {
                contentStream?.Dispose();
            }

            // Step 6: Return success response with job tracking URLs
            return new SaveResponse
            {
                Success = true,
                Duplicate = false,
                JobId = jobId,
                StatusUrl = $"/api/office/jobs/{jobId}",
                StreamUrl = $"/api/office/jobs/{jobId}/stream",
                EmailFiling = emailFiling,
                EmailFiledTo = emailFiledTo
            };
        }
        catch (SdapProblemException refusal)
        {
            // A DELIBERATE refusal, not a server fault (unified-access-control-r2 task 155, merged with task 075):
            // RecordContainerResolver refuses with a stable reason code when it cannot show where this save's bytes may
            // go — container_record_not_found, container_ancestor_unverifiable, secure_record_container_missing, … —
            // and nothing has been uploaded. Task 075's catch-all below turns UNEXPECTED exceptions into a generic 500;
            // a refusal must instead reach the pane with its own code and its client-facing text (SdapProblemException
            // carries RFC 7807 Title/Detail, never server internals), in the save's pre-existing refusal shape.
            _logger.LogWarning(
                "Save for {ContentType} by user {UserId} was refused ({Code}, HTTP {Status}); nothing was uploaded",
                request.ContentType, userId, refusal.Code, refusal.StatusCode);

            if (jobId != Guid.Empty && jobRecord is not null)
            {
                await _jobs.RecordAsync(
                    jobRecord with
                    {
                        Status = JobStatus.Failed,
                        CurrentPhase = "Failed",
                        CompletedAt = DateTimeOffset.UtcNow
                    },
                    refusal.Code,
                    CancellationToken.None);
            }

            return new SaveResponse
            {
                Success = false,
                Error = new SaveError
                {
                    Code = refusal.Code,
                    Message = refusal.Detail ?? refusal.Title,
                    // A 5xx refusal is transient. So is container_ancestor_stale (task 156), although it is a 409: the
                    // refusal itself enqueued the re-stamp that makes the same save succeed, and its text tells the user
                    // to try again in a minute. Every other 4xx refusal is permanent until the data changes.
                    Retryable = refusal.StatusCode >= 500
                        || string.Equals(refusal.Code, RecordContainerResolver.AncestorStaleCode, StringComparison.Ordinal)
                }
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to create save job for {ContentType} by user {UserId}: {ErrorMessage}",
                request.ContentType,
                userId,
                ex.Message);

            // Task 039 (finding 2): a save that throws AFTER its ProcessingJob exists must not leave that job
            // Queued/Running. The idempotency lookup answers any retry with a job that did not fail, so a job
            // stranded mid-flight would make every retry a "duplicate" of a save that never finished. Recorded with
            // CancellationToken.None so a client disconnect cannot skip it; the update itself is best-effort.
            if (jobId != Guid.Empty && jobRecord is not null)
            {
                await _jobs.RecordAsync(
                    jobRecord with
                    {
                        Status = JobStatus.Failed,
                        CurrentPhase = "Failed",
                        CompletedAt = DateTimeOffset.UtcNow
                    },
                    ex.Message,
                    CancellationToken.None);
            }

            // Task 075: a server fault, so the caller gets a generic message and the endpoint renders a 500. The
            // exception (logged above, with the request's correlation id) never goes on the wire: its message can
            // carry server internals, and the full ex.ToString() this used to attach carried the stack trace.
            return new SaveResponse
            {
                Success = false,
                Error = new SaveError
                {
                    Code = OfficeErrorCodes.InternalError,
                    Message = "The save could not be completed. Try again; if it keeps failing, contact support with the correlation id.",
                    Retryable = true
                }
            };
        }
    }

    /// <summary>
    /// Task 131 (#2171): the wire form of what <see cref="ReconciledEmailFiling"/> did.
    /// <see cref="ReconciledFilingResult.NotApplicable"/> is no outcome at all (<c>null</c>, omitted from the response),
    /// so a save that filed nothing never claims it did.
    /// </summary>
    internal static EmailFilingOutcome? ToEmailFilingOutcome(ReconciledFilingResult result) => result switch
    {
        ReconciledFilingResult.Filed => EmailFilingOutcome.Filed,
        ReconciledFilingResult.AlreadyFiled => EmailFilingOutcome.AlreadyFiled,
        // Task 140: a communication the save confirmed is "already filed" on the wire (the pane says nothing extra). One the save
        // could not confirm (refused or faulted) is FiledUnconfirmed: the pane says it still needs confirming, because a repeat
        // of the save replays this answer and never retries. NotPermitted / Failed would tell the user the email is not in the
        // record's communications, which is false here (it is filed there, only unconfirmed).
        ReconciledFilingResult.Confirmed => EmailFilingOutcome.AlreadyFiled,
        ReconciledFilingResult.ConfirmNotPermitted => EmailFilingOutcome.FiledUnconfirmed,
        ReconciledFilingResult.ConfirmFailed => EmailFilingOutcome.FiledUnconfirmed,
        // Review pass 2: the save's record is on the row but beside another record, Ambiguous, or without its own pair type —
        // still filed there and still in Needs Review, so the pane says so rather than "Filed to …" alone.
        ReconciledFilingResult.NotConfirmable => EmailFilingOutcome.FiledUnconfirmed,
        ReconciledFilingResult.NotPermitted => EmailFilingOutcome.NotPermitted,
        ReconciledFilingResult.Failed => EmailFilingOutcome.Failed,
        _ => null,
    };

    /// <summary>
    /// Task 155b-2: what an email save decided for its <c>.eml</c> under the communication C, before any write.
    /// <see cref="Refusal"/>: the save is refused (nothing written). <see cref="Plan"/>: the create helper's plan when C already
    /// existed (null for a new capture); <see cref="Current"/>: C as that plan read it. <see cref="Governing"/>: C's governing record
    /// when the .eml is filed like C (its container and the record <c>EmailFiledTo</c> names); null when it stays on the pick.
    /// </summary>
    private sealed record EmailSaveFiling(
        SaveResponse? Refusal,
        EmailFilingAtCreate? AtCreate = null,
        EmailDocumentFilingMirror.CreateFiling.Plan? Plan = null,
        Microsoft.Xrm.Sdk.Entity? Current = null,
        Microsoft.Xrm.Sdk.EntityReference? Governing = null)
    {
        /// <summary>The owner of an .eml filed like C: the plan's (asked for the document with C's filing staged). Only when the
        /// .eml is created filed to a record of C's filing (task 155e F1: a Filed plan with no record column keeps the pick).</summary>
        internal Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution? FiledOwner =>
            AtCreate is { IsFiled: true } && Plan is { Outcome: EmailDocumentFilingMirror.CreateFilingOutcome.Filed }
                ? Plan.Owner
                : null;

        /// <summary>Task 155e F2: <see cref="Governing"/> is not C's governing record (C has none) but the first record of its
        /// filing, whose container the .eml takes; a container that cannot be determined for it refuses the save.</summary>
        internal bool GoverningIsFirstFiled { get; init; }
    }

    /// <summary>
    /// Task 155b-2 (#3879, owner D3 and rule M6, uac-r2's refusal rules): the filing of an email save's <c>.eml</c> under its
    /// communication <paramref name="communicationId"/>, decided before anything is written. When the save reconciled to a C
    /// that already existed, C is read app-only and the create helper plans the .eml (a probe: an archive of C, no filing link):
    /// <list type="bullet">
    /// <item>Filed (C is a Resolved email): the caller must hold Read and Append To on EVERY record of C's filing (M5), else the
    /// filter's own 403 naming the pick's type; the .eml takes C's filing, the plan's owner and Access Permission, and the
    /// container of C's governing record.</item>
    /// <item>Undecided: refused — OFFICE_022 for an owner refused, a non-retryable OFFICE_014 for a filing conflict or an Access
    /// Permission not decided, a retryable OFFICE_014 for a read fault (C, an owner, an Access Permission) or any other fault.</item>
    /// <item>Not confirmed (C is not a Resolved email), and every new capture: the .eml stays on the pick (D3) with the Access
    /// Permission its parents give it (the pick and C, through the link); not decided is never refused — the .eml is created
    /// provisional Restricted, linked to C.</item>
    /// </list>
    /// No refusal names a record of C's filing.
    /// </summary>
    private async Task<EmailSaveFiling> DecideEmailSaveFilingAsync(
        SaveRequest request, Guid communicationId, bool reconciledToExisting, string userId,
        Microsoft.AspNetCore.Http.HttpContext httpContext, CancellationToken ct)
    {
        var helper = _filingMirror.AtCreate;
        Microsoft.Xrm.Sdk.Entity? current = null;
        EmailDocumentFilingMirror.CreateFiling.Plan? plan = null;

        if (reconciledToExisting)
        {
            try
            {
                current = await _filingMirror.ReadCurrentAsync(communicationId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Email save: communication {CommunicationId} could not be read to file its email document; nothing was saved.",
                    communicationId);
            }

            if (current is null)
            {
                return new EmailSaveFiling(EmailFilingUndecided(EmailDocumentFilingMirror.CreateFiling.CommunicationUnreadable));
            }

            var probe = new Microsoft.Xrm.Sdk.Entity("sprk_document")
            {
                ["sprk_relatedcommunication"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", communicationId),
            };
            StageEmailDocumentClass(probe, request);
            // Task 155f (C1): the typed create cannot write a value without its record, so such a value is not decided.
            plan = await helper.PlanAsync(
                probe, communicationId, current, Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId), ct,
                valueNeedsItsRecord: true);

            switch (plan.Outcome)
            {
                case EmailDocumentFilingMirror.CreateFilingOutcome.Filed:
                    return await FiledLikeCommunicationAsync(request, communicationId, current, plan, httpContext, ct);
                case EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled:
                    _logger.LogWarning(
                        "Email save: the filing of the email document of communication {CommunicationId} could not be decided ({ReasonCode}); "
                        + "nothing was saved.", communicationId, plan.ReasonCode);
                    return new EmailSaveFiling(EmailFilingUndecided(plan.ReasonCode));
                case EmailDocumentFilingMirror.CreateFilingOutcome.LeftAsBuilt:
                    // Unreachable for the probe, which holds no filing link: undecided, as a fault is.
                    return new EmailSaveFiling(EmailFilingUndecided(EmailDocumentFilingMirror.CreateFiling.PlanFault));

                    // NotConfirmed (C is not a Resolved email) falls through to the D3 path below on purpose (owner D3).
            }
        }

        return await KeepThePickAsync(request, communicationId, plan, current, ct);
    }

    /// <summary>
    /// Owner D3 (task 155b-2), and a Filed plan that names no record column (task 155e F1): the .eml stays on the pick, with the
    /// pick's owner and container and the Access Permission its parents give it (the pick and C, through the link; M6). Never
    /// refused: an undecided Access Permission is created provisional Restricted, linked to C.
    /// </summary>
    private async Task<EmailSaveFiling> KeepThePickAsync(
        SaveRequest request, Guid communicationId, EmailDocumentFilingMirror.CreateFiling.Plan? plan,
        Microsoft.Xrm.Sdk.Entity? current, CancellationToken ct)
    {
        var helper = _filingMirror.AtCreate;

        // Owner D3: the pick's direct lookup and the link to C, as the create writes them — the parents its Access Permission is
        // decided from (M6). Staged by hand: this is the decision's input row, not a create.
        var staged = new Microsoft.Xrm.Sdk.Entity("sprk_document")
        {
            ["sprk_relatedcommunication"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", communicationId),
        };
        // Task 155g: a standalone attachment's row carries its source type, so it is a follower for anything that classifies it.
        if (request.ContentType == SaveContentType.Attachment)
        {
            StageEmailDocumentClass(staged, request);
        }

        if (request.TargetEntity is { } pick && pick.EntityId != Guid.Empty
            && DocumentAssociationMap.AssociationFieldFor(pick.EntityType) is { } pickField)
        {
            staged[pickField.LogicalName] = new Microsoft.Xrm.Sdk.EntityReference(pickField.TargetEntityLogicalName, pick.EntityId);
        }

        // Task 155f (C1): a value the typed create cannot record is not decided, so it takes the provisional Restricted below.
        var access = await helper.DecideAccessOnlyAsync(staged, communicationId, ct, valueNeedsItsRecord: true);
        return new EmailSaveFiling(
            null,
            new EmailFilingAtCreate(new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(), access),
            plan,
            current);
    }

    /// <summary>
    /// Task 155b-2: the .eml of a Resolved C, filed like C (<paramref name="plan"/> is Filed). M5 first: the caller's rights on
    /// every record of the filing, one batch under the caller's token; an unmapped type, an unanswered question, or no Read or no
    /// Append To on any of them refuses with the filter's 403 for the pick. Then the plan's columns are applied to a scratch
    /// request, so a filing the create could not stage is refused here, before any write, not in the create.
    /// </summary>
    private async Task<EmailSaveFiling> FiledLikeCommunicationAsync(
        SaveRequest request, Guid communicationId, Microsoft.Xrm.Sdk.Entity current,
        EmailDocumentFilingMirror.CreateFiling.Plan plan, Microsoft.AspNetCore.Http.HttpContext httpContext, CancellationToken ct)
    {
        var targets = plan.Columns
            .Where(column => column.Value is Microsoft.Xrm.Sdk.EntityReference)
            .ToDictionary(
                column => column.Key,
                column => (Microsoft.Xrm.Sdk.EntityReference?)column.Value,
                StringComparer.OrdinalIgnoreCase);
        var records = targets.Values.OfType<Microsoft.Xrm.Sdk.EntityReference>().ToList();
        if (records.Count == 0)
        {
            // Task 155e F1: C is Resolved, but no record of its filing has a document column (an account, a budget…), so the
            // .eml is filed to none of them: it stays on the pick, with the pick's owner and the Access Permission over the pick
            // and C, exactly as an unconfirmed C (D3). No after-create step of C's filing applies to it.
            _logger.LogInformation(
                "Email save: communication {CommunicationId} is filed to no record a document can carry; the email document stays "
                + "on the picked record.", communicationId);
            return await KeepThePickAsync(
                request, communicationId, EmailDocumentFilingMirror.CreateFiling.Plan.NotConfirmed, current, ct);
        }

        var questions = new List<(string EntitySet, Guid RecordId)>(records.Count);
        foreach (var record in records)
        {
            if (!TryResolveFilingEntitySet(record.LogicalName, out var entitySet))
            {
                _logger.LogWarning(
                    "Email save refused: communication {CommunicationId} is filed to a {EntityType} whose access the save cannot "
                    + "ask; nothing was saved.", communicationId, record.LogicalName);
                return new EmailSaveFiling(InsufficientRightsRefusal());
            }

            questions.Add((entitySet, record.Id));
        }

        var rights = await _callerAccess.GetCallerRightsForRecordsOrUnknownAsync(
            TokenHelper.ExtractBearerTokenOrNull(httpContext), questions, ct);
        for (var i = 0; i < questions.Count; i++)
        {
            var held = i < rights.Count ? rights[i] : null;
            if (held is null)
            {
                // Task 155e F4 (uac-r2: a read fault is a retryable OFFICE_014): no answer (an OBO or transport fault) is not a
                // "no". Ids only; the refusal names no record.
                _logger.LogWarning(
                    "Email save refused: the caller's rights on record {RecordId} of communication {CommunicationId}'s filing could "
                    + "not be read; nothing was saved.", questions[i].RecordId, communicationId);
                return new EmailSaveFiling(EmailFilingUndecided(EmailDocumentFilingMirror.CreateFiling.CommunicationUnreadable));
            }

            if (held is not { } answered || !answered.HasFlag(AccessRights.Read) || !answered.HasFlag(AccessRights.AppendTo))
            {
                // Ids only: the refusal itself names no record of C's filing (M5).
                _logger.LogWarning(
                    "Email save refused: the caller may not file to record {RecordId} of communication {CommunicationId}'s filing "
                    + "({Rights}); nothing was saved.", questions[i].RecordId, communicationId, held?.ToString() ?? "unknown");
                return new EmailSaveFiling(InsufficientRightsRefusal());
            }
        }

        if (!EmailDocumentFilingMap.TryApply(new CreateDocumentRequest { Name = string.Empty, ContainerId = string.Empty }, targets))
        {
            _logger.LogWarning(
                "Email save refused: communication {CommunicationId}'s filing cannot be written to its email document; nothing was "
                + "saved.",
                communicationId);
            return new EmailSaveFiling(InsufficientRightsRefusal());
        }

        var permission = plan.Columns.TryGetValue(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column, out var level)
            ? (level as Microsoft.Xrm.Sdk.OptionSetValue)?.Value
            : null;
        var accessRecord = plan.Columns.TryGetValue(Sprk.Bff.Api.Services.Access.AccessInheritance.Column, out var stored)
            ? stored as string
            : null;

        // Task 155e F2: a C filed only to records the association map does not cover (a service request, an organization) has no
        // governing record; the .eml then takes the container of the first record of its filing, and the pane is told it.
        var governing = EmailDocumentFilingMap.GoverningOf(current, Sprk.Bff.Api.Services.Communication.Engine.RegardingFieldMap.All);
        return new EmailSaveFiling(
            null,
            new EmailFilingAtCreate(
                targets, new EmailDocumentFilingMirror.CreateFiling.AccessDecision(true, permission, accessRecord, null)),
            plan,
            current,
            governing ?? records[0])
        {
            GoverningIsFirstFiled = governing is null,
        };
    }

    /// <summary>
    /// Task 161 (ISS-048, #3988; uac-r2 2026-12-11, option P): the container of a document on the regular path whose owner is
    /// secure while the pick's (or the caller's) container is not: the SECURE container of the communication C the owner was
    /// derived from, read server-side (<see cref="RecordContainerResolver.ResolveForRecordAsync(string, Guid, CancellationToken)"/>
    /// over <c>sprk_communication</c>; never the pick, the request or the client). Anything but a secure container refuses before
    /// any write: no C, no container or a container that is not secure is OFFICE_014, not retryable, naming no record. The
    /// resolver's own refusals and faults propagate to the save's existing answers (<c>secure_record_container_missing</c>, a
    /// transient 5xx, <c>OFFICE_INTERNAL</c>).
    /// </summary>
    private async Task<(string? ContainerId, SaveResponse? Refusal)> ResolveSecureOwnerContainerAsync(
        SaveRequest request,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner,
        Guid? communicationId,
        CancellationToken cancellationToken)
    {
        if (communicationId is { } communication && communication != Guid.Empty)
        {
            var decision = await _containerResolver
                .ResolveForRecordAsync("sprk_communication", communication, cancellationToken)
                .ConfigureAwait(false);

            if (decision.Outcome == ContainerDecisionOutcome.ResolvedSecure && !string.IsNullOrWhiteSpace(decision.ContainerId))
            {
                _logger.LogInformation(
                    "Office save: the {ContentType} document has a secure owner (team {OwningTeamId}); stored in the secure container "
                    + "of communication {CommunicationId}, filed to record {RecordId} as picked.",
                    request.ContentType, owner.OwningTeamId, communication, request.TargetEntity?.EntityId);
                return (decision.ContainerId, null);
            }
        }

        _logger.LogWarning(
            "Office save refused: the {ContentType} document has a secure owner (team {OwningTeamId}), the container for record "
            + "{RecordId} is not a secure record's own, and communication {CommunicationId} gives no secure container; nothing was saved.",
            request.ContentType, owner.OwningTeamId, request.TargetEntity?.EntityId, communicationId);
        return (null, new SaveResponse
        {
            Success = false,
            Error = new SaveError
            {
                Code = OfficeErrorCodes.DataverseError,
                Message = "This item has to be stored with a secure record, and where to store it could not be determined, "
                          + "so it was not saved.",
                Retryable = false,
            },
        });
    }

    /// <summary>
    /// Task 161 B (uac-r2 2026-12-11): before option P stores a document in communication C's secure container, the CALLER must
    /// hold Read on C, asked under the caller's token with M5's primitive
    /// (<see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync"/>)
    /// over the fixed entity set <c>sprk_communications</c> (M5's filing map is not used: it deliberately lists no communication).
    /// Read only: C is not filed to. No answer (an OBO or transport fault) is M5's retryable undecided refusal; no Read is
    /// OFFICE_014, not retryable, naming no record. <see langword="null"/> when allowed, and when there is no C (the placement then
    /// refuses on its own).
    /// </summary>
    private async Task<SaveResponse?> CallerReadOfCommunicationRefusalAsync(
        Guid? communicationId, HttpContext httpContext, CancellationToken cancellationToken)
    {
        if (communicationId is not { } communication || communication == Guid.Empty)
        {
            return null;
        }

        var rights = await _callerAccess.GetCallerRightsForRecordsOrUnknownAsync(
            TokenHelper.ExtractBearerTokenOrNull(httpContext), [(Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.CommunicationEntitySet, communication)], cancellationToken);
        var held = rights.Count > 0 ? rights[0] : null;
        if (held is null)
        {
            _logger.LogWarning(
                "Office save refused: the caller's rights on communication {CommunicationId} could not be read; nothing was saved.",
                communication);
            return EmailFilingUndecided(EmailDocumentFilingMirror.CreateFiling.CommunicationUnreadable);
        }

        if (!held.Value.HasFlag(AccessRights.Read))
        {
            _logger.LogWarning(
                "Office save refused: the item has a secure owner and the caller may not read communication {CommunicationId} "
                + "({Rights}); nothing was saved.", communication, held);
            return new SaveResponse
            {
                Success = false,
                Error = new SaveError
                {
                    Code = OfficeErrorCodes.DataverseError,
                    Message = "This item belongs with a secure record you do not have access to, so it was not saved.",
                    Retryable = false,
                },
            };
        }

        return null;
    }

    /// <summary>The entity set M5's caller-rights probe is asked over for a <c>sprk_document</c> (task 162).</summary>
    private const string DocumentEntitySet = "sprk_documents";

    /// <summary>
    /// Task 162 (#4105, rules 1–2): the canonical a Document create's bytes copy, found BEFORE the upload by the local
    /// <c>quickXorHash</c> of exactly those bytes (<see cref="Sprk.Bff.Api.Services.Documents.SpeQuickXorHash"/>) with the content
    /// dedup's own query (<see cref="Sprk.Bff.Api.Services.Documents.ContentDedupDetector.FindCanonicalForHashAsync"/>), and kept
    /// only for a caller who may Read it (<see cref="CallerReadOfCanonicalAsync"/>). No Read is no canonical: the save goes on as an
    /// independent document, and nothing in its answer reveals the canonical. An undecided answer refuses
    /// (<see cref="CopyAccessUndecided"/>), before any write. A failed lookup (fix round 1, item 4) is undecided too: the same
    /// retryable refusal, before any write, never "no canonical".
    /// Fix round 1 (item 12, uac-r2 K2): an undecided rights answer is split by the canonical's secure status
    /// (<see cref="CanonicalSecurityAsync"/>, decision D2): decided not secure, the save goes on unlinked (no canonical,
    /// <c>UnlinkedRightsUndecided</c> set for the log); secure, or undecided, the retryable refusal before any write.
    /// </summary>
    private async Task<(Guid? CanonicalId, SaveResponse? Refusal, bool UnlinkedRightsUndecided)> PreUploadCanonicalAsync(
        byte[] bytesToUpload,
        SaveRequest request,
        Guid? communicationId,
        string userId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (decided, canonical) = await _dedupDetector.FindCanonicalForHashAsync(
            Sprk.Bff.Api.Services.Documents.SpeQuickXorHash.Compute(bytesToUpload), cancellationToken);
        if (!decided)
        {
            _logger.LogWarning("Office save: the canonical lookup before the upload failed; nothing was saved.");
            return (null, CopyAccessUndecided(), false);
        }

        if (canonical is not { } canonicalId)
        {
            return (null, null, false);
        }

        switch (await CallerReadOfCanonicalAsync(canonicalId, httpContext, cancellationToken))
        {
            case true:
                return (canonicalId, null, false);
            case false:
                return (null, null, false);
        }

        return await CanonicalSecurityAsync(request, communicationId, userId, canonicalId, cancellationToken)
            == CanonicalSecurity.NotSecure
            ? (null, null, true)
            : (null, CopyAccessUndecided(), false);
    }

    /// <summary>Task 162 fix round 1 (item 12, decision D2): what the owner question says about a canonical's secure status.</summary>
    private enum CanonicalSecurity
    {
        /// <summary>No answer: the owner question was refused (an unresolved parent included) or faulted.</summary>
        Undecided,

        /// <summary>The copy's owner is resolved and is not the Secure Record owner team.</summary>
        NotSecure,

        /// <summary>The copy's owner is the Secure Record owner team.</summary>
        Secure,
    }

    /// <summary>
    /// Task 162 fix round 1 (item 12, uac-r2 K2, decision D2): the canonical's secure status, decided with the EXISTING owner
    /// question for the copy, the canonical included as a Secure-only parent (<see cref="OfficeDocumentPersistence.DocumentOwnershipOf"/>
    /// with <c>canonicalDocumentId</c>, as the post-upload copy owner is asked). No new read. A secure owner is
    /// <see cref="CanonicalSecurity.Secure"/>; a resolved owner that is not secure is <see cref="CanonicalSecurity.NotSecure"/>;
    /// a refusal or a fault is <see cref="CanonicalSecurity.Undecided"/>. The caller's own cancellation is rethrown.
    /// </summary>
    private async Task<CanonicalSecurity> CanonicalSecurityAsync(
        SaveRequest request, Guid? communicationId, string userId, Guid canonicalId, CancellationToken cancellationToken)
    {
        try
        {
            var owner = await _ownershipResolver.ResolveOwnerAsync(
                OfficeDocumentPersistence.DocumentOwnershipOf(
                    request.TargetEntity?.EntityType,
                    request.TargetEntity?.EntityId,
                    communicationId,
                    Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null,
                    canonicalDocumentId: canonicalId) with
                {
                    RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId),
                },
                cancellationToken);
            return owner.IsSecureOwner
                ? CanonicalSecurity.Secure
                : owner.IsOwned ? CanonicalSecurity.NotSecure : CanonicalSecurity.Undecided;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Office save: the secure status of canonical document {CanonicalId} could not be decided.", canonicalId);
            return CanonicalSecurity.Undecided;
        }
    }

    /// <summary>
    /// Task 162 fix round 1 (item 11, uac-r2 K1, decision D3): whether the caller's token can be exchanged for a Dataverse token on
    /// their behalf, through the probe's own exchange (<see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe.GetCallerSystemUserIdAsync"/>:
    /// the OBO exchange, then <c>WhoAmI</c> under it). Fails closed: no token, a failed exchange or no caller is <c>false</c>.
    /// </summary>
    private async Task<bool> CallerTokenExchangeSucceedsAsync(HttpContext httpContext, CancellationToken cancellationToken)
        => await _callerAccess.GetCallerSystemUserIdAsync(TokenHelper.ExtractBearerTokenOrNull(httpContext), cancellationToken)
            is { } caller && caller != Guid.Empty;

    /// <summary>
    /// Task 162 fix round 1 (item 12, uac-r2 K2): a copy saved UNLINKED because the caller's rights on its canonical could not be
    /// read and the canonical is decided not secure. The job id and a stable code only.
    /// </summary>
    private void LogCopyUnlinkedRightsUndecided(Guid jobId) =>
        _logger.LogWarning("office_copy_rights_undecided_saved_unlinked: job {JobId}.", jobId);

    /// <summary>
    /// Task 162 (rule 2): whether the CALLER holds Read on <paramref name="canonicalId"/>, asked under the caller's token with M5's
    /// primitive (<see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync"/>)
    /// over the fixed entity set <c>sprk_documents</c>, as <see cref="CallerReadOfCommunicationRefusalAsync"/> asks about C.
    /// <see langword="null"/>: undecided (an OBO or transport fault).
    /// </summary>
    private async Task<bool?> CallerReadOfCanonicalAsync(
        Guid canonicalId, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var rights = await _callerAccess.GetCallerRightsForRecordsOrUnknownAsync(
            TokenHelper.ExtractBearerTokenOrNull(httpContext), [(DocumentEntitySet, canonicalId)], cancellationToken);
        var held = rights.Count > 0 ? rights[0] : null;
        if (held is null)
        {
            _logger.LogWarning(
                "Office save: the caller's rights on canonical document {CanonicalId} could not be read.", canonicalId);
            return null;
        }

        if (!held.Value.HasFlag(AccessRights.Read))
        {
            _logger.LogInformation(
                "Office save: the caller may not read canonical document {CanonicalId}; the content is saved as an independent "
                + "document, not linked to it.", canonicalId);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Task 162 (rule 3, option (a)): the container a secure-owned copy of <paramref name="canonicalId"/> is stored in when the
    /// pick's container is not secure: the canonical ROW's own <c>sprk_graphdriveid</c>, read server-side
    /// (<see cref="OfficeDocumentPersistence.ResolveVersionTargetAsync"/>), accepted only when a secure record claims it
    /// (<see cref="RecordContainerResolver.ResolveOwningRecordAsync"/>). No drive, no secure claimant, or a fault refuses with
    /// <see cref="SecureCopyPlacementRefusal"/>, before any write.
    /// Gate pass 2 (F1): the create writes <c>sprk_related{type}</c> = S app-only, so Dataverse checks nothing about that link. As
    /// task 155e asks for every record a server-written link names (ADR-008 path A), the CALLER must hold Read AND AppendTo on S,
    /// asked under the caller's token with M5's primitive. No answer: the retryable <see cref="CopyAccessUndecided"/>; rights
    /// missing (or a table whose access cannot be asked): <see cref="SecureCopyPlacementRefusal"/>. Both name nothing, before any
    /// write (the job row included).
    /// </summary>
    private async Task<(string? ContainerId, Sprk.Bff.Api.Infrastructure.Dataverse.OwningSecureRecord? SecureRecord, SaveResponse? Refusal)>
        ResolveCanonicalSecureContainerAsync(
            SaveRequest request,
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner,
            Guid canonicalId,
            HttpContext httpContext,
            CancellationToken cancellationToken)
    {
        if (await CanonicalsSecureContainerOrNullAsync(canonicalId, cancellationToken) is { } container)
        {
            // Task 162 gate F1 (option A): the copy is also linked to the secure record S that claims the container
            // (sprk_related{type} = S, in the create), so the document-pointer check finds it hanging off S. A type with no
            // related column the create can write cannot be linked: refused before any write.
            if (OfficeDocumentPersistence.SecureContainerRecordLinkOf(container.SecureRecord.EntityLogicalName) is not { } link)
            {
                _logger.LogWarning(
                    "Office save refused: the copy of canonical {CanonicalId} is stored in the secure container of a {SecureTable}, "
                    + "which has no related document column the create can write; nothing was saved.",
                    canonicalId, container.SecureRecord.EntityLogicalName);
                return (null, null, SecureCopyPlacementRefusal());
            }

            // Gate pass 2 (F1): the link to S is written app-only, so the caller's own Read AND AppendTo on S are checked here,
            // as task 155e checks every record of C's filing. Ids only in the log; the refusals name nothing.
            if (!TryResolveFilingEntitySet(container.SecureRecord.EntityLogicalName, out var secureEntitySet))
            {
                _logger.LogWarning(
                    "Office save refused: the caller's rights on the secure record that claims canonical {CanonicalId}'s container "
                    + "(a {SecureTable}) cannot be asked; nothing was saved.",
                    canonicalId, container.SecureRecord.EntityLogicalName);
                return (null, null, SecureCopyPlacementRefusal());
            }

            var rights = await _callerAccess.GetCallerRightsForRecordsOrUnknownAsync(
                TokenHelper.ExtractBearerTokenOrNull(httpContext),
                [(secureEntitySet, container.SecureRecord.RecordId)],
                cancellationToken);
            var held = rights.Count > 0 ? rights[0] : null;
            if (held is null)
            {
                _logger.LogWarning(
                    "Office save refused: the caller's rights on secure record {RecordId} (the copy of canonical {CanonicalId} would "
                    + "be linked to it) could not be read; nothing was saved.",
                    container.SecureRecord.RecordId, canonicalId);
                return (null, null, CopyAccessUndecided());
            }

            if (!held.Value.HasFlag(AccessRights.Read) || !held.Value.HasFlag(AccessRights.AppendTo))
            {
                _logger.LogWarning(
                    "Office save refused: the caller may not link a document to secure record {RecordId} ({Rights}), which the copy "
                    + "of canonical {CanonicalId} would be linked to; nothing was saved.",
                    container.SecureRecord.RecordId, held.Value, canonicalId);
                return (null, null, SecureCopyPlacementRefusal());
            }

            _logger.LogInformation(
                "Office save: the copy of canonical {CanonicalId} has a secure owner (team {OwningTeamId}); stored in the canonical's "
                + "secure container, filed to record {RecordId} as picked, and linked to the secure record through {Column}.",
                canonicalId, owner.OwningTeamId, request.TargetEntity?.EntityId, link.LogicalName);
            return (container.Drive, container.SecureRecord, null);
        }

        _logger.LogWarning(
            "Office save refused: the copy of canonical {CanonicalId} has a secure owner (team {OwningTeamId}), the container for "
            + "record {RecordId} is not a secure record's own, and the canonical's container is not verified as one; nothing was saved.",
            canonicalId, owner.OwningTeamId, request.TargetEntity?.EntityId);
        return (null, null, SecureCopyPlacementRefusal());
    }

    /// <summary>Task 162 (rule 4): the upload's drive is <paramref name="canonicalId"/>'s own verified secure container.</summary>
    private async Task<bool> IsCanonicalsSecureContainerAsync(Guid canonicalId, string driveId, CancellationToken cancellationToken)
        => RecordContainerResolver.IsSameContainerId(
            (await CanonicalsSecureContainerOrNullAsync(canonicalId, cancellationToken))?.Drive, driveId);

    /// <summary>
    /// Task 162: the canonical row's own drive when a secure record claims it AND the row's pointer is one it may use (the version
    /// save's round-72 check, <see cref="RecordContainerResolver.IsDocumentPointerContainerAllowedAsync(Guid, string?, string?, CancellationToken)"/>,
    /// over the row's own drive and item), with the secure record that claims it (gate F1, option A: the copy is linked to it);
    /// <see langword="null"/> for no row, no drive, no secure claimant, a pointer that is not allowed, or a fault (never thrown:
    /// the callers refuse).
    /// </summary>
    private async Task<(string Drive, Sprk.Bff.Api.Infrastructure.Dataverse.OwningSecureRecord SecureRecord)?> CanonicalsSecureContainerOrNullAsync(
        Guid canonicalId, CancellationToken cancellationToken)
    {
        try
        {
            var canonicalRow = await _documentPersistence.ResolveVersionTargetAsync(canonicalId, cancellationToken);
            var drive = canonicalRow?.DriveId?.Trim();
            if (string.IsNullOrWhiteSpace(drive))
            {
                return null;
            }

            var claimant = await _containerResolver.ResolveOwningRecordAsync(drive, cancellationToken);
            if (claimant is null)
            {
                return null;
            }

            // Fix round 1 (item 1): a row's drive is trusted only when its pointer verifies, as a version save's target is
            // (ResolveVersionTargetAsync): a re-pointed canonical row must not choose where a secure copy is stored.
            if (!await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                    canonicalId, drive, canonicalRow!.ItemId, cancellationToken))
            {
                _logger.LogWarning(
                    "Office save: the storage pointer of canonical document {CanonicalId} could not be verified; its container is "
                    + "not used.", canonicalId);
                return null;
            }

            return (drive, claimant);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Office save: the container of canonical document {CanonicalId} could not be verified.", canonicalId);
            return null;
        }
    }

    /// <summary>
    /// Task 162 (rule 5, amended 2026-12-11): removes THIS request's own upload of content that matches a canonical whose copy
    /// could not be kept. Used by the post-upload guards and the V-fix 3 refusal.
    /// <list type="number">
    /// <item>The ids are the ones this request's own upload returned (<c>upload.DriveId</c> / <c>upload.ItemId</c>), held in
    /// memory: never a request field, never a lookup by name or path.</item>
    /// <item>Immediately before the delete, no row may reference the item (<see cref="OfficeDocumentPersistence.IsUploadUnreferencedByAnyRowAsync"/>:
    /// documents and attachments). A referenced item, or a failed read, deletes nothing.</item>
    /// <item>The permanent delete (driveItem <c>permanentDelete</c>, behind the container ownership guard). On any failure, the
    /// recycle-bin delete, with an error-level alert for a manual purge. Never a purge from the recycle bin.</item>
    /// </list>
    /// Fix round 1 (item 2): the whole removal runs on its own token (<see cref="CancellationToken.None"/> bounded by
    /// <see cref="OwnCopyUploadRemovalTimeout"/>), never the request's: a caller who disconnects after the upload must not leave
    /// the secure content in a shared container. <c>office_copy_upload_in_recycle_bin</c> is logged only when the recycle-bin
    /// delete is confirmed; every other outcome that removes nothing (a referenced item, a failed reference read, both deletes
    /// failing, a timeout or fault) logs the error-level <c>office_copy_upload_not_removed</c> with a stable reason. Never throws.
    /// Fix round 1 (item 6, decision D1): after the reference re-check and before any delete, the item's CURRENT SPE hash must
    /// equal <paramref name="uploadHash"/>, the hash SPE gave this request's own identity read after the upload
    /// (<see cref="OfficeDocumentPersistence.ResolveEditableContentIdentityAsync"/>). No baseline, an unreadable hash or a
    /// different one (the item was reclaimed or rewritten meanwhile) deletes nothing.
    /// Gate pass 1 (K3): the permanent delete is conditional on <paramref name="uploadETag"/>, the eTag this request's own upload
    /// returned (<c>If-Match</c>), which closes the gap between the re-checks above and the delete. A 412 (the item changed) deletes
    /// NOTHING and does not fall back to the recycle-bin delete: <c>office_copy_upload_not_removed</c>, reason
    /// <c>item_changed_since_upload</c>. An upload that returned no eTag is never permanently deleted: the recycle-bin delete, with
    /// the alert's reason <c>no_etag</c>.
    /// Gate pass 1 (F4): only an item this request CREATED (<paramref name="createdByThisUpload"/>,
    /// <see cref="OfficeStorageUploader.UploadResult.CreatedByThisUpload"/>) may be permanently deleted. An item the upload reclaimed
    /// (the name-collision reclaim of an orphan, <see cref="ConflictBehavior.Replace"/>) existed before, with its own version
    /// history: it goes to the recycle bin instead, with the alert's reason <c>reclaimed_item_not_permanently_deleted</c>.
    /// Ids and a stable code only in the log, never a file name.
    /// </summary>
    private async Task DeleteOwnCopyUploadAsync(
        string driveId, string itemId, string? uploadETag, bool createdByThisUpload, string? uploadHash, Guid canonicalId, Guid jobId)
    {
        using var removal = new CancellationTokenSource(OwnCopyUploadRemovalTimeout);
        var removalToken = removal.Token;
        try
        {
            if (!await _documentPersistence.IsUploadUnreferencedByAnyRowAsync(itemId, canonicalId, removalToken))
            {
                LogOwnCopyUploadNotRemoved(jobId, driveId, itemId, canonicalId, "referenced_or_unreadable");
                return;
            }

            var currentHash = string.IsNullOrWhiteSpace(uploadHash)
                ? null
                : await _storageUploader.ReadQuickXorHashAsync(driveId, itemId, removalToken);
            if (currentHash is null || !string.Equals(currentHash, uploadHash, StringComparison.Ordinal))
            {
                LogOwnCopyUploadNotRemoved(jobId, driveId, itemId, canonicalId, "content_not_confirmed");
                return;
            }

            string recycleReason;
            if (!createdByThisUpload)
            {
                // F4: never destroy the version history of an item this request did not create.
                recycleReason = "reclaimed_item_not_permanently_deleted";
            }
            else if (string.IsNullOrWhiteSpace(uploadETag))
            {
                // K3: without the upload's own eTag the permanent delete cannot be made conditional, so it is not sent.
                recycleReason = "no_etag";
            }
            else
            {
                var outcome = await _storageUploader.PermanentDeleteFromSpeAsync(driveId, itemId, uploadETag, removalToken);
                if (outcome == OfficeStorageUploader.PermanentDeleteOutcome.Deleted)
                {
                    _logger.LogInformation(
                        "office_copy_upload_permanently_deleted: job {JobId}, drive {DriveId}, item {ItemId}, canonical {CanonicalId}.",
                        jobId, driveId, itemId, canonicalId);
                    return;
                }

                if (outcome == OfficeStorageUploader.PermanentDeleteOutcome.PreconditionFailed)
                {
                    // K3: the item changed after this request's upload. It is no longer provably the own upload: nothing is
                    // deleted, and no other delete is tried. Gate pass 2 (F2): never retried either, not even when the hash is
                    // unchanged: an identical-bytes Replace (a retried or double-clicked save) moves the eTag but not the hash, so
                    // the item may now be another request's.
                    LogOwnCopyUploadNotRemoved(jobId, driveId, itemId, canonicalId, "item_changed_since_upload");
                    return;
                }

                // NotFound as well as Failed: a recycle-bin delete of an item that is really gone also answers "not found" and
                // removes nothing, while one that a 404 misreported is at least taken out of the shared container.
                recycleReason = outcome == OfficeStorageUploader.PermanentDeleteOutcome.NotFound ? "not_found" : "delete_failed";
            }

            if (await _storageUploader.DeleteFromSpeAsync(driveId, itemId, removalToken))
            {
                _logger.LogError(
                    "office_copy_upload_in_recycle_bin: job {JobId}, drive {DriveId}, item {ItemId}, canonical {CanonicalId}, reason {Reason}.",
                    jobId, driveId, itemId, canonicalId, recycleReason);
                return;
            }

            LogOwnCopyUploadNotRemoved(jobId, driveId, itemId, canonicalId, recycleReason);
        }
        catch (OperationCanceledException)
        {
            LogOwnCopyUploadNotRemoved(jobId, driveId, itemId, canonicalId, "timed_out");
        }
        catch (Exception)
        {
            LogOwnCopyUploadNotRemoved(jobId, driveId, itemId, canonicalId, "fault");
        }
    }

    /// <summary>Task 162 fix round 1 (item 2): how long the removal of a save's own upload may take, whatever the request does.</summary>
    private static readonly TimeSpan OwnCopyUploadRemovalTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Task 162 fix round 1 (item 2): the alert for an own upload that is NOT removed (still live in its container, or its state
    /// unknown). Ids and a stable reason code only.
    /// </summary>
    private void LogOwnCopyUploadNotRemoved(Guid jobId, string driveId, string itemId, Guid canonicalId, string reason) =>
        _logger.LogError(
            "office_copy_upload_not_removed: job {JobId}, drive {DriveId}, item {ItemId}, canonical {CanonicalId}, reason {Reason}.",
            jobId, driveId, itemId, canonicalId, reason);

    /// <summary>
    /// Task 162: the refusal for a secure-owned copy whose secure container cannot be determined (OFFICE_014, not retryable). The
    /// same words as task 161's placement refusal; it names no record.
    /// </summary>
    private static SaveResponse SecureCopyPlacementRefusal() => new()
    {
        Success = false,
        Error = new SaveError
        {
            Code = OfficeErrorCodes.DataverseError,
            Message = "This item has to be stored with a secure record, and where to store it could not be determined, so it was "
                      + "not saved.",
            Retryable = false,
        },
    };

    /// <summary>
    /// Task 162 (rule 2): M5's undecided refusal (OFFICE_014, retryable; <see cref="EmailFilingUndecided"/>'s code and flag) for
    /// a copy whose canonical's rights could not be read. Its words name nothing and do not say what the content matches.
    /// </summary>
    private static SaveResponse CopyAccessUndecided() => new()
    {
        Success = false,
        Error = new SaveError
        {
            Code = OfficeErrorCodes.DataverseError,
            Message = "This save could not be completed right now, so nothing was saved. Try again.",
            Retryable = true,
        },
    };

    /// <summary>
    /// Task 162: a Document save's decoded content, or <see langword="null"/> when it is absent or not Base64 (the Document arm
    /// then refuses as before, after its job row).
    /// </summary>
    private static byte[]? DecodeDocumentContentOrNull(DocumentMetadata? document)
    {
        if (document is null || string.IsNullOrEmpty(document.ContentBase64))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(document.ContentBase64);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Task 161 F-A / A: the container an attachments add (task 138's key-matched add when not Filed, task 141's named add) compares
    /// its <c>.eml</c>'s drive with; a mismatch is the caller's answer (the duplicate, or OFFICE_009). The pick's (or the caller's)
    /// container (<see cref="ResolveContainerAsync"/>), except when it is not secure and:
    /// <list type="bullet">
    /// <item>differs from the drive, and option P stored the <c>.eml</c> in its row's C's secure container
    /// (<see cref="IsEmlInItsSecureOwnersContainerAsync"/>, F-A): the drive, so the add proceeds there;</item>
    /// <item>differs from the drive, and Spaarke itself stored the <c>.eml</c> in the shared email archive
    /// (<see cref="IsEmlInItsCommunicationsArchiveAsync"/>, task 171): the drive, so the children are kept with their email;</item>
    /// <item>is the drive, and the children may be secure-owned (<see cref="AddsChildrenMayBeSecureOwnedAsync"/>, A: an <c>.eml</c>
    /// saved before option P; #4103 repairs it): <see cref="string.Empty"/>, so the add gets the mismatch answer.</item>
    /// </list>
    /// <paramref name="communicationId"/> is the <c>.eml</c> row's own C, never the request's.
    /// </summary>
    private async Task<(string ContainerId, bool BesideArchivedEml)> AttachmentAddExpectedContainerAsync(
        SaveRequest request,
        EmailAttachmentAddPlanner.Plan plan,
        Guid? communicationId,
        string userId,
        CancellationToken cancellationToken)
    {
        var (currentContainer, currentIsSecure) = await ResolveContainerAsync(request, userId, cancellationToken);
        if (currentIsSecure)
        {
            return (currentContainer, false);
        }

        if (!string.Equals(currentContainer, plan.DriveId, StringComparison.Ordinal))
        {
            if (await IsEmlInItsSecureOwnersContainerAsync(request, plan, communicationId, userId, cancellationToken))
            {
                return (plan.DriveId, false);
            }

            return await IsEmlInItsCommunicationsArchiveAsync(request, plan, communicationId, userId, cancellationToken)
                ? (plan.DriveId, true)
                : (currentContainer, false);
        }

        return await AddsChildrenMayBeSecureOwnedAsync(request, plan, communicationId, userId, cancellationToken)
            ? (string.Empty, false)
            : (currentContainer, false);
    }

    /// <summary>
    /// Task 161 F-A / A: the owner an attachments add resolves (the add's own owner question: the pick, the .eml row's own C, the
    /// caller; the same <c>DocumentOwnershipOf</c> call its owner step makes) and the team its children get from it: the
    /// <c>.eml</c> row's own team when its filing is copied (task 155e F3: a C, a copyable filing, a team), else that owner's.
    /// </summary>
    private async Task<(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution Owner, Guid? ChildrenTeam)> AddOwnerAsync(
        SaveRequest request,
        EmailAttachmentAddPlanner.Plan plan,
        Guid? communicationId,
        string userId,
        CancellationToken cancellationToken)
    {
        var owner = await _ownershipResolver.ResolveOwnerAsync(
            OfficeDocumentPersistence.DocumentOwnershipOf(
                request.TargetEntity?.EntityType,
                request.TargetEntity?.EntityId,
                communicationId,
                Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null) with
            {
                RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId),
            },
            cancellationToken);
        var childrenTeam = communicationId is { } c && c != Guid.Empty
            && EmailFilingAtCreate.CopyOfEmlFiling(plan.Filing) is not null && plan.Filing is { OwningTeamId: { } emlTeam }
                ? emlTeam
                : owner.IsOwned ? owner.OwningTeamId : null;
        return (owner, childrenTeam);
    }

    /// <summary>
    /// Task 161 A (uac-r2 2026-12-11): whether an attachments add's children MAY be owned by the Secure Record owner team, for an
    /// <c>.eml</c> kept in the pick's (or the caller's) container that is not a secure record's own: <see langword="true"/> refuses
    /// the add (an <c>.eml</c> saved before option P; #4103 repairs it). Rule 1: the children's team (<see cref="AddOwnerAsync"/>)
    /// is the add's resolved owner's: the resolver's own <c>IsSecureOwner</c> answers, with no further read (an ordinary add reads
    /// nothing new). Rule 2: only the .eml's copied team (155e F3) that differs from it is checked against this environment's
    /// Secure team, read (<see cref="Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer.ResolveSecureOwnerTeamForCopyGateAsync"/>,
    /// the field-mapping copy gates' rule) and compared. The Secure team that cannot be told, or any fault, is
    /// <see langword="true"/> (fail closed); no Secure team in this environment, or another team, is <see langword="false"/>.
    /// </summary>
    private async Task<bool> AddsChildrenMayBeSecureOwnedAsync(
        SaveRequest request,
        EmailAttachmentAddPlanner.Plan plan,
        Guid? communicationId,
        string userId,
        CancellationToken cancellationToken)
    {
        try
        {
            var (owner, childrenTeam) = await AddOwnerAsync(request, plan, communicationId, userId, cancellationToken);
            if (childrenTeam is not { } team)
            {
                return false; // no team: the add's owner step refuses it (OFFICE_022), as today
            }

            // Rule 1: the children's team IS the add's resolved owner's: the resolver has decided whether it is secure; no read.
            if (owner.IsOwned && owner.OwningTeamId == team)
            {
                return owner.IsSecureOwner;
            }

            // Rule 2: the .eml's copied team (155e F3) differs from the resolved owner's: this environment's Secure team is read.
            var (secureTeam, undetermined) = await Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer
                .ResolveSecureOwnerTeamForCopyGateAsync(_genericEntityService, _configuration, cancellationToken)
                .ConfigureAwait(false);
            if (undetermined is not null)
            {
                _logger.LogWarning(
                    "Email attachments add refused: whether the children of .eml document {DocumentId} are secure-owned could not be "
                    + "told ({Reason}); nothing is added.", plan.EmlDocumentId, undetermined);
                return true;
            }

            return secureTeam == team;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Email attachments add refused: whether the children of .eml document {DocumentId} are secure-owned could not be "
                + "read; nothing is added.", plan.EmlDocumentId);
            return true;
        }
    }

    /// <summary>
    /// Task 161 F-A: whether an attachments add (task 138's key-matched add, task 141's named add) to <paramref name="plan"/>'s
    /// <c>.eml</c>, whose drive is not the pick's (or the caller's) container, which is not secure, finds the <c>.eml</c> where
    /// option P stored it: the SECURE container of the <c>.eml</c> row's own communication C (<paramref name="communicationId"/>,
    /// never the request's Message-ID), for children whose owner is secure. The children's owner is the one the add gives them: the
    /// <c>.eml</c> row's own team when its filing is copied (task 155e F3), else the add's resolved owner; both are asked the add's
    /// own owner question (the pick, C, the caller), and the answer must be the Secure Record owner team, and the copied team that
    /// same team. The container is P's (<see cref="ResolveSecureOwnerContainerAsync"/>) and must equal the <c>.eml</c>'s drive.
    /// Anything else, and any fault, is <see langword="false"/>: the caller keeps its compare's answer (fail closed).
    /// </summary>
    private async Task<bool> IsEmlInItsSecureOwnersContainerAsync(
        SaveRequest request,
        EmailAttachmentAddPlanner.Plan plan,
        Guid? communicationId,
        string userId,
        CancellationToken cancellationToken)
    {
        if (communicationId is not { } communication || communication == Guid.Empty)
        {
            return false;
        }

        try
        {
            var (owner, childrenTeam) = await AddOwnerAsync(request, plan, communication, userId, cancellationToken);
            if (!owner.IsOwned || !owner.IsSecureOwner || owner.OwningTeamId is not { } secureTeam || childrenTeam != secureTeam)
            {
                return false;
            }

            var (secureContainerId, refusal) = await ResolveSecureOwnerContainerAsync(request, owner, communication, cancellationToken);
            return refusal is null && string.Equals(secureContainerId, plan.DriveId, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Email attachments add: could not tell whether .eml document {DocumentId} is in its secure owner's container; "
                + "answering as for a container that differs",
                plan.EmlDocumentId);
            return false;
        }
    }

    /// <summary>
    /// Task 171: whether <paramref name="plan"/>'s <c>.eml</c> is where Spaarke's own archiving puts it. An email sent from
    /// Spaarke, or captured from a mailbox, is stored in <c>Communication:ArchiveContainerId</c> whatever record it is filed to, so
    /// its drive differs from the record's business-unit container and every add to it was refused (OFFICE_009).
    /// <see langword="true"/> only when the .eml row's own communication (<paramref name="communicationId"/>, never the request's)
    /// resolves NOW, by the archiver's own rule (<see cref="RecordContainerResolver.DeriveCommunicationContainersAsync"/>), to a
    /// container that is not secure and is the <c>.eml</c>'s drive, and the children cannot be secure-owned
    /// (<see cref="AddsChildrenMayBeSecureOwnedAsync"/>). The caller has already refused a secure pick. The attachment's bytes are
    /// already in that container, inside the <c>.eml</c>. An undecided communication, or a fault, is <see langword="false"/>.
    /// </summary>
    private async Task<bool> IsEmlInItsCommunicationsArchiveAsync(
        SaveRequest request,
        EmailAttachmentAddPlanner.Plan plan,
        Guid? communicationId,
        string userId,
        CancellationToken cancellationToken)
    {
        if (communicationId is not { } communication || communication == Guid.Empty)
        {
            return false;
        }

        var archive = await _containerResolver.DeriveCommunicationContainersAsync(
            communication, cancellationToken, archiveOnly: true);
        return archive is { Decided: true, IsSecure: false }
            && archive.Allows(plan.DriveId)
            && !await AddsChildrenMayBeSecureOwnedAsync(request, plan, communication, userId, cancellationToken);
    }

    /// <summary>
    /// Task 155b-2 / 155e F2 / 155f C2: the container of an email document filed like its Resolved communication — the container
    /// of the record it is placed with (<see cref="EmailSaveFiling.Governing"/>: C's governing record, else the first record of its
    /// filing) — or the refusal, before any write. The ONE derivation for the Filed path: the create (task 155b-2, 155g) and the
    /// key-matched attachments add of such an <c>.eml</c> (task 155h), which compares it with the <c>.eml</c>'s drive.
    /// <list type="bullet">
    /// <item>F2: for a first-filed record, a container that cannot be determined refuses: OFFICE_014, not retryable for the
    /// resolver's FailClosed or a 4xx, retryable for a 5xx or any other fault. For C's governing record the resolver's exceptions
    /// propagate, as for any record save.</item>
    /// <item>C2: a secure owner (the plan's) with a container that is not a secure record's own refuses: OFFICE_014, not
    /// retryable.</item>
    /// </list>
    /// Ids only: no refusal names a record of C's filing (M5).
    /// </summary>
    private async Task<(string? ContainerId, SaveResponse? Refusal)> ResolveFiledContainerAsync(
        SaveRequest request, EmailSaveFiling filedLike, Guid? communicationId, string userId, CancellationToken cancellationToken)
    {
        var governingRecord = filedLike.Governing!;
        var filedRequest = request with
        {
            TargetEntity = new SaveEntityReference
            {
                EntityType = governingRecord.LogicalName,
                EntityId = governingRecord.Id,
            },
        };

        string containerId;
        bool containerIsSecure;
        if (!filedLike.GoverningIsFirstFiled)
        {
            (containerId, containerIsSecure) = await ResolveContainerAsync(filedRequest, userId, cancellationToken);
        }
        else
        {
            try
            {
                (containerId, containerIsSecure) = await ResolveContainerAsync(filedRequest, userId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Only "cannot be determined" is final: the resolver's FailClosed (InvalidOperationException) or a 4xx
                // answer. A read fault — a 5xx answer, or any other fault (a timeout included) — is transient: the
                // user may retry (uac-r2's rule). Ids only: the refusal names no record of C's filing (M5).
                var retryable = ex switch
                {
                    SdapProblemException problem => problem.StatusCode >= 500,
                    InvalidOperationException => false,
                    _ => true,
                };
                _logger.LogWarning(ex,
                    "Email document save refused: no container could be determined for record {RecordId} of communication "
                    + "{CommunicationId}'s filing (retryable: {Retryable}); nothing was saved.",
                    governingRecord.Id, communicationId, retryable);
                return (null, new SaveResponse
                {
                    Success = false,
                    Error = new SaveError
                    {
                        Code = OfficeErrorCodes.DataverseError,
                        Message = retryable
                            ? "This email is already filed in Spaarke, and where to store this item with it could not be "
                              + "read just now, so it was not saved. Try again."
                            : "This email is already filed in Spaarke, and where to store this item with it could not "
                              + "be determined, so it was not saved.",
                        Retryable = retryable,
                    },
                });
            }
        }

        // Task 155f C2 (uac-r2's condition, option b; the whole Filed path): the .eml keeps the container of the record
        // it is placed with, but a SECURE owner (the plan's, a Secure Record owner team) is never placed in a container
        // that is not a secure record's own: SPE permissions are additive-only, so that cannot be undone. Refused here,
        // before any write; ids only, the refusal names no record of C's filing (M5).
        if (filedLike.FiledOwner is { IsSecureOwner: true } && !containerIsSecure)
        {
            _logger.LogWarning(
                "Email save refused: the .eml of communication {CommunicationId} has a secure owner, and the container of "
                + "record {RecordId} of its filing is not a secure record's own; nothing was saved.",
                communicationId, governingRecord.Id);
            return (null, new SaveResponse
            {
                Success = false,
                Error = new SaveError
                {
                    Code = OfficeErrorCodes.DataverseError,
                    Message = "This email is already filed in Spaarke, and where to store this item with it could not "
                              + "be determined, so it was not saved.",
                    Retryable = false,
                },
            });
        }

        return (containerId, null);
    }

    /// <summary>
    /// Task 155b-2 (M5, review F1): the entity set the caller's rights on a record of C's filing are asked of.
    /// <see cref="Sprk.Bff.Api.Api.Filters.EntityAccessFilter.TryResolveEntitySet"/> first, so every table in that map resolves
    /// exactly as the filter resolves it; then the live-verified <see cref="RegardingNameFields.EntitySetName"/>, which holds the
    /// filing tables the upload map does not (<c>sprk_organization</c>, <c>sprk_servicerequest</c>), as
    /// <c>MappingSourceReadProbe.TryResolveSourceEntitySet</c> does. The upload map itself is unchanged (its lockstep invariant ties
    /// it to upload targets). A table neither resolves is a miss, and the save refuses (fail closed).
    /// </summary>
    internal static bool TryResolveFilingEntitySet(string? entityLogicalName, out string entitySet)
    {
        if (Sprk.Bff.Api.Api.Filters.EntityAccessFilter.TryResolveEntitySet(entityLogicalName, out entitySet))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(entityLogicalName)
            && RegardingNameFields.EntitySetName(entityLogicalName.Trim().ToLowerInvariant()) is { } regardingSet)
        {
            entitySet = regardingSet;
            return true;
        }

        entitySet = string.Empty;
        return false;
    }

    /// <summary>
    /// Task 155g: an email document's classification on a row the decision stages (never written): an Email save's .eml is an
    /// archive of C; an attachment saved on its own is linked to C with the Email Attachment source type, as its create writes it
    /// (<see cref="Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier"/>).
    /// </summary>
    private static void StageEmailDocumentClass(Microsoft.Xrm.Sdk.Entity row, SaveRequest request)
    {
        if (request.ContentType == SaveContentType.Attachment)
        {
            row[Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn] = new Microsoft.Xrm.Sdk.OptionSetValue(
                Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeEmailAttachment);
        }
        else
        {
            row["sprk_isemailarchive"] = true;
        }
    }

    /// <summary>Task 155b-2 (M5): the filter's own refusal, marked so the endpoint answers its exact 403 for the pick.</summary>
    private static SaveResponse InsufficientRightsRefusal() => new()
    {
        Success = false,
        Error = new SaveError
        {
            Code = OfficeErrorCodes.AccessDenied,
            Message = string.Empty,
            Details = Sprk.Bff.Api.Api.Filters.EntityAccessFilter.InsufficientRightsReasonCode,
            Retryable = false,
        },
    };

    /// <summary>
    /// Task 155b-2 (uac-r2's refusal rules): the refusal for a Resolved C whose .eml filing could not be decided, by the plan's
    /// reason code. Names no record.
    /// </summary>
    private static SaveResponse EmailFilingUndecided(string? reasonCode) => reasonCode switch
    {
        EmailDocumentFilingMirror.CreateFiling.OwnerRefused => new SaveResponse
        {
            Success = false,
            Error = new SaveError
            {
                Code = OfficeErrorCodes.RecordOwnerUnresolved,
                Message = SaveOwnerRefusalMessage(null, filedToRecord: true),
                Retryable = false,
            },
        },
        EmailDocumentFilingMirror.CreateFiling.FilingConflict or EmailDocumentFilingMirror.CreateFiling.AccessUndecided => new SaveResponse
        {
            Success = false,
            Error = new SaveError
            {
                Code = OfficeErrorCodes.DataverseError,
                Message = "This email is already filed in Spaarke, and how to file this item with it could not be decided, so it "
                          + "was not saved.",
                Retryable = false,
            },
        },
        _ => new SaveResponse
        {
            Success = false,
            Error = new SaveError
            {
                Code = OfficeErrorCodes.DataverseError,
                Message = "This email's record could not be read to file the item with it, so it was not saved. Try again.",
                Retryable = true,
            },
        },
    };

    /// <summary>
    /// Task 155b-2 (D4, S16): the record the .eml was filed to when it is not the pick — C's governing record, which the caller
    /// holds Read on (M5). Its name is read app-only from the table's primary name column; when it cannot be read the member is
    /// omitted (null), never sent without a name.
    /// </summary>
    private async Task<EmailFiledToReference?> EmailFiledToAsync(SaveRequest request, EmailSaveFiling filing, CancellationToken ct)
    {
        if (filing.Governing is not { } governing)
            return null;

        var pickTable = DocumentAssociationMap.ToLogicalName(request.TargetEntity?.EntityType) ?? request.TargetEntity?.EntityType;
        if (request.TargetEntity?.EntityId == governing.Id
            && string.Equals(pickTable, governing.LogicalName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (RegardingRecordType.GetPrimaryNameField(governing.LogicalName) is not { } nameField)
            return null;

        try
        {
            var row = await _genericEntityService.RetrieveAsync(governing.LogicalName, governing.Id, [nameField], ct);
            return row?.GetAttributeValue<string>(nameField) is { Length: > 0 } name
                ? new EmailFiledToReference { EntityType = governing.LogicalName, Id = governing.Id, Name = name }
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Email save: the name of the record {RecordId} the email document was filed to could not be read; the answer omits "
                + "it.",
                governing.Id);
            return null;
        }
    }

    /// <summary>
    /// The user-facing reason of a save's early OFFICE_022 (the owner question refused before anything was written), chosen
    /// by the resolver's <paramref name="refusalCode"/>, as <see cref="MapQuickCreateRefusal"/> chooses its own: #2471
    /// follow-up — an email whose filing could not be read
    /// (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.CommunicationFilingUnresolved"/>) says so, whether or
    /// not the save names a record; every other code keeps the record or business-unit reason it had.
    /// </summary>
    internal static string SaveOwnerRefusalMessage(string? refusalCode, bool filedToRecord) => refusalCode switch
    {
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.CommunicationFilingUnresolved =>
            "This item could not be assigned an owner because the email it comes from could not be read, so it was not saved.",
        _ when filedToRecord =>
            "This item could not be assigned an owner from the record it is filed to, so it "
            + "was not saved. Check that the record still exists and that you can open it.",
        _ => "This item could not be assigned an owner from your business unit, so it was not "
             + "saved. Ask an administrator to check your user record's business unit.",
    };

    /// <summary>
    /// Generates an idempotency key based on the request content.
    /// Uses SHA256 hash of the canonical payload.
    /// </summary>
    private static string GenerateIdempotencyKey(SaveRequest request)
    {
        // Create a canonical representation of the request for hashing
        var canonical = $"{request.ContentType}|" +
                       $"{request.TargetEntity?.EntityType}|" +
                       $"{request.TargetEntity?.EntityId}|" +
                       // Task 121: the stored message id (the RFC id, or an older pane's / a draft's item id).
                       // #2416: with no id, the subject plus any typed name, which before #2416 travelled as the subject.
                       // With no typed name the key is unchanged.
                       $"{(request.Email is null ? null : OfficeEmailEnricher.ResolveStoredMessageId(request.Email) ?? (request.Email.DocumentName is null ? request.Email.Subject : $"{request.Email.Subject}/{request.Email.DocumentName}"))}|" +
                       $"{request.Attachment?.AttachmentId}|" +
                       $"{request.Document?.FileName}|" +
                       $"{request.Document?.ExistingDocumentId}";

        // FR-11 (task 023): a VERSION save also keys on its CONTENT. Without this, every revision of the same
        // document (same file name, same target, same existing id) produced the SAME key, and the persistent
        // ProcessingJob lookup in SaveAsync answered the SECOND revision "Duplicate" with the first save's job —
        // the new bytes were never written. With it, two different revisions are two operations while a retried
        // identical request still de-duplicates. The version string is unchanged by task 039.
        //
        // Task 039 (finding 4): a Document CREATE keys on its content too, with the SAME hashing. The create
        // string used to be content-free, so a user who saved a new document to a record, edited it, and saved
        // it again to the same record under the same name got the second save answered "Duplicate" from the
        // first save's job — the edits were silently never written. Identical bytes still hash identically, so
        // a true retry is still de-duplicated here (and a byte-identical but deliberate re-save is content
        // dedup's job — link/graduate, task 028 — not this cache's). Email and Attachment are not content-keyed:
        // they name an immutable message or attachment, never editable content. (Task 121: an email is named by its
        // RFC Message-ID, the same in every mailbox — SaveAsync therefore only treats the CALLER's job as a duplicate.)
        if (request.ContentType == SaveContentType.Document)
        {
            var contentHash = HashContent(request.Document?.ContentBase64);
            canonical += IsVersionSave(request)
                ? $"|version-content:{contentHash}"
                : $"|create-content:{contentHash}";
        }

        using var sha256 = System.Security.Cryptography.SHA256.Create();
        var hashBytes = sha256.ComputeHash(System.Text.Encoding.UTF8.GetBytes(canonical));
        return Convert.ToBase64String(hashBytes);
    }

    /// <summary>
    /// Task 039 (finding 3): what a COMPLETED save's job carries — the <c>sprk_document</c> the save landed on.
    /// The created document on the create path, the EXISTING document on the version path, and the canonical on
    /// the immutable duplicate path. The task pane completes on <c>result.artifact.id</c>; without it the job
    /// reported Completed with nothing to open and the pane stalled on its job card.
    /// </summary>
    /// <summary>
    /// The phase of a save's job whose content resolved to an EXISTING document through content de-dup (FR-C3): no document was
    /// created, and <c>result.artifact</c> names that existing document. Task 143 (owner A1): the job-status read and stream name
    /// it only to a caller who may see it (<c>OfficeEndpoints.WithholdContentDuplicateJobIdentityIfUnauthorizedAsync</c>). The
    /// value is unchanged since FR-C3, so jobs recorded before the gate are gated too.
    /// </summary>
    public const string ContentDuplicatePhase = "DeduplicatedToExisting";

    private static JobResult DocumentResult(Guid documentId, string? speFileId, string? driveId, string? webUrl) => new()
    {
        Artifact = new CreatedArtifact
        {
            Type = ArtifactType.Document,
            Id = documentId,
            SpeFileId = speFileId,
            ContainerId = driveId,
            WebUrl = webUrl
        }
    };

    /// <summary>
    /// FR-11 (task 023): is this save a VERSION of an existing document? True only for
    /// <see cref="SaveContentType.Document"/> carrying a non-empty <c>Document.ExistingDocumentId</c>.
    /// </summary>
    /// <remarks>
    /// The ONE predicate for the version path: <see cref="SaveAsync"/> branches on it and
    /// <c>OfficeVersionSaveAuthorizationFilter</c> gates on it, so the gate and the write cannot disagree about
    /// what a version save is. Keyed on the content type EXPLICITLY — never on <c>request.Document</c> being
    /// null — so an Email or Attachment body that happens to carry the field is never acted on.
    /// </remarks>
    public static bool IsVersionSave(SaveRequest request) =>
        request.ContentType == SaveContentType.Document
        && request.Document?.ExistingDocumentId is { } existingDocumentId
        && existingDocumentId != Guid.Empty;

    /// <summary>
    /// Task 141: the saved email an attachments-add save names (<c>Email.SavedDocumentId</c>), or <see langword="null"/> when this
    /// save is not one. True only for <see cref="SaveContentType.Email"/> with a non-empty id.
    /// </summary>
    /// <remarks>
    /// The ONE predicate for that path, like <see cref="IsVersionSave"/>: <c>OfficeVersionSaveAuthorizationFilter</c> requires
    /// <c>write</c> on this id, <c>OfficeEndpoints.ValidateSaveRequest</c> requires its target and selection, and
    /// <see cref="SaveAsync"/> adds under this same id, so the gate and the write cannot disagree about which document it is.
    /// </remarks>
    public static Guid? SavedEmailAttachmentAddDocumentId(SaveRequest request) =>
        request.ContentType == SaveContentType.Email
        && request.Email?.SavedDocumentId is { } savedDocumentId
        && savedDocumentId != Guid.Empty
            ? savedDocumentId
            : null;

    /// <summary>
    /// Task 039 (finding 1): the save's AUTHORITATIVE idempotency key — the request BODY's
    /// <c>idempotencyKey</c> when present, else the server's own (<see cref="GenerateIdempotencyKey"/>, content-aware
    /// for every Document save). The ONE definition: <see cref="SaveAsync"/> de-duplicates on it, and the save
    /// route binds its <c>X-Idempotency-Key</c> response cache to it for Document saves
    /// (<c>OfficeEndpoints.DocumentSaveIdempotencyBinding</c>), so the two layers cannot disagree about which saves
    /// are the same operation. The header itself is never this key.
    /// </summary>
    public static string ResolveIdempotencyKey(SaveRequest request) =>
        request.IdempotencyKey ?? GenerateIdempotencyKey(request);

    /// <summary>The <c>.eml</c> a re-save could add attachments under: the document the earlier save created and the SPE item it uploaded.</summary>
    private sealed record EmailAttachmentAddCandidate(Guid Id, string SpeFileId);

    /// <summary>
    /// Task 138 (#2209): the <c>.eml</c> a re-save of an email already saved by <paramref name="existingJob"/> COULD add
    /// attachments under, or <see langword="null"/> for the duplicate answer as before. Cheap gates only: no read.
    /// </summary>
    /// <remarks>
    /// Only an <c>/office/save</c> Email save (never the from-email submission) whose selection is not <c>[]</c> (none: there is
    /// no add for it) and that names attachments at all (the worker's <c>HasAttachments</c> gate), found against a Completed job that created its own <c>.eml</c> (its result names the SPE item it
    /// uploaded; a content-duplicate job names another save's canonical and has none). The caller's rights on that <c>.eml</c> are
    /// checked next (<see cref="AuthorizeEmailAttachmentAddAsync"/>), then what is missing is the planner's answer
    /// (<see cref="PlanEmailAttachmentAddAsync"/>).
    /// </remarks>
    private static EmailAttachmentAddCandidate? GetEmailAttachmentAddCandidate(
        SaveRequest request,
        JobStatusResponse existingJob,
        SubmissionSaveState? submission)
    {
        if (submission is not null
            || request.ContentType != SaveContentType.Email
            || request.Email is null
            || EmailAttachmentAddPlanner.SelectedNamesOf(request.Email) is { Count: 0 }
            // The worker's own gate (OfficeJobQueue's HasAttachments): a save that names no attachments, in either
            // signal, creates no children, so its re-save has nothing to add and reads no file, as before.
            || !(request.Email.Attachments?.Count > 0 || EmailAttachmentAddPlanner.SelectedNamesOf(request.Email)?.Count > 0)
            || existingJob.Status != JobStatus.Completed
            || existingJob.Result?.Artifact is not { Type: ArtifactType.Document } artifact
            || artifact.Id == Guid.Empty
            || string.IsNullOrEmpty(artifact.SpeFileId))
        {
            return null;
        }

        return new EmailAttachmentAddCandidate(artifact.Id, artifact.SpeFileId);
    }

    /// <summary>
    /// Task 145: an add plan's parts (<see cref="EmailAttachmentAddPlanner.Plan.Picks"/>, by name and the hash of the stored part) as
    /// the request's <c>SelectedAttachments</c>, which the job queue carries to the worker. Entries without an attachment id: the
    /// worker matches them against the stored <c>.eml</c>.
    /// </summary>
    private static List<SelectedAttachmentReference> RequestPicksOf(EmailAttachmentAddPlanner.Plan plan) =>
        plan.Picks.Select(p => new SelectedAttachmentReference { FileName = p.FileName, ContentSha256 = p.ContentSha256 }).ToList();

    /// <summary>
    /// Task 138 (#2209): the attachments a re-save adds under <paramref name="candidate"/>, or <see langword="null"/> for the
    /// duplicate answer as before: the planner's answer from the stored <c>.eml</c> (still filed to the request's record) and its
    /// existing children. A read that fails keeps the duplicate answer: the save never adds on a guess.
    /// </summary>
    private async Task<EmailAttachmentAddPlanner.Plan?> PlanEmailAttachmentAddAsync(
        SaveRequest request,
        EmailAttachmentAddCandidate candidate,
        JobStatusResponse existingJob,
        string idempotencyKey,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?>? filedAs = null)
    {
        try
        {
            // While the matched job has not finished creating its documents they are not all there to be counted: no add yet,
            // the duplicate answer (the pane tells the user to save again if they do not appear). This runs after the
            // caller's rights, so a refused caller learns nothing from what the app holds.
            if (await _attachmentAddPlanner.IsFinalizationPendingAsync(existingJob, idempotencyKey, cancellationToken))
            {
                return null;
            }

            return await _attachmentAddPlanner.PlanAsync(
                candidate.Id,
                candidate.SpeFileId,
                request.Email!.SelectedAttachmentFileNames,
                DocumentAssociationMap.ToLogicalName(request.TargetEntity?.EntityType),
                request.TargetEntity?.EntityId ?? Guid.Empty,
                cancellationToken,
                EmailAttachmentAddPlanner.ResolveRequestPicks(request.Email!),
                // Task 155h: an .eml filed like its Resolved communication is placed by that filing, not by the pick.
                filedAs);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Email re-save: could not read what is already saved under .eml document {DocumentId}; answering as a duplicate",
                candidate.Id);
            return null;
        }
    }

    /// <summary>
    /// Task 141: what an add-attachments save that names its saved email (<paramref name="savedEmailId"/>) adds: the refusal to
    /// return, or the plan (<see langword="null"/> = every name asked for is already saved). Runs after the route's filters (the
    /// caller's <c>write</c> on the document, its right to file to the target record) and before any write: a refusal writes
    /// nothing. Fails closed: a read that faults refuses with the retryable <c>OFFICE_014</c>, never a guess.
    /// </summary>
    private async Task<(SaveResponse? Refusal, EmailAttachmentAddPlanner.Plan? Plan)> PlanNamedEmailAttachmentAddAsync(
        SaveRequest request,
        Guid savedEmailId,
        string userId,
        CancellationToken cancellationToken)
    {
        EmailAttachmentAddPlanner.SavedEmailOutcome outcome;
        EmailAttachmentAddPlanner.Plan? plan;
        try
        {
            (outcome, plan) = await _attachmentAddPlanner.PlanForSavedEmailAsync(
                savedEmailId,
                EmailAttachmentAddPlanner.SelectedNamesOf(request.Email!)!,
                new EmailAttachmentAddPlanner.RequestEmailKeys(
                    OfficeEmailEnricher.ResolveRfcMessageId(request.Email!),
                    OfficeEmailEnricher.ResolveExchangeItemId(request.Email!)),
                DocumentAssociationMap.ToLogicalName(request.TargetEntity?.EntityType),
                request.TargetEntity?.EntityId ?? Guid.Empty,
                cancellationToken,
                EmailAttachmentAddPlanner.ResolveRequestPicks(request.Email!));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Email attachments add: could not read .eml document {DocumentId}; refusing", savedEmailId);
            outcome = EmailAttachmentAddPlanner.SavedEmailOutcome.Unreadable;
            plan = null;
        }

        switch (outcome)
        {
            case EmailAttachmentAddPlanner.SavedEmailOutcome.NothingToAdd:
                return (null, null);
            case EmailAttachmentAddPlanner.SavedEmailOutcome.NotASavedEmail:
                return (SavedEmailRefusal(
                    OfficeErrorCodes.AccessDenied,
                    "This item is not a saved email that attachments can be added to, so nothing was saved.",
                    retryable: false), null);
            case EmailAttachmentAddPlanner.SavedEmailOutcome.NotThisEmail:
                // Task 141 review: the same refusal as a document that is not a saved email (OFFICE_009, 403): the request
                // names a saved email but describes another one.
                return (SavedEmailRefusal(
                    OfficeErrorCodes.AccessDenied,
                    "This saved email is not the email being saved, so its attachments can't be added. Nothing was saved.",
                    retryable: false), null);
            case EmailAttachmentAddPlanner.SavedEmailOutcome.NotFiledToTheRecord:
                // Task 143: an add that names no record is refused when the saved email is filed to one.
                return (SavedEmailRefusal(
                    OfficeErrorCodes.AccessDenied,
                    request.TargetEntity is null
                        ? "This saved email is filed to a record, so its attachments can only be added to that record. "
                          + "Nothing was saved."
                        : "This saved email is not filed to that record, so its attachments can't be added there. Nothing was saved.",
                    retryable: false), null);
            case EmailAttachmentAddPlanner.SavedEmailOutcome.Unreadable:
                return (SavedEmailRefusal(
                    OfficeErrorCodes.DataverseError,
                    "The saved email could not be read, so no attachments were added. Try again.",
                    retryable: true), null);
        }

        if (plan is { AttachmentNames.Count: > 0 })
        {
            // As task 138's add: the children go where the record's documents are kept now. If that is no longer where the .eml
            // is (e.g. the record became secure), nothing is added there.
            // Task 161 F-A / A, over the .eml row's own C (the plan's link): a mismatch is the refusal below (OFFICE_009).
            var (currentContainer, besideArchivedEml) = await AttachmentAddExpectedContainerAsync(
                request, plan, plan.CommunicationId, userId, cancellationToken);

            if (!string.Equals(currentContainer, plan.DriveId, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "Email attachments add: the record's documents are no longer kept where .eml document {DocumentId} is; refusing",
                    plan.EmlDocumentId);
                // Task 143 review (F5): an add that names no record goes where the CALLER's documents are kept, so its refusal
                // does not speak of a record.
                return (SavedEmailRefusal(
                    OfficeErrorCodes.AccessDenied,
                    request.TargetEntity is null
                        ? "This saved email's documents are kept in a different place than yours, so attachments can't be added to it. "
                          + "Nothing was saved."
                        : "This record's documents are now kept somewhere else, so attachments can't be added to this saved email. "
                          + "Nothing was saved.",
                    retryable: false), null);
            }

            plan = plan with { BesideArchivedEml = besideArchivedEml };
        }

        return (null, plan);
    }

    /// <summary>
    /// Task 143: the parent of a single-attachment save, taken from the request's own <see cref="SaveRequest.Email"/>, for when
    /// Graph could not read it (the pane saves an attachment without its email, including from a mailbox the caller's token
    /// cannot read). Only when that email IS the parent: its RFC Message-ID or its Exchange item id equals
    /// <see cref="AttachmentMetadata.ParentEmailId"/> (case-insensitive, as the planner compares message keys). Any other email
    /// — none, or one that names another message — is never captured or filed for this attachment: <see langword="null"/>.
    /// The capture and the filing then trust it exactly as an email save trusts its own <c>email</c> metadata.
    /// </summary>
    internal static EmailMetadata? ParentEmailOfTheRequest(SaveRequest request)
    {
        if (request.ContentType != SaveContentType.Attachment
            || request.Email is not { } email
            || string.IsNullOrWhiteSpace(request.Attachment?.ParentEmailId))
        {
            return null;
        }

        var parentId = request.Attachment.ParentEmailId;
        return IsSameKey(OfficeEmailEnricher.ResolveRfcMessageId(email), parentId)
            || IsSameKey(OfficeEmailEnricher.ResolveExchangeItemId(email), parentId)
                ? email
                : null;

        static bool IsSameKey(string? key, string parentId) =>
            !string.IsNullOrWhiteSpace(key) && string.Equals(key, parentId, StringComparison.OrdinalIgnoreCase);
    }

    private static SaveResponse SavedEmailRefusal(string code, string message, bool retryable) => new()
    {
        Success = false,
        Error = new SaveError { Code = code, Message = message, Retryable = retryable },
    };

    /// <summary>
    /// Task 141: the answer to an add-attachments save that adds nothing — every name asked for is already saved, or
    /// (<paramref name="notStored"/>) the stored <c>.eml</c> does not hold it. No job, nothing written; the answer names the saved
    /// email (<see cref="SaveResponse.Artifact"/>) so the pane completes on it, and reports what could not be added.
    /// </summary>
    private static SaveResponse SavedEmailAnswer(
        Guid savedEmailId, IReadOnlyList<string>? notStored, IReadOnlyList<string>? notSaveable) => new()
        {
            Success = true,
            Duplicate = true,
            Artifact = new CreatedArtifact { Type = ArtifactType.Document, Id = savedEmailId },
            AttachmentsNotStored = notStored is { Count: > 0 } ? notStored : null,
            AttachmentsNotSaveable = notSaveable is { Count: > 0 } ? notSaveable : null,
        };

    /// <summary>
    /// Task 138 (#2209): may the caller add attachment documents under the existing <c>.eml</c> NOW? "write" on that document
    /// (the operation the version save requires on an existing document, <c>OfficeVersionSaveAuthorizationFilter</c>), decided
    /// by <see cref="Sprk.Bff.Api.Api.Filters.InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync"/> — the one
    /// document-grant decision outside <c>DocumentAuthorizationFilter</c>, with the same narrowing. Returns the refusal
    /// (OFFICE_009, 403) or <see langword="null"/> when allowed. A decision that faults refuses: fail closed.
    /// </summary>
    private async Task<SaveResponse?> AuthorizeEmailAttachmentAddAsync(
        Guid emlDocumentId,
        string userId,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        Spaarke.Core.Auth.AuthorizationResult decision;
        try
        {
            decision = await Sprk.Bff.Api.Api.Filters.InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                httpContext,
                _authorizationService,
                userId,
                new[] { emlDocumentId },
                Sprk.Bff.Api.Api.Filters.OfficeVersionSaveAuthorizationFilter.Operation,
                TokenHelper.ExtractBearerTokenOrNull(httpContext),
                "office-save:email-attachment-add",
                _logger,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Email re-save: the access decision on .eml document {DocumentId} failed; refusing", emlDocumentId);
            decision = new Spaarke.Core.Auth.AuthorizationResult
            {
                IsAllowed = false,
                ReasonCode = "sdap.access.deny.error",
                RuleName = "OfficeEmailAttachmentAdd",
            };
        }

        if (decision.IsAllowed)
        {
            return null;
        }

        _logger.LogWarning(
            "Email re-save refused before any write: the caller may not add to .eml document {DocumentId} ({Reason})",
            emlDocumentId, decision.ReasonCode);
        return new SaveResponse
        {
            Success = false,
            Error = new SaveError
            {
                Code = OfficeErrorCodes.AccessDenied,
                Message = "You no longer have permission to add to this saved email, so nothing was saved.",
                Retryable = false
            }
        };
    }

    /// <summary>
    /// Task 047: may the job found under this save's key still answer it as a duplicate? For a VERSION save, a
    /// Completed job does so only while the target document still holds exactly this save's content.
    /// </summary>
    /// <remarks>
    /// <para><b>Why.</b> A version key (the pane's, or <see cref="GenerateIdempotencyKey"/>'s
    /// <c>version-content</c> one) names a document and its content, not a moment. Neither layer used to tell a retry
    /// of a save from a later save of the same content. B, then A, then B again, found the first B save's Completed job,
    /// so the third save was never written: SPE kept A while the pane reported success. Checking what the document
    /// holds is key-agnostic, so it holds for every client and for the server's own key.</para>
    /// <para><b>The rule.</b> A duplicate is answered only when the document is proven to hold these bytes. Then a write
    /// would only add an identical version, so skipping it loses nothing. When the content differs (a later save wrote
    /// another version), or cannot be read, the save is a new operation. The worst case of an unreadable document is
    /// one more identical version, never a lost one.</para>
    /// <para><b>What is unchanged.</b> Email, Attachment and Document-create saves, and a version job still in flight
    /// (Queued/Running: its write may not have landed, and a concurrent double submit must not write twice), are decided
    /// by the key alone, as before. Failed and Cancelled jobs never reach here (task 039,
    /// <see cref="OfficeDocumentPersistence.CheckForExistingJobAsync"/>).</para>
    /// </remarks>
    private async Task<bool> IsStillTheSameOperationAsync(
        SaveRequest request,
        JobStatusResponse existingJob,
        CancellationToken cancellationToken)
    {
        if (!IsVersionSave(request) || existingJob.Status != JobStatus.Completed)
        {
            return true;
        }

        try
        {
            var requested = Convert.FromBase64String(request.Document!.ContentBase64 ?? string.Empty);
            var existingDocumentId = request.Document.ExistingDocumentId!.Value;

            // FR-02 (task 014): the document's STORED bytes are stamped; the request's are not. Comparing them
            // raw would therefore never match, and this check would answer "not the same operation" for every
            // retry — writing a redundant SPE version each time and silently undoing task 047's guarantee. So
            // compare like with like: stamp the request exactly as the save would. This is sound because
            // stamping is byte-DETERMINISTIC and a re-stamp with the same id is a true no-op, which also makes
            // it correct for a round-tripped document whose bytes already carry this id.
            var content = OfficeDocumentStamp.Stamp(requested, existingDocumentId).Bytes;

            var target = await _documentPersistence.ResolveVersionTargetAsync(
                existingDocumentId, cancellationToken);
            // The compare reads the row's file app-only, so its pointer is verified first (round 72 rule). Not allowed: not
            // read, and the content is unknown, which is "not provably the same operation" (the save's own version-target
            // check then refuses it).
            var holdsContent = content.Length > 0
                               && target is { HasSpePointers: true }
                               && await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                                   existingDocumentId, target.DriveId, target.ItemId, cancellationToken).ConfigureAwait(false)
                ? await _storageUploader.ItemHoldsContentAsync(target.DriveId!, target.ItemId!, content, cancellationToken)
                : null;

            if (holdsContent == true)
            {
                return true;
            }

            _logger.LogInformation(
                "Completed job {JobId} carries this version save's key, but document {DocumentId} {State}; " +
                "treating the save as a new operation (task 047).",
                existingJob.JobId,
                request.Document.ExistingDocumentId,
                holdsContent == false
                    ? "now holds different content (a later save wrote another version)"
                    : "could not be read to confirm it still holds this content");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not provably the same operation. The save proceeds, and its own validation refuses or writes.
            _logger.LogWarning(ex,
                "Could not confirm that completed job {JobId} still describes its document; treating the save as a new " +
                "operation (task 047).",
                existingJob.JobId);
            return false;
        }
    }

    private static string HashContent(string? contentBase64) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(contentBase64 ?? string.Empty)));

    /// <summary>
    /// Task 025 (spaarkeai-word-add-in-r1), extended to immutable captures by task 054: decides what a
    /// create's name collision means and what to do about it — the ENTIRE collision-resolution contract in
    /// one auditable place, mirroring the shape of <see cref="ResolveVersionTargetAsync"/> (a
    /// decision-or-refusal tuple, no job/response mechanics inside it). Returns EITHER a refusal
    /// (<see cref="SaveError"/>; <c>Upload</c> is the original, still-collided result and MUST NOT be used
    /// further) OR the upload to continue processing with (<c>Refusal</c> is <c>null</c>). Never both;
    /// never neither.
    /// </summary>
    /// <remarks>
    /// <para><b>Three outcomes, in the order they are decided.</b></para>
    /// <list type="number">
    /// <item><b>Nothing owns the name</b> — an orphan left by an earlier attempt that uploaded but failed
    /// before its Dataverse row was written. Reclaimed via <see cref="ConflictBehavior.Replace"/> rather
    /// than refused, or a transient failure would become a permanent lockout (task 025).</item>
    /// <item><b>The name is owned, the content is IMMUTABLE, and the stored file already holds exactly
    /// these bytes</b> (task 054) — that is the content duplicate the suppress path exists for, so the
    /// upload proceeds under <see cref="ConflictBehavior.Replace"/> exactly as it did before this task and
    /// the caller's dedup branch answers it. Unreachable for Document.</item>
    /// <item><b>Otherwise the name is owned</b> — refused with <see cref="OfficeErrorCodes.NameCollision"/>,
    /// having written nothing.</item>
    /// </list>
    /// <para><b>Task 054 — why the CONTENT is compared, and why before the upload.</b> An immutable
    /// capture's safety net is content-hash dedup, which runs AFTER the upload because the hash is SPE's; a
    /// name refusal must decide BEFORE it. A name alone cannot separate the two cases that share it: two
    /// saves of the SAME capture are a duplicate suppress is right to collapse, while two DIFFERENT emails
    /// that happen to share a user-typed name are two documents that must become two files. What separates
    /// them is the content, and <see cref="OfficeStorageUploader.ItemHoldsContentAsync"/> (task 047) answers
    /// exactly that against the already-stored item before anything is written — a byte comparison, never a
    /// re-implemented hash, so it cannot disagree with what SPE holds.
    /// <c>ContentDedupDetector</c> is deliberately NOT touched: its answer is correct for its other callers
    /// (email-r2, Compose), and the ordering problem belongs to this caller.</para>
    /// <para><b>Fail-safe.</b> A collision target that cannot be resolved or read answers "not provably
    /// identical" and is REFUSED. A refusal is recoverable — the user renames and retries; overwriting
    /// another document's file is not. Same direction as task 046's cleanup guard.</para>
    /// <para><b>Document saves are unchanged by task 054.</b> Two Word drafts that are byte-identical right
    /// now are still two distinct drafts (NFR-08), so an editable collision is refused on the NAME alone,
    /// exactly as task 025 left it. Only an editable refusal can carry <c>CanSaveAsVersion = true</c>: FR-11's
    /// version-save retry is Document-only — an Email/Attachment save carrying <c>ExistingDocumentId</c>
    /// ignores it and creates its own document (pinned by
    /// <c>OfficeVersionSaveContractTests.Post_OfficeSave_EmailOrAttachmentCarryingExistingDocumentId_IgnoresIt_AndBehavesAsBefore</c>),
    /// so advertising that retry for an immutable capture would offer the pane a choice the server does not
    /// honour.</para>
    /// <para><b>Task 088 (UAT-5).</b> Every OWNED collision now carries the owning document's id and display
    /// name, whatever its content type and wherever it is filed, so the pane can offer "Open". The version
    /// retry is the separate <c>CanSaveAsVersion</c> flag (editable AND filed to the target record). The
    /// endpoint strips id, name and flag when the caller cannot read that document.</para>
    /// </remarks>
    private async Task<(SaveError? Refusal, OfficeStorageUploader.UploadResult Upload)> ResolveNameCollisionAsync(
        OfficeStorageUploader.UploadResult collidedUpload,
        string containerId,
        string fileName,
        Stream contentStream,
        SaveContentType contentType,
        // Task 055 (#1005): the record this save is filing to. Used ONLY to compare against the colliding
        // document's own associations — a pure comparison, never an authorization decision (that is the
        // endpoint's, per ADR-008 and notes/055-collision-names-its-target.md §2).
        SaveEntityReference? targetEntity,
        CancellationToken cancellationToken)
    {
        // Resolve which row already holds this name in this drive — read-only, best-effort — so the pane
        // can offer "Save as new version" as a direct retry through the ALREADY-SHIPPED version-save path
        // (Document.ExistingDocumentId + IsNewVersion), never a second write mechanism.
        //
        // Task 055: this lookup now also returns the row's display name and direct associations, from the
        // SAME single query — an id alone cannot answer "which document is this" or "is it filed where the
        // caller is filing", and both are required before offering to write into it.
        var collisionTarget = collidedUpload.DriveId is { } collisionDriveId
            ? await _documentPersistence.FindCollisionTargetByLocationAsync(collisionDriveId, fileName, cancellationToken)
            : null;
        var collidingDocumentId = collisionTarget?.DocumentId;

        if (collidingDocumentId is null)
        {
            // The colliding item is UNREFERENCED — no sprk_document points at it. Without this reclaim, a
            // create that uploads successfully but then fails BEFORE the Dataverse row is written (a
            // transient Dataverse error, task 039's FailNextDocumentCreate scenario) would leave an
            // orphaned item that PERMANENTLY refuses every retry under the same name — turning a transient
            // failure into a lockout, which is a worse outcome than the D1 defect this task removes.
            // Reclaiming is safe here specifically because nothing owns the name: no existing document's
            // bytes are at risk, so Replace is the ORIGINAL, still-correct semantics for "this name is mine
            // to use." Never reached for an owned collision — that always returns the refusal below.
            _logger.LogInformation(
                "Name collision (extension {Extension}) in drive {DriveId} resolved to an unreferenced item (no owning document); " +
                "reclaiming it rather than refusing.",
                UploadSessionManager.ExtensionOf(fileName), collidedUpload.DriveId);

            // The stream was already read once by the collided attempt (Fail still sends the PUT body;
            // Graph rejects only after receiving it) — rewind before reusing it, or the reclaim would
            // upload zero/partial bytes. MemoryStream (every Document save's content stream) is always
            // seekable; the CanSeek guard is defensive for any future non-seekable source, which would
            // instead surface as an ordinary upload failure below rather than silently corrupting content.
            if (contentStream.CanSeek)
            {
                contentStream.Position = 0;
            }

            var reclaimed = await _storageUploader.UploadToSpeAsync(
                containerId, fileName, contentStream, cancellationToken, ConflictBehavior.Replace);

            // Task 162 gate pass 1 (F4): the reclaimed item existed before this request (it keeps its id and version history), so
            // it is NOT this request's creation, whatever the upload answers; the own-upload removal never permanently deletes it.
            return (null, reclaimed with { CreatedByThisUpload = false });
        }

        var isEditable = OfficeDocumentPersistence.IsEditableContent(contentType);

        if (!isEditable)
        {
            // Task 054: the name is owned AND this is an immutable capture, so the question the suppress
            // path would have answered after the upload has to be answered now, from the content.
            var holdsSameContent = await CollisionTargetHoldsRequestContentAsync(
                collidingDocumentId.Value, contentStream, cancellationToken);

            if (holdsSameContent == true)
            {
                // The stored file already holds exactly these bytes, so this save IS the duplicate the
                // immutable suppress path is for. Continue under Replace — byte-for-byte the behaviour
                // before task 054 — and let ContentDedupDetector reconcile it as it always has. The
                // rewind matters: Fail still sends the PUT body, so the stream was consumed, and reading
                // it for the comparison above consumed it again.
                _logger.LogInformation(
                    "Name collision (extension {Extension}) resolved to document {ExistingDocumentId}, whose file already "
                    + "holds exactly these bytes; continuing as a content duplicate rather than refusing.",
                    UploadSessionManager.ExtensionOf(fileName), collidingDocumentId);

                if (contentStream.CanSeek)
                {
                    contentStream.Position = 0;
                }

                var deduplicated = await _storageUploader.UploadToSpeAsync(
                    containerId, fileName, contentStream, cancellationToken, ConflictBehavior.Replace);
                return (null, deduplicated);
            }

            _logger.LogWarning(
                "Name collision refused: the name (extension {Extension}) is already held by document {ExistingDocumentId}, whose file "
                + "{State}. Nothing was uploaded, so that document's file is untouched.",
                UploadSessionManager.ExtensionOf(fileName), collidingDocumentId,
                holdsSameContent == false
                    ? "holds different content — this is a different capture that happens to share the name"
                    : "could not be read to confirm its content (fail-safe: an unknown is never 'identical')");
        }
        else
        {
            _logger.LogInformation(
                "Name collision refused: a file of this name (extension {Extension}) already exists (existing document {ExistingDocumentId}).",
                UploadSessionManager.ExtensionOf(fileName), collidingDocumentId);
        }

        // ══ TASK 055 (#1005 / ISS-006) — the version retry is offered ONLY when the colliding document is
        // ══ already filed where this save is filing. (Task 088: that is now the CanSaveAsVersion flag; the
        // ══ document's identity travels regardless, for the pane's "Open".)
        //
        // The defect this closes: Word's default upload name is "Untitled Document.docx" (getSubject() falls
        // back to it whenever the Title property is blank, which is the norm) and containers are
        // BUSINESS-UNIT scoped with a flat root — so that one name is a single shared slot for an entire
        // business unit. A collision therefore routinely resolves an UNRELATED document. Offering "Save as
        // new version" against it wrote a patent report as a version of a stranger's row, profiled and
        // RAG-indexed under it, while the matter the user selected received nothing: the version path sends
        // no TargetEntity (task 023 D-4/D-5, deliberately and correctly), so the caller's chosen record is
        // silently discarded and the bytes land wherever the COLLIDING document happens to be filed.
        //
        // The fix is to withhold the offer, NOT to re-associate. Re-associating would re-file another user's
        // document onto this caller's record — worse than the defect, and across the authorization boundary
        // task 023 drew. An empty association set (the orphan actually observed on 2026-09-18) is a
        // non-match by construction, which is why this is phrased as "matches", never "does not conflict".
        var associationMatches = targetEntity is { EntityId: var targetId }
            && collisionTarget is not null
            && collisionTarget.DirectAssociationIds.Contains(targetId);

        // Immutable captures get no version-save retry either — FR-11's version path is Document-only.
        var canSaveAsVersion = isEditable && associationMatches;

        if (isEditable && !associationMatches)
        {
            _logger.LogInformation(
                "Collision refusal (extension {Extension}): the owning document {ExistingDocumentId} is not filed to "
                + "the record this save targets, so no version retry is offered.",
                UploadSessionManager.ExtensionOf(fileName), collidingDocumentId);
        }

        // ══ TASK 088 (UAT-5) — the identity travels on EVERY owned collision; the version retry is a FLAG.
        //
        // Until task 088 the id's PRESENCE was the version-retry signal, so the #1005 rule above had to
        // withhold the identity to withhold the offer — which also took away any way to reach the other file
        // ("Name Already Exists" offered Keep both + Dismiss only, UAT-5). The two meanings are now separate:
        // CanSaveAsVersion carries the #1005 rule, and the id + name let the pane offer "Open". Nothing here is
        // an authorization decision: the endpoint (WithholdCollisionIdentityIfUnauthorizedAsync, ADR-008)
        // strips the id, the name AND the flag unless the caller holds Read on that document, and Open itself
        // goes through GET /api/documents/{id}/open-links, whose filter re-checks Read.
        return (new SaveError
        {
            Code = OfficeErrorCodes.NameCollision,
            Message = $"A file named \"{fileName}\" already exists here. Nothing was uploaded or changed.",
            Retryable = false,
            FileName = fileName,
            ExistingDocumentId = collidingDocumentId,
            // The name travels WITH the id, never without it.
            ExistingDocumentName = collisionTarget?.DocumentName,
            CanSaveAsVersion = canSaveAsVersion
        }, collidedUpload);
    }

    /// <summary>
    /// Task 054 (spaarkeai-word-add-in-r1): does the document that already owns a collided name hold EXACTLY
    /// the bytes this save is trying to upload? <c>true</c> / <c>false</c> when the comparison was actually
    /// made; <c>null</c> when it could not be (the row carries no SPE pointers, its file could not be read,
    /// or the row itself could not be resolved). An unknown is never "identical" — the caller refuses.
    /// </summary>
    /// <remarks>
    /// Reuses the two seams that already exist for this exact question rather than adding a third:
    /// <see cref="OfficeDocumentPersistence.ResolveVersionTargetAsync"/> for the row's SPE pointers, and
    /// <see cref="OfficeStorageUploader.ItemHoldsContentAsync"/> (task 047) for the byte comparison — which
    /// stops at the first differing byte and never reads more than the request's own length.
    /// </remarks>
    private async Task<bool?> CollisionTargetHoldsRequestContentAsync(
        Guid collidingDocumentId,
        Stream contentStream,
        CancellationToken cancellationToken)
    {
        OfficeDocumentPersistence.VersionTarget? target;
        try
        {
            target = await _documentPersistence.ResolveVersionTargetAsync(collidingDocumentId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Could not resolve sprk_document {DocumentId}, which owns a collided name; its content is unknown.",
                collidingDocumentId);
            return null;
        }

        // No pointers means there is no stored file to compare against — not "the same", just unknown.
        if (target is not { HasSpePointers: true })
        {
            return null;
        }

        var content = ReadAllBytes(contentStream);
        if (content.Length == 0)
        {
            return null;
        }

        // The compare reads the colliding row's file app-only, so its pointer is verified first (round 72 rule). Not
        // allowed: not read, and the content is unknown, which the caller refuses (an unknown is never "identical").
        if (!await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                collidingDocumentId, target.DriveId, target.ItemId, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "The storage pointer of sprk_document {DocumentId}, which owns a collided name, could not be verified; "
                + "its content is unknown.",
                collidingDocumentId);
            return null;
        }

        return await _storageUploader.ItemHoldsContentAsync(
            target.DriveId!, target.ItemId!, content, cancellationToken);
    }

    /// <summary>
    /// Task 054: the full content of a save's content stream, rewound first so the stream can still be
    /// uploaded afterwards. Every save's stream is an in-memory, seekable one built in <c>SaveAsync</c>.
    /// </summary>
    private static byte[] ReadAllBytes(Stream content)
    {
        if (content.CanSeek)
        {
            content.Position = 0;
        }

        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// FR-11 (task 023): validates a version save's intent and resolves its target row. Returns the target, or
    /// a refusal whose code is distinct per cause. Runs BEFORE any ProcessingJob, SPE write or document row.
    /// </summary>
    private async Task<(OfficeDocumentPersistence.VersionTarget? Target, SaveError? Refusal)> ResolveVersionTargetAsync(
        DocumentMetadata document,
        CancellationToken cancellationToken)
    {
        // IsNewVersion is the explicit-intent half of the contract. A request naming an existing document while
        // declaring "not a new version" is ambiguous, and both guesses are data-integrity faults: a second row
        // (the defect this path removes) or an overwrite nobody asked for. So it is refused, not interpreted.
        if (!document.IsNewVersion)
        {
            return (null, new SaveError
            {
                Code = "OFFICE_018",
                Message = "A save that names an existing document must set isNewVersion to true. Nothing was saved.",
                Retryable = false
            });
        }

        var existingDocumentId = document.ExistingDocumentId!.Value;
        var target = await _documentPersistence.ResolveVersionTargetAsync(existingDocumentId, cancellationToken);

        if (target is null)
        {
            _logger.LogWarning(
                "Version save refused: existing document {ExistingDocumentId} was not found.", existingDocumentId);
            return (null, new SaveError
            {
                Code = "OFFICE_016",
                Message = "The document this save was meant to add a version to could not be found. Nothing was saved.",
                Retryable = false
            });
        }

        if (!target.HasSpePointers)
        {
            // Never fall back to uploading a fresh item: that is a second document, not a version.
            _logger.LogWarning(
                "Version save refused: existing document {ExistingDocumentId} has no SPE pointers.", existingDocumentId);
            return (null, new SaveError
            {
                Code = "OFFICE_017",
                Message = "The document this save was meant to add a version to has no file in storage. Nothing was saved.",
                Retryable = false
            });
        }

        // uac-r2 task 171: the version is written AS THE APPLICATION (the user may hold no role on the container — every
        // secure container, and any BU container they were not added to), so the row's pointer must name a container and
        // item this document may use. Under OBO, SPE's own ACL did that; under app-only a re-pointed row would otherwise
        // let a Write holder overwrite another container's file. Reuses OFFICE_017 ("no usable file in storage") rather
        // than minting a code the task pane has no message for — the file this row names is not one it may write.
        if (!await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                existingDocumentId, target.DriveId, target.ItemId, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Version save refused: existing document {ExistingDocumentId}'s storage pointer could not be verified.",
                existingDocumentId);
            return (null, new SaveError
            {
                Code = "OFFICE_017",
                Message = "The document's file in storage could not be verified, so a new version could not be written. "
                          + "Nothing was saved. An administrator must repair the document's storage location.",
                Retryable = false
            });
        }

        return (target, null);
    }

    /// <summary>
    /// FR-11 (task 023): the version path's write half — a new SPE version of the target's own drive item, the
    /// target row's file metadata refreshed, and finalization queued against the EXISTING document id.
    /// </summary>
    /// <remarks>
    /// <para>No row is created (the one-row invariant) and no membership <c>Added</c> event is published (no
    /// new row, so no ownership change). The job phases reuse the names the task pane keys its progress list
    /// on (<c>FileUploaded</c>, <c>RecordsCreated</c>, <c>Complete</c> — <c>useSaveFlow.ts</c>); on this path
    /// <c>RecordsCreated</c> means "the existing record was updated".</para>
    /// </remarks>
    private async Task<SaveResponse> CompleteVersionSaveAsync(
        OfficeDocumentPersistence.VersionTarget target,
        SaveRequest request,
        string userId,
        HttpContext httpContext,
        Guid jobId,
        JobStatusResponse jobRecord,
        string idempotencyKey,
        string correlationId,
        Stream content,
        string sanitizedFileName,
        long fileSize,
        Guid? callerSystemUserId,
        CancellationToken cancellationToken)
    {
        var driveId = target.DriveId!;
        var itemId = target.ItemId!;

        var write = await _storageUploader.WriteNewVersionAsync(driveId, itemId, content, cancellationToken);
        if (!write.Success)
        {
            jobRecord = jobRecord with
            {
                Status = JobStatus.Failed,
                CurrentPhase = "UploadFailed",
                CompletedAt = DateTimeOffset.UtcNow
            };
            await _jobs.RecordAsync(jobRecord, write.Error, cancellationToken);

            var code = write.ErrorCode ?? "OFFICE_012";
            return new SaveResponse
            {
                Success = false,
                Error = new SaveError
                {
                    Code = code,
                    Message = code switch
                    {
                        "OFFICE_017" => "The document's file was not found in storage, so a new version could not be written. Nothing was saved.",
                        "OFFICE_019" => "The document is locked for editing, so a new version could not be written. Nothing was saved; try again when it is released.",
                        "OFFICE_009" => "You do not have permission to write this document's file. Nothing was saved.",
                        _ => "Failed to write the new version to storage"
                    },
                    Details = write.Error,
                    Retryable = code is "OFFICE_012" or "OFFICE_019"
                }
            };
        }

        jobRecord = jobRecord with { Status = JobStatus.Running, Progress = 30, CurrentPhase = "FileUploaded" };
        await _jobs.RecordAsync(jobRecord, null, cancellationToken);

        // GitHub #3677: the version is a change the signed-in person made; the row's modifiedby is the application user (this write is
        // app-only), so the person is recorded beside it. null (the caller did not resolve to a systemuser) writes nothing.
        var metadataRefreshed = await _documentPersistence.RecordNewVersionAsync(
            target, write.ItemName, write.WebUrl, fileSize, cancellationToken, modifiedByPersonId: callerSystemUserId);

        jobRecord = jobRecord with { Progress = 50, CurrentPhase = "RecordsCreated" };
        await _jobs.RecordAsync(jobRecord, null, cancellationToken);

        // The EXISTING document id and the SAME drive item: downstream artifacts and AI attach to this record.
        // The file name is SPE's (a PUT by item id does not rename the item), falling back to the row's.
        // Task 029: isVersionSave stamps THIS save's job id on the payload, so the profile and index refresh for the
        // version just written instead of being answered "already processed" by the first save's keys.
        await _jobQueue.QueueUploadFinalizationAsync(
            jobId,
            idempotencyKey,
            correlationId,
            userId,
            request,
            driveId,
            itemId,
            write.ItemName ?? target.FileName ?? sanitizedFileName,
            fileSize,
            target.DocumentId,
            isVersionSave: true,
            owningTeamId: null, // a version save creates no document; its row keeps its existing owner
            cancellationToken);

        jobRecord = jobRecord with
        {
            Status = JobStatus.Completed,
            Progress = 100,
            CurrentPhase = "Complete",
            CompletedAt = DateTimeOffset.UtcNow,
            // Task 039 (finding 3): the EXISTING document — a version never creates one.
            Result = DocumentResult(target.DocumentId, itemId, driveId, write.WebUrl)
        };
        await _jobs.RecordAsync(jobRecord, null, cancellationToken);

        _logger.LogInformation(
            "ProcessingJob {JobId} completed: new SPE version of item {ItemId} saved to existing document {DocumentId} " +
            "(metadata refreshed: {MetadataRefreshed}, comment supplied: {HasComment}). Finalization queued.",
            jobId, itemId, target.DocumentId, metadataRefreshed, !string.IsNullOrWhiteSpace(request.Document?.VersionComment));

        return new SaveResponse
        {
            Success = true,
            Duplicate = false,
            JobId = jobId,
            StatusUrl = $"/api/office/jobs/{jobId}",
            StreamUrl = $"/api/office/jobs/{jobId}/stream"
        };
    }

    /// <inheritdoc />
    /// <remarks>
    /// Task 060 (#1084): read from the job's Dataverse row through <see cref="OfficeJobStatusService"/>. It used to be a
    /// process-wide static dictionary, with a Dataverse fallback that read an anonymous type through <c>dynamic</c> and
    /// therefore threw in production, so a restart or a second instance answered 404.
    /// </remarks>
    public Task<JobStatusResponse?> GetJobStatusAsync(
        Guid jobId,
        string? userId,
        CancellationToken cancellationToken = default)
        => _jobs.GetAsync(jobId, userId, cancellationToken);

    /// <inheritdoc />
    public Task<JobStatusResponse?> GetJobStatusAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        // Without ownership validation: authorization filters use this overload to verify the job exists and read its
        // recorded creator.
        return _jobs.GetAsync(jobId, userId: null, cancellationToken);
    }
    /// <inheritdoc />
    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        // Basic health check - always returns true for now
        // Will be expanded to check dependencies (Dataverse, SPE, etc.)
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    /// <remarks>Delegates to <see cref="OfficeSearchService"/> (task 059). The search code moved there verbatim.</remarks>
    public Task<EntitySearchResponse> SearchEntitiesAsync(
        EntitySearchRequest request,
        string userId,
        Guid callerSystemUserId,
        CancellationToken cancellationToken = default)
        => _search.SearchEntitiesAsync(request, userId, callerSystemUserId, cancellationToken);

    /// <inheritdoc />
    /// <remarks>Delegates to <see cref="OfficeSearchService"/> (task 059).</remarks>
    public Task<ReferenceListResponse> GetReferenceListAsync(
        OfficeReferenceList list,
        CancellationToken cancellationToken = default)
        => _search.GetReferenceListAsync(list, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// <para>Slice 3 (#10, email-communication-intelligence-r2 2026-09-02): implements the inline
    /// "New record" for the add-in "Related to" picker. Scope = <b>Matter, Project</b>; other types
    /// return null (endpoint 403s) until built out. An <b>Invoice</b> was in scope until ebilling-r1 task 096 (owner L: an invoice is
    /// created only by submission); the route refuses it with 400 <c>OFFICE_023</c> and this returns null, writing nothing.</para>
    /// <para><b>Matter</b> (task 030, FR-13) and <b>Project</b> (task 031, FR-13) are created by the ONE server create,
    /// <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"/>, as the caller (field mapping task 018b):
    /// this method is a thin adapter that maps the request to that service's payload and its refusal to the Office codes
    /// (<see cref="MapQuickCreateRefusal"/>). Neither writes its entity's number — the platform's autonumber assigns
    /// <c>sprk_matternumber</c> / <c>sprk_projectnumber</c> (task 076, interim). A refusal surfaces as
    /// <see cref="Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException"/> (no row written); see
    /// <see cref="QuickCreateViaCreationServiceAsync"/>.</para>
    /// </remarks>
    public async Task<QuickCreateResponse?> QuickCreateAsync(
        QuickCreateEntityType entityType,
        QuickCreateRequest request,
        string userId,
        string? ownerSystemUserId = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Quick create requested for {EntityType} by user {UserId}",
            entityType,
            userId);

        // Scope: Matter + Project. Others are not supported — an Invoice in particular (ebilling-r1 task 096, owner L): an invoice is
        // created only by submission, so the route refuses it (OFFICE_023) before this runs, and this returns null for it, writing nothing.
        if (entityType is not (QuickCreateEntityType.Matter or QuickCreateEntityType.Project))
        {
            _logger.LogInformation(
                "Quick create for {EntityType} is not supported (Matter/Project only).",
                entityType);
            return null;
        }

        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return null; // endpoint validates Name; guard defensively
        }

        // FR-13: Matter (task 030) and Project (task 031) both go through the shared server-side creation service —
        // load-bearing owner, BU defaults, Field Mapping Framework, plus the matter-type lookup for Matter. Neither
        // writes its entity's number; a separate on-create numbering component owns both.
        return await QuickCreateViaCreationServiceAsync(
                entityType, name, request, userId, ownerSystemUserId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The Matter (task 030) and Project (task 031) leg of <see cref="QuickCreateAsync"/>: a thin adapter over the ONE
    /// server create (field mapping task 018b, FR-13 part 2, FR-12). It maps the request to
    /// <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"/>'s payload, creates as the CALLER, and maps the
    /// outcome back to <see cref="QuickCreateResponse"/> and the Office codes (<see cref="MapQuickCreateRefusal"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>What the adapter supplies</b> (task 018 notes, 018b-1 inventory): the trimmed name and description; the
    /// optional references the request names, declared by the registry (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordTableRule.OptionalReferenceLookups"/>:
    /// one the caller may not use is dropped with a warning, never refused — 018a K-3); the Assigned To contact the
    /// request names, in the caller's payload (so it is checked, and refused, as the caller — UAC-r2 condition (b) item 1),
    /// else the maker's linked contact as a post-mapping default on the registry's for-person column (fill-only after
    /// mapping; dropped with a warning when the caller may not use it — 018a K-7); and, for a Project created from a matter
    /// or project, the regarding pair naming that record, derived here BEFORE the create (#2191 K2), so isolation never
    /// depends on field mapping. Every check, the owner, the search-index default, the number and the post-create steps
    /// are the service's; no check is duplicated here (ADR-008 path A).</para>
    /// <para><b>A client regarding pair</b> (G4, UAC-r2 condition 1, 2026-10-22): <see cref="QuickCreateRequest"/> carries
    /// no regarding member and System.Text.Json skips unknown members, so the only pair this adapter ever writes is the
    /// derived one; the old <c>secure_source_filing_mismatch</c> refusal is unreachable by construction.</para>
    /// <para>A refusal surfaces as <see cref="Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException"/> because
    /// <see cref="IOfficeService.QuickCreateAsync"/> returns <c>QuickCreateResponse?</c> and its signature cannot change
    /// here (the shared <c>Phase2EndToEndFixture</c> mocks it); the endpoint renders it in the Office ProblemDetails shape.
    /// A fault in the create propagates to the endpoint's generic 500 (<c>OFFICE_INTERNAL</c>).</para>
    /// </remarks>
    private async Task<QuickCreateResponse?> QuickCreateViaCreationServiceAsync(
        QuickCreateEntityType entityType,
        string name,
        QuickCreateRequest request,
        string userId,
        string? ownerSystemUserId,
        CancellationToken cancellationToken)
    {
        var table = QuickCreateFieldRequirements.GetLogicalName(entityType);
        var rule = Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.Find(table)
            ?? throw new InvalidOperationException($"'{table}' has no record-creation rule.");
        var forPerson = rule.ForPerson
            ?? throw new InvalidOperationException($"'{table}' declares no for-person column.");
        var noun = Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NounOf(table);
        var title = $"{QuickCreateFieldRequirements.GetDisplayName(entityType)} Not Created";

        // G3 (decided 2026-10-22): the endpoint-resolved systemuser is an INPUT precondition, not an authorization check —
        // the maker's-contact default below needs it before the create. The identity check is the service's WhoAmI under the
        // caller's own token (ADR-028).
        if (!Guid.TryParse(ownerSystemUserId, out var makerSystemUserId) || makerSystemUserId == Guid.Empty)
        {
            _logger.LogWarning(
                "[RECORD-CREATE] Refusing {Entity} quick-create for caller {CallerUserId}: no resolved Dataverse systemuser.",
                table, userId);
            throw new SdapProblemException(QuickCreateOwnerUnresolvedCode, title, OwnerUnresolvedDetail(noun),
                StatusCodes.Status403Forbidden);
        }

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [entityType == QuickCreateEntityType.Matter ? MatterNameColumn : ProjectNameColumn] = name,
        };
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            payload[entityType == QuickCreateEntityType.Matter ? MatterDescriptionColumn : ProjectDescriptionColumn] =
                request.Description.Trim();
        }

        // The optional references (Guid.Empty is how some clients say "unset": treated as absent, never rejected).
        foreach (var (column, target, id) in QuickCreateReferences(entityType, request))
        {
            if (id is { } chosen && chosen != Guid.Empty)
                payload[column] = LookupValue(target, chosen);
        }

        // Assigned To: the contact the request names wins, in the caller's payload — checked as the caller at step 5 and
        // REFUSED when they may not use it (UAC-r2 condition (b) item 1). Else a mapped value; else the maker's own linked
        // contact, as a post-mapping default (fill-only after mapping; dropped with a warning when it cannot be used).
        Dictionary<string, object?>? defaults = null;
        var makerHasNoContact = false;
        if (request.AssignedToContactId is { } assignee && assignee != Guid.Empty)
        {
            payload[forPerson.Column] = LookupValue(forPerson.RelatedTable, assignee);
        }
        else if (await ResolveMakerContactIdAsync(makerSystemUserId, cancellationToken).ConfigureAwait(false) is { } makerContact)
        {
            defaults = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [forPerson.Column] = new Microsoft.Xrm.Sdk.EntityReference(forPerson.RelatedTable, makerContact),
            };
        }
        else
        {
            makerHasNoContact = true;
        }

        // A Project created FROM a matter or project is filed under it (#2191 K2): the pair is derived here, before the
        // create, from the request's own source — never left to field mapping, which never writes a pair (fill-only).
        var parentTable = string.Empty;
        var parentId = Guid.Empty;
        var filedUnderParent = entityType == QuickCreateEntityType.Project
            && IsFiledUnderItsSource(request, out parentTable, out parentId);
        if (filedUnderParent)
        {
            var (typeId, retryable) = await DeriveFiledUnderTypeAsync(parentTable, cancellationToken).ConfigureAwait(false);
            if (typeId is not { } recordType)
            {
                throw new SdapProblemException(Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined, title,
                    FiledUnderUndeterminedDetail(retryable), StatusCodes.Status403Forbidden);
            }

            // The canonical spelling (lower-case "D"), so a text-equality reader of the pair's id matches it.
            payload[Sprk.Bff.Api.Services.Access.SecureRootInheritance.PairIdColumn] = parentId.ToString("D").ToLowerInvariant();
            payload[Sprk.Bff.Api.Services.Access.SecureRootInheritance.PairTypeColumn] = LookupValue(RecordTypeEntity, recordType);
        }

        // Field mapping only when the request names a source (as before); read as the caller (FR-04).
        Sprk.Bff.Api.Services.RecordCreation.RecordCreationMapping? mapping = null;
        if (!string.IsNullOrWhiteSpace(request.SourceEntityType) && request.SourceRecordId is { } sourceId && sourceId != Guid.Empty)
        {
            var token = _http.HttpContext is { } context ? TokenHelper.ExtractBearerTokenOrNull(context) : null;
            mapping = Sprk.Bff.Api.Services.RecordCreation.RecordCreationMapping.ForCaller(
                _callerAccess, token, request.SourceEntityType.Trim().ToLowerInvariant(), sourceId);
        }

        var outcome = await _recordCreation.CreateAsync(
                new Sprk.Bff.Api.Services.RecordCreation.RecordCreationRequest(
                    table,
                    new Sprk.Bff.Api.Services.RecordCreation.RecordCreationPayload.WebApi(
                        System.Text.Json.JsonSerializer.SerializeToElement(payload)))
                {
                    Mapping = mapping,
                    ReferenceLookupColumns = rule.OptionalReferenceLookups,
                    PostMappingDefaults = defaults,
                },
                Sprk.Bff.Api.Services.RecordCreation.RecordCreationPrincipal.ForCaller(
                    _callerDataverse, Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null),
                cancellationToken)
            .ConfigureAwait(false);

        if (outcome.Refusal is { } refusal)
        {
            var mapped = MapQuickCreateRefusal(refusal, noun, forPerson.Column, filedUnderParent);
            _logger.LogWarning(
                "[RECORD-CREATE] {Entity} quick-create refused: {Kind} {ServiceCode} → {OfficeCode} ({Status}), correlationId={CorrelationId}",
                table, refusal.Kind, refusal.Code, mapped.Code, mapped.Status, outcome.CorrelationId);
            // The Assigned To refusal is the route filter's shape (OFFICE_009 + reasonCode, title "Forbidden"): carry its reasonCode
            // so the endpoint renders ONE body whether the contact was unreadable (the filter) or readable but not appendable (here).
            if (mapped.ReasonCode is { } reasonCode)
            {
                throw new SdapProblemException(mapped.Code, "Forbidden", mapped.Detail, mapped.Status,
                    new Dictionary<string, object> { [AssigneeReasonCodeExtension] = reasonCode });
            }

            throw new SdapProblemException(mapped.Code, title, mapped.Detail, mapped.Status);
        }

        if (outcome.CreatedId is not { } createdId)
        {
            // Neither a row nor a refusal: never a 200 (fail closed).
            throw new SdapProblemException(OfficeErrorCodes.InternalError, title, InternalErrorDetail(noun),
                StatusCodes.Status500InternalServerError);
        }

        if (makerHasNoContact && !Wrote(outcome, forPerson.Column))
        {
            _logger.LogWarning(
                "assigned_internal_unset: entity={Entity} maker={MakerId} reason={Reason} — the maker has no linked contact, so "
                + "{Column} is left blank (never an email match); the record is still owned by its team",
                table, makerSystemUserId, "maker_has_no_linked_contact", forPerson.Column);
        }

        var warnings = outcome.Warnings.ToList();

        // G1 (decided 2026-10-22): the type is required in the pane, but a missing one is NOT a rejection — the user is told,
        // unless a type they chose was already dropped with its own warning.
        if (entityType == QuickCreateEntityType.Matter
            && !Wrote(outcome, MatterTypeColumn)
            && !outcome.MappingWarnings.Any(w =>
                w.Code == Sprk.Bff.Api.Services.RecordCreation.RecordCreationWarning.ReferenceValueDroppedCode
                && string.Equals(w.Column, MatterTypeColumn, StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add(NoMatterTypeWarning);
        }

        return new QuickCreateResponse
        {
            Id = createdId,
            EntityType = entityType,
            LogicalName = table,
            Name = name,
            Warnings = warnings.Count > 0 ? warnings : null,
            // Org URL isn't known server-side (the add-in must not be org-pinned).
            Url = null
        };
    }

    /// <summary>G1: the warning a created matter with no type carries (owner decision 2026-09-11).</summary>
    internal const string NoMatterTypeWarning = "No matter type was supplied. Open the matter and set its type.";

    /// <summary>The matter's and project's own columns the adapter writes (live metadata; was the Office core's).</summary>
    internal const string MatterNameColumn = "sprk_mattername";
    internal const string MatterDescriptionColumn = "sprk_matterdescription";
    internal const string MatterTypeColumn = "sprk_mattertype";
    internal const string ProjectNameColumn = "sprk_projectname";
    internal const string ProjectDescriptionColumn = "sprk_projectdescription";

    /// <summary>The contact row the quick-create defaults prefill reads (<see cref="ResolveDefaultAssigneeAsync"/>; was the Office core's).</summary>
    private const string ContactEntity = "contact";
    private const string ContactNameAttribute = "fullname";
    private const string ContactEmailAttribute = "emailaddress1";

    /// <summary>The ADR-024 record-type catalog: the pair's type names one of its rows.</summary>
    internal const string RecordTypeEntity = "sprk_recordtype_ref";

    /// <summary>The Office refusal codes of the quick-create Matter/Project leg (NFR-07: unchanged).</summary>
    internal const string QuickCreateOwnerUnresolvedCode = "owner_unresolved";
    internal const string CallerCannotCreateCode = "caller_cannot_create";
    internal const string CallerCannotFileUnderParentCode = "caller_cannot_file_under_parent";
    internal const string CallerRightsUnverifiableCode = "caller_rights_unverifiable";

    /// <summary>The request's optional references: (column, target table, chosen id). Their columns are the registry's.</summary>
    private static IEnumerable<(string Column, string Target, Guid? Id)> QuickCreateReferences(
        QuickCreateEntityType entityType, QuickCreateRequest request) => entityType switch
        {
            QuickCreateEntityType.Matter =>
            [
                (MatterTypeColumn, "sprk_mattertype_ref", request.MatterTypeId),
            ("sprk_practicearea", "sprk_practicearea_ref", request.PracticeAreaId),
        ],
            QuickCreateEntityType.Project => [("sprk_projecttype_ref", "sprk_projecttype_ref", request.ProjectTypeId)],
            _ => [],
        };

    /// <summary>A lookup in the service's Web API payload: the target table and the record (no entity set to guess).</summary>
    private static Dictionary<string, object?> LookupValue(string relatedTable, Guid recordId) => new(StringComparer.Ordinal)
    {
        ["relatedTable"] = relatedTable,
        ["recordId"] = recordId.ToString("D"),
    };

    /// <summary>
    /// Whether the create wrote <paramref name="column"/>: <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationOutcome.WrittenColumns"/>
    /// names a lookup by its bind key in the metadata's casing, so compare case-insensitively with and without the suffix.
    /// </summary>
    private static bool Wrote(Sprk.Bff.Api.Services.RecordCreation.RecordCreationOutcome outcome, string column) =>
        outcome.WrittenColumns.Any(written =>
            string.Equals(written, column, StringComparison.OrdinalIgnoreCase)
            || string.Equals(written, column + "@odata.bind", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The maker's linked contact id (task 141's link), or <see langword="null"/> when there is none or it could not be
    /// resolved. The ONE place the default assignee is decided: both the create (the <c>PostMappingDefaults</c> Assigned To
    /// entry in <see cref="QuickCreateViaCreationServiceAsync"/>) and the pane's prefill (<see cref="ResolveDefaultAssigneeAsync"/>)
    /// read it, so the prefill can never name someone the server would not (task 100). Never throws but a cancellation.
    /// </summary>
    private async Task<Guid?> ResolveMakerContactIdAsync(Guid makerSystemUserId, CancellationToken ct)
    {
        try
        {
            var contactId = (await _identity.ResolveAsync(makerSystemUserId, ct).ConfigureAwait(false)).ContactId;
            return contactId is { } id && id != Guid.Empty ? id : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-CREATE] The maker's linked contact could not be resolved for {MakerId}", makerSystemUserId);
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Moved intact from the deleted Office creation core (field mapping task 018c). The contact row is read app-only. That
    /// discloses nothing: it is the caller's OWN identity link, resolved from their own <c>systemuserid</c>; the route takes no
    /// id. Never throws for a Dataverse fault — no prefill is the worst case, and the user can still pick someone.
    /// </remarks>
    public async Task<QuickCreateContactOption?> ResolveDefaultAssigneeAsync(Guid callerSystemUserId, CancellationToken cancellationToken)
    {
        if (callerSystemUserId == Guid.Empty
            || await ResolveMakerContactIdAsync(callerSystemUserId, cancellationToken).ConfigureAwait(false) is not { } contactId)
        {
            return null;
        }

        Microsoft.Xrm.Sdk.Entity? contact;
        try
        {
            contact = await _genericEntityService
                .RetrieveAsync(ContactEntity, contactId, [ContactNameAttribute, ContactEmailAttribute], cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[RECORD-CREATE] The default assignee contact {ContactId} could not be read; no prefill.", contactId);
            return null;
        }

        var name = contact?.GetAttributeValue<string>(ContactNameAttribute)?.Trim();
        var email = contact?.GetAttributeValue<string>(ContactEmailAttribute)?.Trim();
        if (string.IsNullOrEmpty(email))
        {
            email = null;
        }

        // A contact with neither a name nor an email gives the user nothing to recognise — no prefill.
        var display = string.IsNullOrEmpty(name) ? email : name;
        if (display is null)
        {
            return null;
        }

        return new QuickCreateContactOption { Id = contactId, Name = display, Email = email };
    }

    /// <summary>
    /// True when the request creates the project FROM a matter or project (the tables that pass security on,
    /// <see cref="Sprk.Bff.Api.Services.Access.SecureRootInheritance.IsParent"/>) — the record it is then filed under.
    /// </summary>
    private static bool IsFiledUnderItsSource(QuickCreateRequest request, out string table, out Guid id)
    {
        table = request.SourceEntityType?.Trim().ToLowerInvariant() ?? string.Empty;
        id = request.SourceRecordId ?? Guid.Empty;
        return id != Guid.Empty && Sprk.Bff.Api.Services.Access.SecureRootInheritance.IsParent(table);
    }

    /// <summary>
    /// The active <see cref="RecordTypeEntity"/> row for <paramref name="table"/> — the pair's type (ported from the Office
    /// core's <c>DeriveFiledUnderPairAsync</c>; <c>OfficeSearchService.ResolveRegardingRecordTypeIdAsync</c> is not reused
    /// because it folds a fault and a missing row into one answer). One app-only catalog read; no type when there is no
    /// such row (configuration — a retry will not help) or it cannot be read (<c>Retryable</c>) — never a guess.
    /// </summary>
    private async Task<(Guid? TypeId, bool Retryable)> DeriveFiledUnderTypeAsync(string table, CancellationToken ct)
    {
        try
        {
            var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(RecordTypeEntity)
            {
                ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(RecordTypeEntity + "id"),
                TopCount = 1,
            };
            query.Criteria.AddCondition("sprk_recordlogicalname", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, table);
            query.Criteria.AddCondition("statecode", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, 0);

            var rows = await _genericEntityService.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (rows?.Entities.FirstOrDefault() is { } row && row.Id != Guid.Empty)
                return (row.Id, false);

            _logger.LogError(
                "[RECORD-CREATE] No active {Catalog} row names {Table}, so a project created from it cannot be filed under it. "
                + "Refused (fail closed).", RecordTypeEntity, table);
            return (null, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[RECORD-CREATE] The {Catalog} row for {Table} could not be read, so a project created from it cannot be filed "
                + "under it. Refused (fail closed).", RecordTypeEntity, table);
            return (null, true);
        }
    }

    /// <summary>The old core's two wordings of <c>record_owner_parent_undetermined</c>: a read that failed, or no catalog row.</summary>
    internal static string FiledUnderUndeterminedDetail(bool retryable) =>
        "The project was not created: whether the record it is created from is secure could not be determined, and a "
        + "project filed under a secure record must be created secure. "
        + (retryable ? "Try again." : "Ask an administrator to check the record types configured in this environment.");

    private static string OwnerUnresolvedDetail(string noun) =>
        $"Your account could not be matched to a Dataverse user, so the new {noun} could not be assigned to you and was not "
        + "created. Ask an administrator to check that your user is provisioned in this environment.";

    private static string InternalErrorDetail(string noun) =>
        $"The new {noun} could not be created because of an unexpected server condition. Nothing was created.";

    /// <summary>The <see cref="SdapProblemException.Extensions"/> key that carries the Assigned To refusal's <c>reasonCode</c>.</summary>
    internal const string AssigneeReasonCodeExtension = "reasonCode";

    /// <summary>An Office quick-create refusal: the ProblemDetails <c>errorCode</c>, its status and its detail.</summary>
    internal sealed record QuickCreateRefusal(string Code, int Status, string Detail)
    {
        /// <summary>
        /// Set only for the Assigned To refusal, which is rendered in the route filter's own shape (<c>errorCode</c>
        /// <c>OFFICE_009</c>, this <c>reasonCode</c>, title "Forbidden"): see
        /// <see cref="Sprk.Bff.Api.Api.Filters.QuickCreateSourceAccessFilter"/>.
        /// </summary>
        public string? ReasonCode { get; init; }
    }

    /// <summary>
    /// THE refusal map of the quick-create Matter/Project leg (field mapping task 018b, ADR-019, NFR-07; UAC-r2 condition (b)
    /// item iii): one row per service refusal kind and code, each to the Office code and status the old core gave. A kind
    /// or code with no row fails closed to the generic <see cref="OfficeErrorCodes.InternalError"/> 500 — never a 200.
    /// <c>OfficeQuickCreateRefusalMapTests</c> enumerates every kind and code the service can return and fails on one this
    /// map does not name.
    /// </summary>
    /// <remarks>
    /// <para>G2: a <c>PrincipalUnresolved</c> refusal carries the WhoAmI failure. No Dataverse user (<c>AccessDenied</c>) is
    /// 403 <c>owner_unresolved</c>; no usable token (<c>UserContextRequired</c>, <c>OboNotConfigured</c>,
    /// <c>OboExchangeFailed</c>), an absent failure or any other is 500 <c>caller_rights_unverifiable</c> (fail closed).</para>
    /// <para>G5: a step-5 <c>NotFoundOrDenied</c> refusal names its column. The Assigned To column is the existing Office
    /// assignee refusal (<see cref="Sprk.Bff.Api.Api.Filters.QuickCreateSourceAccessFilter.AssigneeDeniedReasonCode"/>, its constant detail — never
    /// "not found"); any other column, or none, is <c>caller_cannot_file_under_parent</c>. The detail is never parsed.</para>
    /// </remarks>
    internal static QuickCreateRefusal MapQuickCreateRefusal(
        Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal refusal, string noun, string assignedToColumn,
        bool filedUnderParent)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        const int Forbidden = StatusCodes.Status403Forbidden;
        const int ServerError = StatusCodes.Status500InternalServerError;
        var internalError = new QuickCreateRefusal(OfficeErrorCodes.InternalError, ServerError, InternalErrorDetail(noun));

        return (refusal.Kind, refusal.Code) switch
        {
            // ── PrincipalUnresolved (G2) ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.PrincipalUnresolved, _)
                when refusal.ClientFailure?.ErrorCode == DataverseUserClientErrorCodes.AccessDenied
                => new(QuickCreateOwnerUnresolvedCode, Forbidden, OwnerUnresolvedDetail(noun)),
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.PrincipalUnresolved, _)
                => new(CallerRightsUnverifiableCode, ServerError,
                    $"The {noun} was not created: your permission to create it could not be checked."),

            // ── NotFoundOrDenied (G5) ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.NotFoundOrDenied, _)
                when string.Equals(refusal.RefusedColumn, assignedToColumn, StringComparison.OrdinalIgnoreCase)
                => new(OfficeErrorCodes.AccessDenied, Forbidden,
                    Sprk.Bff.Api.Api.Filters.QuickCreateSourceAccessFilter.AssigneeDeniedDetail)
                {
                    ReasonCode = Sprk.Bff.Api.Api.Filters.QuickCreateSourceAccessFilter.AssigneeDeniedReasonCode,
                },
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.NotFoundOrDenied, _)
                => new(CallerCannotFileUnderParentCode, Forbidden,
                    $"The {noun} was not created: you do not have permission to file a {noun} under the record it names."),

            // ── Forbidden ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Forbidden,
                Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal.DeniedCode)
                => new(CallerCannotCreateCode, Forbidden, refusal.Detail),
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Forbidden,
                Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint.ReasonCreatorNoAccess
                or Sprk.Bff.Api.Services.Access.AccessFollowsParent.SecureFlagReasonCode
                or Sprk.Bff.Api.Services.Access.AccessInheritance.ServerOnlyReasonCode)
                => new(refusal.Code, Forbidden, refusal.Detail),

            // ── Invalid: a value copied from a secure source files the row, which would not be secure (task 022 fix round 3).
            // The same request is refused every time: passed through with the service's words, never the generic 500. ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Invalid,
                Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal.MappingSourceSecureFilingCode)
                => new(refusal.Code, StatusCodes.Status400BadRequest, refusal.Detail),

            // ── OwnerUnresolved (stays 403) ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.OwnerUnresolved,
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined)
                => new(refusal.Code, Forbidden, $"The {noun} was not created: {refusal.Detail}."),
            // Ownership is record-first: the caller's own business unit is the cause only when the resolver names it (no
            // default team for the caller's unit, or the acting user could not be resolved). Any other code (a parent in
            // another unit with no owner team, a plan/resolver race's "Try again", the ownership exception) keeps the
            // service's own text — never Dataverse's — so the user is not told to check a unit that is not the cause.
            // A project filed under a record is owned by THAT record's unit (record-first), so its missing default team is the
            // record's unit's, not the caller's: neutral wording. Without a parent the caller's own unit decides.
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.OwnerUnresolved,
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.NoDefaultOwnerTeam)
                when filedUnderParent
                => new(OfficeErrorCodes.RecordOwnerUnresolved, Forbidden,
                    $"The {noun} could not be created: the business unit of the record it is filed under has no default owner "
                    + "team. Ask an administrator to check that unit's default team. Nothing was created."),
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.OwnerUnresolved,
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.NoDefaultOwnerTeam
                or Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ActingUserUnresolved)
                => new(OfficeErrorCodes.RecordOwnerUnresolved, Forbidden,
                    $"The new {noun} could not be assigned to your business unit's team, so it was not created. Ask an "
                    + "administrator to check that your user has a business unit and that the unit has its default team."),
            // UAC-r2 018b re-check F4: the service's owner details are often fragments written to be embedded ("a read
            // failed"), so they are wrapped the way the ParentUndetermined row and RecordCreationProblemMap wrap them.
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.OwnerUnresolved, _)
                => new(OfficeErrorCodes.RecordOwnerUnresolved, Forbidden,
                    $"The {noun} was not created: {refusal.Detail.TrimEnd().TrimEnd('.')}."),

            // ── Conflict ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Conflict,
                Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal.NumberUnavailableCode)
                => new(refusal.Code, StatusCodes.Status409Conflict, refusal.Detail),

            // ── Undecided: the secure-create plan's and provisioning's own codes pass through (500) ──
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Undecided,
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.SecureOwnerTeamUnresolved)
                => new(refusal.Code, ServerError, refusal.Detail),
            // The isolated row's removal carries the provisioning code that failed (RecordCreationService.AfterCreateAsync passes
            // secured.ReasonCode): creator_share_failed ("Try again in a few minutes"), creator_no_access ("an administrator needs
            // to review your access"), and so on. The old core passed each through at 500 with its detail (NFR-07), so every
            // ProvisionProjectEndpoint.Reason* constant does. The set is read from those constants (ProvisioningReasonCodes), not
            // matched by a "sdap.provision." prefix: a code passes through because someone declared it, and the refusal-map test
            // reflects over the same type, so a new constant is a decided row rather than a silent one.
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Undecided, var provisioningCode)
                when ProvisioningReasonCodes.Contains(provisioningCode)
                => new(refusal.Code, ServerError, refusal.Detail),
            (Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Undecided, var code)
                when code.StartsWith(SecureInheritReasonPrefix, StringComparison.Ordinal)
                => new(refusal.Code, ServerError, refusal.Detail),

            // ── Everything else — Invalid, BlockedColumn (the adapter built the payload: a server defect), Unavailable,
            //    Upstream, Undecided no_decision, Forbidden system_principal_unsupported, an unknown code or kind — fails
            //    closed to the generic Office 500. ──
            _ => internalError,
        };
    }

    /// <summary>
    /// Every <c>Reason*</c> code <see cref="Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint"/> declares, read from its
    /// constants (its private <c>ReasonKey</c> is the body key, not a code: only values under <c>sdap.provision.</c> count).
    /// </summary>
    internal static readonly IReadOnlySet<string> ProvisioningReasonCodes =
        typeof(Sprk.Bff.Api.Api.ExternalAccess.ProvisionProjectEndpoint)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string)
                && f.Name.StartsWith("Reason", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(code => code.StartsWith("sdap.provision.", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The prefix of the isolated create's completion codes (<c>SecureRootInheritance.Reason*</c>), passed through.</summary>
    internal const string SecureInheritReasonPrefix = "sdap.inherit.";

    /// <summary>Friendly regarding type → (entity-specific <c>sprk_todo</c> lookup attribute, target logical name).
    /// Mirrors <c>TodoRegardingUpdateBuilder.TODO_REGARDING_CATALOG</c>. The first three entries are the types
    /// the add-in "Related to" picker offers (Matter/Project/Invoice) and are looked up via
    /// <see cref="CreateTodoRequest.RegardingEntityType"/>. The <c>Document</c> / <c>Communication</c> entries
    /// (FR-14, task 035) are the pane's independent "carrying" regarding — looked up via
    /// <see cref="CreateTodoRequest.DocumentId"/> / <see cref="CreateTodoRequest.CommunicationId"/>, NOT via
    /// <c>RegardingEntityType</c> — because both a carrier and a record may be set on the same call. See
    /// <c>notes/035-todo-regarding-decision.md</c>.
    ///
    /// <para><b>Internal, not private (task 064).</b> <see cref="Sprk.Bff.Api.Api.Filters.TodoSourceAccessFilter"/>
    /// read-gates exactly the ids this table causes to be WRITTEN, and it drives off this table rather than
    /// declaring its own copy. That is the forcing function: adding a row here automatically gates the new
    /// type, and a row that disappears un-gates a write that also stops happening. Two tables would have
    /// drifted, and the drift's failure direction is an ungated write.</para></summary>
    internal static readonly IReadOnlyDictionary<string, (string LookupAttribute, string LogicalName)> TodoRegardingMap =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Matter"] = ("sprk_regardingmatter", "sprk_matter"),
            ["Project"] = ("sprk_regardingproject", "sprk_project"),
            ["Invoice"] = ("sprk_regardinginvoice", "sprk_invoice"),
            ["Document"] = ("sprk_regardingdocument", "sprk_document"),
            ["Communication"] = ("sprk_regardingcommunication", "sprk_communication"),
        };

    /// <inheritdoc />
    /// <remarks>
    /// <para><b>A thin adapter over the ONE server create</b> (field mapping task 030a, spec FR-18): the request becomes
    /// <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"/>'s Web API payload, created as the CALLER (WhoAmI
    /// under their own token, ADR-028), and the service's refusal becomes this route's existing codes (<see cref="MapTodoRefusal"/>,
    /// NFR-07). The adapter writes only what the user entered and the records the request names: the record regarding with its
    /// ADR-024 pair (which describes the RECORD, never a carrier), the document and communication carriers, and the requested
    /// Assigned To. Everything a To Do inherits is the service's: field mapping from what it is filed under (fill-only, read as
    /// the caller), the caller checks on the merged row (AppendTo on every record named, ADR-008 path A), the I-1 stamp derived
    /// before the create (from the record, else the single carrier; two carriers and no record stamp nothing), the inherited
    /// Access Permission, the record-first owner and the creator person.</para>
    /// <para><b>Assigned To.</b> The contact the request names wins, in the caller's payload. Else a mapped value; else the
    /// caller's own linked contact (task 141, read as before), as a post-mapping default on the table's for-person column, so
    /// the Daily Briefing finds the To Do (task 083). A caller with no linked contact still gets their To Do, with a warning.</para>
    /// </remarks>
    public async Task<CreateTodoResponse?> CreateTodoAsync(
        CreateTodoRequest request,
        string userId,
        string? ownerSystemUserId = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Create To Do requested by user {UserId}", userId);

        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return null; // endpoint validates Name; guard defensively.
        }

        const string TodoTableName = "sprk_todo";
        var rule = Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.Find(TodoTableName)
            ?? throw new InvalidOperationException($"'{TodoTableName}' has no record-creation rule.");
        var forPerson = rule.ForPerson
            ?? throw new InvalidOperationException($"'{TodoTableName}' declares no for-person column.");

        // The user's own values (mirrors CreateTodoWizard's todoService.createTodo — statecode/statuscode Active+Open).
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sprk_name"] = name,
            ["statecode"] = 0,  // Active
            ["statuscode"] = 1, // Open
            ["sprk_priorityscore"] = request.PriorityScore,
            ["sprk_effortscore"] = request.EffortScore,
        };

        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            payload["sprk_description"] = request.Description!.Trim();
        }

        // sprk_duedate is Date-Only: the supplied yyyy-MM-dd (best-effort parse; an unparseable date is left out, as before).
        if (!string.IsNullOrWhiteSpace(request.DueDate)
            && DateOnly.TryParse(request.DueDate, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var due))
        {
            payload["sprk_duedate"] = due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        // Regarding (the filed record) — the entity-specific lookup and the ADR-024 pair naming that record.
        string? targetTable = null;
        if (!string.IsNullOrWhiteSpace(request.RegardingEntityType)
            && request.RegardingRecordId is { } regardingId && regardingId != Guid.Empty
            && TodoRegardingMap.TryGetValue(request.RegardingEntityType!, out var reg))
        {
            targetTable = reg.LogicalName;
            payload[reg.LookupAttribute] = LookupValue(reg.LogicalName, regardingId);
            payload["sprk_regardingrecordid"] = regardingId.ToString();
            if (!string.IsNullOrWhiteSpace(request.RegardingRecordName))
            {
                payload["sprk_regardingrecordname"] = request.RegardingRecordName!.Trim();
            }

            // The relative record URL beside the id and name (045c, gap G5): the writer holds the table and the id, and
            // RegardingRecordType owns the format every other writer of the pair uses. The reference number needs a read of
            // the record, which this adapter does not make, so it is left unset (never guessed).
            payload["sprk_regardingrecordurl"] = RegardingRecordType.BuildRecordUrl(reg.LogicalName, regardingId.ToString("D"));

            // Best-effort record-type ref (the denormalized ADR-024 resolver lookup): the typed lookup above is the
            // load-bearing relationship; a missing type only affects cross-entity display.
            var recordTypeId = await _search.ResolveRegardingRecordTypeIdAsync(reg.LogicalName, cancellationToken)
                .ConfigureAwait(false);
            if (recordTypeId is { } rtId && rtId != Guid.Empty)
            {
                payload["sprk_regardingrecordtype"] = LookupValue(RecordTypeEntity, rtId);
            }
        }

        // Carrying regarding (FR-14, task 035) — the open Word document or the Outlook email being filed. Independent of the
        // record regarding: both may be written to the same sprk_todo. Neither touches the pair, which describes the RECORD.
        if (request.DocumentId is { } documentId && documentId != Guid.Empty)
        {
            var carrier = TodoRegardingMap["Document"];
            payload[carrier.LookupAttribute] = LookupValue(carrier.LogicalName, documentId);
            targetTable ??= carrier.LogicalName;
        }

        if (request.CommunicationId is { } communicationId && communicationId != Guid.Empty)
        {
            var carrier = TodoRegardingMap["Communication"];
            payload[carrier.LookupAttribute] = LookupValue(carrier.LogicalName, communicationId);
            targetTable ??= carrier.LogicalName;
        }

        // Assigned To → CONTACT: the requested one, in the caller's payload (checked as the caller); else the caller's own
        // linked contact as a post-mapping default (task 083, #1044 writer half).
        // Order on the row: the requested contact, else a value the matching field-mapping profile
        // fills, else the caller's linked contact. The caller's contact is only a default: the service drops it, with a warning,
        // when the caller may not AppendTo it.
        Dictionary<string, object?>? defaults = null;
        var callerHasNoContact = false;
        if (request.AssignedToContactId is { } contactId && contactId != Guid.Empty)
        {
            payload[forPerson.Column] = LookupValue(forPerson.RelatedTable, contactId);
        }
        else if (Guid.TryParse(ownerSystemUserId, out var callerSystemUserId)
                 && await ResolveMakerContactIdAsync(callerSystemUserId, cancellationToken).ConfigureAwait(false) is { } callerContact)
        {
            defaults = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [forPerson.Column] = new Microsoft.Xrm.Sdk.EntityReference(forPerson.RelatedTable, callerContact),
            };
        }
        else
        {
            callerHasNoContact = true;
        }

        // Field mapping from what the To Do is filed under (the source is inferred by the service), read as the caller (FR-04).
        var token = _http.HttpContext is { } context ? TokenHelper.ExtractBearerTokenOrNull(context) : null;
        var outcome = await _recordCreation.CreateAsync(
                new Sprk.Bff.Api.Services.RecordCreation.RecordCreationRequest(
                    TodoTableName,
                    new Sprk.Bff.Api.Services.RecordCreation.RecordCreationPayload.WebApi(
                        System.Text.Json.JsonSerializer.SerializeToElement(payload)))
                {
                    Mapping = Sprk.Bff.Api.Services.RecordCreation.RecordCreationMapping.ForCaller(_callerAccess, token),
                    PostMappingDefaults = defaults,
                },
                Sprk.Bff.Api.Services.RecordCreation.RecordCreationPrincipal.ForCaller(
                    _callerDataverse, Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null),
                cancellationToken)
            .ConfigureAwait(false);

        if (outcome.Refusal is { } refusal)
        {
            _logger.LogWarning(
                "Create To Do refused: {Kind} {ServiceCode}, correlationId={CorrelationId}",
                refusal.Kind, refusal.Code, outcome.CorrelationId);
            if (MapTodoRefusal(refusal, targetTable) is { } problem)
            {
                throw problem;
            }

            return null; // the route's existing generic failure (403 OFFICE_010, non-transient kinds); nothing was written
        }

        if (outcome.CreatedId is not { } todoId)
        {
            return null; // neither a row nor a refusal: never a 201 (fail closed)
        }

        if ((callerHasNoContact || defaults is not null) && !Wrote(outcome, forPerson.Column))
        {
            // Two different reasons, never one: no link to offer, or a contact that was offered but the service did not write
            // (the caller may not AppendTo it, or it could not be checked). The second is named by the service's own warning.
            var reason = callerHasNoContact ? "caller_has_no_linked_contact" : "caller_contact_not_appendable";
            var detail = callerHasNoContact
                ? "the caller has no linked contact"
                : outcome.MappingWarnings
                    .FirstOrDefault(w =>
                        w.Code == Sprk.Bff.Api.Services.RecordCreation.RecordCreationWarning.DefaultValueDroppedCode
                        && string.Equals(w.Column, forPerson.Column, StringComparison.OrdinalIgnoreCase))
                    ?.Detail
                  ?? "the caller's contact was not written";
            _logger.LogWarning(
                "todo_assignee_unset: caller={CallerId} reason={Reason} — no assignee was chosen and {Detail}, so "
                + "sprk_assignedto is left blank; the To Do is still created (never refused) but will not surface in the "
                + "caller's Daily Briefing",
                ownerSystemUserId ?? "(unresolved)",
                reason,
                detail);
        }

        _logger.LogInformation(
            "Create To Do completed: Id={TodoId}, Regarding={RegardingType}",
            todoId, request.RegardingEntityType ?? "(none)");

        return new CreateTodoResponse { TodoId = todoId, Name = name };
    }

    /// <summary>
    /// The To Do route's answer to a refusal of the unified create (NFR-07, ADR-019: the route's existing codes, unchanged):
    /// no owner → 403 <see cref="OfficeErrorCodes.RecordOwnerUnresolved"/> with the words it had; a record the request names
    /// that the caller may not use, or that does not exist → the route filter's ONE uniform refusal (403
    /// <see cref="OfficeErrorCodes.AccessDenied"/>, <see cref="Sprk.Bff.Api.Api.Filters.TodoSourceAccessFilter.DeniedReasonCode"/>),
    /// so "denied" and "not found" stay indistinguishable. A TRANSIENT refusal, one a retry can clear (<c>Unavailable</c>: a check
    /// or the owner decision faulted, including an I-1 stamp that could not be read; <c>Undecided</c>: whether the create may
    /// stand could not be decided; <c>Upstream</c> whose status is 429, 503 or 504), keeps the route's existing code and status,
    /// 403 <see cref="OfficeErrorCodes.CannotCreateEntity"/> (OFFICE_010), but says to try again (<see cref="TransientDetail"/>).
    /// Every other refusal (an I-1 stamp that cannot be derived, a privilege or column refusal, an upstream 400, 403 or 404, an
    /// unknown kind) is <see langword="null"/>: the route's existing generic failure, 403 OFFICE_010 (fail closed). Nothing was
    /// written in any case.
    /// </summary>
    /// <remarks>
    /// <para>An <c>Upstream</c> refusal's status is the one <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationProblemMap.StatusOf"/>
    /// gives it (the caller's Dataverse status, 408 as 504 and any other 5xx or a call that never left the BFF as 503), so this
    /// route and the HTTP adapters of the same service agree on which upstream failures are transient. The detail carries no
    /// exception text, record id or service reason.</para>
    /// <para>Unlike <see cref="MapQuickCreateRefusal"/>, an <c>Undecided</c> refusal that carries a provisioning or secure-create
    /// code is not passed through under that code: this route has one error code (OFFICE_010) and a fixed detail, so every
    /// <c>Undecided</c> refusal says to try again and, if it keeps failing, to contact an administrator. The code stays in the log.</para>
    /// </remarks>
    /// <param name="refusal">The service's refusal.</param>
    /// <param name="targetTable">What the To Do is filed against (the record, else a carrier), or <see langword="null"/>.</param>
    internal static SdapProblemException? MapTodoRefusal(
        Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal refusal, string? targetTable) => refusal.Kind switch
        {
            Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Unavailable
                or Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Undecided => TransientTodoRefusal(),
            Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Upstream
                when Sprk.Bff.Api.Services.RecordCreation.RecordCreationProblemMap.StatusOf(refusal)
                    is StatusCodes.Status429TooManyRequests
                    or StatusCodes.Status503ServiceUnavailable
                    or StatusCodes.Status504GatewayTimeout => TransientTodoRefusal(),
            Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.OwnerUnresolved => new SdapProblemException(
                OfficeErrorCodes.RecordOwnerUnresolved,
                OfficeErrorCodes.GetTitle(OfficeErrorCodes.RecordOwnerUnresolved),
                targetTable is not null
                    ? "The To Do could not be assigned an owner from the item it is filed to, so it was not created. "
                      + "Check that the item still exists and that you can open it."
                    : "The To Do could not be assigned an owner from your business unit, so it was not created. Ask an "
                      + "administrator to check your user record's business unit.",
                OfficeErrorCodes.GetStatusCode(OfficeErrorCodes.RecordOwnerUnresolved)),
            Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.NotFoundOrDenied => new SdapProblemException(
                OfficeErrorCodes.AccessDenied,
                "Forbidden",
                Sprk.Bff.Api.Api.Filters.TodoSourceAccessFilter.DeniedDetail,
                StatusCodes.Status403Forbidden,
                new Dictionary<string, object>
                {
                    [AssigneeReasonCodeExtension] = Sprk.Bff.Api.Api.Filters.TodoSourceAccessFilter.DeniedReasonCode,
                }),
            _ => null,
        };

    /// <summary>
    /// What the add-in pane shows for a To Do create that failed for a reason a retry can clear (<see cref="MapTodoRefusal"/>).
    /// Nothing was saved. No exception text, record id or service reason.
    /// </summary>
    internal const string TransientDetail =
        "The To Do could not be created right now, and nothing was saved. Try again in a moment. "
        + "If it keeps failing, contact your administrator.";

    /// <summary>403 OFFICE_010 (the route's existing code and status) with <see cref="TransientDetail"/>.</summary>
    private static SdapProblemException TransientTodoRefusal() => new(
        OfficeErrorCodes.CannotCreateEntity,
        OfficeErrorCodes.GetTitle(OfficeErrorCodes.CannotCreateEntity),
        TransientDetail,
        OfficeErrorCodes.GetStatusCode(OfficeErrorCodes.CannotCreateEntity));

    /// <inheritdoc />
    public IAsyncEnumerable<byte[]> StreamJobStatusAsync(
        Guid jobId,
        string? lastEventId,
        Func<JobStatusResponse, CancellationToken, Task<JobStatusResponse>> statusForCaller,
        CancellationToken cancellationToken = default)
        => _jobs.StreamAsync(jobId, lastEventId, statusForCaller, cancellationToken);
}
