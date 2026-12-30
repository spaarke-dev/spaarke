using System.Diagnostics;
using System.Text.Json;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Workspace;

namespace Sprk.Bff.Api.Services.Records.Jobs;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 023 (spec FR-03, FR-10; ADR-004, ADR-013, ADR-015, ADR-017, ADR-052).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: AppOnlyDocumentAnalysisJobHandler (the IJobHandler on sdap-jobs that profiles a SAVED sprk_document by document id and
//     writes Dataverse) and OfficeProfileQueue (its producer). DetachedPlaybookRunner needs a host record; a draft has none.
//   Extension: not possible. That handler reads a document row and writes Dataverse; this job reads a Redis draft and writes only
//     into that draft. It copies the handler's shape (job type constant, idempotency key helper, processed marker, owner-keyed lock)
//     and calls the pre-fill services unchanged.
//   Cost of doing nothing: an attached file could not pre-fill within Copilot's 30 s tool limit, so the widget would have no progress
//     or result (FR-03, owner Q3).
// PLACEMENT (root section 10, bff-extensions): in the BFF, Services/Records/Jobs, on the existing sdap-jobs queue (ADR-052: queue ->
//   ADR-004 IJobHandler, host = the BFF job processor). No new package, endpoint, BackgroundService or timer. Two Scoped
//   registrations in JobProcessingModule (ADR-010).
// =====================================================================================================================

/// <summary>
/// The pre-fill job of a Copilot draft (spec FR-03): reads the caller's staged files from the draft, runs the matter or project
/// pre-fill through task 021's staged-files entry point, and writes the stage and the result into the draft, so
/// <c>spaarke_get_record_draft</c> can show <c>queued → reading → extracting → done | nothing_found | not_configured | failed</c>.
/// </summary>
/// <remarks>
/// <para><b>What the job carries (ADR-015).</b> <see cref="RecordPrefillPayload"/>: draft id, tenant, the caller's <c>oid</c>, the draft
/// kind and the enqueue time. Never file bytes, file names, hints or field values. The handler reads the files from
/// <see cref="RecordDraftStore"/> under the payload's tenant + oid + draft id, and writes only into that draft.</para>
/// <para><b>No user token, no ambient request (ADR-052, ADR-028 A10).</b> The tenant and the caller come from the payload the tool wrote
/// from the verified token. A payload whose tenant or oid does not own the draft id finds no draft (the store keys on all three), so
/// the job drops quietly: no read of another caller's files, no write. The job reads and writes no Dataverse data.</para>
/// <para><b>AI only through the pre-fill services (ADR-013).</b> No AI type is injected here: <see cref="MatterPreFillService"/> and
/// <see cref="ProjectPreFillService"/> reach the bound Action through <c>IWorkspacePrefillAi</c>.</para>
/// <para><b>Idempotent per draft (ADR-004).</b> The key is <see cref="IdempotencyKey"/> (from the draft id). A finished draft is marked
/// processed, and a redelivery that finds the marker, or finds the draft already at a terminal stage (the marker write can fail after
/// the stage write), completes without running the AI. A delivery that finds the lock held, or cannot ask for it, is retried, never
/// completed (#4300): the holder may be a dead delivery, whose lock is taken over after it is old enough (same owner = same job id).
/// When the holder finished, the retry finds the marker.</para>
/// <para><b>Outcomes (closed).</b> Not configured (no Action bound, or AI features off) → <c>NotConfigured</c>; no extractable text or no field
/// in a well-formed answer → <c>NothingFound</c>; timeout, exception, an unparseable model answer, a result code this handler does not know,
/// or fields for an update draft that holds no proposal → <c>Failed</c>; fields returned → <c>Done</c> with them in the draft. In every case the draft stays
/// readable and usable and the job completes (<see cref="JobOutcome.Success"/>): a pre-fill that timed out is not retried (another
/// 45 s for the same answer). A draft that is missing or expired ends the job as Success with one Information line ("dropped"). A
/// store that is unavailable (the Redis cache throwing) is logged and the job fails per the processor's retry rules; on the final
/// delivery it also tries to leave the draft at a Failed stage.</para>
/// <para><b>Update drafts (FR-10, owner Q5).</b> The result is stored as <see cref="RecordUpdateProposal.FileProposals"/> for the pre-fill
/// fields only (title, description, type, practice area), never a write. A field the user already typed a change for keeps the typed
/// change (no second proposal for it). The job reads no Dataverse data, so a file proposal's <c>CurrentValue</c> is <c>null</c>.</para>
/// <para><b>Logs (ADR-015, NFR-05).</b> Job id, draft id, tenant and oid (opaque), stage, outcome code, counts, sizes and timings.
/// Never a file name, extracted text, model output, field value or exception message (an exception is logged by type only);
/// <see cref="PreFillResponse.DebugRawAiResponse"/> carries model output and is read here only for its outcome prefix.</para>
/// </remarks>
internal sealed class RecordPrefillJobHandler : IJobHandler
{
    /// <summary>The job type the producer queues and this handler claims.</summary>
    public const string JobTypeName = "RecordPrefill";

    /// <summary>The <see cref="JobOutcome"/> error text of a delivery that was refused the processing lock.</summary>
    internal const string LockHeldError = "ProcessingLockHeld";

    private const string CreateKind = "create";
    private const string UpdateKind = "update";

    // The pre-fill fields and the RecordFieldSets keys they land in (the same on a matter and a project).
    private const string TitleKey = "title";
    private const string DescriptionKey = "description";
    private const string TypeKey = "type";
    private const string PracticeAreaKey = "practiceArea";

    // Outcome codes of the pre-fill services' empty responses (MatterPreFillService: the prefix of DebugRawAiResponse;
    // ProjectPreFillService: ProjectPreFillResponse.OutcomeCode).
    private const string NoTextCode = "NO_TEXT";
    private const string TimeoutCode = "TIMEOUT";
    private const string ExceptionCode = "EXCEPTION";
    private const string ParseFailedCode = "PARSE_FAILED";
    private const string NoFieldsCode = MatterPreFillService.NoFieldsReasonCode;
    private const string OkCode = "OK";

    /// <summary>Reason codes written into the draft's pre-fill state; stable words, never an exception message.</summary>
    internal static class Reasons
    {
        public const string NotConfigured = "not_configured";
        public const string NoText = "no_text";
        public const string NoFields = "no_fields";
        public const string NoFiles = "no_files";
        public const string Timeout = "timeout";
        public const string Exception = "exception";
        public const string ParseFailed = "parse_failed";
        public const string FilesMissing = "files_missing";
        public const string RecordTypeUnsupported = "record_type_unsupported";
        public const string QueueUnavailable = "queue_unavailable";
        public const string RetriesExhausted = "retries_exhausted";
        public const string NoProposal = "no_proposal";
        public const string UnknownOutcome = "unknown_outcome";
    }

    // From the take and from each renewal: a running pre-fill renews it, a dead delivery's is taken over by the job's next one.
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(10);

    // The processed marker outlives the draft (4 h) and every retry of the job (about 15 min).
    private static readonly TimeSpan ProcessedMarkerLifetime = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly RecordDraftStore _drafts;
    private readonly MatterPreFillService _matterPreFill;
    private readonly ProjectPreFillService _projectPreFill;
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<RecordPrefillJobHandler> _logger;
    private readonly TimeProvider _time;

    public RecordPrefillJobHandler(
        RecordDraftStore drafts,
        MatterPreFillService matterPreFill,
        ProjectPreFillService projectPreFill,
        IIdempotencyService idempotency,
        ILogger<RecordPrefillJobHandler> logger,
        TimeProvider? time = null)
    {
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
        _matterPreFill = matterPreFill ?? throw new ArgumentNullException(nameof(matterPreFill));
        _projectPreFill = projectPreFill ?? throw new ArgumentNullException(nameof(projectPreFill));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    public string JobType => JobTypeName;

    /// <summary>
    /// The job's idempotency key: one per draft, so a redelivered message never runs the AI twice for the same draft
    /// (like <c>AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey</c>, keyed on the draft id).
    /// </summary>
    public static string IdempotencyKey(string draftId) => $"record-prefill-{draftId}";

    /// <summary>The wire spelling of a draft kind in the payload.</summary>
    internal static string KindText(RecordDraftKind kind) => kind == RecordDraftKind.Update ? UpdateKind : CreateKind;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        var payload = ParsePayload(job.Payload);
        var owner = payload is null ? null : RecordDraftOwner.TryCreate(payload.TenantId, payload.CallerOid);
        if (payload is null || owner is null || !IsDraftId(payload.DraftId))
        {
            _logger.LogError("RecordPrefill job {JobId}: invalid payload (CorrelationId {CorrelationId}).", job.JobId, job.CorrelationId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload", job.Attempt, stopwatch.Elapsed);
        }

        var draftId = payload.DraftId;
        var key = IdempotencyKey(draftId);

        try
        {
            _logger.LogInformation(
                "RecordPrefill job {JobId} started: DraftId {DraftId}, Tid {Tid}, Oid {Oid}, Kind {Kind}, Attempt {Attempt}, Delivery {Delivery}, CorrelationId {CorrelationId}.",
                job.JobId, draftId, owner.TenantId, owner.Oid, payload.Kind, job.Attempt, job.DeliveryCount, job.CorrelationId);

            if (await _idempotency.IsEventProcessedAsync(key, ct))
            {
                _logger.LogInformation(
                    "RecordPrefill job {JobId}: draft {DraftId} already pre-filled (idempotency marker present); nothing to do.", job.JobId, draftId);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            // The lock is held under this job's own id, and a running copy renews it (the heartbeat below): an old lock under its own id
            // is a dead attempt's and is taken over; a recent one is a copy still running and stays refused (same rule as
            // AppOnlyDocumentAnalysisJobHandler).
            var lockOwner = job.JobId.ToString("N");
            if (!await _idempotency.TryAcquireProcessingLockAsync(key, lockOwner, LockDuration, ct))
            {
                _logger.LogWarning(
                    "RecordPrefill job {JobId}: the lock of draft {DraftId} is held by another delivery (final delivery {Final}).",
                    job.JobId, draftId, job.IsFinalDelivery);
                return await FailAsync(job, owner, draftId, LockHeldError, stopwatch);
            }

            try
            {
                await using var heartbeat = ProcessingLockHeartbeat.StartForJob(_idempotency, key, lockOwner, LockDuration, _time, _logger, ct);
                return await RunAsync(job, owner, payload, key, stopwatch, ct);
            }
            finally
            {
                // Not with ct: on a graceful stop ct is cancelled and the cache refuses a cancelled token, which left the key locked.
                await _idempotency.ReleaseProcessingLockAsync(key, lockOwner, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host is stopping: the message is redelivered and finds the draft where this delivery left it. On the FINAL delivery
            // nothing redelivers it, so the draft is moved to Failed (retries_exhausted) rather than left at reading/extracting.
            _logger.LogWarning(
                "RecordPrefill job {JobId}: cancelled for draft {DraftId} (final delivery {Final}).", job.JobId, draftId, job.IsFinalDelivery);
            return await FailAsync(job, owner, draftId, "cancelled", stopwatch);
        }
        catch (Exception ex)
        {
            // The exception TYPE only: its message can name a file or carry text (ADR-015).
            _logger.LogError(
                "RecordPrefill job {JobId} failed for draft {DraftId}: {ExceptionType} (final delivery {Final}).",
                job.JobId, draftId, ex.GetType().Name, job.IsFinalDelivery);
            return await FailAsync(job, owner, draftId, ex.GetType().Name, stopwatch);
        }
    }

    private async Task<JobOutcome> RunAsync(
        JobContract job,
        RecordDraftOwner owner,
        RecordPrefillPayload payload,
        string key,
        Stopwatch stopwatch,
        CancellationToken ct)
    {
        var draftId = payload.DraftId;

        var read = await _drafts.GetAsync(owner, draftId, ct);
        if (read.Outcome == RecordDraftOutcome.NotFound)
        {
            return Dropped(job, draftId, stopwatch);
        }

        if (read.Outcome != RecordDraftOutcome.Ok || read.Value is not { } draft)
        {
            return await StoreUnavailableAsync(job, owner, draftId, "get", stopwatch);
        }

        // The draft is the authority on its kind; the payload's copy only has to agree.
        if (!string.Equals(payload.Kind, KindText(draft.Kind), StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "RecordPrefill job {JobId}: the payload kind {PayloadKind} differs from the draft's kind {DraftKind} (draft {DraftId}); the draft's kind is used.",
                job.JobId, payload.Kind, KindText(draft.Kind), draftId);
        }

        if (draft.PreFill is { Stage: var stage } && IsTerminal(stage))
        {
            _logger.LogInformation(
                "RecordPrefill job {JobId}: draft {DraftId} is already at stage {Stage}; nothing to do.", job.JobId, draftId, stage);
            await _idempotency.MarkEventAsProcessedAsync(key, ProcessedMarkerLifetime, ct);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        if (draft.Files.Count == 0)
        {
            return await FinishAsync(job, owner, draft, key, new PreFillOutcome(RecordPreFillStage.NothingFound, null, Reasons.NoFiles), 0, stopwatch, ct);
        }

        // ---- reading: the staged files from the draft, as the payload's caller ----
        var write = await WriteStageAsync(owner, draftId, RecordPreFillStage.Reading, ct);
        if (write != WriteResult.Ok)
        {
            return write == WriteResult.Gone ? Dropped(job, draftId, stopwatch) : await StoreUnavailableAsync(job, owner, draftId, "stage", stopwatch);
        }

        var staged = new List<PreFillStagedFile>(draft.Files.Count);
        long totalBytes = 0;
        foreach (var descriptor in draft.Files)
        {
            var file = await _drafts.GetFileAsync(owner, draftId, descriptor.FileId, ct);
            if (file.Outcome == RecordDraftOutcome.Unavailable)
            {
                return await StoreUnavailableAsync(job, owner, draftId, "get-file", stopwatch);
            }

            if (file.Outcome != RecordDraftOutcome.Ok || file.Value is not { } content)
            {
                // The draft is there but a file entry is not (evicted): the pre-fill cannot run; the form stays usable.
                return await FinishAsync(
                    job, owner, draft, key, new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.FilesMissing), staged.Count, stopwatch, ct);
            }

            totalBytes += content.Content.LongLength;
            staged.Add(new PreFillStagedFile(descriptor.Name, descriptor.ContentType, content.Content));
        }

        // ---- extracting: text extraction and the bound Action, one call into the pre-fill service ----
        write = await WriteStageAsync(owner, draftId, RecordPreFillStage.Extracting, ct);
        if (write != WriteResult.Ok)
        {
            return write == WriteResult.Gone ? Dropped(job, draftId, stopwatch) : await StoreUnavailableAsync(job, owner, draftId, "stage", stopwatch);
        }

        var traceId = string.IsNullOrWhiteSpace(job.CorrelationId) ? job.JobId.ToString("N") : job.CorrelationId;
        PreFillOutcome outcome;
        try
        {
            outcome = await RunPreFillAsync(draft.RecordType, owner, staged, traceId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Text extraction threw (the services catch their own AI failures). Type only: the message can name a file.
            _logger.LogWarning(
                "RecordPrefill job {JobId}: pre-fill threw for draft {DraftId}: {ExceptionType}.", job.JobId, draftId, ex.GetType().Name);
            outcome = new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.Exception);
        }

        // The services answer a cancelled token as an EXCEPTION result; a stop is not a finished pre-fill.
        ct.ThrowIfCancellationRequested();

        return await FinishAsync(job, owner, draft, key, outcome, staged.Count, stopwatch, ct, totalBytes);
    }

    private Task<PreFillOutcome> RunPreFillAsync(
        string recordType,
        RecordDraftOwner owner,
        IReadOnlyList<PreFillStagedFile> files,
        string traceId,
        CancellationToken ct)
    {
        // The tenant is the one the job carries: never an ambient claim or configuration value.
        if (string.Equals(recordType, RecordFieldSets.Matter, StringComparison.Ordinal))
        {
            return RunMatterAsync(owner, files, traceId, ct);
        }

        if (string.Equals(recordType, RecordFieldSets.Project, StringComparison.Ordinal))
        {
            return RunProjectAsync(owner, files, traceId, ct);
        }

        return Task.FromResult(new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.RecordTypeUnsupported));
    }

    private async Task<PreFillOutcome> RunMatterAsync(
        RecordDraftOwner owner, IReadOnlyList<PreFillStagedFile> files, string traceId, CancellationToken ct)
    {
        var response = await _matterPreFill.AnalyzeStagedFilesAsync(owner.TenantId, owner.Oid, files, traceId, ct);

        return Map(
            CodeOf(response.DebugRawAiResponse),
            () => Fields(
                (TitleKey, response.MatterName),
                (DescriptionKey, response.Summary),
                (TypeKey, response.MatterTypeName),
                (PracticeAreaKey, response.PracticeAreaName)));
    }

    private async Task<PreFillOutcome> RunProjectAsync(
        RecordDraftOwner owner, IReadOnlyList<PreFillStagedFile> files, string traceId, CancellationToken ct)
    {
        var response = await _projectPreFill.AnalyzeStagedFilesAsync(owner.TenantId, owner.Oid, files, traceId, ct);

        return Map(
            response.OutcomeCode,
            () => Fields(
                (TitleKey, response.ProjectName),
                (DescriptionKey, response.Description),
                (TypeKey, response.ProjectTypeName),
                (PracticeAreaKey, response.PracticeAreaName)));
    }

    /// <summary>
    /// The closed outcome mapping. <paramref name="code"/> is the empty response's code (or <c>null</c>/<c>OK</c> for a response that
    /// has fields). The fields are read only for a <c>null</c> or <c>OK</c> code; any other code the handler does not name is a failure.
    /// </summary>
    internal static PreFillOutcome Map(string? code, Func<Dictionary<string, string?>> fields)
    {
        switch (code)
        {
            case null:
            case OkCode:
                break;
            case MatterPreFillService.NotConfiguredReasonCode:
                return new PreFillOutcome(RecordPreFillStage.NotConfigured, null, Reasons.NotConfigured);
            case NoTextCode:
                return new PreFillOutcome(RecordPreFillStage.NothingFound, null, Reasons.NoText);
            case TimeoutCode:
                return new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.Timeout);
            case ExceptionCode:
                return new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.Exception);
            case ParseFailedCode:
                return new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.ParseFailed);
            case NoFieldsCode:
                return new PreFillOutcome(RecordPreFillStage.NothingFound, null, Reasons.NoFields);
            default:
                // Closed set: a code this handler does not know is not "nothing found". Failing keeps a new service code from reading as an
                // empty result; the code itself is a fixed word but is not logged or stored (nothing here proves it is).
                return new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.UnknownOutcome);
        }

        var found = fields();
        return found.Count > 0
            ? new PreFillOutcome(RecordPreFillStage.Done, found, null)
            : new PreFillOutcome(RecordPreFillStage.NothingFound, null, Reasons.NoFields);
    }

    /// <summary>
    /// The prefix of a matter response's <c>DebugRawAiResponse</c> ("TIMEOUT: …", "OK: …"): its outcome code only. The text after the
    /// colon is model output or an exception message and is never read, kept or logged. A prefix that is not an upper-case code is
    /// <c>UNKNOWN</c> (a failure in <see cref="Map"/>), not <c>null</c> (which means a response with fields).
    /// </summary>
    internal static string? CodeOf(string? debug)
    {
        if (string.IsNullOrEmpty(debug))
        {
            return null;
        }

        var colon = debug.IndexOf(':');
        var prefix = colon > 0 ? debug[..colon] : debug;
        return prefix.All(c => c is >= 'A' and <= 'Z' or '_') ? prefix : "UNKNOWN";
    }

    private static Dictionary<string, string?> Fields(params (string Key, string? Value)[] values)
    {
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                fields[key] = value.Trim();
            }
        }

        return fields;
    }

    /// <summary>Writes the terminal stage and the result into the draft, marks the draft processed, and ends the job.</summary>
    private async Task<JobOutcome> FinishAsync(
        JobContract job,
        RecordDraftOwner owner,
        RecordDraft draft,
        string key,
        PreFillOutcome outcome,
        int fileCount,
        Stopwatch stopwatch,
        CancellationToken ct,
        long totalBytes = 0)
    {
        var isUpdate = draft.Kind == RecordDraftKind.Update;

        // What is actually written (an update draft with no proposal cannot hold the result); read after the write for the log line.
        var effective = outcome;
        var written = await _drafts.UpdateAsync(owner, draft.DraftId, current =>
        {
            effective = outcome;
            if (!isUpdate)
            {
                return current with { PreFill = new RecordPreFillState(outcome.Stage, outcome.Fields, outcome.Reason) };
            }

            // An update stores the result as proposals (pre-fill fields only), never in PreFill.Fields and never as a write. An update
            // draft with no proposal has nowhere to put them: that is a failure, not a "done" that drops the fields.
            var proposal = current.Proposal;
            if (proposal is null && outcome.Fields is { Count: > 0 })
            {
                effective = new PreFillOutcome(RecordPreFillStage.Failed, null, Reasons.NoProposal);
                return current with { PreFill = new RecordPreFillState(effective.Stage, null, effective.Reason) };
            }

            if (proposal is not null && outcome.Fields is { Count: > 0 } fields)
            {
                // A typed field wins over the file, including one typed equal to its current value (pinned: no change was staged for it).
                var typed = proposal.Changes.Select(c => c.Field).Concat(proposal.PinnedFields ?? []).ToHashSet(StringComparer.Ordinal);
                var recordType = current.RecordType;
                proposal = proposal with
                {
                    FileProposals =
                    [
                        .. fields
                            .Where(f => !typed.Contains(f.Key))
                            // A value longer than its column is never offered: the card shows a file value whole (Save writes it whole), and
                            // Dataverse would refuse it anyway (task 043 fix round 1).
                            .Where(f => FitsColumn(recordType, f.Key, f.Value))
                            .Select(f => new RecordDraftChange(f.Key, null, f.Value, RecordChangeSource.File)),
                    ],
                };
            }

            return current with { PreFill = new RecordPreFillState(outcome.Stage, null, outcome.Reason), Proposal = proposal };
        }, ct);

        if (written.Outcome == RecordDraftOutcome.NotFound)
        {
            return Dropped(job, draft.DraftId, stopwatch);
        }

        if (!written.IsOk)
        {
            return await StoreUnavailableAsync(job, owner, draft.DraftId, "result", stopwatch);
        }

        // After the result is in the draft: a crash between the two is caught by the terminal-stage check on redelivery.
        await _idempotency.MarkEventAsProcessedAsync(key, ProcessedMarkerLifetime, ct);

        _logger.LogInformation(
            "RecordPrefill job {JobId} finished: DraftId {DraftId}, Kind {Kind}, Stage {Stage}, Reason {Reason}, FieldCount {FieldCount}, FileCount {FileCount}, TotalBytes {TotalBytes}, ElapsedMs {ElapsedMs}.",
            job.JobId, draft.DraftId, KindText(draft.Kind), effective.Stage, effective.Reason ?? "-", effective.Fields?.Count ?? 0, fileCount, totalBytes,
            stopwatch.ElapsedMilliseconds);
        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    /// <summary>
    /// The longest plain value (in characters) the column of an update proposal's field holds, from the SpaarkeMaster solution's Entity.xml
    /// (<c>sprk_mattername</c> and <c>sprk_projectname</c> 1,000; <c>sprk_matterdescription</c> 4,000; <c>sprk_projectdescription</c> 5,000); null
    /// for a field with no bound here (a lookup's display name is never written as text).
    /// </summary>
    internal static int? ColumnMaxLength(string? recordType, string fieldKey) => fieldKey switch
    {
        TitleKey => 1_000,
        DescriptionKey => string.Equals(recordType, RecordFieldSets.Project, StringComparison.Ordinal) ? 5_000 : 4_000,
        _ => null,
    };

    private static bool FitsColumn(string? recordType, string fieldKey, string? value) =>
        value is null || ColumnMaxLength(recordType, fieldKey) is not { } max || value.Length <= max;

    private async Task<WriteResult> WriteStageAsync(RecordDraftOwner owner, string draftId, RecordPreFillStage stage, CancellationToken ct)
    {
        var result = await _drafts.UpdateAsync(owner, draftId, d => d with { PreFill = new RecordPreFillState(stage) }, ct);
        return result.Outcome switch
        {
            RecordDraftOutcome.Ok => WriteResult.Ok,
            RecordDraftOutcome.NotFound => WriteResult.Gone,
            _ => WriteResult.Unavailable,
        };
    }

    private JobOutcome Dropped(JobContract job, string draftId, Stopwatch stopwatch)
    {
        // Expired, deleted (Create/Save/Cancel) or never the payload caller's: the same answer, and nothing was written.
        _logger.LogInformation("RecordPrefill job {JobId}: draft {DraftId} not found for the payload's caller (expired or deleted); dropped.", job.JobId, draftId);
        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    private async Task<JobOutcome> StoreUnavailableAsync(JobContract job, RecordDraftOwner owner, string draftId, string operation, Stopwatch stopwatch)
    {
        _logger.LogWarning(
            "RecordPrefill job {JobId}: the draft store was unavailable ({Operation}) for draft {DraftId} (final delivery {Final}); the job fails and is retried.",
            job.JobId, operation, draftId, job.IsFinalDelivery);
        return await FailAsync(job, owner, draftId, "draft store unavailable", stopwatch);
    }

    /// <summary>
    /// Ends the delivery as a failure the processor retries. On the final delivery nothing will retry, so the draft is moved to a Failed
    /// stage (best effort: the store may be what failed) rather than left at "extracting" until it expires. A draft already at a terminal
    /// stage keeps it: another delivery finished it.
    /// </summary>
    private async Task<JobOutcome> FailAsync(JobContract job, RecordDraftOwner owner, string draftId, string error, Stopwatch stopwatch)
    {
        if (job.IsFinalDelivery)
        {
            try
            {
                await _drafts.UpdateAsync(
                    owner,
                    draftId,
                    d => d.PreFill is { Stage: var stage } && IsTerminal(stage)
                        ? d
                        : d with { PreFill = new RecordPreFillState(RecordPreFillStage.Failed, null, Reasons.RetriesExhausted) },
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("RecordPrefill job {JobId}: could not mark draft {DraftId} failed: {ExceptionType}.", job.JobId, draftId, ex.GetType().Name);
            }
        }

        return JobOutcome.Failure(job.JobId, JobType, error, job.Attempt, stopwatch.Elapsed);
    }

    private static bool IsTerminal(RecordPreFillStage stage) =>
        stage is RecordPreFillStage.Done or RecordPreFillStage.NothingFound or RecordPreFillStage.NotConfigured or RecordPreFillStage.Failed;

    /// <summary>A draft id is 32 lowercase hex digits (the store's id); anything else is not a key part.</summary>
    private static bool IsDraftId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static RecordPrefillPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            return payload.RootElement.Deserialize<RecordPrefillPayload>(PayloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private enum WriteResult
    {
        Ok,
        Gone,
        Unavailable,
    }

    internal sealed record PreFillOutcome(RecordPreFillStage Stage, Dictionary<string, string?>? Fields, string? Reason);
}

/// <summary>
/// The RecordPrefill job's payload (ADR-015): ids and the kind, nothing from the draft's content. <see cref="Kind"/> is
/// <c>create</c> or <c>update</c>.
/// </summary>
internal sealed record RecordPrefillPayload(string DraftId, string TenantId, string CallerOid, string Kind, DateTimeOffset EnqueuedAt);
