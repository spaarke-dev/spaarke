# Current Task — spaarke-mda-darkmode-theme-r3

## Status: task 022 done; next 023 (2026-11-30)

## Next action
- Task 023 (Theme module robustness, FR-13), `tasks/023-*.poml`, serial; then 042, and 025 (logo) is unblocked by 022.
- 023 should also cover: `sprk_ThemeMenu.js` `init` reads `localStorage` without try/catch (found in 022 review).
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (no PR yet)

## State
- 33 POMLs. Project #3375 (Epic #1299). 15 done, 1 cancelled (064). Board Tasks Completed kept in step.
- Wave 1: 001 `c46d3d635e`, 002 `c4dd93ee5b`, 010 `81aecc3926`, 011 `3f87af404c`, 012 `0a3a538fdf`, 013 `7703b966cc`.
- Wave 2: 052 `9465ceeb8b`, 024 `a59fcaf32b`, 020 `a3ae4c8a43`, 033 `0ba54cb54f`.
- Wave 3: 031 `57dbfe9135`, 030 `0ca86f25fb`, 032 `c46599aa5d`, 021 `d170bb802b`.
- Serial: 022 (see git log). ThemeEnforcer retirement filed as DI-004 / #3418 (after 041 + 046). Task 046 must confirm live: comma `flags` separator, `/main.aspx` top path.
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
