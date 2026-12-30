using System.Diagnostics;
using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Telemetry;
using OfficeJobStatus = Sprk.Bff.Api.Models.Office.JobStatus;

namespace Sprk.Bff.Api.Services.Ai.Jobs;

/// <summary>
/// Job handler for app-only document analysis jobs.
/// Processes AI Document Profile analysis requests from Service Bus using app-only authentication.
///
/// Follows ADR-004 for job contract patterns and idempotency requirements.
/// Uses AppOnlyAnalysisService for analysis without requiring user context.
/// </summary>
/// <remarks>
/// This handler enables background AI analysis for documents created via:
/// - Email-to-document automation (FR-10)
/// - Bulk import operations
/// - System integrations
///
/// Idempotency key pattern: <see cref="ProfileIdempotencyKey"/>.
///
/// <para><b>A finished profile queues one re-index of its document</b> (consolidation-r1 task 043, #3657; owner decision
/// 2026-12-09). The profile writes the party names (<c>sprk_extractorganization</c>, <c>sprk_extractpeople</c>) that the files
/// index stamps on every chunk, and on the app-only upload paths the first index is queued with the upload, before the profile
/// exists: those chunks keep empty party lists until something indexes the document again. So, once the profile is Completed,
/// this handler queues ONE <c>RagIndexing</c> job for the document through <see cref="IPostUploadIndexingEnqueuer"/>, whose job
/// reads the names from the row, when the document already has a completed index (GitHub #3667: otherwise its first index is
/// still to come and reads the names itself). See <see cref="ReindexDiscriminator"/> for the key and <see cref="QueueReindexAsync"/> for the
/// rules.</para>
/// </remarks>
public class AppOnlyDocumentAnalysisJobHandler : IJobHandler
{
    private readonly IAppOnlyAnalysisService _analysisService;
    private readonly IIdempotencyService _idempotencyService;
    private readonly DocumentTelemetry _telemetry;
    private readonly ILogger<AppOnlyDocumentAnalysisJobHandler> _logger;
    private readonly TimeProvider _time;

    /// <summary>How long the processing lock lasts from its take and from each renewal.</summary>
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(10);
    private readonly OfficeJobStatusService _officeJobs;
    // Task 043: the re-index after a Completed profile. Optional so a construction without them (the handler's existing tests)
    // queues no re-index; all three are registered unconditionally, so the host always passes them.
    private readonly IDocumentDataverseService? _documents;
    private readonly IPostUploadIndexingEnqueuer? _indexingEnqueuer;
    private readonly IConfiguration? _configuration;

    /// <summary>
    /// Job type constant - must match the JobType used when enqueuing analysis jobs.
    /// </summary>
    public const string JobTypeName = "AppOnlyDocumentAnalysis";

    /// <summary>The <see cref="JobOutcome"/> error text of a delivery that was refused the processing lock.</summary>
    internal const string LockHeldError = "ProcessingLockHeld";

    /// <summary>
    /// The profile job's idempotency key. Without <paramref name="requestId"/> it is the document's key, so a repeat of
    /// the same automatic profile is skipped. With one, it carries the id of the request that asked for a fresh profile:
    /// a version save's job id (task 029) or a Generate Profile request's job id (task 068). A redelivery of that
    /// request repeats the key and still skips; every new request has its own and runs.
    /// </summary>
    public static string ProfileIdempotencyKey(Guid documentId, Guid? requestId = null) =>
        requestId is { } id
            ? $"analysis-{documentId}-documentprofile-version-{id:N}"
            : $"analysis-{documentId}-documentprofile";

    /// <summary>The <c>Source</c> the re-index job carries in its payload (telemetry and logs).</summary>
    internal const string ReindexSource = "DocumentProfileReindex";

    /// <summary>
    /// The most the re-index (the document read and the queue send together) may add to a profile job: a send takes well under a
    /// second. It runs on its own token, not the delivery's: a stop signal is not a reason to lose it (the delivery is redelivered and
    /// repeats the same key), and a slow queue must not hold the job's message lock.
    /// </summary>
    private static readonly TimeSpan ReindexBudget = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The key discriminator of the re-index a profile job queues: <c>profile-{jobId}</c>, which the enqueuer appends to the index
    /// job's key as <c>rag-index-{driveId}-{itemId}-version-profile-{jobId}</c>.
    /// </summary>
    /// <remarks>
    /// <para><b>Why the profile job's own id.</b> (a) The upload's own index job has the key <c>rag-index-{driveId}-{itemId}</c>, and
    /// <c>RagIndexingJobHandler</c> marks a key processed for 7 days after a successful index, so the same key would be a silent no-op
    /// for the whole week: the discriminator makes the key differ. (b) A Service Bus redelivery carries the same <see cref="JobContract"/>,
    /// so it carries the same id: a delivery that re-runs the profile after a crash between the queue send and this handler's
    /// processed marker repeats the key, and the second send is dropped by the index handler's marker. (c) Every profile request is
    /// its own job (a version save, a Generate Profile request, a later automatic profile after the profile marker expired), so a
    /// later re-profile of the same document has a new id and queues again, never meeting the earlier re-index's marker.</para>
    /// <para><b>Why not something else.</b> The document id alone (<c>profile-{documentId}</c>) repeats for every profile of the document,
    /// so a re-profile within 7 days would be a no-op and the index would keep the earlier profile's names. A hash of the names the
    /// profile wrote repeats when the names return to an earlier value (A, then B, then A again), which would also be a no-op while the
    /// index holds B. A timestamp is not stable across a redelivery. The job id is the only identity that is the same for one profile
    /// request and different for the next.</para>
    /// </remarks>
    internal static string ReindexDiscriminator(Guid profileJobId) => $"profile-{profileJobId:N}";

    public AppOnlyDocumentAnalysisJobHandler(
        IAppOnlyAnalysisService analysisService,
        IIdempotencyService idempotencyService,
        DocumentTelemetry telemetry,
        ILogger<AppOnlyDocumentAnalysisJobHandler> logger,
        OfficeJobStatusService officeJobs,
        IDocumentDataverseService? documents = null,
        IPostUploadIndexingEnqueuer? indexingEnqueuer = null,
        IConfiguration? configuration = null,
        TimeProvider? time = null)
    {
        _analysisService = analysisService ?? throw new ArgumentNullException(nameof(analysisService));
        _idempotencyService = idempotencyService ?? throw new ArgumentNullException(nameof(idempotencyService));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _officeJobs = officeJobs ?? throw new ArgumentNullException(nameof(officeJobs));
        _documents = documents;
        _indexingEnqueuer = indexingEnqueuer;
        _configuration = configuration;
        _time = time ?? TimeProvider.System;
    }

    public string JobType => JobTypeName;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogInformation(
                "Processing app-only document analysis job {JobId} for subject {SubjectId}, Attempt {Attempt}, CorrelationId {CorrelationId}",
                job.JobId, job.SubjectId, job.Attempt, job.CorrelationId);

            // Parse payload to get documentId and optional playbook name
            var payload = ParsePayload(job.Payload);
            if (payload == null || payload.DocumentId == Guid.Empty)
            {
                _logger.LogError("Invalid payload for analysis job {JobId}", job.JobId);
                _telemetry.RecordAnalysisJobFailure("invalid_payload");
                return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload", job.Attempt, stopwatch.Elapsed);
            }

            var documentId = payload.DocumentId;
            var playbookName = payload.PlaybookName; // Optional - will use default if null

            _logger.LogDebug(
                "Processing analysis for document {DocumentId}, playbook: {PlaybookName}",
                documentId, playbookName ?? AppOnlyAnalysisService.DefaultPlaybookName);

            // Build idempotency key - per ADR-004 pattern: analysis-{docId}-{analysisType}
            var idempotencyKey = job.IdempotencyKey;
            if (string.IsNullOrEmpty(idempotencyKey))
            {
                idempotencyKey = ProfileIdempotencyKey(documentId);
            }

            // Check idempotency - prevent duplicate processing
            if (await _idempotencyService.IsEventProcessedAsync(idempotencyKey, ct))
            {
                _logger.LogInformation(
                    "Document {DocumentId} analysis already processed (idempotency key: {IdempotencyKey})",
                    documentId, idempotencyKey);

                _telemetry.RecordAnalysisJobSkippedDuplicate();
                stopwatch.Stop();

                // A redelivery of a request this handler already finished: its row says so.
                await RecordRequestRowAsync(job, payload, OfficeJobStatus.Completed, null, ct);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            // Lock under this job's own id (task 068, #1086). A redelivery is the same job. A running copy renews its lock
            // (the heartbeat below), so an old lock under this job's id is a dead attempt's and the redelivery takes it over;
            // a recent one is a copy still running, and stays refused. Ownerless, the stale lock answered "another instance
            // is processing" and the redelivery was completed without a profile.
            var lockOwner = job.JobId.ToString("N");
            if (!await _idempotencyService.TryAcquireProcessingLockAsync(idempotencyKey, lockOwner, LockDuration, ct))
            {
                _logger.LogWarning(
                    "Could not acquire processing lock for document {DocumentId} (idempotency key: {IdempotencyKey})",
                    documentId, idempotencyKey);

                // Never done (#4300): the holder may be a dead attempt, this job's own faulted take, or another request's job with the same key
                // that fails later. The retry meets the processed marker, ends as done and records this request; the last delivery has no
                // retry behind it, so its request failed.
                if (job.IsFinalDelivery)
                {
                    await RecordRequestRowAsync(job, payload, OfficeJobStatus.Failed, FailureCodeRetriesExhausted, ct);
                }

                _telemetry.RecordAnalysisJobFailure("lock_held");
                stopwatch.Stop();
                return JobOutcome.Failure(job.JobId, JobType, LockHeldError, job.Attempt, stopwatch.Elapsed);
            }

            try
            {
                await using var heartbeat = ProcessingLockHeartbeat.StartForJob(
                    _idempotencyService, idempotencyKey, lockOwner, LockDuration, _time, _logger, ct);

                await RecordRequestRowAsync(job, payload, OfficeJobStatus.Running, null, ct);

                // Call AppOnlyAnalysisService to perform analysis
                var result = await _analysisService.AnalyzeDocumentAsync(documentId, playbookName, ct);

                // Data onboarding task 016 (FR-19): the service's MigrationGuard check suppressed the document (an unreleased
                // batch, or content not migrated). Nothing was profiled, so nothing is re-indexed and nothing is retried; the
                // processed marker is not written, so a request after the batch's release still runs.
                if (result.SuppressedReasonCode is { } suppressedReason)
                {
                    _logger.LogInformation(
                        "App-only document analysis job {JobId}: document {DocumentId} skipped, suppressed ({ReasonCode})",
                        job.JobId, documentId, suppressedReason);
                    await RecordRequestRowAsync(job, payload, OfficeJobStatus.Completed, null, ct);
                    return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
                }

                if (!result.IsSuccess)
                {
                    _logger.LogError(
                        "Analysis failed for document {DocumentId}: {Error}",
                        documentId, result.ErrorMessage);

                    // Check if this is a permanent or transient failure
                    if (IsPermanentFailure(result.ErrorMessage))
                    {
                        await RecordRequestRowAsync(job, payload, OfficeJobStatus.Failed, FailureCodePermanent, ct);
                        _telemetry.RecordAnalysisJobFailure("permanent_failure", result.AnalysisId);
                        return JobOutcome.Poisoned(
                            job.JobId, JobType,
                            $"Analysis failed: {result.ErrorMessage}",
                            job.Attempt, stopwatch.Elapsed);
                    }

                    // Transient failure - allow retry. The request's row stays Running while a retry is coming; only the
                    // last delivery's failure is the request's outcome.
                    if (job.IsFinalDelivery)
                    {
                        await RecordRequestRowAsync(job, payload, OfficeJobStatus.Failed, FailureCodeRetriesExhausted, ct);
                    }

                    _telemetry.RecordAnalysisJobFailure("transient_failure", result.AnalysisId);
                    return JobOutcome.Failure(
                        job.JobId, JobType,
                        result.ErrorMessage ?? "Analysis failed",
                        job.Attempt, stopwatch.Elapsed);
                }

                // The profile is Completed (the service wrote its fields and the status before it returned success). Queue ONE
                // re-index of the document so its chunks pick up the names the profile just wrote (task 043). Before the processed
                // marker on purpose: a crash after the send and before the marker redelivers this job, which repeats the same key.
                // Best effort: it never fails, retries or reverses the profile.
                await QueueReindexAsync(job, documentId);

                // Mark as processed
                await _idempotencyService.MarkEventAsProcessedAsync(
                    idempotencyKey,
                    TimeSpan.FromDays(7), // Keep record for 7 days
                    ct);

                _telemetry.RecordAnalysisJobSuccess(stopwatch.Elapsed, result.AnalysisId);

                // After the profile fields and the document's status are written: a pane that reads the row Completed
                // and then the document finds the finished profile.
                await RecordRequestRowAsync(job, payload, OfficeJobStatus.Completed, null, ct);

                _logger.LogInformation(
                    "App-only document analysis job {JobId} completed in {Duration}ms for document {DocumentId}, AnalysisId {AnalysisId}",
                    job.JobId, stopwatch.ElapsedMilliseconds, documentId, result.AnalysisId);

                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }
            finally
            {
                // Not with ct: on a graceful stop ct is cancelled, and a release that honoured it left the key locked for
                // ten minutes (task 068, #1086).
                await _idempotencyService.ReleaseProcessingLockAsync(idempotencyKey, lockOwner, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "App-only document analysis job {JobId} failed: {Error}", job.JobId, ex.Message);

            // Check for retryable vs permanent failures
            var isRetryable = IsRetryableException(ex);
            _telemetry.RecordAnalysisJobFailure(isRetryable ? "transient_error" : "permanent_error");

            if (!isRetryable || job.IsFinalDelivery)
            {
                await RecordRequestRowAsync(job, ParsePayload(job.Payload), OfficeJobStatus.Failed, ExceptionFailureMessage(ex), CancellationToken.None);
            }

            if (isRetryable)
            {
                return JobOutcome.Failure(job.JobId, JobType, ex.Message, job.Attempt, stopwatch.Elapsed);
            }

            // Permanent failure
            return JobOutcome.Poisoned(job.JobId, JobType, ex.Message, job.Attempt, stopwatch.Elapsed);
        }
    }

    /// <summary>
    /// Queues ONE app-only <c>RagIndexing</c> job for a document whose profile just completed, so the files index picks up the party
    /// names the profile wrote after the upload's first index (consolidation-r1 task 043, #3657). Never throws and never changes the
    /// profile's outcome: a failure to queue is logged (identifiers and the exception type only, ADR-015) and the profile result stands.
    /// </summary>
    /// <remarks>
    /// <para>Goes through <see cref="IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync"/>, so it respects every switch and skip
    /// rule that seam has (<c>Indexing:PostUploadEnqueueEnabled</c>, an empty or too large file, a type with no text); no new switch.
    /// The key is <see cref="ReindexDiscriminator"/> on the document's item key. The queued job reads the party names from the row when
    /// it runs, so it needs no names in the payload, and it recovers the chunks' parent from the row too.</para>
    /// <para>Nothing is queued for a document with no file pointer, and nothing is queued without a tenant: both are logged and the
    /// profile stands.</para>
    /// <para><b>Only when the document already has a completed index</b> (GitHub #3667, see <see cref="HasCompletedIndex"/>). A
    /// document whose first index has not completed is left to that index: it reads the profile's fields from the row when it runs,
    /// so a re-index here would index the same content twice (dev, 2026-12-11: the profile finished before the post-send job queued
    /// the email's first index, and both indexed the same chunk). A first index already running when the profile lands, which read
    /// the row before the profile wrote it, is <c>RagIndexingJobHandler</c>'s to catch: it reads the names again after its completion
    /// stamp and indexes once more when they changed. Between the two, exactly one index reads the row after the profile in every
    /// order; the proof is in <c>RagIndexingJobHandler.PartyNamesChangedDuringIndex</c>.</para>
    /// </remarks>
    private async Task QueueReindexAsync(JobContract job, Guid documentId)
    {
        if (_documents is null || _indexingEnqueuer is null)
        {
            _logger.LogDebug(
                "Document {DocumentId}: no re-index after the profile (the indexing seam is not available to this handler)", documentId);
            return;
        }

        var correlationId = string.IsNullOrWhiteSpace(job.CorrelationId) ? job.JobId.ToString("N") : job.CorrelationId;

        try
        {
            using var budget = new CancellationTokenSource(ReindexBudget);

            var tenantId = _configuration?["TENANT_ID"] ?? _configuration?["AzureAd:TenantId"];
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                _logger.LogWarning(
                    "[ProfileReindex] No re-index after the profile: no tenant is configured (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                    documentId, job.JobId, correlationId);
                return;
            }

            var document = await _documents.GetDocumentAsync(documentId.ToString(), budget.Token).ConfigureAwait(false);
            if (document is null
                || string.IsNullOrWhiteSpace(document.GraphDriveId)
                || string.IsNullOrWhiteSpace(document.GraphItemId))
            {
                _logger.LogInformation(
                    "[ProfileReindex] No re-index after the profile: the document row has no file pointer (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                    documentId, job.JobId, correlationId);
                return;
            }

            if (!HasCompletedIndex(document))
            {
                // GitHub #3667: no index of this document has completed, so none wrote chunks without the names the profile just
                // wrote. The first index is still to come and reads them from the row when it runs; one already running that read
                // the row before the profile is caught by RagIndexingJobHandler, which reads the names again after its stamp.
                _logger.LogInformation(
                    "[ProfileReindex] No re-index after the profile: the document has no completed index yet, so its first index reads the profile's fields (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                    documentId, job.JobId, correlationId);
                return;
            }

            var request = new PostUploadIndexingRequest(
                TenantId: tenantId,
                DriveId: document.GraphDriveId,
                ItemId: document.GraphItemId,
                FileName: document.FileName ?? document.Name,
                FileSizeBytes: document.FileSize,
                ContentType: document.MimeType,
                DocumentId: documentId.ToString(),
                ParentEntity: null,
                Source: ReindexSource,
                CorrelationId: correlationId,
                VersionDiscriminator: ReindexDiscriminator(job.JobId == Guid.Empty ? Guid.NewGuid() : job.JobId));

            var outcome = await _indexingEnqueuer.EnqueueAppOnlyIfApplicableAsync(request, budget.Token).ConfigureAwait(false);

            if (outcome.JobSubmitted)
            {
                _logger.LogInformation(
                    "[ProfileReindex] Queued re-index job {ReindexJobId} after the profile (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                    outcome.JobId, documentId, job.JobId, correlationId);
            }
            else if (outcome.FailureReason is { } failure)
            {
                // The queue refused the job (the enqueuer logged the exception type). The profile stands.
                _logger.LogWarning(
                    "[ProfileReindex] The re-index job after the profile could not be queued ({FailureReason}); the profile stands (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                    failure, documentId, job.JobId, correlationId);
            }
            else
            {
                // A skip of the seam's own (indexing off, empty or too large file, a type with no text): a job would not index it either.
                _logger.LogInformation(
                    "[ProfileReindex] No re-index queued after the profile ({SkipReason}) (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                    outcome.SkipReason ?? "unknown", documentId, job.JobId, correlationId);
            }
        }
        catch (Exception ex)
        {
            // The profile is done: a failed read or send of the re-index is never the profile's failure and is not retried by it.
            _logger.LogWarning(
                "[ProfileReindex] The re-index after the profile could not be queued ({ExceptionType}); the profile stands (DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId})",
                ex.GetType().Name, documentId, job.JobId, correlationId);
        }
    }

    /// <summary>
    /// Whether any index of the document has completed (GitHub #3667): the completion stamp every indexer writes
    /// (<c>sprk_searchindexcompletedon</c>), or either legacy stamp a document indexed before R3's lifecycle columns carries
    /// (<c>sprk_searchindexedon</c>, <c>sprk_searchindexed</c>). All three are already in the row <see cref="QueueReindexAsync"/> reads.
    /// </summary>
    internal static bool HasCompletedIndex(DocumentEntity document) =>
        document.SearchIndexCompletedOn.HasValue || document.SearchIndexedOn.HasValue || document.SearchIndexed == true;

    /// <summary>
    /// Moves a Generate Profile request's job row (issue #3136) to <paramref name="status"/>, so the pane that polls
    /// <c>GET /api/office/jobs/{jobId}</c> sees THIS job's own progress and result, not the document's status, which any
    /// earlier job also writes. Only for a job whose payload names <see cref="OfficeProfileQueue.JobSource"/>: the other
    /// producers of this job type (a save's profile, email intake) have no row. Best effort, like every status write on the
    /// save's path: a failed write is logged, and the profile itself is never failed or retried because of it.
    /// </summary>
    private async Task RecordRequestRowAsync(
        JobContract job,
        AppOnlyDocumentAnalysisPayload? payload,
        OfficeJobStatus status,
        string? errorMessage,
        CancellationToken ct)
    {
        if (!string.Equals(payload?.Source, OfficeProfileQueue.JobSource, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var current = await _officeJobs.GetAsync(job.JobId, userId: null, ct);
            if (current is null)
            {
                _logger.LogWarning(
                    "Generate Profile job {JobId} has no job row to record {Status} on; the pane's wait will end on its own cap.",
                    job.JobId, status);
                return;
            }

            // A finished request stays finished (K3). A redelivery that runs after the row is Completed must not move it back
            // to Running or on to Failed: the pane that already showed the profile would read a reversed outcome. Completed
            // again is the same write.
            if (current.Status == OfficeJobStatus.Completed && status != OfficeJobStatus.Completed)
            {
                _logger.LogInformation(
                    "Generate Profile job {JobId} is already Completed; not recording {Status} over it.",
                    job.JobId, status);
                return;
            }

            var terminal = status is OfficeJobStatus.Completed or OfficeJobStatus.Failed;
            await _officeJobs.RecordAsync(
                current with
                {
                    Status = status,
                    Progress = terminal ? 100 : 50,
                    CurrentPhase = status switch
                    {
                        OfficeJobStatus.Completed => "Complete",
                        OfficeJobStatus.Failed => "Failed",
                        _ => "Profiling",
                    },
                    StartedAt = current.StartedAt ?? DateTimeOffset.UtcNow,
                    CompletedAt = terminal ? DateTimeOffset.UtcNow : null,
                    Error = status == OfficeJobStatus.Failed
                        ? new JobError
                        {
                            Code = "OFFICE_PROFILE_FAILED",
                            Message = "The profile could not be generated.",
                            Retryable = true,
                        }
                        : null,
                },
                errorMessage,
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not record {Status} on Generate Profile job {JobId}'s row; the pane's wait will end on its own cap.",
                status, job.JobId);
        }
    }

    /// <summary>What <c>sprk_errormessage</c> holds for a profile the analysis refused for good. The raw text is logged, not stored (see <see cref="ExceptionFailureMessage"/>).</summary>
    internal const string FailureCodePermanent = "PROFILE_ANALYSIS_REFUSED: the analysis could not run for this document.";

    /// <summary>What <c>sprk_errormessage</c> holds for a profile whose every delivery failed with a transient error.</summary>
    internal const string FailureCodeRetriesExhausted = "PROFILE_ANALYSIS_FAILED: every attempt failed; the last error is in the service log.";

    /// <summary>
    /// What <c>sprk_errormessage</c> holds for a profile that threw: an error code and the exception's type, never its
    /// message. <c>sprk_errormessage</c> is metadata and holds 2,000 characters; an exception's message can carry a response
    /// body or be any length, and a value over the limit makes Dataverse refuse the whole update, which left the row Running
    /// (#3136 review). The full text goes to the log.
    /// </summary>
    internal static string ExceptionFailureMessage(Exception ex) =>
        $"PROFILE_EXCEPTION: {ex.GetType().Name}; the message is in the service log.";

    private AppOnlyDocumentAnalysisPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload == null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<AppOnlyDocumentAnalysisPayload>(payload, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse app-only analysis job payload");
            return null;
        }
    }

    /// <summary>
    /// Determines if the failure is permanent (should not retry).
    /// </summary>
    private static bool IsPermanentFailure(string? errorMessage)
    {
        if (string.IsNullOrEmpty(errorMessage))
            return false;

        // Permanent failures that should not be retried
        return errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("no file reference", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("Playbook", StringComparison.OrdinalIgnoreCase) &&
               errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines if an exception represents a transient failure that should be retried.
    /// </summary>
    private static bool IsRetryableException(Exception ex)
    {
        // The lock's store gave no answer (#4300): nothing ran, so the retry does the work.
        if (ex is ProcessingLockUnavailableException)
        {
            return true;
        }

        // HTTP 429 (throttling), 503 (service unavailable), timeouts
        if (ex is HttpRequestException)
        {
            return true;
        }

        // Check for known transient exception types
        var exceptionName = ex.GetType().Name;
        return exceptionName.Contains("Throttling", StringComparison.OrdinalIgnoreCase) ||
               exceptionName.Contains("ServiceUnavailable", StringComparison.OrdinalIgnoreCase) ||
               exceptionName.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ||
               exceptionName.Contains("Transient", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Payload structure for app-only document analysis jobs.
/// </summary>
public class AppOnlyDocumentAnalysisPayload
{
    /// <summary>
    /// The Dataverse document ID to analyze.
    /// </summary>
    public Guid DocumentId { get; set; }

    /// <summary>
    /// Optional playbook name override. If null, uses default "Document Profile".
    /// </summary>
    public string? PlaybookName { get; set; }

    /// <summary>
    /// Source of the analysis request: "EmailAttachment", "BulkImport", "Manual", etc.
    /// </summary>
    public string? Source { get; set; }

    /// <summary>
    /// When the job was enqueued.
    /// </summary>
    public DateTimeOffset? EnqueuedAt { get; set; }
}
