# Current Task State

> **Last Updated**: 2026-12-23 (closing role merged; final runs of the renewal landing branch)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`. Code head f61650477c (engine 405c merged by rules-engine-r1), plus notes commits. Holds 064a, 064g-1, 064h, renewal key removal, base-date check, import batch, history slice 1, stage change (7be44e7caf), engine 405a, 405b, 405c. The renewal switch is off by default. rules-engine lands here too: **never rebase or force-push**; fetch first and update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Public repo rule** | Commits, notes, issues and test names say what is REQUIRED, not what is missing. Shapes, briefs and detail: shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **Release condition** | A BFF build with 408b-1 (#4523) needs 405n part 1: once 408b-1 is on `work/spaarke-ip-module-r1`, no BFF build from it goes to any environment, dev included, until 405n part 1 is on it too. rules-engine-r1 says when that has landed. |
| **In progress: renewal landing** | `C:\wt\iphistory`, LOCAL branch **ip-r1/renewal-landing** at **e7f58c94ab** (clean, not pushed): work branch c588acd667 + row state, history, scope/zone/lease, the fit to 405c (engine file `IpRenewalRowReader.cs` and four test expectations, agreed with rules-engine-r1) + ip-r1/last-changed-by 938fbb05d3. Golden file regenerated: against the renewal side it gains `sprk_keychangebyid` only. **Final runs: background task br5uo9tgv** (`bash /tmp/full2.sh`; logs `/tmp/f2-a1.log`, `f2-a2.log`, `f2-u.log`). First run (ace3926942): ArchTests 4,003/1 and unit 72,825/7; the two real failures are fixed (shared row read; the history's `DelegateKind` name), the other six were time-outs outside IP. Size 44.135 MB, 185 files, measured at ace3926942. |
| **With uac-r2** | **Last changed by, slice 1:** fixes at 938fbb05d3 (`C:\wt\iptrace`), pushed; it reads only the fix diff. Live step on DEV (the column, its audit flag, the audit of nine lookups by `Set-IpRecordSchema.ps1 -Apply`) on the owner's go in its session, dry run first, before a BFF with this change; check that both writer identities can write the column. |
| **Closing role** | Merged at 9081bc4285, pushed (56d708c310). The live grant comes after DEF-40, on the owner's go in uac-r2's session, with our dry-run output. provisioning-r1 has the release rule; tell it when this reaches master. |
| **Exact next action** | 1. Read br5uo9tgv; rerun the classes of any time-out alone on the same build; fix any other failure. 2. Push ip-r1/renewal-landing; ask uac-r2 for the merge verdict: hand-resolved files (contract, `IpRenewalPeriodWriter.cs`, `IpRenewalRowReader.cs`, `RaiseRenewalHandler.cs`, tests, golden by column name) and the engine-file change and expectations as agreed with rules-engine-r1. 3. Check the work branch head: #4523 (408b-1) and rules-engine-r1's 405k/405i/405t/405f landing wait for it too; merge in what landed first. 4. After uac-r2's agreement merge into the work branch and push (the owner said yes to such merges, `notes/decisions.md`); give rules-engine-r1 the ONE final sha. |
| **Open owner questions** | None now. Later: is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal, an administrator corrects); are renewal rows imported at all (OQ-7). |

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
