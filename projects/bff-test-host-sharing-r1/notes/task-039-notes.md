# Task 039 — Phase 3 close-out (2026-12-13)

Branch `claude/ths-039` from master 05aeab8523 (contains every Phase 3 merge; the last conversion merge is c479516111, #4245).

## Steps

1. All Phase 3 conversion PRs merged: #4215 (030), #4218 (032), #4222 (033), #4223 (034), #4241 (035), #4244 (031), #4245 (036).
   Master Tier 2 runs after the last merge: 49082630198 (c479516111), 49099626917, 49118974166 (all success). Nightly
   49074530976 (2026-12-13 06:01Z, on 5e9fbc80a7) ran after 030–034 but before 035/036; no nightly yet after the last merge.
2. Conflict check on `ci-tier2-advisory.yml`, `nightly-health.yml`, `host-budget.json`: only #909 (dependabot, both workflows)
   and #894 (old draft, ci-tier2-advisory.yml) touch them, the same two as at 019 and 029; neither touches the shard matrix.
3. `host-budget.json`: rows from `notes/host-budget/030–036.md` applied: 32 removed, 4 lowered, 3 given new reasons (66 → 34 rows).
   No row went up. `Compare-TestHostBudget.ps1` against a local ledger of every Phase 3 namespace (6,997 tests): PASS.
4. `api-insights-integration` cap 40 → 20 min, `api-seam` 40 → 34 min (2× the slowest after-run), with run ids in the
   workflow comments. `api-ai-finance-external` unchanged at 40 (escalation trigger, below). Nightly caps unchanged.
5. `TestShardFilterSyncGuardTests` and the workflow ArchTests: 15/15 pass. `tests/scripts/Compare-TestHostBudget.Tests.ps1`:
   27/27 pass (Pester 5.7.1).
6. Phase numbers appended to `notes/phase-results.md`.
7. TASK-INDEX and POML statuses for 030–036 and 039 updated; `check-task-status-drift.ps1`: no drift.

## Escalation trigger fired (reported, not acted around)

"If a measured shard job time is not lower than before the phase, STOP and report the numbers instead of lowering its cap."
`api-ai-finance-external`: before 8.2–13.6 min (median 12.2, 14 runs); after 9.4–12.8 min (median 12.0, 3 runs). Phase 3 put only
`AiSpendLimitContractTests` (4 → 2 hosts) in this shard, so no measurable change was expected. The cap stays 40; nothing else was
stopped, because the trigger is about that shard's cap only.

## Deviations

- The local ledger run had 2 failures, both `NdaSaveNo422RegressionTests`, from the un-fetched Git LFS `.docx` corpus (project
  gotcha 2026-12-09); they start no host that changes the comparison.
- `CommunicationSetThreadPinnedContractTests` (row 5) was attributed to task 036 by task 008, but 036's POML never listed it. The row
  stays 5 with a corrected reason; filed #4254 and recorded in `defer-issues.md`.
- Not in the POML's steps, carried from the Phase 3 reviews: `conversion-procedure.md` §2 now defines FR-05 narrowly and
  describes per-host state (rate-limiter partitions, a fixture's resettable stores); `defer-issues.md` gained the Phase 3 entries.
- `api-seam`'s cap rests on 3 after-runs (the phase's last merge was today). 34 min is above every before-run (max 24.6), so it is safe.
- The nightly comparison has not yet run against the new rows; the first nightly after this PR merges does that (FR-13).
