# Task Index — bff-test-host-sharing-r1

> 38 tasks · generated 2026-12-09 by project-pipeline Step 3 (task-create) from `plan.md` / `spec.md`.
> Status cells carry the bracketed ASCII token (FAILURE-MODES G-16). After any status write run
> `pwsh scripts/check-task-status-drift.ps1`. Conversion tasks follow `../notes/conversion-procedure.md`.

| ID | Title | Phase | Status | Dependencies | Parallel | Rigor | Model / effort |
|----|-------|-------|--------|--------------|----------|-------|----------------|
| 001 | SharedHost building blocks with control tests | 0 | ✅ [done] | none | Group A | FULL | opus / high |
| 002 | Reverse-order orderer and leak-check runner | 0 | ✅ [done] | none | Group A | FULL | sonnet / high |
| 004 | WithWebHostBuilder ratchet with baseline | 0 | ✅ [done] | none | Group A | FULL | opus / high |
| 003 | Process-local and derivation ArchTest guards | 0 | ✅ [done] | 001 | Group B | FULL | sonnet / high |
| 006 | Authoring template in tests and standards docs | 0 | ✅ [done] | 001, 002 | Group B | FULL | sonnet / high |
| 005 | Host budget file and nightly comparison | 0 | ✅ [done] | 001, 002, 003, 004 | serial (workflow, host-budget.json) | FULL | sonnet / high |
| 007 | Template and capability index in .claude files | 0 | ✅ [done] | 001, 002, 006 | serial (main session only, .claude/) | STANDARD | sonnet / high |
| 008 | Phase 0 verification and PR | 0 | ✅ [PR #4034 merged a71011d7ea] | 001–007 | serial | STANDARD | sonnet / high |
| 010 | Pilot: OfficeVersionSave factory shared mode — **OWNER REVIEW GATE** | 1 | ✅ [done — owner approved 2026-12-10, PR #4041] | 008 (merged) | serial (pilot) | FULL | opus / high |
| 011 | OfficeVersionSave email-attachments-add family | 1 | ✅ [PR #4095 merged 91a29d2b33] | 010 (owner-approved) | Group C | FULL | sonnet / high |
| 012 | OfficeVersionSave email re-save and email save family | 1 | ✅ [PR #4094 merged 1be9e35eb9] | 010 (owner-approved) | Group C | FULL | sonnet / high |
| 013 | OfficeVersionSave suggested filing and collision family | 1 | ✅ [PR #4092 merged 9e61cabcb1] | 010 (owner-approved) | Group C | FULL | sonnet / high |
| 014 | OfficeVersionSave remaining save classes and factory tests | 1 | ✅ [PR #4093 merged 592c1adb72] | 010 (owner-approved) | Group C | FULL | sonnet / high |
| 019 | Phase 1 close-out: budget rows and shard caps | 1 | ✅ [done] | 010–014 (merged) | serial (workflows, host-budget.json) | FULL | sonnet / high |
| 020 | Api.Office quick-create factory and contract tests | 2 | ✅ [PR #4134 merged 0e45ddbf42] | 019 | Group D | FULL | sonnet / high |
| 022 | Api.Office todo factories and contract tests | 2 | ✅ [PR #4136 merged eb93b29a6a] | 019 | Group D | FULL | sonnet / high |
| 023 | Api.Office version-save consumers and base factory file | 2 | ✅ [PR #4135 merged 2e9a5871db; follow-up #4158 merged e50a249dac] | 019 | Group D | FULL | sonnet / high |
| 024 | Api.Office no-target, entity search, matter type | 2 | ✅ [PR #4139 merged 6eeee3aae2] | 019 | Group D | FULL | sonnet / high |
| 025 | Api.Office authorization, communications, profile, hermeticity | 2 | ✅ [PR #4141 merged e0c23b0baf] | 019 | Group D | FULL | sonnet / high |
| 021 | Api.Office quick-create adapter, fields, project, invoice | 2 | ✅ [PR #4153 merged 5193d8d8f9] | 020 (merged) | Group E | FULL | sonnet / high |
| 029 | Phase 2 close-out: budget rows and shard caps | 2 | ✅ [done] | 020–025 (merged) | serial (workflows, host-budget.json) | FULL | sonnet / high |
| 030 | Api.Insights endpoint contract tests | 3 | ✅ [PR #4215 merged 628bba5e97] | 029 | Group F | FULL | sonnet / high |
| 031 | Api.Documents email identity family | 3 | ✅ [PR #4244 merged 086a0f0ced] | 029 | Group F | FULL | sonnet / high |
| 032 | Api.Documents identity, profile, ownership, cards | 3 | ✅ [PR #4218 merged 08442ed1c0] | 029 | Group F | FULL | sonnet / high |
| 033 | Api.Memory and Integration.Workspace | 3 | ✅ [PR #4222 merged d38f7780a2] | 029 | Group F | FULL | sonnet / high |
| 034 | Integration.DataMutation record ownership and person stamps | 3 | ✅ [PR #4223 merged ed91dc456b] | 029 | Group F | FULL | sonnet / high |
| 035 | Integration.Auth and Integration.Regression classes | 3 | ✅ [PR #4241 merged 3eeb1011bb] | 029 | Group F | FULL | sonnet / high |
| 036 | Remaining Api classes: Mcp, Ai, health, Communication | 3 | ✅ [PR #4245 merged c479516111] | 029 | Group F | FULL | sonnet / high |
| 039 | Phase 3 close-out: budget rows and shard caps | 3 | ✅ [done] | 030–036 (merged) | serial (workflows, host-budget.json) | FULL | sonnet / high |
| 040 | DataMutation.ExternalAccess writer and provisioning tests | 4 | 🔲 [open] | 039 | Group G | FULL | sonnet / high |
| 041 | AccessControl and Auth classes | 4 | 🔲 [open] | 039 | Group G | FULL | opus / high |
| 042 | Regression, Eval, EndToEnd and Seam sites | 4 | 🔲 [open] | 039 | Group G | FULL | sonnet / high |
| 043 | Shard rebalance, caps and nightly reverse-order leg | 4 | 🔲 [open] | 040–042 (merged) | serial (workflows, host-budget.json) | FULL | opus / high |
| 050 | Tier C collections where measurements justify | 5 | 🔲 [open] | 043 | serial | FULL | opus / high |
| 051 | Tier A leftovers and DI registration hosts | 5 | 🔲 [open] | 050 | serial | FULL | opus / high |
| 059 | Final close-out and success-criteria measurements | 5 | 🔲 [open] | 050, 051 (merged) | serial (workflows, host-budget.json) | FULL | sonnet / high |
| 060 | Tier 1 arch-tests cap 30 to 15 minutes — **date + evidence gate** | 6 | 🔲 [open] | none (not before 2026-12-16; 7 green days) | serial (workflow) | STANDARD | sonnet / medium |
| 090 | Project wrap-up | Wrap-up | 🔲 [open] | all | serial | FULL | sonnet / high |

Rigor distribution: FULL 35 · STANDARD 3 (007, 008, 060) · MINIMAL 0. *(FULL: every task touching `tests/**`, per root CLAUDE.md §8 and the project brief.)*

## Parallel Execution Plan

At most **3 conversion agents at once** (each builds the test project on a desktop shared by ~20 sessions; agent-cost rule 5). Each conversion task runs in its own worktree and branch and opens its own PR.

```
Phase 0:
  Wave 0-1 (parallel, 3 agents): 001, 002, 004                     — goal-eligible: NO (new abstractions and a novel classifier; design judgment)
  Wave 0-2 (parallel, 2 agents): 003, 006 — prereq: 001, 002        — goal-eligible: NO (2-task wave)
  Wave 0-3 (sequential): 005 — CI workflow + host-budget.json       — goal-eligible: NO (1-task wave; CI workflow)
  Wave 0-4 (sequential): 007 — touches .claude/, main-session-only  — goal-eligible: NO (1-task wave)
  Wave 0-5 (sequential): 008 — Phase 0 PR                           — goal-eligible: NO (1-task wave; opens a PR)
Phase 1:
  Wave 1-1 (sequential): 010 — pilot PR, then OWNER REVIEW GATE     — goal-eligible: NO (owner gate; pattern-setting)
  Wave 1-2 (parallel, ≤3 agents): 011, 012, 013, 014 — prereq: owner approves 010 — goal-eligible: NO (each opens a PR on files shared with other active projects; must-fire comparisons need review)
  Wave 1-3 (sequential): 019 — close-out                             — goal-eligible: NO (1-task wave; CI workflows)
Phase 2:
  Wave 2-1 (parallel, ≤3 agents): 020, 022, 023, 024, 025 — prereq: 019 — goal-eligible: NO (Office files shared with other projects; PR per task)
  Wave 2-2 (sequential): 021 — prereq: 020 merged                   — goal-eligible: NO (1-task wave)
  Wave 2-3 (sequential): 029 — close-out                             — goal-eligible: NO (1-task wave; CI workflows)
Phase 3:
  Wave 3-1 (parallel, ≤3 agents): 030, 031, 032, 033, 034, 035, 036 — prereq: 029 — goal-eligible: NO (PR per task; evidence comparison needs review)
  Wave 3-2 (sequential): 039 — close-out                             — goal-eligible: NO (1-task wave; CI workflows)
Phase 4:
  Wave 4-1 (parallel, 3 agents): 040, 041, 042 — prereq: 039          — goal-eligible: NO (041 is auth-tagged)
  Wave 4-2 (sequential): 043 — shard rebalance + caps                — goal-eligible: NO (1-task wave; CI workflows; owner-visible decision)
Phase 5:
  Wave 5-1 (sequential): 050 → 051 → 059                             — goal-eligible: NO (judgment tasks; CI workflows)
Phase 6 (independent, any time after its gate):
  060 — not before 2026-12-16, with 7 days of green Tier 1 runs     — goal-eligible: NO (1-task wave; CI workflow)
Wrap-up:
  090 — after everything                                             — goal-eligible: NO (1-task wave)
```

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 001, 002, 004 | none | 001: `TestInfrastructure/SharedHost/{SharedHostFixture,SharedHostTest,Slot,SharedHostControlTests}.cs`, `InMemoryTenantCache.cs` · 002: `SharedHost/ReverseOrderTestCaseOrderer*.cs`, `scripts/quality/Invoke-TestLeakCheck.ps1` · 004: `tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs` (creates the baseline) | ✅ Yes (disjoint files) |
| B | 003, 006 | 001 ✅ (006 also 002 ✅) | 003: two new ArchTest files · 006: `tests/CLAUDE.md`, `docs/standards/TEST-ARCHITECTURE.md` | ✅ Yes |
| C | 011, 012, 013, 014 | 010 ✅ and owner approval | Disjoint test files in `tests/integration/data-mutation/OfficeVersionSave/` (014 also `TestInfrastructure/OfficeVersionSaveFactoryTests.cs`); own ratchet entries only | ✅ Yes (own worktree each; none edits `OfficeEndpointsContractTests.cs`) |
| D | 020, 022, 023, 024, 025 | 019 ✅ | Disjoint Office test files: 020 owns `OfficeQuickCreateContractTests.cs`; 023 owns `OfficeEndpointsContractTests.cs`; others their own files; own ratchet entries only | ✅ Yes (own worktree each) |
| E | 021 | 020 ✅ merged | quick-create consumer files + `OfficeInvoiceTargetRefusalContractTests.cs` | ✅ Yes (may run beside the rest of Group D once 020 is merged) |
| F | 030, 031, 032, 033, 034, 035, 036 | 029 ✅ | Disjoint files in `contract/Api/{Insights,Documents,Memory,Mcp,Ai,Communication}`, `contract/Integration/Workspace`, `data-mutation/{RecordOwnership,CreatorPerson,DocumentModifiedByPerson}`, `auth/{Mcp/Email,ExternalAccess}`, `regression` (Integration.Regression files only) | ✅ Yes (own worktree each; ≤3 at a time) |
| G | 040, 041, 042 | 039 ✅ | `data-mutation/ExternalAccess`, `auth/{UnifiedAccessControl,ExternalAccess,Office,Mcp}`, `regression` (Regression.* files), `Eval`, `EndToEnd`, `seam/Signals` | ✅ Yes (own worktree each) |

**How to execute a group:** confirm all prerequisites are complete → invoke the Agent tool with one task-execute
subagent per task in ONE message (each with the model named in its POML) → wait for all to finish before the next group.

### Tasks with parallel-safe = false

| Task | Why |
|------|-----|
| 005 | Edits `.github/workflows/nightly-health.yml` (CI hot path; conflict-check) and creates `host-budget.json` |
| 007 | Touches `.claude/` — main-session-only (sub-agent permission boundary, root CLAUDE.md §3) |
| 008 | Opens the single Phase 0 PR; needs every Phase 0 task done |
| 010 | Pilot: sets the pattern, owns the Office base factory file, followed by the owner review gate |
| 019, 029, 039, 043, 059 | Edit `host-budget.json` and CI workflows (serial-only shared files) |
| 050, 051 | May touch the same converted classes; Tier C changes the parallelism the caps were set from |
| 060 | CI workflow (`ci-tier1-blocking.yml`), run alone after conflict-check |
| 090 | Final task |

## Shared-file policy (why parallel conversions are safe)

- **`WithWebHostBuilder` ratchet baseline** (in `tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`): the repo's
  ratchet convention fails a stale entry, so each conversion PR **must** remove its own files' entries in the same PR.
  Task 004 lays the baseline out one entry per file, sorted by path, each entry followed by a blank line; a conversion
  removes only its own entries and never a blank separator line. Parallel PRs therefore delete non-adjacent lines and
  merge cleanly; if git still reports a conflict in the baseline, the resolution is mechanical — keep every removal from
  both sides. No conversion adds an entry.
- **`tests/unit/Sprk.Bff.Api.Tests/host-budget.json`**: checked only nightly, so conversion PRs do **not** edit it. Each
  conversion writes `notes/host-budget/{task-id}.md` (class, hosts after, keeps-own-host tests with reasons); the serial
  close-out task of the phase (019, 029, 039, 043, 059) applies all rows in one edit. Rows only go down (FR-13 ratchet).
- **`.github/workflows/*`**: only serial tasks (005, 019, 029, 039, 043, 059, 060) touch them, each after `conflict-check`.
- **Office base factory** (`OfficeEndpointsContractTests.cs`): edited only by 010 (Phase 1) and 023 (Phase 2).
  **Quick-create factory** (`OfficeQuickCreateContractTests.cs`): edited only by 020. Any other task needing a change there escalates.
- **TASK-INDEX.md / POML status**: updated in the project worktree (friendly-nash-415e28), not on the conversion branches.

## Gates

- **010 → 011–014**: owner reviews and approves the pilot PR (recorded in `notes/decisions.md`).
- **Phase N → Phase N+1**: the previous close-out task is complete (its PRs merged and measured).
- **060**: not before 2026-12-16 and only with 7 consecutive days of green Tier 1 arch-tests runs, max ≤ 7.5 min, cited.
