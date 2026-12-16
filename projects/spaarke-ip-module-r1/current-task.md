# Current Task State

> **Last Updated**: 2026-12-15 (task 037 complete; 062 next)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active task** | **062 engine seam and stub engine** (not started; owner go needed to start). Task 037 COMPLETE 2026-12-15: b4 merged (no-Action test; uac-r2 AGREE at 62d275bb1c, owner go). The wizard-member creating Action, the `rules.evaluate` "ipmember" trigger and the filing-type code column moved to 062; constraints in the 062 POML (uac-r2 writer/idempotency rulings, rules-engine answers, uac-r2 resolution: the rules-engine entry point applies, the IL pin stays, ruling A uses the user who acted on the right, two passes). **At 062 start:** send rules-engine-r1 the call shape (per member: ActionEventId, RightId, FamilyId, PassKey "ipmember") and the filing-type code list. Slice worktree C:\wt\ip037 holds merged branches only. Then 063 → 064. |
| **038a test fallout** | FIXED and merged 841fe49740 (uac-r2 accepted at d718609827; owner go): IP test worlds hold an IP owner team; record_owner_ip_owner_team_unresolved is Retryable in RecordProcedureDecisionJob (never a default-team fallback). Full BFF run: 29 load timeouts in host-based tests, which pass alone (311/311). |
| **Branch tip** | `work/spaarke-ip-module-r1`, pushed (4378a9eba9 or later). Contains all of 037 (b1-b4 + engine path), 038a + its fallout fix, 061; uac-r2 reviews complete for both (038a Pester 892/892, 5.7.1). |
| **037 follow-ups** | DEF-26 #4278 item 2 (stalled-run sweep) must reuse `IpWizardDecisionRecorder` (uac-r2). DecisionRecordWriter logs the raw run id; switch to the run reference. Known limits: task-037b3a/b3b/b4 notes. |
| **Master order (owner 2026-12-12)** | IP branch HELD off master until a published SpaarkeMaster release with all 10 IP tables is imported on every H7b stamp (ACME, DEV; provisioning-r1 confirms). Source-only PR #4227 MERGED (5dc7c23670). Release: provisioning-r1 asked the owner directly (it does not take relayed goes); owner 2026-12-13: provisioning-r1 is for demo/customer deploys, not needed for DEV work. IP master PR must remove `CodeLandsLater` (AccessPermissionTablesGuardTests) and re-decide the InvoiceLookupCoverage exclusion for sprk_iprenewal.sprk_invoiceid. Release/runbook condition (uac-r2): no IP role assigned on any stamp until the IP code ships, never to flagged externals. |
| **Rules engine coordination** | OQ-1, OQ-8 settled in the contract (0eaf24e3ad). 603 owns the Decide-lane wizard; 043 only the Matter Management family wizard. Rules waits on: release (406, 405, 408b B, 500b, 603), 061→062→063→064 (405, 410). Tell rules-engine-r1 when renewal outcome option values reach SpaarkeMaster, and when t420 lands (IFamilyMemberSource adapter task). Rules:Facts:IpAdapterEnabled stays off until 406. |
| **DEV live state** | Run and renewal tables applied, published, -Verify PASS (2026-12-12). IP roles applied 2026-12-11. **2026-12-15 (owner go):** `sprk_iprightlink.sprk_createdbyperson` created (Set-IpLinkSchema -Apply, -Verify PASS), then Set-ChildRecordCreatorPersonSchema -Apply secured it AND `sprk_ipwizardrun.sprk_createdbyperson` (never secured before; owner chose "apply both"), with the BFF-Managed Field Readers (4/0/0) and Writers (4/4/4) grants; -Verify PASS. Scripts run from ip-r1/task-037b3 (C:\wt\ip037, 037b b3a). A BFF with b3a must not reach DEV before this (it now has). IP owner team not created (038b). |
| **Other open items** | DEF-25 #4184. 038b = local branch ip-r1/task-038b (TASK-INDEX row). |

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"` (Node is not on this shell's PATH until a restart). Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Pester 5.7.1 is installed for this account (CI's version).
