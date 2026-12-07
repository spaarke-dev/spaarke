# Current Task State

> **Last Updated**: 2026-12-07
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none (project initialized; execution not started) |
| **Step** | — |
| **Status** | none |
| **Next Action** | When the owner says "continue": run Wave 1 from `tasks/TASK-INDEX.md` (001, 002, 003, 011, 013, 017 in parallel; 010 in the main session) through task-execute |

### Critical Context
- `/project-pipeline` ran on 2026-12-07 and stopped after registration by owner decision ("Initialize only").
- 50 POMLs were written; `Validate-TaskPoml.ps1` reports 50 clean.
- The project sits under Epic **#1300** (INTEGRATION AND DATA MANAGEMENT).

## Open items for the owner (raised at initialization)
- Task 054 goes beyond FR-22 in two ways. It gates Correction batches too, and lets a later batch inherit a sign-off when the crosswalk hash is the same. Confirm or trim at task start.
- Task 053 stops for the owner to pick where the AI crosswalk pass runs. The author recommends the BFF AI route, with the operator relaying labels only.
- Task 062 lists the rows a batch only updated, and does not reset them. Rollback runs in the job under a time-boxed Delete-only role, separate from the migration role, which has no Delete.
- Task 080 adds two total-row columns to `sprk_importbatch` (owner OK).
- Task 036 adds an `onboarding-reports` container to `ebilling-file-store.bicep`, and 011 touches `sprk_storedfile`. Both are owned by ebilling-r1, so coordinate first.
- Twelve POMLs are 15.0–16.7 KB, slightly over the 15 KB target. Accepted; trim if a task grows.
- Tasks 070, 071 and 082 are externally gated: IP schema, a rules engine consumer, and D-ON-04 respectively.

## Blockers
**Status**: None for Wave 1. Each live change (DEV schema, deploys, loads) still needs the owner's OK.

## Quick Reference
- Project CLAUDE.md: `CLAUDE.md` · Task index: `tasks/TASK-INDEX.md` · Spec: `spec.md` · Plan: `plan.md`
- Hand-over note: `C:\Users\RalphSchroeder\AppData\Roaming\Claude\side-session-notes\local_d24ab78c-7dc7-438c-94c1-d400b75359c8\data-onboarding-r1-handover-2026-12-07.md`
