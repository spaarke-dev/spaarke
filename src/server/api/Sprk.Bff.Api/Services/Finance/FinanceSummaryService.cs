using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>
/// Interface for financial summary aggregation operations.
/// </summary>
public interface IFinanceSummaryService
{
    /// <summary>
    /// Get financial summary for a matter: its counted spend, budget, variance and velocity (the figures the matter rollup computes),
    /// and its recent invoices. Results are cached in Redis for configured TTL (default: 5 minutes).
    /// </summary>
    /// <param name="matterId">The matter ID to retrieve summary for.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Financial summary DTO, or null if the matter has neither a counted invoice nor a budget (no financial data).</returns>
    Task<FinanceSummaryDto?> GetSummaryAsync(Guid matterId, CancellationToken ct = default);

    /// <summary>
    /// Invalidate cached summary for a matter. No caller today: the summary refreshes when its TTL ends.
    /// </summary>
    /// <param name="matterId">The matter ID to invalidate cache for.</param>
    /// <param name="ct">Cancellation token.</param>
    Task InvalidateSummaryAsync(Guid matterId, CancellationToken ct = default);
}

/// <summary>
/// Aggregates financial data for a matter: counted spend, budget, variance, velocity and recent invoices.
/// Results are cached in Redis following ADR-009 Redis-First Caching patterns.
/// </summary>
/// <remarks>
/// Summary composition (ebilling-r1 task 198, ISS-063, EB-D-273):
/// - Counted invoices: <see cref="FinanceBaseValues.ReadCountedInvoicesAsync"/>, the one counted-spend reader (D-103 statuses AND the
///   approve record, EB-D-208 / 165b-4) that the rollup, the Signal evaluator and the finance tool use. Current spend and velocity
///   come from these rows through <see cref="FinanceRollupService.ComputeSpendFigures"/> and
///   <see cref="FinanceBaseValues.VelocityPercent"/> rounded as the rollup stores it (<see cref="FinanceBaseValues.AsStoredPercent"/>), so the
///   figures equal the rollup's. One difference: with no prior-month spend the rollup stores velocity 0 and the summary returns null.
/// - Budget: <see cref="FinanceRollupService.QueryBudgetAsync"/> (the sum of the matter's budgets), the rollup's own read. Variance is
///   budget minus counted spend; with no Budget row it is 0, so a consumer reads "no budget recorded", not "over budget" (review F1).
/// - Active signals: always empty. The summary (and its cache) never carries alerts: the retired <c>sprk_spendsignal</c> table has no
///   writer (task 197), and a matter's spend, budget and utilization alerts are per caller. They are read on each request by
///   <see cref="IMatterFinanceAlertReader"/> (task 201; the <c>spaarke_get_matter_finance</c> MCP tool), as the caller, and are never
///   cached. Owner decision EB-D-277: a consumer without that read says alerts are "not available here".
/// - Recent invoices: last 5 invoices ordered by date descending, any status.
/// A matter with neither a counted invoice nor a Budget row has no financial data (null). A matter with a budget and no counted invoice (none
/// yet, or only In Review, held or unrecorded ones) gets a summary with spend 0 and variance = budget (owner decision 2026-12-07, EB-D-275).
/// A read fault, or counted invoices with no usable writer identity, throws: the summary is never "no data" because spend is unknown.
///
/// Every read is app-only, through the <see cref="IGenericEntityService"/> members of <see cref="IDataverseService"/> (the same connection
/// the earlier <c>ServiceClient</c> unwrap reached). Callers authorize the matter first (finance.read).
///
/// Cache key (ITenantCache): tenant:{tenantId}:finance-summary:{matterId}:v2 (CacheVersion; Redis adds the instance prefix)
/// Cache TTL: Configured via FinanceOptions.FinanceSummaryCacheTtlMinutes (default: 5 minutes)
/// Cache invalidation: TTL only. The summary reads base rows, not the rollup's stored columns, so a rollup write does not change it and
/// the rollup path does not invalidate it (task 198).
///
/// Per ADR-009: Redis-first caching with graceful degradation (cache failures don't break functionality)
/// Per ADR-015: No content logging - only IDs, statuses, and counts; never a spend amount
/// </remarks>
public class FinanceSummaryService : IFinanceSummaryService
{
    // The application identity's IDataverseService, read through its IGenericEntityService members (task 198: no ServiceClient unwrap).
    private readonly IDataverseService _dataverseService;

    // Task 198: the source of the writer identity only (BillingDecisionRecorder.WriterUserIdAsync), as FinanceRollupService takes it.
    private readonly BillingDecisionRecorder _recorder;
    private readonly ITenantCache _cache;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly FinanceOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<FinanceSummaryService> _logger;

    // Resource identifier for ITenantCache (FR-05). Cached value is per-matter financial
    // summary data — not an authorization decision.
    private const string FinanceSummaryResource = "finance-summary";

    // Task 198: 2, so a summary cached from the retired snapshot read is never served after the change.
    private const int CacheVersion = 2;

    // ═══════════════════════════════════════════════════════════════════════════
    // Entity and Field Constants
    // ═══════════════════════════════════════════════════════════════════════════

    // Invoice entity
    private const string InvoiceEntity = FinanceBaseValues.InvoiceEntity;
    private const string Invoice_Matter = FinanceBaseValues.MatterEntity;
    private const string Invoice_InvoiceNumber = "sprk_invoicenumber";
    private const string Invoice_InvoiceDate = "sprk_invoicedate";
    private const string Invoice_TotalAmount = "sprk_totalamount";
    private const string Invoice_VendorOrg = "sprk_vendororg";
    private const string Invoice_StatusCode = FinanceBaseValues.InvoiceStatusCodeColumn;

    public FinanceSummaryService(
        IDataverseService dataverseService,
        BillingDecisionRecorder recorder,
        ITenantCache cache,
        IHttpContextAccessor httpContextAccessor,
        IOptions<FinanceOptions> options,
        TimeProvider time,
        ILogger<FinanceSummaryService> logger)
    {
        _dataverseService = dataverseService ?? throw new ArgumentNullException(nameof(dataverseService));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Extracts the Azure AD tenant ID ('tid' claim) from the current HttpContext.
    /// Returns null when no claim is present (in which case caching is skipped).
    /// </summary>
    private string? ExtractTenantId()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user is null) return null;
        return user.FindFirst("tid")?.Value
            ?? user.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
    }

    /// <inheritdoc />
    public async Task<FinanceSummaryDto?> GetSummaryAsync(Guid matterId, CancellationToken ct = default)
    {
        var tenantId = ExtractTenantId();
        var idComponent = matterId.ToString();

        // Try cache first (only if tenantId is available)
        if (!string.IsNullOrEmpty(tenantId))
        {
            try
            {
                var cached = await _cache.GetAsync<FinanceSummaryDto>(
                    tenantId, FinanceSummaryResource, idComponent, CacheVersion, ct: ct);
                if (cached != null)
                {
                    _logger.LogDebug("Finance summary cache HIT for matter {MatterId}", matterId);
                    return cached;
                }

                _logger.LogDebug("Finance summary cache MISS for matter {MatterId}", matterId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error retrieving finance summary from cache for matter {MatterId}, will generate new", matterId);
                // Continue to generate - cache failure shouldn't break functionality
            }
        }

        // Generate summary from Dataverse
        var summary = await GenerateSummaryAsync(matterId, ct);

        if (summary == null)
        {
            _logger.LogInformation("No financial data found for matter {MatterId}", matterId);
            return null;
        }

        // Cache the result
        if (!string.IsNullOrEmpty(tenantId))
        {
            try
            {
                await _cache.SetAsync(
                    tenantId, FinanceSummaryResource, idComponent, CacheVersion,
                    summary,
                    TimeSpan.FromMinutes(_options.FinanceSummaryCacheTtlMinutes),
                    ct: ct);

                _logger.LogDebug(
                    "Cached finance summary for matter {MatterId}, TTL={TTL} minutes",
                    matterId, _options.FinanceSummaryCacheTtlMinutes);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error caching finance summary for matter {MatterId}", matterId);
                // Don't throw - caching is optimization, not requirement
            }
        }

        return summary;
    }

    /// <inheritdoc />
    public async Task InvalidateSummaryAsync(Guid matterId, CancellationToken ct = default)
    {
        var tenantId = ExtractTenantId();
        if (string.IsNullOrEmpty(tenantId))
        {
            _logger.LogWarning(
                "No tenant claim found — skipping finance summary cache invalidation for matter {MatterId}",
                matterId);
            return;
        }

        try
        {
            await _cache.RemoveAsync(
                tenantId, FinanceSummaryResource, matterId.ToString(), CacheVersion,
                ct: ct);
            _logger.LogDebug("Invalidated finance summary cache for matter {MatterId}", matterId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error invalidating finance summary cache for matter {MatterId}", matterId);
            // Don't throw - cache invalidation failure is not critical
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Summary Generation
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Generate financial summary from the matter's counted invoices and budgets, with the rollup's formulas.
    /// Returns null if the matter has neither a counted invoice nor a Budget row (no financial data). A matter with a budget and no counted
    /// invoice gets a summary with spend 0 (owner decision 2026-12-07, EB-D-275).
    /// </summary>
    private async Task<FinanceSummaryDto?> GenerateSummaryAsync(Guid matterId, CancellationToken ct)
    {
        _logger.LogInformation("Generating finance summary for matter {MatterId}", matterId);

        var data = await ReadFinanceDataAsync(matterId, ct);
        if (data.CountedInvoices.Count == 0 && data.BudgetRows == 0)
        {
            // Neither a counted invoice nor a budget: no financial data yet.
            return null;
        }

        // The rollup's own figures over the same rows (FinanceRollupService.RecalculateForEntityAsync): total spend (D-130 amount rule; 0 with
        // no counted invoice), month-over-month velocity (month to date against last month; null when the prior month has no counted spend;
        // rounded as the rollup stores it), and remaining budget as the variance (0 when the matter has no Budget row: no budget is
        // recorded, not over budget; review round 1 F1).
        var now = _time.GetUtcNow().UtcDateTime;
        var figures = FinanceRollupService.ComputeSpendFigures(data.CountedInvoices, now);
        var summary = new FinanceSummaryDto
        {
            MatterId = matterId,
            CurrentSpend = figures.TotalSpend,
            Budget = data.Budget,
            BudgetVariance = FinanceRollupService.RemainingBudget(new FinanceRollupService.BudgetRead(data.Budget, data.BudgetRows), figures.TotalSpend),
            VelocityPct = FinanceBaseValues.VelocityPercent(figures.CurrentMonthSpend, figures.PriorMonthSpend) is { } velocity
                ? FinanceBaseValues.AsStoredPercent(velocity)
                : null,
            ActiveSignals = [],
            RecentInvoices = data.RecentInvoices,
            GeneratedAt = now
        };

        // ADR-015 / NFR-05: ids and counts only; never a spend amount.
        _logger.LogInformation(
            "Finance summary generated for matter {MatterId}. CountedInvoices={CountedInvoiceCount}, BudgetRows={BudgetCount}, ActiveSignals={SignalCount}, RecentInvoices={InvoiceCount}",
            matterId, data.CountedInvoices.Count, data.BudgetRows, summary.ActiveSignals.Count, data.RecentInvoices.Count);

        return summary;
    }

    /// <summary>What a summary is computed from: the matter's counted invoices (with their invoice date), its budget total, how many Budget
    /// rows make it (0: no budget is recorded) and its last five invoices. With neither a counted invoice nor a Budget row the recent
    /// invoices are not read (empty).</summary>
    internal sealed record FinanceData(IReadOnlyList<Entity> CountedInvoices, decimal Budget, int BudgetRows, List<RecentInvoiceDto> RecentInvoices);

    /// <summary>
    /// The Dataverse reads a summary is made of: the counted invoices (<see cref="FinanceBaseValues.ReadCountedInvoicesAsync"/>, with the
    /// invoice date the rollup's monthly figures need), the budget total and row count (<see cref="FinanceRollupService.QueryBudgetAsync"/>)
    /// and, when either is present, the last five invoices (the same query whatever the counted count). The one seam where the service
    /// touches Dataverse, so a test can drive the summary's own logging without a Dataverse connection.
    /// </summary>
    internal virtual async Task<FinanceData> ReadFinanceDataAsync(Guid matterId, CancellationToken ct)
    {
        var countedTask = FinanceBaseValues.ReadCountedInvoicesAsync(
            _dataverseService, FinanceBaseValues.MatterEntity, [matterId], _recorder.WriterUserIdAsync, ct,
            [FinanceRollupService.InvoiceDateColumn], _logger);
        var budgetTask = FinanceRollupService.QueryBudgetAsync(_dataverseService, matterId, FinanceBaseValues.MatterEntity, ct);
        await Task.WhenAll(countedTask, budgetTask).ConfigureAwait(false);
        var counted = countedTask.Result;
        var budget = budgetTask.Result;
        if (counted.Count == 0 && budget.Rows == 0)
        {
            return new FinanceData(counted, 0m, 0, []);
        }

        var recent = await QueryRecentInvoicesAsync(matterId, ct).ConfigureAwait(false);
        return new FinanceData(counted, budget.Total, budget.Rows, recent);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Dataverse Queries
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Query recent invoices for a matter (last 5, ordered by invoice date descending).
    /// </summary>
    private async Task<List<RecentInvoiceDto>> QueryRecentInvoicesAsync(Guid matterId, CancellationToken ct)
    {
        var results = await _dataverseService.RetrieveMultipleAsync(BuildRecentInvoicesQuery(matterId), ct).ConfigureAwait(false);

        return results.Entities.Select(ToRecentInvoice).ToList();
    }

    /// <summary>The recent-invoices query (internal so a test can pin its columns: the status is <c>statuscode</c>, D-41).</summary>
    internal static QueryExpression BuildRecentInvoicesQuery(Guid matterId) =>
        new(InvoiceEntity)
        {
            ColumnSet = new ColumnSet(
                Invoice_InvoiceNumber,
                Invoice_InvoiceDate,
                Invoice_TotalAmount,
                Invoice_VendorOrg,
                Invoice_StatusCode),
            Criteria = new FilterExpression(LogicalOperator.And)
            {
                Conditions =
                {
                    new ConditionExpression(Invoice_Matter, ConditionOperator.Equal, matterId)
                }
            },
            Orders =
            {
                new OrderExpression(Invoice_InvoiceDate, OrderType.Descending)
            },
            TopCount = 5
        };

    /// <summary>One invoice row as a <see cref="RecentInvoiceDto"/>; <c>Status</c> is the invoice's <c>statuscode</c>.</summary>
    internal static RecentInvoiceDto ToRecentInvoice(Entity e) => new()
    {
        InvoiceId = e.Id,
        InvoiceNumber = e.GetAttributeValue<string>(Invoice_InvoiceNumber) ?? string.Empty,
        InvoiceDate = e.GetAttributeValue<DateTime?>(Invoice_InvoiceDate),
        TotalAmount = e.GetAttributeValue<Money>(Invoice_TotalAmount)?.Value ?? 0m,
        VendorOrgId = e.GetAttributeValue<EntityReference>(Invoice_VendorOrg)?.Id,
        Status = e.GetAttributeValue<OptionSetValue>(Invoice_StatusCode)?.Value ?? 0
    };
}

// ═══════════════════════════════════════════════════════════════════════════
// Public DTOs (returned to API consumers)
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>
/// Financial summary for a matter: counted spend, budget, variance, velocity, active signals and recent invoices.
/// </summary>
public record FinanceSummaryDto
{
    /// <summary>The matter ID this summary is for.</summary>
    public Guid MatterId { get; init; }

    /// <summary>Current spend: the matter's counted spend (D-103 statuses with the approve record, D-130 amount rule), as the rollup computes it;
    /// 0 for a matter with a budget and no counted invoice.</summary>
    public decimal CurrentSpend { get; init; }

    /// <summary>Budget amount: the sum of the matter's budgets, as the rollup computes it.</summary>
    public decimal Budget { get; init; }

    /// <summary>Budget variance: Budget - CurrentSpend (positive = under budget), the rollup's remaining budget; 0 when the matter has no
    /// Budget row (no budget is recorded: not over budget).</summary>
    public decimal BudgetVariance { get; init; }

    /// <summary>Velocity percentage, month to date: counted spend this month so far against the whole of last month, as a percent change,
    /// rounded to 2 places as the rollup's stored column holds it. Null when the prior month has no counted spend (the rollup stores 0).
    /// Early in a month it reads low, since only part of this month is counted.</summary>
    public decimal? VelocityPct { get; init; }

    /// <summary>Active spend signals. Always empty here: the summary never carries alerts (per caller; read per request by
    /// <see cref="IMatterFinanceAlertReader"/> for the MCP tool and never cached; see FinanceSummaryService remarks).</summary>
    public List<SpendSignalDto> ActiveSignals { get; init; } = new();

    /// <summary>Recent invoices (last 5, ordered by date descending).</summary>
    public List<RecentInvoiceDto> RecentInvoices { get; init; } = new();

    /// <summary>Timestamp when this summary was generated.</summary>
    public DateTime GeneratedAt { get; init; }
}

/// <summary>
/// Spend signal DTO for summary response.
/// </summary>
public record SpendSignalDto
{
    /// <summary>Signal type: Spend, Budget or Utilization (the finance column the alert's Threshold compares).</summary>
    public string SignalType { get; init; } = string.Empty;

    /// <summary>Severity: Critical, Warning or Info.</summary>
    public string Severity { get; init; } = string.Empty;

    /// <summary>The Signal's sentence, as the worklist returns it.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>When the signal was generated.</summary>
    public DateTime GeneratedAt { get; init; }
}

/// <summary>
/// Recent invoice DTO for summary response.
/// </summary>
public record RecentInvoiceDto
{
    /// <summary>Invoice record ID.</summary>
    public Guid InvoiceId { get; init; }

    /// <summary>Invoice number.</summary>
    public string InvoiceNumber { get; init; } = string.Empty;

    /// <summary>Invoice date.</summary>
    public DateTime? InvoiceDate { get; init; }

    /// <summary>Total invoice amount.</summary>
    public decimal TotalAmount { get; init; }

    /// <summary>Vendor organization ID.</summary>
    public Guid? VendorOrgId { get; init; }

    /// <summary>Invoice status: the <c>statuscode</c> value (see <c>InvoiceStatusCodes</c>; In Review is 1). 0 when unread.</summary>
    public int Status { get; init; }
}
