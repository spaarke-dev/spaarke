# Task 199 — finance roll-up refresh on approve and cancel (EB-D-274)

Branch `fix/ebilling-rollup-refresh` (worktree `C:\wtfix3`), from master 935a483025.

## 1. Problem

The stored matter and project finance fields (`sprk_totalspendtodate`, `sprk_remainingbudget`, the timeline and so on) were written only when something asked for a recalculation: the subgrid web resource, the finance rollup routes and `SignalReevaluationJob`. An approve makes an invoice count (D-103 status plus the approve record, EB-D-208), but nothing refreshed the parent, so the matter form showed the old spend until a later recalculation. The rollup also stored `budget - spend` as Remaining Budget when the parent had no Budget row, so a matter with spend and no budget read as over budget by its whole spend.

## 2. Where counted spend changes on the server

| Move (`InvoiceLifecycleService.IsAllowed`) | Counted before → after | Refresh |
|---|---|---|
| In Review → Approved (approve, `InvoiceApprovalService.ApproveAsync`) | no → yes, once the approve record exists | **Yes**: after the locks are released, on an `Approved` or `Incomplete` answer |
| Approved → Sent to AP (`ApExportService`) | yes → yes | No (no change) |
| Sent to AP → Paid (`ApExportEndpoints`) | yes → yes | No |
| Approved → Cancelled | yes → no | **Yes**: in `TransitionAsync`, after the status write |
| In Review → Rejected / Returned to Firm / Cancelled | no → no | No |

No server code moves an invoice from Approved to Cancelled today; the lifecycle hook covers that move for when a caller exists (the matrix allows it), so it cannot silently leave stale figures.

Approve answers: `Approved` and `Incomplete` refresh. `Incomplete` means the status moved and a later step did not finish, possibly after the approve record, so the invoice may already count; the recalculation reads what is stored, so a refresh before the record changes nothing. `AlreadyApproved`, `Conflict`, `Forbidden`, `InvalidRequest`, `Unavailable` and `Failed` do not (nothing moved, or the earlier call refreshed). (Review round: Incomplete was first excluded; the reviewer showed an Incomplete at the signals or link step already counts.)

## 3. Shape

- `FinanceRollupService.RefreshInvoiceParentsAsync(invoiceId, ct)` reads the invoice's matter and project lookups (app identity) and calls the existing `RecalculateMatterAsync` / `RecalculateProjectAsync`. No second roll-up computation.
- Best effort: an invoice read fault or a recalculation fault logs a Warning with ids and the exception type only (ADR-015: never the message, which may carry an amount) and returns; the other parent is still refreshed. The caller's own cancellation propagates.
- Approve: `InvoiceApprovalService`'s public constructor takes `FinanceRollupService` and passes its refresh as a delegate (the internal test constructor takes the delegate, default no-op). The call runs after the locks are released, so a slow recalculation does not hold the invoice lock, and on `CancellationToken.None`: the verb has committed, so a client that leaves during the refresh must still get the answer (the endpoint then enqueues the approve's adjustment notice; with the request token it threw and the notice was lost for good).
- Cancel: `InvoiceLifecycleService` takes an optional `FinanceRollupService` (DI supplies it) and calls the refresh after `UpdateRecordFieldsIfUnchangedAsync` and the index enqueue, so the recalculation reads the new status; also on `CancellationToken.None`.
- `FinanceRollupService.RemainingBudget(budget, spend)`: 0 with no Budget row; otherwise `total - spend` (a Budget row summing to 0 still reads `-spend`). `FinanceSummaryService` and the `FinancialCalculation` AI tool use the same function, so the three figures stay equal (the tool still gave `-spend`; found by the review).
- DI: the lifecycle service now resolves `FinanceRollupService` (and so `IDataverseService` and `DecisionRecordWriter`). The production host registers all of them; the unit DI test registers doubles for the two that live outside `AddFinanceModule`.

## 4. Component justification (root §11)

`RefreshInvoiceParentsAsync` (new public virtual method on an existing service):
1. **Existing**: `FinanceRollupService.RecalculateMatterAsync` / `RecalculateProjectAsync` (CAPABILITY-INDEX finance roll-up row); they take a parent id, not an invoice.
2. **Extension**: it is an extension of that service: a thin invoice→parents step over the existing entries, shared by the two callers so they cannot drift.
3. **Cost of doing nothing**: after an approve the matter and project forms keep the pre-approve spend and remaining budget until something else recalculates (ISS EB-D-274).

`InvoiceLifecycleService.RefreshInvoiceParents` (internal init property, the test seam for the same call): without it the Approved→Cancelled ordering (refresh after the status write, ontology-r1 point c) cannot be tested without a Dataverse double of the whole roll-up.

DEF-064 guard: `FinanceRollupService` now names `sprk_invoice` and the matter / project lookups, so `WriteRollupAsync` went on the guard's Reviewed list under criterion (a): it writes only the roll-up figures on the matter or project row itself, never a family row's core lookups.

## 5. ontology-r1 review points

- (a) best effort, ids-only logs, never fails the commit; runs after the record: §3, tests `Approve_RefreshFaults_AnswerUnchanged`, `Approve_Approved_RefreshesOnce_AfterTheRecord`, `Helper_RecalculationFaults_WarnsWithIdsOnly_AndGoesOn`.
- (b) reuse the Recalculate entry: §3; helper tests stub the two entries and verify each is called once.
- (c) the cancel refresh sees the new status: `Lifecycle_ApprovedToCancelled_RefreshesAfterTheStatusWrite` (order list: status write, then refresh).
- (d) no writes to `sprk_signal` or `sprk_decisionrecord`: the refresh calls the Recalculate entries only; no Signal or rule body reads `sprk_remainingbudget` (ontology-r1 confirmed).

## 6. Verification

- Unit filter `Services.Finance`: 5,474 pass. DI / Finance API / options / Signals filter: 4,793 pass. Broader Finance filter (incl. auth integration in the unit project): 9,807 pass, 4 skipped.
- After the review round (ac8167b05e): `Services.Finance | Infrastructure.DI | Api.Finance | Services.Signals`: 10,100 pass. ArchTests (the filter above plus Adr032 and Log): 310 pass.
- ArchTests filter (Finance, FinanceBaseValuesSingleDefinition, RecalculateServicesCallerFree, InvoiceFamilyCoreLookupWriterGuard, RouteAuthorization, Signal, DecisionRecord): 195 pass.
- Build: 0 warnings.
- Publish delta: see §7.

## 7. Publish delta

2026-12-07, fresh `origin/master` 5c9251ccb9 in a throwaway worktree (removed with `Remove-WorktreeSafe.ps1`) against the branch, both `dotnet publish -c Release` (framework-dependent, PDBs included), then `Compress-Archive -CompressionLevel Optimal`:

- Uncompressed: master 146,248,859 bytes, branch 146,251,375 bytes, **+2,516 bytes**, 186 files on both sides.
- Zipped: master 44,128,107 bytes (42.08 MB), branch 44,129,801 bytes, **+1,694 bytes**.

No package, file or endpoint added. The branch forks from master 935a483025, older than the measured base, so the figure also nets out master's later commits; both sides have the same 186 files. Far under the 55 MB review line.

## 8. Adversarial review (one Opus pass) and triage

| # | Finding | Class | Outcome |
|---|---|---|---|
| 1 | Refresh on the request token after the commit: a client leaving turned Approved into an exception, so the adjustment notice was never enqueued | F1 | Fixed: both callers pass `CancellationToken.None`; test asserts the token cannot be cancelled |
| 2 | `FinancialCalculationToolHandler` still gave `-spend` with no Budget row | F2 | Fixed: shared `RemainingBudget`; theory test (no row → 0, row → budget - spend) |
| 3 | No production caller cancels an Approved invoice; a future cancel verb would refresh under its own locks | K2 | Recorded in the lifecycle comment; a future verb may refresh after its locks, as approve does |
| 4 | Incomplete at the signals or link step already counts and refreshed nothing | F (in scope) | Fixed: Incomplete refreshes |
| 5 | Two overlapping approvals on one matter: last-writer-wins can drop one invoice until the next recalculation | K1 | Known limit; the next approve, Recalculate or Signal re-evaluation corrects it |
| 6 | Lifecycle and approval wiring not pinned | F2 / K2 | Lifecycle: DI test asserts `RefreshInvoiceParents` is set. Approval: the public constructor requires a non-null rollup and passes its method; constructing the full service in a test needs the whole approval graph, so not pinned (K2) |
| 7 | Lock release and AlreadyApproved not tested | F2 | Fixed: locks-released and AlreadyApproved tests |
| 8 | A null invoice read would throw out of a committed approve | K3 → fixed | Null guard with a Warning |
| 9 | Pending Spend failure logged the exception (message may echo an amount; ADR-015), now on every approve | F (found in passing) | Fixed: exception type only |
| 10 | Remaining 0 cannot tell "no budget" from "fully spent" (Invoice Review Context tab shows $0 / $0 / 0%) | K4 | Product choice (task 198 F1, EB-D-275); no other reader of `sprk_remainingbudget` |
| 11 | DI comment did not list the new callers | F2 | Fixed |

## 9. ontology-r1 review

PASS 2026-12-07 on ac8167b05e (a–d OK; known limits accepted). Nit N1 (guard the refresh at both call sites, since it is a delegate) applied in 9061901dc1 with two tests; unit 8,848 pass, ArchTests 320 pass.
