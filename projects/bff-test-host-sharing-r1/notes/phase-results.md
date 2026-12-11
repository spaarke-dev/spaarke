# Phase results — bff-test-host-sharing-r1

One section per phase, written by the phase close-out task (019, 029, 039, 043, 059).

## Phase 1 — OfficeVersionSave (tasks 010–014; close-out task 019, 2026-12-11)

PRs: 010 #4041, 011 #4095, 012 #4094, 013 #4092, 014 #4093 — all merged 2026-12-10.
Each class's host count comes from the `SPRK_TEST_HOST_LEDGER` ledger. Test-seconds and wall times are local runs on a shared
desktop (per-task notes `task-01N-notes.md` §3), so they are relative, not absolute.

### Per task (classes converted)

| Task | Classes | Tests (unchanged) | Hosts before → after | Test-seconds before → after | Wall before → after (that task's classes, one run) |
|---|---|---|---|---|---|
| 010 (pilot) | 4 | 89 | 80 → 4 | 463.5 → 32.5 | 197.7 s → 23.3 s |
| 011 | 9 | 48 | 48 → 9 | 644.4 → 183.6 | 132.4 s → 61.5 s |
| 012 | 8 | 46 | 47 → 8 | 706.7 → 188.5 | 170.9 s → 69.9 s |
| 013 | 4 | 57 | 55 → 4 | 342.1 → 122.8 | 206.3 s → 92.1 s |
| 014 | 9 | 37 | 38 → 12 | 264.6 → 74.3 | 142.7 s → 25.3 s |
| **Phase 1** | **34** | **277** | **268 → 37** | **2,421 → 602** | — |

The after test-seconds of 011–013 were measured while two other conversion agents ran on the same machine; a quiet re-run of 011
took 38.2 s wall (86.3 test-seconds). Every class's leak check was IDENTICAL, and every must-fire seed (26 in all) failed the same
tests before and after.

Classes left above one host (host-budget.json rows kept):
- `OfficeAttachmentSaveNamingTests`: 2. The identity-route test runs on `DocumentIdentityTestWebAppFactory`, which has no shared
  mode yet. This is a deferral to task 032, which lowers the row to 1; it is not an FR-05 keep.
- `TestInfrastructure.OfficeVersionSaveFactoryTests`: 3. FR-05 keep: its two tests assert on a derived host and on a stopped
  derived host being collected.

### Per shard (CI, master, Tier 2 `Full Unit Tests (Debug) / office-version-save`, job time including setup)

| | Runs | Job time |
|---|---|---|
| Before (2026-12-10, before the pilot merged) | 48479451348, 48524121925, 48549438004, 48553183526, 48558090631, 48559602923, 48566690865, 48576252514 | 13.4–18.1 min (median 14.5) |
| After (last Phase 1 merge 91a29d2b33 and the next master push) | 48671166655, 48675090960 | 4.6 min, 6.2 min |

Cap (FR-15): `timeout-minutes` for this shard 40 → 16 (about 2× the slowest of three after-runs: 4.6, 6.2 and 7.6 min, the last on PR #4104), through a per-shard `timeout` matrix key
in `ci-tier2-advisory.yml`; the other shards keep 40. The other five shards are unaffected by Phase 1 (12.8–22.9 min in the same
runs) and keep their cap.

Nightly caps unchanged: no nightly run had completed after the last Phase 1 merge when 019 ran, and the nightly
`flake-hunt-run` (30 min) and `coverage-shard` (45 min) caps are set by their slowest shard, which is not office-version-save.

### host-budget.json

- 31 rows removed (classes now at the default of 1), 116 → 85 rows. `OfficeEmailAttachmentsAddFilteredPickTests` never had a row.
- `OfficeAttachmentSaveNamingTests` 6 → 2 (reason: deferred to task 032); `OfficeVersionSaveFactoryTests` stays 3 with its FR-05
  reason. No row went up.
- Comparison against a local ledger of the OfficeVersionSave folder plus the factory tests (368 tests, 2026-12-11):
  46 hosts in 43 classes, nothing over budget — **PASS**.

### First nightly host-budget comparison (task 005's job)

Nightly run 48484070510 (2026-12-10, before any Phase 1 merge): the `host-budget` job FAILED on its Pester step. One test,
"adds up the hosts of one class across several ledger files matched by a pattern (one per shard)", got exit 0 where 1 was
expected on the Linux runner, so the comparison itself did not run. Quality alert #4046, owned by the daily quality-alert task;
fix PR #4048 is open. Nothing over budget was reported. The first nightly after Phase 1 runs 2026-12-11.
