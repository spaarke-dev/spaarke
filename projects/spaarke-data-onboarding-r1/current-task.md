# Current Task State

> **Last Updated**: 2026-12-09 (task 040 closed)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Between tasks. 040 DONE 2026-12-09: `ImportTriggerPolicy` at 7643e51dd4, write-up `notes/040-trigger-policy.md` (decisions, review, seeding proof, publish +0.14 MB whole branch). |
| **Next startable** | **048** BFF batch create and trigger-policy request routes (036 + 040 done; uac-r2 gate before merge; two adversarial passes; owner rule D-ON-24: ownerid = approver team by `BatchApproverTeamId`; map 0x80040299 on create to a configuration error). **063** batch signals and contract test (036 done). 030 still waits on 017. |
| **Next Action** | Ask the owner which of 048 / 063 to start, then run task-execute on it. |

### Open with the owner
- Merge PR #3963 (edge-column probe; uac-r2 APPROVED).
- Q-O8 (duplicate check on a resubmitted historical invoice), Q-O9 (rollback of rows a batch only updated); earlier Q-O1/2/3/5/6, Q-F3; items 054, 053, 080, 004, 020.
- Live steps: 012, 018, 021, 003, 002, 001, 017.
- Master PR on owner go; then tell ebilling-r1, provisioning-r1, uac-r2, and **rules-engine-r1** (waits for 040 and 012 on master before it builds its gate, its tasks 413/415 at 123350818a).

### Peer state
- rules-engine-r1: has 040 signatures and the gate (row's `sprk_importbatch` → `ParseApproved` → not-Released suppression → `default` when the table is not covered → `IsLive`). Owns `sprk_jobtype` 9; we use 8.
- uac-r2: ACME hold — no onboarding BFF with the batch edge to ACME until SpaarkeMaster with the batch columns is imported there and `-VerifyOnly` passes. Approver role live check results sent.
- ebilling-r1: its Deploy-EbillingStoredFileSchema label change stays in our master PR.

### DEV state
Batch schema (011) live and verified; approver role "Spaarke Onboarding Approver" live at Read Basic, not assigned to any team; live access check passed, 0 test rows left.

### Standing rules
Agents never git stash, commit or checkout. The owner OKs every live change. No merge to master without the owner. DEV BFF deploys go through uac-r2. No hand-written solution XML reaches master. Pester 3.4 for our tests. Edit files with the Edit tool, never a Python `open("w")` that can fail mid-write (it truncated a file on 2026-12-09).
