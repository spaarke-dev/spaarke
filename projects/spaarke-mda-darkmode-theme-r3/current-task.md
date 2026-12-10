# Current Task — spaarke-mda-darkmode-theme-r3

> State only. History: `notes/handoff-history/current-task-2026-12-08-before-051.md` (full log to 2026-12-08). Decisions: `notes/decisions.md`. Standing rules: project `CLAUDE.md`. The owner uses Remote Control: end each turn with the question and its choices in plain text.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3`, `work/spaarke-mda-darkmode-theme-r3` (pushed; master merged in at 2ac23fc398). |
| **Task** | 046 IN PROGRESS (STANDARD, prescriptive). Note `notes/verification-phase-1-4.md`: SC-1/2/3/4/5/8/11 and every ✔ regression row run 2026-12-10 — all PASS except D-046-1 (PCF portals miss color-scheme); C18 not runnable live (no forced-colors emulation; unit-tested); C21 save not run (needs owner go); C11/C22/C23 n/a (held). D-046-2 double asterisk filed DI-007 #4053. D-046-3 (hosts that set no color-scheme) = owner decision. |
| **Owner questions** | Fix the 8 out-of-scope theme docs (list in notes/task-051-notes.md)? Remove unused spaarkeLight/spaarkeDark in UIC/theme/brand.ts? Document Upload in-app renderer (not proven by spike A; design decision)? |
| **Next action** | OWNER WENT 2026-12-10 for: (1) rebuild+import the D-046-1 PCFs on dev, (2) extend the fix to every PCF host, (3) save a To Do (C21) and similar save tests. IN PROGRESS (uncommitted): shared getColorSchemeClassName() in UIC utils/themeStorage.ts (static classes sprk-color-scheme-dark/light, one injected style); usePcfTheme uses it; className added to RecordHeader, RecordSection, VisualHost, SpeDocumentViewer (+Host), ScopeConfigEditor (index + ScopeEditorShell), SemanticSearch, RelatedDocumentCount, UpdateRelatedButton, TrackingFieldTrio; new guard rule 9 pcf-color-scheme in themeGuards.test.ts with controls. NEXT: run themeGuards + usePcfTheme tests green, add themeStorage test for getColorSchemeClassName, UIC tsc, commit; then pcf-deploy (version bumps, build:prod) and import all 20 PCFs (10 D-046-1 + 10 D-046-3); recheck Dark on dev (wizard date input, Matter form providers); save one To Do from its dialog; close 046 (TASK-INDEX, POML, board 33, reset current-task); restore owner theme Light. |
| **CI hand-off** | PR #3936 (field-mapping-r1, CI for our Pester suites) fails on Linux: sparse checkout lacks SpaarkeMaster + ribbon-review paths; our test line 1844 needs `(?s)` regex. Sent to field-mapping-r1 2026-12-08 ~14:00Z, asked it to fold both into #3936; else open a one-line PR from `C:\code_files\spaarke-wt-r3-console-pr`. |
| **Open PR** | none. #3967 merged 2026-12-09 18:30Z (b186641ada); master merged back into this branch. |
| **Peers** | uac-r2 asked (2026-12-08) to resend a 065 question this session never sent; replied: no open request, 065 not started, will send one request on the owner's go. |
| **Board** | Project #3375, Tasks Completed 32 / Task Count 36 (064 cancelled). |

## Done recently
- 041 ✅ closed 2026-12-08 (criteria table at the end of `notes/deploy-041-theme-ribbon.md`). RibbonDiff re-export merged as #3920 (94a9f81cb2); Console + dialog resume merged as #3867 (0845921740). provisioning-r1 builds SpaarkeMaster 1.3.8.0 on the owner's go.
- field-mapping-r1 PR #3936 adds Set-ThemeSwitchRibbon.Tests.ps1 and Publish-SolutionComponents.Tests.ps1 to CI (owner-teams-script-tests, Pester 5.7.1). If either fails only on Linux, it is ours: fix and tell field-mapping-r1.

## Open tasks
- 045 🔄: every batch on dev; waits on owner decisions for held items (rebuild-list section 10: office-addins, external-spa, `sprk_recordprocedures`, `sprk_invoicefiles`, the three event dialogs).
- 046: live check on dev, both themes (needs 045). Must confirm: comma `flags` separator, `/main.aspx` top path; diff live sitemap against `notes/custom-page-list.md`.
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
