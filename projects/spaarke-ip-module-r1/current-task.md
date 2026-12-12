# Current Task State

> **Last Updated**: 2026-12-12 (checkpoint at 85% context)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch tip** | `work/spaarke-ip-module-r1`, pushed (9f12f2bb1d or later). Contains 037b slices b1, b2a, b2b + engine path (merged 04137b3afa; uac-r2 access review COMPLETE). |
| **037b remaining** | b2c (completion by a non-starter), b3 (job: links, Decision Record, rules trigger), b4 (creating Action, app-only). Engine path is refused in practice until rules engine task 406 registers `IEngineRunConfirmation` (binding: Known only from the engine-written intent row AND only for the intent's confirmer; `VerifyAsync(runId, familyId, intentId, callerSystemUserId, ct)`). 406 starts when the IP branch reaches master. |
| **038 (worktree `C:\wt\ip038`, branch `ip-r1/task-038`, local)** | Design ACCEPTED (uac-r2). Code pass 1 = FIX (logic sound). Agent running: fix 3 ArchTest failures from the 037b merge (sprk_ipwizardrun census/pins), UTF-8 re-save of config/ip-owner-role.json + encoding guard, two caller pins, -Verify team filters (teamtype 0, not default) + decoy Pester, known limit (subtree / nested Secure Record unit), and the SPLIT: 038a stays on ip-r1/task-038 (resolver, reconciler, guards, -Verify checks, plain role file, never-list fix + parity guard); 038b = new local branch ip-r1/task-038b (DeclaredRoleFiles, EmbeddedResource, CustomerOwnerRoleSet, ProcedureVersion=3, control-plane tests). NEXT: send 038a head to uac-r2 pass 2 and provisioning-r1 code review; then merge 038a into the work branch. |
| **Master order (agreed uac-r2 + provisioning-r1)** | IP branch (with 037b + 038a) → master first, at owner go, CI green incl. Tier 2 annotations; PR body notes H7b re-check on next upgrade and "non-secure IP creates refuse until 038b". Then a SpaarkeMaster release carrying all 10 IP tables (needs sprk_iprenewal + sprk_ipwizardrun Entity.xml synced from DEV into source). Then 038b to master (+ guard: every declared/embedded owner-role table has an Entity.xml); L2 deploy only after the release is on every H7c stamp. 1.3.9.0 hold is lifted. |
| **DEV live state** | 2026-12-12 owner go: run table (sprk_ipwizardrun) and renewal table (sprk_iprenewal) APPLIED on DEV. Run table -Verify PASS but NOT published (script called a missing Publish-EbCustomizations). Renewal: -Verify false FAIL on Money _base columns and crashes in the solution-membership step, so probably not published. Agent fixing both scripts (read-only verify only); then the main session runs the publish (covered by the owner's go) and re-verifies. IP roles applied 2026-12-11. |
| **DEV owner team for 047 (not started)** | After both schemas published: run Set-CustomerOwnerTeams from ip-r1/task-038b against DEV only: dry run → bring plan to uac-r2 + provisioning-r1 (must show changes ONLY for the IP owner team/role) → owner go → -Apply → -Verify x3 + §8 evidence to uac-r2 (ids out of git). Not on ACME before the release. |
| **Other open items** | DEF-25 #4184 (scheduled correction of user-owned IP rows; go-live condition). Action→right link: rules engine adopted option (b) (re-check against its evaluate run; re-filing stays); awaiting uac-r2's call, no change on our side. Next: sync the two new tables into SpaarkeMaster source (046-style) for the release. |
| **Owner decisions this stretch** | Q6: R1 IP family/inventor creates only from the customer top unit (accepted). Run + renewal tables on DEV: yes. |

## Commit notes

- Before each commit: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`. Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`.
