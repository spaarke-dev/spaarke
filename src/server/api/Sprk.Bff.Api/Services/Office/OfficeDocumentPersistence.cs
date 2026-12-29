using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
// `EntityReference` is ambiguous inside this namespace — Sprk.Bff.Api.Models.Office declares its own
// (the SaveRequest target-entity DTO). Alias the Dataverse one so both stay readable at their use sites.
using XrmEntityReference = Microsoft.Xrm.Sdk.EntityReference;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Documents;

namespace Sprk.Bff.Api.Services.Office;

/// <summary>
/// Handles Dataverse CRUD operations for Office documents, processing jobs, and related records.
/// Extracted from OfficeService to enforce single responsibility.
/// </summary>
public class OfficeDocumentPersistence
{
    // ── The shared content-identity contract (FR-C3 / NFR-08) ────────────────────────────────────
    // The SAME two columns ContentDedupDetector indexes and the shipped Compose create-on-save stamps.
    // The logical names are declared LOCALLY (exactly as CrossPathLink declares its own lookup name) so
    // the Office save path carries no code dependency on Compose internals — one contract, one
    // mechanism, no parallel detector and no second hash column (root CLAUDE.md §11).
    internal const string DocumentLogicalName = "sprk_document";
    internal const string DocumentIdAttribute = "sprk_documentid";
    internal const string GraphItemIdAttribute = "sprk_graphitemid";
    internal const string CanonicalHashAttribute = "sprk_canonicalhash";
    internal const string CanonicalDocumentAttribute = "sprk_canonicaldocument";
    // Task 025: the two columns FindDocumentIdByLocationAsync matches on — already-established Dataverse
    // attribute names (CommunicationService.cs, CommunicationAttachmentTextService.cs), not new schema.
    internal const string GraphDriveIdAttribute = "sprk_graphdriveid";
    internal const string FileNameAttribute = "sprk_filename";

    // Task 055 (#1005): the collision refusal must NAME its target and know where that target is FILED.
    // `sprk_documentname` is the user-facing name and is NOT `sprk_filename` — task 020 split them
    // deliberately, so reporting the filename back would tell the user nothing they did not just type.
    internal const string DocumentNameAttribute = "sprk_documentname";

    // Task 162 (#4105): an attachment row holds its own drive item in sprk_graphitemid (the upload-removal reference check).
    private const string CommunicationAttachmentLogicalName = "sprk_communicationattachment";
    private const string CommunicationAttachmentIdAttribute = "sprk_communicationattachmentid";

    /// <summary>
    /// Task 162 fix round 1 (item 7): every <c>sprk_document</c> column that holds a drive item id, so a row naming the upload in
    /// ANY of them keeps it (the own-upload removal's reference re-check). Each is proven from code:
    /// <c>sprk_graphitemid</c> (the pointer); <c>sprk_graphitemidbound</c> (<c>DocumentPointerBinding.BoundItemIdColumn</c>, the
    /// field-secured copy of the pointer); <c>sprk_driveitemid</c> and <c>spk_fileviewerid</c> (the legacy copies of the item id
    /// <c>DocumentContainerRelocator.ReKeyedOwnColumns</c> re-keys); <c>sprk_parentgraphitemid</c> (a child attachment document's
    /// parent item, written by <c>UploadFinalizationWorker</c> through <c>CreateDocumentRequest.ParentGraphItemId</c>).
    /// </summary>
    internal static readonly string[] DocumentItemReferenceColumns =
    [
        GraphItemIdAttribute,
        DocumentPointerBinding.BoundItemIdColumn,
        "sprk_driveitemid",
        "spk_fileviewerid",
        "sprk_parentgraphitemid",
    ];

    /// <summary>
    /// Task 055: the FOUR direct association slots, in task 012's shipped precedence order. Closed set —
    /// `notes/026-slot-scope-decision.md` §1: the Office save path writes ONLY this family, never any of the
    /// twelve `sprk_related*` columns, so a collision target filed by this add-in is always found here.
    /// </summary>
    internal static readonly string[] DirectAssociationAttributes =
        { "sprk_matter", "sprk_project", "sprk_invoice", "sprk_workassignment" };

    /// <summary>
    /// Task 055: what a name collision resolved to — the owning document, its display name, and the records
    /// it is filed to. Replaces the bare <c>Guid?</c> this lookup used to return, because an id alone cannot
    /// answer either question the refusal now has to answer: WHICH document is this, and is it filed where
    /// the caller is filing?
    /// </summary>
    public sealed record CollisionTarget(
        Guid DocumentId,
        string? DocumentName,
        IReadOnlyCollection<Guid> DirectAssociationIds);

    /// <summary>
    /// Task 020 (FR-06): <c>sprk_documentname</c> is NVARCHAR(850). Bounded HERE — at the boundary where the
    /// user-facing name is about to become <see cref="CreateDocumentRequest.Name"/> — rather than an ad-hoc
    /// per-caller cap elsewhere. Contrast <c>CommunicationService.TruncateTo(name, 200)</c>, which truncates
    /// this SAME column to a narrower, wrong limit purely for its own (Email) callers; that pattern is
    /// deliberately NOT reused here. A name over 850 characters is bounded, never thrown as an unhandled
    /// Dataverse length error (the save still succeeds).
    /// </summary>
    internal const int DocumentNameMaxLength = 850;

    private readonly IDocumentDataverseService _documentService;
    private readonly ContentDedupDetector _dedupDetector;
    private readonly ILogger<OfficeDocumentPersistence> _logger;
    // FR-C2 (task 022): the seams for the office-upload half — record the SAVING USER on the canonical
    // sprk_communication (if the email was also captured inbound) — and, since task 130, the Message-ID lookup that
    // finds the communication an email-derived document is created linked to when the save's capture returned none.
    // Required in production (task 130): the public constructor below is the only one DI can choose, so a host without
    // either seam fails at startup instead of creating every email document Restricted. Null only through the internal
    // bare test constructor.
    private readonly ICommunicationDataverseService? _communicationService;
    private readonly IGenericEntityService? _genericEntityService;

    /// <summary>The production constructor (the only public one, so the only one DI selects).</summary>
    public OfficeDocumentPersistence(
        IDocumentDataverseService documentService,
        ContentDedupDetector dedupDetector,
        ILogger<OfficeDocumentPersistence> logger,
        ICommunicationDataverseService communicationService,
        IGenericEntityService genericEntityService)
        : this(documentService, dedupDetector, logger)
    {
        _communicationService = communicationService ?? throw new ArgumentNullException(nameof(communicationService));
        _genericEntityService = genericEntityService ?? throw new ArgumentNullException(nameof(genericEntityService));
    }

    /// <summary>
    /// The bare test constructor: no communication seams. Task 130: an email or attachment save made through it can
    /// look up no communication, so unless the save carries its captured one the document is created Restricted, and
    /// that is logged as an Error (a host wired this way is a defect).
    /// </summary>
    internal OfficeDocumentPersistence(
        IDocumentDataverseService documentService,
        ContentDedupDetector dedupDetector,
        ILogger<OfficeDocumentPersistence> logger)
    {
        _documentService = documentService;
        _dedupDetector = dedupDetector;
        _logger = logger;
    }

    /// <summary>
    /// Task 130 (#2126): the content types whose document is saved FROM an email — the <c>.eml</c> itself and an
    /// attachment saved on its own. Every document created for one of them (here, and the attachment children
    /// <c>UploadFinalizationWorker</c> creates) carries the email's communication link, or Restricted.
    /// </summary>
    internal static bool IsEmailDerived(SaveContentType contentType) =>
        contentType is SaveContentType.Email or SaveContentType.Attachment;

    /// <summary>
    /// Task 130 (#2126, UAC D7 T8): THE rule for a document created from an email, in one place for every create site
    /// (this class, and the worker's attachment children and fallback create). With the email's communication, the
    /// document is created linked to it and keeps its default (Standard) Access Permission — the link alone hides
    /// nothing; the communication's own rule decides. Without one (the email could not be identified), the document is
    /// created with its own Access Permission = Restricted. Returns <see langword="true"/> when it chose Restricted, so
    /// the caller logs it (<see cref="LogCreatedRestricted"/>) once the document id exists.
    /// </summary>
    /// <param name="create">The request this create sends.</param>
    /// <param name="relatedCommunicationId">The email's communication, when one was identified.</param>
    /// <param name="submissionNarrowing">
    /// ebilling-r1 task 095 (model §9.1 own-Restricted, uac-r2 v5.7 change 1 and round 122): the <c>.eml</c> that the from-email
    /// invoice submission creates. It is linked to its communication AND carries its own NON-provisional Restricted narrowing
    /// (<see cref="Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing"/>, so linking never releases it) and the
    /// invoice-submission marker, all in the same create. A communication is required: the submission path refuses before any
    /// write when none resolves (model §9.1 F1-c), so a missing one here is a defect and throws. Returns <see langword="false"/>
    /// (this Restricted is chosen, not the unidentified-email fallback the caller logs as an Error). This is the ONLY writer
    /// of the marker (SubmissionMarkerWriterGuardTests), and the one save-time owner of an own narrowing stays this method (I-19).
    /// </param>
    /// <param name="linkedAccess">
    /// Task 155b-2 (owner rule M6, uac-r2's conditions on the D3 fallback): the Office email save's decided Access Permission for
    /// its <c>.eml</c> under the communication (<c>EmailDocumentFilingMirror.CreateFiling.DecideAccessOnlyAsync</c>, or a filed
    /// plan's). Applies to a LINKED create only. <see langword="null"/>: as before, nothing is written. Decided with a value and its
    /// record: both are written in the create (decided with no value, or Standard without its record, writes none; task 155f: a
    /// value above Standard without its record — an environment without the record column — is never dropped, it is created as NOT
    /// decided is). NOT decided: the document is never refused; it is created Restricted with the provisional
    /// own narrowing (<see cref="Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowingUntilEmailIdentified"/>) and keeps its
    /// link, so the reconciler releases it to what its parents give once they can be read. Returns <see langword="false"/> for
    /// all of these (the document is linked; the caller logs the undecided case itself).
    /// </param>
    internal static bool ApplyEmailCommunicationOutcome(
        CreateDocumentRequest create, Guid? relatedCommunicationId, bool submissionNarrowing = false,
        Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.CreateFiling.AccessDecision? linkedAccess = null)
    {
        ArgumentNullException.ThrowIfNull(create);

        const int restricted = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted;
        if (submissionNarrowing)
        {
            if (relatedCommunicationId is not { } submissionCommunicationId || submissionCommunicationId == Guid.Empty)
            {
                throw new InvalidOperationException(
                    "A from-email submission .eml is created only linked to its communication (task 095, model 9.1 F1-c).");
            }

            create.RelatedCommunicationId = submissionCommunicationId;
            create.AccessPermission = restricted;
            create.AccessInheritanceRecord = Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing(restricted).Serialize();
            create.RestrictedBySubmission = true;
            return false;
        }

        var linked = relatedCommunicationId is { } communicationId && communicationId != Guid.Empty;
        if (linked)
        {
            create.RelatedCommunicationId = relatedCommunicationId;
            if (linkedAccess is { Permission: { } decidedPermission, Record: { } decidedRecord, IsDecided: true }
                && !string.IsNullOrWhiteSpace(decidedRecord))
            {
                // Task 155b-2 (M6): the Access Permission decided for the new document, with its record, in the create.
                create.AccessPermission = decidedPermission;
                create.AccessInheritanceRecord = decidedRecord;
                return false;
            }

            // Task 155f (C1, uac-r2): a decided value above Standard with no record cannot be written (the stager refuses a value
            // without its record, task 189), and dropping it would create the document WIDER than decided. It takes the provisional
            // Restricted below instead. A decided Standard with no record writes none: the row's default is that value.
            var unrecordedNarrowing = linkedAccess is { IsDecided: true, Permission: { } unrecorded }
                && Sprk.Bff.Api.Services.Access.SecureRootInheritance.RankOf(unrecorded) != 0;

            if (linkedAccess is not { IsDecided: false } && !unrecordedNarrowing)
            {
                create.AccessPermission = null;
                create.AccessInheritanceRecord = null;
                return false;
            }

            // Task 155b-2 (the D3 fallback): not decided is never a refusal. The linked document takes the same provisional
            // Restricted as an unidentified email's below, and keeps its link, so the reconciler releases it to what its
            // parents give once they can be read.
        }
        else
        {
            create.RelatedCommunicationId = null;
        }

        // UAC-r2 task 189 (D7 T7a): the Restricted is recorded as the document's OWN narrowing in the same create, so the
        // reconciler keeps it when the document's parents are wider. Owner round 122: it is marked provisional, so once the
        // document is linked to a communication the reconciler releases it and the document follows that communication.
        create.AccessPermission = restricted;
        create.AccessInheritanceRecord =
            Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowingUntilEmailIdentified(restricted).Serialize();
        return !linked;
    }

    /// <summary>
    /// Task 130: the Error a Restricted email-derived create logs. Ids only — the document, the job, and whether the save
    /// carried a Message-ID at all; never the subject, the sender or the body. The save still succeeds.
    /// </summary>
    /// <param name="hadMessageId">Null when the caller cannot know (the worker's fallback for an Attachment payload, which
    /// carries no Message-ID); logged as "unknown" rather than a false "False".</param>
    internal static void LogCreatedRestricted(ILogger logger, Guid documentId, Guid? jobId, bool? hadMessageId)
        => logger.LogError(
            "Email-derived sprk_document {DocumentId} (job {JobId}) was created with Access Permission Restricted: no "
            + "sprk_communication could be identified for its email after the capture and the Message-ID lookup "
            + "(Message-ID present: {HadMessageId}). The save succeeded (task 130, #2126).",
            documentId, jobId, hadMessageId?.ToString() ?? "unknown");

    /// <summary>
    /// Creates a Document record in Dataverse with SPE pointers. Returns the document id AND whether the content
    /// was a byte-identical DUPLICATE (FR-C3): when <c>WasContentDuplicate</c> is true the returned
    /// <c>DocumentId</c> is the existing CANONICAL (no second document was created) — the caller MUST skip
    /// finalization (no redundant artifacts / AI), and deletes the upload only when
    /// <see cref="IsUploadUnreferencedAsync"/> proves no document points at it (task 046).
    /// Task 130: <c>RelatedCommunicationId</c> is the communication an email-derived document was created linked to —
    /// null for a Document save, and for an email-derived one that was created Restricted.
    /// </summary>
    public Task<(Guid DocumentId, bool WasContentDuplicate, Guid? RelatedCommunicationId)> CreateDocumentWithSpePointersAsync(
        SaveRequest request,
        string driveId,
        string itemId,
        string? webUrl,
        string fileName,
        long fileSize,
        string userId,
        CancellationToken cancellationToken,
        Guid? preAssignedDocumentId = null,
        Guid? owningTeamId = null,
        Guid? createdByPersonId = null,
        Guid? emailCommunicationId = null,
        Guid? jobId = null,
        string? emailMessageIdFallback = null)
        => CreateDocumentWithSpePointersAsync(
            request, driveId, itemId, webUrl, fileName, fileName, fileSize, userId, cancellationToken,
            preAssignedDocumentId, owningTeamId, createdByPersonId, emailCommunicationId, jobId, emailMessageIdFallback);

    /// <summary>
    /// Task 046 (b): the same create, with the name the document is SHOWN under (<paramref name="documentName"/>,
    /// written to <c>sprk_documentname</c>) kept separate from the name its file is STORED under
    /// (<paramref name="fileName"/>: the SPE item and <c>sprk_filename</c>). The two differ only for a system-named
    /// Office email, whose stored name carries a unique suffix. Every other save passes the same value twice, which
    /// is exactly what the overload above does.
    /// </summary>
    /// <param name="emailCommunicationId">Task 130: the communication the save's own capture produced for the email (an
    /// Email save's, or the parent email's for a single Attachment save). Authoritative when present; the Message-ID
    /// lookup runs only when it is absent.</param>
    /// <param name="jobId">Task 130: the save's job, for the Error a Restricted create logs.</param>
    /// <param name="emailMessageIdFallback">Task 130: the RFC Message-ID of an Attachment save's PARENT email, as read from
    /// the parent itself (Graph <c>internetMessageId</c>). The Message-ID lookup key for an Attachment save is this value
    /// when present, else <see cref="AttachmentMetadata.ParentEmailId"/> only when that has the RFC shape; an Exchange
    /// item id is never used as a lookup key. Ignored for an Email save, which names its own.</param>
    /// <param name="emailCommunicationResolved">UAC task 194b R4-2: the caller already resolved the email's communication
    /// (<see cref="ResolveEmailCommunicationAsync"/>) and asked the owner question over it, so
    /// <paramref name="emailCommunicationId"/> is final: a null is "none", and no second lookup may link the document to a
    /// communication the owner question did not include.</param>
    /// <param name="emailFilingAtCreate">Task 155b-2: the Office email save's filing and Access Permission for its <c>.eml</c>
    /// under the communication, decided by the caller before any write (<see cref="EmailFilingAtCreate"/>). Task 155g: also an
    /// attachment saved on its own, for its document under its parent email's communication. Email and Attachment saves only,
    /// never with the submission narrowing, and only with the communication. Internal (this overload was public) because the
    /// decision's type is the create helper's.</param>
    internal async Task<(Guid DocumentId, bool WasContentDuplicate, Guid? RelatedCommunicationId)> CreateDocumentWithSpePointersAsync(
        SaveRequest request,
        string driveId,
        string itemId,
        string? webUrl,
        string fileName,
        string documentName,
        long fileSize,
        string userId,
        CancellationToken cancellationToken,
        Guid? preAssignedDocumentId = null,
        Guid? owningTeamId = null,
        Guid? createdByPersonId = null,
        Guid? emailCommunicationId = null,
        Guid? jobId = null,
        string? emailMessageIdFallback = null,
        bool emailCommunicationResolved = false,
        EditableContentIdentity? editableContentIdentity = null,
        bool submissionNarrowing = false,
        EmailFilingAtCreate? emailFilingAtCreate = null,
        Sprk.Bff.Api.Infrastructure.Dataverse.OwningSecureRecord? secureContainerRecord = null)
    {
        // Task 095: only an Email save carries the submission narrowing (the from-email route's .eml).
        if (submissionNarrowing && request.ContentType != SaveContentType.Email)
            throw new InvalidOperationException("The submission narrowing applies only to an Email save's .eml (task 095).");

        // Task 155b-2: the filing decided for an email save's .eml under its communication; never with the submission's own rule.
        // Task 155g: also for an attachment saved on its own, under its parent email's communication (it follows C as the .eml does).
        if (emailFilingAtCreate is not null
            && (request.ContentType is not (SaveContentType.Email or SaveContentType.Attachment) || submissionNarrowing
                || emailCommunicationId is not { } decidedFor || decidedFor == Guid.Empty))
        {
            throw new InvalidOperationException(
                "An email filing at create applies only to an Email save's .eml, or an Attachment save's document, under its "
                + "communication (tasks 155b-2, 155g).");
        }

        // Task 080 (write-path invariant I-6): an Office document create is ALWAYS team-owned. The writers resolve the
        // team (or refuse) before calling; a null here is a writer that skipped that step, and creating the row anyway
        // would silently make it app-owned in the ROOT business unit — invisible to its own author. Checked before the
        // canonical merge below, which writes, so a missing owner writes nothing at all.
        if (owningTeamId is not { } requiredOwningTeamId || requiredOwningTeamId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "An Office document create must carry its owner team (task 080). Resolve it with "
                + "IRecordOwnershipResolver and refuse the save when none resolves; never create the row app-owned.");
        }

        _logger.LogDebug(
            "Creating Document record with SPE pointers: DriveId={DriveId}, ItemId={ItemId}",
            driveId, itemId);

        // ── FR-C2 (task 022) + FR-C4 (task 025) + task 130: resolve the email's communication ONCE ────
        // For a document saved from an email (the .eml, or a single attachment), the communication is the one the
        // save's own capture produced (emailCommunicationId), else the canonical found by the email's Message-ID. It is
        // used for BOTH: (a) FR-C2 — record THIS user as a saver on it (Email saves, as before); and (b) task 130 — the
        // document below is CREATED linked to it (sprk_relatedcommunication in the create itself, no second write).
        // Null when this is not an email-derived save, or no communication can be identified — the document is then
        // created Restricted (ApplyEmailCommunicationOutcome).
        var messageIdLookupKey = EmailMessageIdOf(request, emailMessageIdFallback);
        var canonicalCommunicationId =
            await MergeUploaderAndResolveCanonicalAsync(
                request, userId, emailCommunicationId, messageIdLookupKey, emailCommunicationResolved, cancellationToken);

        // ── FR-C3 content de-dup (gate-after-write, Tier-1 exact quickXorHash) ──────────────
        // The blob is already in SPE (upload happened upstream). Read its content identity and reconcile
        // against the sprk_canonicalhash index. There are TWO dedup modes, and which one runs is keyed on
        // the HOST-NEUTRAL SaveContentType — never on which Office host called (F-h / NFR-08, task 028).
        // Word and Outlook both arrive at this same line; what matters is what the content IS:
        //
        //   IMMUTABLE (Email, Attachment) → SUPPRESS. An archival capture never diverges, so a
        //     byte-identical hit correctly resolves to the pre-existing canonical and creates NO second
        //     document; the detector has already NOTIFIED the uploader and the caller cleans up the
        //     transient blob. UNCHANGED — email-communication-intelligence-r2 Pillar C relies on it.
        //
        //   EDITABLE (Document) → LINK / GRADUATE. A Word document is a living draft: two genuinely
        //     DIFFERENT drafts that happen to be byte-identical right now are still two documents.
        //     Suppressing the second discarded a distinct draft's record with no error surfaced — silent
        //     data loss (spike-4 §3 D2; forbidden by DEDUP-AND-SAVE-BACK-IDENTITY.md §3 and NFR-08). So
        //     the editable path ALWAYS creates its own sprk_document and stamps sprk_canonicalhash; when
        //     the bytes match an existing canonical it records that fact as a LINK (sprk_canonicaldocument)
        //     plus a user notification, and severs the link on first divergence. This MIRRORS the shipped
        //     Compose implementation (ComposeCreateOnSavePromoter create branch +
        //     ComposeRecordResolution.GraduateLinkedCopyIfDivergedAsync) — same detector, same two
        //     columns, same semantics. It is not a second mechanism.
        //
        // Non-fatal on both modes (NFR-04): an unavailable hash or a failed lookup degrades to a normal
        // create, and the hash (when known) is stamped so future uploads dedup against THIS document.
        string? canonicalHash;
        Guid? linkedCanonicalId = null;

        if (IsEditableContent(request.ContentType))
        {
            // UAC task 194b V-fix 3 (option a): the caller resolved the identity after the upload and asked its owner question
            // with the canonical in it (OfficeDocumentPersistence.DocumentOwnershipOf), so the create links exactly that one.
            // Without it (a caller that asked no such question), the identity is resolved here, as before.
            var identity = editableContentIdentity
                           ?? await ResolveEditableContentIdentityAsync(driveId, itemId, cancellationToken);
            canonicalHash = identity.CanonicalHash;
            linkedCanonicalId = identity.CanonicalDocumentId;
        }
        else
        {
            // The notification names the document by its readable name (task 046 (b)), exactly as before the suffix.
            var dedup = await _dedupDetector.ReconcileAsync(driveId, itemId, userId, documentName, cancellationToken);
            if (dedup.IsDuplicate && dedup.CanonicalDocumentId is { } canonicalId)
            {
                _logger.LogInformation(
                    "Skipping duplicate document create (Extension={Extension}, DriveId={DriveId}, ItemId={ItemId}); content matches canonical sprk_document {CanonicalId}. Caller skips finalization and deletes the upload only if no document points at it (task 046).",
                    UploadSessionManager.ExtensionOf(fileName), driveId, itemId, canonicalId);
                // Task 130: nothing is created here and nothing is written to the existing canonical — its own link (or
                // its absence) stands.
                return (canonicalId, true, canonicalCommunicationId);
            }

            canonicalHash = dedup.CanonicalHash;
        }

        // Task 020 (FR-06): bound to the sprk_documentname column width. `documentName` here is always
        // non-empty by the time it reaches this method (Email/Document set it explicitly; Attachment falls
        // back to `fileName` in OfficeService) — this only ever shortens an over-length value.
        var boundedDocumentName = documentName.Length <= DocumentNameMaxLength
            ? documentName
            : documentName[..DocumentNameMaxLength];

        // Create base document record
        var createRequest = new CreateDocumentRequest
        {
            Name = boundedDocumentName, // task 046 (b) / 020: the readable name; only the stored file (sprk_filename) carries a suffix
            ContainerId = driveId,
            // FR-02 (spaarkeai-word-add-in-r1 task 014): when the caller stamped an id into the bytes it
            // uploaded, the row MUST take that id as its key — otherwise the stored file names a record that
            // does not exist. Null for every other caller, and Dataverse mints the key exactly as before.
            Id = preAssignedDocumentId,
            // Task 080 (owner decision 2026-09-22): the row is owned by the acting user's business-unit
            // DEFAULT OWNER TEAM, resolved upstream by IRecordOwnershipResolver and passed in. Until this,
            // nothing set an owner and Dataverse defaulted it to the calling application user in the ROOT
            // business unit — which is why all 512 pre-existing sprk_document rows are unreachable by any
            // child-BU user at Deep depth. owningbusinessunit derives from the team; it is never set here.
            OwningTeamId = owningTeamId,
            // Task 146 c1-r1 (owner round 13 item 9): the person who made the save — this create is app-only.
            CreatedByPersonId = createdByPersonId,
            Description = request.ContentType switch
            {
                SaveContentType.Email => request.Email?.Subject,
                SaveContentType.Attachment => $"Attachment: {request.Attachment?.FileName}",
                // Task 020 (FR-06): Document no longer duplicates the name into Description — that was the
                // other half of the inverted mapping this task closes (sprk_documentname now correctly holds
                // it, per Name above). Matches the 2026-09-12 owner decision that Office saves send no
                // free-text description for documents (FR-07 "Description" -> "Profile").
                SaveContentType.Document => null,
                _ => null
            },
            // Task 030b: the SPE pointer is part of the CREATE. The upload above ran first, so it is final here.
            FilePointer = new DocumentFilePointer(driveId, itemId, webUrl),
            // Task 155g (uac-r2): the email classification is part of the CREATE, so the document follows its communication from
            // its first write: an Email save's .eml is its archive; an attachment saved on its own is an Email Attachment (for
            // every such save: the classifier also requires the communication link, so an unlinked one stays as it is). Written
            // in a follow-up update, a failed update left it hand-linked, and it stayed on a looser record when C was re-filed.
            IsEmailArchive = request.ContentType == SaveContentType.Email && request.Email != null ? true : null,
            SourceType = request.ContentType == SaveContentType.Attachment
                ? Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeEmailAttachment
                : null,
        };

        // Task 030b (field-mapping-server-write-path-r1, FR-18, word gaps G1/G2): the association is part of the CREATE, so
        // the document is filed — its root (I-1) and the record its owner was decided over (I-6) — from its first write, and
        // no longer depends on the follow-up update below. Shared map — see Spaarke.Dataverse.DocumentAssociationMap for why
        // four copies of this switch became one.
        // Task 155b-2: an .eml filed like its Resolved communication carries the communication's filing instead (below), never
        // the pick: a governing event or contact puts nothing direct, so the pick's direct lookup would otherwise stay. Task 155g:
        // so does an attachment saved on its own under the same communication.
        var filedLikeCommunication = emailFilingAtCreate?.Targets.Values.Any(target => target is not null) == true;
        if (request.TargetEntity != null && !filedLikeCommunication
            && !DocumentAssociationMap.TryApply(createRequest, request.TargetEntity.EntityType, request.TargetEntity.EntityId))
        {
            _logger.LogWarning(
                "Target entity type {EntityType} has no sprk_document lookup — document will be " +
                "created UNASSOCIATED. Known gap: account (no column exists).",
                request.TargetEntity.EntityType);
        }

        // Task 130 (#2126): an email-derived document is created linked to its email's communication, or — when none
        // could be identified — Restricted. In the create itself, so no document exists, even briefly, with neither.
        // A Document save is untouched: no link, its Access Permission left at the default.
        // Task 095: the from-email submission's .eml instead carries its own non-provisional Restricted and the marker.
        // Task 155b-2: with the Access Permission the caller decided for it (M6), or the provisional Restricted when it could not.
        var createdRestricted = IsEmailDerived(request.ContentType)
            && ApplyEmailCommunicationOutcome(createRequest, canonicalCommunicationId, submissionNarrowing, emailFilingAtCreate?.Access);

        // Task 155b-2: the Resolved communication's filing, after the outcome (which never touches the filing columns). The caller
        // ran the same apply on a scratch request before any write, so a refusal here is a defect, and nothing is created.
        if (filedLikeCommunication && !EmailDocumentFilingMap.TryApply(createRequest, emailFilingAtCreate!.Targets))
        {
            throw new InvalidOperationException(
                "The communication's filing could not be applied to the email document's create (tasks 155b-2, 155g); it was checked "
                + "before any write.");
        }

        // Task 162 gate F1 (option A): a copy stored in its canonical's secure container is ALSO linked to the secure record S that
        // claims that container (sprk_related{type} = S), in this same create, never a follow-up write: the document-pointer
        // check then finds the copy hanging off S (DocumentLinkFields). The caller decided S server-side, only for that placement,
        // and checked the column before any write, so a refusal here is a defect and nothing is created.
        if (secureContainerRecord is not null)
        {
            if (request.ContentType != SaveContentType.Document || linkedCanonicalId is null || filedLikeCommunication
                || SecureContainerRecordLinkOf(secureContainerRecord.EntityLogicalName) is not { } secureLink
                || !EmailDocumentFilingMap.TryApply(
                    createRequest,
                    new Dictionary<string, XrmEntityReference?>(StringComparer.Ordinal)
                    {
                        [secureLink.LogicalName] = new XrmEntityReference(secureLink.TargetEntityLogicalName, secureContainerRecord.RecordId),
                    }))
            {
                throw new InvalidOperationException(
                    "The secure container's record could not be linked in the copy's create (task 162 gate F1); it was checked before "
                    + "any write.");
            }
        }

        var documentIdString = await _documentService.CreateDocumentAsync(createRequest, cancellationToken);
        var documentId = Guid.Parse(documentIdString);

        if (createdRestricted)
        {
            LogCreatedRestricted(_logger, documentId, jobId, HasUsableMessageId(messageIdLookupKey));
        }
        else if (emailFilingAtCreate is { Access.IsDecided: false })
        {
            // Task 155b-2 (the D3 fallback): ids and the reason only. Task 155g: an .eml or an attachment saved on its own.
            _logger.LogWarning(
                "Email document sprk_document {DocumentId} (job {JobId}) of communication {CommunicationId} was created Restricted "
                + "(provisional, linked): its Access Permission could not be decided ({ReasonCode}). The reconciler releases it "
                + "once its parents can be read.",
                documentId, jobId, canonicalCommunicationId, emailFilingAtCreate.Access.ReasonCode);
        }

        // Update with the file metadata. Never the association or the SPE pointer (task 030b: both are in the create above).
        var updateRequest = new UpdateDocumentRequest
        {
            FileName = fileName,
            FileSize = fileSize,
            MimeType = OfficeJobQueue.GetMimeType(request),
            HasFile = true,
            CanonicalHash = canonicalHash,  // FR-C3: stamp the content identity (null when unavailable)
            // GitHub #3677: this follow-up write completes the save of the person who made it (the same person the create
            // records in sprk_createdbyperson), so "Modified by" is not empty on a document that was only ever saved. null for a
            // writer that acts for nobody.
            ModifiedByPersonId = createdByPersonId
        };

        // Set email-specific fields
        if (request.ContentType == SaveContentType.Email && request.Email != null)
        {
            updateRequest.EmailSubject = request.Email.Subject;
            updateRequest.EmailFrom = request.Email.SenderEmail;
            updateRequest.EmailTo = request.Email.Recipients != null
                ? JsonSerializer.Serialize(request.Email.Recipients)
                : null;
            updateRequest.EmailDate = request.Email.SentDate?.DateTime;
            updateRequest.EmailBody = request.Email.Body?[..Math.Min(request.Email.Body?.Length ?? 0, 2000)];
            // Task 121: the RFC Message-ID (an older pane's item id is still stored as before — see the resolver).
            updateRequest.EmailMessageId = OfficeEmailEnricher.ResolveStoredMessageId(request.Email);
            updateRequest.EmailConversationIndex = request.Email.ConversationId;
            // Task 155g: IsEmailArchive is written in the create above (one writer), no longer here.
        }

        await _documentService.UpdateDocumentAsync(documentIdString, updateRequest, cancellationToken);

        // FR-C4 (task 025)'s post-create link write (CrossPathLink, best-effort) was REMOVED by task 130: the link is now
        // part of the create above, so it can no longer fail separately and leave the document unlinked. The reverse
        // order (upload-then-capture) is still linked from IncomingCommunicationProcessor when the communication is
        // later created.

        // ── NFR-08 (task 028): record the byte-identical EDITABLE copy as a hash-linked copy ──
        // No-op unless this was an editable save whose bytes matched an existing canonical. The document
        // itself already exists at this point — the link is metadata about how it came to be, never a
        // precondition for it (contrast the immutable branch above, which returns before the create).
        await LinkEditableCopyToCanonicalAsync(documentId, linkedCanonicalId, userId, fileName, cancellationToken);

        _logger.LogInformation(
            "Document record created: DocumentId={DocumentId}, DriveId={DriveId}, ItemId={ItemId}",
            documentId, driveId, itemId);

        return (documentId, false, createdRestricted ? null : canonicalCommunicationId);
    }

    /// <summary>
    /// Task 046: may the SPE drive item an IMMUTABLE save just uploaded be deleted as a transient duplicate blob?
    /// <c>true</c> ONLY when a successful lookup shows that NO <c>sprk_document</c> points at the item.
    /// </summary>
    /// <remarks>
    /// <para><b>Why this exists.</b> On a byte-identical hit the suppress branch deletes the item this request
    /// uploaded, on the premise that it is a transient blob and never a document's own file. Before task 025 the
    /// Office create upload was PATH-keyed under <c>ConflictBehavior.Replace</c>, so an upload whose name already
    /// existed in the container landed on THAT existing item, and the premise failed. The item was then the
    /// canonical's own file (the detector's canonical lookup does not exclude the probed item's own row), a
    /// hash-linked copy's, or any other document's. Deleting it destroyed that document's file while the save
    /// reported success (025 note, M9 / R3). Task 025 changed the create upload's default to
    /// <c>ConflictBehavior.Fail</c> — a NAME collision now refuses before any item is written, so a successful
    /// create's item can no longer be an existing document's own file BY that route. This check is kept as a
    /// defense-in-depth guard (cheap, and other writers of this same detector may not share the same invariant)
    /// rather than removed.</para>
    /// <para><b>The check.</b> Any <c>sprk_document</c>, in ANY state, whose <c>sprk_graphitemid</c> equals the
    /// uploaded item id. That includes the canonical row's own pointer, which is the comparison the defect needs, and
    /// is widened to every row because the detector excludes hash-linked copies: the item the upload landed on can
    /// belong to a row that a canonical-only comparison never sees. An inactive row still points at its file, so
    /// state is not filtered.</para>
    /// <para><b>Fail-safe.</b> A failed lookup, or an absent generic seam (the bare test constructor), answers
    /// <c>false</c>: a leaked transient blob is recoverable; a deleted document file is not.</para>
    /// <para><b>Caller-side by design.</b> <see cref="ContentDedupDetector"/> is shared with email-r2 and Compose and is
    /// not changed. Its answer, "the canonical for this content", is correct; only this caller's delete assumed that
    /// the uploaded item could not be a document's own file.</para>
    /// </remarks>
    /// <param name="itemId">The SPE drive-item id the upload returned.</param>
    /// <param name="canonicalDocumentId">The canonical the dedup resolved to; used only to say, in the log, whether
    /// the item turned out to be the canonical's own file or another document's.</param>
    public async Task<bool> IsUploadUnreferencedAsync(
        string itemId,
        Guid canonicalDocumentId,
        CancellationToken cancellationToken)
    {
        if (_genericEntityService is null || string.IsNullOrWhiteSpace(itemId))
        {
            _logger.LogWarning(
                "Duplicate cleanup skipped for drive item {ItemId}: no document-reference lookup is available, so it " +
                "cannot be proven unreferenced (fail-safe; the item is kept).",
                itemId);
            return false;
        }

        EntityCollection referencing;
        try
        {
            var query = new QueryExpression(DocumentLogicalName)
            {
                ColumnSet = new ColumnSet(DocumentIdAttribute),
                TopCount = 1,
            };
            query.Criteria.AddCondition(GraphItemIdAttribute, ConditionOperator.Equal, itemId);
            referencing = await _genericEntityService.RetrieveMultipleAsync(query, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Duplicate cleanup skipped for drive item {ItemId}: the document-reference lookup failed, so it cannot " +
                "be proven unreferenced (fail-safe; the item is kept and may be a leaked transient blob).",
                itemId);
            return false;
        }

        if (referencing.Entities.Count == 0)
            return true;

        var referencingId = referencing.Entities[0].Id;
        _logger.LogWarning(
            "Duplicate cleanup skipped: uploaded drive item {ItemId} is the file of sprk_document {DocumentId} ({Owner}). " +
            "A same-name upload under ConflictBehavior.Replace landed on an existing item, so it is not a transient blob.",
            itemId, referencingId, referencingId == canonicalDocumentId ? "the canonical" : "another document");
        return false;
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 162 (#4105): may THIS request's own upload be deleted for good? <c>true</c> ONLY when
    /// successful reads show that no row references the drive item: no <c>sprk_document</c> names it in any
    /// <see cref="DocumentItemReferenceColumns"/> column (fix round 1, item 7: one read, the columns ORed, any state), and no
    /// <c>sprk_communicationattachment</c> (whose <c>sprk_graphitemid</c> holds an attachment's own item). A version row
    /// (<c>sprk_fileversion</c>) carries no drive-item column; it reaches a file only through its <c>sprk_document</c>, which the
    /// first read covers. Fail-safe: a failed read answers <c>false</c>, and nothing is deleted. Ids only in the log.
    /// (The dedup cleanup keeps <see cref="IsUploadUnreferencedAsync"/>, the pointer column only, unchanged.)
    /// </summary>
    public async Task<bool> IsUploadUnreferencedByAnyRowAsync(
        string itemId,
        Guid canonicalDocumentId,
        CancellationToken cancellationToken)
    {
        if (_genericEntityService is null || string.IsNullOrWhiteSpace(itemId))
        {
            _logger.LogWarning(
                "Upload removal skipped for drive item {ItemId}: no reference lookup is available, so it cannot be proven " +
                "unreferenced (fail-safe; the item is kept).",
                itemId);
            return false;
        }

        EntityCollection referencingDocuments;
        try
        {
            var query = new QueryExpression(DocumentLogicalName)
            {
                ColumnSet = new ColumnSet(DocumentIdAttribute),
                TopCount = 1,
                Criteria = new FilterExpression(LogicalOperator.Or),
            };
            foreach (var column in DocumentItemReferenceColumns)
            {
                query.Criteria.AddCondition(column, ConditionOperator.Equal, itemId);
            }

            referencingDocuments = await _genericEntityService.RetrieveMultipleAsync(query, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Upload removal skipped for drive item {ItemId}: the document-reference lookup failed, so it cannot be proven " +
                "unreferenced (fail-safe; the item is kept).",
                itemId);
            return false;
        }

        if (referencingDocuments.Entities.Count > 0)
        {
            var referencingId = referencingDocuments.Entities[0].Id;
            _logger.LogWarning(
                "Upload removal skipped: drive item {ItemId} is referenced by sprk_document {DocumentId} ({Owner}); the item is kept.",
                itemId, referencingId, referencingId == canonicalDocumentId ? "the canonical" : "another document");
            return false;
        }

        EntityCollection referencing;
        try
        {
            var query = new QueryExpression(CommunicationAttachmentLogicalName)
            {
                ColumnSet = new ColumnSet(CommunicationAttachmentIdAttribute),
                TopCount = 1,
            };
            query.Criteria.AddCondition(GraphItemIdAttribute, ConditionOperator.Equal, itemId);
            referencing = await _genericEntityService!.RetrieveMultipleAsync(query, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Upload removal skipped for drive item {ItemId}: the attachment-reference lookup failed, so it cannot be proven " +
                "unreferenced (fail-safe; the item is kept).",
                itemId);
            return false;
        }

        if (referencing.Entities.Count == 0)
        {
            return true;
        }

        _logger.LogWarning(
            "Upload removal skipped: drive item {ItemId} is referenced by sprk_communicationattachment {AttachmentId}; the item is kept.",
            itemId, referencing.Entities[0].Id);
        return false;
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 143 (owner A1): the display name (<c>sprk_documentname</c>) of the existing document an
    /// immutable save's content de-dup resolved to, so the save's answer can say "Already in Spaarke as {name}". Read-only,
    /// app-only, best-effort: <c>null</c> when the name is unset, the read fails, or no generic seam is available.
    /// </summary>
    /// <remarks>
    /// Authorization is NOT decided here: the endpoint withholds the name and id unless the caller may see the document
    /// (<c>OfficeEndpoints.WithholdContentDuplicateIdentityIfUnauthorizedAsync</c>, ADR-008), exactly as the name-collision
    /// refusal's name (<see cref="FindCollisionTargetByLocationAsync"/>) is read here and gated there.
    /// </remarks>
    public async Task<string?> FindDocumentNameAsync(Guid documentId, CancellationToken cancellationToken)
    {
        if (_genericEntityService is null)
        {
            return null;
        }

        try
        {
            var row = await _genericEntityService.RetrieveAsync(
                DocumentLogicalName, documentId, new[] { DocumentNameAttribute }, cancellationToken);
            var name = row?.Attributes.TryGetValue(DocumentNameAttribute, out var value) == true ? value as string : null;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Content-duplicate name read failed (non-fatal) for sprk_document {DocumentId}; the save's answer will not name it.",
                documentId);
            return null;
        }
    }

    /// <summary>
    /// Task 025 (spaarkeai-word-add-in-r1): does an <c>sprk_document</c> already hold <paramref name="fileName"/>
    /// in <paramref name="driveId"/>? Called ONLY after a name-collision refusal (<c>OfficeStorageUploader</c>'s
    /// <c>ConflictBehavior.Fail</c> 409) to resolve WHICH existing row the collision belongs to, so the pane can
    /// offer "Save as new version" as a direct retry through the ALREADY-SHIPPED FR-11 version-save path
    /// (<c>Document.ExistingDocumentId</c> + <c>IsNewVersion</c>) — never a second write mechanism. This is a
    /// resolution step for an ALREADY-detected collision (Graph's own 409), not a second collision detector: it
    /// answers "whose name is this", never "does this name collide".
    /// </summary>
    /// <remarks>
    /// <para>Read-only, best-effort — mirrors <see cref="IsUploadUnreferencedAsync"/>'s established
    /// query-then-fail-safe pattern over the same generic entity seam. Matches on the SAME two columns
    /// <c>CreateDocumentWithSpePointersAsync</c> writes (<c>sprk_graphdriveid</c>, <c>sprk_filename</c>), so a
    /// hit names the row that create would otherwise have collided with.</para>
    /// <para><b>Fail-open, deliberately.</b> A failed lookup, or an absent generic seam, answers <c>null</c> — the
    /// pane still offers "Keep both" (which needs no document id); only "Save as new version" becomes
    /// unavailable. A wrong guess would be worse than no guess: this method never fabricates an id.</para>
    /// </remarks>
    public async Task<CollisionTarget?> FindCollisionTargetByLocationAsync(
        string driveId,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (_genericEntityService is null || string.IsNullOrWhiteSpace(driveId) || string.IsNullOrWhiteSpace(fileName))
        {
            _logger.LogInformation(
                "Collision-target lookup skipped for a file (extension {Extension}) in drive {DriveId}: no document-reference lookup " +
                "is available. \"Save as new version\" will not be offered for this collision.",
                UploadSessionManager.ExtensionOf(fileName), driveId);
            return null;
        }

        try
        {
            var query = new QueryExpression(DocumentLogicalName)
            {
                // Task 055 (#1005): widened from the id alone. The refusal has to answer two questions an id
                // cannot — WHICH document is this (its display name), and is it filed where the caller is
                // filing (its direct associations). Widening THIS projection is deliberately preferred over a
                // second lookup on the refusal path: one round trip, one place (root CLAUDE.md §11), and no
                // added latency on what is an interactive save.
                ColumnSet = new ColumnSet(
                    new[] { DocumentIdAttribute, DocumentNameAttribute }
                        .Concat(DirectAssociationAttributes)
                        .ToArray()),
                TopCount = 1,
            };
            query.Criteria.AddCondition(GraphDriveIdAttribute, ConditionOperator.Equal, driveId);
            query.Criteria.AddCondition(FileNameAttribute, ConditionOperator.Equal, fileName);
            var matches = await _genericEntityService.RetrieveMultipleAsync(query, cancellationToken);
            if (matches.Entities.Count == 0)
            {
                return null;
            }

            var row = matches.Entities[0];

            // Dataverse OMITS an unset attribute rather than returning it null, so every read here is
            // presence-checked. `XrmEntityReference` (not the bare name) because this file aliases it at the
            // top — `EntityReference` unqualified is Spaarke.Dataverse's, a different type entirely.
            var associations = new List<Guid>(DirectAssociationAttributes.Length);
            foreach (var slot in DirectAssociationAttributes)
            {
                if (row.Attributes.TryGetValue(slot, out var value) && value is XrmEntityReference reference)
                {
                    associations.Add(reference.Id);
                }
            }

            var documentName = row.Attributes.TryGetValue(DocumentNameAttribute, out var name) ? name as string : null;

            return new CollisionTarget(row.Id, documentName, associations);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Collision-target lookup failed (non-fatal) for a file (extension {Extension}) in drive {DriveId}; \"Save as new " +
                "version\" will not be offered for this collision.",
                UploadSessionManager.ExtensionOf(fileName), driveId);
            return null;
        }
    }

    /// <summary>
    /// The existing <c>sprk_document</c> an FR-11 version save targets (task 023), with the SPE pointers the
    /// version is written to.
    /// </summary>
    public sealed record VersionTarget(Guid DocumentId, string? DriveId, string? ItemId, string? FileName)
    {
        /// <summary>Both SPE pointers are present — without them there is no item to version.</summary>
        public bool HasSpePointers => !string.IsNullOrWhiteSpace(DriveId) && !string.IsNullOrWhiteSpace(ItemId);
    }

    /// <summary>
    /// FR-11 version save (task 023): resolves the EXISTING <c>sprk_document</c> named by
    /// <c>SaveRequest.Document.ExistingDocumentId</c>. Returns <c>null</c> when no such row exists.
    /// </summary>
    /// <remarks>
    /// Read-only. Authorization is NOT decided here — the route's endpoint filter already required
    /// <c>write</c> on this row (ADR-008); this is the existence and pointer read that follows it.
    /// </remarks>
    public async Task<VersionTarget?> ResolveVersionTargetAsync(Guid existingDocumentId, CancellationToken cancellationToken)
    {
        // ADR-044: bare-lowercase at the Dataverse boundary. The value is a typed Guid (the JSON binder rejects
        // a braced string), and "D" formatting of a Guid IS bare-lowercase by definition — there is no raw
        // client string to clean. The retrieve then takes it as a Guid (SDK RetrieveAsync), never as an
        // interpolated OData key predicate.
        var document = await _documentService.GetDocumentAsync(existingDocumentId.ToString("D"), cancellationToken);
        if (document is null)
            return null;

        return new VersionTarget(existingDocumentId, document.GraphDriveId, document.GraphItemId, document.FileName);
    }

    /// <summary>
    /// FR-11 version save (task 023): records a just-written SPE version on the EXISTING row — and never
    /// creates one. Returns <c>false</c> when the metadata refresh could not be written (the version itself is
    /// already durable in SPE; the row's size/path are then stale, which is logged, never silent).
    /// </summary>
    /// <remarks>
    /// <para><b>What is written, and what is never written.</b> Mirrors the existing-row branch of
    /// <c>ComposeCreateOnSavePromoter.PromoteIfEphemeralAsync</c>: only the file metadata the version just
    /// changed — <c>sprk_filesize</c>, <c>sprk_filepath</c>, and <c>sprk_filename</c> ONLY when SPE's item name
    /// differs from the row's. The name comes from SPE, not from the request: a PUT by item id does not rename
    /// the item, so writing the typed name would make the row disagree with the file. Identity columns
    /// (<c>sprk_graphitemid</c>, <c>sprk_graphdriveid</c>, the association lookups, <c>sprk_documentname</c>,
    /// <c>sprk_canonicaldocument</c>) are never written here — the row's identity is the whole point.</para>
    /// <para><b>Content dedup.</b> The version path deliberately does NOT call
    /// <see cref="ContentDedupDetector.ReconcileAsync"/> (the immutable suppress mode): a version of a document
    /// that already exists is not a duplicate of it, so nothing may delete the version just written or redirect
    /// the user to another canonical. The only dedup step is task 028's graduate-on-divergence seam: if this row
    /// is a hash-linked COPY whose content has now diverged, the link is severed. A true canonical keeps its
    /// hash, exactly as Compose's existing-row branch leaves it.</para>
    /// </remarks>
    public async Task<bool> RecordNewVersionAsync(
        VersionTarget target,
        string? speItemName,
        string? webUrl,
        long fileSize,
        CancellationToken cancellationToken,
        Guid? modifiedByPersonId = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.HasSpePointers)
            throw new ArgumentException("A version can only be recorded on a document with SPE pointers.", nameof(target));

        // GitHub #3677: a version save is a change a person made; the caller names that person (the row's modifiedby is the
        // application user — this write is app-only). null records nobody.
        var update = new UpdateDocumentRequest { FileSize = fileSize, ModifiedByPersonId = modifiedByPersonId };
        if (!string.IsNullOrWhiteSpace(webUrl))
            update.FilePath = webUrl;
        if (!string.IsNullOrWhiteSpace(speItemName)
            && !string.Equals(speItemName, target.FileName, StringComparison.Ordinal))
        {
            update.FileName = speItemName;
        }

        var refreshed = true;
        try
        {
            await _documentService.UpdateDocumentAsync(target.DocumentId.ToString("D"), update, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            refreshed = false;
            _logger.LogWarning(ex,
                "Version recorded in SPE for sprk_document {DocumentId}, but its file metadata could not be " +
                "refreshed; sprk_filesize/sprk_filepath are stale for this row.",
                target.DocumentId);
        }

        try
        {
            // Hash read through the detector's editable seam (no notification, no suppression); its canonical
            // lookup result is not used on this path.
            var (liveHash, _) = await _dedupDetector
                .ResolveContentIdentityAsync(target.DriveId!, target.ItemId!, cancellationToken);
            await GraduateLinkedCopyIfDivergedAsync(target.ItemId!, liveHash, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Graduate-on-divergence check failed (non-fatal) after a version save of sprk_document {DocumentId}.",
                target.DocumentId);
        }

        return refreshed;
    }

    /// <summary>
    /// NFR-08 (task 028): classifies a save as EDITABLE (link/graduate dedup) or IMMUTABLE (suppress dedup).
    /// The axis is the content type — which is HOST-NEUTRAL by construction: <see cref="SaveContentType.Email"/>
    /// and <see cref="SaveContentType.Attachment"/> are archival captures that never diverge (Outlook today),
    /// while <see cref="SaveContentType.Document"/> is a living draft (Word today, any host tomorrow). Nothing
    /// here — and nothing on either dedup path — reads which Office host issued the save; host divergence
    /// belongs in the client host adapters, never in save or dedup semantics.
    /// </summary>
    /// <remarks>
    /// The default arm deliberately fails SAFE toward <c>true</c> (link/graduate). A future content type that is
    /// really immutable and lands here gains at worst a redundant row plus a link — recoverable. The opposite
    /// default would silently discard a distinct record, which is the exact defect this method exists to fix.
    /// </remarks>
    internal static bool IsEditableContent(SaveContentType contentType) => contentType switch
    {
        SaveContentType.Email => false,       // immutable capture — suppress is correct (unchanged)
        SaveContentType.Attachment => false,  // immutable capture — suppress is correct (unchanged)
        _ => true,                            // Document (+ fail-safe default) — link/graduate
    };

    /// <summary>
    /// UAC task 194b V-fix 3 (coordinator ruling, option a): the EDITABLE content's identity — its live hash and the
    /// byte-identical canonical it will be linked to (<c>sprk_canonicaldocument</c>), if any — read from the uploaded item
    /// BEFORE the document is created, so the save's owner question can hold the canonical as a Secure-only parent
    /// (<see cref="DocumentOwnershipOf"/>): a copy of Secure content is created Secure, never re-owned afterwards. Runs the
    /// graduate-on-divergence step first, as the create did. Non-fatal (NFR-04): a failure is logged and answers no canonical
    /// (the document is created unlinked), keeping a hash already read.
    /// </summary>
    internal async Task<EditableContentIdentity> ResolveEditableContentIdentityAsync(
        string driveId, string itemId, CancellationToken cancellationToken)
    {
        string? canonicalHash = null;
        Guid? linkedCanonicalId = null;

        // Guarded for the same reason the Compose create branch is: the detector documents itself as
        // never-throwing, but an editable save must not become the ONE path where a dedup hiccup fails
        // a user's save. Worst case here is a document created without its dedup stamp — recoverable
        // on the next save; a lost draft is not.
        try
        {
            // The detector's EDITABLE seam: pure identity resolution — no notification, no suppression.
            // (ContentDedupDetector.ResolveContentIdentityAsync already excludes hash-linked copies from
            // the canonical lookup, so a link never points at a copy that is about to graduate.)
            var (liveHash, existingCanonicalId) = await _dedupDetector
                .ResolveContentIdentityAsync(driveId, itemId, cancellationToken);
            canonicalHash = liveHash;
            linkedCanonicalId = existingCanonicalId;

            // Graduate-on-divergence, evaluated BEFORE the create so the pre-existing row's metadata is
            // honest regardless of what this save goes on to do. Reachable on the shipped Office path
            // today because the SPE upload uses ConflictBehavior.Replace — a re-save under the same name
            // lands on the SAME drive-item, so the row recorded for that item is exactly the one whose
            // content just changed. It is also the seam FR-11's version-save (task 023) calls once it
            // resolves an existing document row.
            //
            // Ordering, stated plainly: linkedCanonicalId was resolved BEFORE this graduation, so if the
            // row graduating here would itself have become a valid link target, this save links to the
            // older canonical (or to nothing) instead. That is deliberate — it is the CONSERVATIVE
            // direction (a missing link, never a wrong one), and the case only arises from the D1
            // same-drive-item collision that FR-11 (task 023) owns. Re-resolving after graduation would
            // cost a second SPE round-trip to chase a state this path is not meant to create.
            await GraduateLinkedCopyIfDivergedAsync(itemId, canonicalHash, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Editable content-dedup resolution failed (non-fatal) for DriveId={DriveId}, ItemId={ItemId}; " +
                "creating the document without a dedup stamp.",
                driveId, itemId);
            linkedCanonicalId = null;
        }

        return new EditableContentIdentity(canonicalHash, linkedCanonicalId);
    }

    /// <summary>
    /// NFR-08 link half (task 028), mirroring the Compose create-on-save branch: the just-created EDITABLE
    /// document is byte-identical to an existing canonical RIGHT NOW, so record that as a hash-linked copy
    /// (<c>sprk_canonicaldocument</c>) and NOTIFY the saver — never silent, and never a suppressed create.
    /// The link is severed the moment the copy's content diverges
    /// (<see cref="GraduateLinkedCopyIfDivergedAsync"/>), graduating it to its own canonical.
    /// </summary>
    /// <remarks>
    /// Written through the generic seam (as the FR-C4 communication link is) rather than through
    /// <see cref="UpdateDocumentRequest"/>, so no shared <c>Spaarke.Dataverse</c> contract changes for a
    /// best-effort link. Non-fatal by construction (NFR-04): a missing seam or a failed write leaves the
    /// document intact and unlinked — metadata is lost, a record never is.
    /// </remarks>
    private async Task LinkEditableCopyToCanonicalAsync(
        Guid documentId,
        Guid? canonicalDocumentId,
        string? ownerOid,
        string? fileName,
        CancellationToken ct)
    {
        // Not byte-identical to anything — this document simply IS its own canonical.
        if (canonicalDocumentId is not { } canonicalId || canonicalId == Guid.Empty)
            return;

        // Defensive: a document can never be a copy of itself.
        if (documentId == canonicalId)
            return;

        if (_genericEntityService is null)
        {
            _logger.LogWarning(
                "Editable save of document {DocumentId} (extension {Extension}) is byte-identical to canonical sprk_document {CanonicalId}, but the " +
                "generic entity seam is unavailable — the document was created WITHOUT its sprk_canonicaldocument " +
                "link. The record itself is intact (NFR-08 holds: nothing was suppressed); only the link is missing.",
                documentId, UploadSessionManager.ExtensionOf(fileName), canonicalId);
            return;
        }

        try
        {
            await _genericEntityService.UpdateAsync(
                DocumentLogicalName,
                documentId,
                new Dictionary<string, object>
                {
                    [CanonicalDocumentAttribute] = new XrmEntityReference(DocumentLogicalName, canonicalId),
                },
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Editable content-dedup link failed (non-fatal) for document {DocumentId} → canonical {CanonicalId}; " +
                "the document stands unlinked as its own canonical.",
                documentId, canonicalId);
            return;
        }

        _logger.LogInformation(
            "Editable content dedup: sprk_document {DocumentId} is byte-identical to canonical {CanonicalId} and was " +
            "recorded as a hash-linked COPY (NFR-08 — linked, never suppressed). It graduates to its own canonical on " +
            "first divergence.",
            documentId, canonicalId);

        // NOTIFY (never silent) — the detector's editable-path notification, distinct from the suppressed-copy one.
        await _dedupDetector.NotifyLinkedCopyAsync(ownerOid, canonicalId, fileName, ct);
    }

    /// <summary>
    /// NFR-08 graduate half (task 028), mirroring <c>ComposeRecordResolution.GraduateLinkedCopyIfDivergedAsync</c>:
    /// when a save lands on an SPE drive-item that ALREADY has an <c>sprk_document</c> row, and that row is a
    /// hash-linked COPY whose live content no longer matches the hash it was linked at, sever the link
    /// (<c>sprk_canonicaldocument</c> cleared via the <see cref="DBNull"/> clear-sentinel) and stamp the new
    /// content hash — the copy graduates to its own canonical.
    /// </summary>
    /// <remarks>
    /// Resolution is by the <c>sprk_graphitemid_uk</c> alternate key — the same identity Compose graduates on,
    /// and the key NFR-07 forbids relaxing. Best-effort / non-fatal (NFR-04): every failure logs and leaves the
    /// row unchanged, to be re-evaluated on the next save; it never fails a save. No-op when the generic seam is
    /// absent (bare test constructor), no live hash could be read, no row exists for the item (the ordinary
    /// first-save case — the alternate key signals "not found" by throwing), or the row is a true canonical with
    /// no link to sever.
    /// </remarks>
    internal async Task GraduateLinkedCopyIfDivergedAsync(string itemId, string? liveHash, CancellationToken ct)
    {
        if (_genericEntityService is null
            || string.IsNullOrWhiteSpace(itemId)
            || string.IsNullOrWhiteSpace(liveHash))
        {
            return;
        }

        Entity? existing;
        try
        {
            existing = await _genericEntityService.RetrieveByAlternateKeyAsync(
                DocumentLogicalName,
                new KeyAttributeCollection { { GraphItemIdAttribute, itemId } },
                new[] { DocumentIdAttribute, CanonicalDocumentAttribute, CanonicalHashAttribute },
                ct);
        }
        catch (Exception ex)
        {
            // The alternate key reports "not found" by THROWING, and not-found is the ordinary case (a first
            // save of a brand-new drive-item). Debug, not warning: there is nothing to graduate either way.
            _logger.LogDebug(ex,
                "No existing sprk_document resolved for drive-item {ItemId}; nothing to graduate.", itemId);
            return;
        }

        if (existing is null)
            return;

        // Only a hash-linked COPY can graduate — a true canonical carries no sprk_canonicaldocument link.
        if (existing.GetAttributeValue<XrmEntityReference>(CanonicalDocumentAttribute) is null)
            return;

        // Still byte-identical to the content it was linked at → not diverged; the link stands.
        var linkedHash = existing.GetAttributeValue<string>(CanonicalHashAttribute);
        if (string.Equals(liveHash, linkedHash, StringComparison.Ordinal))
            return;

        try
        {
            await _genericEntityService.UpdateAsync(
                DocumentLogicalName,
                existing.Id,
                new Dictionary<string, object>
                {
                    [CanonicalDocumentAttribute] = DBNull.Value, // sever the link (DBNull clear-sentinel)
                    [CanonicalHashAttribute] = liveHash!,        // stamp the diverged content's own identity
                },
                ct);

            _logger.LogInformation(
                "Editable content dedup: sprk_document {DocumentId} diverged from its linked canonical; graduated to " +
                "its own canonical (NFR-08).",
                existing.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Editable content-dedup graduation failed (non-fatal) for document {DocumentId}; leaving the link intact.",
                existing.Id);
        }
    }

    /// <summary>
    /// The Message-ID an email-derived save is looked up by (task 130): the <c>.eml</c>'s RFC Message-ID
    /// (<see cref="OfficeEmailEnricher.ResolveRfcMessageId"/>: an older add-in sent the item id in
    /// <see cref="EmailMetadata.InternetMessageId"/>); for a single attachment, the parent's RFC Message-ID read from the
    /// parent itself (<paramref name="parentRfcMessageId"/>), else its <see cref="AttachmentMetadata.ParentEmailId"/> — but
    /// only when that has the RFC shape. An Exchange item id (what Graph addresses a message by) is never a Message-ID, so it
    /// is never a key: no communication carries it.
    /// </summary>
    internal static string? EmailMessageIdOf(SaveRequest request, string? parentRfcMessageId = null) => request.ContentType switch
    {
        SaveContentType.Email => request.Email is { } email ? OfficeEmailEnricher.ResolveRfcMessageId(email) : null,
        SaveContentType.Attachment => !string.IsNullOrWhiteSpace(parentRfcMessageId) ? parentRfcMessageId
            : OfficeEmailEnricher.IsRfcMessageId(request.Attachment?.ParentEmailId) ? request.Attachment!.ParentEmailId
            : null,
        _ => null,
    };

    /// <summary>
    /// Task 130: whether a usable Message-ID existed for a save — an RFC Message-ID, never an Exchange item id (which no
    /// communication carries, so it can identify nothing). What the Restricted Error logs as <c>Message-ID present</c>:
    /// the key the lookup actually used, not merely a non-empty field.
    /// </summary>
    internal static bool HasUsableMessageId(string? messageId) => OfficeEmailEnricher.IsRfcMessageId(messageId);

    /// <summary>
    /// ebilling-r1 task 095 (model §9.1 F1-c): the email's communication by its RFC Message-ID, for the from-email submission's save,
    /// which must refuse BEFORE the job row and the upload when none resolves. Unlike <see cref="MergeUploaderAndResolveCanonicalAsync"/>
    /// (best-effort, a fault is "none") a fault here is reported as such, so the submission answers it retryable (503) rather than
    /// permanently. <c>(id, false)</c> found; <c>(null, false)</c> no communication (or no usable Message-ID); <c>(null, true)</c> the
    /// lookup faulted or no lookup seam exists.
    /// </summary>
    internal async Task<(Guid? CommunicationId, bool Unavailable)> FindCommunicationForSubmissionAsync(
        string? internetMessageId, CancellationToken ct)
    {
        if (!HasUsableMessageId(internetMessageId))
            return (null, false);

        if (_communicationService is null)
        {
            _logger.LogError("No communication lookup is available to OfficeDocumentPersistence; the submission save cannot identify its email.");
            return (null, true);
        }

        try
        {
            var communication = await _communicationService.GetCommunicationByInternetMessageIdAsync(internetMessageId!, ct);
            return (communication is { Id: var id } && id != Guid.Empty ? id : null, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Ids only: the Message-ID is an email header (task 130).
            _logger.LogWarning(ex, "The submission save's communication lookup by Message-ID failed (retryable).");
            return (null, true);
        }
    }

    /// <summary>
    /// UAC task 194b R4-2: the communication an email-derived save's document will be created linked to, resolved BEFORE the
    /// owner question so the question can include it: <paramref name="capturedCommunicationId"/> (the save's own capture,
    /// authoritative) when present, else the canonical found by the email's Message-ID (<see cref="EmailMessageIdOf"/>): the
    /// one Dataverse read, made only when the save holds no id. <c>Resolved = false</c> when that read failed (or no lookup
    /// seam is wired): the caller must refuse, never ask about the association alone. <c>(true, null)</c> for a Document
    /// save, and for an email with no usable Message-ID or no communication.
    /// </summary>
    internal async Task<(bool Resolved, Guid? CommunicationId)> ResolveEmailCommunicationAsync(
        SaveRequest request, Guid? capturedCommunicationId, string? parentRfcMessageId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsEmailDerived(request.ContentType))
            return (true, null);

        if (capturedCommunicationId is { } captured && captured != Guid.Empty)
            return (true, captured);

        return await LookUpCommunicationAsync(EmailMessageIdOf(request, parentRfcMessageId), ct);
    }

    /// <summary>
    /// The canonical <c>sprk_communication</c> for <paramref name="internetMessageId"/>: <c>(true, id)</c> found, <c>(true,
    /// null)</c> none (no usable key, or never captured), <c>(false, null)</c> the read failed or no lookup seam is wired.
    /// Never throws.
    /// </summary>
    private async Task<(bool Resolved, Guid? CommunicationId)> LookUpCommunicationAsync(string? internetMessageId, CancellationToken ct)
    {
        if (_communicationService is null || _genericEntityService is null)
        {
            _logger.LogError(
                "No communication lookup is available to OfficeDocumentPersistence (constructed without its "
                + "communication seams — a wiring defect outside tests); the email-derived document cannot be linked "
                + "by its Message-ID (task 130).");
            return (false, null);
        }

        if (string.IsNullOrWhiteSpace(internetMessageId))
            return (true, null);

        try
        {
            var canonical = await _communicationService.GetCommunicationByInternetMessageIdAsync(internetMessageId, ct);
            return (true, canonical?.Id); // null: the email was never captured
        }
        catch (Exception ex)
        {
            // Ids only: the Message-ID is an email header (task 130).
            _logger.LogWarning(ex, "FR-C2/C4 canonical resolve by Message-ID failed.");
            return (false, null);
        }
    }

    /// <summary>The <c>sprk_document</c> column an email-derived document's communication is written to (task 130).</summary>
    internal const string RelatedCommunicationColumn = "sprk_relatedcommunication";

    /// <summary>
    /// Task 162 gate F1 (option A): the <c>sprk_related{type}</c> column a copy stored in a secure record's container is linked to
    /// that record through: the <see cref="DocumentLinkFields.All"/> entry named <c>sprk_related</c> + the table's name (without
    /// its <c>sprk_</c> prefix) whose target is that table, and only when the create can write it
    /// (<see cref="EmailDocumentFilingMap.RelatedFieldFor"/>, the columns <see cref="CreateDocumentRequest.RelatedFiling"/>'s stager
    /// accepts). <see langword="null"/>: none, and the save is refused before any write.
    /// </summary>
    internal static DocumentLinkField? SecureContainerRecordLinkOf(string? secureTable)
    {
        if (string.IsNullOrWhiteSpace(secureTable))
            return null;

        var table = secureTable.Trim();
        var column = "sprk_related" + (table.StartsWith("sprk_", StringComparison.Ordinal) ? table["sprk_".Length..] : table);
        var field = DocumentLinkFields.All.SingleOrDefault(f =>
            string.Equals(f.LogicalName, column, StringComparison.Ordinal)
            && string.Equals(f.TargetEntityLogicalName, table, StringComparison.Ordinal));
        return field is not null && Equals(EmailDocumentFilingMap.RelatedFieldFor(table), field) ? field : null;
    }

    /// <summary>
    /// UAC task 194b R4-2: the owner question for a document an Office save creates, over the lookups the document is
    /// WRITTEN with: its association (the column <see cref="DocumentAssociationMap"/> writes, as
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordReparent.ParentChangesOf"/> names it) and its
    /// <c>sprk_relatedcommunication</c>, through the one builder in <c>sprk_document</c>'s order. It is the question the
    /// reconciler asks the written row, so a secure communication next to an ordinary association is seen at create, not at
    /// the next sweep. Coordinator ruling (R4-2): a contact is never an ownership parent (people lookups are never family),
    /// so a contact association contributes no filing column — the document is filed only by its communication, and is
    /// unfiled (the resolver's unfiled answer, as the reconciler gives it) when it has none.
    /// </summary>
    internal static Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext DocumentOwnershipOf(
        string? associationType, Guid? associationId, Guid? relatedCommunicationId, Guid? callerObjectId,
        Guid? canonicalDocumentId = null)
    {
        var association = new UpdateDocumentRequest();
        DocumentAssociationMap.TryApply(association, associationType, associationId);
        var lookups = Sprk.Bff.Api.Services.Dataverse.RecordReparent.ParentChangesOf(association)
            .Select(c => KeyValuePair.Create(
                c.Key,
                (Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent?)
                    new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent(c.Value!.LogicalName, c.Value.Id)))
            .ToList();

        var communication = relatedCommunicationId is { } communicationId && communicationId != Guid.Empty
            ? new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent("sprk_communication", communicationId)
            : null;

        if (communication is not null)
            lookups.Add(KeyValuePair.Create(RelatedCommunicationColumn, (Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent?)communication));

        // UAC task 194b V-fix 3: an editable copy's canonical, under its own column — ForRow holds it as a Secure-only parent
        // (RecordOwnershipResolver.IsSecureOnlyParent): in secure-if-any, never the primary.
        if (canonicalDocumentId is { } canonicalId && canonicalId != Guid.Empty)
        {
            lookups.Add(KeyValuePair.Create(
                CanonicalDocumentAttribute,
                (Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent?)
                    new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipParent(DocumentLogicalName, canonicalId)));
        }

        return Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ForRow(
            DocumentLogicalName, lookups, callerObjectId: callerObjectId);
    }

    /// <summary>
    /// FR-C2 (task 022) office-upload half + task 130 resolve: the communication of the email an email-derived save
    /// came from — <paramref name="capturedCommunicationId"/> (the save's own capture outcome, authoritative) when
    /// present, else the canonical <c>sprk_communication</c> found by the email's Message-ID. For an Email save the saving
    /// user is then recorded on that row's <see cref="DeliveryContextMerge.SavedByUsersAttribute"/> set, as before, so no
    /// "who saved it" fact is lost. Returns <c>null</c> for a Document save, and when no communication can be identified:
    /// no capture outcome and no Message-ID, a lookup that misses or fails, or no lookup seam (the bare test constructor).
    /// Best-effort / non-fatal (NFR-04): never throws out of the save. UAC task 194b R4-2: <paramref name="alreadyResolved"/>
    /// — the caller resolved the communication for its owner question — skips the lookup (a null id is then "none").
    /// </summary>
    private async Task<Guid?> MergeUploaderAndResolveCanonicalAsync(
        SaveRequest request, string userId, Guid? capturedCommunicationId, string? internetMessageId, bool alreadyResolved,
        CancellationToken ct)
    {
        if (!IsEmailDerived(request.ContentType))
            return null;

        Guid? communicationId = capturedCommunicationId is { } captured && captured != Guid.Empty ? captured : null;

        if (communicationId is null && !alreadyResolved)
        {
            // Best-effort here: a lookup that fails reads as "none", and the document is created Restricted.
            communicationId = (await LookUpCommunicationAsync(internetMessageId, ct)).CommunicationId;
        }

        if (communicationId is null)
            return null;

        // FR-C2: record the saver on the email's communication (Email saves only, as before; skipped when userId is
        // absent, e.g. a system save). DeliveryContextMerge never throws.
        if (request.ContentType == SaveContentType.Email
            && _genericEntityService is not null
            && !string.IsNullOrWhiteSpace(userId))
        {
            await DeliveryContextMerge.MergeAsync(
                _genericEntityService, communicationId.Value,
                DeliveryContextMerge.SavedByUsersAttribute, userId, _logger, ct);
        }

        return communicationId;
    }
}

/// <summary>
/// UAC task 194b V-fix 3: an editable Office save's content identity (<see cref="OfficeDocumentPersistence.ResolveEditableContentIdentityAsync"/>):
/// its live hash and the canonical it is byte-identical to, if any.
/// </summary>
public sealed record EditableContentIdentity(string? CanonicalHash, Guid? CanonicalDocumentId);

/// <summary>
/// Spaarkeai-word-add-in-r1 task 155b-2: what an Office email save decided, before any write, for its <c>.eml</c> under the
/// email's communication C. <see cref="Targets"/>: C's filing (the create helper's filed plan's record lookups, placed by
/// <see cref="EmailDocumentFilingMap.TryApply(CreateDocumentRequest, IReadOnlyDictionary{string, XrmEntityReference})"/>), or empty
/// when the .eml stays on the pane's pick (owner D3). <see cref="Access"/>: its Access Permission (owner rule M6), written in the
/// same create through <see cref="OfficeDocumentPersistence.ApplyEmailCommunicationOutcome"/>.
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — the create helper's <c>Plan</c> and <c>AccessDecision</c>,
/// which the create already writes through its own entity create. (2) Extension — this carries exactly those two into the
/// Office save's typed create, which stages them in its one create call; no new decision. (3) Cost of doing nothing — the .eml
/// of a Resolved email would be filed to the pick and created with no Access Permission, visible to the pick's external
/// contacts until a reconciler pass.</remarks>
internal sealed record EmailFilingAtCreate(
    IReadOnlyDictionary<string, XrmEntityReference?> Targets,
    EmailDocumentFilingMirror.CreateFiling.AccessDecision Access)
{
    private const string AssociationStatusColumn = "sprk_associationstatus";

    /// <summary>Whether the <c>.eml</c> is filed like its Resolved communication (any filing target), not on the pick.</summary>
    internal bool IsFiled => Targets.Values.Any(target => target is not null);

    /// <summary>
    /// Task 155c: this decision as the job payload carries it to the worker (<see cref="Workers.Office.Messages.UploadFinalizationPayload.EmailFilingDecision"/>),
    /// so the documents the worker creates for the save take it unchanged. <paramref name="plannedOn"/> is C as the save's plan read
    /// it; required when filed (the after-create check of each new document compares against it).
    /// </summary>
    internal Workers.Office.Messages.EmailFilingDecisionPayload ToPayload(Entity? plannedOn)
    {
        if (IsFiled && plannedOn is null)
            throw new InvalidOperationException("A filed decision is carried with C as its plan read it (task 155c).");

        return new Workers.Office.Messages.EmailFilingDecisionPayload
        {
            Outcome = IsFiled
                ? Workers.Office.Messages.EmailFilingDecisionOutcome.Filed
                : Access.IsDecided
                    ? Workers.Office.Messages.EmailFilingDecisionOutcome.Pick
                    : Workers.Office.Messages.EmailFilingDecisionOutcome.Provisional,
            Targets = IsFiled
                ? Targets
                    .Where(target => target.Value is not null)
                    .Select(target => new Workers.Office.Messages.RecordLinkPayload
                    {
                        Column = target.Key,
                        LogicalName = target.Value!.LogicalName,
                        Id = target.Value.Id,
                    })
                    .ToArray()
                : null,
            AccessPermission = Access.IsDecided ? Access.Permission : null,
            AccessRecord = Access.IsDecided ? Access.Record : null,
            PlannedOn = IsFiled
                ? new Workers.Office.Messages.CommunicationFilingSnapshotPayload
                {
                    Regarding = Sprk.Bff.Api.Services.Communication.Engine.RegardingFieldMap.All
                        .Select(map => (map.RegardingField, Record: plannedOn!.GetAttributeValue<XrmEntityReference>(map.RegardingField)))
                        .Where(column => column.Record is { } record && record.Id != Guid.Empty)
                        .Select(column => new Workers.Office.Messages.RecordLinkPayload
                        {
                            Column = column.RegardingField,
                            LogicalName = column.Record!.LogicalName,
                            Id = column.Record.Id,
                        })
                        .ToArray(),
                    PairId = plannedOn!.GetAttributeValue<string>(EmailDocumentFilingMap.RegardingRecordIdColumn),
                    AssociationStatus = plannedOn.GetAttributeValue<OptionSetValue>(AssociationStatusColumn)?.Value,
                }
                : null,
        };
    }

    /// <summary>
    /// Task 155e (F3): what an attachments add (tasks 138 and 141) carries to the worker for its new children: the existing
    /// <c>.eml</c> row's own filing, as <see cref="EmailAttachmentAddPlanner.FilingOf"/> read it with the row — its filing lookups
    /// and its Access Permission with its record — as a <see cref="Workers.Office.Messages.EmailFilingDecisionOutcome.Pick"/> with
    /// explicit targets (the worker applies them and runs no after-create step: nothing about C is planned here).
    /// <see langword="null"/> when the <c>.eml</c> has no filing (the add then runs as before), or when its lookups cannot be applied
    /// to a create (two direct columns, a wrong table): then nothing is copied, never a part of it.
    /// </summary>
    internal static Workers.Office.Messages.EmailFilingDecisionPayload? CopyOfEmlFiling(EmailAttachmentAddPlanner.EmlFiling? filing)
    {
        if (filing is null
            || !EmailDocumentFilingMap.TryApply(new CreateDocumentRequest { Name = "probe", ContainerId = "probe" }, filing.Targets))
            return null;

        return new Workers.Office.Messages.EmailFilingDecisionPayload
        {
            Outcome = Workers.Office.Messages.EmailFilingDecisionOutcome.Pick,
            Targets = filing.Targets
                .Where(target => target.Value is not null)
                .Select(target => new Workers.Office.Messages.RecordLinkPayload
                {
                    Column = target.Key,
                    LogicalName = target.Value!.LogicalName,
                    Id = target.Value.Id,
                })
                .ToArray(),
            AccessPermission = filing.AccessPermission,
            AccessRecord = filing.AccessRecord,
        };
    }

    /// <summary>
    /// Task 155c: the decision the save carried (<see cref="ToPayload"/>), for a document the worker creates under communication
    /// <paramref name="communicationId"/>; <see langword="null"/> when none was carried (a message from before task 155c, or a save
    /// that decides none). <paramref name="plannedOn"/>: C as the save's plan read it, for a filed decision; else null. A carried
    /// decision that is not whole (filed with no target or no C) throws: the document is never created on a filing nobody decided.
    /// </summary>
    internal static EmailFilingAtCreate? FromPayload(
        Workers.Office.Messages.EmailFilingDecisionPayload? carried, Guid communicationId, out Entity? plannedOn)
    {
        plannedOn = null;
        if (carried is null)
            return null;

        var targets = new Dictionary<string, XrmEntityReference?>(StringComparer.OrdinalIgnoreCase);
        switch (carried.Outcome)
        {
            case Workers.Office.Messages.EmailFilingDecisionOutcome.Filed:
                if (carried.Targets is not { Count: > 0 } filing || carried.PlannedOn is not { } snapshot)
                    throw new InvalidOperationException("A carried filed decision names its targets and C as planned (task 155c).");

                foreach (var link in filing)
                    targets[link.Column] = new XrmEntityReference(link.LogicalName, link.Id);

                var planned = new Entity("sprk_communication", communicationId);
                foreach (var link in snapshot.Regarding)
                    planned[link.Column] = new XrmEntityReference(link.LogicalName, link.Id);
                if (snapshot.PairId is not null)
                    planned[EmailDocumentFilingMap.RegardingRecordIdColumn] = snapshot.PairId;
                if (snapshot.AssociationStatus is { } status)
                    planned[AssociationStatusColumn] = new OptionSetValue(status);
                plannedOn = planned;
                return new EmailFilingAtCreate(
                    targets,
                    new EmailDocumentFilingMirror.CreateFiling.AccessDecision(true, carried.AccessPermission, carried.AccessRecord, null));

            case Workers.Office.Messages.EmailFilingDecisionOutcome.Pick:
                // Task 155e (F3): an attachments add's Pick names the .eml's own filing lookups (CopyOfEmlFiling), and so
                // does a first save's retry (AsTheEmlIsNowAsync); a first save's names none, and its documents stay on the pick.
                foreach (var link in carried.Targets ?? Array.Empty<Workers.Office.Messages.RecordLinkPayload>())
                    targets[link.Column] = new XrmEntityReference(link.LogicalName, link.Id);

                return new EmailFilingAtCreate(
                    targets,
                    new EmailDocumentFilingMirror.CreateFiling.AccessDecision(true, carried.AccessPermission, carried.AccessRecord, null));

            default:
                return new EmailFilingAtCreate(
                    targets,
                    new EmailDocumentFilingMirror.CreateFiling.AccessDecision(
                        false, null, null, EmailDocumentFilingMirror.CreateFiling.AccessUndecided));
        }
    }
}
