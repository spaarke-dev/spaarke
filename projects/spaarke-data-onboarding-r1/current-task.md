# Current Task State

> **Last Updated**: 2026-12-09 (task 048 closed; no task in progress)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | None in progress. Task 048 is ✅ (0393f05620..3aa55ff0b8; uac-r2's gate ACCEPTED F1(A)). Pick the next task from `tasks/TASK-INDEX.md` on the owner's word. |
| **Owner decisions open** | 1. DONE 2026-12-09: the `sprk_triggerpolicyrequestedby` column is live on DEV (verified) and in SpaarkeMaster source. Other environments still need the SpaarkeMaster import plus `-VerifyOnly` before this BFF reaches them. <br>2. DONE 2026-12-09: `Set-ChildRecordCreatorPersonSchema.ps1 -Verify` on DEV passed. <br>3. Merging PR #3963. <br>4. The master PR for this branch. It must say that pre-column batches get 409 STAGER_UNKNOWN at approval with four-eyes on; a backfill needs its own OK. |
| **Owned elsewhere** | K3 (the add-in role's Write, Delete and Share on `sprk_processingjob`) is owned by uac-r2: its script, run on the owner's go. Do not change the role here; uac-r2 says when it is live. |
| **Waiting on peers** | ip-module-r1 has our provisional DEF-18 answer for task 070: our writer calls their allocator with the named number, and no system-principal path (`notes/coordination-log.md`). |

## Decisions in force

- Four-eyes bars: the creator, the request author (`sprk_triggerpolicyrequestedby`), the current stager, and every type-8 run's person. Any unknown person fails closed.
- K1: task 034 needs a binding test for its Staged→Validated row-version guard (tracked in 034's POML).

## Standing (unchanged)

- The owner gates every live step. DEV BFF deploys go through uac-r2. ACME hold.
- rules-engine-r1 waits for 040 and 012 on master.
- The `DataverseEntitySchemaTests` reds clear with the next master merge (#2060).
