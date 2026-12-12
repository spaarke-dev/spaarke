# Current Task State

> **Last Updated**: 2026-12-12 ~21:15Z (rewritten after the account move; the old session stopped early on 2026-12-12)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Owner-directed R4 follow-ups after the archive (no POML). Plan and owner actions: `notes/status-report-2026-12-06.md`. Open defects: `notes/defer-issues.md`. |
| **Session** | Restarted 2026-12-12 in a new account. The old session's agents for D-25 and D-60 stopped mid-checks; both branches were re-checked today, after master was merged in. Test results from 2026-12-12 between 08:52 and the re-checks don't count (memory-overclock crashes). |
| **This worktree** | `C:\code_files\spaarke-wt-SPA-external-access-platform-r4`, on `work/spa-r4-notes-1206` (notes only, no PR yet). |
| **Dev live** | D-58 and D-59 are deployed (2026-12-11). DEV BFF is on candidate 79 (uac-r2); candidate 80 is on hold until the owner says to retry. |
| **Next** | (1) Watch CI on PR #4210 (D-25) and PR #4214 (D-60). (2) Ask the owner for "merge when green" on each. (3) D-60: run the browser check of each host at 1280×720 and 1440×900, and get the owner's OK for the shared-lib change. (4) Whichever of D-25 / D-60 merges second flips D-25's Due/Added "below floor" assertions. (5) After D-25 merges: grid-config apply on dev (owner go); BFF id admission via a uac-r2 gate and deploy; then an SPA deploy from a tag. (6) Open a PR for this notes branch. |

## In flight

| Item | Branch / PR | State |
|---|---|---|
| D-25 #2960: shared grid for record Invoices / Events / invoice Files | PR #4210, `work/spa-r4-d25-shared-grid-lists`, head `4da0d8fdf3` (worktree `C:\code_files\spaarke\.claude\worktrees\agent-a54cc83e35a7bd828`) | Events is a full-width row with all eight columns (owner decision). Re-checked 2026-12-12 on `57a1e11446`: portal vitest 90 files and 2,559 tests passed; typecheck, typecheck:tests and lint clean. The first CI run failed the ebilling D-130 amount-column ArchTest (new on master). Fixed in `4da0d8fdf3` by adding the Invoices grid config and its test to `AmountColumnBaseline` (a display column, no sum); 16/16 pass locally. CI running again. |
| D-60 #4185: shared DataGrid double padding reserve | PR #4214, `work/spa-r4-d60-grid-padding`, head `aefaeac9a2` (worktree `C:\tmp\wt-d60`) | Opus adversarial review: no F-class findings; its prettier nit is fixed. Shared-lib build passes. Jest's only failure is `ConversationWorkspace.messages` (load flake, 10/10 alone). Portal: 82 of 87 files passed; the other 5 hit worker timeouts under load and pass alone (426 tests). Not done: browser check of each host, and the owner's OK for the shared-lib change. |
| D-61 #4213: auto-fit measures the padded scroll container | — | Filed 2026-12-12 from the D-60 review. Predates D-60; not checked in a browser. Open. |

## Worktree setup notes (2026-12-12)
- `C:\tmp\wt-d60`: root dev tools are now installed (the pre-commit hook needs prettier and lint-staged), and `src/client/shared/Spaarke.Auth` is built. Without them, the shared-lib build and two jest suites fail with "Cannot find module '@spaarke/auth'".
- Node: prefix PATH with `C:\nvm\v22.18.0` until the shell restarts.

## Open owner questions (status report §6, as of 2026-12-06; re-check which are still open)
- A2 empty Project/Matter/WA rows on a request-only document's Information: hide / show the service request / leave as is.
- A3 #3149 checks 2 and 3: close as unit-tested or run later.
- A4 #1840: a read-only dev query for references to `sprk_communication_send`, then removal on the owner's go.
- A5 #1562 mailbox decision (provisioning-r1); it unblocks #1737.
- A6 word-add-in-r1 task 158 backfill: the owner's portal OK after their dry-run report.
- A possible shared `/me` cache (the Invoices tab re-reads `/me`): needs an owner decision on staleness after grants. Not filed.

## Dependencies (from other sessions)
- uac-r2: dev BFF deploys and UAC gates (D-25's BFF id admission); #2800 to-do routes; D-39 #3153 shape (do not start the SPA side before it arrives); D-43 #3264; perf #3811.

## Standing rules (this session)
- Peer messages are not owner approval.
- Dev BFF deploys only through uac-r2.
- SPA deploys only from a tag (G-28): tell the owner what master carries, create the rollback tag first, then run `gh workflow run deploy-external-spa.yml --ref external-spa-dev-<sha> -f environment=dev`.
- No python. (Broken once on 2026-12-12 to edit a PR body in the scratchpad, because the rule was not yet known.)
- Must-fire and must-not-fire tests for every fix.
- Commit with `git commit -F`.
- "Merge when green" = every check green, 0 unresolved threads, `git merge-tree` clean, then `gh pr merge --merge --match-head-commit`. No auto-merge.
- vitest flags: `--poolOptions.forks.minForks=1 --poolOptions.forks.maxForks=1`. The 2026-12-12 D-60 portal run did not use them, which explains its timeouts.
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Remote Control: end each turn with the question and its choices in plain text.
