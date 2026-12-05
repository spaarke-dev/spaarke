# Current Task State

> **Last Updated**: 2026-12-05 (post-archive follow-ups, owner-directed)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Owner-directed follow-ups after the archive (no POML; owner: fix, not defer). Active: **#3713** (D-55, a service request's document listed but cannot be opened; handed over by intake-pipeline-r1 with the owner's go). |
| **Active PR** | none. **#3720 merged f610f1e252** (#3713 closed), **live on dev**: SPA f610f1e252 from tag on the owner's go, run 47511346728, /, /auth-callback.html and CSP check out, fix present in the bundle; rollback tag `external-spa-dev-rollback-95d29b8643`. SPA only: a request's document is read through the request's Documents list (`readDocumentFromList`), Download/Preview use that request's route (`__listedUnder` first in `documentParentCandidates`), Copy link hidden (`linkable`). uac-r2 agreed: no scope dimension; route used as is. Review pass done (no F); 3 commits + D-56 test fix. |
| **Open owner question** | #3149: which live browser checks to run. #3713 owner retest 2026-12-05: RQST-0019 document OPENS (fix confirmed). Owner remarks answered: .docx has no preview (PDF/images only, owner 2026-11-09); Save-as prompt = browser download setting (SPA uses a plain anchor download); External Redline has no comments BY DESIGN (NdaIntakeHarness.cs:146-158: internal Redline carries reviewer comments, only External + Clean are returned; intake-pipeline-r1's call). Possible follow-up offered: hide empty Project/Matter/WA rows (or show the service request) on a request-only document. |
| **This worktree** | `C:\code_files\spaarke-wt-SPA-external-access-platform-r4` on `work/spa-r4-notes-1205` (merged as #3723); this file has an uncommitted retest note. |
| **Done 2026-12-04/05** | #3630 merged (608b7b7cb9; #3576 + #3159 closed), live on dev BFF + SPA 95d29b8643. **#3709 merged 1dc4ebb110** (auth architecture doc on master; #2534 closed). |
| **Next** | #1840 (remove `sprk_communication_send`; repo removal, live removal needs the owner's go), #3149 (owner picks the browser checks), D-56 #3719 (dashboard test flake, next-round), #2960 (after code-reuse-r1's DataGrid work), #1737 (blocked on #1562). |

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
