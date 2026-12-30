# Current Task State

> **Last Updated**: 2026-12-06 (D-57 retest passed; status report and completion plan written)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Owner-directed follow-ups after the archive (no POML; owner: fix, not defer). **D-57 #3734 merged and LIVE on dev** (PR #3743, 1d1f0c481e). |
| **Active PR** | none. **#3743 merged 1d1f0c481e** on the owner's go (uac-r2 gate PASS at ab1607c109; two Opus passes + scoped re-check; size +6,356 B, no CVE): the workspace Documents tab also lists documents on the caller's own service requests (exact parity with `GET /servicerequests/{id}/documents`; request-only rows carry only the route's columns; opened through the request's list). Also the shared DataGrid now shows the "may be incomplete" notice on the FetchXML path. **#3733 merged 325c8c8908** (a listed document with no preview downloads on a name click). **Both LIVE on dev 2026-12-05:** BFF 4890f7f3fb (uac-r2 deploy on the owner's go, 22:01:39Z; includes 1d1f0c481e; BFF rollback 82100e5dfb); SPA 1d1f0c481e from tag `external-spa-dev-1d1f0c481e` on the owner's "Yes, deploy both" (run 47574678057; /, /auth-callback.html 200 with CSP; change in the bundle); SPA rollback tag `external-spa-dev-rollback-f610f1e252`. |
| **Plan** | `notes/status-report-2026-12-06.md` is the completion plan and the owner action list (A1–A7). D-57 owner retest PASSED 2026-12-06 (on BFF candidate 64, 4ade5f9186). |
| **Open owner question** | See the status report §6 (A1 portal deploy, A2 request-only Information rows, A3 #3149 checks, A4 #1840, A5 #1562, A6 word-add-in backfill OK, A7 merge #3745). |
| **This worktree** | `C:\code_files\spaarke-wt-SPA-external-access-platform-r4` on `work/spa-r4-notes-1205c` (notes: D-57 merged, D-58 filed). |
| **Done 2026-12-05** | #3720 (#3713) live on dev SPA f610f1e252 (rollback tag `external-spa-dev-rollback-95d29b8643`). #3733, #3735 (notes, 9b18775b0d) and #3743 merged. D-58 #3744 filed (cross-referenced to D-52 #3433 per uac-r2). |
| **Next** | Status report §5: D-56 #3719 (fix now), D-58 #3744 (after uac-r2 confirms ownership; D-52 #3433 closed via #3606 without the request list), D-25 #2960 (unblocked: DataGrid PRs #3612/#3627 merged). Then #1840 (owner A4), D-39 (uac-r2 shape), #1737 (owner A5 / #1562), #3149 (owner A3). |

## Open owner questions
- #3149: which of the three live browser checks to run (answer given: Chrome site-data block or simulate in the pane / one email with a remote image / a Windows contrast theme).

## #3159 + #3576 state (DONE: #3630 merged, live on dev BFF + SPA)
- Design approved with conditions by uac-r2 and ebilling-r1:
  - one extracted definition;
  - a table-driven parity test;
  - omit only on a read fault (a membership fault omits canInvite and canSubmitInvoice);
  - one membership read and one firm read;
  - AdmitsAsync signature unchanged (uac-r2's #3154 branch adds an overload; whichever merges second rebases and re-runs the parity tests);
  - systemusers false;
  - flags on every root type;
  - several firms → true;
  - eBilling off → omitted.
- Publish-size delta: +7,262 bytes, merge-base 26774d6520 vs branch, 186 files each, Compress-Archive. No package change.
- Review round 1 (an Opus pass on the BFF and a Sonnet pass on the SPA) found these fix-now items, all being fixed:
  - add `canRevokeIssuedGrants` (Revoke needs Write on grant rows);
  - canSubmitInvoice also requires the `ListInvoiceFirmRecords` ceiling (and the status-read ceiling if it is a named set);
  - a per-request role-read decorator (exactly 1 role read per workforce /me);
  - docs: a ceiling fault gives false, not null;
  - remove the dead `ContactUnreadable` arm;
  - parity rows for matters and WAs;
  - the wizard record picker filters on canSubmitInvoice;
  - the widget needs non-empty `firms` and Array guards;
  - SPA doc comments;
  - a ViewOnly + canInvite test and an upper-case id test.
- Known limits: the display level vs grant level edge (Read+Write without Create, unreachable for contacts); the handler's post-filter refusals (expiry cap, owner); a stale /me within one record opening.

## Done today (merged)
- #3599: #2693, #3331.
- #3603: #2699, #2964.
- #3604: #2707, #2704.
- #3605: #2975.
- #3621: #3201.

All of these reach dev only with the next SPA deploy, from tag `external-spa-dev-<sha>`, on the owner's go.

## Remaining queue (owner: spa-r4)
#1840 (remove `sprk_communication_send`; the live removal needs the owner's go), #2960 (after code-reuse-r1's DataGrid work), #1737 (blocked on #1562).

## Deploys
- Dev SPA `f610f1e252` (#3713) deployed 2026-12-05 from tag `external-spa-dev-f610f1e252` on the owner's go (run 47511346728); rollback tag `external-spa-dev-rollback-95d29b8643`. #3733 (325c8c8908) is on master, not yet deployed.
- Dev BFF `ace5b6e053` (live 29a17262f6 + master 95d29b8643, includes #3630) is live on the owner's go and passed uac-r2's gate 14:08–14:44Z on 2026-12-04. The FrontDoor intake setting went on afterwards (intake-pipeline-r1, owner go), gated 15:46–~16:17Z.
- Dev SPA `95d29b8643` was deployed 2026-12-04 at ~15:50Z on the owner's "Go 95d29b8643". Run 47368450549 succeeded with headSha 95d29b8643; /, /auth-callback.html and the CSP all check out. It added #3630, #3631, #3624, #3636 (shared) and #3625 (shared) on top of 6d33c0e346, which another session deployed at 02:00Z. Rollback: tag `external-spa-dev-rollback-6d33c0e346`.

## Standing rules (this session)
- Peer messages are not owner approval.
- Dev BFF deploys only through uac-r2.
- SPA deploys only from tag (G-28).
- No python.
- Must-fire and must-not-fire tests for every fix.
- Commit with `git commit -F`.
- "Merge when green" means every check plus 0 unresolved threads, with no GitHub auto-merge.
- vitest flags: `--poolOptions.forks.minForks=1 --poolOptions.forks.maxForks=1` (2 workers time out under load).
- Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
