using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Tracking;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Core communication service that validates requests, resolves approved senders, and orchestrates the
/// send lifecycle (Dataverse tracking record, SPE archival, enrichment). Channel-specific transmit and
/// archival are delegated to the channel seams (ADR-045 rule 4) via <see cref="CommunicationChannelDispatcher"/>,
/// so this orchestrator is free of provider (Microsoft.Graph) types — a future channel is added by
/// registering a new sender/archiver, with no change here (NFR-04).
/// </summary>
public sealed class CommunicationService : ICommunicationEnvelopeReader
{
    private readonly CommunicationChannelDispatcher _channelDispatcher;
    private readonly ApprovedSenderValidator _senderValidator;
    private readonly ICommunicationDataverseService _communicationService;
    private readonly IGenericEntityService _genericEntityService;
    private readonly RegardingDisplayReader _regardingDisplay;
    private readonly IDocumentDataverseService _documentService;
    // SpeFileStore is Scoped; this service is a Singleton (consumed by singleton callers such as
    // RegistrationEmailService / DemoProvisioningService), so it is resolved per-operation from
    // _scopeFactory at each SPE use-site (dotnet-10-upgrade task 020, R9) rather than captured on
    // the ctor. The scope spans the whole operation (incl. any downloaded-stream consumption), so a
    // fresh instance per unit of work is behavior-preserving.
    private readonly CommunicationAccountService _accountService;
    private readonly JobSubmissionService _jobSubmissionService;
    private readonly ICommunicationEnrichmentService _enrichmentService;
    private readonly IThreadResolver? _threadResolver;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IDirectThreadAccessService? _directThreadAccess;

    /// <summary>
    /// fm task 054 piece 3a: the one step after a message joins a thread (the grant, then the Direct owner team for a Direct
    /// message filed under nothing), and the pre-send check of a 1:1 message. Optional so existing unit constructions keep
    /// compiling (they keep the bare grant); production DI always supplies it.
    /// </summary>
    private readonly Access.DirectMessageOwnerStep? _directMessageOwnerStep;

    /// <summary>#4211: the Direct message owner team lookup the pair-send recheck asks whether a message its sender cannot read is
    /// owned by that team (then the share job repairs it). Without it no message is taken as Direct-owned.</summary>
    private readonly Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeam? _directMessageOwnerTeam;
    // Task 054: the strict POA share read the respond path's Direct participant stamp decides from; null stamps nothing.
    private readonly Sprk.Bff.Api.Services.Access.IDataverseRecordShareService? _recordShares;
    // Task 054a piece 2b: the internal-user email read (the A9 licensed-user read) the outbound Direct pair routing maps its one
    // address with; null routes nothing (today's resolver path).
    private readonly Sprk.Bff.Api.Infrastructure.ExternalAccess.IContactIdentityStore? _contactIdentities;
    private readonly CommunicationParticipantIndexer? _participantIndexer;
    private readonly CommunicationArrivedProducer? _arrivedProducer;
    // FR-A1 (task 010/012): the outbound tracking-footer signer + per-tenant gate. Optional/null-tolerant so
    // the existing bare test constructions keep compiling; production DI supplies both (registered in
    // CommunicationModule). Null → no footer is injected (best-effort, NFR-04).
    private readonly ITrackingTokenSigner? _trackingTokenSigner;
    private readonly TrackingFooterGate? _trackingFooterGate;
    private readonly CommunicationOptions _options;

    /// <summary>Step timings (bff-performance-r1 task 004, FR-08). Optional so existing unit constructions keep compiling; production DI supplies it.</summary>
    private readonly Sprk.Bff.Api.Telemetry.CommunicationTelemetry? _telemetry;

    /// <summary>The <c>route</c> tag of the send's inline stage timings.</summary>
    internal const string SendRoute = "communication-send";
    private readonly ILogger<CommunicationService> _logger;

    /// <param name="threadResolver">
    /// Direction-symmetric thread resolver (task 040 / FR-06) — optional so existing unit constructions that
    /// predate it keep compiling; production DI always supplies it. Invoked best-effort on send to join a
    /// reply's parent thread (email ancestry) or create a fresh thread (NFR-02, non-fatal).
    /// </param>
    /// <param name="scopeFactory">
    /// Scope factory used to reach Scoped services (<see cref="IIdempotencyService"/>, SPE access) from this Singleton service
    /// (the codebase's canonical Singleton→Scoped bridge). (The ACS echo-dedup mark it once served on the Message path was removed, r4 task 023.)
    /// Optional so existing unit constructions keep compiling; production DI always supplies it.
    /// </param>
    /// <param name="directThreadAccess">
    /// Direct 1:1 thread access mechanics (task 043 / FR-09) — invoked best-effort right after an outbound
    /// MESSAGE persists into a Direct-topology thread, to grant that ONE message Read access to the thread's
    /// explicit participants (the CRITICAL RISK task 043 closes: <c>sprk_communication</c> is User-level and
    /// every row is owned by the app-only identity, so without this grant neither participant can read a
    /// Direct-thread message via the impersonated read, task 050). No-op for a non-Direct thread. Optional so
    /// existing unit constructions keep compiling; production DI always supplies it.
    /// </param>
    /// <param name="participantIndexer">
    /// Participant-index writer (task 050 / FR-08 / ADR-048) — invoked best-effort after a message persists to
    /// write the (message × person/address × role) <c>sprk_communicationparticipant</c> rows the <c>participant=</c>
    /// facet (task 051) reads. Optional so existing unit constructions keep compiling; production DI always supplies
    /// it. Best-effort / non-fatal + idempotent (it never throws) — a junction-write failure never fails the send.
    /// </param>
    /// <summary>FR-26 core-ancestor derivation for the outbound communication write path (task 052).</summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver _coreAncestors;

    /// <summary>#4948: the shared step after a <c>sprk_communication</c> create. Optional so existing unit constructions keep compiling;
    /// production DI always supplies it (<c>CommunicationAfterCreateStepRegistrationTests</c>).</summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? _restamp;

    /// <summary>
    /// unified-access-control-r2 task 146 (C10 part 2): who owns a communication this service records and the
    /// documents / attachment rows it creates under one. A FILED communication is owned by its parents' team (the
    /// named Secure team when any is secure); an UNFILED Message is owned by the Direct message owner team
    /// (<see cref="Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.DirectMessageTeam"/>), any other unfiled one keeps its
    /// creator (escalation E1 — <see cref="Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.KeepCreator"/>), and its content
    /// rows follow it.
    /// </summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;

    public CommunicationService(
        CommunicationChannelDispatcher channelDispatcher,
        ApprovedSenderValidator senderValidator,
        ICommunicationDataverseService communicationService,
        IGenericEntityService genericEntityService,
        IDocumentDataverseService documentService,
        CommunicationAccountService accountService,
        JobSubmissionService jobSubmissionService,
        ICommunicationEnrichmentService enrichmentService,
        IOptions<CommunicationOptions> options,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver coreAncestors,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<CommunicationService> logger,
        IThreadResolver? threadResolver = null,
        IServiceScopeFactory? scopeFactory = null,
        IDirectThreadAccessService? directThreadAccess = null,
        CommunicationParticipantIndexer? participantIndexer = null,
        CommunicationArrivedProducer? arrivedProducer = null,
        ITrackingTokenSigner? trackingTokenSigner = null,
        TrackingFooterGate? trackingFooterGate = null,
        Sprk.Bff.Api.Services.Access.IDataverseRecordShareService? recordShares = null,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.IContactIdentityStore? contactIdentities = null,
        Access.DirectMessageOwnerStep? directMessageOwnerStep = null,
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry? telemetry = null,
        Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeam? directMessageOwnerTeam = null,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? restamp = null)
    {
        _restamp = restamp;
        _directMessageOwnerTeam = directMessageOwnerTeam;
        _recordShares = recordShares;
        _contactIdentities = contactIdentities;
        _directMessageOwnerStep = directMessageOwnerStep;
        _telemetry = telemetry;
        _channelDispatcher = channelDispatcher;
        _senderValidator = senderValidator;
        _communicationService = communicationService;
        _genericEntityService = genericEntityService;
        _regardingDisplay = new RegardingDisplayReader(communicationService, genericEntityService, logger);
        _documentService = documentService;
        _accountService = accountService;
        _jobSubmissionService = jobSubmissionService;
        _enrichmentService = enrichmentService;
        _coreAncestors = coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _threadResolver = threadResolver;
        _scopeFactory = scopeFactory;
        _directThreadAccess = directThreadAccess;
        _participantIndexer = participantIndexer;
        _arrivedProducer = arrivedProducer;
        _trackingTokenSigner = trackingTokenSigner;
        _trackingFooterGate = trackingFooterGate;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// FR-A1 (task 012): returns <paramref name="request"/> with the transparent, HMAC-signed tracking footer
    /// appended to its <see cref="SendCommunicationRequest.Body"/> — but ONLY when the tracking footer is
    /// enabled for the tenant AND the request regards a record AND a signed token is produced. Otherwise
    /// returns the request unchanged. Best-effort / non-fatal (NFR-04 / ADR-045): ANY failure logs and returns
    /// the ORIGINAL request, so footer injection NEVER fails the send. Called by BOTH email send branches
    /// (shared-mailbox + OBO/user) so the footer logic is not forked; the returned request is used for the SEND
    /// only — the persisted Dataverse record keeps the original body.
    /// </summary>
    /// <remarks>
    /// The tenant key is <c>null</c> on single-org deployments (consistent with <c>AutoFileGate</c> /
    /// <c>AssociationContext.TenantKey</c>); the gate + signer then resolve the global config + secret. The
    /// footer is rendered to match <see cref="SendCommunicationRequest.BodyFormat"/> (this DTO carries a single
    /// body + format, not separate HTML/text fields) — a small, muted but visible <c>&lt;p&gt;</c> under a faint
    /// divider for HTML (<see cref="HtmlFooterStyle"/>), a plain <c>---</c> block for text — so it stays
    /// TRANSPARENT (ADR-028: no hidden/invisible markup) and is quoted back on reply for the
    /// <c>TrackingTokenRung</c> (task 013), which reads the token from the text, not from the markup.
    /// </remarks>
    /// <summary>
    /// Inline style of the HTML tracking footer (owner feedback 2026-12-03, spaarkeai-mcp-bff-api-r2 task 049: the
    /// full-size footer under a full-width rule was confusing and took a lot of space). Small grey text under a faint
    /// top border: still visible (never <c>display:none</c>, which ADR-028's transparent disclosure forbids and which
    /// some clients drop on reply, losing the token), but out of the way. Inline because mail clients ignore
    /// <c>&lt;style&gt;</c> blocks; long tokens may wrap anywhere.
    /// </summary>
    internal const string HtmlFooterStyle =
        "margin:16px 0 0;padding-top:4px;border-top:1px solid #e0e0e0;font-size:8pt;line-height:1.3;color:#8a8a8a;overflow-wrap:anywhere;word-break:break-all;";

    private async Task<SendCommunicationRequest> ApplyTrackingFooterAsync(
        SendCommunicationRequest request, string correlationId, CancellationToken ct)
    {
        // Guard: helpers absent (bare test ctor) → no footer.
        if (_trackingFooterGate is null || _trackingTokenSigner is null)
            return request;

        try
        {
            const string? tenantKey = null; // single-org; multi-tenant would thread a real key here.
            var settings = _trackingFooterGate.Resolve(tenantKey);
            if (!settings.Enabled)
                return request;

            // Primary regarding = the first caller-supplied association (mirrors ExplicitReferenceRung's
            // authoritative regarding). No regarding record → nothing to reference → no footer.
            var regarding = request.Associations?
                .FirstOrDefault(a => a is not null && !string.IsNullOrWhiteSpace(a.EntityType) && a.EntityId != Guid.Empty);
            if (regarding is null)
                return request;

            var token = await _trackingTokenSigner
                .SignAsync(regarding.EntityType, regarding.EntityId, tenantKey, DateTimeOffset.UtcNow, ct)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(token))
            {
                // Enabled but no token (signing key unconfigured/unavailable) → omit the footer rather than
                // stamp an unverifiable disclosure. Non-fatal (NFR-04); logged so ops can diagnose the config.
                _logger.LogWarning(
                    "Tracking footer enabled but no signed token was produced (signing key unavailable); sending without footer | CorrelationId: {CorrelationId}",
                    correlationId);
                return request;
            }

            var recordRef = !string.IsNullOrWhiteSpace(regarding.EntityName)
                ? regarding.EntityName!
                : "a Spaarke record"; // never the logical name or the id

            var footerText = settings.MessageTemplate
                .Replace("{record-ref}", recordRef, StringComparison.Ordinal)
                .Replace("{signed-token}", token, StringComparison.Ordinal);

            var body = request.BodyFormat == BodyFormat.HTML
                ? $"{request.Body}\n<p style=\"{HtmlFooterStyle}\">{System.Net.WebUtility.HtmlEncode(footerText)}</p>"
                : $"{request.Body}\n\n---\n{footerText}";

            return request with { Body = body };
        }
        catch (Exception ex)
        {
            // NFR-04 / ADR-045: footer injection NEVER fails the send.
            _logger.LogWarning(ex,
                "Tracking footer injection failed (non-fatal); sending without footer | CorrelationId: {CorrelationId}",
                correlationId);
            return request;
        }
    }

    /// <summary>
    /// The <see cref="ServerSendMarker"/> header value for a server-only send with attachments (ebilling-r1 task 151c-1a, D2 b), or null: no
    /// server-only options, no attachments, no signer, no signing key, or a signing fault (logged; the send is not failed for it).
    /// </summary>
    private async Task<string?> SignServerSendMarkerAsync(SendCommunicationRequest request, string correlationId, CancellationToken ct)
    {
        if (request.ServerSend is not { Attachments.Count: > 0 } serverSend || _trackingTokenSigner is null)
        {
            return null;
        }

        try
        {
            return await ServerSendMarker.SignAsync(
                _trackingTokenSigner,
                serverSend.Attachments.Select(a => ((string?)a.Name, (byte[]?)a.Content)),
                serverSend.OwnerFollows?.RecordId ?? Guid.Empty,
                DateTimeOffset.UtcNow,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Server-send marker could not be signed; sending without it | CorrelationId: {CorrelationId}", correlationId);
            return null;
        }
    }

    /// <summary>
    /// Archives an EXISTING communication on demand (task 044 — the "Save to SharePoint" action).
    /// Reuses the same archival path as send/receive: generates the <c>.eml</c> via the channel
    /// archiver seam, uploads it to SPE, and creates the archive <c>sprk_document</c> plus a
    /// <c>sprk_document</c> for each attachment that does not already have one. Reconstructs the
    /// <see cref="SendCommunicationRequest"/>/<see cref="SendCommunicationResponse"/> from the stored
    /// record (there is no live Graph message on this path).
    ///
    /// Idempotent: if an email-archive Document already exists for this communication (the auto-archival
    /// created it on send/receive), returns <see cref="ArchiveCommunicationResult.AlreadyArchived"/> = true
    /// without creating duplicates. Attachment Documents are only created for attachments that lack one.
    /// </summary>
    /// <param name="requestedBy">Task 146 c1-r1: the caller asking for the archive, recorded on the documents it creates.</param>
    /// <param name="archiveLockOwner">ISS-010 part E (Q3): who holds the archive lock (the job id, or the request's trace id); a new id when null.</param>
    /// <param name="archiveSentAttachments">bff-performance-r1 task 020: null for the on-demand archive (unchanged). Set by the
    /// <c>CommunicationPostSend</c> job archiving a SENT email, so its output is the send's inline archive: the .eml embeds the
    /// attachments the send transmitted (<paramref name="sentAttachments"/>), the on-demand attachment pass does not run, and
    /// <c>true</c> (the send asked for the archive, <c>ArchiveToSpe</c>) also saves each attachment as its own document after the
    /// .eml; <c>false</c> (the D-217 auto-archive of a filed send) creates the .eml alone.</param>
    /// <param name="sentAttachments">Task 020 review fix (owner decision #archive-pin), with <paramref name="archiveSentAttachments"/>
    /// only: the documents the send attached, in send order, each with the file version it sent. Exactly those versions are read
    /// again (app-only, through SpeFileStore); the attachment rows are not read. A recorded version that cannot be read is a 409
    /// <see cref="AttachmentVersionUnavailableCode"/> and nothing is archived.</param>
    /// <param name="ownerLookups">bff-performance-r1 task 010 (FR-06): the <c>CommunicationPostSend</c> job run's configuration cache
    /// (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache.ForJobRun"/>), read by the .eml's and the attachment copies'
    /// owner questions and share sync. <see langword="null"/> (the on-demand route): every question reads, as before.</param>
    public async Task<ArchiveCommunicationResult> ArchiveExistingAsync(
        Guid communicationId, CancellationToken ct, Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null,
        string? archiveLockOwner = null, bool? archiveSentAttachments = null,
        IReadOnlyList<CommunicationPostSendAttachment>? sentAttachments = null,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null)
    {
        // 1. Load the persisted communication.
        DataverseEntity record;
        try
        {
            record = await _genericEntityService.RetrieveAsync(
                "sprk_communication",
                communicationId,
                // ISS-010 part E (Q2): plus the body format and Bcc, so an outgoing row's .eml matches the one the send would have archived.
                // Task 158 round 5 (item 2): the documents' filing is NOT taken from this read: the create-time helper
                // (EmailDocumentFilingMirror.CreateFiling) reads the communication itself just before each create.
                new[] { "sprk_subject", "sprk_from", "sprk_to", "sprk_cc", "sprk_body", "sprk_communicationtype", "sprk_direction", "sprk_sentat", "sprk_graphmessageid", "statuscode", "sprk_bodyformat", "sprk_bcc" },
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Communication {CommunicationId} not found for archive", communicationId);
            throw new SdapProblemException(
                code: "COMMUNICATION_NOT_FOUND",
                title: "Communication not found",
                detail: $"Communication with ID '{communicationId}' does not exist.",
                statusCode: 404);
        }

        // 2. Archive any attachments that lack a Document — run INDEPENDENTLY of the .eml
        // gate so an attachment added after a prior archive is still picked up on a later
        // call (code-review W3/S5). Each created Document is linked back onto its attachment.
        // Task 020: not for a sent email archived by its post-send job — the send's inline archive never runs this pass.
        var (attachmentsCreated, attachmentsRefused) = archiveSentAttachments is null
            ? await ArchiveExistingAttachmentsAsync(communicationId, ct, requestedBy)
            : (0, 0);

        // 3. Idempotency for the .eml archive — already archived? Return the existing archive
        // Document (plus any newly-archived attachments above), no .eml duplicate.
        var existingArchiveId = await FindExistingArchiveDocumentAsync(communicationId, ct);
        if (existingArchiveId.HasValue)
        {
            _logger.LogInformation(
                "Communication {CommunicationId} .eml already archived (Document {DocumentId}); returning idempotently",
                communicationId, existingArchiveId);

            // Task 020 review fix: a redelivery of the post-send job after the .eml was archived still owes the copies a stopped run
            // did not make. Only the missing ones are created.
            if (archiveSentAttachments == true)
                await ArchiveSentAttachmentCopiesAsync(communicationId, sentAttachments ?? [], sent: null, requestedBy, ownerLookups);

            return new ArchiveCommunicationResult
            {
                CommunicationId = communicationId,
                ArchiveDocumentId = existingArchiveId,
                AlreadyArchived = true,
                AttachmentDocumentsCreated = attachmentsCreated,
                AttachmentsRefusedUnverified = attachmentsRefused,
            };
        }

        // ISS-010 part E (Q3): one .eml archive of a communication at a time (the CommunicationPostSend job and this on-demand route).
        // A held lock is a 409 archive_in_progress (the job retries it); without an answer from the lock's store the archive goes on, and the re-check before the
        // create below is the backstop. Once held, ask again: another archive may have finished between the check above and the lock.
        await using var archiveLock = await AcquireArchiveLockAsync(_scopeFactory, _logger, communicationId, archiveLockOwner, ct);
        if (archiveLock.Held && await FindExistingArchiveDocumentAsync(communicationId, ct) is { } archivedMeanwhile)
        {
            if (archiveSentAttachments == true)
                await ArchiveSentAttachmentCopiesAsync(communicationId, sentAttachments ?? [], sent: null, requestedBy, ownerLookups);

            return new ArchiveCommunicationResult
            {
                CommunicationId = communicationId,
                ArchiveDocumentId = archivedMeanwhile,
                AlreadyArchived = true,
                AttachmentDocumentsCreated = attachmentsCreated,
                AttachmentsRefusedUnverified = attachmentsRefused,
            };
        }

        // 4. Reconstruct the request/response the archiver expects from the stored record.
        var to = SplitRecipients(record.GetAttributeValue<string>("sprk_to"));
        var cc = SplitRecipients(record.GetAttributeValue<string>("sprk_cc"));
        var from = record.GetAttributeValue<string>("sprk_from") ?? string.Empty;
        var typeValue = record.GetAttributeValue<OptionSetValue>("sprk_communicationtype")?.Value ?? (int)CommunicationType.Email;
        var commType = Enum.IsDefined(typeof(CommunicationType), typeValue) ? (CommunicationType)typeValue : CommunicationType.Email;
        var sentAtDt = record.GetAttributeValue<DateTime?>("sprk_sentat");
        var sentAt = sentAtDt.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(sentAtDt.Value, DateTimeKind.Utc), TimeSpan.Zero)
            : DateTimeOffset.UtcNow;
        var statusValue = record.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? (int)CommunicationStatus.Draft;

        // Map communication direction (Incoming=100000000) → archive-Document email direction
        // (Received=100000000 / Sent=100000001) so an on-demand archive of an INBOUND email is
        // not mislabeled "Sent" (code-review W1). Default (no direction / outbound) → Sent.
        var directionValue = record.GetAttributeValue<OptionSetValue>("sprk_direction")?.Value;
        var emailDirection = directionValue == 100000000 ? 100000000 : 100000001;

        // ISS-010 part E (Q2, field-mapping-r1): an OUTGOING row's Bcc and body format as sent (both written on every send); HTML when
        // the format is unset. Bcc goes into the .eml only, never a log or a response. An incoming row is unchanged.
        var outgoing = directionValue == (int)CommunicationDirection.Outgoing;
        var bcc = outgoing ? SplitRecipients(record.GetAttributeValue<string>("sprk_bcc")) : [];
        var storedFormat = record.GetAttributeValue<OptionSetValue>("sprk_bodyformat")?.Value;
        var bodyFormat = outgoing && storedFormat is { } fmt && Enum.IsDefined(typeof(BodyFormat), fmt) ? (BodyFormat)fmt : BodyFormat.HTML;

        var request = new SendCommunicationRequest
        {
            To = to.Length > 0 ? to : new[] { string.Empty },
            Cc = cc.Length > 0 ? cc : null,
            Bcc = bcc.Length > 0 ? bcc : null,
            Subject = record.GetAttributeValue<string>("sprk_subject") ?? "(No Subject)",
            Body = record.GetAttributeValue<string>("sprk_body") ?? string.Empty,
            BodyFormat = bodyFormat,
            FromMailbox = string.IsNullOrEmpty(from) ? null : from,
            CommunicationType = commType,
        };
        var response = new SendCommunicationResponse
        {
            CommunicationId = communicationId,
            GraphMessageId = record.GetAttributeValue<string>("sprk_graphmessageid") ?? string.Empty,
            Status = Enum.IsDefined(typeof(CommunicationStatus), statusValue) ? (CommunicationStatus)statusValue : CommunicationStatus.Delivered,
            SentAt = sentAt,
            From = from,
        };

        // Task 020: a sent email's post-send job embeds the bytes the send transmitted, as the inline archive does (Review F1b). Review
        // fix (#archive-pin): exactly the documents and file versions the send recorded, in its order, read again app-only through
        // SpeFileStore (ADR-007) behind the same pointer check as the send's download; the attachment rows do not decide. A recorded
        // version that cannot be read is a 409 (the job bells at once); any other failed read is a fault (retried, then the bell).
        var sent = archiveSentAttachments is null ? null : await DownloadSentAttachmentsAsync(sentAttachments ?? [], communicationId, ct);

        // 5. Archive the .eml (reuses the same path as send-side archival; ADR-045 archiver seam),
        // stamping the correct direction on the archive Document.
        Guid archiveDocumentId;
        try
        {
            archiveDocumentId = await ArchiveToSpeAsync(
                request, response, communicationId, ct, emailDirection, requestedBy,
                sentAttachments: sent?.Attachments, sentSources: sent?.Sources, recheckBeforeCreate: true, ownerLookups: ownerLookups);
        }
        catch (Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException refused)
        {
            // Task 146: no owner for the archive document, so nothing was archived or written. A refusal with a stable
            // reason code (409), not the ARCHIVE_NOT_CONFIGURED 500 below — it derives from InvalidOperationException,
            // so this catch MUST stay first.
            throw new SdapProblemException(
                code: refused.RefusalCode,
                title: "Record owner unresolved",
                detail: refused.Message,
                statusCode: 409);
        }
        catch (InvalidOperationException ex)
        {
            // #3903: the exception text names configuration; it goes to the log only.
            _logger.LogError(ex, "Archival not configured | CommunicationId: {CommunicationId}", communicationId);
            throw new SdapProblemException(
                code: "ARCHIVE_NOT_CONFIGURED",
                title: "Archival not configured",
                detail: $"The email could not be archived because archival is not configured. Reference: communication {communicationId}.",
                statusCode: 500);
        }

        // 6. Enqueue Document Profile (AppOnlyDocumentAnalysis) for the on-demand archived .eml, at parity
        // with the outbound-send path (SendAsync) and the auto-inbound path (UAT #5). Best-effort/non-fatal —
        // EnqueueDocumentAnalysisAsync swallows and logs any failure internally.
        await EnqueueDocumentAnalysisAsync(archiveDocumentId, Guid.NewGuid().ToString(), ct);

        // Task 020: the send's ArchiveToSpe rule (review F1a). Only when the send asked for the archive, as inline: each attachment
        // is saved as its own new file and document. Best-effort, as inline, and on CancellationToken.None as inline (review fix F4):
        // once the .eml exists a host stop must not cut the copies short. A redelivery that finds the .eml archived creates only the
        // copies still missing (above).
        if (archiveSentAttachments == true)
            await ArchiveSentAttachmentCopiesAsync(communicationId, sentAttachments ?? [], sent, requestedBy, ownerLookups);

        return new ArchiveCommunicationResult
        {
            CommunicationId = communicationId,
            ArchiveDocumentId = archiveDocumentId,
            AlreadyArchived = false,
            AttachmentDocumentsCreated = attachmentsCreated,
            AttachmentsRefusedUnverified = attachmentsRefused,
        };
    }

    /// <summary>Split a Dataverse recipient string (";"- or ","-separated) into trimmed, non-empty addresses.</summary>
    internal static string[] SplitRecipients(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Reconstructs the channel-neutral <see cref="NormalizedMessage"/> envelope + <see cref="AssociationContext"/>
    /// from a STORED <c>sprk_communication</c> record (task 074, Path C — the on-demand suggestion path). Reuses
    /// the same record-read + <see cref="SplitRecipients"/> plumbing as <see cref="ArchiveExistingAsync"/>; there
    /// is no live Graph message here. <b>Read-only</b> — never writes. Throws <see cref="SdapProblemException"/>
    /// (404) when the record does not exist (mirrors the archive/status not-found mapping).
    /// </summary>
    /// <param name="communicationId">The <c>sprk_communication</c> record to reconstruct from.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<(NormalizedMessage Message, AssociationContext Context)> ReconstructEnvelopeAsync(
        Guid communicationId, CancellationToken ct)
    {
        DataverseEntity record;
        try
        {
            // Only columns that exist on sprk_communication (verified against IncomingCommunicationProcessor
            // + CreateDataverseRecord*). sprk_conversationid is NOT persisted yet (see ThreadContinuityRung),
            // and there is no sprk_references column — so thread continuity re-evaluates via In-Reply-To /
            // Internet-Message-Id only, exactly as the inbound path stamped them.
            record = await _genericEntityService.RetrieveAsync(
                "sprk_communication",
                communicationId,
                new[]
                {
                    "sprk_subject", "sprk_from", "sprk_to", "sprk_cc", "sprk_body", "sprk_bodyformat",
                    "sprk_communicationtype", "sprk_direction", "sprk_sentat",
                    "sprk_internetmessageid", "sprk_inreplyto", "sprk_graphmessageid",
                },
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Communication {CommunicationId} not found for suggestion", communicationId);
            throw new SdapProblemException(
                code: "COMMUNICATION_NOT_FOUND",
                title: "Communication not found",
                detail: $"Communication with ID '{communicationId}' does not exist.",
                statusCode: 404);
        }

        var to = SplitRecipients(record.GetAttributeValue<string>("sprk_to"));
        var cc = SplitRecipients(record.GetAttributeValue<string>("sprk_cc"));

        // Direction: Outgoing when explicitly stamped outbound; otherwise Incoming (the engine decision is
        // direction-symmetric — direction is recorded in provenance, not branched on).
        var directionValue = record.GetAttributeValue<OptionSetValue>("sprk_direction")?.Value;
        var direction = directionValue == (int)CommunicationDirection.Outgoing
            ? CommunicationDirection.Outgoing
            : CommunicationDirection.Incoming;

        var body = record.GetAttributeValue<string>("sprk_body");
        var isHtml = record.GetAttributeValue<OptionSetValue>("sprk_bodyformat")?.Value == (int)BodyFormat.HTML;

        var sentAtDt = record.GetAttributeValue<DateTime?>("sprk_sentat");
        var sentAt = sentAtDt.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(sentAtDt.Value, DateTimeKind.Utc), TimeSpan.Zero)
            : (DateTimeOffset?)null;

        var message = new NormalizedMessage
        {
            Direction = direction,
            From = record.GetAttributeValue<string>("sprk_from"),
            To = to,
            Cc = cc,
            Subject = record.GetAttributeValue<string>("sprk_subject"),
            // #4448: the readers of the text (approvals, enrichment, association rungs) read BodyText only; same conversion as capture.
            BodyText = isHtml ? GraphMessageNormalizer.HtmlToPlainText(body) : body,
            BodyHtml = isHtml ? body : null,
            InternetMessageId = record.GetAttributeValue<string>("sprk_internetmessageid"),
            InReplyTo = record.GetAttributeValue<string>("sprk_inreplyto"),
            SentAt = sentAt,
        };

        // Mirror IncomingCommunicationProcessor's AssociationContext construction. On this stored-record path
        // there is no live mailbox account or tenant key to hand the engine, so both are left null (Account is
        // unused by the deterministic rungs; a null TenantKey ⇒ the global auto-file kill-switch applies).
        var context = new AssociationContext();

        return (message, context);
    }

    /// <summary>
    /// #3261: the enabled systemuser of an Entra object id, or null — the same oid → systemuserid resolution the send uses
    /// (an enabled user only, #1576). The CommunicationPostSend job's archive bell calls it when the send could not resolve its
    /// sender (a shared-mailbox send whose lookup failed), so the person who sent the email is still told it was not filed.
    /// </summary>
    internal Task<Guid?> FindEnabledSystemUserAsync(Guid objectId, CancellationToken ct) =>
        _communicationService.QuerySystemUserByAzureAdOidAsync(objectId.ToString("D"), ct);

    /// <summary>
    /// Returns the id of an existing email-archive <c>sprk_document</c> for the communication, or null.
    /// Used for idempotent on-demand archival (task 044), and by the CommunicationPostSend job after a 409 archive_in_progress
    /// (ISS-010 part E run 3: the archive that held the lock may have finished).
    /// </summary>
    internal async Task<Guid?> FindExistingArchiveDocumentAsync(Guid communicationId, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet("sprk_documentid"),
            TopCount = 1,
            Criteria =
            {
                Conditions =
                {
                    // The archive document links back through sprk_relatedcommunication (the column the create below writes).
                    // sprk_document has no sprk_communication column; filtering on it made every archive answer 500.
                    new ConditionExpression("sprk_relatedcommunication", ConditionOperator.Equal, communicationId),
                    new ConditionExpression("sprk_isemailarchive", ConditionOperator.Equal, true),
                },
            },
        };

        var result = await _genericEntityService.RetrieveMultipleAsync(query, ct);
        return result.Entities.Count > 0 ? result.Entities[0].Id : null;
    }

    /// <summary>
    /// The reason code of an attachment the on-demand archive refused because its item could not be verified as one the
    /// archive wrote for this communication (#2246). Logged per refusal and counted in
    /// <see cref="ArchiveCommunicationResult.AttachmentsRefusedUnverified"/>.
    /// </summary>
    public const string AttachmentItemUnverifiedCode = "sdap.communication.attachment_item_unverified";

    /// <summary>
    /// The reason code of an attachment the on-demand archive refused because a <c>sprk_document</c> already names its item
    /// in <c>sprk_graphitemid</c> (PR #2248 fix round 1, K3): two documents on one file means deleting either one deletes the
    /// file under the other. Logged per refusal and counted, like <see cref="AttachmentItemUnverifiedCode"/>, in
    /// <see cref="ArchiveCommunicationResult.AttachmentsRefusedUnverified"/>.
    /// </summary>
    public const string AttachmentItemAlreadyBoundCode = "sdap.communication.attachment_item_already_bound";

    /// <summary>
    /// Creates a <c>sprk_document</c> for each attachment of the communication that lacks one (has an SPE
    /// item id but no linked document), using the attachment's OWN drive id (code-review W2), links the
    /// created Document back onto the attachment so a later archive skips it (idempotency, code-review W3),
    /// and enqueues AI analysis for parity with the send path. Returns the number archived and the number refused
    /// because the item was not verified (#2246). Per-attachment failures are non-fatal.
    /// </summary>
    /// <remarks>
    /// <b>#2246: the item is verified before a document is bound to it.</b> The row's <c>sprk_graphitemid</c> /
    /// <c>sprk_graphdriveid</c> are columns a user with Write on the row, or an app-only generic writer, can set, so they
    /// are not evidence that the item belongs to this communication. Copying them unverified into the new document's
    /// pointer AND its field-secured bound copy would launder a foreign item through the binding check. Each item is
    /// therefore checked against server-trusted facts (Graph's own record of the item, read app-only, and the
    /// communication's derived container) by <see cref="RecordContainerResolver.CommunicationAttachmentItemRefusalAsync"/>,
    /// which states what the check proves. An item a <c>sprk_document</c> already names is refused too
    /// (<see cref="AttachmentItemAlreadyBoundCode"/>): a second document on the same file would delete it from under the
    /// first. A refusal, including a failed verification or lookup read, creates nothing, is logged with its code, and is
    /// counted: never a silent success. The communication's container is derived once per call, on the first candidate.
    /// The caller's cancellation stops the loop; any other per-attachment fault is non-fatal.
    /// <para>
    /// Fix round 2: the row's ids are trimmed once and only the trimmed values are used. A document this archive created
    /// whose link-back failed is linked on the next archive, not refused (see <c>ItemAlreadyBoundAsync</c>), and the
    /// link-back after a create is not cancellable by the caller.
    /// </para>
    /// </remarks>
    private async Task<(int Created, int RefusedUnverified)> ArchiveExistingAttachmentsAsync(
        Guid communicationId, CancellationToken ct, Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null)
    {
        var query = new QueryExpression("sprk_communicationattachment")
        {
            ColumnSet = new ColumnSet("sprk_name", "sprk_graphitemid", "sprk_graphdriveid", "sprk_document"),
            Criteria =
            {
                Conditions = { new ConditionExpression("sprk_communication", ConditionOperator.Equal, communicationId) },
            },
        };

        var attachments = await _genericEntityService.RetrieveMultipleAsync(query, ct);
        var correlationId = Guid.NewGuid().ToString();
        var created = 0;
        var refusedUnverified = 0;

        // Task 146: attachment documents are owned like their communication. A refusal creates none of them (logged;
        // the .eml archive below refuses the same way and that is what the caller reports).
        var docOwner = attachments.Entities.Count == 0
            ? Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Unchanged("no attachments")
            : await ResolveContentOwnerAsync(communicationId, ct, requestedBy);
        if (docOwner.IsRefused)
        {
            _logger.LogWarning(
                "On-demand attachment documents NOT created for communication {CommunicationId}: {Reason} ({Code}) (task 146)",
                communicationId, docOwner.Reason, docOwner.RefusalCode);
            return (0, 0);
        }

        // #2246: the item verifier is task 166's resolver (Scoped, so resolved per operation, R9). When none is available
        // every candidate is refused below (fail closed), never archived unverified.
        using var verifyScope = attachments.Entities.Count == 0 ? null : _scopeFactory?.CreateScope();
        var itemVerifier = verifyScope?.ServiceProvider.GetService<RecordContainerResolver>();

        // Fix round 1 (K4): the communication's container is the same for every attachment. It is derived once, on the
        // first candidate, so a call with nothing to archive reads nothing.
        DocumentContainerDerivation? communicationContainer = null;

        // Fix round 2: the documents an attachment row of this communication already links to (loaded, or linked by this
        // call). A partial archive is repaired only onto a document no row links to, so a sibling row re-pointed at an
        // archived item is still refused, not linked to its sibling's document.
        var linkedDocuments = attachments.Entities
            .Select(a => a.GetAttributeValue<EntityReference>("sprk_document")?.Id)
            .OfType<Guid>()
            .ToHashSet();

        foreach (var att in attachments.Entities)
        {
            // Skip attachments that already have a Document, or that were never uploaded to SPE.
            if (att.GetAttributeValue<EntityReference>("sprk_document") is not null) continue;
            var rawItemId = att.GetAttributeValue<string>("sprk_graphitemid");
            if (string.IsNullOrEmpty(rawItemId)) continue;

            // Fix round 2 (F1): the ids are normalised ONCE, trimmed, and only these values are used below: the
            // verification, the already-bound lookup, the new document's pointer, its bound copy and its drive. The
            // verifier compares trimmed ids, so a padded raw id would pass verification on X yet miss the lookup on X.
            var itemId = rawItemId.Trim();

            // Prefer the attachment's own drive id; fall back to the archive container.
            var driveId = att.GetAttributeValue<string>("sprk_graphdriveid")?.Trim();
            if (string.IsNullOrEmpty(driveId)) driveId = _options.ArchiveContainerId?.Trim();
            if (string.IsNullOrEmpty(driveId)) continue;

            var fileName = att.GetAttributeValue<string>("sprk_name") ?? "Attachment";

            try
            {
                // #2246: verify the item BEFORE binding a document to it (see remarks). A failed read refuses.
                string? refusal;
                if (itemId.Length == 0)
                {
                    // Fix round 2 (F1): a row whose item id is only whitespace names no item; it is refused, not skipped.
                    refusal = "the item id is blank";
                }
                else if (itemVerifier is null)
                {
                    refusal = "no item verifier is available";
                }
                else
                {
                    communicationContainer ??= await itemVerifier.DeriveCommunicationContainersAsync(communicationId, ct);
                    refusal = await itemVerifier.CommunicationAttachmentItemRefusalAsync(
                        communicationId, communicationContainer, driveId, itemId, ct);
                }

                var refusalCode = AttachmentItemUnverifiedCode;
                if (refusal is null)
                {
                    // Fix round 1 (K3): never a second document on a file another document already names.
                    Guid? repairDocumentId;
                    (refusal, repairDocumentId) = await ItemAlreadyBoundAsync(
                        _genericEntityService, _logger, communicationId, itemId, linkedDocuments, ct);
                    refusalCode = AttachmentItemAlreadyBoundCode;

                    if (repairDocumentId is Guid repairId)
                    {
                        // Fix round 2 (F1): an earlier archive created this row's document but did not link it back. Link
                        // it now and count it as archived; nothing new is created.
                        await _genericEntityService.UpdateAsync(
                            "sprk_communicationattachment",
                            att.Id,
                            new Dictionary<string, object> { ["sprk_document"] = new EntityReference("sprk_document", repairId) },
                            ct);
                        linkedDocuments.Add(repairId);
                        created++;
                        _logger.LogInformation(
                            "Attachment {AttachmentId} of communication {CommunicationId} linked to its existing document {DocumentId} (an earlier archive did not link it back)",
                            att.Id, communicationId, repairId);

                        // The earlier archive stopped before its enqueue, so the document was never profiled. The job's
                        // idempotency key (AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey) makes a second enqueue a no-op if one did run. Not
                        // cancellable by the caller: the row is linked now, so no later archive would repair a lost enqueue.
                        await EnqueueDocumentAnalysisAsync(repairId, correlationId, CancellationToken.None);
                        continue;
                    }
                }

                if (refusal is not null)
                {
                    refusedUnverified++;
                    _logger.LogWarning(
                        "Attachment {AttachmentId} of communication {CommunicationId} NOT archived: {Reason} ({Code}) | Drive: {DriveId}, Item: {ItemId}",
                        att.Id, communicationId, refusal, refusalCode, driveId, itemId);
                    continue;
                }

                var attachmentDoc = new DataverseEntity("sprk_document")
                {
                    ["sprk_documentname"] = TruncateTo(fileName, 200),
                    ["sprk_filename"] = fileName, // AI analyzer reads this for file type detection
                    ["sprk_documenttype"] = new OptionSetValue(100000006), // Email
                    ["sprk_sourcetype"] = new OptionSetValue(659490004), // Email Attachment
                    ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
                    ["sprk_graphitemid"] = itemId,
                    [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = itemId, // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
                    ["sprk_graphdriveid"] = driveId,
                };
                ApplyContentOwner(attachmentDoc, docOwner); // task 146

                // Task 158 round 4a (uac-r2 create-path conditions): filed like its communication when that is a Resolved email —
                // its filing, owner and Access Permission in this one create (EmailDocumentFilingMirror.CreateFiling).
                var documentId = (await CreateEmailDocumentAsync(attachmentDoc, communicationId, requestedBy, ct))
                    .DocumentId;

                // Link the Document back onto the attachment so a later archive skips it (W3). Fix round 2 (F1): once the
                // document exists the link-back is not cancellable by the caller, so a cancellation cannot orphan it; the
                // caller's cancellation is still observed by the next attachment.
                await _genericEntityService.UpdateAsync(
                    "sprk_communicationattachment",
                    att.Id,
                    new Dictionary<string, object> { ["sprk_document"] = new EntityReference("sprk_document", documentId) },
                    CancellationToken.None);
                linkedDocuments.Add(documentId);

                // Enqueue AI analysis (parity with the send-side attachment archival). Not cancellable by the caller, for
                // the reason the link-back is not: the row is linked, so no later archive would enqueue it.
                await EnqueueDocumentAnalysisAsync(documentId, correlationId, CancellationToken.None);
                created++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Fix round 1 (K4): the CALLER's cancellation is not a per-attachment failure. It propagates and stops the
                // loop; anything else (including a timeout the caller did not ask for) stays non-fatal.
                _logger.LogWarning(
                    ex,
                    "Failed to archive attachment '{FileName}' for communication {CommunicationId} (non-fatal)",
                    fileName, communicationId);
            }
        }

        if (refusedUnverified > 0)
        {
            _logger.LogWarning(
                "On-demand archive of communication {CommunicationId}: {Refused} attachment(s) refused ({Code} / {AlreadyBoundCode}); {Created} archived",
                communicationId, refusedUnverified, AttachmentItemUnverifiedCode, AttachmentItemAlreadyBoundCode, created);
        }

        return (created, refusedUnverified);
    }

    /// <summary>
    /// PR #2248 fix round 1 (K3): does a <c>sprk_document</c> already name <paramref name="itemId"/> in
    /// <c>sprk_graphitemid</c>, or (fix round 2, K) in its field-secured bound copy <c>sprk_graphitemidbound</c>? Neither a
    /// refusal nor a repair when none does. A plain column query, not the <c>sprk_graphitemid_uk</c> alternate key, so it
    /// still answers when that key is not Active or the value is already duplicated (the reason
    /// <c>ComposeRecordResolution</c> falls back to a column query).
    /// <para>
    /// Fix round 2 (F1): a partial archive is repaired, not refused. When exactly one document matches and it is this
    /// row's own unlinked attachment document (related to <paramref name="communicationId"/>, Active, source type Email Attachment,
    /// pointer and bound copy both equal to the item, and no attachment row of the communication links to it), its id is
    /// returned for the row to be linked to. The source-type condition keeps a row pointed at the <c>.eml</c> from being
    /// linked to the <c>.eml</c> document. Any other match refuses.
    /// </para>
    /// Fail closed: a lookup fault refuses; the caller's cancellation propagates. Static, so the mailbox capture asks the same
    /// question before it creates the row of an item an earlier run uploaded (#2625).
    /// </summary>
    internal static async Task<(string? Refusal, Guid? RepairDocumentId)> ItemAlreadyBoundAsync(
        IGenericEntityService entities, ILogger logger, Guid communicationId, string itemId, IReadOnlySet<Guid> linkedDocuments,
        CancellationToken ct)
    {
        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet(
                "sprk_documentid",
                "sprk_graphitemid",
                Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn,
                "sprk_relatedcommunication",
                "sprk_sourcetype",
                "statecode"),
            // The normalised (trimmed) item id: sprk_graphitemid is an opaque SPE drive-item id (a string), matched
            // exactly. Fix round 2 (K): the bound copy too, so a document whose pointer was re-pointed but whose bound
            // copy still names the item is caught.
            Criteria = new FilterExpression(LogicalOperator.Or)
            {
                Conditions =
                {
                    new ConditionExpression("sprk_graphitemid", ConditionOperator.Equal, itemId),
                    new ConditionExpression(
                        Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn, ConditionOperator.Equal, itemId),
                },
            },
            // Two, so that "exactly one match" is known.
            TopCount = 2,
        };

        try
        {
            var bound = await entities.RetrieveMultipleAsync(query, ct);
            if (bound.Entities.Count == 0)
            {
                return (null, null);
            }

            if (bound.Entities.Count == 1)
            {
                var existing = bound.Entities[0];
                var isThisRowsUnlinkedAttachmentDocument =
                    existing.GetAttributeValue<EntityReference>("sprk_relatedcommunication")?.Id == communicationId
                    && existing.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 // Active: never re-link a deactivated document
                    && existing.GetAttributeValue<OptionSetValue>("sprk_sourcetype")?.Value == 659490004 // Email Attachment
                    && string.Equals(existing.GetAttributeValue<string>("sprk_graphitemid"), itemId, StringComparison.Ordinal)
                    && string.Equals(
                        existing.GetAttributeValue<string>(Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn),
                        itemId,
                        StringComparison.Ordinal)
                    && !linkedDocuments.Contains(existing.Id);
                if (isThisRowsUnlinkedAttachmentDocument)
                {
                    return (null, existing.Id);
                }
            }

            return (
                $"the item is already the file of document {bound.Entities[0].Id}; a second document on it would delete it from under the first",
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogInformation(ex, "Whether a document already names attachment item {ItemId} could not be read.", itemId);
            return ($"whether a document already names the item could not be read ({ex.GetType().Name})", null);
        }
    }

    /// <summary>
    /// Builds the normalized envelope (ADR-045 / FR-09) for an outbound send, so enrichment operates
    /// over <see cref="NormalizedMessage"/> — never a channel-specific type. Skeleton mapping for task 010;
    /// task 011 finalizes the envelope shape.
    /// </summary>
    private static NormalizedMessage BuildOutboundEnvelope(SendCommunicationRequest request, string fromEmail)
        => new()
        {
            Direction = CommunicationDirection.Outgoing,
            From = fromEmail,
            To = request.To ?? Array.Empty<string>(),
            Cc = request.Cc ?? Array.Empty<string>(),
            Subject = request.Subject,
            BodyText = request.BodyFormat == BodyFormat.PlainText ? request.Body : GraphMessageNormalizer.HtmlToPlainText(request.Body), // #4448
            BodyHtml = request.BodyFormat == BodyFormat.PlainText ? null : request.Body,
            // NOTE: reply-thread fields (InReplyTo/References/ConversationId) are left null here — the
            // FR-06 send-path reply-thread columns are not present on this worktree branch (see ESCALATION
            // E6). Task 011 finalizes the envelope; the Association Engine will populate thread rung (1) then.
            SentAt = DateTimeOffset.UtcNow,
        };

    /// <summary>
    /// Resolves the outbound EMAIL's thread and stamps <c>sprk_communicationthread</c>
    /// (task 040 / FR-06) — best-effort, non-fatal (NFR-02).
    /// <b>(1) Explicit target (FR-19)</b> — when <see cref="SendCommunicationRequest.ThreadId"/> is supplied
    /// (the "respond into the current thread" case), the lookup is stamped DIRECTLY to that thread via the SAME
    /// <see cref="AssignExplicitThreadAsync"/> helper the Message path uses (<c>ResolveOutboundMessageThreadAsync</c>),
    /// bypassing the find-or-create resolver below entirely — no new send path or assignment mechanism (ADR-045).
    /// <b>(2) Find-or-create</b> — otherwise (no <c>ThreadId</c>), behavior is UNCHANGED: a reply
    /// (<c>InReplyToMessageId</c> set) joins its parent's thread and a fresh email creates one; the thread anchors
    /// to the record's regarding (mapped at create time, ADR-024 reuse). Both paths MUST NOT fail the send.
    /// </summary>
    /// <param name="ownerLookups">bff-performance-r1 task 010 (FR-06): the post-send job run's configuration cache; <see langword="null"/>
    /// takes the send request's (<see cref="SendCommunicationRequest.OwnerConfigurationReads"/>, itself null off the send route).</param>
    /// <param name="senderMayNameRecord">#4934: <see cref="ThreadResolutionRequest.SenderMayNameRecord"/>.</param>
    internal async Task ResolveOutboundThreadAsync(
        Guid communicationId, SendCommunicationRequest request, string correlationId, CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null,
        Func<string, Guid, CancellationToken, Task<bool>>? senderMayNameRecord = null)
    {
        // (1) FR-19 explicit target: mirror the Message path — stamp the supplied thread directly and skip
        // find-or-create. AssignExplicitThreadAsync is self-contained best-effort / non-fatal (NFR-02): a stamp
        // failure never fails the already-sent + persisted email. Checked BEFORE the resolver-null guard so an
        // explicit ThreadId is honored even when no find-or-create resolver is wired (parity with the Message path).
        if (request.ThreadId.HasValue)
        {
            await AssignExplicitThreadAsync(communicationId, request.ThreadId.Value, correlationId, ct);
            return;
        }

        // (2) Find-or-create (unchanged pre-FR-19 behavior).
        if (_threadResolver is null)
            return;

        try
        {
            var envelope = new NormalizedMessage
            {
                Direction = CommunicationDirection.Outgoing,
                Subject = request.Subject,
                InReplyTo = string.IsNullOrWhiteSpace(request.InReplyToMessageId) ? null : request.InReplyToMessageId,
            };

            await _threadResolver.ResolveAndAssignThreadAsync(
                new ThreadResolutionRequest
                {
                    CommunicationId = communicationId,
                    ChannelType = request.CommunicationType,
                    Direction = CommunicationDirection.Outgoing,
                    Message = envelope,
                    // Ontology task 176 (D-216): the budget inquiry's new thread is created Private.
                    CreatePrivate = request.CreateThreadPrivate,
                    // Task 010 (FR-06): a new record thread's owner reads the send's or the job run's configuration cache.
                    OwnerLookups = ownerLookups ?? request.OwnerConfigurationReads,
                    SenderMayNameRecord = senderMayNameRecord,
                },
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Thread resolution failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                correlationId, communicationId);
        }
    }

    /// <summary>
    /// Outbound MESSAGE send path (ADR-045 rule 3; ADR-046 A1, messaging-communication-app-r4 task 022): Spaarke-native, "same pipeline,
    /// no send". Dispatches through the EXISTING <see cref="CommunicationChannelDispatcher"/> (NOT a forked send path) to the Message
    /// <see cref="Channels.ICommunicationChannelSender"/>, which transmits nothing: the message is delivered by persisting exactly ONE
    /// <c>sprk_communication</c> (type=Message, Direction=Outgoing). A failed create fails the send (503 <see cref="MessageNotSavedCode"/>);
    /// nothing was stored. Thread resolution (task 040) and enrichment are best-effort / non-fatal (NFR-02): a failure there never fails
    /// a persisted message, with one exception: a message its own sender could not read. An outbound send filed under no record that
    /// joined no thread (#4114, owner 2026-12-12), whose thread could not be stamped (#4212), or that its sender turns out not to be
    /// able to read (#4211) fails with the same 503 <see cref="MessageNotSavedCode"/> after what it stored is undone; one whose named
    /// thread refused it (#4318) with the 409 <see cref="ThreadRefusedMessageCode"/>. No token or admin capability is returned to the caller (NFR-04/NFR-05).
    /// </summary>
    private async Task<SendCommunicationResponse> SendMessageAsync(
        SendCommunicationRequest request,
        HttpContext? httpContext,
        string correlationId,
        CancellationToken ct)
    {
        // A message must carry content. Recipients and subject are optional for a Message (a thread may have no subject).
        // messaging-communication-app-r4 task 004 (FR-08): a named attachment is content, so an attachment-only message (empty
        // body) is accepted and stored with a generated body; an empty body with no attachment is still refused.
        if (string.IsNullOrWhiteSpace(request.Body) && request.AttachmentDocumentIds is not { Length: > 0 })
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: "Message body is required.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        // The sender is the authenticated user. A message has no shared-mailbox concept, so an authenticated user context is
        // required to identify the sending participant.
        if (httpContext is null)
        {
            throw new SdapProblemException(
                code: "OBO_CONTEXT_REQUIRED",
                title: "HttpContext Required",
                detail: "Sending a message requires an authenticated HttpContext to resolve the sending participant.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        var (senderParticipant, senderEmail, senderDisplayName) =
            await ResolveMessageSenderAsync(httpContext, correlationId, ct);

        // fm task 056b: a private message passes its gate here, before anything is sent: the thread is the caller's own 1:1 Direct
        // thread, then the sender's record checks in full, then the recipient's, then the reference columns. Any refusal throws
        // (400/403/409/503) and nothing is sent or written. Every other send skips this.
        var privateReference = request.PrivateContext is null
            ? null
            : await CheckPrivateMessageBeforeSendAsync(request, httpContext, senderParticipant.RecordId, correlationId, ct);

        // Task 146 r1 (verifier item 10): the message's record — its filing and OWNER — is prepared BEFORE it is sent: a
        // refusal is a 409 and nothing is sent or created; a fault is the request's 5xx. A message filed under no record is owned
        // by the Direct message owner team; it is refused here when that team is not set up or cannot be used (409) or read (503).
        var preparedRecord = await BuildMessageDataverseRecordAsync(
            request, senderEmail, senderParticipant.RecordId, httpContext, correlationId, ct,
            Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfCaller(httpContext.User), privateReference);

        // messaging-communication-app-r4 task 004 (#3881, FR-05): every named document is checked BEFORE anything is sent; any
        // refusal throws and nothing is sent or written. No bytes are read here.
        var attachmentSources = await PreflightMessageAttachmentsAsync(
            request, preparedRecord, senderParticipant.RecordId, correlationId, ct);

        // FR-08: an attachment-only message (empty body) is stored with a line naming its files (no document id, item id or link).
        var storedRequest = request;
        if (attachmentSources.Count > 0 && string.IsNullOrWhiteSpace(request.Body))
        {
            var attachedLine = AttachedFallbackLine(attachmentSources);
            var storedBody = request.BodyFormat == BodyFormat.PlainText ? attachedLine : System.Net.WebUtility.HtmlEncode(attachedLine);
            preparedRecord["sprk_body"] = storedBody;
            storedRequest = request with { Body = storedBody };
        }

        // r4 task 022 (review F1): a Message filed under a record with no ThreadId joins the record's default thread, which may be
        // Private, and that thread is known only after the create. So a row asked to be shareable is written internal-only and
        // lowered once the joined thread reads Open (CommunicationInternalOnlyFloor, fail closed), as the inbound writers do. A
        // row must never be written false while its thread is unknown.
        var lowerWhenThreadOpen = !request.ThreadId.HasValue
            && !IsOutboundDirectSend(request, preparedRecord)
            && preparedRecord.GetAttributeValue<bool?>("sprk_isinternalonly") == false;
        if (lowerWhenThreadOpen)
            preparedRecord["sprk_isinternalonly"] = true;

        try
        {
            // Dispatch by CommunicationType through the EXISTING dispatcher (ADR-045 — no second send path). The Message sender
            // is Spaarke-native (ADR-046 A1, r4 task 022): it transmits nothing and returns no provider ids, because a Message is
            // delivered by its record.
            await _channelDispatcher.ResolveSender(CommunicationType.Message).SendAsync(
                new ChannelSendRequest
                {
                    Communication = storedRequest with { AttachmentDocumentIds = null }, // NFR-03: never the document ids
                    FromAddress = senderEmail,
                    FromDisplayName = senderDisplayName,
                    UserMode = false,
                    CorrelationId = correlationId,
                    SenderParticipant = senderParticipant,
                },
                ct);

            // Once the record is being written, a client disconnect must not lose it, its attachments or any later step: everything
            // from here on ignores the request's cancellation (as the email send's afterSendCt does). The thread step included
            // (#4114 review): a send that joins no thread is undone, so a disconnect there would delete a message the user sent. The
            // steps after it too (task 090): each is best-effort and no job repeats it, so a disconnect would leave a stored message
            // its recipient cannot read or is never told about.
            var afterSendCt = CancellationToken.None;

            // Persist (ADR-045 rule 3, ADR-046 A1 rule 1): exactly ONE sprk_communication. The record IS the delivery, so a failed
            // create fails the send (owner, 2026-12-10): nothing was stored, and the caller is told so and can retry. Under ACS a
            // failed create was non-fatal because the inbound echo stored the message later; no echo exists now.
            Guid communicationId;
            try
            {
                communicationId = await CreatePreparedRecordAsync(preparedRecord, correlationId, afterSendCt);
            }
            catch (Exception dvEx) when (dvEx is not SdapProblemException)
            {
                _logger.LogError(
                    dvEx,
                    "Message record creation failed; the message was not sent | CorrelationId: {CorrelationId}",
                    correlationId);
                throw MessageNotSavedProblem(correlationId);
            }

            // messaging-communication-app-r4 task 004 (#3881, FR-06/FR-07): the attachment rows, written only by
            // MessageAttachmentMaterializer, after the message row exists and BEFORE the thread join and OwnDirectAfterContentAsync,
            // so a Direct message's attachment rows are granted and owned with it (NFR-01). A file that is not attached never fails
            // the send: it is reported in the response. What each stored file created is kept for the #4114 undo below.
            IReadOnlyList<MessageAttachmentReference> storedAttachments = Array.Empty<MessageAttachmentReference>();
            IReadOnlyList<AttachmentNotAttached> attachmentsNotAttached = Array.Empty<AttachmentNotAttached>();
            if (attachmentSources.Count > 0)
            {
                (storedAttachments, attachmentsNotAttached) = await MaterializeMessageAttachmentsAsync(
                    communicationId, attachmentSources,
                    Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfCaller(httpContext.User), correlationId, afterSendCt,
                    request.ThreadId); // #3880 F1: the row names no thread yet; the Direct check reads the send's
            }

            // Thread resolution (task 040 / FR-06). r4 task 022 (ADR-046 A1 rule 5): the named ThreadId; else, for a send filed
            // under no record, its pair's Direct thread (task 054a piece 2b) or a new Direct thread; else the record's default
            // thread. Non-fatal (NFR-02) for a send filed under a record: the record's team can read it. #4114 (owner, 2026-12-12):
            // a send filed under no record that is filed into no thread has no grant, so nobody could read it, not even its sender.
            // That send FAILS: what it stored is undone and the sender gets the 503 (#4318: the 409 when the thread refused it), before any enrichment, participant index, owner
            // step or notification. #4212: the same holds when the thread it names, or its pair's thread, could not be stamped.
            var sent = await ResolveSentMessageThreadAsync(
                communicationId, request, preparedRecord, senderParticipant.RecordId, httpContext, correlationId, afterSendCt);
            if (sent.NotFiled)
            {
                throw await UndoUnreadableMessageAsync(
                    communicationId, storedAttachments, correlationId, "was filed under no record and joined no thread",
                    threadRefused: sent.ThreadRefused);
            }

            // #4211: a message still filed under no record after its join is read only through the join's grant (which logs and
            // swallows its faults), or by nobody when the join grants nobody. A sender-only send's new thread is never a pair; a reply
            // may be. Each asks Dataverse whether its sender can read the message. When not, a reply that is a strict pair (two
            // distinct participants stamped) is checked again after the Direct owner step's second grant below; anything else, a
            // message with no pair whose readers the join could not read included, fails now, before the participant index, the
            // enrichment and any notification. Only a sender-only send's NEW thread is removed with it. A reply its join filed under
            // a record is not checked. A send routed to its pair's thread is always checked after the owner step.
            var recheckAfterOwnerStep = sent.PairRouted;
            if (sent.ThreadId is { } joinedThreadId && (sent.SenderOnly || sent.JoinedUnanchored)
                && await CheckSenderCanReadAsync(
                    communicationId, senderParticipant.RecordId, correlationId, ReadersAreKnown(sent, preparedRecord)) is var senderRead
                && senderRead != SenderReadCheck.CanRead)
            {
                // The thread was joined but gives its messages no reader (an untyped or a master thread, or one anchored to something that
                // owns nothing): no later step grants anybody, so sending again gets the same answer (#4318's 409).
                var threadHasNoReaders = senderRead == SenderReadCheck.ReadersUnknown && !sent.SenderOnly && sent.Join is null;
                if (!sent.SenderOnly && !threadHasNoReaders && await IsStrictDirectPairAsync(communicationId, correlationId))
                {
                    recheckAfterOwnerStep = true;
                }
                else
                {
                    throw await UndoUnreadableMessageAsync(
                        communicationId, storedAttachments, correlationId,
                        senderRead switch
                        {
                            _ when threadHasNoReaders => "joined a thread that gives its messages no reader",
                            SenderReadCheck.ReadersUnknown => "joined a thread but the people who read it could not be read",
                            SenderReadCheck.Unknown => "joined a thread but whether its sender can read it could not be checked",
                            _ => "joined a thread but its sender cannot read it",
                        },
                        emptyThreadId: sent.SenderOnly ? joinedThreadId : null, threadRefused: threadHasNoReaders,
                        // #4654: a Message that names a record is refused (403) when its sender may not read it.
                        senderRefused: senderRead == SenderReadCheck.CannotRead && !IsUnfiledMessageSend(request, preparedRecord));
                }
            }
            else if (!sent.JoinedUnanchored
                && await FiledReadCheckAsync(request, preparedRecord, sent, senderParticipant.RecordId, correlationId) is var check
                && check != FiledReadNeed.None)
            {
                // #4654: a Message in a record's thread is also filed under that record's core record, which its sender need not hold.
                // They must be able to read what they send, so Dataverse is asked about the message itself, now that its join has
                // shared it and before anything is indexed, queued or announced.
                var filedRead = await CheckSenderCanReadAsync(communicationId, senderParticipant.RecordId, correlationId);
                if (filedRead != SenderReadCheck.CanRead)
                {
                    // "No" is the sender's answer only when the Message joined its thread and each right on its records was answered;
                    // otherwise the share that would let them read it may still be missing, and a retry can succeed.
                    var refused = filedRead == SenderReadCheck.CannotRead && check == FiledReadNeed.Ask && sent.ThreadId is not null;
                    throw await UndoUnreadableMessageAsync(
                        communicationId, storedAttachments, correlationId,
                        refused
                            ? "is filed where its sender cannot read it"
                            : "is filed where it could not be checked whether its sender can read it",
                        senderRefused: refused);
                }
            }
            var (directJoin, sentThreadId) = (sent.Join, sent.ThreadId);

            // Review F1: lower the row written internal-only above, only when its thread resolved AND reads Open. Non-fatal.
            if (lowerWhenThreadOpen)
            {
                try
                {
                    await CommunicationInternalOnlyFloor.LowerWhenSafeAsync(
                        _genericEntityService, communicationId, sentThreadId, parentNotShareable: false, _logger, afterSendCt);
                }
                catch (OperationCanceledException cancelled)
                {
                    _logger.LogWarning(
                        cancelled,
                        "Internal-only lowering cancelled (non-fatal; the message stays internal-only) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                        communicationId, correlationId);
                }
            }

            // Participant index (task 050 / FR-08 / ADR-048) — best-effort / non-fatal + idempotent. The sender
            // is already resolved to a systemuser (ResolveMessageSenderAsync), so its row carries sprk_systemuser
            // directly (no redundant lookup); recipients resolve via the shared email→contact resolver.
            await WriteParticipantIndexAsync(
                communicationId, senderEmail, senderParticipant,
                request.To, request.Cc, request.Bcc, afterSendCt);

            // fm task 054 (F1): the owner part of a Direct join, after the participant index, so its rows have the message's owner
            // and its second grant covers them. The join's grant ran at the join. #4211 (owner, 2026-12-15): it runs
            // BEFORE enrichment, so the pair recheck below comes before anything a failed send cannot take back (the gate's
            // Decision Record and signal jobs, and the notifications an authorized rule sends). Enrichment's rows written after a
            // move are owned by the Direct team (the record ownership resolver's Direct rule) and granted after enrichment.
            var grantedAfterContent = await OwnDirectAfterContentAsync(directJoin, correlationId, afterSendCt);
            if (recheckAfterOwnerStep)
            {
                await FailUnlessPairSenderCanReadAsync(
                    communicationId, senderParticipant.RecordId, storedAttachments, correlationId,
                    emptyThreadId: sent.PairRouted ? sent.ThreadId : null);
            }

            // #4504: everything that decides whether the message was sent is done. What is left (the enrichment, its rows' grant and
            // communication-arrived) runs in the CommunicationPostSend job when the send asked for that, and here when it did not or
            // when the job cannot be queued.
            var deferred = false;
            string? inlinePostSendOwner = null;
            if (request.DeferPostSend)
            {
                // A message the owner step did not grant again (the Direct team does not own it) gets its own grant once more here: it
                // repairs a share that failed at the join, and the job adds no reader to such a message. Then its files, which go to
                // the people who hold the message, so a reader who opens it can open them.
                if (!grantedAfterContent)
                    await GrantDirectContentAfterEnrichmentAsync(directJoin?.CommunicationId, directJoin?.Assignment, correlationId, afterSendCt);
                if (storedAttachments.Count > 0)
                    await GrantMessageAttachmentsAsync(directJoin, correlationId, afterSendCt);

                var readers = directJoin?.Assignment.JoinReaders;
                deferred = await TryEnqueuePostSendAsync(
                    new CommunicationPostSendPayload(
                        communicationId, RequestedByObjectId: null, Archive: false, Enrich: true, CreateThreadPrivate: false,
                        Message: new CommunicationPostSendMessage(
                            Announce: !sent.SenderOnly, directJoin?.Assignment.ThreadId, readers?.Users, readers?.Pair ?? false)),
                    correlationId);
                if (!deferred)
                {
                    inlinePostSendOwner = await ClaimInlinePostSendAsync(communicationId, correlationId);
                    deferred = inlinePostSendOwner is null;
                }
            }

            var enriched = false;
            if (!deferred)
            {
                // Direction-symmetric enrichment (ADR-045 / FR-08) — best-effort, non-fatal (NFR-02).
                try
                {
                    await _enrichmentService.EnrichAsync(
                        communicationId,
                        CommunicationDirection.Outgoing,
                        BuildOutboundEnvelope(storedRequest, senderEmail),
                        archivedDocumentId: null,
                        afterSendCt);
                    enriched = true;
                }
                catch (Exception enrichEx)
                {
                    _logger.LogWarning(
                        enrichEx,
                        "Enrichment failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                        correlationId, communicationId);
                }

                await GrantDirectContentAfterEnrichmentAsync(directJoin?.CommunicationId, directJoin?.Assignment, correlationId, afterSendCt);

                // #4501: a Direct-joined message the Direct team does not own (one filed under a contact, account or organization) has had
                // only its own row shared; its readers need its files too. Its owner is settled by now.
                if (storedAttachments.Count > 0)
                    await GrantMessageAttachmentsAsync(directJoin, correlationId, afterSendCt);
            }

            // communication-arrived (spaarke-notification-spine-r1 task 024 / FR-09) — non-fatal, emitted
            // AFTER thread resolution + participant index so the fan-out junction + thread lookup are populated
            // (the same spine-owned producer + emit point the inbound + email send paths use — channel-identical).
            // r4 task 022 (owner, 2026-12-11): a message only its sender can read notifies nobody.
            if (_arrivedProducer is not null && !sent.SenderOnly && !deferred)
                await _arrivedProducer.EmitCommunicationArrivedAsync(communicationId, afterSendCt);

            if (inlinePostSendOwner is not null)
                await CompleteInlinePostSendAsync(communicationId, inlinePostSendOwner, correlationId, archived: true, enriched: enriched);

            // The response carries only the tracking record id + status (NFR-04/NFR-05).
            return new SendCommunicationResponse
            {
                CommunicationId = communicationId,
                GraphMessageId = correlationId,
                Status = CommunicationStatus.Send,
                SentAt = DateTimeOffset.UtcNow,
                From = senderEmail,
                CorrelationId = correlationId,
                AttachmentCount = storedAttachments.Count,
                AttachmentsNotAttached = attachmentsNotAttached.Count > 0 ? attachmentsNotAttached : null,
                RecipientsNotReached = sent.RecipientsNotReached is { Count: > 0 } notReached ? notReached : null,
            };
        }
        catch (Exception ex) when (ex is not SdapProblemException)
        {
            _logger.LogError(
                ex,
                "Unexpected error sending message | CorrelationId: {CorrelationId}",
                correlationId);

            // #3903 (ADR-019): the exception text can name configuration or carry an upstream message, so it is logged above and
            // never returned; the caller gets a fixed detail and the correlation id to quote. The wording does not claim the
            // message was not sent: this catch also covers a fault after its record was written.
            throw new SdapProblemException(
                code: "CHANNEL_SEND_FAILED",
                title: "Message Send Failed",
                detail: $"An unexpected error occurred while sending the message. Correlation id: {correlationId}.",
                statusCode: 500,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }
    }

    /// <summary>
    /// Resolves the outbound message's sending participant from the authenticated user's claims: the Entra
    /// <c>oid</c> → Dataverse <c>systemuserid</c> (the durable key the participant index and the sender stamp use).
    /// Returns the participant plus the user's email + display name for the
    /// persisted record + sender display. Throws RFC 7807 <see cref="SdapProblemException"/> (400) when the
    /// claims or the systemuser mapping cannot be resolved — a message cannot be sent without a sending identity.
    /// </summary>
    private async Task<(ParticipantReference Participant, string Email, string? DisplayName)> ResolveMessageSenderAsync(
        HttpContext httpContext, string correlationId, CancellationToken ct)
    {
        var userEmail = httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
            ?? httpContext.User.FindFirst("preferred_username")?.Value
            ?? httpContext.User.FindFirst("email")?.Value
            ?? httpContext.User.FindFirst("upn")?.Value
            ?? httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.Upn)?.Value
            ?? httpContext.User.FindFirst("unique_name")?.Value;

        var userObjectId = CallerResolution.ResolveObjectId(httpContext.User);

        if (string.IsNullOrWhiteSpace(userObjectId))
        {
            throw new SdapProblemException(
                code: "SENDER_NOT_RESOLVED",
                title: "Sender Not Resolved",
                detail: "Could not resolve the sending user's object id (oid) from authentication claims.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        Guid? systemUserId;
        try
        {
            systemUserId = await _communicationService.QuerySystemUserByAzureAdOidAsync(userObjectId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to resolve systemuser for message sender (oid={UserObjectId}) | CorrelationId: {CorrelationId}",
                userObjectId, correlationId);
            throw new SdapProblemException(
                code: "SENDER_NOT_RESOLVED",
                title: "Sender Not Resolved",
                detail: "Failed to resolve the sending user's Dataverse identity.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        if (!systemUserId.HasValue)
        {
            throw new SdapProblemException(
                code: "SENDER_NOT_RESOLVED",
                title: "Sender Not Resolved",
                detail: "The sending user has no Dataverse systemuser record; cannot act as a message participant.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        var displayName = httpContext.User.FindFirst("name")?.Value
            ?? httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value;

        return (ParticipantReference.SystemUser(systemUserId.Value),
                string.IsNullOrWhiteSpace(userEmail) ? userObjectId : userEmail,
                displayName);
    }

    /// <summary>
    /// Builds — BEFORE the send — the one <c>sprk_communication</c> (type=Message, Direction=Outgoing) the outbound
    /// message persists as, with its filing and owner decided (task 146 r1). The caller creates it (r4 task 022: no ACS id is
    /// written). The same persist shape the inbound email writers use, so both directions
    /// land one comparable record.
    /// <para>Task 065 (external-access r3, owner 2026-10-13): <c>sprk_sentby</c> is the resolved sending systemuser, and
    /// <c>sprk_isinternalonly</c> is written explicitly — the request's value, else <c>false</c>, except a message into
    /// a <see cref="SendCommunicationRequest.ThreadId"/> not confirmed Open, which is always <c>true</c>
    /// (<see cref="ApplyTargetThreadAsync"/>, run inside <see cref="ResolveOutboundOwnerAsync"/>). Without a <c>ThreadId</c>, a
    /// message filed under a record joins that record's default thread, which may be Private: the caller writes it internal-only
    /// and lowers it once that thread reads Open (r4 task 022). A message filed under no record gets a Direct thread.</para>
    /// </summary>
    /// <exception cref="SdapProblemException">409 owner refusal (nothing sent or written).</exception>
    private async Task<DataverseEntity> BuildMessageDataverseRecordAsync(
        SendCommunicationRequest request,
        string senderEmail,
        Guid senderSystemUserId,
        HttpContext sentBy,
        string correlationId,
        CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null,
        Access.PrivateMessageReference? privateReference = null)
    {
        var subject = string.IsNullOrWhiteSpace(request.Subject) ? "(No Subject)" : request.Subject;
        var isInternalOnly = RequestedInternalOnly(request);

        var communication = new DataverseEntity("sprk_communication")
        {
            ["sprk_name"] = $"Message: {TruncateTo(subject, 200)}",
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message),   // 100000004
            ["statuscode"] = new OptionSetValue((int)CommunicationStatus.Send),
            ["statecode"] = new OptionSetValue(0), // Active
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Outgoing),      // 100000001
            ["sprk_bodyformat"] = new OptionSetValue((int)request.BodyFormat),
            ["sprk_to"] = request.To is { Length: > 0 } ? string.Join("; ", request.To) : string.Empty,
            ["sprk_from"] = senderEmail,
            ["sprk_sentby"] = new EntityReference("systemuser", senderSystemUserId),
            ["sprk_subject"] = subject,
            ["sprk_body"] = request.Body,
            ["sprk_isinternalonly"] = isInternalOnly,
            ["sprk_sentat"] = DateTimeOffset.UtcNow.DateTime,
            ["sprk_correlationid"] = correlationId
        };

        if (request.Cc is { Length: > 0 })
            communication["sprk_cc"] = string.Join("; ", request.Cc);

        // Reply-thread continuity (task 062): stamp the parent message id when provided — mirrors the
        // email path's sprk_inreplyto stamp (CreateDataverseRecordAsync / CreateAsUserRecordAsync). Not
        // previously wired for the Message channel.
        if (!string.IsNullOrWhiteSpace(request.InReplyToMessageId))
            communication["sprk_inreplyto"] = request.InReplyToMessageId;

        // Reply regarding inheritance (task 124) + primary association (ADR-024 — same mechanism as email), then the
        // owner over every parent now on the row (task 146): its parents' team; an unfiled message's is the Direct message
        // owner team. A refusal is a 409 (503 when that team could not be read) BEFORE the send.
        var owner = await ResolveOutboundOwnerAsync(communication, request, sentBy, correlationId, ct, requestedBy);
        owner.ApplyTo(communication);

        // fm task 056b: a private message's record reference, after the owner is decided, so it never feeds the filing or the
        // owner. It is not a typed regarding lookup: the message stays a Direct message of its pair. Always internal-only.
        privateReference?.ApplyTo(communication);

        return communication;
    }

    /// <summary>
    /// fm task 056b: the private-message gate (<see cref="Access.PrivateMessageSendGate.CheckBeforeSendAsync"/>), resolved from the
    /// request's services (it asks as the caller). A host that does not compose it refuses the send with the gate's 503: a private
    /// message is never sent unchecked.
    /// </summary>
    private async Task<Access.PrivateMessageReference> CheckPrivateMessageBeforeSendAsync(
        SendCommunicationRequest request, HttpContext httpContext, Guid senderSystemUserId, string correlationId, CancellationToken ct)
    {
        var gate = httpContext.RequestServices?.GetService<Access.PrivateMessageSendGate>();
        if (gate is null)
        {
            _logger.LogWarning(
                Access.PrivateMessageSendGate.CheckUnavailableEvent,
                "{EventCode}: a private message was not sent because its gate is not composed | CorrelationId: {CorrelationId}",
                Access.PrivateMessageSendGate.CheckUnavailableEventCode, correlationId);
            throw new SdapProblemException(
                code: Access.PrivateMessageSendGate.CheckUnavailableCode,
                title: "Private messages are temporarily unavailable",
                detail: Access.PrivateMessageSendGate.CheckUnavailableDetail,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["reasonCode"] = Access.PrivateMessageSendGate.CheckUnavailableCode,
                });
        }

        return await gate.CheckBeforeSendAsync(
            request, senderSystemUserId, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext),
            correlationId, ct);
    }

    /// <summary>
    /// The <c>sprk_isinternalonly</c> an outbound row is built with, before <see cref="ResolveOutboundOwnerAsync"/> may
    /// RAISE it to <c>true</c>: the request's value, else <c>false</c>. Two raise-only rules follow in that method: a
    /// target thread not confirmed Open (task 065 fix round 2, <see cref="ApplyTargetThreadAsync"/>) and a reply/forward
    /// quoting a parent not explicitly marked shareable (fix round 1, <see cref="CopyRegardingFromSourceAsync"/>).
    /// Used by all three builders.
    /// </summary>
    private static bool RequestedInternalOnly(SendCommunicationRequest request) => request.IsInternalOnly ?? false;

    /// <summary>
    /// What one read of a <see cref="SendCommunicationRequest.ThreadId"/> target yields (task 065 fix round 2): whether the
    /// thread is EXPLICITLY Open, and its typed regarding anchor.
    /// </summary>
    /// <param name="ConfirmedOpen">
    /// True only when <c>sprk_privacystate</c> reads Open. Private, a missing value, a null row and a failed read are all
    /// false (fail closed, the same rule as <c>CommunicationFanOutTargetingService.IsExplicitlyOpen</c>).
    /// </param>
    /// <param name="Regarding">
    /// The thread's typed regarding lookup (first populated, ADR-024 priority order, the same anchor <c>ThreadResolver</c>
    /// files a message under); null for a thread with none and for an unreadable thread (never guessed).
    /// </param>
    /// <param name="RegardingName">The thread's denormalized regarding display name, if any.</param>
    /// <param name="RegardingUrl">The thread's denormalized regarding url, if any.</param>
    private sealed record TargetThread(bool ConfirmedOpen, EntityReference? Regarding, string? RegardingName, string? RegardingUrl);

    private static readonly TargetThread UnreadableTargetThread = new(false, null, null, null);

    /// <summary>
    /// Reads the target thread ONCE for the two things a send into it needs (task 065 fix round 2): its privacy and its
    /// typed regarding. Never fails the send; a failed read is <see cref="UnreadableTargetThread"/>.
    /// </summary>
    private async Task<TargetThread> ReadTargetThreadAsync(Guid threadId, string correlationId, CancellationToken ct)
    {
        try
        {
            var columns = new List<string> { "sprk_privacystate", "sprk_regardingrecordname", "sprk_regardingrecordurl" };
            columns.AddRange(ThreadResolver.ThreadRegardingColumns);

            var thread = await _genericEntityService.RetrieveAsync(
                "sprk_communicationthread", threadId, columns.ToArray(), ct);
            if (thread is null)
                return UnreadableTargetThread;

            EntityReference? regarding = null;
            foreach (var (entityLogicalName, field) in Engine.RegardingFieldMap.All)
            {
                if (thread.GetAttributeValue<EntityReference>(field) is { } er && er.Id != Guid.Empty)
                {
                    regarding = new EntityReference(
                        string.IsNullOrWhiteSpace(er.LogicalName) ? entityLogicalName : er.LogicalName, er.Id);
                    break;
                }
            }

            return new TargetThread(
                CommunicationInternalOnlyFloor.IsConfirmedOpen(thread),
                regarding,
                thread.GetAttributeValue<string>("sprk_regardingrecordname"),
                thread.GetAttributeValue<string>("sprk_regardingrecordurl"));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not read target thread {ThreadId}; the message is written internal-only and inherits no regarding (fail closed) | CorrelationId: {CorrelationId}",
                threadId, correlationId);
            return UnreadableTargetThread;
        }
    }

    /// <summary>
    /// Task 065 fix round 2 (owner 2026-10-14): the two things a send into a <see cref="SendCommunicationRequest.ThreadId"/>
    /// takes from the thread, from one read.
    /// <para><b>A Private or unreadable thread is always internal-only.</b> <c>sprk_isinternalonly</c> is raised to
    /// <c>true</c> even when the request says <c>false</c>, so no client toggle can publish a Private-thread item to
    /// partners. An explicitly Open thread keeps the request value, else <c>false</c>.</para>
    /// <para><b>Regarding inheritance (D1).</b> A post into a record's thread is filed against that record: the new row
    /// gets the thread's typed regarding lookup, the denormalized pointer and the FR-26 core-ancestor stamp (the same
    /// <see cref="StampCoreAncestorOrThrowAsync"/> an associated email runs), so the external read
    /// (<c>_{regarding}_value eq id</c>) and the ancestor-derived access see it. Skipped when the request carries its own
    /// association or the row already carries a typed regarding (a reply's inherited one): it never overwrites. A thread
    /// with no typed regarding, or one that cannot be read, writes none.</para>
    /// </summary>
    private async Task ApplyTargetThreadAsync(
        DataverseEntity communication, SendCommunicationRequest request, Guid threadId, string correlationId, CancellationToken ct,
        bool inheritRegarding = true)
    {
        var thread = await ReadTargetThreadAsync(threadId, correlationId, ct);

        if (!thread.ConfirmedOpen)
            communication["sprk_isinternalonly"] = true;

        // D1 covers an explicit ThreadId only; the in-reply-to join (fix round 3) takes the privacy floor and nothing else.
        if (!inheritRegarding || thread.Regarding is not { } regarding)
            return;

        var hasOwnRegarding = request.Associations is { Length: > 0 }
            || Engine.RegardingFieldMap.AllRegardingFields.Any(communication.Attributes.ContainsKey);
        if (hasOwnRegarding)
            return;

        var field = Engine.RegardingFieldMap.FieldFor(regarding.LogicalName);
        if (field is null)
            return;

        communication[field] = regarding;
        await StampCoreAncestorOrThrowAsync(communication, regarding.LogicalName, regarding.Id, correlationId, ct);
        MarkFiledBySender(communication);

        // The denormalized pointer, as MapAssociationFieldsAsync writes it for an associated record. A pointer a reply copied
        // from its source describes the source's record: it goes unless the thread names that same record.
        DropDisplayValuesUnlessSameRecord(communication, regarding.Id);
        if (!string.IsNullOrWhiteSpace(thread.RegardingName))
            communication["sprk_regardingrecordname"] = TruncateTo(thread.RegardingName, 100);
        communication["sprk_regardingrecordid"] = TruncateTo(regarding.Id.ToString(), 100);
        // Task 045f: the url is the one of the record the row is now filed under (the thread's typed regarding), never the
        // thread's stored text, which can describe another record.
        if (!string.IsNullOrWhiteSpace(thread.RegardingUrl))
            communication["sprk_regardingrecordurl"] = Dataverse.InvoiceFamilyCoreRecordGuard.CanonicalRecordUrl(regarding.LogicalName, regarding.Id);

        _logger.LogInformation(
            "Inherited regarding {EntityType}:{RegardingId} from target thread {ThreadId} | CorrelationId: {CorrelationId}",
            regarding.LogicalName, regarding.Id, threadId, correlationId);
    }

    /// <summary>
    /// Task 065 fix round 3 (F2): an email reply with <c>InReplyToMessageId</c> and no <c>ThreadId</c> is joined to its
    /// parent's thread afterwards by <see cref="Threads.EmailThreadKeyStrategy"/> (find-or-create,
    /// <see cref="ResolveOutboundThreadAsync"/>), and that thread may be Private. This resolves the SAME ancestor thread
    /// the key strategy will (Internet-Message-Id, else Graph message id; the thread lookup on that parent) and runs the
    /// Private-thread floor on it. It takes the privacy floor ONLY: the regarding is not inherited on this path (D1 covers
    /// an explicit <c>ThreadId</c>). A failed ancestor or thread lookup raises the flag (fail closed); no ancestor, or an
    /// ancestor with no thread, means the key strategy creates a new Open thread, so nothing is raised.
    /// </summary>
    private async Task ApplyReplyParentThreadFloorAsync(
        DataverseEntity communication, SendCommunicationRequest request, string correlationId, CancellationToken ct)
    {
        Guid? parentThreadId;
        try
        {
            var inReplyTo = request.InReplyToMessageId!;
            var parent = await _communicationService.GetCommunicationByInternetMessageIdAsync(inReplyTo, ct)
                         ?? await _communicationService.GetCommunicationByGraphMessageIdAsync(inReplyTo, ct);
            if (parent is null)
                return;

            var parentRow = await _genericEntityService.RetrieveAsync(
                "sprk_communication", parent.Id, new[] { "sprk_communicationthread" }, ct);
            parentThreadId = parentRow?.GetAttributeValue<EntityReference>("sprk_communicationthread")?.Id;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not resolve the in-reply-to parent's thread; the reply is written internal-only (fail closed) | CorrelationId: {CorrelationId}",
                correlationId);
            communication["sprk_isinternalonly"] = true;
            return;
        }

        if (parentThreadId is { } threadId)
            await ApplyTargetThreadAsync(communication, request, threadId, correlationId, ct, inheritRegarding: false);
    }

    /// <summary>
    /// Spaarke-intake-pipeline-r1 task 006 (uac-r2): the problem code (503) of an app-only email reply whose reply-parent access check
    /// could not be answered (a Dataverse or probe fault). Nothing is sent or written.
    /// </summary>
    public const string ReplyParentCheckUnavailableCode = "sdap.communication.reply_parent_check_unavailable";

    /// <summary>The most <c>sprk_communication</c> rows the reply-parent access check reads for one parent message id.</summary>
    internal const int MaxReplyParentCandidates = 5;

    /// <summary>
    /// Task 006 (uac-r2): the reply-parent access check of a shared-mailbox (app-only) email reply, giving
    /// <see cref="ChannelSendRequest.ReplyParentAuthorized"/>. True when the parent was set by server code
    /// (<see cref="SendCommunicationRequest.ReplyParentSetByServer"/>), or when the caller holds Read, asked as the caller through the
    /// equalised gate question, on at least one <c>sprk_communication</c> whose <c>sprk_internetmessageid</c> or
    /// <c>sprk_graphmessageid</c> equals <see cref="SendCommunicationRequest.InReplyToMessageId"/> (the two-way match of
    /// <see cref="ApplyReplyParentThreadFloorAsync"/>). No request services, no bearer token, no probe, no such row or no readable row is
    /// false (the sender then refuses the reply). A fault while asking is the 503 <see cref="ReplyParentCheckUnavailableCode"/>; the
    /// caller's own cancellation propagates. A send that is not an email reply is false without asking (the value is unused there).
    /// </summary>
    private async Task<bool> IsReplyParentAuthorizedAsync(
        SendCommunicationRequest request, HttpContext? httpContext, string correlationId, CancellationToken ct)
    {
        if (request.CommunicationType != CommunicationType.Email || string.IsNullOrWhiteSpace(request.InReplyToMessageId))
            return false;

        if (request.ReplyParentSetByServer)
            return true;

        var probe = httpContext?.RequestServices?.GetService<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
        var callerToken = httpContext is null ? null : Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext);
        if (probe is null || string.IsNullOrWhiteSpace(callerToken))
            return false;

        var parentReference = request.InReplyToMessageId.Trim();
        try
        {
            var query = new QueryExpression("sprk_communication")
            {
                ColumnSet = new ColumnSet("sprk_communicationid"),
                TopCount = MaxReplyParentCandidates,
            };
            var byEitherId = new FilterExpression(LogicalOperator.Or);
            byEitherId.AddCondition("sprk_internetmessageid", ConditionOperator.Equal, parentReference);
            byEitherId.AddCondition("sprk_graphmessageid", ConditionOperator.Equal, parentReference);
            query.Criteria.AddFilter(byEitherId);

            var candidates = await _genericEntityService.RetrieveMultipleAsync(query, ct);
            foreach (var candidate in candidates.Entities)
            {
                if (candidate.Id == Guid.Empty)
                    continue;

                var rights = await probe.GetCallerRightsForAuthorizationGateAsync(
                    callerToken, Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.CommunicationEntitySet, candidate.Id, ct);
                if (rights.HasFlag(AccessRights.Read))
                    return true;
            }

            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Reply-parent access check could not be answered; nothing sent | CorrelationId: {CorrelationId}",
                correlationId);
            throw new SdapProblemException(
                code: ReplyParentCheckUnavailableCode,
                title: "Reply Temporarily Unavailable",
                detail: "Whether you can reply to this message could not be checked. Nothing was sent. Try again.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }
    }

    /// <summary>
    /// Issue #2033 (owner decision, NFR-01 fail closed): the problem code (403) of a send-as-user email refused because the
    /// caller has no ENABLED Dataverse systemuser: disabled in Dataverse while still active in Entra, or no systemuser at all.
    /// Nothing is sent or written.
    /// </summary>
    public const string SenderDisabledCode = "sdap.communication.sender_disabled";

    /// <summary>
    /// Issue #2033: the problem code (503) of a send-as-user email refused because the caller's Dataverse user could not be
    /// read, so it could not be confirmed enabled. Nothing is sent or written.
    /// </summary>
    public const string SenderStatusUnavailableCode = "sdap.communication.sender_status_unavailable";

    /// <summary>
    /// Issue #2033: the problem code (401) of a send-as-user email refused because the caller's claims carry no Entra object
    /// id, so their Dataverse user cannot be read (<see cref="CallerResolution.ResolveObjectId"/>: null is 401). Nothing is
    /// sent or written.
    /// </summary>
    public const string SenderUnidentifiedCode = "sdap.communication.sender_unidentified";

    /// <summary>
    /// messaging-communication-app-r4 task 022 (owner, 2026-12-10): the problem code (503) of a Message whose record could not be
    /// created. A native Message is delivered by its record, so nothing was sent; the caller may retry. #4114 (owner, 2026-12-12):
    /// also an outbound Direct Message that joined no thread, so nobody could read it; what it stored is undone first.
    /// </summary>
    public const string MessageNotSavedCode = "sdap.communication.message_not_saved";

    /// <summary>
    /// #4318: the problem code (409) of a Message, filed under no record, whose thread REFUSED it (<see cref="IsThreadRefusal"/>), or gives
    /// its messages no reader: a retry gets the same answer, so it does not say "Try again". What the send stored is undone first, as for
    /// <see cref="MessageNotSavedCode"/>. One sentence for every refusal; the reason is logged, never returned.
    /// </summary>
    public const string ThreadRefusedMessageCode = "sdap.communication.thread_refused_message";

    /// <summary>
    /// Issue #2033: the gate a send-as-user email passes BEFORE anything is sent or written. The caller sends as themselves,
    /// so their Dataverse systemuser must be enabled. Uses the existing oid → systemuserid resolution, which answers only an
    /// enabled user (#1576), and returns that user for <c>sprk_sentby</c>. Shared-mailbox and system sends do not take it.
    /// </summary>
    /// <exception cref="SdapProblemException">
    /// 401 <see cref="SenderUnidentifiedCode"/> (no oid); 403 <see cref="SenderDisabledCode"/> (no enabled systemuser);
    /// 503 <see cref="SenderStatusUnavailableCode"/> (the read failed).
    /// </exception>
    private async Task<Guid> RequireEnabledSenderAsync(string? userObjectId, string correlationId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(userObjectId))
        {
            _logger.LogWarning(
                "Send as user REFUSED: the caller's claims carry no object id, so the sender cannot be checked | CorrelationId: {CorrelationId}",
                correlationId);
            throw new SdapProblemException(
                code: SenderUnidentifiedCode,
                title: "Sender Not Identified",
                detail: "The message was not sent: the sender could not be identified from the authentication claims.",
                statusCode: 401,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        Guid? systemUserId;
        try
        {
            systemUserId = await _communicationService.QuerySystemUserByAzureAdOidAsync(userObjectId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "Send as user REFUSED: the sender's Dataverse user could not be read (Azure AD OID: {UserObjectId}) | CorrelationId: {CorrelationId}",
                userObjectId, correlationId);
            throw new SdapProblemException(
                code: SenderStatusUnavailableCode,
                title: "Sender Status Unavailable",
                detail: "The message was not sent: the sender's user status could not be checked. Please try again.",
                statusCode: 503,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        if (systemUserId is not { } enabledSystemUserId)
        {
            _logger.LogWarning(
                "Send as user REFUSED: no enabled Dataverse systemuser for Azure AD OID {UserObjectId} | CorrelationId: {CorrelationId}",
                userObjectId, correlationId);
            throw new SdapProblemException(
                code: SenderDisabledCode,
                title: "Sender Disabled",
                detail: "The message was not sent: the sender's user account is disabled or not set up in Spaarke.",
                statusCode: 403,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        return enabledSystemUserId;
    }

    /// <summary>
    /// Stamps <c>sprk_sentby</c> with the sending systemuser resolved from the caller's Entra object id (the existing
    /// oid → systemuserid resolution, task 146 r1 user-mode path). Unresolvable or failing → no stamp and a warning;
    /// the communication is still sent and recorded.
    /// </summary>
    private async Task StampSentByFromObjectIdAsync(DataverseEntity communication, string? userObjectId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(userObjectId))
            return;

        try
        {
            var systemUserId = await _communicationService.QuerySystemUserByAzureAdOidAsync(userObjectId, ct);
            if (systemUserId.HasValue)
            {
                communication["sprk_sentby"] = new EntityReference("systemuser", systemUserId.Value);
            }
            else
            {
                _logger.LogWarning(
                    "Could not resolve systemuser for Azure AD OID {UserObjectId}; sprk_sentby will be null",
                    userObjectId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to resolve systemuser for sprk_sentby (Azure AD OID: {UserObjectId}); continuing without",
                userObjectId);
        }
    }

    /// <summary>
    /// Ontology task 177 (D-217, owner 2026-11-10): THE archive decision for an outgoing email, shared by both send paths
    /// (<see cref="SendAsync"/>'s shared-mailbox path and <see cref="SendAsUserAsync"/>). The .eml is archived when the request
    /// asks for it (<see cref="SendCommunicationRequest.ArchiveToSpe"/>, which still opts a record-less send in), or when the
    /// CREATED <c>sprk_communication</c> is filed to a record (<see cref="IsFiledToRecord"/>).
    /// <para>Filing is read from the row that was written, never from <c>Associations</c> alone, so a reply that inherited its
    /// source's regarding, a post into a record's thread and the second lookup task 176 adds all count. Pass <c>null</c> when
    /// the create failed: nothing was written, so only the request flag decides (today's warning follows).</para>
    /// <para>A system-mail or server-only send is never archived by this rule: both are defined as not archived (the guards
    /// at the top of <see cref="SendAsync"/> refuse <c>ArchiveToSpe</c> on them), because an archive would store the secret
    /// system mail keeps out of storage, or copy a server send's attachments into a container the unit can read.</para>
    /// <para>The sender account's <c>ArchiveOutgoingOptIn</c> switch is applied by the callers after this decision, unchanged.</para>
    /// </summary>
    internal static bool ShouldArchiveOutgoing(SendCommunicationRequest request, DataverseEntity? createdCommunication)
    {
        if (request.ArchiveToSpe)
            return true;
        if (request.SystemMail is not null || request.ServerSend is not null)
            return false;
        return createdCommunication is not null && IsFiledToRecord(createdCommunication);
    }

    /// <summary>
    /// Whether a <c>sprk_communication</c> row carries at least one typed regarding lookup (D-217's "filed to a record"): any
    /// column of the one shared regarding vocabulary, <see cref="Engine.RegardingFieldMap.AllRegardingFields"/>, holding a
    /// non-empty reference.
    /// </summary>
    internal static bool IsFiledToRecord(DataverseEntity communication) =>
        Engine.RegardingFieldMap.AllRegardingFields.Any(field =>
            communication.GetAttributeValue<EntityReference>(field) is { Id: var id } && id != Guid.Empty);

    /// <summary>
    /// Creates an outbound <c>sprk_communication</c> prepared before the send (task 146 r1), stamping the send time.
    /// Each caller decides what a failure means; a Message send fails with it (503 <see cref="MessageNotSavedCode"/>, r4 task 022).
    /// </summary>
    private async Task<Guid> CreatePreparedRecordAsync(DataverseEntity communication, string correlationId, CancellationToken ct)
    {
        communication["sprk_sentat"] = DateTimeOffset.UtcNow.DateTime;
        Guid recordId;
        try
        {
            recordId = await _genericEntityService.CreateAsync(communication, ct);
        }
        catch (Exception ex) when (communication.Contains(ServerSendOptions.BillingExportColumn)
                                   && IsMissingColumnFault(ex, ServerSendOptions.BillingExportColumn))
        {
            // Ebilling-r1 task 151c-2: the BFF can be deployed before the batch-link column exists. The email has already been sent, so it
            // must still be recorded: create it once more without the lookup. Only a fault that names the column triggers this, and only a
            // row that carries it, so every other send and every other fault is unchanged.
            _logger.LogWarning(
                ex,
                "Communication create failed because {Column} does not exist yet; recording the email without the batch link | CorrelationId: {CorrelationId}",
                ServerSendOptions.BillingExportColumn, correlationId);
            communication.Attributes.Remove(ServerSendOptions.BillingExportColumn);
            recordId = await _genericEntityService.CreateAsync(communication, ct);
        }

        _logger.LogInformation(
            "Dataverse communication record created | Id: {RecordId}, Type: {Type}, CorrelationId: {CorrelationId}",
            recordId, communication.GetAttributeValue<OptionSetValue>("sprk_communicationtype")?.Value, correlationId);

        // #4948: the shared after-create step, before the thread step.
        if (_restamp is not null)
        {
            await _restamp.RestampAfterCreateAsync(
                "sprk_communication", recordId, communication.Attributes.Keys.ToArray(), _logger, "Communication", correlationId);
        }

        return recordId;
    }

    /// <summary>
    /// True when <paramref name="ex"/> (or an inner exception) is Dataverse refusing a write because <paramref name="column"/> does not
    /// exist on the table (task 151c-2). The classifier lives in <see cref="DataverseSchemaFaults.IsMissingColumnFault"/>, shared with the
    /// signal evaluator (ISS-064); this keeps the callers working.
    /// </summary>
    internal static bool IsMissingColumnFault(Exception? ex, string column) => DataverseSchemaFaults.IsMissingColumnFault(ex, column);

    // ── Outbound Direct pair routing (field-mapping-server-write-path-r1 task 054a piece 2b, owner 2026-11-10, option a) ──

    /// <summary>Information: an outbound Direct send was not filed through its pair's Direct thread; the reason code says why.</summary>
    internal const string PairRoutingSkippedEventCode = "direct_message.pair_routing_skipped";

    /// <summary>Warning: the recipient of an outbound Direct send could not be resolved (a read faulted); today's path ran.</summary>
    internal const string PairRoutingUnresolvedEventCode = "direct_message.pair_routing_unresolved";

    /// <summary>Warning: finding or creating the pair's Direct thread faulted; today's path ran.</summary>
    internal const string PairThreadFailedEventCode = "direct_message.pair_thread_failed";

    /// <summary>Information: an outbound Direct send is being filed into its pair's Direct thread (the thread passed the shape check).</summary>
    internal const string PairRoutedEventCode = "direct_message.pair_routed";

    /// <summary>Warning: the pair's Direct thread, once found or created, could not be read for its shape; today's path ran.</summary>
    internal const string PairThreadUnreadEventCode = "direct_message.pair_thread_unread";

    private static readonly EventId PairRoutingSkippedEvent = new(5406, PairRoutingSkippedEventCode);
    private static readonly EventId PairRoutingUnresolvedEvent = new(5407, PairRoutingUnresolvedEventCode);
    private static readonly EventId PairThreadFailedEvent = new(5408, PairThreadFailedEventCode);
    // 5409 is DirectMessageRecipient's recipient_not_expected.
    private static readonly EventId PairRoutedEvent = new(5410, PairRoutedEventCode);
    private static readonly EventId PairThreadUnreadEvent = new(5411, PairThreadUnreadEventCode);

    /// <summary>
    /// Information: the join into the pair's Direct thread refused before any write — the thread, as the join read it, is not a
    /// strict Direct thread of exactly the routed pair (<see cref="Access.DirectPairFilingRefusedException"/>); nothing was
    /// filed or granted there, and today's path ran. Warning, with the fault, when a read before the write faulted
    /// (<c>read_fault</c>).
    /// </summary>
    internal const string PairFilingRefusedEventCode = "direct_message.pair_filing_refused";

    private static readonly EventId PairFilingRefusedEvent = new(5412, PairFilingRefusedEventCode);

    /// <summary>
    /// Error (#4114): an outbound Direct send not routed to its pair joined no thread, so nobody could read it; the send failed with
    /// the 503 <see cref="MessageNotSavedCode"/> and what it stored was removed. A run of these means the sender's Direct thread
    /// cannot be created, so every such send fails.
    /// </summary>
    internal const string UnreadableMessageFailedEventCode = "direct_message.unreadable_send_failed";

    private static readonly EventId UnreadableMessageFailedEvent = new(5430, UnreadableMessageFailedEventCode);

    /// <summary>The reason codes of <see cref="PairRoutingSkippedEventCode"/>. Never an address.</summary>
    internal static class PairRoutingSkipReason
    {
        /// <summary>The Direct thread access service or the internal-user email read is not composed.</summary>
        public const string NotConfigured = "not_configured";

        /// <summary>To ∪ Cc ∪ Bcc, normalized and de-duplicated, is not exactly one address.</summary>
        public const string NotOneAddress = "not_one_address";

        /// <summary>The address maps to no enabled systemuser (an external address; a disabled user's address).</summary>
        public const string NoInternalUser = "no_internal_user";

        /// <summary>The address maps to more than one enabled systemuser.</summary>
        public const string AmbiguousAddress = "ambiguous_address";

        /// <summary>The one mapped systemuser is the sender.</summary>
        public const string RecipientIsSender = "recipient_is_sender";

        /// <summary>The one mapped systemuser reads disabled.</summary>
        public const string RecipientDisabled = "recipient_disabled";

        /// <summary>The one mapped systemuser is an application user.</summary>
        public const string RecipientApplicationUser = "recipient_application_user";

        /// <summary>The one mapped systemuser has no row at the eligibility read.</summary>
        public const string RecipientMissing = "recipient_missing";

        /// <summary>
        /// The prefix of a refusal by the Direct-pair shape rule (<see cref="Access.DirectMessageRecipient.ReadStrictPairShapeAsync"/>)
        /// on the thread the find-or-create answered: <c>pair_thread_</c> + its reason (<see cref="Access.DirectPairShapeReason"/>:
        /// <c>not_direct</c>, <c>typed_regarding</c>, <c>not_open</c>, <c>not_two_read_participants</c>, <c>extra_principal</c>).
        /// </summary>
        public const string PairThreadPrefix = "pair_thread_";

        /// <summary>The found thread is a strict pair, but its two participants are not the sender and the mapped recipient.</summary>
        public const string PairThreadNotThePair = "pair_thread_not_the_pair";

        /// <summary>The join into the pair's thread refused before any write (<see cref="Access.DirectPairFilingRefusedException"/>).</summary>
        public const string PairJoinRefused = "pair_join_refused";

        /// <summary>A fault resolving the recipient (r4 task 022: also named so the sender is told).</summary>
        public const string RecipientUnresolved = "recipient_unresolved";

        /// <summary>A fault finding or creating the pair's thread.</summary>
        public const string PairThreadFailed = "pair_thread_failed";

        /// <summary>A fault reading the pair's thread (also the join's read fault).</summary>
        public const string PairThreadUnread = "pair_thread_unread";

        /// <summary>The caller cancelled while the pair was being routed.</summary>
        public const string Cancelled = "cancelled";
    }

    /// <summary>
    /// <c>true</c> for an <b>outbound Direct send</b>: a Message send that names no <see cref="SendCommunicationRequest.ThreadId"/>
    /// and whose prepared row is filed under no record (no typed regarding lookup:
    /// <see cref="Access.DirectMessageRecipient.CarriesATypedRegarding"/>, the same test the Direct filing stamp makes).
    /// </summary>
    internal static bool IsOutboundDirectSend(SendCommunicationRequest request, DataverseEntity preparedRecord) =>
        request.CommunicationType == CommunicationType.Message
        && !request.ThreadId.HasValue
        && !Access.DirectMessageRecipient.CarriesATypedRegarding(preparedRecord);

    /// <summary>
    /// fm task 054 piece 3a: <c>true</c> for a Message send whose prepared row is filed under no record (no typed regarding lookup).
    /// </summary>
    internal static bool IsUnfiledMessageSend(SendCommunicationRequest request, DataverseEntity preparedRecord) =>
        request.CommunicationType == CommunicationType.Message
        && !Access.DirectMessageRecipient.CarriesATypedRegarding(preparedRecord);

    /// <summary>To ∪ Cc ∪ Bcc, each normalized as the participant index does, empty entries dropped and duplicates counted once.</summary>
    internal static List<string> DistinctRecipientAddresses(SendCommunicationRequest request) =>
        (request.To ?? Array.Empty<string>())
            .Concat(request.Cc ?? Array.Empty<string>())
            .Concat(request.Bcc ?? Array.Empty<string>())
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(CommunicationParticipantIndexer.NormalizeAddress)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The refusal of a Message filed under no record whose owner did not resolve (<see cref="ResolveOutboundOwnerAsync"/>): the
    /// Direct message owner team is not set up or cannot be used (409), or could not be read (503). The code is the lookup's own
    /// when the owner step names one (<see cref="Access.DirectMessageOwnerStep.CheckBeforeSendAsync"/>), else the resolver's
    /// <paramref name="refusalCode"/>. Nothing has been sent or written.
    /// </summary>
    private async Task<SdapProblemException> DirectMessagesUnavailableProblemAsync(
        string refusalCode, string correlationId, CancellationToken ct)
    {
        var check = _directMessageOwnerStep is null ? null : await _directMessageOwnerStep.CheckBeforeSendAsync(ct);
        var transient = check is { CanSend: false }
            ? check.IsTransient
            : refusalCode == Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.DirectTeamUnavailable;
        var code = check?.RefusalCode ?? refusalCode;
        return new SdapProblemException(
            code: code,
            title: transient ? "Direct messages are temporarily unavailable" : "Direct messages are not set up",
            detail: transient
                ? "The message was not sent: direct messaging could not be checked right now. Try again in a moment."
                : "The message was not sent: direct messaging is not fully set up in this environment. Contact your administrator.",
            statusCode: transient ? 503 : 409,
            extensions: new Dictionary<string, object>
            {
                ["correlationId"] = correlationId,
                ["reasonCode"] = code,
            });
    }

    /// <summary>
    /// fm task 054 piece 3a: the one step after a message joins a thread (<see cref="Access.DirectMessageOwnerStep.GrantThenOwnDirectAsync"/>).
    /// A construction without the step keeps the bare grant.
    /// </summary>
    /// <param name="deferOwner">A path that still writes the message's content rows (the Message send): only the join's grant runs
    /// here, and its Direct join is added to this list for <see cref="OwnDirectAfterContentAsync"/>. <c>null</c>: the whole step runs
    /// now.</param>
    private async Task GrantThenOwnDirectAsync(
        Guid communicationId, ThreadAssignment assignment, CancellationToken ct, List<Access.DirectOwnerJoin>? deferOwner = null)
    {
        if (_directMessageOwnerStep is not null && deferOwner is not null)
        {
            if (await _directMessageOwnerStep.GrantAtJoinAsync(communicationId, assignment, ct) is { } join)
                deferOwner.Add(join);
        }
        else if (_directMessageOwnerStep is not null)
            await _directMessageOwnerStep.GrantThenOwnDirectAsync(communicationId, assignment, ct);
        else if (_directThreadAccess is not null)
            await _directThreadAccess.GrantMessageAccessAsync(communicationId, assignment.AtJoin(), ct);
    }

    /// <summary>
    /// fm task 054 (F1): the owner part of the step for a Message send's Direct join (<see cref="Access.DirectMessageOwnerStep.OwnDirectAfterContentAsync"/>),
    /// once the send has written its attachment rows and its participant index, so they move with the message and its second grant
    /// covers them. It runs BEFORE enrichment (#4211), whose rows <see cref="GrantDirectContentAfterEnrichmentAsync"/> grants.
    /// Best-effort, non-fatal (NFR-02): the message is already sent and persisted. <c>true</c> when that second grant ran.
    /// </summary>
    private async Task<bool> OwnDirectAfterContentAsync(Access.DirectOwnerJoin? join, string correlationId, CancellationToken ct)
    {
        if (join is null || _directMessageOwnerStep is null)
            return false;

        try
        {
            return await _directMessageOwnerStep.OwnDirectAfterContentAsync(join, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Direct owner step failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                correlationId, join.CommunicationId);
            return false;
        }
    }

    /// <summary>
    /// #4211 (owner, 2026-12-15): a Message send's owner step now runs before enrichment, so the rows enrichment writes (a review
    /// log) did not exist when the step's second grant ran. The join's grant runs once more after enrichment so its participants
    /// read them, as they did when the step ran last. Best-effort, non-fatal (NFR-02); the share job repairs a grant that fails.
    /// </summary>
    private async Task GrantDirectContentAfterEnrichmentAsync(
        Guid? communicationId, ThreadAssignment? assignment, string correlationId, CancellationToken ct)
    {
        if (communicationId is not { } message || assignment is null || _directThreadAccess is null)
            return;

        try
        {
            await _directThreadAccess.GrantMessageAccessAsync(message, assignment, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Direct grant after enrichment failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                correlationId, message);
        }
    }

    /// <summary>#4504: <see cref="GrantDirectContentAfterEnrichmentAsync"/> for the post-send job, on the join the request made: its
    /// thread and the readers it decided. It adds no reader to a message (<see cref="ThreadAssignment.ReadersSettled"/>). A message
    /// with no Direct join has no grant here.</summary>
    internal Task GrantSentMessageAfterEnrichmentAsync(
        Guid communicationId, CommunicationPostSendMessage sent, string correlationId, CancellationToken ct) =>
        GrantDirectContentAfterEnrichmentAsync(
            communicationId,
            sent.DirectThreadId is { } threadId ? ThreadAssignment.DirectJoined(threadId, sent.Readers, sent.Pair) : null,
            correlationId, ct);

    /// <summary>#4501: shares a Direct join's stored files with its message's readers
    /// (<see cref="Access.IDirectThreadAccessService.GrantMessageAttachmentAccessAsync"/>). Best-effort, non-fatal (NFR-02).</summary>
    private async Task GrantMessageAttachmentsAsync(Access.DirectOwnerJoin? join, string correlationId, CancellationToken ct)
    {
        if (join is null || _directThreadAccess is null)
            return;

        try
        {
            await _directThreadAccess.GrantMessageAttachmentAccessAsync(join.CommunicationId, join.Assignment, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Sharing the message's attachments failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                correlationId, join.CommunicationId);
        }
    }

    /// <summary>
    /// The thread step of <see cref="SendMessageAsync"/> (task 054a piece 2b). An outbound Direct send
    /// (<see cref="IsOutboundDirectSend"/>) whose one recipient resolves and whose pair's thread passes the Direct-pair shape rule
    /// (<see cref="FindDirectPairThreadAsync"/>) is filed into that thread through the respond path's explicit join
    /// (<see cref="AssignExplicitThreadAsync"/>: the join, the Direct filing stamp in the same update as the thread lookup, then
    /// the grant), naming the routed pair: the join files the message only when its own read of the thread still shows a strict
    /// Direct thread of exactly that pair, and otherwise refuses before any write (one Information
    /// <see cref="PairFilingRefusedEventCode"/>). Every other send, an outbound Direct send that does not resolve, and a refused
    /// join take <see cref="ResolveOutboundMessageThreadAsync"/>; for an outbound Direct send it creates a new Direct thread (r4
    /// task 022). Never throws. #4114 / #4212: when a send filed under no record ends in no thread (that create faults, or the pair's
    /// or the named thread's stamp faults), the result is <c>NotFiled</c>, and <see cref="SendMessageAsync"/> fails the send (nobody
    /// could read the message).
    /// <para>fm task 054 (F1): the join grants only. Its Direct join is returned for <see cref="OwnDirectAfterContentAsync"/>, which
    /// the send runs once its content rows are written; <c>null</c> when the message joined no Direct audience. Also returns the
    /// thread the message was filed into (<c>null</c> when none), for the internal-only floor (r4 task 022).</para>
    /// </summary>
    private async Task<SentMessageThread> ResolveSentMessageThreadAsync(
        Guid communicationId, SendCommunicationRequest request, DataverseEntity preparedRecord, Guid senderSystemUserId,
        HttpContext sentBy, string correlationId, CancellationToken ct)
    {
        var deferOwner = new List<Access.DirectOwnerJoin>(1);
        var stampFaults = new List<Exception>(1); // #4318: why a named thread was not stamped
        var outboundDirect = IsOutboundDirectSend(request, preparedRecord);
        string? notRoutedReason = null;
        if (outboundDirect)
        {
            var (pairRoute, skipReason) = await FindDirectPairThreadAsync(communicationId, request, senderSystemUserId, correlationId, ct);
            notRoutedReason = skipReason;
            if (pairRoute is { } pair)
            {
                try
                {
                    // #4212: a stamp fault that is not a refusal files and grants nothing (null), so nobody could read the message.
                    var paired = await AssignExplicitThreadAsync(
                        communicationId, pair.ThreadId, correlationId, ct, filing: "outbound Direct pair thread",
                        expected: new Access.ExpectedDirectPair(senderSystemUserId, pair.Recipient), deferOwner: deferOwner);
                    return paired is null
                        ? new SentMessageThread(null, null, RecipientsNotReached: null, SenderOnly: false, NotFiled: true)
                        : new SentMessageThread(deferOwner.LastOrDefault(), paired, RecipientsNotReached: null, SenderOnly: false, PairRouted: true);
                }
                catch (Access.DirectPairFilingRefusedException refused)
                {
                    // Fix round 2 (F2-2): the join refused before any write — nothing filed, nothing granted — so today's path runs.
                    // A read fault before the write (F-2b-1) is the same refusal, logged as a Warning with its fault.
                    _logger.Log(
                        refused.Reason == Access.DirectPairFilingRefusedException.ReadFault ? LogLevel.Warning : LogLevel.Information,
                        PairFilingRefusedEvent,
                        refused.InnerException,
                        "{EventCode}: outbound Direct message {CommunicationId} was not filed into Direct thread {ThreadId} ({Reason}); " +
                        "filed by the thread resolver instead | CorrelationId: {CorrelationId}",
                        PairFilingRefusedEventCode, communicationId, refused.ThreadId, refused.Reason, correlationId);
                    notRoutedReason = refused.Reason == Access.DirectPairFilingRefusedException.ReadFault
                        ? PairRoutingSkipReason.PairThreadUnread
                        : PairRoutingSkipReason.PairJoinRefused;
                }
            }
        }

        // r4 task 022 (owner, 2026-12-10 and 2026-12-11): a send filed under no record that was not routed to a pair gets a new
        // Direct thread of its own, OWNED BY THE SENDER, so the Direct grant (its owner and shares) lets the sender read what they
        // sent. It reaches nobody else: no recipient is granted, so none is notified, and the response tells the sender who was not
        // reached and why (RecipientsNotReached).
        var joined = new List<ThreadAssignment>();
        var threadId = await ResolveOutboundMessageThreadAsync(
            communicationId, request, correlationId, ct, deferOwner: deferOwner, createWhenNoChannelKey: outboundDirect,
            directThreadOwner: outboundDirect ? senderSystemUserId : null, joined: joined, faults: stampFaults,
            senderMayNameRecord: SenderMayRead(sentBy));
        // #4114 / #4212: filed under no record and into no thread (a create that faulted, or a named ThreadId whose stamp faulted).
        var notFiled = threadId is null && IsUnfiledMessageSend(request, preparedRecord);
        // #4211 (reviews): a named thread the reply joined that is not anchored to a record: a Direct thread, or a join that grants
        // nobody (an untyped thread, or a record thread whose typed regarding was cleared). A join to a record that owns what is filed
        // under it files the reply under that record, whose members read it; a join to a thread anchored to anything else (a contact,
        // an account, an organization) files nothing, so an unfiled reply stays unfiled.
        var joinedUnanchored = joined.Any(j => j.Audience != ThreadGrantAudience.AnchorRecordMembers
            || (IsUnfiledMessageSend(request, preparedRecord)
                && !Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(j.AnchorEntityType)));
        return outboundDirect
            ? new SentMessageThread(deferOwner.LastOrDefault(), threadId, RecipientsNotReachedFor(request, notRoutedReason), SenderOnly: true, notFiled)
            : new SentMessageThread(
                deferOwner.LastOrDefault(), threadId, RecipientsNotReached: null, SenderOnly: false, notFiled, joinedUnanchored,
                ThreadRefused: notFiled && stampFaults.Any(IsThreadRefusal),
                Anchor: joined.LastOrDefault() is { AnchorEntityType: { } anchorType, AnchorRecordId: { } anchorId }
                    ? (anchorType, anchorId)
                    : null);
    }

    /// <summary>
    /// #4318: whether a thread stamp fault is a refusal every retry would get again: the join's typed owner refusal. The refusals that
    /// report, or may report, something that could not be READ this time are not (#4641 adds the restricted-content team's, whose parent
    /// chain may be unread, and the communication filing's), and neither is any other fault: those keep "Try again".
    /// </summary>
    private static bool IsThreadRefusal(Exception fault) =>
        fault is Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException
        {
            RefusalCode: not (Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.DirectTeamUnavailable
                or Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined
                or Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved
                or Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.CommunicationFilingUnresolved)
        };

    /// <summary>
    /// Where <see cref="ResolveSentMessageThreadAsync"/> filed a sent Message: its Direct join (for <see cref="OwnDirectAfterContentAsync"/>),
    /// its thread (<c>null</c> when none), the recipients it did not reach, and whether only the sender can read it (an outbound Direct
    /// send not routed to its pair, r4 task 022): then nobody is notified. <c>NotFiled</c> (#4114, #4212): filed under no record and into
    /// no thread, so nobody could read it; <see cref="SendMessageAsync"/> fails the send. <c>JoinedUnanchored</c> (#4211): a named
    /// thread not anchored to a record was joined, so the message is read only through that thread's grant (or nobody's).
    /// <c>PairRouted</c> (#4211): filed into its pair's Direct thread, so its sender's Read is checked after the owner step.
    /// <c>ThreadRefused</c> (#4318): <c>NotFiled</c> because the thread refused it, which a retry does not change.
    /// <c>Anchor</c> (#4654): the record the joined thread is filed under, or <c>null</c>.
    /// </summary>
    private sealed record SentMessageThread(
        Access.DirectOwnerJoin? Join, Guid? ThreadId, IReadOnlyList<RecipientNotReached>? RecipientsNotReached, bool SenderOnly,
        bool NotFiled = false, bool JoinedUnanchored = false, bool PairRouted = false,
        bool ThreadRefused = false, (string EntityType, Guid RecordId)? Anchor = null);

    /// <summary>
    /// Whether the readers of a just-joined Message are known: always for one filed under a record. One filed under no record is read
    /// only by the people it is shared with, so its join must have read them (<see cref="Access.DirectJoinReaders.Known"/>); a join
    /// that grants nobody read none. A construction without the owner step hands over no join, and nothing is asked of it.
    /// </summary>
    private bool ReadersAreKnown(SentMessageThread sent, DataverseEntity preparedRecord) =>
        _directMessageOwnerStep is null
        || !IsMessageFiledUnderNoRecord(preparedRecord)
        || sent.Join?.Assignment.JoinReaders is { Known: true };

    /// <summary>
    /// r4 task 022 (owner, 2026-12-11): the recipients an outbound Direct send did not reach, each with the reason the sender is shown.
    /// <c>null</c> when there is nobody to name: no address, or the one address is the sender's own.
    /// </summary>
    internal static IReadOnlyList<RecipientNotReached>? RecipientsNotReachedFor(SendCommunicationRequest request, string? notRoutedReason)
    {
        if (string.IsNullOrEmpty(notRoutedReason) || notRoutedReason == PairRoutingSkipReason.RecipientIsSender)
            return null;
        var addresses = DistinctRecipientAddresses(request);
        if (addresses.Count == 0)
            return null;
        var reason = RecipientNotReached.ReasonFor(notRoutedReason);
        return addresses.Select(address => RecipientNotReached.Of(address, reason)).ToList();
    }

    /// <summary>
    /// The Direct thread of the pair (sender, recipient) for an outbound Direct send and the mapped recipient, or <c>null</c> for
    /// today's path. The recipient is resolved on the server (<see cref="ResolveDirectRecipientAsync"/>); then
    /// <see cref="IDirectThreadAccessService.FindOrCreateDirectThreadAsync"/> answers the pair's thread, which is used only when
    /// the Direct-pair shape rule (<see cref="Access.DirectMessageRecipient.ReadStrictPairShapeAsync"/>) finds it a strict pair
    /// AND its two participants are exactly the sender and the mapped recipient. Best-effort (NFR-02): a refusal logs one
    /// Information <see cref="PairRoutingSkippedEventCode"/> with its reason; a fault resolving the recipient one Warning
    /// <see cref="PairRoutingUnresolvedEventCode"/>; a fault of the find-or-create one Warning <see cref="PairThreadFailedEventCode"/>;
    /// a fault reading the found thread one Warning <see cref="PairThreadUnreadEventCode"/>. None of them fails the send. Writes
    /// nothing itself and assigns no owner.
    /// </summary>
    private async Task<((Guid ThreadId, Guid Recipient)? Pair, string NotRoutedReason)> FindDirectPairThreadAsync(
        Guid communicationId, SendCommunicationRequest request, Guid senderSystemUserId, string correlationId, CancellationToken ct)
    {
        if (_directThreadAccess is null || _contactIdentities is null || _recordShares is null)
        {
            SkipPairRouting(PairRoutingSkipReason.NotConfigured, communicationId, correlationId);
            return (null, PairRoutingSkipReason.NotConfigured);
        }

        // Fix round 2 (F2-5): the caller's cancellation is not a fault. The message is already sent and persisted and this step
        // never throws, so a cancelled routing returns quietly — no Warning — and the message takes today's path, which handles
        // the cancellation as it always has.
        (string? SkipReason, Guid Recipient) resolved;
        try
        {
            resolved = await ResolveDirectRecipientAsync(request, senderSystemUserId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, PairRoutingSkipReason.Cancelled);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                PairRoutingUnresolvedEvent,
                ex,
                "{EventCode}: the recipient of outbound Direct message {CommunicationId} could not be resolved; filed by the " +
                "thread resolver instead | CorrelationId: {CorrelationId}",
                PairRoutingUnresolvedEventCode, communicationId, correlationId);
            return (null, PairRoutingSkipReason.RecipientUnresolved);
        }

        if (resolved.SkipReason is { } reason)
        {
            SkipPairRouting(reason, communicationId, correlationId);
            return (null, reason);
        }

        Guid pairThreadId;
        try
        {
            pairThreadId = await _directThreadAccess.FindOrCreateDirectThreadAsync(senderSystemUserId, resolved.Recipient, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, PairRoutingSkipReason.Cancelled);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                PairThreadFailedEvent,
                ex,
                "{EventCode}: the Direct thread of outbound Direct message {CommunicationId} could not be found or created; " +
                "filed by the thread resolver instead | CorrelationId: {CorrelationId}",
                PairThreadFailedEventCode, communicationId, correlationId);
            return (null, PairRoutingSkipReason.PairThreadFailed);
        }

        // F1-a (fix round 1): the found thread is joined only when it is a strict pair of exactly these two people.
        // The shape rule answers a fault as ParticipantReadFault itself; only the caller's cancellation is thrown, and that
        // returns quietly as above.
        Access.DirectPairShape shape;
        try
        {
            shape = await Access.DirectMessageRecipient.ReadStrictPairShapeAsync(_genericEntityService, _recordShares, pairThreadId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, PairRoutingSkipReason.Cancelled);
        }

        if (shape.Reason == Access.DirectPairShapeReason.ParticipantReadFault)
        {
            _logger.LogWarning(
                PairThreadUnreadEvent,
                shape.Fault,
                "{EventCode}: the Direct thread {ThreadId} found for outbound Direct message {CommunicationId} could not be read; " +
                "filed by the thread resolver instead | CorrelationId: {CorrelationId}",
                PairThreadUnreadEventCode, pairThreadId, communicationId, correlationId);
            return (null, PairRoutingSkipReason.PairThreadUnread);
        }

        if (!shape.IsStrictPair)
        {
            var shapeReason = PairRoutingSkipReason.PairThreadPrefix + shape.Reason;
            SkipPairRouting(shapeReason, communicationId, correlationId);
            return (null, shapeReason);
        }

        var isThePair = (shape.OwnerId == senderSystemUserId && shape.OtherId == resolved.Recipient)
                        || (shape.OwnerId == resolved.Recipient && shape.OtherId == senderSystemUserId);
        if (!isThePair)
        {
            SkipPairRouting(PairRoutingSkipReason.PairThreadNotThePair, communicationId, correlationId);
            return (null, PairRoutingSkipReason.PairThreadNotThePair);
        }

        _logger.LogInformation(
            PairRoutedEvent,
            "{EventCode}: outbound Direct message {CommunicationId} is filed into its pair's Direct thread {ThreadId} | " +
            "CorrelationId: {CorrelationId}",
            PairRoutedEventCode, communicationId, pairThreadId, correlationId);
        return ((pairThreadId, resolved.Recipient), string.Empty);
    }

    /// <summary>
    /// The recipient of an outbound Direct send, by systemuser id, or the reason there is none. To ∪ Cc ∪ Bcc, each normalized
    /// as the participant index does (<see cref="CommunicationParticipantIndexer.NormalizeAddress"/>), empty entries dropped and
    /// duplicates counted once, must be exactly one address. It is mapped through the existing internal-user email read (the A9
    /// licensed-user read: <see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.IContactIdentityStore.FindEnabledSystemUsersByEmailAsync"/>,
    /// decided by <see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.ContactBindingDecision.MatchingEnabledSystemUserIds"/>),
    /// which must answer exactly one enabled systemuser. From there every comparison is by id: it is not the sender, and the
    /// Direct participant rule (<see cref="Access.DirectMessageRecipient.ReadEligibilityAsync"/>) reads it enabled and not an
    /// application user. A read that does not complete throws.
    /// </summary>
    private async Task<(string? SkipReason, Guid Recipient)> ResolveDirectRecipientAsync(
        SendCommunicationRequest request, Guid senderSystemUserId, CancellationToken ct)
    {
        var addresses = DistinctRecipientAddresses(request);
        if (addresses.Count != 1)
            return (PairRoutingSkipReason.NotOneAddress, Guid.Empty);

        var lookup = await _contactIdentities!.FindEnabledSystemUsersByEmailAsync(addresses[0], ct);
        if (lookup.Status != Sprk.Bff.Api.Infrastructure.ExternalAccess.LookupStatus.Read)
            throw new InvalidOperationException($"The internal-user email read did not complete ({lookup.Status}).");

        var matches = Sprk.Bff.Api.Infrastructure.ExternalAccess.ContactBindingDecision.MatchingEnabledSystemUserIds(lookup, addresses[0]);
        if (matches.Count == 0)
            return (PairRoutingSkipReason.NoInternalUser, Guid.Empty);
        if (matches.Count > 1)
            return (PairRoutingSkipReason.AmbiguousAddress, Guid.Empty);

        var recipient = matches[0];
        if (recipient == senderSystemUserId)
            return (PairRoutingSkipReason.RecipientIsSender, Guid.Empty);

        var eligibility = await Access.DirectMessageRecipient.ReadEligibilityAsync(_genericEntityService, new[] { recipient }, ct);
        return eligibility[recipient] switch
        {
            Access.ParticipantEligibility.Eligible => (null, recipient),
            Access.ParticipantEligibility.Disabled => (PairRoutingSkipReason.RecipientDisabled, Guid.Empty),
            Access.ParticipantEligibility.ApplicationUser => (PairRoutingSkipReason.RecipientApplicationUser, Guid.Empty),
            _ => (PairRoutingSkipReason.RecipientMissing, Guid.Empty),
        };
    }

    private void SkipPairRouting(string reason, Guid communicationId, string correlationId) =>
        _logger.LogInformation(
            PairRoutingSkippedEvent,
            "{EventCode}: outbound Direct message {CommunicationId} was not filed through its pair's Direct thread ({Reason}); " +
            "filed by the thread resolver instead | CorrelationId: {CorrelationId}",
            PairRoutingSkippedEventCode, communicationId, reason, correlationId);

    /// <summary>
    /// Resolves the outbound message's <c>sprk_communicationthread</c>. Two paths (task 062 / FR-12):
    /// <b>(1) Explicit target</b> — when <see cref="SendCommunicationRequest.ThreadId"/> is supplied (the
    /// "respond into the current thread" case), the lookup is stamped DIRECTLY to that thread, bypassing the
    /// thread find-or-create resolver below entirely (R1 has no live channel — see the field's doc
    /// comment). <b>(2) Find-or-create</b> — otherwise, the task-040
    /// <see cref="IThreadResolver"/> with no channel key: <paramref name="createWhenNoChannelKey"/> creates a new thread, else the
    /// fallback ladder files the message into its record's default thread (r4 task 022). Both paths are best-effort /
    /// non-fatal (NFR-02) — a resolve failure MUST NOT fail the send. <paramref name="direction"/> is the row's
    /// direction (Outgoing for every send path; the external thread post passes its computed one).
    /// <paramref name="requireOpenDefaultThread"/> (D8; the external thread post only) makes the record-default-thread
    /// step join only an EXPLICITLY Open default thread, else find-or-create a new Open one. Returns the resolved thread id (or null
    /// on failure/no resolver) so the caller can chain the task-043 Direct-thread message access grant.
    /// <paramref name="deferOwner"/>: see <see cref="GrantThenOwnDirectAsync"/>. <paramref name="faults"/>: see <see cref="AssignExplicitThreadAsync"/>.
    /// </summary>
    private async Task<Guid?> ResolveOutboundMessageThreadAsync(
        Guid communicationId, SendCommunicationRequest request, string correlationId, CancellationToken ct,
        CommunicationDirection direction = CommunicationDirection.Outgoing, bool requireOpenDefaultThread = false,
        List<Access.DirectOwnerJoin>? deferOwner = null, bool createWhenNoChannelKey = false, Guid? directThreadOwner = null,
        List<ThreadAssignment>? joined = null, List<Exception>? faults = null,
        Func<string, Guid, CancellationToken, Task<bool>>? senderMayNameRecord = null)
    {
        if (request.ThreadId.HasValue)
        {
            return await AssignExplicitThreadAsync(
                communicationId, request.ThreadId.Value, correlationId, ct, deferOwner: deferOwner, joined: joined, faults: faults);
        }

        if (_threadResolver is null)
            return null;

        try
        {
            var envelope = new NormalizedMessage
            {
                Direction = direction,
                Subject = request.Subject,
            };

            var assignment = await _threadResolver.ResolveAndAssignAsync(
                new ThreadResolutionRequest
                {
                    CommunicationId = communicationId,
                    ChannelType = CommunicationType.Message,
                    Direction = direction,
                    Message = envelope,
                    RequireOpenDefaultThread = requireOpenDefaultThread,
                    CreateWhenNoChannelKey = createWhenNoChannelKey,
                    DirectThreadOwnerSystemUserId = directThreadOwner,
                    SenderMayNameRecord = senderMayNameRecord,
                },
                ct);

            // task 043 CRITICAL RISK fix: sprk_communication is User-level and this message is owned by the
            // app-only identity, so a Direct-thread message is invisible to BOTH participants under the
            // impersonated read (task 050) unless explicitly shared. Best-effort inside GrantMessageAccessAsync
            // itself (failures are logged and swallowed). #1629: the audience is the one the join fixed.
            // fm 054 piece 3a: the owner step grants first, then assigns a Direct message filed under nothing to the Direct team
            // (for a Message send, after its content rows: deferOwner).
            if (assignment is not null)
                await GrantThenOwnDirectAsync(communicationId, assignment, ct, deferOwner);

            return assignment?.ThreadId;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Thread resolution failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                correlationId, communicationId);
            return null;
        }
    }

    /// <summary>
    /// R1 "respond into the current thread" explicit-target path (task 062 / FR-12). Stamps
    /// <c>sprk_communication.sprk_communicationthread</c> directly to <paramref name="threadId"/> — no
    /// find-or-create, no thread key lookup (see <see cref="SendCommunicationRequest.ThreadId"/> for the
    /// R1-vs-R2 scope note). Chains the SAME task-043 Direct-thread message-access grant the find-or-create
    /// path uses, so a message stamped this way is equally visible under the impersonated read (task 050).
    /// Best-effort / non-fatal (NFR-02): a stamp failure MUST NOT fail the already-sent + persisted message.
    /// <para>Task 054a piece 2b: the outbound Direct pair routing files through here too. <paramref name="filing"/> names the path in
    /// the log; <paramref name="expected"/> is the pair it routed to. The join then files only into a strict Direct thread of
    /// exactly that pair, as its own read shows; otherwise it writes and grants nothing and
    /// <see cref="Access.DirectPairFilingRefusedException"/> propagates to the caller, which files the message by today's path.
    /// Every other fault is caught here as before. A respond passes neither.</para>
    /// <para><paramref name="deferOwner"/>: see <see cref="GrantThenOwnDirectAsync"/>. <paramref name="faults"/> (#4318) receives the
    /// fault caught here, so a send that must fail for it can tell a refusal from a fault worth retrying.</para>
    /// </summary>
    private async Task<Guid?> AssignExplicitThreadAsync(
        Guid communicationId, Guid threadId, string correlationId, CancellationToken ct,
        string filing = "respond-into-thread", Access.ExpectedDirectPair? expected = null,
        List<Access.DirectOwnerJoin>? deferOwner = null, List<ThreadAssignment>? joined = null, List<Exception>? faults = null)
    {
        try
        {
            // Task 146 / S6: joining a RECORD thread files the message under the thread's record — the same shared
            // step the resolver's JOIN path takes (owner re-derived before the stamp; a refusal stamps nothing and
            // lands in the best-effort catch below, leaving the sent message unthreaded rather than mis-owned). #2091: then
            // the step after a re-file (its mirror, what is filed under it, its gate Decision Records), never thrown.
            // Task 054: a message joining a Direct thread gets its two participants in this same update.
            var assignment = await ThreadResolver.JoinThreadAsync(
                _genericEntityService,
                _ownership,
                _scopeFactory,
                _logger,
                _recordShares,
                communicationId,
                threadId,
                (alongside, token) => Access.DirectMessageRecipient.WriteThreadFilingAsync(
                    _genericEntityService, _logger, communicationId, threadId, alongside, token),
                ct,
                expected);

            _logger.LogInformation(
                "Stamped explicit thread target {ThreadId} ({Filing}) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                threadId, filing, communicationId, correlationId);

            // task 043 CRITICAL RISK fix applies here too — grant this ONE message to the target thread's audience as the
            // stamp read it (#1629: Direct two-party list, the anchor record's grantees, or nobody; never re-read).
            // fm 054 piece 3a: through the owner step (grant first, then the Direct team for a Direct message filed under nothing;
            // for a Message send, after its content rows: deferOwner).
            await GrantThenOwnDirectAsync(communicationId, assignment, ct, deferOwner);
            joined?.Add(assignment);

            return threadId;
        }
        catch (Exception ex) when (ex is not Access.DirectPairFilingRefusedException)
        {
            _logger.LogWarning(
                ex,
                "Explicit thread stamp failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}, ThreadId: {ThreadId}",
                correlationId, communicationId, threadId);
            faults?.Add(ex);
            return null;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────────────────────────
    // External-plane thread post (spaarke-SPA-external-access-platform-r3 task 034, FR-11)
    // ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The longest body an external thread post may carry (FR-11; the column itself holds 100,000).</summary>
    public const int MaxThreadPostBodyLength = 10_000;

    /// <summary>
    /// spaarke-ip-module-r1 task 032 fix (uac-r2 review F4): <c>true</c> for a regarding type <see cref="PostToRecordThreadAsync"/>
    /// never files a post under: a secure root no external grant can name (<c>SecureChildLineage.IsNonGrantRoot</c>, the IP family)
    /// or a table an external caller never reads (<c>SecureChildLineage.NeverExternalTables</c>, the IP right and its children).
    /// </summary>
    internal static bool IsNeverAnExternalThreadPostTarget(string regardingEntityType) =>
        Sprk.Bff.Api.Services.Access.SecureChildLineage.IsNonGrantRoot(regardingEntityType)
        || Sprk.Bff.Api.Services.Access.SecureChildLineage.NeverExternalTables.Contains(regardingEntityType);

    /// <summary>
    /// Posts a message to a record's thread AS the resolved external-plane caller (FR-11): ONE <c>sprk_communication</c>
    /// (type Message) regarding the record, and nothing sent anywhere — no channel dispatch, no Graph, no OBO.
    /// The caller (the external route) has already decided the record is in the author's accessible set with Create.
    /// </summary>
    /// <remarks>
    /// <para><b>Same pipeline, no send.</b> The row is filed by the SAME steps every outbound communication takes:
    /// <see cref="ResolveOutboundOwnerAsync"/> (ADR-024 regarding lookup through <see cref="RegardingLookupMap"/>, the FR-26
    /// core-ancestor stamp, the denormalized regarding fields, then the owner — the record's team; a refusal is a 409 and
    /// nothing is written). Thread assignment is the existing best-effort message-thread step: with no channel key the
    /// resolver files the post in the record's default thread (Tier 2), as an outbound chat message with no channel key is.</para>
    /// <para><b>Author.</b> From the resolved principal only (FR-11, FR-25): the creator stamp is
    /// <see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDataService.StampCreator(Entity, Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrincipal)"/>
    /// (<c>sprk_createdbyperson</c> or <c>sprk_createdbycontact</c>), decided BEFORE anything is read or written, so an
    /// unattributable principal writes nothing. A systemuser author is also <c>sprk_sentby</c> (the sender name the
    /// thread reads show). A contact author's post is Incoming / Delivered (a message the organisation received, as an
    /// inbound one is); a systemuser's is Outgoing / Send. Both statuses are on the external read's allow-list.</para>
    /// <para><b>Plain text only.</b> The body is stored verbatim with <c>sprk_bodyformat</c> = PlainText, whatever it
    /// contains, so markup or script in it is text to every reader (each renderer escapes a plain-text body; the external
    /// read returns the format with the body). Posts are never internal-only: <c>sprk_isinternalonly</c> is written
    /// <c>false</c> explicitly, because the external read hides a row whose flag is unset from every contact.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The author is not attributable (nothing read or written).</exception>
    /// <exception cref="SdapProblemException">400 invalid input; 409 owner refusal; 502 core-ancestor failure.</exception>
    public async Task<ThreadPostResult> PostToRecordThreadAsync(
        string regardingEntityType,
        Guid regardingId,
        string body,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrincipal author,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(author);

        // FR-25: decide the creator stamp before any read or write — an unattributable principal never writes.
        Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDataService.EnsureCanStampCreator(author);

        var correlationId = Guid.NewGuid().ToString("D");

        // spaarke-ip-module-r1 task 032 fix (uac-r2 review F4): this is the app-only EXTERNAL-plane post, so a record no external
        // grant can name is refused HERE, not only by the route's fixed root list: the IP family (SecureChildLineage.NonGrantRoots)
        // and every table an external caller never reads (NeverExternalTables: the IP right and its children among them). Since
        // task 032 RegardingLookupMap lists the IP family and right for the internal writers; it is no external allow-list.
        if (string.IsNullOrWhiteSpace(regardingEntityType)
            || !RegardingLookupMap.ContainsKey(regardingEntityType)
            || IsNeverAnExternalThreadPostTarget(regardingEntityType)
            || regardingId == Guid.Empty)
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: "A thread post needs a supported regarding record.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        if (string.IsNullOrWhiteSpace(body) || body.Length > MaxThreadPostBodyLength)
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: $"A message body of 1 to {MaxThreadPostBodyLength} characters is required.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        const string subject = "(No Subject)";
        var fromContact = author.SystemUserId is null;
        var direction = fromContact ? CommunicationDirection.Incoming : CommunicationDirection.Outgoing;
        var status = fromContact ? CommunicationStatus.Delivered : CommunicationStatus.Send;
        var postedAt = DateTimeOffset.UtcNow;

        // The filing input, in the shape the shared filing step reads (associations[0] = the regarding record).
        var request = new SendCommunicationRequest
        {
            To = Array.Empty<string>(),
            Subject = subject,
            Body = body,
            BodyFormat = BodyFormat.PlainText,
            CommunicationType = CommunicationType.Message,
            Associations = new[] { new CommunicationAssociation { EntityType = regardingEntityType, EntityId = regardingId } },
            CorrelationId = correlationId,
        };

        var communication = new DataverseEntity("sprk_communication")
        {
            ["sprk_name"] = $"Message: {subject}",
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message),   // 100000004
            ["statuscode"] = new OptionSetValue((int)status),
            ["statecode"] = new OptionSetValue(0), // Active
            ["sprk_direction"] = new OptionSetValue((int)direction),
            ["sprk_bodyformat"] = new OptionSetValue((int)BodyFormat.PlainText),
            ["sprk_subject"] = subject,
            ["sprk_body"] = body,
            ["sprk_isinternalonly"] = false,
            ["sprk_sentat"] = postedAt.UtcDateTime,
            ["sprk_correlationid"] = correlationId,
        };

        if (!string.IsNullOrWhiteSpace(author.Email))
            communication["sprk_from"] = author.Email;
        if (author.SystemUserId is { } sentBy)
            communication["sprk_sentby"] = new EntityReference("systemuser", sentBy);

        // Regarding + core ancestor + owner (task 146) — the shared filing step. A refusal throws before the create.
        // sentBy null: the route has checked the author's access to this record, and there is no caller token to ask with.
        var owner = await ResolveOutboundOwnerAsync(communication, request, sentBy: null, correlationId, ct);
        owner.ApplyTo(communication);

        // The author, last, so no earlier step can leave another creator on the row.
        Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDataService.StampCreator(communication, author);

        var communicationId = await _genericEntityService.CreateAsync(communication, ct);

        _logger.LogInformation(
            "External thread post created | Id: {CommunicationId}, Regarding: {EntityType}:{RegardingId}, AuthorKind: {Kind}, CorrelationId: {CorrelationId}",
            communicationId, regardingEntityType, regardingId, fromContact ? "contact" : "systemuser", correlationId);

        // #4948: the shared after-create step, before the thread step.
        if (_restamp is not null)
        {
            await _restamp.RestampAfterCreateAsync(
                "sprk_communication", communicationId, communication.Attributes.Keys.ToArray(), _logger, "Communication", correlationId);
        }

        // The record's default thread, best-effort (NFR-02) for a send. D8 (task 065 fix round 6): a partner's post joins only
        // an EXPLICITLY Open default thread, else a new Open one is found-or-created, so it is never filed into a Private
        // default thread the author cannot read back.
        var threadId = await ResolveOutboundMessageThreadAsync(
            communicationId, request, correlationId, ct, direction, requireOpenDefaultThread: true);

        // F2 (fix round 6): a row with no thread is invisible to every external reader (D7: no thread = hidden), so a 201 would
        // acknowledge a post nobody can see. The best-effort thread step failed, so retire the row and tell the caller to retry.
        if (threadId is null)
        {
            // CancellationToken.None: the thread step swallows a client abort and returns null; the retire must still land, or an
            // active threadless row is left behind (task 065 final re-check K2).
            await RetirePostWithoutThreadAsync(communicationId, correlationId, CancellationToken.None);
            throw new SdapProblemException(
                code: ThreadUnavailableCode,
                title: "Service Unavailable",
                detail: "The message could not be filed into a conversation. Nothing was posted; please try again.",
                statusCode: 503,
                extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });
        }

        // #4644: a post is a message in the conversation like any other, so the people in it are told. #4678: in the CommunicationPostSend
        // job, so the author does not wait for it. Never throws; the row is committed, so a caller that has gone away does not stop it.
        if (_arrivedProducer is not null)
            await AnnounceThreadPostAsync(_arrivedProducer, communicationId, correlationId);

        return new ThreadPostResult(communicationId, postedAt, subject, body, BodyFormat.PlainText, direction, threadId);
    }

    /// <summary>
    /// #4678: queues the announcement of a thread post, and nothing else (a post is not enriched and grants nobody). When the job cannot
    /// be queued it is announced here instead, as a sent Message is.
    /// </summary>
    private async Task AnnounceThreadPostAsync(CommunicationArrivedProducer arrived, Guid communicationId, string correlationId)
    {
        if (await TryEnqueuePostSendAsync(
                new CommunicationPostSendPayload(
                    communicationId, RequestedByObjectId: null, Archive: false, Enrich: false, CreateThreadPrivate: false,
                    Message: new CommunicationPostSendMessage(Announce: true)),
                correlationId))
        {
            return;
        }

        // Null: a job whose submit landed late already has the work.
        if (await ClaimInlinePostSendAsync(communicationId, correlationId) is not { } owner)
            return;

        await arrived.EmitCommunicationArrivedAsync(communicationId, CancellationToken.None);
        await CompleteInlinePostSendAsync(communicationId, owner, correlationId, archived: true, enriched: false);
    }

    /// <summary>The 503 problem code of an external thread post whose thread step failed (retryable; the row was retired).</summary>
    public const string ThreadUnavailableCode = "EXT_MESSAGES_THREAD_UNAVAILABLE";

    /// <summary>
    /// Deactivates (soft-deletes: statecode Inactive, statuscode Deleted) an external post whose thread could not be resolved.
    /// A fault is logged, never thrown: the caller answers 503 either way, and the row stays hidden from every external reader
    /// (no thread) and out of every active-only read once retired.
    /// </summary>
    private async Task RetirePostWithoutThreadAsync(Guid communicationId, string correlationId, CancellationToken ct)
    {
        try
        {
            await _genericEntityService.UpdateAsync(
                "sprk_communication",
                communicationId,
                new Dictionary<string, object>
                {
                    ["statecode"] = new OptionSetValue(1), // Inactive
                    ["statuscode"] = new OptionSetValue((int)CommunicationStatus.Deleted),
                },
                ct);
            _logger.LogWarning(
                "External thread post {CommunicationId} had no thread; the row was deactivated and the caller told to retry | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "External thread post {CommunicationId} had no thread and could not be deactivated | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
        }
    }

    /// <summary>The refusal of an email from a shared mailbox whose communication account is not enabled for sending (#5147): raised before
    /// anything is sent or written.</summary>
    internal const string MailboxSendDisabledCode = "MAILBOX_SEND_DISABLED";

    /// <summary>
    /// Sends a communication via Microsoft Graph sendMail API.
    /// Validates the request, resolves the sender, constructs a Graph Message, and sends.
    /// On failure, throws SdapProblemException immediately (no retry).
    /// When SendMode is User, uses OBO flow to send as the authenticated user.
    /// </summary>
    /// <param name="request">The send communication request.</param>
    /// <param name="httpContext">HttpContext for OBO token resolution (required when SendMode is User).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>SendCommunicationResponse on success.</returns>
    /// <exception cref="SdapProblemException">Thrown for validation errors, invalid sender, or Graph failures.</exception>
    public async Task<SendCommunicationResponse> SendAsync(
        SendCommunicationRequest request,
        HttpContext? httpContext = null,
        CancellationToken cancellationToken = default)
    {
        var correlationId = request.CorrelationId ?? Guid.NewGuid().ToString("N");

        _logger.LogInformation(
            "Sending communication | CorrelationId: {CorrelationId}, To: {RecipientCount}, Type: {Type}, SendMode: {SendMode}",
            correlationId,
            request.To.Length,
            request.CommunicationType,
            request.SendMode);

        // Task 185 (owner round 98 Q4): system mail is defined for the shared-mailbox EMAIL path only. Any other path would
        // ignore the option, and so store or archive the secret it exists to keep out of storage. Refused before anything
        // is sent or written.
        if (request.SystemMail is not null
            && (request.CommunicationType != CommunicationType.Email
                || request.SendMode != SendMode.SharedMailbox
                || request.ArchiveToSpe))
        {
            throw new InvalidOperationException(
                "A system-mail send must be a shared-mailbox email that is not archived to SharePoint Embedded.");
        }

        // Admin-monitoring-list-r1 task 021: system mail without a stored body writes no record, so it cannot carry anything that is kept on
        // one or found through one. Refused before anything is sent or written.
        if (request.SystemMail is { StoredBody: null }
            && (request.Associations is { Length: > 0 }
                || request.AttachmentDocumentIds is { Length: > 0 }
                || !string.IsNullOrWhiteSpace(request.InReplyToMessageId)
                || request.InheritRegardingFromCommunicationId is not null
                || request.ThreadId is not null
                || request.PrivateContext is not null))
        {
            throw new InvalidOperationException(
                "A system-mail send without a stored body must have no association, attachment, reply parent, thread or record context.");
        }

        // Ebilling-r1 task 151c-1a (EB-D-182 (1)): the server-only send options (attachments from memory, the owner a record decides,
        // no enrichment) are defined for the send-as-user EMAIL path only, and never with an archive or system mail. Any other path
        // would ignore them and either drop the attachments or copy them into a container the unit can read. Refused before anything is
        // sent or written.
        if (request.ServerSend is not null
            && (request.CommunicationType != CommunicationType.Email
                || request.SendMode != SendMode.User
                || request.ArchiveToSpe
                || request.SystemMail is not null))
        {
            throw new InvalidOperationException(
                "A server-only send must be a send-as-user email that is not archived to SharePoint Embedded and is not system mail.");
        }

        // Spaarke-intake-pipeline-r1 task 006 (uac-r2): a reply parent set by server code is defined for a shared-mailbox email reply only.
        // Refused before anything is sent or written.
        if (request.ReplyParentSetByServer
            && (request.CommunicationType != CommunicationType.Email
                || request.SendMode != SendMode.SharedMailbox
                || string.IsNullOrWhiteSpace(request.InReplyToMessageId)))
        {
            throw new InvalidOperationException(
                "A reply parent set by server code must be on a shared-mailbox email that names its parent message.");
        }

        // Spaarke-intake-pipeline-r1 task 043: pinned attachment versions are defined for a shared-mailbox email, one complete pin per
        // attached document, in order. Refused before anything is sent or written.
        if (request.PinnedAttachments is { } pins
            && (request.CommunicationType != CommunicationType.Email
                || request.SendMode != SendMode.SharedMailbox
                || !PinsMatchAttachments(pins, request.AttachmentDocumentIds)))
        {
            throw new InvalidOperationException(
                "Pinned attachments must be on a shared-mailbox email and name each attached document, its version and its drive item.");
        }

        // ISS-010 part E (#3184): the deferred post-send tail is defined for an email and (#4504) a Message.
        // bff-performance-r1 task 021 (FR-01): since task 020 the job archives exactly the attachment versions the send read and stamps the thread the send named, so attachments and an
        // explicit thread are allowed. Server-send options (in-memory attachments the job cannot read again) and system mail keep their
        // tail inline. Refused before anything is sent.
        if (request.DeferPostSend
            && (request.CommunicationType is not (CommunicationType.Email or CommunicationType.Message)
                || request.ServerSend is not null
                || request.SystemMail is not null))
        {
            throw new InvalidOperationException(
                "A deferred post-send must be an email or a Message with no server-send options or system mail.");
        }

        // Ebilling-r1 task 151c-2 (uac-r2 K5): the batch the email is linked to and the record its owner follows are one decision made twice. If
        // both are set and they differ, the email would be owned like one batch and listed under another: refused before anything is sent or
        // written, like the owner mismatch.
        if (request.ServerSend is { BillingExportId: { } linkedBatch, OwnerFollows: { } ownerRecord }
            && linkedBatch != Guid.Empty
            && (ownerRecord.RecordId != linkedBatch
                || !string.Equals(ownerRecord.EntityLogicalName, ServerSendOptions.BillingExportEntity, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogWarning(
                "Server send REFUSED before the send: the linked batch {Batch} differs from the record the owner follows ({Entity} {Record}) | CorrelationId: {CorrelationId}",
                linkedBatch, ownerRecord.EntityLogicalName, ownerRecord.RecordId, correlationId);
            throw new SdapProblemException(
                code: ServerSendOptions.BatchMismatchCode,
                title: "Server send inputs disagree",
                detail: "The message was not sent: the batch it is linked to is not the record whose owner it follows.",
                statusCode: 409,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["reasonCode"] = ServerSendOptions.BatchMismatchCode,
                });
        }

        // Branch: MESSAGE sends take the persist-on-send path (task 051 / FR-04; no transport since r4 task 022).
        // Dispatch still flows through the SAME CommunicationChannelDispatcher (ADR-045 — no second send path);
        // this branch only supplies the messaging-specific sender-identity + persistence shape (participant, not
        // mailbox), mirroring the SendMode.User branch below.
        // fm task 056b: a request carrying a private context must be a private message (a Message into the caller's own 1:1 Direct
        // thread, nobody in To/Cc/Bcc, no association or inheritance); anything else is a 400 before anything is read or sent.
        if (request.PrivateContext is not null)
            Access.PrivateMessageSendGate.RefuseInvalidRequest(request, correlationId);

        if (request.CommunicationType == CommunicationType.Message)
        {
            return await SendMessageAsync(request, httpContext, correlationId, cancellationToken);
        }

        // field-mapping-server-write-path-r1 task 028 (FR-17): an email filed under one sprk_analysis whose subject or body is empty
        // gets it from the analysis -> communication mapping profile (fill-only; the source is read as the caller; a denied, missing
        // or faulted source leaves the request as it is). Before both email paths so a mapped subject/body is what is validated and sent.
        request = await SendTimeFieldMapping.FillEmptySubjectAndBodyAsync(
            request, httpContext, _genericEntityService, _logger, correlationId, cancellationToken);

        // Branch: User mode sends via OBO as the authenticated user
        if (request.SendMode == SendMode.User)
        {
            return await SendAsUserAsync(request, httpContext!, correlationId, cancellationToken);
        }

        // Step 1: Validate request (shared mailbox path)
        ValidateRequest(request, correlationId);

        // Step 2: Resolve sender (bff-performance-r1 task 023: before the attachments are downloaded, so a refused sender or a
        // sender at its daily limit is answered at once instead of after every attachment has been read)
        var senderResult = _senderValidator.Resolve(request.FromMailbox);
        if (!senderResult.IsValid)
        {
            _logger.LogWarning(
                "Sender validation failed | CorrelationId: {CorrelationId}, ErrorCode: {ErrorCode}, FromMailbox: {FromMailbox}",
                correlationId,
                senderResult.ErrorCode,
                request.FromMailbox);

            throw new SdapProblemException(
                code: senderResult.ErrorCode!,
                title: "Invalid Sender",
                detail: senderResult.ErrorDetail,
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }

        // Step 2b: Check that the mailbox may send (#5147) and its daily send limit. When its account cannot be read, the send goes ahead (known limit).
        CommunicationAccount? senderAccount = null;
        var setNotToSend = false;
        try
        {
            // Strict: accounts that cannot be read must not count as "no account on Yes".
            senderAccount = (await _accountService.QuerySendEnabledAccountsStrictAsync(cancellationToken))
                .FirstOrDefault(a => string.Equals(a.EmailAddress, senderResult.Email, StringComparison.OrdinalIgnoreCase));
            setNotToSend = senderAccount is null && await _accountService.IsSetNotToSendAsync(senderResult.Email!, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to retrieve sender account for daily limit check (proceeding without limit check) | CorrelationId: {CorrelationId}",
                correlationId);
        }

        if (setNotToSend)
        {
            _logger.LogWarning("The mailbox is not enabled for sending; nothing was sent | CorrelationId: {CorrelationId}", correlationId);

            throw new SdapProblemException(
                code: MailboxSendDisabledCode,
                title: "Mailbox Not Enabled for Sending",
                detail: "This mailbox is not enabled for sending. An administrator can enable it on its communication account.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }

        if (senderAccount is { DailySendLimit: > 0 } && senderAccount.SendsToday >= senderAccount.DailySendLimit)
        {
            _logger.LogWarning(
                "Daily send limit reached | CorrelationId: {CorrelationId}, AccountId: {AccountId}, SendsToday: {SendsToday}, DailySendLimit: {DailySendLimit}",
                correlationId, senderAccount.Id, senderAccount.SendsToday, senderAccount.DailySendLimit);

            throw new SdapProblemException(
                code: "DAILY_SEND_LIMIT_REACHED",
                title: "Daily Send Limit Reached",
                detail: $"This mailbox has reached its daily send limit of {senderAccount.DailySendLimit}. Sends will reset at midnight UTC.",
                statusCode: 429,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["sendsToday"] = senderAccount.SendsToday,
                    ["dailySendLimit"] = senderAccount.DailySendLimit.Value
                });
        }

        // Step 1b: Download and validate attachments (if any)
        List<ChannelAttachment>? fileAttachments = null;
        IReadOnlyList<OutboundAttachmentSource>? attachmentSources = null;
        if (request.AttachmentDocumentIds is { Length: > 0 })
        {
            var prepared = await TimeSendStage("attachments-download", () => DownloadAndBuildAttachmentsAsync(
                request.AttachmentDocumentIds, correlationId, cancellationToken, recordVersions: request.DeferPostSend,
                pinned: request.PinnedAttachments));
            fileAttachments = prepared.Attachments;
            attachmentSources = prepared.Sources;
        }

        // Step 2c (task 146 r1, verifier item 10): the communication's record — its filing and OWNER — is prepared BEFORE
        // the email is sent. A refusal is a 409 and nothing is sent or created; a fault is the request's 5xx. Deciding
        // the owner after the send (in the best-effort record step) answered success for a delivered email that had no
        // record.
        // System mail without a stored body (admin-monitoring-list-r1 task 021) leaves no record, so every step below that needs one is skipped.
        var preparedRecord = request.SystemMail is { StoredBody: null } ? null : await TimeSendStage("prepare-record", () => BuildDataverseRecordAsync(
            request, senderResult,
            httpContext is null ? null : CallerResolution.ResolveObjectId(httpContext.User), httpContext,
            correlationId, cancellationToken, Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfCaller(httpContext?.User)));

        // Step 2d (task 006, uac-r2): the reply-parent access check of an app-only threaded reply. The answer rides to the sender, which
        // refuses an unauthorized reply at its mailbox lookup with the same 404 as a parent missing from the mailbox.
        var replyParentAuthorized = await IsReplyParentAuthorizedAsync(request, httpContext, correlationId, cancellationToken);

        // Step 3+4: Send via the email channel seam (dispatch by CommunicationType — ADR-045 rule 4).
        // The sender owns Graph message construction, transport, and provider-error mapping; a provider
        // failure surfaces as SdapProblemException (GRAPH_SEND_FAILED) and propagates unchanged.
        try
        {
            // FR-A1 (task 012): inject the transparent signed footer for the SEND only (best-effort/non-fatal);
            // the original `request` is kept for the Dataverse record below.
            var sendRequest = await ApplyTrackingFooterAsync(request, correlationId, cancellationToken);

            var sendResult = await TimeSendStage("graph-send", () => _channelDispatcher.ResolveSender(request.CommunicationType).SendAsync(
                new ChannelSendRequest
                {
                    Communication = sendRequest,
                    FromAddress = senderResult.Email!,
                    FromDisplayName = senderResult.DisplayName,
                    UserMode = false,
                    Attachments = fileAttachments,
                    CorrelationId = correlationId,
                    ReplyParentAuthorized = replyParentAuthorized
                },
                cancellationToken));

            // Task 243 fix round 1: the email has gone out, so its send count, its record and its Internet-Message-Id stamp are
            // written whatever the caller does now. The sender's Sent Items capture can wait a few seconds, long enough for a request
            // abort or a caller's linked timeout to land; a cancelled token would make the record create throw ("non-fatal") and
            // leave a delivered email with no row. Same rule as the post-send tail below (tailCt) and TryEnqueuePostSendAsync.
            var afterSendCt = CancellationToken.None;

            // Step 4b: Increment daily send count (best-effort — don't fail the send)
            if (senderAccount is not null)
            {
                try
                {
                    await _accountService.IncrementSendCountAsync(senderAccount.Id, afterSendCt);
                }
                catch (Exception incEx)
                {
                    _logger.LogWarning(
                        incEx,
                        "Failed to increment daily send count (non-fatal) | CorrelationId: {CorrelationId}, AccountId: {AccountId}",
                        correlationId, senderAccount.Id);
                }
            }

            // Step 5: Create Dataverse communication record (best-effort)
            Guid? communicationId = null;
            try
            {
                if (preparedRecord is not null)
                    communicationId = await TimeSendStage("create-record", () => CreatePreparedRecordAsync(preparedRecord, correlationId, afterSendCt));
            }
            catch (Exception dvEx)
            {
                _logger.LogWarning(
                    dvEx,
                    "Dataverse record creation failed (non-fatal) | CorrelationId: {CorrelationId}",
                    correlationId);
            }

            // Step 5b: Persist the Internet-Message-Id the channel sender captured post-send (FR-06 —
            // feeds W1 thread rung). Channel-agnostic Dataverse stamp; best-effort.
            if (communicationId.HasValue && sendResult.ProviderMessageId is not null)
            {
                await TimeSendStage("stamp-message-id", () => StampInternetMessageIdAsync(
                    communicationId.Value, sendResult.ProviderMessageId, correlationId, afterSendCt));
            }

            // Step 5c: Resolve the thread (task 040 / FR-06) — best-effort, non-fatal (NFR-02). Inline also for a deferred interactive
            // send (bff-performance-r1 task 021): the message is on its record's timeline when the response returns.
            if (communicationId.HasValue && (!request.DeferPostSend || request.ResolveThreadInline))
            {
                await TimeSendStage("thread", () => ResolveOutboundThreadAsync(
                    communicationId.Value, request, correlationId, afterSendCt, senderMayNameRecord: SenderMayRead(httpContext)));
            }

            // Step 7 (best-effort), at its place below for an inline tail; for a deferred tail BEFORE the job is queued (task 021, FR-01).
            string? attachmentRecordWarning = null;
            async Task CreateAttachmentRowsAsync()
            {
                if (request.AttachmentDocumentIds is { Length: > 0 } && communicationId.HasValue)
                {
                    // Extract file names from the downloaded attachments for display names
                    var attachmentNames = fileAttachments?
                        .Select(fa => fa.Name ?? "Unknown")
                        .ToArray() ?? Array.Empty<string>();

                    try
                    {
                        await TimeSendStage("attachment-rows", () => CreateAttachmentRecordsAsync(
                            communicationId.Value,
                            request.AttachmentDocumentIds,
                            attachmentNames,
                            correlationId,
                            afterSendCt,
                            Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfCaller(httpContext?.User),
                            request.OwnerConfigurationReads));
                    }
                    catch (Exception attEx)
                    {
                        attachmentRecordWarning = $"Email sent successfully but attachment record creation failed: see the server log, reference {correlationId}."; // #3903
                        _logger.LogWarning(
                            attEx,
                            "Attachment record creation failed (non-fatal) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                            communicationId.Value,
                            correlationId);
                    }
                }
                else if (request.AttachmentDocumentIds is { Length: > 0 } && !communicationId.HasValue)
                {
                    attachmentRecordWarning = "Email sent successfully but attachment records skipped: Dataverse communication record was not created.";
                    _logger.LogWarning(
                        "Attachment record creation skipped because Dataverse record creation failed | CorrelationId: {CorrelationId}",
                        correlationId);
                }
            }

            if (request.DeferPostSend)
                await CreateAttachmentRowsAsync();

            // Step 6: Archive to SPE when requested or when the created row is filed to a record (D-217; best-effort)
            // Check ArchiveOutgoingOptIn on the sender's CommunicationAccount (default true if not set)
            var archive = ShouldArchiveOutgoing(request, communicationId.HasValue ? preparedRecord : null);
            Guid? archivedDocumentId = null;
            string? archivalWarning = null;
            bool archiveOutgoingOptIn = true;
            if (archive && senderResult.Email is not null)
            {
                try
                {
                    var archiveAccount = await _accountService.GetSendAccountByEmailAsync(senderResult.Email, afterSendCt);
                    if (archiveAccount is not null)
                    {
                        archiveOutgoingOptIn = archiveAccount.ArchiveOutgoingOptIn ?? true;
                    }
                }
                catch (Exception optInEx)
                {
                    _logger.LogWarning(
                        optInEx,
                        "Failed to check ArchiveOutgoingOptIn for sender {SenderEmail} (defaulting to true) | CorrelationId: {CorrelationId}",
                        senderResult.Email, correlationId);
                }
            }

            // ISS-010 part E (#3184): a deferred send hands the archive, enrichment, participant index and arrived steps (and the thread,
            // unless it ran above) to the CommunicationPostSend job, queued after the attachment rows exist. When the job cannot be queued
            // within its bound they run inline below, as before.
            var deferred = false;
            string? inlinePostSendOwner = null;
            // Fix round 2 (task 243): EVERY step after a successful send, inline or deferred, runs on afterSendCt (None). The email has gone out,
            // so a caller that cancels during the capture's wait must not cost it its thread, .eml, attachment rows or participant index.
            var enrichedInline = false;
            if (request.DeferPostSend && communicationId.HasValue)
            {
                var threadNameRecordId = await ThreadNameRecordIdAsync(request, preparedRecord, httpContext, afterSendCt);
                // Review fix (task 021, #d021): an attachment whose version was not recorded keeps the tail inline (see AttachmentVersionsPinned).
                deferred = AttachmentVersionsPinned(attachmentSources, communicationId.Value, correlationId)
                    && await TimeSendStage("enqueue-post-send", () => TryEnqueuePostSendAsync(
                        communicationId.Value, archive && archiveOutgoingOptIn, request,
                        CallerResolution.ResolveObjectId(httpContext?.User), preparedRecord?.GetAttributeValue<EntityReference>("sprk_sentby")?.Id,
                        correlationId, attachmentSources, threadNameRecordId));
                if (!deferred)
                {
                    // The fallback takes the job's lock and leaves the markers of the steps it completed, so a job whose submit
                    // landed late does only what is left.
                    inlinePostSendOwner = await ClaimInlinePostSendAsync(communicationId.Value, correlationId);
                    deferred = inlinePostSendOwner is null;
                    if (!deferred && !request.ResolveThreadInline)
                    {
                        await TimeSendStage("thread", () => ResolveOutboundThreadAsync(
                            communicationId.Value, request, correlationId, afterSendCt, senderMayNameRecord: SenderMayRead(httpContext)));
                    }
                }
            }

            if (archive && !archiveOutgoingOptIn)
            {
                archivalWarning = "Archival skipped: ArchiveOutgoingOptIn is disabled for this sender account.";
                _logger.LogInformation(
                    "SPE archival skipped — ArchiveOutgoingOptIn is false for sender {SenderEmail} | CorrelationId: {CorrelationId}",
                    senderResult.Email, correlationId);
            }
            else if (archive && communicationId.HasValue && archiveOutgoingOptIn && !deferred)
            {
                // Build a partial response for .eml generation (before archival fields are known)
                var partialResponse = new SendCommunicationResponse
                {
                    CommunicationId = communicationId,
                    GraphMessageId = correlationId,
                    Status = CommunicationStatus.Send,
                    SentAt = DateTimeOffset.UtcNow,
                    From = senderResult.Email!,
                    CorrelationId = correlationId
                };

                try
                {
                    // Review F1b: embed the bytes just sent (an inline tail creates the attachment rows in Step 7, after this).
                    archivedDocumentId = await TimeSendStage("archive", () => ArchiveToSpeAsync(
                        request, partialResponse, communicationId.Value, afterSendCt,
                        requestedBy: Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfCaller(httpContext?.User),
                        sentAttachments: fileAttachments ?? [],
                        sentSources: attachmentSources ?? []));

                    // Enqueue AI analysis for the archived .eml document (best-effort)
                    await EnqueueDocumentAnalysisAsync(archivedDocumentId.Value, correlationId, afterSendCt);
                }
                catch (Exception archEx)
                {
                    archivalWarning = $"Email sent successfully but archival failed: see the server log, reference {correlationId}."; // #3903
                    _logger.LogWarning(
                        archEx,
                        "SPE archival failed (non-fatal) | CorrelationId: {CorrelationId}",
                        correlationId);
                }

                // Archive outbound attachments: each one is saved as its OWN new file in the communication's
                // container, with its own sprk_document (best-effort; task 097 option A). Only when ASKED for
                // (ArchiveToSpe): the D-217 auto-archive of a filed send creates the .eml alone (review F1a).
                if (request.ArchiveToSpe && archivedDocumentId.HasValue && fileAttachments is { Count: > 0 })
                {
                    try
                    {
                        await TimeSendStage("archive-attachments", () => ArchiveOutboundAttachmentsAsync(
                            communicationId.Value, fileAttachments, attachmentSources!,
                            correlationId, afterSendCt, Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfCaller(httpContext?.User),
                            ownerLookups: request.OwnerConfigurationReads));
                    }
                    catch (Exception attArchEx)
                    {
                        _logger.LogWarning(
                            attArchEx,
                            "Outbound attachment archival failed (non-fatal) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                            communicationId.Value, correlationId);
                    }
                }
            }
            else if (archive && !communicationId.HasValue)
            {
                archivalWarning = "Email sent successfully but archival skipped: Dataverse communication record was not created.";
                _logger.LogWarning(
                    "SPE archival skipped because Dataverse record creation failed | CorrelationId: {CorrelationId}",
                    correlationId);
            }

            // Step 7: Create sprk_communicationattachment records (best-effort); a deferred send created them before the enqueue.
            if (!request.DeferPostSend)
                await CreateAttachmentRowsAsync();

            // Step 8: Direction-agnostic enrichment (ADR-045 / FR-08) — best-effort, non-fatal (NFR-06).
            // Closes the previously-missing OUTBOUND RAG-indexing half; full association/analysis
            // direction-symmetry lands in task 011. EnrichAsync is itself non-fatal; the guard is defense-in-depth.
            // Task 185: a system-mail send is never enriched — its body carries a secret (an invite link) that must not
            // reach AI indexing, triage summaries or proposals.
            if (communicationId.HasValue && !deferred && request.SystemMail is null)
            {
                try
                {
                    await TimeSendStage("enrichment", () => _enrichmentService.EnrichAsync(
                        communicationId.Value,
                        CommunicationDirection.Outgoing,
                        BuildOutboundEnvelope(request, senderResult.Email!),
                        archivedDocumentId,
                        request.OwnerConfigurationReads,
                        afterSendCt));
                    enrichedInline = true;
                }
                catch (Exception enrichEx)
                {
                    _logger.LogWarning(
                        enrichEx,
                        "Enrichment failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                        correlationId, communicationId.Value);
                }
            }

            // Participant index (task 050 / FR-08 / ADR-048) — best-effort / non-fatal + idempotent. Addresses
            // resolve via the shared email→contact resolver (no pre-resolved sender identity on this path).
            if (communicationId.HasValue && !deferred)
            {
                await TimeSendStage("participant-index", () => WriteParticipantIndexAsync(
                    communicationId.Value, senderResult.Email, null,
                    request.To, request.Cc, request.Bcc, afterSendCt, request.OwnerConfigurationReads));

                // communication-arrived (spaarke-notification-spine-r1 task 024 / FR-09) — non-fatal, emitted
                // AFTER thread resolution + participant index (fan-out junction + thread lookup populated). Same
                // spine-owned producer + emit point as the other four persist paths (channel-identical).
                if (_arrivedProducer is not null)
                    await TimeSendStage("arrived", () => _arrivedProducer!.EmitCommunicationArrivedAsync(communicationId.Value, afterSendCt));
            }

            if (inlinePostSendOwner is not null)
                await CompleteInlinePostSendAsync(
                    communicationId!.Value, inlinePostSendOwner, correlationId,
                    archived: !(archive && archiveOutgoingOptIn) || archivedDocumentId.HasValue, enriched: enrichedInline);

            return new SendCommunicationResponse
            {
                CommunicationId = communicationId,
                GraphMessageId = correlationId, // Graph sendMail doesn't return a message ID; using correlationId as tracking reference
                Status = CommunicationStatus.Send,
                SentAt = DateTimeOffset.UtcNow,
                From = senderResult.Email!,
                CorrelationId = correlationId,
                ArchivedDocumentId = archivedDocumentId,
                ArchivalWarning = archivalWarning,
                AttachmentCount = request.AttachmentDocumentIds?.Length ?? 0,
                AttachmentRecordWarning = attachmentRecordWarning
            };
        }
        catch (Exception ex) when (ex is not SdapProblemException)
        {
            _logger.LogError(
                ex,
                "Unexpected error sending communication | CorrelationId: {CorrelationId}",
                correlationId);

            throw new SdapProblemException(
                code: "GRAPH_SEND_FAILED",
                title: "Email Send Failed",
                detail: $"The email could not be sent because of an unexpected error. Reference: {correlationId}", // #3903: ex is logged above
                statusCode: 500,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }
    }

    /// <summary>
    /// The signed-in user's email address as the send-as-user path reads it from the claims (v2.0 tokens carry preferred_username/email,
    /// v1.0 tokens upn/unique_name); null when none is present. Shared with the AP export route's monitored-mailbox check (ebilling-r1 151c-1a K5)
    /// so both read the same address.
    /// </summary>
    internal static string? ResolveUserEmail(System.Security.Claims.ClaimsPrincipal user) =>
        user.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
        ?? user.FindFirst("preferred_username")?.Value
        ?? user.FindFirst("email")?.Value
        ?? user.FindFirst("upn")?.Value
        ?? user.FindFirst(System.Security.Claims.ClaimTypes.Upn)?.Value
        ?? user.FindFirst("unique_name")?.Value;

    /// <summary>
    /// Sends an email as the authenticated user via On-Behalf-Of (OBO) flow.
    /// Skips ApprovedSenderValidator — the user sends as themselves.
    /// Uses GraphClientFactory.ForUserAsync() and calls /me/sendMail.
    /// </summary>
    private async Task<SendCommunicationResponse> SendAsUserAsync(
        SendCommunicationRequest request,
        HttpContext httpContext,
        string correlationId,
        CancellationToken ct)
    {
        // Step 1: Validate request (same basic validation as shared path)
        ValidateRequest(request, correlationId);

        // Step 1b: Validate HttpContext is available
        if (httpContext is null)
        {
            throw new SdapProblemException(
                code: "OBO_CONTEXT_REQUIRED",
                title: "HttpContext Required",
                detail: "SendMode.User requires an authenticated HttpContext for OBO token resolution.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }

        // Step 2: Resolve user email from claims (no ApprovedSenderValidator for user mode)
        // Check multiple claim types: v2.0 tokens use preferred_username/email,
        // v1.0 tokens use upn/unique_name, ClaimTypes.Email maps to xmlsoap email claim
        var userEmail = ResolveUserEmail(httpContext.User);

        if (string.IsNullOrWhiteSpace(userEmail))
        {
            throw new SdapProblemException(
                code: "USER_EMAIL_NOT_FOUND",
                title: "User Email Not Found",
                detail: "Could not resolve user email from authentication claims. Ensure the token includes 'email' or 'preferred_username' claim.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }

        // Resolve user object ID for sprk_sentby (Azure AD oid claim)
        var userObjectId = CallerResolution.ResolveObjectId(httpContext.User);

        // Step 2b (issue #2033, NFR-01): the caller sends as themselves, so their Dataverse user must be ENABLED. Checked
        // before anything is sent or written; a disabled user (still active in Entra) is refused, and a failed read refuses.
        var senderSystemUserId = await RequireEnabledSenderAsync(userObjectId, correlationId, ct);

        // Step 2c-pre: Download and validate attachments (if any). bff-performance-r1 task 023: after the sender checks above, so a
        // caller with no email claim or no enabled Dataverse user is refused at once instead of after every attachment has been read.
        List<ChannelAttachment>? fileAttachments = null;
        IReadOnlyList<OutboundAttachmentSource>? attachmentSources = null;
        if (request.AttachmentDocumentIds is { Length: > 0 })
        {
            var prepared = await TimeSendStage("attachments-download", () => DownloadAndBuildAttachmentsAsync(
                request.AttachmentDocumentIds, correlationId, ct, recordVersions: request.DeferPostSend));
            fileAttachments = prepared.Attachments;
            attachmentSources = prepared.Sources;
        }

        // Step 2c-pre (ebilling-r1 task 151c-1a): files a server caller holds in memory join the document attachments, under the same
        // count and total-size limits applied to the combined list. They go to the mail channel only: no document, attachment row or
        // archived copy.
        if (request.ServerSend is { Attachments.Count: > 0 } serverSend)
        {
            fileAttachments = MergeServerAttachments(fileAttachments, serverSend.Attachments, correlationId);
        }

        _logger.LogInformation(
            "Sending as user (OBO) | CorrelationId: {CorrelationId}, UserEmail: {UserEmail}",
            correlationId,
            userEmail);

        // Step 2c (task 146 r1, verifier item 10): the record — its filing and OWNER — is prepared BEFORE the send: a
        // refusal is a 409 and nothing is sent or created; a fault is the request's 5xx.
        var preparedRecord = await TimeSendStage("prepare-record", () => BuildDataverseRecordForUserAsync(
            request, userEmail, senderSystemUserId, httpContext, correlationId, ct, Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userObjectId)));

        // Step 3+4: Send via the email channel seam in user (OBO) mode — dispatch by CommunicationType.
        // The sender resolves the OBO Graph client and sends as /me; provider failures surface as
        // SdapProblemException (GRAPH_SEND_FAILED, sendMode=User) and propagate unchanged.
        try
        {
            // FR-A1 (task 012): inject the transparent signed footer for the SEND only (best-effort/non-fatal);
            // the original `request` is kept for the Dataverse record below.
            var sendRequest = await ApplyTrackingFooterAsync(request, correlationId, ct);

            // Task 151c-1a (D2 b): a server-only send carries a signed marker bound to its attachments (best effort: none without a key).
            var serverSendMarker = await SignServerSendMarkerAsync(request, correlationId, ct);

            var sendResult = await TimeSendStage("graph-send", () => _channelDispatcher.ResolveSender(request.CommunicationType).SendAsync(
                new ChannelSendRequest
                {
                    Communication = sendRequest,
                    FromAddress = userEmail,
                    UserMode = true,
                    HttpContext = httpContext,
                    Attachments = fileAttachments,
                    CorrelationId = correlationId,
                    ServerSendMarker = serverSendMarker
                },
                ct));

            // Task 243 fix round 1: the email has gone out, so its record and its Internet-Message-Id stamp are written whatever the
            // caller does now (see the shared-mailbox path above).
            var afterSendCt = CancellationToken.None;

            // Step 5: Create Dataverse communication record (best-effort)
            Guid? communicationId = null;
            try
            {
                communicationId = await TimeSendStage("create-record", () => CreatePreparedRecordAsync(preparedRecord, correlationId, afterSendCt));
            }
            catch (Exception dvEx)
            {
                _logger.LogWarning(
                    dvEx,
                    "Dataverse record creation failed (non-fatal) | CorrelationId: {CorrelationId}",
                    correlationId);
            }

            // Step 5b: Persist the Internet-Message-Id the channel sender captured post-send (FR-06 —
            // feeds W1 thread rung). Channel-agnostic Dataverse stamp; best-effort.
            if (communicationId.HasValue && sendResult.ProviderMessageId is not null)
            {
                await TimeSendStage("stamp-message-id", () => StampInternetMessageIdAsync(
                    communicationId.Value, sendResult.ProviderMessageId, correlationId, afterSendCt));
            }

            // Step 5c: Resolve the thread (task 040 / FR-06) — best-effort, non-fatal (NFR-02). Inline also for a deferred interactive
            // send (bff-performance-r1 task 021): the message is on its record's timeline when the response returns.
            if (communicationId.HasValue && (!request.DeferPostSend || request.ResolveThreadInline))
            {
                await TimeSendStage("thread", () => ResolveOutboundThreadAsync(
                    communicationId.Value, request, correlationId, afterSendCt, senderMayNameRecord: SenderMayRead(httpContext)));
            }

            // Step 7 (best-effort), at its place below for an inline tail; for a deferred tail BEFORE the job is queued (task 021, FR-01).
            string? attachmentRecordWarning = null;
            async Task CreateAttachmentRowsAsync()
            {
                if (request.AttachmentDocumentIds is { Length: > 0 } && communicationId.HasValue)
                {
                    // Document attachments come first in the list; a server-only attachment (task 151c-1a) has no row.
                    var attachmentNames = fileAttachments?
                        .Take(request.AttachmentDocumentIds.Length)
                        .Select(fa => fa.Name ?? "Unknown")
                        .ToArray() ?? Array.Empty<string>();

                    try
                    {
                        await TimeSendStage("attachment-rows", () => CreateAttachmentRecordsAsync(
                            communicationId.Value,
                            request.AttachmentDocumentIds,
                            attachmentNames,
                            correlationId,
                            afterSendCt,
                            Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userObjectId),
                            request.OwnerConfigurationReads));
                    }
                    catch (Exception attEx)
                    {
                        attachmentRecordWarning = $"Email sent successfully but attachment record creation failed: see the server log, reference {correlationId}."; // #3903
                        _logger.LogWarning(
                            attEx,
                            "Attachment record creation failed (non-fatal) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                            communicationId.Value,
                            correlationId);
                    }
                }
                else if (request.AttachmentDocumentIds is { Length: > 0 } && !communicationId.HasValue)
                {
                    attachmentRecordWarning = "Email sent successfully but attachment records skipped: Dataverse communication record was not created.";
                    _logger.LogWarning(
                        "Attachment record creation skipped because Dataverse record creation failed | CorrelationId: {CorrelationId}",
                        correlationId);
                }
            }

            if (request.DeferPostSend)
                await CreateAttachmentRowsAsync();

            // Step 6: Archive to SPE when requested or when the created row is filed to a record (D-217; best-effort)
            // For user mode, check ArchiveOutgoingOptIn on the sender's account (default true). The sender is always the signed-in user: the
            // address resolved from the caller's token claims above (userEmail) is the account the email goes out as, so its switch is the one
            // that counts. A request's FromMailbox is client-supplied and may not be the sending account, so it is never read here (#2672,
            // #3119). One account read per send, and only when the send will be archived.
            var archive = ShouldArchiveOutgoing(request, communicationId.HasValue ? preparedRecord : null);
            Guid? archivedDocumentId = null;
            string? archivalWarning = null;
            bool archiveOutgoingOptIn = true;
            if (archive)
            {
                var optInMailbox = userEmail;
                try
                {
                    var senderAccount = await _accountService.GetSendAccountByEmailAsync(optInMailbox, afterSendCt);
                    if (senderAccount is not null)
                    {
                        archiveOutgoingOptIn = senderAccount.ArchiveOutgoingOptIn ?? true;
                    }
                }
                catch (Exception optInEx)
                {
                    _logger.LogWarning(
                        optInEx,
                        "Failed to check ArchiveOutgoingOptIn for user sender {SenderMailbox} (defaulting to true) | CorrelationId: {CorrelationId}",
                        optInMailbox, correlationId);
                }
            }

            // ISS-010 part E (#3184): a deferred send hands the archive, enrichment, participant index and arrived steps (and the thread,
            // unless it ran above) to the CommunicationPostSend job, queued after the attachment rows exist. When the job cannot be queued
            // within its bound they run inline below, as before.
            var deferred = false;
            string? inlinePostSendOwner = null;
            // Fix round 2 (task 243): EVERY step after a successful send, inline or deferred, runs on afterSendCt (None). The email has gone out,
            // so a caller that cancels during the capture's wait must not cost it its thread, .eml, attachment rows or participant index.
            var enrichedInline = false;
            if (request.DeferPostSend && communicationId.HasValue)
            {
                var threadNameRecordId = await ThreadNameRecordIdAsync(request, preparedRecord, httpContext, afterSendCt);
                // Review fix (task 021, #d021): an attachment whose version was not recorded keeps the tail inline (see AttachmentVersionsPinned).
                deferred = AttachmentVersionsPinned(attachmentSources, communicationId.Value, correlationId)
                    && await TimeSendStage("enqueue-post-send", () => TryEnqueuePostSendAsync(
                        communicationId.Value, archive && archiveOutgoingOptIn, request, userObjectId, senderSystemUserId, correlationId,
                        attachmentSources, threadNameRecordId));
                if (!deferred)
                {
                    // The fallback takes the job's lock and leaves the markers of the steps it completed, so a job whose submit
                    // landed late does only what is left.
                    inlinePostSendOwner = await ClaimInlinePostSendAsync(communicationId.Value, correlationId);
                    deferred = inlinePostSendOwner is null;
                    if (!deferred && !request.ResolveThreadInline)
                    {
                        await TimeSendStage("thread", () => ResolveOutboundThreadAsync(
                            communicationId.Value, request, correlationId, afterSendCt, senderMayNameRecord: SenderMayRead(httpContext)));
                    }
                }
            }

            if (archive && !archiveOutgoingOptIn)
            {
                archivalWarning = "Archival skipped: ArchiveOutgoingOptIn is disabled for this sender account.";
                _logger.LogInformation(
                    "SPE archival skipped — ArchiveOutgoingOptIn is false for user sender {UserEmail} | CorrelationId: {CorrelationId}",
                    userEmail, correlationId);
            }
            else if (archive && communicationId.HasValue && archiveOutgoingOptIn && !deferred)
            {
                var partialResponse = new SendCommunicationResponse
                {
                    CommunicationId = communicationId,
                    GraphMessageId = correlationId,
                    Status = CommunicationStatus.Send,
                    SentAt = DateTimeOffset.UtcNow,
                    From = userEmail,
                    CorrelationId = correlationId
                };

                try
                {
                    // Review F1b: embed the bytes just sent (an inline tail creates the attachment rows in Step 7, after this).
                    archivedDocumentId = await TimeSendStage("archive", () => ArchiveToSpeAsync(
                        request, partialResponse, communicationId.Value, afterSendCt,
                        requestedBy: Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userObjectId),
                        sentAttachments: fileAttachments ?? [],
                        sentSources: attachmentSources ?? []));

                    // Enqueue AI analysis for the archived .eml document (best-effort)
                    await EnqueueDocumentAnalysisAsync(archivedDocumentId.Value, correlationId, afterSendCt);
                }
                catch (Exception archEx)
                {
                    archivalWarning = $"Email sent successfully but archival failed: see the server log, reference {correlationId}."; // #3903
                    _logger.LogWarning(
                        archEx,
                        "SPE archival failed (non-fatal) | CorrelationId: {CorrelationId}",
                        correlationId);
                }

                // Archive outbound attachments: each one is saved as its OWN new file in the communication's
                // container, with its own sprk_document (best-effort; task 097 option A). Only when ASKED for
                // (ArchiveToSpe): the D-217 auto-archive of a filed send creates the .eml alone (review F1a).
                if (request.ArchiveToSpe && archivedDocumentId.HasValue && fileAttachments is { Count: > 0 })
                {
                    try
                    {
                        await TimeSendStage("archive-attachments", () => ArchiveOutboundAttachmentsAsync(
                            communicationId.Value, fileAttachments, attachmentSources!,
                            correlationId, afterSendCt, Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userObjectId),
                            ownerLookups: request.OwnerConfigurationReads));
                    }
                    catch (Exception attArchEx)
                    {
                        _logger.LogWarning(
                            attArchEx,
                            "Outbound attachment archival failed (non-fatal) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                            communicationId.Value, correlationId);
                    }
                }
            }
            else if (archive && !communicationId.HasValue)
            {
                archivalWarning = "Email sent successfully but archival skipped: Dataverse communication record was not created.";
                _logger.LogWarning(
                    "SPE archival skipped because Dataverse record creation failed | CorrelationId: {CorrelationId}",
                    correlationId);
            }

            // Step 7: Create sprk_communicationattachment records (best-effort); a deferred send created them before the enqueue.
            if (!request.DeferPostSend)
                await CreateAttachmentRowsAsync();

            // Step 8: Direction-agnostic enrichment (ADR-045 / FR-08) — best-effort, non-fatal (NFR-06).
            // Closes the previously-missing OUTBOUND RAG-indexing half; full association/analysis
            // direction-symmetry lands in task 011. EnrichAsync is itself non-fatal; the guard is defense-in-depth.
            // Task 151c-1a: a server-only send may skip enrichment, and one whose owner follows a record always does (enrichment's
            // category routing would re-own it).
            if (communicationId.HasValue && !deferred && request.ServerSend is not ({ SkipEnrichment: true } or { OwnerFollows: not null }))
            {
                try
                {
                    await TimeSendStage("enrichment", () => _enrichmentService.EnrichAsync(
                        communicationId.Value,
                        CommunicationDirection.Outgoing,
                        BuildOutboundEnvelope(request, userEmail),
                        archivedDocumentId,
                        request.OwnerConfigurationReads,
                        afterSendCt));
                    enrichedInline = true;
                }
                catch (Exception enrichEx)
                {
                    _logger.LogWarning(
                        enrichEx,
                        "Enrichment failed (non-fatal) | CorrelationId: {CorrelationId}, CommunicationId: {CommunicationId}",
                        correlationId, communicationId.Value);
                }
            }

            // Participant index (task 050 / FR-08 / ADR-048) — best-effort / non-fatal + idempotent. Addresses
            // resolve via the shared email→contact resolver (the sender's typed identity is already on the
            // record's sprk_sentby lookup; the junction is additive and back-fillable).
            if (communicationId.HasValue && !deferred)
            {
                await TimeSendStage("participant-index", () => WriteParticipantIndexAsync(
                    communicationId.Value, userEmail, null,
                    request.To, request.Cc, request.Bcc, afterSendCt, request.OwnerConfigurationReads));

                // communication-arrived (spaarke-notification-spine-r1 task 024 / FR-09) — non-fatal, emitted
                // AFTER thread resolution + participant index (fan-out junction + thread lookup populated). Same
                // spine-owned producer + emit point as the other four persist paths (channel-identical).
                if (_arrivedProducer is not null)
                    await TimeSendStage("arrived", () => _arrivedProducer!.EmitCommunicationArrivedAsync(communicationId.Value, afterSendCt));
            }

            if (inlinePostSendOwner is not null)
                await CompleteInlinePostSendAsync(
                    communicationId!.Value, inlinePostSendOwner, correlationId,
                    archived: !(archive && archiveOutgoingOptIn) || archivedDocumentId.HasValue, enriched: enrichedInline);

            return new SendCommunicationResponse
            {
                CommunicationId = communicationId,
                GraphMessageId = correlationId,
                Status = CommunicationStatus.Send,
                SentAt = DateTimeOffset.UtcNow,
                From = userEmail,
                CorrelationId = correlationId,
                ArchivedDocumentId = archivedDocumentId,
                ArchivalWarning = archivalWarning,
                AttachmentCount = request.AttachmentDocumentIds?.Length ?? 0,
                AttachmentRecordWarning = attachmentRecordWarning
            };
        }
        catch (Exception ex) when (ex is not SdapProblemException)
        {
            _logger.LogError(
                ex,
                "Unexpected error sending communication (OBO) | CorrelationId: {CorrelationId}",
                correlationId);

            throw new SdapProblemException(
                code: "GRAPH_SEND_FAILED",
                title: "Email Send Failed",
                detail: $"The email could not be sent because of an unexpected error. Reference: {correlationId}", // #3903: ex is logged above
                statusCode: 500,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["sendMode"] = "User"
                });
        }
    }

    /// <summary>
    /// Builds — BEFORE the send — the Dataverse sprk_communication record for a user-mode send, with its filing and
    /// owner decided (task 146 r1). Sets sprk_from to user's email and sprk_sentby to the caller's enabled systemuser
    /// (<see cref="RequireEnabledSenderAsync"/>, issue #2033).
    /// </summary>
    /// <exception cref="SdapProblemException">409 owner refusal (nothing sent or written).</exception>
    private async Task<DataverseEntity> BuildDataverseRecordForUserAsync(
        SendCommunicationRequest request,
        string userEmail,
        Guid senderSystemUserId,
        HttpContext sentBy,
        string correlationId,
        CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null)
    {
        var communication = new DataverseEntity("sprk_communication")
        {
            ["sprk_name"] = $"Email: {TruncateTo(request.Subject, 200)}",
            ["sprk_communicationtype"] = new OptionSetValue((int)request.CommunicationType),
            ["statuscode"] = new OptionSetValue((int)CommunicationStatus.Send),
            ["statecode"] = new OptionSetValue(0), // Active
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Outgoing),
            ["sprk_bodyformat"] = new OptionSetValue((int)request.BodyFormat),
            ["sprk_to"] = string.Join("; ", request.To),
            ["sprk_from"] = userEmail,
            ["sprk_subject"] = request.Subject,
            ["sprk_body"] = request.Body,
            // Task 065 (owner 2026-10-13): explicit for every type — the request's value, else false; true into a
            // thread not confirmed Open or when quoting a parent not explicitly shareable (fix round 1).
            ["sprk_isinternalonly"] = RequestedInternalOnly(request),
            ["sprk_graphmessageid"] = correlationId,
            ["sprk_sentat"] = DateTimeOffset.UtcNow.DateTime,
            ["sprk_correlationid"] = correlationId,
            // The sender read before the send (issue #2033) resolved the caller's enabled systemuser; it is not read twice.
            ["sprk_sentby"] = new EntityReference("systemuser", senderSystemUserId)
        };

        // Only set CC/BCC if provided
        if (request.Cc is { Length: > 0 })
            communication["sprk_cc"] = string.Join("; ", request.Cc);
        if (request.Bcc is { Length: > 0 })
            communication["sprk_bcc"] = string.Join("; ", request.Bcc);

        // Reply-thread continuity (FR-06): stamp the parent's Internet-Message-Id when provided.
        if (!string.IsNullOrWhiteSpace(request.InReplyToMessageId))
            communication["sprk_inreplyto"] = request.InReplyToMessageId;

        // Set attachment fields if attachments were included
        if (request.AttachmentDocumentIds is { Length: > 0 })
        {
            communication["sprk_hasattachments"] = true;
            communication["sprk_attachmentcount"] = request.AttachmentDocumentIds.Length;
        }

        // Reply/Reply All/Forward regarding inheritance (task 124) + primary association, then the owner over every parent
        // now on the row (task 146): its parents' team; unfiled keeps its creator (E1). A refusal is a 409 BEFORE the send.
        var owner = await ResolveOutboundOwnerAsync(communication, request, sentBy, correlationId, ct, requestedBy);
        owner.ApplyTo(communication);

        // Ebilling-r1 task 151c-2: a server send names the AP export batch it was sent for. Written LAST, after the owner is decided, in the
        // same create as the row. A plain reference, not a filing: the owner resolver never sees it (it is not an ownership parent), and no
        // other send carries it.
        if (request.ServerSend?.BillingExportId is { } batchId && batchId != Guid.Empty)
        {
            communication[ServerSendOptions.BillingExportColumn] = new EntityReference(ServerSendOptions.BillingExportEntity, batchId);
        }

        return communication;
    }

    // ─────────────────────────────────────────────────────────────────────────────────────────────────
    // Ownership (unified-access-control-r2 task 146, C10 part 2 / #1034)
    // ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Files an outbound communication BEFORE it is sent (task 146 r1, verifier item 10) — the inherited reply regarding,
    /// then the primary association (regarding lookup, FR-26 stamp, denormalized fields) — and resolves its OWNER: the
    /// team the ONE resolver names over every parent lookup now on the row, the named Secure team when any is secure. A
    /// Message filed under no record (<see cref="IsMessageFiledUnderNoRecord"/>) is owned by the Direct message owner team from
    /// its create (<see cref="Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.DirectMessageTeam"/>); its readers are the people it
    /// is shared with. Any other UNFILED communication (an email, or a Message filed only under a contact, an account or an
    /// organization) keeps its creator (escalation E1, <see cref="Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.KeepCreator"/>).
    /// The caller writes the answer onto the row (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.ApplyTo"/>).
    /// </summary>
    /// <exception cref="SdapProblemException">
    /// 409 with the stable <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal"/> code when the communication
    /// is filed but no owner resolves, or is a Message filed under no record and the Direct message owner team is not set up or
    /// cannot be used (503 when it could not be read) — NOTHING has been sent or written. (A core-ancestor derivation failure is this
    /// class's existing 502, also before the send.) A Dataverse fault during resolution propagates as the request's 5xx.
    /// </exception>
    private async Task<Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution> ResolveOutboundOwnerAsync(
        DataverseEntity communication, SendCommunicationRequest request, HttpContext? sentBy, string correlationId, CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null)
    {
        // Reply/Reply All/Forward regarding inheritance (UAT R4 D12-1 / task 124) — copy the parent's regarding BEFORE
        // mapping any explicit association, so an explicitly-supplied association still wins on its field
        // (CopyRegardingFromSourceAsync skips already-set fields).
        int? sourceNarrowing = null;
        if (request.InheritRegardingFromCommunicationId is { } srcCommId)
        {
            var source = await CopyRegardingFromSourceAsync(communication, srcCommId, correlationId, ct);

            // Task 065 fix round 1 (F1): a reply/forward quotes the parent's body, so with no explicit choice it is
            // internal-only unless the parent is EXPLICITLY not internal-only. A true, null or unreadable parent flag, or
            // a failed source read, gives true (fail closed). An explicit request value always wins. Raise-only: the
            // target-thread rule below can only raise it too.
            if (request.IsInternalOnly is null && !source.ExplicitlyNotInternal)
                communication["sprk_isinternalonly"] = true;

            // #4311 F2-2 (owner ruling): the reply/forward quotes the source, so it carries the source's narrowing as its OWN
            // (staged below, before the decision). Independent of the internal-only flag: a caller's "not internal-only" never
            // lowers it.
            sourceNarrowing = source.Narrowing;
        }

        // Task 065 fix round 2: a send into a target thread takes its privacy floor and, when the request files nothing of
        // its own, its regarding. After the reply inheritance, so a reply's inherited regarding is never overwritten.
        if (request.ThreadId is { } targetThreadId)
            await ApplyTargetThreadAsync(communication, request, targetThreadId, correlationId, ct);
        else if (request.CommunicationType == CommunicationType.Email && !string.IsNullOrWhiteSpace(request.InReplyToMessageId))
            await ApplyReplyParentThreadFloorAsync(communication, request, correlationId, ct);

        // Map primary association (regarding lookup + FR-26 stamp + denormalized fields)
        await MapAssociationFieldsAsync(communication, request.Associations, correlationId, ct);

        // #4311: the new communication's Access Permission from everything it is filed under now, by the one decision. F2-2: a
        // reply/forward's carried narrowing is staged first as its own, so the decision keeps it (max(own, parents)).
        if (sourceNarrowing is { } carried)
            await StageReplySourceNarrowingAsync(communication, carried, correlationId, ct);
        await ApplyNewCommunicationAccessPermissionAsync(communication, ct);

        // Ebilling-r1 task 151c-1a: a server-only send names the record its communication's owner follows (the AP export batch), asked as
        // a content row of it. The default owner is never kept: an answer that is not a team refuses, like any other refusal.
        var follows = request.ServerSend?.OwnerFollows;
        var ownershipContext = follows is { } record
            ? Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ContentOf(record.EntityLogicalName, record.RecordId) with
            {
                RequestedBy = requestedBy,
                LookupCache = request.OwnerConfigurationReads,
            }
            : Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ForChild(communication) with
            {
                WhenUnfiled = IsMessageFiledUnderNoRecord(communication)
                    ? Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.DirectMessageTeam
                    : Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.KeepCreator,
                // Task 146 c1-r1 (owner round 13 item 9): the sender asked for this app-created record.
                RequestedBy = requestedBy,
                // bff-performance-r1 task 010 (FR-06): the send route's request cache (null elsewhere: every read as before).
                LookupCache = request.OwnerConfigurationReads,
            };
        var owner = await _ownership.ResolveOwnerAsync(ownershipContext, ct);

        // Task 151c-1a (uac-r2 F4): the answer must be the team that owns the followed record. A team-owned parent is answered with its
        // business unit's default team, which is not the parent's owner when another team owns it: refuse rather than file it elsewhere.
        if (follows is not null && owner.IsOwned && owner.OwningTeamId != follows.ExpectedOwnerTeamId)
        {
            _logger.LogWarning(
                "Outbound communication REFUSED before the send: the owner answered for {Entity} {RecordId} is not the team that owns it | CorrelationId: {CorrelationId}",
                follows.EntityLogicalName, follows.RecordId, correlationId);
            throw new SdapProblemException(
                code: ServerOwnerRecord.OwnerMismatchCode,
                title: "Record owner unresolved",
                detail: "The message was not sent: it cannot be owned by the team that owns the record it follows.",
                statusCode: 409,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["reasonCode"] = ServerOwnerRecord.OwnerMismatchCode,
                });
        }

        if (owner is
            {
                IsRefused: true, RefusalCode: Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.DirectTeamUnusable
                or Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.DirectTeamUnavailable
            })
        {
            _logger.LogWarning(
                "Outbound message filed under no record REFUSED before the send: no owner ({Code}: {Reason}) | CorrelationId: {CorrelationId}",
                owner.RefusalCode, owner.Reason, correlationId);
            throw await DirectMessagesUnavailableProblemAsync(owner.RefusalCode, correlationId, ct);
        }

        if (owner.IsRefused || (follows is not null && !owner.IsOwned))
        {
            _logger.LogWarning(
                "Outbound communication REFUSED before the send: no owner ({Code}: {Reason}) | CorrelationId: {CorrelationId}",
                owner.RefusalCode, owner.Reason, correlationId);
            throw new SdapProblemException(
                code: owner.RefusalCode ?? Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.NoOwnerSource,
                title: "Record owner unresolved",
                detail: $"The message was not sent: {owner.Reason}.",
                statusCode: 409,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["reasonCode"] = owner.RefusalCode ?? Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.NoOwnerSource,
                });
        }

        // #4898: last, so it feeds none of the decisions above and a refused send reads nothing for it.
        await FillRegardingDisplayAsync(communication, sentBy, ct);
        return owner;
    }

    /// <summary>
    /// #4898: completes the ADR-024 resolver fields of an outgoing communication (record type, name, number, url), as incoming
    /// association does, so the form's Related Record box shows its record. Covers every way a send is filed: an association, a
    /// target thread, and a reply whose source lacks the type.
    /// </summary>
    /// <remarks>
    /// <para>Written only when a typed regarding lookup of the row names the record its <c>sprk_regardingrecordid</c> names. Readers of
    /// the pair settle such a row by that lookup and never ask the type (<c>RecordContainerResolver</c>, rule 3), so where its files
    /// go is unchanged. An association of a table with no lookup keeps its id alone, as before.</para>
    /// <para>Never fails the send. With no record type (no catalog row, or a failed read) the row stays as it was. A name that cannot
    /// be read leaves the one the row has.</para>
    /// <para>Name and number follow the sender's own rights on the record (<see cref="SenderMayReadAsync"/>); without them the row keeps
    /// what it had. <paramref name="sentBy"/> is <c>null</c> only for a send no signed-in person makes, and for an external post,
    /// whose route has checked the author's access.</para>
    /// </remarks>
    private async Task FillRegardingDisplayAsync(DataverseEntity communication, HttpContext? sentBy, CancellationToken ct)
    {
        if (!Guid.TryParse(communication.GetAttributeValue<string>("sprk_regardingrecordid"), out var recordId)
            || recordId == Guid.Empty
            || RegardingLookupMap.FirstOrDefault(m =>
                communication.GetAttributeValue<EntityReference>(m.Value.LookupField)?.Id == recordId).Key is not { } table)
        {
            return;
        }

        // A reply copied them from its source.
        if (communication.GetAttributeValue<EntityReference>("sprk_regardingrecordtype") is not null
            && !string.IsNullOrWhiteSpace(communication.GetAttributeValue<string>("sprk_regardingrecordname")))
        {
            return;
        }

        var nameAndNumber = sentBy is null || await SenderMayReadAsync(sentBy, table, recordId, ct);
        var display = await _regardingDisplay.ReadAsync(table, recordId, nameAndNumber, ct);
        if (display.RecordType is not { } recordType)
            return;

        // The pair is written whole (task 045a, G1); the id is the one the row has.
        communication["sprk_regardingrecordid"] = recordId.ToString("D");
        communication["sprk_regardingrecordtype"] = recordType;
        communication["sprk_regardingrecordurl"] = Dataverse.InvoiceFamilyCoreRecordGuard.CanonicalRecordUrl(table, recordId);
        if (display.Name is { } name)
            communication["sprk_regardingrecordname"] = name;
        if (display.Number is { } number)
            communication["sprk_regardingrecordnumber"] = number;
    }

    /// <summary>
    /// Whether the sender holds Read on the record: the answer this request's send gate got, else asked as the caller with their own
    /// token. An answer that did not come (no token, no
    /// probe, a table the routes cannot address, a throttle or a fault) is no. It never refuses the send.
    /// </summary>
    private async Task<bool> SenderMayReadAsync(HttpContext sentBy, string table, Guid recordId, CancellationToken ct)
    {
        try
        {
            if (RegardingNameFields.EntitySetName(table) is not { } entitySet)
                return false;
            if (Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.RightsAnsweredFor(sentBy, entitySet, recordId) is { } known)
                return known.HasFlag(AccessRights.Read);

            var probe = sentBy.RequestServices?.GetService<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
            if (probe is null)
                return false;

            var rights = await probe.GetCallerRightsForAuthorizationGateOrUnknownAsync(
                Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(sentBy), entitySet, recordId, ct);
            return rights is { } held && held.HasFlag(AccessRights.Read);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The sender's rights on the related {Entity} could not be checked; its name and number are left as they were.", table);
            return false;
        }
    }

    /// <summary>#4934: the sender's Read as a new thread's name asks it; <c>null</c> when no signed-in person sends.</summary>
    private Func<string, Guid, CancellationToken, Task<bool>>? SenderMayRead(HttpContext? sentBy) =>
        sentBy is null ? null : (table, recordId, ct) => SenderMayNameThreadAfterAsync(sentBy, table, recordId, ct);

    /// <summary>
    /// <see cref="SenderMayReadAsync"/> for a new thread's name. #4953: it can run after the email went out, so it waits at most
    /// <see cref="PostSendEnqueueTimeout"/>, and no answer in time is no: the thread gets the neutral name. Only the caller's own cancellation is thrown.
    /// </summary>
    private async Task<bool> SenderMayNameThreadAfterAsync(HttpContext sentBy, string table, Guid recordId, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(PostSendEnqueueTimeout);
        try
        {
            return await SenderMayReadAsync(sentBy, table, recordId, limit.Token).WaitAsync(PostSendEnqueueTimeout, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "The sender's rights on the related {Entity} were not answered in time ({ExceptionType}); a new thread gets the neutral name.",
                table, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// #4934: what the post-send job may name a new thread after (<see cref="CommunicationPostSendPayload.ThreadNameRecordId"/>), asked
    /// here because the job has no caller to ask as. A send that resolves its thread in the request has asked there, so its job names none.
    /// </summary>
    private async Task<Guid?> ThreadNameRecordIdAsync(
        SendCommunicationRequest request, DataverseEntity? row, HttpContext? sentBy, CancellationToken ct)
    {
        if (sentBy is null)
            return null;

        return !request.ResolveThreadInline && request.ThreadId is null && row is not null
            && ThreadResolver.RecordToNameOf(row) is { } record
            && await SenderMayNameThreadAfterAsync(sentBy, record.Table, record.RecordId, ct)
                ? record.RecordId
                : Guid.Empty;
    }

    /// <summary>
    /// <c>true</c> for a Message row that names no record: no ownership parent and no typed regarding lookup, the owner step's own two
    /// tests (<see cref="Access.DirectMessageOwnerStep.WhyNotAMessage"/>, <see cref="Access.DirectMessageOwnerStep.WhyFiledUnderARecord"/>).
    /// </summary>
    private static bool IsMessageFiledUnderNoRecord(DataverseEntity communication) =>
        Access.DirectMessageOwnerStep.WhyNotAMessage(communication) is null
        && Access.DirectMessageOwnerStep.WhyFiledUnderARecord(communication) is null;

    /// <summary>
    /// The owner of a row created UNDER a communication — its archived <c>.eml</c> document, an attachment document,
    /// an attachment row (task 146). It follows the communication: record-first from it when it is team-owned (so a
    /// secure communication's content rows are the named Secure team's), and the creator — like the communication
    /// itself — when it is still unfiled (E1).
    /// </summary>
    /// <remarks>Task 146 c1-r1 (owner round 13 item 9): <paramref name="requestedBy"/> — the person whose send or archive
    /// creates the row — is recorded on it (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.ApplyTo"/>).
    /// bff-performance-r1 task 010 (FR-06): <paramref name="ownerLookups"/> is the send request's or the post-send job run's
    /// configuration cache (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache"/>); <see langword="null"/> reads as before.</remarks>
    private Task<Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution> ResolveContentOwnerAsync(
        Guid communicationId, CancellationToken ct, Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null) =>
        _ownership.ResolveOwnerAsync(
            Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ContentOf("sprk_communication", communicationId) with
            {
                RequestedBy = requestedBy,
                LookupCache = ownerLookups,
            },
            ct);

    /// <summary>Writes a resolved content-row owner onto <paramref name="row"/> (unchanged leaves the creator).</summary>
    private static void ApplyContentOwner(DataverseEntity row, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner) =>
        owner.ApplyTo(row);

    private static void ValidateRequest(SendCommunicationRequest request, string correlationId)
    {
        if (request.To.Length == 0)
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: "At least one recipient (To) is required.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }

        if (string.IsNullOrWhiteSpace(request.Subject))
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: "Subject is required.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }

        if (string.IsNullOrWhiteSpace(request.Body))
        {
            throw new SdapProblemException(
                code: "VALIDATION_ERROR",
                title: "Validation Error",
                detail: "Body is required.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId
                });
        }
    }

    /// <summary>
    /// Builds — BEFORE the send — the Dataverse sprk_communication record that tracks a shared-mailbox email, with its
    /// filing and owner decided (task 146 r1). Task 065: <c>sprk_isinternalonly</c> is explicit (the request's value,
    /// else false) and <c>sprk_sentby</c> is the calling user (<paramref name="senderObjectId"/>) — the mailbox is only
    /// the From address.
    /// </summary>
    /// <exception cref="SdapProblemException">409 owner refusal (nothing sent or written).</exception>
    private async Task<DataverseEntity> BuildDataverseRecordAsync(
        SendCommunicationRequest request,
        ApprovedSenderResult sender,
        string? senderObjectId,
        HttpContext? sentBy,
        string correlationId,
        CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null)
    {
        var communication = new DataverseEntity("sprk_communication")
        {
            ["sprk_name"] = $"Email: {TruncateTo(request.Subject, 200)}",
            ["sprk_communicationtype"] = new OptionSetValue((int)request.CommunicationType),
            ["statuscode"] = new OptionSetValue((int)CommunicationStatus.Send),
            ["statecode"] = new OptionSetValue(0), // Active
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Outgoing),
            ["sprk_bodyformat"] = new OptionSetValue((int)request.BodyFormat),
            ["sprk_to"] = string.Join("; ", request.To),
            ["sprk_from"] = sender.Email,
            ["sprk_subject"] = request.Subject,
            ["sprk_body"] = request.SystemMail?.StoredBody ?? request.Body, // task 185: system mail stores the caller's redacted body
            ["sprk_isinternalonly"] = RequestedInternalOnly(request),
            ["sprk_graphmessageid"] = correlationId,
            ["sprk_sentat"] = DateTimeOffset.UtcNow.DateTime,
            ["sprk_correlationid"] = correlationId
        };

        await StampSentByFromObjectIdAsync(communication, senderObjectId, ct);

        // Only set CC/BCC if provided
        if (request.Cc is { Length: > 0 })
            communication["sprk_cc"] = string.Join("; ", request.Cc);
        if (request.Bcc is { Length: > 0 })
            communication["sprk_bcc"] = string.Join("; ", request.Bcc);

        // Reply-thread continuity (FR-06): stamp the parent's Internet-Message-Id when provided.
        if (!string.IsNullOrWhiteSpace(request.InReplyToMessageId))
            communication["sprk_inreplyto"] = request.InReplyToMessageId;

        // Set attachment fields if attachments were included
        if (request.AttachmentDocumentIds is { Length: > 0 })
        {
            communication["sprk_hasattachments"] = true;
            communication["sprk_attachmentcount"] = request.AttachmentDocumentIds.Length;
        }

        // Reply/Reply All/Forward regarding inheritance (task 124) + primary association (regarding lookup, FR-26 stamps,
        // denormalized fields), then the owner over every parent now on the row (task 146): its parents' team; unfiled
        // keeps its creator (E1). A refusal is a 409 BEFORE the send.
        var owner = await ResolveOutboundOwnerAsync(communication, request, sentBy, correlationId, ct, requestedBy);
        owner.ApplyTo(communication);

        return communication;
    }

    /// <summary>
    /// Maps from EntityType to (Dataverse lookup field name, target entity set name).
    /// </summary>
    private static readonly Dictionary<string, (string LookupField, string EntitySetName)> RegardingLookupMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sprk_matter"] = ("sprk_regardingmatter", "sprk_matters"),
        ["sprk_organization"] = ("sprk_regardingorganization", "sprk_organizations"),
        ["contact"] = ("sprk_regardingperson", "contacts"),
        ["sprk_project"] = ("sprk_regardingproject", "sprk_projects"),
        ["sprk_analysis"] = ("sprk_regardinganalysis", "sprk_analysises"),
        ["sprk_budget"] = ("sprk_regardingbudget", "sprk_budgets"),
        ["sprk_reportcard"] = ("sprk_regardingreportcard", "sprk_reportcards"),
        ["sprk_invoice"] = ("sprk_regardinginvoice", "sprk_invoices"),
        ["sprk_workassignment"] = ("sprk_regardingworkassignment", "sprk_workassignments"),
        ["sprk_servicerequest"] = ("sprk_regardingservicerequest", "sprk_servicerequests"),
        ["sprk_event"] = ("sprk_regardingevent", "sprk_events"),
        ["account"] = ("sprk_regardingaccount", "accounts"),
        // spaarke-ip-module-r1 task 032 (FR-17, ADR-024): the IP family and the IP right (typed lookups live on
        // sprk_communication since task 015). sprk_regardingipfamily is also the family stamp, so an association to a right
        // sets sprk_regardingipright here and the stamp below copies the right's family. MIRRORED by
        // EmailDraftToolHandler.RegardingLookupColumns (IpRegardingTargetTests pins the two for these keys).
        ["sprk_ipfamily"] = ("sprk_regardingipfamily", "sprk_ipfamilies"),
        ["sprk_ipright"] = ("sprk_regardingipright", "sprk_iprights"),
    };

    /// <summary>
    /// Maps the primary association (associations[0]) to Dataverse regarding lookup
    /// and denormalized text fields on the sprk_communication entity.
    /// </summary>
    private async Task MapAssociationFieldsAsync(
        DataverseEntity communication,
        CommunicationAssociation[]? associations,
        string correlationId,
        CancellationToken ct)
    {
        if (associations is not { Length: > 0 })
            return;

        communication["sprk_associationcount"] = associations.Length;

        var primary = associations[0];

        // Set the regarding lookup field for the primary association
        if (RegardingLookupMap.TryGetValue(primary.EntityType, out var mapping))
        {
            communication[mapping.LookupField] = new EntityReference(primary.EntityType, primary.EntityId);

            // Ontology task 176 (D-216): a server-set secondary association the caller files the row under too (the budget
            // inquiry's matter). Written BEFORE the stamp, so the inherited Access Permission and the owner question see it.
            foreach (var also in associations.Skip(1).Where(a => a.AlsoRegarding && a.EntityId != Guid.Empty))
            {
                if (RegardingLookupMap.TryGetValue(also.EntityType, out var alsoMapping))
                    communication[alsoMapping.LookupField] = new EntityReference(also.EntityType, also.EntityId);
            }

            // FR-26 core-ancestor stamp (task 052) - applied AFTER the typed lookup so it survives, and
            // after CopyRegardingFromSourceAsync so an explicit association's ancestor wins over an
            // inherited one. Five of the fourteen mapped targets are child-class (analysis, invoice, event,
            // IP right and - via the reply path - communication), so an email filed against an invoice would
            // otherwise carry no matter stamp and stay invisible to everyone whose access comes from
            // that matter.
            await StampCoreAncestorOrThrowAsync(communication, primary.EntityType, primary.EntityId, correlationId, ct);

            MarkFiledBySender(communication);
        }
        else
        {
            _logger.LogWarning(
                "Unknown entity type for association lookup mapping: {EntityType}. Regarding lookup will not be set.",
                primary.EntityType);
        }

        // A reply's copied display values describe the SOURCE's record (CopyRegardingFromSourceAsync): unless the explicit
        // association names that same record they leave with the id they described, so the row never holds one record's id
        // beside another's values. The association's own name and url are written below when it gives them; otherwise they
        // stay unset.
        DropDisplayValuesUnlessSameRecord(communication, primary.EntityId);

        // Set denormalized regarding fields
        if (primary.EntityName is not null)
            communication["sprk_regardingrecordname"] = TruncateTo(primary.EntityName, 100);

        communication["sprk_regardingrecordid"] = TruncateTo(primary.EntityId.ToString(), 100);

        // Task 045f: the url is the one of the association's own record, never the text the request carried; an association
        // of a table the map does not know names no record this row can be filed under, so it carries no url.
        if (primary.EntityUrl is not null && primary.EntityType is { } urlTable && RegardingLookupMap.ContainsKey(urlTable))
            communication["sprk_regardingrecordurl"] = Dataverse.InvoiceFamilyCoreRecordGuard.CanonicalRecordUrl(urlTable, primary.EntityId);
    }

    /// <summary>
    /// Marks an outgoing communication's regarding as settled (<see cref="Engine.AssociationStatusCodes.Resolved"/>) when the
    /// send itself filed it: an explicit association the sender chose, or the record whose thread the message was posted
    /// into. The association engine never evaluates an outgoing row, so without this the status stays empty and the email
    /// page's "Related to" panel offers the row for review ("No confident match") although its regarding lookup is set.
    /// A reply's inherited regarding is marked only when the parent's was settled (<see cref="CopyRegardingFromSourceAsync"/>).
    /// An association whose type maps to no regarding lookup files nothing, so it is not marked. A post into a record's
    /// thread is marked whoever sends it (an external contact's post included): the thread's record is the filing.
    /// </summary>
    private static void MarkFiledBySender(DataverseEntity communication) =>
        communication["sprk_associationstatus"] = new OptionSetValue(Engine.AssociationStatusCodes.Resolved);

    /// <summary>
    /// #4311 (owner, 2026-12-15): a communication records its own narrowing (<c>InheritedAccessPermission.RecordTables</c>),
    /// so the stamp gives it no bare inherited value (task 189's fence). A NEW communication's Access Permission and its record
    /// are decided here, for its create, by the one decision (<c>CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync</c>:
    /// max(own, inherited), from every filing parent the payload names). The payload's own value, if any, is its own narrowing.
    /// Nothing is written when it cannot be decided (the reconcile job looks at the row again). Never throws (cancellation aside).
    /// </summary>
    private async Task ApplyNewCommunicationAccessPermissionAsync(DataverseEntity communication, CancellationToken ct)
    {
        var own = communication.GetAttributeValue<OptionSetValue>(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column)?.Value;
        var fields = communication.Attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase);
        var decided = await _coreAncestors
            .DecideNewDocumentAccessPermissionAsync(communication.LogicalName, fields, own, ct)
            .ConfigureAwait(false);
        if (decided.Write is { } level)
            communication[Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column] = new OptionSetValue(level);
        if (decided.Record is { } record)
            communication[Sprk.Bff.Api.Services.Access.AccessInheritance.Column] = record;
    }

    /// <summary>
    /// #4311 F2-2: the stable code logged when a reply/forward's source Access Permission cannot be read or is no known level, so
    /// the reply/forward is created Restricted (fail closed).
    /// </summary>
    internal const string ReplySourceAccessPermissionUnreadableCode = "sdap.access.reply_source_access_unreadable";

    /// <summary>
    /// #4311 F2-2 (owner ruling): stages a reply/forward's narrowing carried from its source (<paramref name="level"/>, Limited
    /// or Restricted) as the new row's OWN value, with its <see cref="Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing"/>
    /// record, before <see cref="ApplyNewCommunicationAccessPermissionAsync"/> — as the #3880 staging does for an archived
    /// document (<see cref="StageEmbeddedAttachmentNarrowing"/>) — so the decision keeps it: max(own, parents). Never lowers a
    /// value already on the row. Where this environment has no record column, the value alone is staged (the decision's
    /// raise-only fallback still raises to it); where the column set cannot be read, the value alone too (fail closed). Never
    /// throws (cancellation aside).
    /// </summary>
    private async Task StageReplySourceNarrowingAsync(
        DataverseEntity communication, int level, string correlationId, CancellationToken ct)
    {
        var own = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.MostRestrictive(
                [communication.GetAttributeValue<OptionSetValue>(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column)?.Value, level])
            ?? Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted;

        IReadOnlySet<string>? columns;
        try
        {
            columns = await _coreAncestors.ProbeColumnsAsync(communication.LogicalName, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "A reply/forward's carried Access Permission is staged without its record: the communication's columns could " +
                "not be read | CorrelationId: {CorrelationId}", correlationId);
            columns = null;
        }

        if (columns is not null && !columns.Contains(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column))
            return; // no Access Permission column on communications in this environment: nothing to carry it in

        if (columns?.Contains(Sprk.Bff.Api.Services.Access.AccessInheritance.Column) == true)
            StageEmbeddedAttachmentNarrowing(communication, own);
        else
            communication[Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column] = new OptionSetValue(own);
    }

    /// <summary>
    /// The FR-26 core-ancestor stamp for a communication whose typed regarding lookup is already bound (task 052), shared
    /// by an explicit association (<see cref="MapAssociationFieldsAsync"/>) and a thread-inherited regarding
    /// (<see cref="ApplyTargetThreadAsync"/>, task 065 fix round 2).
    /// </summary>
    /// <exception cref="SdapProblemException">502 when the ancestor cannot be derived (NFR-01 fail closed).</exception>
    private async Task StampCoreAncestorOrThrowAsync(
        DataverseEntity communication, string entityType, Guid entityId, string correlationId, CancellationToken ct)
    {
        var stamp = await _coreAncestors
            .StampAsync(communication, entityType, entityId, ct)
            .ConfigureAwait(false);

        if (!stamp.Succeeded)
        {
            // NFR-01 fail-closed, in this class's existing error contract (SdapProblemException, as
            // ValidateRequest uses). Recording an unstamped communication would leave a row nobody
            // downstream of the regarding record can see - a silent under-grant, worse than a loud
            // failure the caller can retry.
            throw new SdapProblemException(
                code: "CORE_ANCESTOR_DERIVATION_FAILED",
                title: "Regarding association could not be resolved",
                detail: "The core-record ancestor of the regarding target could not be derived, so the "
                      + "communication cannot be filed with correct access inheritance.",
                statusCode: 502,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["regardingEntityType"] = entityType,
                });
        }
    }

    /// <summary>
    /// Reply / Reply All / Forward regarding INHERITANCE (UAT R4 D12-1 / task 124). Copies the
    /// parent (source) communication's regarding association onto a NEW draft <paramref name="communication"/>:
    /// reads ALL populated <c>sprk_regarding*</c> typed lookups (<see cref="Engine.RegardingFieldMap.AllRegardingFields"/>)
    /// plus the denormalized regarding pointer (id/type/name/url) + association count from the source, and writes
    /// each populated value onto the new record. This is a DIRECT COPY — it never invokes the Association Engine
    /// and never re-derives (per the task-124 constraint + owner intent). Additive: only populated source fields
    /// are set; a sibling regarding field is never cleared (mirrors task-042 write semantics). Best-effort /
    /// non-fatal — an inheritance-read failure MUST NOT fail the send (NFR-02).
    /// </summary>
    /// <returns>
    /// <see cref="SourceCopy.ExplicitlyNotInternal"/>: <c>true</c> only when the source row was read AND its
    /// <c>sprk_isinternalonly</c> is explicitly <c>false</c> (task 065 fix round 1: the flag rides on the one source read, no
    /// second read). A true or null flag, a null row or a failed read gives <c>false</c> so the caller fails closed.
    /// <see cref="SourceCopy.Narrowing"/> (#4311 F2-2): the source's stored Access Permission when it is stricter than Standard
    /// (Limited or Restricted), read app-only on the same read; Restricted when it cannot be read or is no known level (fail
    /// closed, logged with <see cref="ReplySourceAccessPermissionUnreadableCode"/>); <c>null</c> for Standard or no value.
    /// </returns>
    private async Task<SourceCopy> CopyRegardingFromSourceAsync(
        DataverseEntity communication, Guid sourceCommunicationId, string correlationId, CancellationToken ct)
    {
        try
        {
            // #4311 F2-2: the source's Access Permission rides on the same read where this environment has the column. A column
            // set that cannot be read leaves it unread (the regarding copy still runs) and counts as unreadable (fail closed).
            bool? readsAccess;
            try
            {
                readsAccess = (await _coreAncestors.ProbeColumnsAsync(communication.LogicalName, ct).ConfigureAwait(false))
                    .Contains(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column);
            }
            catch (Exception probeFault) when (probeFault is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                readsAccess = null;
            }

            var columns = new List<string>
            {
                "sprk_regardingrecordid", "sprk_regardingrecordtype", "sprk_regardingrecordname",
                "sprk_regardingrecordurl", "sprk_regardingrecordnumber", "sprk_associationcount", "sprk_isinternalonly",
                "sprk_associationstatus",
            };
            if (readsAccess == true)
                columns.Add(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column);
            columns.AddRange(Engine.RegardingFieldMap.AllRegardingFields);

            var source = await _genericEntityService.RetrieveAsync(
                "sprk_communication", sourceCommunicationId, columns.ToArray(), ct);

            var copied = 0;
            foreach (var (entityLogicalName, field) in Engine.RegardingFieldMap.All)
            {
                // Only copy a populated typed lookup; never overwrite a value already set on the new
                // record by an explicit association (MapAssociationFields runs AFTER this — explicit wins).
                if (!communication.Attributes.ContainsKey(field)
                    && source.GetAttributeValue<EntityReference>(field) is { } er)
                {
                    communication[field] = new EntityReference(
                        string.IsNullOrWhiteSpace(er.LogicalName) ? entityLogicalName : er.LogicalName, er.Id);
                    copied++;
                }
            }

            // Denormalized regarding pointer — copy only populated values (additive).
            CopyStringIfPresent(source, communication, "sprk_regardingrecordid");

            // The display values (name, url, number) and the pair's TYPE describe the record the id names, so they are copied
            // only beside that id: the row must now hold the source's id, and it must parse as an id. A source with display
            // values but no usable id copies none, so the row never holds values with nothing to say which record they are of.
            // The type is a lookup to sprk_recordtype_ref, copied as a reference (045c, owner Q6 (c); the string read this
            // replaces always came back empty, so a reply never carried the type).
            if (SameRecord(communication.GetAttributeValue<string>("sprk_regardingrecordid"),
                    source.GetAttributeValue<string>("sprk_regardingrecordid")))
            {
                CopyStringIfPresent(source, communication, "sprk_regardingrecordname");
                CopyRecordUrlOfTheCopiedRecord(source, communication);
                CopyStringIfPresent(source, communication, "sprk_regardingrecordnumber");

                if (source.GetAttributeValue<EntityReference>("sprk_regardingrecordtype") is { Id: var typeId } && typeId != Guid.Empty
                    && !communication.Attributes.ContainsKey("sprk_regardingrecordtype"))
                {
                    communication["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", typeId);
                }
            }

            var count = source.GetAttributeValue<int?>("sprk_associationcount");
            if (count is > 0 && !communication.Attributes.ContainsKey("sprk_associationcount"))
                communication["sprk_associationcount"] = count.Value;

            // An inherited regarding is settled only when the parent's was: a reply to an email still awaiting review is not
            // settled by replying, and it is not added to the review queue either (CommunicationQueueFeedService lists every
            // non-empty, non-Resolved status), so any other parent status leaves the reply's empty, as before. An explicit
            // association mapped afterwards marks the row settled regardless (MarkFiledBySender).
            if (copied > 0
                && source.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value == Engine.AssociationStatusCodes.Resolved)
            {
                MarkFiledBySender(communication);
            }

            _logger.LogInformation(
                "Inherited {Count} regarding lookup(s) from source communication {SourceId} onto new draft | CorrelationId: {CorrelationId}",
                copied, sourceCommunicationId, correlationId);

            var sourceLevel = readsAccess == true ? source.GetAttributeValue<OptionSetValue>(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column)?.Value : null;
            int? narrowing = readsAccess is null
                ? SourceAccessPermissionUnreadable(sourceCommunicationId, correlationId)
                : sourceLevel switch
                {
                    null or Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Standard => null,
                    Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Limited
                        or Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted => sourceLevel,
                    _ => SourceAccessPermissionUnreadable(sourceCommunicationId, correlationId),
                };

            return new SourceCopy(source.GetAttributeValue<bool?>("sprk_isinternalonly") == false, narrowing);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Regarding inheritance from source communication {SourceId} failed (non-fatal) | CorrelationId: {CorrelationId}",
                sourceCommunicationId, correlationId);

            // Fail closed (task 065 fix round 1): the parent's flag is unknown, so the reply is not shareable. #4311 F2-2: its
            // Access Permission is unknown too, so the reply/forward is Restricted.
            return new SourceCopy(false, SourceAccessPermissionUnreadable(sourceCommunicationId, correlationId));
        }
    }

    /// <summary>#4311 F2-2: what <see cref="CopyRegardingFromSourceAsync"/> read from a reply/forward's source.</summary>
    /// <param name="ExplicitlyNotInternal">The source's <c>sprk_isinternalonly</c> is explicitly <c>false</c>.</param>
    /// <param name="Narrowing">The narrowing the reply/forward carries as its own (Limited or Restricted), or <c>null</c>.</param>
    private readonly record struct SourceCopy(bool ExplicitlyNotInternal, int? Narrowing);

    /// <summary>#4311 F2-2: logs (ids only) that a source's Access Permission is unknown, and answers Restricted (fail closed).</summary>
    private int SourceAccessPermissionUnreadable(Guid sourceCommunicationId, string correlationId)
    {
        _logger.LogWarning(
            "[{Code}] The Access Permission of source communication {SourceId} could not be read or is no known level; the " +
            "reply/forward is created Restricted | CorrelationId: {CorrelationId}",
            ReplySourceAccessPermissionUnreadableCode, sourceCommunicationId, correlationId);
        return Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted;
    }

    /// <summary>
    /// Whether two stored record ids name the same record: both parse as ids (braces, hyphens and letter case do not matter)
    /// and are equal. A value that does not parse, or is absent, names no record, so it is different from every other value.
    /// </summary>
    private static bool SameRecord(string? left, string? right) =>
        Guid.TryParse(left, out var a) && Guid.TryParse(right, out var b) && a == b;

    /// <summary>
    /// The display values of the regarding pointer (type, number, name, url) describe the record the row's
    /// <c>sprk_regardingrecordid</c> names. Before that id is written for <paramref name="newRecordId"/>, they are removed
    /// unless the row's current id already names that same record (<see cref="SameRecord"/>); an absent id counts as a
    /// different record. The caller then writes whatever display values it has for the new record.
    /// </summary>
    private static void DropDisplayValuesUnlessSameRecord(DataverseEntity communication, Guid newRecordId)
    {
        if (SameRecord(communication.GetAttributeValue<string>("sprk_regardingrecordid"), newRecordId.ToString()))
            return;

        communication.Attributes.Remove("sprk_regardingrecordtype");
        communication.Attributes.Remove("sprk_regardingrecordnumber");
        communication.Attributes.Remove("sprk_regardingrecordname");
        communication.Attributes.Remove("sprk_regardingrecordurl");
    }

    /// <summary>
    /// Task 045f: a reply's copy of its source's record url, as the url of the record the copied id names — never the source's
    /// stored text, which can describe another record. The table is the copied typed regarding lookup that names that id;
    /// with none, the url's own table when its id is that id. A url naming another record, or none, is not copied. Additive:
    /// a url the row already carries is kept.
    /// </summary>
    private static void CopyRecordUrlOfTheCopiedRecord(DataverseEntity source, DataverseEntity target)
    {
        if (target.Attributes.ContainsKey("sprk_regardingrecordurl")
            || !Guid.TryParse(target.GetAttributeValue<string>("sprk_regardingrecordid"), out var pairId))
        {
            return;
        }

        var table = Engine.RegardingFieldMap.All
            .Select(r => target.GetAttributeValue<EntityReference>(r.RegardingField))
            .FirstOrDefault(r => r is not null && r.Id == pairId && !string.IsNullOrWhiteSpace(r.LogicalName))?.LogicalName;
        if (Dataverse.RegardingPairWrite.TryAdmitRecordUrl(source.GetAttributeValue<string>("sprk_regardingrecordurl"), table, pairId, out var canonical))
            target["sprk_regardingrecordurl"] = canonical;
    }

    /// <summary>Copies a non-empty string attribute from <paramref name="source"/> to <paramref name="target"/>
    /// only when the target does not already carry it (additive; explicit values win).</summary>
    private static void CopyStringIfPresent(DataverseEntity source, DataverseEntity target, string field)
    {
        if (target.Attributes.ContainsKey(field)) return;
        var val = source.GetAttributeValue<string>(field);
        if (!string.IsNullOrWhiteSpace(val)) target[field] = val;
    }

    /// <summary>
    /// Archives the sent communication as a .eml file in SharePoint Embedded
    /// and creates a sprk_document record linking to the archived file.
    /// </summary>
    /// <param name="sentAttachments">
    /// Ontology task 177 (review F1b): the attachments the send just transmitted, in memory. The two send paths pass them (an
    /// empty list when the send had none), because their <c>sprk_communicationattachment</c> rows are created AFTER this archive
    /// (Step 7), so a row-based embed would always be empty. Null on the on-demand archive (<c>ArchiveExistingAsync</c>), which
    /// keeps reading the rows (<see cref="FetchEmlAttachmentsForEmbedAsync"/>), unchanged.
    /// </param>
    /// <param name="sentSources">
    /// The source <c>sprk_document</c> of each of <paramref name="sentAttachments"/> that was read from one (index-aligned with
    /// the document attachments; an attachment with no source document has no entry). The .eml carries their bytes, so it is
    /// created with their most restrictive own Access Permission (<see cref="EmbeddedSourcesAccessPermissionAsync"/>). Ignored
    /// when <paramref name="sentAttachments"/> is null: the on-demand archive takes the sources of the rows it embeds from
    /// <see cref="FetchEmlAttachmentsForEmbedAsync"/> (uac-r2 F-177-R2-1).
    /// </param>
    private async Task<Guid> ArchiveToSpeAsync(
        SendCommunicationRequest request,
        SendCommunicationResponse partialResponse,
        Guid communicationId,
        CancellationToken ct,
        int emailDirection = 100000001, // default Sent — send-path callers are always outbound
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null,
        IReadOnlyList<ChannelAttachment>? sentAttachments = null,
        IReadOnlyList<OutboundAttachmentSource>? sentSources = null,
        bool recheckBeforeCreate = false,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null)
    {
        // bff-performance-r1 task 010 (FR-06): the post-send job run's cache, else the send request's (null: every read as before).
        ownerLookups ??= request.OwnerConfigurationReads;

        // 1. Fetch the communication's attachment bytes from SPE (best-effort per attachment; NFR-06)
        // and generate the archival artifact via the channel archiver seam (dispatch by CommunicationType
        // — ADR-045 rule 4) WITH those attachments embedded, so opening the .eml reproduces the original
        // email intact (UAT #4 — faithful original). The attachments are STILL archived separately as
        // sprk_document records elsewhere; both copies exist by design.
        // Task 146: the archive document is owned like its communication. Resolved FIRST, so a refusal leaves neither
        // bytes in SPE nor a row (the callers' existing handling: non-fatal on both send paths, a 409 on demand).
        var archiveOwner = await ResolveContentOwnerAsync(communicationId, ct, requestedBy, ownerLookups);
        if (archiveOwner.IsRefused)
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException("sprk_document", archiveOwner);

        // Review F1b: at send time the embed is the bytes just sent (the attachment rows do not exist yet); on demand, the rows.
        List<EmlAttachment> emlAttachments;
        if (sentAttachments is not null)
        {
            emlAttachments = sentAttachments.Select(a => new EmlAttachment
            {
                FileName = a.Name,
                Content = a.Content,
                ContentType = a.ContentType ?? InferContentType(a.Name),
            }).ToList();
        }
        else
        {
            // uac-r2 F-177-R2-1: the on-demand embed's sources are the documents its rows were verified against, so the
            // .eml is narrowed like a send's (inbound archives embed too).
            (emlAttachments, sentSources) = await FetchEmlAttachmentsForEmbedAsync(communicationId, ct);
        }

        // The embedded bytes must not widen access (uac-r2): the .eml takes its sources' most restrictive own value.
        var embeddedNarrowing = sentSources is { Count: > 0 }
            ? await EmbeddedSourcesAccessPermissionAsync(sentSources, ct)
            : null;

        var emlResult = _channelDispatcher.ResolveArchiver(request.CommunicationType)
            .GenerateEml(request, partialResponse, emlAttachments);

        // 2. Upload to SPE at {commId:N}_{fileName}.eml — FLAT, in the container root.
        //
        // WHY THE GUID MOVED FROM A FOLDER SEGMENT INTO THE FILENAME. In SPE, uploading to a PATH makes
        // Graph implicitly create every folder segment in it, so "/communications/{id}/…" minted a
        // `communications` folder plus a per-communication subfolder on every archival. But the {id}
        // segment was ALSO the only thing keeping two communications' identically-named .eml files apart:
        // UploadSmallAsync resolves to graphClient.Drives[…].Root.ItemWithPath(path).Content.PutAsync,
        // Graph's path-keyed simple PUT, which accepts NO @microsoft.graph.conflictBehavior and is a
        // silent, unconditional REPLACE. Flattening to a bare {fileName} would therefore have been silent
        // DATA LOSS. Folding the id into the filename keeps the write flat AND keeps it unique — the same
        // filename-carries-the-uniqueness approach IncomingCommunicationProcessor's attachment upload uses
        // (`$"{communicationId:N}_{SpeUploadPath.SanitizeFileName(fileName)}"`).
        //
        // Content-type: UploadSmallAsync does not accept an explicit content-type; Graph/SPE infers it
        // from the object's ".eml" path extension → message/rfc822 (mirrors InferContentType's mapping),
        // so the archived object downloads/opens as an email file in Outlook (UAT #4c). The prefix is
        // added ahead of the name, so the ".eml" extension remains the last segment and inference holds.
        // SANITIZED 2026-08-29 (defence in depth). The archiver seam is pluggable — ICommunicationArchiver
        // has two implementations today and channel authors add more — so the flatness of this path must not
        // depend on every future archiver remembering to sanitize the name it returns. Folding the id in
        // front does not protect it: "{id}_a/b.eml" still mints an "{id}_a" folder.
        var spePath = $"{communicationId:N}_{SpeUploadPath.SanitizeFileName(emlResult.FileName)}";

        using var stream = new MemoryStream(emlResult.Content);
        // SpeFileStore is Scoped — resolve it per-operation (R9); scope lives to method end.
        using var speScope = (_scopeFactory ?? throw new InvalidOperationException(
            "IServiceScopeFactory is required to resolve SpeFileStore for SPE archival.")).CreateScope();
        var speFileStore = speScope.ServiceProvider.GetRequiredService<SpeFileStore>();

        // ── ROUTED 2026-08-28 (unified-access-control-r2 task 076) ──────────────────────────────
        // This USED to read `_options.ArchiveContainerId` directly, which put a SECURE matter's
        // archived .eml into the shared archive container. A .eml is the FULL message body, so it is
        // at least as disclosing as any attachment — and because SharePoint Embedded permissions are
        // additive-only, no later permission change can retract it.
        //
        // Task 075 fixed the INBOUND .eml (IncomingCommunicationProcessor.ArchiveEmlAsync) with
        // exactly this call and exactly this reasoning. This is its OUTBOUND / on-demand twin, which
        // 075 did not reach: three callers land here — ArchiveExistingAsync (on-demand, which also
        // re-archives inbound mail), SendAsync, and SendAsUserAsync.
        //
        // ArchiveContainerId is still the answer for a non-secure communication — it is INV-7's
        // tier-3 server-side default (projects/spaarke-multi-container-multi-index-r1/design.md
        // §82-88), which is why it is passed IN as the fallback rather than read as the decision.
        // The resolver consults the communication's securable regarding first.
        //
        // Resolved off `speScope` rather than injected: CommunicationContainerResolver is Scoped and
        // this class is not, which is the same reason SpeFileStore is resolved here. The decision
        // therefore had to move BELOW the scope creation — it used to sit above it.
        var driveId = await ResolveCommunicationContentContainerAsync(speScope, communicationId, ct, contentIsNarrowed: embeddedNarrowing is not null);

        if (string.IsNullOrWhiteSpace(driveId))
        {
            // Same exception and message as before the routing change, so the three callers'
            // existing handling is unchanged: ArchiveExistingAsync translates it to
            // ARCHIVE_NOT_CONFIGURED (500) and both send paths treat it as non-fatal.
            throw new InvalidOperationException("ArchiveContainerId not configured for SPE archival");
        }
        var fileHandle = await speFileStore.UploadSmallAsync(driveId, spePath, stream, ct);

        _logger.LogInformation(
            "Archived communication .eml to SPE | CommunicationId: {CommunicationId}, Path: {Path}",
            communicationId, spePath);

        // 3. Create sprk_document record linking to the archived file
        var document = new DataverseEntity("sprk_document")
        {
            // Display name carries the generated .eml file name (not a bare "Archived: {subject}" with no
            // extension) so it reads as an email file in the DMS (UAT #4b). sprk_filename is unchanged.
            ["sprk_documentname"] = TruncateTo(emlResult.FileName, 200),
            ["sprk_filename"] = emlResult.FileName, // AI analyzer reads this for file type detection
            ["sprk_documenttype"] = new OptionSetValue(100000006), // Email
            ["sprk_sourcetype"] = new OptionSetValue(659490003), // Email Archive
            ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
            ["sprk_graphitemid"] = fileHandle?.Id,
            [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = fileHandle?.Id, // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
            ["sprk_graphdriveid"] = driveId,
            ["sprk_isemailarchive"] = true,
            ["sprk_emailsubject"] = request.Subject,
            ["sprk_emailfrom"] = partialResponse.From,
            ["sprk_emailto"] = string.Join("; ", request.To),
            ["sprk_emaildirection"] = new OptionSetValue(emailDirection), // 100000001 Sent (default) / 100000000 Received
            ["sprk_emaildate"] = partialResponse.SentAt.DateTime,
        };
        ApplyContentOwner(document, archiveOwner); // task 146 — C's answer, kept unless the document is filed below
        StageEmbeddedAttachmentNarrowing(document, embeddedNarrowing); // review F1b + uac-r2: in this same create

        // ISS-010 part E (Q3, field-mapping-r1): the on-demand archive asks again, after the PUT and before the create, whether another
        // archive of this communication created its Document meanwhile (it may have gone on without the lock). No second row is created, and the
        // detected race is an Error. Between two on-demand archives (route and job) the PUT went to the same path, so the existing
        // Document still names the file. Known limit (field-mapping-r1 review of #3260): the send's own inline archive names its file
        // from the send time, not sprk_sentat, and takes no comm-archive lock, so if it races an on-demand archive the on-demand .eml is
        // left in SPE with no Document; and if the on-demand create lands first, the send's archive (no re-check) makes a second
        // Document (pre-existing with DeferPostSend off).
        if (recheckBeforeCreate && await FindExistingArchiveDocumentAsync(communicationId, ct) is { } racedDocumentId)
        {
            _logger.LogError(
                "Duplicate .eml archive detected: Document {DocumentId} was created for communication {CommunicationId} while this archive ran; no second document was created",
                racedDocumentId, communicationId);
            return racedDocumentId;
        }

        // Ontology task 177 A3 (D-218), widened by task 154 (option A) and task 158 round 4a (uac-r2 create-path conditions, Q2):
        // the archive of a Resolved email — sent or received — is created filed like its communication: its governing record in
        // the column D-218's map gives it, every other record in its related column, the owner the resolver answers for the
        // DOCUMENT and its Access Permission, all in this one create (no refresh after it).
        var documentId = (await CreateEmailDocumentAsync(document, communicationId, requestedBy, ct, ownerLookups)).DocumentId;

        _logger.LogInformation(
            "Created sprk_document record for archived .eml | DocumentId: {DocumentId}, CommunicationId: {CommunicationId}",
            documentId, communicationId);

        return documentId;
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 round 4a: creates an email document of <paramref name="communicationId"/> (its .eml
    /// archive or an attachment document) through THE create-time filing helper (<see cref="EmailDocumentFilingMirror.CreateFiling"/>):
    /// filed like the communication, with the document's own owner and Access Permission, in the one create when it is a Resolved
    /// email; created as the caller built it otherwise (and marked for the alignment pass when its filing could not be decided).
    /// Task 158 round 5 (item 2): the helper reads the communication itself, just before the create (never the row this path
    /// read or built before the send and the uploads: a re-file in between would leave the document on the old filing), and
    /// marks the document for the retry when the communication was re-filed during the create.
    /// Round 5b item 6: a document created filed under a secure communication gets its secure record's sharees at once, through
    /// uac-r2's per-child mirror (Scoped, so resolved from a scope of its own for this create).
    /// </summary>
    private async Task<EmailDocumentFilingMirror.CreateFilingResult> CreateEmailDocumentAsync(
        DataverseEntity document, Guid communicationId,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy, CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null,
        bool decideAccessWhenNotFiled = false)
    {
        using var scope = _scopeFactory?.CreateScope();
        var shares = scope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer>();
        // Task 158 round 6 (item 1): the scoped mirror un-files a document created filed when the communication was
        // un-confirmed during its create.
        var mirror = scope?.ServiceProvider.GetService<EmailDocumentFilingMirror>();
        // bff-performance-r1 task 010 (FR-06): the document's owner and its share sync read the send's or the job run's cache.
        return await new EmailDocumentFilingMirror.CreateFiling(_ownership, _coreAncestors, _genericEntityService, _logger, shares, mirror)
        {
            OwnerLookups = ownerLookups,
            DecidesAccessWhenNotFiled = decideAccessWhenNotFiled,
        }
            .CreateAsync(document, communicationId, current: null, requestedBy, ct);
    }

    /// <summary>
    /// Ontology task 177 review F1b (uac-r2 binding addition): the most restrictive OWN <c>sprk_accesspermission</c> of the
    /// source documents whose bytes the sent .eml embeds (<see cref="Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.MostRestrictive"/>),
    /// read app-only by id. A source that cannot be read, is not found, or holds an unknown level counts as Restricted (fail
    /// closed). Returns <see langword="null"/> when every source is Standard (nothing is written: the .eml's value stands).
    /// </summary>
    private async Task<int?> EmbeddedSourcesAccessPermissionAsync(
        IReadOnlyList<OutboundAttachmentSource> sources, CancellationToken ct)
    {
        var values = new List<int?>(sources.Count);
        foreach (var source in sources)
        {
            // An id that names no document is Restricted too.
            values.Add(await Sprk.Bff.Api.Services.Dataverse.SourceDocumentAccessPermission.ReadAsync(
                _genericEntityService, Guid.TryParse(source.DocumentId, out var sourceId) ? sourceId : Guid.Empty, _logger, ct));
        }

        var level = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.MostRestrictive(values);
        return level == Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Standard ? null : level;
    }

    /// <summary>
    /// Ontology task 177 review F1b (uac-r2): stages the archived .eml's OWN narrowing (Limited or Restricted, from
    /// <see cref="EmbeddedSourcesAccessPermissionAsync"/>) on its create, with its <c>sprk_accessinheritance</c> record
    /// (<see cref="Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing"/>, task 189) in the same write, so the reconciler
    /// keeps it as the document's own and never widens it below its sources. <see langword="null"/> writes nothing.
    /// messaging-communication-app-r4 task 005, FR-09 (c): also stages a Message attachment copy's own Restricted
    /// (<see cref="MessageAttachmentMaterializer.MaterializeAsync"/>, from <see cref="CheckedAttachmentSource.OwnAccessPermission"/>).
    /// </summary>
    internal static void StageEmbeddedAttachmentNarrowing(DataverseEntity document, int? level)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (level is not { } own)
            return;

        document[Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column] = new OptionSetValue(own);
        document[Sprk.Bff.Api.Services.Access.AccessInheritance.Column] =
            Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing(own).Serialize();
    }

    /// <summary>
    /// The container a communication's archived CONTENT is written to — its <c>.eml</c> and (task 097) the copies of its
    /// outbound attachments. One decision for both, asked per file only for what that file carries itself: the
    /// communication's secure regarding's own container when it has one, else (task 172, when switched on) the container of the
    /// record a filed email is filed to, unless the file is narrowed itself, else <c>Communication:ArchiveContainerId</c>
    /// (INV-7's tier-3 default). This is the same <see cref="Engine.CommunicationContainerResolver"/> call the inbound
    /// attachment archive makes (<c>IncomingCommunicationProcessor.ResolveContainerForContentAsync</c>).
    /// </summary>
    /// <remarks>
    /// Throws <see cref="SdapProblemException"/> on a secure regarding with no container of its own
    /// (<c>secure_record_container_missing</c>) or ambiguous ownership — fail closed, never the shared archive. Returns
    /// null only when nothing is secure AND no archive container is configured.
    /// </remarks>
    private Task<string?> ResolveCommunicationContentContainerAsync(
        IServiceScope speScope, Guid communicationId, CancellationToken ct, bool contentIsNarrowed = false)
        => speScope.ServiceProvider
            .GetRequiredService<Engine.CommunicationContainerResolver>()
            .ResolveContainerAsync(communicationId, _options.ArchiveContainerId, ct, contentIsNarrowed);

    /// <summary>The 409 code of a post-send archive whose recorded attachment version cannot be read (task 020 review fix,
    /// owner decision #archive-pin): nothing is archived and the job raises the archive bell at once.</summary>
    internal const string AttachmentVersionUnavailableCode = "ATTACHMENT_VERSION_UNAVAILABLE";

    /// <summary>
    /// bff-performance-r1 task 020 (review fix, owner decision #archive-pin): the attachments a SENT email transmitted, for its
    /// post-send job's archive — exactly the documents and file versions the send recorded, in send order, downloaded through the
    /// send's own <see cref="DownloadAndBuildAttachmentsAsync"/> (app-only, the same pointer check) pinned to those versions. The
    /// attachment rows are not read. None when the send had none. A failed read throws.
    /// </summary>
    private async Task<PreparedAttachments> DownloadSentAttachmentsAsync(
        IReadOnlyList<CommunicationPostSendAttachment> sent, Guid communicationId, CancellationToken ct) =>
        sent.Count == 0
            ? new PreparedAttachments([], [])
            : await DownloadAndBuildAttachmentsAsync(
                sent.Select(a => a.DocumentId).ToArray(), communicationId.ToString(), ct,
                pinned: sent, alreadySent: true);

    /// <summary>
    /// Task 020 (review fix F4): the attachment copies of a sent email's post-send archive (<c>ArchiveToSpe</c>), on
    /// <see cref="CancellationToken.None"/> as the inline path runs them: once the .eml exists, a host stop must not cut the copies
    /// short. Creates only the copies not made yet (<see cref="CountAttachmentCopiesAsync"/>: a copy is known by its document name,
    /// which the attachment's ordinal decides), so a redelivery after a stopped run completes them without a second copy of any.
    /// <paramref name="sent"/> is the bytes already read for the .eml (null: read the
    /// recorded versions now). Best-effort, as inline: a failure is logged and never fails the archive.
    /// </summary>
    private async Task ArchiveSentAttachmentCopiesAsync(
        Guid communicationId, IReadOnlyList<CommunicationPostSendAttachment> sentAttachments, PreparedAttachments? sent,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null)
    {
        if (sentAttachments.Count == 0)
            return;

        var afterArchiveCt = CancellationToken.None;
        try
        {
            var existingCopies = await CountAttachmentCopiesAsync(communicationId, afterArchiveCt);
            if (existingCopies.Values.Sum() >= sentAttachments.Count)
                return;

            sent ??= await DownloadSentAttachmentsAsync(sentAttachments, communicationId, afterArchiveCt);
            if (sent.Attachments.Count == 0)
                return;

            await ArchiveOutboundAttachmentsAsync(
                communicationId, sent.Attachments, sent.Sources, Guid.NewGuid().ToString(), afterArchiveCt, requestedBy, existingCopies,
                ownerLookups);
        }
        catch (Exception attArchEx)
        {
            _logger.LogWarning(
                attArchEx,
                "Outbound attachment archival failed (non-fatal) | CommunicationId: {CommunicationId}",
                communicationId);
        }
    }

    /// <summary>
    /// Task 020 (review fix F4): how many attachment copies (<c>sprk_document</c>, source type Email Attachment, related to the
    /// communication) already exist per document name (<c>sprk_documentname</c>, case-insensitive, as the copies' stored names are
    /// kept apart). PR #3999 review fix: by document name, not by the attachment's own name — the document name carries the " (n)"
    /// planned for the attachment's ordinal, so a copy is matched to the attachment that made it, not to the first of its name.
    /// </summary>
    private async Task<Dictionary<string, int>> CountAttachmentCopiesAsync(Guid communicationId, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_document")
        {
            ColumnSet = new ColumnSet("sprk_documentname"),
            Criteria =
            {
                Conditions =
                {
                    new ConditionExpression("sprk_relatedcommunication", ConditionOperator.Equal, communicationId),
                    new ConditionExpression("sprk_sourcetype", ConditionOperator.Equal, 659490004), // Email Attachment
                },
            },
        };

        var rows = await _genericEntityService.RetrieveMultipleAsync(query, ct);
        return rows.Entities
            .Select(row => row.GetAttributeValue<string>("sprk_documentname") ?? string.Empty)
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Fetches each attachment's bytes from SPE — via its own <c>sprk_graphdriveid</c>/<c>sprk_graphitemid</c>,
    /// through the <see cref="SpeFileStore"/> facade (ADR-007, never a raw Graph client) — and projects them to
    /// <see cref="EmlAttachment"/> for embedding in the archived .eml (UAT #4 faithful original). Best-effort per
    /// attachment (NFR-06): a single attachment that lacks an SPE reference or fails to download is logged and
    /// skipped; the .eml still archives with the body plus the attachments that succeeded, and the send/receive
    /// flow never fails on it. Independent of the SEPARATE per-attachment <c>sprk_document</c> archival (which is
    /// unchanged) — both copies exist by design.
    /// </summary>
    /// <returns>
    /// The embedded attachments, and (index-aligned with them) the <c>sprk_document</c> each one's pointer was verified
    /// against — the source whose own Access Permission the .eml must not widen (uac-r2 F-177-R2-1, as a send's
    /// <see cref="OutboundAttachmentSource"/>s). Only an attachment that is embedded has an entry.
    /// </returns>
    private async Task<(List<EmlAttachment> Attachments, List<OutboundAttachmentSource> Sources)> FetchEmlAttachmentsForEmbedAsync(
        Guid communicationId, CancellationToken ct)
    {
        var result = new List<EmlAttachment>();
        var sources = new List<OutboundAttachmentSource>();

        EntityCollection attachments;
        try
        {
            var query = new QueryExpression("sprk_communicationattachment")
            {
                ColumnSet = new ColumnSet("sprk_name", "sprk_graphitemid", "sprk_graphdriveid", "sprk_document"),
                Criteria =
                {
                    Conditions = { new ConditionExpression("sprk_communication", ConditionOperator.Equal, communicationId) },
                },
            };
            attachments = await _genericEntityService.RetrieveMultipleAsync(query, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to query attachments for .eml embedding (non-fatal) | CommunicationId: {CommunicationId}",
                communicationId);
            return (result, sources);
        }

        foreach (var att in attachments.Entities)
        {
            // Embed EVERY attachment that is stored in SPE, regardless of whether it also has a separate
            // sprk_document — the embed is independent of the standalone archival.
            var itemId = att.GetAttributeValue<string>("sprk_graphitemid");
            if (string.IsNullOrEmpty(itemId)) continue;

            // Prefer the attachment's own drive id; fall back to the archive container.
            var driveId = att.GetAttributeValue<string>("sprk_graphdriveid");
            if (string.IsNullOrEmpty(driveId)) driveId = _options.ArchiveContainerId;
            if (string.IsNullOrEmpty(driveId)) continue;

            var fileName = att.GetAttributeValue<string>("sprk_name") ?? "attachment";

            try
            {
                // SpeFileStore is Scoped — resolve per-attachment (R9); scope spans the stream copy below.
                using var speScope = (_scopeFactory ?? throw new InvalidOperationException(
                    "IServiceScopeFactory is required to resolve SpeFileStore for .eml embed download.")).CreateScope();
                var speFileStore = speScope.ServiceProvider.GetRequiredService<SpeFileStore>();

                // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): the row's pointer is followed as the
                // application, so it is verified against the document it belongs to first. A row naming no document
                // cannot be verified and is skipped (fail closed; the embed is best-effort by design).
                var containerResolver = speScope.ServiceProvider.GetRequiredService<RecordContainerResolver>();
                var linkedDocument = att.GetAttributeValue<EntityReference>("sprk_document");
                if (linkedDocument is null
                    || !await containerResolver.IsDocumentPointerContainerAllowedAsync(linkedDocument.Id, driveId, itemId, ct))
                {
                    _logger.LogWarning(
                        "Attachment '{FileName}' skipped for .eml embedding: its storage pointer could not be verified | CommunicationId: {CommunicationId}",
                        fileName, communicationId);
                    continue;
                }

                await using var content = await speFileStore.DownloadFileAsync(driveId, itemId, ct);
                if (content is null)
                {
                    _logger.LogWarning(
                        "Attachment '{FileName}' returned no content for .eml embedding (skipped) | CommunicationId: {CommunicationId}, ItemId: {ItemId}",
                        fileName, communicationId, itemId);
                    continue;
                }

                using var ms = new MemoryStream();
                await content.CopyToAsync(ms, ct);

                result.Add(new EmlAttachment
                {
                    FileName = fileName,
                    Content = ms.ToArray(),
                    ContentType = InferContentType(fileName),
                });
                sources.Add(new OutboundAttachmentSource(linkedDocument.Id.ToString(), driveId));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to download attachment '{FileName}' for .eml embedding (skipped, non-fatal) | CommunicationId: {CommunicationId}, ItemId: {ItemId}",
                    fileName, communicationId, itemId);
            }
        }

        return (result, sources);
    }

    /// <summary>
    /// Creates sprk_communicationattachment records in Dataverse to link each attached
    /// document to the communication record. Records are created sequentially.
    /// </summary>
    /// <param name="communicationId">The Dataverse sprk_communication record ID.</param>
    /// <param name="attachmentDocumentIds">SPE document IDs that were attached.</param>
    /// <param name="attachmentNames">File names corresponding to each document ID (from metadata fetched during download).</param>
    /// <param name="correlationId">Correlation ID for tracing.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number of attachment records successfully created.</returns>
    private async Task<int> CreateAttachmentRecordsAsync(
        Guid communicationId,
        string[] attachmentDocumentIds,
        string[] attachmentNames,
        string correlationId,
        CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null)
    {
        var createdCount = 0;

        // Task 146: attachment rows carry the communication's attachment names — owned like the communication. A
        // refusal throws before any row (the caller's non-fatal catch turns it into the attachment-record warning).
        var rowOwner = await ResolveContentOwnerAsync(communicationId, ct, requestedBy, ownerLookups);
        if (rowOwner.IsRefused)
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException("sprk_communicationattachment", rowOwner);

        for (var i = 0; i < attachmentDocumentIds.Length; i++)
        {
            var documentId = attachmentDocumentIds[i];
            var documentName = i < attachmentNames.Length ? attachmentNames[i] : $"Attachment {i + 1}";

            var attachment = new DataverseEntity("sprk_communicationattachment")
            {
                ["sprk_name"] = TruncateTo(documentName, 200),
                ["sprk_communication"] = new EntityReference("sprk_communication", communicationId),
                ["sprk_document"] = new EntityReference("sprk_document", Guid.Parse(documentId)),
                ["sprk_attachmenttype"] = new OptionSetValue(100000000) // File
            };
            ApplyContentOwner(attachment, rowOwner);

            var attachmentId = await _genericEntityService.CreateAsync(attachment, ct);
            createdCount++;

            _logger.LogDebug(
                "Created sprk_communicationattachment record | Id: {AttachmentId}, CommunicationId: {CommunicationId}, DocumentId: {DocumentId}, Name: {Name}, CorrelationId: {CorrelationId}",
                attachmentId, communicationId, documentId, documentName, correlationId);
        }

        _logger.LogInformation(
            "Attachment records created | Count: {Count}, CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
            createdCount, communicationId, correlationId);

        return createdCount;
    }

    /// <summary>
    /// Archives each outbound attachment the way the INBOUND archive does
    /// (<c>IncomingCommunicationProcessor.ProcessIncomingAttachmentsAsync</c>): its bytes are saved to SharePoint
    /// Embedded as a NEW file in the communication's container, and a <c>sprk_document</c> linked to the communication
    /// (<c>sprk_relatedcommunication</c>) points at THAT file. Then the Document Profile job is enqueued.
    /// </summary>
    /// <remarks>
    /// <para><b>Why a copy (spaarkeai-word-add-in-r1 task 097, owner option A, 2026-10-06).</b> This used to write the
    /// source <c>sprk_document</c> GUID into <c>sprk_graphitemid</c> and the archive container into
    /// <c>sprk_graphdriveid</c>, so the archived row named no file. Pointing it at the SOURCE document's file instead
    /// would make two rows share one file, and <c>DELETE /api/documents/{id}</c> and <c>DocumentContainerRelocator</c>
    /// delete the file a row points at: deleting the archived copy would delete the original. So every archived row
    /// gets its own file, and the source document's file is never written, moved or deleted here.</para>
    /// <para><b>The bytes</b> are the ones the send already read (<see cref="DownloadAndBuildAttachmentsAsync"/>) —
    /// no second download. Upload is Graph's simple PUT through <see cref="SpeFileStore"/> (ADR-007), as inbound does;
    /// it is good to 250 MB and the send caps all attachments at 35 MB, so no upload session is needed.</para>
    /// <para><b>The file name</b> is <c>{communicationId:N}_{sanitized name}</c>, flat in the container root, like every
    /// archive writer; the prefix is what task 166's document-pointer check reads as "the archive wrote it for this
    /// communication". A name repeated within one send gets a " (n)" suffix, and the upload uses
    /// <see cref="ConflictBehavior.Fail"/>, so an existing file is never replaced and no two rows share one file.</para>
    /// <para><b>As protected as the original</b> (owner decision 2026-10-06): a copy of a SECURE source goes to the
    /// source's own secure container, carries the source's record links that resolve there, and is owned by task 146's
    /// secure-if-any rule over those links — even when the communication is filed against a non-secure record, or is
    /// secure in a different container. A non-secure source goes to the communication's container. When the source's
    /// security cannot be determined, that attachment is not archived (<see cref="ResolveArchiveCopyPlacementAsync"/>);
    /// it never falls back to the communication's container.</para>
    /// <para><b>Failure</b> never fails the send (the email is already out): an owner refusal archives nothing; a
    /// container fault propagates to the caller's non-fatal catch; a per-attachment upload or row failure is logged
    /// and the next attachment continues. An upload that returns no item creates no row.</para>
    /// </remarks>
    /// <summary>
    /// The ownership question for the copy of a SECURE source (owner decision 2026-10-06): <paramref name="secureLinks"/> —
    /// the source's record links that put it in its secure container — are written onto <paramref name="copy"/>, so its own
    /// derived container, task 166's pointer check and task 146's secure-if-any owner all see the secure record, not just
    /// the communication; then the copy is asked about in sprk_document's primary order (UAC task 194b fix round R, B3:
    /// <c>ForChild</c> → <c>ForRow</c>, the order the reconciler asks the written copy in — never the first link named first).
    /// </summary>
    internal static Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext SecureCopyOwnershipOf(
        DataverseEntity copy, IReadOnlyList<(string Column, EntityReference Record)> secureLinks,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy)
    {
        foreach (var (column, record) in secureLinks)
        {
            copy[column] = record;
        }

        return Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ForChild(copy) with { RequestedBy = requestedBy };
    }

    private async Task ArchiveOutboundAttachmentsAsync(
        Guid communicationId,
        IReadOnlyList<ChannelAttachment> attachments,
        IReadOnlyList<OutboundAttachmentSource> sources,
        string correlationId,
        CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null,
        IReadOnlyDictionary<string, int>? existingCopies = null,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null)
    {
        // Task 146: each attachment document is owned like its communication. Resolved FIRST, so a refusal leaves
        // neither bytes in SPE nor a row (logged; best-effort — the send is already complete).
        var docOwner = await ResolveContentOwnerAsync(communicationId, ct, requestedBy, ownerLookups);
        if (docOwner.IsRefused)
        {
            _logger.LogWarning(
                "Outbound attachment documents NOT created for communication {CommunicationId}: {Reason} ({Code}) (task 146) | CorrelationId: {CorrelationId}",
                communicationId, docOwner.Reason, docOwner.RefusalCode, correlationId);
            return;
        }

        // SpeFileStore and the container resolvers are Scoped — resolved per operation (R9).
        using var speScope = (_scopeFactory ?? throw new InvalidOperationException(
            "IServiceScopeFactory is required to resolve SpeFileStore for outbound attachment archival.")).CreateScope();
        var speFileStore = speScope.ServiceProvider.GetRequiredService<SpeFileStore>();
        var containerResolver = speScope.ServiceProvider.GetRequiredService<RecordContainerResolver>();

        // The same container decision as this communication's .eml (fail closed for a secure regarding).
        var communicationDriveId = await ResolveCommunicationContentContainerAsync(speScope, communicationId, ct);
        if (string.IsNullOrWhiteSpace(communicationDriveId))
        {
            throw new InvalidOperationException("ArchiveContainerId not configured for SPE archival");
        }

        // Task 172: where the copy of a narrowed source goes, as an .eml that embeds one does. Asked once, when the first one comes.
        string? narrowedDriveId = null;

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Task 146: how many of the send's attachments carry each own name (case-insensitive, as the stored names are kept
        // apart), so a repeated name's copy carries its stored file's " (n)" and a name that occurs once keeps its own.
        var ownNameCounts = attachments
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        // bff-performance-r1 task 020 (PR #3999 review fix): each attachment's stored name and document name are planned up front, in
        // order, for EVERY attachment — also one skipped below — so both depend on the attachment's ordinal alone: a repeated name's
        // n-th attachment is always " (n)", whichever others are skipped. A post-send job redelivered after a stopped run (review fix
        // F4) knows a copy already made by that planned document name and skips exactly the attachments that have one (one existing
        // copy consumed per skip, so identical planned names — an over-long name written without its suffix — count as before).
        var storedNames = new string[attachments.Count];
        var documentNames = new string[attachments.Count];
        for (var i = 0; i < attachments.Count; i++)
        {
            var ownName = string.IsNullOrWhiteSpace(attachments[i].Name) ? $"Attachment {i + 1}" : attachments[i].Name;

            // One archive's attachments are apart by SpeUploadPath's one rule: a repeated name gets " (n)" (task 145).
            storedNames[i] = SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(ownName), usedNames);

            // Task 146 (owner 2026-11-30): the second copy of a repeated name is "scan (2).pdf" — its stored file's " (n)" on the
            // attachment's own name. sprk_filename keeps the own name.
            documentNames[i] = TruncateTo(
                // Review F1-b: a suffixed name past the 200-character column is not written (truncating would cut the suffix).
                SpeUploadPath.AttachmentDocumentName(
                    ownName, storedNames[i], ownNameCounts.TryGetValue(ownName, out var occurrences) && occurrences > 1, maxLength: 200),
                200);
        }

        var copiesMade = existingCopies is null
            ? null
            : new Dictionary<string, int>(existingCopies, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < attachments.Count; i++)
        {
            var attachment = attachments[i];
            var fileName = string.IsNullOrWhiteSpace(attachment.Name) ? $"Attachment {i + 1}" : attachment.Name;

            if (copiesMade is not null)
            {
                if (copiesMade.TryGetValue(documentNames[i], out var made) && made > 0)
                {
                    copiesMade[documentNames[i]] = made - 1;
                    _logger.LogInformation(
                        "Outbound attachment {Index}/{Total} already archived; not copied again | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                        i + 1, attachments.Count, communicationId, correlationId);
                    continue;
                }
            }

            try
            {
                // Owner decision 2026-10-06: the copy is at least as protected as its source.
                var placement = i < sources.Count
                    ? await ResolveArchiveCopyPlacementAsync(containerResolver, sources[i], ct)
                    : ArchiveCopyPlacement.Skip("its source document is not known");
                if (placement.SkipReason is not null)
                {
                    _logger.LogWarning(
                        "Outbound attachment {Index}/{Total} NOT archived (fail closed; the email was sent): {Reason} | FileName: {FileName}, CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                        i + 1, attachments.Count, placement.SkipReason, fileName, communicationId, correlationId);
                    continue;
                }

                var attachmentDoc = new DataverseEntity("sprk_document")
                {
                    ["sprk_documentname"] = TruncateTo(fileName, 200),
                    ["sprk_filename"] = fileName, // AI analyzer reads this for file type detection
                    ["sprk_documenttype"] = new OptionSetValue(100000006), // Email
                    ["sprk_sourcetype"] = new OptionSetValue(659490004), // Email Attachment
                    ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
                };

                // Task 172: the copy takes over its own source's Access Permission, as the .eml that embeds the same bytes does.
                var ownNarrowing = await EmbeddedSourcesAccessPermissionAsync([sources[i]], ct);
                StageEmbeddedAttachmentNarrowing(attachmentDoc, ownNarrowing);

                var driveId = communicationDriveId;
                if (ownNarrowing is not null && placement.SecureContainerId is null)
                {
                    narrowedDriveId ??= await ResolveCommunicationContentContainerAsync(speScope, communicationId, ct, contentIsNarrowed: true);
                    driveId = !string.IsNullOrWhiteSpace(narrowedDriveId)
                        ? narrowedDriveId
                        : throw new InvalidOperationException("ArchiveContainerId not configured for SPE archival");
                }

                var copyOwner = docOwner;
                if (placement.SecureContainerId is { } secureContainerId)
                {
                    // A SECURE source: the copy goes to the source's secure container and carries the record links that
                    // put the source there, so its own derived container, task 166's pointer check and task 146's
                    // secure-if-any owner all see the secure record — not just the communication.
                    copyOwner = await _ownership.ResolveOwnerAsync(
                        SecureCopyOwnershipOf(attachmentDoc, placement.SecureLinks, requestedBy) with { LookupCache = ownerLookups }, ct);
                    if (copyOwner.IsRefused)
                    {
                        _logger.LogWarning(
                            "Outbound attachment {Index}/{Total} NOT archived: no owner for the secure copy ({Code}: {Reason}) (task 146) | FileName: {FileName}, CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                            i + 1, attachments.Count, copyOwner.RefusalCode, copyOwner.Reason, fileName, communicationId, correlationId);
                        continue;
                    }

                    driveId = secureContainerId;
                }

                // The names planned for this attachment above (task 145's stored " (n)"; task 146's document name).
                var spePath = $"{communicationId:N}_{SpeUploadPath.SanitizeFileName(storedNames[i])}"; // re-sanitizing is a no-op; the flat-path guard reads it here
                attachmentDoc["sprk_documentname"] = documentNames[i];
                using var stream = new MemoryStream(attachment.Content, writable: false);
                var fileHandle = await speFileStore.UploadSmallAsync(driveId, spePath, stream, ConflictBehavior.Fail, ct);
                if (fileHandle?.Id is null)
                {
                    _logger.LogWarning(
                        "Outbound attachment {Index}/{Total} not archived: SharePoint Embedded returned no item (non-fatal) | FileName: {FileName}, CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                        i + 1, attachments.Count, fileName, communicationId, correlationId);
                    continue;
                }

                attachmentDoc["sprk_graphitemid"] = fileHandle.Id;
                attachmentDoc[Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = fileHandle.Id; // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
                attachmentDoc["sprk_graphdriveid"] = driveId;
                ApplyContentOwner(attachmentDoc, copyOwner);

                // Task 158 round 4a (uac-r2 create-path conditions): filed like its communication when that is a Resolved email —
                // its filing, owner and Access Permission in this one create. A secure source's copy, carrying a record link outside
                // the email's filing, is left exactly as built here (round 5b; owner ruling 2026-10-06, option A): no filing of C.
                // Task 172: not filed like it, its Access Permission is still the most restrictive of its own and its parents'.
                var documentId = (await CreateEmailDocumentAsync(
                        attachmentDoc, communicationId, requestedBy, ct, ownerLookups, decideAccessWhenNotFiled: true))
                    .DocumentId;

                _logger.LogInformation(
                    "Archived outbound attachment as a new file | DocumentId: {DocumentId}, FileName: {FileName}, ItemId: {ItemId}, CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                    documentId, fileName, fileHandle.Id, communicationId, correlationId);

                // Enqueue AI analysis for the attachment document (best-effort)
                await EnqueueDocumentAnalysisAsync(documentId, correlationId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to archive outbound attachment {Index}/{Total} (non-fatal) | FileName: {FileName}, CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                    i + 1, attachments.Count, fileName, communicationId, correlationId);
            }
        }
    }

    /// <summary>
    /// Decides where the archived copy of ONE outbound attachment goes — task 097, owner decision 2026-10-06: "keep the
    /// copy as protected as the original". Uses only task 166's resolver (<see cref="RecordContainerResolver"/>) and its
    /// one notion of "secure": a record with <c>sprk_issecure</c> = true and its own <c>sprk_containerid</c>.
    /// </summary>
    /// <remarks>
    /// <list type="number">
    /// <item><b>Is the source marked secure?</b> <see cref="RecordContainerResolver.DeriveDocumentContainersAsync"/> — the
    /// container the source's file BELONGS in, from its record links (the strict pointer rule's reference and Make
    /// Secure's target). Not decided → skip.</item>
    /// <item><b>Does its file live in a secure record's own container?</b>
    /// <see cref="RecordContainerResolver.ResolveOwningRecordAsync"/> over the drive the source row points at (the one
    /// the send read the bytes from).</item>
    /// <item>Neither → <see cref="ArchiveCopyPlacement.CommunicationContainer"/> (option A, unchanged). Marked secure →
    /// the derivation's secure container — even when the communication is secure in a DIFFERENT container (the copy is
    /// at least as protected as the original) — with the source's record links that resolve to it, which the copy
    /// carries. The two answers disagree (the file sits in a secure container its records do not name), or no carried
    /// link resolves there (the secure filing comes only through the source's parent document or a communication) →
    /// skip.</item>
    /// </list>
    /// <para><b>Fail closed.</b> Any lookup fault is a skip, never the communication's (possibly shared) container. The
    /// email is already sent; the skip is logged.</para>
    /// </remarks>
    private async Task<ArchiveCopyPlacement> ResolveArchiveCopyPlacementAsync(
        RecordContainerResolver containerResolver, OutboundAttachmentSource source, CancellationToken ct)
    {
        try
        {
            if (!Guid.TryParse(source.DocumentId, out var sourceId))
            {
                return ArchiveCopyPlacement.Skip("its source document id is not a document id");
            }

            var security = await DecideSourceSecurityAsync(containerResolver, sourceId, source.DriveId, ct);
            if (security.UndecidedReason is { } undecided)
            {
                return ArchiveCopyPlacement.Skip(undecided);
            }

            if (security.SecureContainerId is not { } secureContainer)
            {
                return ArchiveCopyPlacement.CommunicationContainer;
            }

            // The source's record links that put it in that secure container — the same links the derivation consults
            // (a project / matter / work assignment, or a record that hangs off one; never a party or a communication).
            var row = await _genericEntityService.RetrieveAsync(
                "sprk_document", sourceId, DocumentLinkFields.LogicalNames.ToArray(), ct);
            if (row is null)
            {
                return ArchiveCopyPlacement.Skip($"source document {sourceId} could not be read");
            }

            var links = new List<(string Column, EntityReference Record)>();
            foreach (var link in DocumentLinkFields.All)
            {
                if (RecordContainerResolver.ChildAncestorLinks.KindOf(link.TargetEntityLogicalName)
                        is not (RecordContainerResolver.ChildAncestorLinks.RecordKind.Root
                            or RecordContainerResolver.ChildAncestorLinks.RecordKind.Intermediate)
                    || string.Equals(link.TargetEntityLogicalName, "sprk_communication", StringComparison.Ordinal)
                    || row.GetAttributeValue<EntityReference>(link.LogicalName) is not { Id: var linkedId }
                    || linkedId == Guid.Empty)
                {
                    continue;
                }

                var decision = await containerResolver.ResolveForRecordAsync(link.TargetEntityLogicalName, linkedId, ct);
                if (decision.Outcome == ContainerDecisionOutcome.ResolvedSecure
                    && RecordContainerResolver.IsSameContainerId(secureContainer, decision.ContainerId))
                {
                    links.Add((link.LogicalName, new EntityReference(link.TargetEntityLogicalName, linkedId)));
                }
            }

            return links.Count > 0
                ? new ArchiveCopyPlacement(secureContainer, links, null)
                : ArchiveCopyPlacement.Skip(
                    $"source document {sourceId} is secure only through its parent document or a communication, which the copy cannot carry");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Whether outbound attachment source {DocumentId} is secure could not be determined (fail closed).",
                source.DocumentId);
            return ArchiveCopyPlacement.Skip(
                $"whether source document {source.DocumentId} is secure could not be determined ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// Is a source document in a SECURE record's container, and which one? Task 097's composition (owner decision 2026-10-06,
    /// "keep the copy as protected as the original"), shared by the email archive (<see cref="ResolveArchiveCopyPlacementAsync"/>)
    /// and the Message pre-flight's secure-source rule (messaging-communication-app-r4 task 005, FR-09 (a)):
    /// <list type="number">
    /// <item><see cref="RecordContainerResolver.DeriveDocumentContainersAsync"/> — the container the source's file BELONGS in,
    /// from its record links. Not decided → undecided.</item>
    /// <item><see cref="RecordContainerResolver.ResolveOwningRecordAsync"/> over the drive the source row points at.</item>
    /// <item>Neither secure → not secure. Derivation secure → its secure container, unless the file sits in a DIFFERENT secure
    /// record's container (undecided). Derivation not secure but the file sits in a secure record's own container →
    /// undecided.</item>
    /// </list>
    /// Faults propagate; each caller fails closed on them.
    /// </summary>
    internal static async Task<SourceSecurity> DecideSourceSecurityAsync(
        RecordContainerResolver containerResolver, Guid sourceId, string sourceDriveId, CancellationToken ct)
    {
        var derivation = await containerResolver.DeriveDocumentContainersAsync(sourceId, ct);
        if (!derivation.Decided)
        {
            return SourceSecurity.Undecided(
                $"whether source document {sourceId} is secure could not be determined ({derivation.Reason})");
        }

        var fileOwner = await containerResolver.ResolveOwningRecordAsync(sourceDriveId, ct);

        if (!derivation.IsSecure)
        {
            return fileOwner is null
                ? SourceSecurity.NotSecure
                : SourceSecurity.Undecided(
                    $"source document {sourceId}'s file lives in the own container of secure {fileOwner.EntityLogicalName} "
                    + $"{fileOwner.RecordId}, but its records do not resolve there");
        }

        var secureContainer = derivation.PrimaryContainer!;
        if (fileOwner is not null && !RecordContainerResolver.IsSameContainerId(secureContainer, sourceDriveId))
        {
            return SourceSecurity.Undecided(
                $"source document {sourceId}'s file lives in a different secure container from the one its records resolve to");
        }

        return new SourceSecurity(secureContainer, null);
    }

    /// <summary>
    /// The answer of <see cref="DecideSourceSecurityAsync"/>: the source's secure container (<see cref="SecureContainerId"/>), not
    /// secure (both null), or why it cannot be decided (<see cref="UndecidedReason"/>; for logs only, it names ids).
    /// </summary>
    internal sealed record SourceSecurity(string? SecureContainerId, string? UndecidedReason)
    {
        public static SourceSecurity NotSecure { get; } = new(null, null);

        public static SourceSecurity Undecided(string reason) => new(null, reason);
    }

    /// <summary>ISS-010 part E (#3184): how long a deferred send waits for its <c>CommunicationPostSend</c> job to be queued before it
    /// runs the post-send tail inline instead (field-mapping-r1 Q4).</summary>
    internal static readonly TimeSpan PostSendEnqueueTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The <c>CommunicationPostSend</c> payload of a sent email (ids and flags only, ADR-004): the archive decision already made,
    /// the request's <c>ArchiveToSpe</c> (whether the attachments are archived as their own documents too, task 020) and its
    /// explicit thread, and the sender's object id, which the job passes as the archive's requester exactly as the inline path
    /// does (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId"/>). Review fix (#archive-pin):
    /// <paramref name="sentAttachments"/> are the documents the send attached, in send order, with the file version of each as sent;
    /// null or empty when it attached none.
    /// </summary>
    internal static CommunicationPostSendPayload PostSendPayloadFor(
        Guid communicationId, bool archive, SendCommunicationRequest request, string? requestedByObjectId, Guid? senderSystemUserId,
        IReadOnlyList<CommunicationPostSendAttachment>? sentAttachments = null) =>
        new(
            communicationId,
            Guid.TryParse(requestedByObjectId, out var oid) && oid != Guid.Empty ? oid : null,
            Archive: archive,
            Enrich: request.SystemMail is null && request.ServerSend is null,
            CreateThreadPrivate: request.CreateThreadPrivate,
            SenderSystemUserId: senderSystemUserId is { } sender && sender != Guid.Empty ? sender : null,
            ArchiveAttachments: request.ArchiveToSpe,
            ThreadId: request.ThreadId,
            SentAttachments: sentAttachments is { Count: > 0 } ? sentAttachments : null);

    /// <summary>
    /// Times one inline stage of the send (bff-performance-r1 task 004, FR-08): runs <paramref name="work"/> exactly as written and
    /// records its duration on <c>bff.step.duration</c> with route <see cref="SendRoute"/>, the stage name and the outcome. The work's
    /// result and exceptions are unchanged; with no telemetry it just runs.
    /// </summary>
    private Task<T> TimeSendStage<T>(string stage, Func<Task<T>> work) =>
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry.TimeStepAsync(_telemetry, SendRoute, stage, work);

    /// <inheritdoc cref="TimeSendStage{T}"/>
    private Task TimeSendStage(string stage, Func<Task> work) =>
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry.TimeStepAsync(_telemetry, SendRoute, stage, work);

    /// <summary>
    /// ISS-010 part E (#3184): queues the <c>CommunicationPostSend</c> job for a sent, persisted email
    /// (<see cref="SendCommunicationRequest.DeferPostSend"/>). True when it was queued. False when the queue faulted or did not answer
    /// within <see cref="PostSendEnqueueTimeout"/>: one Warning with the communication id, and the caller runs today's inline tail, so
    /// nothing is lost and the response does not change. The payload holds ids and flags only.
    /// <para>It runs AFTER the email was sent, so it never throws and takes no caller token (run 3, review F1): a caller whose token
    /// fires during the enqueue (<c>AssignTaskNotifier</c>'s send timeout) would otherwise turn a delivered email into a 500 and send it
    /// again. The submit is bound only by <see cref="PostSendEnqueueTimeout"/>.</para>
    /// </summary>
    /// <param name="senderSystemUserId">The sending systemuser resolved at send time (the row's <c>sprk_sentby</c>); the job bells it
    /// when the row names no sender (ontology-r1 condition b).</param>
    /// <param name="attachmentSources">The documents the send attached and the version of each it read (task 020 review fix).</param>
    /// <param name="threadNameRecordId">#4934: <see cref="CommunicationPostSendPayload.ThreadNameRecordId"/>.</param>
    private Task<bool> TryEnqueuePostSendAsync(
        Guid communicationId, bool archive, SendCommunicationRequest request, string? requestedByObjectId, Guid? senderSystemUserId,
        string correlationId, IReadOnlyList<OutboundAttachmentSource>? attachmentSources, Guid? threadNameRecordId) =>
        TryEnqueuePostSendAsync(
            PostSendPayloadFor(
                communicationId, archive, request, requestedByObjectId, senderSystemUserId,
                attachmentSources?.Select(s => new CommunicationPostSendAttachment(s.DocumentId, s.VersionId, s.ItemId)).ToArray())
                with
            { ThreadNameRecordId = threadNameRecordId },
            correlationId);

    /// <summary>Queues <paramref name="payload"/>, for an email (the overload above) or a Message (#4504), under the same bound.</summary>
    private async Task<bool> TryEnqueuePostSendAsync(CommunicationPostSendPayload payload, string correlationId)
    {
        var communicationId = payload.CommunicationId;
        var job = CommunicationPostSendJobHandler.CreateJob(payload, correlationId);

        using var timeout = new CancellationTokenSource(PostSendEnqueueTimeout);
        try
        {
            await _jobSubmissionService.SubmitJobAsync(job, timeout.Token).WaitAsync(PostSendEnqueueTimeout, CancellationToken.None);
            _logger.LogInformation(
                "Post-send work queued (job {JobId}) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                job.JobId, communicationId, correlationId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Post-send work could not be queued ({ExceptionType}); running it inline | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                ex.GetType().Name, communicationId, correlationId);
            return false;
        }
    }

    /// <summary>
    /// Review fix (task 021, #d021): true when the send attached nothing, or recorded the file version of every attachment it read, so
    /// the queued job can archive exactly the bytes sent. False when one has no version (it could not be read, or the file changed
    /// while it was read): the job could then only fail the archive and raise the bell, while this request holds the exact bytes, so
    /// the post-send work runs inline instead (the caller's fallback path, response fields filled as an inline send's).
    /// </summary>
    private bool AttachmentVersionsPinned(IReadOnlyList<OutboundAttachmentSource>? attachmentSources, Guid communicationId, string correlationId)
    {
        if (attachmentSources is null || attachmentSources.All(s => s.VersionId is not null))
            return true;

        _logger.LogInformation(
            "An attachment's version was not recorded; post-send work runs inline from the bytes sent | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
            communicationId, correlationId);
        return false;
    }

    /// <summary>
    /// ISS-010 part E (#3184): claims the <c>CommunicationPostSend</c> processing lock for an inline fallback (the job could not be queued
    /// in time, but a late submit may still land). Returns the owner when this request may run the tail, or null when the job already
    /// holds it (the job does the work) or has already completed it (its done marker is set; task 021 review fix). Without the cache, or
    /// when the lock's store gives no answer (<see cref="Sprk.Bff.Api.Services.Jobs.ProcessingLockUnavailableException"/>, caught here), it
    /// answers the owner: this request goes on without the lock, and the job's durable guards remain.
    /// </summary>
    private async Task<string?> ClaimInlinePostSendAsync(Guid communicationId, string correlationId)
    {
        var owner = $"inline-{Guid.NewGuid():N}";
        if (_scopeFactory is null)
            return owner;

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<IIdempotencyService>() is not { } idempotency)
                return owner;

            var key = CommunicationPostSendJobHandler.KeyFor(communicationId);
            if (await idempotency.TryAcquireProcessingLockAsync(key, owner, CommunicationPostSendJobHandler.LockDuration, CancellationToken.None))
            {
                // Review fix (task 021, #d021): a job whose submit landed late may already have finished (its done marker is set and
                // its lock released): the tail is not run a second time.
                if (!await idempotency.IsEventProcessedAsync(key, CancellationToken.None))
                    return owner;

                await idempotency.ReleaseProcessingLockAsync(key, owner, CancellationToken.None);
                _logger.LogInformation(
                    "Post-send work already completed in its job; the inline fallback does not run it again | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
                return null;
            }

            _logger.LogInformation(
                "Post-send work is already running in its job; the inline fallback leaves it there | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                communicationId, correlationId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(
                "Post-send lock not checked ({ExceptionType}); running inline | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                ex.GetType().Name, communicationId, correlationId);
            return owner;
        }
    }

    /// <summary>
    /// ISS-010 part E (#3184): after an inline fallback ran the tail, sets the markers the job reads for the steps that completed,
    /// with the job's own semantics (run 3b): <c>:enriched</c> only when enrichment returned, <c>:arrived</c> once the emit ran, and
    /// done only when the .eml was archived (or no archive was asked for), so a job whose submit landed late retries a failed inline
    /// archive instead of finding it hidden. Then releases the lock. Best-effort: a cache fault leaves the job's durable guards.
    /// </summary>
    private async Task CompleteInlinePostSendAsync(Guid communicationId, string owner, string correlationId, bool archived, bool enriched)
    {
        if (_scopeFactory is null)
            return;

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<IIdempotencyService>() is not { } idempotency)
                return;

            var key = CommunicationPostSendJobHandler.KeyFor(communicationId);
            var markers = new List<string> { CommunicationPostSendJobHandler.ArrivedKeyFor(communicationId) };
            if (enriched)
                markers.Add(CommunicationPostSendJobHandler.EnrichedKeyFor(communicationId));
            if (archived)
                markers.Add(key);
            else
                _logger.LogInformation(
                    "Post-send work ran inline but the .eml was not archived; the job, if it lands, retries it | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
            foreach (var marker in markers)
                await idempotency.MarkEventAsProcessedAsync(marker, CommunicationPostSendJobHandler.MarkerRetention, CancellationToken.None);
            await idempotency.ReleaseProcessingLockAsync(key, owner, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(
                "Post-send markers not written ({ExceptionType}) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                ex.GetType().Name, communicationId, correlationId);
        }
    }

    /// <summary>ISS-010 part E (Q3): the reason code of an archive refused while another archive of the same communication runs (409).</summary>
    public const string ArchiveInProgressCode = "archive_in_progress";

    /// <summary>How long one archive of a communication holds its lock.</summary>
    internal static readonly TimeSpan ArchiveLockDuration = TimeSpan.FromMinutes(2);

    /// <summary>ISS-010 part E (Q3): the lock one .eml archive of a communication holds.</summary>
    internal static string ArchiveLockKeyFor(Guid communicationId) => $"comm-archive:{communicationId:N}";

    /// <summary>
    /// ISS-010 part E (Q3): takes the communication's archive lock (<see cref="IIdempotencyService"/>, reached through a scope). A held lock throws a 409 <see cref="ArchiveInProgressCode"/>. Without the cache,
    /// or when the lock's store gives no answer (caught here), there is no lock and the archive goes on: the re-check before the create is
    /// the backstop. Static, so the mailbox capture's .eml archive takes the same lock (#2625).
    /// </summary>
    internal static async Task<ArchiveLock> AcquireArchiveLockAsync(
        IServiceScopeFactory? scopes, ILogger logger, Guid communicationId, string? owner, CancellationToken ct)
    {
        if (scopes is null)
            return ArchiveLock.None;

        var scope = scopes.CreateAsyncScope();
        var key = ArchiveLockKeyFor(communicationId);
        owner ??= Guid.NewGuid().ToString("N");
        bool acquired;
        IIdempotencyService? idempotency = null;
        try
        {
            idempotency = scope.ServiceProvider.GetService<IIdempotencyService>();
            acquired = idempotency is null || await idempotency.TryAcquireProcessingLockAsync(key, owner, ArchiveLockDuration, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogInformation(
                "Archive lock not checked ({ExceptionType}); archiving without it | CommunicationId: {CommunicationId}",
                ex.GetType().Name, communicationId);
            await scope.DisposeAsync();
            return ArchiveLock.None;
        }

        if (idempotency is null)
        {
            await scope.DisposeAsync();
            return ArchiveLock.None;
        }

        if (!acquired)
        {
            await scope.DisposeAsync();
            logger.LogInformation("Archive refused: another archive of communication {CommunicationId} is in progress", communicationId);
            throw new SdapProblemException(
                code: ArchiveInProgressCode,
                title: "Archive in progress",
                detail: "This email is being saved to SharePoint already. Try again shortly.",
                statusCode: 409,
                extensions: new Dictionary<string, object> { ["reasonCode"] = ArchiveInProgressCode });
        }

        return new ArchiveLock(scope, idempotency, key, owner);
    }

    /// <summary>A held archive lock (released on dispose), or <see cref="None"/>.</summary>
    internal sealed class ArchiveLock : IAsyncDisposable
    {
        public static readonly ArchiveLock None = new(null, null, string.Empty, string.Empty);

        private readonly AsyncServiceScope? _scope;
        private readonly IIdempotencyService? _idempotency;
        private readonly string _key;
        private readonly string _owner;

        public ArchiveLock(AsyncServiceScope? scope, IIdempotencyService? idempotency, string key, string owner)
        {
            _scope = scope;
            _idempotency = idempotency;
            _key = key;
            _owner = owner;
        }

        public bool Held => _idempotency is not null;

        public async ValueTask DisposeAsync()
        {
            if (_idempotency is null)
                return;

            try
            {
                // Not with the caller's token: a cancelled token never reaches the cache (task 068, #1086).
                await _idempotency.ReleaseProcessingLockAsync(_key, _owner, CancellationToken.None);
            }
            catch (Exception)
            {
                // The lock expires on its own (ArchiveLockDuration).
            }

            if (_scope is { } scope)
                await scope.DisposeAsync();
        }
    }

    /// <summary>
    /// Enqueues an AppOnlyDocumentAnalysis job for a document record (best-effort).
    /// Failures are logged but do not propagate.
    /// </summary>
    internal async Task EnqueueDocumentAnalysisAsync(Guid documentId, string correlationId, CancellationToken ct)
    {
        try
        {
            var aiJob = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
                SubjectId = documentId.ToString(),
                CorrelationId = correlationId,
                IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(documentId),
                Attempt = 1,
                MaxAttempts = 3,
                CreatedAt = DateTimeOffset.UtcNow,
                Payload = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    DocumentId = documentId,
                    Source = "OutboundEmailArchival",
                    EnqueuedAt = DateTimeOffset.UtcNow
                }))
            };

            await _jobSubmissionService.SubmitJobAsync(aiJob, ct);

            _logger.LogInformation(
                "Enqueued AI analysis job {JobId} for archived document {DocumentId} | CorrelationId: {CorrelationId}",
                aiJob.JobId, documentId, correlationId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to enqueue AI analysis job for document {DocumentId} (non-fatal) | CorrelationId: {CorrelationId}",
                documentId, correlationId);
        }
    }

    /// <summary>The source document an attachment's bytes were read from: its <c>sprk_document</c> id and the drive its
    /// row points at (already verified by task 166's pointer check on the download). bff-performance-r1 task 020 (review fix,
    /// #archive-pin): <paramref name="VersionId"/> is the file version the bytes are, when the download recorded or was pinned to
    /// one; null otherwise. Issue #4044: <paramref name="ItemId"/> is the drive item the row pointed at when those bytes were read
    /// (version labels such as "1.0" are not unique across files, so the version alone does not name the file).</summary>
    private sealed record OutboundAttachmentSource(string DocumentId, string DriveId, string? VersionId = null, string? ItemId = null);

    /// <summary>The attachments a send transmits, index-aligned with the source documents they were read from.</summary>
    private sealed record PreparedAttachments(
        List<ChannelAttachment> Attachments, IReadOnlyList<OutboundAttachmentSource> Sources);

    /// <summary>
    /// Where ONE archived attachment copy goes (task 097, owner decision 2026-10-06: "keep the copy as protected as the
    /// original"): the communication's container (a non-secure source), the SOURCE's secure container with the record
    /// links that put it there (a secure source), or nowhere (<see cref="SkipReason"/>: the source's security could not
    /// be determined — fail closed for that attachment).
    /// </summary>
    private sealed record ArchiveCopyPlacement(
        string? SecureContainerId, IReadOnlyList<(string Column, EntityReference Record)> SecureLinks, string? SkipReason)
    {
        public static ArchiveCopyPlacement CommunicationContainer { get; } = new(null, [], null);

        public static ArchiveCopyPlacement Skip(string reason) => new(null, [], reason);
    }

    /// <summary>
    /// Maximum number of attachments allowed per email (Graph API limit).
    /// </summary>
    internal const int MaxAttachmentCount = 150;

    /// <summary>
    /// Maximum total size of all attachments in bytes (35 MB).
    /// </summary>
    internal const long MaxTotalAttachmentSizeBytes = 36_700_160;

    /// <summary>
    /// Adds the files a server caller holds in memory (<see cref="ServerSendOptions.Attachments"/>) after the document attachments and
    /// applies the path's own limits (<see cref="MaxAttachmentCount"/>, <see cref="MaxTotalAttachmentSizeBytes"/>) to the combined list,
    /// with the same <c>ATTACHMENT_LIMIT_EXCEEDED</c> refusal as the document download.
    /// </summary>
    private static List<ChannelAttachment> MergeServerAttachments(
        List<ChannelAttachment>? documentAttachments, IReadOnlyList<ServerAttachment> serverAttachments, string correlationId)
    {
        var merged = documentAttachments ?? new List<ChannelAttachment>(serverAttachments.Count);
        foreach (var attachment in serverAttachments)
        {
            merged.Add(new ChannelAttachment { Name = attachment.Name, ContentType = attachment.ContentType, Content = attachment.Content });
        }

        if (merged.Count > MaxAttachmentCount)
        {
            throw new SdapProblemException(
                code: "ATTACHMENT_LIMIT_EXCEEDED",
                title: "Too Many Attachments",
                detail: $"Maximum {MaxAttachmentCount} attachments allowed. Received {merged.Count}.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["maxAttachments"] = MaxAttachmentCount,
                    ["requestedAttachments"] = merged.Count
                });
        }

        var total = merged.Sum(a => (long)a.Content.Length);
        if (total > MaxTotalAttachmentSizeBytes)
        {
            throw new SdapProblemException(
                code: "ATTACHMENT_LIMIT_EXCEEDED",
                title: "Attachments Too Large",
                detail: $"Total attachment size exceeds {MaxTotalAttachmentSizeBytes / (1024 * 1024)}MB limit. Total size: {total} bytes.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["maxTotalSizeBytes"] = MaxTotalAttachmentSizeBytes,
                    ["currentTotalSizeBytes"] = total
                });
        }

        return merged;
    }

    /// <summary>
    /// The limits the attachment check step (<see cref="CheckAttachmentSourcesAsync"/>) applies to the source documents a send
    /// names (messaging-communication-app-r4 task 002). The email send uses <see cref="Email"/>: <see cref="MaxAttachmentCount"/>
    /// files, <see cref="MaxTotalAttachmentSizeBytes"/> in total, no per-file cap and no content-type check. The Message send
    /// (task 004) passes its own caps.
    /// </summary>
    /// <param name="MaxCount">Most documents one send may name; more is refused before any lookup.</param>
    /// <param name="MaxTotalBytes">Most bytes the files' reported sizes may add up to.</param>
    /// <param name="MaxBytesPerFile">Most bytes one file may report; <c>null</c> means no per-file cap.</param>
    /// <param name="IsContentTypeAllowed">
    /// Whether a file's content type (inferred from its file name, as the built attachment's is) may be sent; <c>null</c> allows any type.
    /// </param>
    internal sealed record AttachmentSourceCaps(
        int MaxCount, long MaxTotalBytes, long? MaxBytesPerFile = null, Func<string, bool>? IsContentTypeAllowed = null)
    {
        /// <summary>The email send's limits, unchanged: 150 files, 35 MB in total, any size per file, any content type.</summary>
        public static AttachmentSourceCaps Email { get; } = new(MaxAttachmentCount, MaxTotalAttachmentSizeBytes);

        /// <summary>
        /// The Message send's limits (messaging-communication-app-r4 task 004): the email send's count and total (150 files, 35 MB),
        /// plus the gate <see cref="MessageAttachmentMaterializer"/> applies when it stores each file — its per-file cap
        /// (<see cref="MessageAttachmentMaterializer.MaxAttachmentSizeBytes"/>, 25 MB) and the Communication allow-list
        /// (<see cref="MessageAttachmentMaterializer.AllowedContentTypes"/>) — so a file the materializer would refuse after the send
        /// is refused before it instead.
        /// </summary>
        public static AttachmentSourceCaps Message { get; } = new(
            MaxAttachmentCount,
            MaxTotalAttachmentSizeBytes,
            MaxBytesPerFile: MessageAttachmentMaterializer.MaxAttachmentSizeBytes,
            IsContentTypeAllowed: MessageAttachmentMaterializer.AllowedContentTypes.Contains);
    }

    /// <summary>
    /// One source document that passed the check step: its <c>sprk_document</c> id, the SPE file its row points at (whose
    /// container was verified), and the file's name, inferred content type and reported size (0 when SPE reports none).
    /// <paramref name="Index"/> is its position in the send's document list.
    /// </summary>
    internal sealed record CheckedAttachmentSource(
        int Index, string DocumentId, string DriveId, string ItemId, string FileName, string ContentType, long SizeBytes)
    {
        /// <summary>
        /// FR-09 (c) (messaging-communication-app-r4 task 005, owner 2026-12-08): the copy's OWN Access Permission —
        /// <see cref="Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted"/> when the Message pre-flight found the
        /// source Restricted for copy (<see cref="MessageAttachmentSourceRule.IsRestrictedForCopy"/>), else <see langword="null"/>
        /// (the copy follows its parents, as before). Set only by <see cref="MessageAttachmentSourceRule.RefuseProtectedAttachmentSourcesAsync"/>;
        /// the email send never sets it.
        /// </summary>
        public int? OwnAccessPermission { get; init; }
    }

    /// <summary>One complete pin (document, version, drive item) for each attached document, in the same order.</summary>
    private static bool PinsMatchAttachments(IReadOnlyList<CommunicationPostSendAttachment> pins, string[]? documentIds) =>
        documentIds is { Length: > 0 }
        && documentIds.Length == pins.Count
        && documentIds.Select((id, i) => pins[i] is { } pin
                && string.Equals(pin.DocumentId, id, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pin.VersionId)
                && !string.IsNullOrWhiteSpace(pin.DriveItemId))
            .All(complete => complete);

    /// <summary>
    /// Downloads files from SPE, validates attachment count and total size limits,
    /// and builds a list of channel-neutral <see cref="Channels.ChannelAttachment"/> objects for the sender.
    /// Composition of the check step (<see cref="CheckAttachmentSourcesAsync"/>, with <see cref="AttachmentSourceCaps.Email"/>)
    /// and the read step (<see cref="ReadAttachmentSourceAsync"/>): each document is read straight after it passes its checks,
    /// before the next document is checked, which is the order the email send has always had.
    /// </summary>
    /// <exception cref="SdapProblemException">
    /// Thrown when attachment count exceeds 150, total size exceeds 35MB,
    /// or an individual file download fails.
    /// </exception>
    /// <param name="recordVersions">bff-performance-r1 task 020 (review fix, #archive-pin): a send whose post-send work is queued
    /// records the file version of each attachment it reads (<see cref="OutboundAttachmentSource.VersionId"/>), so the job archives
    /// exactly those bytes. The version is read before and after the download; when it moved meanwhile, or cannot be read, none is
    /// recorded (the send is never failed for it; the job then raises the archive bell).</param>
    /// <param name="pinned">Task 020 (review fix) and intake task 043: read, index-aligned, exactly these versions
    /// (<see cref="ReadPinnedVersionAsync"/>). Issue #4044: each pin also names the drive item it was taken from; a document row that
    /// points at another item now, or a pin that recorded none, is refused (409 <see cref="AttachmentVersionUnavailableCode"/>) before
    /// any byte is read. A send with pins is also held to the size limit on the bytes it reads.</param>
    /// <param name="alreadySent">The post-send job re-reading what a send transmitted: the send already applied the size limit to
    /// these bytes, so it is not applied again against today's file size.</param>
    private async Task<PreparedAttachments> DownloadAndBuildAttachmentsAsync(
        string[] attachmentDocumentIds,
        string correlationId,
        CancellationToken ct,
        bool recordVersions = false,
        IReadOnlyList<CommunicationPostSendAttachment>? pinned = null,
        bool alreadySent = false)
    {
        var attachments = new List<ChannelAttachment>(attachmentDocumentIds.Length);
        long pinnedBytes = 0;
        var sources = new List<OutboundAttachmentSource>(attachmentDocumentIds.Length);

        // The post-send job: the send already applied the total-size limit to these bytes, so today's sizes are not held to it
        // again. Every other check (row, pointer, container, SPE file) still runs.
        var caps = alreadySent
            ? AttachmentSourceCaps.Email with { MaxTotalBytes = long.MaxValue }
            : AttachmentSourceCaps.Email;

        var checkedSources = await CheckAttachmentSourcesAsync(
            attachmentDocumentIds,
            caps,
            correlationId,
            ct,
            pinned: pinned,
            onChecked: async (source, speFileStore) =>
            {
                byte[] contentBytes;
                string? versionId;
                if (pinned is not null)
                {
                    // bff-performance-r1 task 020 (review fix, #archive-pin): exactly the pinned version is read.
                    // source.Index < pinned.Count: the check step's item check (#4044) refused any other index.
                    versionId = pinned[source.Index].VersionId;
                    contentBytes = await ReadPinnedVersionAsync(
                        speFileStore, source.DocumentId, source.DriveId, source.ItemId, versionId, correlationId, source.Index, ct);

                    // Intake task 043: a pinned version's size can differ from the file's reported size, so the bytes are counted.
                    pinnedBytes += contentBytes.Length;
                    if (!alreadySent && pinnedBytes > MaxTotalAttachmentSizeBytes)
                    {
                        throw new SdapProblemException(
                            code: "ATTACHMENT_LIMIT_EXCEEDED",
                            title: "Attachments Too Large",
                            detail: $"Total attachment size exceeds {MaxTotalAttachmentSizeBytes / (1024 * 1024)}MB limit. "
                                    + $"Total size so far: {pinnedBytes} bytes.",
                            statusCode: 400,
                            extensions: new Dictionary<string, object>
                            {
                                ["correlationId"] = correlationId,
                                ["maxTotalSizeBytes"] = MaxTotalAttachmentSizeBytes,
                                ["currentTotalSizeBytes"] = pinnedBytes,
                                ["failedAtIndex"] = source.Index
                            });
                    }
                }
                else
                {
                    // Task 020 (review fix): the version a send whose post-send work is queued reads — before the download, checked after it.
                    versionId = recordVersions
                        ? await TryReadCurrentVersionIdAsync(speFileStore, source.DriveId, source.ItemId, correlationId, ct)
                        : null;

                    contentBytes = await ReadAttachmentSourceAsync(source, speFileStore, correlationId, ct);

                    // The file changed while it was read: these bytes are not a version the job could read again, so none is recorded.
                    if (versionId is not null
                        && !string.Equals(
                            await TryReadCurrentVersionIdAsync(speFileStore, source.DriveId, source.ItemId, correlationId, ct),
                            versionId,
                            StringComparison.Ordinal))
                    {
                        _logger.LogWarning(
                            "Attachment {Index}/{Total} changed while it was read; its version is not recorded | CorrelationId: {CorrelationId}",
                            source.Index + 1, attachmentDocumentIds.Length, correlationId);
                        versionId = null;
                    }
                }

                attachments.Add(new ChannelAttachment
                {
                    Name = source.FileName,
                    ContentType = source.ContentType,
                    Content = contentBytes
                });
                // Issue #4044: a send records the drive item it read, so its post-send job can refuse a row that points elsewhere later.
                sources.Add(new OutboundAttachmentSource(
                    source.DocumentId, source.DriveId, versionId, alreadySent ? null : source.ItemId));

                _logger.LogDebug(
                    "Attachment {Index}/{Total} prepared | Name: {Name}, Size: {Size} bytes, CorrelationId: {CorrelationId}",
                    source.Index + 1, attachmentDocumentIds.Length, source.FileName, contentBytes.Length, correlationId);
            });

        _logger.LogInformation(
            "All attachments prepared | Count: {Count}, TotalSize: {TotalSize} bytes, CorrelationId: {CorrelationId}",
            attachments.Count, checkedSources.Sum(s => s.SizeBytes), correlationId);

        return new PreparedAttachments(attachments, sources);
    }

    /// <summary>
    /// The attachment CHECK step (messaging-communication-app-r4 task 002), shared by the email send and the Message send:
    /// for the named <c>sprk_document</c> ids, in order, refuses with an <see cref="SdapProblemException"/> unless the count cap
    /// holds (before any lookup), and then for each document: its row loads and exists, it carries an SPE pointer, the
    /// pointer's container is one its record may use (<see cref="RecordContainerResolver.IsDocumentPointerContainerAllowedAsync"/>),
    /// SPE reports the file, the file is within <see cref="AttachmentSourceCaps.MaxBytesPerFile"/> and has an allowed content type
    /// (both only when set), and the running total of reported sizes stays within <see cref="AttachmentSourceCaps.MaxTotalBytes"/>.
    /// No file bytes are read here: the size and type come from the SPE metadata read, the name from <see cref="AttachmentNameOf"/>.
    /// </summary>
    /// <param name="onChecked">
    /// Optional. Called for each document as soon as it passes, BEFORE the next document is checked, with the
    /// <see cref="SpeFileStore"/> of the check's scope (the email send reads each file here, so its refusal order is unchanged).
    /// </param>
    /// <param name="pinned">
    /// Optional; set by the email send's post-send job (issue #4044) and by a send with pinned attachments (intake task 043).
    /// Index-aligned with the documents: each document's row must
    /// still point at the drive item the pin was taken from (<see cref="CommunicationPostSendAttachment.DriveItemId"/>), checked after the
    /// container check and before any metadata or byte is read; otherwise 409 <see cref="AttachmentVersionUnavailableCode"/>.
    /// </param>
    /// <returns>One <see cref="CheckedAttachmentSource"/> per document, in request order.</returns>
    internal async Task<IReadOnlyList<CheckedAttachmentSource>> CheckAttachmentSourcesAsync(
        string[] attachmentDocumentIds,
        AttachmentSourceCaps caps,
        string correlationId,
        CancellationToken ct,
        IReadOnlyList<CommunicationPostSendAttachment>? pinned = null,
        Func<CheckedAttachmentSource, SpeFileStore, Task>? onChecked = null)
    {
        // Validate count limit
        if (attachmentDocumentIds.Length > caps.MaxCount)
        {
            throw new SdapProblemException(
                code: "ATTACHMENT_LIMIT_EXCEEDED",
                title: "Too Many Attachments",
                detail: $"Maximum {caps.MaxCount} attachments allowed. Received {attachmentDocumentIds.Length}.",
                statusCode: 400,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["maxAttachments"] = caps.MaxCount,
                    ["requestedAttachments"] = attachmentDocumentIds.Length
                });
        }

        // Each input is a sprk_document GUID. Look it up to get the actual SPE
        // driveId + itemId. Containers in Spaarke are per Business Unit (not per
        // matter), so each document carries its own sprk_graphdriveid (BU's
        // container) and sprk_graphitemid (file in that container).
        // The legacy _options.ArchiveContainerId is no longer used here.
        var checkedSources = new List<CheckedAttachmentSource>(attachmentDocumentIds.Length);
        long totalSize = 0;

        // SpeFileStore is Scoped — resolve once for this whole download operation (R9); the scope
        // spans every attachment's metadata + content download and the consumption of those streams.
        using var speScope = (_scopeFactory ?? throw new InvalidOperationException(
            "IServiceScopeFactory is required to resolve SpeFileStore for attachment download.")).CreateScope();
        var speFileStore = speScope.ServiceProvider.GetRequiredService<SpeFileStore>();
        // unified-access-control-r2 task 166 r1 (owner round 21 item 1b): every read below follows a sprk_document
        // row's pointer as the application, so each pointer's container is verified first (fail closed).
        var containerResolver = speScope.ServiceProvider.GetRequiredService<RecordContainerResolver>();

        for (var i = 0; i < attachmentDocumentIds.Length; i++)
        {
            var sprkDocumentId = attachmentDocumentIds[i];

            // Resolve sprk_document → (graphdriveid, graphitemid)
            DocumentEntity? docRecord;
            try
            {
                docRecord = await _documentService.GetDocumentAsync(sprkDocumentId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to load sprk_document {SprkDocumentId} for attachment lookup | CorrelationId: {CorrelationId}",
                    sprkDocumentId, correlationId);

                throw new SdapProblemException(
                    code: "ATTACHMENT_LOOKUP_FAILED",
                    title: "Attachment Lookup Failed",
                    // #3903 (ADR-019): the exception text is logged above and never returned.
                    detail: $"Failed to load Dataverse record for document '{sprkDocumentId}'.",
                    statusCode: 502,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i
                    });
            }

            if (docRecord is null)
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_NOT_FOUND",
                    title: "Document Not Found",
                    detail: $"sprk_document '{sprkDocumentId}' was not found.",
                    statusCode: 404,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i
                    });
            }

            var driveId = docRecord.GraphDriveId;
            var itemId = docRecord.GraphItemId;
            if (string.IsNullOrWhiteSpace(driveId) || string.IsNullOrWhiteSpace(itemId))
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_MISSING_SPE_REF",
                    title: "Document Missing SPE Reference",
                    detail: $"sprk_document '{sprkDocumentId}' is missing graphdriveid or graphitemid — file is not stored in SPE.",
                    statusCode: 422,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i,
                        ["hasGraphDriveId"] = !string.IsNullOrWhiteSpace(driveId),
                        ["hasGraphItemId"] = !string.IsNullOrWhiteSpace(itemId)
                    });
            }

            _logger.LogDebug(
                "Downloading attachment {Index}/{Total} | SprkDocId: {SprkDocumentId}, DriveId: {DriveId}, ItemId: {ItemId}, CorrelationId: {CorrelationId}",
                i + 1, attachmentDocumentIds.Length, sprkDocumentId, driveId, itemId, correlationId);

            if (!await containerResolver.IsDocumentPointerContainerAllowedAsync(sprkDocumentId, driveId, itemId, ct))
            {
                throw new SdapProblemException(
                    code: RecordContainerResolver.DocumentStorageUnverifiedCode,
                    title: "Document storage could not be verified",
                    detail: $"The file of document '{sprkDocumentId}' is not in a storage container its record may use, "
                            + "so it is not attached. An administrator must repair the document's storage location.",
                    statusCode: 409,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i
                    });
            }

            // Issue #4044: the pin names the file the send read. A row that points at another item now (or a pin that recorded none) is
            // refused here, after the container and row checks above and before any metadata or byte is read: a version label such as
            // "1.0" is not unique across files, so the version alone must never choose the file.
            var recordedItemId = pinned is not null && i < pinned.Count ? pinned[i].DriveItemId : null;
            if (pinned is not null && !string.Equals(recordedItemId, itemId, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "The sent attachment is not read: document {SprkDocumentId} points at item {CurrentItemId}, the send read item {SentItemId} " +
                    "(a null id: none was recorded) | CorrelationId: {CorrelationId}",
                    sprkDocumentId, itemId, recordedItemId, correlationId);
                throw PinUnavailable(
                    "The file of an attachment is no longer the file that was sent.", sprkDocumentId, correlationId, i);
            }

            // Get file metadata for name and size
            FileHandleDto? metadata;
            try
            {
                metadata = await speFileStore.GetFileMetadataAsync(driveId, itemId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to get metadata for attachment | ItemId: {ItemId}, CorrelationId: {CorrelationId}",
                    itemId, correlationId);

                throw new SdapProblemException(
                    code: "ATTACHMENT_DOWNLOAD_FAILED",
                    title: "Attachment Download Failed",
                    // #3903 (ADR-019): the exception text is logged above and never returned.
                    detail: $"Failed to retrieve metadata for document '{itemId}'.",
                    statusCode: 502,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = itemId,
                        ["attachmentIndex"] = i
                    });
            }

            if (metadata is null)
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_NOT_FOUND",
                    title: "Attachment Not Found",
                    detail: $"Document '{itemId}' was not found in SPE.",
                    statusCode: 404,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = itemId,
                        ["attachmentIndex"] = i
                    });
            }

            // The type is always the STORED file's: a document's name columns are editable, so they never decide what is allowed.
            var storedName = metadata.Name ?? "attachment";
            var contentType = InferContentType(storedName);
            var fileName = AttachmentNameOf(docRecord, storedName, contentType);
            var fileSize = metadata.Size ?? 0;

            // Task 004 (task 002's K3): with a per-file cap, a file whose size SPE does not report cannot be shown to be within
            // it, so it is refused (fail closed) rather than counted as 0 bytes. The email send sets no per-file cap, so its
            // unreported sizes still count as 0 toward the total, as they always have.
            if (caps.MaxBytesPerFile is { } capForUnknownSize && metadata.Size is null)
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_TOO_LARGE",
                    title: "Attachment too large",
                    detail: $"Attachment '{fileName}' has no reported size, so it cannot be shown to be within the " +
                            $"{capForUnknownSize}-byte ({capForUnknownSize / (1024 * 1024)} MB) per-file limit.",
                    statusCode: 413,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i,
                        ["maxFileSizeBytes"] = capForUnknownSize
                    });
            }

            // Per-file cap (task 002; set by the Message send, never by the email send). Same code and status as the
            // materializer's own policy gate (MessageAttachmentMaterializer.EvaluatePolicy), so a file refused here is
            // refused with the code it would meet there.
            if (caps.MaxBytesPerFile is { } maxBytesPerFile && fileSize > maxBytesPerFile)
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_TOO_LARGE",
                    title: "Attachment too large",
                    detail: $"Attachment '{fileName}' is {fileSize} bytes, exceeding the " +
                            $"{maxBytesPerFile}-byte ({maxBytesPerFile / (1024 * 1024)} MB) per-file limit.",
                    statusCode: 413,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i,
                        ["maxFileSizeBytes"] = maxBytesPerFile,
                        ["fileSizeBytes"] = fileSize
                    });
            }

            // Content-type check (task 002; set by the Message send, never by the email send). Same code and status as the
            // materializer's policy gate.
            if (caps.IsContentTypeAllowed is { } isContentTypeAllowed && !isContentTypeAllowed(contentType))
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_TYPE_NOT_ALLOWED",
                    title: "Attachment type not allowed",
                    detail: $"Attachment '{fileName}' has content type '{contentType}', which is not allowed.",
                    statusCode: 415,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["failedDocumentId"] = sprkDocumentId,
                        ["attachmentIndex"] = i,
                        ["contentType"] = contentType
                    });
            }

            // Track total size and validate before downloading content
            totalSize += fileSize;
            if (totalSize > caps.MaxTotalBytes)
            {
                throw new SdapProblemException(
                    code: "ATTACHMENT_LIMIT_EXCEEDED",
                    title: "Attachments Too Large",
                    detail: $"Total attachment size exceeds {caps.MaxTotalBytes / (1024 * 1024)}MB limit. " +
                            $"Total size so far: {totalSize} bytes (at attachment {i + 1} of {attachmentDocumentIds.Length}).",
                    statusCode: 400,
                    extensions: new Dictionary<string, object>
                    {
                        ["correlationId"] = correlationId,
                        ["maxTotalSizeBytes"] = caps.MaxTotalBytes,
                        ["currentTotalSizeBytes"] = totalSize,
                        ["failedAtIndex"] = i
                    });
            }

            var source = new CheckedAttachmentSource(i, sprkDocumentId, driveId, itemId, fileName, contentType, fileSize);
            checkedSources.Add(source);

            if (onChecked is not null)
            {
                await onChecked(source, speFileStore);
            }
        }

        return checkedSources;
    }

    /// <summary>
    /// The attachment READ step (messaging-communication-app-r4 task 002), shared by the email send and the Message send:
    /// reads the bytes of one source that passed <see cref="CheckAttachmentSourcesAsync"/>, through <see cref="SpeFileStore"/>
    /// (ADR-007). A fault, or a download that returns no stream, is refused with <c>ATTACHMENT_DOWNLOAD_FAILED</c> (502)
    /// naming the SPE item id, as the email send always has.
    /// </summary>
    internal async Task<byte[]> ReadAttachmentSourceAsync(
        CheckedAttachmentSource source,
        SpeFileStore speFileStore,
        string correlationId,
        CancellationToken ct)
    {
        // Download file content
        Stream? contentStream;
        try
        {
            contentStream = await speFileStore.DownloadFileAsync(source.DriveId, source.ItemId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to download attachment content | ItemId: {ItemId}, CorrelationId: {CorrelationId}",
                source.ItemId, correlationId);

            throw new SdapProblemException(
                code: "ATTACHMENT_DOWNLOAD_FAILED",
                title: "Attachment Download Failed",
                // #3903 (ADR-019): the exception text is logged above and never returned.
                detail: $"Failed to download document '{source.ItemId}'.",
                statusCode: 502,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["failedDocumentId"] = source.ItemId,
                    ["attachmentIndex"] = source.Index
                });
        }

        if (contentStream is null)
        {
            throw new SdapProblemException(
                code: "ATTACHMENT_DOWNLOAD_FAILED",
                title: "Attachment Download Failed",
                detail: $"Download returned no content for document '{source.ItemId}'.",
                statusCode: 502,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["failedDocumentId"] = source.ItemId,
                    ["attachmentIndex"] = source.Index
                });
        }

        // Read stream to byte array for base64 encoding
        await using (contentStream)
        {
            using var ms = new MemoryStream();
            await contentStream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
    }

    /// <summary>
    /// The Message send's pre-flight (messaging-communication-app-r4 task 004, FR-05): runs the shared attachment check step
    /// (<see cref="CheckAttachmentSourcesAsync"/>) over every named document with <see cref="AttachmentSourceCaps.Message"/>,
    /// BEFORE anything is sent. Reads no bytes. Any refusal throws the email send's ProblemDetails status and code, and nothing is
    /// sent or written. No named document: an empty list, and the send is exactly what it was before.
    /// </summary>
    private async Task<IReadOnlyList<CheckedAttachmentSource>> PreflightMessageAttachmentsAsync(
        SendCommunicationRequest request,
        DataverseEntity preparedRecord,
        Guid senderSystemUserId,
        string correlationId,
        CancellationToken ct)
    {
        if (request.AttachmentDocumentIds is not { Length: > 0 } documentIds)
            return Array.Empty<CheckedAttachmentSource>();

        // One document named twice is stored once: de-duplicate (case-insensitive, first occurrence and order kept) before the check.
        documentIds = documentIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var sources = await CheckAttachmentSourcesAsync(documentIds, AttachmentSourceCaps.Message, correlationId, ct);

        // SECURE-SOURCE RULE (r4 task 005, FR-09): "a copy is as protected as its source" refuses here, over the checked sources,
        // before anything is sent. Nothing else may run between the check above and the send. FR-09 (c): the sources it returns
        // carry each copy's own Restricted, from the same narrowing read. K7 (uac-r2 2026-12-09): the rule lives in its own
        // top-level type, the one allow-listed consumer of the app-only narrowing seam; this service never touches the seam.
        return await MessageAttachmentSourceRule.RefuseProtectedAttachmentSourcesAsync(
            request, preparedRecord, senderSystemUserId, sources, _scopeFactory, _options.ArchiveContainerId, _contactIdentities,
            _logger, correlationId, ct);
    }

    /// <summary>The FR-09 refusal's code (messaging-communication-app-r4 task 005; wording signed off by unified-access-control-r2).</summary>
    internal const string AttachmentSourceProtectedCode = "ATTACHMENT_SOURCE_PROTECTED";

    /// <summary>The FR-09 refusal's title. One text for both rules: it never says which rule fired.</summary>
    internal const string AttachmentSourceProtectedTitle = "Attachment cannot be shared here";

    /// <summary>The FR-09 refusal's detail. It names no record, container, document or participant.</summary>
    internal const string AttachmentSourceProtectedDetail =
        "The message was not sent: one or more of the attached documents is protected and cannot be shared in this conversation.";

    /// <summary>
    /// The generated line for a message with attachments (FR-08 / NFR-03): <c>Attached: {file names}</c>, names only,
    /// at most <see cref="MaxNamesInFallbackLine"/> names and then <c>and N more</c>, so the line stays short for a large send.
    /// task 005 review pass 2 (F1): a source whose copy is marked own-Restricted (FR-09 (c), <see cref="CheckedAttachmentSource.OwnAccessPermission"/>)
    /// is never named, only counted (<c>N protected file(s)</c>). The empty-body form of this line is STORED as the message body,
    /// which every reader of the message (external sharees of its record included) can read, while the narrowing hides that
    /// document's row, name included, from them.
    /// </summary>
    private static string AttachedFallbackLine(IReadOnlyList<CheckedAttachmentSource> sources)
    {
        var nameable = sources.Where(s => s.OwnAccessPermission is null).ToList();
        var protectedCount = sources.Count - nameable.Count;
        var items = nameable.Take(MaxNamesInFallbackLine).Select(s => s.FileName).ToList();
        if (nameable.Count > MaxNamesInFallbackLine)
        {
            items.Add($"and {nameable.Count - MaxNamesInFallbackLine} more");
        }

        if (protectedCount > 0)
        {
            items.Add(protectedCount == 1 ? "1 protected file" : $"{protectedCount} protected files");
        }

        return "Attached: " + string.Join(", ", items);
    }

    /// <summary>The most file names the fallback line lists (see <see cref="AttachedFallbackLine"/>).</summary>
    private const int MaxNamesInFallbackLine = 10;

    /// <summary>
    /// The Message send's materialize step (messaging-communication-app-r4 task 004, FR-06/FR-07), after the message row exists:
    /// for each pre-flighted source, reads its bytes through <see cref="ReadAttachmentSourceAsync"/> (SpeFileStore, ADR-007) and
    /// hands them to <see cref="MessageAttachmentMaterializer.MaterializeAsync"/>, the only writer of the message's attachment
    /// rows (ADR-002). Both are resolved through a scope of the file's own (#4504: up to <see cref="MaxMessageAttachmentsInFlight"/> at once).
    /// </summary>
    /// <remarks>
    /// Never throws: the message is already sent. A file whose read or materialize fails is logged with the correlation id and
    /// returned as not attached, with a reason (<see cref="AttachmentNotAttached"/>), and the next file continues. Each file that
    /// was stored is returned with what it created (#4114), so a send that fails later can undo it
    /// (<see cref="MessageAttachmentMaterializer.UndoAsync"/>). Two files with
    /// one name get <see cref="SpeUploadPath.UniqueFileName"/>'s " (n)" suffix, because the materializer's upload path is
    /// <c>{communicationId:N}_{name}</c> and a path-keyed upload replaces silently: without it the second file would overwrite the
    /// first one's bytes under both rows.
    /// </remarks>
    private async Task<(IReadOnlyList<MessageAttachmentReference> Stored, IReadOnlyList<AttachmentNotAttached> NotAttached)> MaterializeMessageAttachmentsAsync(
        Guid communicationId,
        IReadOnlyList<CheckedAttachmentSource> sources,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy,
        string correlationId,
        CancellationToken ct,
        Guid? threadId = null)
    {
        AttachmentNotAttached NotAttached(CheckedAttachmentSource source, string reason, Exception? ex)
        {
            _logger.LogWarning(
                ex,
                "Message attachment not attached (the message was sent) | DocumentId: {DocumentId}, FileName: {FileName}, Reason: {Reason}, "
                + "CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                source.DocumentId, source.FileName, reason, communicationId, correlationId);
            return new AttachmentNotAttached { DocumentId = source.DocumentId, FileName = source.FileName, Reason = reason };
        }

        // #4504: never throws, so every file ends in its own slot whatever happened to the others, and the undo sees each stored one.
        async Task<(MessageAttachmentReference? Stored, AttachmentNotAttached? NotAttached)> StoreAsync(
            CheckedAttachmentSource source, string storedName)
        {
            MessageAttachmentReference? stored = null;
            try
            {
                // A scope per file: the materializer and what it resolves are Scoped and are not shared between files in flight.
                await using var scope = (_scopeFactory ?? throw new InvalidOperationException(
                    "IServiceScopeFactory is required to resolve the message attachment materializer.")).CreateAsyncScope();
                var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();
                var materializer = scope.ServiceProvider.GetRequiredService<MessageAttachmentMaterializer>();

                var bytes = await ReadAttachmentSourceAsync(source, speFileStore, correlationId, ct);
                using var content = new MemoryStream(bytes, writable: false);
                var result = await materializer.MaterializeAsync(
                    new MaterializeAttachmentRequest
                    {
                        CommunicationId = communicationId,
                        RequestedBy = requestedBy,
                        FileName = storedName,
                        ContentType = source.ContentType,
                        Content = content,
                        CorrelationId = correlationId,
                        OwnAccessPermission = source.OwnAccessPermission, // FR-09 (c), from the pre-flight
                        ThreadId = threadId, // #3880 F1: the send's named thread (the row names none yet)
                    },
                    ct);

                if (result.Succeeded)
                {
                    stored = result.Reference!;
                    return (stored, null);
                }

                var reason = result.Problem?.Extensions.TryGetValue("errorCode", out var code) == true && code is string errorCode
                    ? errorCode
                    : AttachmentNotAttached.NotStored;
                return (null, NotAttached(source, reason, null));
            }
            catch (Exception ex) when (stored is not null)
            {
                _logger.LogWarning(
                    ex, "Closing the scope of a stored message attachment failed (non-fatal) | CommunicationId: {CommunicationId}, CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
                return (stored, null);
            }
            catch (SdapProblemException ex)
            {
                return (null, NotAttached(source, ex.Code, ex));
            }
            catch (Exception ex)
            {
                return (null, NotAttached(source, AttachmentNotAttached.NotStored, ex));
            }
        }

        // Every name is taken before the first file starts, so the " (n)" suffixes follow the sender's order.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var named = sources
            .Select(source => (Source: source, StoredName: SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(source.FileName), usedNames)))
            .ToList();

        using var slots = new SemaphoreSlim(MaxMessageAttachmentsInFlight);
        var outcomes = await Task.WhenAll(named.Select(async file =>
        {
            await slots.WaitAsync(CancellationToken.None); // a cancelled wait would lose the outcome of the files in flight
            try
            {
                return await StoreAsync(file.Source, file.StoredName);
            }
            finally
            {
                slots.Release();
            }
        }).ToList());

        return (
            outcomes.Where(o => o.Stored is not null).Select(o => o.Stored!).ToList(),
            outcomes.Where(o => o.NotAttached is not null).Select(o => o.NotAttached!).ToList());
    }

    /// <summary>
    /// #4504: how many of a Message's files are read and stored at once. Each holds its bytes in memory (up to the per-file cap), and the
    /// store and Dataverse both throttle, so it stays small.
    /// </summary>
    private const int MaxMessageAttachmentsInFlight = 3;

    /// <summary>
    /// #4114 (owner, 2026-12-12), #4211, #4212, #4654: fails a Message send that left its message where its sender cannot read it: filed under no
    /// record and into no thread, or filed into a Direct thread its sender cannot read it through (a sender-only send, or a reply
    /// into a Direct thread that is not a strict pair, or a Direct pair send the Direct team does not own whose sender cannot read it
    /// after the owner step), or filed under a record its sender cannot read it through (#4654). Undoes what the send stored: each attachment
    /// (<see cref="MessageAttachmentMaterializer.UndoAsync"/>: link row, document, SPE item), its participant rows when the send wrote
    /// them, then the <c>sprk_communication</c> row,
    /// then <paramref name="emptyThreadId"/> when no other message is filed into it (<see cref="DeleteThreadIfEmptyAsync"/>).
    /// Best-effort with <see cref="CancellationToken.None"/>: a delete that fails is logged as an Error naming what is left for manual
    /// cleanup and never replaces the answer. Known limit (two faults, logged): a message row that cannot be deleted keeps whatever its
    /// join granted. For a reply into a thread its other participants may already hold Read, so they can read a message its
    /// sender was told was not saved; nobody else can. Returns the problem for the caller to throw: the 503 <see cref="MessageNotSavedCode"/>, the 409 of <paramref name="threadRefused"/> or the 403 of <paramref name="senderRefused"/>.
    /// </summary>
    /// <param name="why">What left it unreadable, for the log.</param>
    /// <param name="emptyThreadId">The new thread the message joined (#4211), deleted with it when it holds nothing else.</param>
    /// <param name="participantIndexWritten">The send wrote its participant index (#4211, the pair recheck after the owner step):
    /// its <c>sprk_communicationparticipant</c> rows are deleted before the message, whose delete would only unlink them. A row
    /// that cannot be read or deleted is logged as an Error for cleanup; it names no message, and only its creator owns it.</param>
    /// <param name="threadRefused">#4318: the thread refused the message, so the problem returned is the 409
    /// <see cref="ThreadRefusedMessageCode"/> instead of the 503. The undo is the same.</param>
    /// <param name="senderRefused">#4654: Dataverse answered that the sender may not read the filed message, so the problem returned is
    /// the send's 403 (<see cref="SenderCannotReadProblem"/>) instead of the 503. The undo is the same.</param>
    private async Task<SdapProblemException> UndoUnreadableMessageAsync(
        Guid communicationId, IReadOnlyList<MessageAttachmentReference> storedAttachments, string correlationId, string why,
        Guid? emptyThreadId = null, bool participantIndexWritten = false, bool threadRefused = false, bool senderRefused = false)
    {
        var problem = senderRefused ? SenderCannotReadProblem(correlationId)
            : threadRefused ? ThreadRefusedMessageProblem(correlationId)
            : MessageNotSavedProblem(correlationId);
        _logger.LogError(
            UnreadableMessageFailedEvent,
            "{EventCode}: message {CommunicationId} {Why}, so its sender could not read it; the send fails and what it stored is removed "
            + "| CorrelationId: {CorrelationId}",
            UnreadableMessageFailedEventCode, communicationId, why, correlationId);

        if (storedAttachments.Count > 0)
            await UndoMessageAttachmentsAsync(communicationId, storedAttachments, correlationId);

        if (participantIndexWritten)
        {
            try
            {
                var query = new QueryExpression(ParticipantIndexTable)
                {
                    ColumnSet = new ColumnSet(false),
                    TopCount = 500,
                };
                query.Criteria.AddCondition("sprk_communication", ConditionOperator.Equal, communicationId);
                var rows = await _genericEntityService.RetrieveMultipleAsync(query, CancellationToken.None)
                    ?? throw new InvalidOperationException("The participant row read returned no result.");
                foreach (var row in rows.Entities.ToList())
                {
                    try
                    {
                        await _genericEntityService.DeleteAsync(ParticipantIndexTable, row.Id, CancellationToken.None);
                    }
                    catch (Exception rowFailure)
                    {
                        _logger.LogError(
                            rowFailure,
                            "Participant row {ParticipantId} of failed message {CommunicationId} could not be deleted; it is left for "
                            + "manual cleanup | CorrelationId: {CorrelationId}",
                            row.Id, communicationId, correlationId);
                    }
                }
            }
            catch (Exception readFailure)
            {
                _logger.LogError(
                    readFailure,
                    "The participant rows of failed message {CommunicationId} could not be read; any are left for manual cleanup "
                    + "| CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
            }
        }

        try
        {
            await _genericEntityService.DeleteAsync("sprk_communication", communicationId, CancellationToken.None);
        }
        catch (Exception deleteFailure)
        {
            _logger.LogError(
                deleteFailure,
                "Message {CommunicationId} could not be read by anyone and its sprk_communication row could not be deleted; it is "
                + "left for manual cleanup | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
            return problem;
        }

        if (emptyThreadId is { } threadId)
            await DeleteThreadIfEmptyAsync(threadId, communicationId, correlationId);

        return problem;
    }

    /// <summary>The participant index table (task 050): one row per (message, address, role), keyed by <c>sprk_communication</c>.</summary>
    private const string ParticipantIndexTable = "sprk_communicationparticipant";

    /// <summary>
    /// #4211 (owner, 2026-12-15): the check of a Direct pair send after the owner step and before enrichment, so a failed send has
    /// written nothing it cannot take back. Runs for a send routed to its pair's thread, and for a reply into a strict pair whose
    /// sender could not read it before the step: a pair only, never a message with no pair, whose readers no job repairs. The sender
    /// reads it: sent. The sender does not (or it could not be checked) but the Direct message owner team owns it: sent, with a
    /// Warning; the share job may add a share its second grant missed. Otherwise the send fails with the 503 and the undo removes its attachments, its participant rows and the
    /// message. A routed send passes its pair's thread as <paramref name="emptyThreadId"/>: it is deleted only when no other message
    /// is filed into it, so a first send's new pair thread does not stay behind empty and shared with the recipient, while a pair
    /// conversation that has messages is kept (find-or-create makes the thread again on a retry). A reply's thread is kept.
    /// </summary>
    private async Task FailUnlessPairSenderCanReadAsync(
        Guid communicationId, Guid senderSystemUserId, IReadOnlyList<MessageAttachmentReference> storedAttachments, string correlationId,
        Guid? emptyThreadId = null)
    {
        var senderRead = await CheckSenderCanReadAsync(communicationId, senderSystemUserId, correlationId);
        if (senderRead == SenderReadCheck.CanRead)
            return;

        if (await IsOwnedByTheDirectTeamAsync(communicationId, correlationId))
        {
            _logger.LogWarning(
                "Direct pair message {CommunicationId} is owned by the Direct message owner team, but whether its sender can read it "
                + "is {SenderRead}; it is sent, and the share job may add the sender's share | CorrelationId: {CorrelationId}",
                communicationId, senderRead, correlationId);
            return;
        }

        throw await UndoUnreadableMessageAsync(
            communicationId, storedAttachments, correlationId,
            senderRead == SenderReadCheck.Unknown
                ? "is a Direct pair message the Direct team does not own, and whether its sender can read it could not be checked"
                : "is a Direct pair message the Direct team does not own, and its sender cannot read it",
            emptyThreadId: emptyThreadId, participantIndexWritten: true);
    }

    /// <summary>
    /// #4211: whether <paramref name="communicationId"/> is owned by the Direct message owner team, as the lookup resolves it now.
    /// <c>false</c> when the lookup is not composed, does not resolve, or a read faults (logged): not shown to be repairable.
    /// </summary>
    private async Task<bool> IsOwnedByTheDirectTeamAsync(Guid communicationId, string correlationId)
    {
        if (_directMessageOwnerTeam is null)
            return false;

        try
        {
            var message = await _genericEntityService.RetrieveAsync(
                "sprk_communication", communicationId, ["ownerid"], CancellationToken.None);
            if (message?.GetAttributeValue<EntityReference>("ownerid") is not { LogicalName: "team" } owner)
                return false;

            var direct = await _directMessageOwnerTeam.ResolveDirectMessageOwnerTeamAsync(CancellationToken.None);
            return direct.IsResolved && direct.Fault is null && direct.TeamId == owner.Id;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not read whether message {CommunicationId} is owned by the Direct message owner team; treated as not "
                + "| CorrelationId: {CorrelationId}",
                communicationId, correlationId);
            return false;
        }
    }

    /// <summary>
    /// #4654: whether a Message filed under a record must be read back as its sender after the join. The route has checked Read on the
    /// thread's record and on the records the Message names; what is left is the core record they belong to (an invoice's matter) and
    /// any record a reply inherits, under which the Message is filed too. Nothing to ask when the sender reads each such record, or there is none: they can read
    /// the Message. The Message is asked about when a right is missing or was not answered, and when the join filed it under a record it
    /// does not name (<c>RecordOwnershipResolver.IsOwnershipParent</c>), whose own core record is not on the row read here. For a Message that names no thread
    /// the route has checked every record (#4641) but a core record that ranks after the named one: its join is to the named record's
    /// own thread (<see cref="Engine.RegardingFieldMap.ComesBefore"/>). Never throws.
    /// </summary>
    private async Task<FiledReadNeed> FiledReadCheckAsync(
        SendCommunicationRequest request, DataverseEntity preparedRecord, SentMessageThread sent, Guid senderSystemUserId,
        string correlationId)
    {
        if (_recordShares is null || IsUnfiledMessageSend(request, preparedRecord))
            return FiledReadNeed.None;

        var primary = request.Associations is [{ } first, ..] ? first : null;
        if (!request.ThreadId.HasValue && primary is null)
            return FiledReadNeed.None;

        var filedUnder = RecordsFiledUnder(preparedRecord)
            .Where(record => request.ThreadId.HasValue || !IsSameRecord(record, (primary!.EntityType.Trim(), primary.EntityId)))
            .ToList();

        // The Message joins the thread of a record that comes before the one it names: the route has checked every record.
        if (!request.ThreadId.HasValue
            && !filedUnder.All(record => Engine.RegardingFieldMap.ComesBefore(primary!.EntityType, record.EntityType)))
        {
            return FiledReadNeed.None;
        }

        if (request.ThreadId.HasValue && sent.Anchor is { } anchor
            && Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(anchor.EntityType)
            && !filedUnder.Any(record => IsSameRecord(record, anchor)))
        {
            return FiledReadNeed.Ask;
        }

        // The records whose Read the route has checked: the named ones and the thread's own.
        var asked = (request.Associations ?? [])
            .Select(association => (EntityType: association.EntityType.Trim(), RecordId: association.EntityId)).ToList();
        if (sent.Anchor is { } threadRecord)
            asked.Add(threadRecord);

        var need = FiledReadNeed.None;
        foreach (var (entityType, recordId) in filedUnder.Where(record => !asked.Any(known => IsSameRecord(known, record))))
        {
            try
            {
                var rights = await _recordShares.GetPrincipalRightsOrUnknownAsync(
                    senderSystemUserId, RegardingLookupMap[entityType].EntitySetName, recordId, CancellationToken.None);
                if (rights is not { } held)
                    return FiledReadNeed.AskUnanswered;
                if (!held.HasFlag(AccessRights.Read))
                    need = FiledReadNeed.Ask;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "The sender's Read on a record their message is filed under could not be checked; the message itself is checked "
                    + "instead | CorrelationId: {CorrelationId}",
                    correlationId);
                return FiledReadNeed.AskUnanswered;
            }
        }

        return need;

        // A record is its table and its id: two tables can hold the same id.
        static bool IsSameRecord((string EntityType, Guid RecordId) one, (string EntityType, Guid RecordId) other) =>
            one.RecordId == other.RecordId && string.Equals(one.EntityType, other.EntityType, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Every record a communication row is filed under, over the lookups this service files it by (<see cref="RegardingLookupMap"/>): the
    /// IP family and the IP right included, which <see cref="Engine.RegardingFieldMap.All"/> does not list until #4023.
    /// </summary>
    internal static IReadOnlyList<(string EntityType, Guid RecordId)> RecordsFiledUnder(DataverseEntity communication) =>
        RegardingLookupMap
            .Where(entry => communication.GetAttributeValue<EntityReference>(entry.Value.LookupField) is { } regarding && regarding.Id != Guid.Empty)
            .Select(entry => (entry.Key, communication.GetAttributeValue<EntityReference>(entry.Value.LookupField)!.Id))
            .ToList();

    /// <summary>#4211: what <see cref="CheckSenderCanReadAsync"/> learned about the sender of a just-filed Message.</summary>
    private enum SenderReadCheck
    {
        /// <summary>Dataverse answered that the sender holds Read.</summary>
        CanRead,

        /// <summary>Dataverse answered "no access", after the re-asks.</summary>
        CannotRead,

        /// <summary>Dataverse said nothing about the sender (a fault, a throttle, or a 403 that is not an access answer such as a
        /// missing <c>prvActOnBehalfOfAnotherUser</c>). Fails closed, logged apart from <see cref="CannotRead"/>.</summary>
        Unknown,

        /// <summary>The people who read the message were not read at its join, so the sender's own rights prove nothing about it.</summary>
        ReadersUnknown,
    }

    /// <summary>
    /// #4211: the wait before asking again whether the sender can read a message that answered "no access". Dataverse answers a
    /// row created seconds earlier with a 404, read as no access, until it has replicated; the schedule is the probe's
    /// (<see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe.NotFoundRetryDelay"/>, 0.4 s then 1.2 s).
    /// <c>null</c> stops. A test seam.
    /// </summary>
    internal Func<int, TimeSpan?> SenderReadReaskDelay { get; init; } =
        Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe.NotFoundRetryDelay;

    /// <summary>
    /// #4211: whether the sender of a just-filed Message can read it, from Dataverse's effective rights (roles, teams, ownership
    /// and shares; <c>RetrievePrincipalAccess</c> naming the sender). A "no access" answer is asked again on
    /// <see cref="SenderReadReaskDelay"/>, because it is also what a not-yet-replicated new row answers. A fault or a non-access
    /// 403 is <see cref="SenderReadCheck.Unknown"/>. <see cref="SenderReadCheck.CanRead"/> when the share seam is not composed
    /// (production always composes it: <c>CommunicationModule</c>). Never throws.
    /// </summary>
    /// <param name="readersKnown"><see cref="ReadersAreKnown"/>. <c>false</c> answers <see cref="SenderReadCheck.ReadersUnknown"/>,
    /// whatever the sender's own rights are.</param>
    private async Task<SenderReadCheck> CheckSenderCanReadAsync(
        Guid communicationId, Guid senderSystemUserId, string correlationId, bool readersKnown = true)
    {
        if (_recordShares is null)
            return SenderReadCheck.CanRead;

        if (!readersKnown)
        {
            _logger.LogWarning(
                "The people who read message {CommunicationId} were not read at its join | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
            return SenderReadCheck.ReadersUnknown;
        }

        for (var attempt = 1; ; attempt++)
        {
            AccessRights? rights;
            try
            {
                rights = await _recordShares.GetPrincipalRightsOrUnknownAsync(
                    senderSystemUserId, Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.CommunicationEntitySet,
                    communicationId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Whether the sender can read message {CommunicationId} could not be checked (the rights read faulted); the send "
                    + "fails | CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
                return SenderReadCheck.Unknown;
            }

            if (rights is not { } answered)
            {
                _logger.LogWarning(
                    "Whether the sender can read message {CommunicationId} could not be checked (Dataverse gave no access answer, e.g. "
                    + "the application user lacks prvActOnBehalfOfAnotherUser); the send fails | CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
                return SenderReadCheck.Unknown;
            }

            if (answered.HasFlag(AccessRights.Read))
                return SenderReadCheck.CanRead;

            if (SenderReadReaskDelay(attempt) is not { } delay)
                return SenderReadCheck.CannotRead;

            await Task.Delay(delay, CancellationToken.None);
        }
    }

    /// <summary>
    /// #4211: whether <paramref name="communicationId"/> is a strict Direct pair (two distinct systemusers in <c>sprk_sentby</c> and
    /// <c>sprk_directrecipient</c>, <see cref="Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ParticipantsOf"/>): the
    /// only shape the owner step and the share job repair. A fault answers <c>false</c> (fail closed: not shown to be repairable).
    /// </summary>
    private async Task<bool> IsStrictDirectPairAsync(Guid communicationId, string correlationId)
    {
        try
        {
            var message = await _genericEntityService.RetrieveAsync(
                "sprk_communication", communicationId, Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.MessageColumns,
                CancellationToken.None);
            var pair = message is not null
                && Sprk.Bff.Api.Services.Access.DirectMessageParticipantShares.ParticipantsOf(message).Participants is not null;
            if (pair)
            {
                _logger.LogWarning(
                    "Message {CommunicationId} is a Direct pair its sender cannot read yet; it is checked again after the Direct "
                    + "owner step | CorrelationId: {CorrelationId}",
                    communicationId, correlationId);
            }

            return pair;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not read whether message {CommunicationId} is a Direct pair; treated as not repairable | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
            return false;
        }
    }

    /// <summary>
    /// #4211: deletes the Direct thread of a failed sender-only send, or of a failed send routed to its pair's thread, once its
    /// message is deleted, only when no other message is filed into it (so a conversation that has messages is never removed). Never throws: a read or delete that fails
    /// is logged as a Warning naming the thread for cleanup.
    /// </summary>
    private async Task DeleteThreadIfEmptyAsync(Guid threadId, Guid communicationId, string correlationId)
    {
        try
        {
            var query = new QueryExpression("sprk_communication")
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1,
            };
            query.Criteria.AddCondition(ThreadResolver.ThreadLookupOnCommunication, ConditionOperator.Equal, threadId);
            var others = await _genericEntityService.RetrieveMultipleAsync(query, CancellationToken.None);
            if (others is null || others.Entities.Count > 0)
                return; // a read that answers nothing does not prove the thread empty: keep it

            await _genericEntityService.DeleteAsync("sprk_communicationthread", threadId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "The thread {ThreadId} of failed message {CommunicationId} could not be checked or deleted; it may be left empty for "
                + "cleanup | CorrelationId: {CorrelationId}",
                threadId, communicationId, correlationId);
        }
    }

    /// <summary>The 503 <see cref="MessageNotSavedCode"/> problem: fixed text and the correlation id, never exception text (#3903).</summary>
    private static SdapProblemException MessageNotSavedProblem(string correlationId) => new(
        code: MessageNotSavedCode,
        title: "Message Not Sent",
        detail: "The message could not be saved, so it was not sent. Try again.",
        statusCode: 503,
        extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });

    /// <summary>#4654: what <see cref="FiledReadCheckAsync"/> answers.</summary>
    private enum FiledReadNeed
    {
        /// <summary>The sender reads the records the Message is filed under: nothing to ask.</summary>
        None,

        /// <summary>Ask Dataverse about the Message: a right on one of its records is not held, or could not be told from the row.</summary>
        Ask,

        /// <summary>Ask about the Message; a right on one of its records was not answered, so a "no" may not last.</summary>
        AskUnanswered,
    }

    /// <summary>#4654: the 403 the send route answers for a record its caller may not use, with fixed text; it names no record.</summary>
    private static SdapProblemException SenderCannotReadProblem(string correlationId) => new(
        code: Sprk.Bff.Api.Api.Filters.CommunicationRecordAuthorizationFilter.SendDenyReasonCode,
        title: "Message Not Sent",
        detail: "You don't have the access you need to read this message once it is filed, so it was not sent.",
        statusCode: 403,
        extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });

    /// <summary>The 409 <see cref="ThreadRefusedMessageCode"/> problem (#4318): fixed text; it names no record, owner or team.</summary>
    private static SdapProblemException ThreadRefusedMessageProblem(string correlationId) => new(
        code: ThreadRefusedMessageCode,
        title: "Message Not Sent",
        detail: "This conversation can't take the message, so it was not sent. Sending it again won't help. "
            + "Start a new conversation, or ask an administrator.",
        statusCode: 409,
        extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });

    /// <summary>
    /// #4114: undoes each attachment a failed Message send stored, through the materializer resolved from a scope of its own (the
    /// materialize step's scope is gone). Never throws: if the materializer cannot be resolved, each attachment is logged as an Error
    /// naming what is left for manual cleanup.
    /// </summary>
    private async Task UndoMessageAttachmentsAsync(
        Guid communicationId, IReadOnlyList<MessageAttachmentReference> storedAttachments, string correlationId)
    {
        AsyncServiceScope scope;
        MessageAttachmentMaterializer materializer;
        try
        {
            scope = (_scopeFactory ?? throw new InvalidOperationException(
                "IServiceScopeFactory is required to resolve the message attachment materializer.")).CreateAsyncScope();
            materializer = scope.ServiceProvider.GetRequiredService<MessageAttachmentMaterializer>();
        }
        catch (Exception ex)
        {
            foreach (var stored in storedAttachments)
            {
                _logger.LogError(
                    ex,
                    "Message attachment '{FileName}' for communication {CommunicationId} could not be undone; sprk_communicationattachment "
                    + "{AttachmentId}, sprk_document {DocumentId} and SPE item {GraphItemId} in drive {DriveId} are left for manual "
                    + "cleanup | CorrelationId: {CorrelationId}",
                    stored.FileName, communicationId, stored.CommunicationAttachmentId, stored.DocumentId, stored.GraphItemId,
                    stored.GraphDriveId, correlationId);
            }
            return;
        }

        await using (scope)
        {
            foreach (var stored in storedAttachments)
                await materializer.UndoAsync(stored, communicationId, correlationId);
        }
    }

    /// <summary>The 409 <see cref="AttachmentVersionUnavailableCode"/> refusal of a pinned post-send read (task 020 review fix, #archive-pin;
    /// issue #4044): the recorded version cannot be read, or the row no longer points at the file the send read. One shape, so the job
    /// handles both as a permanent refusal (<see cref="CommunicationPostSendJobHandler"/>: the bell at once, no retries).</summary>
    private static SdapProblemException PinUnavailable(string detail, string documentId, string correlationId, int index) => new(
        code: AttachmentVersionUnavailableCode,
        title: "Attachment version unavailable",
        detail: detail,
        statusCode: 409,
        extensions: new Dictionary<string, object>
        {
            ["correlationId"] = correlationId,
            ["failedDocumentId"] = documentId,
            ["attachmentIndex"] = index
        });

    /// <summary>Task 020 (review fix, #archive-pin): the file's current version id (app-only, SpeFileStore), or null when it cannot be
    /// read. Never fails the send: an unrecorded version keeps the send's post-send work inline (task 021 review fix, #d021).</summary>
    private async Task<string?> TryReadCurrentVersionIdAsync(
        SpeFileStore speFileStore, string driveId, string itemId, string correlationId, CancellationToken ct)
    {
        try
        {
            return await speFileStore.GetCurrentVersionIdAsync(driveId, itemId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Attachment version could not be read ({ExceptionType}); it is not recorded | CorrelationId: {CorrelationId}",
                ex.GetType().Name, correlationId);
            return null;
        }
    }

    /// <summary>
    /// Task 020 (review fix, owner decision #archive-pin): the bytes of exactly <paramref name="versionId"/> of one attachment's file,
    /// app-only through SpeFileStore (ADR-007). Graph does not serve the CURRENT version through the versions API, so when the recorded
    /// version is still current the file itself is read, and the version is checked again after the read (a version id only ever moves
    /// forward, so an unchanged id means the bytes are that version); when it moved, the recorded version is now a prior one and is
    /// read through the versions API. A version that was not recorded, or that no longer exists, is a 409
    /// <see cref="AttachmentVersionUnavailableCode"/>: the caller archives nothing rather than different bytes.
    /// </summary>
    private async Task<byte[]> ReadPinnedVersionAsync(
        SpeFileStore speFileStore, string documentId, string driveId, string itemId, string? versionId, string correlationId, int index,
        CancellationToken ct)
    {
        SdapProblemException Unavailable(string why) =>
            PinUnavailable($"The version of document '{documentId}' that was sent {why}.", documentId, correlationId, index);

        if (string.IsNullOrWhiteSpace(versionId))
            throw Unavailable("was not recorded");

        try
        {
            if (string.Equals(await speFileStore.GetCurrentVersionIdAsync(driveId, itemId, ct), versionId, StringComparison.Ordinal)
                && await speFileStore.DownloadFileAsync(driveId, itemId, ct) is { } current)
            {
                var bytes = await ReadAllBytesAsync(current, ct);
                if (string.Equals(await speFileStore.GetCurrentVersionIdAsync(driveId, itemId, ct), versionId, StringComparison.Ordinal))
                    return bytes;
            }

            var prior = await speFileStore.DownloadFileVersionAsync(driveId, itemId, versionId, ct);
            return prior is null ? throw Unavailable("can no longer be read") : await ReadAllBytesAsync(prior, ct);
        }
        catch (Exception ex) when (ex is not SdapProblemException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            _logger.LogError(
                ex,
                "Failed to download the sent version of an attachment | ItemId: {ItemId}, CorrelationId: {CorrelationId}",
                itemId, correlationId);

            throw new SdapProblemException(
                code: "ATTACHMENT_DOWNLOAD_FAILED",
                title: "Attachment Download Failed",
                detail: $"Failed to download the sent version of document '{itemId}'.", // the exception text stays in the log (#4044)
                statusCode: 502,
                extensions: new Dictionary<string, object>
                {
                    ["correlationId"] = correlationId,
                    ["failedDocumentId"] = itemId,
                    ["attachmentIndex"] = index
                });
        }

        static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken ct)
        {
            await using (stream)
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct);
                return ms.ToArray();
            }
        }
    }

    /// <summary>
    /// The name an attached document's copy carries (#4421): the document's own file name, or its document name when the file name is
    /// blank or only repeats the SPE stored name (a stored name can be an id nobody recognises). It always keeps the stored file's
    /// type: an extension that does not match gets the stored one appended. With neither name, the stored name.
    /// </summary>
    internal static string AttachmentNameOf(DocumentEntity document, string storedName, string storedContentType)
    {
        // "Untitled" is what the document read answers for an empty sprk_documentname, not a name.
        var documentName = string.Equals(document.Name, "Untitled", StringComparison.OrdinalIgnoreCase) ? null : document.Name;
        var ownName = new[] { document.FileName, documentName }
            .Select(name => SpeUploadPath.SanitizeFileName(name, fallback: storedName))
            .FirstOrDefault(name => !string.Equals(name, storedName, StringComparison.OrdinalIgnoreCase));
        if (ownName is null)
            return storedName;

        var storedExtension = Path.GetExtension(storedName);
        var keepsType = storedExtension.Length == 0
            || string.Equals(Path.GetExtension(ownName), storedExtension, StringComparison.OrdinalIgnoreCase)
            || (storedContentType != UnknownContentType && InferContentType(ownName) == storedContentType);
        return keepsType ? ownName : ownName + storedExtension;
    }

    /// <summary>What <see cref="InferContentType"/> answers for an extension it does not know.</summary>
    private const string UnknownContentType = "application/octet-stream";

    /// <summary>
    /// Infers a MIME content type from a file name's extension.
    /// Falls back to application/octet-stream for unknown extensions.
    /// </summary>
    private static string InferContentType(string fileName)
    {
        var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".txt" => "text/plain",
            // r4 task 090: the other extensions a browser reports an allowed type for; the attach button accepts by that type.
            ".text" or ".log" => "text/plain",
            ".markdown" => "text/markdown",
            ".jfif" => "image/jpeg",
            ".md" => "text/markdown", // r4 task 004 (task 002's K4): a Markdown document meets the Communication allow-list
            ".csv" => "text/csv",
            ".html" or ".htm" => "text/html",
            ".xml" => "application/xml",
            ".json" => "application/json",
            ".zip" => "application/zip",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            ".eml" => "message/rfc822",
            ".msg" => "application/vnd.ms-outlook",
            _ => UnknownContentType
        };
    }

    private static string TruncateTo(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    /// <summary>
    /// Persists the RFC-2822 Internet-Message-Id that the channel sender captured post-send (FR-06),
    /// so inbound replies can thread-match (W1 rung). Channel-agnostic Dataverse write — the Graph
    /// Sent-Items lookup that produces the id lives in <see cref="Channels.EmailChannelSender"/>.
    /// MUST NOT fail the send — any error is logged and swallowed (NFR-06).
    /// </summary>
    private async Task StampInternetMessageIdAsync(
        Guid communicationId,
        string internetMessageId,
        string correlationId,
        CancellationToken ct)
    {
        try
        {
            await _genericEntityService.UpdateAsync(
                "sprk_communication",
                communicationId,
                new Dictionary<string, object> { ["sprk_internetmessageid"] = internetMessageId },
                ct);

            _logger.LogInformation(
                "Stamped Internet-Message-Id on communication {CommunicationId} | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Internet-Message-Id stamp failed (non-fatal) for communication {CommunicationId} | CorrelationId: {CorrelationId}",
                communicationId, correlationId);
        }
    }

    /// <summary>
    /// Writes the participant index (task 050 / FR-08 / ADR-048) for a persisted OUTBOUND message — one
    /// <c>sprk_communicationparticipant</c> row per (message × person/address × role {From,To,Cc,Bcc}). Reuses
    /// the shared <see cref="CommunicationParticipantIndexer"/> (which itself reuses the email→contact resolver;
    /// no second resolver). The indexer is best-effort / non-fatal (it never throws) + idempotent, so a
    /// junction-write failure never fails an already-sent + persisted message (NFR-02). No-op when the indexer
    /// is not composed (test constructions that predate it).
    /// </summary>
    internal Task WriteParticipantIndexAsync(
        Guid communicationId,
        string? fromAddress,
        ParticipantReference? fromResolved,
        string[]? to,
        string[]? cc,
        string[]? bcc,
        CancellationToken ct,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? ownerLookups = null)
    {
        if (_participantIndexer is null)
            return Task.CompletedTask;

        return _participantIndexer.WriteParticipantsAsync(
            communicationId,
            new CommunicationParticipantSet
            {
                FromAddress = fromAddress,
                FromResolved = fromResolved,
                To = to,
                Cc = cc,
                Bcc = bcc,
            },
            ct,
            ownerLookups);
    }
}
