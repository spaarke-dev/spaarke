# Task 198: the finance summary reads counted spend (ISS-063, #3832, EB-D-273)

Branch `fix/ebilling-finance-summary`, cut from `origin/fix/ebilling-fix-r1` at `b8e8c83389` (PR #3848, task 197).

## The problem

`FinanceSummaryService` built a matter's summary from the latest `sprk_spendsnapshot` ToDate row and from `sprk_spendsignal`. Nothing
writes either table (task 197 retired the job). So `GET /api/finance/matters/{id}/summary`, the Copilot tool `spaarke_get_matter_finance`
and `MatterSummaryWorkflow` reported "no financial data" for matters with approved invoices.

## Source of each `FinanceSummaryDto` field

| Field | Source after task 198 | Same as |
|---|---|---|
| `MatterId` | The request | unchanged |
| `CurrentSpend` | `FinanceBaseValues.ReadCountedInvoicesAsync` (D-103 statuses Approved / Sent to AP / Paid, AND the writer's approve Decision Record under the approval's own key, EB-D-208 / 165b-4), summed by `FinanceRollupService.ComputeSpendFigures` (D-130 amount rule per row) | The rollup's `sprk_totalspendtodate`, the evaluator, the finance tool |
| `Budget` | `FinanceRollupService.QueryBudgetTotalAsync` (sum of the matter's `sprk_budget.sprk_totalbudget`) | The rollup's `sprk_totalbudget` |
| `BudgetVariance` | `Budget - CurrentSpend` | The rollup's `sprk_remainingbudget` |
| `VelocityPct` | `FinanceBaseValues.VelocityPercent` over `ComputeSpendFigures`' current and prior month (invoice date, the summary's clock) | The rollup's formula. Null when the prior month has no counted spend (the DTO field is nullable; the rollup stores 0 for that case) |
| `ActiveSignals` | Always empty (see below) | n/a |
| `RecentInvoices` | Last 5 invoices of the matter, any status, by invoice date (unchanged query; now through `IGenericEntityService`) | unchanged |
| `GeneratedAt` | `TimeProvider` (injected) | unchanged meaning |

No code reads `sprk_spendsnapshot` or `sprk_spendsignal` after this change (the ArchTest fact below checks the summary; a repo grep finds only
table-name lists in access and lineage code, which read no rows for the summary).

## The no-data shape

`GetSummaryAsync` returns null (route 404, tool `finance.summary.not_found`, workflow section unavailable) when the matter has **no counted
invoice**. A budget alone is not a finance position: the Copilot tool's model-visible description says so ("until then the answer is not
found, even when the matter has a budget"), so returning a budget-only summary would change a contract visible to Copilot (escalation
trigger 1). This satisfies the acceptance criterion (nothing counted and no budget: no data). The owner may want budget-only matters to
return a summary; that needs the tool description changed too.

With no counted invoice the budget and recent-invoice reads are skipped (as the old code skipped them without a snapshot).

## Fail closed

Counted invoices with no usable writer identity (WhoAmI fault, setting absent, empty id) make counted spend unknown: the shared reader logs a
Warning and throws, so the summary throws (route 500, tool `finance.summary.unavailable`, workflow section unavailable). It never reports "no
financial data" because spend is unknown. Any read fault does the same.

## ActiveSignals: escalation (trigger 2)

Searched for an existing read that returns a matter's active spend, budget or utilization Threshold Signals (the ontology `sprk_signal` rows
`SignalReevaluationJob` raises, D-230):

- `SignalReadService` is the caller's worklist read (Decide / Do lanes, grouped by core record, as the caller). It has no "this matter's
  finance Threshold Signals" query.
- `SignalReevaluationJob.ReadPolicySignalsAsync` reads one policy's Signals by dedupe-key prefix (optionally one subject), app-only, for the
  evaluator's planner. It needs a policy code and returns lifecycle state, not type / severity / message.
- `SignalClosureService` reads open Signals by policy for closes and previews.
- `DecisionCommitService`, `DecisionRecordWriter`, `StoredSignalSetCheck`, `SignalEpisodeLifecycle` read Signals by id or by invoice subject.

None exists for this purpose, so no read was added. The summary returns an empty list. This changes nothing observable: the old
`sprk_spendsignal` read kept only rows from the last 30 days, and that table has had no writer since before 2026-10-03.

Options for the owner and ontology-r1:

1. **Empty list (implemented).** Keep the contract; `ActiveSignals` stays empty until option 2 lands. Copilot and the workflow never see a
   spend signal. The tool description still names spend signals; it could say "none at present".
2. **New read of the matter's open finance Threshold Signals.** Read `sprk_signal` Open/Acknowledged rows whose core record is the matter and
   whose policy is a base-derived finance Threshold (spend, budget or utilization column), and map lane/severity/sentence to `SpendSignalDto`.
   Needs: a decision on identity (Signals are row-secured; the worklist reads them as the caller), on the type mapping (the DTO's
   BudgetExceeded / BudgetWarning / VelocitySpike do not name Threshold policies), and ontology-r1's review. Estimated half a day.
3. **Drop `ActiveSignals` from the tool and workflow projection.** A contract change visible to Copilot (trigger 1); not recommended now.

Recommendation: 1 now, 2 as a follow-up if Copilot users need signals in the finance answer.

## Cache (ADR-009)

Redis cache and TTL kept. Key version bumped 1 to 2, so a summary cached from the snapshot read is not served after deploy. Invalidation:
TTL only. The summary reads base rows, not the rollup's stored columns, so a rollup write does not change what it computes; the rollup
path therefore does not invalidate it (and `SignalReevaluationJob` has no tenant claim to key an invalidation with). An approval or a budget
edit shows within the TTL (default 5 minutes).

## Logs (ADR-015)

The summary logs the matter id and counts (counted invoices, signals, recent invoices). The route's success line in
`FinanceEndpoints.GetFinanceSummary` logged `CurrentSpend` (with `:C`); it now logs ids and counts only, since the summary now carries real
spend. Contract test `Summary_Reader_Gets200_AndNoLogLineCarriesTheSpend` pins it.

Five more log sites wrote spend amounts: `FinanceRollupEndpoints.cs` (TotalSpend, utilization), `FinanceRollupService.cs` (TotalSpend, Budget,
utilization) and `FinancialCalculationToolHandler.cs` (TotalSpend, Budget, RemainingBudget; TotalSpend; BudgetAmount). Found in passing; fixed in
scope. They now log entity ids, invoice counts, budget-record counts and duration only. ArchTest `NoFinanceLogTemplate_NamesASpendAmount` fails on
any `{TotalSpend`, `{Budget:C`, `{BudgetAmount`, `{RemainingBudget` or `{CurrentSpend` placeholder in `Services/Finance/**` and `Api/Finance/**`
(non-comment lines); it fired on the three old files and passes on the fix; a control test proves it fires and stays quiet.

## Tests

| Test | Case |
|---|---|
| `Issue3832_FinanceSummaryCountedSpendTests.GetSummary_MatterWithCountedInvoices_ReturnsTheRollupsSpendBudgetVarianceAndVelocity` | Must-fire: spend, budget and variance equal the REAL rollup's response on the same fixture; velocity equals the rollup's formula over the shared reader's rows at the same instant (37.5); no snapshot or spend-signal read |
| `..._InReviewHeldAndUnrecordedInvoices_AreNotCounted` | Negative: In Review (not held), In Review held, Approved without approve record are not counted |
| `..._NothingCountedAndNoBudget_ReturnsNoData` | Negative: no-data shape (null) |
| `..._CountedInvoicesAndNoWriterIdentity_ThrowsInsteadOfReportingNoData` | Beyond the named cases: unknown spend must never read as "no financial data" (fail closed) |
| `FinanceSummaryLogTests` (updated seam and constructor) | No log line carries spend, budget or variance |
| `FinanceEndpointsAuthorizationContractTests.Summary_Reader_Gets200_AndNoLogLineCarriesTheSpend` | The route's log carries no spend |
| ArchTest `TheFinanceSummary_UsesTheSharedCountedReader_AndReadsNoSnapshot` | The summary calls the shared reader and the rollup's figures, keeps no copy of the status set / formula / held predicate, and names neither retired table |

Fail-before: the four regression tests and the log test were run against the old service logic (with only the new constructor added so they
compile): the three named cases and the log test fail (the old code reads the snapshot through the `ServiceClient` unwrap); the writer-fault
test passes there too, for an unrelated reason (the unwrap also throws `InvalidOperationException`). The route log test fails against the old
`FinanceEndpoints.cs`. The ArchTest fact fails against the old summary file.

Consumer tests unchanged and passing: `GetMatterFinanceTool*`, `MatterSummaryWorkflow*`, `MatterFinanceReadSharedMethodTests`,
`MatterSummaryFinanceAuthorizationTests`, `FinanceEndpointsAuthorizationContractTests` (one test added, none changed).

## Publish delta

Release publish, uncompressed, against the base commit `b8e8c83389`: total 146,114,067 to 146,107,811 bytes (-6,256); `Sprk.Bff.Api.dll`
31,319,552 to 31,313,920 (-5,632). Same file set; no package, endpoint or DI registration added (the summary's constructor takes
`BillingDecisionRecorder` and `TimeProvider`, both already registered).
