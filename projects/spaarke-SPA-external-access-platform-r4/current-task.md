# Current Task State

> **Last Updated**: 2026-12-03 (task 090 complete; project complete)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none: all 46 tasks are done or cancelled. 090 (wrap-up) completed 2026-12-03. |
| **Branch** | `work/spaarke-SPA-external-access-platform-r4-wrapup`, cut from `origin/master` `1f8d474460`. It carries the 090 review fixes (`57a777a09f`) and the closing docs. |
| **Status** | Project COMPLETE and archived 2026-12-03: wrap-up PR #3579 merged (`b9d4bf1020`); Issue #2680 closed with board Status Completed and Closed Date 2026-12-03; `.archived` written. |
| **Next action** | Owner-directed follow-ups (2026-12-03), on short branches from master: (1) L-6/L-8 promotion PR (`work/spa-r4-followups`); (2) #2707 SprkModal focus return (theme session handing over); (3) #3159 + #3576 workforce invoice submit and Invite gating (uac-r2 + ebilling review); (4) SPA fixes #2693 #2699 #3201 #2964 #2975 #3149 #3331; (5) #2534 auth doc, #1840 dead web resource (live removal needs the owner's go); #1737 waits on #1562. Owners and state for every open issue: `notes/defer-issues.md` "Owner triage after the archive". Deploys: BFF candidate `bacb39b0a7` (carries the wrap-up fixes) waits for the owner's go in uac-r2; SPA from tag (owner's go). Final AI spend: owner handles it separately. |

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
