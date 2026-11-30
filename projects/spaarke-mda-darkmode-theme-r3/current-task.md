# Current Task — spaarke-mda-darkmode-theme-r3

## Status: initialized by `/project-pipeline`; tasks not started
## Active step: project-pipeline Step 4.2 (GitHub registration), then wait for the owner before Step 5
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (pushed; no PR yet)

## State
- `spec.md`, `plan.md`, `README.md`, `CLAUDE.md` and `notes/decisions.md` written.
- 31 POMLs plus `tasks/TASK-INDEX.md`. Lint: 31 clean. Status drift: none.
- Row added to `projects/INDEX.md`.
- The decomposition source is `notes/drafts/task-plan.md`.
- No code changed, nothing deployed. Every dev write needs the owner's go, each time.

## Open owner questions
1. **When the ADR-006 theme-menu allowance merges.** It must land before or with 020/021/022, which change `sprk_ThemeMenu.js`. Task 062 is gated on spike A, and does not run at all if the spike fails. See TASK-INDEX "Open owner question".
2. **Start execution?** Wave 1 is 001, 002, 010, 011, 012, 013. Spikes 003 and 004 need the owner present for dev writes.
3. **Later:** home-grid "New" behaviour (063) and the host choice, both decided by spike A.

## Gotchas
- design.md's "complies with ADR-050 (path C)" line is superseded by the spec's ADR Tensions (ADR-006 Path B).
- `src/solutions/SpaarkeAi/src/App.tsx` no longer has `DisplaySizeMenu` (removed 2026-08-03). Task 042 places the toggle in the `scaleBar` slot and records it as a spec wording deviation.
- `scripts/Export-ThemeRibbon.ps1` hard-codes paths in the main checkout. Task 002 adds parameters.
- `Deploy-AllWebResources.ps1` does not upload `sprk_ThemeMenu.js`. Use `scripts/Deploy-ThemeMenuJs.ps1` instead.

## Next action
Finish registration (Step 4.2), then ask the owner questions 1 and 2.
