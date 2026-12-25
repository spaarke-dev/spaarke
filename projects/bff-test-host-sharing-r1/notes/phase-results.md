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

## Phase 2 — Api.Office (tasks 020–025 and a 023 follow-up; close-out task 029, 2026-12-11)

PRs, all merged 2026-12-11: 020 #4134, 022 #4136, 023 #4135, 024 #4139, 025 #4141, 023 follow-up #4158, 021 #4153.
Host counts come from the `SPRK_TEST_HOST_LEDGER` ledger. Test-seconds and wall times are local runs on a shared desktop
(per-task notes `task-0NN-notes.md`), so they are relative, not absolute.

### Per task (classes converted)

| Task | Classes | Tests (unchanged) | Hosts before → after | Test-seconds before → after | Wall before → after (that task's classes, one run) |
|---|---|---|---|---|---|
| 020 | 3 | 98 | 37 → 2 | 321.5 → 30.2 | 322 s → 70 s |
| 021 | 4 | 75 | 79 → 5 | — (wall only) | 329 s → 57 s |
| 022 | 3 | 45 | 50 → 3 | 408.4 → 77.4 | 229 s → 71 s |
| 023 | 6 | 66 | 50 → 7 | 463.7 → 104.3 | 159 s → 55 s |
| 023 follow-up | 1 (`OfficeEndpointsContractTests`, one of 023's six) | (in 023) | 3 → 1 | 34.1 → 21.7 | 70 s → 72 s |
| 024 | 3 | 35 | 37 → 3 | 184.3 → 17.7 | 94 s → 18 s |
| 025 | 4 | 29 | 14 → 6 | 63.4 → 33.6 | 41 s → 20 s |
| **Phase 2** | **23** | **348** | **268 → 25** (every host started) | — | — |

Counting rule for the total: every host started, class-fixture hosts included. The per-task rows count fixture hosts
inconsistently (023 leaves out `OfficeEndpointsContractTests`' fixture host, 025 includes `CommunicationsEndpointsContractTests`'), so
the rows do not add up to the total. Counted the way `Compare-TestHostBudget.ps1` charges hosts (fixture hosts charged to no class),
the phase is 266 → 23.

Hosts kept on purpose: `OfficeInvoiceTargetRefusalContractTests` 2 (one per harness; not FR-05), `OfficeGenerateProfileContractTests` 2
and `OfficeTestHostHermeticityTests` 2 (FR-05, reasons in `host-budget.json`).

Owner-approved optional-slot exceptions (`notes/decisions.md`, 2026-12-11): #4139 (matter-type unoffered list, 3 rows) and #4153
(maker identity, 7 rows).

The whole `Api.Office` namespace after Phase 2, one local run on master 5193d8d8f9: 680 tests (673 passed, 7 skipped), 33 host
starts, 1 m 59 s.

### Per shard (CI, master, Tier 2 `Full Unit Tests (Debug) / api-office`, job time including setup)

| | Runs | Job time |
|---|---|---|
| Before (2026-12-11 13:23–18:17Z, before the first Phase 2 merge) | 12 runs, 48791497319..48843823657 | 12.7–23.6 min |
| After (2026-12-11 19:13–22:09Z, from the 024/025 merges to the last merge 5193d8d8f9) | 10 runs, 48854127296..48886067717 | 6.4–10.4 min (the run on 5193d8d8f9: 6.4) |

Cap (FR-15): `timeout` for the `api-office` shard 40 → 21 min (about 2× the slowest after-run), through the per-shard `timeout`
matrix key in `ci-tier2-advisory.yml`. The other shards keep their caps (office-version-save 16, others 40).

Nightly caps unchanged: no nightly run had completed after the first Phase 2 merge when 029 ran (latest nightly 48725075625,
2026-12-11 06:01Z). The nightly `flake-hunt-run` (30 min) and `coverage-shard` (45 min) caps are set by their slowest shard;
api-office was 12–26 min there before Phase 2, so lowering waits for a measured nightly (next close-out, 039).

### host-budget.json

- 19 rows removed (classes now at the default of 1), 85 → 66 rows. `OfficeCallerDataverseDoubleTests` never had a row.
- `OfficeInvoiceTargetRefusalContractTests` 17 → 2 (one host per harness). `OfficeGenerateProfileContractTests` and
  `OfficeTestHostHermeticityTests` stay 2 with FR-05 reasons. No row went up.
- Comparison against a local ledger of the whole `Api.Office` namespace (680 tests, 2026-12-11): **PASS**.

### Open after Phase 2

- #4165: `OfficeEmailReSaveAddsAttachmentsTests` (a Phase 1 class) hung once for 100 s in CI on #4153's run; the retry passed.
  Being investigated.
- #4138: two task 021 cleanups (keyed-singleton default in `OfficeQuickCreateMakersContactHost`; three `ResetSharedHost` copies).

## Phase 3 — Insights, Documents, Memory, Workspace, Integration, remaining Api (tasks 030–036; close-out task 039, 2026-12-13)

PRs, all merged: 030 #4215, 032 #4218, 033 #4222, 034 #4223 (2026-12-12/13), 035 #4241, 031 #4244, 036 #4245 (2026-12-13).
Host counts come from the `SPRK_TEST_HOST_LEDGER` ledger. Test-seconds and wall times are local runs on a shared desktop
(per-task notes `task-03N-notes.md`), so they are relative, not absolute; the 035 and 036 runs were on a busy machine.

### Per task (classes converted)

| Task | Classes | Tests (unchanged) | BFF hosts before → after | Test-seconds before → after | Wall before → after (that task's classes, one run) |
|---|---|---|---|---|---|
| 030 Api.Insights | 4 | 67 | 67 → 4 | 693.6 → 40.6 | 258.9 s → 32.2 s |
| 031 Api.Documents email identity | 7 | 65 | 70 → 7 | 418.6 → 55.1 | 167.2 s → 32.1 s |
| 032 Api.Documents identity, profile, ownership, cards | 6 | 49 | 47 → 7 | 301.3 → 54.3 | 86.7 s → 42.4 s |
| 033 Api.Memory, Integration.Workspace | 3 | 72 | 35 → 3 | 253.0 → 17.8 | 134.5 s → 19.4 s |
| 034 DataMutation ownership and person stamps | 5 | 43 | 28 → 6 | 115.0 → 37.1 | 66.0 s → 19.6 s |
| 035 Integration.Auth, Integration.Regression | 8 | 124 | 14 → 9 | 76.8 → 56.5 | 18.1 s → 20.1 s |
| 036 Mcp, Ai, health, Communication | 9 | 125 | 24 → 14 | 128.8 → 63.7 (first round, before the review-fix round) | 29.0 s → 18.0 s |
| **Phase 3** | **42** | **545** | **285 → 50** | **1,987.1 → 325.1** | — |

Every class's leak check (normal, reversed, each test alone) was IDENTICAL, and every must-fire seed failed the same tests before
and after. 035's before and after walls are the same because its classes were already mostly at one host; its gain is 5 hosts.

Classes left above one host (host-budget.json rows kept, each with its reason):
- Two harnesses, one shared host each (task 021 precedent): `OfficeAttachmentSaveNamingTests` 2 (032; owner: "Accept 2 hosts",
  2026-12-12), `OfficeRecordOwnershipTests` 2 (034) and `SendEmailToolAuthTests` 2 (035), both applied on the 021 precedent with
  owner acknowledgement asked in the 039 PR. All recorded in `decisions.md` (2026-12-13).
- One shared host per start-up configuration (not FR-05): `AiSpendLimitContractTests` 2, `ContentUnderstandingHostContractTests` 2
  (plus the FR-05 boot-refusal test, which starts no BFF host), `GetBriefingToolTests` 2, `McpHostContractTests` 3 (all 036).

Owner-approved optional-slot exceptions (`decisions.md`): task 032 (2 withheld rows, 2026-12-12) and task 031 (8 rows, 2026-12-13).
Owner-approved test-host change: the `X-Test-Anonymous` header in `CommunicationRecordAuthorizationHost` (036, 2026-12-12).

Lessons written into `conversion-procedure.md` §2: FR-05 covers only start-up assertions (three tasks mislabelled
differently-configured hosts as FR-05); rate-limiter partitions are per-host, per-caller state (033: a filled `ai-stream`
partition made one test wait 58 s; fix: a caller oid per test); a fixture's `Reset()` must clear every store tests write
(036: the send-key leak in `CommunicationRecordAuthorizationHost`, found by the reversed-order leak check).

### Per shard (CI, master, Tier 2 `Full Unit Tests (Debug) / <shard>`, job time including setup)

"Before" is the 14 master runs between the end of Phase 2 and the first Phase 3 merge (48886143591..49020335077, 2026-12-11 22:08Z
to 2026-12-12 20:07Z). "After" starts at the last Phase 3 merge that touches the shard's classes directly. 036 also reached
api-insights-integration indirectly (its `CommunicationRecordAuthorizationHost` change serves `SendEmailToolAuthTests` and the
data-mutation Mcp Email tests); counted from 036 alone that shard is 7.2–9.0 min over 3 runs, so the cap of 20 is the more
conservative reading.

| Shard | Phase 3 classes in it | Before | After | Cap |
|---|---|---|---|---|
| api-insights-integration | 030, 033 (Workspace), 034, 035 | 8.7–15.5 min (median 13.0) | 7.2–9.9 min (median 8.1), 5 runs 49075824086..49118974166, from the 035 merge | 40 → 20 |
| api-seam | 031, 032, 033 (Memory), 036 | 14.8–24.6 min (median 16.9) | 13.6–16.6 min (median 15.0), 3 runs 49082630198..49118974166, from the 036 merge | 40 → 34 |
| api-ai-finance-external | 036 (`AiSpendLimitContractTests` only, 4 → 2 hosts) | 8.2–13.6 min (median 12.2) | 9.4–12.8 min (median 12.0), 3 runs 49082630198..49118974166 | 40 (39); 40 → 28 after (owner decision, see below) |

`api-ai-finance-external` is not measurably faster: Phase 3 removed 2 of its hosts, and its after-runs fall inside the before range.
The task's escalation rule says to report this rather than lower the cap, so 039 left it at 40 and asked the owner, who then set it
to 28 (2× the slowest of 51 measured runs, 14.1 min; `decisions.md` 2026-12-13).
The other shards (api-office 21, office-version-save 16, rest 40) have no Phase 3 classes (032's `OfficeAttachmentSaveNamingTests`
is in office-version-save, and its host count did not change).

Nightly caps unchanged. Nightly 49074530976 (2026-12-13 06:01Z, on 5e9fbc80a7, after 030–034) took up to 17.8 min for a
`flake-hunt-run` job (api-seam) and 20.0 min (rest), and up to 23.8 min for a `coverage-shard` job (api-seam), with 28.7 min
the night before. The caps (30 and 45 min) are set by those slowest shards, which Phase 3 barely touches, so they are already
below about 2x their slowest job. Its `host-budget` job (comparison against the old rows) reported PASS: the comparison ran,
and #4046's Pester failure no longer blocks it.

### host-budget.json

- 32 rows removed (classes now at the default of 1), 66 → 34 rows. `LicensedFirstSignInHintTests`, `Issue3313_ExternalAccessLogHygieneTests`
  and `ComposeIdentityKeyHealthCheckContractTests` never had a row.
- Lowered: `OfficeRecordOwnershipTests` 15 → 2, `AiSpendLimitContractTests` 4 → 2, `GetBriefingToolTests` 4 → 2, `McpHostContractTests`
  4 → 3. Unchanged count, new reason: `OfficeAttachmentSaveNamingTests` 2, `SendEmailToolAuthTests` 2, `ContentUnderstandingHostContractTests` 2.
  No row went up.
- `OfficeGenerateProfileContractTests` stays 2; its reason now says "one host per start-up configuration", not FR-05 (#4255).
- `CommunicationSetThreadPinnedContractTests` stays 5: task 008 attributed it to 036, but no task's scope includes it (#4254).
- Comparison against a local ledger of every Phase 3 namespace (6,997 tests; 2 failures are the local Git LFS `.docx` corpus,
  as recorded in the project gotchas): **PASS**.

### Open after Phase 3

- #4254: convert `CommunicationSetThreadPinnedContractTests` (no task owns it).
- #4138: the remaining private slot-or-default forwarders (021's two items; 031's `CurrentIdentityResolver`; 036's `SwitchableCache`
  and `SwitchableTimeProvider`).
- #2460: `CallerRecordAccessProbe` reaches a real Managed Identity / MSAL OBO call (~20 s per test that hits it).
- #4255: relabel `OfficeGenerateProfileContractTests`' AI-unavailable host as a second start-up configuration (budget reason fixed
  in 039; the test file change is open).
- Not host sharing, found on Phase 3 PRs: #4246 (wall-clock flake), #4216 (vacuous portfolio cache test). #4243 (provisioning
  test) was fixed on master by #4253.
