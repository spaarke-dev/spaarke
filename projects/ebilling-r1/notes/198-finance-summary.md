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
| `Budget` | `FinanceRollupService.QueryBudgetAsync` (sum of the matter's `sprk_budget.sprk_totalbudget`, with the row count) | The rollup's `sprk_totalbudget` |
| `BudgetVariance` | `Budget - CurrentSpend`; 0 when the matter has no Budget row (review round 1 F1) | The rollup's `sprk_remainingbudget`, except with no Budget row (the rollup stores `-spend`) |
| `VelocityPct` | `FinanceBaseValues.VelocityPercent` over `ComputeSpendFigures`' current and prior month (invoice date, the summary's clock), rounded with `FinanceBaseValues.AsStoredPercent` (2 places, as the column holds it; review round 1) | The rollup's formula. Null when the prior month has no counted spend (the DTO field is nullable; the rollup stores 0 for that case) |
| `ActiveSignals` | Always empty (see below) | n/a |
| `RecentInvoices` | Last 5 invoices of the matter, any status, by invoice date (unchanged query; now through `IGenericEntityService`) | unchanged |
| `GeneratedAt` | `TimeProvider` (injected) | unchanged meaning |

No code reads `sprk_spendsnapshot` or `sprk_spendsignal` after this change (the ArchTest fact below checks the summary; a repo grep finds only
table-name lists in access and lineage code, which read no rows for the summary).

## The no-data shape

Superseded by the owner decision of 2026-12-07 (EB-D-275, below). `GetSummaryAsync` returns null (route 404, tool
`finance.summary.not_found`, workflow section unavailable) when the matter has **neither a counted invoice nor a Budget row**. A matter
with a budget and no counted invoice gets a summary with spend 0. (Until 2026-12-07 a budget alone returned null, as the tool's description
then said.)

The counted-invoice and budget reads always run; the recent-invoice read is skipped when both are empty.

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
scope. They now log entity ids, invoice counts, budget-record counts and duration only. ArchTest `NoFinanceLogTemplate_NamesASpendAmount` (widened
in review round 1, below) fails on any money placeholder in a logger call in `Services/Finance/**` and `Api/Finance/**`; it fired on the three
old files and passes on the fix; a control test proves it fires and stays quiet.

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

After review round 1, against a fresh `origin/master` build (`f65b053081`, published from a `git archive` copy): total 146,225,219 to
146,110,219 bytes (-115,000); `Sprk.Bff.Api.dll` 31,394,304 to 31,315,968 (-78,336); same file set. The branch is 67 commits behind master
(merge base `54aee809e4`), so most of that difference is master work not on this branch, not task 198. Task 198's own change stays small: no
package, endpoint or DI registration was added in round 1 either (one `internal` method and record struct on `FinanceRollupService`).

## Review round 1 (Opus adversarial review)

| Finding | Fix | Commit |
|---|---|---|
| F1: a matter with counted spend and no Budget row reported `BudgetVariance = -spend`, which the Copilot tool reads as "over budget" (its "no budget" branch needs Budget 0 and variance 0, and the tool comment wrongly said the service gave that) | `FinanceRollupService.QueryBudgetAsync` returns the sum and the Budget row count; the summary reports variance 0 when the count is 0 (`QueryBudgetTotalAsync` is now a private wrapper the rollup uses). Must-fire `GetSummary_CountedSpendAndNoBudgetRow_ReportsNoBudget_AndTheToolSaysSo` drives the real service into `GetMatterFinanceTool.BuildText` ("No budget is recorded for this matter."); `GetSummary_SpendAboveTheBudget_TheToolSaysOverBudget` covers the other side. Comments in the tool and `GetMatterFinanceToolContractTests` corrected | `407787240c` |
| F2: the log guard matched five fixed placeholder spellings; `InvoiceTotalsService` logged `{Billed}` and `{LinesTotal}` (invoice amounts) | The warning now logs the invoice id and line count only. The scan reads every `.Log*(`/`.Log(` call in scope across lines, with the file's string constants it names, and fails on a placeholder whose name contains Spend, Amount, Budget, Total, Billed, Variance, Utilization or Velocity (any case) unless it ends in Count, Id, Ms or Mb. Control: must-fire `{TotalSpend:C}`, `{Budget}`, `{Spend:C}`, `{Billed}`, `{PendingSpend}`, `{BudgetVariance}` (via a const template); must-not-fire `{InvoiceCount}`, `{BudgetCount}`, `{BudgetId}`, `{BudgetMb}`, comments, `{{escaped}}` braces, interpolated non-log strings. Run against the old `InvoiceTotalsService`: fired with exactly `{Billed}` and `{LinesTotal}`; no other hit in scope | `e829c89660` |
| Velocity returned unrounded (up to 28 places) | Rounded with `FinanceBaseValues.AsStoredPercent`, as the rollup's column holds it; `GetSummary_Velocity_IsRoundedAsTheRollupStoresIt` (400 vs 300: 33.33) | `407787240c` |
| No pin for budget-only and In Review-only | `GetSummary_BudgetOnly_ReturnsNoData`, `GetSummary_InReviewOnly_ReturnsNoData` (pins of the current rule; they pass before and after) | `407787240c` |
| Tool description said "first spend (an invoice)" | Now "its first approved invoice"; nothing else in the description changed | `407787240c` |
| The summary route's catch logged an Error, with the exception, for a cancelled request | `catch (Exception ex) when (!cancellationToken.IsCancellationRequested)`, logging the exception type only (as the MCP tool, ADR-015); a real failure still answers 500. `Summary_CallerCancels_LogsNoError` | `6e8f71e93b` |
| Docs: cache key and velocity text were wrong | `FinanceSummaryService` remarks and the architecture doc give the real key `tenant:{tenantId}:finance-summary:{matterId}:v2` (Redis adds its instance prefix); the doc says the rollup stores `velocity ?? 0` (0 when prior = 0) while the summary returns null, and that the summary's variance is 0 with no Budget row | docs commit |

Fail-before for round 1: with the variance, velocity and catch lines put back as they were, the no-budget test, the velocity test and the
cancel test fail; the other eight in the set pass. The widened scan failed on the unchanged `InvoiceTotalsService`.

Known limits (K, not fixed):

- **K1, 5-minute TTL.** The summary is cached for `FinanceSummaryCacheTtlMinutes` (default 5) with no invalidation, so an approval or a
  budget edit can take up to 5 minutes to show. Accepted: the rollup's stored columns have the same kind of lag, and no caller has a tenant
  claim and a trigger to invalidate on (see Cache).
- **K2, fail closed when the writer identity is missing.** Counted invoices with no usable writer identity make the summary throw (route 500,
  tool unavailable) rather than return a figure. Deliberate (EB-D-208): unknown spend must never read as "no financial data" or as a smaller
  figure. A misconfigured writer setting shows as the shared reader's Warning naming the setting.

## Re-check of fix round 1 (Sonnet, scoped): PASS

No F-class finding. Known limits (none reachable in today's code; a full scan of the 1087 logger calls in scope found no money-named placeholder beyond the allowed counts):

- K1: the allow-list suffix match is case-insensitive, so names such as `{AmountPaid}` or `{BudgetDiscount}` would pass (they end in "id" / "count").
- K2: the money-word list lacks Rate, Fee, Cost, Price, Balance, Remaining, Expense and Paid; member-access placeholders, `{@Obj}` destructuring and template constants in another file are not resolved.
- K3: the scan covers `Services/Finance` and `Api/Finance` only (not `Api/Mcp/LegalOperations/Finance`, the Signal evaluator or the AI tools; a spot grep found no money placeholder there).
- K4: Budget rows that sum to 0 with spend above 0 read as over budget (intended; whether `sprk_totalbudget` can be 0 in practice is unchecked).
## Owner decisions 2026-12-07 (EB-D-275)

**A. Velocity: keep the rounded figure, label it month to date.** The owner: "yes velocity is good". `VelocityPct` keeps its name and type
and the `AsStoredPercent` rounding. Labels:

- `GetMatterFinanceTool` text line: `Spend velocity (this month so far vs last month): X%` (was `Spend velocity: X% month over month`), and
  its description: "the spend velocity (this month so far vs last month)".
- `FinanceSummaryDto.VelocityPct` XML doc: month to date, this month so far against the whole of last month; it reads low early in a month.
- `MatterSummaryWorkflow`: no change. Its finance facts are numbers (`velocityPct` in the narrator's JSON operand) with no text describing
  velocity. The narrator's prompt (`infra/dataverse/actions/sum-matter-narrate-v1.prompt.json`, hot-editable in Dataverse) names the field
  in its input shape but does not explain it; labelling it there is a prompt change and a deploy, not done here (reported).
- Architecture doc velocity line says month to date.

**B. Budget-only matters get a summary.** The owner: "better to show budget and $0 spend".

- A matter with a Budget row and no counted invoice (none, or only In Review, held, or Approved without its approve record) returns spend 0,
  Budget = the sum, BudgetVariance = Budget, velocity null, no active signals.
- Neither a Budget row nor a counted invoice: null (no data), unchanged.
- Recent invoices: the summary's one rule, the matter's last 5 invoices of any status (the rule for every summary since before task 198). A
  budget-only matter with no invoice lists none; a matter with a budget and only uncounted invoices lists them (pinned by
  `GetSummary_BudgetAndOnlyUncountedInvoices_ReturnsZeroSpend`; reported to the coordinator in case "none" was meant).
- Tool: description says "There is no data until the matter has a budget or an approved invoice; until then the answer is not found. A
  matter with a budget and no approved invoice has current spend 0." The not-found text says "No financial data exists for this matter:
  there is no data until the matter has a budget or an approved invoice." The budget-only text reads "Current spend: 0.00 of budget N" and
  "Budget variance: N (under budget)", with no velocity line.
- `MatterSummaryWorkflow` handles it unchanged: the section is available with `currentSpend` 0, the budget and the variance, and no
  `velocityPct` (nulls are omitted); `BuildFinance_ZeroSpendBudgetOnlySummary_IsAvailableWithZeroSpendAndNoVelocity` pins it.
- Edge left as is: Budget rows that sum to exactly 0 and no counted invoice give Budget 0 and variance 0, which the tool reads as "No budget
  is recorded". Not changed (no owner decision; a zero budget is rare).

Tests: `GetSummary_BudgetOnly_ReturnsNoData` became `GetSummary_BudgetOnly_ReturnsZeroSpendAndTheWholeBudget`; `GetSummary_InReviewOnly_ReturnsNoData`
became `GetSummary_InReviewOnlyAndNoBudget_ReturnsNoData` (still null) plus `GetSummary_BudgetAndOnlyUncountedInvoices_ReturnsZeroSpend` (with a
budget: spend 0); `GetSummary_NothingCountedAndNoBudget_ReturnsNoData` kept; `GetSummary_Velocity_TheToolLabelsItMonthToDate` added. Against
the round 1 service and tool, the budget-only, budget-and-uncounted and velocity-label tests fail; the rest pass. The workflow test passes
before and after (the workflow needed no change).

`ActiveSignals` and its tool text were left for a separate decision (EB-D-277, below).

## Owner decision 2026-12-07 (EB-D-277): spend alerts are not available here

The owner chose "not available" for spend and budget alerts in task 198. Task 201 will add a real read of a matter's open finance Threshold
Signals (option 2 under "ActiveSignals: escalation" above). Until then:

- `FinanceSummaryService` keeps `ActiveSignals` as an empty list; the DTO shape and the REST body are unchanged.
- `GetMatterFinanceTool`:
  - The description no longer promises "the active spend signals (budget exceeded, budget warning, velocity spike)"; it says "Spend and
    budget alerts are not included in this answer."
  - The text line "Active spend signals: N" becomes "Spend and budget alerts: not available here." whenever the list is empty (always,
    today). A non-empty list keeps the existing "Active spend signals: N" line, so task 201 needs no text change to start listing.
  - `structuredContent.activeSignals` stays as it is (an empty array).
- `MatterSummaryWorkflow.BuildFinance` passed the empty list to the narrator as `"activeSignals": []`, which a model reads as "no alerts". It
  now passes nothing (null, omitted from the operand) when the list is empty, so the narrator says nothing about alerts. A non-empty list
  is passed as before.

Tests: `GetSummary_OverBudgetWithNoSignalRead_NeverSaysZeroAlerts` (real service, over budget: the tool says alerts are not available and
never "0"; the workflow passes no alert list); `BuildFinance_OverBudgetWithNoSignals_PassesNoAlertListToTheNarrator`; the zero-spend
workflow test also checks no `activeSignals`; the tool's tools/list test pins the description; the budget-sentence theory (empty list, incl.
the over-budget row) pins "not available here"; the 300-signal contract test pins that a non-empty list keeps "Active spend signals: 300".
Against the round 2 tool and workflow, 8 of these fail (the 300-signal pin passes there too).

Round 4 (velocity basis): `MatterSummaryWorkflow` now passes `velocityBasis` ("this month so far compared with all of last month; low early in a month") beside `velocityPct`, exactly when `velocityPct` is present, because task 198 made the narrator receive a velocity for the first time and its prompt (`sum-matter-narrate-v1.prompt.json`, not edited) does not explain it; pinned by `BuildFinance_VelocityBasis_TravelsExactlyWithVelocity`.

## Re-check of rounds 2-4 (Sonnet, scoped): PASS

- F2 fixed in the next commit: stale "owner decision pending" comments (FinanceModule.cs, FinanceSummaryService.cs) and the summary route description now say EB-D-275 / EB-D-277.
- K: a budget-only summary is cached for the 5-minute TTL, so the first approval on that matter shows up to 5 minutes late (the existing TTL limit, now on a new transition; InvalidateSummaryAsync has no caller).
- K: budget rows summing to exactly 0 with no counted invoice read as "No budget is recorded".
- K: structuredContent keeps `activeSignals: []` (REST parity) while the text says alerts are not available; task 201 fills it.
- K: a no-data matter now costs two reads per call (invoices and budget; null is never cached); a budget-read fault there is a 500/unavailable instead of a 404 (fail closed, K2).
- K: the Dataverse-hosted narrator prompt's `inputShape` does not list `velocityBasis` (unvalidated metadata); add it on the next prompt edit.