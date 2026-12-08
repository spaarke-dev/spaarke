# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-08. Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1`. |
| **Status** | Every task ✅ (090 closed 2026-12-08). Project Complete in README and `projects/INDEX.md`. |
| **Merged** | #3917 (docs), #3923 (project close-out), #3922 (close-out fixes; reopened 2026-12-08 after #3923's "fixes: #3922" body line closed it unmerged). |
| **Open PR** | None. #3936 (CI: NativeCreate, ThemeSwitch and solution-publish Pester suites in the Pester 5.7.1 job) merged 2026-12-08 at e9e9596a66; its worktree and branch are removed. SpaarkePackageScope stays out (#2594). |
| **Worktrees left** | None besides this one. This branch has commits after #3923 (state notes only); they reach master with the next project-branch merge. |
| **Waiting on peers** | word-add-in-r1: #3879 (DI-062) PR link for review of the field-mapping side. data-onboarding-r1: task 015 diff (after its owner's WP-7 decision). |
| **Dev state** | Candidate 66 (5e9f2c610c) LIVE + GATE PASS (uac-r2). |

## Open owner questions

1. (Answered 2026-12-08: #3936 merged.)
2. Matter re-time + DI-063/064 browser check: owner said yes 2026-12-08 (one Create Matter run from PRJ-000044, one test PDF, notification email to the owner only, project kept in place, cleanup only on a later yes). First attempt cancelled at Enter Info, nothing created: the standalone `sprk_creatematterwizard` on dev predates #3900 (deployed 2026-12-07 02:53Z). The Console needs no deploy (CI ships it on every master push; #3900 live there).
3. Go for a wizard-page deploy to dev: clean origin/master worktree, build the five Create wizards #3900 touches (Matter, Project, Event, To Do, Work Assignment), run `scripts/Deploy-WizardCodePages.ps1` (it skips pages without a built dist). Then redo the run in item 2.
4. DI-013: delete the two `scripts/backfill-multi-container-multi-index/` scripts (contradict FR-40) or keep with a warning?

## Peers

- uac-r2 pipe `…568d3fb43b5602972c48a1a466d88509`. word-add-in-r1 by name. theme r3 pipe `…8fd73ffee6160bf90797e5aaf7aa6cca` (PR #3920 ribbon re-export; will send merge commit — verify it). data-onboarding-r1: its bulk writer stays outside the Task 061 scan, covered by uac-r2's census Seam entry and its own send guard (014, dbca49b552); no edit here. It will send the diff of onboarding task 015, the guard that its mapping and stamp steps call the same code as `RecordCreationService` with no copy, for this project's review before it lands (waits on its owner's WP-7 decision).

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
