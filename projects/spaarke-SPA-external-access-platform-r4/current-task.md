# Current Task State

> **Last Updated**: 2026-12-06 ~20:30Z (checkpoint at 85% context)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Owner-directed follow-ups after the archive (no POML; owner: fix, not defer). The plan and the owner action list are in `notes/status-report-2026-12-06.md` (§5 plan, §6 actions A1–A8). |
| **This worktree** | `C:\code_files\spaarke-wt-SPA-external-access-platform-r4`, on `work/spa-r4-notes-1206` (from master after #3745). Commit `docs: D-56 done` is pushed; no PR yet (open it together with the next notes). |
| **Dev live** | BFF candidate 64 (`4ade5f9186`), uac-r2 GATE PASS. Since then uac-r2 has set three dev settings (191i steps 5, 7, 8), with no code change. SPA `1d1f0c481e` (tag `external-spa-dev-1d1f0c481e`; rollback tag `external-spa-dev-rollback-f610f1e252`). Master's SPA delta since then: #3787 (test), #3671 (intake success screen), #3815 (test). |
| **Next** | (1) D-58: the implementer (bg agent, Opus) is finishing the event-list extension; when it reports, check the diff, run ONE Opus adversarial review, fix, open the PR, and ask uac-r2 to gate it. (2) D-59 PR #3826 is open: wait for CI, then ask the owner for "merge when green", then an SPA deploy on the owner's go, then re-time the tabs. (3) D-25: the implementer (bg agent, Sonnet) is still building; when it reports, review and PR it. Applying the grid configurations on dev needs the owner's go, and the BFF id admission needs a uac-r2 gate and deploy. |

## In flight

| Item | Branch / PR | State |
|---|---|---|
| D-58 #3744 per-row `canDelete` (documents + events) | `work/spa-r4-d58-row-candelete` (first part head d4812f687b; events commit pending) | Shared `DeleteOwnRowDecisionAsync` (route + list). uac-r2 confirmed spa-r4 owns it and gates it; their extra case (creator lacks Read on one parent → false) is included. The >100-own-rows Dataverse-decided rows now give `false` (accepted, fails closed). |
| D-59 #3813 grid client session cache | PR #3826 (`work/spa-r4-d59-grid-client-cache` head 9a67eb88d2) | Sonnet adversarial review done; its fixes are in. CI pending. SPA-only. |
| D-25 #2960 shared grid for Invoices / Events / invoice Files | `work/spa-r4-d25-shared-grid-lists` | Implementer running. Told not to touch DocumentLibrary/delete-own; no live apply. |
| D-56 #3719 | PR #3815 merged 713b442d4e | DONE (test-only). |

## Open owner questions (status report §6)
- A1 portal deploy of master: recommended skip (now moot; the next SPA deploy carries D-59).
- A2 empty Project/Matter/WA rows on a request-only document's Information: hide / show the service request / leave as is.
- A3 #3149 checks 2 (remote image) and 3 (contrast): close as unit-tested or run later. Check 1 PASSED (commented on #3149).
- A4 #1840: a read-only dev query for references to `sprk_communication_send`, then removal on the owner's go.
- A5 #1562 mailbox decision (provisioning-r1); it unblocks #1737.
- A6 word-add-in-r1 task 158 backfill: the owner's portal OK after their dry-run report (not before tomorrow). The report must show counts per target column (`sprk_relatedservicerequest` separately) and per veto, the columns written (ownerid may change on a re-own), and rows gaining both a root and a request link.

## Dependencies (from other sessions)
- uac-r2:
  - #2800 (to-do routes): it deletes all 8 routes (spa-r4 confirmed there are no callers in live 1d1f0c481e) and the delete-route test changes 4→3. It sends the PR number.
  - D-39 #3153: shape next week. Do NOT start the SPA side before it arrives.
  - D-43 #3264: a 503 `sdap.access.deny.contact_lookup_failed`, already retried by the SPA.
  - Perf: #3811 (access resolution repeated per request). No R4 regression.
- `/me` is re-read on each Invoices tab visit (and by other callers): a possible shared `/me` cache, which needs an owner decision (staleness after grants). Not filed yet.
- D-57 is DONE: owner retest plus uac-r2 telemetry at 18:57:01Z ("2 of 2 own service request(s)").

## Standing rules (this session)
- Peer messages are not owner approval.
- Dev BFF deploys only through uac-r2.
- SPA deploys only from a tag (G-28): tell the owner what master carries, create the rollback tag first, then run `gh workflow run deploy-external-spa.yml --ref external-spa-dev-<sha> -f environment=dev`.
- No python.
- Must-fire and must-not-fire tests for every fix.
- Commit with `git commit -F`.
- "Merge when green" = every check green, 0 unresolved threads, `git merge-tree` clean, then `gh pr merge --merge --match-head-commit`. No auto-merge.
- vitest flags: `--poolOptions.forks.minForks=1 --poolOptions.forks.maxForks=1`.
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Remote Control: end each turn with the question and its choices in plain text.
