# Current Task State

> **Last Updated**: 2026-12-23 (engine 405c landed; combined renewal branch being built and tested)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`. Code head f61650477c (engine 405c merged by rules-engine-r1), plus notes commits. Holds 064a, 064g-1, 064h, renewal key removal, base-date check, import batch, history slice 1, stage change (7be44e7caf), engine 405a, 405b, 405c. The renewal switch is off by default. rules-engine lands here too: **never rebase or force-push**; fetch first and update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Public repo rule** | Commits, notes, issues and test names say what is REQUIRED, not what is missing. Shapes, briefs and detail: shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **In progress: combined renewal branch** | `C:\wt\iphistory`, LOCAL branch **ip-r1/renewal-landing** (not pushed): f61650477c + row state 023114ad53 + history 2e8cea7b76 + scope/zone/lease bce6068888 (merge head 1b0cde7a59, conflicts resolved, contract 1.8.0, rules-engine's 1.7.0 clarification ticked). **UNCOMMITTED there:** my type `IpRenewalRowState` renamed to `IpRenewalExpectedRow` (the engine has an enum of that name), and in the engine's `IpRenewalRowReader.cs` `TrustedPeriod` replaced by `IpRenewalHistory.CountedPeriod` with PeriodNumber and Outcome filled. **rules-engine-r1 is asked to agree to that file change; push nothing before its answer.** `bash /tmp/land1.sh` (background task brzap70ye) builds and runs the renewal tests and the golden file. |
| **With uac-r2** | **Last changed by, slice 1:** ip-r1/last-changed-by ff27cade44 (`C:\wt\iptrace`), pushed, one pass asked; 14,072 unit and 721 ArchTests pass. Its column must exist in an environment before a BFF with it goes there. Later: key-field slice, DEF-44, column security, live audit check, runbook line (`last-changed-by-notes.md`). |
| **Closing role** | ip-r1/close-role at 5c504d5232 (`C:\wt\iprole`), pushed. uac-r2 AGREE at 06f775b04f; 5c504d5232 adds only the DEF-42 line it asked for, and it is asked to confirm that head. Merges cleanly. The live grant comes after DEF-40, on the owner's go in uac-r2's session, with our dry-run output. provisioning-r1 has the release rule. |
| **Exact next action** | 1. Read brzap70ye; fix; check the golden file by column name; commit the fit on ip-r1/renewal-landing once rules-engine-r1 agrees. 2. Merge ip-r1/close-role and ip-r1/last-changed-by into it if uac-r2 has agreed (golden file conflicts: regenerate, compare by column name), so the suites run once. 3. On that head: full unit suite, ArchTests, publish size. 4. Push the branch; uac-r2 gives its merge verdict (hand-resolved files: contract, `IpRenewalPeriodWriter.cs`, `IpRenewalRowReader.cs`, `RaiseRenewalHandler.cs`, two tests, golden). 5. Merge into the work branch on the owner's go; give rules-engine-r1 the ONE final sha (405n part 2, 405l and 405w wait for it). |
| **Open owner questions** | Asked 2026-12-23: may reviewed, passing IP work be merged into the IP work branch without asking each time (uac-r2 relayed such a rule; it needs the owner's word here)? Later: is the date required when a right moves to granted or registered (proposed: remind only)? Who is told when renewal history can't be read (proposed: the paralegal; an administrator corrects)? Are renewal rows imported at all (OQ-7)? |

## Rules for this merge

- A time-out whose class passes alone is accepted (#4512), any other failure is not; name them. From 2026-12-23 a failing test on master's Router blocks a merge; a test whose subject is gone is deleted in the same change with a reason.
- `RaiseRenewalHandler.cs` records "paid by another channel" from our row, then returns W3's answer with its `PeriodStanding` (`Settled`).
- A push after uac-r2's AGREE needs its look at the new head.

## Agreed, not built

- **Lapsed fee at a reinstatement:** settled with both sessions, `ip-shape-reinstatement-fee-task.md`. Built with 064f and engine 405d. The raise carries the record's id and a key built from it (contract MINOR; send rules-engine-r1 the text first).
- **Order (owner 2026-12-23, decisions.md):** 405k before the renewal switch, 405g after it, before the project closes and before a customer environment gets automatic renewals. **064c-4** may go live after 405k and 405n with guards G1 and G2; conditions in defer-issues.md.
- **Grant and registration dates; one renewal history:** `ip-shape-grant-registration-dates.md`, `ip-shape-one-renewal-history.md`, rulings at the end of each.
- **Conditions of the renewal switch:** defer-issues.md. Among them: `lease_lost` in the engine's start-again mapping, a right with two open periods shown by the daily check, field security on `sprk_officetimezone`, `sprk_paidon`, `sprk_pipeline`.
- **Next slices, in order:** field-security script (after 405c brings PeriodStanding; brief `ip-field-security-script-brief.md`; four targets plus the name column); grant and registration dates; links on the right; filing types admin route; milestone Action for 405k; batched reads #4260; then 064c-2 to 064c-5, 064b, 064d, 064e, 064f, 064g-2.

## Live steps (none done; dev only; each on the owner's go in uac-r2's session)

- Dev runs build 97 (edd015abb0, no IP code) since 2026-12-23T13:13Z; uac-r2's 30-minute gate passed. Dev holds no IP rights.
- Securing `sprk_stageid` only once dev runs a build with 7be44e7caf; `-Verify` proves Read on stage, lifecycle and closed reason for the application, an IP User and an IP Administrator. Then the closing role. Renewal key: `notes/renewal-key-removal.md`.

## Merging master (once, here, after the engine's parts and our slices; owner's go)

- Tell rules-engine-r1 first. IP makes the merge commit; it gives its five resolved files (`PlanExecutor`, `OutcomePlan`, `PlanIntent`, two tests) for the exact two SHAs, a list of code to remove by hand and three test runs. Nobody pushes meanwhile; it checks the merge, uac-r2 gets the conflict list before the push.
- **Never merge `work/spaarke-rules-engine-r1-t405h` or `-script-member-ids` here;** they are on master (PR #4513, 38f39b3e4f). Engine order on this branch: 405k (next), 405i/405t, 405f, 405n.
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
