# Current Task — spaarke-mda-darkmode-theme-r3

## Status: initialized by `/project-pipeline`; tasks not started
## Active step: pipeline Steps 0–4.2 done; waiting for the owner before Step 5 (execution)
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (pushed; no PR yet)

## State
- `spec.md`, `plan.md`, `README.md`, `CLAUDE.md` and `notes/decisions.md` written.
- 32 POMLs plus `tasks/TASK-INDEX.md`. Registered as Project #3375 under Epic #1299.
- ADR-006 split (owner, 2026-11-29): revision 2.2 = task 024, merged in task 020's PR; revision 2.3 = task 062, after spike A.
- Row added to `projects/INDEX.md`.
- The decomposition source is `notes/drafts/task-plan.md`.
- No code changed, nothing deployed. Every dev write needs the owner's go, each time.

## Open owner questions
1. **Theme-menu logo swap.** `sprk_ThemeMenu.js` `updateLogo`/`initLogo` change app header DOM; revision 2.2 does not cover it. Keep as a named exception, remove, or use the app theme's logo setting? Needed before task 020's PR merges.
2. **Start execution?** Wave 1 is 001, 002, 010, 011, 012, 013. Spikes 003 and 004 need the owner present for dev writes.
3. **Later:** home-grid "New" behaviour (063) and the host choice, both decided by spike A.

## Gotchas
- design.md's "complies with ADR-050 (path C)" line is superseded by the spec's ADR Tensions (ADR-006 Path B).
- `src/solutions/SpaarkeAi/src/App.tsx` no longer has `DisplaySizeMenu` (removed 2026-08-03). Task 042 places the toggle in the `scaleBar` slot and records it as a spec wording deviation.
- `scripts/Export-ThemeRibbon.ps1` hard-codes paths in the main checkout. Task 002 adds parameters.
- `Deploy-AllWebResources.ps1` does not upload `sprk_ThemeMenu.js`. Use `scripts/Deploy-ThemeMenuJs.ps1` instead.

## Next action
Ask the owner questions 1 and 2; on a go, start Wave 1.
