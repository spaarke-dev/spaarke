# Task 063 notes — Home-grid "New" decision

Closed 2026-12-09. Decision: option (a), keep `navigateTo` (owner, verbatim "(a) Keep navigateTo"). Entry: `notes/decisions.md#home-grid-new`.

- Spec Unresolved Question 1 (FR-21) is resolved by this decision; the spec text is updated at wrap-up (task 090).
- No code file changed (acceptance criterion for option (a)). The form and subgrid launchers (task 061) and `openNewEmailStandalone` are untouched.
- Option (b) analysis: wizard pages pass `embedded={true}`, so `hideTitle` is on; `closeDialog` clicks `[data-id="dialogCloseIconButton"]` in the parent frames and falls back to `window.close()`, which is blocked. At `target: 1` the page would have no header and no working close. Needs code-page changes, so it was not offered as workable.
- Task 065 live check: the list-view "New" on Matter, Project, Event, Work Assignment and To Do still opens in the platform dialog (unchanged).
- Quality gates: skipped, documentation only (no code change).

rework: none task 063
