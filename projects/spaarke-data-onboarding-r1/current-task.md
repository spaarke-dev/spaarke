# Current Task State

> **Last Updated**: 2026-12-10 (task 015 step 1 done in PR #4078; steps 2+ wait on task 010 owner approval)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | **015 in progress** (FULL, opus/high), `tasks/015-invariant-registry-extraction.poml`. Owner OK 2026-12-10: "Yes, start 015", beginning with a types-only PR to master for ip-module task 029. **Gate:** (a) met (field-mapping #3922 and #3917 merged; no unmerged write-path commits); (b) NOT met (contract Q-O1–Q-O5 and Q-F3 open), so steps 2+ (moving checks out of the BFF) are blocked. **Step 1 DONE:** contract types in [PR #4078](https://github.com/spaarke-dev/spaarke/pull/4078) (branch `work/onboarding-invariant-types`, worktree `C:\code_files\spaarke-wt-onboarding-invariant-types`; 7c7e09d19d + review fixes dab9d383ea; CI was pending at open). The same files are on this branch (328c1c2bd9, 89a0f21384), and `BulkRecordWriter` builds a Migration principal. Decisions, review and publish delta (+13,799 B): `notes/015-invariant-registry.md`. **Next:** the owner merges #4078 (then tell ip-module-r1 so it merges master for task 029, and remove the types worktree with `Remove-WorktreeSafe.ps1`); steps 2+ start once the owner approves task 010's amendment (Q-O1–Q-O5, Q-F3). Task 048 is ✅. |
| **Owner decisions open** | 0. Merging PR #4078 (task 015 types; ip-module task 029 waits on it). Approving task 010's amendment (`notes/invariant-registry-contract.md` §9, Q-O1–Q-O5, Q-F3), which gates 015 steps 2+. <br>1. Merging PR #3963. <br>2. The master PR for this branch. It must say that pre-column batches get 409 STAGER_UNKNOWN at approval with four-eyes on, and that a backfill needs its own OK. <br>3. At the next master merge, add `OnboardingStageRunCreator` (and `ImportBatchStageRuns` if scanned) to rules-engine's `ProcessingJobWriters` guard (project CLAUDE.md gotcha, 2026-12-09). Other environments need the SpaarkeMaster import plus `-VerifyOnly` before the 048 BFF reaches them; the ACME hold stays. |
| **IP import (#4043, task 070), converging with ip-module-r1** | Log: `notes/coordination-log.md` (2026-12-10 entries). <br>**Agreed:** option A (IP rule cores and numbering move to `Spaarke.Dataverse` as pure Check/Derive over a snapshot); no historical Decision Records; closed-on-create only via the Migration principal, all landing columns and a Released batch; ownership through the BFF owner route, failing closed; secure families refused. <br>**Required-link rule:** one pure core whose snapshot holds the right's links; our job fills it from Dataverse plus the batch's STAGED link rows (same Released batch only). No bypass. <br>**Write:** needed only for second-pass `sprk_ipfamily.sprk_firstfilingrightid` (family ↔ right cycle) and `sprk_ipright.sprk_parentrightid` (self-reference, unless rights load parent-first). ip-module sent uac-r2 a two-column-pinned updater with an IL guard and no ownerid; uac-r2 rules. No IP delta in R1. <br>**Our follow-up (ip-module asked us to take it):** `BulkRecordWriter` skips the Update when the stored row is this batch's and its `sprk_sourceetag` equals the sent etag, giving fewer writes on resume. It is not started; it touches task 014's done code in `src/server/shared/Spaarke.Dataverse/Bulk/BulkRecordWriter.cs`, needs FULL rigor with tests, and should get the owner's OK as a scoped follow-up. |
| **Owned elsewhere** | K3 is CLOSED (#4025, DEV verified here). |

## Decisions in force

- Four-eyes bars: the creator, the request author (`sprk_triggerpolicyrequestedby`), the current stager, and every type-8 run's person. Any unknown person fails closed.
- K1: task 034 needs a binding test for its Staged→Validated row-version guard (tracked in 034's POML).

## Standing (unchanged)

- The owner gates every live step. DEV BFF deploys go through uac-r2. ACME hold.
- rules-engine-r1 waits for 040 and 012 on master.
- The `DataverseEntitySchemaTests` reds clear with the next master merge (#2060).
