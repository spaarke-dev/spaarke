# Current Task State

> **Last Updated**: 2026-12-09 (task 048: F1(A) committed as 3aa55ff0b8, at uac-r2's gate)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 048 BFF batch create + trigger-policy request routes (`tasks/048-batch-create-trigger-policy-request.poml`). FULL, opus/high, directional. Owner: "Start 048". |
| **Commits** | Local, not pushed: 0393f05620, 3045c5cb5c, 07c32a4f10, 49b573dba2 (F1(B), withdrawn by uac-r2), d830227c23, **3aa55ff0b8 (F1(A) fix)**. |
| **State** | Blocked on (1) uac-r2's re-check of 3aa55ff0b8, which covers the fix diff and its callers, and (2) the owner's OK for the DEV schema run that adds `sprk_triggerpolicyrequestedby`. Until that column exists on an environment, this branch's BFF cannot create batches there: the create writes the column. |
| **F1(A) as built** | `sprk_triggerpolicyrequestedby` (field-secured lookup → systemuser, audited) is written only by the create and by each stored PUT (= caller), never by a stage start. The PUT no longer writes `sprk_stagedby`, so 042 is its only writer (042's POML is amended). Four-eyes bars the column; an unknown author is STAGER_UNKNOWN. The Decision Record carries a `policyRequestedBy` fact outside the key and hash. K2: the writer refuses an unknown or barred creator or request author. Tests: the required must-fire with a simulated validate start, test (ii) and the direct refusal are mutation-checked. |
| **Results** | BFF filter 1466/1466; ArchTests 3149/3149; job 149 passed, 42 skipped; schema Pester 74/74; BFF and job build with `-warnaserror`. |
| **K3 (owner + uac-r2; not ours to change live)** | "Spaarke Office Add In User" holds Basic Write, Delete and Share on `sprk_processingjob`. Stage runs are approver-team-owned, and Basic covers team-owned rows (MS Learn), so an approver who holds the add-in role can delete or retarget their run and drop out of four-eyes. Fix: drop Write, Delete and Share from that role on DEV (owner OK), then export. |
| **Next** | uac-r2 has the commit and K3. The owner has the 🔔 for the schema run and the role change. Once the gate passes, close 048: POML status, TASK-INDEX ✅, drift check, devops sync, push. |

## Decisions in force

- uac-r2 accepted: Draft creator-only; no PUT on Validated or later (stale job columns stay inert); server-only person; the run query; `createdBy` outside the key and hash; census Waived (Permanent); the four known limits.
- K1: task 034 needs a binding test for its Staged→Validated row-version guard (tracked in 034's POML).

## Standing (unchanged)

- The owner gates every live step. DEV BFF deploys go through uac-r2. ACME hold.
- rules-engine-r1 waits for 040 and 012 on master.
- The `DataverseEntitySchemaTests` reds clear with the next master merge (#2060).
