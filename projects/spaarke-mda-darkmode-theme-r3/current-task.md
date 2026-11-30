# Current Task — spaarke-mda-darkmode-theme-r3

## Status: task 050 in main-session review (2026-11-30)

## Active
- **050** (theme source-scan guards): agent done, UNCOMMITTED. Files: `src/client/shared/Spaarke.UI.Components/src/__tests__/themeGuards.test.ts`, `scripts/quality/theme-guards.baseline.txt`, `notes/task-050-notes.md`; TASK-INDEX + POML show `[wip]`/in-progress.
  - Main-session fix in progress: narrow rule 4 (`wizard-hide-title`) to elements that carry an `embedded` attribute (modal wizards draw their own title, so no false positives). Then: add `embedded` to the must-fire fixtures, add a must-not-fire "modal WizardShell, no embedded", bump MIN_MUST_NOT_FIRE['wizard-hide-title'] to 13, update header line 19-20, remove the 3 modal-mode baseline lines (RuleWizard, InvoiceDecisionWizard, WizardFrame), keep DecisionItemWizard's.
  - Accept the `thin-scrollbar` cap 33 (>25 trigger): FR-07 scoped wizards/modals; task 012 notes planned the remainder; 011 makes native scrollbars dark. File one burn-down follow-up (DI-005) via project-defer-issue-tracking.
  - Then: run themeGuards + wizardLookupPatternGuard jest, commit 050, mark done, board 20, push.
- Waiting on the owner's go: 045 deploy; spikes 003/004 (unblock 040/041, 051, 060-065).
- intake-pipeline-r1 task 018 modal review sent (decisions.md 2026-11-30): RecordDecisions goes on task 061's inventory.
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (no PR yet)

## State
- 34 POMLs. Project #3375 (Epic #1299). 19 done (014 added 2026-11-30 from an owner report), 1 cancelled (064). Board Tasks Completed kept in step.
- Wave 1: 001 `c46d3d635e`, 002 `c4dd93ee5b`, 010 `81aecc3926`, 011 `3f87af404c`, 012 `0a3a538fdf`, 013 `7703b966cc`.
- Wave 2: 052 `9465ceeb8b`, 024 `a59fcaf32b`, 020 `a3ae4c8a43`, 033 `0ba54cb54f`.
- Wave 3: 031 `57dbfe9135`, 030 `0ca86f25fb`, 032 `c46599aa5d`, 021 `d170bb802b`.
- Serial: 022 `0b7a1fd14a`, 023 `64decb0ef9`, 025 `0cf90990c5`, 042 `a56769d10a` (023: detectors deleted, storage guarded, ribbon storage guarded). ThemeEnforcer retirement filed as DI-004 / #3418 (after 041 + 046). Task 046 must confirm live: comma `flags` separator, `/main.aspx` top path.
- 042 also rebuilds `sprk_communicationspage`, `sprk_invoicespage`, `sprk_kpiassessmentspage` at deploy (shared `DataGridPageShell`). Task 046 must diff the live sitemap against `notes/custom-page-list.md`.
- 014 (email bodies readable in dark mode) `ac8bfe212d`: 045 also rebuilds EmailPage, CommunicationReconciliation, SpaarkeAi, LegalWorkspace, sprk_communicationconversationpage and the CommunicationTimeline, CommunicationTimelineRegarding and CommunicationConversationPanel PCFs (list in `notes/task-014-notes.md`). Board Task Count field still says 33: run /devops-project-sync.
- Nothing deployed. Deploy lists for task 045 are in each `notes/task-0NN-notes.md` (PCF versions, web resources, code pages).
- 020 and 024 must merge in the same PR (ADR-006 revision 2.2 carries the theme-menu allowance).
- 020 changed one ebilling-r1 test (Worklist invoice review: dark URL flag with nothing stored now expects light). Tell ebilling-r1 in the PR.
- 021 fixed the preference table name everywhere (real table `sprk_userpreferences`, set `sprk_userpreferenceses`); #684 commented, the PR closes it. Decision: `decisions.md#pref-table`.
- After merge: close #3378 (031). DI-003 #3401 (spike page) stays open.
- `.claude/constraints/theme-consistency.md` still describes the old cascade: task 051 owns it. Task 050's guard: exclude `src/accelerators/` (review_visuals.py is a Python report, out of FR-15 scope) and list #3401 as a known remainder.

## Open owner questions
- Home-grid "New" (063) and host choice (spike A). Spikes 003 and 004 need the owner present for dev writes.

## Gotchas
- A fresh worktree needs `npm install --legacy-peer-deps --no-audit --no-fund` in each PCF / code page before its build (SemanticSearchControl, LegalWorkspace, the Communication PCFs, Spaarke.Visuals…). Restore the lock files the installs rewrite. A PCF build without its node_modules fails in ESLint on unrelated lines.
- Build `Spaarke.Auth` before the UIC build. VisualHost builds against the UIC: don't build it while the UIC is rebuilding.
- `sprk_spaarkefulllogoSVG` is grey in source; the black logo already exists (C05).
- Use a Python file in the scratchpad for bulk edits; many source files are CRLF, so normalise line endings in replacements.
- The dev Console Quick Start has no Create Event; Console wizard palette checks can use any in-app wizard (same provider).
- jsdom cannot resolve CSS variables: assert token colours on the style object, not on computed style.
