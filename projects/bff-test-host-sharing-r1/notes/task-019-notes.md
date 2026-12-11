# Task 019 notes: Phase 1 close-out (2026-12-11)

Results are in `phase-results.md`, Phase 1. This file records the gate, the steps and the deviations.

## Gate (step 1)

- All Phase 1 conversion PRs are merged: #4041, #4092, #4093, #4094, #4095.
- Master Tier 2 has run after the last merge (91a29d2b33):
  - CI router run 48671166655 at 91a29d2b33.
  - Run 48675090960 at 3055440839.
  - Both ran every shard green, with no failure annotations.
  - The two later master pushes (1d3981c3f6, 7cf068f11c) were docs-only, and their router runs ran no Tier 2 shards.
- No nightly run had completed after the last merge when this task ran. The next one is 2026-12-11 06:00 UTC.

## Conflict check (step 2)

Two open PRs edit `ci-tier2-advisory.yml` and/or `nightly-health.yml`. Neither edits the `full-unit-tests-shard` job, so no STOP was needed.
- #909: dependabot `actions/setup-node` 4 → 7, a one-line bump, stale since 2026-09-30.
- #894: a draft "hold until shadow window closes", stale since 2026-08-30.

## Deviations from the POML

1. **Per-shard cap mechanism.**
   - **What changed:** the job's `timeout-minutes` now reads `${{ matrix.timeout || 40 }}`. The `office-version-save` matrix entry gains `timeout: 16`.
   - **Why:** `timeout-minutes` is one value for the whole matrix job, so lowering only `office-version-save` needs a per-entry key.
   - **What is unchanged:** shard names, filters, the shard list and `EXPECTED_SHARDS` (`TestShardFilterSyncGuardTests` 4/4).
   - **What validates it:** CI's actionlint check validates the expression on this PR, and the PR's own Tier 2 run uses the new cap.
2. **`nightly-health.yml` unchanged.**
   - **Why:** no nightly run had completed after the phase, so there was nothing measured to cap from.
   - **Why it costs nothing to wait:** the nightly `flake-hunt-run` (30 min) and `coverage-shard` (45 min) caps are job-wide and set by their slowest shard, which is not `office-version-save`.
   - **Follow-up:** re-check at the Phase 2 close-out (task 029).
3. **Comparison script run against a local ledger,** as the POML allows, not the nightly ledger. The first nightly comparison failed on a Pester test before comparing; see `phase-results.md` (quality alert #4046, fix PR #4048, owned by the daily quality-alert task).

## Checks

- **Ledger run:** the OfficeVersionSave folder plus `OfficeVersionSaveFactoryTests`: 368 tests passed. `Compare-TestHostBudget.ps1`: 46 hosts in 43 classes, PASS.
- **Guards:** `TestShardFilterSyncGuardTests` 4/4.
- **Pester:** `Compare-TestHostBudget.Tests.ps1` plus `Invoke-TestLeakCheck.Tests.ps1`, 30/30 on Pester 5.7.1.
  - The user-installed Pester 6.2.0 on this desktop fails every test file with "Export-ModuleMember can only be called from inside a module", inside Pester itself.
  - Import 5.x explicitly: `Import-Module Pester -RequiredVersion 5.7.1`.
- **Scope:** no test, `src/**` or ratchet file changed.

## Review (one adversarial pass, sonnet)

No F-class finding. All 31 removed rows match the 010-014 proposals, no row went up, the JSON schema holds, the matrix
expression is valid, and the numbers match the per-task notes. Known limits:

- **K1, cap from few samples. Fixed before merge:** PR #4104's own run took 7.6 min, so the cap went 13 -> 16 (about 2x the slowest of three). A timed-out shard reports cancelled, which drops the advisory Tier 2
  signal for that run. Task 029 re-measures.
- **K2, `nightly-health.yml` unchanged.** This is deviation 2 above.
- **K3, the `timeout` matrix key.** This is deviation 1 above.

rework: none task 019
