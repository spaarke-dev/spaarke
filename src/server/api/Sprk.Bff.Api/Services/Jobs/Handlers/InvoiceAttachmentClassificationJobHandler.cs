using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Jobs.Handlers;

/// <summary>
/// Job handler that classifies one filed email attachment (a <c>sprk_document</c>) as an invoice candidate or not, so the attachments that
/// may be invoices reach the "Invoice Review Queue" view (ebilling-r1 task 208, decision EB-D-281, owner 2026-12-10).
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b>
/// <i>Existing:</i> <see cref="IInvoiceAi.ClassifyAsync"/> (Action INVOICE-CLASSIFY, consumer type invoice-classify) is on master with no
/// caller since the first attachment-classification job was deleted (spaarke-ai-platform-consolidation-r1 task 032, #3653).
/// <c>AppOnlyDocumentAnalysisJobHandler</c> profiles documents but gives no invoice verdict. <i>Extension:</i> no: the profile job has no
/// invoice verdict and gating on its document type is unmeasured; the agreed design keeps one ordinary finance job with a single delivery
/// (intake-pipeline-r1 task 042 enqueues it). The job reuses <see cref="IntakeContentTextReader"/> for the app-only text, the conditional
/// write of <see cref="InvoiceReviewService"/> and the existing finance classification metrics; it adds no download, extract, AI or
/// write primitive. <i>Cost of doing nothing:</i> an invoice emailed to an intake mailbox is filed as a plain document and never reaches the
/// Invoice Review Queue, so nobody reviews or submits it.</para>
/// <para><b>Rules</b> (from the deleted handler; code not reused): a document with no readable text is Unknown with confidence 0; an answer
/// below <see cref="FinanceOptions.ClassificationConfidenceThreshold"/> (default 0.5, DEF-018) is Unknown whatever the model said, so it goes
/// to review; <c>sprk_invoicereviewstatus</c> is set to ToReview for InvoiceCandidate and Unknown only, and only while it is empty.</para>
/// <para><b>Never over a human decision.</b> The document is read first (version, review status, classification date, currency); one
/// whose review status is anything but empty or ToReview (ConfirmedInvoice, RejectedNotInvoice) gets no write at all, and the one write is
/// conditional on the version read (<c>If-Match</c>), so a decision made while the model ran wins: the write fails 412, the row is read again
/// and the decision is seen. Other changes are retried on the new version, <see cref="InvoiceReviewService.MaxConditionalWriteAttempts"/>
/// in total, without asking the model again.</para>
/// <para><b>Idempotent per document.</b> A document with <c>sprk_classificationdate</c> set is not classified again, so a redelivery, a
/// duplicate message or a second message does nothing, and the version-conditional write makes two concurrent deliveries write once.</para>
/// <para><b>Registered only with the real <see cref="IInvoiceAi"/></b> (<c>FinanceModule</c>: the condition under which
/// <c>AnalysisServicesModule</c> binds <c>InvoiceAi</c> rather than <c>NullInvoiceAi</c>): intake enqueues only when this job type is in the
/// handler set <c>ServiceBusJobProcessor</c> dispatches from. A <see cref="FeatureDisabledException"/> from the facade (the Null peer) still
/// completes as a logged skip with no write. <c>Ebilling:Enabled</c> off completes with nothing done (ADR-018).</para>
/// <para><b>A document never vanishes from review because its job failed.</b> <c>output_invalid</c> from the AI writes Unknown, confidence 0,
/// ToReview (the same write as no text) and completes. A retryable failure (<c>binding_missing</c>, <c>completion_failed</c>, a fault in a read,
/// the text or the write) returns a retryable Failure on every delivery but the last; on the last one
/// (<see cref="JobContract.IsFinalDelivery"/>, the rule <c>ServiceBusJobProcessor</c> dead-letters on) it writes the same Unknown under the same
/// decided, classified and version guards and completes. If that fallback write itself fails, the original failure is returned. A bad or
/// missing payload is Poisoned: there is no document to write.
/// ADR-015: logs, failure messages and telemetry carry ids, reason codes and the classification name only; never a file name, text, hint or
/// reasoning.</para>
/// </remarks>
public sealed class InvoiceAttachmentClassificationJobHandler : IJobHandler
{
    /// <summary>Job type constant - must match the JobType used when enqueuing.</summary>
    public const string JobTypeName = "InvoiceAttachmentClassification";

    /// <summary>The value written to <c>sprk_classificationsource</c>.</summary>
    internal const string ClassificationSource = "invoice-classify";

    // sprk_document columns (live on dev 2026-12-10).
    internal const string Document = InvoiceReviewService.DocumentEntity;
    internal const string ColClassification = "sprk_classification";
    internal const string ColConfidence = "sprk_classificationconfidence";
    internal const string ColDate = "sprk_classificationdate";
    internal const string ColSource = "sprk_classificationsource";
    internal const string ColVendorHint = "sprk_invoicevendornamehint";
    internal const string ColNumberHint = "sprk_invoicenumberhint";
    internal const string ColCurrencyHint = "sprk_invoicecurrencyhint";
    internal const string ColDateHint = "sprk_invoicedatehint";
    internal const string ColTotalHint = "sprk_invoicetotalhint";
    private const string ColRowCurrency = "_transactioncurrencyid_value";
    internal const string ColBindCurrency = "transactioncurrencyid@odata.bind";

    // sprk_classification option values.
    internal const int ClassificationInvoiceCandidate = 100000000;
    internal const int ClassificationNotInvoice = 100000001;
    internal const int ClassificationUnknown = 100000002;

    // sprk_invoicereviewstatus: ConfirmedInvoice and RejectedNotInvoice are InvoiceReviewService's (the human decisions).
    internal const int ReviewStatusToReview = 100000000;

    // Column limits (docs/data-model/sprk_financial-related-entities.md): text lengths, Money 0 to 1,000,000,000 at 2 places, confidence 0 to 1 at 4.
    internal const int VendorHintMaxLength = 200;
    internal const int NumberHintMaxLength = 100;
    internal const int CurrencyHintMaxLength = 10;
    internal const decimal TotalHintMax = 1_000_000_000m;

    private static readonly string[] StateColumns =
    [
        InvoiceReviewService.VersionNumber, InvoiceReviewService.DocInvoiceReviewStatus, ColDate, ColRowCurrency,
    ];

    private readonly IFieldMappingDataverseService _records;
    private readonly OrganizationBaseCurrency _baseCurrency;
    private readonly IntakeContentTextReader _text;
    private readonly IInvoiceAi _invoiceAi;
    private readonly IOptionsMonitor<EbillingOptions> _ebilling;
    private readonly IOptionsMonitor<FinanceOptions> _finance;
    private readonly FinanceTelemetry _telemetry;
    private readonly TimeProvider _clock;
    private readonly ILogger<InvoiceAttachmentClassificationJobHandler> _logger;

    public InvoiceAttachmentClassificationJobHandler(
        IFieldMappingDataverseService records,
        OrganizationBaseCurrency baseCurrency,
        IntakeContentTextReader text,
        IInvoiceAi invoiceAi,
        IOptionsMonitor<EbillingOptions> ebilling,
        IOptionsMonitor<FinanceOptions> finance,
        FinanceTelemetry telemetry,
        TimeProvider clock,
        ILogger<InvoiceAttachmentClassificationJobHandler> logger)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _baseCurrency = baseCurrency ?? throw new ArgumentNullException(nameof(baseCurrency));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _invoiceAi = invoiceAi ?? throw new ArgumentNullException(nameof(invoiceAi));
        _ebilling = ebilling ?? throw new ArgumentNullException(nameof(ebilling));
        _finance = finance ?? throw new ArgumentNullException(nameof(finance));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => JobTypeName;

    /// <summary>
    /// The classification job of <paramref name="documentId"/>, as the producer (intake-pipeline-r1 task 042) builds it: payload
    /// <c>{ "DocumentId": "..." }</c> only, subject id the document, idempotency key <c>InvoiceClassification:{documentId}</c>,
    /// correlation id the communication's. Kept here so the contract and its test live beside the handler.
    /// </summary>
    public static JobContract BuildJob(Guid documentId, string? correlationId)
    {
        if (documentId == Guid.Empty)
        {
            throw new ArgumentException("A document id is required.", nameof(documentId));
        }

        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = JobTypeName,
            SubjectId = documentId.ToString(),
            CorrelationId = correlationId ?? Activity.Current?.Id ?? Guid.NewGuid().ToString(),
            IdempotencyKey = $"InvoiceClassification:{documentId}",
            Attempt = 1,
            MaxAttempts = 3,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(new { DocumentId = documentId })),
        };
    }

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        Stopwatch? classificationClock = null;
        var failureRecorded = false;
        var documentId = Guid.Empty;

        try
        {
            _logger.LogInformation(
                "Processing invoice attachment classification job {JobId} for subject {SubjectId}, Attempt {Attempt}, CorrelationId {CorrelationId}",
                job.JobId, job.SubjectId, job.Attempt, job.CorrelationId);

            // ADR-018: the same flag as the endpoints.
            if (!_ebilling.CurrentValue.Enabled)
            {
                _logger.LogInformation("Invoice attachment classification job {JobId}: eBilling is disabled; nothing classified", job.JobId);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            var payload = ParsePayload(job.Payload);
            if (payload == null || payload.DocumentId == Guid.Empty)
            {
                _logger.LogError("Invalid payload for invoice attachment classification job {JobId}", job.JobId);
                return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload", job.Attempt, stopwatch.Elapsed);
            }

            documentId = payload.DocumentId;

            var state = await ReadStateAsync(documentId, ct).ConfigureAwait(false);
            if (state is null)
            {
                _logger.LogInformation("Invoice attachment classification job {JobId}: document {DocumentId} no longer exists; nothing classified", job.JobId, documentId);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            if (SkipReason(state) is { } skip)
            {
                _logger.LogInformation("Invoice attachment classification job {JobId}: document {DocumentId} skipped ({Reason})", job.JobId, documentId, skip);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            classificationClock = _telemetry.RecordClassificationStart();

            var degraded = false;
            Verdict verdict;
            try
            {
                verdict = await ClassifyAsync(documentId, ct).ConfigureAwait(false);
            }
            catch (InvoiceAiException ex) when (!IsRetryable(ex))
            {
                // The model answered but not in the contract (output_invalid): a retry may not help, and the document must not vanish from
                // review because of it. The same write as "no text": Unknown, confidence 0, ToReview, under the same guards.
                _logger.LogWarning(
                    "Invoice attachment classification job {JobId}: document {DocumentId} has no usable model output ({ReasonCode}); writing Unknown for review",
                    job.JobId, documentId, ex.ReasonCode);
                _telemetry.RecordClassificationFailure(classificationClock, ex.ReasonCode);
                failureRecorded = true;
                verdict = UnclassifiedVerdict;
                degraded = true;
            }

            if (!await WriteAsync(job.JobId, documentId, state, verdict, ct).ConfigureAwait(false))
            {
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            if (!degraded)
            {
                _telemetry.RecordClassificationSuccess(classificationClock, verdict.Classification.ToString());
            }

            _logger.LogInformation(
                "Invoice attachment classification job {JobId} classified document {DocumentId} as {Classification} (model said {ModelClassification}) in {Duration}ms",
                job.JobId, documentId, verdict.Classification, verdict.ModelClassification, stopwatch.ElapsedMilliseconds);

            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (FeatureDisabledException ex)
        {
            // ADR-032: the AI facade is the Null peer (or a kill switch). Nothing was written and the document stays unclassified.
            _logger.LogWarning(
                "Invoice attachment classification job {JobId}: AI is disabled ({ErrorCode}); nothing written", job.JobId, ex.ErrorCode);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (InvoiceAiException ex)
        {
            // Only a retryable reason reaches here (the others are handled where the model is called): binding_missing (can be a transient
            // routing-table read) and completion_failed (transport or model). Retried on an earlier delivery; on the last one the document gets
            // the Unknown write instead, because the processor would dead-letter it and it would never reach review.
            _logger.LogError(
                "Invoice attachment classification job {JobId} failed for document {DocumentId}: {ReasonCode} (attempt {Attempt}/{MaxAttempts}, delivery {DeliveryCount}, final {IsFinal})",
                job.JobId, documentId, ex.ReasonCode, job.Attempt, job.MaxAttempts, job.DeliveryCount, job.IsFinalDelivery);
            if (classificationClock != null && !failureRecorded)
            {
                _telemetry.RecordClassificationFailure(classificationClock, ex.ReasonCode);
            }

            return await FallbackOnFinalDeliveryAsync(job, documentId, ex.ReasonCode, stopwatch, ct).ConfigureAwait(false)
                ?? JobOutcome.Failure(job.JobId, JobType, ex.ReasonCode, job.Attempt, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            // A fault in a read, the text or the write (or a cancellation): retryable, never success. ADR-015: the exception type only.
            _logger.LogError(
                "Invoice attachment classification job {JobId} failed for document {DocumentId} ({ExceptionType})", job.JobId, documentId, ex.GetType().Name);
            if (classificationClock != null && !failureRecorded)
            {
                _telemetry.RecordClassificationFailure(classificationClock, "transient_error");
            }

            return await FallbackOnFinalDeliveryAsync(job, documentId, "transient_error", stopwatch, ct).ConfigureAwait(false)
                ?? JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
    }

    private static bool IsRetryable(InvoiceAiException ex) =>
        ex.ReasonCode is InvoiceAiException.BindingMissing or InvoiceAiException.CompletionFailed;

    /// <summary>What a document with no usable verdict is written as: Unknown at confidence 0 (so ToReview), like one with no text.</summary>
    private static readonly Verdict UnclassifiedVerdict = new(InvoiceClassification.Unknown, InvoiceClassification.Unknown, 0m, null);

    /// <summary>
    /// One write of <paramref name="verdict"/>, conditional on the version of <paramref name="state"/>. On a changed version the row is read
    /// again: a human decision, or a classification a duplicate delivery wrote, ends it with no write; any other change is retried on the
    /// new version. Returns true when the document was written, false when there was nothing to write (document gone, decided or classified).
    /// A fault (including the attempts running out on a document that keeps changing) propagates.
    /// </summary>
    private async Task<bool> WriteAsync(Guid jobId, Guid documentId, DocumentState state, Verdict verdict, CancellationToken ct)
    {
        Guid? baseCurrencyId = null;
        var baseCurrencyRead = false;
        for (var attempt = 1; ; attempt++)
        {
            if (!state.HasCurrency && !baseCurrencyRead && UsableTotal(verdict) is not null)
            {
                baseCurrencyId = await TryReadBaseCurrencyAsync(jobId, ct).ConfigureAwait(false);
                baseCurrencyRead = true;
            }

            var fields = BuildFields(verdict, state, _clock.GetUtcNow().UtcDateTime, baseCurrencyId);

            // Task 188 r4e: an app-only document write asks the refusal itself, so a document's access and D7 link columns are never
            // written here. The payload is the fixed classification columns, so a refusal means BuildFields changed: a fault, never success.
            if (InheritedAccessPermission.RefuseAppOnlyWrite(Document, fields.Keys, logger: _logger) is { } refusal)
            {
                throw new InvalidOperationException(
                    $"The classification write was refused ({refusal.RefusalCode}); nothing was written.");
            }

            try
            {
                await _records.UpdateRecordFieldsIfUnchangedAsync(Document, documentId, fields, state.Version, ct).ConfigureAwait(false);
                return true;
            }
            catch (KeyNotFoundException)
            {
                _logger.LogInformation("Invoice attachment classification job {JobId}: document {DocumentId} was deleted before the write; nothing written", jobId, documentId);
                return false;
            }
            catch (DBConcurrencyException) when (attempt < InvoiceReviewService.MaxConditionalWriteAttempts)
            {
                var current = await ReadStateAsync(documentId, ct).ConfigureAwait(false);
                if (current is null)
                {
                    return false;
                }

                if (SkipReason(current) is { } changed)
                {
                    _logger.LogInformation(
                        "Invoice attachment classification job {JobId}: document {DocumentId} changed during the classification ({Reason}); nothing written",
                        jobId, documentId, changed);
                    return false;
                }

                state = current;
            }
        }
    }

    /// <summary>The total hint as it is written (two places), or null when there is none or it is outside the column's 0 to 1,000,000,000.</summary>
    private static decimal? UsableTotal(Verdict verdict) =>
        verdict.Hints?.TotalAmount is { } total && total >= 0m && total <= TotalHintMax
            ? Math.Round(total, 2, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>
    /// The organization base currency for a row with none, or null when it cannot be read: that must not fail the job, so the total stays
    /// blank and every other column is still written. ADR-015: the exception type only.
    /// </summary>
    private async Task<Guid?> TryReadBaseCurrencyAsync(Guid jobId, CancellationToken ct)
    {
        try
        {
            var id = await _baseCurrency.GetAsync(ct).ConfigureAwait(false);
            if (id is null)
            {
                _logger.LogWarning("Invoice attachment classification job {JobId}: the organization has no base currency; the total hint is left blank", jobId);
            }

            return id;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Invoice attachment classification job {JobId}: the base currency could not be read ({ExceptionType}); the total hint is left blank",
                jobId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// A retryable failure on the delivery <c>ServiceBusJobProcessor</c> dead-letters on (<see cref="JobContract.IsFinalDelivery"/>: the
    /// processor's own rule) must not make the document vanish from review: it gets the same Unknown, confidence 0, ToReview write as one with
    /// no text, under the same decided and classified guards, and the job completes. Returns null on an earlier delivery (the caller returns
    /// the retryable failure), when there is no document to write, on a cancellation, or when the fallback write itself fails (the caller
    /// returns the original failure, as before).
    /// </summary>
    private async Task<JobOutcome?> FallbackOnFinalDeliveryAsync(
        JobContract job, Guid documentId, string reason, Stopwatch stopwatch, CancellationToken ct)
    {
        if (!job.IsFinalDelivery || documentId == Guid.Empty || ct.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            var state = await ReadStateAsync(documentId, ct).ConfigureAwait(false);
            if (state is null)
            {
                _logger.LogInformation("Invoice attachment classification job {JobId}: document {DocumentId} no longer exists on the final delivery; nothing written", job.JobId, documentId);
            }
            else if (SkipReason(state) is { } skip)
            {
                _logger.LogInformation("Invoice attachment classification job {JobId}: document {DocumentId} skipped on the final delivery ({Reason})", job.JobId, documentId, skip);
            }
            else if (await WriteAsync(job.JobId, documentId, state, UnclassifiedVerdict, ct).ConfigureAwait(false))
            {
                _logger.LogWarning(
                    "Invoice attachment classification job {JobId}: final delivery after {Reason}; document {DocumentId} written Unknown for review",
                    job.JobId, reason, documentId);
            }

            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Invoice attachment classification job {JobId}: the final-delivery write for document {DocumentId} failed ({ExceptionType})",
                job.JobId, documentId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>The verdict to write: the classification after the threshold, the model's own answer, its confidence and its hints.</summary>
    private sealed record Verdict(
        InvoiceClassification Classification, InvoiceClassification ModelClassification, decimal Confidence, InvoiceClassifyHints? Hints);

    /// <summary>The document's state as read: its version and the columns the decision to write depends on.</summary>
    private sealed record DocumentState(long Version, int? ReviewStatus, bool Classified, bool HasCurrency);

    private async Task<Verdict> ClassifyAsync(Guid documentId, CancellationToken ct)
    {
        // App-only text through the existing intake reader (pointer verified, ADR-007 file operations, text never logged). Null: no file, a
        // type it cannot extract, a refused pointer, a failed extraction or no text. The facade is not called with nothing to classify.
        var text = await _text.ReadTextAsync(documentId, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new Verdict(InvoiceClassification.Unknown, InvoiceClassification.Unknown, 0m, null);
        }

        var result = await _invoiceAi.ClassifyAsync(new InvoiceClassifyRequest { DocumentText = text }, ct).ConfigureAwait(false);
        // The threshold applies to the confidence BEFORE it is rounded for storage: 0.49999 rounds to 0.5000, which would let a NotInvoice
        // answer below a 0.5 threshold skip review.
        var rawConfidence = Math.Clamp(result.Confidence, 0m, 1m);
        return new Verdict(
            ApplyConfidenceThreshold(result.Classification, rawConfidence, _finance.CurrentValue.ClassificationConfidenceThreshold),
            result.Classification,
            Math.Round(rawConfidence, 4, MidpointRounding.AwayFromZero),
            result.Hints);
    }

    /// <summary>
    /// DEF-018 (#1988): an answer below the threshold is Unknown, so it goes to review whatever the model said. Without it a NotInvoice
    /// answer skipped review at ANY confidence, so an invoice the model was unsure about was never seen. The model's own confidence is
    /// still written unchanged.
    /// </summary>
    internal static InvoiceClassification ApplyConfidenceThreshold(InvoiceClassification classification, decimal confidence, decimal threshold) =>
        confidence < threshold ? InvoiceClassification.Unknown : classification;

    /// <summary>
    /// Why the document is left alone, or null when it is classified now. Any review status other than empty or ToReview is a human
    /// decision (ConfirmedInvoice, RejectedNotInvoice) or one this handler does not know: it is never written over.
    /// </summary>
    private static string? SkipReason(DocumentState state)
    {
        if (state.ReviewStatus is { } status && status != ReviewStatusToReview)
        {
            return "review_decided";
        }

        return state.Classified ? "already_classified" : null;
    }

    private async Task<DocumentState?> ReadStateAsync(Guid documentId, CancellationToken ct)
    {
        var row = await _records.RetrieveRecordFieldsAsync(Document, documentId, StateColumns, ct).ConfigureAwait(false);
        if (row.Count == 0)
        {
            return null;
        }

        // Every Dataverse row has a version. Without one the write cannot be conditional, and an unconditional write could overwrite a
        // decision it never saw: fail (retryable) rather than write.
        if (!row.TryGetValue(InvoiceReviewService.VersionNumber, out var rawVersion)
            || rawVersion is null
            || !long.TryParse(rawVersion.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
        {
            throw new InvalidOperationException($"The document's {InvoiceReviewService.VersionNumber} could not be read; nothing was written.");
        }

        int? reviewStatus = row.TryGetValue(InvoiceReviewService.DocInvoiceReviewStatus, out var rawStatus)
            && rawStatus is not null
            && int.TryParse(rawStatus.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null;

        return new DocumentState(
            version,
            reviewStatus,
            row.TryGetValue(ColDate, out var date) && date is not null && !string.IsNullOrWhiteSpace(date.ToString()),
            row.TryGetValue(ColRowCurrency, out var currency) && currency is not null && !string.IsNullOrWhiteSpace(currency.ToString()));
    }

    /// <summary>The one PATCH body: the classification columns, the hints that are present and usable, and ToReview when it applies.</summary>
    private static Dictionary<string, object?> BuildFields(Verdict verdict, DocumentState state, DateTime nowUtc, Guid? baseCurrencyId)
    {
        var fields = new Dictionary<string, object?>
        {
            [ColClassification] = verdict.Classification switch
            {
                InvoiceClassification.InvoiceCandidate => ClassificationInvoiceCandidate,
                InvoiceClassification.NotInvoice => ClassificationNotInvoice,
                _ => ClassificationUnknown,
            },
            [ColConfidence] = verdict.Confidence,
            [ColSource] = ClassificationSource,
            [ColDate] = nowUtc,
        };

        // Only while the status is empty (never over ToReview already set), and only for the verdicts a person must look at.
        if (state.ReviewStatus is null && verdict.Classification is InvoiceClassification.InvoiceCandidate or InvoiceClassification.Unknown)
        {
            fields[InvoiceReviewService.DocInvoiceReviewStatus] = ReviewStatusToReview;
        }

        if (verdict.Hints is { } hints)
        {
            AddText(fields, ColVendorHint, hints.VendorName, VendorHintMaxLength);
            AddText(fields, ColNumberHint, hints.InvoiceNumber, NumberHintMaxLength);
            AddText(fields, ColCurrencyHint, hints.Currency, CurrencyHintMaxLength);

            if (hints.InvoiceDate is { } rawDate
                && DateTime.TryParseExact(rawDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                // sprk_invoicedatehint is a UserLocal date column: midnight UTC shows the previous day to a user west of UTC, so the date is
                // written at 12:00 UTC (the same calendar day in every time zone from UTC-12 to UTC+11).
                fields[ColDateHint] = DateTime.SpecifyKind(date.Date.AddHours(12), DateTimeKind.Utc);
            }

            // A Money column needs the row's currency. A row with its own currency keeps it. A row with none is bound to the organization
            // base currency in this same write (K2: every document intake files has none); if that currency could not be read, the total
            // stays blank rather than fail the write.
            if (UsableTotal(verdict) is { } total)
            {
                if (state.HasCurrency)
                {
                    fields[ColTotalHint] = total;
                }
                else if (baseCurrencyId is { } baseCurrency)
                {
                    fields[ColBindCurrency] = $"/transactioncurrencies({baseCurrency:D})";
                    fields[ColTotalHint] = total;
                }
            }
        }

        return fields;
    }

    private static void AddText(Dictionary<string, object?> fields, string column, string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            fields[column] = trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
        }
    }

    private InvoiceAttachmentClassificationPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload == null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<InvoiceAttachmentClassificationPayload>(payload, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
            });
        }
        catch (JsonException)
        {
            // ADR-015: the exception message can quote the payload.
            _logger.LogError("Failed to parse invoice attachment classification job payload");
            return null;
        }
    }
}

/// <summary>Payload of invoice attachment classification jobs: the document's id only.</summary>
public sealed class InvoiceAttachmentClassificationPayload
{
    /// <summary>The <c>sprk_document</c> to classify.</summary>
    public Guid DocumentId { get; set; }
}
