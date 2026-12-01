# Current Task — spaarke-mda-darkmode-theme-r3

## Status: 045 in progress; all go-approved deploys done (2026-12-01 ~10:17Z)

## Active
- 045: every batch is on dev and byte-checked (C, A3, A1, A2, B, then SemanticSearch 1.1.96 + `sprk_documentuploadwizard`, commit `ce8838987d`). Log and deviations: `notes/rebuild-list.md` "Deploy log". Owner said "Yes run the check" (2026-12-01 ~10:20Z): smoke pass IN PROGRESS in the browser pane (dev, Matter Management app 729afe6d-...).
  - Done: all 36 code pages open with content, no failed requests in our frames, no console errors tracing to our web resources. Platform noise ignored: UciError me-control-container, blob ERR_FILE_NOT_FOUND, cross-origin frame 404s, UCI `[storage] ... Does Not Exist` (deleted records), Copilot row summary 500.
  - PCF forms: Matter (RecordHeader 1.1.14, SemanticSearch 1.1.96, TrackingFieldTrio 1.0.70, ConversationPanel 1.18.9, VisualHost renders), Document (SpeDocumentViewer 1.0.31, RelatedDocumentCount renders), Message (RegardingResolver 1.6.8, CommunicationTimeline 1.0.7, MessageActions shows its placement notice). MatterHeader sits in a hidden section. 6 PCFs are on no dev form (CommunicationActions/Attachments/Connections, TimelineRegarding, DocumentRelationshipViewer, ScopeConfigEditor). `sprk_ThemeMenu.js` loads and inits (console log).
  - Expected-state pages: Reporting (no Reporting Access role), RecordFamily/Notepad/InvoiceReview/ApExport/DocumentRelationshipViewer/EventDetail (need launch data, show their own message).
  - OPEN: Daily Briefing shows "Sign-in required" (BFF 401/403; token fetch 200, no BFF request in the frame's resource list). Was checking whether uac-r2's BFF deploy (95a90cd362) explains it.
  - Filed in passing: #3486 (DataGrid raw headers/dates: metadata without attribute list), #3487 (Email page `_sprk_communication_value` on sprk_document), #3489 (dev Matter form RecordHeader layoutJson uses table names).
  - Not yet done: the POML's second ui-test (Dark: set Spaarke to Dark, reload one code page + one PCF form). Switching the theme writes the user preference, so ask the owner first.
  - **Next action**: settle Daily Briefing; log the smoke results in rebuild-list; ask owner about the Dark step; then close 045 (TASK-INDEX, POML `completed`, drift check, board 21) or keep open.
- Held in 045, owner to decide (rebuild-list section 10): office-addins, external-spa, UpdateRelatedButton (no `pack.ps1`), `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs.
- uac-r2 holds its SemanticSearch and upload-wizard deploys until master carries 1.1.96 (our PR); it deploys only the BFF.
- Waiting on the owner: spikes 003/004 (unblock 040/041, 051, 060-065). 051 also needs the "Enforced by" rows citing the 050 rule ids.
- intake-pipeline-r1 task 018 modal review sent (decisions.md 2026-11-30): RecordDecisions goes on task 061's inventory; the PR merging second deletes the DecisionItemWizard line from `scripts/quality/theme-guards.baseline.txt`.
- #3461 (hide-until-hover scrollbar) is on master and merged here; its ThreadList, PdfHighlightViewer and InvoiceSubmissionWizard baseline lines are already removed (`9689a36915`).
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (no PR yet)

## State
- 34 POMLs. Project #3375 (Epic #1299). 20 done (014 added 2026-11-30 from an owner report), 1 cancelled (064). Board Tasks Completed kept in step.
- Wave 1: 001 `c46d3d635e`, 002 `c4dd93ee5b`, 010 `81aecc3926`, 011 `3f87af404c`, 012 `0a3a538fdf`, 013 `7703b966cc`.
- Wave 2: 052 `9465ceeb8b`, 024 `a59fcaf32b`, 020 `a3ae4c8a43`, 033 `0ba54cb54f`.
- Wave 3: 031 `57dbfe9135`, 030 `0ca86f25fb`, 032 `c46599aa5d`, 021 `d170bb802b`.
- Serial: 022 `0b7a1fd14a`, 023 `64decb0ef9`, 025 `0cf90990c5`, 042 `a56769d10a` (023: detectors deleted, storage guarded, ribbon storage guarded). ThemeEnforcer retirement filed as DI-004 / #3418 (after 041 + 046). Task 046 must confirm live: comma `flags` separator, `/main.aspx` top path.
- 042 also rebuilds `sprk_communicationspage`, `sprk_invoicespage`, `sprk_kpiassessmentspage` at deploy (shared `DataGridPageShell`). Task 046 must diff the live sitemap against `notes/custom-page-list.md`.
- 014 (email bodies readable in dark mode) `ac8bfe212d`: 045 also rebuilds EmailPage, CommunicationReconciliation, SpaarkeAi, LegalWorkspace, sprk_communicationconversationpage and the CommunicationTimeline, CommunicationTimelineRegarding and CommunicationConversationPanel PCFs (list in `notes/task-014-notes.md`). Board Task Count field still says 33: fix to 34.
- Dev carries the 045 deploys; batches C, A1, A2, A3, B were built from merge `276df22730`, the last two items from `9689a36915`.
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
