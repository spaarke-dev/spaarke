# Current Task — spaarke-mda-darkmode-theme-r3

> State only. History: `notes/handoff-history/current-task-2026-12-08-before-051.md` (full log to 2026-12-08). Decisions: `notes/decisions.md`. Standing rules: project `CLAUDE.md`. The owner uses Remote Control: end each turn with the question and its choices in plain text.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3`, `work/spaarke-mda-darkmode-theme-r3` (not pushed; master merged in at 9599d6887d). |
| **Task** | 051 — One theme rule statement; align patterns, ADR-021 table and docs (`tasks/051-theme-rules-and-docs.poml`) |
| **Rigor** | STANDARD (docs in `.claude/` and `docs/`; no code). Main session only (`.claude/`). |
| **Status** | in-progress, started 2026-12-08. Steps 1–6 DONE, committed 07c55a1b71 (all 7 files). Criteria met except #6 for `docs/adr/ADR-021-fluent-ui-design-system.md`. |
| **Blocked on owner** | Escalation trigger 3 fired: two ADR-021 (full) samples outside the theme table read `prefers-color-scheme` / build brand themes (packaging `index.tsx` sample; "Spaarke Theme Definitions"). Fix = ADR amendment, Path B (proposal in `notes/task-051-notes.md` "Escalation"). Also asked: fix the 8 out-of-scope docs listed there? Unused `spaarkeLight`/`spaarkeDark` in `UIC/theme/brand.ts`: remove? |
| **Next action** | On the owner's answer: apply the Path B edit (or record their path), then close 051 (POML `completed` + notes rework line, TASK-INDEX ✅, drift check, board Tasks Completed 27). Then next open task: 046 needs 045's held items; Phase 6 060 (Opus) is free to start. |
| **CI hand-off** | PR #3936 (field-mapping-r1, CI for our Pester suites) fails on Linux: sparse checkout lacks SpaarkeMaster + ribbon-review paths; our test line 1844 needs `(?s)` regex. Sent to field-mapping-r1 2026-12-08 ~14:00Z, asked it to fold both into #3936; else open a one-line PR from `C:\code_files\spaarke-wt-r3-console-pr`. |
| **Board** | Project #3375, Tasks Completed 26 / Task Count 36 (064 cancelled). |

## Done recently
- 041 ✅ closed 2026-12-08 (criteria table at the end of `notes/deploy-041-theme-ribbon.md`). RibbonDiff re-export merged as #3920 (94a9f81cb2); Console + dialog resume merged as #3867 (0845921740). provisioning-r1 builds SpaarkeMaster 1.3.8.0 on the owner's go.
- field-mapping-r1 PR #3936 adds Set-ThemeSwitchRibbon.Tests.ps1 and Publish-SolutionComponents.Tests.ps1 to CI (owner-teams-script-tests, Pester 5.7.1). If either fails only on Linux, it is ours: fix and tell field-mapping-r1.

## Open tasks
- 045 🔄: every batch on dev; waits on owner decisions for held items (rebuild-list section 10: office-addins, external-spa, `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs).
- 046: live check on dev, both themes (needs 045). Must confirm: comma `flags` separator, `/main.aspx` top path; diff live sitemap against `notes/custom-page-list.md`.
- 051: in progress.
- Phase 6: 060, 061, 062 (ADR-006 revision 2.4, form host), 063 (owner decision), 065. Opus for 060–062.
- 090 wrap-up (test-diet gate).

## Open owner questions
- Show Chart on Matter lists: set sprk_matter CanCreateCharts back to true (needs go), or drop Matter charts from the app.
- Navigator on Event, Document, To Do, Communication.
- Document form double Refresh (#3644).
- Report Card list: Refresh before Show Chart.
- Theme switch reloads the page: warn about unsaved edits?
- 045 held items (above). 063 Home-grid "New".

## Clean-up after the open tasks
- Delete duplicate ribbon files (MatterRibbons/customizations.xml, DocumentRibbons SendToIndex dupes, spaarke_containers AddMultiple CustomAction) after checking referencing scripts.
- Close #3641, #3642, #3644 when their rows are settled. ThemeEnforcer retirement DI-004 / #3418 after 046.
- Remove `C:\code_files\spaarke-wt-r3-console-pr` (Remove-WorktreeSafe.ps1) and `C:\code_files\spaarke-wt-fix-publish-app-ribbon`.
- Undecided: commit `notes/spikes/spike-a/host/package-lock.json` (~434 KB)?

## Gotchas
- A fresh worktree commit needs `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` (lint-staged needs prettier).
- `grep -r` under `notes/` is slow (spike node_modules): use `git grep`.
- Pester: ThemeSwitch/Publish/NativeCreate suites need 5.7.1; SpaarkePackageScope needs 3.4.0.
- Fresh worktree builds: `npm install --legacy-peer-deps --no-audit --no-fund` per PCF/code page; build `Spaarke.Auth` before the UIC.
