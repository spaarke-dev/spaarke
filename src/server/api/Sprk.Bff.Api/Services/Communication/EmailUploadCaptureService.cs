using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// FR-B3 (email-communication-intelligence-r2 task 043): the <b>user-upload (Outlook "Save to Spaarke")</b>
/// capture entry point — the email sibling of the Graph-webhook
/// <see cref="IncomingCommunicationProcessor"/>. It routes a hand-filed email through the SAME Association
/// Engine as mailbox intake, so a saved email is <b>associated + triaged + provenance-stamped</b> and becomes
/// an intelligence-bearing <c>sprk_communication</c> — not merely a <c>sprk_document</c> archive. This resolves
/// the spec's "capture-vs-upload split" structural gap.
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-045 extension, not a fork.</b> The engine's real entry contract is the channel-neutral
/// <see cref="NormalizedMessage"/> envelope (<see cref="IncomingAssociationResolver.ResolveAsync"/> operates
/// over it, NEVER over <c>Microsoft.Graph.Message</c>). <see cref="IncomingCommunicationProcessor.ProcessAsync"/>
/// is only the Graph-webhook adapter; the ingestor seam
/// (<see cref="Channels.ICommunicationChannelIngestor"/>) is its channel-neutral peer. This service is a second peer entry: it maps the
/// upload DTO (<see cref="SaveRequest.Email"/>) → envelope ONCE at the boundary (exactly as
/// <see cref="GraphMessageNormalizer"/> does for its channel) and REUSES the same
/// shared seams — it re-implements neither the engine nor dedup.
/// </para>
/// <para>
/// <b>Dedup is structural (FR-C1 / NFR-02).</b> The <c>sprk_communication</c> is created via
/// <see cref="ICommunicationDataverseService.CreateCommunicationRaceProofAsync"/>, whose UNIQUE
/// <c>sprk_internetmessageid</c> alternate key reconciles a same-email save (already captured from a mailbox,
/// or saved by another user) to the single canonical row instead of inserting a duplicate — one dedup
/// authority, no app-level check-then-insert. The FR-C2 saver-stamp + FR-C4 archive-document→communication link
/// are handled by <see cref="Office.OfficeDocumentPersistence"/> when it creates the archive document (the
/// communication this service produces is what that path then resolves + links to).
/// </para>
/// <para>
/// <b>Best-effort / non-fatal (NFR-04).</b> Every step is guarded — a capture, association, or enrichment
/// failure MUST NOT fail the user's save. The enrichment (the AI steps) runs in a <c>CommunicationPostSend</c> job, not in the save
/// (spaarkeai-word-add-in-r1 task 165). Registered as a concrete singleton in
/// <c>AddCommunicationModule()</c> per ADR-010; all its dependencies are singletons.
/// </para>
/// </remarks>
public sealed class EmailUploadCaptureService
{
    /// <summary>What the row's subject holds when the email had none; the enrichment job reads it back as none (task 165).</summary>
    internal const string MissingSubject = "(No Subject)";

    /// <summary>What the row's sender holds when the email had none; the enrichment job reads it back as none (task 165).</summary>
    internal const string MissingSender = "unknown";

    private readonly ICommunicationDataverseService _communicationService;
    private readonly IncomingAssociationResolver _associationResolver;
    private readonly JobSubmissionService _jobs;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;
    private readonly ILogger<EmailUploadCaptureService> _logger;
    private readonly IThreadResolver? _threadResolver;
    private readonly Access.IDirectThreadAccessService? _directThreadAccess;
    private readonly IGenericEntityService? _genericEntityService;
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? _restamp;

    /// <param name="jobs">Task 165: the queue a new capture's enrichment goes to.</param>
    /// <param name="scopeFactory">Task 165: the scope the enrichment job's work runs in here when it could not be queued.</param>
    /// <param name="genericEntityService">Task 065 fix round 3: reads the resolved thread's privacy and lowers the capture's
    /// <c>sprk_isinternalonly</c> (written <c>true</c> at create). Optional like the thread seams; without it (or without a
    /// resolved thread) the capture stays internal-only, never shared by mistake.</param>
    /// <param name="threadResolver">Spaarkeai-word-add-in-r1 task 129: the captured email gets a thread through the same
    /// resolution the mailbox and send paths use — without one it never shows on its record's Messages panel, which lists
    /// threads. Optional
    /// like theirs; the host registers it unconditionally.</param>
    /// <param name="directThreadAccess">The #1629 per-message grant for the thread the join returned (the same join→grant
    /// sequence as <see cref="CommunicationService"/>).</param>
    /// <param name="restamp">#5023: the shared after-create step. Optional like the seams above; the host registers it unconditionally.</param>
    public EmailUploadCaptureService(
        ICommunicationDataverseService communicationService,
        IncomingAssociationResolver associationResolver,
        JobSubmissionService jobs,
        IServiceScopeFactory scopeFactory,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<EmailUploadCaptureService> logger,
        IThreadResolver? threadResolver = null,
        Access.IDirectThreadAccessService? directThreadAccess = null,
        IGenericEntityService? genericEntityService = null,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp? restamp = null)
    {
        _restamp = restamp;
        _genericEntityService = genericEntityService;
        _threadResolver = threadResolver;
        _directThreadAccess = directThreadAccess;
        _communicationService = communicationService;
        _associationResolver = associationResolver;
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        // unified-access-control-r2 task 146 (the word-add-in-r1 note 080 §6.6 hand-off): the captured communication
        // is owned by the records the association files it to (the named Secure team for a secure one) from its first
        // write; an unfiled capture keeps its creator (E1).
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _logger = logger;
    }

    /// <summary>
    /// Captures a user-saved EMAIL as a canonical <c>sprk_communication</c>, runs the shared association and queues the shared
    /// enrichment. No-op (returns null) for non-email saves. Best-effort/non-fatal throughout (NFR-04): any
    /// failure is swallowed + logged so the caller's save always completes. Returns the canonical communication
    /// id (new or reconciled) when a record was created/matched; null otherwise.
    /// </summary>
    public async Task<Guid?> CaptureAsync(SaveRequest request, string? userId, CancellationToken ct) =>
        (await CaptureWithOutcomeAsync(request, userId, ct))?.CommunicationId;

    /// <summary>
    /// <see cref="CaptureAsync"/>, also saying whether the email reconciled to a communication that ALREADY existed, with
    /// the association decision evaluated for this save (spaarkeai-word-add-in-r1 task 121). A reconciled row keeps its
    /// association here; the Office save decides whether that row may now be filed to the save's record
    /// (<see cref="Office.ReconciledEmailFiling"/>, owner decision 2026-10-09).
    /// </summary>
    public async Task<EmailCaptureOutcome?> CaptureWithOutcomeAsync(SaveRequest request, string? userId, CancellationToken ct)
    {
        // Only emails become intelligence-bearing communications; attachment/document saves stay archive-only.
        if (request.ContentType != SaveContentType.Email || request.Email is null)
            return null;

        try
        {
            var email = request.Email;
            var envelope = BuildEnvelope(email);
            var context = BuildContext(request.TargetEntity);

            // ── Association EVALUATED BEFORE the create (task 146): rung 0 (ExplicitReferenceRung) treats the
            //    add-in save-pane selection as the authoritative regarding (CallerSuppliedRegarding). The decision's
            //    records — and the FR-26 core-ancestor stamps derived from them — decide the OWNER, so a capture filed to
            //    a secure record is the named Secure team's from its first write.
            //
            //    r1 (verifier item 4): a failed evaluation or stamp derivation means the records — and so whether one is
            //    secure — cannot be determined. It used to capture the email UNFILED and creator-owned; now the capture is
            //    SKIPPED, this best-effort writer's refusal shape (the save proceeds as an archive, whose own owner the
            //    Office save already resolved). ──
            AssociationDecision decision;
            Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext ownershipContext;
            try
            {
                decision = await _associationResolver.EvaluateAsync(envelope, context, ct);
                ownershipContext = await _associationResolver.OwnershipContextForNewRecordAsync(decision, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Upload email capture SKIPPED for message {MessageId}: its records could not be determined, so it is "
                    + "not captured unfiled ({Code}, task 146).",
                    request.Email?.InternetMessageId, Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined);
                return null;
            }

            // Task 146 c1-r1 (owner round 13 item 9): the Office user who saved the email asked for the capture the
            // application creates.
            var owner = await _ownership.ResolveOwnerAsync(
                ownershipContext with { RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId) },
                ct);
            if (owner.IsRefused)
            {
                // Best-effort writer (NFR-04): a refusal is a SKIPPED capture — nothing is written, the save proceeds
                // as an archive (whose own owner the Office save already resolved).
                _logger.LogWarning(
                    "Upload email capture SKIPPED for message {MessageId}: no owner — {Reason} ({Code}) (task 146).",
                    email.InternetMessageId, owner.Reason, owner.RefusalCode);
                return null;
            }

            // Task 146 r2 (verifier item 9): a capture OWNED from its filing is created WITH that filing — written
            // separately and non-fatally, a failure left a secure team's email filed under nothing, which nobody can
            // see. A failure to build the filing skips the capture (this writer's refusal shape).
            Dictionary<string, object>? filingFields = null;
            if (owner.IsOwned)
            {
                try
                {
                    filingFields = await _associationResolver.BuildNewRecordFieldsAsync(decision, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(
                        ex,
                        "Upload email capture SKIPPED for message {MessageId}: its filing could not be built, so it is not "
                        + "captured owned by its records' team and filed under nothing ({Code}, task 146).",
                        email.InternetMessageId, Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.ParentUndetermined);
                    return null;
                }
            }

            // Message-level dedup (FR-C1 / NFR-02): the race-proof create keys on the UNIQUE
            // sprk_internetmessageid alternate key. A same-email save (already captured from a mailbox, or
            // saved by another user) reconciles to the canonical row (WasDuplicate=true) instead of inserting
            // a duplicate — the SINGLE dedup authority. A null/blank internet-message-id creates unguarded.
            var communication = BuildCommunicationEntity(email, envelope);
            foreach (var (field, value) in filingFields ?? new Dictionary<string, object>())
            {
                communication[field] = value;
            }

            if (owner.IsOwned)
            {
                communication["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
            }

            owner.StampCreatorOn(communication); // task 146 c1-r1 — the person who saved it

            var (communicationId, wasDuplicate) = await _communicationService
                .CreateCommunicationRaceProofAsync(communication, email.InternetMessageId, ct);

            if (wasDuplicate)
            {
                // The canonical already carries association + triage + provenance from its original capture/save.
                // Re-running them would duplicate work + could clobber the first association — short-circuit
                // exactly like the inbound path's dedup early-return (FR-C1 / NFR-02).
                _logger.LogInformation(
                    "Upload email reconciled to existing canonical communication {CommunicationId} " +
                    "(internet-message-id match); skipping re-association (single dedup authority).",
                    communicationId);
                return new EmailCaptureOutcome(communicationId, ReconciledToExisting: true, decision);
            }

            // #5023: the shared after-create step (as in CommunicationService), before the association and thread steps. It never throws.
            if (_restamp is not null)
            {
                await _restamp.RestampAfterCreateAsync(
                    "sprk_communication", communicationId, communication.Attributes.Keys.ToArray(), _logger, "Upload email capture");
            }

            // ── Association: apply the decision evaluated above to the row just created with its owner — only when it
            //    kept its creator (E1); one owned from its filing was created with it. Non-fatal — the record exists. ──
            if (filingFields is null)
            {
                try
                {
                    await _associationResolver.ApplyToNewRecordAsync(communicationId, decision, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Upload-capture association failed (non-fatal) | CommunicationId: {CommunicationId}",
                        communicationId);
                }
            }

            // ── Thread (task 129): after the association, so a new thread is anchored to the record the email is filed to —
            //    the same order as the mailbox path (IncomingCommunicationProcessor step 4.6) and the same join→grant sequence
            //    as the send path (CommunicationService). Best-effort (NFR-02/NFR-04): the record already exists. ──
            var threadId = await ResolveThreadAsync(communicationId, envelope, ct);

            // ── Internal-only (task 065 fix round 3/4, owner 2026-10-14): BuildCommunicationEntity wrote the row
            //    internal-only because its thread was unknown. Lower it only when the thread resolved and reads Open AND the
            //    parent it replies to is explicitly shareable. The parent is known only when the upload carries In-Reply-To /
            //    References (optional EmailMetadata fields; the current add-in sends none): then the SAME rule as the mailbox
            //    path applies (CommunicationInternalOnlyFloor.HasParentNotExplicitlyShareableAsync). With no headers the
            //    capture follows CommunicationInternalOnlyFloor.AddInSaveWithoutReplyHeadersIsShareable. Fail closed, non-fatal. ──
            //    Fix round 6 (K2): cancellation is caught here, as IncomingCommunicationProcessor does: the row exists, so it stays internal-only
            //    (true), a warning is logged and the capture continues to enrichment, rather than escaping to the outer catch,
            //    which would skip enrichment. ──
            if (_genericEntityService is not null && threadId is not null)
            {
                try
                {
                    var parentNotShareable = HasReplyHeaders(envelope)
                        ? await CommunicationInternalOnlyFloor.HasParentNotExplicitlyShareableAsync(
                            _communicationService, _genericEntityService, envelope, _logger, ct)
                        : !CommunicationInternalOnlyFloor.AddInSaveWithoutReplyHeadersIsShareable;
                    await CommunicationInternalOnlyFloor.LowerWhenSafeAsync(
                        _genericEntityService, communicationId, threadId, parentNotShareable, _logger, ct);
                }
                catch (OperationCanceledException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Internal-only lowering cancelled (non-fatal; the row stays internal-only) | CommunicationId: {CommunicationId}",
                        communicationId);
                }
            }

            // ── Triage/enrichment: the SAME entry point the inbound + outbound paths invoke, so upload capture
            //    is not forked, but in a job (task 165): the AI steps took about 10 s of the save. Queued last: the job reads the
            //    row, its association and its thread. No archived document id: the .eml + attachments are RAG-indexed / AI-analyzed
            //    by the Office finalization job (OfficeJobQueue.QueueUploadFinalizationAsync), so EnrichAsync's RAG/analysis steps
            //    intentionally no-op, identical to the inbound path. ──
            await QueueEnrichmentAsync(communicationId, userId);

            _logger.LogInformation(
                "Captured user-saved email as communication {CommunicationId} (association ran, enrichment handed off) | " +
                "InternetMessageId: {InternetMessageId}, User: {UserId}",
                communicationId, email.InternetMessageId, userId);

            return new EmailCaptureOutcome(communicationId, ReconciledToExisting: false, decision);
        }
        catch (Exception ex)
        {
            // NFR-04: the whole capture is best-effort — a failure MUST NOT fail the user's save.
            _logger.LogWarning(
                ex,
                "Upload email capture failed (non-fatal) for message {MessageId}; the save proceeds as an archive.",
                request.Email?.InternetMessageId);
            return null;
        }
    }

    /// <summary>
    /// Task 165: queues the enrichment of a newly captured email as a <c>CommunicationPostSend</c> job (ids and flags only, ADR-004).
    /// When the queue faults or does not answer in time, it does what the send does: one Warning, and the job's work runs here instead,
    /// under the job's own lock and markers, so a submit that still lands late does nothing. It takes no caller token (the row exists;
    /// a caller that stops waiting must not lose the enrichment) and never throws.
    /// </summary>
    private async Task QueueEnrichmentAsync(Guid communicationId, string? savedByObjectId)
    {
        var payload = new CommunicationPostSendPayload(
            communicationId, RequestedByObjectId: Guid.TryParse(savedByObjectId, out var savedBy) ? savedBy : null, Archive: false, Enrich: true, CreateThreadPrivate: false, CapturedIncoming: true);
        var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? communicationId.ToString("N");
        var job = CommunicationPostSendJobHandler.CreateJob(payload, correlationId);

        using var timeout = new CancellationTokenSource(CommunicationService.PostSendEnqueueTimeout);
        try
        {
            await _jobs.SubmitJobAsync(job, timeout.Token).WaitAsync(CommunicationService.PostSendEnqueueTimeout, CancellationToken.None);
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Upload-capture enrichment could not be queued ({ExceptionType}); running it in the save | CommunicationId: {CommunicationId}",
                ex.GetType().Name, communicationId);
        }

        try
        {
            // A new job id: it owns the processing lock, so the queued copy (if it lands) is refused while this runs. Its only delivery is
            // this one, so a fault is logged as final.
            var inline = CommunicationPostSendJobHandler.CreateJob(payload, correlationId);
            inline.DeliveryCount = JobContract.MaxDeliveryCount;
            await using var scope = _scopeFactory.CreateAsyncScope();
            await ActivatorUtilities.CreateInstance<CommunicationPostSendJobHandler>(scope.ServiceProvider)
                .ProcessAsync(inline, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Upload-capture enrichment was not queued and did not run | CommunicationId: {CommunicationId}",
                communicationId);
        }
    }

    /// <summary>
    /// Gives the captured email a thread through the shared resolution and grants it to that thread's audience (#1629: the
    /// audience the resolution fixed). The upload envelope carries reply-chain headers (In-Reply-To / References, which the
    /// email key strategy joins on) only when the client sends the optional <see cref="EmailMetadata.InReplyTo"/> /
    /// <see cref="EmailMetadata.References"/>; the current add-in sends none, so in practice a capture starts a new thread
    /// anchored to the record it is filed to. Never throws: a failure leaves the email without a thread, which the next filing reconcile resolves.
    /// </summary>
    private async Task<Guid?> ResolveThreadAsync(Guid communicationId, NormalizedMessage envelope, CancellationToken ct)
    {
        if (_threadResolver is null)
            return null;

        try
        {
            var assignment = await _threadResolver.ResolveAndAssignAsync(
                new ThreadResolutionRequest
                {
                    CommunicationId = communicationId,
                    ChannelType = CommunicationType.Email,
                    Direction = CommunicationDirection.Incoming,
                    Message = envelope,
                },
                ct);

            if (assignment is not null && _directThreadAccess is not null)
                await _directThreadAccess.GrantMessageAccessAsync(communicationId, assignment, ct);

            return assignment?.ThreadId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex, "Upload-capture thread resolution failed (non-fatal) | CommunicationId: {CommunicationId}", communicationId);
            return null;
        }
    }

    private static bool HasReplyHeaders(NormalizedMessage envelope) =>
        !string.IsNullOrWhiteSpace(envelope.InReplyTo) || envelope.References.Count > 0;

    private static IReadOnlyList<string> SplitReferences(string? references) =>
        string.IsNullOrWhiteSpace(references)
            ? Array.Empty<string>()
            : references.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Maps the upload DTO (<see cref="EmailMetadata"/>) to the channel-neutral <see cref="NormalizedMessage"/>
    /// envelope — the SINGLE upload→envelope boundary (mirrors <see cref="GraphMessageNormalizer.Normalize"/>).
    /// Direction=Incoming (a received email being filed).
    /// </summary>
    internal static NormalizedMessage BuildEnvelope(EmailMetadata email)
    {
        var isHtml = email.IsBodyHtml;
        var body = email.Body;

        var envelope = new NormalizedMessage
        {
            Direction = CommunicationDirection.Incoming,
            From = email.SenderEmail,
            To = AddressesOfType(email.Recipients, RecipientType.To),
            Cc = AddressesOfType(email.Recipients, RecipientType.Cc),
            Bcc = AddressesOfType(email.Recipients, RecipientType.Bcc),
            Subject = email.Subject,
            // Reduce HTML to plain text for the text-consuming rungs (classifier / semantic match), reusing the
            // SAME lightweight reducer the Graph boundary uses (no new dependency, §10 BFF hygiene).
            BodyText = isHtml ? GraphMessageNormalizer.HtmlToPlainText(body) : body,
            BodyHtml = isHtml ? body : null,
            InternetMessageId = email.InternetMessageId,
            // Task 065 fix round 4: optional reply headers (the current add-in sends none). Blank = absent.
            InReplyTo = string.IsNullOrWhiteSpace(email.InReplyTo) ? null : email.InReplyTo.Trim(),
            References = SplitReferences(email.References),
            ConversationId = email.ConversationId,
            SentAt = email.SentDate ?? email.ReceivedDate,
            Attachments = MapAttachments(email.Attachments),
        };

        // Task 040 (intake): attachment text is never read here, and a reply can come without its headers.
        return envelope with { MatchSurfaceIncomplete = HasAttachments(email) || HasReplyHeaders(envelope) || HasReplySubject(email.Subject) };
    }

    /// <summary>The email has attachments. The add-in sends a selection for every email that has some, also when none of them was sent.</summary>
    private static bool HasAttachments(EmailMetadata email) =>
        email.Attachments is { Count: > 0 } || email.SelectedAttachments is not null || email.SelectedAttachmentFileNames is not null;

    /// <summary>The subject starts as a reply's does, after any <c>[tag]</c>, in the languages mail clients use.</summary>
    private static bool HasReplySubject(string? subject) => subject is not null && ReplySubject.IsMatch(subject);

    private static readonly Regex ReplySubject = new(
        @"^\s*(?:\[[^\]]*\]\s*)*(?:RE|AW|ANTW|SV|VS|ODP|RIF|R)\s*(?:\[\d+\])?\s*[:\uFF1A]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Builds the ambient <see cref="AssociationContext"/>. The add-in save-pane selection
    /// (<see cref="SaveRequest.TargetEntity"/>) becomes the caller-supplied regarding — exactly what
    /// <see cref="AssociationContext.CallerSuppliedRegarding"/> is for (rung 0, confidence 1.0). Empty when no
    /// selection or the entity type is not a mapped regarding target (the rung then skips it gracefully).
    /// </summary>
    private static AssociationContext BuildContext(SaveEntityReference? target)
    {
        // Task 167: the AI labels (rung 5) are added by the enrichment job; they name no record, so the filing is the same.
        var unselected = new AssociationContext { DeferClassification = true };
        if (target is null)
            return unselected;

        var logicalName = ToLogicalName(target.EntityType);
        if (logicalName is null)
            return unselected;

        return unselected with
        {
            CallerSuppliedRegarding = new[]
            {
                new CommunicationAssociation
                {
                    EntityType = logicalName,
                    EntityId = target.EntityId,
                    EntityName = target.DisplayName,
                },
            },
        };
    }

    /// <summary>
    /// Creates the <c>sprk_communication</c> entity to persist. Mirrors
    /// <c>IncomingCommunicationProcessor.CreateCommunicationRecordAsync</c>'s field mapping so a saved email is
    /// stored identically to a captured one (regarding fields are set later by the association resolver).
    /// </summary>
    private static Entity BuildCommunicationEntity(EmailMetadata email, NormalizedMessage envelope)
    {
        var communication = new Entity("sprk_communication")
        {
            ["sprk_name"] = $"Email: {TruncateTo(email.Subject ?? MissingSubject, 200)}",
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),  // 100000000
            ["statuscode"] = new OptionSetValue((int)CommunicationStatus.Delivered),        // 659490003
            ["statecode"] = new OptionSetValue(0),                                          // Active
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Incoming),  // 100000000
            ["sprk_bodyformat"] = new OptionSetValue(
                email.IsBodyHtml ? (int)BodyFormat.HTML : (int)BodyFormat.PlainText),
            ["sprk_from"] = email.SenderEmail ?? MissingSender,
            ["sprk_to"] = envelope.To.Count > 0 ? string.Join("; ", envelope.To) : string.Empty,
            ["sprk_subject"] = email.Subject ?? MissingSubject,
            ["sprk_body"] = email.Body ?? string.Empty,
            ["sprk_sentat"] = (email.SentDate ?? email.ReceivedDate)?.UtcDateTime ?? DateTime.UtcNow,
            ["sprk_receiveddate"] = (email.ReceivedDate ?? email.SentDate)?.UtcDateTime ?? DateTime.UtcNow,

            // Task 065 fix round 3 (owner 2026-10-14): a received email is hidden from partners unless its thread is
            // confirmed Open. The thread is unknown at create, so the row starts internal-only and CaptureWithOutcomeAsync
            // lowers it (CommunicationInternalOnlyFloor.LowerWhenSafeAsync) once the thread is resolved and Open.
            [CommunicationInternalOnlyFloor.InternalOnlyField] = true,
        };

        // Task 065 fix round 6 (K1): store the parent the upload names, so the filing sweep (which cannot read headers) can tell a
        // reply from a header-less save. The In-Reply-To, else the newest References entry (the parent by the same rule the email
        // thread key uses); absent when the upload carried neither.
        var parentReference = !string.IsNullOrWhiteSpace(envelope.InReplyTo)
            ? envelope.InReplyTo
            : envelope.References.LastOrDefault(r => !string.IsNullOrWhiteSpace(r));
        if (!string.IsNullOrWhiteSpace(parentReference))
            // sprk_inreplyto holds at most 1000 characters; the filing sweep only tests it for non-blank.
            communication["sprk_inreplyto"] = TruncateTo(parentReference, 1000);

        // Stamp the internet-message-id when present (it is ALSO the race-proof create's dedup key). A
        // null/blank id leaves the attribute unset — the alternate key excludes nulls (unguarded create).
        if (!string.IsNullOrWhiteSpace(email.InternetMessageId))
            communication["sprk_internetmessageid"] = email.InternetMessageId;

        if (envelope.Cc.Count > 0)
            communication["sprk_cc"] = string.Join("; ", envelope.Cc);

        if (envelope.Attachments.Count > 0)
        {
            communication["sprk_hasattachments"] = true;
            communication["sprk_attachmentcount"] = envelope.Attachments.Count;
        }

        return communication;
    }

    private static IReadOnlyList<string> AddressesOfType(List<Recipient>? recipients, RecipientType type) =>
        recipients?
            .Where(r => r.Type == type && !string.IsNullOrWhiteSpace(r.Email))
            .Select(r => r.Email)
            .ToArray() ?? Array.Empty<string>();

    private static IReadOnlyList<NormalizedAttachment> MapAttachments(List<AttachmentReference>? attachments)
    {
        if (attachments is null || attachments.Count == 0)
            return Array.Empty<NormalizedAttachment>();

        return attachments
            .Select(a => new NormalizedAttachment
            {
                Name = a.FileName,
                ContentType = a.ContentType,
                SizeBytes = a.Size,
                IsInline = a.IsInline,
            })
            .ToArray();
    }

    /// <summary>
    /// Normalizes the add-in's target entity type (the picker sends enum-form names such as "Matter", or a
    /// Dataverse logical name) to a Dataverse logical name recognized by <see cref="RegardingFieldMap"/>.
    /// Returns null for an unmapped type (the rung then skips it rather than writing an unknown lookup).
    /// </summary>
    private static string? ToLogicalName(string? entityType)
    {
        if (string.IsNullOrWhiteSpace(entityType))
            return null;

        // Already a mapped Dataverse logical name (case-insensitive)? Pass through.
        if (RegardingFieldMap.FieldFor(entityType) is not null)
            return entityType;

        // Map the add-in picker's short/enum forms to logical names.
        return entityType.Trim().ToLowerInvariant() switch
        {
            "matter" => "sprk_matter",
            "project" => "sprk_project",
            "invoice" => "sprk_invoice",
            "account" => "account",
            "contact" => "contact",
            "organization" => "sprk_organization",
            "servicerequest" => "sprk_servicerequest",
            "workassignment" => "sprk_workassignment",
            "event" => "sprk_event",
            "budget" => "sprk_budget",
            "analysis" => "sprk_analysis",
            _ => null,
        };
    }

    private static string TruncateTo(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>
/// What <see cref="EmailUploadCaptureService.CaptureWithOutcomeAsync"/> produced (spaarkeai-word-add-in-r1 task 121): the
/// canonical communication, whether it ALREADY existed (the save reconciled to it on the Message-ID alternate key, so this
/// capture wrote nothing to it), and the association decision evaluated for this save — the save's own record as the
/// caller-supplied regarding (rung 0).
/// </summary>
public sealed record EmailCaptureOutcome(Guid CommunicationId, bool ReconciledToExisting, AssociationDecision Decision);
