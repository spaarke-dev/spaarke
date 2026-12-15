# Current Task State

> **Last Updated**: 2026-12-15 (037b b3a merged)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active task** | **037b slice b3b** (next; not started). b3a MERGED into the work branch 2026-12-15 (3876761004, owner go; uac-r2 AGREE at 9937792eef after two passes + scoped check). b3b = the Decision Record for a run, keyed on (run, final status), append-only; completer only from CompletedBy of a Completed run, worded "completed the run". Then **b4** (creating Action + the rules.evaluate `ipmember` trigger per member of a Completed run; none on Failed). Branch for b3b: cut from the work branch tip. 061 COMPLETED 2026-12-13 (owed: the IFamilyMemberSource adapter when rules t420 lands). |
| **038a test fallout** | FIXED and merged 841fe49740 (uac-r2 accepted at d718609827; owner go): IP test worlds hold an IP owner team; record_owner_ip_owner_team_unresolved is Retryable in RecordProcedureDecisionJob (never a default-team fallback). Full BFF run: 29 load timeouts in host-based tests, which pass alone (311/311). |
| **Branch tip** | `work/spaarke-ip-module-r1`, pushed (4378a9eba9 or later). Contains 037b b1/b2a/b2b/b2c + engine path, 038a + its fallout fix, 061; uac-r2 reviews complete for both (038a Pester 892/892, 5.7.1). |
| **037b remaining** | b3b, b4. b3a known limits (task-037b3a-notes.md): K6 plain membership mode lists link ids by creator (ids only); K7 a run with no requester stays Completing, and the stalled-run sweep (DEF-26 #4278 item 2); CodeLines `//`-in-string limit; Readers 4/0/0 shows a link's requester to row readers (accepted). Deploy order: DEV creator column -Verify PASS (done 2026-12-15) before any BFF with b3a reaches DEV. |
| **Master order (owner 2026-12-12)** | IP branch HELD off master until a published SpaarkeMaster release with all 10 IP tables is imported on every H7b stamp (ACME, DEV; provisioning-r1 confirms). Source-only PR #4227 MERGED (5dc7c23670). Release: provisioning-r1 asked the owner directly (it does not take relayed goes); owner 2026-12-13: provisioning-r1 is for demo/customer deploys, not needed for DEV work. IP master PR must remove `CodeLandsLater` (AccessPermissionTablesGuardTests) and re-decide the InvoiceLookupCoverage exclusion for sprk_iprenewal.sprk_invoiceid. Release/runbook condition (uac-r2): no IP role assigned on any stamp until the IP code ships, never to flagged externals. |
| **Rules engine coordination** | OQ-1, OQ-8 settled in the contract (0eaf24e3ad). 603 owns the Decide-lane wizard; 043 only the Matter Management family wizard. Rules waits on: release (406, 405, 408b B, 500b, 603), 061→062→063→064 (405, 410). Tell rules-engine-r1 when renewal outcome option values reach SpaarkeMaster, and when t420 lands (IFamilyMemberSource adapter task). Rules:Facts:IpAdapterEnabled stays off until 406. |
| **DEV live state** | Run and renewal tables applied, published, -Verify PASS (2026-12-12). IP roles applied 2026-12-11. **2026-12-15 (owner go):** `sprk_iprightlink.sprk_createdbyperson` created (Set-IpLinkSchema -Apply, -Verify PASS), then Set-ChildRecordCreatorPersonSchema -Apply secured it AND `sprk_ipwizardrun.sprk_createdbyperson` (never secured before; owner chose "apply both"), with the BFF-Managed Field Readers (4/0/0) and Writers (4/4/4) grants; -Verify PASS. Scripts run from ip-r1/task-037b3 (C:\wt\ip037, 037b b3a). A BFF with b3a must not reach DEV before this (it now has). IP owner team not created (038b). |
| **Other open items** | DEF-25 #4184. 038b = local branch ip-r1/task-038b (TASK-INDEX row). |

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"` (Node is not on this shell's PATH until a restart). Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Pester 5.7.1 is installed for this account (CI's version).
