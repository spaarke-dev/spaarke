using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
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
/// reads the current invoices, so jobs from two changes that run out of order, or a redelivery, converge on the same stored figures
/// (idempotent; ADR-004). It writes nothing itself and spells no spend rule (<see cref="FinanceBaseValues"/> owns those).</para>
/// <para><b>Enqueue keys carry the change.</b> <see cref="BuildJob"/> puts the change in the idempotency key, the Service Bus <c>MessageId</c>
/// used for duplicate detection; a fixed per-invoice key would drop every roll-up after the first.</para>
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

            if (matterId is { } matter)
            {
                _ = await _rollup.RecalculateMatterAsync(matter, ct).ConfigureAwait(false);
            }

            if (projectId is { } project)
            {
                _ = await _rollup.RecalculateProjectAsync(project, ct).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Recalculated the finance roll-up for invoice {InvoiceId} (matter {HasMatter}, project {HasProject}) in {Duration}ms",
                invoiceId, matterId is not null, projectId is not null, stopwatch.ElapsedMilliseconds);

            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            // A fault in the read or in a recalculation: retryable (the roll-up is idempotent), never success.
            _logger.LogError(ex, "Invoice parent roll-up job {JobId} failed ({ExceptionType})", job.JobId, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, ex.Message, job.Attempt, stopwatch.Elapsed);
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
