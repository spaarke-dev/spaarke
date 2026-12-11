# Current Task — spaarke-mda-darkmode-theme-r3

> State only. History: `notes/handoff-history/current-task-2026-12-08-before-051.md` (full log to 2026-12-08). Decisions: `notes/decisions.md`. Standing rules: project `CLAUDE.md`. The owner uses Remote Control: end each turn with the question and its choices in plain text.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:code_filesspaarke-wt-spaarke-mda-darkmode-theme-r3`, `work/spaarke-mda-darkmode-theme-r3`, fast-forwarded to master 604e525e59 (PR #4084 MERGED 2026-12-10 as 42b4147f15). |
| **Task** | 045 IN PROGRESS (held items, owner answered 2026-12-11). 046 ✅. Then 090 wrap-up. |
| **Owner questions** | Fix the 8 out-of-scope theme docs (list in notes/task-051-notes.md)? Remove unused spaarkeLight/spaarkeDark in UIC/theme/brand.ts? Document Upload in-app renderer (not proven by spike A; design decision)? |
| **Next action** | See "045 close-out (2026-12-11)" below. |
| **CI hand-off** | PR #3936 (field-mapping-r1, CI for our Pester suites) fails on Linux: sparse checkout lacks SpaarkeMaster + ribbon-review paths; our test line 1844 needs `(?s)` regex. Sent to field-mapping-r1 2026-12-08 ~14:00Z, asked it to fold both into #3936; else open a one-line PR from `C:\code_files\spaarke-wt-r3-console-pr`. |
| **Open PR** | none. #3967 merged 2026-12-09 18:30Z (b186641ada); master merged back into this branch. |
| **Peers** | uac-r2 asked (2026-12-08) to resend a 065 question this session never sent; replied: no open request, 065 not started, will send one request on the owner's go. |
| **Board** | Project #3375, Tasks Completed 33 / Task Count 36 (064 cancelled). |

## 045 close-out (2026-12-11, owner answers; decision 14 in notes/decisions.md#command-bar-d14)
- DONE on dev: external SPA (tag external-spa-dev-604e525e59, run 48723492224); 4 eBilling pages (byte-identical to master builds); sprk_ThemeMenu.js unsaved-edits prompt (live-checked: prompt shows, Cancel changes nothing); Event script + 3 dialogs uploaded (sprk_event_ribbon_commands.js, sprk_event_{complete,reschedule,reassign}_dialog.html); icons sprk_/icons/cmd/download.svg + lock-closed.svg.
- Office add-ins: built locally, owner releases (dispatch deploy-office-addins.yml). Gap to report: workflow paths miss aliased UIC sources.
- Report Card: no change (list bar already matches Budget).
- IMPORTED 2026-12-11 (uac-r2 slot granted): Set-ThemeSwitchRibbon -Apply for sprk_document + sprk_event APPLIED and VERIFIED rc=0. Server ribbon (RetrieveEntityRibbon) shows Spaarke Delete/Refresh with icons, platform Delete/Refresh gone, Event Complete/Reschedule/Reassign present.
- LIVE-VERIFIED 2026-12-11 after owner ran Regenerate ribbon metadata (job 13:46-13:50Z, success): Document form bar = Save, Check Out (lock-closed), Save & Close, Deactivate, Delete (Spaarke, delete.svg), Refresh (Spaarke, refresh.svg), Download, Send to Index, New Document; no platform Delete/Refresh. Event form overflow has Complete/Reschedule/Reassign with icons. TEST event 171b8d24: Reschedule to 10/9 via BFF worked (banner + form refresh), restored to 10/2; Reassign dialog shows matter attorney + paralegal + Other, cancelled; Complete dialog opens, cancelled. Record left Draft, due 10/2, not dirty. uac-r2 accepted 9/9 verifiers, slot released.
- uac-r2 verifiers x3 running (log scratchpad/uac-verify.log); send results to uac-r2 (local_54acf7b0-9732-48a1-aa4c-2d840ded57e5) when done. Its conditions: Spaarke Delete/Refresh kept (checked), enable rules display-only, stop+tell on partial failure.
- Review (opus) findings fixed: c6fe53895a (Event: webresourceName, navigateTo rejection alert, status guard via retrieveRecord, refresh-failure message, topmost close button; 83/83), d5c671c20a (jsdom devDep), 27a2452f6e (Document Refresh asks and never saves, 1.28.4; theme init defers reload on dirty form). All 6 web resources re-uploaded + published.
- Open known limits from review: K1 theme save-fail silent if OnSave preventDefault without notice; K1 only ribbon form checked for dirty (dialog over dirty page); K hand-built HTML dialogs (not SprkModal; classic ribbon page cannot import React).
- Known limits: Complete stays enabled on completed events (statuscode not on form; server 400s). Cancel not on ribbon (no BFF route); CancelEvent code still writes via Xrm.WebApi (unused). Pester 6.2 breaks tests/scripts/Set-ThemeSwitchRibbon.Tests.ps1 locally (use Import-Module Pester -RequiredVersion 5.7.1; 256/256 pass); CI does not run it.
- Then: notes/verification, close 045, run 090 (test-diet), board sync, clean-up list below, push + PR.

## Done recently
- 046 ✅ 2026-12-10: all SC rows PASS. D-046-1 (PCF portals had no color-scheme) fixed with a static class from `getColorSchemeClassName()` on every PCF FluentProvider, guard rule 9 `pcf-color-scheme`. 18 PCFs + 2 review-fix rebuilds imported on dev and confirmed; live recheck PASS in Dark and Light; C21 To Do save PASS (TEST record kept). CommunicationConversationPanel 1.18.16 (after #4010) is on dev and checked live too.14 carries messaging-communication-app-r4 work not on master) — give it the class when that branch merges and redeploys. Found in passing: DI-007 #4053, DI-008 #4059 (uac-r2 TrackingFieldTrio `sprk_issecure` read on To Do).
- 041 ✅ closed 2026-12-08 (criteria table at the end of `notes/deploy-041-theme-ribbon.md`). RibbonDiff re-export merged as #3920 (94a9f81cb2); Console + dialog resume merged as #3867 (0845921740). provisioning-r1 builds SpaarkeMaster 1.3.8.0 on the owner's go.
- field-mapping-r1 PR #3936 adds Set-ThemeSwitchRibbon.Tests.ps1 and Publish-SolutionComponents.Tests.ps1 to CI (owner-teams-script-tests, Pester 5.7.1). If either fails only on Linux, it is ours: fix and tell field-mapping-r1.

## Open tasks
- 045 🔄: every batch on dev; waits on owner decisions for held items (rebuild-list section 10: office-addins, external-spa, `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs).
- Not checked live by 046 (not criteria): `flags` comma-joining with another flag (unit-tested in `buildMdaThemeUrl`), and a diff of the live sitemap against `notes/custom-page-list.md`.
- 090 wrap-up (test-diet gate).

## Open owner questions
- None open: all answered 2026-12-11 (see 045 close-out).

## Clean-up after the open tasks
- Delete duplicate ribbon files (MatterRibbons/customizations.xml, DocumentRibbons SendToIndex dupes, spaarke_containers AddMultiple CustomAction) after checking referencing scripts.
- Close #3641, #3642, #3644 when their rows are settled. ThemeEnforcer retirement DI-004 / #3418 (046 is done: now unblocked).
- Remove `C:\code_files\spaarke-wt-r3-console-pr` (Remove-WorktreeSafe.ps1) and `C:\code_files\spaarke-wt-fix-publish-app-ribbon`.
- Undecided: commit `notes/spikes/spike-a/host/package-lock.json` (~434 KB)?

## Gotchas
- A fresh worktree commit needs `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"` (lint-staged needs prettier).
- `grep -r` under `notes/` is slow (spike node_modules): use `git grep`.
- Pester: ThemeSwitch/Publish/NativeCreate suites need 5.7.1; SpaarkePackageScope needs 3.4.0.
- Fresh worktree builds: `npm install --legacy-peer-deps --no-audit --no-fund` per PCF/code page; build `Spaarke.Auth` before the UIC.
