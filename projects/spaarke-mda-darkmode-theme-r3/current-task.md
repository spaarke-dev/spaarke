# Current Task — spaarke-mda-darkmode-theme-r3

## Status: initialized by `/project-pipeline`; tasks not started
## Active step: Step 5, Wave 1 running (owner go 2026-11-29)
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (pushed; no PR yet)

## State
- `spec.md`, `plan.md`, `README.md`, `CLAUDE.md` and `notes/decisions.md` written.
- 33 POMLs plus `tasks/TASK-INDEX.md`. Registered as Project #3375 under Epic #1299.
- ADR-006 split (owner, 2026-11-29): revision 2.2 = task 024, merged in task 020's PR; revision 2.3 = task 062, after spike A.
- Row added to `projects/INDEX.md`.
- The decomposition source is `notes/drafts/task-plan.md`.
- No code changed, nothing deployed. Every dev write needs the owner's go, each time.

## Open owner questions
1. ~~Theme-menu logo swap~~: resolved 2026-11-29. Kept as revision 2.2 item (d); new task 025 (FR-26) makes it black/white. `notes/decisions.md#logo`.
2. **Start execution?** Wave 1 is 001, 002, 010, 011, 012, 013. Spikes 003 and 004 need the owner present for dev writes.
3. **Later:** home-grid "New" behaviour (063) and the host choice, both decided by spike A.

## Gotchas
- design.md's "complies with ADR-050 (path C)" line is superseded by the spec's ADR Tensions (ADR-006 Path B).
- `src/solutions/SpaarkeAi/src/App.tsx` no longer has `DisplaySizeMenu` (removed 2026-08-03). Task 042 places the toggle in the `scaleBar` slot and records it as a spec wording deviation.
- `scripts/Export-ThemeRibbon.ps1` hard-codes paths in the main checkout. Task 002 adds parameters.
- `Deploy-AllWebResources.ps1` does not upload `sprk_ThemeMenu.js`. Use `scripts/Deploy-ThemeMenuJs.ps1` instead.

## Next action
Ask the owner questions 1 and 2; on a go, start Wave 1.

## Parallel Execution (Wave 1, started 2026-11-29)
- Sub-agents (implementer, sonnet): 002, 010, 011, 012, 013. They do not commit, and do not edit TASK-INDEX.md or this file.
- Main session: 001 (needs the owner signed in to dev in the browser).
- After the wave: review each diff, build UIC, run the tests, then commit per task.

