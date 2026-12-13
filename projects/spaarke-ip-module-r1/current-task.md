# Current Task State

> **Last Updated**: 2026-12-12 (after the restart: 038a accepted, IP branch held for the release)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch tip** | `work/spaarke-ip-module-r1`, pushed (a3900d2a70 or later). Contains 037b slices b1, b2a, b2b + engine path (merged 04137b3afa) and 038a (merged a3900d2a70); uac-r2 access reviews COMPLETE for both. |
| **037b remaining** | b2c (completion by a non-starter), b3 (job: links, Decision Record, rules trigger), b4 (creating Action, app-only). Engine path is refused in practice until rules engine task 406 registers `IEngineRunConfirmation` (binding: Known only from the engine-written intent row AND only for the intent's confirmer; `VerifyAsync(runId, familyId, intentId, callerSystemUserId, ct)`). 406 starts when the IP branch reaches master. |
| **038a (MERGED into the work branch 2026-12-12, a3900d2a70, owner go; from `ip-r1/task-038` head 0c1c088ad2)** | uac-r2 pass 2 ACCEPTED 2026-12-12 (access review complete). Fresh runs after the 2026-12-12 crash (15:08–15:37): BFF build clean; ArchTests 3584/3584; BFF ownership/reconciler/IP groups 7723/7723; control plane 5185 + 1 skipped. Own Pester counts NOT run: this Windows account has only Pester 3.4; installing Pester 5 needs owner OK (uac-r2 acceptance asks for our counts). Pending: K2 comment fix (parity test and ExternalCollaboratorRoleDefinitionTests say "H7c"; it is H7b and H11c). NEXT: the source-only SpaarkeMaster PR for the release (provisioning-r1 route, decisions.md 2026-12-12). 038b = local branch ip-r1/task-038b (see TASK-INDEX). |
| **Master order (owner 2026-12-12)** | The IP branch (with 037b + 038a) is HELD off master until a published SpaarkeMaster release carries all 10 IP tables (provisioning-r1 F1: the branch's 9 IP entries in config/secure-record-owner-role.json make H7b refuse on stamps without them; see decisions.md 2026-12-12). Open question: the release needs all 10 IP tables' Entity.xml in SpaarkeMaster source on master, but the IP branch holds them (sprk_iprenewal, sprk_ipwizardrun not yet synced at all). Then 038b to master; L2 deploy only after the release is on every H7c stamp. PR body: K1 rows (task 015 record types, task 041 grid row) are deliberate. |
| **Source-only SpaarkeMaster PR** | #4227 MERGED to master 2026-12-12 (5dc7c23670, squash, owner go; uac-r2 + provisioning-r1 accepted; known limits in its body). NEXT: provisioning-r1 plans the release (expectations file, version bump), each step at owner go. The IP branch may go to master only once a published release with all 10 IP tables is imported on every H7b stamp; its master PR must remove `CodeLandsLater` (AccessPermissionTablesGuardTests) and re-decide the InvoiceLookupCoverage exclusion for sprk_iprenewal.sprk_invoiceid. |
| **DEV live state** | 2026-12-12: run table (sprk_ipwizardrun) and renewal table (sprk_iprenewal) applied, published, -Verify PASS on both (scripts fixed, a50ce7fce6). IP roles applied 2026-12-11. |
| **DEV owner team for 047 (not started)** | After both schemas published: run Set-CustomerOwnerTeams from ip-r1/task-038b against DEV only: dry run → bring plan to uac-r2 + provisioning-r1 (must show changes ONLY for the IP owner team/role) → owner go → -Apply → -Verify x3 + §8 evidence to uac-r2 (ids out of git). Not on ACME before the release. |
| **Other open items** | DEF-25 #4184 (scheduled correction of user-owned IP rows; go-live condition). Action→right link: rules engine adopted option (b) (re-check against its evaluate run; re-filing stays); awaiting uac-r2's call, no change on our side. Next: sync the two new tables into SpaarkeMaster source (046-style) for the release. |
| **Owner decisions this stretch** | Q6: R1 IP family/inventor creates only from the customer top unit (accepted). Run + renewal tables on DEV: yes. |

## Commit notes

- Before each commit: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`. Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
