using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Finance;

namespace Sprk.Bff.Api.Services.Jobs.Handlers;

/// <summary>
/// Job handler that recalculates the stored finance roll-up of one invoice's matter and project (ebilling-r1 task 203, owner 2026-12-09), so
/// the Financials figures follow every invoice change (approve, export, pay, reject, adjust, a line decision) without a manual Refresh.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b>
/// <i>Existing:</i> <see cref="FinanceRollupService"/> already computes and writes the roll-up (the manual recalculate routes,
/// SignalReevaluationJob, and task 199's best-effort <c>RefreshInvoiceParentsAsync</c> after an approve and after Approved to Cancelled), and
/// <see cref="InvoiceIndexingJobHandler"/> already follows every invoice change with a queued job from the same producers.
/// <i>Extension:</i> this handler IS the extension of those: it adds no computation and no write of its own, it only calls the existing two entry
/// points from a queued job. Extending <c>RefreshInvoiceParentsAsync</c> to every producer was rejected: it runs inline in the caller, swallows
/// every fault (a lost refresh is never retried) and is wired at two call sites only; the queue gives retry and does not slow the caller.
/// <i>Cost of doing nothing:</i> approving, exporting, paying, rejecting or adjusting an invoice leaves the matter's and project's
/// Financials (spend to date, invoice count, utilization, timeline) stale until someone presses Refresh (dev LITG-153116 showed 0 spend on two
/// approved invoices).</para>
/// <para><b>One job, one invoice, the parents as they are when the job runs.</b> A job names an invoice and the change that caused it. The
/// handler reads the invoice's current <c>sprk_matter</c> and <c>sprk_project</c> and recalculates each one that is set; the roll-up itself
/// reads the current invoices, so a redelivery, or a job that runs after a later change, recalculates from the same current rows (a
/// recalculation is a pure function of the invoices it reads, so repeating one is harmless; ADR-004). <b>Remaining limit:</b> two recalculations
/// of one parent that interleave their read and their write are not serialized, so the last writer wins and a stale read can overwrite a newer
/// figure; a manual Refresh, or the next change on the same matter or project, recalculates and corrects a lost update. It writes nothing itself
/// and spells no spend rule (<see cref="FinanceBaseValues"/> owns those).</para>
/// <para><b>Scheduled, not sent at once (<see cref="EnqueueDelay"/>).</b> A change's own follow-up writes can land after the change commits:
/// the lifecycle move to Approved queues the job, but the approve Decision Record that makes the invoice count is written later in
/// <c>InvoiceApprovalService.FinishAsync</c>, and task 199's inline <c>RefreshInvoiceParentsAsync</c> runs after that. A job processed
/// immediately could read "Approved, no record yet" and overwrite the inline refresh's correct figures. The delay orders the job after its own
/// change's follow-up writes; it is a bound, not a guarantee (a write slower than the delay is the remaining limit above).</para>
/// <para><b>Enqueue keys carry the change.</b> <see cref="BuildJob"/> puts the change in the idempotency key, the job's identity and trace (one
/// per change, also the Service Bus <c>MessageId</c>). Duplicate detection is OFF on the job queues (<c>JobSubmissionService</c>,
/// <c>JobQueueDuplicateDetectionOffGuardTests</c>), so the broker never drops a message on it; receive-side idempotency here is what makes a
/// redelivery safe.</para>
/// <para><b>Registered unconditionally</b> (FinanceModule flag-off rule), so a queued message never dead-letters <c>NoHandler</c>;
/// <c>Ebilling:Enabled</c> off completes with nothing done. An invoice that no longer exists completes (nothing to recalculate). Any fault in
/// the invoice read or in a recalculation is a retryable failure, never swallowed as success. ADR-015: logs carry ids and the exception type only.</para>
/// </remarks>
public sealed class InvoiceParentRollupJobHandler : IJobHandler
{
    private readonly IGenericEntityService _entities;
    private readonly FinanceRollupService _rollup;
    private readonly IOptionsMonitor<EbillingOptions> _ebilling;
    private readonly ILogger<InvoiceParentRollupJobHandler> _logger;

    /// <summary>Job type constant - must match the JobType used when enqueuing.</summary>
    public const string JobTypeName = "InvoiceParentRollup";

    public InvoiceParentRollupJobHandler(
        IGenericEntityService entities,
        FinanceRollupService rollup,
        IOptionsMonitor<EbillingOptions> ebilling,
        ILogger<InvoiceParentRollupJobHandler> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _rollup = rollup ?? throw new ArgumentNullException(nameof(rollup));
        _ebilling = ebilling ?? throw new ArgumentNullException(nameof(ebilling));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => JobTypeName;

    /// <summary>
    /// How long a roll-up job waits in the queue before it is delivered. It orders the job after the follow-up writes of the change that queued it
    /// (the approve Decision Record, written after the status move that queues the job, and task 199's inline refresh), so the job never reads a
    /// half-committed change; see the class remarks.
    /// </summary>
    public static readonly TimeSpan EnqueueDelay = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Schedules the roll-up job of <paramref name="invoiceId"/> for one <paramref name="change"/> to be delivered <see cref="EnqueueDelay"/> after
    /// now (<paramref name="clock"/>, else <see cref="TimeProvider.System"/>). The one place the delay is applied, shared by every producer.
    /// A fault propagates; the producers decide whether it is best effort.
    /// </summary>
    internal static Task ScheduleAsync(
        JobSubmissionService jobs, Guid invoiceId, string change, string? correlationId, TimeProvider? clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var enqueueAt = (clock ?? TimeProvider.System).GetUtcNow() + EnqueueDelay;
        return jobs.ScheduleJobAsync(BuildJob(invoiceId, change, correlationId), enqueueAt, ct);
    }

    /// <summary>
    /// The roll-up job of <paramref name="invoiceId"/> for one <paramref name="change"/>. The idempotency key is
    /// <c>invoice-rollup-{invoiceId:N}-{change}</c>: two changes never share a key, one change always does.
    /// </summary>
    /// <param name="invoiceId">The <c>sprk_invoice</c> whose matter and project are recalculated.</param>
    /// <param name="change">What changed, unique per change of the invoice (the same key the re-index uses, see
    /// <see cref="InvoiceIndexingJobHandler.BuildJob"/>).</param>
    /// <param name="correlationId">The caller's correlation id; a new one when null.</param>
    public static JobContract BuildJob(Guid invoiceId, string change, string? correlationId)
    {
        if (invoiceId == Guid.Empty)
        {
            throw new ArgumentException("An invoice id is required.", nameof(invoiceId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(change);

        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = JobTypeName,
            SubjectId = invoiceId.ToString(),
            CorrelationId = correlationId ?? Activity.Current?.Id ?? Guid.NewGuid().ToString(),
            IdempotencyKey = $"invoice-rollup-{invoiceId:N}-{change}",
            Attempt = 1,
            MaxAttempts = 3,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonDocument.Parse(JsonSerializer.Serialize(new { InvoiceId = invoiceId, Change = change })),
        };
    }

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogInformation(
                "Processing invoice parent roll-up job {JobId} for subject {SubjectId}, Attempt {Attempt}, CorrelationId {CorrelationId}",
                job.JobId, job.SubjectId, job.Attempt, job.CorrelationId);

            // ADR-018: the same flag as the endpoints. Off: complete with nothing done (registered unconditionally, FinanceModule flag rule).
            if (!_ebilling.CurrentValue.Enabled)
            {
                _logger.LogInformation("Invoice parent roll-up job {JobId}: eBilling is disabled; nothing recalculated", job.JobId);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            var payload = ParsePayload(job.Payload);
            if (payload == null || payload.InvoiceId == Guid.Empty)
            {
                _logger.LogError("Invalid payload for invoice parent roll-up job {JobId}", job.JobId);
                return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload", job.Attempt, stopwatch.Elapsed);
            }

            var invoiceId = payload.InvoiceId;

            // The invoice as it is now. A read with no row means the invoice is gone (nothing to recalculate); a fault in the read throws to the
            // retry below, so it is never mistaken for "not found".
            var rows = await _entities.RetrieveMultipleAsync(ParentsQuery(invoiceId), ct).ConfigureAwait(false);
            var invoice = rows.Entities.FirstOrDefault();
            if (invoice == null)
            {
                _logger.LogInformation("Invoice parent roll-up job {JobId}: invoice {InvoiceId} no longer exists; nothing recalculated", job.JobId, invoiceId);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            var matterId = ParentId(invoice, FinanceBaseValues.MatterEntity);
            var projectId = ParentId(invoice, FinanceBaseValues.ProjectEntity);

            // The two parents are independent: a fault recalculating one never skips the other (the retry then repeats both, which is harmless).
            // ADR-015: a recalculation fault is logged by ids and exception type only (its message can echo a money value).
            var failures = new List<string>(capacity: 2);
            if (matterId is { } matter)
            {
                await TryRecalculateAsync("matter", matter, invoiceId, job.JobId, failures,
                    () => _rollup.RecalculateMatterAsync(matter, ct), ct).ConfigureAwait(false);
            }

            if (projectId is { } project)
            {
                await TryRecalculateAsync("project", project, invoiceId, job.JobId, failures,
                    () => _rollup.RecalculateProjectAsync(project, ct), ct).ConfigureAwait(false);
            }

            if (failures.Count > 0)
            {
                return JobOutcome.Failure(job.JobId, JobType, string.Join(", ", failures), job.Attempt, stopwatch.Elapsed);
            }

            _logger.LogInformation(
                "Recalculated the finance roll-up for invoice {InvoiceId} (matter {HasMatter}, project {HasProject}) in {Duration}ms",
                invoiceId, matterId is not null, projectId is not null, stopwatch.ElapsedMilliseconds);

            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            // A fault in the read (or a cancellation): retryable (the roll-up is idempotent), never success. ADR-015: no exception object and no
            // message in the log, and the failure message (which ServiceBusJobProcessor logs and puts in the dead-letter description) is the type
            // only; the exception message can echo a money value from a Dataverse fault (precedent: FinanceRollupService's pending-spend fault).
            _logger.LogError("Invoice parent roll-up job {JobId} failed ({ExceptionType})", job.JobId, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
    }

    /// <summary>The failure message part for a parent whose counted roll-up was written but whose Pending Spend was not.</summary>
    internal const string PendingSpendNotUpdated = "PendingSpendNotUpdated";

    /// <summary>Runs one parent's recalculation; a fault is logged (ids and type only) and its exception type name added to <paramref name="failures"/>.</summary>
    private async Task TryRecalculateAsync(
        string parent, Guid parentId, Guid invoiceId, Guid jobId, List<string> failures, Func<Task<RecalculateFinanceResponse>> recalculate, CancellationToken ct)
    {
        try
        {
            var result = await recalculate().ConfigureAwait(false);
            if (!result.PendingSpendUpdated)
            {
                // The counted figures were written but Pending Spend was not (FinanceRollupService logged the fault): retry, never complete with
                // a stale Pending Spend that no later change may correct (an accept or a reject is often the invoice's last pending move).
                _logger.LogWarning(
                    "Invoice parent roll-up job {JobId}: Pending Spend of the {Parent} {ParentId} of invoice {InvoiceId} was not updated; the job will retry",
                    jobId, parent, parentId, invoiceId);
                failures.Add(PendingSpendNotUpdated);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(
                "Invoice parent roll-up job {JobId}: recalculating the {Parent} {ParentId} of invoice {InvoiceId} failed ({ExceptionType})",
                jobId, parent, parentId, invoiceId, ex.GetType().Name);
            failures.Add(ex.GetType().Name);
        }
    }

    /// <summary>The invoice's two parent lookups, by invoice id (any state: a Paid or Rejected invoice is inactive but still rolls up).</summary>
    internal static QueryExpression ParentsQuery(Guid invoiceId)
    {
        var query = new QueryExpression(FinanceBaseValues.InvoiceEntity)
        {
            ColumnSet = new ColumnSet(FinanceBaseValues.MatterEntity, FinanceBaseValues.ProjectEntity),
            Criteria = new FilterExpression(LogicalOperator.And),
            TopCount = 1,
        };
        query.Criteria.AddCondition($"{FinanceBaseValues.InvoiceEntity}id", ConditionOperator.Equal, invoiceId);
        return query;
    }

    private static Guid? ParentId(Entity invoice, string lookup) =>
        invoice.GetAttributeValue<EntityReference>(lookup) is { } parent && parent.Id != Guid.Empty ? parent.Id : null;

    private InvoiceParentRollupPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload == null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<InvoiceParentRollupPayload>(payload, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse invoice parent roll-up job payload");
            return null;
        }
    }
}

/// <summary>Payload structure for invoice parent roll-up jobs.</summary>
public sealed class InvoiceParentRollupPayload
{
    /// <summary>The Dataverse invoice id whose matter and project are recalculated.</summary>
    public Guid InvoiceId { get; set; }

    /// <summary>What changed (<see cref="InvoiceParentRollupJobHandler.BuildJob"/>); informational, the handler always reads the current rows.</summary>
    public string? Change { get; set; }
}
