using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Materializes a messaging (ACS Chat) file attachment into Spaarke's channel-agnostic storage model
/// (design §6.4, FR-14):
/// <c>ACS/file → SPE (SpeFileStore) → sprk_document → sprk_document.sprk_relatedcommunication lookup +
/// sprk_communicationattachment intersection</c>.
/// </summary>
/// <remarks>
/// <para>
/// ══ DELETED 2026-08-28, RESTORED 2026-08-29 — READ THIS BEFORE PROPOSING ITS DELETION AGAIN ══
/// </para>
/// <para>
/// This class was deleted on 2026-08-28 on a "zero production callers" finding. <b>That finding was
/// correct and the conclusion drawn from it was wrong</b>, because the search that produced it was
/// PRODUCTION-ONLY. <b>A production-caller count of zero is not a deletion licence.</b> What the count
/// missed, all of which existed at the time:
/// </para>
/// <list type="bullet">
///   <item><description>a live <b>DI registration</b> in <c>CommunicationModule</c> — deleting the type
///     forced an edit to the composition root, which is the tell that something depends on it;</description></item>
///   <item><description><b>five unit tests</b>, including the CHAT-ATTACHMENT-POLICY 25 MB cap and MIME
///     allow-list gate — a real policy gate, not scaffolding, and therefore maintain-class under
///     ADR-038 §7;</description></item>
///   <item><description>a <b>citation in an ArchTest</b> allow-list, i.e. a structural fitness function
///     was already tracking this site;</description></item>
///   <item><description>and the messaging channel it serves is <b>in flight in two sibling
///     worktrees</b>, which a single-worktree grep cannot see at all.</description></item>
/// </list>
/// <para>
/// The generalisable rule: before deleting a type, count DI registrations, tests, ArchTest/allow-list
/// citations and sibling worktrees — not just <c>new X(</c> call sites in this tree. The deletion note
/// left in <c>CommunicationModule</c> said "recover it from git history if messaging is revived", which
/// reads as reversible and is not: the class would have come back re-authored, without its policy gate.
/// </para>
/// <para>
/// <b>It was restored IMPROVED, not verbatim.</b> Three things the deletion was right about are fixed
/// here rather than reintroduced — see <see cref="MaterializeAsync"/> for the flat path and the
/// hardened container decision, and <see cref="MaterializeAttachmentRequest.DriveId"/> for why the
/// caller-supplied drive is a FALLBACK and must never be restored to an authoritative one.
/// </para>
///
/// <para>
/// This is the messaging channel's own materialization STEP — the net-new surface of task 070. The
/// storage SCHEMA is unchanged: it reuses the exact <c>sprk_document</c> + <c>sprk_communicationattachment</c>
/// shape the email inbound path already writes (see
/// <see cref="IncomingCommunicationProcessor"/>.<c>ProcessIncomingAttachmentsAsync</c>), and it uploads
/// through the <b>same</b> <c>SpeFileStore</c> facade (ADR-007) — no second storage path is introduced.
/// Email's materialization is email-specific and is NOT behind the archive seam, so a new channel writes
/// its own step feeding the SAME shape rather than trying to share the Graph-typed email code.
/// </para>
/// <para>
/// <b>Reference, not binary (FR-14):</b> the binary lives in SPE (the store). The materializer returns a
/// <see cref="MessageAttachmentReference"/> — the message carries only this reference (rendered later
/// as a file card in the timeline, task 060). No channel-provider type is referenced here and
/// no binary is ever written back onto a message (NFR-04: server-side only).
/// </para>
/// <para>
/// <b>Policy enforcement (CHAT-ATTACHMENT-POLICY.md — binding):</b> the policy gate runs FIRST, before any
/// SPE upload or Dataverse write. Oversize (&gt; 25 MB binary) and disallowed MIME types are rejected with
/// RFC 7807 <see cref="ProblemDetails"/> (ADR-019); no <c>sprk_document</c> is created and nothing is
/// uploaded. The caps/allow-list are the policy's — not re-invented here.
/// </para>
/// <para>
/// <b>DI:</b> registered Scoped in <c>CommunicationModule</c> to match the Scoped <see cref="ISpeFileOperations"/>
/// facade lifetime (the Singleton <see cref="IGenericEntityService"/> composes safely into a Scoped consumer);
/// registration is unconditional (ADR-032 — no feature gate).
/// </para>
/// </remarks>
public sealed class MessageAttachmentMaterializer
{
    // ===== CHAT-ATTACHMENT-POLICY.md (binding) — single source of truth =====
    // Binary cap: 25 MB per file (the policy's cap, unchanged). The MIME allow-list is the policy's
    // COMMUNICATION attachments list (txt, md, pdf, docx + png, jpeg, gif, xlsx, pptx) — NOT the SprkChat
    // list, which stays txt/md/pdf/docx in ChatEndpoints.AllowedAttachmentContentTypes. The client twin is
    // EmailComposer.reducer.ts ALLOWED_ATTACHMENT_MIME_TYPES; CommunicationAttachmentAllowListParityGuardTests
    // fails when the two drift.
    internal const long MaxAttachmentSizeBytes = 25L * 1024 * 1024;

    internal static readonly IReadOnlySet<string> AllowedContentTypes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "text/plain",
            "text/markdown",
            "application/pdf",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", // DOCX
            "image/png",
            "image/jpeg",
            "image/gif",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", // XLSX
            "application/vnd.openxmlformats-officedocument.presentationml.presentation", // PPTX
        };

    // sprk_communicationattachment.sprk_attachmenttype = File — pre-existing intersection schema
    // (same value the email inbound path writes). No new option-set member is introduced.
    private const int AttachmentTypeFile = 100000000;

    private readonly ISpeFileOperations _speFileStore;
    private readonly IGenericEntityService _genericEntityService;
    private readonly CommunicationOptions _options;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;
    private readonly ILogger<MessageAttachmentMaterializer> _logger;

    /// <summary>
    /// The record-aware container decision (unified-access-control-r2 task 076). Injected directly —
    /// both this type and the resolver are registered Scoped (<c>CommunicationModule</c>), so no
    /// scope-factory dance is needed here (unlike <c>CommunicationService</c>, which is not Scoped).
    ///
    /// <para>OPTIONAL so existing test constructions stay compilable, but the registration is NOT
    /// feature-gated. A null resolver means the container decision cannot be made, and
    /// <see cref="MaterializeAsync"/> therefore REFUSES rather than falling back to the shared archive
    /// container — the CLAUDE.md §10 F.1 asymmetric-registration trap is that an absent isolation seam
    /// silently becomes "use the shared container", which is the exact defect this routing removes.</para>
    /// </summary>
    private readonly Engine.CommunicationContainerResolver? _containerResolver;

    /// <summary>
    /// #3880 (owner 2026-12-14): THE create-time filing of a document that follows its communication
    /// (<see cref="EmailDocumentFilingMirror.AtCreate"/>), through which the attachment of a Resolved group Message is created filed
    /// like it, as an email's attachment is. Registered Scoped (<c>CommunicationModule</c>), like this type.
    /// <para>OPTIONAL so existing test constructions stay compilable; the registration is not feature-gated and a DI test pins that
    /// production injects it. A null mirror never degrades to "create it unfiled" for a message that is filed: the attachment of a
    /// Resolved message is then refused before the upload (<see cref="DecideFilingAsync"/>).</para>
    /// </summary>
    private readonly EmailDocumentFilingMirror? _filingMirror;

    public MessageAttachmentMaterializer(
        ISpeFileOperations speFileStore,
        IGenericEntityService genericEntityService,
        IOptions<CommunicationOptions> options,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<MessageAttachmentMaterializer> logger,
        Engine.CommunicationContainerResolver? containerResolver = null,
        EmailDocumentFilingMirror? filingMirror = null)
    {
        _speFileStore = speFileStore;
        _genericEntityService = genericEntityService;
        _options = options.Value;
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _logger = logger;
        _containerResolver = containerResolver;
        _filingMirror = filingMirror;
    }

    /// <summary>
    /// Materializes one chat attachment. Enforces <c>CHAT-ATTACHMENT-POLICY.md</c> FIRST; on pass, uploads the
    /// binary to SPE and creates the governed <c>sprk_document</c> + <c>sprk_communicationattachment</c> links,
    /// returning the reference the ACS message carries. On a policy violation returns a rejected result carrying
    /// RFC 7807 <see cref="ProblemDetails"/> (ADR-019) — nothing is uploaded and no record is created.
    /// </summary>
    public async Task<MaterializeAttachmentResult> MaterializeAsync(
        MaterializeAttachmentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var effectiveSize = EffectiveSize(request);

        // ── POLICY GATE FIRST — before any SPE upload or Dataverse write (load-bearing correctness) ──
        var policyProblem = EvaluatePolicy(request, effectiveSize);
        if (policyProblem is not null)
        {
            _logger.LogWarning(
                "Rejected message attachment '{FileName}' ({ContentType}, {SizeBytes} bytes) for communication " +
                "{CommunicationId} | ErrorCode: {ErrorCode} | CorrelationId: {CorrelationId}",
                request.FileName, request.ContentType, effectiveSize, request.CommunicationId,
                policyProblem.Extensions["errorCode"], request.CorrelationId);
            return MaterializeAttachmentResult.Rejected(policyProblem);
        }

        // ── Resolve the SPE drive/container — RECORD-AWARE as of task 076 ───────────────────────
        //
        // This used to be `request.DriveId ?? _options.ArchiveContainerId`, so a chat attachment on a
        // message regarding a SECURE matter landed in the shared archive container. SPE permissions
        // are additive-only, so that placement cannot be retracted by any later permission change.
        // Task 075 fixed the email inbound-attachment twin; this is the messaging-channel one.
        //
        // ⚠️ NOTE THE ORDER. `request.DriveId` is the FALLBACK, not the winner. If the resolver
        // ran only when `request.DriveId` was absent, the isolation fix would be caller-bypassable —
        // any caller supplying a drive id would silently reinstate the defect. A secure regarding's
        // own container must beat every caller-supplied value; a NON-SECURE message keeps exactly its
        // previous behaviour, because `request.DriveId ?? ArchiveContainerId` is what gets passed in
        // as INV-7's tier-3 default.
        //
        // This ordering is the reason the class could be restored at all. The 2026-08-28 deletion note
        // said the DriveId override was "a caller-named drive waiting for its first caller"; that was
        // true of the PRE-076 shape and had already been fixed by 076 when the note was written. It is
        // restored in the hardened form ONLY. Do not "simplify" this back to
        // `request.DriveId ?? ArchiveContainerId` at the call site.
        if (_containerResolver is null)
        {
            // Refuse rather than fall back. An absent isolation seam that degrades to "use the shared
            // container" is the CLAUDE.md §10 F.1 anti-pattern in its most damaging form.
            _logger.LogError(
                "Cannot materialize attachment '{FileName}' for communication {CommunicationId}: the " +
                "record-aware container resolver is unavailable, so it cannot be determined whether the " +
                "message regards a secure record. Refusing rather than using the shared archive container. " +
                "CorrelationId: {CorrelationId}",
                request.FileName, request.CommunicationId, request.CorrelationId);

            return MaterializeAttachmentResult.Rejected(Problem(
                status: 500,
                errorCode: "ATTACHMENT_STORE_NOT_CONFIGURED",
                title: "Attachment store not configured",
                detail: "The storage container for this message could not be determined, so the "
                        + "attachment was not stored.",
                correlationId: request.CorrelationId));
        }

        var fallbackDriveId = !string.IsNullOrWhiteSpace(request.DriveId)
            ? request.DriveId!
            : _options.ArchiveContainerId;

        // Throws SdapProblemException for a secure regarding with no container of its own
        // (secure_record_container_missing, 409) or ambiguous ownership — fail closed by design, and
        // deliberately NOT caught here: swallowing it into a "not configured" rejection would turn a
        // correct refusal into what reads like a deployment problem.
        var driveId = await _containerResolver
            .ResolveContainerAsync(request.CommunicationId, fallbackDriveId, cancellationToken);

        if (string.IsNullOrWhiteSpace(driveId))
        {
            return MaterializeAttachmentResult.Rejected(Problem(
                status: 500,
                errorCode: "ATTACHMENT_STORE_NOT_CONFIGURED",
                title: "Attachment store not configured",
                detail: "No SPE drive is configured for message attachments (Communication:ArchiveContainerId).",
                correlationId: request.CorrelationId));
        }

        // ── Owner (task 146) — resolved BEFORE the upload, so a refusal leaves neither bytes nor rows ──
        // The attachment document + its link row are content of the message: owned like it (the named Secure team's
        // for a secure message; the creator while the message is unfiled, E1).
        var owner = await _ownership.ResolveOwnerAsync(
            Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ContentOf("sprk_communication", request.CommunicationId)
                with
            { RequestedBy = request.RequestedBy }, // task 146 c1-r1 — the sender, when the caller knows them
            cancellationToken);
        if (owner.IsRefused)
        {
            _logger.LogWarning(
                "Refused message attachment '{FileName}' for communication {CommunicationId}: no owner resolved "
                + "({RefusalCode}: {Reason}) | CorrelationId: {CorrelationId}",
                request.FileName, request.CommunicationId, owner.RefusalCode, owner.Reason, request.CorrelationId);
            return MaterializeAttachmentResult.Rejected(Problem(
                status: 409,
                errorCode: owner.RefusalCode ?? Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.NoOwnerSource,
                title: "Record owner unresolved",
                detail: $"The attachment was not stored: {owner.Reason}.",
                correlationId: request.CorrelationId));
        }

        // ── Filing (#3880) — decided BEFORE the upload, so a refusal leaves neither bytes nor rows ──
        var (filing, messageLinks) = await DecideFilingAsync(
            request.CommunicationId, request.ThreadId, request.CorrelationId, cancellationToken);
        if (filing == AttachmentFiling.Refused)
        {
            return MaterializeAttachmentResult.Rejected(Problem(
                status: 500,
                errorCode: "ATTACHMENT_FILING_NOT_CONFIGURED",
                title: "Attachment filing not configured",
                detail: "The attachment was not stored: its message is filed, and the filing of its attachments is not "
                        + "available here.",
                correlationId: request.CorrelationId));
        }

        // ── Upload the binary to SPE via the SpeFileStore facade (ADR-007 — the sole SPE access path) ──
        if (request.Content.CanSeek)
            request.Content.Position = 0;

        // FLAT container root, communication id folded into the FILE NAME.
        //
        // This was "/communications/{id:N}/attachments/{fileName}" before the 2026-08-28 deletion, and
        // that path is the second thing the deletion was right about: in SPE, Graph creates EVERY
        // '/'-delimited segment of an upload path as a folder, implicitly, so this minted three folder
        // levels per attachment. It gets the same treatment every other site got — the {id} moves into
        // the name rather than being dropped, because UploadSmallAsync is Graph's path-keyed simple PUT:
        // it accepts no @microsoft.graph.conflictBehavior and REPLACES silently, so a bare {fileName}
        // would be data loss the first time two messages shared an attachment name (image001.png).
        //
        // The name is sanitized because request.FileName is CHAT-USER-SUPPLIED and a file name IS the
        // whole upload path — folding the id in front does not protect it ("{id}_a/b.pdf" still mints
        // "{id}_a"). Same sanitizer as every other site (root CLAUDE.md §11 — there is exactly one).
        var spePath = $"{request.CommunicationId:N}_{SpeUploadPath.SanitizeFileName(request.FileName)}";

        var fileHandle = await _speFileStore.UploadSmallAsync(driveId, spePath, request.Content, cancellationToken);
        if (fileHandle?.Id is null)
        {
            return MaterializeAttachmentResult.Rejected(Problem(
                status: 502,
                errorCode: "ATTACHMENT_UPLOAD_FAILED",
                title: "Attachment upload failed",
                detail: $"SharePoint Embedded returned no drive-item id for attachment '{request.FileName}'.",
                correlationId: request.CorrelationId));
        }

        // #3924: the upload and the two creates are one unit. When anything after the upload fails, undo what this
        // call already stored before the failure propagates, so a file reported as not stored really is not stored
        // and a resend does not leave a second copy beside an orphaned first one.
        Guid? documentId = null;
        Guid attachmentId;
        try
        {
            // ── Governed sprk_document (message → doc lookup: sprk_document.sprk_relatedcommunication) ──
            // Mirrors the email inbound attachment shape; storage schema is unchanged.
            var document = new DataverseEntity("sprk_document")
            {
                ["sprk_documentname"] = TruncateTo(request.FileName, 200),
                ["sprk_filename"] = request.FileName, // AI analyzer reads this for file-type detection
                ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", request.CommunicationId),
                ["sprk_graphitemid"] = fileHandle.Id,
                [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = fileHandle.Id, // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
                ["sprk_graphdriveid"] = driveId,
                // #3880: Message Attachment — what tells it from a document hand-linked to the message (the classifier's follower).
                [EmailDocumentClassifier.SourceTypeColumn] = new OptionSetValue(EmailDocumentClassifier.SourceTypeMessageAttachment),
            };
            owner.ApplyTo(document); // task 146
            CommunicationService.StageEmbeddedAttachmentNarrowing(document, request.OwnAccessPermission); // r4 task 005 FR-09 (c)

            // #3880 (uac-r2 F1): a message filed under no ownership parent hands its attachment the same contact, account or
            // organization links it holds (no ownership parent, so the owner above stands), so the attachment holds the message's
            // filing and follows a later re-file of it (EmailDocumentFilingMirror.Follows).
            foreach (var (column, record) in messageLinks)
                document[column] = record;

            // #3880: a group Message's attachment is created through THE create-time filing (as the outbound .eml is,
            // CommunicationService): filed like a Resolved message — its lookups, the owner for the document and its Access
            // Permission (max of its own narrowing staged above and what its parents give) in the one create — or, while the message
            // is not Resolved, created unfiled with the helper's one look at C after the create. A Direct message's attachment keeps
            // the message's own owner and audience and is never filed (owner 2026-12-14).
            documentId = filing == AttachmentFiling.FileLikeMessage
                ? (await _filingMirror!.AtCreate.CreateAsync(
                    document, request.CommunicationId, current: null, request.RequestedBy, cancellationToken)).DocumentId
                : await _genericEntityService.CreateAsync(document, cancellationToken);

            // ── sprk_communicationattachment intersection (pre-existing schema; links message → doc) ──
            var attachment = new DataverseEntity("sprk_communicationattachment")
            {
                ["sprk_name"] = TruncateTo(request.FileName, 200),
                ["sprk_communication"] = new EntityReference("sprk_communication", request.CommunicationId),
                ["sprk_attachmenttype"] = new OptionSetValue(AttachmentTypeFile), // File
                ["sprk_document"] = new EntityReference("sprk_document", documentId.Value),
                ["sprk_graphitemid"] = fileHandle.Id,
                ["sprk_graphdriveid"] = driveId,
            };
            owner.ApplyTo(attachment); // task 146
            attachmentId = await _genericEntityService.CreateAsync(attachment, cancellationToken);
        }
        catch (Exception ex)
        {
            await CompensateAsync(
                driveId, fileHandle.Id, documentId, request.FileName, request.CommunicationId, request.CorrelationId, ex.GetType().Name);
            throw;
        }

        _logger.LogInformation(
            "Materialized message attachment '{FileName}' | CommunicationId: {CommunicationId}, DocumentId: " +
            "{DocumentId}, CommunicationAttachmentId: {AttachmentId}, GraphItemId: {GraphItemId}, CorrelationId: {CorrelationId}",
            request.FileName, request.CommunicationId, documentId.Value, attachmentId, fileHandle.Id, request.CorrelationId);

        // The reference the ACS message carries — SPE is the store; the binary is NEVER placed on the ACS message.
        var reference = new MessageAttachmentReference
        {
            DocumentId = documentId.Value,
            CommunicationAttachmentId = attachmentId,
            GraphItemId = fileHandle.Id,
            GraphDriveId = driveId,
            FileName = request.FileName,
            ContentType = request.ContentType,
            SizeBytes = fileHandle.Size ?? effectiveSize,
        };
        return MaterializeAttachmentResult.Ok(reference);
    }

    /// <summary>How the attachment document of one message is created (#3880, <see cref="DecideFilingAsync"/>).</summary>
    private enum AttachmentFiling
    {
        /// <summary>Created as built: the message's own owner and audience, no filing of the message's records (for a message filed
        /// under no ownership parent, only its own contact or organization links, <see cref="MessageLinksOf"/>).</summary>
        KeepMessageAudience,

        /// <summary>Created through THE create-time filing (<see cref="EmailDocumentFilingMirror.AtCreate"/>).</summary>
        FileLikeMessage,

        /// <summary>Not stored: the message is Resolved and no filing is composed here.</summary>
        Refused,
    }

    /// <summary>The columns of the message <see cref="DecideFilingAsync"/> reads: its typed regarding lookups, type, status and thread.</summary>
    private static readonly string[] FilingDecisionColumns = Engine.RegardingFieldMap.AllRegardingFields
        .Append("sprk_communicationtype")
        .Append("sprk_associationstatus")
        .Append(Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ThreadLookup)
        .ToArray();

    /// <summary>
    /// #3880 (owner 2026-12-14, uac-r2 U2): whether the attachment of <paramref name="communicationId"/> is filed like its message.
    /// A <b>Direct</b> (1:1, private) message's attachment keeps the message's own owner and audience and is never filed: it is
    /// created as built (<see cref="AttachmentFiling.KeepMessageAudience"/>), the create-time filing is not asked, so it gets no
    /// record team and no secure record's sharees. A message is Direct here when its row carries no typed regarding lookup
    /// (<see cref="Access.DirectMessageRecipient.CarriesATypedRegarding"/>, the regarding leg of
    /// <see cref="Access.DirectMessageOwnerStep.WhyFiledUnderARecord"/>), or when it is posted into a Direct thread
    /// (<see cref="IsDirectAsync"/>, uac-r2 F1): the row's thread, else the thread the send names
    /// (<see cref="MaterializeAttachmentRequest.ThreadId"/> — the row names no thread yet, the send's thread join runs after the
    /// materialize step). A reply in a 1:1 thread that also names a record is Direct. A thread that is missing or cannot be
    /// read keeps the narrower audience (fail closed: not filed). A message filed under no ownership parent (one regarding only a
    /// contact, account or organization; uac-r2 F1) keeps its audience too, and its attachment holds the message's own links
    /// (<see cref="MessageLinksOf"/>). Every other message goes through the create-time filing
    /// (<see cref="AttachmentFiling.FileLikeMessage"/>), which files it only while the message is Resolved. With no filing
    /// composed, a Resolved message's attachment is <see cref="AttachmentFiling.Refused"/> (never created unfiled) and any other
    /// is created as built. A read fault (a missing row included: the read throws) propagates: nothing is uploaded, and the caller
    /// reports the file as not stored.
    /// </summary>
    private async Task<(AttachmentFiling Filing, IReadOnlyList<(string Column, EntityReference Record)> Links)> DecideFilingAsync(
        Guid communicationId, Guid? requestThreadId, string? correlationId, CancellationToken ct)
    {
        var message = await _genericEntityService
            .RetrieveAsync("sprk_communication", communicationId, FilingDecisionColumns, ct);
        if (message is null) // Defensive: the read throws on a missing row rather than returning null.
        {
            _logger.LogWarning(
                "Message {CommunicationId} was not found when its attachment's filing was decided; the attachment is created as "
                + "built, not filed. CorrelationId: {CorrelationId}", communicationId, correlationId);
            return (AttachmentFiling.KeepMessageAudience, []);
        }

        if (await IsDirectAsync(message, requestThreadId, communicationId, correlationId, ct))
        {
            _logger.LogInformation(
                "Message {CommunicationId} is a Direct message; its attachment keeps the message's owner and audience and is not "
                + "filed. CorrelationId: {CorrelationId}", communicationId, correlationId);
            return (AttachmentFiling.KeepMessageAudience, []);
        }

        // uac-r2 F1 (#3880): only a message filed under an ownership parent (a matter, project, ...) has a filing to give its
        // attachment. One that regards only a contact, account or organization has none: through the create-time filing its
        // attachment's only parent would be the message, and an unfiled user-owned parent hands a child its business unit's
        // team, which could then read the attachment but not the message. It keeps the message's owner and audience, and holds
        // the message's own links (MessageLinksOf) so it follows a later re-file of the message.
        if (Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ParentsOf(message).Count == 0)
        {
            _logger.LogInformation(
                "Message {CommunicationId} is filed under no ownership parent; its attachment keeps the message's owner and "
                + "audience and holds the message's links. CorrelationId: {CorrelationId}", communicationId, correlationId);
            return (AttachmentFiling.KeepMessageAudience, MessageLinksOf(message));
        }

        if (_filingMirror is not null)
            return (AttachmentFiling.FileLikeMessage, []);

        if (EmailDocumentFilingMirror.IsConfirmed(message))
        {
            _logger.LogError(
                "Refused message attachment for communication {CommunicationId}: the message is Resolved and the create-time filing "
                + "is not composed here, so its attachment cannot be filed with it; nothing was stored. CorrelationId: {CorrelationId}",
                communicationId, correlationId);
            return (AttachmentFiling.Refused, []);
        }

        return (AttachmentFiling.KeepMessageAudience, []);
    }

    /// <summary>
    /// #3880 (uac-r2 F1): the document links that hold <paramref name="message"/>'s filing when it is filed under no ownership
    /// parent: the columns the mirror itself places it in (<c>EmailDocumentFilingMap.TargetsFor</c>: a contact to
    /// <c>sprk_relatedcontact</c>, an organization to <c>sprk_relatedorganization</c>; an account has no document column). Only a
    /// link to a table that is no ownership parent, so writing it never changes the attachment's owner.
    /// </summary>
    private static IReadOnlyList<(string Column, EntityReference Record)> MessageLinksOf(DataverseEntity message) =>
        EmailDocumentFilingMap.TargetsFor(message, Engine.RegardingFieldMap.All)
            .Where(t => t.Value is { } record && record.Id != Guid.Empty
                        && !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(record.LogicalName))
            .Select(t => (t.Key, t.Value!))
            .ToArray();

    /// <summary>
    /// Whether <paramref name="message"/> is a Direct message (<see cref="DecideFilingAsync"/>): no typed regarding, or posted
    /// into a Direct thread — the row's thread, else <paramref name="requestThreadId"/> (the send's; on the real path the row
    /// names none yet). A thread that is not found or cannot be read counts as Direct (fail closed to the narrower audience).
    /// </summary>
    private async Task<bool> IsDirectAsync(
        DataverseEntity message, Guid? requestThreadId, Guid communicationId, string? correlationId, CancellationToken ct)
    {
        if (!Access.DirectMessageRecipient.CarriesATypedRegarding(message))
            return true;

        var threadId = message.GetAttributeValue<EntityReference>(
            Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ThreadLookup)?.Id is { } onRow && onRow != Guid.Empty
            ? onRow
            : requestThreadId;
        if (threadId is not { } thread || thread == Guid.Empty)
            return false;

        DataverseEntity? row;
        try
        {
            row = await _genericEntityService.RetrieveAsync(
                Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ThreadLookup, thread,
                [Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ThreadTypeColumn], ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "The thread {ThreadId} of message {CommunicationId} could not be read when its attachment's filing was decided; the "
                + "attachment keeps the message's audience and is not filed. CorrelationId: {CorrelationId}",
                thread, communicationId, correlationId);
            return true;
        }

        return row is null
            || row.GetAttributeValue<OptionSetValue>(Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ThreadTypeColumn)?.Value
                == Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ThreadTypeDirect;
    }

    /// <summary>
    /// #4114: undoes one attachment <see cref="MaterializeAsync"/> stored, when the Message send it belongs to fails after its
    /// materialize step (an unfiled message that joined no thread, so nobody could read it). Rows before bytes: the
    /// <c>sprk_communicationattachment</c> link row, then the <c>sprk_document</c>, then the SPE item, each only when every row
    /// that points at it is gone (<see cref="CompensateAsync"/> deletes the last two). Runs with <see cref="CancellationToken.None"/>.
    /// Never throws: a delete that fails is logged as an Error naming what is left for manual cleanup, and the steps after it are
    /// skipped so no row is left pointing at nothing. A grant the thread join may have made goes with the deleted rows.
    /// </summary>
    internal async Task UndoAsync(MessageAttachmentReference stored, Guid communicationId, string? correlationId)
    {
        ArgumentNullException.ThrowIfNull(stored);

        try
        {
            await _genericEntityService.DeleteAsync(
                "sprk_communicationattachment", stored.CommunicationAttachmentId, CancellationToken.None);
        }
        catch (Exception deleteFailure)
        {
            _logger.LogError(deleteFailure,
                "Message attachment '{FileName}' for communication {CommunicationId} failed ({FailureType}) and its "
                + "sprk_communicationattachment {AttachmentId} could not be deleted; it, sprk_document {DocumentId} and SPE item "
                + "{GraphItemId} in drive {DriveId} are kept together for manual cleanup. CorrelationId: {CorrelationId}",
                stored.FileName, communicationId, UndoFailureType, stored.CommunicationAttachmentId, stored.DocumentId,
                stored.GraphItemId, stored.GraphDriveId, correlationId);
            return;
        }

        await CompensateAsync(
            stored.GraphDriveId, stored.GraphItemId, stored.DocumentId, stored.FileName, communicationId, correlationId,
            UndoFailureType);
    }

    /// <summary>The failure <see cref="UndoAsync"/> names in its log lines: the send failed with the message not saved (#4114).</summary>
    private const string UndoFailureType = "MessageNotSaved";

    /// <summary>
    /// #3924: undoes what <see cref="MaterializeAsync"/> stored before a create failed, row first and bytes second.
    /// Runs with <see cref="CancellationToken.None"/> so a cancelled request still cleans up. Best-effort: a compensation
    /// failure is logged and never replaces the original exception, which the caller reports as not stored.
    /// #4114: <see cref="UndoAsync"/> runs it too, after deleting the link row, with the document id in hand.
    /// </summary>
    /// <remarks>
    /// The bytes are deleted only when no row points at them any more: the document was never created, or its delete
    /// succeeded. If the row delete fails, the row and its bytes are kept together, logged as an error naming both, so
    /// what is left is a whole document rather than a row pointing at nothing. The message's own sharing runs after every
    /// attachment is stored (<c>OwnDirectAfterContentAsync</c>); a document created filed through the create-time filing
    /// (#3880) may already hold its secure record's sharees, mirrored right after its create, and Dataverse removes those
    /// shares with the row, so deleting the row leaves no share behind.
    /// <para>A document create that throws may still have committed (a lost response or timeout is wrapped like any
    /// other failure), so with no id in hand the row is looked up by the item this call uploaded before the bytes go;
    /// a lookup that fails keeps the bytes. Known limit: <c>UploadSmallAsync</c> replaces an item at the same path, so
    /// the item id could belong to an earlier upload only if two uploads shared a path. The caller makes every name
    /// unique within a send and every send has a new communication id, so no path repeats.</para>
    /// </remarks>
    private async Task CompensateAsync(
        string driveId,
        string itemId,
        Guid? documentId,
        string fileName,
        Guid communicationId,
        string? correlationId,
        string failureType)
    {
        if (documentId is null)
        {
            try
            {
                documentId = await FindCreatedDocumentAsync(itemId, communicationId);
            }
            catch (Exception lookupFailure)
            {
                _logger.LogError(lookupFailure,
                    "Message attachment '{FileName}' for communication {CommunicationId} failed ({FailureType}) and it "
                    + "could not be confirmed that no sprk_document was created; SPE item {GraphItemId} in drive {DriveId} "
                    + "is kept for manual cleanup. CorrelationId: {CorrelationId}",
                    fileName, communicationId, failureType, itemId, driveId, correlationId);
                return;
            }
        }

        if (documentId is { } createdDocumentId)
        {
            try
            {
                await _genericEntityService.DeleteAsync("sprk_document", createdDocumentId, CancellationToken.None);
            }
            catch (Exception deleteFailure)
            {
                _logger.LogError(deleteFailure,
                    "Message attachment '{FileName}' for communication {CommunicationId} failed ({FailureType}) and its "
                    + "sprk_document {DocumentId} could not be deleted; the row and its SPE item {GraphItemId} in drive "
                    + "{DriveId} are kept together for manual cleanup. CorrelationId: {CorrelationId}",
                    fileName, communicationId, failureType, createdDocumentId, itemId, driveId,
                    correlationId);
                return;
            }
        }

        try
        {
            await _speFileStore.DeleteFileAsync(driveId, itemId, CancellationToken.None);
        }
        catch (Exception deleteFailure)
        {
            _logger.LogError(deleteFailure,
                "Message attachment '{FileName}' for communication {CommunicationId} failed ({FailureType}); its row was "
                + "removed but SPE item {GraphItemId} in drive {DriveId} could not be deleted and is left without a row. "
                + "CorrelationId: {CorrelationId}",
                fileName, communicationId, failureType, itemId, driveId, correlationId);
            return;
        }

        _logger.LogWarning(
            "Message attachment '{FileName}' for communication {CommunicationId} failed ({FailureType}); what was stored "
            + "was removed (document {DocumentId}, SPE item {GraphItemId}). CorrelationId: {CorrelationId}",
            fileName, communicationId, failureType, documentId, itemId, correlationId);
    }

    /// <summary>The <c>sprk_document</c> this call may have created before its create reported a failure: the row of
    /// this message that points at the item this call uploaded, or <see langword="null"/> when there is none.</summary>
    private async Task<Guid?> FindCreatedDocumentAsync(string itemId, Guid communicationId)
    {
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression("sprk_document")
        {
            ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet("sprk_documentid"),
            TopCount = 1,
        };
        query.Criteria.AddCondition("sprk_graphitemid", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, itemId);
        query.Criteria.AddCondition("sprk_relatedcommunication", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, communicationId);

        var found = await _genericEntityService.RetrieveMultipleAsync(query, CancellationToken.None);
        return found.Entities.Count > 0 ? found.Entities[0].Id : null;
    }

    /// <summary>
    /// Evaluates <c>CHAT-ATTACHMENT-POLICY.md</c> for the attachment. Returns <c>null</c> when the attachment is
    /// allowed, or an RFC 7807 <see cref="ProblemDetails"/> describing the violation (ADR-019). Pure — performs no
    /// I/O — so the gate can be asserted directly and runs before any upload.
    /// </summary>
    public ProblemDetails? EvaluatePolicy(MaterializeAttachmentRequest request, long effectiveSize)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            return Problem(
                status: 400,
                errorCode: "ATTACHMENT_INVALID",
                title: "Invalid attachment",
                detail: "The attachment has no file name.",
                correlationId: request.CorrelationId);
        }

        // Oversize — reject BEFORE upload (25 MB binary cap, CHAT-ATTACHMENT-POLICY.md).
        if (effectiveSize > MaxAttachmentSizeBytes)
        {
            return Problem(
                status: 413,
                errorCode: "ATTACHMENT_TOO_LARGE",
                title: "Attachment too large",
                detail: $"Attachment '{request.FileName}' is {effectiveSize} bytes, exceeding the " +
                        $"{MaxAttachmentSizeBytes}-byte ({MaxAttachmentSizeBytes / (1024 * 1024)} MB) limit.",
                correlationId: request.CorrelationId);
        }

        // Disallowed MIME — reject BEFORE upload (Communication allow-list, CHAT-ATTACHMENT-POLICY.md).
        if (request.ContentType is null || !AllowedContentTypes.Contains(request.ContentType))
        {
            return Problem(
                status: 415,
                errorCode: "ATTACHMENT_TYPE_NOT_ALLOWED",
                title: "Attachment type not allowed",
                detail: $"Attachment '{request.FileName}' has unsupported content type " +
                        $"'{request.ContentType ?? "(none)"}'. Allowed types: {string.Join(", ", AllowedContentTypes)}.",
                correlationId: request.CorrelationId);
        }

        return null;
    }

    private static long EffectiveSize(MaterializeAttachmentRequest request)
        => request.Content.CanSeek ? request.Content.Length : (request.SizeBytes ?? 0);

    private static ProblemDetails Problem(int status, string errorCode, string title, string detail, string? correlationId)
    {
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
        };
        problem.Extensions["errorCode"] = errorCode;
        if (!string.IsNullOrWhiteSpace(correlationId))
            problem.Extensions["correlationId"] = correlationId;
        return problem;
    }

    private static string TruncateTo(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>
/// Channel-neutral input to <see cref="MessageAttachmentMaterializer.MaterializeAsync"/>. Carries the chat file
/// (binary + MIME + filename) plus the message context (the <c>sprk_communication</c> id). No provider type
/// crosses this boundary (NFR-04).
/// </summary>
public sealed record MaterializeAttachmentRequest
{
    /// <summary>The parent <c>sprk_communication</c> (message) record id the attachment belongs to.</summary>
    public required Guid CommunicationId { get; init; }

    /// <summary>
    /// The person who sent the attachment (task 146 c1-r1, owner round 13 item 9): recorded on the document and link row
    /// the application creates. <c>null</c> when the caller acts for nobody. Server-set; never bound from a body.
    /// </summary>
    public Sprk.Bff.Api.Services.Dataverse.RecordRequester? RequestedBy { get; init; }

    /// <summary>File name including extension. Sanitized before it becomes the SPE upload path.</summary>
    public required string FileName { get; init; }

    /// <summary>MIME content type. Validated against the CHAT-ATTACHMENT-POLICY allow-list before upload.</summary>
    public required string ContentType { get; init; }

    /// <summary>The attachment binary. Uploaded to SPE via the <see cref="ISpeFileOperations"/> facade.</summary>
    public required Stream Content { get; init; }

    /// <summary>Size in bytes when the content stream is non-seekable; ignored when <c>Content.CanSeek</c>.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>
    /// Optional SPE drive/container <b>FALLBACK</b> — <b>not</b> an override, and the distinction is the
    /// whole point.
    /// </summary>
    /// <remarks>
    /// <para>⚠️ This property is a caller-supplied container id, which is the defect class
    /// unified-access-control-r2 exists to close (ADR-003 / ADR-045). It is safe ONLY because of where it
    /// is consumed: <see cref="MessageAttachmentMaterializer.MaterializeAsync"/> passes it INTO
    /// <c>CommunicationContainerResolver.ResolveContainerAsync</c> as the non-secure default, so a secure
    /// regarding's own container beats it every time and a secure regarding with no container FAILS CLOSED.
    /// It is consulted only when nothing about the message is secure — which is exactly INV-7's tier-3
    /// server-side default.</para>
    /// <para><b>Do NOT change this to an authoritative caller-supplied container</b> — i.e. never
    /// <c>request.DriveId ?? resolver.Resolve(...)</c>, and never pass it straight to an upload. That
    /// ordering makes the isolation fix caller-bypassable, which is what task 076 removed and what the
    /// 2026-08-28 deletion (correctly) objected to about the PRE-076 shape.</para>
    /// </remarks>
    public string? DriveId { get; init; }

    /// <summary>Correlation id for tracing / ProblemDetails.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// messaging-communication-app-r4 task 005, FR-09 (c): the new document's OWN Access Permission — Restricted when the
    /// Message pre-flight found its source Restricted for copy, else <see langword="null"/> (nothing written, as before).
    /// Server-set; never bound from a body.
    /// </summary>
    public int? OwnAccessPermission { get; init; }

    /// <summary>
    /// #3880 (uac-r2 F1): the thread the send names (<c>SendCommunicationRequest.ThreadId</c>), or <see langword="null"/>. The
    /// message row names no thread yet when its attachments are stored (the send's thread join runs after), so the Direct check
    /// reads this one: an attachment of a message posted into a Direct thread is never filed. Server-set; never bound from a body.
    /// </summary>
    public Guid? ThreadId { get; init; }
}

/// <summary>
/// The reference the ACS message carries after a successful materialization — SPE is the store, so this
/// points at the governed <c>sprk_document</c> + its SPE drive-item, never the binary itself.
/// </summary>
public sealed record MessageAttachmentReference
{
    /// <summary>The governed <c>sprk_document</c> created for the attachment.</summary>
    public required Guid DocumentId { get; init; }

    /// <summary>The <c>sprk_communicationattachment</c> intersection row linking message → document.</summary>
    public required Guid CommunicationAttachmentId { get; init; }

    /// <summary>The SPE drive-item id of the uploaded binary.</summary>
    public required string GraphItemId { get; init; }

    /// <summary>The SPE drive id the binary was uploaded to.</summary>
    public required string GraphDriveId { get; init; }

    /// <summary>Original file name.</summary>
    public required string FileName { get; init; }

    /// <summary>Original MIME content type.</summary>
    public required string ContentType { get; init; }

    /// <summary>Size in bytes.</summary>
    public required long SizeBytes { get; init; }
}

/// <summary>
/// Result of a materialization: either a <see cref="MessageAttachmentReference"/> (success) or an RFC 7807
/// <see cref="ProblemDetails"/> (policy rejection / upload failure). Mirrors the DTO discipline of the other
/// Communication seam results.
/// </summary>
public sealed record MaterializeAttachmentResult
{
    /// <summary>The reference the ACS message carries; non-null on success.</summary>
    public MessageAttachmentReference? Reference { get; init; }

    /// <summary>The RFC 7807 problem describing a rejection; non-null on failure.</summary>
    public ProblemDetails? Problem { get; init; }

    /// <summary>True when the attachment materialized successfully.</summary>
    public bool Succeeded => Problem is null && Reference is not null;

    public static MaterializeAttachmentResult Ok(MessageAttachmentReference reference)
        => new() { Reference = reference };

    public static MaterializeAttachmentResult Rejected(ProblemDetails problem)
        => new() { Problem = problem };
}
