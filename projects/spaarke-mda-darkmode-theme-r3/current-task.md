# Current Task — spaarke-mda-darkmode-theme-r3

## Status: 040 done (2026-12-04); 045 held items with owner; next 044 then 041

## Active
- **003 Spike A: ✅ done, Verdict: PASS (2026-12-03).** Owner: "Yes, scope into 060". Note `notes/spikes/spike-a-form-host.md`; detail `notes/spikes/spike-a/live-run.md`. Dev fully reverted and verified (22:53:15Z). Task 060 POML now carries: opener published on window.top (no form OnLoad registration), side-pane backdrop fix (step 4.1, ADR-050 constraint, criteria, UI test), record pre-link (step 4.2). Phase 6 unblocked (060 still needs 010, 012). Undecided: commit `notes/spikes/spike-a/host/package-lock.json` (~434 KB)? Minor for 060: template menu opens partly above the viewport.
- **004 Spike B: ✅ done, Verdict: FAIL (2026-12-04).** Template-location action reached the server ribbon but never the app's ribbon feed (3 checks to 3.5 h, after owner Publish All). Owner: "Yes, fail and revert". GO 1 00:47Z, GO 2 revert 04:36–04:39Z, dev verified clean. Note `notes/spikes/spike-b-template-ribbon.md` (verdict "template locations usable for FR-18: no"). **Task 040 escalation trigger fires**: per-table route (plan Risk Register row 2) is the owner's decision; also a list-view button needs a group the app keeps (Management), not the empty Actions group. Fix worktree `C:\code_files\spaarke-wt-fix-publish-app-ribbon` can be removed with Remove-WorktreeSafe.ps1.
- Session-wide (not this project): #1906 alert should close after tonight's client-tests run (fix #3587 merged 826d4949b8); BFF dev deploy waits on the owner's SHA in uac-r2.
- 045: every batch is on dev and byte-checked; log in `notes/rebuild-list.md` "Deploy log".
  - Smoke pass part 1 (surfaces load, 2026-12-01) and part 2 (Dark Mode Compliance, 2026-12-03, owner go): both PASS. Results in rebuild-list section 9.
  - Daily Briefing "Sign-in required": fixed by #3506 (#3491), live on dev since 2026-12-02 06:11Z, page loads (2026-12-03). Closed.
  - UpdateRelatedButton: pack step added (#3569), 1.0.2 imported to dev 2026-12-02 23:11Z.
  - Filed in passing: #3486, #3487, #3489, #3585 (SemanticSearch filter row clips labels).
  - **Next action**: owner decides the held items below; then close 045 (TASK-INDEX, POML `completed`, drift check, board 21).
- Held in 045, owner to decide (rebuild-list section 10): office-addins, external-spa, `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs.
- uac-r2 holds its SemanticSearch and upload-wizard deploys until master carries 1.1.96 (our PR); it deploys only the BFF.
- **043 ribbon review ✅ done** (e5053b11de, Sonnet agent, read-only): `notes/ribbon-review.md` (13 owner decisions in section 10, 8 DRAFT issues in section 11, NOT filed) + `notes/ribbon-review/command-bars.json` (3.6 MB; 119 tables x HomepageGrid/Form/SubGrid; `current` = every button the app feed defines, display rules NOT evaluated, so it over-lists vs what users see; `proposed` carries change/needs/basis; Matter/Project = basis owner-stated). Known data gaps: relabel rows keep the old label ("+New Matter"), the Matter form has no explicit `Create` group element (members marked change=group). **Review page published 2026-12-04**: https://claude.ai/artifact/LX9QXPcfWgj34aodbDXvSv (328 changes on 32 tables, codes like matter-F12, 13 decisions with recommendations; built from command-bars.json by scratchpad compact.ps1). **Owner answered 2026-12-04** (decisions.md#ribbon-review-answers: To Do = Microsoft To Do icon, rest as recommended). Issues filed: #3641-#3645, comments on #3393 and #3256. **040 done (Sonnet agent, 2026-12-04; notes `notes/task-040-notes.md`):** `infrastructure/dataverse/ribbon/ThemeSwitch/` (template, 103-table list, command-bar standard schema + empty file, `Set-ThemeSwitchRibbon.ps1`, README, fixtures), 74 Pester tests pass, stale theme sources removed, nothing written to Dataverse. Open for the main session: `account`/`email` not on the table list (no navigation entry found), `.claude/skills/ribbon-edit/SKILL.md` example ids, first `-Apply` creates dev solution `SpaarkeThemeSwitchRibbons`. **040 and 044 done (040 109124771f + review fixes e9de60811e, 9d97cef6ce; 044 bb8e2ab60e, 1a9559b8c9; follow-up 1e2029524d: move kind, icons in SpaarkeMaster sprk_/icons/cmd/). Pester 228/228 (Pester 5.7.1 only); dry run 338 applied, 39 held for #3641/#3642/#3643/#3644 agreements. Owner keeps the 6 decision-10 hides. Issue #3647 filed. 041 IN PROGRESS (notes/deploy-041-theme-ribbon.md): step 2 live dry run passed; sprk_ThemeMenu.js uploaded+published 17:38Z (owner go); Matter pilot -Apply (owner go; uac-r2/ebilling-r1/field-mapping-r1 clear) STOPPED before any import: pending unpublished change on the Matter main form (systemform 4fa382f2-c273-f011-b4cb-6045bdd6a665) is not ours (D-103). Dev ribbons unchanged, no SpaarkeThemeSwitchRibbons solution, slot released to uac-r2. Pilot inputs in scratchpad pilot/ (tables-matter.json, standard-matter.json; regenerate with pilot/mk.ps1). OPEN OWNER QUESTION: clear that form change first, or re-run with -AllowPendingCollateral? Then: re-ask uac-r2 for the slot, re-run the pilot, -Verify -BeforeList with several RetrieveEntityRibbon reads (cache lag), browser check of Matter, then owner go for the other 106 tables. #3643 needs the field-mapping condition (decisions.md#native-create-condition).** Board Tasks Completed = 23.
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
