# Current Task — spaarke-mda-darkmode-theme-r3

## Status: 045 in progress; deploys, smoke pass and Dark check done (2026-12-03)

## Active
- **003 Spike A (form-level wizard host) — in-progress, started 2026-12-03 on the owner's "start spike 003".** FULL rigor, opus @ high, prescriptive steps. Every dev write (steps 5, 6, 7, 10) needs its own owner go in the session; none given yet.
  - Step 0/1 done. Step 2 (Q1 hand-off paths + Q6 home-grid, researcher) and step 1 (Q2 React 16.14 API gaps, code-mapper) running as read-only agents.
  - Delegation decision (8.0): desk reviews delegated (independent, read-only); build and dev steps stay in the main session.
  - DONE 2026-12-03: step 1 (Q2 desk: no React 17+ API on the path; open = Fluent 9.68 vs platform 9.46.2, size; `notes/spikes/spike-a/desk-q2-react16.md`), step 2 + 9 desk (Q1: only documented route = PCF custom event `sprkOpenerReady` + form OnLoad `addEventHandler`, preview API; same-realm undocumented → live probe; Q6 possible with caveats; `notes/spikes/spike-a/research-q1-q6.md`).
  - DONE 2026-12-03: steps 3-4 (implementer). Host `Spaarke.Spike.SpikeAWizardHost` 0.0.1 builds; V1 (InAppWizardHost) bundle 1,321,621 B, V2 (CreateEventWizard only) 1,009,285 B, both under 5 MB; React/Fluent external. Zip `notes/spikes/spike-a/host/Solution/bin/SpaarkeSpikeAWizardHost_v0.0.1.0.zip` (gitignored). Spike script = live + 103 lines (`spikeRegisterHost`, opener first, else navigateTo); live `sprk_wizard_commands` byte-identical to src, copy + SHA in `revert/`. Host raises `sprkOpenerReady` on init and every updateView. Gap for 060: `InAppWizardHost` ignores entityType/entityId, so the in-app wizard opens without the Matter pre-linked (src change, not made). Undecided: commit `host/package-lock.json` (~600 KB)?
  - GO 1 DONE 2026-12-03 (owner "Go, import it"): `Import-SolutionScoped.ps1` imported `SpaarkeSpikeAWizardHost` 0.0.1.0 to spaarkedev1 at 16:12:58Z, scoped publish of 1 web resource, no tenant-wide publish. Verified: solution row, control `sprk_Spaarke.Spike.SpikeAWizardHost` 0.0.1, `cc_Spaarke.Spike.SpikeAWizardHost/bundle.js` 16:13:01Z. Revert (GO 4) deletes this solution.
  - GO 2 DONE 2026-12-03 (owner "Go, use a copy"): form "Matter main form (Spike A)" 4e939b06-38ef-f111-a5ed-00224829aef9 created by Web API (script `spikeA-go2.ps1` in the session scratchpad), host bound to `sprk_regardingrecordnumber` (not on the original form) in section `tab_overview_section_9` under MatterHeader; OnLoad handler `Spaarke.Commands.Wizards.spikeRegisterHost('sprk_regardingrecordnumber')` from `sprk_wizard_commands`, last; published sprk_matter only (16:38:58Z; no pending Matter changes beforehand). Original form not written.
  - GO 2b DONE 2026-12-03 (owner "Go, add it"): Matter Management (app 729afe6d-ca73-f011-b4cb-6045bdd8b757) lists its forms explicitly, so the copy was added with AddAppComponents and that app alone published (no pending app changes beforehand). Verified in the browser after a full reload: `&formid=4e939b06…` opens the copy; control `sprk_regardingrecordnumber` is `customcontrol:Spaarke.Spike.SpikeAWizardHost`; OnLoad raises the expected "Web resource method does not exist: Spaarke.Commands.Wizards.spikeRegisterHost" until GO 3. Form switcher still lists only "Matter main form" (client cache, not checked further).
  - GO 3 DONE 2026-12-03 (owner "Go, upload it"): live `sprk_wizard_commands` (e03039e0-d523-f111-88b5-7c1e520aa4df) still matched revert SHA b47c44d1…; spike uploaded (24,041 B, SHA 605d0f2d…), that web resource alone published 16:59:17Z, read-back SHA matches. First reload still ran the old file (client cache); next reload clean: no script error, log "[SpikeA] sprkOpenerReady handler attached … isTopWindow: false". Form/ribbon scripts load in `ClientApiFrame_*` iframes (same origin); `Spaarke.Commands.Wizards` with `spikeRegisterHost` lives in `ClientApiFrame_0`, not top.
  - GO 2c DONE (owner "Go, move it"): host row moved to the visible `tab_overview_section_matterinformation`, sprk_matter published 17:17:16Z (my GO 2 placement was in hidden `tab_overview_section_9`).
  - Step 8 live run DONE: Q1 hand-off WORKS (in-app Fluent dialog in the top document; normal form still uses navigateTo); PCF in top window, scripts in `ClientApiFrame_0`; top `React.version` = 17.0.2; Q5 pre-link gap confirmed. Full record: `notes/spikes/spike-a/live-run.md`.
  - GO 4 DONE (owner "Go, revert"): script restored (SHA b47c44d1… read back), copy removed from the app (RemoveAppComponents; the form delete is blocked until then) and deleted, control + bundle + solution deleted, sprk_matter and the app published. Verified clean.
  - MISSED: Q4 (BFF auth, network) and Q5 (side-pane lookup, email compose) were not tested before the revert. Note `notes/spikes/spike-a-form-host.md` written without a verdict. Next: owner go for a second live run (scripts `spikeA-go2.ps1`, `spikeA-go2-move.ps1`, `spikeA-go3.ps1`, `spikeA-go4.ps1` in the session scratchpad; copy them into `notes/spikes/spike-a/live/` before reuse). The GO 2 script must place the host in `tab_overview_section_matterinformation` directly, and the revert must RemoveAppComponents before deleting the form. Revert: delete the copy form (drops the app component), delete the spike solution, restore `sprk_wizard_commands` from `revert/`.
  - (old) Agent outputs: Q1/Q6 researcher writes `notes/spikes/spike-a/research-q1-q6.md`; Q2 code-mapper returns its API list in its report (copy it into the spike note). Uncommitted: only this file (current-task.md).
  - Next action: read both reports; if Q2 shows React 18+ APIs the wizard path cannot avoid, record Q2 = no and decide with the owner before building (escalation trigger 3). Otherwise step 3: build the spike host in `notes/spikes/spike-a/` from the MatterHeader skeleton, `npm run build:prod`, record sizes; step 4: spike script + read-only GET of live `sprk_wizard_commands` into `revert/`; then ask OWNER GO 1 (import spike solution).
- **004 Spike B — in progress (started 2026-12-03).** Owner chose the test table: "Use sprk_budget" (2026-12-03, step 1 done). Steps 2-4 done (fragment, fresh export in `pre-import/`, `ApplicationRibbon_spikeb.zip`, dry-run diff = only the five `sprk.SpikeB.*` elements). Import script could not handle the application ribbon (zip pre-flight + by-key ribbon lookup); owner chose "Fix script first": PR #3597 (`fix/publish-app-ribbon`, worktree `C:\code_files\spaarke-wt-fix-publish-app-ribbon`), read-only plan on dev verified. OWNER GO 1 (import) and GO 2 (revert) not given; check with uac-r2 that no other ribbon import runs at the same time. Background: which test table. Needs a table with no per-entity theme menu (11 tables have one: analysisoutput, analysisplaybook, communication, document, event, eventtodo, eventtype_ref, invoice, matter, project, workassignment), with a home-grid view, a main form, and a subgrid on some other form. Suggested `sprk_budget`.
- Session-wide (not this project): #1906 alert should close after tonight's client-tests run (fix #3587 merged 826d4949b8); BFF dev deploy waits on the owner's SHA in uac-r2.
- 045: every batch is on dev and byte-checked; log in `notes/rebuild-list.md` "Deploy log".
  - Smoke pass part 1 (surfaces load, 2026-12-01) and part 2 (Dark Mode Compliance, 2026-12-03, owner go): both PASS. Results in rebuild-list section 9.
  - Daily Briefing "Sign-in required": fixed by #3506 (#3491), live on dev since 2026-12-02 06:11Z, page loads (2026-12-03). Closed.
  - UpdateRelatedButton: pack step added (#3569), 1.0.2 imported to dev 2026-12-02 23:11Z.
  - Filed in passing: #3486, #3487, #3489, #3585 (SemanticSearch filter row clips labels).
  - **Next action**: owner decides the held items below; then close 045 (TASK-INDEX, POML `completed`, drift check, board 21).
- Held in 045, owner to decide (rebuild-list section 10): office-addins, external-spa, `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs.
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
