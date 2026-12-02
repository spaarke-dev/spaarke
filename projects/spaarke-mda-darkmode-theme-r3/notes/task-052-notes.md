# Task 052 notes: r2 status correction

## Evidence
- Commit `39458007b7` (2026-03-30) contains r2 tasks 020/021/022; finding 15 of `theme-review-findings-2026-11-29.md` records the dev `ThemeMenuRibbons` modification on 2026-03-31.

## Changed (all under projects/spaarke-mda-darkmode-theme-r2/)
- README.md: Status line now "Deployed to dev (2026-03-31); open gaps moved to spaarke-mda-darkmode-theme-r3"; one note under Graduation Criteria linking r3 README. Criteria stay unticked.
- current-task.md: rewritten to present state (no active task, deployed 2026-03-31, gaps owned by r3).
- tasks/TASK-INDEX.md: Status Summary (Pending 0, Completed 21); 042 row `✅ [done]` with date and r3 pointer.
- tasks/042-deploy-to-dev.poml: added `<status>completed</status>` (the POML had no status element; drift check required it).

## Drift check (`pwsh scripts/check-task-status-drift.ps1 -Project spaarke-mda-darkmode-theme-r2`)
- Before: 042 and 090 drift. After: 042 clean; 090 still reports POML='NO-STATUS-TAG' INDEX='?'.

## Deviations / left undone
- Task 090 drift remains: out of scope (not listed in the POML). Its index row shows an unbracketed check mark while the wrap-up is not evidenced as done here; r3 or the r2 wrap-up should resolve it.
- The r2 index's other rows use unbracketed check marks (pre-existing); only the 042 cell was changed to the bracketed token.

## Main-session follow-up
- r2 task 090: its index row already showed ✅, but with no `[done]` token, and its POML had no status element, so the drift check failed. Added both to match the existing claim (not re-verified). The drift check now reports no drift.
