using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
// Alias to resolve ambiguity between Services.Jobs.JobStatus and Models.Office.JobStatus
using JobStatus = Sprk.Bff.Api.Models.Office.JobStatus;

namespace Sprk.Bff.Api.Workers.Office;

/// <summary>
/// Background worker that finalizes document uploads by moving temporary files to SPE,
/// creating Document/EmailArtifact/AttachmentArtifact records, and updating job status.
/// </summary>
/// <remarks>
/// <para>
/// Runs in the BFF as a BackgroundService, governed by ADR-052 (ADR-004 A1 §6 named non-conforming consumer).
/// Per ADR-004, handlers are idempotent using IdempotencyKey for duplicate detection.
/// Per ADR-007, all SPE operations go through SpeFileStore facade.
/// </para>
/// <para>
/// Processing stages:
/// 1. Retrieve temporary file from blob storage
/// 2. Upload to SPE via SpeFileStore
/// 3. Create Document record in Dataverse with association
/// 4. Create EmailArtifact (for email saves) or AttachmentArtifact (for attachments)
/// 5. Update ProcessingJob status to "uploaded"
/// 6. Queue next stage (profile or indexing)
/// 7. Clean up temporary file
/// </para>
/// </remarks>
public class UploadFinalizationWorker : BackgroundService, IOfficeJobHandler
{
    private readonly ILogger<UploadFinalizationWorker> _logger;
    // SpeFileStore and IPostUploadIndexingEnqueuer are Scoped; this worker is a Singleton
    // BackgroundService/IOfficeJobHandler, so both are resolved per-message from _scopeFactory
    // at their use-sites (dotnet-10-upgrade task 020, R1) rather than captured on the ctor, so
    // the graph passes ValidateScopes. Each Service Bus message is an independent unit of work
    // and both are stateless facades — behavior is unchanged.
    private readonly ITenantCache _cache;
    private readonly ServiceBusClient _serviceBusClient;
    private readonly ServiceBusSenderCache _senderCache;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ServiceBusOptions _serviceBusOptions;
    private readonly GraphOptions _graphOptions;
    private readonly IDocumentDataverseService _documentService;
    private readonly IProcessingJobService _processingJobService;
    private readonly JobSubmissionService _jobSubmissionService;
    private readonly IConfiguration _configuration;

    /// <summary>Task 080 (write-path invariant I-6): the owner team for every document this worker creates.</summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownershipResolver;

    private const string QueueName = "office-upload-finalization";
    private const string ProfileQueueName = "office-profile";
    private const string IndexingQueueName = "office-indexing";
    private const int MaxConcurrentCalls = 5;
    private static readonly TimeSpan IdempotencyKeyTtl = TimeSpan.FromDays(7);

    /// <summary>
    /// The cache resource of the "processed" mark a finished finalization sets under its message key. Shared with
    /// <see cref="EmailAttachmentAddPlanner"/>, which reads the mark to tell a finalization that has not finished from one
    /// that has (task 138): one definition, so the writer and the reader cannot drift apart.
    /// </summary>
    internal const string ProcessedMarkResource = "office-upload-processed";

    /// <summary>
    /// #4848: the key of a second <see cref="ProcessedMarkResource"/> mark, for a save whose own mark is not set (yet): the document
    /// itself is done, its artifact included, but not all its attachments were saved, or its AI jobs are not queued (#4916). The
    /// message can then run again without making the artifact twice. It names the document too: messages queued before #4858 carry a key that two people's saves of one email to one record share.
    /// </summary>
    internal static string EmailItselfDoneKey(string messageKey, Guid emlDocumentId) =>
        $"{messageKey}:email-itself:{emlDocumentId:N}";

    /// <summary>
    /// #4916: the delivery at which a message whose retry cannot be sent is given up: below the queue's own limit
    /// (<c>maxDeliveryCount</c> 10, service-bus.bicep), past which the broker dead-letters it and the job's row would never end.
    /// </summary>
    internal const int LastDeliveryWithoutRetry = 8;

    /// <summary>The schema version of the <see cref="ProcessedMarkResource"/> mark.</summary>
    internal const int ProcessedMarkVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    // Document type choice values (match EmailToDocumentJobHandler)
    private const int DocumentTypeEmailAttachment = 100000007;
    private const int RelationshipTypeEmailAttachment = 100000000;
    private const int SourceTypeEmailAttachment = 659490004;

    /// <inheritdoc />
    public OfficeJobType JobType => OfficeJobType.UploadFinalization;

    public UploadFinalizationWorker(
        ILogger<UploadFinalizationWorker> logger,
        ITenantCache cache,
        ServiceBusClient serviceBusClient,
        IServiceScopeFactory scopeFactory,
        IOptions<ServiceBusOptions> serviceBusOptions,
        IOptions<GraphOptions> graphOptions,
        IDocumentDataverseService documentService,
        IProcessingJobService processingJobService,
        JobSubmissionService jobSubmissionService,
        IConfiguration configuration,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownershipResolver,
        ServiceBusSenderCache? senderCache = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _serviceBusClient = serviceBusClient ?? throw new ArgumentNullException(nameof(serviceBusClient));
        // The shared per-queue sender for the retry copy; null builds a private cache (standalone construction).
        _senderCache = senderCache ?? new ServiceBusSenderCache(serviceBusClient);
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _serviceBusOptions = serviceBusOptions?.Value ?? throw new ArgumentNullException(nameof(serviceBusOptions));
        _graphOptions = graphOptions?.Value ?? throw new ArgumentNullException(nameof(graphOptions));
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _processingJobService = processingJobService ?? throw new ArgumentNullException(nameof(processingJobService));
        _jobSubmissionService = jobSubmissionService ?? throw new ArgumentNullException(nameof(jobSubmissionService));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _ownershipResolver = ownershipResolver ?? throw new ArgumentNullException(nameof(ownershipResolver));
    }

    /// <summary>
    /// The owner team for a document this save creates — the one <c>SaveAsync</c> resolved and carried on the
    /// payload, or, when the payload predates task 080, the same resolver's answer for the save's association
    /// and user. Returns <see langword="null"/> when neither yields a team: the caller MUST NOT create the
    /// document, because an app-owned row lands in the ROOT business unit, unreachable by its own author.
    /// </summary>
    private Task<Guid?> ResolveDocumentOwnerTeamAsync(
        UploadFinalizationPayload payload,
        string userId,
        CancellationToken cancellationToken)
        => ResolveDocumentOwnerTeamAsync(_ownershipResolver, payload, userId, cancellationToken);

    /// <summary>
    /// The rule behind <see cref="ResolveDocumentOwnerTeamAsync(UploadFinalizationPayload, string, CancellationToken)"/>,
    /// static so it is assertable without constructing a Service Bus worker: the CARRIED team wins (so an email's
    /// attachment children match their parent), and only a payload without one asks the resolver.
    /// </summary>
    internal static async Task<Guid?> ResolveDocumentOwnerTeamAsync(
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownershipResolver,
        UploadFinalizationPayload payload,
        string userId,
        CancellationToken cancellationToken)
    {
        if (payload.OwningTeamId is { } carried && carried != Guid.Empty)
        {
            return carried;
        }

        // field-mapping-server-write-path-r1 task 015 (FR-09): every create asks ResolveOwnerAsync, the record-first
        // resolution. UAC task 194b R4-2: over the lookups the worker writes — the association (either spelling, mapped to
        // its column) and, for an Email or Attachment save, the communication the payload carries (the one every document
        // this worker creates is linked to; known, so no read) — the same question the save asks.
        var resolution = await ownershipResolver.ResolveOwnerAsync(
            Sprk.Bff.Api.Services.Office.OfficeDocumentPersistence.DocumentOwnershipOf(
                payload.AssociationType,
                payload.AssociationId,
                Sprk.Bff.Api.Services.Office.OfficeDocumentPersistence.IsEmailDerived(payload.ContentType)
                    ? payload.RelatedCommunicationId
                    : null,
                Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null),
            cancellationToken).ConfigureAwait(false);
        return resolution.IsOwned ? resolution.OwningTeamId : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogWarning(
            "🚀🚀🚀 UploadFinalizationWorker STARTING - listening on queue '{QueueName}' 🚀🚀🚀",
            QueueName);

        try
        {
            var processor = _serviceBusClient.CreateProcessor(QueueName, new ServiceBusProcessorOptions
            {
                MaxConcurrentCalls = MaxConcurrentCalls,
                AutoCompleteMessages = false,
                MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(10)
            });

            _logger.LogWarning("🔧 UploadFinalizationWorker: Service Bus processor created successfully");

            processor.ProcessMessageAsync += ProcessMessageAsync;
            processor.ProcessErrorAsync += ProcessErrorAsync;

            _logger.LogWarning("🔧 UploadFinalizationWorker: Message handlers attached, starting processor...");

            await processor.StartProcessingAsync(stoppingToken);

            _logger.LogWarning("✅✅✅ UploadFinalizationWorker STARTED SUCCESSFULLY and listening for messages ✅✅✅");

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning("UploadFinalizationWorker stopping gracefully");
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "❌❌❌ UploadFinalizationWorker FAILED TO START: {Error}", ex.Message);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(OfficeJobMessage message, CancellationToken cancellationToken)
    {
        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = message.JobId,
            ["CorrelationId"] = message.CorrelationId,
            ["UserId"] = message.UserId
        });

        _logger.LogInformation(
            "Processing upload finalization job {JobId}, attempt {Attempt}/{MaxAttempts}",
            message.JobId,
            message.Attempt,
            message.MaxAttempts);

        try
        {
            // Step 1: Check idempotency
            if (await IsAlreadyProcessedAsync(message.IdempotencyKey, cancellationToken))
            {
                _logger.LogInformation(
                    "Job {JobId} already processed (idempotency key: {IdempotencyKey}), skipping",
                    message.JobId,
                    message.IdempotencyKey);
                return JobOutcome.Success();
            }

            // Step 2: Deserialize payload
            var payload = DeserializePayload(message.Payload);
            if (payload == null)
            {
                return JobOutcome.Failure(
                    "OFFICE_INTERNAL",
                    "Failed to deserialize upload finalization payload",
                    retryable: false);
            }

            // Step 3: The file is ALWAYS already in SPE by the time this job runs.
            //
            // ── THE "TRADITIONAL UPLOAD FLOW" BRANCH WAS DELETED 2026-08-28. Reachability evidence:
            //    OfficeJobQueue.QueueUploadFinalizationAsync is the SOLE producer of
            //    UploadFinalizationPayload anywhere in the repo (the only two references to the type are
            //    that construction site and the record declaration itself), and it sets
            //        TempFileLocation = $"spe://{driveId}/{itemId}"
            //    unconditionally, from two non-nullable string parameters. So the old `isAlreadyInSpe`
            //    test was invariably true and the `else` branch — which downloaded a temp file via
            //    RetrieveTempFileAsync (itself only ever a stub returning an empty MemoryStream, GitHub
            //    #231) and re-uploaded it via a local UploadToSpeAsync — could never execute. Deleting it
            //    removed the LAST server-side upload path that prefixed a folder onto an SPE upload path
            //    (it honoured payload.FolderPath); the only live Office-save upload is now
            //    Services/Office/OfficeStorageUploader.UploadToSpeAsync, which writes flat.
            //
            //    RetrieveTempFileAsync, UploadToSpeAsync and the SpeUploadResult record went with it —
            //    each had exactly one caller, inside that branch. UploadFinalizationPayload.FolderPath
            //    went too; that branch was its only consumer.
            //
            //    A malformed or legacy queue message now FAILS EXPLICITLY here rather than silently
            //    taking a path that could not have worked anyway.
            if (payload.TempFileLocation is null
                || !payload.TempFileLocation.StartsWith("spe://", StringComparison.OrdinalIgnoreCase))
            {
                return JobOutcome.Failure(
                    "OFFICE_INTERNAL",
                    "TempFileLocation must be an spe://{driveId}/{itemId} reference — the synchronous save "
                    + $"path uploads to SPE before queueing. Got: '{payload.TempFileLocation ?? "(null)"}'.",
                    retryable: false);
            }

            Guid documentId;

            // Parse the SPE reference: spe://{driveId}/{itemId}
            var speRef = payload.TempFileLocation[6..]; // Remove "spe://" prefix
            var parts = speRef.Split('/', 2);
            if (parts.Length != 2)
            {
                return JobOutcome.Failure(
                    "OFFICE_INTERNAL",
                    $"Invalid SPE reference format: {payload.TempFileLocation}",
                    retryable: false);
            }

            var driveId = parts[0];
            var itemId = parts[1];

            // Task 138 (#2209): a re-save that adds attachments to an email already saved. Only the missing children.
            if (payload.AttachmentsOnly)
            {
                return await ProcessAttachmentsOnlyAsync(message, payload, driveId, itemId, cancellationToken);
            }

            _logger.LogInformation(
                "File already uploaded to SPE, skipping upload. DriveId={DriveId}, ItemId={ItemId}",
                driveId, itemId);

            await UpdateJobStatusAsync(
                message.JobId,
                JobStatus.Running,
                "FileAlreadyUploaded",
                50,
                cancellationToken);

            // Document record was already created by SaveAsync - use the passed DocumentId
            if (payload.DocumentId.HasValue && payload.DocumentId.Value != Guid.Empty)
            {
                documentId = payload.DocumentId.Value;
                _logger.LogInformation(
                    "Using Document ID from payload: {DocumentId}",
                    documentId);
            }
            else
            {
                // Fallback: should not happen in production, log warning
                _logger.LogWarning(
                    "DocumentId not provided in payload for already-uploaded file, creating new Document record");
                documentId = await CreateDocumentRecordAsync(
                    payload,
                    driveId,
                    itemId,
                    webUrl: null, // Not available in fallback path
                    message.UserId,
                    message.JobId,
                    cancellationToken);
            }

            await UpdateJobStatusAsync(
                message.JobId,
                JobStatus.Running,
                "RecordsCreated",
                60,
                cancellationToken);

            // Step 7: Process email attachments as child documents (if email with attachments). Before the artifact, which a retry
            // would create again.
            string? attachmentsNotSaved = null;
            string? attachmentsNotSavedRowMessage = null; // with the file names, which no log or dead letter may carry (task 168)
            var nothingToRetry = false;
            if (payload.ContentType == SaveContentType.Email && payload.EmailMetadata?.HasAttachments == true)
            {
                try
                {
                    await ProcessEmailAttachmentsAsync(
                        driveId,
                        itemId,
                        documentId,
                        payload,
                        message.UserId,
                        message.JobId,
                        cancellationToken,
                        isRetry: message.MayHaveRunBefore);
                }
                catch (AttachmentsNotSavedException ex) when (message.Attempt >= message.MaxAttempts || !ex.WorthRetrying)
                {
                    // Task 172: the last attempt, or (#4857) no attempt can save them. The email itself is saved, so the rest of its work
                    // is still done; the job ends Failed.
                    attachmentsNotSaved = ex.Message;
                    attachmentsNotSavedRowMessage = ex.RowMessage;
                    nothingToRetry = !ex.WorthRetrying;
                    _logger.LogError(ex, "Job {JobId}: the attachments of document {DocumentId} were not saved", message.JobId, documentId);
                }

                await UpdateJobStatusAsync(
                    message.JobId,
                    JobStatus.Running,
                    "AttachmentsProcessed",
                    65,
                    cancellationToken);
            }

            // Step 7.5: Create artifact records (EmailArtifact or AttachmentArtifact). #4848: not again when an earlier run of this
            // message made them and ended without all attachments.
            if (!await IsAlreadyProcessedAsync(EmailItselfDoneKey(message.IdempotencyKey, documentId), cancellationToken))
            {
                await CreateArtifactRecordsAsync(
                    payload,
                    documentId,
                    message.UserId,
                    cancellationToken);
            }

            // Step 8: the document itself is done. The save's own mark follows step 10, so a retry still queues what was not (#4916).
            await MarkAsProcessedAsync(EmailItselfDoneKey(message.IdempotencyKey, documentId), documentId, cancellationToken);

            // Step 9: Update job status to uploaded
            await UpdateJobStatusAsync(
                message.JobId,
                JobStatus.Running,
                "FileUploaded",
                70,
                cancellationToken,
                documentId);

            // Step 10: Queue next stage (profile or indexing)
            if (payload.TriggerAiProcessing)
            {
                try
                {
                    await QueueNextStageAsync(message, documentId, payload, driveId, itemId, cancellationToken);
                }
                catch (Exception ex) when (attachmentsNotSaved is not null && message.Attempt >= message.MaxAttempts)
                {
                    // The last attempt, and the job ends Failed below with the attachments' names, which matter more.
                    nothingToRetry = false;
                    _logger.LogError(ex, "Job {JobId}: the AI jobs of document {DocumentId} were not queued", message.JobId, documentId);
                }
            }

            // Not without its attachments: a dead-lettered message sent again must run. Unless that could never save them (#4857).
            if (attachmentsNotSaved is null || nothingToRetry)
            {
                await MarkAsProcessedAsync(message.IdempotencyKey, documentId, cancellationToken);
            }

            if (attachmentsNotSaved is not null)
            {
                await UpdateJobStatusAsync(
                    message.JobId,
                    JobStatus.Failed,
                    "Failed",
                    0,
                    cancellationToken,
                    documentId,
                    errorCode: "OFFICE_012",
                    errorMessage: attachmentsNotSavedRowMessage);
                return nothingToRetry ? JobOutcome.Success() : JobOutcome.Failure("OFFICE_012", attachmentsNotSaved, retryable: false);
            }

            if (payload.TriggerAiProcessing)
            {
                // Task 093 (spaarkeai-word-add-in-r1, #1084 follow-on, found 2026-10-03): THIS job's work ends here. The
                // follow-on AI work (profiling, and optionally RAG indexing / Insights ingest) runs on its own
                // ADR-004 jobs and persists its OWN outcome on the DOCUMENT (sprk_filesummarystatus,
                // sprk_searchindexed) via AppOnlyDocumentAnalysisJobHandler / RagIndexingJobHandler — never on
                // this sprk_processingjob row. Before this fix nothing ever closed the row once this branch was
                // taken (the only code that used to, ProfileSummaryWorker.CompleteJobAsync, is orphaned: it
                // listens on the legacy "office-profile" queue, and this method has queued to "sdap-jobs" via
                // JobSubmissionService since 2026-01-28 — see notes/093-job-row-and-telemetry.md §1). The row
                // therefore read Running/FileUploaded/70 forever for every save with AI processing on, which is
                // every real save (ribbon Quick Save always sends TriggerAiProcessing:true; the pane's default
                // processing options also evaluate true). Marking it Completed here, with a stage that names
                // what was handed on, makes ADR-017's "persist the final outcome" true at the ROW level. This
                // does NOT touch sprk_result (task 060's save-time view, the pane's own outcome) — the update
                // below carries the same five columns as the "no AI" branch, nothing more — so the pane's
                // behaviour is byte-for-byte unchanged (constraint: do not change what the pane reads).
                await UpdateJobStatusAsync(
                    message.JobId,
                    JobStatus.Completed,
                    "AiAnalysisQueued",
                    100,
                    cancellationToken,
                    documentId);
            }
            else
            {
                // No AI processing - mark job as complete
                await UpdateJobStatusAsync(
                    message.JobId,
                    JobStatus.Completed,
                    "Complete",
                    100,
                    cancellationToken,
                    documentId);
            }

            // Step 11: Clean up temporary file
            await CleanupTempFileAsync(payload.TempFileLocation, cancellationToken);

            _logger.LogInformation(
                "Upload finalization completed for job {JobId}, created document {DocumentId}",
                message.JobId,
                documentId);

            return JobOutcome.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Upload finalization failed for job {JobId}",
                message.JobId);

            // Update job status to failed if this is the last attempt
            if (message.Attempt >= message.MaxAttempts)
            {
                await UpdateJobStatusAsync(
                    message.JobId,
                    JobStatus.Failed,
                    "Failed",
                    0,
                    cancellationToken,
                    errorCode: "OFFICE_012",
                    errorMessage: ex.Message);
            }

            return JobOutcome.Failure(
                "OFFICE_012",
                $"Upload finalization failed: {ex.Message}",
                retryable: message.Attempt < message.MaxAttempts);
        }
    }

    /// <summary>
    /// Task 138 (#2209): the attachments-only finalization of a re-save that adds attachments to an email already saved as
    /// the <c>.eml</c> document the payload names. Creates the missing attachment children through the SAME
    /// <see cref="ProcessEmailAttachmentsAsync"/> → <see cref="ProcessSingleAttachmentAsync"/> as a first save, which skips
    /// any child that already exists (read again here, just before creating). Nothing else: the <c>.eml</c>, its email
    /// artifact and its profile/index were made by the first save.
    /// </summary>
    private async Task<JobOutcome> ProcessAttachmentsOnlyAsync(
        OfficeJobMessage message,
        UploadFinalizationPayload payload,
        string driveId,
        string itemId,
        CancellationToken cancellationToken)
    {
        if (payload.ContentType != SaveContentType.Email
            || payload.DocumentId is not { } emlDocumentId
            || emlDocumentId == Guid.Empty)
        {
            // Never the fallback create: that would make a second .eml.
            return JobOutcome.Failure(
                "OFFICE_INTERNAL",
                "An attachments-only finalization names the existing .eml document of an Email save.",
                retryable: false);
        }

        await UpdateJobStatusAsync(message.JobId, JobStatus.Running, "AddingAttachments", 50, cancellationToken);

        // #4857: an earlier run that ended with jobs not queued left what remains. Only those jobs are queued: what it did not create
        // stays the user's to add again, never created later from this message.
        var remains = message.MayHaveRunBefore ? await AddRemainderAsync(message.IdempotencyKey, cancellationToken) : null;
        IReadOnlyList<string> notCreated;
        IReadOnlyList<SavedAttachment> unfinished;
        if (remains is not null)
        {
            notCreated = remains.NotCreated;
            unfinished = await QueueRemainingJobsAsync(remains.Unfinished, cancellationToken);
        }
        else
        {
            (notCreated, unfinished) = await AddAttachmentsAsync(message, payload, driveId, itemId, emlDocumentId, cancellationToken);
        }

        if (unfinished.Count > 0)
        {
            await SetAddRemainderAsync(message.IdempotencyKey, new AddRemainder(notCreated, unfinished), cancellationToken);
            if (message.Attempt < message.MaxAttempts)
            {
                return JobOutcome.Failure("OFFICE_012", UnfinishedMessage(unfinished.Count), retryable: true);
            }

            _logger.LogError(
                "Attachments-only finalization for job {JobId}: the AI jobs of {Count} attachment(s) of document {DocumentId} were not queued",
                message.JobId, unfinished.Count, emlDocumentId);
            await UpdateJobStatusAsync(
                message.JobId,
                JobStatus.Failed,
                EmailAttachmentAddPlanner.AttachmentsIncompletePhase,
                100,
                cancellationToken,
                emlDocumentId,
                errorCode: "OFFICE_012",
                errorMessage: AttachmentsMessage(notCreated, unfinished.Select(a => a.Name).ToList()));
            return JobOutcome.Failure("OFFICE_012", UnfinishedMessage(unfinished.Count), retryable: false);
        }

        await MarkAsProcessedAsync(message.IdempotencyKey, emlDocumentId, cancellationToken);

        if (notCreated.Count > 0)
        {
            // Recorded, not retried: the job ends Failed with the names not created, and the status read reports this
            // stage (OfficeJobStatusService.ToEffectiveView), so the pane re-reads what is saved and shows those as unsaved.
            // The message itself is done: saving them again is a new add, which creates only what is still missing.
            _logger.LogWarning(
                "Attachments-only finalization for job {JobId} under .eml document {DocumentId} did not create {Count} of "
                + "the attachment(s) it was queued with",
                message.JobId,
                emlDocumentId,
                notCreated.Count);
            await UpdateJobStatusAsync(
                message.JobId,
                JobStatus.Failed,
                EmailAttachmentAddPlanner.AttachmentsIncompletePhase,
                100,
                cancellationToken,
                emlDocumentId,
                errorCode: EmailAttachmentAddPlanner.AttachmentsNotCreatedErrorCode,
                errorMessage: NotCreatedMessage(notCreated));
            return JobOutcome.Success();
        }

        await UpdateJobStatusAsync(
            message.JobId,
            JobStatus.Completed,
            EmailAttachmentAddPlanner.AttachmentsAddedPhase,
            100,
            cancellationToken,
            emlDocumentId);

        _logger.LogInformation(
            "Attachments-only finalization completed for job {JobId} under .eml document {DocumentId}",
            message.JobId,
            emlDocumentId);

        return JobOutcome.Success();
    }

    /// <summary>The add itself: what it did not create, and what it saved without its AI jobs.</summary>
    private async Task<(IReadOnlyList<string> NotCreated, IReadOnlyList<SavedAttachment> Unfinished)> AddAttachmentsAsync(
        OfficeJobMessage message,
        UploadFinalizationPayload payload,
        string driveId,
        string itemId,
        Guid emlDocumentId,
        CancellationToken cancellationToken)
    {
        var (notCreatedByContent, unfinished) = await ProcessEmailAttachmentsAsync(
            driveId,
            itemId,
            emlDocumentId,
            payload,
            message.UserId,
            message.JobId,
            cancellationToken,
            isRetry: message.MayHaveRunBefore);

        // Task 141 review (F2): the create loop above logs and swallows a failed attachment (an SPE upload or row create that
        // failed, an owner team that could not be resolved), so whether the add worked is read from what is STORED: every name
        // it was queued with must now have a child under the .eml. Task 145: a REPEATED name already had a child before this
        // add, so the name check cannot see it; the create step reports each such attachment it did not create (a failed
        // upload or create, a saved state it could not read, a pick no stored part matches, or a fault before the loop).
        var notCreated = (await AttachmentNamesWithoutAChildAsync(emlDocumentId, SelectedNames(payload), cancellationToken))
            .Concat(notCreatedByContent)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (notCreated, unfinished);
    }

    /// <summary>The names of the attachments a payload selects, or <see langword="null"/> for every one.</summary>
    private static IReadOnlyList<string>? SelectedNames(UploadFinalizationPayload payload) =>
        payload.EmailMetadata?.SelectedAttachments?.Select(p => p.FileName).ToList()
            ?? payload.EmailMetadata?.SelectedAttachmentFileNames;

    /// <summary>#4857: a saved attachment whose profile or index job is not queued.</summary>
    private sealed record SavedAttachment(Guid DocumentId, string Name);

    /// <summary>#4857: what a run of an add left: the names it did not create, and the saved attachments without their jobs.</summary>
    private sealed record AddRemainder(IReadOnlyList<string> NotCreated, IReadOnlyList<SavedAttachment> Unfinished);

    private static string AddRemainderKey(string idempotencyKey) => $"{idempotencyKey}:add-remainder";

    /// <summary>What an earlier run of this add left. Kept beside the processed mark, so it is also there when the broker delivers the
    /// same message again because its retry could not be sent.</summary>
    private async Task<AddRemainder?> AddRemainderAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        await _cache.GetAsync<string>(
            GetTenantIdForCache(), resource: ProcessedMarkResource, id: AddRemainderKey(idempotencyKey), version: ProcessedMarkVersion,
            ct: cancellationToken) is { Length: > 0 } json
            ? JsonSerializer.Deserialize<AddRemainder>(json, JsonOptions)
            : null;

    private Task SetAddRemainderAsync(string idempotencyKey, AddRemainder remainder, CancellationToken cancellationToken) =>
        _cache.SetAsync<string>(
            GetTenantIdForCache(), resource: ProcessedMarkResource, id: AddRemainderKey(idempotencyKey), version: ProcessedMarkVersion,
            value: JsonSerializer.Serialize(remainder, JsonOptions), ttl: IdempotencyKeyTtl, ct: cancellationToken);

    /// <summary>Queues the jobs of <paramref name="attachments"/> from their rows as they are now; a deleted one needs none.</summary>
    /// <returns>Those still not queued, or whose row could not be read.</returns>
    private async Task<IReadOnlyList<SavedAttachment>> QueueRemainingJobsAsync(
        IReadOnlyList<SavedAttachment> attachments, CancellationToken cancellationToken)
    {
        var left = new List<SavedAttachment>();
        foreach (var attachment in attachments)
        {
            try
            {
                if (await _documentService.GetDocumentAsync(attachment.DocumentId.ToString(), cancellationToken) is { } row
                    && !await QueueJobsOfAsync(row, cancellationToken))
                {
                    left.Add(attachment);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not read attachment document {DocumentId} to queue its AI jobs", attachment.DocumentId);
                left.Add(attachment);
            }
        }

        return left;
    }

    /// <summary>Queues the profile and index jobs of a saved attachment. True also when its row has no file to read.</summary>
    private async Task<bool> QueueJobsOfAsync(DocumentEntity row, CancellationToken cancellationToken) =>
        !Guid.TryParse(row.Id, out var documentId)
        || string.IsNullOrEmpty(row.GraphDriveId) || string.IsNullOrEmpty(row.GraphItemId)
        || await QueueAttachmentJobsAsync(
            documentId, row.GraphDriveId, row.GraphItemId, row.FileName ?? row.Name ?? string.Empty, cancellationToken);

    /// <summary>
    /// Task 141 review (F2): the names in <paramref name="queuedNames"/> that have no child document under
    /// <paramref name="emlDocumentId"/> (<see cref="EmailAttachmentAddPlanner.IsAlreadySaved"/>, the rule the add was planned
    /// by). A read that fails cannot confirm any of them, so it returns them all.
    /// </summary>
    private async Task<IReadOnlyList<string>> AttachmentNamesWithoutAChildAsync(
        Guid emlDocumentId,
        IReadOnlyCollection<string>? queuedNames,
        CancellationToken cancellationToken)
    {
        var names = (queuedNames ?? Array.Empty<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
        {
            return names;
        }

        try
        {
            var children = (await _documentService.GetDocumentsByParentAsync(emlDocumentId, cancellationToken)).ToList();
            return names.Where(name => !children.Any(child => EmailAttachmentAddPlanner.IsAlreadySaved(child, name))).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Could not read the children of .eml document {DocumentId} after adding attachments; recording none as added",
                emlDocumentId);
            return names;
        }
    }

    /// <summary>The <c>sprk_errormessage</c> of an add that did not create every attachment: the names, bounded in length.</summary>
    private static string NotCreatedMessage(IReadOnlyList<string> notCreated) => AttachmentsMessage(notCreated, []);

    /// <summary>#4857: the same, with the attachments that are saved but whose profile or index job could not be queued.</summary>
    private static string AttachmentsMessage(IReadOnlyList<string> notCreated, IReadOnlyList<string> unfinished)
    {
        const int MaxLength = 1_000;
        var message = string.Join(". ", new[]
        {
            notCreated.Count > 0 ? $"Not added: {string.Join(", ", notCreated)}" : null,
            unfinished.Count > 0 ? $"Saved, but not profiled or indexed: {string.Join(", ", unfinished)}" : null,
        }.Where(part => part is not null));
        return message.Length <= MaxLength ? message : message[..(MaxLength - 1)] + "…";
    }

    /// <summary>#4857: what a log or dead letter says of them: no file name (task 168).</summary>
    private static string UnfinishedMessage(int count) =>
        $"The AI profile or search indexing job of {count} saved attachment(s) could not be queued.";

    /// <summary>#4868: the job in a received message, with the broker's own count of its deliveries.</summary>
    internal static OfficeJobMessage? ReadMessage(ServiceBusReceivedMessage received) =>
        JsonSerializer.Deserialize<OfficeJobMessage>(received.Body.ToString(), JsonOptions) is { } message
            ? message with { DeliveryCount = received.DeliveryCount }
            : null;

    /// <summary>One delivery: runs the job, then completes, retries or dead-letters its message.</summary>
    internal async Task ProcessMessageAsync(ProcessMessageEventArgs args)
    {
        _logger.LogWarning(
            "📨 UploadFinalizationWorker: Received message {MessageId}, Delivery Count: {DeliveryCount}",
            args.Message.MessageId,
            args.Message.DeliveryCount);

        OfficeJobMessage? message = null;

        try
        {
            message = ReadMessage(args.Message);
            if (message == null)
            {
                _logger.LogError("Failed to deserialize message, dead-lettering");
                await args.DeadLetterMessageAsync(
                    args.Message,
                    deadLetterReason: "InvalidMessage",
                    deadLetterErrorDescription: "Failed to deserialize message payload");
                return;
            }

            _logger.LogWarning(
                "📋 UploadFinalizationWorker: Processing job {JobId}, type {JobType}, attempt {Attempt}",
                message.JobId,
                message.JobType,
                message.Attempt);

            // Verify this is the correct job type
            if (message.JobType != OfficeJobType.UploadFinalization)
            {
                _logger.LogWarning(
                    "Received message with unexpected job type {JobType}, expected UploadFinalization",
                    message.JobType);
                await args.DeadLetterMessageAsync(
                    args.Message,
                    deadLetterReason: "WrongJobType",
                    deadLetterErrorDescription: $"Expected UploadFinalization, got {message.JobType}");
                return;
            }

            var outcome = await ProcessAsync(message, args.CancellationToken);

            if (outcome.IsSuccess)
            {
                await args.CompleteMessageAsync(args.Message, args.CancellationToken);
            }
            else if (outcome.Retryable && message.Attempt < message.MaxAttempts)
            {
                // Retry with exponential backoff
                await RetryJobAsync(message, args, outcome);
            }
            else
            {
                // Non-retryable or max attempts reached - dead letter
                await args.DeadLetterMessageAsync(
                    args.Message,
                    deadLetterReason: outcome.ErrorCode ?? "ProcessingFailed",
                    deadLetterErrorDescription: outcome.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unhandled exception processing message for job {JobId}",
                message?.JobId);

            await args.DeadLetterMessageAsync(
                args.Message,
                deadLetterReason: "UnhandledException",
                deadLetterErrorDescription: ex.Message);
        }
    }

    private Task ProcessErrorAsync(ProcessErrorEventArgs args)
    {
        _logger.LogError(
            args.Exception,
            "Service Bus error on queue {QueueName}: {ErrorSource}",
            QueueName,
            args.ErrorSource);

        return Task.CompletedTask;
    }

    private async Task RetryJobAsync(
        OfficeJobMessage message,
        ProcessMessageEventArgs args,
        JobOutcome outcome)
    {
        // Calculate exponential backoff delay
        var delay = TimeSpan.FromSeconds(Math.Pow(2, message.Attempt) * 5);

        _logger.LogWarning(
            "Retrying job {JobId} in {Delay} seconds (attempt {Attempt}/{MaxAttempts}), reason: {ErrorMessage}",
            message.JobId,
            delay.TotalSeconds,
            message.Attempt + 1,
            message.MaxAttempts,
            outcome.ErrorMessage);

        // Create retry message with incremented attempt
        var retryMessage = message with { Attempt = message.Attempt + 1 };
        var sender = _senderCache.Get(QueueName);

        var sbMessage = new ServiceBusMessage(JsonSerializer.Serialize(retryMessage, JsonOptions))
        {
            MessageId = $"{message.JobId}-{retryMessage.Attempt}",
            CorrelationId = message.CorrelationId,
            ContentType = "application/json",
            Subject = message.JobType.ToString(),
            ScheduledEnqueueTime = DateTimeOffset.UtcNow.Add(delay),
            ApplicationProperties =
            {
                ["JobType"] = message.JobType.ToString(),
                ["Attempt"] = retryMessage.Attempt,
                ["UserId"] = message.UserId
            }
        };

        try
        {
            await sender.SendMessageAsync(sbMessage);
        }
        catch (Exception ex)
        {
            // #4916: the queue that refused a job may refuse the retry too. The broker then delivers this message again, and the
            // delivery count makes that a retry. After the same wait, so a short outage does not use up every delivery.
            _logger.LogError(
                ex, "The retry of job {JobId} could not be sent (delivery {DeliveryCount})", message.JobId, message.DeliveryCount);
            if (message.DeliveryCount >= LastDeliveryWithoutRetry)
            {
                await UpdateJobStatusAsync(
                    message.JobId, JobStatus.Failed, "Failed", 0, args.CancellationToken,
                    errorCode: outcome.ErrorCode, errorMessage: outcome.ErrorMessage);
                await args.DeadLetterMessageAsync(
                    args.Message, deadLetterReason: outcome.ErrorCode ?? "ProcessingFailed", deadLetterErrorDescription: outcome.ErrorMessage);
                return;
            }

            await Task.Delay(delay, args.CancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await args.AbandonMessageAsync(args.Message);
            return;
        }

        // Complete the original message since we've scheduled a retry
        await args.CompleteMessageAsync(args.Message);
    }

    private async Task<bool> IsAlreadyProcessedAsync(string idempotencyKey, CancellationToken cancellationToken)
    {
        var tenantId = GetTenantIdForCache();
        var cached = await _cache.GetAsync<string>(
            tenantId,
            resource: ProcessedMarkResource,
            id: idempotencyKey,
            version: ProcessedMarkVersion,
            ct: cancellationToken);
        return !string.IsNullOrEmpty(cached);
    }

    private async Task MarkAsProcessedAsync(
        string idempotencyKey,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        var tenantId = GetTenantIdForCache();
        await _cache.SetAsync<string>(
            tenantId,
            resource: ProcessedMarkResource,
            id: idempotencyKey,
            version: ProcessedMarkVersion,
            value: documentId.ToString(),
            ttl: IdempotencyKeyTtl,
            ct: cancellationToken);
    }

    /// <summary>
    /// Resolves the BFF's tenant ID from configuration for cache scoping.
    /// Per ADR-029 the BFF is single-tenant per Redis instance; this tenant ID
    /// is the BFF's own AAD tenant (TENANT_ID or AzureAd:TenantId).
    /// Falls back to "bff" if neither is configured (defensive — should not happen in deployed envs).
    /// </summary>
    private string GetTenantIdForCache() => TenantIdForCache(_configuration);

    /// <summary>The cache tenant id, for the readers of the <see cref="ProcessedMarkResource"/> mark.</summary>
    internal static string TenantIdForCache(IConfiguration configuration)
    {
        var tenantId = configuration["TENANT_ID"] ?? configuration["AzureAd:TenantId"];
        return string.IsNullOrWhiteSpace(tenantId) ? "bff" : tenantId;
    }

    private static UploadFinalizationPayload? DeserializePayload(JsonElement payload)
    {
        try
        {
            return payload.Deserialize<UploadFinalizationPayload>(JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    // RetrieveTempFileAsync + UploadToSpeAsync DELETED 2026-08-28 — both had exactly one caller, inside
    // the unreachable "traditional upload flow" branch removed from ProcessAsync (see the reachability
    // note there). UploadToSpeAsync was also the last server-side upload site that prefixed a folder onto
    // an SPE upload path; RetrieveTempFileAsync had never been implemented (GitHub #231) and returned an
    // empty MemoryStream, so the branch could not have worked even if it had been reachable.

    private async Task<Guid> CreateDocumentRecordAsync(
        UploadFinalizationPayload payload,
        string driveId,
        string itemId,
        string? webUrl,
        string userId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var hasAssociation = !string.IsNullOrEmpty(payload.AssociationType) && payload.AssociationId.HasValue;
        _logger.LogDebug(
            hasAssociation
                ? "Creating Document record with association {AssociationType}:{AssociationId}"
                : "Creating Document record without association (document-only save)",
            payload.AssociationType ?? "none",
            payload.AssociationId);

        // Task 080: owned by a BU default owner team, never the app user. Refuse rather than create app-owned —
        // this throw fails the message, the same outcome as any other failed create on this path.
        var owningTeamId = await ResolveDocumentOwnerTeamAsync(payload, userId, cancellationToken)
            ?? throw new InvalidOperationException(
                "No owner team could be resolved for this save's document; refusing to create it app-owned "
                + "(task 080). See the preceding RecordOwnershipResolver warning for which link broke.");

        // Step 1: Create the base document record using IDataverseService
        var createRequest = new Spaarke.Dataverse.CreateDocumentRequest
        {
            Name = payload.FileName ?? "Untitled Document",
            ContainerId = payload.ContainerId,
            Description = payload.ContentType == SaveContentType.Email
                ? payload.EmailMetadata?.Subject
                : payload.AttachmentMetadata?.OriginalFileName,
            OwningTeamId = owningTeamId,
            // Task 146 c1-r1 (owner round 13 item 9): the saving user, carried by SaveAsync with the team.
            CreatedByPersonId = payload.CreatedByPersonId,
            // Task 030b: the SPE pointer is part of the CREATE; the item was uploaded before this runs.
            FilePointer = new Spaarke.Dataverse.DocumentFilePointer(driveId, itemId, webUrl),
            // Task 155g: the email classification is part of the CREATE, as in the save's own create: an Email payload's .eml is
            // its archive; an Attachment payload (an attachment saved on its own) is an Email Attachment.
            IsEmailArchive = payload.ContentType == SaveContentType.Email && payload.EmailMetadata != null ? true : null,
            SourceType = payload.ContentType == SaveContentType.Attachment
                ? Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeEmailAttachment
                : null,
        };

        // Task 155c: the filing and Access Permission the save decided for its .eml under the communication, carried on the
        // payload (null for a message from before task 155c, and for every save that decides none). Never decided again here.
        // Task 155g: an Attachment payload (an attachment saved on its own) carries its own decision under its parent email's
        // communication, applied exactly as an Email payload's.
        var carried = CarriedEmailFiling(payload, payload.RelatedCommunicationId, payload.EmailFilingDecision, out var plannedOn);
        ThrowIfFiledWithoutItsTeam(payload, carried);

        // Task 030b (FR-18): the association is part of the create, the same column the owner question above was asked over
        // (shared with attachment children so they inherit the same "File to" association). Task 155c: a .eml (task 155g: or an
        // attachment saved on its own) filed like its Resolved communication carries the communication's filing instead (below),
        // never the pick.
        if (carried is not { IsFiled: true })
        {
            ApplyAssociationLookup(createRequest, payload.AssociationType, payload.AssociationId);
        }

        // Task 130 (#2126): an Email or Attachment document is created linked to the email's communication the save
        // carried, or Restricted when it carried none — the same rule as the save's own create. Task 155c: with the carried
        // Access Permission (or the provisional Restricted the save fell back to), through the one setter.
        var createdRestricted = OfficeDocumentPersistence.IsEmailDerived(payload.ContentType)
            && OfficeDocumentPersistence.ApplyEmailCommunicationOutcome(
                createRequest, payload.RelatedCommunicationId, linkedAccess: carried?.Access);

        ApplyCarriedFilingTargets(createRequest, carried);

        var documentIdString = await _documentService.CreateDocumentAsync(createRequest, cancellationToken);
        var documentId = Guid.Parse(documentIdString);

        if (createdRestricted)
        {
            OfficeDocumentPersistence.LogCreatedRestricted(
                _logger, documentId, jobId,
                payload.ContentType == SaveContentType.Email
                    ? OfficeDocumentPersistence.HasUsableMessageId(payload.EmailMetadata?.InternetMessageId)
                    : null); // an Attachment payload carries no Message-ID: unknown, not "False"
        }

        await AfterCarriedFilingCreateAsync(documentId, payload.RelatedCommunicationId, carried, plannedOn, jobId);

        _logger.LogInformation(
            "Document record created in Dataverse: DocumentId={DocumentId}",
            documentId);

        // Step 2: Update the document with its metadata (never the association or the SPE pointer: task 030b, both are in the create)
        var updateRequest = new Spaarke.Dataverse.UpdateDocumentRequest
        {
            FileName = payload.FileName,
            FileSize = payload.FileSize,
            MimeType = payload.MimeType,
            FileType = ExtractFileExtension(payload.FileName),
            HasFile = true
        };

        // Set email-specific fields if this is an email save
        if (payload.ContentType == SaveContentType.Email && payload.EmailMetadata != null)
        {
            updateRequest.EmailSubject = payload.EmailMetadata.Subject;
            updateRequest.EmailFrom = payload.EmailMetadata.SenderEmail;
            updateRequest.EmailTo = payload.EmailMetadata.RecipientsJson;
            updateRequest.EmailDate = payload.EmailMetadata.SentDate?.DateTime; // Convert DateTimeOffset to DateTime
            updateRequest.EmailBody = payload.EmailMetadata.BodyPreview;
            updateRequest.EmailMessageId = payload.EmailMetadata.InternetMessageId;
            updateRequest.EmailConversationIndex = payload.EmailMetadata.ConversationId;
            // Task 155g: IsEmailArchive is written in the create above (one writer), no longer here.
        }

        await _documentService.UpdateDocumentAsync(documentIdString, updateRequest, cancellationToken);

        _logger.LogInformation(
            "Document record updated with metadata (pointer written in the create): DocumentId={DocumentId}, DriveId={DriveId}, ItemId={ItemId}",
            documentId,
            driveId,
            itemId);

        return documentId;
    }

    private async Task CreateArtifactRecordsAsync(
        UploadFinalizationPayload payload,
        Guid documentId,
        string userId,
        CancellationToken cancellationToken)
    {
        if (!(payload.ContentType == SaveContentType.Email && payload.EmailMetadata != null)
            && !(payload.ContentType == SaveContentType.Attachment && payload.AttachmentMetadata != null))
        {
            return;
        }

        // Task 146: an artifact is content of its document — owned by the same team (the carried team wins, exactly
        // as for the document itself). Refuse rather than create it app-owned in the root business unit.
        var owningTeamId = await ResolveDocumentOwnerTeamAsync(payload, userId, cancellationToken)
            ?? throw new InvalidOperationException(
                "No owner team could be resolved for this save's artifact record; refusing to create it app-owned "
                + "(task 146). See the preceding RecordOwnershipResolver warning for which link broke.");

        if (payload.ContentType == SaveContentType.Email && payload.EmailMetadata != null)
        {
            await CreateEmailArtifactAsync(
                payload.EmailMetadata, documentId, owningTeamId, cancellationToken, payload.CreatedByPersonId);
        }
        else if (payload.ContentType == SaveContentType.Attachment && payload.AttachmentMetadata != null)
        {
            await CreateAttachmentArtifactAsync(
                payload.AttachmentMetadata, documentId, owningTeamId, cancellationToken, payload.CreatedByPersonId);
        }
    }

    private async Task CreateEmailArtifactAsync(
        EmailArtifactPayload metadata,
        Guid documentId,
        Guid owningTeamId,
        CancellationToken cancellationToken,
        Guid? createdByPersonId = null)
    {
        // Task 130: ids only — the subject is email content and stays out of the logs.
        _logger.LogDebug(
            "Creating EmailArtifact for document {DocumentId}",
            documentId);

        // Map importance (0=Low, 1=Normal, 2=High) to sprk_emailartifact.sprk_priority
        // option values. These MUST match the live option set — Urgent(100000000),
        // High(100000001), Medium(100000002), Low(100000003). The prior values
        // (192350001-3) are not in the option set, so Dataverse rejected every
        // EmailArtifact create with AADSTS-style "outside the valid range", aborting
        // the save job (no .eml document, no SPE file). Confirmed via App Insights
        // 2026-08-31 (job 237a5c8d). Pre-existing on master.
        var priorityValue = metadata.Importance switch
        {
            0 => 100000003, // Low
            1 => 100000002, // Medium (Normal)
            2 => 100000001, // High
            _ => 100000002  // Default to Medium
        };

        var request = new
        {
            Name = $"{metadata.Subject} - {metadata.SentDate:yyyy-MM-dd}",
            // Subject removed - field doesn't exist in sprk_emailartifact entity (subject is in Name field)
            Sender = metadata.SenderEmail,
            Recipients = metadata.RecipientsJson,
            SentDate = metadata.SentDate,
            ReceivedDate = metadata.ReceivedDate,
            MessageId = metadata.InternetMessageId,
            ConversationId = metadata.ConversationId,
            BodyPreview = metadata.BodyPreview,
            HasAttachments = metadata.HasAttachments,
            Priority = priorityValue, // Changed from Importance to Priority per Dataverse schema
            DocumentId = documentId,
            OwningTeamId = owningTeamId, // task 146 → ownerid
            CreatedByPersonId = createdByPersonId, // task 146 c1-r1 → sprk_createdbyperson (the seam skips null)
        };

        var emailArtifactId = await _processingJobService.CreateEmailArtifactAsync(request, cancellationToken);

        _logger.LogInformation(
            "EmailArtifact created: EmailArtifactId={EmailArtifactId}, DocumentId={DocumentId}",
            emailArtifactId,
            documentId);
    }

    private async Task CreateAttachmentArtifactAsync(
        AttachmentArtifactPayload metadata,
        Guid documentId,
        Guid owningTeamId,
        CancellationToken cancellationToken,
        Guid? createdByPersonId = null)
    {
        _logger.LogDebug(
            "Creating AttachmentArtifact for document {DocumentId}, extension: {Extension}",
            documentId,
            UploadSessionManager.ExtensionOf(metadata.OriginalFileName));

        var request = new
        {
            Name = metadata.OriginalFileName,
            OriginalFilename = metadata.OriginalFileName,
            ContentType = metadata.ContentType,
            Size = (int)metadata.Size, // Convert long to int for Dataverse
            IsInline = metadata.IsInline,
            EmailArtifactId = metadata.EmailArtifactId,
            DocumentId = documentId,
            OwningTeamId = owningTeamId, // task 146 → ownerid
            CreatedByPersonId = createdByPersonId, // task 146 c1-r1 → sprk_createdbyperson (the seam skips null)
        };

        var attachmentArtifactId = await _processingJobService.CreateAttachmentArtifactAsync(request, cancellationToken);

        _logger.LogInformation(
            "AttachmentArtifact created: AttachmentArtifactId={AttachmentArtifactId}, DocumentId={DocumentId}",
            attachmentArtifactId,
            documentId);
    }

    private async Task UpdateJobStatusAsync(
        Guid jobId,
        JobStatus status,
        string phase,
        int progress,
        CancellationToken cancellationToken,
        Guid? documentId = null,
        string? errorCode = null,
        string? errorMessage = null)
    {
        _logger.LogDebug(
            "Updating job status: JobId={JobId}, Status={Status}, Phase={Phase}, Progress={Progress}%",
            jobId,
            status,
            phase,
            progress);

        try
        {
            // Map JobStatus enum to Dataverse option set value
            var dataverseStatus = status switch
            {
                JobStatus.Queued => 0,
                JobStatus.Running => 1,
                JobStatus.Completed => 2,
                JobStatus.Failed => 3,
                JobStatus.Cancelled => 4,
                _ => 1 // Default to Running
            };

            // Update ProcessingJob record in Dataverse
            var updateRequest = new
            {
                Status = dataverseStatus,
                Progress = progress,
                CurrentStage = phase,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                CompletedDate = status is JobStatus.Completed or JobStatus.Failed
                    ? DateTime.UtcNow
                    : (DateTime?)null
            };

            await _processingJobService.UpdateProcessingJobAsync(jobId, updateRequest, cancellationToken);

            _logger.LogInformation(
                "ProcessingJob {JobId} updated in Dataverse: Status={Status}, Progress={Progress}%",
                jobId,
                status,
                progress);
        }
        catch (Exception ex)
        {
            // Log but don't fail - job status update is not critical path
            _logger.LogWarning(
                ex,
                "Failed to update ProcessingJob {JobId} in Dataverse, continuing",
                jobId);
        }
    }

    /// <summary>
    /// Queues the document's profile job and, when asked for, its index and insights jobs. #4916: throws when the profile or the index
    /// job was not queued, so the save is retried. Each job carries its own key, so its handler skips one that was queued twice.
    /// </summary>
    private async Task QueueNextStageAsync(
        OfficeJobMessage originalMessage,
        Guid documentId,
        UploadFinalizationPayload payload,
        string driveId,
        string itemId,
        CancellationToken cancellationToken)
    {
        var aiOptions = payload.AiOptions ?? new AiProcessingOptions();

        // Task 029 (spaarkeai-word-add-in-r1): a VERSION save must re-profile and re-index. It keeps the first save's
        // document id and drive item, so the per-document / per-item keys would be answered "already processed" by
        // the handlers (7-day marks) and de-duplicated by Service Bus (MessageId = key) — the new version would never
        // be analysed or indexed. Its keys therefore carry THIS save's discriminator (its ProcessingJob id, stamped
        // only by the version-save path): a redelivery or retry of the same save repeats it and still skips; every
        // new save — even one whose bytes repeat an earlier version — has its own. Every other save carries none and
        // keeps its key string byte-for-byte. The format lives on the handler that reads it (task 068 shares it with
        // the Generate Profile request).
        var versionSaveJobId = payload.VersionSaveJobId;
        var analysisIdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(documentId, versionSaveJobId);

        _logger.LogWarning(
            "🔵 Queueing AI analysis to sdap-jobs queue (AppOnlyDocumentAnalysis) for job {JobId}, document {DocumentId}. ProfileSummary={ProfileSummary}, RagIndex={RagIndex}, VersionSaveJobId={VersionSaveJobId}",
            originalMessage.JobId,
            documentId,
            aiOptions.ProfileSummary,
            aiOptions.RagIndex,
            versionSaveJobId?.ToString() ?? "(none)");

        // Use the EXACT SAME pattern as EmailToDocumentJobHandler.EnqueueAiAnalysisJobAsync()
        // This ensures correct camelCase serialization via JobSubmissionService
        var analysisJob = new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName, // Use constant, same as EmailToDocumentJobHandler
            SubjectId = documentId.ToString(),
            CorrelationId = Activity.Current?.Id ?? originalMessage.CorrelationId ?? Guid.NewGuid().ToString(),
            IdempotencyKey = analysisIdempotencyKey,
            Attempt = 1,
            MaxAttempts = 3,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                DocumentId = documentId,
                Source = "OfficeAddin",
                EnqueuedAt = DateTimeOffset.UtcNow
            }))
        };

        // Use JobSubmissionService - the SAME proven service that EmailToDocumentJobHandler uses
        // This handles camelCase serialization, Service Bus message formatting, and all edge cases
        try
        {
            await _jobSubmissionService.SubmitJobAsync(analysisJob, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"The document is saved, but its AI profile job could not be queued ({ex.GetType().Name}).", ex);
        }

        _logger.LogWarning(
            "✅ Queued AI analysis job {AnalysisJobId} for document {DocumentId} to sdap-jobs (AppOnlyDocumentAnalysis) via JobSubmissionService",
            analysisJob.JobId,
            documentId);

        // Also queue RAG indexing if requested (same pattern as EmailToDocumentJobHandler)
        string? indexNotQueued = null;
        if (aiOptions.RagIndex)
        {
            indexNotQueued = await EnqueueRagIndexingAsync(driveId, itemId, documentId, payload.FileName, versionSaveJobId, cancellationToken);
        }

        // Insights Engine Phase 1 — D-P8 SPE-upload consumer (task 050).
        // Default OFF for Phase 1; D-P16 smoke test (task 070) flips it on for fixtures.
        // Production rollout pending per-document cost cap signoff
        // (see projects/ai-spaarke-insights-engine-r1/notes/cost-projection-d-p8.md).
        if (aiOptions.InsightsIngest)
        {
            await EnqueueInsightsIngestAsync(documentId, payload, cancellationToken);
        }

        if (indexNotQueued is not null)
        {
            throw new InvalidOperationException(
                $"The document is saved, but its search indexing job could not be queued ({indexNotQueued}).");
        }
    }

    private async Task CleanupTempFileAsync(string location, CancellationToken cancellationToken)
    {
        _logger.LogDebug("Cleaning up temporary file at {Location}", location);

        // TRACKED: GitHub #231 - Implement blob deletion
        // This would:
        // 1. Parse the blob URL
        // 2. Delete using BlobClient.DeleteIfExistsAsync

        await Task.Delay(10, cancellationToken);

        _logger.LogDebug("Temporary file cleaned up");
    }

    /// <summary>
    /// Processes email attachments as child documents.
    /// Downloads .eml from SPE, extracts attachments, uploads each to SPE,
    /// and creates child Document records with parent-child relationships.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Follows the same pattern as EmailToDocumentJobHandler.ProcessAttachmentsAsync.
    /// An attachment that is not saved does not undo the email. On a first save it fails the job, which is retried for what is
    /// still missing and ends as Failed with the names (#4848); an add reports it instead (see the returns).
    /// </para>
    /// <para>
    /// Child documents are linked to the parent via sprk_ParentDocumentLookup.
    /// Uses AttachmentFilterService to filter out noise (signatures, tracking pixels).
    /// </para>
    /// </remarks>
    /// <returns>Task 145: in an attachments-only add, the names of queued attachments this run did not create that the caller's
    /// name check (<see cref="AttachmentNamesWithoutAChildAsync"/>) cannot see, because a child of a REPEATED name
    /// (<see cref="EmailAttachmentAddPlanner.IsRepeatedName"/>) already exists: a repeated-name part whose upload or create failed or
    /// whose saved state could not be read (<see cref="EmailAttachmentAddPlanner.DecideAddAsync"/>), a pick that matched no stored
    /// part, and — when the run stopped before deciding (the <c>.eml</c> could not be read, or a fault) — every queued pick that
    /// carries a hash. Decided from what this run did, never by re-reading an attachment's stream after its upload. Empty on a
    /// first save. #4857: and the saved attachments whose profile or index job could not be queued (a first save throws those too).</returns>
    private async Task<(IReadOnlyList<string> NotCreated, IReadOnlyList<SavedAttachment> Unfinished)> ProcessEmailAttachmentsAsync(
        string driveId,
        string itemId,
        Guid parentDocumentId,
        UploadFinalizationPayload payload,
        string userId,
        Guid jobId,
        CancellationToken cancellationToken,
        bool isRetry = false)
    {
        _logger.LogInformation(
            "Processing email attachments for document {DocumentId}",
            parentDocumentId);

        // Task 145 (review S1): what an add did not create that the caller's name check cannot see (see the returns).
        var notCreated = new List<string>();
        var hashedPicks = new List<string>();
        var unfinished = new List<SavedAttachment>(); // #4857: saved, but a profile or index job is not queued
        // #4857: ticked, but the stored .eml has no such part: no attempt can save it.
        IReadOnlyList<string> notInEml = payload.EmailMetadata?.SelectedWithoutContent ?? [];
        var notSavedOnFirstSave = new List<string>();
        if (isRetry)
        {
            unfinished.AddRange(await QueueJobsOfSavedAttachmentsAsync(
                parentDocumentId, payload.AttachmentsOnly ? SelectedNames(payload) : null, cancellationToken));
        }

        var nothingStoredYet = true;
        try
        {
            // SpeFileStore, IEmailToEmlConverter and AttachmentFilterService are Scoped — resolve them
            // per-operation from one scope (R1 / R8). IEmailToEmlConverter + AttachmentFilterService each
            // have a Scoped registration that wins over the Singleton one, so they must not be captured
            // on this Singleton worker.
            using var scope = _scopeFactory.CreateScope();
            var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();
            var emlConverter = scope.ServiceProvider.GetRequiredService<IEmailToEmlConverter>();
            var attachmentFilterService = scope.ServiceProvider.GetRequiredService<AttachmentFilterService>();

            // Respect user's attachment selection (if provided)
            // - null: Process all attachments (backward compatible)
            // - empty array: Process NO attachments (user deselected all)
            // - array with names: Process only those attachments
            // Task 145: SelectedAttachments, when present, IS the selection (empty = none); otherwise the names are, as before.
            var picks = payload.EmailMetadata?.SelectedAttachments;
            hashedPicks = payload.AttachmentsOnly && picks is not null
                ? picks.Where(p => !string.IsNullOrEmpty(p.ContentSha256)).Select(p => p.FileName).ToList()
                : new List<string>();
            if (picks is { Count: 0 } || (picks is null && payload.EmailMetadata?.SelectedAttachmentFileNames is { Count: 0 }))
            {
                // User explicitly deselected all attachments
                _logger.LogInformation(
                    "User deselected all attachments for document {DocumentId} - no attachment Documents will be created",
                    parentDocumentId);
                return Done(); // Skip all attachment processing
            }

            // Task 172: the .eml may have moved since the save queued this message. The attachments still go where the save chose.
            var eml = await WhereTheEmlIsAsync(
                parentDocumentId, driveId, itemId, payload.AttachmentsOnly,
                scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>, cancellationToken);

            // Download the .eml file from SPE
            var emlStream = await speFileStore.DownloadFileAsync(eml.DriveId, eml.ItemId, cancellationToken);
            if (emlStream == null)
            {
                if (!payload.AttachmentsOnly && eml.HasDocument)
                {
                    throw new AttachmentsNotSavedException("The email's stored file was not found, so its attachments were not saved.");
                }

                _logger.LogWarning(
                    "Failed to download .eml from SPE for attachment extraction. DriveId={DriveId}, ItemId={ItemId}",
                    eml.DriveId, eml.ItemId);
                return (NotCreatedNames(hashedPicks), unfinished);
            }

            itemId = eml.ItemId;

            // Task 138: the ONE selection (extract, drop noise, apply the user's selection, keep what can become a document),
            // shared with the save's "what is not yet saved" answer.
            EmailAttachmentAddPlanner.EmailAttachmentSelection chosen;
            using (emlStream)
            {
                chosen = EmailAttachmentAddPlanner.SelectAttachments(
                    emlStream, emlConverter, attachmentFilterService, payload.EmailMetadata?.SelectedAttachmentFileNames, picks);
            }

            var attachments = chosen.All;
            var saveable = chosen.Saveable;
            var filteredAttachments = chosen.Wanted;
            var filteredCount = attachments.Count - filteredAttachments.Count;
            if (payload.AttachmentsOnly)
            {
                // Task 145: a hashed pick no stored part matches is never guessed, and never created.
                notCreated.AddRange(chosen.UnmatchedPicks.Where(p => !string.IsNullOrEmpty(p.ContentSha256)).Select(p => p.FileName));
            }
            else
            {
                notInEml = NotCreatedNames(notInEml.Concat(EmailAttachmentAddPlanner.NamesNotIn(attachments, SelectedNames(payload), picks)));
            }

            if (attachments.Count == 0)
            {
                _logger.LogDebug("No attachments found in .eml for document {DocumentId}", parentDocumentId);
                return Done();
            }

            _logger.LogInformation(
                "Extracted {Count} attachments from .eml for document {DocumentId}",
                attachments.Count, parentDocumentId);

            if (picks is not null || payload.EmailMetadata?.SelectedAttachmentFileNames != null)
            {
                _logger.LogInformation(
                    "User selected {SelectedCount} attachments for document {DocumentId}",
                    filteredAttachments.Count,
                    parentDocumentId);
            }
            else
            {
                _logger.LogDebug(
                    "No attachment selection provided - processing all {Count} attachments for document {DocumentId}",
                    filteredAttachments.Count,
                    parentDocumentId);
            }

            // Task 172: also when an earlier attempt of a first save may have saved some: once those moved, the paths they were stored
            // under are free again and would not refuse a second copy.
            List<DocumentEntity>? existingChildren = null;
            if (payload.AttachmentsOnly || eml.Moved || isRetry)
            {
                // Task 138: a re-save adds only what the .eml does not already have. Read just before creating, so a
                // second add of the same attachment that runs after this one creates nothing (two at the same moment
                // upload to the same drive item, and the second create is refused by sprk_graphitemid_uk).
                // Task 145 (D4): a repeated name is counted saved by content; a saved state that cannot be read is never created.
                existingChildren = (await _documentService.GetDocumentsByParentAsync(parentDocumentId, cancellationToken)).ToList();
                // A saved child's pointer is verified before its file is read app-only (round 72 rule; DecideAddAsync).
                var decision = await EmailAttachmentAddPlanner.DecideAddAsync(
                    filteredAttachments,
                    saveable,
                    existingChildren,
                    scope.ServiceProvider.GetRequiredService<OfficeStorageUploader>(),
                    scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>(),
                    cancellationToken);
                notCreated.AddRange(decision.Undecided.Select(a => a.FileName));
                if (!payload.AttachmentsOnly)
                {
                    notSavedOnFirstSave.AddRange(decision.Undecided.Select(a => a.FileName));
                }

                _logger.LogInformation(
                    "Existing attachments of document {DocumentId}: {AlreadySaved} already saved, {ToCreate} to create, "
                    + "{Undecided} not decided",
                    parentDocumentId, filteredAttachments.Count - decision.ToAdd.Count - decision.Undecided.Count, decision.ToAdd.Count,
                    decision.Undecided.Count);
                filteredAttachments = decision.ToAdd;
            }

            _logger.LogInformation(
                "Filtered attachments for document {DocumentId}: {RemainingCount} to process, {FilteredCount} filtered out",
                parentDocumentId, filteredAttachments.Count, filteredCount);

            if (filteredAttachments.Count == 0)
            {
                _logger.LogDebug("All attachments were filtered out for document {DocumentId}", parentDocumentId);
                return Done();
            }

            // #4848: a retry may run after the .eml was re-filed, narrowed or made secure. Its attachments are made like the .eml as it
            // is now, never from what the save queued; when that cannot be told, none is created.
            var retriesFirstSave = isRetry && !payload.AttachmentsOnly;
            EmailAttachmentAddPlanner.EmlNow? now = null;
            if (retriesFirstSave)
            {
                now = await AsTheEmlIsNowAsync(scope.ServiceProvider, parentDocumentId, payload, cancellationToken);
                if (now is null)
                {
                    foreach (var att in attachments)
                    {
                        att.Content?.Dispose(); // nothing below will consume them
                    }

                    notSavedOnFirstSave.AddRange(filteredAttachments.Select(a => a.FileName));
                    return Done();
                }
            }

            var (associationType, associationId, relatedCommunicationId, emailFiling) = now is null
                ? (payload.AssociationType, payload.AssociationId, payload.RelatedCommunicationId, payload.EmailFilingDecision)
                : (now.AssociationType, now.AssociationId, now.Communication, now.Filing);

            // Get container ID from drive ID
            var containerId = driveId;

            // Task 080: every child gets the PARENT's owner team, so an email and its attachments can never land in
            // different business units. Resolved once, only once there is something to create. Unresolvable →
            // no children at all: an app-owned child would sit in the ROOT business unit where nobody who can read the
            // parent could read it. A first save then fails and is retried (#4848).
            var owningTeamId = now?.OwnerTeam ?? await ResolveDocumentOwnerTeamAsync(payload, userId, cancellationToken);
            if (owningTeamId is null)
            {
                _logger.LogError(
                    "No owner team could be resolved for the attachments of document {DocumentId}; creating none of "
                    + "the {Count} attachment document(s) rather than creating them app-owned (task 080).",
                    parentDocumentId, filteredAttachments.Count);
                foreach (var att in attachments)
                {
                    att.Content?.Dispose(); // nothing below will consume them
                }

                if (!payload.AttachmentsOnly)
                {
                    notSavedOnFirstSave.AddRange(filteredAttachments.Select(a => a.FileName));
                    return Done();
                }

                notCreated.AddRange(filteredAttachments.Where(a => EmailAttachmentAddPlanner.IsRepeatedName(saveable, a.FileName))
                    .Select(a => a.FileName));
                return Done();
            }

            // Task 145 (D1): each attachment's stored name, so two of one name never share an SPE path (StoredNamesAsync).
            var storedNames = await StoredNamesAsync(
                saveable, filteredAttachments, existingChildren, parentDocumentId, driveId, speFileStore, cancellationToken);

            // Tasks 171, 172, #4868: the save's container decision is asked again right before the write, of an add and of every first
            // save. A record that became secure since then must not get a child in a shared container (SPE permissions are additive-only).
            // A first save filed like its communication names that filing's records, not the pick: its children go to them. (A retry's
            // association is already the .eml row's.)
            var filedTo = emailFiling is { Outcome: EmailFilingDecisionOutcome.Filed, Targets.Count: > 0 }
                && (relatedCommunicationId ?? Guid.Empty) != Guid.Empty
                    ? emailFiling.Targets.Select(t => new Microsoft.Xrm.Sdk.EntityReference(t.LogicalName, t.Id)).ToList()
                    : null;
            if (!await scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>()
                    .MayStillStoreBesideEmlAsync(
                        parentDocumentId, driveId, payload.BesideArchivedEml,
                        filedTo is null ? associationType : null, filedTo is null ? associationId : null,
                        filedTo, cancellationToken))
            {
                _logger.LogWarning(
                    "Attachments finalization for document {DocumentId}: its files no longer belong in the container the "
                    + "save chose, or that could not be told; no attachment is stored there", parentDocumentId);
                foreach (var att in attachments)
                {
                    att.Content?.Dispose(); // nothing below will consume them
                }

                if (!payload.AttachmentsOnly)
                {
                    notSavedOnFirstSave.AddRange(filteredAttachments.Select(a => a.FileName));
                    return Done();
                }

                notCreated.AddRange(filteredAttachments.Select(a => a.FileName));
                return Done();
            }

            // Process each attachment (sequential to avoid overwhelming SPE)
            var uploadedCount = 0;
            var failedCount = 0;
            nothingStoredYet = false;

            foreach (var attachment in filteredAttachments)
            {
                try
                {
                    if (!storedNames.TryGetValue(attachment, out var storedName))
                    {
                        // Its free name could not be established (StoredNamesAsync): never upload over a saved child's file.
                        throw new InvalidOperationException("No free stored name for the attachment");
                    }

                    // Task 146 (owner 2026-11-30): the document of a repeated name carries its stored file's " (n)"
                    // ("report (2).pdf"); a name present once among the saved parts keeps its own name. sprk_filename keeps it.
                    var documentName = SpeUploadPath.AttachmentDocumentName(
                        attachment.FileName, storedName, EmailAttachmentAddPlanner.IsRepeatedName(saveable, attachment.FileName));

                    // Task 155f (N1): a child of a carried filed decision is never created on an owner nobody carried. A retry's owner
                    // comes from the .eml row, with its filing.
                    if (now is null)
                    {
                        ThrowIfFiledWithoutItsTeam(
                            payload, CarriedEmailFiling(null, relatedCommunicationId, emailFiling, out _));
                    }

                    var withoutJobs = await ProcessSingleAttachmentAsync(
                        attachment,
                        storedName,
                        documentName,
                        parentDocumentId,
                        payload.FileName,
                        itemId,
                        driveId,
                        containerId,
                        payload.EmailMetadata?.ConversationId,
                        payload.EmailMetadata?.InternetMessageId,
                        associationType,
                        associationId,
                        owningTeamId.Value,
                        // Task 130: the parent email's communication (null → the parent was created Restricted).
                        relatedCommunicationId,
                        jobId,
                        cancellationToken,
                        payload.CreatedByPersonId, // task 146 c1-r1 — the saving user
                        emailFiling); // task 155c — the parent .eml's filing, decided by the save
                    if (withoutJobs is { } childId)
                    {
                        unfinished.Add(new SavedAttachment(childId, attachment.FileName));
                    }

                    uploadedCount++;
                }
                catch (Exception ex)
                {
                    failedCount++;
                    _logger.LogWarning(
                        "Failed to process an attachment (extension {Extension}) for document {DocumentId}: {Error}",
                        UploadSessionManager.ExtensionOf(attachment.FileName), parentDocumentId,
                        NamelessError(ex, attachment.FileName, storedNames.GetValueOrDefault(attachment) ?? attachment.FileName));

                    // Task 145 (review S1): a repeated name already has a child, so the caller's name check would count this one
                    // added; it is reported here. A name present once is left to that check, as before.
                    if (!payload.AttachmentsOnly)
                    {
                        notSavedOnFirstSave.Add(attachment.FileName);
                    }
                    else if (EmailAttachmentAddPlanner.IsRepeatedName(saveable, attachment.FileName))
                    {
                        notCreated.Add(attachment.FileName);
                    }
                }
            }

            foreach (var att in attachments)
            {
                att.Content?.Dispose();
            }

            _logger.LogInformation(
                "Attachment processing complete for document {DocumentId}: {UploadedCount} uploaded, {FailedCount} failed",
                parentDocumentId, uploadedCount, failedCount);
            return Done();
        }
        catch (Exception ex) when (nothingStoredYet && !payload.AttachmentsOnly && ex is not AttachmentsNotSavedException
                                   && !cancellationToken.IsCancellationRequested)
        {
            // Task 172: a fault before the first attachment of a first save is stored loses them all, so the job is retried.
            throw new AttachmentsNotSavedException("The email's stored file could not be read, so its attachments were not saved.", ex);
        }
        catch (Exception ex) when (payload.AttachmentsOnly || ex is not AttachmentsNotSavedException)
        {
            _logger.LogError(ex,
                "Error processing attachments for document {DocumentId}",
                parentDocumentId);
            // Don't rethrow: an add's failures are its own outcome (a first save's are rethrown, #4848). Task 145 (review S1): an add that
            // stopped here reports every hashed pick it was queued with as not created (the name check cannot see a repeated name's).
            return (NotCreatedNames(notCreated.Concat(hashedPicks)), unfinished);
        }

        // An add reports; a first save with anything left fails (#4848, #4857).
        (IReadOnlyList<string>, IReadOnlyList<SavedAttachment>) Done() =>
            payload.AttachmentsOnly || notSavedOnFirstSave.Count + notInEml.Count + unfinished.Count == 0
                ? (NotCreatedNames(notCreated), unfinished)
                : throw NotSaved(notSavedOnFirstSave, notInEml, unfinished.Select(a => a.Name).ToList());
    }

    /// <summary>
    /// #4857: queues the profile and index jobs of the attachments the <c>.eml</c> already has: of every one, or (an add) of those with
    /// one of <paramref name="names"/>. An earlier run may have saved one and ended before its jobs were queued. A job queued twice does
    /// nothing: its key is the document's, or the file's.
    /// </summary>
    /// <returns>The attachments whose jobs were not queued.</returns>
    /// <exception cref="AttachmentsNotSavedException">The attachments could not be read; an add fails with it too, and is retried.</exception>
    private async Task<IReadOnlyList<SavedAttachment>> QueueJobsOfSavedAttachmentsAsync(
        Guid emlDocumentId, IReadOnlyList<string>? names, CancellationToken cancellationToken)
    {
        List<DocumentEntity> children;
        try
        {
            children = (await _documentService.GetDocumentsByParentAsync(emlDocumentId, cancellationToken)).ToList();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AttachmentsNotSavedException("The email's saved attachments could not be read, so what they still need is not known.", ex);
        }

        var unfinished = new List<SavedAttachment>();
        foreach (var child in children.Where(c => names is null || names.Any(name => EmailAttachmentAddPlanner.IsAlreadySaved(c, name))))
        {
            if (!await QueueJobsOfAsync(child, cancellationToken))
            {
                unfinished.Add(new SavedAttachment(Guid.Parse(child.Id), EmailAttachmentAddPlanner.AttachmentNameOf(child) ?? string.Empty));
            }
        }

        return unfinished;
    }

    /// <summary>
    /// Task 172: where the <c>.eml</c> is now, by its document: the re-file pass may have moved it since the save queued its place.
    /// </summary>
    /// <exception cref="AttachmentsNotSavedException">The row's pointer could not be verified as its own (round 72 rule: before every app-only read
    /// that follows a row's pointer). Or, on a first save, the container the save chose is no longer one its files may be in (its record
    /// became secure): no attachment may be stored there. An add asks that itself, right before it stores.</exception>
    private async Task<EmlPlace> WhereTheEmlIsAsync(
        Guid emlDocumentId, string savedDriveId, string savedItemId, bool attachmentsOnly,
        Func<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver> resolver, CancellationToken cancellationToken)
    {
        var document = await _documentService.GetDocumentAsync(emlDocumentId.ToString(), cancellationToken);
        if (string.IsNullOrWhiteSpace(document?.GraphDriveId) || string.IsNullOrWhiteSpace(document.GraphItemId)
            || document.GraphItemId == savedItemId)
        {
            return new EmlPlace(savedDriveId, savedItemId, Moved: false, HasDocument: document is not null);
        }

        var containers = resolver();
        if (!await containers.IsDocumentPointerContainerAllowedAsync(
                emlDocumentId, document.GraphDriveId, document.GraphItemId, cancellationToken))
        {
            throw new AttachmentsNotSavedException("The email's stored file could not be verified as its own, so its attachments were not saved.");
        }

        if (!attachmentsOnly
            && await containers.DeriveDocumentContainersAsync(emlDocumentId, cancellationToken) is var place
            && (place.IsSecure || !place.Allows(savedDriveId)))
        {
            throw new AttachmentsNotSavedException("The email's files no longer belong where the save put them, so its attachments were not saved.");
        }

        return new EmlPlace(document.GraphDriveId, document.GraphItemId, Moved: true, HasDocument: true);
    }

    private readonly record struct EmlPlace(string DriveId, string ItemId, bool Moved, bool HasDocument);

    /// <summary><see cref="EmailAttachmentAddPlanner.AsTheEmlIsNowAsync"/>; <see langword="null"/> also when the row cannot be read.</summary>
    private async Task<EmailAttachmentAddPlanner.EmlNow?> AsTheEmlIsNowAsync(
        IServiceProvider services, Guid emlDocumentId, UploadFinalizationPayload payload, CancellationToken cancellationToken)
    {
        EmailAttachmentAddPlanner.EmlNow? now = null;
        try
        {
            now = await EmailAttachmentAddPlanner.AsTheEmlIsNowAsync(
                services.GetRequiredService<IGenericEntityService>(), emlDocumentId, payload, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The saved email {DocumentId} could not be read again", emlDocumentId);
        }

        if (now is null)
        {
            _logger.LogWarning(
                "Retry for document {DocumentId}: its attachments cannot be created like the email is now; none is created", emlDocumentId);
        }

        return now;
    }

    /// <summary>
    /// #4848: the attachments a first save did not store, or could not tell to be stored already; #4857: those the <c>.eml</c> does not
    /// hold, and those saved without their profile or index job.
    /// </summary>
    private static AttachmentsNotSavedException NotSaved(
        IReadOnlyList<string> notSaved, IReadOnlyList<string> notInEml, IReadOnlyList<string> unfinished)
    {
        var missing = notSaved.Concat(notInEml).ToList();
        var text = string.Join(" ", new[]
        {
            missing.Count > 0 ? $"{missing.Count} of the email's attachments could not be saved." : null,
            unfinished.Count > 0 ? UnfinishedMessage(unfinished.Count) : null,
        }.Where(part => part is not null));
        return new AttachmentsNotSavedException(text)
        {
            RowMessage = AttachmentsMessage(missing, unfinished),
            WorthRetrying = notSaved.Count + unfinished.Count > 0,
        };
    }

    /// <summary>
    /// Task 172, #4848: a first save's attachments were not (all) saved. It fails the job, which is retried. The message is logged and
    /// goes to the dead letter, so it never holds a file name (task 168); <see cref="RowMessage"/> goes to the job's row only.
    /// </summary>
    private sealed class AttachmentsNotSavedException(string message, Exception? inner = null) : Exception(message, inner)
    {
        /// <summary>The same with the file names, when they are known.</summary>
        public string RowMessage { get; init; } = message;

        /// <summary>#4857: false when no attempt can save what is missing.</summary>
        public bool WorthRetrying { get; init; } = true;
    }

    /// <summary>
    /// Task 168: <paramref name="ex"/>'s text, stack and inner errors included, without <paramref name="names"/> or the stored
    /// (sanitized) form of each. Logged in place of the exception object: Graph's own error text may repeat the upload path.
    /// </summary>
    private static string NamelessError(Exception ex, params string[] names) =>
        names.SelectMany(name => new[] { name, SpeUploadPath.SanitizeFileName(name) })
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(name => name.Length)
            .Aggregate(ex.ToString(), (text, name) => UploadSessionManager.WithoutFileName(text, name));

    /// <summary>Task 145: the distinct names (case-insensitive, the first spelling) an add reports not created.</summary>
    private static IReadOnlyList<string> NotCreatedNames(IEnumerable<string> names) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Task 145 (D1): the stored name of each attachment that becomes a document (<paramref name="saveable"/>, in <c>.eml</c>
    /// order) under its parent document — the name its SPE path is <c>{parentDocumentId:N}_{name}</c> of — by
    /// <see cref="SpeUploadPath.UniqueFileName"/>, the outbound archive's rule. The names that are not repeated among the saved
    /// parts (<see cref="EmailAttachmentAddPlanner.IsRepeatedName"/>) are taken first, so each keeps exactly today's path
    /// (<c>{parentDocumentId:N}_{sanitized name}</c>) — whatever filtered part shares it, and even when a repeated name's suffix
    /// would spell it ("x (2).pdf") — unless two of them sanitize to one name (then, before task 145, the second replaced the
    /// first's file; it now gets " (n)"). Each repeated name's parts then get the name, " (2)", … in <c>.eml</c> order. The stored
    /// <c>.eml</c> never changes, so a retry of the same save gets the same names and its path-keyed PUT overwrites its own
    /// earlier upload (no third file).
    /// </summary>
    /// <remarks>
    /// In an attachments-only add (<paramref name="existingChildren"/> given, with children), the path of EVERY attachment it
    /// creates is probed first (one lookup each; review S8): a child saved before may already hold it — before task 145 every child
    /// was stored at <c>{parentDocumentId:N}_{sanitized name}</c>, and two names can sanitize to one. Such an attachment takes the
    /// next free name instead, so the add never writes over a saved child's file. An item at the path that no child points at (an
    /// upload whose create failed) is reused. A lookup that throws leaves that attachment without a name: it is not created (and is
    /// reported), never uploaded over a child. A first save makes no lookup; a retry of one does.
    /// </remarks>
    private async Task<Dictionary<EmailAttachmentInfo, string>> StoredNamesAsync(
        IReadOnlyList<EmailAttachmentInfo> saveable,
        IReadOnlyList<EmailAttachmentInfo> toCreate,
        IReadOnlyList<DocumentEntity>? existingChildren,
        Guid parentDocumentId,
        string driveId,
        SpeFileStore speFileStore,
        CancellationToken cancellationToken)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<EmailAttachmentInfo, string>(ReferenceEqualityComparer.Instance);
        foreach (var part in saveable
                     .Where(p => !EmailAttachmentAddPlanner.IsRepeatedName(saveable, p.FileName))
                     .Concat(saveable.Where(p => EmailAttachmentAddPlanner.IsRepeatedName(saveable, p.FileName))))
        {
            names[part] = SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(part.FileName), used);
        }

        if (existingChildren is not { Count: > 0 })
        {
            return names;
        }

        var childItems = existingChildren
            .Select(c => c.GraphItemId)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var part in toCreate.Where(names.ContainsKey))
        {
            try
            {
                // Review K1: probe the path the upload writes (ProcessSingleAttachmentAsync sanitizes the stored name).
                while (await speFileStore.GetDriveItemByPathAsync(
                           driveId, $"{parentDocumentId:N}_{SpeUploadPath.SanitizeFileName(names[part])}", cancellationToken)
                           is { } item
                       && childItems.Contains(item.Id))
                {
                    names[part] = SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(part.FileName), used);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    "Could not check whether a saved attachment of document {DocumentId} holds the stored name of an attachment "
                    + "(extension {Extension}); it is not created: {Error}",
                    parentDocumentId, UploadSessionManager.ExtensionOf(part.FileName), NamelessError(ex, part.FileName, names[part]));
                names.Remove(part);
            }
        }

        return names;
    }

    /// <summary>
    /// Applies the save's association (AssociationType + AssociationId) onto the CREATE of a document this worker makes
    /// (task 030b, FR-18: in the create, never a follow-up update). Shared by the fallback create and the attachment
    /// children so attachments inherit the same "File to" association as the email. No-op when there is no association;
    /// a type with no <c>sprk_document</c> column (account) is logged and the document is created unassociated.
    /// </summary>
    private void ApplyAssociationLookup(
        Spaarke.Dataverse.CreateDocumentRequest request,
        string? associationType,
        Guid? associationId)
    {
        if (!associationId.HasValue || string.IsNullOrEmpty(associationType))
            return;

        // ONE map (Spaarke.Dataverse.DocumentAssociationMap) rather than this method's own switch,
        // which accepted only the FRIENDLY spellings — so an "sprk_matter" reaching here dropped the
        // association while the very same token applied fine in OfficeDocumentPersistence.
        if (!DocumentAssociationMap.TryApply(request, associationType, associationId))
        {
            // No id exists yet (the create follows), and the name is not logged: it can come from a received email.
            _logger.LogWarning(
                "Association type {AssociationType} has no sprk_document lookup — the document will be " +
                "created UNASSOCIATED. Known gap: account (no column exists).",
                associationType);
        }
    }

    /// <summary>
    /// Task 155c (#3879): the filing decision the save carried for the <c>.eml</c> under <paramref name="relatedCommunicationId"/>
    /// (<see cref="UploadFinalizationPayload.EmailFilingDecision"/>), for a document this worker creates under the same communication;
    /// <see langword="null"/> when none was carried, or the document is not linked to a communication (the decision is about C), or
    /// (<paramref name="payload"/> given: the fallback create) the save is not email-derived. A filed decision also gives C as the
    /// save's plan read it (<paramref name="plannedOn"/>). A carried decision that is not whole throws, so the document is not created.
    /// </summary>
    private static EmailFilingAtCreate? CarriedEmailFiling(
        UploadFinalizationPayload? payload,
        Guid? relatedCommunicationId,
        EmailFilingDecisionPayload? emailFilingDecision,
        out Microsoft.Xrm.Sdk.Entity? plannedOn)
    {
        plannedOn = null;
        if (relatedCommunicationId is not { } communicationId || communicationId == Guid.Empty
            || (payload is not null && !OfficeDocumentPersistence.IsEmailDerived(payload.ContentType)))
        {
            return null;
        }

        return EmailFilingAtCreate.FromPayload(emailFilingDecision, communicationId, out plannedOn);
    }

    /// <summary>
    /// Task 155f (N1, field-mapping-r1): a document filed like its communication (a carried decision with filing targets) takes the
    /// owner team the save decided with that filing, carried with it (<see cref="UploadFinalizationPayload.OwningTeamId"/>). Without
    /// it, <see cref="ResolveDocumentOwnerTeamAsync(UploadFinalizationPayload, string, CancellationToken)"/> answers over the pick's
    /// association, so the owner would come from a different record than the filing: the message is incomplete, and this throws
    /// as an incomplete carried decision does (<see cref="EmailFilingAtCreate.FromPayload"/>), so the document is not created.
    /// </summary>
    private static void ThrowIfFiledWithoutItsTeam(UploadFinalizationPayload payload, EmailFilingAtCreate? carried)
    {
        if (carried is { IsFiled: true } && (payload.OwningTeamId ?? Guid.Empty) == Guid.Empty)
        {
            throw new InvalidOperationException(
                "A carried filed decision is carried with its owner team (task 155f); this message names none, so the document is "
                + "not created.");
        }
    }

    /// <summary>
    /// Task 155c: a carried filed decision's targets onto the create (the primary in its direct column, the others in their related
    /// columns, as the <c>.eml</c>'s create wrote them), after <see cref="OfficeDocumentPersistence.ApplyEmailCommunicationOutcome"/>,
    /// which never touches them. The save applied the same targets to its own create, so a refusal here is a defect and nothing is
    /// created. No-op unless the decision is filed.
    /// </summary>
    private static void ApplyCarriedFilingTargets(CreateDocumentRequest createRequest, EmailFilingAtCreate? carried)
    {
        if (carried is { IsFiled: true } && !EmailDocumentFilingMap.TryApply(createRequest, carried.Targets))
        {
            throw new InvalidOperationException(
                "The communication's carried filing could not be applied to the document's create (task 155c); the save applied it "
                + "to the .eml.");
        }
    }

    /// <summary>
    /// Task 155c: after a document created with a carried decision. Filed: the create helper's after-create steps
    /// (<c>EmailDocumentFilingMirror.CreateFiling.AfterCreateAsync</c>: the re-filed-meanwhile check against C as the save planned
    /// it, and the secure sharee mirror), as the save ran them for the <c>.eml</c>. Provisional: a Warning with the ids. Never throws:
    /// the document exists, and every step logs its own failure.
    /// </summary>
    private async Task AfterCarriedFilingCreateAsync(
        Guid documentId, Guid? relatedCommunicationId, EmailFilingAtCreate? carried, Microsoft.Xrm.Sdk.Entity? plannedOn, Guid jobId)
    {
        if (carried is null || relatedCommunicationId is not { } communicationId)
        {
            return;
        }

        if (carried.Access is { IsDecided: false })
        {
            _logger.LogWarning(
                "Email sprk_document {DocumentId} (job {JobId}) of communication {CommunicationId} was created Restricted "
                + "(provisional, linked), as its .eml: the save could not decide its Access Permission. The reconciler releases it "
                + "once its parents can be read.",
                documentId, jobId, communicationId);
        }

        if (!carried.IsFiled || plannedOn is null)
        {
            return;
        }

        try
        {
            // EmailDocumentFilingMirror is Scoped: resolved per-operation from a scope, as SpeFileStore is here (R1).
            using var scope = _scopeFactory.CreateScope();
            if (scope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror>() is not { } mirror)
            {
                _logger.LogWarning(
                    "Email sprk_document {DocumentId} (job {JobId}) of communication {CommunicationId} was created filed like the "
                    + "communication, but no filing mirror is composed here; the alignment pass completes its after-create steps.",
                    documentId, jobId, communicationId);
                return;
            }

            await mirror.AtCreate.AfterCreateAsync(documentId, communicationId, plannedOn, CarriedFiledPlan);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Email sprk_document {DocumentId} (job {JobId}) of communication {CommunicationId} was created filed like the "
                + "communication, but its after-create steps stopped ({ExceptionType}); the alignment pass completes them.",
                documentId, jobId, communicationId, ex.GetType().Name);
        }
    }

    /// <summary>Task 155c: the filed plan a carried decision stands for. The after-create steps read only its outcome; its columns
    /// and owner were written by the create (the carried targets, and the payload's owner team).</summary>
    private static readonly Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.CreateFiling.Plan CarriedFiledPlan =
        new(Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.CreateFilingOutcome.Filed, null,
            new Dictionary<string, object>(), null);

    /// <summary>
    /// Process a single attachment: upload to SPE and create child Document record.
    /// </summary>
    /// <param name="storedName">Task 145: the attachment's stored name under its parent (<see cref="StoredNamesAsync"/>): its own
    /// sanitized name, or that name with " (n)" when another saved attachment of the email, or a saved child, already has it.</param>
    /// <param name="documentName">Task 146: the name the child is shown under (<c>sprk_documentname</c>,
    /// <see cref="SpeUploadPath.AttachmentDocumentName"/>): the attachment's own name, with <paramref name="storedName"/>'s " (n)"
    /// when the name repeats. <c>sprk_filename</c> stays the attachment's own name.</param>
    /// <returns>#4857: whether its profile and index jobs were queued. The document itself is complete once this returns.</returns>
    /// <returns>#4857: the created document when its profile or index job was not queued; otherwise <see langword="null"/>.</returns>
    private async Task<Guid?> ProcessSingleAttachmentAsync(
        EmailAttachmentInfo attachment,
        string storedName,
        string documentName,
        Guid parentDocumentId,
        string parentFileName,
        string parentGraphItemId,
        string driveId,
        string containerId,
        string? conversationIndex,
        string? internetMessageId,
        string? associationType,
        Guid? associationId,
        Guid owningTeamId,
        Guid? relatedCommunicationId,
        Guid jobId,
        CancellationToken cancellationToken,
        Guid? createdByPersonId = null,
        EmailFilingDecisionPayload? emailFilingDecision = null)
    {
        if (attachment.Content == null || attachment.Content.Length == 0)
        {
            _logger.LogWarning("An attachment (extension {Extension}) of document {DocumentId} has no content, skipping",
                UploadSessionManager.ExtensionOf(attachment.FileName), parentDocumentId);
            return null;
        }

        // Reset stream position
        if (attachment.Content.CanSeek)
        {
            attachment.Content.Position = 0;
        }

        // Upload the attachment FLAT into the container root, with the parent document id folded into the
        // FILENAME. This used to be "/emails/attachments/{parentDocumentId:N}/{name}", which made Graph
        // implicitly create three folder levels per email (in SPE, an upload path's folder segments are
        // created as a side effect of the upload). The {parentDocumentId} segment was simultaneously the
        // only thing keeping two emails' identically-named attachments apart — image001.png being the
        // canonical case — because UploadSmallAsync is Graph's path-keyed simple PUT, which accepts no
        // @microsoft.graph.conflictBehavior and therefore replaces silently and unconditionally. So the id
        // moves into the name rather than being dropped (as in IncomingCommunicationProcessor's attachment upload).
        //
        // SANITIZED 2026-08-29: attachment.FileName originates in an email the mailbox RECEIVED, so it is
        // attacker-influenced. A '/' in it makes Graph create that folder; folding the parent id in front
        // does not stop it ("{id}_a/b.png" mints "{id}_a").
        //
        // Task 145 (D1): that id kept two EMAILS apart, not two attachments of ONE email: two different "report.pdf" shared this
        // path, the second replaced the first and its create was refused by sprk_graphitemid_uk. The stored name now differs
        // for each ("report (2).pdf"). A name present once among the parts that become documents keeps exactly the path it had
        // before, unless another such name sanitizes to the same one or (an add) a saved child's file is there. Re-sanitizing
        // it is a no-op.
        var attachmentPath = $"{parentDocumentId:N}_{SpeUploadPath.SanitizeFileName(storedName)}";

        // SpeFileStore is Scoped — resolve it per-operation from a scope (R1).
        using var scope = _scopeFactory.CreateScope();
        var speFileStore = scope.ServiceProvider.GetRequiredService<SpeFileStore>();

        var fileHandle = await speFileStore.UploadSmallAsync(driveId, attachmentPath, attachment.Content, cancellationToken);

        if (fileHandle == null)
        {
            throw new InvalidOperationException("Failed to upload the attachment to SPE");
        }

        _logger.LogDebug(
            "Uploaded attachment (extension {Extension}) to SPE: ItemId={ItemId}",
            UploadSessionManager.ExtensionOf(attachment.FileName), fileHandle.Id);

        // Create child Document record in Dataverse
        // #4857: everything in the ONE create, no update after it: a failed update left the document without its file details and its
        // email classification (task 155g), and no retry completed it. So the " (n)" name never stands without sprk_filename either
        // (task 146 review F1-a: such a row would not count as report.pdf, and an add would save the file again).
        var createRequest = new CreateDocumentRequest
        {
            Name = documentName,
            ContainerId = containerId,
            Description = $"Email attachment from {parentFileName}",
            OwningTeamId = owningTeamId, // task 080 — the parent email's team
            CreatedByPersonId = createdByPersonId, // task 146 c1-r1 — the person who saved the parent email
            // Task 030b: an attachment child carries its parent link and its SPE pointer in the create.
            ParentDocumentLookup = parentDocumentId,
            FilePointer = new DocumentFilePointer(driveId, fileHandle.Id, fileHandle.WebUrl),
            SourceType = SourceTypeEmailAttachment,
            AttachmentDetails = new EmailAttachmentDetails
            {
                FileName = attachment.FileName,
                FileSize = attachment.SizeBytes,
                MimeType = attachment.MimeType,
                FileType = ExtractFileExtension(attachment.FileName),
                DocumentType = DocumentTypeEmailAttachment,
                RelationshipType = RelationshipTypeEmailAttachment,
                ParentFileName = parentFileName,
                ParentGraphItemId = parentGraphItemId,
                ConversationIndex = conversationIndex, // for same_thread queries
                ParentMessageId = internetMessageId,
            },
        };

        // Task 155c: the filing and Access Permission the save decided for the parent .eml, carried on the payload (null for a
        // message from before task 155c, and for an add, which decides none). The child takes exactly it; never decided again here.
        var carried = CarriedEmailFiling(null, relatedCommunicationId, emailFilingDecision, out var plannedOn);

        // Task 030b (FR-18): inherit the parent email's "File to" association (Matter/Project/Invoice) IN the create, so
        // the attachment document is filed to the same record as the .eml from its first write. Task 155c: when the .eml was
        // filed like its Resolved communication, the child carries that filing instead (below), never the pick.
        if (carried is not { IsFiled: true })
        {
            ApplyAssociationLookup(createRequest, associationType, associationId);
        }

        // Task 130 (#2126, UAC D7 T8): the child is created linked to its parent email's communication — or Restricted
        // when the parent email could not be identified (the parent itself was created Restricted). In the create.
        // Task 155c: with the .eml's carried Access Permission (or its provisional Restricted), through the one setter.
        var createdRestricted = OfficeDocumentPersistence.ApplyEmailCommunicationOutcome(
            createRequest, relatedCommunicationId, linkedAccess: carried?.Access);

        ApplyCarriedFilingTargets(createRequest, carried);

        var childDocumentIdStr = await _documentService.CreateDocumentAsync(createRequest, cancellationToken);

        if (!Guid.TryParse(childDocumentIdStr, out var childDocumentId))
        {
            throw new InvalidOperationException("Failed to create the Dataverse document record for the attachment");
        }

        if (createdRestricted)
        {
            OfficeDocumentPersistence.LogCreatedRestricted(
                _logger, childDocumentId, jobId, OfficeDocumentPersistence.HasUsableMessageId(internetMessageId));
        }

        await AfterCarriedFilingCreateAsync(childDocumentId, relatedCommunicationId, carried, plannedOn, jobId);

        _logger.LogInformation(
            "Created child document {ChildDocumentId} for an attachment (extension {Extension}, parent: {ParentDocumentId})",
            childDocumentId, UploadSessionManager.ExtensionOf(attachment.FileName), parentDocumentId);

        return await QueueAttachmentJobsAsync(childDocumentId, driveId, fileHandle.Id, attachment.FileName, cancellationToken)
            ? null
            : childDocumentId;
    }

    /// <summary>
    /// Queues an attachment document's profile and index jobs, each whether or not the other was. Never throws: the attachment is saved.
    /// </summary>
    /// <returns>#4857: false when the queue refused either, so the caller has the message retried.</returns>
    private async Task<bool> QueueAttachmentJobsAsync(
        Guid documentId, string driveId, string itemId, string fileName, CancellationToken cancellationToken)
    {
        var queued = true;
        try
        {
            var analysisJob = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
                SubjectId = documentId.ToString(),
                CorrelationId = Activity.Current?.Id ?? Guid.NewGuid().ToString(),
                IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(documentId),
                Attempt = 1,
                MaxAttempts = 3,
                CreatedAt = DateTimeOffset.UtcNow,
                Payload = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    DocumentId = documentId,
                    Source = "EmailAttachment",
                    EnqueuedAt = DateTimeOffset.UtcNow
                }))
            };

            await _jobSubmissionService.SubmitJobAsync(analysisJob, cancellationToken);

            _logger.LogInformation(
                "Enqueued AI analysis job {JobId} for attachment document {DocumentId}",
                analysisJob.JobId, documentId);
        }
        catch (Exception ex)
        {
            queued = false;
            _logger.LogWarning(ex, "Failed to enqueue AI analysis job for attachment document {DocumentId}", documentId);
        }

        try
        {
            // A new child item, never a version: no version discriminator, so the item's own key.
            var notQueued = await EnqueueRagIndexingAsync(driveId, itemId, documentId, fileName, versionSaveJobId: null, cancellationToken);
            return queued && notQueued is null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Failed to enqueue the index job for attachment document {DocumentId}: {Error}", documentId, NamelessError(ex, fileName));
            return false;
        }
    }

    /// <summary>
    /// Enqueues a RAG indexing job for a document by delegating to the centralized
    /// <see cref="IPostUploadIndexingEnqueuer"/> helper.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Phase 2 refactor (upload-indexing centralization, scope extension to
    /// multi-container-multi-index-r1): the inline enqueue body that used to live
    /// here was the canonical pattern source. It now lives in
    /// <see cref="Services.Ai.PostUploadIndexingEnqueuer"/>. This method preserves
    /// its existing signature so call sites don't change.
    /// </para>
    /// <para>
    /// Behavior is identical: non-fatal try/catch around enqueue (handled inside
    /// the helper), same idempotency key (<c>rag-index-{driveId}-{itemId}</c>),
    /// same payload shape, same <c>Source="OfficeAddin"</c> tag for telemetry.
    /// </para>
    /// <para>
    /// Task 029: <paramref name="versionSaveJobId"/> is non-null only for a version save. It becomes the request's
    /// <see cref="PostUploadIndexingRequest.VersionDiscriminator"/>, which makes the key per-save and asks the index
    /// job to replace the file's previous chunks. Null keeps both exactly as above.
    /// </para>
    /// </remarks>
    /// <returns>Why the queue refused the job (an exception type name); null when it was queued, or skipped for a reason of its own.</returns>
    private async Task<string?> EnqueueRagIndexingAsync(
        string driveId,
        string itemId,
        Guid documentId,
        string fileName,
        Guid? versionSaveJobId,
        CancellationToken cancellationToken)
    {
        var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"] ?? "";
        var correlationId = Activity.Current?.Id ?? Guid.NewGuid().ToString();

        var request = new PostUploadIndexingRequest(
            TenantId: tenantId,
            DriveId: driveId,
            ItemId: itemId,
            FileName: fileName,
            FileSizeBytes: null, // unknown at this site; helper bypasses size-based skips when null
            ContentType: null,
            DocumentId: documentId.ToString(),
            ParentEntity: null,
            Source: "OfficeAddin",
            CorrelationId: correlationId,
            VersionDiscriminator: versionSaveJobId?.ToString("N"));

        // App-only path: Office Add-in finalization uploads files AS MI, so MI can read them
        // (writer-identity rule per sdap-auth-patterns.md Pattern 4).
        // IPostUploadIndexingEnqueuer is Scoped — resolve it per-operation from a scope (R1).
        using var scope = _scopeFactory.CreateScope();
        var postUploadIndexingEnqueuer = scope.ServiceProvider.GetRequiredService<IPostUploadIndexingEnqueuer>();
        var result = await postUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync(request, cancellationToken);
        return result?.FailureReason;
    }

    /// <summary>
    /// Enqueues an Insights Engine universal-ingest job (D-P8, task 050) for a document.
    /// Resolves the document's Matter lookup via <see cref="IDocumentDataverseService"/>
    /// and emits a <c>JobType="InsightsUniversalIngest"</c> job to the existing
    /// <c>sdap-jobs</c> queue. Routed by <see cref="ServiceBusJobProcessor"/> to
    /// <c>InsightsIngestJobHandler</c> (Zone B per §3.5).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Wrapped in try/catch so an ingest-queue failure does NOT fail the main upload
    /// finalization path. The existing AppOnlyDocumentAnalysis + RAG indexing jobs are
    /// already queued at this point; the Insights pipeline is additive and best-effort
    /// during Phase 1.
    /// </para>
    /// <para>
    /// <b>Phase 1 design notes</b>:
    /// <list type="bullet">
    ///   <item>Default-off via <c>AiProcessingOptions.InsightsIngest = false</c>. Caller
    ///   (Office add-in / API client) must opt in. D-P16 smoke test (task 070) flips it
    ///   on for fixtures.</item>
    ///   <item>Skips queuing if MatterId cannot be resolved — the universal ingest
    ///   pipeline requires a Matter subject for Layer 2 Observations
    ///   (<c>matter:{MatterId}</c>); a future Phase 1.5 enhancement may relax this
    ///   for tenant-scoped Observations without a matter.</item>
    ///   <item>Tenant comes from <c>TENANT_ID</c> / <c>AzureAd:TenantId</c> config
    ///   (D-52 single-tenant Phase 1) — same pattern as <see cref="EnqueueRagIndexingAsync"/>.</item>
    /// </list>
    /// </para>
    /// </remarks>
    private async Task EnqueueInsightsIngestAsync(
        Guid documentId,
        UploadFinalizationPayload payload,
        CancellationToken cancellationToken)
    {
        try
        {
            // Resolve MatterId from the Document record. The universal ingest pipeline
            // (D-P7) requires a Matter subject for Layer 2 Observations.
            var document = await _documentService.GetDocumentAsync(documentId.ToString(), cancellationToken);
            if (document is null)
            {
                _logger.LogWarning(
                    "Skipping Insights Engine ingest for document {DocumentId}: document record not found in Dataverse.",
                    documentId);
                return;
            }

            if (string.IsNullOrWhiteSpace(document.MatterId))
            {
                _logger.LogInformation(
                    "Skipping Insights Engine ingest for document {DocumentId} (extension {Extension}): no Matter lookup on the document record (Phase 1 requires a matter subject).",
                    documentId, UploadSessionManager.ExtensionOf(payload.FileName));
                return;
            }

            var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"] ?? "";
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                _logger.LogWarning(
                    "Skipping Insights Engine ingest for document {DocumentId}: TENANT_ID / AzureAd:TenantId not configured.",
                    documentId);
                return;
            }

            var ingestJob = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = Sprk.Bff.Api.Services.Jobs.Insights.InsightsIngestJobHandler.JobTypeName,
                SubjectId = documentId.ToString(),
                CorrelationId = Activity.Current?.Id ?? Guid.NewGuid().ToString(),
                IdempotencyKey = $"insights-ingest-{documentId}-{document.MatterId}",
                Attempt = 1,
                MaxAttempts = 3,
                CreatedAt = DateTimeOffset.UtcNow,
                Payload = JsonDocument.Parse(JsonSerializer.Serialize(new Sprk.Bff.Api.Services.Jobs.Insights.InsightsIngestPayload
                {
                    DocumentId = documentId.ToString(),
                    MatterId = document.MatterId,
                    TenantId = tenantId,
                    Source = "OfficeAddinUpload",
                    EnqueuedAt = DateTimeOffset.UtcNow
                }))
            };

            await _jobSubmissionService.SubmitJobAsync(ingestJob, cancellationToken);

            _logger.LogInformation(
                "Enqueued Insights Engine universal-ingest job {JobId} for document {DocumentId} (matter: {MatterId}, extension: {Extension})",
                ingestJob.JobId, documentId, document.MatterId, UploadSessionManager.ExtensionOf(payload.FileName));
        }
        catch (Exception ex)
        {
            // Best-effort dispatch — existing CRUD/AI pipeline must not be impacted.
            _logger.LogWarning(ex,
                "Failed to enqueue Insights Engine universal-ingest job for document {DocumentId}: {Error}. Existing AppOnly/RAG pipelines unaffected.",
                documentId, ex.Message);
        }
    }

    /// <summary>
    /// Extracts the file extension (without dot, lowercase) from a filename.
    /// Returns null if no extension can be determined.
    /// </summary>
    private static string? ExtractFileExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) return null;
        return ext.TrimStart('.').ToLowerInvariant();
    }

    // SpeUploadResult DELETED 2026-08-28 — it existed solely as UploadToSpeAsync's return type, and that
    // method was deleted with the unreachable branch that was its only caller.
}
