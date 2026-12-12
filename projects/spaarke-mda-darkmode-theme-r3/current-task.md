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

## Task 090 wrap-up — IN PROGRESS (owner "Continue" 2026-12-11)
- Pre-090 sweep DONE (commits 92898708a2 842d621d34 1394994ce9 abfd97048a dfd8470fa3); ThemeEnforcer control+solution+icon deleted from dev (owner OK). Dark chart check = owner (Theme menu Dark).
- 090 done so far: README/plan/spec complete + lessons-learned.md (8594330ef8); drift check clean; master overlap none; repo-cleanup: nothing to delete (spike code cited by FormWizardHost source; command-bars.json read by Pester).
- Final review (adversarial-reviewer, opus): 10 F + 6 K. FIXED in d0ad94cf59: #1 Event dialog dark contrast (+guard test), #4 stale "solution export" folder deleted, #5 README, #6 ThemeMenu JSDoc, #7 script header, #8 jsdom fallback, #9 tautological worklist test, #10 package-scope reason.
- OPEN owner (ADR-006 §6.5): #2 Event ribbon script calls BFF + status guard + 3 HTML dialogs (pre-existing Feb 2026; BFF calls added by r3) — recommend Path A + follow-up issue to rebuild as Code Pages; #3 sprk_ThemeMenu.js save-and-switch writes the record (rule 1a) — recommend Path C: refuse the switch while dirty, no save.
- OPEN owner: dev upload of the changed web resources (2 dialogs, event ribbon commands, ThemeMenu) — not yet uploaded.
- K list for notes/PR: K4 Document Discard-and-refresh not live-verified (hand check); K4 Save-and-switch may skip Dataverse write; K2 dialog-form-only dirty check; K2 setTheme .then no rejection handler; K4 SpaarkeMaster sprk_Document RibbonDiff lags dev; K stale refs in other projects notes.
- Test diet: general-purpose agent (sonnet) writing notes/test-diet-report.md — waiting. Then apply decisions.
- Next: owner answers -> apply ADR path, re-run Event + UIC tests, scoped re-check, test-diet apply, POML notes + status, TASK-INDEX ✅, drift check, /devops-project-sync; archive (closes #3375) and push/PR only on owner go.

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
