# Current Task — spaarke-mda-darkmode-theme-r3

> State only. History: `notes/handoff-history/current-task-2026-12-08-before-051.md` (full log to 2026-12-08). Decisions: `notes/decisions.md`. Standing rules: project `CLAUDE.md`. The owner uses Remote Control: end each turn with the question and its choices in plain text.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3`, `work/spaarke-mda-darkmode-theme-r3` (pushed; master merged in at 2ac23fc398). |
| **Task** | 065 in progress (FULL, prescriptive). Local prep done; NO dev write yet. Owner decisions 2026-12-09: 063 (a) keep navigateTo (closed, 078d2b801b); host on all 12 main forms (decisions.md#form-host-forms). |
| **Owner questions** | Fix the 8 out-of-scope theme docs (list in notes/task-051-notes.md)? Remove unused spaarkeLight/spaarkeDark in UIC/theme/brand.ts? Document Upload in-app renderer (not proven by spike A; design decision)? |
| **Next action** | Write 1 (PCF import) DONE 20:42Z (FormWizardHost 1.0.0 new, VisualHost 1.4.44; first try refused by Dataverse, import-check defect fixed 33c72d66a2). uac-r2 gate: access OK for all 4 writes; upload only sprk_secure_child_ribbon.js via Deploy-WebResourceInline.ps1 (re-check live = pre-061 first); owe uac-r2 a secure-parent create smoke check (ids only). Write 2 (forms) DONE 22:01Z, read-back 13/13. Write 3 (ribbon scripts) DONE 22:10Z, read-back equal to repo. Write 4 (9 code pages) DONE ~02:10Z 12-10, read-back 9/9. ALL FOUR WRITES DONE. NEXT: owner go for UI checks that create test records on dev (per wizard + launch point in dark mode; fallback; list-view New unchanged; Document Upload known limit; Summarize Files stacking; form-in-dialog launch; lookup yield; Matter pre-link; auth error; K4: required-name save on Analysis/Invoice, collapsed first tab on Analysis/Event x2/Report Card, EventFormController on Assign Work) + uac-r2 smoke (secure Matter/Project child Event or Work Assignment via in-app host → secure + Secure Record Owners team; non-secure parent normal; report ids only). Then verification-phase-6.md, close (POML, TASK-INDEX, drift, board 32). |
| **CI hand-off** | PR #3936 (field-mapping-r1, CI for our Pester suites) fails on Linux: sparse checkout lacks SpaarkeMaster + ribbon-review paths; our test line 1844 needs `(?s)` regex. Sent to field-mapping-r1 2026-12-08 ~14:00Z, asked it to fold both into #3936; else open a one-line PR from `C:\code_files\spaarke-wt-r3-console-pr`. |
| **Open PR** | none. #3967 merged 2026-12-09 18:30Z (b186641ada); master merged back into this branch. |
| **Peers** | uac-r2 asked (2026-12-08) to resend a 065 question this session never sent; replied: no open request, 065 not started, will send one request on the owner's go. |
| **Board** | Project #3375, Tasks Completed 30 / Task Count 36 (064 cancelled). |

## Done recently
- 041 ✅ closed 2026-12-08 (criteria table at the end of `notes/deploy-041-theme-ribbon.md`). RibbonDiff re-export merged as #3920 (94a9f81cb2); Console + dialog resume merged as #3867 (0845921740). provisioning-r1 builds SpaarkeMaster 1.3.8.0 on the owner's go.
- field-mapping-r1 PR #3936 adds Set-ThemeSwitchRibbon.Tests.ps1 and Publish-SolutionComponents.Tests.ps1 to CI (owner-teams-script-tests, Pester 5.7.1). If either fails only on Linux, it is ours: fix and tell field-mapping-r1.

## Open tasks
- 045 🔄: every batch on dev; waits on owner decisions for held items (rebuild-list section 10: office-addins, external-spa, `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs).
- 046: live check on dev, both themes (needs 045). Must confirm: comma `flags` separator, `/main.aspx` top path; diff live sitemap against `notes/custom-page-list.md`.
- Phase 6: 063 (owner decision), 065. Opus for 060–062.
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
