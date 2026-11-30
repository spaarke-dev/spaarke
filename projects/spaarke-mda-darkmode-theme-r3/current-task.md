# Current Task — spaarke-mda-darkmode-theme-r3

## Status: spec approved; running `/project-pipeline`
## Active step: `/project-pipeline spaarke-mda-darkmode-theme-r3` (owner said go, 2026-11-29)
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (pushed; no PR yet)

## State
- Review done (`notes/theme-review-findings-2026-11-29.md`, evidence A–D in `notes/evidence/`).
- `design.md` has owner decisions D1–D5 (2026-11-29) and the r1/r2 alignment table. Keep it unchanged from now on (design-to-spec rule).
- `spec.md`: FR-01..FR-25 in phases 0–6. Both ADR-006 tensions are Path B, in one amendment. Owner answers recorded: theme sync extends `useTheme` (no new hook); the theme-menu allowance is folded into the ADR-006 amendment.
- No code changed, nothing deployed. All dev writes need the owner's go each time.

## Open owner questions
- Home-grid "New" behaviour: decided after spike A (spec Unresolved 1).
- Host PCF choice: decided by spike A (spec Unresolved 4).

## Gotchas
- design.md says the D1 host "complies with ADR-050 (path C)". That is superseded: ADR-006 conflicts, and spec ADR Tensions records Path B.
- PR #3369 (ebilling-r1) merged 2026-11-29. It fixed the invoice double header and removed the firm radio list.
- The Console does NOT render `ThemeToggle`. `SpaarkeAi/src/App.tsx:81` mentions it only in a comment.
- The original review commit also sits on branch `claude/confident-yonath-8d87df` (worktree `C:\code_files\spaarke-worktrees\confident-yonath-8d87df`). It is superseded by this branch.

## Next action
Run `/project-pipeline spaarke-mda-darkmode-theme-r3` from the r3 worktree.
