# Task 029 — Phase 2 close-out (2026-12-11)

Branch `claude/ths-029` from master 6d4215e498 (contains every Phase 2 merge; the last conversion merge is 5193d8d8f9, #4153).

## Steps

1. All Phase 2 conversion PRs merged: #4134, #4136, #4135, #4139, #4141, #4158 (023 follow-up), #4153. Master Tier 2 run on
   5193d8d8f9: 48886067717 (success; api-office 6.4 min). No nightly has run since the first Phase 2 merge (latest 48725075625,
   06:01Z).
2. Conflict check on `ci-tier2-advisory.yml`, `nightly-health.yml`, `host-budget.json`: only #909 (dependabot, both workflows)
   and #894 (old draft, ci-tier2-advisory.yml) touch them, the same two as at 019; neither touches the `api-office` matrix entry.
3. `host-budget.json`: rows from `notes/host-budget/020–025.md` and `023b.md` applied (19 removed; InvoiceTargetRefusal 17 → 2;
   GenerateProfile and Hermeticity stay 2 with reasons). `Compare-TestHostBudget.ps1` against a local ledger of the whole
   `Api.Office` namespace: PASS (680 tests, 33 host starts).
4. `api-office` shard `timeout` 40 → 21 min (2× the slowest of 10 master after-runs, 10.4 min), comment with run ids.
5. `TestShardFilterSyncGuardTests` 4/4 pass; `tests/scripts/Compare-TestHostBudget.Tests.ps1` 27/27 pass (Pester 5.7.1).
6. Phase numbers appended to `notes/phase-results.md`.
7. TASK-INDEX and POML statuses for 020–025 and 029 updated; drift check run.

## Deviations

- Step 1 asks for a nightly run "if available": none was, so the nightly caps were not re-checked against Phase 2 (they are set by
  the slowest shard; recorded for 039).
- The "after" range for the shard cap uses the 10 master runs from the 024/025 merges on. Only the last of them (5193d8d8f9) has
  021 and the 023 follow-up, which reduce hosts further; it was the fastest (6.4 min), so the cap is conservative.
- The task POML has no row for the 023 follow-up (#4158); its host-budget proposal (`notes/host-budget/023b.md`) was applied with
  023's.

## Review (opus adversarial reviewer, one pass)

- F4: the phase host total mixed two counting rules (267 → 25). Fixed: 268 → 25 counting every host started, with the rule
  stated and the script's charged count (266 → 23) given beside it.
- F4: the 023 follow-up row left out its recorded wall time (70 s → 72 s). Fixed.
- K3: the nightly caps were not re-checked (no nightly since the first Phase 2 merge); deferred to 039, as recorded above.
- Budget rows, the workflow `timeout` key and its consumer, the cited run ids and the per-task numbers were all checked and found to agree.
