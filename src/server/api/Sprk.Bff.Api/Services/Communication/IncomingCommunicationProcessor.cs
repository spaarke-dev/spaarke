using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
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
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? _restamp;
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
        Sprk.Bff.Api.Services.Communication.Tracking.ITrackingTokenSigner? trackingTokenSigner = null,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? restamp = null)
    {
        _restamp = restamp;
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
    /// <param name="jobId">The job of this delivery (part of the lock's owner).</param>
    /// <param name="isRetry">An earlier delivery of the job did not succeed.</param>
    /// <param name="jobCreatedAt">When the job was made. A job that is sent again from the dead-letter keeps it.</param>
    /// <remarks>
    /// #2625: a run finishes what an earlier run started. The whole run holds a lock and leaves markers (<see cref="InboundRun"/>); a
    /// row whose run did not finish is resumed (<see cref="ResumeAsync"/>). A failure after the row exists, and a file that could not
    /// be stored, end the run with an <see cref="InboundEmailUnfinishedException"/>, so the job is retried and never reports success.
    /// </remarks>
    public async Task ProcessAsync(
        string mailboxEmail, string graphMessageId, string? subscriptionId = null, CancellationToken ct = default, Guid jobId = default,
        bool isRetry = false, DateTimeOffset? jobCreatedAt = null)
    {
        // IIdempotencyService is Scoped; the run keeps its scope. None (a bare test host): no lock and no markers.
        using var runScope = _scopeFactory.CreateScope();
        var run = new InboundRun(runScope.ServiceProvider.GetService<IIdempotencyService>(), graphMessageId, jobId, _logger)
        {
            IsRetry = isRetry,
            IsOlderThanItsMarkers = jobCreatedAt <= (runScope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow()
                - InboundRun.MarkerRetention,
        };
        await run.AcquireAsync(ct);
        try
        {
            await RunAsync(run, mailboxEmail, graphMessageId, subscriptionId, ct);
            if (run.MayBeUnfinished)
            {
                // #4825: the email is as it was found. Success would take its job out of the dead-letter, and nobody would look at it again.
                throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.TooOldToResume, run.CommunicationId);
            }
        }
        catch (Exception ex) when (ex is not InboundEmailUnfinishedException { Reason: InboundEmailUnfinishedReason.LockNotAcquired })
        {
            await run.KeepStartedAsync();
            if (run.CommunicationId is null || ex is InboundEmailUnfinishedException || IsStopping(ex, ct))
            {
                throw;
            }

            // The row exists: whatever failed, the email is unfinished and the next delivery resumes it. The type and the stack only:
            // a message can carry a name.
            _logger.LogWarning(
                "The run over communication {CommunicationId} stopped: {Failure}\n{StackTrace}",
                run.CommunicationId, DescribeFailure(ex), ex.StackTrace);
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.Other, run.CommunicationId, innerException: ex);
        }
        finally
        {
            await run.ReleaseAsync();
        }
    }

    /// <summary>The steps of <see cref="ProcessAsync"/>, under the run's lock.</summary>
    private async Task RunAsync(
        InboundRun run, string mailboxEmail, string graphMessageId, string? subscriptionId, CancellationToken ct)
    {
        _logger.LogInformation(
            "Processing incoming communication | Mailbox: {Mailbox}, GraphMessageId: {GraphMessageId}, SubscriptionId: {SubscriptionId}",
            mailboxEmail, graphMessageId, subscriptionId);

        // ── Step 1: Deduplication check ──────────────────────────────────────────
        // Query sprk_communication where sprk_graphmessageid == graphMessageId.
        // If a record already exists, log and skip to prevent duplicates, unless its run did not finish (#2625): then resume it.
        var onlyTheDoor = false;
        if (await ExistsByGraphMessageIdAsync(graphMessageId, ct))
        {
            run.CommunicationId = await FindRowOfThisMessageAsync(graphMessageId, ct);
            if (!await IsResumableAsync(run, ct))
            {
                if (!await IntakeDoorMayBeOwedAsync(run, ct))
                {
                    return;
                }

                onlyTheDoor = true;
            }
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

        if (onlyTheDoor && account is not null && !await IsIntakeMailboxAsync(account.Id, ct))
        {
            await run.MarkAsync(InboundRun.DoorDone);
            return;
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
        catch (ODataError ex) when (ex.ResponseStatusCode == 404
            && string.Equals(ex.Error?.Code, "ErrorItemNotFound", StringComparison.OrdinalIgnoreCase))
        {
            if (run.CommunicationId is null)
            {
                throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.MessageGone, communicationId: null, innerException: ex);
            }

            if (onlyTheDoor)
            {
                // Most likely an old, finished email that was moved: nothing says that anything of it is missing.
                _logger.LogWarning(
                    "Inbound email {CommunicationId} left the mailbox; whether the email door owed it a request is not known.", run.CommunicationId);
                await run.MarkAsync(InboundRun.DoorDone);
                return;
            }

            // #2625: the message left the mailbox before its run finished. No retry brings it back. Any other 404 is about the
            // mailbox, says nothing about the message, and is retried.
            _logger.LogError(
                "Inbound email {CommunicationId} cannot be finished: its message is no longer in the mailbox. What is not done yet "
                + "(files, filing, thread) stays undone. GraphMessageId: {GraphMessageId}",
                run.CommunicationId, graphMessageId);
            await AlertAdministratorsAsync(InboundAlert.MessageGone, graphMessageId, run.CommunicationId, missingFiles: 0, ct);
            await run.MarkAsync(InboundRun.Finished);
            return;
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

        // The archive step keys its markers on the message's own id.
        message.Id = graphMessageId;
        await MarkSeenInTimeAsync(run, message);

        // #2625: the row is there and its run did not finish: do what is left, decide nothing again.
        if (run.CommunicationId is { } filed)
        {
            if (onlyTheDoor)
            {
                await RunOwedIntakeDoorAsync(run, account, mailboxEmail, message, filed, ct);
                return;
            }

            await ResumeAsync(run, account, message, mailboxEmail, ct);
            return;
        }

        // ── Step 3.5: Canonical internet-message-id dedup (FR-C1 / task 021) ─────
        // The Step-1 graph-id check only catches SAME-mailbox redelivery. The SAME email delivered to N
        // monitored mailboxes carries N distinct Graph ids but ONE internet-message-id — so check the
        // canonical id here (post-fetch, the earliest point it's known) to short-circuit cross-mailbox
        // duplicates before a doomed create. The race-proof create (Step 4) is the backstop for the narrow
        // window where two deliveries pass this check concurrently.
        if (!string.IsNullOrWhiteSpace(message.InternetMessageId))
        {
            // A lookup fault is never "no duplicate": the delivery is retried (#2625).
            var canonicalDuplicate = await TryGetCanonicalByInternetMessageIdAsync(message.InternetMessageId, ct);
            if (canonicalDuplicate is not null)
            {
                // #2625: the row of THIS message, written since step 1: the same question as there.
                if (await IsRowOfThisMessageAsync(canonicalDuplicate.Id, graphMessageId, ct))
                {
                    run.CommunicationId = canonicalDuplicate.Id;
                    if (await IsResumableAsync(run, ct))
                    {
                        await ResumeAsync(run, account, message, mailboxEmail, ct);
                    }
                    else if (await IntakeDoorMayBeOwedAsync(run, ct))
                    {
                        await RunOwedIntakeDoorAsync(run, account, mailboxEmail, message, canonicalDuplicate.Id, ct);
                    }

                    return;
                }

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
                await RunIntakeDoorOnCopyAsync(run, account, mailboxEmail, message, canonicalDuplicate.Id, ct);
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
        await run.RenewAsync(ct);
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
        // #2625: the start markers come first, so a row whose run stops at any later point is known to be unfinished.
        await run.RenewAsync(ct);
        await run.StartAsync(verifiedServerSend, ct);

        Guid communicationId;
        bool wasDuplicate;
        try
        {
            (communicationId, wasDuplicate) = await CreateCommunicationRecordAsync(
                message, mailboxEmail, graphMessageId, owner, filingFields, ct);
        }
        catch (Exception ex) when (!IsStopping(ex, ct))
        {
            // A failed answer does not say that no row was written. With a row, the next delivery resumes it.
            if (!await ExistsByGraphMessageIdAsync(graphMessageId, ct))
            {
                throw;
            }

            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.Other, communicationId: null, innerException: ex);
        }

        // #2625: the create race was lost to a row of THIS message: the same question as in step 1.
        if (wasDuplicate && await IsRowOfThisMessageAsync(communicationId, graphMessageId, ct))
        {
            run.CommunicationId = communicationId;
            if (await IsResumableAsync(run, ct))
            {
                await ResumeAsync(run, account, message, mailboxEmail, ct);
            }
            else if (await IntakeDoorMayBeOwedAsync(run, ct))
            {
                await RunOwedIntakeDoorAsync(run, account, mailboxEmail, message, communicationId, ct);
            }

            return;
        }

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
            await RunIntakeDoorOnCopyAsync(run, account, mailboxEmail, message, communicationId, ct);
            return;
        }

        run.CommunicationId = communicationId;
        _logger.LogInformation(
            "Created sprk_communication record | CommunicationId: {CommunicationId}, " +
            "Direction: Incoming, GraphMessageId: {GraphMessageId}",
            communicationId, graphMessageId);

        await CompleteAsync(
            new InboundMail(run, account, mailboxEmail, envelope, communicationId, verifiedServerSend, owner, Resumed: false) { Message = message },
            // ── Steps 4.5 and 4.6 (with 4.6b) ──
            async mail =>
            {
                await FileAndThreadNewRecordAsync(communicationId, envelope, graphMessageId, decision, filingFields, inquiryReply, ct);
                return mail;
            },
            ct);
    }

    /// <summary>One inbound email as the steps after its row need it (#2625): the same for a first run and for a resumed one.</summary>
    /// <param name="VerifiedServerSend"><see langword="null"/>: a resumed run that no longer knows its first run's answer.</param>
    /// <param name="Owner">The owner the row was given (a resumed run: the row's present owner).</param>
    private sealed record InboundMail(
        InboundRun Run, CommunicationAccount? Account, string Mailbox, NormalizedMessage Envelope,
        Guid CommunicationId, bool? VerifiedServerSend, RecordOwnerResolution Owner, bool Resumed)
    {
        /// <summary>Not public: a Graph type (ADR-007).</summary>
        internal required Message Message { get; init; }
    }

    /// <summary>
    /// The steps after the row, for a first run and a resumed one alike (#2625). What must not run twice carries a marker of its own;
    /// everything else can be repeated.
    /// </summary>
    /// <param name="fileAndThread">Steps 4.5 and 4.6, the part a resumed run does differently.</param>
    /// <exception cref="InboundEmailUnfinishedException">A file is not stored. Thrown at the very end: a file that cannot be stored
    /// holds nothing else of the email back.</exception>
    private async Task CompleteAsync(InboundMail mail, Func<InboundMail, Task<InboundMail>> fileAndThread, CancellationToken ct)
    {
        var (run, _, mailboxEmail, envelope, communicationId, _, _, _) = mail;
        var message = mail.Message;
        var graphMessageId = run.GraphMessageId;
        ct.ThrowIfCancellationRequested();
        await run.RenewAsync(ct);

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

        ct.ThrowIfCancellationRequested();
        await run.RenewAsync(ct);
        mail = await fileAndThread(mail);
        ct.ThrowIfCancellationRequested(); // the steps above swallow a stop; the next run then does what they did not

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
        // #2625: once per email, its marker written first: one missed signal is better than two.
        ct.ThrowIfCancellationRequested();
        if (_arrivedProducer is not null && !await run.HasAsync(InboundRun.ArrivedMarker(communicationId), ct))
        {
            await run.MarkAsync(InboundRun.ArrivedMarker(communicationId));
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

        // ── Steps 5 and 6: the email's files (#2625: the one storage step of both paths) ──
        ct.ThrowIfCancellationRequested();
        var files = await StoreFilesAsync(mail, ct);
        ct.ThrowIfCancellationRequested();

        // ── Step 7: Optionally mark message as read in Graph ─────────────────────
        // #2625: not while a file is missing; the message then stays listed for the backup poll.
        if (files.IsComplete)
        {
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
        }

        // ── Step 8: Inline notification (non-fatal) ────────────────────────────
        // Notify the matter owner when a new email is received for their matter.
        // Requires a resolved regarding matter with an owning user.
        ct.ThrowIfCancellationRequested();
        try
        {
            await SendEmailReceivedNotificationAsync(run, communicationId, message, ct);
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
        ct.ThrowIfCancellationRequested();
        await run.RenewAsync(ct);
        await EnrichOnceAsync(mail, ct);

        // ── Step 10: The email door (spaarke-intake-pipeline-r1 task 040, FR-17) ──
        // Last of the steps, so everything above is done whatever happens here, and before the storage check, because the door copies the
        // files from the message itself. A fault is thrown: the job is retried and in the end tells the administrators.
        ct.ThrowIfCancellationRequested();
        await run.RenewAsync(ct);
        await RunIntakeDoorAsync(
            run, mail.Account, mailboxEmail, message, envelope, communicationId,
            async () => mail.VerifiedServerSend ?? await IsVerifiedServerSendAsync(message, mailboxEmail, graphMessageId, ct),
            files.IsComplete ? 0 : files.Missing.Count, ct);

        if (!files.IsComplete)
        {
            _logger.LogWarning(
                "Inbound email {CommunicationId} is filed with up to {Missing} file(s) not stored yet; the job is retried.",
                communicationId, files.Missing.Count);
            throw new InboundEmailUnfinishedException(
                InboundEmailUnfinishedReason.StorageIncomplete, communicationId, files.Missing.Count);
        }

        // THE LAST WRITE OF THE RUN (#2625). It says that nothing is left to do for this email, so a step added to the run goes
        // before it.
        await run.MarkAsync(InboundRun.Finished);

        _logger.LogInformation(
            "Incoming communication processed successfully | CommunicationId: {CommunicationId}, " +
            "GraphMessageId: {GraphMessageId}, Mailbox: {Mailbox}, Files refused by their container: {Refused}, Resumed: {Resumed}",
            communicationId, graphMessageId, mailboxEmail, files.Refused, mail.Resumed);
    }

    /// <summary>
    /// #2625: finishes the run of an email whose row exists. Its association, owner and internal-only flag are not decided again: a
    /// person may have changed them since. The one exception is a row that was never judged (<see cref="FileAndThreadOnResumeAsync"/>).
    /// </summary>
    private async Task ResumeAsync(
        InboundRun run, CommunicationAccount? account, Message message, string mailboxEmail, CancellationToken ct)
    {
        var communicationId = run.CommunicationId!.Value;
        var verifiedServerSend = await run.ReadServerSendAsync(ct);
        var owner = await PresentOwnerAsync(
            communicationId, RecordOwnerResolution.Unchanged("the row names no owner"), ct);
        _logger.LogInformation(
            "Resuming the unfinished inbound email {CommunicationId} | GraphMessageId: {GraphMessageId}",
            communicationId, run.GraphMessageId);

        await CompleteAsync(
            new InboundMail(
                run, account, mailboxEmail, _messageNormalizer.Normalize(message, CommunicationDirection.Incoming),
                communicationId, verifiedServerSend, owner, Resumed: true)
            { Message = message },
            mail => FileAndThreadOnResumeAsync(mail, ct),
            ct);
    }

    /// <summary>
    /// Steps 4.5 and 4.6 of a resumed run (#2625). The association runs only for a row that was never judged: its status and every
    /// regarding field are empty. It is then written only while the row is unchanged; a changed row was decided by somebody else. The
    /// thread is resolved only when the row has none, and is created private when the email is under a service request. Internal-only
    /// (4.6b) is never lowered here: a person may have set it, and whether the email answers an inquiry is known to the first run only.
    /// </summary>
    private async Task<InboundMail> FileAndThreadOnResumeAsync(InboundMail mail, CancellationToken ct)
    {
        var (run, account, mailboxEmail, envelope, communicationId, verifiedServerSend, _, _) = mail;
        var message = mail.Message;
        var graphMessageId = run.GraphMessageId;
        var row = await ReadCommunicationAsync(communicationId, ResumeColumns, ct);

        var neverJudged = !JudgedColumns.Any(column => row.Attributes.TryGetValue(column, out var value) && value is not null);
        if (neverJudged)
        {
            // The attachment text is a match signal only for an email known not to be a send of this server (step 3.6).
            if (verifiedServerSend == false)
            {
                envelope = await AddAttachmentTextAsync(envelope, message, mailboxEmail, graphMessageId, ct);
            }
            else if (verifiedServerSend is null && message.HasAttachments == true)
            {
                envelope = envelope with { MatchSurfaceIncomplete = true };
            }

            var version = row.GetAttributeValue<long?>("versionnumber")?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                ?? row.RowVersion;
            if (string.IsNullOrWhiteSpace(version))
            {
                throw new InvalidOperationException("The communication was read without its row version, so its filing cannot be written.");
            }

            var (decision, _, _, _) = await ResolveInboundFilingAsync(envelope, account, graphMessageId, ct);
            try
            {
                await _associationResolver.ApplyToNewRecordAsync(communicationId, decision, ct, onlyIfRowVersion: version);
            }
            catch (Exception ex) when (!IsStopping(ex, ct))
            {
                // Non-fatal, as in step 4.5 of a first run.
                _logger.LogError(
                    "Association of resumed communication {CommunicationId} failed (non-fatal, {Failure}); it is not filed as decided.",
                    communicationId, DescribeFailure(ex));
            }

            row = await ReadCommunicationAsync(communicationId, ResumeColumns, ct);
        }

        if (row.GetAttributeValue<EntityReference>(ThreadColumn) is null)
        {
            await ResolveThreadAsync(
                communicationId, envelope, graphMessageId,
                createPrivate: row.GetAttributeValue<EntityReference>(InquiryRequestLookup) is not null, ct);
        }

        _logger.LogInformation(
            "Internal-only is left as it is on a resumed email | CommunicationId: {CommunicationId}", communicationId);
        return mail with { Envelope = envelope };
    }

    private const string AssociationStatusColumn = "sprk_associationstatus";
    private const string ThreadColumn = "sprk_communicationthread";

    /// <summary>The columns an association fills. All of them empty: the row was never judged.</summary>
    private static readonly string[] JudgedColumns =
        [AssociationStatusColumn, "sprk_regardingrecordid", .. RegardingFieldMap.FilingRegardingFields];

    /// <summary>What a resumed run reads of the row before it files or threads it.</summary>
    private static readonly string[] ResumeColumns = [.. JudgedColumns, ThreadColumn, "versionnumber"];

    /// <summary>
    /// Step 9, at most once per email (#2625), as <see cref="CommunicationPostSendJobHandler"/> runs it for a saved email: marked before
    /// it starts and after it ends, and on a resume not run when a review row already names the email. It runs without the host's token
    /// from the start marker on: its steps swallow a stop, and it is never run a second time.
    /// Wires the SAME enrichment entry point invoked by the outbound send path, over the SAME normalized envelope built at the
    /// boundary. archivedDocumentId is null: the inbound .eml and attachments are RAG-indexed and analysed in steps 5 and 6.
    /// </summary>
    private async Task EnrichOnceAsync(InboundMail mail, CancellationToken ct)
    {
        var communicationId = mail.CommunicationId;
        var graphMessageId = mail.Run.GraphMessageId;
        using var scope = _scopeFactory.CreateScope();
        var idempotency = scope.ServiceProvider.GetService<IIdempotencyService>();
        var startedKey = CommunicationPostSendJobHandler.EnrichStartedKeyFor(communicationId);
        var enrichedKey = CommunicationPostSendJobHandler.EnrichedKeyFor(communicationId);
        var envelope = mail.Envelope;

        if (idempotency is not null && await idempotency.IsEventProcessedAsync(enrichedKey, ct))
        {
            return;
        }

        if (mail.Resumed)
        {
            if ((idempotency is not null && await idempotency.IsEventProcessedAsync(startedKey, ct))
                || await CommunicationPostSendJobHandler.HasReviewRowsAsync(_genericEntityService, communicationId, ct))
            {
                _logger.LogWarning(
                    "Enrichment of inbound email {CommunicationId} was started before; it is not run again and may be incomplete.",
                    communicationId);
                return;
            }

            // The enrichment reads the attachments too (an action named only in an attachment). Extracted again for it, not for the
            // association; never for a send of this server, nor when that is not known.
            if (mail.VerifiedServerSend == false && envelope.AttachmentText is null)
            {
                envelope = await AddAttachmentTextAsync(envelope, mail.Message, mail.Mailbox, graphMessageId, ct);
                ct.ThrowIfCancellationRequested();
                await mail.Run.RenewAsync(ct);
            }
        }

        if (idempotency is not null)
        {
            await idempotency.MarkEventAsProcessedAsync(
                startedKey, CommunicationPostSendJobHandler.EnrichStartedRetention, CancellationToken.None);
        }

        try
        {
            await _enrichmentService.EnrichAsync(
                communicationId,
                CommunicationDirection.Incoming,
                envelope,
                archivedDocumentId: null,
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Enrichment failed (non-fatal) | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                communicationId, graphMessageId);
            return;
        }

        if (idempotency is not null)
        {
            await idempotency.MarkEventAsProcessedAsync(
                enrichedKey, CommunicationPostSendJobHandler.MarkerRetention, CancellationToken.None);
        }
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
        catch (Exception ex) when (!IsStopping(ex, ct))
        {
            // #2625: a fault is never "none". Two rows for one email, or a row nobody finishes, would follow.
            _logger.LogWarning(
                ex,
                "Dataverse dedup check failed for GraphMessageId {GraphMessageId}; the delivery is retried",
                graphMessageId);
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.LookupFailed, communicationId: null, innerException: ex);
        }
    }

    /// <summary>
    /// Finds the sprk_communication with the given canonical internet-message-id
    /// (FR-C1 / task 021). Complements <see cref="ExistsByGraphMessageIdAsync"/>: the graph id is
    /// per-mailbox, the internet-message-id is cross-mailbox — so this catches the SAME email delivered
    /// to multiple monitored mailboxes (a distinct graph id per delivery, one shared internet-message-id).
    /// A lookup fault is never "none" (#2625): the delivery is retried.
    /// </summary>
    private async Task<DataverseEntity?> TryGetCanonicalByInternetMessageIdAsync(string internetMessageId, CancellationToken ct)
    {
        try
        {
            return await _communicationService.GetCommunicationByInternetMessageIdAsync(internetMessageId, ct);
        }
        catch (Exception ex) when (!IsStopping(ex, ct))
        {
            _logger.LogWarning(
                ex,
                "Dataverse dedup check failed for InternetMessageId {InternetMessageId}; the delivery is retried",
                internetMessageId);
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.LookupFailed, communicationId: null, innerException: ex);
        }
    }

    /// <summary>
    /// #2625: whether the run of this message's existing row is to be resumed: it was started and did not finish. A row without the
    /// start marker is an older one, or one whose markers are lost; it is left as it is. Markers that could not be read are not lost:
    /// the delivery is retried. #4825: a job made before any marker of today can have been written is not such a duplicate but an earlier
    /// job sent again, and its markers have expired: the run ends unfinished (<see cref="InboundRun.MayBeUnfinished"/>).
    /// </summary>
    private async Task<bool> IsResumableAsync(InboundRun run, CancellationToken ct)
    {
        switch (await run.ReadStateAsync(ct))
        {
            case InboundRun.Started:
                return true;
            case InboundRun.Finished:
                _logger.LogInformation(
                    "Duplicate detected for GraphMessageId {GraphMessageId}. Skipping.",
                    run.GraphMessageId);
                return false;
        }

        if (run.IsOlderThanItsMarkers)
        {
            run.MayBeUnfinished = true;
            _logger.LogWarning(
                "GraphMessageId {GraphMessageId} was sent again after its markers expired; whether its email is complete is not known.",
                run.GraphMessageId);
            return false;
        }

        // On a retry an earlier delivery failed, so the row may be unfinished with its markers lost.
        _logger.Log(
            run.IsRetry ? LogLevel.Warning : LogLevel.Information,
            "Duplicate detected for GraphMessageId {GraphMessageId}; no run of it is known to be unfinished. Skipping.",
            run.GraphMessageId);
        return false;
    }

    /// <summary>The row step 1 found for this message.</summary>
    private async Task<Guid> FindRowOfThisMessageAsync(string graphMessageId, CancellationToken ct)
    {
        try
        {
            var row = await _communicationService.GetCommunicationByGraphMessageIdAsync(graphMessageId, ct)
                ?? throw new InvalidOperationException("The row of the message was found and then not read.");
            return row.Id;
        }
        catch (Exception ex) when (!IsStopping(ex, ct))
        {
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.LookupFailed, communicationId: null, innerException: ex);
        }
    }

    /// <summary>
    /// #2625: whether the row found for the email's internet message id is the row of THIS mailbox message. Another Graph id is a copy
    /// of the email in another mailbox, whose delivery only merges.
    /// </summary>
    private async Task<bool> IsRowOfThisMessageAsync(Guid communicationId, string graphMessageId, CancellationToken ct)
    {
        try
        {
            var row = await _genericEntityService.RetrieveAsync("sprk_communication", communicationId, [GraphMessageIdColumn], ct);
            return string.Equals(row?.GetAttributeValue<string>(GraphMessageIdColumn), graphMessageId, StringComparison.Ordinal);
        }
        catch (Exception ex) when (!IsStopping(ex, ct))
        {
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.LookupFailed, communicationId: null, innerException: ex);
        }
    }

    private const string GraphMessageIdColumn = "sprk_graphmessageid";

    /// <summary>The email's row as it is now. A row that is not returned is a fault, never "empty".</summary>
    private async Task<DataverseEntity> ReadCommunicationAsync(Guid communicationId, string[] columns, CancellationToken ct) =>
        await _genericEntityService.RetrieveAsync("sprk_communication", communicationId, columns, ct)
        ?? throw new InvalidOperationException("The communication could not be read.");

    /// <summary>
    /// #2625: the owner a row created under the email gets: the email's owner at this moment when that is a team, else none (it stays
    /// as created). <paramref name="decided"/> only when the row answers without an owner. A fault propagates: nothing is created under
    /// an email whose owner is not known.
    /// </summary>
    private Task<RecordOwnerResolution> PresentOwnerAsync(
        Guid communicationId, RecordOwnerResolution decided, CancellationToken ct) =>
        RecordOwnerResolution.OfStoredRowAsync(_genericEntityService, "sprk_communication", communicationId, decided, ct);

    /// <summary>The host is stopping: not a failure of the email. The delivery is redelivered and resumes.</summary>
    private static bool IsStopping(Exception ex, CancellationToken ct) =>
        ex is OperationCanceledException && ct.IsCancellationRequested;

    /// <summary>A failure for a log line: the exception types and the storage status. Never the message, which can carry a file name.</summary>
    internal static string DescribeFailure(Exception ex) => ex switch
    {
        ODataError graph => $"{nameof(ODataError)} {graph.ResponseStatusCode}",
        SpaarkeStorageException storage => $"{nameof(SpaarkeStorageException)} {storage.StatusCode}",
        Infrastructure.Exceptions.SdapProblemException problem => $"{problem.Code} {problem.StatusCode}",
        { InnerException: { } inner } => $"{ex.GetType().Name} ({inner.GetType().Name})",
        _ => ex.GetType().Name,
    };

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
        // walks (email strategy) to join the parent's thread or create a new one. Same shared seam the
        // outbound send path (CommunicationService) calls. A resolver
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
        var resolvedThreadId = await ResolveThreadAsync(communicationId, envelope, graphMessageId, createPrivate: keepInternalOnly, ct);

        // ── Step 4.6b: Internal-only (task 065 fix round 3, owner 2026-10-14) — fail closed, non-fatal ──
        // CreateCommunicationRecordAsync wrote the row internal-only because its thread was unknown. Lower it to shareable
        // only when the thread resolved AND reads explicitly Open AND the parent it replies to (found the way the email
        // thread key strategy finds it) is explicitly shareable. A reply to an internal-only, unflagged or unreadable
        // parent, a Private thread, or an unresolved thread keeps it internal-only. Partners then see the email through the
        // record it is filed to (the external read filters by regarding record and access), not by default.
        // Cancellation is caught here (fix round 5): the row exists, so it stays internal-only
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

    /// <summary>Step 4.6: joins or creates the email's thread. Best-effort: <see langword="null"/> when it could not be resolved.</summary>
    private async Task<Guid?> ResolveThreadAsync(
        Guid communicationId, NormalizedMessage envelope, string graphMessageId, bool createPrivate, CancellationToken ct)
    {
        if (_threadResolver is not null)
        {
            try
            {
                return await _threadResolver.ResolveAndAssignThreadAsync(
                    new ThreadResolutionRequest
                    {
                        CommunicationId = communicationId,
                        ChannelType = CommunicationType.Email,
                        Direction = CommunicationDirection.Incoming,
                        Message = envelope,
                        // Ontology task 176 (D-216): a reply to an inquiry that CREATES its thread creates it Private. A join
                        // leaves the thread as it is; the reply stays internal-only either way.
                        CreatePrivate = createPrivate,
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

        return null;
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
        var created = await _communicationService.CreateCommunicationRaceProofAsync(
            communication, message.InternetMessageId, ct);

        // #5023: the shared after-create step (as in CommunicationService), for a row this call created. It never throws.
        if (!created.WasDuplicate && _restamp is not null)
        {
            await _restamp.RestampAfterCreateAsync(
                "sprk_communication", created.Id, communication.Attributes.Keys.ToArray(), _logger, "Incoming email");
        }

        return created;
    }

    /// <summary>
    /// Extracts bounded plain text from the message's attachments and returns the envelope with
    /// <see cref="NormalizedMessage.AttachmentText"/> populated (Phase 2 match signal). Best-effort/non-fatal:
    /// any failure returns the envelope unchanged (subject/body-only match surface). Bounded by
    /// <see cref="AttachmentMatchOptions"/> (attachment count, per-attachment size, total chars) to contain
    /// inbound-path cost. Runs independently of the SPE-upload path (Step 5) and of AutoCreateRecords —
    /// matching should work even when document records are not created. A failure is said on the envelope
    /// (<see cref="NormalizedMessage.MatchSurfaceIncomplete"/>).
    /// </summary>
    internal async Task<NormalizedMessage> AddAttachmentTextAsync(
        NormalizedMessage envelope, Message message, string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        if (message.HasAttachments != true)
            return envelope;
        if (!_attachmentMatchOptions.Enabled || !ListsEveryAttachment(message))
            envelope = envelope with { MatchSurfaceIncomplete = true };
        if (!_attachmentMatchOptions.Enabled || message.Attachments is not { Count: > 0 })
            return envelope;

        try
        {
            var fileAttachments = await ResolveFileAttachmentsWithContentAsync(
                message.Attachments, mailboxEmail, graphMessageId, ct);
            // A listed file that came without its content is not read.
            if (fileAttachments.Count(HasReadableText) < message.Attachments.OfType<FileAttachment>().Count(a => a.Size != 0 && HasReadableText(a)))
                envelope = envelope with { MatchSurfaceIncomplete = true };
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
                if (!HasReadableText(attachment)) continue;

                var fileName = attachment.Name ?? string.Empty;

                try
                {
                    using var stream = new MemoryStream(bytes);
                    var result = await _textExtractor.ExtractAsync(stream, fileName, ct);
                    if (!result.Success)
                    {
                        envelope = envelope with { MatchSurfaceIncomplete = true };
                    }
                    else if (!string.IsNullOrWhiteSpace(result.Text))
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
                    envelope = envelope with { MatchSurfaceIncomplete = true };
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
            return envelope with { MatchSurfaceIncomplete = true };
        }

        bool HasReadableText(FileAttachment attachment) =>
            attachment.IsInline != true && Path.GetExtension(attachment.Name) is { Length: > 0 } ext && _textExtractor.IsSupported(ext);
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
            if (!ListsEveryAttachment(message) || files.Any(f => f.ContentBytes is not { Length: > 0 }))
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
    /// #2625: whether the message as fetched lists all its attachments. Its own <c>$expand=attachments</c> can come back empty for a
    /// message that has some, and names a next page when the list is cut.
    /// </summary>
    private static bool ListsEveryAttachment(Message message) =>
        (message.HasAttachments != true || message.Attachments is { Count: > 0 })
        && message.AdditionalData?.ContainsKey("attachments@odata.nextLink") != true;

    /// <summary>#2625: the message's whole attachment list, read on its own, page by page. A page that cannot be read throws.</summary>
    private async Task<List<Attachment>> ReadAttachmentListAsync(string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        var attachments = _graphClientFactory.ForApp().Users[mailboxEmail].Messages[graphMessageId].Attachments;
        var page = await attachments.GetAsync(cancellationToken: ct);
        var list = new List<Attachment>(page?.Value ?? throw NoList());
        while (page.OdataNextLink is { Length: > 0 } next)
        {
            page = await attachments.WithUrl(next).GetAsync(cancellationToken: ct);
            list.AddRange(page?.Value ?? throw NoList());
        }

        return list;

        static InvalidOperationException NoList() => new("The read of the message's attachments answered no list.");
    }

    /// <summary>What the storage step did (#2625).</summary>
    /// <param name="Refused">Files their container permanently refused (<see cref="IsPermanentContainerRefusal"/>): done, not stored.</param>
    /// <param name="Missing">The names of the files that are not stored and must be tried again. Never logged, never in an alert.</param>
    internal sealed record StoredFiles(int Refused, IReadOnlyList<string> Missing)
    {
        public bool IsComplete => Missing.Count == 0;

        public static readonly StoredFiles Complete = new(0, []);

        public StoredFiles And(StoredFiles other) => new(Refused + other.Refused, [.. Missing, .. other.Missing]);
    }

    /// <summary>
    /// Steps 5 and 6, the one storage step a first run and a resumed one both reach (#2625): every attachment and the <c>.eml</c> is
    /// stored, filtered out, permanently refused, or named in <see cref="StoredFiles.Missing"/>. Safe to repeat: a file that has its
    /// document is never uploaded or created again, and nothing in the container is overwritten.
    /// </summary>
    private async Task<StoredFiles> StoreFilesAsync(InboundMail mail, CancellationToken ct)
    {
        var (run, account, mailboxEmail, _, communicationId, verifiedServerSend, owner, _) = mail;
        var message = mail.Message;
        var graphMessageId = run.GraphMessageId;

        if (verifiedServerSend is null)
        {
            // Whether this server sent the email, with files that are already stored on their own record, is asked once, before the
            // row is created. That answer is gone: nothing is stored, and a person is told. No retry brings it back.
            _logger.LogError(
                "Inbound email {CommunicationId} is resumed without its first run's answer whether this server sent it; none of its "
                + "files are stored.", communicationId);
            await AlertAdministratorsAsync(InboundAlert.ServerSendUnknown, graphMessageId, communicationId, missingFiles: 0, ct);
            return StoredFiles.Complete;
        }

        // Ebilling-r1 task 151c-1a (D2 b): a verified server-only send (this server sent these exact files, which are already stored
        // on their own record) files no attachment document and archives no .eml (checked before step 3.6). Anything unverified is processed as before.
        if (verifiedServerSend == true)
        {
            _logger.LogInformation(
                "Verified server-only send: attachment text match, attachment documents and .eml archive skipped | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}",
                communicationId, graphMessageId);
            return StoredFiles.Complete;
        }

        var result = StoredFiles.Complete;

        // Process attachments when: account has AutoCreateRecords enabled, OR account
        // could not be resolved (default to processing rather than silently dropping).
        var shouldProcessAttachments = account is null || account.AutoCreateRecords;

        // FR-17: archiving is DEFAULT-ON, forward-only for monitored (receive-enabled) accounts.
        // The gate archives unless the account has EXPLICITLY opted out (ArchiveIncomingOptIn == false);
        // an unset flag (null) is the intended default and archives. An unresolved account (null) also
        // defaults to archiving. Decision lives in CommunicationAccount.ShouldArchiveIncoming() so the
        // default-on contract is pinned by unit test. No historical mail is backfilled (forward-only).
        var shouldArchive = account?.ShouldArchiveIncoming() ?? true;

        // #2625: both steps need the whole list (the .eml holds the attachments too). Without it neither is done, and it is not known
        // how many files are missing: each step counts as one.
        if ((shouldProcessAttachments || shouldArchive) && !ListsEveryAttachment(message))
        {
            try
            {
                message.Attachments = await ReadAttachmentListAsync(mailboxEmail, graphMessageId, ct);
            }
            catch (Exception ex) when (IsFileFailure(ex, ct))
            {
                _logger.LogWarning(
                    "The attachment list of communication {CommunicationId} could not be read ({Failure})",
                    communicationId, DescribeFailure(ex));
                return new StoredFiles(0, (shouldProcessAttachments, shouldArchive) switch
                {
                    (true, true) => [AttachmentStep, EmlStep],
                    (true, _) => [AttachmentStep],
                    _ => [EmlStep],
                });
            }

            if (message.Attachments.Count == 0)
            {
                _logger.LogInformation(
                    "Communication {CommunicationId} is marked as having attachments, but its message holds none", communicationId);
            }
        }

        // ── Step 5: Process attachments ──────────────────────────────────────────
        if (shouldProcessAttachments && message.HasAttachments == true
            && message.Attachments is { Count: > 0 })
        {
            try
            {
                var attachments = await ProcessIncomingAttachmentsAsync(
                    message.Attachments, mailboxEmail, run, communicationId, owner, ct);
                result = result.And(attachments);
            }
            catch (Exception ex) when (IsFileFailure(ex, ct))
            {
                _logger.LogWarning(
                    "Attachment processing failed | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}, {Failure}",
                    communicationId, graphMessageId, DescribeFailure(ex));
                result = result.And(new StoredFiles(
                    0, [.. message.Attachments.OfType<FileAttachment>().Select((file, index) => OwnNameOf(file, index))]));
            }
        }

        // ── Step 6: Archive .eml to SPE (if opt-in) ─────────────────
        if (shouldArchive)
        {
            await run.RenewAsync(ct);
            try
            {
                var archived = await ArchiveEmlAsync(message, mailboxEmail, communicationId, owner, ct);
                result = result.And(archived);
            }
            catch (Exception ex) when (IsFileFailure(ex, ct))
            {
                _logger.LogWarning(
                    "EML archival failed | CommunicationId: {CommunicationId}, GraphMessageId: {GraphMessageId}, {Failure}",
                    communicationId, graphMessageId, DescribeFailure(ex));
                result = result.And(new StoredFiles(0, [EmlStep]));
            }
        }
        else
        {
            _logger.LogInformation(
                "EML archival skipped: ArchiveIncomingOptIn is disabled for account {Mailbox} | " +
                "CommunicationId: {CommunicationId}",
                mailboxEmail, communicationId);
        }

        return result;
    }

    /// <summary>A failure of one file leaves that file missing; a stop of the host and a lock another run holds end the run.</summary>
    private static bool IsFileFailure(Exception ex, CancellationToken ct) =>
        ex is not InboundEmailUnfinishedException && !IsStopping(ex, ct);

    /// <summary>The steps a file's fixed row ids and markers are derived with.</summary>
    private const string AttachmentStep = "attachment";
    private const string AttachmentRowStep = "attachment-row";
    private const string FilteredStep = "attachment-filtered";
    private const string EmlStep = "eml";

    /// <summary>How long a path conflict waits for the document of the run that took the path.</summary>
    private const int ConflictTries = 3;
    private static readonly TimeSpan ConflictPause = TimeSpan.FromSeconds(1);

    /// <summary>The name an attachment came with; without one, its place in the email's list.</summary>
    private static string OwnNameOf(FileAttachment attachment, int index) => attachment.Name ?? $"attachment_{index + 1}";

    /// <summary>The names of the attachment at the same place in the list. <paramref name="StoredName"/> is <see langword="null"/> when the
    /// file is filtered out.</summary>
    private sealed record PlannedAttachment(string FileName, string? StoredName, string DocumentName);

    /// <summary>
    /// #2625: the names the email's attachments are stored under, decided over the whole list, so every run gives a file the same name
    /// and with it the same row ids. A filtered file takes no name.
    /// </summary>
    private static List<PlannedAttachment> PlanAttachments(IReadOnlyList<FileAttachment> attachments, Func<int, bool> isFiltered)
    {
        // Task 145 (D2): the names already taken under this communication's id, so two attachments of one email that share a name
        // are stored apart (SpeUploadPath.UniqueFileName, the outbound archive's rule). The caller's order is the same on every run, so
        // a retry of this message writes the same names again.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Task 146: how many of the email's attachments carry each own name (case-insensitive, as the stored names are kept
        // apart), so a repeated name's document carries its stored file's " (n)" and a name that occurs once keeps its own.
        var ownNameCounts = attachments
            .Where(a => !string.IsNullOrEmpty(a.Name))
            .GroupBy(a => a.Name!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var plan = new List<PlannedAttachment>(attachments.Count);
        for (var index = 0; index < attachments.Count; index++)
        {
            var fileName = OwnNameOf(attachments[index], index);
            if (isFiltered(index))
            {
                plan.Add(new PlannedAttachment(fileName, StoredName: null, fileName));
                continue;
            }

            // Task 145 (D2): two different attachments of one email with the same name used to share this path, so the second
            // replaced the first. A repeated name now gets " (n)" (a name that occurs once keeps exactly this path).
            var storedName = SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(fileName), usedNames);
            // Task 146 (owner 2026-11-30): the second document of a repeated name is "exhibit1 (2).pdf" — its stored file's
            // " (n)" on the attachment's own name. sprk_filename and the attachment record keep the own name.
            // Review F1-b: a suffixed name past the 200-character column is not written (truncating would cut the suffix).
            var documentName = SpeUploadPath.AttachmentDocumentName(
                fileName, storedName, ownNameCounts.TryGetValue(fileName, out var occurrences) && occurrences > 1, maxLength: 200);
            plan.Add(new PlannedAttachment(fileName, storedName, documentName));
        }

        return plan;
    }

    /// <summary>
    /// Whether the attachment is filtered out (a signature image etc., <see cref="IEmailAttachmentProcessor.ShouldFilterAttachment"/>).
    /// The filter reads the size: an attachment listed without its content is fetched when the size decides.
    /// <see langword="null"/>: its size is needed and could not be read.
    /// </summary>
    private async Task<bool?> IsFilteredAsync(
        IEmailAttachmentProcessor filter, FileAttachment attachment, string fileName, string mailboxEmail, string graphMessageId,
        CancellationToken ct)
    {
        var contentType = attachment.ContentType ?? "application/octet-stream";
        if (attachment.ContentBytes is { Length: > 0 } listed)
        {
            return filter.ShouldFilterAttachment(fileName, listed.Length, contentType);
        }

        var whenSmallest = filter.ShouldFilterAttachment(fileName, 0, contentType);
        if (whenSmallest == filter.ShouldFilterAttachment(fileName, long.MaxValue, contentType))
        {
            return whenSmallest;
        }

        try
        {
            attachment.ContentBytes = await FetchAttachmentContentAsync(attachment, mailboxEmail, graphMessageId, ct);
            return filter.ShouldFilterAttachment(fileName, attachment.ContentBytes.Length, contentType);
        }
        catch (Exception ex) when (IsFileFailure(ex, ct))
        {
            _logger.LogWarning(
                "The size of an attachment could not be read, so whether it is filtered out is not known | GraphMessageId: {GraphMessageId}, {Failure}",
                graphMessageId, DescribeFailure(ex));
            return null;
        }
    }

    /// <summary>
    /// The bytes of one attachment, fetched on its own: the message's own <c>$expand=attachments</c> often lists an attachment without
    /// its content (size-dependent Graph behaviour). An empty answer is a file of really 0 bytes; no answer throws.
    /// </summary>
    private async Task<byte[]> FetchAttachmentContentAsync(
        FileAttachment attachment, string mailboxEmail, string graphMessageId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(attachment.Id))
        {
            throw new InvalidOperationException("The attachment is listed without content and without an id to fetch it by.");
        }

        var fetched = await _graphClientFactory.ForApp().Users[mailboxEmail].Messages[graphMessageId]
            .Attachments[attachment.Id].GetAsync(cancellationToken: ct) as FileAttachment;
        return fetched?.ContentBytes
            ?? (fetched?.Size == 0 ? [] : throw new InvalidOperationException("The attachment was returned without its content."));
    }

    /// <summary>
    /// Stores the message's file attachments: uploads each and creates its <c>sprk_document</c> and <c>sprk_communicationattachment</c>
    /// rows. Internal (not private) so the test assembly runs the real loop (InternalsVisibleTo), as task 145's same-name test does.
    /// </summary>
    /// <remarks>#2625, per file: the marker; the document by its fixed id; the container of the email's present filing; the item at the
    /// planned path; the upload; the rows. One file's failure leaves that file missing and the others stored.</remarks>
    internal async Task<StoredFiles> ProcessIncomingAttachmentsAsync(
        IList<Attachment> graphAttachments, string mailboxEmail, InboundRun run,
        Guid communicationId, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner, CancellationToken ct)
    {
        var graphMessageId = run.GraphMessageId;
        // The order feeds the stored names, so it is the same on every run, whichever read the list came from (#2625).
        var fileAttachments = graphAttachments.OfType<FileAttachment>().OrderBy(file => file.Id, StringComparer.Ordinal).ToList();

        if (graphAttachments.Count > fileAttachments.Count)
        {
            _logger.LogInformation(
                "{Count} attached email(s) or link(s) of communication {CommunicationId} are not stored: only files are",
                graphAttachments.Count - fileAttachments.Count, communicationId);
        }

        if (fileAttachments.Count == 0)
        {
            _logger.LogDebug(
                "No file attachments to process for communication {CommunicationId}",
                communicationId);
            return StoredFiles.Complete;
        }

        _logger.LogInformation(
            "Processing {Count} file attachments for incoming communication {CommunicationId}",
            fileAttachments.Count, communicationId);

        // Which files are filtered out, then the plan. A file whose filter answer is not known is planned both ways, and only the
        // files whose names are the same either way are stored in this run.
        var filtered = new bool?[fileAttachments.Count];
        using (var filterScope = _scopeFactory.CreateScope())
        {
            var attachmentProcessor = filterScope.ServiceProvider.GetRequiredService<IEmailAttachmentProcessor>();
            for (var index = 0; index < fileAttachments.Count; index++)
            {
                var ownName = OwnNameOf(fileAttachments[index], index);
                var filteredMarker = InboundRun.FileMarker(communicationId, InboundRun.FileKey(FilteredStep, $"{index}:{ownName}"));
                if (await run.HasAsync(filteredMarker, ct))
                {
                    filtered[index] = true;
                    continue;
                }

                filtered[index] = await IsFilteredAsync(
                    attachmentProcessor, fileAttachments[index], ownName, mailboxEmail, graphMessageId, ct);
                if (filtered[index] == true)
                {
                    await run.MarkAsync(filteredMarker);
                }
            }
        }

        var plan = PlanAttachments(fileAttachments, index => filtered[index] == true);
        var otherPlan = PlanAttachments(fileAttachments, index => filtered[index] != false);

        var (storedCount, refusedCount) = (0, 0);
        var missing = new List<string>();

        for (var index = 0; index < plan.Count; index++)
        {
            var attachment = fileAttachments[index];
            var (fileName, storedName, documentName) = plan[index];
            if (storedName is null)
            {
                continue; // filtered out
            }

            if (otherPlan[index].StoredName != storedName)
            {
                missing.Add(fileName);
                continue;
            }

            await run.RenewAsync(ct);
            try
            {
                var fileKey = InboundRun.FileKey(AttachmentStep, storedName);
                var fileMarker = InboundRun.FileMarker(communicationId, fileKey);
                if (await run.HasAsync(fileMarker, ct))
                {
                    storedCount++;
                    continue;
                }

                // 1. The document. Its row, wherever its file is now, means stored: nothing is uploaded or created again.
                var documentId = InboundRun.RowIdFor(communicationId, AttachmentStep, storedName);
                var attachmentRowId = InboundRun.RowIdFor(communicationId, AttachmentRowStep, storedName);
                var stored = await FindStoredFileAsync(documentId, communicationId, ct);
                if (stored is null
                    && (await RetrieveIfPresentAsync("sprk_communicationattachment", attachmentRowId, ["sprk_document"], ct))
                        ?.GetAttributeValue<EntityReference>("sprk_document") is not null)
                {
                    // The on-demand archive made this file's document, with an id of its own.
                    await run.MarkAsync(fileMarker);
                    storedCount++;
                    continue;
                }

                // A fresh scope per file: the container is the one of the email's filing at this moment (the resolver remembers its reads).
                using var scope = _scopeFactory.CreateScope();
                if (stored is null)
                {
                    var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();

                    // unified-access-control-r2 task 075, STRATEGY 2. The archive container is no longer read straight
                    // from config: if this communication regards a SECURE record, its attachments belong in that record's
                    // own container, and if that container is missing they are not written anywhere at all. Reading
                    // _options.ArchiveContainerId directly here is what put secure attachments in the shared archive.
                    var driveId = await ResolveContainerForContentAsync(
                        scope, communicationId, "attachment processing", ct);
                    if (string.IsNullOrWhiteSpace(driveId))
                    {
                        refusedCount++;
                        continue;
                    }

                    // Upload attachment to SPE — FLAT, in the container root, with the communication id folded
                    // into the FILENAME. The old "/communications/{id}/attachments/{name}" path implicitly
                    // minted three folder levels (Graph creates every segment of an upload path in SPE), but
                    // the {id} segment was also the ONLY thing stopping two emails' identically-named
                    // attachments — image001.png is the canonical case — from sharing one path. Uniqueness
                    // therefore has to survive the flattening, so it moves into the name (as in
                    // UploadFinalizationWorker's attachment upload).
                    // SANITIZED 2026-08-29: `fileName` is `attachment.Name` off a Graph message — an
                    // ATTACKER-INFLUENCED value, since anyone who can send this mailbox an email chooses it. A
                    // '/' in an attachment name would make Graph create that folder inside the container, so an
                    // inbound email could mint folders in a customer's SPE container by naming an attachment
                    // "a/b.pdf". Folding the id in front does not protect it.
                    var spePath = $"{communicationId:N}_{SpeUploadPath.SanitizeFileName(storedName)}"; // re-sanitizing is a no-op; the flat-path guard reads it here

                    // 2. The item an earlier run uploaded and gave no row.
                    var found = await FindUploadedItemAsync(speFileStore, scope, communicationId, driveId, spePath, ct);
                    var itemId = found.ItemId;
                    Guid? attachmentDocumentId = found.DocumentId;

                    // 3. The upload. Never over an item that is there.
                    if (itemId is null)
                    {
                        // Kept on the attachment: the .eml this run builds afterwards holds it too.
                        var content = attachment.ContentBytes is { Length: > 0 } listed
                            ? listed
                            : attachment.ContentBytes = await FetchAttachmentContentAsync(attachment, mailboxEmail, graphMessageId, ct);
                        if (content.Length == 0)
                        {
                            _logger.LogInformation(
                                "An attachment of communication {CommunicationId} has 0 bytes; there is nothing to store", communicationId);
                            await run.MarkAsync(fileMarker);
                            continue;
                        }

                        await NoteUploadAsync(run, fileKey, driveId, communicationId, documentId, ct);
                        using var stream = new MemoryStream(content);
                        try
                        {
                            var fileHandle = await speFileStore.UploadSmallAsync(driveId, spePath, stream, ConflictBehavior.Fail, ct);
                            itemId = fileHandle?.Id
                                ?? throw new InvalidOperationException("The upload of an attachment returned no item.");
                        }
                        catch (SpaarkeStorageException ex) when (ex.StatusCode == 409)
                        {
                            stored = await WaitForStoredFileAsync(documentId, communicationId, ct)
                                ?? throw new InvalidOperationException("Another run is storing the attachment.", ex);
                        }
                    }

                    // 4. The document, once, with the owner and the filing the email has now.
                    if (stored is null && attachmentDocumentId is null)
                    {
                        owner = await PresentOwnerAsync(communicationId, owner, ct);
                        await EnsureContainerUnchangedAsync(communicationId, driveId, "attachment processing", ct);

                        // Create sprk_document record for the attachment (mirrors outbound pattern)
                        var attachmentDoc = new DataverseEntity("sprk_document")
                        {
                            Id = documentId,
                            ["sprk_documentname"] = TruncateTo(documentName, 200),
                            ["sprk_filename"] = fileName, // AI analyzer reads this for file type detection
                            ["sprk_documenttype"] = new OptionSetValue(100000006), // Email
                            ["sprk_sourcetype"] = new OptionSetValue(659490004), // Email Attachment
                            ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
                            ["sprk_graphitemid"] = itemId,
                            [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn] = itemId, // Task 171 round 72 (F4): the field-secured copy the pointer check compares — same write, same value.
                            ["sprk_graphdriveid"] = driveId,
                        };
                        ApplyOwner(attachmentDoc, owner); // task 146 — owned like its communication (kept when it is not filed below)

                        // Task 158 round 4b: created through the round-4a helper, filed like C when C is a Resolved email.
                        attachmentDocumentId = await CreateEmailDocumentAsync(scope, attachmentDoc, communicationId, ct);

                        _logger.LogInformation(
                            "Created sprk_document for inbound attachment | DocumentId: {DocumentId}, CommunicationId: {CommunicationId}",
                            attachmentDocumentId, communicationId);
                    }

                    stored ??= new StoredFile(attachmentDocumentId!.Value, driveId, itemId!);
                }

                // 5. The attachment row and the enqueues (best-effort), then the marker that says the file needs nothing more.
                await EnsureAttachmentRowAsync(attachmentRowId, stored, fileName, communicationId, owner, ct);
                await EnqueueDocumentAnalysisAsync(stored.DocumentId, communicationId, ct);
                if (stored.ItemId is not null && stored.DriveId is not null)
                {
                    await EnqueueRagIndexingAsync(stored.DriveId, stored.ItemId, stored.DocumentId, fileName, communicationId, ct);
                }

                ct.ThrowIfCancellationRequested(); // the enqueues swallow a stop; the next run then repeats them
                await run.MarkAsync(fileMarker);
                storedCount++;
            }
            catch (Exception ex) when (IsFileFailure(ex, ct))
            {
                missing.Add(fileName);
                _logger.LogWarning(
                    "An attachment of communication {CommunicationId} could not be stored ({Failure}); the others go on",
                    communicationId, DescribeFailure(ex));
            }
        }

        _logger.LogInformation(
            "Attachment processing complete for communication {CommunicationId}: " +
            "{Stored} stored, {Refused} refused by the container, {Missing} missing, of {Total}",
            communicationId, storedCount, refusedCount, missing.Count, fileAttachments.Count);
        return new StoredFiles(refusedCount, missing);
    }

    /// <summary>A stored file: its document and where the document says the file is.</summary>
    private sealed record StoredFile(Guid DocumentId, string? DriveId, string? ItemId);

    /// <summary>A row by its id; <see langword="null"/> only for a real "does not exist" answer. Any other fault throws.</summary>
    private async Task<DataverseEntity?> RetrieveIfPresentAsync(string table, Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _genericEntityService.RetrieveAsync(table, id, columns, ct)
                ?? throw new InvalidOperationException($"The read of a {table} row answered nothing.");
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// #2625: the document a file's fixed id names, or <see langword="null"/> when there is none. It counts only when it belongs to this
    /// email: it is related to it, or an attachment row of the email names it. A row of anything else under that id throws.
    /// </summary>
    private async Task<StoredFile?> FindStoredFileAsync(Guid documentId, Guid communicationId, CancellationToken ct)
    {
        var document = await RetrieveIfPresentAsync(
            "sprk_document", documentId, ["sprk_relatedcommunication", "sprk_graphitemid", "sprk_graphdriveid"], ct);
        if (document is null)
        {
            return null;
        }

        if (document.GetAttributeValue<EntityReference>("sprk_relatedcommunication")?.Id != communicationId
            && !(await AttachmentRowsAsync(communicationId, documentId, ct)).Any())
        {
            throw new InvalidOperationException("The file's document id names a document of something else.");
        }

        return new StoredFile(
            documentId, document.GetAttributeValue<string>("sprk_graphdriveid"), document.GetAttributeValue<string>("sprk_graphitemid"));
    }

    /// <summary>After a path conflict: the other run's document, when it appears within a short wait.</summary>
    private async Task<StoredFile?> WaitForStoredFileAsync(Guid documentId, Guid communicationId, CancellationToken ct)
    {
        for (var attempt = 0; attempt < ConflictTries; attempt++)
        {
            await Task.Delay(ConflictPause, ct);
            if (await FindStoredFileAsync(documentId, communicationId, ct) is { } stored)
            {
                return stored;
            }
        }

        return null;
    }

    /// <summary>
    /// #2625: the item at the file's planned path, or none (Graph's 404 only; every other answer throws). An item without a row is taken
    /// only after both checks of the on-demand archive: it is one the archive wrote for this email
    /// (<see cref="RecordContainerResolver.CommunicationAttachmentItemRefusalAsync"/>), and no document names it already
    /// (<see cref="CommunicationService.ItemAlreadyBoundAsync"/>; this email's own unlinked document is returned to be linked).
    /// </summary>
    private async Task<(string? ItemId, Guid? DocumentId)> FindUploadedItemAsync(
        SpeFileStore speFileStore, IServiceScope scope, Guid communicationId, string driveId, string path, CancellationToken ct)
    {
        var item = await speFileStore.GetDriveItemByPathAsync(driveId, path, ct);
        if (item is null)
        {
            return (null, null);
        }

        var verifier = scope.ServiceProvider.GetRequiredService<RecordContainerResolver>();
        var containers = await verifier.DeriveCommunicationContainersAsync(communicationId, ct);
        var refusal = await verifier.CommunicationAttachmentItemRefusalAsync(communicationId, containers, driveId, item.Id, ct);
        Guid? documentId = null;
        if (refusal is null)
        {
            var linkedDocuments = (await AttachmentRowsAsync(communicationId, documentId: null, ct))
                .Select(row => row.GetAttributeValue<EntityReference>("sprk_document")?.Id)
                .OfType<Guid>()
                .ToHashSet();
            (refusal, documentId) = await CommunicationService.ItemAlreadyBoundAsync(
                _genericEntityService, _logger, communicationId, item.Id, linkedDocuments, ct);
        }

        if (refusal is not null)
        {
            _logger.LogWarning(
                "An item at the planned path of a file of communication {CommunicationId} is not taken: {Reason} | Drive: {DriveId}, Item: {ItemId}",
                communicationId, refusal, driveId, item.Id);
            throw new InvalidOperationException("The item at the file's path is not one this run may take.");
        }

        return (item.Id, documentId);
    }

    /// <summary>Marks that an upload is begun, before it (#2625). When the file was begun in another container, its bytes may still be
    /// there without a row: logged with the ids.</summary>
    private async Task NoteUploadAsync(
        InboundRun run, string fileKey, string driveId, Guid communicationId, Guid documentId, CancellationToken ct)
    {
        var (anywhere, here) = (
            InboundRun.UploadMarker(communicationId, fileKey), InboundRun.UploadMarker(communicationId, fileKey, driveId));
        if (await run.HasAsync(anywhere, ct) && !await run.HasAsync(here, ct))
        {
            _logger.LogWarning(
                "A file of communication {CommunicationId} (document id {DocumentId}) was begun in another container before the email "
                + "was refiled; bytes without a row may remain there. It is stored in drive {DriveId} now.",
                communicationId, documentId, driveId);
        }

        await run.MarkAsync(anywhere);
        await run.MarkAsync(here);
    }

    /// <summary>The email's attachment rows; with <paramref name="documentId"/>, those that name that document.</summary>
    private async Task<IEnumerable<DataverseEntity>> AttachmentRowsAsync(Guid communicationId, Guid? documentId, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_communicationattachment") { ColumnSet = new ColumnSet("sprk_document") };
        query.Criteria.AddCondition("sprk_communication", ConditionOperator.Equal, communicationId);
        if (documentId is { } id)
        {
            query.Criteria.AddCondition("sprk_document", ConditionOperator.Equal, id);
        }

        return (await _genericEntityService.RetrieveMultipleAsync(query, ct)).Entities;
    }

    /// <summary>
    /// #2625: the attachment row of a stored file. Looked up by its document, never by the item id (a refile moves the file to a new
    /// item). A missing row is created with its fixed id and the owner the email has now.
    /// </summary>
    private async Task EnsureAttachmentRowAsync(
        Guid attachmentRowId, StoredFile stored, string fileName, Guid communicationId, RecordOwnerResolution owner,
        CancellationToken ct)
    {
        if ((await AttachmentRowsAsync(communicationId, stored.DocumentId, ct)).Any())
        {
            return;
        }

        if (await RetrieveIfPresentAsync("sprk_communicationattachment", attachmentRowId, ["sprk_document"], ct) is { } unlinked)
        {
            if (unlinked.GetAttributeValue<EntityReference>("sprk_document") is not null)
            {
                throw new InvalidOperationException("The file's attachment row names another document.");
            }

            await _genericEntityService.UpdateAsync(
                "sprk_communicationattachment", attachmentRowId,
                new Dictionary<string, object> { ["sprk_document"] = new EntityReference("sprk_document", stored.DocumentId) }, ct);
            return;
        }

        owner = await PresentOwnerAsync(communicationId, owner, ct);
        var attachmentRecord = new DataverseEntity("sprk_communicationattachment")
        {
            Id = attachmentRowId,
            ["sprk_name"] = TruncateTo(fileName, 200),
            ["sprk_communication"] = new EntityReference("sprk_communication", communicationId),
            ["sprk_attachmenttype"] = new OptionSetValue(100000000), // File
            ["sprk_document"] = new EntityReference("sprk_document", stored.DocumentId),
        };
        if (stored.ItemId is not null)
        {
            attachmentRecord["sprk_graphitemid"] = stored.ItemId;
            attachmentRecord["sprk_graphdriveid"] = stored.DriveId;
        }

        ApplyOwner(attachmentRecord, owner); // task 146 — owned like its communication
        await _genericEntityService.CreateAsync(attachmentRecord, ct);
    }

    /// <summary>
    /// #2625: whether the server already archived this email's <c>.eml</c> (the on-demand archive, or an earlier run). Its stored name
    /// starts with the communication's id; an archive a person saved does not, and does not count. Nor does one whose file is gone: it
    /// archives nothing. An archive whose stored name cannot be read throws: it is not known whose it is.
    /// </summary>
    private async Task<bool> HasServerArchiveAsync(SpeFileStore speFileStore, Guid communicationId, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_document") { ColumnSet = new ColumnSet("sprk_graphitemid", "sprk_graphdriveid") };
        query.Criteria.AddCondition("sprk_relatedcommunication", ConditionOperator.Equal, communicationId);
        query.Criteria.AddCondition("sprk_isemailarchive", ConditionOperator.Equal, true);

        foreach (var archive in (await _genericEntityService.RetrieveMultipleAsync(query, ct)).Entities)
        {
            var driveId = archive.GetAttributeValue<string>("sprk_graphdriveid");
            var itemId = archive.GetAttributeValue<string>("sprk_graphitemid");
            if (string.IsNullOrWhiteSpace(driveId) || string.IsNullOrWhiteSpace(itemId))
            {
                continue; // it names no file, so it archives nothing
            }

            // Null is Graph's "no such item"; every other answer throws.
            if (await speFileStore.GetItemCreatorAsync(driveId.Trim(), itemId.Trim(), ct) is { } item
                && RecordContainerResolver.IsArchiveItemNameFor(item.Name, communicationId))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// unified-access-control-r2 task 075, STRATEGY 2 — decide where this communication's content belongs,
    /// instead of reading <c>Communication:ArchiveContainerId</c> directly.
    ///
    /// <para>Returns the container to write into, or <c>null</c> meaning <b>permanently refused: write nothing anywhere</b>. The
    /// caller MUST treat null as "skip and count", never as "use the archive container". Every other failure throws.</para>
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
                // #2625: no refusal, so the files are missing, not done: the run stays unfinished and is retried.
                _logger.LogError(
                    "No SPE container resolved (ArchiveContainerId not configured and no secure regarding); "
                    + "{Operation} for {CommunicationId} has nowhere to store to",
                    operation, communicationId);
                throw new InvalidOperationException("No storage container is configured for inbound email.");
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
    /// #2625: just before a document is created over an item in <paramref name="driveId"/>: the email's container is still that one. When
    /// the email was refiled since the container was chosen, no document is created: the file counts as missing and the next run stores
    /// it in the container of the present filing. A scope of its own, because the resolver remembers its reads.
    /// </summary>
    private async Task EnsureContainerUnchangedAsync(Guid communicationId, string driveId, string operation, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        if (!string.Equals(
                await ResolveContainerForContentAsync(scope, communicationId, operation, ct), driveId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The email was refiled to another container while its file was being stored.");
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
    /// succeeds once that lands (otherwise the reconciliation job repairs it, unless its table is held back there).</para>
    ///
    /// <para><c>container_ancestor_unverifiable</c> that carries a failed read (task 172) is TRANSIENT too: nothing was decided.</para>
    /// </remarks>
    internal static bool IsPermanentContainerRefusal(Infrastructure.Exceptions.SdapProblemException ex)
        => !Infrastructure.Dataverse.RecordContainerResolver.IsReadFault(ex)
           && (ex.Code is "secure_record_container_missing"
               or "communication_secure_container_ambiguous"
               or Infrastructure.Dataverse.RecordContainerResolver.AncestorAmbiguousCode
               or Infrastructure.Dataverse.RecordContainerResolver.AncestorUnverifiableCode
               // spaarke-ip-module-r1 task 032c: filed under a SECURE IP family or right, which has no container until option 2b;
               // no retry changes that. (A family with no readable business unit, or a right naming no single family, is
               // container_ancestor_unresolved at 409, below.)
               or Infrastructure.Dataverse.RecordContainerResolver.IpSecureFamilyNotSupportedCode
           || (ex.Code == Infrastructure.Dataverse.RecordContainerResolver.AncestorUnresolvedCode
               && ex.StatusCode == 409));

    /// <summary>
    /// Archives the incoming email as a .eml file in SPE and creates a sprk_document record.
    /// Follows the same pattern as CommunicationService.ArchiveToSpeAsync.
    /// </summary>
    /// <remarks>#2625: the checks of an attachment, in the same order, under the on-demand archive's lock (a held lock throws; the job is
    /// retried). The markers are keyed on the id of <paramref name="message"/>, which the run sets to the Graph id it
    /// was asked for.</remarks>
    internal async Task<StoredFiles> ArchiveEmlAsync(
        Message message, string mailboxEmail, Guid communicationId,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution owner, CancellationToken ct)
    {
        // SpeFileStore + CommunicationContainerResolver are Scoped — resolve per-operation from a scope (R4).
        using var scope = _scopeFactory.CreateScope();
        var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();
        var run = new InboundRun(
            message.Id is null ? null : scope.ServiceProvider.GetService<IIdempotencyService>(), message.Id ?? string.Empty,
            jobId: Guid.Empty, _logger);

        // Use GraphMessageToEmlConverter for proper RFC 2822 .eml with preserved headers
        // (InternetMessageId, In-Reply-To, References) and inline attachments
        var emlResult = _emlConverter.ConvertToEml(message);
        var storedName = SpeUploadPath.SanitizeFileName(emlResult.FileName);
        var fileKey = InboundRun.FileKey(EmlStep, storedName);
        var fileMarker = InboundRun.FileMarker(communicationId, fileKey);
        if (await run.HasAsync(fileMarker, ct))
        {
            return StoredFiles.Complete;
        }

        await using var archiveLock = await CommunicationService.AcquireArchiveLockAsync(
            _scopeFactory, _logger, communicationId, owner: null, ct);

        // FLAT container root, communication id folded into the filename — same reasoning as the
        // attachment leg above: the folder segments were minted implicitly by Graph on every upload, and
        // the {id} segment was carrying the uniqueness.
        // SANITIZED 2026-08-29 (defence in depth): the name comes from GraphMessageToEmlConverter, which
        // derives it from the SENDER-CONTROLLED subject line. That converter now sanitizes through the same
        // SpeUploadPath helper, but this site does not get to assume its supplier did.
        var spePath = $"{communicationId:N}_{SpeUploadPath.SanitizeFileName(emlResult.FileName)}";

        var fixedDocumentId = InboundRun.RowIdFor(communicationId, EmlStep, storedName);
        var stored = await FindStoredFileAsync(fixedDocumentId, communicationId, ct);
        if (stored is null)
        {
            if (await HasServerArchiveAsync(speFileStore, communicationId, ct))
            {
                _logger.LogInformation("The .eml of communication {CommunicationId} is archived already", communicationId);
                await run.MarkAsync(fileMarker);
                return StoredFiles.Complete;
            }

            // unified-access-control-r2 task 075, STRATEGY 2. A .eml is the FULL message body — for a secure
            // matter it is at least as disclosing as any attachment, and it was previously archived to the
            // shared container unconditionally.
            var driveId = await ResolveContainerForContentAsync(
                scope, communicationId, ".eml archival", ct);

            if (string.IsNullOrWhiteSpace(driveId))
            {
                return new StoredFiles(1, []);
            }

            var (itemId, boundDocumentId) = await FindUploadedItemAsync(speFileStore, scope, communicationId, driveId, spePath, ct);
            if (boundDocumentId is not null)
            {
                throw new InvalidOperationException("The item at the .eml's path is the file of an attachment.");
            }

            if (itemId is null)
            {
                // The archive is made once, so it is made whole: an attachment still without its content (filtered out, stored by an
                // earlier run, or not readable just now) is fetched, and one that cannot be fetched leaves the .eml for the next run.
                var withoutContent = (message.Attachments ?? []).OfType<FileAttachment>()
                    .Where(file => file.ContentBytes is not { Length: > 0 }).ToList();
                foreach (var file in withoutContent)
                {
                    file.ContentBytes = await FetchAttachmentContentAsync(file, mailboxEmail, run.GraphMessageId, ct);
                }

                if (withoutContent.Count > 0)
                {
                    emlResult = _emlConverter.ConvertToEml(message);
                }

                await NoteUploadAsync(run, fileKey, driveId, communicationId, fixedDocumentId, ct);
                using var emlStream = new MemoryStream(emlResult.Content);
                try
                {
                    var fileHandle = await speFileStore.UploadSmallAsync(driveId, spePath, emlStream, ConflictBehavior.Fail, ct);
                    itemId = fileHandle?.Id ?? throw new InvalidOperationException("The upload of the .eml returned no item.");
                    _logger.LogInformation(
                        "Archived incoming communication .eml to SPE | CommunicationId: {CommunicationId}, Item: {ItemId}",
                        communicationId, itemId);
                }
                catch (SpaarkeStorageException ex) when (ex.StatusCode == 409)
                {
                    stored = await WaitForStoredFileAsync(fixedDocumentId, communicationId, ct)
                        ?? throw new InvalidOperationException("Another run is storing the .eml.", ex);
                }
            }

            if (stored is null)
            {
                owner = await PresentOwnerAsync(communicationId, owner, ct);
                await EnsureContainerUnchangedAsync(communicationId, driveId, ".eml archival", ct);

                // Create sprk_document record linking to the archived file
                var document = ArchivedEmlDocument(message, emlResult.FileName, communicationId, itemId, driveId, owner);
                document.Id = fixedDocumentId;

                // Task 158 round 4b: created through the round-4a helper, filed like C when C is a Resolved email.
                var documentId = await CreateEmailDocumentAsync(scope, document, communicationId, ct);
                stored = new StoredFile(documentId, driveId, itemId);

                _logger.LogInformation(
                    "Created sprk_document record for archived .eml | DocumentId: {DocumentId}, " +
                    "CommunicationId: {CommunicationId}",
                    documentId, communicationId);
            }
        }

        // Enqueue AI analysis for the archived .eml (best-effort)
        await EnqueueDocumentAnalysisAsync(stored.DocumentId, communicationId, ct);

        // Enqueue RAG indexing for semantic search (best-effort)
        if (stored.ItemId is not null && stored.DriveId is not null)
        {
            await EnqueueRagIndexingAsync(stored.DriveId, stored.ItemId, stored.DocumentId, emlResult.FileName, communicationId, ct);
        }

        ct.ThrowIfCancellationRequested(); // the enqueues swallow a stop; the next run then repeats them
        await run.MarkAsync(fileMarker);
        return StoredFiles.Complete;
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
        Guid communicationId, CancellationToken ct)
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
            // The index parent is decided from the document's own row when the job runs (DocumentIndexParentResolver; a document
            // that names no record gets its email's, FR-D1 / FR-06).
            ParentEntity: null,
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
    /// Step 10: hands an email at a monitored mailbox to <see cref="Sprk.Bff.Api.Services.Intake.IntakeMailboxStep"/>, which decides whether the
    /// mailbox is an intake mailbox. Never for an email this server sent, or may have sent (task 022's return and the status emails).
    /// </summary>
    /// <param name="serverSent">Whether this server sent the email. Asked only while the door is on.</param>
    /// <param name="missingFiles">How many files of the email are not stored yet, for the alert of a door that cannot finish.</param>
    private async Task RunIntakeDoorAsync(
        InboundRun run, CommunicationAccount? account, string mailboxEmail, Message message, NormalizedMessage envelope, Guid communicationId,
        Func<Task<bool>> serverSent, int missingFiles, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        if (!IsIntakeDoorOn(scope))
        {
            return;
        }

        Sprk.Bff.Api.Services.Intake.IntakeMailboxStep? door = null;
        var address = message.From?.EmailAddress?.Address;
        // Emails without a sender have nothing in common: each is told.
        var sender = string.IsNullOrWhiteSpace(address) ? null : Sprk.Bff.Api.Services.Intake.IntakeMailboxStep.SenderHash(address);
        try
        {
            door = scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Intake.IntakeMailboxStep>();
            if (account is null)
            {
                // The lookup at the start answers "none" on a fault too. Taken as it is, the request would be lost without a trace.
                account = (await _accountService.QueryReceiveEnabledAccountsStrictAsync(ct)).FirstOrDefault(a =>
                    string.Equals(a.EmailAddress, mailboxEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    if (GuidPattern.IsMatch(mailboxEmail))
                    {
                        throw new InvalidOperationException("The email's mailbox is not known, so whether it is an intake mailbox is not known.");
                    }

                    return;
                }
            }

            if (await serverSent())
            {
                return;
            }

            if (AlertedAdministrators.Count == 0 && await door.IsIntakeMailboxAsync(account.Id, ct))
            {
                throw new InvalidOperationException("The email door needs an administrator to tell (Communication:OwnershipHoldAlertUserIds).");
            }

            var headers = (message.InternetMessageHeaders ?? []).Select(h => (h.Name ?? string.Empty, h.Value));
            var outcome = await door.RunAsync(
                new Sprk.Bff.Api.Services.Intake.IntakeMail(
                    account.Id, communicationId, message.From?.EmailAddress?.Address,
                    message.ReceivedDateTime,
                    AnsweredMessageIds: [.. new[] { envelope.InReplyTo }.Concat(envelope.References.Reverse()).OfType<string>()],
                    IsAutomatic: Sprk.Bff.Api.Services.Intake.IntakeMailboxStep.IsAutomatic(headers),
                    BegunBefore: await run.HasIntakeBegunAsync(communicationId, ct),
                    SeenInTime: await run.HasAsync(InboundRun.SeenInTime, ct),
                    async token =>
                    {
                        var files = await ReadIntakeFilesAsync(scope, run, message, mailboxEmail, token);
                        await run.MarkIntakeBegunAsync(communicationId); // before the first copy: a process can stop without another word
                        return files;
                    }), ct);
            if (outcome.NeedsAPerson)
            {
                // Final: the job completes, so this line is the floor when no administrator can be told.
                _logger.LogError("Inbound email {CommunicationId} is filed, but the email door does not take it ({Outcome}); a person must act",
                    communicationId, outcome.RecordToRepair is { } record ? $"{outcome.Outcome}: {record.Table} {record.Id:D}" : outcome.Outcome);
                await AlertIntakeRefusedAsync(
                    run.GraphMessageId, communicationId, sender, missingFiles, ct, outcome.LeftRequestId, outcome.RecordToRepair);
            }
        }
        catch (Exception ex) when (!IsStopping(ex, ct))
        {
            if (door?.IsOld(message.ReceivedDateTime) == false)
            {
                // An old email never gets it: a new mailbox hands in its whole Inbox, and one fault must not turn an old email into a request.
                await run.MarkIntakeBegunAsync(communicationId);
            }

            if (ex is Sprk.Bff.Api.Services.Intake.IntakeMailUnfinishedException
                { Outcome: Sprk.Bff.Api.Services.Intake.IntakeSubmitOutcome.ContainerRefused } refused)
            {
                throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.IntakeRefused, communicationId, missingFiles, ex)
                {
                    SenderHash = sender,
                    LeftRequestId = refused.LeftRequestId,
                };
            }

            // Names the filed email, so the next delivery goes on from it; the administrators' alert says what is missing.
            throw new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.IntakeIncomplete, communicationId, missingFiles, ex);
        }
    }

    /// <summary>
    /// The email door for an email another monitored mailbox captured first: the row is there, and this delivery is the one at the intake
    /// mailbox. The request's id comes from the row, so two intake mailboxes still give one request.
    /// </summary>
    private Task RunIntakeDoorOnCopyAsync(
        InboundRun run, CommunicationAccount? account, string mailboxEmail, Message message, Guid communicationId, CancellationToken ct) =>
        RunIntakeDoorAsync(
            run, account, mailboxEmail, message, _messageNormalizer.Normalize(message, CommunicationDirection.Incoming), communicationId,
            () => IsVerifiedServerSendAsync(message, mailboxEmail, run.GraphMessageId, ct), missingFiles: 0, ct);

    /// <summary>
    /// Whether the door may still owe this filed email its request: the door is on and nothing is known of the email's run any more. The rest
    /// of such a run is not repeated (<see cref="IsResumableAsync"/>); the door can be, because it finds what it made by its ids.
    /// </summary>
    private async Task<bool> IntakeDoorMayBeOwedAsync(InboundRun run, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        return IsIntakeDoorOn(scope) && await run.ReadStateAsync(ct) is null && !await run.HasAsync(InboundRun.DoorDone, ct);
    }

    /// <summary>
    /// The email door's switch, read before anything of the door is built. A switch that cannot be read is off: every other email is filed
    /// through here too, and none may stop because of the door.
    /// </summary>
    private bool IsIntakeDoorOn(IServiceScope scope)
    {
        try
        {
            return scope.ServiceProvider.GetService<IOptionsMonitor<Sprk.Bff.Api.Configuration.IntakePipelineOptions>>() is { } options
                && Sprk.Bff.Api.Services.Intake.IntakeMailboxStep.IsSwitchedOn(options);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The email door's switch could not be read; the door is taken as off");
            return false;
        }
    }

    /// <summary>
    /// Records that the email reached this server before it was too old for the email door, so a resubmit days later is not taken for an old
    /// Inbox. Best effort, and only while the door is on: it never holds up the filing.
    /// </summary>
    private async Task MarkSeenInTimeAsync(InboundRun run, Message message)
    {
        using var scope = _scopeFactory.CreateScope();
        if (!IsIntakeDoorOn(scope))
        {
            return;
        }

        try
        {
            if (!scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Intake.IntakeMailboxStep>().IsOld(message.ReceivedDateTime))
            {
                await run.MarkAsync(InboundRun.SeenInTime);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Whether the email is in time for the email door was not recorded ({ExceptionType})", ex.GetType().Name);
        }
    }

    private async Task<bool> IsIntakeMailboxAsync(Guid mailboxId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        return IsIntakeDoorOn(scope)
            && await scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Intake.IntakeMailboxStep>().IsIntakeMailboxAsync(mailboxId, ct);
    }

    /// <summary>
    /// Tells the administrators that the door does not take an email: once per sender and day, because anyone can send such emails without
    /// end. The email's own Error log line is written every time, and an email with files missing, or of which a part
    /// may be on a request already, or that has no sender, is always told: this can be the only word about it. A record to repair
    /// (<paramref name="recordToRepair"/>) counts apart, once per sender, record and day: another alert about the sender does not name it.
    /// </summary>
    internal async Task AlertIntakeRefusedAsync(
        string graphMessageId, Guid? communicationId, string? senderHash, int missingFiles, CancellationToken ct, Guid? leftRequestId = null,
        (string Table, Guid Id)? recordToRepair = null)
    {
        using var scope = _scopeFactory.CreateScope();
        var idempotency = scope.ServiceProvider.GetService<IIdempotencyService>();
        var told = senderHash is null ? null
            : recordToRepair is { } record ? $"comm-intake:refused:record:{record.Id:N}:{senderHash}" : $"comm-intake:refused:{senderHash}";
        if (told is not null && missingFiles == 0 && leftRequestId is null && idempotency is not null && await idempotency.IsEventProcessedAsync(told, ct))
        {
            return;
        }

        if (await AlertAdministratorsAsync(InboundAlert.IntakeRefused, graphMessageId, communicationId, missingFiles, ct, leftRequestId, recordToRepair)
            && told is not null && idempotency is not null)
        {
            await idempotency.MarkEventAsProcessedAsync(told, TimeSpan.FromDays(1), CancellationToken.None);
        }
    }

    /// <summary>The door alone, then its own end marker, so the next delivery of the email asks nothing.</summary>
    private async Task RunOwedIntakeDoorAsync(
        InboundRun run, CommunicationAccount? account, string mailboxEmail, Message message, Guid communicationId, CancellationToken ct)
    {
        await RunIntakeDoorOnCopyAsync(run, account, mailboxEmail, message, communicationId, ct);
        await run.MarkAsync(InboundRun.DoorDone);
    }

    /// <summary>
    /// The email's own files for its intake request: the same filter as the filing (<see cref="IsFilteredAsync"/>), whether or not this mailbox
    /// files attachments. A file's key is its place by name and content, which are the same in every mailbox's copy of the email; the
    /// attachment ids are not. A file that cannot be read throws: a review never starts on part of an email.
    /// </summary>
    private async Task<IReadOnlyList<Sprk.Bff.Api.Services.Intake.IntakeMailFile>> ReadIntakeFilesAsync(
        IServiceScope scope, InboundRun run, Message message, string mailboxEmail, CancellationToken ct)
    {
        if (!ListsEveryAttachment(message))
        {
            message.Attachments = await ReadAttachmentListAsync(mailboxEmail, run.GraphMessageId, ct);
        }

        // An attached email or a link to a file cannot be reviewed, and a review never starts on part of an email.
        var others = (message.Attachments ?? []).Count(a => a is not FileAttachment);
        if (others > 0)
        {
            throw new Sprk.Bff.Api.Services.Intake.IntakeMailNotTakenException(Sprk.Bff.Api.Services.Intake.IntakeMailOutcome.AttachmentNotAFile, others);
        }

        var filter = scope.ServiceProvider.GetRequiredService<IEmailAttachmentProcessor>();
        var attachments = (message.Attachments ?? []).OfType<FileAttachment>().ToList();
        var kept = new List<FileAttachment>();
        for (var index = 0; index < attachments.Count; index++)
        {
            var filtered = await IsFilteredAsync(filter, attachments[index], OwnNameOf(attachments[index], index), mailboxEmail, run.GraphMessageId, ct)
                ?? throw new InvalidOperationException("An attachment of the email could not be read for its intake request.");
            if (!filtered && attachments[index].Size != 0) // an empty file has nothing to review
            {
                kept.Add(attachments[index]);
            }
        }

        if (kept.Count > Sprk.Bff.Api.Services.Intake.IntakeMailboxStep.MaxFiles)
        {
            throw new Sprk.Bff.Api.Services.Intake.IntakeMailNotTakenException(Sprk.Bff.Api.Services.Intake.IntakeMailOutcome.TooManyFiles, kept.Count);
        }

        var files = new List<(FileAttachment File, byte[] Content, string Hash)>();
        foreach (var attachment in kept)
        {
            await run.RenewAsync(ct);
            var content = attachment.ContentBytes is { Length: > 0 } listed
                ? listed
                : attachment.ContentBytes = await FetchAttachmentContentAsync(attachment, mailboxEmail, run.GraphMessageId, ct);
            files.Add((attachment, content, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content))));
        }

        return [.. files.OrderBy(f => f.File.Name, StringComparer.Ordinal).ThenBy(f => f.Hash, StringComparer.Ordinal).Select((f, index) =>
        {
            var name = OwnNameOf(f.File, index);
            return new Sprk.Bff.Api.Services.Intake.IntakeMailFile($"{index}|{name}", new(name, f.Content, f.File.ContentType));
        })];
    }

    /// <summary>
    /// Sends an in-app notification to the matter owner when a new email is received.
    /// Retrieves the communication record to find the resolved regarding matter,
    /// then queries the matter for its owning user.
    /// </summary>
    private async Task SendEmailReceivedNotificationAsync(
        InboundRun run, Guid communicationId, Message message, CancellationToken ct)
    {
        // #2625: once per email. The marker is written just before the send: one missed notice is better than two.
        if (await run.HasAsync(InboundRun.NotifiedMarker(communicationId), ct))
        {
            return;
        }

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

        await run.MarkAsync(InboundRun.NotifiedMarker(communicationId));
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

    /// <summary>What the administrators are told about an inbound email (#2625).</summary>
    internal enum InboundAlert
    {
        /// <summary>The email is filed; files of it are not stored and no try is left.</summary>
        FilesMissing,

        /// <summary>The email is filed; a later step failed and no try is left.</summary>
        NotFinished,

        /// <summary>Whether the email has a row could not be read, to the last try: it may not be in Spaarke at all.</summary>
        MayBeAbsent,

        /// <summary>The email has no row, and nothing was written to the last try: its start could not be recorded.</summary>
        NotStarted,

        /// <summary>The email has no row: a step before the create, or the create itself, failed to the last try (#4717).</summary>
        NotCreated,

        /// <summary>The email has no row, and its message left the mailbox before it was processed (#4717).</summary>
        MessageGoneUnprocessed,

        /// <summary>The email is filed; whether its processing finished could not be read, to the last try.</summary>
        StateUnknown,

        /// <summary>The email is filed; its job was sent again too late for a run to know what is missing (#4825).</summary>
        TooOldToResume,

        /// <summary>The email is filed at an intake mailbox; its request or the request's run is not complete, to the last try.</summary>
        IntakeIncomplete,

        /// <summary>The email is filed at an intake mailbox and the door may not take it: no request, and no retry would change that.</summary>
        IntakeRefused,

        /// <summary>The email has a row; its message left the mailbox before its processing finished.</summary>
        MessageGone,

        /// <summary>The email is filed; nothing of it was stored, because it is no longer known whether this server sent it.</summary>
        ServerSendUnknown,
    }

    /// <summary>Who is told about an inbound email that needs a person.</summary>
    private List<Guid> AlertedAdministrators =>
        (_options.OwnershipHoldAlertUserIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();

    /// <summary>
    /// #2625: one in-app notification per administrator (<c>Communication:OwnershipHoldAlertUserIds</c>), once per email. Fixed wording,
    /// the count and the communication's id: never a subject, a sender, a file name or a record name. The link and the regarding only
    /// for a recipient who can read the email. Best-effort per recipient; the caller's Error log is the floor, and the only alert when
    /// no administrator is configured.
    /// </summary>
    /// <returns>Whether at least one administrator was told now.</returns>
    internal async Task<bool> AlertAdministratorsAsync(
        InboundAlert alert, string graphMessageId, Guid? communicationId, int missingFiles, CancellationToken ct, Guid? leftRequestId = null,
        (string Table, Guid Id)? recordToRepair = null)
    {
        var recipients = AlertedAdministrators;
        if (recipients.Count == 0)
        {
            _logger.LogWarning(
                "No administrators configured (Communication:OwnershipHoldAlertUserIds) for inbound email {CommunicationId}; "
                + "the Error log entry is the only alert.", communicationId);
            return false;
        }

        using var scope = _scopeFactory.CreateScope();
        var run = new InboundRun(scope.ServiceProvider.GetService<IIdempotencyService>(), graphMessageId, jobId: Guid.Empty, _logger);
        // "It may not be in Spaarke" and "it is filed, but" are two different facts about one email: each is told once.
        var marker = alert is InboundAlert.MayBeAbsent or InboundAlert.NotStarted or InboundAlert.NotCreated
                or InboundAlert.MessageGoneUnprocessed
            ? InboundRun.AlertedAbsent
            : alert is InboundAlert.IntakeRefused // a fact of its own: a later alert about missing files must still be told
            ? $"{InboundRun.AlertedMarker(communicationId)}:intake{(leftRequestId is null ? string.Empty : ":left")}"
            : alert is InboundAlert.TooOldToResume // "send it again" was told of the same email before; that this no longer helps is news
            ? $"{InboundRun.AlertedMarker(communicationId)}:too-old"
            : InboundRun.AlertedMarker(communicationId);
        if (await run.HasAsync(marker, ct))
        {
            return false;
        }

        var (title, text) = alert switch
        {
            InboundAlert.FilesMissing => (
                "Inbound email filed with missing files",
                $"An inbound email is filed, but up to {missingFiles} file(s) of it could not be stored. Resubmit its message from the "
                + "ingestion queue's dead-letter to try again."),
            InboundAlert.MayBeAbsent => (
                "Inbound email may be missing",
                "Whether an inbound email is already in Spaarke could not be read, so it was not processed and may be missing. Resubmit "
                + "its message from the ingestion queue's dead-letter."),
            InboundAlert.NotStarted => (
                "Inbound email not processed",
                "An inbound email is not in Spaarke: the start of its processing could not be recorded, so nothing was written. Resubmit "
                + "its message from the ingestion queue's dead-letter."),
            InboundAlert.NotCreated => (
                "Inbound email not processed",
                "An inbound email may not be in Spaarke: its processing failed before its record was known to exist. Resubmit its message from the "
                + "ingestion queue's dead-letter."),
            InboundAlert.MessageGoneUnprocessed => (
                "Inbound email not processed",
                "An inbound email may not be in Spaarke: its message was moved or deleted in the mailbox before it was processed. "
                + "Resubmitting it does not help."),
            InboundAlert.StateUnknown => (
                "Inbound email may be incomplete",
                "An inbound email is in Spaarke, but whether it is complete could not be read. Resubmit its message from the ingestion "
                + "queue's dead-letter to finish it."),
            InboundAlert.TooOldToResume => (
                "Inbound email may be incomplete",
                $"An inbound email is in Spaarke, but its message was sent again more than {InboundRun.MarkerRetention.Days} days later, too late "
                + "to finish it. Check the email, add by hand what is missing, then remove its message from the ingestion queue's dead-letter."),
            InboundAlert.IntakeIncomplete => (
                "Inbound email filed without its intake request",
                "An inbound email at an intake mailbox is filed, but its intake request could not be completed, so its review may not have "
                + (missingFiles > 0 ? $"started, and up to {missingFiles} file(s) of it are not stored. " : "started. ")
                + "Resubmit its message from the ingestion queue's dead-letter to finish it."),
            InboundAlert.IntakeRefused => (
                "Inbound email needs an intake request by hand",
                // At most 500 characters with the line that names the email (NotificationService.MaxBodyLength): the request first, it must not be cut.
                (leftRequestId is { } left ? $"Part of it may be on request {left:D}: withdraw what does not belong there. " : string.Empty)
                + (missingFiles > 0 ? $"Up to {missingFiles} file(s) of it are not stored. " : string.Empty)
                + (recordToRepair is { } record
                    ? $"The email is filed, but starts no review: the regarding of {record.Table} {record.Id:D} has a record type but no record. "
                    + "Complete or clear it, then create the email's request by hand if it needs one. "
                    : "The email is filed, but starts no review by itself: it may belong to a protected record, has too many files or an attachment that "
                    + "is no file, or its reply could not be accepted. Create its request by hand if it needs one. ")
                + "Further ones of this sender are told again only after a day."),
            InboundAlert.MessageGone => (
                "Inbound email not finished",
                "An inbound email is in Spaarke, but its processing did not finish: its message left the mailbox before that. Its files, "
                + "filing or thread may be missing."),
            InboundAlert.ServerSendUnknown => (
                "Inbound email filed without its files",
                "An inbound email is filed, but none of its files were stored: it is no longer known whether Spaarke sent it itself. "
                + "Save its files by hand if they are needed."),
            _ => (
                "Inbound email not finished",
                "An inbound email is filed, but its processing stopped before its end. Resubmit its message from the ingestion queue's "
                + "dead-letter to finish it."),
        };
        var body = communicationId is { } emailId ? $"{text}\nCommunication: {emailId:D}" : text;

        var probe = scope.ServiceProvider.GetService<Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
        var told = false;
        foreach (var userId in recipients)
        {
            try
            {
                var link = communicationId is { } id && probe is not null
                    && await probe.GetPrincipalRightsAppOnlyOrUnknownAsync(userId, "sprk_communications", id, ct) is { } rights
                    && rights.HasFlag(AccessRights.Read);
                await _notificationService.CreateNotificationAsync(
                    userId,
                    title: title,
                    body: body,
                    category: "error",
                    priority: AppNotificationOptions.Priority.High,
                    actionUrl: link ? CommunicationPostSendJobHandler.CommunicationFormLink(communicationId!.Value) : null,
                    regardingId: link ? communicationId : null,
                    actionTitle: link ? "Open email" : null,
                    cancellationToken: ct);
                told = true;
            }
            catch (Exception ex) when (!IsStopping(ex, ct))
            {
                _logger.LogError(
                    ex, "Could not alert administrator {UserId} about inbound email {CommunicationId}", userId, communicationId);
            }
        }

        if (told)
        {
            await run.MarkAsync(marker);
        }

        return told;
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
