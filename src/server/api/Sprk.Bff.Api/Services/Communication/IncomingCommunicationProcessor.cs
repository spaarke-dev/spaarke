using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Processes incoming email notifications by fetching full message details from Graph,
/// creating a sprk_communication record with Direction=Incoming, resolving associations
/// via IncomingAssociationResolver, processing attachments, and archiving the .eml file.
///
/// Registered as concrete type in AddCommunicationModule() per ADR-010.
/// Uses GraphClientFactory.ForApp() for fetching messages per ADR-007.
/// </summary>
public sealed class IncomingCommunicationProcessor
{
    private readonly IGraphClientFactory _graphClientFactory;
    private readonly ICommunicationDataverseService _communicationService;
    private readonly IGenericEntityService _genericEntityService;
    private readonly CommunicationAccountService _accountService;
    private readonly IncomingAssociationResolver _associationResolver;
    private readonly GraphMessageNormalizer _messageNormalizer;
    private readonly GraphMessageToEmlConverter _emlConverter;
    // SpeFileStore and IPostUploadIndexingEnqueuer are Scoped; this processor is a Singleton, so
    // both are resolved per-message from _scopeFactory at their use-sites (dotnet-10-upgrade task
    // 020, R4) rather than captured on the ctor, so the graph passes ValidateScopes. Each processed
    // message is an independent unit of work and both are stateless facades — behavior is unchanged.
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly JobSubmissionService _jobSubmissionService;
    private readonly NotificationService _notificationService;
    private readonly ICommunicationEnrichmentService _enrichmentService;
    private readonly IThreadResolver? _threadResolver;
    private readonly CommunicationParticipantIndexer? _participantIndexer;
    private readonly CommunicationArrivedProducer? _arrivedProducer;
    private readonly CommunicationOptions _options;
    private readonly ITextExtractor _textExtractor;
    private readonly AttachmentMatchOptions _attachmentMatchOptions;
    private readonly IConfiguration _configuration;
    private readonly ILogger<IncomingCommunicationProcessor> _logger;

    /// <summary>
    /// unified-access-control-r2 task 146: the inbound email's owner — resolved from the association evaluated BEFORE
    /// the create (the named Secure team for an email filed to a secure record) — and its attachment documents,
    /// attachment rows and archived <c>.eml</c> follow it.
    /// </summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;

    /// <summary>
    /// Ebilling-r1 task 151c-1a (D2 b): verifies the <see cref="ServerSendMarker"/> of a server-only send. Null (a bare test ctor): no
    /// message is treated as one, so every message is processed as before.
    /// </summary>
    private readonly Sprk.Bff.Api.Services.Communication.Tracking.ITrackingTokenSigner? _trackingTokenSigner;

    /// <summary>
    /// Matches a GUID pattern — Graph webhook resource paths use user object IDs (GUIDs)
    /// instead of email addresses, e.g. "users/e2e9000e-ce35-4f33-b0de-9c203fd5087a/messages/..."
    /// </summary>
    private static readonly Regex GuidPattern = new(
        @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
        RegexOptions.Compiled);

    public IncomingCommunicationProcessor(
        IGraphClientFactory graphClientFactory,
        ICommunicationDataverseService communicationService,
        IGenericEntityService genericEntityService,
        CommunicationAccountService accountService,
        IncomingAssociationResolver associationResolver,
        GraphMessageNormalizer messageNormalizer,
        GraphMessageToEmlConverter emlConverter,
        IServiceScopeFactory scopeFactory,
        JobSubmissionService jobSubmissionService,
        NotificationService notificationService,
        ICommunicationEnrichmentService enrichmentService,
        IOptions<CommunicationOptions> options,
        ITextExtractor textExtractor,
        IOptions<AttachmentMatchOptions> attachmentMatchOptions,
        IConfiguration configuration,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<IncomingCommunicationProcessor> logger,
        IThreadResolver? threadResolver = null,
        CommunicationParticipantIndexer? participantIndexer = null,
        CommunicationArrivedProducer? arrivedProducer = null,
        Sprk.Bff.Api.Services.Communication.Tracking.ITrackingTokenSigner? trackingTokenSigner = null)
    {
        _trackingTokenSigner = trackingTokenSigner;
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _graphClientFactory = graphClientFactory;
        _communicationService = communicationService;
        _genericEntityService = genericEntityService;
        _accountService = accountService;
        _associationResolver = associationResolver;
        _messageNormalizer = messageNormalizer;
        _emlConverter = emlConverter;
        _scopeFactory = scopeFactory;
        _jobSubmissionService = jobSubmissionService;
        _notificationService = notificationService;
        _enrichmentService = enrichmentService;
        _threadResolver = threadResolver;
        _participantIndexer = participantIndexer;
        _arrivedProducer = arrivedProducer;
        _options = options.Value;
        _textExtractor = textExtractor;
        _attachmentMatchOptions = attachmentMatchOptions.Value;
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>
    /// Processes an incoming email: fetches from Graph, creates Dataverse record,
    /// handles attachments, and archives .eml.
    /// </summary>
    /// <param name="mailboxEmail">The shared mailbox email or Azure AD GUID that received the message.</param>
    /// <param name="graphMessageId">The Graph message ID to fetch.</param>
    /// <param name="subscriptionId">Graph subscription ID from the notification (used to resolve the correct account).</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task ProcessAsync(string mailboxEmail, string graphMessageId, string? subscriptionId = null, CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Processing incoming communication | Mailbox: {Mailbox}, GraphMessageId: {GraphMessageId}, SubscriptionId: {SubscriptionId}",
            mailboxEmail, graphMessageId, subscriptionId);

        // ── Step 1: Deduplication check ──────────────────────────────────────────
        // Query sprk_communication where sprk_graphmessageid == graphMessageId.
        // If a record already exists, log and skip to prevent duplicates.
        if (await ExistsByGraphMessageIdAsync(graphMessageId, ct))
        {
            _logger.LogInformation(
                "Duplicate detected for GraphMessageId {GraphMessageId}. Skipping.",
                graphMessageId);
            return;
        }

        // ── Step 2: Get account details ──────────────────────────────────────────
        // Check if the receiving mailbox has sprk_autocreaterecords enabled.
        // Graph webhook resource paths contain user object IDs (GUIDs) instead of
        // email addresses. When a GUID is detected, look up the account directly
        // from the receive-enabled accounts list (shared mailboxes can't be resolved
        // via Graph Users API).
        var account = await GetReceiveAccountAsync(mailboxEmail, ct);

        if (account is null && GuidPattern.IsMatch(mailboxEmail))
        {
            _logger.LogInformation(
                "Mailbox identifier is a GUID ({Identifier}), resolving to email address",
                mailboxEmail);

            // Graph webhook notifications use Azure AD object IDs (GUIDs) instead of email addresses.
            // Strategy: 1) query Graph subscription to extract email from resource path,
            //           2) match by stored subscription ID, 3) single-account fallback.
            var allAccounts = await _accountService.QueryReceiveEnabledAccountsAsync(ct);

            // Primary: query the Graph subscription object to get the original resource path
            // which contains the email address (e.g., "users/mailbox@domain.com/mailFolders/Inbox/messages")
            if (account is null && !string.IsNullOrEmpty(subscriptionId))
            {
                try
                {
                    var graphClient = _graphClientFactory.ForApp();
                    var sub = await graphClient.Subscriptions[subscriptionId].GetAsync(cancellationToken: ct);
                    var resourceEmail = ExtractMailboxFromResource(sub?.Resource);

                    if (!string.IsNullOrEmpty(resourceEmail))
                    {
                        mailboxEmail = resourceEmail;
                        account = allAccounts.FirstOrDefault(a =>
                            string.Equals(a.EmailAddress, resourceEmail, StringComparison.OrdinalIgnoreCase));

                        _logger.LogInformation(
                            "Resolved GUID via Graph subscription {SubscriptionId} → email {Email}, account matched: {Matched}",
                            subscriptionId, resourceEmail, account is not null);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to query Graph subscription {SubscriptionId} for GUID resolution",
                        subscriptionId);
                }
            }

            // Fallback: match by stored subscription ID on Dataverse accounts
            if (account is null && !string.IsNullOrEmpty(subscriptionId))
            {
                account = allAccounts.FirstOrDefault(a =>
                    string.Equals(a.SubscriptionId, subscriptionId, StringComparison.OrdinalIgnoreCase));
            }

            // Final fallback: single-account if only one exists
            account ??= allAccounts.Length == 1 ? allAccounts[0] : null;

            if (account is not null)
            {
                mailboxEmail = account.EmailAddress;
                _logger.LogInformation(
                    "Resolved GUID to account {Email} (from {Count} receive-enabled accounts)",
                    account.EmailAddress, allAccounts.Length);
            }
            else if (GuidPattern.IsMatch(mailboxEmail))
            {
                _logger.LogWarning(
                    "Could not resolve GUID {MailboxGuid} to any account or email. " +
                    "SubscriptionId: {SubscriptionId}, Accounts: {Count}.",
                    mailboxEmail, subscriptionId, allAccounts.Length);
            }
        }

        if (account is null)
        {
            _logger.LogWarning(
                "No receive-enabled communication account found for mailbox {Mailbox}. " +
                "Processing will continue but attachment handling may be skipped.",
                mailboxEmail);
        }

        // ── Step 3: Fetch full message from Graph ────────────────────────────────
        // Using GraphClientFactory.ForApp() per ADR-007.
        Message message;
        try
        {
            var graphClient = _graphClientFactory.ForApp();

            message = await graphClient.Users[mailboxEmail]
                .Messages[graphMessageId]
                .GetAsync(config =>
                {
                    config.QueryParameters.Select = new[]
                    {
                        "id", "internetMessageId", "internetMessageHeaders", "conversationId",
                        "from", "toRecipients", "ccRecipients", "bccRecipients",
                        "subject", "body", "uniqueBody",
                        "receivedDateTime", "hasAttachments"
                    };
                    // Expand attachments inline to avoid a second call
                    config.QueryParameters.Expand = new[] { "attachments" };
                }, ct) ?? throw new InvalidOperationException(
                    $"Graph returned null for message {graphMessageId} in mailbox {mailboxEmail}");
        }
        catch (ODataError ex)
        {
            _logger.LogError(
                ex,
                "Failed to fetch message from Graph | Mailbox: {Mailbox}, " +
                "GraphMessageId: {GraphMessageId}, StatusCode: {StatusCode}, ErrorCode: {ErrorCode}",
                mailboxEmail, graphMessageId,
                ex.ResponseStatusCode, ex.Error?.Code);
            throw;
        }

        _logger.LogInformation(
            "Fetched message from Graph | Subject: '{Subject}', From: {From}, " +
            "ReceivedAt: {ReceivedAt}, HasAttachments: {HasAttachments}",
            message.Subject,
            message.From?.EmailAddress?.Address,
            message.ReceivedDateTime,
            message.HasAttachments);

        // ── Step 3.5: Canonical internet-message-id dedup (FR-C1 / task 021) ─────
        // The Step-1 graph-id check only catches SAME-mailbox redelivery. The SAME email delivered to N
        // monitored mailboxes carries N distinct Graph ids but ONE internet-message-id — so check the
        // canonical id here (post-fetch, the earliest point it's known) to short-circuit cross-mailbox
        // duplicates before a doomed create. The race-proof create (Step 4) is the backstop for the narrow
        // window where two deliveries pass this check concurrently.
        if (!string.IsNullOrWhiteSpace(message.InternetMessageId))
        {
            // Fail-open lookup (Dataverse error → null → falls through to the race-proof create, task 021).
            var canonicalDuplicate = await TryGetCanonicalByInternetMessageIdAsync(message.InternetMessageId, ct);
            if (canonicalDuplicate is not null)
            {
                // FR-C2 (task 022): the SAME email delivered to ANOTHER monitored mailbox. Before short-circuiting,
                // MERGE this delivering mailbox onto the canonical row so the delivery fact is not lost — the
                // canonical reflects every mailbox that received it. Idempotent set-union + non-fatal (NFR-04).
                await DeliveryContextMerge.MergeAsync(
                    _genericEntityService, canonicalDuplicate.Id,
                    DeliveryContextMerge.DeliveredMailboxesAttribute, mailboxEmail, _logger, ct);
                _logger.LogInformation(
                    "Duplicate detected for InternetMessageId {InternetMessageId} (cross-mailbox) — merged delivering " +
                    "mailbox {Mailbox} onto canonical {CommunicationId}. Skipping.",
                    message.InternetMessageId, mailboxEmail, canonicalDuplicate.Id);
                return;
            }
        }

        // ── Boundary normalization (FR-09) ───────────────────────────────────────
        // Map the Graph message → channel-neutral envelope ONCE, here at the pipeline boundary.
        // Downstream (Association Engine + enrichment) see only NormalizedMessage, never Graph types.
        var envelope = _messageNormalizer.Normalize(message, CommunicationDirection.Incoming);

        // ── Step 3.6: Attachment text as a MATCH signal (Phase 2, owner spec 2026-07-18) ─────────
        // Extract bounded plain text from the message's attachments and add it to the envelope BEFORE
        // association so an email whose matter/project name appears only in the attachment still matches.
        // Best-effort + non-fatal: on any failure the envelope keeps its subject/body-only match surface.
        // Ebilling-r1 task 151c-1a (D2 b): a verified server-only send is checked FIRST, and its attachment text is not a match signal,
        // so the export files cannot file this copy under a record named inside them (that record's readers would read the email).
        var verifiedServerSend = await IsVerifiedServerSendAsync(message, mailboxEmail, graphMessageId, ct);
        if (!verifiedServerSend)
        {
            envelope = await AddAttachmentTextAsync(envelope, message, mailboxEmail, graphMessageId, ct);
        }

        // ── Steps 3.7 + 3.8: the association and the OWNER, decided BEFORE the create (task 146) ─────────
        var (decision, owner, filingFields, inquiryReply) = await ResolveInboundFilingAsync(envelope, account, graphMessageId, ct);

        // ── Step 4: Create sprk_communication record ─────────────────────────────
        // Direction = Incoming (100000000)
        // CommunicationType = Email (100000000)
        // StatusCode = Delivered (659490003)
        // An email OWNED from its filing is created WITH that filing (task 146 r2, verifier item 9); an unfiled one has
        // its (non-ownership) association fields set in step 4.5 by IncomingAssociationResolver, as before.
        var (communicationId, wasDuplicate) = await CreateCommunicationRecordAsync(
            message, mailboxEmail, graphMessageId, owner, filingFields, ct);

        if (wasDuplicate)
        {
            // Lost the create race to a concurrent delivery of the same email (identical internet-message-id,
            // different mailbox/graph id). The canonical row already exists WITH its associations, attachments,
            // thread, participants, and enrichment — re-running those side effects would duplicate them. Short-
            // circuit exactly like the Step-1 dedup early-return (FR-C1 / NFR-02 / task 021).
            // FR-C2 (task 022): first MERGE this delivering mailbox onto the canonical the race reconciled to,
            // so the delivery fact is preserved even for the loser of the race. Idempotent + non-fatal (NFR-04).
            await DeliveryContextMerge.MergeAsync(
                _genericEntityService, communicationId,
                DeliveryContextMerge.DeliveredMailboxesAttribute, mailboxEmail, _logger, ct);
            _logger.LogInformation(
                "Duplicate detected for InternetMessageId {InternetMessageId} (create race → reconciled to " +
                "canonical CommunicationId {CommunicationId}) — merged delivering mailbox {Mailbox}. Skipping duplicate processing.",
                message.InternetMessageId, communicationId, mailboxEmail);
            return;
        }

        // FR-C2 (task 022): seed the canonical row's delivering-mailbox set with ITS OWN originating mailbox, so
        // the set is COMPLETE (first mailbox + every later duplicate's mailbox), not just the duplicates. Done via
        // the non-fatal post-create merge (NOT the atomic entity build) so capture never fails on the new column
        // being absent before its gated schema deploy — contract-first-safe (NFR-04).
        await DeliveryContextMerge.MergeAsync(
            _genericEntityService, communicationId,
            DeliveryContextMerge.DeliveredMailboxesAttribute, mailboxEmail, _logger, ct);

        // FR-C4 (task 025): cross-path reconciliation, upload-then-capture order. If the user already "Save to
        // Spaarke"-d this email's .eml archive (a sprk_document with the same internet-message-id) BEFORE it was
        // captured here, link that archive document to this new canonical communication — so the reconciliation
        // surface shows ONE email, not the archive document + this communication as two rows. The reverse order
        // (capture-then-upload) is linked from OfficeDocumentPersistence when the document is created. Idempotent
        // (single-valued lookup) + non-fatal (NFR-04, contract-first onto the existing sprk_relatedcommunication lookup).
        // Task 155d: a linked archive of a Resolved C (and its children) is handed to task 158's filing machinery.
        var linkedArchiveIds = new List<Guid>();
        using (var linkScope = _scopeFactory.CreateScope())
        {
            await CrossPathLink.FindAndLinkArchiveDocumentsAsync(
                _genericEntityService, message.InternetMessageId, communicationId, _logger, ct,
                linkScope.ServiceProvider.GetService<EmailDocumentFilingMirror>(), linkedArchiveIds);
        }

        _logger.LogInformation(
            "Created sprk_communication record | CommunicationId: {CommunicationId}, " +
            "Direction: Incoming, GraphMessageId: {GraphMessageId}",
            communicationId, graphMessageId);

        // ── Steps 4.5 and 4.6 (with 4.6b) ──
        await FileAndThreadNewRecordAsync(communicationId, envelope, graphMessageId, decision, filingFields, inquiryReply, ct);

        // Task 155d (decision b): the link above ran before step 4.5, so a capture that keeps its creator had no status then and
        // its archives got no filing entry. Now that C's status is known, the archives that link step linked are handed over
        // again (a Resolved C gets the entries; anything else writes nothing). Idempotent and never fails the processing.
        if (linkedArchiveIds.Count > 0)
        {
            using var handOverScope = _scopeFactory.CreateScope();
            await CrossPathLink.HandOverLinkedArchivesAsync(
                _genericEntityService, handOverScope.ServiceProvider.GetService<EmailDocumentFilingMirror>(), communicationId,
                linkedArchiveIds, _logger, ct);
        }

        // ── Step 4.7: Participant index (task 050 / FR-08 / ADR-048) — best-effort, non-fatal + idempotent ──
        // Write one sprk_communicationparticipant row per (message × person/address × role {From,To,Cc}) so the
        // participant= facet (task 051) surfaces this message's parties (resolved persons + unresolved external
        // addresses, Q-D). Reuses the SAME normalized envelope built at the boundary above and the SAME
        // email→contact resolver ParticipantCorrelationRung uses (no second resolver). The indexer never throws —
        // a junction-write failure MUST NOT drop the already-captured message (the record already exists).
        if (_participantIndexer is not null)
        {
            await _participantIndexer.WriteParticipantsAsync(
                communicationId,
                new CommunicationParticipantSet
                {
                    FromAddress = envelope.From,
                    To = envelope.To,
                    Cc = envelope.Cc,
                },
                ct);
        }

        // ── Step 4.8: communication-arrived (spaarke-notification-spine-r1 task 024 / FR-09) — non-fatal ──
        // Emit the Layer-C refresh signal AFTER association (4.5) + thread (4.6) + participant index (4.7): the
        // fan-out reads the participant junction just written, and the envelope needs the thread/regarding just
        // stamped — so this is the correct emit point, NOT the raw CreateCommunicationRecordAsync. The producer is
        // internally non-fatal (never throws), so capture never fails on a producer error (NFR-05).
        if (_arrivedProducer is not null)
        {
            await _arrivedProducer.EmitCommunicationArrivedAsync(communicationId, ct);
        }

        // ── Step 4.9: a reply to a budget inquiry raises its "Record the outcome" To Do (ontology task 071 / D-111) ──
        // After association (4.5): the reply carries sprk_regardingservicerequest only once the ladder has linked it. The
        // creator is scoped, so it is resolved per message; it never throws (a failure must not fail email capture) and is
        // idempotent per service request.
        try
        {
            using var inquiryScope = _scopeFactory.CreateScope();
            var inquiryTodo = inquiryScope.ServiceProvider
                .GetService<Sprk.Bff.Api.Services.Signals.Actions.InquiryReplyTodoCreator>();
            if (inquiryTodo is not null)
                await inquiryTodo.OnReplyArrivedAsync(communicationId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Inquiry outcome To Do failed (non-fatal) | CommunicationId: {CommunicationId}", communicationId);
        }

        // ── Step 5: Process attachments ──────────────────────────────────────────
        // Process attachments when: account has AutoCreateRecords enabled, OR account
        // could not be resolved (default to processing rather than silently dropping).
        // Ebilling-r1 task 151c-1a (D2 b): a verified server-only send (this server sent these exact files, which are already stored
        // on their own record) files no attachment document and archives no .eml (checked before step 3.6). Anything unverified is processed as before.
        if (verifiedServerSend)
        {
            _logger.LogInformation(
                "Verified server-only send: attachment text match, attachment documents and .eml archive skipped | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                communicationId, graphMessageId);
        }

        var shouldProcessAttachments = !verifiedServerSend && (account is null || account.AutoCreateRecords);
        if (shouldProcessAttachments && message.HasAttachments == true
            && message.Attachments is { Count: > 0 })
        {
            try
            {
                await ProcessIncomingAttachmentsAsync(
                    message.Attachments, mailboxEmail, graphMessageId, communicationId, owner, ct);
            }
            catch (Exception ex)
            {
                // Attachment processing failure is non-fatal
                _logger.LogWarning(
                    ex,
                    "Attachment processing failed (non-fatal) | CommunicationId: {CommunicationId}, " +
                    "GraphMessageId: {GraphMessageId}",
                    communicationId, graphMessageId);
            }
        }

        // ── Step 6: Archive .eml to SPE (best-effort, if opt-in) ─────────────────
        // FR-17: archiving is DEFAULT-ON, forward-only for monitored (receive-enabled) accounts.
        // The gate archives unless the account has EXPLICITLY opted out (ArchiveIncomingOptIn == false);
        // an unset flag (null) is the intended default and archives. An unresolved account (null) also
        // defaults to archiving. Decision lives in CommunicationAccount.ShouldArchiveIncoming() so the
        // default-on contract is pinned by unit test. No historical mail is backfilled (forward-only).
        if (!verifiedServerSend && (account?.ShouldArchiveIncoming() ?? true))
        {
            try
            {
                await ArchiveEmlAsync(message, mailboxEmail, communicationId, owner, ct);
            }
            catch (Exception ex)
            {
                // Archival failure is non-fatal
                _logger.LogWarning(
                    ex,
                    "EML archival failed (non-fatal) | CommunicationId: {CommunicationId}, " +
                    "GraphMessageId: {GraphMessageId}",
                    communicationId, graphMessageId);
            }
        }
        else if (!verifiedServerSend)
        {
            _logger.LogInformation(
                "EML archival skipped: ArchiveIncomingOptIn is disabled for account {Mailbox} | " +
                "CommunicationId: {CommunicationId}",
                mailboxEmail, communicationId);
        }

        // ── Step 7: Optionally mark message as read in Graph ─────────────────────
        try
        {
            await MarkAsReadAsync(mailboxEmail, graphMessageId, ct);
        }
        catch (Exception ex)
        {
            // Non-fatal; log and continue
            _logger.LogWarning(
                ex,
                "Failed to mark message as read (non-fatal) | Mailbox: {Mailbox}, " +
                "GraphMessageId: {GraphMessageId}",
                mailboxEmail, graphMessageId);
        }

        // ── Step 8: Inline notification (non-fatal) ────────────────────────────
        // Notify the matter owner when a new email is received for their matter.
        // Requires a resolved regarding matter with an owning user.
        try
        {
            await SendEmailReceivedNotificationAsync(communicationId, message, ct);
        }
        catch (Exception ex)
        {
            // Notification failure is non-fatal
            _logger.LogWarning(
                ex,
                "Email-received notification failed (non-fatal) | CommunicationId: {CommunicationId}, " +
                "GraphMessageId: {GraphMessageId}",
                communicationId, graphMessageId);
        }

        // ── Step 9: Direction-agnostic enrichment (ADR-045 / FR-08) — best-effort, non-fatal (NFR-06) ──
        // Wires the SAME enrichment entry point invoked by the outbound send path (direction symmetry
        // at the entry-point level). Reuses the SAME normalized envelope built at the boundary above
        // (task 011). archivedDocumentId is passed null: the inbound .eml + attachments are ALREADY
        // RAG-indexed + AI-analyzed inline above (steps 5–6), so EnrichAsync's RAG/analysis steps
        // intentionally no-op for inbound (the enrichment service gates those to outbound). Consolidating
        // the inbound inline sequence into EnrichAsync is out of scope for FR-09 (task 011) and tracked
        // separately. EnrichAsync is itself non-fatal; the guard is defense-in-depth.
        try
        {
            await _enrichmentService.EnrichAsync(
                communicationId,
                CommunicationDirection.Incoming,
                envelope,
                archivedDocumentId: null,
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Enrichment failed (non-fatal) | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                communicationId, graphMessageId);
        }

        _logger.LogInformation(
            "Incoming communication processed successfully | CommunicationId: {CommunicationId}, " +
            "GraphMessageId: {GraphMessageId}, Mailbox: {Mailbox}",
            communicationId, graphMessageId, mailboxEmail);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // Private helpers
    // ═════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Checks if a sprk_communication record already exists with the given Graph message ID.
    /// Uses QueryByAttribute for efficient server-side filtering.
    /// </summary>
    private async Task<bool> ExistsByGraphMessageIdAsync(string graphMessageId, CancellationToken ct)
    {
        // Deduplication strategy (multi-layer):
        //   Layer 1: In-memory ConcurrentDictionary in webhook endpoint (same-process dedup)
        //   Layer 2: ServiceBus IdempotencyKey (cross-process dedup)
        //   Layer 3: Dataverse query on sprk_graphmessageid (this method)
        //   Layer 4: Dataverse duplicate detection rule on sprk_graphmessageid (if configured)

        try
        {
            return await _communicationService.ExistsCommunicationByGraphMessageIdAsync(graphMessageId, ct);
        }
        catch (Exception ex)
        {
            // If the Dataverse query fails, log and return false to allow processing.
            // Other dedup layers (webhook cache, ServiceBus idempotency) still protect against duplicates.
            _logger.LogWarning(
                ex,
                "Dataverse dedup check failed for GraphMessageId {GraphMessageId}; " +
                "falling back to other dedup layers",
                graphMessageId);
            return false;
        }
    }

    /// <summary>
    /// Checks if a sprk_communication already exists with the given canonical internet-message-id
    /// (FR-C1 / task 021). Complements <see cref="ExistsByGraphMessageIdAsync"/>: the graph id is
    /// per-mailbox, the internet-message-id is cross-mailbox — so this catches the SAME email delivered
    /// to multiple monitored mailboxes (a distinct graph id per delivery, one shared internet-message-id).
    /// Non-fatal: on a Dataverse query failure, returns false and lets the race-proof create (the task-020
    /// UNIQUE alternate key) be the backstop — same fail-open contract as the graph-id helper.
    /// </summary>
    private async Task<DataverseEntity?> TryGetCanonicalByInternetMessageIdAsync(string internetMessageId, CancellationToken ct)
    {
        try
        {
            return await _communicationService.GetCommunicationByInternetMessageIdAsync(internetMessageId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Dataverse dedup check failed for InternetMessageId {InternetMessageId}; " +
                "falling back to the race-proof alternate-key create",
                internetMessageId);
            return null;
        }
    }

    /// <summary>
    /// Gets the receive-enabled communication account for a mailbox email.
    /// </summary>
    private async Task<CommunicationAccount?> GetReceiveAccountAsync(
        string mailboxEmail, CancellationToken ct)
    {
        try
        {
            var accounts = await _accountService.QueryReceiveEnabledAccountsAsync(ct);
            return accounts.FirstOrDefault(a =>
                string.Equals(a.EmailAddress, mailboxEmail, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to query receive-enabled accounts for {Mailbox}",
                mailboxEmail);
            return null;
        }
    }

    /// <summary>
    /// Steps 3.7 + 3.8 of <see cref="ProcessAsync"/> (unified-access-control-r2 task 146): EVALUATE the association
    /// BEFORE the create, then decide the email's OWNER from it. The decision names the records the email will be filed
    /// to, and those — with the FR-26 core-ancestor stamps derived from them (r1, verifier item 4) — decide the owner:
    /// an email filed to a secure matter, or to an invoice/event/document under one, is owned by the named Secure team
    /// from its very first write, never visible in between. Filed → the team the ONE resolver names (secure-if-any).
    /// Unfiled → the creator (E1: inbound mail has no acting user and is never dropped).
    /// </summary>
    /// <exception cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException">
    /// HOLD (owner round 3 amendment R3 — "never create a record nobody can see"), thrown BEFORE anything is written:
    /// the owner is REFUSED (a named record unreadable, flagged secure but not isolated, its team missing), or — r1 —
    /// the records the email is filed to cannot be DETERMINED (the evaluation or the stamp derivation failed;
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined"/>). The job retries, and at its
    /// last attempt holds the email in the dead-letter queue and alerts administrators
    /// (<c>IncomingCommunicationJobHandler</c>). Such a failure used to be swallowed into an UNFILED, creator-owned
    /// email in an ordinary business unit — the exposure R3 forbids. Individual rungs stay defensive (a rung that
    /// throws is a non-match, NFR-06); a Dataverse fault while resolving the owner itself propagates as a fault.
    /// </exception>
    /// <returns>
    /// The decision, the owner, and — when the owner is a TEAM decided from the filing — the filing fields the email is
    /// CREATED with (task 146 r2, verifier item 9: an email owned by a secure record's memberless team must never exist
    /// filed under nothing, which a separate, non-fatal filing write allowed). <c>null</c> fields when the email keeps its
    /// creator (E1). A failure to build them HOLDS the email like an undeterminable filing.
    /// </returns>
    internal async Task<(AssociationDecision Decision, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution Owner,
            Dictionary<string, object>? FilingFields, bool InquiryReply)>
        ResolveInboundFilingAsync(
            NormalizedMessage envelope, CommunicationAccount? account, string graphMessageId, CancellationToken ct)
    {
        AssociationDecision decision;
        bool inquiryReply;
        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext ownershipContext;
        try
        {
            decision = await _associationResolver.EvaluateAsync(
                envelope, new AssociationContext { Account = account }, ct);
            // Ontology task 176 (D-216): a reply filed to an INQUIRY is filed under its matter too — before the owner is
            // asked, so a matter that became secure owns it. A read that fails throws here and the email is HELD.
            (decision, inquiryReply) = await FileInquiryReplyUnderItsMatterAsync(decision, graphMessageId, ct);
            ownershipContext = await _associationResolver.OwnershipContextForNewRecordAsync(decision, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Association evaluation failed — the email's records cannot be determined, so it is HELD, not captured "
                + "unfiled (task 146 / R3) | GraphMessageId: {GraphMessageId}",
                graphMessageId);
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException(
                "sprk_communication",
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Refused(
                    Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined,
                    $"the records the email is filed to could not be determined ({ex.GetType().Name})"),
                ex);
        }

        var owner = await _ownership.ResolveOwnerAsync(ownershipContext, ct);
        if (owner.IsRefused)
        {
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException("sprk_communication", owner);
        }

        if (!owner.IsOwned)
        {
            return (decision, owner, null, inquiryReply);
        }

        try
        {
            return (decision, owner, await _associationResolver.BuildNewRecordFieldsAsync(decision, ct), inquiryReply);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "The email's filing could not be built, so it is HELD rather than created owned by its records' team and "
                + "filed under nothing (task 146 r2 / R3) | GraphMessageId: {GraphMessageId}",
                graphMessageId);
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException(
                "sprk_communication",
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Refused(
                    Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined,
                    $"the records the email is filed to could not be written with it ({ex.GetType().Name})"),
                ex);
        }
    }

    /// <summary>
    /// Ontology task 176 (D-216): when <paramref name="decision"/> files the email to a service request that is an INQUIRY
    /// (<c>sprk_direction</c> = Outbound, written by <c>BudgetInquiryExecutor</c>), the inquiry's matter is added to its regarding
    /// writes, so the reply sits under the matter (its thread, its owner, its access) beside the inquiry.
    /// </summary>
    /// <remarks>
    /// Fail closed, presence-aware: the request is read live; a fault (including the column being absent from the environment)
    /// or a null row THROWS, which the caller holds as <see cref="RecordOwnerRefusal.ParentUndetermined"/> — never a row filed
    /// to the request alone. A row read with no matter (an explicit null; the SDK omits null columns), a request that is not an
    /// inquiry, an Ambiguous decision or a decision that already names a matter files as today. Ids only in logs.
    /// </remarks>
    /// <returns>The decision to file, and whether the email is a reply to an inquiry with a matter (step 4.6b keeps such a reply
    /// internal-only).</returns>
    private async Task<(AssociationDecision Decision, bool InquiryReply)> FileInquiryReplyUnderItsMatterAsync(
        AssociationDecision decision, string graphMessageId, CancellationToken ct)
    {
        if (decision.Status == AssociationStatusCodes.Ambiguous
            || !decision.RegardingWrites.TryGetValue(InquiryRequestLookup, out var serviceRequest)
            || serviceRequest.Id == Guid.Empty)
        {
            return (decision, false);
        }

        var row = await _genericEntityService.RetrieveAsync(
                InquiryRequestEntity, serviceRequest.Id, [InquiryDirectionColumn, InquiryMatterLookup], ct)
            ?? throw new InvalidOperationException(
                "The service request the email is filed to returned no row, so whether it is an inquiry with a matter is unknown.");

        if (row.GetAttributeValue<OptionSetValue>(InquiryDirectionColumn)?.Value
            != Sprk.Bff.Api.Services.Signals.Actions.BudgetInquiryExecutor.DirectionOutbound)
        {
            return (decision, false);
        }

        if (!row.Attributes.TryGetValue(InquiryMatterLookup, out var value)
            || value is not EntityReference { Id: var matterId }
            || matterId == Guid.Empty)
        {
            return (decision, false);
        }

        if (decision.RegardingWrites.TryGetValue(InquiryMatterLookup, out var filed))
        {
            if (filed.Id != matterId)
            {
                _logger.LogWarning(
                    "Reply to inquiry {ServiceRequestId} is already filed to matter {FiledMatterId}, not the inquiry's matter "
                    + "{InquiryMatterId}; its filing is kept | GraphMessageId: {GraphMessageId}",
                    serviceRequest.Id, filed.Id, matterId, graphMessageId);
            }

            // Review round 2, item 4: the service request stays the denormalized primary, as on the send.
            return (decision with { PrimaryRegardingField = InquiryRequestLookup }, true);
        }

        var writes = new Dictionary<string, EntityReference>(decision.RegardingWrites, StringComparer.OrdinalIgnoreCase)
        {
            [InquiryMatterLookup] = new EntityReference("sprk_matter", matterId),
        };

        // Review round 2, item 6: the matter the reply is now filed under is listed with what it is filed under, so the review
        // surface (which reads per-candidate "written") shows it. Deterministic: it is the inquiry's own matter, read live.
        var matterCandidate = new CandidateTrace
        {
            Field = InquiryMatterLookup,
            TargetEntity = "sprk_matter",
            TargetId = matterId.ToString("D"),
            ReinforcedConfidence = 1.0,
            DeterministicConfidence = 1.0,
            Written = true,
            Conflict = false,
            Contributors =
            [
                new ContributorTrace
                {
                    Rung = InquiryMatterContributor,
                    Confidence = 1.0,
                    Provenance = $"the matter of inquiry {serviceRequest.Id:D} (D-216)",
                },
            ],
        };

        _logger.LogInformation(
            "Reply to inquiry {ServiceRequestId} is filed under its matter {MatterId} too (D-216) | GraphMessageId: {GraphMessageId}",
            serviceRequest.Id, matterId, graphMessageId);
        return (decision with
        {
            RegardingWrites = writes,
            // Review round 2, item 4: the service request stays the denormalized primary (sprk_regardingrecordid / name /
            // type), as on the send; the matter is the extra typed lookup. Not a reorder of the global priority list.
            PrimaryRegardingField = InquiryRequestLookup,
            Provenance = decision.Provenance with { Candidates = [.. decision.Provenance.Candidates, matterCandidate] },
        }, true);
    }

    /// <summary>The provenance contributor name for the matter a reply to an inquiry is filed under (review round 2, item 6).</summary>
    internal const string InquiryMatterContributor = "InquiryMatter";

    private const string InquiryRequestEntity = "sprk_servicerequest";
    private const string InquiryRequestLookup = "sprk_regardingservicerequest";
    private const string InquiryMatterLookup = "sprk_regardingmatter";
    private const string InquiryDirectionColumn = "sprk_direction";

    /// <summary>
    /// Steps 4.5 and 4.6 (with 4.6b) for a newly created inbound row, exactly as <see cref="ProcessAsync"/> runs them after
    /// the create: the association evaluated in step 3.7, then the thread and the internal-only floor. <c>internal</c> so a
    /// test composes it with the real <see cref="ResolveInboundFilingAsync"/> (ontology task 176, review round 2 item 1): the
    /// inquiry-reply flag that keeps the reply internal-only travels from the filing to step 4.6b only through here.
    /// </summary>
    internal async Task FileAndThreadNewRecordAsync(
        Guid communicationId, NormalizedMessage envelope, string graphMessageId, AssociationDecision decision,
        Dictionary<string, object>? filingFields, bool inquiryReply, CancellationToken ct)
    {
        // ── Step 4.5: Apply the association evaluated in step 3.7 (non-fatal) ──
        // Only for an email that kept its creator (E1): one owned from its filing was created WITH the filing (task 146
        // r2 — written separately, a failed write left a secure team's email filed under nothing, which nobody can see).
        // The row was created filed to nothing, so the decision writes the regarding pair onto an empty row: a pair move, which
        // the email-document mirror routes through RecordOwnershipResolver.ReparentAsync (task 158 part 3f): the owner is
        // re-decided from the new primary record and the step after a re-file runs (ApplyToNewRecordAsync).
        if (filingFields is null)
        {
            try
            {
                await _associationResolver.ApplyToNewRecordAsync(communicationId, decision, ct);
            }
            catch (Exception ex)
            {
                // Non-fatal: the email exists. Task 158 fix round 2 (item 7): logged at Error, because a refused or failed owner
                // move leaves a new email unfiled or owned by its creator rather than by its primary record's unit. Ids only:
                // the communication's.
                _logger.LogError(
                    ex,
                    "Association of new communication {CommunicationId} failed (non-fatal); it is not filed as decided.",
                    communicationId);
            }
        }

        // ── Step 4.6: Thread resolution (task 040 / FR-06) — best-effort, non-fatal (NFR-02) ──
        // Runs AFTER association (4.5) so the resolver can anchor a new thread to the message's resolved
        // regarding (ADR-024 reuse). Reuses the SAME In-Reply-To/References ancestry the ThreadContinuityRung
        // walks (email strategy) to join the parent's thread or create a new one. Same shared seam the chat
        // inbound path (MessagingIngestor) and the outbound send path (CommunicationService) call. A resolver
        // failure MUST NOT fail capture — the record already exists (without sprk_communicationthread).
        await ResolveThreadAndShareabilityAsync(communicationId, envelope, graphMessageId, ct, keepInternalOnly: inquiryReply);
    }

    /// <summary>
    /// Steps 4.6 and 4.6b: resolves the email's thread (best-effort, non-fatal) and then lowers
    /// <c>sprk_isinternalonly</c> (written <c>true</c> at create) where the thread and the parent allow it. <c>internal</c>
    /// so the writer tests drive it from an envelope (task 065 fix round 3). Ontology task 176 (D-216): a reply to an inquiry
    /// (<paramref name="keepInternalOnly"/>) is never lowered.
    /// </summary>
    internal async Task ResolveThreadAndShareabilityAsync(
        Guid communicationId, NormalizedMessage envelope, string graphMessageId, CancellationToken ct,
        bool keepInternalOnly = false)
    {
        Guid? resolvedThreadId = null;
        if (_threadResolver is not null)
        {
            try
            {
                resolvedThreadId = await _threadResolver.ResolveAndAssignThreadAsync(
                    new ThreadResolutionRequest
                    {
                        CommunicationId = communicationId,
                        ChannelType = CommunicationType.Email,
                        Direction = CommunicationDirection.Incoming,
                        Message = envelope,
                        // Ontology task 176 (D-216): a reply to an inquiry that CREATES its thread creates it Private. A join
                        // leaves the thread as it is; the reply stays internal-only below either way.
                        CreatePrivate = keepInternalOnly,
                    },
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Thread resolution failed (non-fatal) | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                    communicationId, graphMessageId);
            }
        }

        // ── Step 4.6b: Internal-only (task 065 fix round 3, owner 2026-10-14) — fail closed, non-fatal ──
        // CreateCommunicationRecordAsync wrote the row internal-only because its thread was unknown. Lower it to shareable
        // only when the thread resolved AND reads explicitly Open AND the parent it replies to (found the way the email
        // thread key strategy finds it) is explicitly shareable. A reply to an internal-only, unflagged or unreadable
        // parent, a Private thread, or an unresolved thread keeps it internal-only. Partners then see the email through the
        // record it is filed to (the external read filters by regarding record and access), not by default.
        // Cancellation is caught here, like MessagingIngestor does (fix round 5): the row exists, so it stays internal-only
        // (true) and processing completes. Letting it escape made the retry dedup on the Graph message id and return early,
        // and nothing would ever lower the row.
        if (resolvedThreadId is not null && keepInternalOnly)
        {
            _logger.LogInformation(
                "Reply to an inquiry stays internal-only (D-216) | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                communicationId, graphMessageId);
        }
        else if (resolvedThreadId is not null)
        {
            try
            {
                var parentNotShareable = await CommunicationInternalOnlyFloor.HasParentNotExplicitlyShareableAsync(
                    _communicationService, _genericEntityService, envelope, _logger, ct);
                await CommunicationInternalOnlyFloor.LowerWhenSafeAsync(
                    _genericEntityService, communicationId, resolvedThreadId, parentNotShareable, _logger, ct);
            }
            catch (OperationCanceledException ex)
            {
                _logger.LogWarning(
                    ex,
                    "Internal-only lowering cancelled (non-fatal; the row stays internal-only) | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                    communicationId, graphMessageId);
            }
        }
    }

    /// <summary>
    /// Creates a sprk_communication record for the incoming email.
    /// Sets all required fields per schema; the regarding fields only when <paramref name="filingFields"/> carries them
    /// (an email owned from its filing — task 146 r2). Otherwise step 4.5 writes them. <c>internal</c> so the create
    /// itself is driven by the writer tests from a Graph <see cref="Message"/> (task 146 r2, verifier item 14).
    /// </summary>
    internal async Task<(Guid Id, bool WasDuplicate)> CreateCommunicationRecordAsync(
        Message message, string mailboxEmail, string graphMessageId,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner, Dictionary<string, object>? filingFields,
        CancellationToken ct)
    {
        // Determine body content: prefer the FULL body (the complete conversation thread) over
        // Graph's uniqueBody, which strips all quoted reply/forward content and reduces a multi-
        // message thread to only the latest message. Owner UAT 2026-08-03: an incoming email
        // carrying a 5-message thread must be stored WITH the thread, not just the top message.
        // uniqueBody is retained only as a fallback for the rare case Graph omits body.
        var bodyContent = message.Body?.Content ?? message.UniqueBody?.Content ?? string.Empty;
        var bodyContentType = message.Body?.ContentType ?? message.UniqueBody?.ContentType;

        // Map CC recipients to semicolon-separated string
        var ccRecipients = message.CcRecipients?
            .Where(r => r.EmailAddress?.Address is not null)
            .Select(r => r.EmailAddress!.Address!)
            .ToArray() ?? Array.Empty<string>();

        // Map To recipients (for display; mailboxEmail is the receiving mailbox)
        var toRecipients = message.ToRecipients?
            .Where(r => r.EmailAddress?.Address is not null)
            .Select(r => r.EmailAddress!.Address!)
            .ToArray() ?? Array.Empty<string>();

        var communication = new DataverseEntity("sprk_communication")
        {
            ["sprk_name"] = $"Email: {TruncateTo(message.Subject ?? "(No Subject)", 200)}",
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email), // 100000000
            ["statuscode"] = new OptionSetValue((int)CommunicationStatus.Delivered), // 659490003
            ["statecode"] = new OptionSetValue(0), // Active
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Incoming), // 100000000
            ["sprk_bodyformat"] = new OptionSetValue(
                bodyContentType == BodyType.Html
                    ? (int)BodyFormat.HTML   // 100000001
                    : (int)BodyFormat.PlainText), // 100000000
            ["sprk_from"] = message.From?.EmailAddress?.Address ?? "unknown",
            ["sprk_to"] = toRecipients.Length > 0
                ? string.Join("; ", toRecipients)
                : mailboxEmail,
            ["sprk_subject"] = message.Subject ?? "(No Subject)",
            ["sprk_body"] = bodyContent,
            ["sprk_graphmessageid"] = graphMessageId,
            ["sprk_internetmessageid"] = message.InternetMessageId,
            ["sprk_sentat"] = message.ReceivedDateTime?.UtcDateTime ?? DateTime.UtcNow,
            ["sprk_receiveddate"] = message.ReceivedDateTime?.UtcDateTime ?? DateTime.UtcNow,

            // Task 065 fix round 3 (owner 2026-10-14): a received email is hidden from partners unless its thread is
            // confirmed Open and its parent is shareable. Both are unknown at create, so the row starts internal-only and
            // ProcessAsync lowers it (Step 4.6b, CommunicationInternalOnlyFloor) once they are known.
            [CommunicationInternalOnlyFloor.InternalOnlyField] = true,

            // Note: Regarding fields (sprk_regardingmatter, sprk_regardingorganization, sprk_regardingperson) come
            // from the filing fields below when the email is owned from its filing (task 146 r2), else step 4.5.
        };

        // Set CC if present
        if (ccRecipients.Length > 0)
        {
            communication["sprk_cc"] = string.Join("; ", ccRecipients);
        }

        // Set attachment flags
        if (message.HasAttachments == true)
        {
            communication["sprk_hasattachments"] = true;
            var attachmentCount = message.Attachments?
                .Count(a => a is FileAttachment) ?? 0;
            if (attachmentCount > 0)
            {
                communication["sprk_attachmentcount"] = attachmentCount;
            }
        }

        // Task 146 r2 (verifier item 9): an email owned from its filing carries that filing ON the create — never a
        // team-owned row filed under nothing.
        foreach (var (field, value) in filingFields ?? new Dictionary<string, object>())
        {
            communication[field] = value;
        }

        // Task 146: the owner the evaluated association resolved — set ON the create, so a secure email is never
        // owned by anyone else, even for an instant. Unchanged (unfiled, E1) leaves the creator.
        if (owner.IsOwned)
        {
            communication["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
        }

        // Route the create through the race-proof seam (FR-C1 / NFR-02 / task 021): the task-020 UNIQUE
        // alternate key on sprk_internetmessageid makes the insert atomic — if a concurrent delivery of the
        // SAME email (different mailbox → different graph id, identical internet-message-id) wins the race,
        // this reconciles to the canonical row (WasDuplicate=true) instead of throwing a duplicate fault. A
        // null/blank internet-message-id (headerless capture) creates unguarded — the key excludes nulls, so
        // multiple such rows are permitted. Replaces the prior _genericEntityService.CreateAsync; both live in
        // DataverseServiceClientImpl over the same ServiceClient, so no create behavior is lost.
        return await _communicationService.CreateCommunicationRaceProofAsync(
            communication, message.InternetMessageId, ct);
    }

    /// <summary>
    /// Processes incoming email attachments: filters signature images, uploads to SPE,
    /// and creates sprk_communicationattachment records.
    /// Asks IEmailAttachmentProcessor.ShouldFilterAttachment which attachments to skip.
    /// </summary>
    /// <summary>
    /// Extracts bounded plain text from the message's attachments and returns the envelope with
    /// <see cref="NormalizedMessage.AttachmentText"/> populated (Phase 2 match signal). Best-effort/non-fatal:
    /// any failure returns the envelope unchanged (subject/body-only match surface). Bounded by
    /// <see cref="AttachmentMatchOptions"/> (attachment count, per-attachment size, total chars) to contain
    /// inbound-path cost. Runs independently of the SPE-upload path (Step 5) and of AutoCreateRecords —
    /// matching should work even when document records are not created.
    /// </summary>
    private async Task<NormalizedMessage> AddAttachmentTextAsync(
        NormalizedMessage envelope, Message message, string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        if (!_attachmentMatchOptions.Enabled)
            return envelope;
        if (message.HasAttachments != true || message.Attachments is not { Count: > 0 })
            return envelope;

        try
        {
            var fileAttachments = await ResolveFileAttachmentsWithContentAsync(
                message.Attachments, mailboxEmail, graphMessageId, ct);
            if (fileAttachments.Count == 0)
                return envelope;

            var sb = new StringBuilder();
            var extractedCount = 0;
            // Task 041 / FR-13: retain each attachment's extracted text + page structure (identity the flat
            // `sb` concatenation discards) so the attachment-grounded action extractor can produce a
            // machine-verified per-attachment/page locator. Built from the SAME extraction pass — no second
            // extraction, no cost delta.
            var perAttachment = new List<AttachmentExtractedText>();

            foreach (var attachment in fileAttachments)
            {
                if (extractedCount >= _attachmentMatchOptions.MaxAttachments) break;
                if (sb.Length >= _attachmentMatchOptions.MaxTotalChars) break;

                var bytes = attachment.ContentBytes;
                if (bytes is null || bytes.Length == 0) continue;
                if (bytes.Length > _attachmentMatchOptions.MaxAttachmentSizeBytes) continue;
                if (attachment.IsInline == true) continue;

                var fileName = attachment.Name ?? string.Empty;
                var ext = Path.GetExtension(fileName);
                if (string.IsNullOrEmpty(ext) || !_textExtractor.IsSupported(ext)) continue;

                try
                {
                    using var stream = new MemoryStream(bytes);
                    var result = await _textExtractor.ExtractAsync(stream, fileName, ct);
                    if (result.Success && !string.IsNullOrWhiteSpace(result.Text))
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(result.Text);
                        extractedCount++;

                        perAttachment.Add(new AttachmentExtractedText(
                            FileName: fileName,
                            DocumentId: null, // the child sprk_document is created later in the pipeline
                            FullText: result.Text!,
                            Pages: result.Pages ?? Array.Empty<ExtractedPage>()));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex,
                        "Attachment text extraction failed for {FileName} (non-fatal)", fileName);
                }
            }

            if (sb.Length == 0)
                return envelope;

            var text = sb.Length > _attachmentMatchOptions.MaxTotalChars
                ? sb.ToString(0, _attachmentMatchOptions.MaxTotalChars)
                : sb.ToString();

            _logger.LogInformation(
                "Extracted attachment text for matching | GraphMessageId: {GraphMessageId}, Attachments: {Count}, Chars: {Chars}",
                graphMessageId, extractedCount, text.Length);

            return envelope with { AttachmentText = text, AttachmentTexts = perAttachment };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Attachment text extraction step failed (non-fatal) | GraphMessageId: {GraphMessageId}; " +
                "proceeding with subject/body match only", graphMessageId);
            return envelope;
        }
    }

    /// <summary>
    /// Ebilling-r1 task 151c-1a (D2 b): true only when the message carries exactly one <see cref="ServerSendMarker.HeaderName"/> header whose
    /// token this server signed for exactly the file attachments the message carries. A message without the header costs nothing extra; a
    /// forged, copied-onto-other-files or unreadable marker, a non-file attachment, or any fault is false (processed as before).
    /// </summary>
    internal async Task<bool> IsVerifiedServerSendAsync(Message message, string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        var markers = ServerSendMarker.MarkerValues(message.InternetMessageHeaders?.Select(h => (h.Name, h.Value)));
        if (markers.Count == 0 || _trackingTokenSigner is null)
        {
            return false;
        }

        try
        {
            if (message.Attachments is { } listed && listed.Any(a => a is not FileAttachment))
            {
                return false;
            }

            // EVERY listed file, not only those that came with bytes (uac-r2 re-check F4): a file left out of the digest would let a message
            // with the copied header, the batch files and one more file verify, and that file would then never be filed.
            var files = (message.Attachments ?? []).OfType<FileAttachment>().ToList();
            if ((files.Count == 0 && message.HasAttachments == true) || files.Any(f => f.ContentBytes is not { Length: > 0 }))
            {
                // Listed as having attachments but some or all came without bytes: fetch the whole collection, as the attachment step does.
                var fetched = await _graphClientFactory.ForApp().Users[mailboxEmail].Messages[graphMessageId]
                    .Attachments.GetAsync(cancellationToken: ct);
                if (fetched?.Value is { } all && all.Any(a => a is not FileAttachment))
                {
                    return false;
                }

                // A paged collection would leave the files beyond page 1 out of the digest: not verified (uac-r2 re-check, limit 1).
                if (fetched?.OdataNextLink is not null)
                {
                    return false;
                }

                files = (fetched?.Value ?? []).OfType<FileAttachment>().ToList();
            }

            // A file still without bytes is passed as such: the digest is then null and the marker is not honoured.
            return await ServerSendMarker.IsVerifiedAsync(
                _trackingTokenSigner, markers, files.Select(f => (f.Name, f.ContentBytes)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Server-send marker check failed; the message is processed as any other | GraphMessageId: {GraphMessageId}", graphMessageId);
            return false;
        }
    }

    /// <summary>
    /// Resolves the message's file attachments WITH content bytes, re-fetching from the dedicated Graph
    /// attachments endpoint when the inline <c>$expand</c> returned metadata without <c>contentBytes</c> (same
    /// size-dependent Graph behavior handled by <see cref="ProcessIncomingAttachmentsAsync"/>).
    /// </summary>
    private async Task<List<FileAttachment>> ResolveFileAttachmentsWithContentAsync(
        IList<Attachment> graphAttachments, string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        var fileAttachments = graphAttachments
            .OfType<FileAttachment>()
            .Where(a => a.ContentBytes is { Length: > 0 })
            .ToList();

        if (fileAttachments.Count == 0 && graphAttachments.Count > 0)
        {
            var graphClient = _graphClientFactory.ForApp();
            var fetched = await graphClient.Users[mailboxEmail].Messages[graphMessageId]
                .Attachments.GetAsync(cancellationToken: ct);
            fileAttachments = (fetched?.Value ?? new List<Attachment>())
                .OfType<FileAttachment>()
                .Where(a => a.ContentBytes is { Length: > 0 })
                .ToList();
        }

        return fileAttachments;
    }

    /// <summary>
    /// Uploads the message's file attachments and creates their <c>sprk_document</c> and <c>sprk_communicationattachment</c>
    /// rows. Internal (not private) so the test assembly runs the real loop (InternalsVisibleTo), as task 145's same-name test does.
    /// </summary>
    internal async Task ProcessIncomingAttachmentsAsync(
        IList<Attachment> graphAttachments, string mailboxEmail, string graphMessageId,
        Guid communicationId, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner, CancellationToken ct)
    {
        var fileAttachments = graphAttachments
            .OfType<FileAttachment>()
            .Where(a => a.ContentBytes is { Length: > 0 })
            .ToList();

        // The inline `$expand=attachments` on the message GET frequently returns attachment
        // METADATA without `contentBytes` (size-dependent Graph behavior). When we have
        // attachments but none carry usable bytes, re-fetch the attachments collection from
        // the dedicated endpoint, which returns contentBytes for file attachments. Without
        // this, incoming attachments silently never materialize into sprk_document records.
        if (fileAttachments.Count == 0 && graphAttachments.Count > 0)
        {
            try
            {
                var graphClient = _graphClientFactory.ForApp();
                var fetched = await graphClient.Users[mailboxEmail].Messages[graphMessageId]
                    .Attachments.GetAsync(cancellationToken: ct);
                fileAttachments = (fetched?.Value ?? new List<Attachment>())
                    .OfType<FileAttachment>()
                    .Where(a => a.ContentBytes is { Length: > 0 })
                    .ToList();
                _logger.LogInformation(
                    "Re-fetched {Count} file attachment(s) with content for communication {CommunicationId} " +
                    "(inline expand returned no contentBytes)",
                    fileAttachments.Count, communicationId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Attachment re-fetch failed for communication {CommunicationId}; " +
                    "attachments may be larger than the inline limit and require per-item $value fetch",
                    communicationId);
            }
        }

        if (fileAttachments.Count == 0)
        {
            _logger.LogDebug(
                "No file attachments to process for communication {CommunicationId}",
                communicationId);
            return;
        }

        _logger.LogInformation(
            "Processing {Count} file attachments for incoming communication {CommunicationId}",
            fileAttachments.Count, communicationId);

        var processedCount = 0;

        // FR-D1 / FR-06: resolve the RAG grounding key ONCE for this communication — every attachment
        // shares the same regarding, so resolving inside the per-attachment enqueue would refetch it N times.
        // Task 177: the shared index-parent rule (the record that governs the communication) is Scoped.
        ParentEntityContext? parentEntity;
        using (var parentScope = _scopeFactory.CreateScope())
        {
            parentEntity = await RegardingParentEntityMapper.ResolveAsync(
                _genericEntityService, parentScope.ServiceProvider.GetService<DocumentIndexParentResolver>(),
                communicationId, _logger, ct);
        }

        // SpeFileStore + IEmailAttachmentProcessor + CommunicationContainerResolver are Scoped — resolve
        // them once per message from one scope (R4 / R10); shared across this message's attachments
        // (stateless per unit of work).
        using var scope = _scopeFactory.CreateScope();
        var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();
        var attachmentProcessor = scope.ServiceProvider.GetRequiredService<IEmailAttachmentProcessor>();

        // unified-access-control-r2 task 075, STRATEGY 2. The archive container is no longer read straight
        // from config: if this communication regards a SECURE record, its attachments belong in that record's
        // own container, and if that container is missing they are not written anywhere at all. Reading
        // _options.ArchiveContainerId directly here is what put secure attachments in the shared archive.
        var driveId = await ResolveContainerForContentAsync(
            scope, communicationId, "attachment processing", ct);

        if (string.IsNullOrWhiteSpace(driveId))
        {
            return;
        }

        // Task 145 (D2): the names already taken under this communication's id, so two attachments of one email that share a name
        // are stored apart (SpeUploadPath.UniqueFileName, the outbound archive's rule). Graph returns a message's attachments in the
        // same order every time, so a retry of this message writes the same names again.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Task 146: how many of the email's attachments carry each own name (case-insensitive, as the stored names are kept
        // apart), so a repeated name's document carries its stored file's " (n)" and a name that occurs once keeps its own.
        var ownNameCounts = fileAttachments
            .Where(a => !string.IsNullOrEmpty(a.Name))
            .GroupBy(a => a.Name!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var attachment in fileAttachments)
        {
            var fileName = attachment.Name ?? $"attachment_{processedCount + 1}";
            var contentType = attachment.ContentType ?? "application/octet-stream";
            var sizeBytes = attachment.ContentBytes?.Length ?? 0;

            // Use EmailAttachmentProcessor's filter logic to skip signature images etc.
            if (attachmentProcessor.ShouldFilterAttachment(fileName, sizeBytes, contentType))
            {
                _logger.LogDebug(
                    "Filtered attachment '{FileName}' ({Size} bytes) for communication {CommunicationId}",
                    fileName, sizeBytes, communicationId);
                continue;
            }

            try
            {
                // Upload attachment to SPE — FLAT, in the container root, with the communication id folded
                // into the FILENAME. The old "/communications/{id}/attachments/{name}" path implicitly
                // minted three folder levels (Graph creates every segment of an upload path in SPE), but
                // the {id} segment was also the ONLY thing stopping two emails' identically-named
                // attachments — image001.png is the canonical case — from silently replacing each other:
                // UploadSmallAsync is Graph's path-keyed simple PUT, which takes no conflictBehavior and
                // unconditionally overwrites. Uniqueness therefore has to survive the flattening, so it
                // moves into the name (as in UploadFinalizationWorker's attachment upload).
                // SANITIZED 2026-08-29: `fileName` is `attachment.Name` off a Graph message — an
                // ATTACKER-INFLUENCED value, since anyone who can send this mailbox an email chooses it. A
                // '/' in an attachment name would make Graph create that folder inside the container, so an
                // inbound email could mint folders in a customer's SPE container by naming an attachment
                // "a/b.pdf". Folding the id in front does not protect it.
                // Task 145 (D2): two different attachments of one email with the same name used to share this path, so the second
                // replaced the first. A repeated name now gets " (n)" (a name that occurs once keeps exactly this path).
                var storedName = SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(fileName), usedNames);
                var spePath = $"{communicationId:N}_{SpeUploadPath.SanitizeFileName(storedName)}"; // re-sanitizing is a no-op; the flat-path guard reads it here
                // Task 146 (owner 2026-11-30): the second document of a repeated name is "exhibit1 (2).pdf" — its stored file's
                // " (n)" on the attachment's own name. sprk_filename and the attachment record keep the own name.
                // Review F1-b: a suffixed name past the 200-character column is not written (truncating would cut the suffix).
                var documentName = SpeUploadPath.AttachmentDocumentName(
                    fileName, storedName, ownNameCounts.TryGetValue(fileName, out var occurrences) && occurrences > 1, maxLength: 200);
                using var stream = new MemoryStream(attachment.ContentBytes!);
                var fileHandle = await speFileStore.UploadSmallAsync(driveId, spePath, stream, ct);

                // Create sprk_document record for the attachment (mirrors outbound pattern)
                Guid? attachmentDocumentId = null;
                if (fileHandle?.Id is not null)
                {
                    var attachmentDoc = new DataverseEntity("sprk_document")
                    {
                        ["sprk_documentname"] = TruncateTo(documentName, 200),
                        ["sprk_filename"] = fileName, // AI analyzer reads this for file type detection
                        ["sprk_documenttype"] = new OptionSetValue(100000006), // Email
                        ["sprk_sourcetype"] = new OptionSetValue(659490004), // Email Attachment
                        ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
                        ["sprk_graphitemid"] = fileHandle.Id,
                        [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = fileHandle.Id, // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
                        ["sprk_graphdriveid"] = driveId,
                    };
                    ApplyOwner(attachmentDoc, owner); // task 146 — owned like its communication (kept when it is not filed below)

                    // Task 158 round 4b: created through the round-4a helper, filed like C when C is a Resolved email.
                    attachmentDocumentId = await CreateEmailDocumentAsync(scope, attachmentDoc, communicationId, ct);

                    _logger.LogInformation(
                        "Created sprk_document for inbound attachment | DocumentId: {DocumentId}, FileName: {FileName}, CommunicationId: {CommunicationId}",
                        attachmentDocumentId, fileName, communicationId);

                    // Enqueue AI analysis for the attachment (best-effort)
                    await EnqueueDocumentAnalysisAsync(attachmentDocumentId.Value, communicationId, ct);

                    // Enqueue RAG indexing for semantic search (best-effort); grounding resolved once above.
                    await EnqueueRagIndexingAsync(driveId, fileHandle.Id, attachmentDocumentId.Value, fileName, communicationId, parentEntity, ct);
                }

                // Create sprk_communicationattachment record
                var attachmentRecord = new DataverseEntity("sprk_communicationattachment")
                {
                    ["sprk_name"] = TruncateTo(fileName, 200),
                    ["sprk_communication"] = new EntityReference("sprk_communication", communicationId),
                    ["sprk_attachmenttype"] = new OptionSetValue(100000000), // File
                };

                // Link to SPE if upload succeeded
                if (fileHandle?.Id is not null)
                {
                    attachmentRecord["sprk_graphitemid"] = fileHandle.Id;
                    attachmentRecord["sprk_graphdriveid"] = driveId;
                }

                // Link to document record if created
                if (attachmentDocumentId.HasValue)
                {
                    attachmentRecord["sprk_document"] = new EntityReference("sprk_document", attachmentDocumentId.Value);
                }

                ApplyOwner(attachmentRecord, owner); // task 146 — owned like its communication
                await _genericEntityService.CreateAsync(attachmentRecord, ct);
                processedCount++;

                _logger.LogDebug(
                    "Processed attachment '{FileName}' for communication {CommunicationId}",
                    fileName, communicationId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to process attachment '{FileName}' for communication {CommunicationId} (non-fatal)",
                    fileName, communicationId);
                // Continue with remaining attachments
            }
        }

        _logger.LogInformation(
            "Attachment processing complete for communication {CommunicationId}: " +
            "{Processed}/{Total} attachments processed",
            communicationId, processedCount, fileAttachments.Count);
    }

    /// <summary>
    /// unified-access-control-r2 task 075, STRATEGY 2 — decide where this communication's content belongs,
    /// instead of reading <c>Communication:ArchiveContainerId</c> directly.
    ///
    /// <para>Returns the container to write into, or <c>null</c> meaning <b>write nothing anywhere</b>. The
    /// caller MUST treat null as "skip", never as "use the archive container".</para>
    ///
    /// <para><b>The transient / permanent split, and why it matters here.</b> Two very different failures can
    /// stop this returning a container:</para>
    /// <list type="bullet">
    /// <item><description><b>Permanent</b> — a regarding is secure and has no container of its own, or the
    /// communication regards two secure records with different containers. Retrying cannot fix either; a
    /// container does not appear because we asked again. So these are logged at Error and become a SKIP. The
    /// bytes are not written, which is the fail-closed outcome, and the <c>sprk_communication</c> row itself
    /// is already captured in Dataverse where row-level security applies. Throwing instead would produce a
    /// retry loop that can never succeed AND would lose the message capture. The full set — including the
    /// task 155 ancestor codes the communication's own resolution can raise — is
    /// <see cref="IsPermanentContainerRefusal"/>.</description></item>
    /// <item><description><b>Transient</b> — Dataverse or the metadata service is unreachable, so
    /// securability is UNKNOWN. These PROPAGATE, because a retry genuinely may succeed and because treating
    /// "I could not find out" as "not secure" is the same isolation failure as a wrong answer. This is a
    /// deliberate trade of availability for isolation on this path (the securable-entity list is cached for
    /// 6h, so the exposure window is narrow).</description></item>
    /// </list>
    /// </summary>
    private async Task<string?> ResolveContainerForContentAsync(
        IServiceScope scope,
        Guid communicationId,
        string operation,
        CancellationToken ct)
    {
        var containerResolver = scope.ServiceProvider
            .GetRequiredService<Engine.CommunicationContainerResolver>();

        try
        {
            var containerId = await containerResolver
                .ResolveContainerAsync(communicationId, _options.ArchiveContainerId, ct)
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(containerId))
            {
                // Unreachable for a secure record by construction — the resolver throws first — so this is
                // only ever the pre-existing unconfigured-archive case.
                _logger.LogWarning(
                    "No SPE container resolved (ArchiveContainerId not configured and no secure regarding); "
                    + "skipping {Operation} for {CommunicationId}",
                    operation, communicationId);
                return null;
            }

            return containerId;
        }
        catch (Infrastructure.Exceptions.SdapProblemException ex) when (IsPermanentContainerRefusal(ex))
        {
            _logger.LogError(
                ex,
                "[SECURE-CONTAINER] REFUSING {Operation} for communication {CommunicationId}: {Code}. The "
                + "content was NOT written to the shared archive container — SPE permissions are "
                + "additive-only, so anything written there could never be retracted. The communication "
                + "record itself is captured; only its SPE content is withheld. {Remedy}",
                operation, communicationId, ex.Code, PermanentRefusalRemedy(ex));

            return null;
        }
    }

    /// <summary>
    /// What the operator can do about a permanent refusal (<see cref="IsPermanentContainerRefusal"/>), for its log line.
    /// spaarke-ip-module-r1 task 032c (uac-r2 review item 4): a SECURE IP family has no container to resolve until per-family
    /// containers (option 2b) exist, so its line says that rather than "resolve the secure record's container".
    /// </summary>
    internal static string PermanentRefusalRemedy(Infrastructure.Exceptions.SdapProblemException ex)
        => ex.Code == Infrastructure.Dataverse.RecordContainerResolver.IpSecureFamilyNotSupportedCode
            ? "Secure IP families are not supported until per-family containers (option 2b) exist; this content cannot be "
              + "archived while the family is secure."
            : "Resolve the secure record's container, then re-run archival for this communication.";

    /// <summary>
    /// Whether a container refusal is PERMANENT — retrying cannot change the answer — and so becomes a skip
    /// in <see cref="ResolveContainerForContentAsync"/> rather than a propagated (retried) failure.
    /// </summary>
    /// <remarks>
    /// <para>Task 155 routes the communication through the record path's child resolution (since f4 the
    /// communication ITSELF is the record: its typed regardings, its polymorphic pair and every root above them,
    /// transitively), and that path can refuse with the ancestor codes. Three of them are permanent data shapes,
    /// exactly like the two original codes: <c>container_ancestor_ambiguous</c> (two different secure roots above
    /// it, or its regarding fields disagree), <c>container_ancestor_unverifiable</c> (filed under a service request,
    /// or an intermediate on a row that carries no copy to compare — task 156 narrowed it), and
    /// <c>container_ancestor_unresolved</c> at <b>409</b> (a record above it does not exist, its type is unknown, or
    /// the chain is longer than the walk follows). Left out, they fell into the transient path — the retry loop that
    /// can never succeed and loses the message capture. (<c>communication_secure_container_ambiguous</c> is no longer
    /// raised since f4 — the ambiguity is the record path's code — and stays listed for compatibility.)</para>
    ///
    /// <para><c>container_ancestor_unresolved</c> at <b>503</b> is the opposite case — the communication's row, a
    /// regarding type or a row above it could not be READ — so it stays transient and propagates. The status code
    /// is what separates them, so the predicate checks it rather than the code alone.</para>
    ///
    /// <para><c>container_ancestor_stale</c> (task 156) is TRANSIENT and deliberately absent: the row's copy of the
    /// root of the record it is filed under is out of date, the resolver has enqueued its re-stamp, and a retry
    /// succeeds once that lands (the reconciliation job repairs it within one cycle otherwise).</para>
    /// </remarks>
    internal static bool IsPermanentContainerRefusal(Infrastructure.Exceptions.SdapProblemException ex)
        => ex.Code is "secure_record_container_missing"
               or "communication_secure_container_ambiguous"
               or Infrastructure.Dataverse.RecordContainerResolver.AncestorAmbiguousCode
               or Infrastructure.Dataverse.RecordContainerResolver.AncestorUnverifiableCode
               // spaarke-ip-module-r1 task 032c: filed under a SECURE IP family or right, which has no container until option 2b;
               // no retry changes that. (A family with no readable business unit, or a right naming no single family, is
               // container_ancestor_unresolved at 409, below.)
               or Infrastructure.Dataverse.RecordContainerResolver.IpSecureFamilyNotSupportedCode
           || (ex.Code == Infrastructure.Dataverse.RecordContainerResolver.AncestorUnresolvedCode
               && ex.StatusCode == 409);

    /// <summary>
    /// Archives the incoming email as a .eml file in SPE and creates a sprk_document record.
    /// Follows the same pattern as CommunicationService.ArchiveToSpeAsync.
    /// </summary>
    internal async Task ArchiveEmlAsync(
        Message message, string mailboxEmail, Guid communicationId,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner, CancellationToken ct)
    {
        // Use GraphMessageToEmlConverter for proper RFC 2822 .eml with preserved headers
        // (InternetMessageId, In-Reply-To, References) and inline attachments
        var emlResult = _emlConverter.ConvertToEml(message);

        // FLAT container root, communication id folded into the filename — same reasoning as the
        // attachment leg above: the folder segments were minted implicitly by Graph on every upload, and
        // the {id} segment was carrying the uniqueness that the path-keyed PUT does not provide.
        // SANITIZED 2026-08-29 (defence in depth): the name comes from GraphMessageToEmlConverter, which
        // derives it from the SENDER-CONTROLLED subject line. That converter now sanitizes through the same
        // SpeUploadPath helper, but this site does not get to assume its supplier did.
        var spePath = $"{communicationId:N}_{SpeUploadPath.SanitizeFileName(emlResult.FileName)}";
        using var emlStream = new MemoryStream(emlResult.Content);
        // SpeFileStore + CommunicationContainerResolver are Scoped — resolve per-operation from a scope (R4).
        using var scope = _scopeFactory.CreateScope();
        var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();

        // unified-access-control-r2 task 075, STRATEGY 2. A .eml is the FULL message body — for a secure
        // matter it is at least as disclosing as any attachment, and it was previously archived to the
        // shared container unconditionally.
        var driveId = await ResolveContainerForContentAsync(
            scope, communicationId, ".eml archival", ct);

        if (string.IsNullOrWhiteSpace(driveId))
        {
            return;
        }

        var fileHandle = await speFileStore.UploadSmallAsync(driveId, spePath, emlStream, ct);

        _logger.LogInformation(
            "Archived incoming communication .eml to SPE | CommunicationId: {CommunicationId}, Path: {Path}",
            communicationId, spePath);

        // Create sprk_document record linking to the archived file
        var document = ArchivedEmlDocument(message, emlResult.FileName, communicationId, fileHandle?.Id, driveId, owner);

        // Task 158 round 4b: created through the round-4a helper, filed like C when C is a Resolved email.
        var documentId = await CreateEmailDocumentAsync(scope, document, communicationId, ct);

        _logger.LogInformation(
            "Created sprk_document record for archived .eml | DocumentId: {DocumentId}, " +
            "CommunicationId: {CommunicationId}",
            documentId, communicationId);

        // Enqueue AI analysis for the archived .eml (best-effort)
        await EnqueueDocumentAnalysisAsync(documentId, communicationId, ct);

        // Enqueue RAG indexing for semantic search (best-effort)
        if (fileHandle?.Id is not null)
        {
            // FR-D1 / FR-06: resolve the grounding key for the archived .eml (single doc, one resolve).
            // Task 177: the shared index-parent rule (the record that governs the communication) is Scoped.
            ParentEntityContext? parentEntity;
            using (var parentScope = _scopeFactory.CreateScope())
            {
                parentEntity = await RegardingParentEntityMapper.ResolveAsync(
                    _genericEntityService, parentScope.ServiceProvider.GetService<DocumentIndexParentResolver>(),
                    communicationId, _logger, ct);
            }
            await EnqueueRagIndexingAsync(driveId, fileHandle.Id, documentId, emlResult.FileName, communicationId, parentEntity, ct);
        }
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 round 4b (uac-r2 create-path conditions 1-6, Q1/Q2): an inbound email document — an
    /// attachment (step 5) or the archived <c>.eml</c> (step 6) — is created through THE create-time helper
    /// (<see cref="EmailDocumentFilingMirror.CreateFiling"/>), which reads C as steps 4 and 4.5 left it: a Resolved email's
    /// document is created filed like it (filing, the resolver's owner for the document and its Access Permission in the one
    /// create); otherwise it is created as built (owned like C), and an undecidable filing marks C for the retry. App-only, no
    /// person. Never throws for the filing; only the create itself can.
    /// </summary>
    private async Task<Guid> CreateEmailDocumentAsync(
        IServiceScope scope, DataverseEntity document, Guid communicationId, CancellationToken ct)
    {
        var filing = new EmailDocumentFilingMirror.CreateFiling(
            _ownership, scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>(),
            _genericEntityService, _logger,
            scope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer>(), // round 5b item 6
            scope.ServiceProvider.GetService<EmailDocumentFilingMirror>()); // round 6 item 1: un-file after an un-confirm
        var result = await filing.CreateAsync(
            document, communicationId, current: null, requestedBy: null, ct).ConfigureAwait(false);
        return result.DocumentId;
    }

    /// <summary>
    /// THE archived <c>.eml</c> document of an inbound communication (task 146): it names its communication
    /// (<c>sprk_relatedcommunication</c>) and is owned exactly as the communication is (<see cref="ApplyOwner"/>). UAC task 194b
    /// fix round, slice 3: one builder, which the existing-row parity test calls — so the lookups the reconciler later asks
    /// about are the ones this writer writes.
    /// </summary>
    internal static DataverseEntity ArchivedEmlDocument(
        Message message, string fileName, Guid communicationId, string? fileItemId, string driveId,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner)
    {
        var senderEmail = message.From?.EmailAddress?.Address;
        var recipientEmails = message.ToRecipients?
            .Where(r => r.EmailAddress?.Address is not null)
            .Select(r => r.EmailAddress!.Address!)
            .ToArray();

        var document = new DataverseEntity("sprk_document")
        {
            ["sprk_documentname"] = $"Archived: {TruncateTo(message.Subject ?? "(No Subject)", 180)}",
            ["sprk_filename"] = fileName, // e.g., "email-2026-03-12.eml" — AI analyzer reads this for file type
            ["sprk_documenttype"] = new OptionSetValue(100000006), // Email
            ["sprk_sourcetype"] = new OptionSetValue(659490003), // Email Archive
            ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
            ["sprk_graphitemid"] = fileItemId,
            [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = fileItemId, // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
            ["sprk_graphdriveid"] = driveId,
            ["sprk_isemailarchive"] = true,
            ["sprk_emailsubject"] = message.Subject ?? "(No Subject)",
            ["sprk_emaildirection"] = new OptionSetValue(100000000), // Received
        };

        if (!string.IsNullOrEmpty(senderEmail))
            document["sprk_emailfrom"] = senderEmail;
        if (recipientEmails is { Length: > 0 })
            document["sprk_emailto"] = string.Join("; ", recipientEmails);
        if (message.ReceivedDateTime.HasValue)
            document["sprk_emaildate"] = message.ReceivedDateTime.Value.DateTime;

        ApplyOwner(document, owner); // task 146 — owned like its communication
        return document;
    }

    /// <summary>
    /// Writes the communication's resolved owner onto a row created under it (task 146): its attachment documents,
    /// attachment rows and archived <c>.eml</c> are owned exactly as the communication is. Unchanged (an unfiled
    /// email, E1) leaves the creator, as for the communication itself.
    /// </summary>
    private static void ApplyOwner(DataverseEntity row, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner)
    {
        if (owner.IsOwned)
            row["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
    }

    /// <summary>
    /// Marks the Graph message as read after processing.
    /// This prevents the message from being picked up again by backup polling.
    /// </summary>
    private async Task MarkAsReadAsync(string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        var graphClient = _graphClientFactory.ForApp();

        await graphClient.Users[mailboxEmail]
            .Messages[graphMessageId]
            .PatchAsync(new Message { IsRead = true }, cancellationToken: ct);

        _logger.LogDebug(
            "Marked message as read | Mailbox: {Mailbox}, GraphMessageId: {GraphMessageId}",
            mailboxEmail, graphMessageId);
    }

    /// <summary>
    /// Enqueues an AppOnlyDocumentAnalysis job for a document record (best-effort).
    /// Mirrors CommunicationService.EnqueueDocumentAnalysisAsync for inbound parity.
    /// </summary>
    internal async Task EnqueueDocumentAnalysisAsync(Guid documentId, Guid communicationId, CancellationToken ct)
    {
        try
        {
            var aiJob = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
                SubjectId = documentId.ToString(),
                CorrelationId = communicationId.ToString("N"),
                IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(documentId),
                Attempt = 1,
                MaxAttempts = 3,
                CreatedAt = DateTimeOffset.UtcNow,
                Payload = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    DocumentId = documentId,
                    Source = "InboundEmailArchival",
                    EnqueuedAt = DateTimeOffset.UtcNow
                }))
            };

            await _jobSubmissionService.SubmitJobAsync(aiJob, ct);

            _logger.LogInformation(
                "Enqueued AI analysis job {JobId} for inbound document {DocumentId} | CommunicationId: {CommunicationId}",
                aiJob.JobId, documentId, communicationId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to enqueue AI analysis for inbound document {DocumentId} (non-fatal) | CommunicationId: {CommunicationId}",
                documentId, communicationId);
        }
    }

    /// <summary>
    /// Enqueues a RAG indexing job for a document to enable semantic search.
    /// Delegates to the centralized <see cref="IPostUploadIndexingEnqueuer"/> helper
    /// (Phase 2 of upload-indexing centralization — same idempotency key, same payload
    /// shape, same Source="InboundEmail" tag for telemetry).
    /// </summary>
    private async Task EnqueueRagIndexingAsync(
        string driveId, string itemId, Guid documentId, string fileName,
        Guid communicationId, ParentEntityContext? parentEntity, CancellationToken ct)
    {
        var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"] ?? "";

        var request = new PostUploadIndexingRequest(
            TenantId: tenantId,
            DriveId: driveId,
            ItemId: itemId,
            FileName: fileName,
            FileSizeBytes: null,
            ContentType: null,
            DocumentId: documentId.ToString(),
            // FR-D1 / FR-06: the communication's resolved regarding, resolved ONCE per communication by
            // the caller (avoids a per-attachment refetch) so matter-scoped RAG returns this correspondence
            // (was null). Best-effort/non-fatal (NFR-04): null when no representable regarding is set.
            ParentEntity: parentEntity,
            Source: "InboundEmail",
            CorrelationId: communicationId.ToString("N"));

        // App-only path: Email-to-Document uploads inbound mail attachments AS MI, so MI can
        // read them (writer-identity rule per sdap-auth-patterns.md Pattern 4).
        // IPostUploadIndexingEnqueuer is Scoped — resolve it per-operation from a scope (R4).
        using var scope = _scopeFactory.CreateScope();
        var postUploadIndexingEnqueuer = scope.ServiceProvider.GetRequiredService<IPostUploadIndexingEnqueuer>();
        await postUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync(request, ct);
    }

    /// <summary>
    /// Sends an in-app notification to the matter owner when a new email is received.
    /// Retrieves the communication record to find the resolved regarding matter,
    /// then queries the matter for its owning user.
    /// </summary>
    private async Task SendEmailReceivedNotificationAsync(
        Guid communicationId, Message message, CancellationToken ct)
    {
        // Retrieve the communication record to check if a matter was resolved
        var commRecord = await _genericEntityService.RetrieveAsync(
            "sprk_communication", communicationId,
            ["sprk_regardingmatter"], ct);

        var matterRef = commRecord.GetAttributeValue<EntityReference>("sprk_regardingmatter");
        if (matterRef is null)
        {
            _logger.LogDebug(
                "No regarding matter on communication {CommunicationId}; skipping email-received notification",
                communicationId);
            return;
        }

        // Retrieve the matter to get the owning user
        var matterRecord = await _genericEntityService.RetrieveAsync(
            "sprk_matter", matterRef.Id,
            ["ownerid", "sprk_mattername"], ct);

        var ownerRef = matterRecord.GetAttributeValue<EntityReference>("ownerid");
        if (ownerRef is null || ownerRef.LogicalName != "systemuser")
        {
            _logger.LogDebug(
                "Matter {MatterId} has no systemuser owner; skipping email-received notification",
                matterRef.Id);
            return;
        }

        var sender = message.From?.EmailAddress?.Address ?? "unknown sender";
        var subject = message.Subject ?? "(No Subject)";
        var matterName = matterRecord.GetAttributeValue<string>("sprk_mattername") ?? "a matter";

        var title = $"New email received for {matterName}";
        var body = $"From: {sender}\nSubject: {subject}";

        await _notificationService.CreateNotificationAsync(
            userId: ownerRef.Id,
            title: title,
            body: body,
            category: "email",
            regardingId: communicationId,
            cancellationToken: ct);

        _logger.LogInformation(
            "Email-received notification sent | CommunicationId: {CommunicationId}, " +
            "MatterId: {MatterId}, UserId: {UserId}",
            communicationId, matterRef.Id, ownerRef.Id);
    }

    /// <summary>
    /// Extracts the mailbox email from a Graph resource path.
    /// Resource format: "users/{email}/mailFolders/{folder}/messages/{id}"
    ///               or "users/{email}/messages/{id}"
    /// </summary>
    private static string? ExtractMailboxFromResource(string? resource)
    {
        if (string.IsNullOrEmpty(resource))
            return null;

        const string prefix = "users/";
        var startIndex = resource.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (startIndex < 0)
            return null;

        var emailStart = startIndex + prefix.Length;
        var nextSlash = resource.IndexOf('/', emailStart);

        var extracted = nextSlash > emailStart
            ? resource[emailStart..nextSlash]
            : resource[emailStart..];

        // Only return if it looks like an email (not a GUID)
        return extracted.Contains('@') ? extracted : null;
    }

    private static string TruncateTo(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
