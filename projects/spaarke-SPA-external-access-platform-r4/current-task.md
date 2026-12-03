# Current Task State

> **Last Updated**: 2026-12-03 (task 090 complete; project complete)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none: all 46 tasks are done or cancelled. 090 (wrap-up) completed 2026-12-03. |
| **Branch** | `work/spaarke-SPA-external-access-platform-r4-wrapup`, cut from `origin/master` `1f8d474460`. It carries the 090 review fixes (`57a777a09f`) and the closing docs. |
| **Status** | Project COMPLETE and archived 2026-12-03: wrap-up PR #3579 merged (`b9d4bf1020`); Issue #2680 closed with board Status Completed and Closed Date 2026-12-03; `.archived` written. |
| **Next action** | With the owner's go: dev BFF deploy of a master SHA that carries `b9d4bf1020`, via uac-r2 (owner go per SHA); SPA deploy from tag `external-spa-dev-<sha>` (owner go). Final AI spend not yet on the board (`/project-spend-update`). |

## Record of the wrap-up
- `notes/task-090-notes.md`: gates, fixes, re-check, SC-7, test diet, BFF hygiene (+273 B, no CVE), cleanup, drift, final suites.
- `notes/lessons-learned.md`, `notes/test-diet-report.md`, `notes/sc7-issue-checklist.md`.

## Open owner questions
- Homes for the open R4-labelled issues after the archive (proposal in `notes/sc7-issue-checklist.md`).
- Promotion of lessons L-6 and L-8 to `.claude/`.
- Go for the dev BFF deploy (via uac-r2) and the SPA deploy of the wrap-up fixes, after merge.

## Live on dev (2026-12-03)
- SPA `b3968a45eb` (rollback `e767345bdc`). It does not include the 090 fixes.
- BFF `c2bcac4773` (uac-r2, live ~02:59Z; rollback `37c0881fae`). It does not include the 090 fixes.
