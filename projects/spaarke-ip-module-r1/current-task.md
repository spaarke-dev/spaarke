# Current Task State

> **Last Updated**: 2026-12-23 (405b landed; owner decisions answered; waiting for engine 405c)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`, pushed, clean. Holds 064a, 064g-1, 064h, the renewal key removal, base-date check, import batch, history slice 1, stage change (7be44e7caf), engine 405a and 405b (838ad402c7). The renewal switch is off by default. rules-engine lands here too: **never rebase or force-push**; update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Public repo rule** | Commits, notes, issues and test names say what is REQUIRED, not what is missing. Shapes, briefs and detail: shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **In progress** | **Last changed by, slice 1:** an implementer agent builds it in `C:\wt\iptrace`, branch ip-r1/last-changed-by (local, uncommitted until it reports). Brief `ip-last-changed-by-slice1-brief.md`; shape and ten rulings `ip-shape-last-changed-by.md`. When it reports: read the diff, push, send uac-r2 the commit (one pass). |
| **Closing role** | ip-r1/close-role at dff67a1645 (`C:\wt\iprole`), pushed, uac-r2 AGREE. Uncommitted there: the order guard uac-r2 asked for before the live step (script refuses the grant until stage and closed reason are secured; ArchTest for releases; DEF-42). 41 script tests pass; ArchTests in task bcatz0ogh. Then commit, push, uac-r2, and tell provisioning-r1 the release rule. The live grant needs the owner's go. |
| **Exact next action** | 1. Handle the agent's report and uac-r2's answer (rows above). 2. When rules-engine-r1 sends the 405c sha: start the merge sequence below. 3. Free work meanwhile: short shapes for DEF-46 (#4474) and DEF-47 (#4475; includes "Paid by another channel" set by a person). |
| **Open owner questions** | Asked 2026-12-23: may reviewed, passing IP work be merged into the IP work branch without asking each time (uac-r2 relayed such a rule; it needs the owner's word here)? Later: is the date required when a right moves to granted or registered (proposed: remind only)? Who is told when renewal history can't be read (proposed: the paralegal; an administrator corrects)? Are renewal rows imported at all (OQ-7)? |

## Merge sequence after 405c (each merge on the owner's go)

1. **Row state:** ip-r1/renewal-row-state 023114ad53 (`C:\wt\iprowstate`). uac-r2 AGREE, final.
2. **History slice 2:** ip-r1/renewal-history 2e8cea7b76 (`C:\wt\iphistory`). Content agreed. Merge 023114ad53 in first; tick rules-engine-r1's box for contract "1.7.0 (clarification)" (acknowledged 2026-12-23) and note that the engine relies on `KindOf`/`UnknownOutcome`. uac-r2 gives the merge verdict on that head against a clean merge.
3. **Scope, office zone, lease:** ip-r1/renewal-lease-confirm bce6068888 (`C:\wt\ipscope`). uac-r2 AGREE, final.
4. Full unit suite, ArchTests and size ONCE, on the final head. A time-out whose class passes alone is accepted (#4512; the container test is fixed in PR #4511), any other failure is not; name them. Then give rules-engine-r1 the ONE final sha.

**Conflicts, resolved only after 405c is in** (it holds most of the shared engine changes):
- `RaiseRenewalHandler.cs`: keep that it records "paid by another channel" from our row, then returns W3's answer with its `PeriodStanding` (`Settled`).
- `DoNotRenewExecutionTests.cs`: the handler takes a `CompletionActionEnqueuer`.
- `ip-fact-contract-v1.md`, change log only: keep all rows in version order.
- `RefuseAppOnlyWriteCharacterization.golden.txt`: rules-engine-r1 regenerates it at the 405c merge; at ours compare by column name and send uac-r2 the counts.

## Agreed, not built

- **Lapsed fee at a reinstatement:** settled with both sessions, `ip-shape-reinstatement-fee-task.md`. Built with 064f and engine 405d. The raise carries the record's id and a key built from it (contract MINOR; send rules-engine-r1 the text first).
- **Order (owner 2026-12-23, decisions.md):** 405k before the renewal switch, 405g after it, before the project closes and before a customer environment gets automatic renewals. **064c-4** may go live after 405k and 405n with guards G1 and G2; conditions in defer-issues.md.
- **Grant and registration dates; one renewal history:** `ip-shape-grant-registration-dates.md`, `ip-shape-one-renewal-history.md`, rulings at the end of each.
- **Conditions of the renewal switch:** defer-issues.md. Among them: `lease_lost` in the engine's start-again mapping, a right with two open periods shown by the daily check, field security on `sprk_officetimezone`, `sprk_paidon`, `sprk_pipeline`.
- **Next slices, in order:** field-security script (after 405c brings PeriodStanding; brief `ip-field-security-script-brief.md`; four targets plus the name column); grant and registration dates; links on the right; filing types admin route; milestone Action for 405k; batched reads #4260; then 064c-2 to 064c-5, 064b, 064d, 064e, 064f, 064g-2.

## Live steps (none done; dev only; each on the owner's go in uac-r2's session)

- Dev runs build 97 (edd015abb0, no IP code) since 2026-12-23T13:13Z; uac-r2's gate result on it was still to come. Dev holds no IP rights.
- Securing `sprk_stageid` only once dev runs a build with 7be44e7caf; `-Verify` proves Read on stage, lifecycle and closed reason for the application, an IP User and an IP Administrator. Then the closing role. Renewal key: `notes/renewal-key-removal.md`.

## Merging master (once, here, after the engine's parts and our slices; owner's go)

- Tell rules-engine-r1 first. IP makes the merge commit; it gives its five resolved files (`PlanExecutor`, `OutcomePlan`, `PlanIntent`, two tests) for the exact two SHAs, a list of code to remove by hand and three test runs. Nobody pushes meanwhile; it checks the merge, uac-r2 gets the conflict list before the push.
- **Never merge `work/spaarke-rules-engine-r1-t405h` or `-script-member-ids` here;** they are on master (PR #4513, 38f39b3e4f). Engine order on this branch: 405c, 405k, 405i/405t, 405f, 405n.
- Onboarding's #4486 is on master: add the IP family (core lookup) and right (intermediate) to `src/server/shared/Spaarke.Dataverse/CoreAncestorTaxonomy.cs`, no copy in `CoreAncestorResolver.cs`; take `sprk_regardingipright` and `sprk_regardingipfamily` out of `RecordColumnSets.R1UnsupportedRegardingLookups`; check the pinned sets. Expected conflicts also: `CoreAncestorResolver.cs`, `DerivationServerOwnedColumnsSnapshotTests.cs`, `RecordTableRules.cs`. Send uac-r2 and data-onboarding-r1 that diff.
- Until then build with `-p:NuGetAudit=false` (YamlDotNet #4425).

## IP module to master

405c and the module-merge conditions, one full run with 0 failures on this branch (`ProvisionProjectIdempotencyTests` may be rerun alone), build 97 live, then the owner's go. It can publish the Console to DEV: say so when asking. The customer-table condition is met; before adding a table to `config/secure-record-owner-role.json` tell provisioning-r1.

## Peers

- uac-r2: local_94feedd9-4df1-43b0-b64b-8f530ca3626a (review gate; BFF deploys; live steps).
- rules-engine-r1: local_4d54f7e0-1205-4439-b10a-98168ef2752f.
- data-onboarding-r1: local_88c89de6-2882-460f-aa55-f624cc20a6fd.
- provisioning-r1: local_c07833dc-a83d-4b31-af51-ec9ad3fd594f.

## Commit notes

Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never use `git stash`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Run the FULL unit suite (not only `~Ip`) before any merge. `C:\wt\ipzone` is an unusable partial checkout to clean up.
