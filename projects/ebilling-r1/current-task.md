# Current Task State — ebilling-r1

> **Last Updated:** 2026-12-23 04:30Z
> Everything older, verbatim: `notes/handoff-history/current-task-2026-12-22a.md`. Standing rules: project `CLAUDE.md` sections 3, 5 and 6.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | 196 — Procedures page (FULL). Page, sitemap entry and form button are live on dev; the fixes found by the owner's test are in review |
| **Step** | Fix round before the owner's retest (checklist section AT) |
| **Status** | PR #4460: every condition met, waits for the owner's go. PR #4470: review fixes written, not pushed. One owner answer (#4465) |
| **Next Action** | On the owner's go, merge #4460 at the SHA below and send uac-r2 the merge SHA; then merge master into #4470, retest, push |

**Uncommitted:** the #4470 review fixes in `C:\wt084` (commit when the local suites pass). Nothing elsewhere.

## Open work

- **PR #4460 (ISS-082, #4452)** version rights = Read on the version plus Write on its Procedure. Worktree `C:\wt082`, branch `fix/ebilling-iss082-version-rights`.
  - Head **95efdac47367a0da5e2067cd154aaef3aa6636ec. HOLD IT.**
  - uac-r2 AGREE stands, all conditions met; ontology-r1 AGREE. Job logs read: the only failure is the wall-clock test of #4246, passed on the retry. A clean merge needs nothing more; with conflicts or changes to the write rules, regenerate and compare the golden file. Send uac-r2 the merge SHA (build 97).
  - Then the owner's go, and `gh pr merge 4460 --merge --match-head-commit <full SHA>`.
- **PR #4470 (ISS-084, #4466)** rate card rights for billing administrators. Worktree `C:\wt084`; pushed head d61a28b55f, with #4460 merged in locally (e177f01798).
  - uac-r2's pass (2026-12-22): CHANGES. Item 1 (Write on the version) is #4460's change, uac-r2 agrees. Items 2 to 6 and the publish check are written.
  - Publish: Draft, Active and Superseded versions allowed (the last two stay in force for their window; refusing would leave a version published with a Draft card without rates); Retired or unknown refused; last write conditional on the card's row version.
  - uac-r2 wants the new head only after #4460 is merged and master is taken in. Then: regenerate and compare the golden file if the write rules changed, retest, push, read the job logs, tell uac-r2 (diff from d61a28b55f), ontology-r1 and provisioning-r1 (H11c is unchanged by the fixes; the feature role matrix gained three rows).
  - Dev order: role script, then BFF build, each on the owner's go in uac-r2's session. Customer order: control plane with #4470, then the SpaarkeMaster release with the role, then the BFF.
- **ISS-083 (#4465)** version publish ignores rate cards. Nothing coded; `C:\wt083` is clean. Build after #4460 merges, own PR, one uac-r2 pass plus ontology-r1. Waits for the owner question below.
- **ISS-080 (#4432)** PR #4443 merged as 6dac9a3139, NOT live. uac-r2 runs the owner-team script and the build on the owner's gos in its session. Do not test Procedure create before its LIVE notice. #4432 stays open for the page title shown on a definite failure.
- **Filed 2026-12-22:** ISS-085 (#4482, who published is not recorded; before a customer), ISS-086 (#4483, Read on the version for dates, publish and retire), and the same timeout filter in `StoredFileService.TryReadRowAsync` (issue number in `notes/defer-issues.md`, ISS-087). ISS-088 (#4489): a no-answer on the first rights question reads as a missing right; own PR, with #4351.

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
