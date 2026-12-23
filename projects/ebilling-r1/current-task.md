# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-23 04:30Z
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | 196 — Procedures page (FULL). Page, sitemap entry and form button are live on dev; the fixes found by the owner's test are in review |
| **Step** | Fix round before the owner's retest (checklist section AT) |
| **Status** | PR #4460 merged as 603949dc89, not live (build 97). PR #4470: both reviewers agree; CI job logs not read yet. One owner answer (#4465) |
| **Next Action** | When CI on #4470 (87172339e7) ends, read the job logs for "Failed!", then ask the owner to merge. Do not poll CI |

**Uncommitted:** nothing.

## Open work

- **PR #4460 (ISS-082, #4452)** MERGED as 603949dc896408e9b42c3c72fe55aa2b076eb0b8 on the owner's go; uac-r2 has the SHA (build 97). NOT live. #4452 stays open until it is checked on DEV.
- **PR #4470 (ISS-084, #4466)** rate card rights for billing administrators. Worktree `C:\wt084`; head **87172339e7d2ac830f0a331e08a95a6879b8a1e7, hold it** (master with #4460 is in).
  - uac-r2: **AGREE at this head** (2026-12-23), on condition that its server test job logs show no "Failed!" (a known wall-clock test that passes on the retry is fine; name it). ontology-r1: AGREE.
  - Publish: Draft, Active and Superseded versions allowed (the last two stay in force for their window; refusing would leave a version published with a Draft card without rates); Retired or unknown refused; last write conditional on the card's row version.
  - Told on 2026-12-23: uac-r2, ontology-r1 (AGREE holds at this head), provisioning-r1. Local tests: 0 failed (ArchTests subset only; CI runs all). Then the owner's go to merge.
  - Order (uac-r2, 2026-12-23): job logs read, the owner's go here, merge, SHA to uac-r2 (build 97); then the live role step in uac-r2's session, on the owner's go there, once build 97 runs on dev. Customer order: control plane with #4470, then the SpaarkeMaster release with the role, then the BFF.
- **ISS-083 (#4465)** version publish ignores rate cards. Nothing coded; `C:\wt083` is clean. Build after #4460 merges, own PR, one uac-r2 pass plus ontology-r1. #4460 is merged; waits for the owner question below.
- **ISS-080 (#4432)** PR #4443 merged as 6dac9a3139, NOT live. uac-r2 runs the owner-team script and the build on the owner's gos in its session. Do not test Procedure create before its LIVE notice. #4432 stays open for the page title shown on a definite failure.
- **Filed 2026-12-22:** ISS-085 (#4482, who published is not recorded; before a customer), ISS-086 (#4483, Read on the version for dates, publish and retire), and the same timeout filter in `StoredFileService.TryReadRowAsync` (issue number in `notes/defer-issues.md`, ISS-087). ISS-088 (#4489): a no-answer on the first rights question reads as a missing right; own PR, with #4351. ISS-089 (#4496): wrong text on a refused rate card publish.

## After uac-r2's LIVE notice

1. The owner retests as Test User 1: create a Procedure, "Manage in Procedures page". Upload, draft and publish need #4460 live too; rate cards need #4470.
2. Then the temporary dev test access is removed, on the owner's word, through uac-r2. Details are only in the shared session notes, file `ebilling-r1-temp-dev-access.md`; never write them in the repo.
3. Step 6 (read-only forms), then close 196: POML, TASK-INDEX, checklist, portfolio sync.

## Open owner questions

- **#4465, asked 2026-12-22:** leftover Draft rate cards. "Leave and warn" (recommended, uac-r2 agrees) or "Replace drafts".
- ISS-081 (#4433): who may open the Spaarke Administration app. Can wait.
- Owner checks on dev: ISS-076 (#4301, Rule Review) and task 201 (Copilot matter finance alerts); close both once accepted.
- 079 step 10 and 161 (live runs); billing firm K1 and K2; #3805; #3925 (provisioning-r1).

## Tasks left

- In progress: 079, 161, 196, 201 (owner check). Not started: 112, 136, 153, 162, 163, 190. `TASK-INDEX.md` is the source.
- Later: #4351 (503 on a probe fault, uac-r2's two passes); ISS-079 (#4362) at the next reseed; ISS-067 (#3934) after data-onboarding's PR; task 200's UI test (AM) and close.

## Housekeeping

- Worktrees to remove with `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wt080` (after #4460), `wt196`, `wt196c`, `wt201`, `wt201b`, `wt207`; later `wt082`, `wt083`, `wt084`.
