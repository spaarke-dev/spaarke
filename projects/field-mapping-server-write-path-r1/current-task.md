# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-08. Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1`. |
| **Status** | Every task ✅ (090 closed 2026-12-08). Project Complete in README and `projects/INDEX.md`. |
| **Merged** | #3917 (docs), #3923 (project close-out), #3922 (close-out fixes; reopened 2026-12-08 after #3923's "fixes: #3922" body line closed it unmerged). |
| **Open PR** | None yet. **Active (owner go 2026-12-10: "Yes, fix DI-017")**: DI-017 (#2556), a to-do filed under a report card takes the report card's owner. Worktree `C:\code_files\spaarke-wt-fm-di017`, branch `fix/di-017-todo-reportcard-regarding` from master ebbccf8e1a; nothing edited yet. Fix: add `["sprk_reportcard"] = "sprk_regardingreportcard"` to `TodoRegardingBuilder.RegardingLookupByEntity` (11 → 12; column is live, client already writes it; the resolver reads the map, so no do-not-edit file changes). Then flip the parity test `RouteCreatePreCreateStampTests` (~:376, `RouteCreate_AToDoWithItsPairNamingATeamOwnedReportCardInX_…` and the one above it, which pins "derived matter ranks above the report card") to the new owner, check `TodoGenerationServiceTests` (iterates `AllRegardingLookups`) and `OfficeSaveNoTargetContainerContractTests` ~:364. FULL rigor: build, filtered BFF tests (`scripts/verify-suites.sh` or a filter), ArchTests without --no-build, one adversarial review (ownership → two), uac-r2 review (owner change on existing report-card to-dos via the reconciler: count them on dev read-only, release note). Then PR "Closes #2556", update DI-017. Earlier: #3975 merged. |
| **Worktrees left** | None besides this one (the #3975 worktree and branch are removed). This branch has commits after #3923 (state notes only); they reach master with the next project-branch merge. |
| **Waiting on peers** | word-add-in-r1: PR #3987 (#3879, DI-062) reviewed 2026-12-09 at head 2249ffa0fd, no blocking finding; it takes nits 1 and 3 after uac-r2's review (CI on that head never ran: GitHub billing block, sent to the owner). data-onboarding-r1: task 015 diff (after its owner's WP-7 decision). |
| **Dev state** | BFF candidate 76 (e9d1161deb = a1af4ab364 + master b8038a79ca) LIVE + GATE PASS (uac-r2, 2026-12-10 15:23Z; rollback a1af4ab364). The MAT-000121 timings were taken on candidate 68. The five standalone Create wizard pages (Matter, Project, Event, To Do, Work Assignment) are deployed from master d2b48b089e (2026-12-08 22:46Z, owner go). |
| **Done 2026-12-08** | Matter re-time: MAT-000121, PostCreate 805 ms (was 6,378), total 3,319 ms (was 8,963), `MakerGrantSkipped` logged (`notes/create-latency-design-2026-12-07.md` §7). DI-063 and DI-064 verified on dev (`notes/defer-issues.md`). uac-r2 got the BEFORE and AFTER notices. |

## Open owner questions

1. (Answered 2026-12-08: keep the test records — MAT-000121 (79168f39-e1b8-48ca-915b-46320e6a1cdc), document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its SPE file, and the sent-email record. They stay on dev like MAT-000117–120.)
2. (Answered 2026-12-08: DI-013 scripts deleted; PR #3975 merged at c73bc9803d.)

## Peers

- uac-r2 pipe `…568d3fb43b5602972c48a1a466d88509`. word-add-in-r1 by name. theme r3 pipe `…8fd73ffee6160bf90797e5aaf7aa6cca` (PR #3920 ribbon re-export; will send merge commit — verify it). data-onboarding-r1: its bulk writer stays outside the Task 061 scan, covered by uac-r2's census Seam entry and its own send guard (014, dbca49b552); no edit here. It will send the diff of onboarding task 015, the guard that its mapping and stamp steps call the same code as `RecordCreationService` with no copy, for this project's review before it lands (waits on its owner's WP-7 decision).

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
