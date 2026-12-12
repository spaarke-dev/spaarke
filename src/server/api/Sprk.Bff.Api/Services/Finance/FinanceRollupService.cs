using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>
/// Calculates and persists denormalized financial fields on Matter/Project records.
/// Called by the subgrid parent rollup web resource (sprk_subgrid_parent_rollup.js)
/// when Invoices or Budgets are added/changed via the form, and (ontology task 232, D-230) by
/// SignalReevaluationJob for the one matter or project it has just raised a spend, budget or utilization Threshold Signal on, and (ebilling-r1
/// task 203, owner 2026-12-09) by InvoiceParentRollupJobHandler for the matter and project of every invoice that changed
/// (queued by <see cref="InvoiceChangeJobs"/> and by the submission acceptance).
///
/// Follows the same pattern as ScorecardCalculatorService:
///   1. Parallel queries for child records
///   2. Compute derived values
///   3. Write back to parent via UpdateExistingRecordFieldsAsync (update-only, task 130)
/// </summary>
/// <remarks>
/// Concrete (ADR-010) with the two entry points <c>virtual</c> as its substitution seam — the
/// <c>CallerRecordAccessProbe</c> precedent (task 130: the recalculate routes' post-check 404 and
/// SignalReevaluationJob's logged roll-up fault are tested through it).
/// <para>Task 165b-4: counted and pending spend come from the shared readers in <see cref="FinanceBaseValues"/>
/// (<see cref="FinanceBaseValues.ReadCountedInvoicesAsync"/>; pending from <see cref="FinanceBaseValues.ReadPendingInvoicesAsync"/>, summed by <see cref="FinanceBaseValues.SumPending"/> into Pending Spend and the pending invoice count and bucketed by month into the timeline, task 207), the same ones the
/// Signal evaluator and the finance tool use, so they decide only from server-written sources and cannot disagree. Every read goes through
/// the application identity's <see cref="IGenericEntityService"/> (the same connection the earlier <c>ServiceClient</c> unwrap reached).</para>
/// </remarks>
public class FinanceRollupService
{
    // The application identity's IDataverseService, read through its IGenericEntityService members (task 165b-4).
    private readonly IDataverseService _dataverseService;

    // Task 165b-4: the source of the writer identity only (BillingDecisionRecorder.WriterUserIdAsync), as ApExportService takes it.
    private readonly BillingDecisionRecorder _recorder;

    // Writes go through the NARROW interface (→ DataverseWebApiService), NOT the composite.
    // The composite resolves to DataverseServiceClientImpl, whose field-mapping methods are stubs.
    // See docs/architecture/DATAVERSE-ACCESS-LAYER-ROUTING.md.
    private readonly IFieldMappingDataverseService _fieldMappingService;
    private readonly ILogger<FinanceRollupService> _logger;

    // Entity constants (same as FinancialCalculationToolHandler)
    // The spend/budget/utilization rules themselves (status set, sums, formula) live in FinanceBaseValues, which the Signal
    // evaluator also uses (task 025b, D-122): there is one formula, here and there.
    private const string Invoice_Matter = FinanceBaseValues.MatterEntity;
    private const string Invoice_Project = FinanceBaseValues.ProjectEntity;
    private const string Invoice_StatusCode = FinanceBaseValues.InvoiceStatusCodeColumn;
    /// <summary>The invoice date the monthly figures bucket on; the finance summary reads it with the counted invoices (task 198).</summary>
    internal const string InvoiceDateColumn = "sprk_invoicedate";
    private const string Invoice_InvoiceDate = InvoiceDateColumn;

    private const string BudgetEntity = FinanceBaseValues.BudgetEntity;
    private const string Budget_Matter = FinanceBaseValues.MatterEntity;
    private const string Budget_Project = FinanceBaseValues.ProjectEntity;
    private const string Budget_TotalBudget = FinanceBaseValues.BudgetTotalBudget;

    // Target field names on sprk_matter / sprk_project (from Dataverse schema)
    private const string Field_TotalSpendToDate = "sprk_totalspendtodate";
    private const string Field_PendingSpend = FinanceBaseValues.PendingSpendColumn;
    private const string Field_PendingInvoiceCount = FinanceBaseValues.PendingInvoiceCountColumn;
    private const string Field_InvoiceCount = "sprk_invoicecount";
    private const string Field_MonthlySpendCurrent = "sprk_monthlyspendcurrent";
    private const string Field_TotalBudget = "sprk_totalbudget";
    private const string Field_RemainingBudget = "sprk_remainingbudget";
    private const string Field_BudgetUtilizationPercent = "sprk_budgetutilizationpercent";
    private const string Field_MonthOverMonthVelocity = "sprk_monthovermonthvelocity";
    private const string Field_AverageInvoiceAmount = "sprk_averageinvoiceamount";
    private const string Field_MonthlySpendTimeline = "sprk_monthlyspendtimeline";

    public FinanceRollupService(
        IDataverseService dataverseService,
        IFieldMappingDataverseService fieldMappingService,
        BillingDecisionRecorder recorder,
        ILogger<FinanceRollupService> logger)
    {
        _dataverseService = dataverseService ?? throw new ArgumentNullException(nameof(dataverseService));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _fieldMappingService = fieldMappingService ?? throw new ArgumentNullException(nameof(fieldMappingService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Builds the rollup write payload. Values MUST be OData Web API primitives — plain
    /// <see cref="decimal"/> / <see cref="int"/> / <see cref="string"/> — never SDK Entity-model
    /// wrappers (<c>Money</c>, <c>OptionSetValue</c>, <c>EntityReference</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Regression guard.</b> <c>UpdateRecordFieldsAsync</c> PATCHes this dictionary to the Dataverse
    /// <b>Web API</b>, which takes currency as a bare number. Serializing a <c>Money</c> yields
    /// <c>{"Value":1234.56,"ExtensionData":null}</c> — an object — and Dataverse rejects the PATCH with
    /// HTTP 400. This method previously wrapped the five currency fields in <c>Money</c>, left behind when
    /// <c>b7b0d4011</c> (2026-03-03) converted the impl from the SDK Entity model to OData PATCH; every
    /// recalculate has failed at the write since. Extracted here so the contract is unit-testable without a
    /// live Dataverse connection — see <c>FinanceRollupPayloadTests</c>.
    /// </para>
    /// </remarks>
    internal static Dictionary<string, object?> BuildRollupFields(
        decimal totalSpend,
        int invoiceCount,
        decimal currentMonthSpend,
        decimal totalBudget,
        decimal remainingBudget,
        decimal utilization,
        decimal velocity,
        decimal averageInvoice,
        string timelineJson) => new()
        {
            [Field_TotalSpendToDate] = totalSpend,
            [Field_InvoiceCount] = invoiceCount,
            [Field_MonthlySpendCurrent] = currentMonthSpend,
            [Field_TotalBudget] = totalBudget,
            [Field_RemainingBudget] = remainingBudget,
            [Field_BudgetUtilizationPercent] = utilization,
            [Field_MonthOverMonthVelocity] = velocity,
            [Field_AverageInvoiceAmount] = averageInvoice,
            [Field_MonthlySpendTimeline] = timelineJson
        };

    /// <summary>The Pending Spend payload (D-104) and the number of invoices counted in it (task 205, EB-D-280), written in their own
    /// one PATCH after <see cref="BuildRollupFields"/>'s: see <see cref="WriteRollupAsync"/>. One PATCH, so the two cannot disagree.</summary>
    internal static Dictionary<string, object?> BuildPendingSpendFields(decimal pendingSpend, int pendingInvoiceCount) => new()
    {
        [Field_PendingSpend] = pendingSpend,
        [Field_PendingInvoiceCount] = pendingInvoiceCount
    };

    /// <summary>
    /// Writes the counted rollup, then Pending Spend (D-104) separately. The counted write is the established contract and its
    /// failures propagate as before. Pending Spend is new: its column and its query's join to <c>sprk_invoicesubmission</c> may not
    /// exist yet on an environment the BFF reaches before the schema script runs, and Dataverse refuses a whole PATCH that names
    /// an unknown column. So a failure to read or write it is logged as an Error and leaves the stored value as it was (never 0);
    /// it never stops total spend, budget, velocity or the timeline from updating (ontology-r1 review F1, 2026-10-19).
    /// <para>Ontology task 232 (D-230, D-61): with <paramref name="readStored"/>, each PATCH is skipped when the parent already holds
    /// its values (<see cref="IsUnchanged"/>), so a recalculation that changes nothing writes nothing. The stored values are read per
    /// PATCH, with exactly that PATCH's columns (a column missing on the environment fails only its own read). A stored read that
    /// answers null (unknown) leaves the write to go ahead as before.</para>
    /// </summary>
    /// <param name="readStored">The parent's stored values of the given columns and its currency's precision, or null when they cannot
    /// be read. Null (the default): every PATCH is sent, as before task 232.</param>
    /// <returns>Whether Pending Spend is current: written, or already holding the recalculated value.</returns>
    internal static async Task<bool> WriteRollupAsync(
        IFieldMappingDataverseService writer,
        ILogger logger,
        string parentEntityName,
        Guid parentId,
        Dictionary<string, object?> countedFields,
        Func<CancellationToken, Task<FinanceBaseValues.PendingSpendReading>> readPendingSpend,
        CancellationToken ct,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<StoredRollup?>>? readStored = null)
    {
        // UPDATE-ONLY (task 130): never create. A plain PATCH upserts, so a parent deleted after the caller's
        // authorization check (or a background job's stale id) would be recreated as an empty row carrying
        // only these rollup fields. A missing parent surfaces as KeyNotFoundException → the endpoint's uniform 404
        // (its stored read answers null, so the write below still runs and raises it).
        if (readStored is not null && IsUnchanged(countedFields, await readStored(countedFields.Keys, ct)))
        {
            logger.LogDebug("Finance rollup of {Entity} {EntityId} unchanged; nothing written", parentEntityName, parentId);
        }
        else
        {
            await writer.UpdateExistingRecordFieldsAsync(parentEntityName, parentId, countedFields, ct);
        }

        try
        {
            var pending = await readPendingSpend(ct);
            var pendingFields = BuildPendingSpendFields(pending.Amount, pending.InvoiceCount);
            if (readStored is not null && IsUnchanged(pendingFields, await readStored(pendingFields.Keys, ct)))
            {
                return true;
            }

            await writer.UpdateExistingRecordFieldsAsync(parentEntityName, parentId, pendingFields, ct);
            return true;
        }
        // Not the caller's cancellation; an HttpClient timeout (TaskCanceledException with ct not cancelled) is a pending failure too.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // ADR-015: the exception type only. Its message can echo the value (a Dataverse money out-of-range fault), and this path now runs
            // on every approve (task 199).
            logger.LogError(
                "Pending Spend (D-104) not updated for {Entity} {EntityId} ({ExceptionType}); the counted rollup was written and the stored pending value is unchanged",
                parentEntityName, parentId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Ontology task 232: the parent's stored values of some rollup columns, and the precision of its currency
    /// (<c>transactioncurrency.currencyprecision</c> through its <c>transactioncurrencyid</c>), or null when the record has no currency or
    /// the precision cannot be read.</summary>
    internal sealed record StoredRollup(Entity Row, int? CurrencyPrecision);

    /// <summary>Ontology task 232: how far a recalculated decimal (utilization, velocity) may sit from the stored one and still be
    /// "unchanged": less than half a unit of the columns' Accuracy 2 (Dataverse rounds on store, so 95.238… is stored as 95.24). Exactly
    /// half a unit is a change (ebilling-r1 review).</summary>
    internal const decimal DecimalTolerance = 0.005m;

    /// <summary>Ontology task 232 (ebilling-r1 review): the money rollup columns have AccuracySource 2, so Dataverse stores them at the
    /// record currency's precision; a money amount is unchanged only when it is less than half a unit of THAT precision away.</summary>
    internal static decimal MoneyTolerance(int currencyPrecision)
    {
        var unit = 1m;
        for (var i = 0; i < currencyPrecision; i++)
        {
            unit /= 10m;
        }

        return unit / 2m;
    }

    /// <summary>
    /// Ontology task 232 (D-61): true when <paramref name="stored"/> already holds every value in <paramref name="fields"/>: a decimal
    /// less than <see cref="DecimalTolerance"/> away; a <see cref="Money"/> less than <see cref="MoneyTolerance"/> of the record currency's
    /// precision away (unknown precision: a change); an equal count; an ordinally equal text. A stored row that is unknown (null) or lacks
    /// a column (an empty column against a computed 0 is a change) is not unchanged.
    /// </summary>
    internal static bool IsUnchanged(IReadOnlyDictionary<string, object?> fields, StoredRollup? stored)
    {
        if (stored is null)
        {
            return false;
        }

        foreach (var (column, value) in fields)
        {
            var current = stored.Row.Attributes.TryGetValue(column, out var raw) ? raw : null;
            var same = (value, current) switch
            {
                (decimal computed, Money held) => stored.CurrencyPrecision is { } precision
                    && Math.Abs(computed - held.Value) < MoneyTolerance(precision),
                (decimal computed, decimal held) => Math.Abs(computed - held) < DecimalTolerance,
                (int computed, int held) => computed == held,
                (string computed, string held) => string.Equals(computed, held, StringComparison.Ordinal),
                _ => false,
            };
            if (!same)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The record currency column every money rollup column is stored against.</summary>
    private const string Field_TransactionCurrency = "transactioncurrencyid";

    // Ontology task 232: currency precision per currency id, for this service's lifetime (one request, or one Signal pass).
    private readonly ConcurrentDictionary<Guid, int> _currencyPrecision = new();

    /// <summary>Ontology task 232: the parent's stored values of <paramref name="columns"/> and its currency's precision, through the
    /// application identity's read (the one the base-row reads use). Null when they cannot be read (a parent gone, a column missing on
    /// the environment, a fault): the caller then writes as before, so a failed read never stops or changes a recalculation. A currency
    /// or precision that cannot be read leaves the precision null (money compares as changed). The caller's cancellation propagates.</summary>
    private async Task<StoredRollup?> ReadStoredAsync(string parentEntityName, Guid parentId, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await _dataverseService.RetrieveAsync(
                parentEntityName, parentId, columns.Append(Field_TransactionCurrency).Distinct(StringComparer.Ordinal).ToArray(), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Stored finance rollup of {Entity} {EntityId} could not be read ({ExceptionType}); writing the recalculated values without comparing",
                parentEntityName, parentId, ex.GetType().Name);
            return null;
        }

        return new StoredRollup(row, await CurrencyPrecisionAsync(row.GetAttributeValue<EntityReference>(Field_TransactionCurrency), ct).ConfigureAwait(false));
    }

    /// <summary>Ontology task 232: <c>transactioncurrency.currencyprecision</c>, cached per currency id; null for no currency or a read
    /// that fails or answers no precision (not cached, so a later recalculation asks again).</summary>
    private async Task<int?> CurrencyPrecisionAsync(EntityReference? currency, CancellationToken ct)
    {
        if (currency is null || currency.Id == Guid.Empty)
        {
            return null;
        }

        if (_currencyPrecision.TryGetValue(currency.Id, out var cached))
        {
            return cached;
        }

        try
        {
            var row = await _dataverseService.RetrieveAsync("transactioncurrency", currency.Id, ["currencyprecision"], ct).ConfigureAwait(false);
            if (row.GetAttributeValue<int?>("currencyprecision") is not { } precision || precision < 0)
            {
                return null;
            }

            _currencyPrecision[currency.Id] = precision;
            return precision;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Currency precision of {CurrencyId} could not be read ({ExceptionType}); money rollup values are written without comparing",
                currency.Id, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Recalculate and persist financial fields for a matter.</summary>
    public virtual Task<RecalculateFinanceResponse> RecalculateMatterAsync(Guid matterId, CancellationToken ct = default)
        => RecalculateForEntityAsync(matterId, Invoice_Matter, Budget_Matter, "sprk_matter", ct);

    /// <summary>Recalculate and persist financial fields for a project.</summary>
    public virtual Task<RecalculateFinanceResponse> RecalculateProjectAsync(Guid projectId, CancellationToken ct = default)
        => RecalculateForEntityAsync(projectId, Invoice_Project, Budget_Project, "sprk_project", ct);

    private async Task<RecalculateFinanceResponse> RecalculateForEntityAsync(
        Guid parentId,
        string invoiceLookupField,
        string budgetLookupField,
        string parentEntityName,
        CancellationToken ct)
    {
        _logger.LogInformation(
            "Recalculating finance for {Entity} {EntityId}",
            parentEntityName, parentId);

        // Step 1: the counted invoices (task 165b-4: the shared reader; an invoice counts only with its approve record) and the budgets.
        // The writer id is asked for only when the parent has counted invoice rows (round 2): with none, counted spend is 0 and the rollup
        // writes without it. With some and no usable writer id, counted spend is unknown: the read throws (and logs a Warning naming the
        // writer setting) before anything is written, so the WHOLE write is skipped (total budget too, it shares the counted PATCH) and
        // pending is unchanged. Any other read fault does the same.
        var invoiceTask = FinanceBaseValues.ReadCountedInvoicesAsync(
            _dataverseService, parentEntityName, [parentId], _recorder.WriterUserIdAsync, ct, [Invoice_InvoiceDate, Invoice_StatusCode], _logger);
        var budgetTask = QueryBudgetAsync(_dataverseService, parentId, budgetLookupField, ct);
        // Task 207: the open (pending) invoices, read once for Pending Spend and the timeline's pending series. Its fault is captured, never thrown
        // here: it only leaves pending out (see WriteRollupAsync), exactly as before the timeline used it.
        var pendingTask = ReadPendingForRollupAsync(parentEntityName, parentId, ct);

        await Task.WhenAll(invoiceTask, budgetTask, pendingTask);

        var invoices = invoiceTask.Result;
        var budget = budgetTask.Result;
        var totalBudget = budget.Total;
        var pendingRead = pendingTask.Result;

        // Step 2: Compute all fields
        var figures = ComputeSpendFigures(invoices, DateTime.UtcNow);
        var totalSpend = figures.TotalSpend;
        var currentMonthSpend = figures.CurrentMonthSpend;
        var priorMonthSpend = figures.PriorMonthSpend;
        var invoiceCount = figures.InvoiceCount;
        var monthlyBuckets = figures.MonthlyBuckets;

        var remainingBudget = RemainingBudget(budget, totalSpend);
        var utilization = FinanceBaseValues.UtilizationPercent(totalSpend, totalBudget) ?? 0m;
        var velocity = FinanceBaseValues.VelocityPercent(currentMonthSpend, priorMonthSpend);
        var averageInvoice = invoiceCount > 0 ? totalSpend / invoiceCount : 0m;

        var timelineJson = BuildTimelineJson(monthlyBuckets, pendingRead.Rows);

        // Step 3: Write back to parent entity — through the NARROW interface (→ DataverseWebApiService).
        var fields = BuildRollupFields(
            totalSpend: totalSpend,
            invoiceCount: invoiceCount,
            currentMonthSpend: currentMonthSpend,
            totalBudget: totalBudget,
            remainingBudget: remainingBudget,
            utilization: utilization,
            velocity: velocity ?? 0m,
            averageInvoice: averageInvoice,
            timelineJson: timelineJson);

        // Pending Spend (D-104): In Review and not held, kept apart from actual spend; it feeds nothing else here. Task 165b-4: the one
        // pending reader (InvoiceBlockedHold's hold, read in a batch), which logs the In Review invoices it leaves out as unlinked.
        var pendingSpendUpdated = await WriteRollupAsync(
            _fieldMappingService, _logger, parentEntityName, parentId, fields,
            _ => pendingRead.Fault is { } fault
                ? Task.FromException<FinanceBaseValues.PendingSpendReading>(fault)
                : Task.FromResult(FinanceBaseValues.SumPending(parentEntityName, [parentId], pendingRead.Rows!).GetValueOrDefault(parentId)),
            ct,
            (columns, token) => ReadStoredAsync(parentEntityName, parentId, columns, token));

        // ADR-015: ids and counts only, never spend (task 198).
        _logger.LogInformation(
            "Finance rollup complete for {Entity} {EntityId}: Invoices={InvoiceCount}",
            parentEntityName, parentId, invoiceCount);

        return new RecalculateFinanceResponse
        {
            TotalSpendToDate = totalSpend,
            InvoiceCount = invoiceCount,
            MonthlySpendCurrent = currentMonthSpend,
            TotalBudget = totalBudget,
            RemainingBudget = remainingBudget,
            BudgetUtilizationPercent = utilization,
            MonthOverMonthVelocity = velocity ?? 0m,
            AverageInvoiceAmount = averageInvoice,
            MonthlySpendTimeline = timelineJson,
            PendingSpendUpdated = pendingSpendUpdated
        };
    }

    /// <summary>Task 207: the parent's open (pending) invoices with their invoice date, or the fault that stopped the read (then
    /// <see cref="Rows"/> is null). Exactly one of the two is set.</summary>
    internal sealed record PendingRead(IReadOnlyList<Entity>? Rows, Exception? Fault);

    /// <summary>Task 207: one read of the open invoices (<see cref="FinanceBaseValues.ReadPendingInvoicesAsync"/>, the one pending definition), for
    /// Pending Spend and the timeline's pending series alike, so the two cannot disagree. A fault is returned, not thrown: pending is then left
    /// out of both (Pending Spend unchanged and logged by <see cref="WriteRollupAsync"/>; the timeline written without its pending series), and
    /// the counted rollup still updates, as before task 207. The caller's cancellation propagates.</summary>
    private async Task<PendingRead> ReadPendingForRollupAsync(string parentEntityName, Guid parentId, CancellationToken ct)
    {
        try
        {
            var rows = await FinanceBaseValues.ReadPendingInvoicesAsync(
                _dataverseService, parentEntityName, [parentId], ct, [Invoice_InvoiceDate], _logger).ConfigureAwait(false);
            return new PendingRead(rows, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return new PendingRead(null, ex);
        }
    }

    /// <summary>
    /// The stored timeline (<c>sprk_monthlyspendtimeline</c>): one row per month of <paramref name="countedBuckets"/>, in order, with
    /// <c>month</c> ("yyyy-MM") and <c>spend</c> (counted spend, unchanged, so readers of the old shape keep working), and since task 207
    /// (EB-D-280) <c>pending</c>: the <see cref="FinanceBaseValues.SpendAmount"/> of the open invoices whose invoice date falls in that month
    /// (an open invoice with no date, or a date outside the 12 months, is in Pending Spend but on no bar). With <paramref name="pendingRows"/>
    /// null (the pending read failed) the rows carry no <c>pending</c> key, so a reader shows spend alone rather than a pending of 0.
    /// Accrued spend is NOT stored here: it is entered by hand on the record and the control adds it at render time.
    /// </summary>
    internal static string BuildTimelineJson(SortedDictionary<string, decimal> countedBuckets, IReadOnlyCollection<Entity>? pendingRows)
    {
        if (pendingRows is null)
        {
            return JsonSerializer.Serialize(countedBuckets.Select(kvp => new { month = kvp.Key, spend = kvp.Value }));
        }

        var pendingBuckets = countedBuckets.Keys.ToDictionary(key => key, _ => 0m, StringComparer.Ordinal);
        foreach (var row in pendingRows)
        {
            if (row.GetAttributeValue<DateTime?>(Invoice_InvoiceDate) is { } date
                && date.ToString("yyyy-MM", CultureInfo.InvariantCulture) is var month
                && pendingBuckets.ContainsKey(month))
            {
                pendingBuckets[month] += FinanceBaseValues.SpendAmount(row);
            }
        }

        return JsonSerializer.Serialize(countedBuckets.Select(kvp => new { month = kvp.Key, spend = kvp.Value, pending = pendingBuckets[kvp.Key] }));
    }

    /// <summary>The figures the rollup derives from the parent's counted invoices alone (no budget).</summary>
    internal sealed record SpendFigures(
        decimal TotalSpend, decimal CurrentMonthSpend, decimal PriorMonthSpend, int InvoiceCount, SortedDictionary<string, decimal> MonthlyBuckets);

    /// <summary>
    /// Total, current-month, prior-month and 12-month timeline spend over <paramref name="invoices"/> (the counted invoices).
    /// D-130: every figure uses each invoice's <see cref="FinanceBaseValues.SpendAmount"/> (approved total, else billed total), so a
    /// reviewer's disallowance lowers the total, the month it belongs to, the velocity and the average alike. Internal so a test can
    /// run it without a live <c>ServiceClient</c>.
    /// </summary>
    internal static SpendFigures ComputeSpendFigures(IReadOnlyCollection<Entity> invoices, DateTime now)
    {
        var currentMonthKey = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var priorMonthKey = now.AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);

        decimal currentMonthSpend = 0m;
        decimal priorMonthSpend = 0m;

        // Monthly buckets for timeline (last 12 months)
        var monthlyBuckets = new SortedDictionary<string, decimal>();
        for (int i = 11; i >= 0; i--)
        {
            var key = now.AddMonths(-i).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            monthlyBuckets[key] = 0m;
        }

        foreach (var invoice in invoices)
        {
            var amount = FinanceBaseValues.SpendAmount(invoice);

            var invoiceDate = invoice.GetAttributeValue<DateTime?>(Invoice_InvoiceDate);
            if (invoiceDate.HasValue)
            {
                var monthKey = invoiceDate.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture);

                if (monthKey == currentMonthKey)
                    currentMonthSpend += amount;
                else if (monthKey == priorMonthKey)
                    priorMonthSpend += amount;

                if (monthlyBuckets.ContainsKey(monthKey))
                    monthlyBuckets[monthKey] += amount;
            }
        }

        return new SpendFigures(FinanceBaseValues.SumSpend(invoices), currentMonthSpend, priorMonthSpend, invoices.Count, monthlyBuckets);
    }

    /// <summary>
    /// Remaining budget, as the rollup stores it and the finance summary reports it (its variance): budget minus spend, or 0 when the parent
    /// has no Budget row, because no budget is recorded and that is not "over budget". Ebilling-r1 task 199 (EB-D-274, found by task 198's
    /// review): the rollup used to store -spend there. Budget rows that sum to 0 still give 0 - spend, so spend above them reads as over
    /// budget. ontology-r1 confirmed (2026-12-07) that no Signal or rule body reads the stored column.
    /// </summary>
    internal static decimal RemainingBudget(BudgetRead budget, decimal spend) => budget.Rows == 0 ? 0m : budget.Total - spend;

    /// <summary>
    /// Ebilling-r1 task 199 (EB-D-274): the one call site that refreshes the stored rollup of an invoice's parents after a server-side change
    /// to counted spend: after an approve that moved the invoice to Approved (<see cref="InvoiceApprovalService"/>), and after an Approved to
    /// Cancelled move (<see cref="InvoiceLifecycleService"/>). It reads the invoice's matter and project (app-only, like every read here) and
    /// recalculates each one that is set, through <see cref="RecalculateMatterAsync"/> and <see cref="RecalculateProjectAsync"/> (the same
    /// entry SignalReevaluationJob and the recalculate routes use; no second computation). It writes only the parent's rollup columns.
    /// <para>Best effort: the verb has already committed, so a fault is logged as a Warning with ids and the exception type only (ADR-015, no
    /// amounts) and goes no further. The form keeps its previous figures until the next recalculation. Both callers pass
    /// <see cref="CancellationToken.None"/> (their verb has committed); a cancellation of the token given here propagates.</para>
    /// </summary>
    public virtual async Task RefreshInvoiceParentsAsync(Guid invoiceId, CancellationToken ct)
    {
        Entity? invoice;
        try
        {
            invoice = await _dataverseService.RetrieveAsync(
                FinanceBaseValues.InvoiceEntity, invoiceId, [Invoice_Matter, Invoice_Project], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Invoice {InvoiceId}: its parents' finance rollup was not refreshed; the invoice could not be read ({ExceptionType})",
                invoiceId, ex.GetType().Name);
            return;
        }

        if (invoice is null)
        {
            _logger.LogWarning("Invoice {InvoiceId}: its parents' finance rollup was not refreshed; the invoice read returned nothing", invoiceId);
            return;
        }

        foreach (var (lookup, parentEntity) in new[] { (Invoice_Matter, "sprk_matter"), (Invoice_Project, "sprk_project") })
        {
            if (invoice.GetAttributeValue<EntityReference>(lookup) is not { } parent || parent.Id == Guid.Empty)
            {
                continue;
            }

            try
            {
                _ = parentEntity == "sprk_matter"
                    ? await RecalculateMatterAsync(parent.Id, ct).ConfigureAwait(false)
                    : await RecalculateProjectAsync(parent.Id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Invoice {InvoiceId}: the finance rollup of {Entity} {EntityId} was not refreshed ({ExceptionType}); it keeps its previous figures until the next recalculation",
                    invoiceId, parentEntity, parent.Id, ex.GetType().Name);
            }
        }
    }

    /// <summary>A parent's budget read: the sum of sprk_totalbudget and how many Budget rows it has (0: no budget is recorded).</summary>
    internal readonly record struct BudgetRead(decimal Total, int Rows);

    /// <summary>
    /// The budget read with its row count. Internal: the finance summary reads its budget here (task 198); the row count tells "no budget
    /// recorded" (variance 0, review round 1 F1) apart from budgets that sum to 0.
    /// </summary>
    internal static async Task<BudgetRead> QueryBudgetAsync(
        IGenericEntityService entities,
        Guid parentId,
        string lookupField,
        CancellationToken ct)
    {
        var query = new QueryExpression(BudgetEntity)
        {
            ColumnSet = new ColumnSet(Budget_TotalBudget),
            Criteria = new FilterExpression()
        };
        query.Criteria.AddCondition(lookupField, ConditionOperator.Equal, parentId);

        var results = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return new BudgetRead(FinanceBaseValues.SumMoney(results.Entities, Budget_TotalBudget), results.Entities.Count);
    }
}
