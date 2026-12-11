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

## 045 close-out (2026-12-11, owner answers)
- Office add-ins: owner says no regular release → BUILT locally (Spaarke.Auth + office-addins, workflow env values, rc 0). Owner releases (dispatch deploy-office-addins.yml). Manifests unchanged (Outlook 1.0.24.0, Word 1.0.10.0). Gap to report: the workflow's paths filter misses the aliased UIC sources (SendEmailPane/EmailComposer, LookupField, guid, MicrosoftToDoIcon); LookupField changed after the last add-in deploy. Uncommitted: office-addins/package-lock.json (+esbuild devDep line from npm install).
- External SPA: DEPLOYED dev from tag external-spa-dev-604e525e59 (run 48723492224 success); rollback tag external-spa-dev-rollback-1d1f0c481e; live checks 200/200/CSP OK.
- eBilling pages: all four exist on dev (sprk_invoicereviewpage 12-04; sprk_apexport, sprk_recordprocedures, sprk_invoicefiles 12-07). Building from master (bg task) to compare and upload with scripts/Deploy-WebResourceInline.ps1 where they differ. No form references sprk_recordprocedures (owner: "complete the ebilling code pages").
- EventCommands: an implementer agent (opus, background) is rewriting Complete/Cancel/Reschedule/Reassign to call BFF /api/v1/events/{id}/complete and /due-assignee, wiring the 3 dialogs via navigateTo + sessionStorage, adding buttons to SpaarkeMaster sprk_Event RibbonDiff, tests. It does NOT deploy. Main session then uploads JS + 3 dialogs and imports the Event ribbon (no concurrent ribbon imports). Stale sprk_name → sprk_eventname.
- Document command bar (owner): keep custom Refresh (clears checkout cache) + custom Delete (BFF delete removes SPE file); hide OOB Delete (Mscrm.Form.sprk_document.Delete) and OOB Refresh (RefreshModernButton); add ModernImage to every legacy-image button (icons in sprk_/icons/cmd/: refresh, delete, open-web, open-desktop, export, document-search, edit; AccessLock; Accept/Cancel). Folds into #3644.
- Report Card list: order its grid commands like other tables (Refresh before Show Chart).
- Theme switch: warn about unsaved edits before the reload (owner: yes).
- Owner: charts stay off (no more work), Navigator off on Event/Document/To Do/Communication, 063 stays.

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
