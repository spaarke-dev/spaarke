# Current Task State

> **Last Updated**: 2026-12-13 (037b b2c merged)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Active task** | None in progress. **061 COMPLETED 2026-12-13** (uac-r2 pass 2 accepted at 8f8e4828b3; merged 4378a9eba9, owner go). Owed from 061: the IFamilyMemberSource adapter when rules t420 lands (caller-readable RightIds only, 30-member 422 must-fire); a CAPABILITY-INDEX row; #4259 and #4260 filed. NEXT: the next 🔲 in TASK-INDEX by dependency (037b b2c/b3/b4, then 062 → 063 → 064), at the owner's go. |
| **038a test fallout** | FIXED and merged 841fe49740 (uac-r2 accepted at d718609827; owner go): IP test worlds hold an IP owner team; record_owner_ip_owner_team_unresolved is Retryable in RecordProcedureDecisionJob (never a default-team fallback). Full BFF run: 29 load timeouts in host-based tests, which pass alone (311/311). |
| **Branch tip** | `work/spaarke-ip-module-r1`, pushed (4378a9eba9 or later). Contains 037b b1/b2a/b2b/b2c + engine path, 038a + its fallout fix, 061; uac-r2 reviews complete for both (038a Pester 892/892, 5.7.1). |
| **037b remaining** | b3 (completion job: links, Decision Record, rules trigger) and b4 (creating Action). b2c MERGED 20e209265b (uac-r2 accepted at 01bc61d0a9; owner go). For b3 (notes/task-037b2c-notes.md): the Decision Record names A as decider and B as completer separately, using the row's `CompletedBy` (shown only at Completed; never `StoredCompleter`, ArchTest-pinned); word it "completed the run"; take members by run key and add a stalled-run sweep (DEF-26 #4278). Engine path refused until rules 406 registers `IEngineRunConfirmation`. |
| **Master order (owner 2026-12-12)** | IP branch HELD off master until a published SpaarkeMaster release with all 10 IP tables is imported on every H7b stamp (ACME, DEV; provisioning-r1 confirms). Source-only PR #4227 MERGED (5dc7c23670). Release: provisioning-r1 asked the owner directly (it does not take relayed goes); owner 2026-12-13: provisioning-r1 is for demo/customer deploys, not needed for DEV work. IP master PR must remove `CodeLandsLater` (AccessPermissionTablesGuardTests) and re-decide the InvoiceLookupCoverage exclusion for sprk_iprenewal.sprk_invoiceid. Release/runbook condition (uac-r2): no IP role assigned on any stamp until the IP code ships, never to flagged externals. |
| **Rules engine coordination** | OQ-1, OQ-8 settled in the contract (0eaf24e3ad). 603 owns the Decide-lane wizard; 043 only the Matter Management family wizard. Rules waits on: release (406, 405, 408b B, 500b, 603), 061→062→063→064 (405, 410). Tell rules-engine-r1 when renewal outcome option values reach SpaarkeMaster, and when t420 lands (IFamilyMemberSource adapter task). Rules:Facts:IpAdapterEnabled stays off until 406. |
| **DEV live state** | Run and renewal tables applied, published, -Verify PASS (2026-12-12). IP roles applied 2026-12-11. IP owner team not created (038b, DEV-only run at owner go). |
| **Other open items** | DEF-25 #4184. 038b = local branch ip-r1/task-038b (TASK-INDEX row). |

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"` (Node is not on this shell's PATH until a restart). Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Pester 5.7.1 is installed for this account (CI's version).
