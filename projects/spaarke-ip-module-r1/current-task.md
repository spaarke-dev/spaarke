# Current Task State

> **Last Updated**: 2026-12-11 (late; checkpoint at 85% context)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch tip** | `work/spaarke-ip-module-r1` at 5797f264c4 or later (pushed). origin/master merged in (befa8a0d46). ArchTests baseline 0 failures. |
| **037b (agent worktree `C:\wt\ip037`, branch `ip-r1/task-037`, local only)** | b1 (run table) + b2a (caller gate, run token, binding) CLOSED by uac-r2 (last fix a4281c3b84). **b2b (`CommitAsync`) DONE** at `4a44456647` (wip commits a6a4dc5137, 0484825ec3; squash before merge): 209/209 wizard tests, ArchTests 3548/3548, mutations caught. NEXT: send b2b to uac-r2 pass 1 (notes `notes/task-037b2b-notes.md` in ip037); send rules engine the errorCode list (IpFamilyWizardStorableRefusalCodes, 29 codes; facts reuse ip_classification_undecided / ip_filingtype_iptype_mismatch). Known limit K-b2b-1: losing racer answers jobState failed while run Completing — fix in next slice (re-read the run and answer its real state). Remaining: engine path (stricter form: Known gains derived run id + proposal; 400 for client members), b2c completion, b3 job (links, Decision Record, creating Actions, rules trigger), b4. |
| **038 (new, blocks 047 + 037b deploy)** | Memberless IP owner team owns non-secure IP rows (uac-r2 ruling). DEV probe done 2026-12-11 (owner go): default team and roleless team REFUSED 0x80040299; team with Read and Secure Record Owners ALLOWED; cleanup verified (notes/task-038-probe-evidence-2026-12-11.md). Design-note agent running in `C:\wt\ip038` (branch `ip-r1/task-038`); note goes to uac-r2 for two passes. |
| **DEV live state** | IP roles: `-ApplyRoles` done 2026-12-11 (team "Spaarke IP Users" in Spaarke Business Unit 1, 8 privileges, verify x3 + census clean, accepted by uac-r2). Full SpaarkeMaster import SKIPPED (owner): IP pieces deploy by script. Not yet applied: run table schema, renewal schema, IP owner team/role (038). |
| **Holds** | Release window: no master merge touching SpaarkeMaster / role XML / `config/*role*.json` until provisioning-r1 confirms SpaarkeMaster 1.3.9.0 publish. #4128 stays open until provisioning runs the IP role step (task 067 constraint). |
| **Owner questions open** | None pending. Each future live DEV write (run table schema, owner team, probes) needs the owner's go at the time. |

## Next after this wave

037b remaining slices → 043; 038 build after uac-r2 accepts the design; 061 → 062 → 063 → 064; 047 after 037 + 038; IP branch → master PR after the release window closes, with owner go.

## Commit notes

- Before each commit: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`. Merge commits may skip hooks. Never `git stash`. Fresh restore may need `-p:NuGetAudit=false`. Repo is public: no access-gap mechanism in commits or issues.
