using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Sprk.Bff.Api.Telemetry;

/// <summary>
/// Metrics and tracing for communication processing (OpenTelemetry-compatible).
/// Tracks: conversion requests, webhook triggers, filter evaluations, job processing.
///
/// Usage:
/// - Meter name: "Sprk.Bff.Api.Communication" for OpenTelemetry configuration
/// - Metrics: communication.conversion.*, communication.webhook.*, communication.filter.*, communication.job.*
/// - Dimensions: communication.trigger (manual/webhook/polling), communication.status (success/failed/filtered)
///
/// Step timings (bff-performance-r1 task 004, spec FR-08): the histogram <c>bff.step.duration</c> (ms), tagged route / step / outcome, carries
/// the record-create pipeline's steps (route "{table}-create"; "{table}-decide" for a decide-only run, DI-010), the email send's stages (route "communication-send") and the post-send job's
/// stages (route "communication-post-send"). Component justification (root CLAUDE.md §11): Existing - this Meter, and no other class fits
/// the create pipeline better (DocumentTelemetry is about downloads); Extension - one instrument here rather than a new Meter;
/// Cost of doing nothing - step latency stays a Debug log line that is read by hand, with no per-step series to watch.
///
/// Application Insights custom queries. The Azure Monitor distro exports a histogram as ONE aggregated row per export interval
/// (valueSum, valueCount, valueMin, valueMax), without buckets, so a percentile over <c>value</c> is a percentile of per-interval sums, not
/// of durations: do not use <c>percentile(value, 95)</c> on <c>customMetrics</c>. Read the mean and the maximum instead; a true p95 needs
/// a sink that keeps the buckets (Azure Monitor workspace / Prometheus) or the request traces.
/// - Step mean and max: customMetrics | where name == "bff.step.duration" | summarize mean = sum(valueSum) / sum(valueCount), max = max(valueMax) by tostring(customDimensions.route), tostring(customDimensions.step)
/// - Conversion success rate: customMetrics | where name startswith "communication.conversion" | summarize count() by customDimensions["communication.status"]
/// - Webhook latency: customMetrics | where name == "communication.webhook.duration" | summarize mean = sum(valueSum) / sum(valueCount), max = max(valueMax)
/// - Filter rule hits: customMetrics | where name == "communication.filter.matched" | summarize count() by customDimensions["communication.filter.action"]
/// </summary>
public class CommunicationTelemetry : IDisposable
{
    private readonly Meter _meter;

    // Conversion metrics
    private readonly Counter<long> _conversionRequests;
    private readonly Counter<long> _conversionSuccesses;
    private readonly Counter<long> _conversionFailures;
    private readonly Histogram<double> _conversionDuration;

    // Webhook metrics
    private readonly Counter<long> _webhookReceived;
    private readonly Counter<long> _webhookEnqueued;
    private readonly Counter<long> _webhookRejected;
    private readonly Histogram<double> _webhookDuration;

    // Polling metrics
    private readonly Counter<long> _pollingRuns;
    private readonly Counter<long> _pollingEmailsFound;
    private readonly Counter<long> _pollingEmailsEnqueued;

    // Filter metrics
    private readonly Counter<long> _filterEvaluations;
    private readonly Counter<long> _filterMatched;
    private readonly Counter<long> _filterDefaultAction;

    // Job processing metrics
    private readonly Counter<long> _jobsProcessed;
    private readonly Counter<long> _jobsSucceeded;
    private readonly Counter<long> _jobsFailed;
    private readonly Counter<long> _jobsSkippedDuplicate;
    private readonly Histogram<double> _jobDuration;

    // File metrics
    private readonly Histogram<long> _emlFileSize;
    private readonly Counter<long> _attachmentsProcessed;

    // AI job enqueueing metrics
    private readonly Counter<long> _aiJobsEnqueued;
    private readonly Counter<long> _aiJobEnqueueFailures;

    // RAG job enqueueing metrics
    private readonly Counter<long> _ragJobsEnqueued;
    private readonly Counter<long> _ragJobEnqueueFailures;
    private readonly Counter<long> _ragJobsSkipped;

    // DLQ metrics
    private readonly Counter<long> _dlqListOperations;
    private readonly Counter<long> _dlqRedriveAttempts;
    private readonly Counter<long> _dlqRedriveSuccesses;
    private readonly Counter<long> _dlqRedriveFailures;

    // Step timings (bff-performance-r1 task 004, FR-08)
    private readonly Histogram<double> _stepDuration;

    /// <summary>Meter name registered in <c>TelemetryModule.AddMeter(...)</c>; without that registration the metrics are not exported.</summary>
    public const string MeterName = "Sprk.Bff.Api.Communication";

    // Static ActivitySource for distributed tracing
    public static readonly ActivitySource ActivitySource = new(MeterName, "1.0.0");

    public CommunicationTelemetry()
    {
        _meter = new Meter(MeterName, "1.0.0");

        _stepDuration = _meter.CreateHistogram<double>(
            name: StepDurationMetricName,
            unit: "ms",
            description: "Duration of one step of a hot route (record create steps, email send stages, post-send job stages), tagged route, step and outcome");

        // ═══════════════════════════════════════════════════════════════════════════
        // Conversion Metrics (Manual save endpoint)
        // ═══════════════════════════════════════════════════════════════════════════
        _conversionRequests = _meter.CreateCounter<long>(
            name: "communication.conversion.requests",
            unit: "{request}",
            description: "Total number of email-to-document conversion requests");

        _conversionSuccesses = _meter.CreateCounter<long>(
            name: "communication.conversion.successes",
            unit: "{request}",
            description: "Number of successful email conversions");

        _conversionFailures = _meter.CreateCounter<long>(
            name: "communication.conversion.failures",
            unit: "{request}",
            description: "Number of failed email conversions");

        _conversionDuration = _meter.CreateHistogram<double>(
            name: "communication.conversion.duration",
            unit: "ms",
            description: "Communication conversion duration in milliseconds");

        // ═══════════════════════════════════════════════════════════════════════════
        // Webhook Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _webhookReceived = _meter.CreateCounter<long>(
            name: "communication.webhook.received",
            unit: "{request}",
            description: "Total webhook requests received");

        _webhookEnqueued = _meter.CreateCounter<long>(
            name: "communication.webhook.enqueued",
            unit: "{job}",
            description: "Jobs successfully enqueued from webhooks");

        _webhookRejected = _meter.CreateCounter<long>(
            name: "communication.webhook.rejected",
            unit: "{request}",
            description: "Webhook requests rejected (invalid signature, disabled, etc.)");

        _webhookDuration = _meter.CreateHistogram<double>(
            name: "communication.webhook.duration",
            unit: "ms",
            description: "Webhook processing duration in milliseconds");

        // ═══════════════════════════════════════════════════════════════════════════
        // Polling Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _pollingRuns = _meter.CreateCounter<long>(
            name: "communication.polling.runs",
            unit: "{run}",
            description: "Total polling service runs");

        _pollingEmailsFound = _meter.CreateCounter<long>(
            name: "communication.polling.emails_found",
            unit: "{email}",
            description: "Emails found during polling");

        _pollingEmailsEnqueued = _meter.CreateCounter<long>(
            name: "communication.polling.emails_enqueued",
            unit: "{email}",
            description: "Emails enqueued during polling");

        // ═══════════════════════════════════════════════════════════════════════════
        // Filter Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _filterEvaluations = _meter.CreateCounter<long>(
            name: "communication.filter.evaluations",
            unit: "{evaluation}",
            description: "Total filter rule evaluations");

        _filterMatched = _meter.CreateCounter<long>(
            name: "communication.filter.matched",
            unit: "{match}",
            description: "Communications that matched a filter rule");

        _filterDefaultAction = _meter.CreateCounter<long>(
            name: "communication.filter.default_action",
            unit: "{evaluation}",
            description: "Communications that used default action (no rule matched)");

        // ═══════════════════════════════════════════════════════════════════════════
        // Job Processing Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _jobsProcessed = _meter.CreateCounter<long>(
            name: "communication.job.processed",
            unit: "{job}",
            description: "Total communication processing jobs handled");

        _jobsSucceeded = _meter.CreateCounter<long>(
            name: "communication.job.succeeded",
            unit: "{job}",
            description: "Successfully completed communication processing jobs");

        _jobsFailed = _meter.CreateCounter<long>(
            name: "communication.job.failed",
            unit: "{job}",
            description: "Failed communication processing jobs");

        _jobsSkippedDuplicate = _meter.CreateCounter<long>(
            name: "communication.job.skipped_duplicate",
            unit: "{job}",
            description: "Jobs skipped due to idempotency (already processed)");

        _jobDuration = _meter.CreateHistogram<double>(
            name: "communication.job.duration",
            unit: "ms",
            description: "Job processing duration in milliseconds");

        // ═══════════════════════════════════════════════════════════════════════════
        // File Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _emlFileSize = _meter.CreateHistogram<long>(
            name: "communication.eml.file_size",
            unit: "By",
            description: "Size of generated .eml files");

        _attachmentsProcessed = _meter.CreateCounter<long>(
            name: "communication.attachments.processed",
            unit: "{attachment}",
            description: "Total attachments processed");

        // ═══════════════════════════════════════════════════════════════════════════
        // AI Job Enqueueing Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _aiJobsEnqueued = _meter.CreateCounter<long>(
            name: "communication.ai_job.enqueued",
            unit: "{job}",
            description: "AI analysis jobs enqueued for communication documents");

        _aiJobEnqueueFailures = _meter.CreateCounter<long>(
            name: "communication.ai_job.enqueue_failures",
            unit: "{failure}",
            description: "Failed attempts to enqueue AI analysis jobs");

        // ═══════════════════════════════════════════════════════════════════════════
        // RAG Job Enqueueing Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _ragJobsEnqueued = _meter.CreateCounter<long>(
            name: "communication.rag_job.enqueued",
            unit: "{job}",
            description: "RAG indexing jobs enqueued for communication documents");

        _ragJobEnqueueFailures = _meter.CreateCounter<long>(
            name: "communication.rag_job.enqueue_failures",
            unit: "{failure}",
            description: "Failed attempts to enqueue RAG indexing jobs");

        _ragJobsSkipped = _meter.CreateCounter<long>(
            name: "communication.rag_job.skipped",
            unit: "{job}",
            description: "RAG indexing jobs skipped (disabled or already indexed)");

        // ═══════════════════════════════════════════════════════════════════════════
        // DLQ Metrics
        // ═══════════════════════════════════════════════════════════════════════════
        _dlqListOperations = _meter.CreateCounter<long>(
            name: "communication.dlq.list_operations",
            unit: "{operation}",
            description: "Total DLQ list/peek operations");

        _dlqRedriveAttempts = _meter.CreateCounter<long>(
            name: "communication.dlq.redrive_attempts",
            unit: "{attempt}",
            description: "Total DLQ re-drive attempts");

        _dlqRedriveSuccesses = _meter.CreateCounter<long>(
            name: "communication.dlq.redrive_successes",
            unit: "{message}",
            description: "Messages successfully re-driven from DLQ");

        _dlqRedriveFailures = _meter.CreateCounter<long>(
            name: "communication.dlq.redrive_failures",
            unit: "{message}",
            description: "Failed DLQ re-drive operations");
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Conversion Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record the start of a conversion request.
    /// </summary>
    public Stopwatch RecordConversionStart(string trigger = "manual")
    {
        _conversionRequests.Add(1, new KeyValuePair<string, object?>("communication.trigger", trigger));
        return Stopwatch.StartNew();
    }

    /// <summary>
    /// Record successful communication conversion.
    /// </summary>
    public void RecordConversionSuccess(
        Stopwatch stopwatch,
        string trigger = "manual",
        long? emlSizeBytes = null,
        int attachmentCount = 0)
    {
        stopwatch.Stop();
        var durationMs = stopwatch.Elapsed.TotalMilliseconds;

        var tags = new TagList
        {
            { "communication.trigger", trigger },
            { "communication.status", "success" }
        };

        _conversionSuccesses.Add(1, tags);
        _conversionDuration.Record(durationMs, tags);

        if (emlSizeBytes.HasValue)
        {
            _emlFileSize.Record(emlSizeBytes.Value, tags);
        }

        if (attachmentCount > 0)
        {
            _attachmentsProcessed.Add(attachmentCount, tags);
        }
    }

    /// <summary>
    /// Record failed communication conversion.
    /// </summary>
    public void RecordConversionFailure(Stopwatch stopwatch, string errorCode, string trigger = "manual")
    {
        stopwatch.Stop();
        var durationMs = stopwatch.Elapsed.TotalMilliseconds;

        var tags = new TagList
        {
            { "communication.trigger", trigger },
            { "communication.status", "failed" },
            { "communication.error_code", errorCode }
        };

        _conversionFailures.Add(1, tags);
        _conversionDuration.Record(durationMs, tags);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Webhook Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record webhook request received.
    /// </summary>
    public Stopwatch RecordWebhookReceived()
    {
        _webhookReceived.Add(1);
        return Stopwatch.StartNew();
    }

    /// <summary>
    /// Record webhook successfully enqueued a job.
    /// </summary>
    public void RecordWebhookEnqueued(Stopwatch stopwatch, Guid emailId)
    {
        stopwatch.Stop();
        var durationMs = stopwatch.Elapsed.TotalMilliseconds;
        _webhookEnqueued.Add(1);
        _webhookDuration.Record(durationMs,
            new KeyValuePair<string, object?>("communication.status", "enqueued"));
    }

    /// <summary>
    /// Record webhook request rejected.
    /// </summary>
    public void RecordWebhookRejected(Stopwatch stopwatch, string reason)
    {
        stopwatch.Stop();
        var durationMs = stopwatch.Elapsed.TotalMilliseconds;
        _webhookRejected.Add(1, new KeyValuePair<string, object?>("communication.rejection_reason", reason));
        _webhookDuration.Record(durationMs,
            new KeyValuePair<string, object?>("communication.status", "rejected"),
            new KeyValuePair<string, object?>("communication.rejection_reason", reason));
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Polling Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record polling service run.
    /// </summary>
    public void RecordPollingRun(int emailsFound, int emailsEnqueued)
    {
        _pollingRuns.Add(1);
        _pollingEmailsFound.Add(emailsFound);
        _pollingEmailsEnqueued.Add(emailsEnqueued);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Filter Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record filter evaluation result.
    /// </summary>
    public void RecordFilterEvaluation(string action, bool ruleMatched, string? ruleName = null)
    {
        _filterEvaluations.Add(1);

        if (ruleMatched)
        {
            _filterMatched.Add(1,
                new KeyValuePair<string, object?>("communication.filter.action", action),
                new KeyValuePair<string, object?>("communication.filter.rule", ruleName ?? "unknown"));
        }
        else
        {
            _filterDefaultAction.Add(1,
                new KeyValuePair<string, object?>("communication.filter.action", action));
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Job Processing Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record start of job processing.
    /// </summary>
    public Stopwatch RecordJobStart()
    {
        _jobsProcessed.Add(1);
        return Stopwatch.StartNew();
    }

    /// <summary>
    /// Record successful job completion.
    /// </summary>
    public void RecordJobSuccess(Stopwatch stopwatch, long? emlSizeBytes = null, int attachmentCount = 0)
    {
        stopwatch.Stop();
        var durationMs = stopwatch.Elapsed.TotalMilliseconds;
        _jobsSucceeded.Add(1);
        _jobDuration.Record(durationMs,
            new KeyValuePair<string, object?>("communication.status", "success"));

        if (emlSizeBytes.HasValue)
        {
            _emlFileSize.Record(emlSizeBytes.Value);
        }

        if (attachmentCount > 0)
        {
            _attachmentsProcessed.Add(attachmentCount);
        }
    }

    /// <summary>
    /// Record failed job.
    /// </summary>
    public void RecordJobFailure(Stopwatch stopwatch, string errorCode)
    {
        stopwatch.Stop();
        var durationMs = stopwatch.Elapsed.TotalMilliseconds;
        _jobsFailed.Add(1, new KeyValuePair<string, object?>("communication.error_code", errorCode));
        _jobDuration.Record(durationMs,
            new KeyValuePair<string, object?>("communication.status", "failed"),
            new KeyValuePair<string, object?>("communication.error_code", errorCode));
    }

    /// <summary>
    /// Record job skipped due to idempotency.
    /// </summary>
    public void RecordJobSkippedDuplicate()
    {
        _jobsSkippedDuplicate.Add(1);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Batch Processing Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record batch job submission.
    /// </summary>
    public void RecordBatchJobSubmitted(DateTime startDate, DateTime endDate, int maxEmails)
    {
        // Using job processed counter with batch tag
        _jobsProcessed.Add(1,
            new KeyValuePair<string, object?>("communication.job_type", "batch"),
            new KeyValuePair<string, object?>("communication.batch.max_emails", maxEmails));
    }

    /// <summary>
    /// Record batch job completion with detailed metrics.
    /// </summary>
    public void RecordBatchJobCompleted(int processedCount, int errorCount, int skippedCount, TimeSpan duration)
    {
        var tags = new TagList
        {
            { "communication.job_type", "batch" },
            { "communication.status", errorCount == 0 ? "success" : (processedCount == 0 ? "failed" : "partial") }
        };

        _jobDuration.Record(duration.TotalMilliseconds, tags);

        if (processedCount > 0)
        {
            _jobsSucceeded.Add(processedCount, new KeyValuePair<string, object?>("communication.job_type", "batch"));
        }

        if (errorCount > 0)
        {
            _jobsFailed.Add(errorCount, new KeyValuePair<string, object?>("communication.job_type", "batch"));
        }

        if (skippedCount > 0)
        {
            _jobsSkippedDuplicate.Add(skippedCount, new KeyValuePair<string, object?>("communication.job_type", "batch"));
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Attachment Processing Methods (FR-04)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record detailed attachment processing metrics.
    /// Tracks extraction, filtering, upload success, and failures separately.
    /// </summary>
    public void RecordAttachmentProcessing(int extractedCount, int filteredCount, int uploadedCount, int failedCount)
    {
        if (extractedCount > 0)
        {
            _attachmentsProcessed.Add(extractedCount,
                new KeyValuePair<string, object?>("communication.attachment.operation", "extracted"));
        }

        if (filteredCount > 0)
        {
            _attachmentsProcessed.Add(filteredCount,
                new KeyValuePair<string, object?>("communication.attachment.operation", "filtered"));
        }

        if (uploadedCount > 0)
        {
            _attachmentsProcessed.Add(uploadedCount,
                new KeyValuePair<string, object?>("communication.attachment.operation", "uploaded"));
        }

        if (failedCount > 0)
        {
            _attachmentsProcessed.Add(failedCount,
                new KeyValuePair<string, object?>("communication.attachment.operation", "failed"));
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // DLQ Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record a DLQ list/peek operation.
    /// </summary>
    public void RecordDlqListOperation(int messagesReturned)
    {
        _dlqListOperations.Add(1,
            new KeyValuePair<string, object?>("communication.dlq.messages_returned", messagesReturned));
    }

    /// <summary>
    /// Record a DLQ re-drive operation.
    /// </summary>
    public void RecordDlqRedriveOperation(int successCount, int failureCount)
    {
        _dlqRedriveAttempts.Add(1);

        if (successCount > 0)
        {
            _dlqRedriveSuccesses.Add(successCount);
        }

        if (failureCount > 0)
        {
            _dlqRedriveFailures.Add(failureCount);
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // AI Job Enqueueing Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record AI analysis job successfully enqueued for a communication document.
    /// </summary>
    /// <param name="documentType">Type of document: "email" or "attachment"</param>
    public void RecordAiJobEnqueued(string documentType)
    {
        _aiJobsEnqueued.Add(1,
            new KeyValuePair<string, object?>("communication.document_type", documentType));
    }

    /// <summary>
    /// Record failed attempt to enqueue AI analysis job.
    /// </summary>
    /// <param name="documentType">Type of document: "email" or "attachment"</param>
    /// <param name="errorCode">Error category</param>
    public void RecordAiJobEnqueueFailure(string documentType, string errorCode)
    {
        _aiJobEnqueueFailures.Add(1,
            new KeyValuePair<string, object?>("communication.document_type", documentType),
            new KeyValuePair<string, object?>("communication.error_code", errorCode));
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // RAG Job Enqueueing Methods
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Record RAG indexing job successfully enqueued for a communication document.
    /// </summary>
    public void RecordRagJobEnqueued()
    {
        _ragJobsEnqueued.Add(1);
    }

    /// <summary>
    /// Record failed attempt to enqueue RAG indexing job.
    /// </summary>
    /// <param name="errorCode">Error category (e.g., "enqueue_error", "validation_error")</param>
    public void RecordRagJobEnqueueFailure(string errorCode)
    {
        _ragJobEnqueueFailures.Add(1,
            new KeyValuePair<string, object?>("communication.error_code", errorCode));
    }

    /// <summary>
    /// Record RAG indexing job skipped.
    /// </summary>
    /// <param name="reason">Reason for skipping (e.g., "config_disabled", "already_indexed")</param>
    public void RecordRagJobSkipped(string reason)
    {
        _ragJobsSkipped.Add(1,
            new KeyValuePair<string, object?>("communication.skip_reason", reason));
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Step timings (bff-performance-r1 task 004, spec FR-08)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>This instance's Meter; a test listener filters on it so other instances' measurements are not mixed in.</summary>
    internal Meter Meter => _meter;

    /// <summary>The step-duration histogram (milliseconds). One instrument for every route, told apart by the <c>route</c> tag.</summary>
    public const string StepDurationMetricName = "bff.step.duration";

    /// <summary>Tag values for <c>outcome</c> of a timed send or job stage.</summary>
    public const string OutcomeOk = "ok";

    /// <inheritdoc cref="OutcomeOk"/>
    /// <remarks>The work was cancelled (an <see cref="OperationCanceledException"/>): not a fault, so it is kept apart from <c>failed</c>.</remarks>
    public const string OutcomeCancelled = "cancelled";

    /// <inheritdoc cref="OutcomeOk"/>
    public const string OutcomeFailed = "failed";

    /// <summary>
    /// Records one step's duration. The tags are the route, the step and the outcome, all fixed names (never a record id, a user, an
    /// address, a subject or free text). A recording that throws (a faulted listener) is swallowed: timing never fails the request.
    /// </summary>
    public void RecordStepDuration(string route, string step, string outcome, double milliseconds)
    {
        try
        {
            _stepDuration.Record(
                milliseconds,
                new KeyValuePair<string, object?>("route", route),
                new KeyValuePair<string, object?>("step", step),
                new KeyValuePair<string, object?>("outcome", outcome));
        }
        catch (Exception)
        {
            // Telemetry is best-effort.
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> and records its duration (outcome <c>ok</c>; <c>cancelled</c> when it throws an <see cref="OperationCanceledException"/>; <c>failed</c> when it throws anything else). The result and any
    /// exception are the work's own, unchanged (<c>throw;</c> keeps the stack). With no telemetry (<c>null</c>) it just runs the work.
    /// </summary>
    public static async Task<T> TimeStepAsync<T>(
        CommunicationTelemetry? telemetry, string route, string step, Func<Task<T>> work)
    {
        if (telemetry is null)
            return await work().ConfigureAwait(false);

        var started = Stopwatch.GetTimestamp();
        var outcome = OutcomeOk;
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = OutcomeCancelled;
            throw;
        }
        catch
        {
            outcome = OutcomeFailed;
            throw;
        }
        finally
        {
            telemetry.RecordStepDuration(route, step, outcome, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    /// <inheritdoc cref="TimeStepAsync{T}"/>
    public static async Task TimeStepAsync(
        CommunicationTelemetry? telemetry, string route, string step, Func<Task> work)
    {
        if (telemetry is null)
        {
            await work().ConfigureAwait(false);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var outcome = OutcomeOk;
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            outcome = OutcomeCancelled;
            throw;
        }
        catch
        {
            outcome = OutcomeFailed;
            throw;
        }
        finally
        {
            telemetry.RecordStepDuration(route, step, outcome, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Distributed Tracing
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Start a new Activity for distributed tracing.
    /// </summary>
    public Activity? StartActivity(string operationName, Guid? emailId = null, string? correlationId = null)
    {
        var activity = ActivitySource.StartActivity(operationName, ActivityKind.Internal);
        if (activity != null)
        {
            if (emailId.HasValue)
            {
                activity.SetTag("communication.id", emailId.Value.ToString());
            }
            if (!string.IsNullOrEmpty(correlationId))
            {
                activity.SetTag("correlation_id", correlationId);
            }
        }
        return activity;
    }

    public void Dispose()
    {
        _meter?.Dispose();
    }
}
