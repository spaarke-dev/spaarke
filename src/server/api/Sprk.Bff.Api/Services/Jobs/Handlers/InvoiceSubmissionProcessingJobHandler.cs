using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Jobs.Handlers;

/// <summary>
/// ADR-004 job handler for <see cref="InvoiceSubmissionService.JobType"/> (ebilling-r1 task 049 part E, spec FR-20 / FR-21 / NFR-08, D-101):
/// the thin shell around the Processing Pipeline. It owns only the job-framework concerns - payload, the eBilling flag, one run per submission,
/// the step-0 re-read, the document download, the status writes that are the job's (Processing, Failed, and Rejected for a document that
/// could not be read) and the mapping of every component result to a <see cref="JobOutcome"/>. The pipeline itself is the three components it
/// composes: <see cref="IInvoiceSubmissionProcessor"/> (read, resolve, code, evaluate, decide; writes nothing), <see cref="IInvoiceSubmissionPersister"/>
/// (the one all-or-nothing transaction) and <see cref="IInvoiceSubmissionAfterSteps"/> (Signals, Decision Record, indexing, notification and, LAST,
/// the terminal status). Notes: <c>projects/ebilling-r1/notes/049-submission-processing-job.md</c>, section 14.
/// </summary>
/// <remarks>
/// <para><b>Step 0 (NFR-08).</b> (a) the payload <c>{submissionId}</c> (invalid: Poisoned); (b) the processing lock
/// <c>invoice-submission:{id:N}</c> owned by the job id, held and renewed for the whole run and released in <c>finally</c> (a delivery that cannot take it
/// returns Failure and is retried; two deliveries of one submission therefore never create two invoices or record the rejection twice - 074
/// K1 / K-4); (c) the re-read: missing row is Success (044 K4), a terminal status (Accepted, Rejected, Failed) is a no-op Success and comes
/// FIRST, a Processing submission that already links its invoice is RESUMED through <see cref="IInvoiceSubmissionAfterSteps.ResumeAsync"/>
/// (never re-evaluated, so the terminal cannot contradict the committed outcome), anything else restarts from the read; (d) a submission
/// without its tracking number (D-87) or another field the pipeline cannot default is Failed, Poisoned, before Processing is written.</para>
/// <para><b>A Failed submission is terminal.</b> A redelivered Failed submission is a no-op Success. Recovery from Failed is a new submission
/// (D-37: a resubmission), not a replay. A message that outlives a flag flipped off never overwrites a finished submission: the flag is checked
/// on the re-read, after the terminal rule. <b>The one exception (ebilling-r1 task 094):</b> a submission Failed by the commit gate's undo
/// (<see cref="SubmissionCommitGate.UndoReasonCodes"/>) may still hold rows of the commit when a delete of the undo faulted (held); its
/// redelivery runs the compensation (<see cref="SubmissionCommitGate.CompensateAsync"/>) instead of the no-op, and nothing else.</para>
/// <para><b>Outcomes.</b> Permanent failures write <c>sprk_processingstatus = Failed</c> and <c>sprk_outcomereasoncode</c> (ADR-017: the status is
/// written, never left ambiguous) and return Poisoned, so nothing retries. Transient ones return Failure until
/// <see cref="JobContract.IsFinalDelivery"/>; on the final delivery a submission that committed no invoice is marked Failed and the job is
/// Poisoned, while a submission that already links its invoice stays Processing (replaying the dead-lettered message resumes it) and the job is
/// Poisoned. The handler writes Accepted or Rejected itself only for a document that could not be read (no invoice, so no after-steps);
/// every other terminal status is the after-steps' to write, last.</para>
/// <para><b>A submission that links its invoice is never marked Failed by this handler.</b> Failed is terminal and the write is unconditional, so
/// marking a linked submission Failed would strand an invoice that has no Signals, record or notification, make every replay after a code fix a
/// no-op, and could overwrite a reviewer's decision made since the read. An after-steps <c>Refused</c> (the stored state, the signal plan or the
/// link does not match, a bug; or, for a confirmed document, its re-file was refused after the commit, a real outcome the administrator must
/// resolve, 050a) therefore leaves the submission Processing, logs the id and code, sets the administrator's attention text and returns Poisoned.
/// <b>The commit gate (tasks 092, 094; procedure-and-file-model 9.1 steps 5-6)</b> is the one path that ends a linked submission Failed: when
/// the source re-run or a flip fails after the commit, the gate itself writes Failed and undoes the commit (<see cref="SubmissionCommitGate"/>),
/// and this handler maps the result (<see cref="SubmissionPersistStatus.Undone"/> / <see cref="SubmissionAfterStepsStatus.Undone"/>).</para>
/// <para><b>The PDF, by <see cref="SubmissionSnapshot.FileSource"/> (092 review item 1: never by a null document).</b> An upload's bytes are
/// the blob the intake staged in the Finance file store (<see cref="StoredFileService.OpenStagedForProcessingAsync"/>): no scan verdict yet
/// is polled within the delivery (<see cref="ScanWaits"/>), then transient, and Failed <see cref="SubmissionReasonCodes.FileScanTimeout"/> on
/// the final delivery; Malicious is Failed <see cref="SubmissionReasonCodes.FileMalicious"/>, missing (or bytes that do not match the staged hash)
/// is Failed <see cref="SubmissionReasonCodes.DocumentUnavailable"/>. A Submit Invoice source document (task 094, 9.1 step 2) is read from
/// SharePoint Embedded as the application (its pointer's container verified first) and its bytes are COPIED: staged under
/// <see cref="StoredFileIds.ForSourceVersion"/> of the submission and the source's <c>versionnumber</c> read in the same retrieve, with the
/// version and SHA-256 recorded for the persister (<see cref="SubmissionEvaluationOutcome.StagedFiles"/>). When the source changed before
/// the commit (<see cref="SubmissionPersistStatus.SourceChanged"/>), its new version is staged and, when its bytes are the bytes evaluated,
/// persisted once more; otherwise the delivery is retried. A kind this handler does not know is refused permanently (task 095 adds its own).</para>
/// <para><b>Logging (ADR-015).</b> Submission id, invoice id, attempt and reason codes only; never a value read from the invoice.</para>
/// <para>§11: <i>Existing</i> - <c>InvoiceExtractionJobHandler</c> (deleted by 050b; payload, document read, pointer-container check, download) and
/// <c>BillingRuleDraftJobHandler</c> (lock, final-delivery rule); the pipeline components are 049 parts B-D. <i>Extension</i> - the extraction
/// handler is the MVP text-extraction pipeline with a different payload and no submission; the pipeline components deliberately know nothing of
/// the job framework, so this shell is the one place that does. <i>Cost of doing nothing</i> - 044 enqueues <c>InvoiceSubmissionProcessing</c>;
/// with no handler the message dead-letters and no submission ever becomes an invoice.</para>
/// </remarks>
public sealed class InvoiceSubmissionProcessingJobHandler : IJobHandler
{
    /// <summary>Job type constant: the type 044's intake enqueues.</summary>
    public const string JobTypeName = InvoiceSubmissionService.JobType;

    /// <summary>Processing-lock key prefix; one run per submission at a time.</summary>
    internal const string LockKeyPrefix = "invoice-submission:";

    /// <summary>
    /// How long the lock lasts from its take and from each renewal; also the longest run <see cref="StoredFileRetention"/> counts with. A live
    /// run renews it (<see cref="ProcessingLockHeartbeat"/>), so no delivery overtakes it. A dead run's lock is taken over by a redelivery of
    /// the same job after <see cref="IdempotencyService.OwnerTakeoverAge"/>, and by another job (a re-run) only when it expires.
    /// </summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(20);

    /// <summary>How many times the core record may change under a run before the job gives up and retries (072 part L): one re-evaluation.</summary>
    internal const int MaxReEvaluations = 1;

    /// <summary>The code of a core record that kept changing while the job ran. Transient.</summary>
    internal const string CoreRecordChangedCode = SubmissionReasonCodes.CoreRecordChanged;

    /// <summary>Task 095c-4: the code of a firm that changed again while the job re-evaluated. Transient.</summary>
    internal const string FirmChangedCode = SubmissionReasonCodes.FirmChanged;

    private static readonly string[] StatusColumns =
    [
        "sprk_processingstatus", InvoiceSubmissionPersister.SubmissionInvoice, InvoiceSubmissionPersister.SubmissionReasonCode, "versionnumber",
    ];

    /// <summary>#5041: how many times the submission is read, at most, for one status write that finds it changed.</summary>
    internal const int StatusWriteReads = 5;

    /// <summary>
    /// ebilling-r1 task 092 (review F1): the waits between reads of an upload whose malware scan has no verdict yet, within ONE delivery.
    /// Their sum (<see cref="ScanWaitBudget"/>, 3 min 50 s) stays inside the processor's 10-minute message-lock renewal and
    /// <see cref="LockDuration"/>, leaving room for the extraction and the commit. Over all <see cref="JobContract.MaxDeliveryCount"/>
    /// deliveries a scan gets about 34 minutes (19 minutes of waits plus the processor's 15-minute <see cref="JobContract.RetryWindow"/>
    /// between deliveries, ISS-025) before the submission is Failed with <see cref="SubmissionReasonCodes.FileScanTimeout"/>.
    /// </summary>
    internal static readonly TimeSpan[] ScanWaits =
    [
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30),
    ];

    /// <summary>The longest one delivery waits for a scan verdict: the sum of <see cref="ScanWaits"/>.</summary>
    internal static readonly TimeSpan ScanWaitBudget = TimeSpan.FromTicks(ScanWaits.Sum(w => w.Ticks));

    /// <summary>The wait between scan reads (<see cref="Task.Delay(TimeSpan, CancellationToken)"/>); a test seam, so tests never sleep.</summary>
    internal Func<TimeSpan, CancellationToken, Task> ScanDelay { get; init; } = static (delay, ct) => Task.Delay(delay, ct);

    private readonly IGenericEntityService _entities;
    private readonly ISpeFileOperations _spe;
    private readonly RecordContainerResolver _containerResolver;
    private readonly IInvoiceSubmissionProcessor _processor;
    private readonly IInvoiceSubmissionPersister _persister;
    private readonly IInvoiceSubmissionAfterSteps _afterSteps;
    private readonly IEbillingNotificationSink _sink;
    private readonly SubmissionOutcomeNotifier _notifier;
    private readonly IIdempotencyService _idempotency;
    private readonly IOptionsMonitor<EbillingOptions> _ebilling;
    private readonly StoredFileService _files;
    private readonly SubmissionCommitGate _gate;
    private readonly ILogger<InvoiceSubmissionProcessingJobHandler> _logger;
    private readonly TimeProvider _time;

    public InvoiceSubmissionProcessingJobHandler(
        IGenericEntityService entities,
        ISpeFileOperations spe,
        RecordContainerResolver containerResolver,
        IInvoiceSubmissionProcessor processor,
        IInvoiceSubmissionPersister persister,
        IInvoiceSubmissionAfterSteps afterSteps,
        IEbillingNotificationSink sink,
        SubmissionOutcomeNotifier notifier,
        IIdempotencyService idempotency,
        IOptionsMonitor<EbillingOptions> ebilling,
        StoredFileService files,
        SubmissionCommitGate gate,
        ILogger<InvoiceSubmissionProcessingJobHandler> logger,
        TimeProvider? time = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _spe = spe ?? throw new ArgumentNullException(nameof(spe));
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _persister = persister ?? throw new ArgumentNullException(nameof(persister));
        _afterSteps = afterSteps ?? throw new ArgumentNullException(nameof(afterSteps));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _ebilling = ebilling ?? throw new ArgumentNullException(nameof(ebilling));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    public string JobType => JobTypeName;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        // 0a. The payload.
        var submissionId = ParseSubmissionId(job.Payload);
        if (submissionId is not { } id)
        {
            _logger.LogError("Invoice submission job {JobId}: the payload is missing or has no submissionId", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload: missing or invalid submissionId", job.Attempt, stopwatch.Elapsed);
        }

        // 0b. One run per submission: held for the whole run, and renewed while it runs, under the job id. So only a dead run's lock gets old
        // enough for a redelivery of the same job to take over (#4300).
        var lockKey = LockKeyPrefix + id.ToString("N");
        var ownerId = job.JobId.ToString("N");
        var lockHeld = false;
        ProcessingLockHeartbeat? heartbeat = null;
        try
        {
            lockHeld = await _idempotency.TryAcquireProcessingLockAsync(lockKey, ownerId, LockDuration, ct).ConfigureAwait(false);
            if (!lockHeld)
            {
                // Another delivery owns the submission: never touch it (not even to mark it Failed), just try again later.
                _logger.LogWarning("Invoice submission job {JobId}: another delivery is processing submission {SubmissionId}", job.JobId, id);
                return job.IsFinalDelivery
                    ? JobOutcome.Poisoned(job.JobId, JobType, "another delivery is processing this submission", job.Attempt, stopwatch.Elapsed)
                    : JobOutcome.Failure(job.JobId, JobType, "another delivery is processing this submission", job.Attempt, stopwatch.Elapsed);
            }

            heartbeat = ProcessingLockHeartbeat.StartForJob(_idempotency, lockKey, ownerId, LockDuration, _time, _logger, ct);
            return await RunAsync(job, id, stopwatch, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var code = ex switch
            {
                SubmissionStepFailure step => step.ReasonCode,
                InvoiceAiException ai => ai.ReasonCode,
                _ => SubmissionReasonCodes.ProcessingFailed,
            };
            try
            {
                if (ex is SubmissionStepFailure { Permanent: true })
                {
                    // Raised while reading the document, before any invoice exists - unless the row carries a link it should not (a data fault):
                    // a linked submission is never marked Failed, so look.
                    return await FailAsync(job, id, code, await IsLinkedAsync(id, ct).ConfigureAwait(false), stopwatch, ct).ConfigureAwait(false);
                }

                _logger.LogError("Invoice submission job {JobId} for submission {SubmissionId} failed ({ExceptionType}, {ReasonCode})",
                    job.JobId, id, ex.GetType().Name, code);
                return await TransientAsync(job, id, code, stopwatch, ct).ConfigureAwait(false);
            }
            catch (Exception writeFault) when (writeFault is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The failure itself could not be recorded: the submission is not left claiming a status it does not have; retry.
                _logger.LogError("Invoice submission job {JobId}: the failure of submission {SubmissionId} could not be recorded ({ExceptionType})",
                    job.JobId, id, writeFault.GetType().Name);
                return JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
            }
        }
        finally
        {
            // Here, not with the try: when the lock was taken, the failure writes above still run under it. When it was not (its store gave no
            // answer), the version condition of every status write is what keeps this delivery and a copy that is still running apart (#5041).
            if (heartbeat is not null)
            {
                await heartbeat.DisposeAsync().ConfigureAwait(false);
            }

            if (lockHeld)
            {
                try
                {
                    await _idempotency.ReleaseProcessingLockAsync(lockKey, ownerId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // The lock expires on its own; a failed release must not turn a finished run into a failure.
                    _logger.LogWarning(ex, "Invoice submission job {JobId}: the processing lock for submission {SubmissionId} could not be released", job.JobId, id);
                }
            }
        }
    }

    private async Task<JobOutcome> RunAsync(JobContract job, Guid submissionId, Stopwatch stopwatch, CancellationToken ct, int read = 1)
    {
        _logger.LogInformation(
            "Invoice submission job {JobId} for submission {SubmissionId}, attempt {Attempt}, correlation {CorrelationId}",
            job.JobId, submissionId, job.Attempt, job.CorrelationId);
        var correlation = string.IsNullOrWhiteSpace(job.CorrelationId) ? null : job.CorrelationId;

        // 0c. Re-read. Missing row: 044 compensation deleted it (K4) - not a failure.
        var row = await ReadSubmissionAsync(submissionId, SubmissionColumns, ct).ConfigureAwait(false);
        if (row is null)
        {
            _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} no longer exists; nothing to do", job.JobId, submissionId);
            return Done(job, stopwatch);
        }

        var status = row.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value;
        var linked = row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice) is { Id: var l } && l != Guid.Empty;

        // Task 094 (uac-r2 condition 3, "complete or held"): a submission the commit gate Failed may still hold rows of its commit. Its
        // redelivery finishes the compensation (idempotent; nothing left is a no-op) and does nothing else.
        if (await FinishUndoAsync(job, submissionId, row, stopwatch, ct).ConfigureAwait(false) is { } undo)
        {
            return undo;
        }

        // Terminal comes FIRST. The after-steps write Accepted / Rejected LAST, so a terminal status means complete; Failed is terminal too.
        if (IsTerminal(status))
        {
            _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} is already {Status}; nothing to do", job.JobId, submissionId, status);
            return Done(job, stopwatch);
        }

        // ADR-018: the same flag as the endpoints. After the terminal rule, so a flag flipped off never overwrites a finished submission.
        if (!_ebilling.CurrentValue.Enabled)
        {
            if (linked)
            {
                // The invoice is committed: leave the submission as it is (Processing + link); a replay after the flag is back on resumes it.
                _logger.LogWarning("Invoice submission job {JobId}: eBilling is disabled; submission {SubmissionId} keeps its committed invoice and stays Processing", job.JobId, submissionId);
                return JobOutcome.Poisoned(job.JobId, JobType, SubmissionReasonCodes.EbillingDisabled, job.Attempt, stopwatch.Elapsed);
            }

            return await FailAsync(job, submissionId, SubmissionReasonCodes.EbillingDisabled, linked: false, stopwatch, ct).ConfigureAwait(false);
        }

        // Processing with its invoice linked: the transaction committed, only the after-steps are left. Resume from the STORED state;
        // never evaluate or persist again (AI output is not deterministic, so a new outcome could contradict the committed one).
        if (linked && status == (int)InvoiceSubmissionStatus.Processing)
        {
            _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} links its invoice; resuming the after-steps", job.JobId, submissionId);
            return await MapAfterStepsAsync(job, submissionId, await _afterSteps.ResumeAsync(submissionId, correlation, ct).ConfigureAwait(false), stopwatch, ct)
                .ConfigureAwait(false);
        }

        // 0d. D-87 and the other fields the pipeline cannot default: fail closed before Processing is written, never allocate or repair.
        var (_, snapshotFailure) = SubmissionSnapshot.Read(row);
        if (snapshotFailure is not null)
        {
            return await FailAsync(job, submissionId, snapshotFailure, linked, stopwatch, ct).ConfigureAwait(false);
        }

        // 1. Processing, persisted before any AI call (ADR-017).
        if (status != (int)InvoiceSubmissionStatus.Processing)
        {
            try
            {
                await WriteStatusIfUnchangedAsync(row, submissionId, new Dictionary<string, object>
                {
                    [InvoiceSubmissionPersister.SubmissionStatus] = new OptionSetValue((int)InvoiceSubmissionStatus.Processing),
                }, ct).ConfigureAwait(false);
            }
            catch (DBConcurrencyException) when (read < StatusWriteReads)
            {
                // #5041: it changed since step 0c (another delivery may have ended it), so it is read and judged again from there.
                return await RunAsync(job, submissionId, stopwatch, ct, read + 1).ConfigureAwait(false);
            }
        }

        // 2-5. Evaluate, persist, after-steps. A changed core record (072 part L) re-evaluates once.
        var current = row;
        var changedCode = CoreRecordChangedCode;
        for (var pass = 0; pass <= MaxReEvaluations; pass++)
        {
            // Task 094 (9.1 step 2): the copy a source-document read staged, carried to the persister with the outcome. Fix round F2-b: the
            // copy is discarded in the finally below on EVERY path (a fault of the evaluation, the reader or the persister included) unless the
            // persister's answer means a row of this run's commit may name it: Committed, Undone (the undo removed it), a Retry that links
            // the invoice, or the outcome-unknown Retry (the commit may yet be proved). The discard is row-guarded
            // (StoredFileService.DeleteStagedAsync keeps a blob a row names, and keeps it when the row read faults), so a Resumed run's copy
            // at another version is removed too and a committed copy never is.
            StagedSourceCopy? staged = null;
            var keepStaged = false;
            try
            {
                var outcome = await _processor.EvaluateAsync(current, async (snapshot, token) =>
                {
                    var (read, copy) = await LoadDocumentAsync(snapshot, token).ConfigureAwait(false);
                    staged = copy;
                    return read;
                }, job.IsFinalDelivery, ct).ConfigureAwait(false);
                switch (outcome.Kind)
                {
                    case SubmissionEvaluationKind.Failed:
                        return await FailAsync(job, submissionId, outcome.ReasonCode ?? SubmissionReasonCodes.ProcessingFailed, linked, stopwatch, ct).ConfigureAwait(false);

                    case SubmissionEvaluationKind.RejectedUnreadable:
                        return await RejectUnreadableAsync(job, submissionId, outcome, stopwatch, ct).ConfigureAwait(false);
                }

                // 3. Record-before-mutate (074 K-3): refuse an automatic rejection the recorder would refuse BEFORE the invoice is created.
                try
                {
                    _afterSteps.PreflightRejection(outcome);
                }
                catch (DecisionRecordRefusedException ex)
                {
                    return await FailAsync(job, submissionId, ex.Reason, linked, stopwatch, ct).ConfigureAwait(false);
                }

                if (staged is not null)
                {
                    outcome = outcome with { StagedFiles = [staged] };
                }

                // Task 095f (EB-D-225): a from-email Correction's note, from the job's payload; the persister writes it in the invoice's create
                // (and only for a submission that names the one it replaces).
                outcome = outcome with { CorrectionNote = ParseCorrectionNote(job.Payload) };

                var persisted = await _persister.PersistAsync(outcome, correlation, ct).ConfigureAwait(false);
                if (persisted.Status == SubmissionPersistStatus.SourceChanged && staged is not null)
                {
                    // Task 094 (9.1 step 4): the source changed before the commit (the persister deleted the stale copy). Stage its new version;
                    // the evaluation stands only when the bytes are the bytes it read, and the commit is tried ONCE more.
                    var readSha = staged.Spec.SourceSha256;
                    staged = null;
                    var (_, again) = await LoadDocumentAsync(outcome.Submission!, ct).ConfigureAwait(false);
                    staged = again;
                    if (again is null || !string.Equals(again.Spec.SourceSha256, readSha, StringComparison.Ordinal))
                    {
                        _logger.LogInformation("Invoice submission {SubmissionId}: its source's content changed since it was read; retry evaluates it again", submissionId);
                        return await TransientAsync(job, submissionId, SubmissionReasonCodes.SourceChanged, stopwatch, ct).ConfigureAwait(false);
                    }

                    persisted = await _persister.PersistAsync(outcome with { StagedFiles = [again] }, correlation, ct).ConfigureAwait(false);
                }

                keepStaged = persisted.Status is SubmissionPersistStatus.Committed or SubmissionPersistStatus.Undone
                    || (persisted.Status == SubmissionPersistStatus.Retry
                        && (persisted.InvoiceId is not null || persisted.ReasonCode == InvoiceSubmissionPersister.TransactionOutcomeUnknownCode));

                switch (persisted.Status)
                {
                    case SubmissionPersistStatus.Committed:
                        return await MapAfterStepsAsync(job, submissionId, await _afterSteps.RunAsync(persisted, correlation, ct).ConfigureAwait(false), stopwatch, ct)
                            .ConfigureAwait(false);

                    case SubmissionPersistStatus.Retry when persisted.InvoiceId is not null:
                    case SubmissionPersistStatus.Resumed:
                        // R2: the submission links its invoice, so the after-steps run from the STORED state, never from this run's outcome. Resumed:
                        // the link appeared while this run evaluated (a lock that expired under a slow run), and the terminal this run's outcome
                        // implies could contradict the committed one. Retry with the invoice id: the transaction committed and only the totals
                        // failed; the resume recalculates them again, then does the Signals, the record and the rest. RunAsync is for Committed
                        // only - a run that committed in this delivery.
                        return await MapAfterStepsAsync(job, submissionId, await _afterSteps.ResumeAsync(submissionId, correlation, ct).ConfigureAwait(false), stopwatch, ct)
                            .ConfigureAwait(false);

                    case SubmissionPersistStatus.Retry:
                        return await TransientAsync(job, submissionId, persisted.ReasonCode ?? SubmissionReasonCodes.ProcessingFailed, stopwatch, ct).ConfigureAwait(false);

                    case SubmissionPersistStatus.SourceChanged:
                        // A second change under one run: do not loop. Another delivery evaluates the source as it is then.
                        return await TransientAsync(job, submissionId, SubmissionReasonCodes.SourceChanged, stopwatch, ct).ConfigureAwait(false);

                    case SubmissionPersistStatus.Undone:
                        // Task 095b: the gate wrote Failed in this delivery (see the after-steps' Undone).
                        await NotifySubmitterAsync(submissionId, SubmissionOutcomeKind.Failed, invoiceId: null).ConfigureAwait(false);
                        return await UndoneAsync(job, submissionId, persisted.ReasonCode, persisted.UndoHeld, stopwatch, ct).ConfigureAwait(false);

                    case SubmissionPersistStatus.Refused:
                        return await FailAsync(job, submissionId, persisted.ReasonCode ?? SubmissionReasonCodes.ProcessingFailed, linked, stopwatch, ct).ConfigureAwait(false);

                    case SubmissionPersistStatus.SubmissionMissing:
                        _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} vanished before it was persisted; nothing to do", job.JobId, submissionId);
                        return Done(job, stopwatch);

                    case SubmissionPersistStatus.AlreadyFinal:
                        // #5041: the delivery that ended it told the submitter.
                        _logger.LogWarning("Invoice submission job {JobId}: submission {SubmissionId} was ended by another delivery while this one worked; nothing persisted",
                            job.JobId, submissionId);
                        return await EndedByAnotherAsync(job, submissionId, stopwatch, ct).ConfigureAwait(false);

                    case SubmissionPersistStatus.ReEvaluate:
                        current = persisted.CurrentSubmission
                            ?? throw new InvalidOperationException("The persister asked to re-evaluate without the current submission.");
                        // Task 095c-4: the firm has its own wording and code (the persister names which changed).
                        changedCode = persisted.ReasonCode == FirmChangedCode ? FirmChangedCode : CoreRecordChangedCode;
                        _logger.LogInformation("Invoice submission job {JobId}: the {Changed} of submission {SubmissionId} changed; re-evaluating (pass {Pass})",
                            job.JobId, changedCode == FirmChangedCode ? "firm" : "core record", submissionId, pass + 1);
                        break;

                    default:
                        throw new InvalidOperationException($"Unhandled persist status {persisted.Status}.");
                }
            }
            finally
            {
                if (!keepStaged)
                {
                    // Best effort, never cancelled half-way: a blob left here has no row, and nothing serves a blob without its row.
                    await DiscardStagedAsync(submissionId, staged, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        // A second change under one run: do not loop. Another delivery judges the new state.
        return await TransientAsync(job, submissionId, changedCode, stopwatch, ct).ConfigureAwait(false);
    }

    // ── Component results -> job outcomes ──

    private async Task<JobOutcome> MapAfterStepsAsync(
        JobContract job, Guid submissionId, SubmissionAfterStepsResult result, Stopwatch stopwatch, CancellationToken ct)
    {
        switch (result.Status)
        {
            case SubmissionAfterStepsStatus.Completed:
                _logger.LogInformation(
                    "Invoice submission job {JobId}: submission {SubmissionId} complete ({Status}), invoice {InvoiceId}, {Signals} Signals, in {Elapsed} ms",
                    job.JobId, submissionId, result.TerminalStatus, result.InvoiceId, result.SignalsWritten, stopwatch.ElapsedMilliseconds);
                // Task 095b: only the delivery whose own (row-version-conditional) terminal write won tells the submitter; AlreadyTerminal means a
                // reviewer, an earlier run or the job decided and nothing was written now.
                // Review F4 (POML 095b: "refused: ... no invoice link"): an Accepted outcome links the invoice it created; a rule refusal or a
                // held (Blocked) one links the SUBMISSION, where its reason is, not the invoice it left behind.
                if (result.AlreadyTerminal)
                {
                    return await EndedByAnotherAsync(job, submissionId, stopwatch, ct).ConfigureAwait(false);
                }

                if (result.TerminalStatus is { } written)
                {
                    var accepted = written == InvoiceSubmissionStatus.Accepted;
                    await NotifySubmitterAsync(
                        submissionId,
                        accepted ? SubmissionOutcomeKind.Accepted : SubmissionOutcomeKind.Refused,
                        accepted ? result.InvoiceId : null).ConfigureAwait(false);
                }

                return Done(job, stopwatch);

            case SubmissionAfterStepsStatus.SubmissionMissing:
                _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} vanished during the after-steps; nothing to do", job.JobId, submissionId);
                return Done(job, stopwatch);

            case SubmissionAfterStepsStatus.Undone:
                // Tasks 092 / 094: the resume's commit gate failed; the gate wrote Failed and undid the commit (or holds the undo).
                // Task 095b: this delivery's gate wrote Failed, so it tells the submitter (a later compensation of a held undo does not).
                await NotifySubmitterAsync(submissionId, SubmissionOutcomeKind.Failed, invoiceId: null).ConfigureAwait(false);
                return await UndoneAsync(job, submissionId, result.ReasonCode, result.UndoHeld, stopwatch, ct).ConfigureAwait(false);

            case SubmissionAfterStepsStatus.Refused:
                // Both callers reach here only with the invoice linked (Committed / Retry-with-invoice / Resumed / a Processing+link resume).
                // The refusal is an inconsistency in the stored state (a bug) or a refusal the administrator must resolve. Either way: never
                // Failed (terminal, unconditional write), so the invoice is not stranded and a replay once the cause is resolved resumes it.
                // No status write at all - only the administrator's attention text (R3, D-133).
                return await LeaveLinkedSubmissionAsync(job, submissionId, result.ReasonCode ?? SubmissionReasonCodes.ProcessingFailed, stopwatch, ct)
                    .ConfigureAwait(false);

            case SubmissionAfterStepsStatus.Retry:
                // The submission stays Processing with its invoice link; the redelivery resumes.
                return await TransientAsync(job, submissionId, result.ReasonCode ?? SubmissionReasonCodes.ProcessingFailed, stopwatch, ct)
                    .ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unhandled after-steps status {result.Status}.");
        }
    }

    /// <summary>FR-21 / D-101: a document that could not be read is Rejected with that code, no invoice. The firm is told (the sink's InvoiceId is null).</summary>
    private async Task<JobOutcome> RejectUnreadableAsync(
        JobContract job, Guid submissionId, SubmissionEvaluationOutcome outcome, Stopwatch stopwatch, CancellationToken ct)
    {
        var code = outcome.ReasonCode ?? SubmissionReasonCodes.ReadUnreadable;
        var written = await WriteStatusAsync(submissionId, new Dictionary<string, object>
        {
            [InvoiceSubmissionPersister.SubmissionStatus] = new OptionSetValue((int)InvoiceSubmissionStatus.Rejected),
            [InvoiceSubmissionPersister.SubmissionReasonCode] = code,
        }, ct).ConfigureAwait(false);
        if (written != StatusWrite.Written)
        {
            return await NotWrittenAsync(job, submissionId, code, written, stopwatch, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} Rejected, document not read ({ReasonCode}); no invoice", job.JobId, submissionId, code);

        try
        {
            await _sink.SubmissionDecidedAsync(new SubmissionDecidedNotification(
                submissionId, SubmissionDecisionOutcome.Rejected, outcome.Submission!.Channel, null, code), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The sink's contract: a failure here never undoes or retries the decision.
            _logger.LogWarning("Invoice submission job {JobId}: the notification for submission {SubmissionId} failed ({Fault}); the decision stands",
                job.JobId, submissionId, ex.GetType().Name);
        }

        // Task 095b: this delivery wrote Rejected, so the submitter is told (no invoice exists).
        await NotifySubmitterAsync(submissionId, SubmissionOutcomeKind.Refused, invoiceId: null).ConfigureAwait(false);
        return Done(job, stopwatch);
    }

    /// <summary>
    /// A permanent failure of a submission with no invoice: the submission is Failed with the code (ADR-017) and the job is Poisoned, so nothing
    /// retries. <paramref name="linked"/> says whether the submission already links its invoice; every caller states it. A linked submission is
    /// never marked Failed (see <see cref="LeaveLinkedSubmission"/>).
    /// </summary>
    private async Task<JobOutcome> FailAsync(JobContract job, Guid submissionId, string reasonCode, bool linked, Stopwatch stopwatch, CancellationToken ct)
    {
        if (linked)
        {
            return await LeaveLinkedSubmissionAsync(job, submissionId, reasonCode, stopwatch, ct).ConfigureAwait(false);
        }

        var written = await WriteStatusAsync(submissionId, FailedFields(reasonCode), ct).ConfigureAwait(false);
        if (written != StatusWrite.Written)
        {
            return await NotWrittenAsync(job, submissionId, reasonCode, written, stopwatch, ct).ConfigureAwait(false);
        }

        _logger.LogWarning("Invoice submission job {JobId}: submission {SubmissionId} Failed ({ReasonCode})", job.JobId, submissionId, reasonCode);
        await NotifySubmitterAsync(submissionId, SubmissionOutcomeKind.Failed, invoiceId: null).ConfigureAwait(false);
        return JobOutcome.Poisoned(job.JobId, JobType, reasonCode, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>#5041: this run's end was not written, because another delivery ended, linked or removed the submission first. A linked one may
    /// still be in that delivery's after-steps, so it is a retry (step 0 resumes it); the final delivery leaves it as
    /// <see cref="LeaveLinkedSubmissionAsync"/> says. Nobody is told a second time.</summary>
    private async Task<JobOutcome> NotWrittenAsync(
        JobContract job, Guid submissionId, string reasonCode, StatusWrite written, Stopwatch stopwatch, CancellationToken ct)
    {
        if (written == StatusWrite.Linked)
        {
            return job.IsFinalDelivery
                ? await LeaveLinkedSubmissionAsync(job, submissionId, reasonCode, stopwatch, ct).ConfigureAwait(false)
                : JobOutcome.Failure(job.JobId, JobType, reasonCode, job.Attempt, stopwatch.Elapsed);
        }

        _logger.LogWarning("Invoice submission job {JobId}: submission {SubmissionId} was ended by another delivery ({State}); this run's {ReasonCode} is not written",
            job.JobId, submissionId, written, reasonCode);
        return await EndedByAnotherAsync(job, submissionId, stopwatch, ct).ConfigureAwait(false);
    }

    /// <summary>#5041: another delivery ended the submission and told the submitter. Nothing is left to do, unless the commit gate Failed it and
    /// the undo is not finished (<see cref="FinishUndoAsync"/>).</summary>
    private async Task<JobOutcome> EndedByAnotherAsync(JobContract job, Guid submissionId, Stopwatch stopwatch, CancellationToken ct) =>
        await ReadSubmissionAsync(submissionId, StatusColumns, ct).ConfigureAwait(false) is { } row
        && await FinishUndoAsync(job, submissionId, row, stopwatch, ct).ConfigureAwait(false) is { } undo
            ? undo
            : Done(job, stopwatch);

    /// <summary>
    /// The one rule for a submission found final: Failed by the commit gate (<see cref="SubmissionCommitGate.UndoReasonCodes"/>) may still hold
    /// rows of its commit, so the compensation is finished (idempotent; nothing left is a no-op). Null for any other submission.
    /// </summary>
    private async Task<JobOutcome?> FinishUndoAsync(JobContract job, Guid submissionId, Entity row, Stopwatch stopwatch, CancellationToken ct) =>
        row.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value == (int)InvoiceSubmissionStatus.Failed
        && row.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionReasonCode) is { } failedCode
        && SubmissionCommitGate.UndoReasonCodes.Contains(failedCode)
            ? await CompensatedAsync(job, submissionId, failedCode, await _gate.CompensateAsync(submissionId, ct).ConfigureAwait(false), stopwatch, ct)
                .ConfigureAwait(false)
            : null;

    /// <summary>
    /// ebilling-r1 task 094 (procedure-and-file-model 9.1 step 5): the commit gate undid the commit and wrote Failed with
    /// <paramref name="reasonCode"/> itself. Complete: Poisoned (permanent, nothing retries). Held (a delete of the undo faulted): Failure, so
    /// the broker redelivers and step 0 finishes the compensation; Poisoned on the final delivery (a replay of the dead-lettered message
    /// finishes it). Fix round F2-a: on that final delivery the administrator note says "undo held — operator action"
    /// (<see cref="SubmissionCommitGate.NoteUndoHeldAsync"/>; a fault writing it never changes the outcome).
    /// </summary>
    private async Task<JobOutcome> UndoneAsync(JobContract job, Guid submissionId, string? reasonCode, bool held, Stopwatch stopwatch, CancellationToken ct)
    {
        var code = reasonCode ?? SubmissionReasonCodes.FileUnservable;
        if (!held)
        {
            _logger.LogWarning("Invoice submission job {JobId}: submission {SubmissionId} Failed ({ReasonCode}); its commit was undone", job.JobId, submissionId, code);
            return JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        }

        _logger.LogError("Invoice submission job {JobId}: submission {SubmissionId} Failed ({ReasonCode}); the undo of its commit is held ({HeldCode})",
            job.JobId, submissionId, code, SubmissionReasonCodes.UndoHeld);
        if (!job.IsFinalDelivery)
        {
            return JobOutcome.Failure(job.JobId, JobType, SubmissionReasonCodes.UndoHeld, job.Attempt, stopwatch.Elapsed);
        }

        await _gate.NoteUndoHeldAsync(submissionId, code, ct).ConfigureAwait(false);
        return JobOutcome.Poisoned(job.JobId, JobType, SubmissionReasonCodes.UndoHeld, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>Step 0's compensation of a held undo (task 094): complete is Success; still held is a retry (Poisoned on the final delivery).</summary>
    private async Task<JobOutcome> CompensatedAsync(JobContract job, Guid submissionId, string failedCode, bool complete, Stopwatch stopwatch, CancellationToken ct)
    {
        if (complete)
        {
            _logger.LogInformation("Invoice submission job {JobId}: submission {SubmissionId} is Failed and nothing of its commit is left", job.JobId, submissionId);
            return Done(job, stopwatch);
        }

        return await UndoneAsync(job, submissionId, failedCode, held: true, stopwatch, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A permanent failure of a submission that links its invoice: NO status write. It stays Processing (a replay of the dead-lettered message
    /// resumes it once the cause is fixed), the id and code are logged at Error (ADR-015), and the job is Poisoned - the same rule as the final
    /// transient delivery with a link and the flag-off-with-link path. R3 (D-133): the submission is shown to the administrator through
    /// <c>sprk_adminattention</c> (a code-only "processing stopped" segment merged into the current text; not a status write, idempotent,
    /// and a fault writing it is logged and never changes this outcome).
    /// </summary>
    private async Task<JobOutcome> LeaveLinkedSubmissionAsync(
        JobContract job, Guid submissionId, string reasonCode, Stopwatch stopwatch, CancellationToken ct)
    {
        _logger.LogError(
            "Invoice submission job {JobId}: submission {SubmissionId} links its invoice and failed permanently ({ReasonCode}); it stays Processing, not Failed - fix the cause, then replay the message",
            job.JobId, submissionId, reasonCode);
        await AdminAttentionText.NoteAsync(_entities, submissionId, null, AdminAttentionText.StoppedNote(reasonCode), _logger, ct)
            .ConfigureAwait(false);
        return JobOutcome.Poisoned(job.JobId, JobType, reasonCode, job.Attempt, stopwatch.Elapsed);
    }

    private async Task<bool> IsLinkedAsync(Guid submissionId, CancellationToken ct)
    {
        var row = await ReadSubmissionAsync(submissionId, StatusColumns, ct).ConfigureAwait(false);
        return row?.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice) is { Id: var l } && l != Guid.Empty;
    }

    /// <summary>
    /// A transient failure: Failure (the broker redelivers) until the final delivery. On the final delivery a submission that committed no
    /// invoice is marked Failed; one that links its invoice stays Processing so a replay of the dead-lettered message resumes it (and its
    /// <c>sprk_adminattention</c> says so, R3). Either way the job is Poisoned.
    /// <para>#5041: this can run without the lock (its store gave no answer) while an earlier copy of the job still works, so Failed is written
    /// only at the version just read. A submission that changed in between is read and judged again: one that copy linked or finished keeps its
    /// state, and the submitter is not told that it failed.</para>
    /// </summary>
    private async Task<JobOutcome> TransientAsync(
        JobContract job, Guid submissionId, string reasonCode, Stopwatch stopwatch, CancellationToken ct)
    {
        if (!job.IsFinalDelivery)
        {
            return JobOutcome.Failure(job.JobId, JobType, reasonCode, job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            var written = await WriteStatusAsync(submissionId, FailedFields(reasonCode), ct).ConfigureAwait(false);
            if (written == StatusWrite.Written)
            {
                _logger.LogWarning("Invoice submission job {JobId}: final delivery failed; submission {SubmissionId} Failed ({ReasonCode})", job.JobId, submissionId, reasonCode);
                await NotifySubmitterAsync(submissionId, SubmissionOutcomeKind.Failed, invoiceId: null).ConfigureAwait(false);
            }
            else if (written != StatusWrite.Missing)
            {
                _logger.LogWarning(
                    "Invoice submission job {JobId}: final delivery failed ({ReasonCode}); submission {SubmissionId} keeps its state ({State})",
                    job.JobId, reasonCode, submissionId, written);
                if (written == StatusWrite.Linked)
                {
                    // R3 (D-133): it stays Processing for good (the message is dead-lettered), so the administrator is told. Not a status write.
                    await AdminAttentionText.NoteAsync(_entities, submissionId, null, AdminAttentionText.StoppedNote(reasonCode), _logger, ct)
                        .ConfigureAwait(false);
                }
                else if (await ReadSubmissionAsync(submissionId, StatusColumns, ct).ConfigureAwait(false) is { } row
                    && await FinishUndoAsync(job, submissionId, row, stopwatch, ct).ConfigureAwait(false) is { } undo)
                {
                    return undo;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Nothing more can be done on the last delivery; the dead-letter queue and this log are the operator's handle.
            _logger.LogError("Invoice submission job {JobId}: the final failure of submission {SubmissionId} could not be recorded ({ExceptionType})",
                job.JobId, submissionId, ex.GetType().Name);
        }

        return JobOutcome.Poisoned(job.JobId, JobType, reasonCode, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>What <see cref="WriteStatusAsync"/> did.</summary>
    private enum StatusWrite
    {
        /// <summary>The status is written.</summary>
        Written,

        /// <summary>Not written: the submission is already Accepted, Rejected or Failed.</summary>
        AlreadyFinal,

        /// <summary>Not written: the submission links its invoice. Only the commit gate's undo makes such a submission Failed (task 094).</summary>
        Linked,

        /// <summary>Not written: the submission no longer exists.</summary>
        Missing,
    }

    /// <summary>
    /// #5041: ends a submission that is still open and links no invoice, at the version just read; one that changed since is read and judged
    /// again, up to <see cref="StatusWriteReads"/> times. The lock alone does not keep two deliveries apart: a final delivery whose lock could
    /// not be asked for still writes Failed. So no status of this job is ever written unconditionally.
    /// </summary>
    /// <exception cref="DBConcurrencyException">The submission changed at every read; nothing is written.</exception>
    private async Task<StatusWrite> WriteStatusAsync(Guid submissionId, Dictionary<string, object> fields, CancellationToken ct)
    {
        for (var read = 1; ; read++)
        {
            var row = await ReadSubmissionAsync(submissionId, StatusColumns, ct).ConfigureAwait(false);
            if (row is null)
            {
                return StatusWrite.Missing;
            }

            if (IsTerminal(row.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value))
            {
                return StatusWrite.AlreadyFinal;
            }

            if (row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice) is { Id: var linkedId } && linkedId != Guid.Empty)
            {
                return StatusWrite.Linked;
            }

            try
            {
                await WriteStatusIfUnchangedAsync(row, submissionId, fields, ct).ConfigureAwait(false);
                return StatusWrite.Written;
            }
            catch (DBConcurrencyException) when (read < StatusWriteReads)
            {
            }
        }
    }

    /// <summary>The one status write of this job: <paramref name="fields"/> (the status and, when it ends, the reason code) at the version of
    /// <paramref name="row"/>; <see cref="DBConcurrencyException"/> when the submission changed since.</summary>
    private Task WriteStatusIfUnchangedAsync(Entity row, Guid submissionId, Dictionary<string, object> fields, CancellationToken ct) =>
        _entities.UpdateIfRowVersionMatchesAsync(FinanceBaseValues.SubmissionEntity, submissionId, VersionOf(row), fields, ct);

    private static Dictionary<string, object> FailedFields(string reasonCode) => new()
    {
        [InvoiceSubmissionPersister.SubmissionStatus] = new OptionSetValue((int)InvoiceSubmissionStatus.Failed),
        [InvoiceSubmissionPersister.SubmissionReasonCode] = reasonCode,
    };

    private static string VersionOf(Entity row) =>
        row.TryGetAttributeValue<long>("versionnumber", out var version) && version > 0
            ? version.ToString(CultureInfo.InvariantCulture)
            : throw new InvalidOperationException("The submission's versionnumber could not be read, so its status cannot be written safely.");

    /// <summary>
    /// Task 095b (owner 2026-11-03): tells the person who submitted that the submission ended. Called only AFTER the final status is committed
    /// and only by the delivery that wrote it, which is the exactly-once rule: a redelivery, a replay and a dead-letter after Failed find the
    /// status final at step 0 and never reach a call. A submission that is not final (a linked one left Processing, a lock held elsewhere)
    /// never calls it. The notifier cannot throw or wait long, so the outcome, the status and the retries never depend on it.
    /// </summary>
    private Task NotifySubmitterAsync(Guid submissionId, SubmissionOutcomeKind outcome, Guid? invoiceId) =>
        _notifier.NotifyAsync(submissionId, outcome, invoiceId);

    private JobOutcome Done(JobContract job, Stopwatch stopwatch) => JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);

    // ── Reads ──

    private static readonly string[] SubmissionColumns =
    [
        .. SubmissionSnapshot.Columns.Concat([
            InvoiceSubmissionPersister.SubmissionStatus, InvoiceSubmissionPersister.SubmissionInvoice, InvoiceSubmissionPersister.SubmissionReasonCode,
            "versionnumber",
        ]).Distinct(),
    ];

    private async Task<Entity?> ReadSubmissionAsync(Guid submissionId, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(FinanceBaseValues.SubmissionEntity, submissionId, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecordNotFound(ex))
        {
            return null;
        }
    }

    private static bool IsRecordNotFound(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (RecordContainerResolver.IsRecordNotFound(e))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTerminal(int? status) =>
        status is (int)InvoiceSubmissionStatus.Accepted or (int)InvoiceSubmissionStatus.Rejected or (int)InvoiceSubmissionStatus.Failed;

    /// <summary>
    /// Step 1a, by <see cref="SubmissionSnapshot.FileSource"/> (092 review item 1). An upload (task 092): the blob the intake staged in the
    /// Finance file store (<see cref="LoadUploadAsync"/>); no copy. A Submit Invoice source document (task 094): <see cref="LoadSourceDocumentAsync"/>,
    /// which also stages its copy. A kind not handled here is refused permanently. Called by the processor only after the flag and the row
    /// passed, and once more by the run for a source that changed before the commit.
    /// </summary>
    private async Task<(InvoiceReadRequest Read, StagedSourceCopy? Copy)> LoadDocumentAsync(SubmissionSnapshot snapshot, CancellationToken ct)
    {
        switch (snapshot.FileSource)
        {
            case SubmissionFileSource.Upload:
                return (await LoadUploadAsync(snapshot, ct).ConfigureAwait(false), null);
            case SubmissionFileSource.SourceDocument:
                var (read, copy) = await LoadSourceDocumentAsync(snapshot, ct).ConfigureAwait(false);
                return (read, copy);
            default:
                _logger.LogError("Invoice submission {SubmissionId}: its file source {FileSource} is not handled by this job", snapshot.SubmissionId, snapshot.FileSource);
                throw new SubmissionStepFailure(SubmissionReasonCodes.DocumentUnavailable, permanent: true);
        }
    }

    /// <summary>
    /// Task 094 (procedure-and-file-model 9.1 step 2): the source document's row (file pointer, <c>versionnumber</c>, names; ONE retrieve), its
    /// pointer's container verified FIRST (the download follows the pointer as the application; fail closed, permanent), then the bytes, their
    /// SHA-256, and the copy staged under <see cref="StoredFileIds.ForSourceVersion"/> of the submission and that version (Invoice PDF,
    /// Firm-visible No, the source ids). A blob already staged under that id with other bytes (the file changed without a new row version) is
    /// replaced. An email archive is not a Submit Invoice source (task 095 has its own kind): refused permanently.
    /// </summary>
    private async Task<(InvoiceReadRequest Read, StagedSourceCopy Copy)> LoadSourceDocumentAsync(SubmissionSnapshot snapshot, CancellationToken ct)
    {
        var documentId = snapshot.DocumentId
            ?? throw new SubmissionStepFailure(SubmissionReasonCodes.DocumentUnavailable, permanent: true);

        // Task 118b-1: the read itself is the shared one (SourceDocumentFileRead), moved from here unchanged, so the intake's supporting
        // copies read a document through the same rule. The outcomes keep their codes, permanence and logs.
        // DEF-052: the upload routes' per-file limit applies to this copy too: a row recording more than it is refused before the download,
        // and a stream that delivers more stops the copy there (the read never holds more than the limit).
        var file = await SourceDocumentFileRead.ReadAsync(
            _entities, _spe, _containerResolver, documentId, ct,
            InvoiceSubmissionService.MaxFileBytesOf(_ebilling.CurrentValue)).ConfigureAwait(false);
        switch (file.Outcome)
        {
            case SourceDocumentFileOutcome.TooLarge:
                // Permanent: a retry reads the same file. Nothing was staged or committed (the same ids and codes as the upload route's 413).
                _logger.LogWarning("Invoice submission {SubmissionId}: source document {DocumentId} is over the per-file size limit; not copied", snapshot.SubmissionId, documentId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.FileTooLarge, permanent: true);
            case SourceDocumentFileOutcome.Gone:
                _logger.LogError("Invoice submission {SubmissionId}: its source document {DocumentId} no longer exists", snapshot.SubmissionId, documentId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.DocumentUnavailable, permanent: true);
            case SourceDocumentFileOutcome.NoFile:
                _logger.LogError("Invoice submission {SubmissionId}: source document {DocumentId} has no file pointer or is an email archive", snapshot.SubmissionId, documentId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.DocumentUnavailable, permanent: true);
            case SourceDocumentFileOutcome.StorageUnverified:
                _logger.LogWarning("Invoice submission {SubmissionId}: the storage of document {DocumentId} could not be verified", snapshot.SubmissionId, documentId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.DocumentStorageUnverified, permanent: true);
            case SourceDocumentFileOutcome.NotDownloaded:
                // Transient (SharePoint Embedded may answer later), as the rule-draft handler treats a download that returns nothing.
                _logger.LogWarning("Invoice submission {SubmissionId}: document {DocumentId} could not be downloaded", snapshot.SubmissionId, documentId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.ProcessingFailed, permanent: false);
        }

        var bytes = file.Content!;
        var version = file.Version;
        var mimeType = file.MimeType;
        var contentType = string.IsNullOrWhiteSpace(mimeType) || mimeType.Length > StoredFileSchema.ContentTypeMaxLength
            ? InvoiceSubmissionService.PdfContentType
            : mimeType;
        var spec = new StoredFileRowSpec
        {
            FileId = StoredFileIds.ForSourceVersion(snapshot.SubmissionId, version),
            Purpose = StoredFilePurpose.InvoicePdf,
            Parent = new StoredFileParent(StoredFileParentKind.Invoice, InvoiceSubmissionPersister.InvoiceIdFor(snapshot.SubmissionId)),
            Name = SourceCopyName(snapshot.TrackingNumber),
            ContentType = contentType,
            FirmVisible = false,
            SourceDocumentId = documentId,
            SourceCommunicationId = file.CommunicationId,
            SourceVersion = version,
            SourceSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            SubmissionId = snapshot.SubmissionId,
        };

        var staged = await _files.StageAsync(spec, new MemoryStream(bytes, writable: false), ct).ConfigureAwait(false);
        if (staged.RefusalCode == StoredFileRefusal.ContentConflict)
        {
            // Other bytes under this id: the file changed without a new row version. The stale stage is replaced (no row exists before the commit).
            // No StagedBlob here (this attempt staged nothing), so no ETag of its own to pin to: it keeps the read-time pin.
            await _files.DeleteStagedAsync(spec, ct).ConfigureAwait(false);
            staged = await _files.StageAsync(spec, new MemoryStream(bytes, writable: false), ct).ConfigureAwait(false);
        }

        if (staged.Blob is not { } blob)
        {
            _logger.LogWarning("Invoice submission {SubmissionId}: the copy of source {DocumentId} could not be staged ({Code})",
                snapshot.SubmissionId, documentId, staged.RefusalCode);
            throw new SubmissionStepFailure(
                staged.RefusalCode == StoredFileRefusal.SizeOutOfRange ? SubmissionReasonCodes.FileUnservable : SubmissionReasonCodes.ProcessingFailed,
                permanent: staged.RefusalCode == StoredFileRefusal.SizeOutOfRange);
        }

        var read = new InvoiceReadRequest { Content = bytes, DocumentId = documentId, ContentType = contentType };
        return (read, new StagedSourceCopy(spec, blob, version));
    }

    /// <summary>
    /// The copy's display name: the submission's tracking number, else <c>invoice</c>; cut to the column. Fix round (uac K1): never the source
    /// document's file name - the copy row is read by the invoice's readers, who need not be able to read the source document.
    /// </summary>
    internal static string SourceCopyName(string? trackingNumber)
    {
        var name = (StoredFileSchema.NameSegmentOf(trackingNumber) ?? "invoice") + ".pdf";
        return name.Length <= StoredFileSchema.NameMaxLength ? name : name[..StoredFileSchema.NameMaxLength];
    }

    /// <summary>Deletes a staged source copy no commit will write a row for (best effort; only when no row exists).</summary>
    private async Task DiscardStagedAsync(Guid submissionId, StagedSourceCopy? copy, CancellationToken ct)
    {
        if (copy is null)
        {
            return;
        }

        try
        {
            // Pinned to the ETag THIS run's stage left (adversarial pass F1): a newer run's reuse after a submission-lock expiry is kept.
            await _files.DeleteStagedAsync(copy.Spec, ct, copy.Blob.ETag).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Invoice submission {SubmissionId}: its staged copy {FileId} could not be deleted ({Fault})", submissionId, copy.Spec.FileId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Task 092 (model 4.2, 9.2): the upload's bytes from the file store, by the deterministic id and parent the intake staged them under.
    /// The bytes go inline to the reader as before; the reader's document id (logged only) is the Stored File id.
    /// </summary>
    private async Task<InvoiceReadRequest> LoadUploadAsync(SubmissionSnapshot snapshot, CancellationToken ct)
    {
        var fileId = StoredFileIds.ForUpload(snapshot.SubmissionId);
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, InvoiceSubmissionPersister.InvoiceIdFor(snapshot.SubmissionId));
        // 092 review F1: a fresh upload usually has no scan verdict yet (Defender tags it seconds to minutes later). A Pending read is polled
        // here, with backoff, for at most ScanWaits' sum (3 min 50 s: inside the 10-minute message-lock renewal and the 20-minute submission
        // lock), instead of handing the delivery back at once: an immediate abandon redelivers in seconds and burns every delivery before any
        // scan could finish.
        var read = await _files.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, parent, fileId, ct).ConfigureAwait(false);
        for (var wait = 0; read.Outcome == StoredFileProcessingOutcome.Pending && wait < ScanWaits.Length; wait++)
        {
            await ScanDelay(ScanWaits[wait], ct).ConfigureAwait(false);
            read = await _files.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, parent, fileId, ct).ConfigureAwait(false);
        }

        switch (read.Outcome)
        {
            case StoredFileProcessingOutcome.Ok when read.Content is { } content:
                return new InvoiceReadRequest
                {
                    Content = content.ToArray(),
                    ContentType = string.IsNullOrWhiteSpace(read.ContentType) ? InvoiceSubmissionService.PdfContentType : read.ContentType,
                    DocumentId = fileId,
                };

            case StoredFileProcessingOutcome.Pending:
                // Still no scan verdict (or the blob changed since its verdict) after this delivery's wait: transient, so the broker redelivers
                // and the next delivery waits again; on the final delivery the submission is Failed with FileScanTimeout (TransientAsync).
                _logger.LogWarning("Invoice submission {SubmissionId}: its PDF {FileId} has no scan verdict after {Wait}; retry",
                    snapshot.SubmissionId, fileId, ScanWaitBudget);
                throw new SubmissionStepFailure(SubmissionReasonCodes.FileScanTimeout, permanent: false);

            case StoredFileProcessingOutcome.Malicious:
                _logger.LogWarning("Invoice submission {SubmissionId}: its PDF {FileId} was scanned Malicious; not read", snapshot.SubmissionId, fileId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.FileMalicious, permanent: true);

            default:
                _logger.LogError("Invoice submission {SubmissionId}: its PDF {FileId} is missing or does not match its staged hash", snapshot.SubmissionId, fileId);
                throw new SubmissionStepFailure(SubmissionReasonCodes.DocumentUnavailable, permanent: true);
        }
    }

    private static Guid? ParseSubmissionId(JsonDocument? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            var parsed = payload.Deserialize<InvoiceSubmissionProcessingPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return parsed is { SubmissionId: var id } && id != Guid.Empty ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Task 095f: the payload's correction note, checked again (the payload is the route's own, but a note over the column's length
    /// or with a control character is never written); null when there is none.</summary>
    private static string? ParseCorrectionNote(JsonDocument? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            var parsed = payload.Deserialize<InvoiceSubmissionProcessingPayload>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return InvoiceCorrectionNote.Check(parsed?.CorrectionNote).Value;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A step of the run that cannot continue: permanent (Failed with the code) or transient (retried).</summary>
    private sealed class SubmissionStepFailure : Exception
    {
        public SubmissionStepFailure(string reasonCode, bool permanent)
            : base(reasonCode)
        {
            ReasonCode = reasonCode;
            Permanent = permanent;
        }

        public string ReasonCode { get; }

        public bool Permanent { get; }
    }
}

/// <summary>Payload of an <see cref="InvoiceSubmissionProcessingJobHandler"/> job, as <c>InvoiceSubmissionService.BuildJob</c> writes it.</summary>
public sealed class InvoiceSubmissionProcessingPayload
{
    public Guid SubmissionId { get; set; }

    /// <summary>Task 095f (EB-D-225): a from-email Correction's note, written on the NEW invoice in the persister's create. Absent for every
    /// other submission.</summary>
    public string? CorrectionNote { get; set; }
}
