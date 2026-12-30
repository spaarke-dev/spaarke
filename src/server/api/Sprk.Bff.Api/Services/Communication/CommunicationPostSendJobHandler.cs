using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The payload of one <see cref="CommunicationPostSendJobHandler"/> job: ids and flags only (ADR-004, ADR-015). Everything else (To,
/// Cc, Bcc, From, subject, body, In-Reply-To) is read from the <c>sprk_communication</c> row by id.
/// </summary>
/// <param name="CommunicationId">The sent, persisted communication.</param>
/// <param name="RequestedByObjectId">The sender's Entra object id: the archive document's requester (task 146 c1-r1). For a saved
/// email, the person who saved it (#4448). Null when unknown.</param>
/// <param name="Archive">True when the send decided to archive the .eml (D-217 or <c>ArchiveToSpe</c>, and the sender's opt-in).</param>
/// <param name="Enrich">True when the send would have enriched the email inline. False with a <paramref name="Message"/> is a post from
/// the external site or the Front Door, which is only announced (#4678).</param>
/// <param name="CreateThreadPrivate">The one fact not on the row: a thread this email creates is created Private (task 176, D-216).</param>
/// <param name="SenderSystemUserId">The sending systemuser the request resolved (the row's <c>sprk_sentby</c> as written). The archive
/// bell goes to it when the row names no sender (ontology-r1 condition b). Null when the send resolved none.</param>
/// <param name="ArchiveAttachments">bff-performance-r1 task 020: the send asked for the archive (<c>ArchiveToSpe</c>), so its
/// attachments are archived as their own documents after the .eml, as inline; false (the D-217 auto-archive of a filed send, and
/// every payload queued before this member existed) archives the .eml alone.</param>
/// <param name="ThreadId">Task 020: the thread the send named (respond into a thread), so the thread step, when the row has no
/// thread yet, stamps that thread as the inline step does instead of finding or creating one. Null: find-or-create.</param>
/// <param name="SentAttachments">Task 020 review fix (owner decision #archive-pin): the documents the send attached, in send order,
/// each with the file version it sent. The archive embeds (and copies) exactly these versions; the attachment rows are never read
/// to choose them. Null (every payload queued before this member existed, and a send with none) archives no attachment.</param>
/// <param name="CapturedIncoming">spaarkeai-word-add-in-r1 task 165: the communication is an email a user saved from Outlook
/// (<see cref="EmailUploadCaptureService"/>), not one we sent. The save already filed and threaded it, so the job runs its enrichment
/// alone, as Incoming, after adding the AI labels the save left out (task 167). False (a send, and every payload queued before this member existed) runs the whole post-send work.</param>
/// <param name="Message">#4504: the communication is a sent Message; the job runs its enrichment, its Direct grant after it and
/// communication-arrived, and nothing else. Null (an email, and every payload queued before this member existed).</param>
/// <param name="ThreadNameRecordId">#4934: whose name a thread this job creates may take. Null: any (no person sent the email, or the
/// payload was queued before this member existed). Otherwise only this record's, which the sender may read; empty: none.</param>
public sealed record CommunicationPostSendPayload(
    Guid CommunicationId, Guid? RequestedByObjectId, bool Archive, bool Enrich, bool CreateThreadPrivate, Guid? SenderSystemUserId = null,
    bool ArchiveAttachments = false, Guid? ThreadId = null, IReadOnlyList<CommunicationPostSendAttachment>? SentAttachments = null,
    bool CapturedIncoming = false, CommunicationPostSendMessage? Message = null,
    Guid? ThreadNameRecordId = null);

/// <summary>What the request decided about a sent Message and its row does not say (#4504). Ids and flags only (ADR-004).</summary>
/// <param name="Announce">False for a message only its sender can read: it notifies nobody.</param>
/// <param name="DirectThreadId">The Direct thread it joined, whose readers are granted what enrichment writes; null: no grant.</param>
/// <param name="Readers">The people the join's grant decided to give Read (a message that names no pair); null: none decided.</param>
/// <param name="Pair">The message names a pair: its readers are its sender and recipient.</param>
public sealed record CommunicationPostSendMessage(
    bool Announce, Guid? DirectThreadId = null, IReadOnlyList<Guid>? Readers = null, bool Pair = false);

/// <summary>
/// One attachment a send transmitted (task 020 review fix, owner decision #archive-pin): the <c>sprk_document</c> it was read from and
/// the SharePoint Embedded file version that was read (the Graph driveItem version id). Ids only (ADR-004). A null
/// <paramref name="VersionId"/> means the send could not tell which version it read; the job then raises the archive bell instead of
/// archiving bytes that may differ.
/// </summary>
/// <param name="DriveItemId">Issue #4044: the SharePoint Embedded drive item the document row pointed at when the send read the file.
/// Version ids are labels ("1.0"), not unique across files, so the job re-reads the recorded version only while the row still points at
/// this item; otherwise it refuses (409, the same permanent refusal as an unreadable version: the archive bell at once, no retry).
/// Null (a job queued before this member existed) is an unverifiable pin and is refused the same way: never version-only matching.</param>
public sealed record CommunicationPostSendAttachment(string DocumentId, string? VersionId, string? DriveItemId = null);

/// <summary>Event ids of <see cref="CommunicationPostSendJobHandler"/>.</summary>
public static class CommunicationPostSendEvents
{
    /// <summary>Information: the post-send work of one communication is done (per-step outcomes).</summary>
    public static readonly EventId PostSendCompleted = new(50420, nameof(PostSendCompleted));

    /// <summary>Warning: one delivery did not finish (a refused lock, an archive fault that will be retried).</summary>
    public static readonly EventId PostSendRetry = new(50421, nameof(PostSendRetry));

    /// <summary>Error: the .eml could not be archived and no retry will be made (final delivery, or a fault no retry can fix).</summary>
    public static readonly EventId ArchiveFailedFinal = new(50422, nameof(ArchiveFailedFinal));

    /// <summary>Error or Information: the payload is unreadable, or the communication no longer exists.</summary>
    public static readonly EventId PostSendSkipped = new(50423, nameof(PostSendSkipped));

    /// <summary>Information: the one archive bell of a communication was created.</summary>
    public static readonly EventId ArchiveBellRaised = new(50424, nameof(ArchiveBellRaised));

    /// <summary>Error: the archive bell could not be created (no sender on the row, or the create faulted); the communication id is the
    /// discoverable state.</summary>
    public static readonly EventId ArchiveBellNotCreated = new(50425, nameof(ArchiveBellNotCreated));

    /// <summary>Error: a step faulted on the job's final delivery; no retry will be made (the archive bell follows when the .eml was not
    /// archived).</summary>
    public static readonly EventId PostSendFailedFinal = new(50426, nameof(PostSendFailedFinal));

    /// <summary>Warning: a saved email's enrichment was started before and is not known to have finished; it is not run again, so some of
    /// its results may be missing.</summary>
    public static readonly EventId EnrichmentMayBeIncomplete = new(50427, nameof(EnrichmentMayBeIncomplete));
}

/// <summary>
/// ISS-010 part E (#3184): the ADR-004 <see cref="IJobHandler"/> that runs a deferred send's post-send work off the request
/// (<see cref="SendCommunicationRequest.DeferPostSend"/>): thread → .eml archive → enrichment (with the archive id) → participant index
/// → communication-arrived, today's order. The send, the <c>sprk_communication</c> create, the Internet-Message-Id stamp, the attachment
/// rows and the archive opt-in read already ran in the request; for an interactive send (<c>POST /api/communications/send</c>,
/// bff-performance-r1 task 021) the thread step did too, so this job finds the row threaded and skips it.
/// <para>spaarkeai-word-add-in-r1 task 165: it also runs the enrichment of an email a user saved from Outlook
/// (<see cref="CommunicationPostSendPayload.CapturedIncoming"/>), and nothing else for it: the save threads the email itself, and has
/// never archived it, indexed its participants or announced its arrival here.</para>
/// <para>#4504: for a sent Message (<see cref="CommunicationPostSendPayload.Message"/>) it runs the enrichment, the Direct grant of the
/// rows enrichment wrote and communication-arrived. Whether the message could be stored and read was settled before the answer.
/// #4678: for a post from the external site or the Front Door it runs communication-arrived alone.</para>
/// </summary>
/// <remarks>
/// <para><b>Once per communication.</b> A completion entry under <c>comm-postsend:{id:N}</c> (set after a successful run) and a processing
/// lock owned by this job id (a refused lock is a retry, never a completion). The read of the entry fails open, and the final delivery runs
/// without the lock when the lock's store gives no answer (#4300), so each step also has a durable guard: the thread is skipped when the row already carries one (create-when-absent would mint a second thread); the
/// archive goes through <see cref="CommunicationService.ArchiveExistingAsync"/>, which answers AlreadyArchived when an .eml Document
/// exists; enrichment is skipped when a <c>sprk_emailreviewlog</c> row already names the communication (field-mapping-r1 Q6: its
/// create-task step closes its own proposal on create, so a re-run could create a second task) and after its <c>:enriched</c> marker;
/// the participant indexer is idempotent per (role, address); communication-arrived runs once per <c>:arrived</c> marker (known limit:
/// a crash between the emit and the mark can repeat one outbox row; the bell inside is deduplicated per thread).</para>
/// <para><b>A saved email's enrichment is at most once</b> (task 165). Its last step can create a task, outbox rows and bells with no
/// review row, so an <c>:enrich-started</c> marker is set just before it runs, as the archive bell's is. A delivery that finds that
/// marker, or a review row, without <c>:enriched</c> never runs it again and logs one
/// <see cref="CommunicationPostSendEvents.EnrichmentMayBeIncomplete"/> Warning. Known limit: when the cache lost the marker and no
/// review row was written, a redelivery runs it again.</para>
/// <para><b>Outcomes.</b> Success: done, or the row is gone (nothing to fix). Poisoned: an unreadable payload, and an archive fault no
/// retry can fix (a 409 refusal other than <c>archive_in_progress</c>: the owner refusal, a sent attachment whose recorded version or
/// drive item can no longer be read or verified; and <c>ARCHIVE_NOT_CONFIGURED</c>, <c>ATTACHMENT_NOT_FOUND</c>,
/// <c>ATTACHMENT_MISSING_SPE_REF</c>). Failure, redelivered (1/2/4/8 minutes, five deliveries,
/// <see cref="JobContract.MaxDeliveryCount"/>) then dead-lettered: a refused lock, a lock that could not be asked for (except on the final
/// delivery), a failed row read, any other archive fault. A
/// non-final archive failure skips enrichment for that delivery (RAG indexing needs the document); the participant index and arrived
/// still run. On the final delivery, or when poisoned, enrichment runs without a document (the inline behaviour after a failed archive)
/// and one <see cref="CommunicationPostSendEvents.ArchiveFailedFinal"/> Error line records it. Faults are logged by exception type and
/// error code, never the message (it can name an address).</para>
/// <para>Placement (ADR-004, ADR-052, spec ADR Tensions row for ADR-052): a queue consumer on the main queue, consumed by
/// <c>ServiceBusJobProcessor</c>; every step is app-only. §11: no existing handler takes a sent communication id
/// (<c>AppOnlyDocumentAnalysis</c> needs the Document this job creates; <c>AssignTaskEmail</c> sends, it does not process after a send);
/// without it the decision emails keep ~40-50 SDK calls and the AI inside the commit request. Task 165 (§11): a saved email's
/// enrichment needs this handler's envelope rebuild, processing lock, markers and review-row guard, so it is one payload flag here, not
/// a second handler; without it an Outlook save waits about 10 seconds for the AI before it answers.</para>
/// </remarks>
public class CommunicationPostSendJobHandler : IJobHandler
{
    /// <summary>The job type.</summary>
    public const string JobTypeName = "CommunicationPostSend";

    /// <summary>The <see cref="JobOutcome"/> error text of a job refused the communication's processing lock.</summary>
    internal const string LockRefusedError = "ProcessingLockRefused";

    /// <summary>How long the communication's processing lock lasts from its take and from each renewal: a run renews it while it works
    /// (<see cref="ProcessingLockHeartbeat"/>, #5037), so a second delivery of the same job does not run beside it.</summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(10);

    /// <summary>How long the completion and step markers are kept (beyond the broker's redelivery window).</summary>
    internal static readonly TimeSpan MarkerRetention = TimeSpan.FromDays(7);

    /// <summary>How long a saved email's <c>:enrich-started</c> marker is kept: longer than the queue keeps a message (14 days,
    /// <c>service-bus.bicep</c>), so a redelivery after a long outage still finds it.</summary>
    internal static readonly TimeSpan EnrichStartedRetention = TimeSpan.FromDays(15);

    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly string[] RowColumns =
        ["sprk_communicationthread", "sprk_subject", "sprk_inreplyto", "sprk_from", "sprk_to", "sprk_cc", "sprk_bcc", "sprk_sentby", "statecode"];

    private readonly CommunicationService _communication;
    private readonly IGenericEntityService _entities;
    private readonly ICommunicationEnrichmentService _enrichment;
    private readonly IIdempotencyService _idempotency;
    private readonly NotificationService _notifications;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IncomingAssociationResolver _associations;
    private readonly CommunicationArrivedProducer? _arrived;
    private readonly Sprk.Bff.Api.Telemetry.CommunicationTelemetry? _telemetry;
    private readonly TimeProvider _time;

    /// <summary>The <c>route</c> tag of the job's stage timings (bff-performance-r1 task 004, FR-08).</summary>
    internal const string StageRoute = "communication-post-send";
    private readonly ILogger<CommunicationPostSendJobHandler> _logger;

    public CommunicationPostSendJobHandler(
        CommunicationService communication,
        IGenericEntityService entities,
        ICommunicationEnrichmentService enrichment,
        IIdempotencyService idempotency,
        NotificationService notifications,
        CallerRecordAccessProbe probe,
        IncomingAssociationResolver associations,
        ILogger<CommunicationPostSendJobHandler> logger,
        CommunicationArrivedProducer? arrived = null,
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry? telemetry = null,
        TimeProvider? time = null)
    {
        _communication = communication ?? throw new ArgumentNullException(nameof(communication));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _enrichment = enrichment ?? throw new ArgumentNullException(nameof(enrichment));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _associations = associations ?? throw new ArgumentNullException(nameof(associations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _arrived = arrived;
        _telemetry = telemetry;
        _time = time ?? TimeProvider.System;
    }

    public string JobType => JobTypeName;

    /// <summary>The idempotency key (and the subject of every marker) of one communication's post-send work.</summary>
    internal static string KeyFor(Guid communicationId) => $"comm-postsend:{communicationId:N}";

    /// <summary>The marker set once enrichment ran (by the job, or by an inline fallback).</summary>
    internal static string EnrichedKeyFor(Guid communicationId) => $"{KeyFor(communicationId)}:enriched";

    /// <summary>The marker set BEFORE a saved email's enrichment runs: at most one run per communication, whatever the redeliveries.</summary>
    internal static string EnrichStartedKeyFor(Guid communicationId) => $"{KeyFor(communicationId)}:enrich-started";

    /// <summary>The marker set once communication-arrived was emitted (by the job, or by an inline fallback).</summary>
    internal static string ArrivedKeyFor(Guid communicationId) => $"{KeyFor(communicationId)}:arrived";

    /// <summary>The marker set BEFORE the archive bell is created: at most one bell per communication, whatever the redeliveries.</summary>
    internal static string ArchiveBellKeyFor(Guid communicationId) => $"{KeyFor(communicationId)}:archive-bell";

    /// <summary>The bell's title and bodies (fixed text: no record name, no subject; D-123).</summary>
    internal const string ArchiveBellTitle = "An email you sent was not saved to SharePoint";
    internal const string ArchiveBellBodyWithLink = "Open the email and choose Save to SharePoint.";
    internal const string ArchiveBellBodyWithoutLink = "Ask your administrator to save it.";

    /// <summary>The communication's model-driven form, the shape <c>AssignTaskNotifier</c> links a task with.</summary>
    internal static string CommunicationFormLink(Guid communicationId) =>
        $"/main.aspx?etn=sprk_communication&id={communicationId:D}&pagetype=entityrecord";

    /// <summary>The job for <paramref name="payload"/>: keyed on the communication, carrying the send's correlation id, five attempts.</summary>
    internal static JobContract CreateJob(CommunicationPostSendPayload payload, string correlationId) => new()
    {
        JobId = Guid.NewGuid(),
        JobType = JobTypeName,
        SubjectId = payload.CommunicationId.ToString("D", CultureInfo.InvariantCulture),
        CorrelationId = correlationId,
        IdempotencyKey = KeyFor(payload.CommunicationId),
        Attempt = 1,
        MaxAttempts = JobContract.MaxDeliveryCount,
        CreatedAt = DateTimeOffset.UtcNow,
        Payload = JsonSerializer.SerializeToDocument(payload),
    };

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();

        if (!TryReadPayload(job, out var payload))
        {
            _logger.LogError(CommunicationPostSendEvents.PostSendSkipped,
                "[COMM-POSTSEND] job {JobId} has an unreadable payload; it is poisoned (a retry cannot fix it).", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid communication post-send payload", job.Attempt, stopwatch.Elapsed);
        }

        var id = payload.CommunicationId;
        var key = KeyFor(id);
        if (await _idempotency.IsEventProcessedAsync(key, ct).ConfigureAwait(false))
        {
            _logger.LogInformation(CommunicationPostSendEvents.PostSendCompleted,
                "[COMM-POSTSEND] job {JobId}: communication {CommunicationId} was already done.", job.JobId, id);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var owner = job.JobId.ToString("N", CultureInfo.InvariantCulture);
        bool refused;
        try
        {
            refused = !await _idempotency.TryAcquireProcessingLockAsync(key, owner, LockDuration, ct).ConfigureAwait(false);
        }
        catch (ProcessingLockUnavailableException ex) when (!job.IsFinalDelivery)
        {
            _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry, ex,
                "[COMM-POSTSEND] job {JobId} not run: the processing lock for communication {CommunicationId} could not be asked for; it will " +
                "be redelivered (attempt {Attempt}, delivery {Delivery}).", job.JobId, id, job.Attempt, job.DeliveryCount);
            return JobOutcome.Failure(job.JobId, JobType, ProcessingLockUnavailableException.JobError, job.Attempt, stopwatch.Elapsed);
        }
        catch (ProcessingLockUnavailableException ex)
        {
            // #4300: nothing runs after the final delivery, so the work runs without the lock rather than not at all. Every step has its own
            // guard (class remarks); the worst case is a repeated notification. The release below also takes back this job's own value, should
            // the take have landed after its time-out.
            _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry, ex,
                "[COMM-POSTSEND] job {JobId}: the processing lock for communication {CommunicationId} could not be asked for on the final " +
                "delivery; the work runs without it (attempt {Attempt}, delivery {Delivery}).", job.JobId, id, job.Attempt, job.DeliveryCount);
            refused = false;
        }

        if (refused)
        {
            _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry,
                "[COMM-POSTSEND] job {JobId} not run: the processing lock for communication {CommunicationId} is held; it will be redelivered " +
                "(attempt {Attempt}, delivery {Delivery}).", job.JobId, id, job.Attempt, job.DeliveryCount);
            return JobOutcome.Failure(job.JobId, JobType, LockRefusedError, job.Attempt, stopwatch.Elapsed);
        }

        // #5037: not with ct. A step that may have written goes on after the host is told to stop (#4652), and needs the lock until it ends.
        var heartbeat = ProcessingLockHeartbeat.StartForJob(_idempotency, key, owner, LockDuration, _time, _logger, CancellationToken.None);
        var state = new RunState();
        try
        {
            return await RunAsync(job, payload, state, stopwatch, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (!job.IsFinalDelivery)
            {
                _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry,
                    "[COMM-POSTSEND] job {JobId}: the post-send work of communication {CommunicationId} failed ({ExceptionType}); it will be " +
                    "redelivered (attempt {Attempt}, delivery {Delivery}).", job.JobId, id, ex.GetType().Name, job.Attempt, job.DeliveryCount);
                return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
            }

            // Run 3 (review F1): the final delivery is never redelivered. Say so at Error, and when the .eml was not archived, the sender
            // still gets the one archive bell (a fault outside the archive must not lose it).
            _logger.LogError(CommunicationPostSendEvents.PostSendFailedFinal,
                "[COMM-POSTSEND] job {JobId}: the post-send work of communication {CommunicationId} failed on its final delivery and will not " +
                "be retried ({ExceptionType}, archive completed {ArchiveCompleted}, correlation {CorrelationId}).",
                job.JobId, id, ex.GetType().Name, state.ArchiveCompleted, job.CorrelationId);
            if (payload.Archive && !state.ArchiveCompleted)
                await BellArchiveFailedOnceAsync(job, payload, state.Row, ct).ConfigureAwait(false);
            return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
        finally
        {
            // Before the release, and after the catch above, whose archive bell still needs the lock.
            await heartbeat.DisposeAsync().ConfigureAwait(false);

            // Not with ct: the release must also be tried on a graceful stop (task 068, #1086).
            await _idempotency.ReleaseProcessingLockAsync(key, owner, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>What one delivery got done, read by <see cref="ProcessAsync"/> when a step faults (run 3, review F1).</summary>
    private sealed class RunState
    {
        /// <summary>The communication row, once read.</summary>
        public Entity? Row { get; set; }

        /// <summary>True once the .eml is archived (archived now, or found already archived).</summary>
        public bool ArchiveCompleted { get; set; }
    }

    private async Task<JobOutcome> RunAsync(
        JobContract job, CommunicationPostSendPayload payload, RunState state, Stopwatch stopwatch, CancellationToken ct)
    {
        var id = payload.CommunicationId;
        var key = KeyFor(id);

        Entity? row;
        try
        {
            row = await _entities.RetrieveAsync("sprk_communication", id, RowColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            row = null;
        }

        state.Row = row;

        // bff-performance-r1 task 010 (FR-06): ONE business-unit and team configuration cache for this run (thread, archive, attachment
        // documents, share sync, enrichment rows, participant index), under the request rule: only a found answer is kept, so a "not
        // found", an ambiguous name or a refusal is read again by the next question. Dropped when the run ends; a redelivery has its own.
        var ownerLookups = Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache.ForJobRun();

        if (row is null)
        {
            // The row was deleted after the send: nothing to thread, archive or index.
            _logger.LogInformation(CommunicationPostSendEvents.PostSendSkipped,
                "[COMM-POSTSEND] job {JobId}: communication {CommunicationId} no longer exists; nothing to do.", job.JobId, id);
            await _idempotency.MarkEventAsProcessedAsync(key, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // Task 165: an email saved from Outlook. The save filed and threaded it; only its enrichment is left to do.
        if (payload.CapturedIncoming)
        {
            var captured = await TimeStage("enrichment", () => EnrichOnceAsync(job, payload, null, ownerLookups, ct)).ConfigureAwait(false);
            await _idempotency.MarkEventAsProcessedAsync(key, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation(CommunicationPostSendEvents.PostSendCompleted,
                "[COMM-POSTSEND] job {JobId} done: saved email {CommunicationId}: enrichment {EnrichStep}.", job.JobId, id, captured);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // #4504: a sent Message. Its thread, files, participants, owner and readers were settled in the request.
        if (payload.Message is { } sentMessage)
        {
            // Without the host's token once a step may have written: each of the three swallows a cancellation, so a host stopping would
            // skip what is left and the job would still be marked done (the request ran them with a token that cannot be cancelled).
            // Before that, a stopping host leaves the job for its redelivery.
            ct.ThrowIfCancellationRequested();
            var enriched = "withdrawn";
            var announced = "withdrawn";
            if (!IsWithdrawn(row))
            {
                enriched = payload.Enrich
                    ? await TimeStage("enrichment", () => EnrichOnceAsync(job, payload, null, ownerLookups, CancellationToken.None))
                        .ConfigureAwait(false)
                    : "not-requested";
                await _communication.GrantSentMessageAfterEnrichmentAsync(id, sentMessage, job.CorrelationId, CancellationToken.None)
                    .ConfigureAwait(false);

                // Its sender may have deleted it while the enrichment ran: a deleted message is not announced. A read that faults
                // retries the job, whose enrichment does not run again.
                if (!sentMessage.Announce)
                    announced = "not-requested";
                else if (!await IsWithdrawnAsync(id).ConfigureAwait(false))
                    announced = await EmitArrivedOnceAsync(id, CancellationToken.None).ConfigureAwait(false);
            }

            await _idempotency.MarkEventAsProcessedAsync(key, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation(CommunicationPostSendEvents.PostSendCompleted,
                "[COMM-POSTSEND] job {JobId} done: message {CommunicationId}: enrichment {EnrichStep}, arrived {ArrivedStep}.",
                job.JobId, id, enriched, announced);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // #4652: a stopping host leaves the job for its redelivery only where a redelivery picks up what is left: before the thread, in the
        // archive (its own rule), and after it. A step that may have written runs without the host's token: each swallows a cancellation,
        // so what is left of it would be skipped and never done again.
        ct.ThrowIfCancellationRequested();

        // 1. Thread (skipped when the row already has one: a redelivery, or the inline fallback ran).
        var threadStep = "skipped";
        if (row.GetAttributeValue<EntityReference>("sprk_communicationthread") is null)
        {
            await TimeStage("thread", () => _communication.ResolveOutboundThreadAsync(id, new SendCommunicationRequest
            {
                To = CommunicationService.SplitRecipients(row.GetAttributeValue<string>("sprk_to")),
                Subject = row.GetAttributeValue<string>("sprk_subject") ?? string.Empty,
                Body = string.Empty,
                CommunicationType = CommunicationType.Email,
                InReplyToMessageId = row.GetAttributeValue<string>("sprk_inreplyto"),
                CreateThreadPrivate = payload.CreateThreadPrivate,
                ThreadId = payload.ThreadId,
            }, job.CorrelationId, CancellationToken.None, ownerLookups,
            payload.ThreadNameRecordId is { } readable ? (_, recordId, _) => Task.FromResult(recordId == readable) : null)).ConfigureAwait(false);
            threadStep = "resolved";
        }

        // 2. Archive, as the send's inline archive (task 020): the .eml embeds the attachments sent (the payload's documents and
        //    versions, in send order; a recorded version that cannot be read is a 409 that bells at once), and the attachments become
        //    their own documents only when the send asked for the archive (ArchiveToSpe). The requester is the sender's object id
        //    alone, the shape both inline paths pass (RecordRequester.OfCaller / OfObjectId).
        Guid? archivedDocumentId = null;
        var archiveStep = payload.Archive ? "failed" : "not-requested";
        JobOutcome? archiveFailure = null;
        if (payload.Archive)
        {
            try
            {
                var result = await TimeStage("archive", () => _communication.ArchiveExistingAsync(
                    id, ct, Sprk.Bff.Api.Services.Dataverse.RecordRequester.Of(objectId: payload.RequestedByObjectId),
                    archiveLockOwner: job.JobId.ToString("N", CultureInfo.InvariantCulture),
                    archiveSentAttachments: payload.ArchiveAttachments,
                    sentAttachments: payload.SentAttachments ?? [],
                    ownerLookups: ownerLookups)).ConfigureAwait(false);
                archivedDocumentId = result.ArchiveDocumentId;
                archiveStep = result.AlreadyArchived ? "already-archived" : "archived";
                state.ArchiveCompleted = true;
            }
            catch (SdapProblemException ex) when ((ex.StatusCode == 409 && ex.Code != CommunicationService.ArchiveInProgressCode && !RecordContainerResolver.IsReadFault(ex)) || ex.Code is "ARCHIVE_NOT_CONFIGURED" or "ATTACHMENT_NOT_FOUND" or "ATTACHMENT_MISSING_SPE_REF")
            {
                LogArchiveFailedFinal(job, id, ex.GetType().Name, ex.Code);
                archiveFailure = JobOutcome.Poisoned(job.JobId, JobType, $"{ex.GetType().Name} {ex.Code}", job.Attempt, stopwatch.Elapsed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var code = (ex as SdapProblemException)?.Code;

                // Run 3 (K2): another archive held the lock (409 archive_in_progress). When it finished meanwhile, the .eml is saved: not
                // a failure (no retry, no bell). Otherwise the 409 is retried, and on the final delivery bells as any archive failure.
                if (code == CommunicationService.ArchiveInProgressCode && await ArchivedMeanwhileAsync(id, ct).ConfigureAwait(false) is { } archivedMeanwhile)
                {
                    archivedDocumentId = archivedMeanwhile;
                    archiveStep = "already-archived";
                    state.ArchiveCompleted = true;
                }
                else
                {
                    archiveFailure = ArchiveFailed(job, id, ex, code, stopwatch);
                }
            }
        }

        // 3. Enrichment, with the archive id. A failure that will be retried skips it (RAG indexing needs the document); a final or
        //    poisoned one runs it without a document, as the inline path does after a failed archive.
        var willRetryArchive = archiveFailure is { Status: JobStatus.Failed } && !job.IsFinalDelivery;

        // #4652: the last delivery, or an archive that can never succeed, has no useful redelivery: it goes on, so its bell is not lost.
        if (!job.IsFinalDelivery && archiveFailure is not { Status: JobStatus.Poisoned })
            ct.ThrowIfCancellationRequested();

        var enrichStep = payload.Enrich ? (willRetryArchive ? "deferred" : await TimeStage("enrichment", () => EnrichOnceAsync(job, payload, archivedDocumentId, ownerLookups, CancellationToken.None)).ConfigureAwait(false)) : "not-requested";

        // 4. Participant index (idempotent per role and address).
        await TimeStage("participant-index", () => _communication.WriteParticipantIndexAsync(
            id,
            row.GetAttributeValue<string>("sprk_from"),
            null,
            CommunicationService.SplitRecipients(row.GetAttributeValue<string>("sprk_to")),
            CommunicationService.SplitRecipients(row.GetAttributeValue<string>("sprk_cc")),
            CommunicationService.SplitRecipients(row.GetAttributeValue<string>("sprk_bcc")),
            CancellationToken.None,
            ownerLookups)).ConfigureAwait(false);

        // 5. communication-arrived, once.
        var arrivedStep = await EmitArrivedOnceAsync(id, CancellationToken.None).ConfigureAwait(false);

        if (archiveFailure is not null)
        {
            // 6. A final archive failure (the last delivery, or a fault no retry can fix): ONE bell to the sender (D-216 as amended).
            if (archiveFailure.Status == JobStatus.Poisoned || job.IsFinalDelivery)
                await BellArchiveFailedOnceAsync(job, payload, row, CancellationToken.None).ConfigureAwait(false);
            return archiveFailure;
        }

        await _idempotency.MarkEventAsProcessedAsync(key, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
        _logger.LogInformation(CommunicationPostSendEvents.PostSendCompleted,
            "[COMM-POSTSEND] job {JobId} done: communication {CommunicationId}: thread {ThreadStep}, archive {ArchiveStep}, enrichment " +
            "{EnrichStep}, arrived {ArrivedStep}.", job.JobId, id, threadStep, archiveStep, enrichStep, arrivedStep);
        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    /// <summary>#4504: the message was deleted after the send (<c>DELETE /api/communications/{id}</c> makes the row inactive).</summary>
    private static bool IsWithdrawn(Entity row) => row.GetAttributeValue<OptionSetValue>("statecode")?.Value is { } state && state != 0;

    /// <summary><see cref="IsWithdrawn"/> on the row as it is now; a row that no longer exists is withdrawn too.</summary>
    private async Task<bool> IsWithdrawnAsync(Guid id)
    {
        try
        {
            return await _entities.RetrieveAsync("sprk_communication", id, ["statecode"], CancellationToken.None).ConfigureAwait(false)
                is not { } row || IsWithdrawn(row);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return true;
        }
    }

    /// <summary>communication-arrived, once per <c>:arrived</c> marker.</summary>
    private async Task<string> EmitArrivedOnceAsync(Guid id, CancellationToken ct)
    {
        var arrivedKey = ArrivedKeyFor(id);
        if (await _idempotency.IsEventProcessedAsync(arrivedKey, ct).ConfigureAwait(false))
            return "already-emitted";

        await TimeStage("arrived", () => EmitArrivedAsync(id, ct)).ConfigureAwait(false);
        await _idempotency.MarkEventAsProcessedAsync(arrivedKey, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
        return "emitted";
    }

    /// <summary>Times one stage of the job (bff-performance-r1 task 004, FR-08): runs <paramref name="work"/> unchanged and records its
    /// duration with route <see cref="StageRoute"/>; the result and exceptions are the work's own.</summary>
    private Task<T> TimeStage<T>(string stage, Func<Task<T>> work) =>
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry.TimeStepAsync(_telemetry, StageRoute, stage, work);

    /// <inheritdoc cref="TimeStage{T}"/>
    private Task TimeStage(string stage, Func<Task> work) =>
        Sprk.Bff.Api.Telemetry.CommunicationTelemetry.TimeStepAsync(_telemetry, StageRoute, stage, work);

    /// <summary>An archive fault a retry may fix: a Warning before the final delivery, the <see cref="CommunicationPostSendEvents.ArchiveFailedFinal"/>
    /// Error on it.</summary>
    private JobOutcome ArchiveFailed(JobContract job, Guid id, Exception ex, string? code, Stopwatch stopwatch)
    {
        if (job.IsFinalDelivery)
        {
            LogArchiveFailedFinal(job, id, ex.GetType().Name, code);
        }
        else
        {
            _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry,
                "[COMM-POSTSEND] job {JobId}: the .eml of communication {CommunicationId} was not archived ({ExceptionType}, {ErrorCode}); " +
                "it will be redelivered (attempt {Attempt}, delivery {Delivery}).",
                job.JobId, id, ex.GetType().Name, code, job.Attempt, job.DeliveryCount);
        }

        return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>Enrichment, at most once: skipped after its marker, and when a <c>sprk_emailreviewlog</c> row already names the
    /// communication (durable; field-mapping-r1 Q6). The marker is written after <see cref="ICommunicationEnrichmentService.EnrichAsync"/>
    /// returns; a fault there is logged and not marked.</summary>
    /// <remarks>Task 165, a saved email (<see cref="CommunicationPostSendPayload.CapturedIncoming"/>): enrichment (with the AI labels the
    /// save left out, task 167) is all the job does, so a fault BEFORE it starts (the review-row read, the rebuild of the message, a
    /// host stopping while the labels are made) propagates and the job is retried, no step having run.
    /// It runs without the host's token: the steps swallow a cancellation, so a host stopping would skip them and the job would still be
    /// marked done. A host that dies leaves the job unsettled; its redelivery finds <c>:enrich-started</c> or a review row and does not run
    /// enrichment a second time.</remarks>
    private async Task<string> EnrichOnceAsync(
        JobContract job, CommunicationPostSendPayload payload, Guid? archivedDocumentId,
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache ownerLookups, CancellationToken ct)
    {
        var id = payload.CommunicationId;
        var enrichedKey = EnrichedKeyFor(id);
        if (await _idempotency.IsEventProcessedAsync(enrichedKey, ct).ConfigureAwait(false))
            return "already-enriched";

        var bestEffort = !payload.CapturedIncoming;
        try
        {
            if (payload.CapturedIncoming
                && (await _idempotency.IsEventProcessedAsync(EnrichStartedKeyFor(id), ct).ConfigureAwait(false)
                    || await HasReviewRowsAsync(_entities, id, ct).ConfigureAwait(false)))
            {
                _logger.LogWarning(CommunicationPostSendEvents.EnrichmentMayBeIncomplete,
                    "[COMM-POSTSEND] job {JobId}: enrichment of saved email {CommunicationId} was started before and is not known to have " +
                    "finished; it is not run again and may be incomplete (delivery {Delivery}).", job.JobId, id, job.DeliveryCount);
                return "may-be-incomplete";
            }

            // Run 3 (review F1): the review-row read is part of a send's best-effort enrichment; its fault never fails that job.
            if (!payload.CapturedIncoming && await HasReviewRowsAsync(_entities, id, ct).ConfigureAwait(false))
            {
                await _idempotency.MarkEventAsProcessedAsync(enrichedKey, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
                return "already-enriched";
            }

            var (message, _) = await _communication.ReconstructEnvelopeAsync(id, ct).ConfigureAwait(false);
            if (payload.CapturedIncoming)
            {
                message = AsCaptured(message);
                message = message with { MayBeSentBySaver = await MayBeSentBySaverAsync(message.From, payload, ct).ConfigureAwait(false) };

                // Task 167: the save left the AI labels to this job. Before the start marker (a host that stops here is redelivered, and
                // stored labels are not asked for again) and before the steps, which read them from the row.
                await _associations.AddDeferredClassificationAsync(id, message, ct).ConfigureAwait(false);
                await _idempotency.MarkEventAsProcessedAsync(EnrichStartedKeyFor(id), EnrichStartedRetention, CancellationToken.None).ConfigureAwait(false);
                bestEffort = true; // from here steps may have written, so a fault is never answered by a re-run
                await _enrichment.EnrichAsync(
                    id, CommunicationDirection.Incoming, message, archivedDocumentId, ownerLookups, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                if (payload.Message is not null)
                    message = AsSentMessage(message);
                await _enrichment.EnrichAsync(id, CommunicationDirection.Outgoing, message, archivedDocumentId, ownerLookups, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (bestEffort && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry,
                "[COMM-POSTSEND] job {JobId}: enrichment of communication {CommunicationId} failed (non-fatal, {ExceptionType}).",
                job.JobId, id, ex.GetType().Name);
            return "failed";
        }

        await _idempotency.MarkEventAsProcessedAsync(enrichedKey, MarkerRetention, CancellationToken.None).ConfigureAwait(false);
        return "enriched";
    }

    /// <summary>The rebuilt message as the save's own envelope had it: the row holds a placeholder where the email had no subject or
    /// sender. An email whose real subject is exactly the placeholder is read as having none.</summary>
    private static NormalizedMessage AsCaptured(NormalizedMessage message) => message with
    {
        Subject = message.Subject == EmailUploadCaptureService.MissingSubject ? null : message.Subject,
        From = message.From == EmailUploadCaptureService.MissingSender ? null : message.From,
    };

    /// <summary>
    /// #4448: whether a saved email may be one the person who saved it sent: its sender is their own mail address or sign-in name. An
    /// unknown person or a failed read answers true, because the only effect is that a task found in it waits for approval.
    /// </summary>
    private async Task<bool> MayBeSentBySaverAsync(string? from, CommunicationPostSendPayload payload, CancellationToken ct)
    {
        if (payload.RequestedByObjectId is not { } savedBy)
            return true;

        try
        {
            if (await _communication.FindEnabledSystemUserAsync(savedBy, ct).ConfigureAwait(false) is not { } userId)
                return true;

            var user = await _entities.RetrieveAsync("systemuser", userId, ["internalemailaddress", "domainname"], ct).ConfigureAwait(false);
            string?[] own = [user?.GetAttributeValue<string>("internalemailaddress"), user?.GetAttributeValue<string>("domainname")];
            return own.All(string.IsNullOrWhiteSpace)
                || own.Any(address => string.Equals(address?.Trim(), from?.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(CommunicationPostSendEvents.PostSendRetry,
                "[COMM-POSTSEND] saved email {CommunicationId}: who sent it could not be checked ({ExceptionType}); its tasks wait for approval.",
                payload.CommunicationId, ex.GetType().Name);
            return true;
        }
    }

    /// <summary>#4504: the rebuilt Message as the send's own envelope had it: the row holds a placeholder where it had no subject, and the
    /// envelope never named the message it answers.</summary>
    private static NormalizedMessage AsSentMessage(NormalizedMessage message) => message with
    {
        Subject = message.Subject == EmailUploadCaptureService.MissingSubject ? null : message.Subject,
        InReplyTo = null,
    };

    /// <summary>True when enrichment already wrote a review row for the communication (its propose and create-task steps do). Static,
    /// so a resumed mailbox capture asks the same question (#2625).</summary>
    internal static async Task<bool> HasReviewRowsAsync(IGenericEntityService entities, Guid id, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_emailreviewlog")
        {
            ColumnSet = new ColumnSet("sprk_emailreviewlogid"),
            TopCount = 1,
        };
        query.Criteria.AddCondition("sprk_communication", ConditionOperator.Equal, id);
        var result = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return result?.Entities.Count > 0;
    }

    /// <summary>
    /// The archive bell (D-216 as amended, ontology-r1 Q5): ONE per communication, to the person who sent it (<c>sprk_sentby</c>, the
    /// decider's own systemuser, D-129), never the row's owning team. The <c>:archive-bell</c> marker is set BEFORE the create, so a
    /// redelivery or a re-drive never adds a second bell (at most once; a create that faults is the Error
    /// <see cref="CommunicationPostSendEvents.ArchiveBellNotCreated"/>). The bell links to the communication's form only when Dataverse
    /// answers that the recipient holds Read and AppendTo on it (the manual Save to SharePoint needs AppendTo); otherwise, or with no
    /// answer, it has no link and no regarding record (fail closed). Fixed text: no record name and no subject (D-123).
    /// </summary>
    /// <remarks>Ontology-r1 conditions (run 3): when the row names no sender (or could not be read), the bell goes to the sending
    /// systemuser the request resolved (<see cref="CommunicationPostSendPayload.SenderSystemUserId"/>), with the same rights check.
    /// With neither, the sender's Entra object id (<see cref="CommunicationPostSendPayload.RequestedByObjectId"/>) is resolved to its
    /// enabled systemuser again (#3261). Only a send with no caller at all (no deferred send today), or a sender with no enabled user,
    /// ends with no bell and one Error naming the communication and correlation ids.</remarks>
    private async Task BellArchiveFailedOnceAsync(JobContract job, CommunicationPostSendPayload payload, Entity? row, CancellationToken ct)
    {
        var id = payload.CommunicationId;
        var bellKey = ArchiveBellKeyFor(id);
        try
        {
            if (await _idempotency.IsEventProcessedAsync(bellKey, ct).ConfigureAwait(false))
                return;

            var sentBy = row?.GetAttributeValue<EntityReference>("sprk_sentby")?.Id is { } rowSender && rowSender != Guid.Empty
                ? rowSender
                : payload.SenderSystemUserId ?? Guid.Empty;
            if (sentBy == Guid.Empty && payload.RequestedByObjectId is { } senderObjectId)
            {
                // #3261: the send could not resolve its sender (a shared-mailbox send's oid lookup failed, which only warns there).
                // Resolve the same oid again now. A fault here is the Error below the try, with the marker unset, so a re-drive retries.
                sentBy = await _communication.FindEnabledSystemUserAsync(senderObjectId, ct).ConfigureAwait(false) ?? Guid.Empty;
            }

            if (sentBy == Guid.Empty)
            {
                _logger.LogError(CommunicationPostSendEvents.ArchiveBellNotCreated,
                    "[COMM-POSTSEND] Archive bell not raised: no sender for communication {CommunicationId} (correlation {CorrelationId}, job {JobId}).",
                    id, job.CorrelationId, job.JobId);
                return;
            }

            await _idempotency.MarkEventAsProcessedAsync(bellKey, MarkerRetention, CancellationToken.None).ConfigureAwait(false);

            var rights = await _probe.GetPrincipalRightsAppOnlyOrUnknownAsync(sentBy, "sprk_communications", id, ct).ConfigureAwait(false);
            var link = rights is { } r && r.HasFlag(AccessRights.Read) && r.HasFlag(AccessRights.AppendTo);

            await _notifications.CreateNotificationAsync(
                userId: sentBy,
                title: ArchiveBellTitle,
                body: link ? ArchiveBellBodyWithLink : ArchiveBellBodyWithoutLink,
                category: "documents",
                actionUrl: link ? CommunicationFormLink(id) : null,
                regardingId: link ? id : null,
                actionTitle: link ? "Open email" : null,
                cancellationToken: ct).ConfigureAwait(false);

            _logger.LogInformation(CommunicationPostSendEvents.ArchiveBellRaised,
                "[COMM-POSTSEND] job {JobId}: the archive bell for communication {CommunicationId} went to user {UserId} (link {Linked}).",
                job.JobId, id, sentBy, link);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(CommunicationPostSendEvents.ArchiveBellNotCreated,
                "[COMM-POSTSEND] job {JobId}: the archive bell for communication {CommunicationId} was not created ({ExceptionType}).",
                job.JobId, id, ex.GetType().Name);
        }
    }

    /// <summary>Run 3 (K2): after a 409 archive_in_progress, the archive Document another archive created meanwhile, or null (also when
    /// the lookup faults: the 409 then stands).</summary>
    private async Task<Guid?> ArchivedMeanwhileAsync(Guid id, CancellationToken ct)
    {
        try
        {
            return await _communication.FindExistingArchiveDocumentAsync(id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>The communication-arrived emit (spine task 024): a seam so a test can count it. No-op when the producer is not composed.</summary>
    internal virtual Task EmitArrivedAsync(Guid communicationId, CancellationToken ct) =>
        _arrived?.EmitCommunicationArrivedAsync(communicationId, ct) ?? Task.CompletedTask;

    private void LogArchiveFailedFinal(JobContract job, Guid id, string exceptionType, string? errorCode) =>
        _logger.LogError(CommunicationPostSendEvents.ArchiveFailedFinal,
            "[COMM-POSTSEND] job {JobId}: the .eml of communication {CommunicationId} could not be archived and will not be retried " +
            "(attempt {Attempt}, delivery {Delivery}, {ExceptionType}, {ErrorCode}).",
            job.JobId, id, job.Attempt, job.DeliveryCount, exceptionType, errorCode);

    private static bool TryReadPayload(JobContract job, out CommunicationPostSendPayload payload)
    {
        payload = null!;
        if (job.Payload is null) return false;

        CommunicationPostSendPayload? read;
        try
        {
            read = job.Payload.Deserialize<CommunicationPostSendPayload>(PayloadOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (read is null || read.CommunicationId == Guid.Empty)
            return false;

        payload = read;
        return true;
    }
}
