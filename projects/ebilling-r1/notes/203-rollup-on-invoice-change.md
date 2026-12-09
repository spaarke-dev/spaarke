# Task 203: automatic finance roll-up after invoice changes

Owner go 2026-12-09 ("Yes, fix it here"), after the task 200 UI check showed stale Financials figures on dev.

## 1. Finding (2026-12-09, dev read)

- The stored matter and project figures are written only by FinanceRollupService:
  - the manual recalculate route (the Financials Refresh button, a subgrid row-count change);
  - SignalReevaluationJob, when it raises a finance Threshold Signal;
  - task 199's inline RefreshInvoiceParentsAsync after an approve and after Approved to Cancelled (EB-D-274, PR #3906, merged 3b22ef8c0d on 2026-12-08).
- Four dev invoices count as spend, and all four have their approve Decision Record (writer identity):
  - LITG-153116: two Approved (3,849.30 and 28,784.99), approved 2026-12-01 and 2026-12-02;
  - PAT-792345: one Sent to AP;
  - COM-2026-0137: one Sent to AP.
- LITG-153116 and COM-2026-0137 store 0 spend and 0 invoices. Their roll-up ran before the approvals, and the approvals predate task 199.
- Most other dev matters were never calculated at all: their nine fields are null.
- Remaining gaps after 199 (what 203 closes):
  - an adjustment on an Approved invoice changes its approved total, so counted spend changes with no refresh;
  - Pending Spend changes on accept, reject, return, supersede and line decisions;
  - export and pay change nothing today but are covered for free.

## 2. Change (commit 3e9d916a6a, branch fix/ebilling-rollup-on-invoice-change, worktree C:\wt203)

- New queued job InvoiceParentRollupJobHandler (JobType InvoiceParentRollup, key invoice-rollup-{id:N}-{change}).
  - It reads the invoice's current matter and project and calls FinanceRollupService for each one that is set.
  - Not found completes with success; flag off does nothing; an invalid payload is poisoned; a fault is retryable.
- New helper InvoiceChangeJobs.TryEnqueueAsync. It queues the re-index and the roll-up independently, and all nine former TryEnqueueAsync callers use it.
- The acceptance step also queues the roll-up (best effort); the index fault semantics are unchanged.
- Task 199's inline refresh stays, so the figures change at once after an approve. The queued job repeats the work, which is harmless because the roll-up is idempotent and writes nothing when the values are unchanged.
- No parent change after create on any producer path (escalation trigger checked: producers only read the lookups).

## 3. Known limits

- Two changes on one matter processed at once: last writer wins (the same limit as 199 #5). The next change or Refresh corrects it.
- Editing a budget amount still needs Refresh; only adding or removing a budget row refreshes the figures automatically.
- Existing stale dev data is not recalculated by the deploy. A one-time recalculation per matter or project (or Refresh on each record) is needed.

## 4. Tests

- Implementer run: filtered producer group 3267/0; handler and helper 59/0; ArchTests filter `GateCombinationConstructibility|WorkloadPlacement|JobQueue|InboundIngestionDedupe|Finance|Handler` 244/0.

## 5. Publish-size delta (root §10 item 4)

Fresh worktrees: master C:\wt203m at origin/master 9c5d97d638, branch C:\wt203 at 3e9d916a6a. `dotnet publish -c Release` to C:\p203m / C:\p203b, zipped with `Compress-Archive`.

- Files: 186 on both sides.
- Uncompressed: master 146,681,223 bytes, branch 146,689,975 bytes, **+8,752 bytes**.
- Zipped: master 44,267,506 bytes (42.22 MB), branch 44,270,994 bytes, **+3,488 bytes**.

No package, no endpoint. Far under the 55 MB review line.
