# Task Index — spaarke-mda-darkmode-theme-r3

> **Created**: 2026-11-29 by `task-create` (via `/project-pipeline`)
> **Total**: 36 tasks · Rigor: FULL 22 · STANDARD 13 · MINIMAL 1 (043, 044 added 2026-12-04, owner)
> Status tokens: `[open]` `[wip]` `[done]` `[escalated]` `[blocked]` `[cancelled]` `[deferred]` (task-create Step 5). After any status write run `pwsh scripts/check-task-status-drift.ps1`.

## Tasks

| ID | Title | Phase | Status | Dependencies | Parallel | Tier / effort |
|----|-------|-------|--------|--------------|----------|---------------|
| 001 | Capture Event wizard palette in both hosts (FR-01) | 0 Evidence and spikes | ✅ [done] | none | Group A | sonnet / high |
| 002 | Export the dev ApplicationRibbon into source (FR-02) | 0 Evidence and spikes | ✅ [done] | none | Group A | sonnet / high |
| 003 | Spike A: form-level wizard host on Matter (FR-03) | 0 Evidence and spikes | ✅ [done] PASS 2026-12-03 | none | main (owner go) | opus / high |
| 004 | Spike B: template-location ribbon on one table (FR-04) | 0 Evidence and spikes | ✅ [done] FAIL 2026-12-04 (040: owner decides per-table route) | 002 | main (owner go) | sonnet / high |
| 010 | WizardStepHeader + migrate 5 broken headers (FR-05) | 1 Shared-library fixes | ✅ [done] | none | Group A | sonnet / high |
| 011 | CSS color-scheme follows the theme (FR-06) | 1 Shared-library fixes | ✅ [done] | none | Group A | sonnet / high |
| 012 | Canonical thin scrollbars (FR-07) | 1 Shared-library fixes | ✅ [done] | none | Group A | sonnet / high |
| 013 | Tokens instead of hard-coded colours (FR-08) | 1 Shared-library fixes | ✅ [done] | none | Group A | sonnet / high |
| 014 | Email bodies readable in dark mode (owner, 2026-11-30) | 1 Shared-library fixes | ✅ [done] | 011, 013 | serial | sonnet / xhigh |
| 020 | Remove Auto; one resolution rule (FR-09, FR-10) | 2 Theme module | ✅ [done] | 011 | Group B | opus / high |
| 021 | Dataverse sync in useTheme; Console + LegalWorkspace (FR-11) | 2 Theme module | ✅ [done] | 020, 011 | Group C | opus / high |
| 022 | applyMdaTheme single MDA-only routine + parity test (FR-12) | 2 Theme module | ✅ [done] | 021 | serial | sonnet / xhigh |
| 023 | Theme module robustness (FR-13) | 2 Theme module | ✅ [done] | 022 | serial | sonnet / high |
| 024 | ADR-006 revision 2.2: theme-menu allowance (ADR Tensions row 2, FR-23) | 2 Theme module | ✅ [done] | none (same PR as 020) | main (.claude/) | opus / high |
| 025 | Header logo follows the theme (FR-26) | 2 Theme module | ✅ [done] | 022 | serial | sonnet / high |
| 030 | DocumentUploadWizard on the shared bootstrap (FR-14) | 3 Bypassing surfaces | ✅ [done] | 012, 020 | Group C | sonnet / high |
| 031 | No OS theme anywhere (FR-15) | 3 Bypassing surfaces | ✅ [done] | 013, 020 | Group C | sonnet / high |
| 032 | usePcfTheme in pcf-safe; adopt in 8 PCFs (FR-16) | 3 Bypassing surfaces | ✅ [done] | 011, 013, 020 | Group C | opus / high |
| 033 | VisualHost "+" dialog titles (FR-17) | 3 Bypassing surfaces | ✅ [done] | none | Group B | sonnet / high |
| 040 | Theme switch per table + command-bar standard + script (FR-18) | 4 Switch reach | ✅ [done] | 002, 004, 043 | serial | sonnet / xhigh |
| 041 | Import Theme switch + command bars on dev (FR-18) | 4 Switch reach | ✅ [done] | 040, 044, 022 | main (owner go) | sonnet / high |
| 042 | ThemeToggle on full-page code pages (FR-19) | 4 Switch reach | ✅ [done] | 011, 020, 021 | serial | sonnet / high |
| 043 | Ribbon review: keep / fix / remove, command-bar standard (owner, 2026-12-04) | 4 Switch reach | ✅ [done] | 002, 004 | main | sonnet / high |
| 044 | Command-bar standard per table, owner-approved (owner, 2026-12-04) | 4 Switch reach | ✅ [done] | 040, 043 | serial | sonnet / high |
| 045 | Rebuild and deploy client changes to dev (NFR-07) | 4 Deploy | ✅ [done] | 010–014, 020–023, 025, 030–033, 042 | main (owner go) | sonnet / high |
| 046 | Live verification on dev, both themes (SC-1..5, 8, 11) | 4 Deploy | ✅ [done] | 045, 041 | main | sonnet / high |
| 050 | Theme source-scan guards (FR-24) | 5 Guards and rules | ✅ [done] | 010–013, 020–023, 030–032 | serial | sonnet / high |
| 051 | One theme rule statement; docs (FR-23) | 5 Guards and rules | ✅ [done] | 020, 022, 040 | main (.claude/) | sonnet / high |
| 052 | r2 status correction (FR-25) | 5 Guards and rules | ✅ [done] | none | Group B | sonnet / medium |
| 060 | Form-level wizard host (FR-20) | 6 Record launches | ✅ [done] | 003 (pass), 010, 012 | Group D | opus / high |
| 061 | In-app record launch routing + fallback (FR-20) | 6 Record launches | ✅ [done] | 060, 030, 033 | serial | opus / high |
| 062 | ADR-006 revision 2.4: form-level wizard host (ADR Tensions row 1, FR-23) | 6 Record launches | ✅ [done] | 003 (pass), 060 | main (.claude/) | opus / high |
| 063 | Home-grid "New" decision (FR-21) | 6 Record launches | ✅ [done] | 003 | main (owner decision) | sonnet / high |
| 064 | Fluent version pin, only if drift (FR-22) | 6 Record launches | 🚫 [cancelled] | 001 | Group D | sonnet / high |
| 065 | Deploy phase 6 to dev and verify (FR-20) | 6 Record launches | ✅ [done] | 060–064 | main (owner go) | sonnet / high |
| 090 | Project wrap-up | Wrap-up | 🔲 [open] | all | serial | sonnet / high |

## Parallel Execution Plan

Concurrency cap: 6 agents per wave.

- **Wave 1** (parallel, 6 agents): 001, 002, 010, 011, 012, 013. Goal-eligible: NO. 001 and 002 are dev-read evidence tasks with no transcript-visible end state.
- **Wave 2** (parallel, 3 agents): 020, 033, 052. Prerequisite: 011 for 020, because both edit `themeStorage.ts`. 033 and 052 have none. Goal-eligible: YES. Condition: the UIC `npm test` and `npm run build` exit 0, the VisualHost `npm run build:prod` exits 0, and TASK-INDEX.md shows 020, 033 and 052 as `[done]`.
- **Main session, owner present**: 003 (spike A) any time; 004 after 002.
- **Main session, with Wave 2**: 024 (ADR-006 revision 2.2). Its files go in task 020's PR; that PR does not merge without them.
- **Wave 3** (parallel, 4 agents): 021, 030, 031, 032. Prerequisites: 020, 011, 012, 013. Goal-eligible: NO. 021 is a SpaarkeAi hot path, and the wave spans 8 PCF consumers.
- **Serial chain**: 022, then 023, then 042. They share `themeStorage.ts`, `useTheme.ts` and `App.tsx`. Goal-eligible: NO (1–2 task waves).
- **After 022**: 025 (logo; `sprk_ThemeMenu.js` only), alongside 023. Its PR merges after 020's, which carries ADR-006 revision 2.2.
- **After 004**: 043 (ribbon review, read-only; owner reviews one page), then 040, then 044 (approved command bars), then 041 (main, owner go; one import per table). Spike B failed: per-table route (decisions.md#ribbon-route).
- **After 023**: 050, then 051 (main, `.claude/`).
- **Deploy**: 045 (main, owner go), then 046.
- **Phase 6, only if spike A passes**: Group D (060; 064 cancelled by 001); then 061 with 062 (main, same PR); 063 (owner decision); then 065 (owner go). Goal-eligible: NO (deploy, ADR amendment, owner decisions).
- **Last**: 090.

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files touched | Safe to parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 001, 002, 010, 011, 012, 013 | none | Notes / ribbon export / step headers / bootstrap + DataGridPageShell + useTheme / scroller styles / colour sites. No overlap | ✅ Yes |
| B | 020, 033, 052 | 011 (020 only) | themeStorage + ThemeToggle + ThemeMenu.js / VisualHost / r2 docs | ✅ Yes |
| C | 021, 030, 031, 032 | 020, 011, 012, 013 | useTheme + App.tsx + LegalWorkspace / DocumentUploadWizard + wizard_commands.js / SpeDocumentViewer + EventCommands + todo_hide_tabnav / usePcfTheme + pcf-safe + 8 PCFs | ✅ Yes |
| D | 060 (064 cancelled) | 003 pass | Host PCF / wizard code-page package.json | ✅ Yes |

**How to execute a group:** confirm every prerequisite is complete. Invoke the Agent tool with one task-execute sub-agent per task, all in ONE message, using model = the task's `<model-tier>`. Wait for all of them to finish before starting the next group. Verify the build between waves (project-pipeline Step 5).

## Critical Path

002 → 004 → 043 → 040 → 044 → 041 → 046 (Theme switch reach), and 003 → 060 → 061/062 → 065 (record launches).
Theme module chain: 020 → 021 → 022 → 023 → 050.

## Main-session follow-ups

Sub-agents cannot write to `.claude/`, so the main session does these:
- after 032, update CAPABILITY-INDEX row 26 to name `usePcfTheme`, using the row text recorded in 032's notes;
- after 060, add the in-app host row (part of 062).

## ADR-006 timing (owner, 2026-11-29: split)

- Revision 2.2, the `sprk_ThemeMenu.js` allowance, is task 024. It merges in task 020's PR, before 021 and 022 change the script further.
- Revision 2.3, the form host, is task 062. It merges with 061 after spike A, and is cancelled if spike A fails.

## Header logo (owner, 2026-11-29)

The logo must be black in Light and white in Dark. The swap stays as item (d) of revision 2.2 (task 024), and task 025 makes it correct: `src` only, parsed flag, and the existing black logo `sprk_SpaarkeBlackFullLogoSVG` for Light. The app theme's logo setting has one logo, so it cannot switch.

## High-Risk Items

- 003 spike A: platform React 16/17 and Fluent under a PCF host, bundle size, ribbon-to-host hand-off.
- 041 ribbon import across every table: shared entity ribbons, behind the uac-r2 gate.
- 045 shared-library rebuild fan-out: every bundling code page and PCF must be rebuilt.
- 021 SpaarkeAi `App.tsx` hot path.
