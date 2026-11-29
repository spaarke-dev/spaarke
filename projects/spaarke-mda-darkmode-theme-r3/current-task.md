# Current Task — spaarke-mda-darkmode-theme-r3

## Status: spec written (design-to-spec Step 5, waiting on the owner)
## Active step: design-to-spec Step 5 → then `/project-pipeline spaarke-mda-darkmode-theme-r3`
## Worktree / branch: `C:\code_files\spaarke-wt-spaarke-mda-darkmode-theme-r3` · `work/spaarke-mda-darkmode-theme-r3` (pushed; no PR yet)

## State
- Review done (`notes/theme-review-findings-2026-11-29.md`, evidence A–D in `notes/evidence/`).
- `design.md` has owner decisions D1–D5 (2026-11-29) and the r1/r2 alignment table. Keep it unchanged from now on (design-to-spec rule).
- `spec.md` written: FR-01..FR-25 in phases 0–6. ADR-006 amendment is Path B (owner-chosen). `notes/reuse-scan.md` written.
- No code changed, nothing deployed. All dev writes need the owner's go each time.

## Open owner questions
1. **Reuse: theme sync hook.** Extend `useTheme` with optional `{webApi, userId}` (recommended), or a new `useThemeDataverseSync`? (spec Unresolved 2)
2. **Fold the `sprk_ThemeMenu.js` business-logic allowance into the same ADR-006 amendment?** (Unresolved 3; proposed yes)
3. **Proceed to `/project-pipeline`?** (design-to-spec Step 5 y/edit/done)
4. **Later:** home-grid "New" behaviour, decided after spike A (Unresolved 1). Host PCF choice is decided by spike A (Unresolved 4).

## Gotchas
- design.md says the D1 host "complies with ADR-050 (path C)". That is superseded: ADR-006 conflicts, and spec ADR Tensions records Path B.
- PR #3369 (ebilling-r1) merged 2026-11-29. It fixed the invoice double header and removed the firm radio list.
- The Console does NOT render `ThemeToggle`. `SpaarkeAi/src/App.tsx:81` mentions it only in a comment.
- The original review commit also sits on branch `claude/confident-yonath-8d87df` (worktree `C:\code_files\spaarke-worktrees\confident-yonath-8d87df`). It is superseded by this branch.

## Next action
Get the owner's answers to questions 1–3. Record them in spec.md (Owner Clarifications, reuse-scan verdict, §11 row). Commit, push, then run `/project-pipeline spaarke-mda-darkmode-theme-r3` if the owner says y.
