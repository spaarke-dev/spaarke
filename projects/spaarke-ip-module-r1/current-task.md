# Current Task State

> **Last Updated**: 2026-12-11 (late; checkpoint at 85% context)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch tip** | `work/spaarke-ip-module-r1` at dd99f0dc68 or later (pushed). **ArchTests baseline = 0 failures** (046 fixed the 3 known). Merged today: 051 ✅, 060 🟡, 060b (invoice lookup), 046 🟡 (squash), ratchet fix e80f68dc0a. |
| **Running agents** | **037** (`C:\wt\ip037`, branch `ip-r1/task-037`, opus): 037a accepted by uac-r2 (b1775f20a8, a267943d58; work branch merged in at 4c32b5c544). Now building **037b slice b1** (run table `sprk_ipwizardrun`: schema script dry run, table rules, secure lists, run-row writer), then b2 (sync commit), b3 (ADR-004 job + rules.evaluate), b4 (creating Action, fixed-body writer). Each slice to main, access slices to uac-r2 (two passes). **master-sync** (`C:\wt\ipmaster`, branch `ip-r1/master-sync`, opus): merging origin/master INTO the IP branch (12 conflicts: SpaarkeMaster Relationships XML + RecordTableRules/ledger/guard lists); solution version must exceed master and 1.4.0.0; b3 needs EvaluateActionPayload from master. |
| **037b binding conditions** | All in the 037 POML constraints (uac-r2 + rules engine): run row first; job write set pinned; run-binding to (family, run id) with fresh completer checks, completion only, completer field; `IEngineRunConfirmation.VerifyAsync(runId, familyId, intentId)` (rules engine implements in 406; app read only after caller Write check; callers pinned); creating Action fixed body (regarding right, sprk_eventtypecode from new filing-type column, sprk_basedate required, sprk_source=1, run key; no assignee/access cols); codes ASSET.FILING.RECORDED / ASSET.NATIONAL_PHASE_ENTRY.RECORDED; linksPending for 061; no party copies; Decision Record only when run final; refusal codes allow-list. Draft CommitAsync signature sent to rules engine (406/603 build against it; send errorCode list at b2). |
| **Owner questions open** | (1) 046 DEV import: hold until after master merge (recommended) or import now. (2) Go for `Set-IpPartySchema.ps1 -ApplyRoles` on DEV (moves "Spaarke IP Users" team to customer BU + IP role grants); uac-r2 order: -Verify, -ApplyRoles, read back 3x, secure BU census over ALL teams holding IP roles, evidence to uac-r2; if move PATCH refused, grant must not run. Later: run-table and renewal schema applies. 054 DEV apply: do not re-ask. |
| **Issues filed today** | #4128 (ISS-040 owner team BU placement, uac-r2 label; private detail in shared notes folder ip-owner-team-bu-private-2026-12-11.md), #4129 (ISS-041 Restricted floor, prereq of 031), #4130 (ISS-042 class/key-change race, known limit). |
| **Settled today** | OQ-3 (engine-writable expiry/nextRenewal); renewal → sprk_invoice lookup (citation; 063 conditions); links window option (a) with document-level linksPending + required completion trigger; party facts from effective rows. |
| **Pending reply** | Rules engine asked (2026-12-11) about sprk_event.sprk_regardingipright: always set on Actions? who writes, fixed after create? which IP task brings it to master? Answer: task 015 schema (done in DEV), now in SpaarkeMaster source via 046 squash on the IP branch; reaches master with the IP branch merge (after master-sync + owner go). |

## Next after this wave

037b slices → 043 (after 037); 061 → 062 → 063 → 064; 047 (phase-1 BFF deploy via uac-r2 gate) after 037; IP branch → master PR after master-sync, with owner go.

## Commit notes

- Before each commit: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`. Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues.
