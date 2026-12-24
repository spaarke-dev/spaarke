# Current Task State

> **Last Updated**: 2026-12-23 (field-security script with uac-r2)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`. Code head 34f916883f (renewal slices; uac-r2 AGREE), then ip-r1/client-lint and notes. Holds 064a, 064g-1, 064h, renewal key removal, base-date check, import batch, history slices 1 and 2, stage change (7be44e7caf), row state, scope/zone/lease, last changed by, closing role; engine 405a, 405b, 405c, 405f, 405i, 405k, 405t, 408b-1. The renewal switch is off by default. rules-engine lands here too: **never rebase or force-push**; fetch first and update with `git merge --ff-only origin/work/spaarke-ip-module-r1`. |
| **Public repo rule** | Commits, notes, issues and test names say what is REQUIRED, not what is missing. Shapes, briefs and detail: shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **Release condition** | A BFF build with 408b-1 (#4523) needs 405n part 1: once 408b-1 is on `work/spaarke-ip-module-r1`, no BFF build from it goes to any environment, dev included, until 405n part 1 is on it too. rules-engine-r1 says when that has landed. **Order to a dev deploy (owner rule of 2026-12-23, `docs/procedures/release-coordination.md` on master; it replaces the deploy rule in the project `CLAUDE.md` §5):** 1. 405n part 1 lands. 2. The IP live steps run on DEV, each on the owner's go in uac-r2's session, dry-run output first. 3. This branch takes in master; uac-r2 reads that merge. 4. The branch merges to master on the owner's go. 5. The Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3) builds and deploys, from master only; no other session deploys. |
| **Landed 2026-12-23** | Renewal slices at 34f916883f: ArchTests 4,012/0; unit 73,167 passed and 6 time-outs outside IP that pass alone (#4512); size 44.185 MB, 185 files. `Spaarke.Rules.Tests` was not in that run and has 8 failures there (one expectation of 405f that was older than contract 1.7.0); fixed in ca11ed5af7, which lands with 405n part 1. **A complete run names every project with its numbers:** ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*` projects, `Spe.Integration.Tests` and `Sprk.Bff.Api.IntegrationTests` (without the `LiveTests` classes). At 1adafb455b the two integration projects pass (431 and 357). The client lint is green on GitHub at 1adafb455b. Client lint: the 13 errors in the IP screens are fixed (ip-r1/client-lint); the other create wizards are DEF-50. Not run against live Dataverse. |
| **Live steps waiting** | Last changed by: the column, its audit flag and the audit of nine lookups by `Set-IpRecordSchema.ps1 -Apply`. First send uac-r2 the FULL dry-run output (`-Apply` does everything the script finds missing); then the owner's go in its session for an exact sha; before any BFF build with this change. Check that both writer identities can write the column. |
| **Closing role** | Merged at 9081bc4285, pushed (56d708c310). The live grant comes after DEF-40, on the owner's go in uac-r2's session, with our dry-run output. provisioning-r1 has the release rule; tell it when this reaches master. |
| **Field-security script** | Landed on the work branch (86a826a781, uac-r2 AGREE at c2b8f89fab). Next: the DEV dry runs in uac-r2's session, one target at a time, `IpRenewalRow` only after the key removal; each -Apply on the owner's go. Follow-ups: six more columns and `sprk_localfields`, defer-issues "Live checks before". The script's output never goes into the repo, issues or PRs. |
| **Ontology writer profile** | On master (55446444c5, PR #4551). provisioning-r1's S24 change (draft PR #4559) waits for the SpaarkeMaster release. The DEV import test passed: an empty profile imports, script-added rows are removed by a later import. So managed environments get the IP security from the package (DEF-51), never from the script; provisioning-r1 knows. |
| **Reinstatement R1a** | ip-r1/reinstatement-route 54cf104c9f (`C:\wt\ipreinst`; fixes 293b9ec8b8 plus the work branch with 405h): uac-r2 AGREE, on a clean complete run (running in `C:\wt\iphistory`); then merge into the work branch and R1b, and send uac-r2 the numbers with the landed commit. |
| **Reinstatement R1b** | ip-r1/reinstatement-fact e39c1b9737 (`C:\wt\ipreinfact`): pass 1 done; seven fixes being built by an agent, uncommitted (`ip-reinstatement-r1b-pass1-brief.md`). Then merge R1a, commit, complete run, uac-r2's pass 2 on that head. rules-engine-r1 agreed to the corrected contract 1.9.0; send it the landed commit and the corrected lines. Then the small server commit (`ip-internal-callers-brief.md`). |
| **Reinstatement R2 (form)** | ip-r1/reinstatement-form 5b3e4f5bd0 (`C:\wt\ipreinform`): uac-r2 AGREE. Merges after or with the small server commit. No use by people before 405d creates the fee Task, and before one run against a real BFF on dev. Not checked: screen reader, PCF build. R1a and R1b reach master only with the form and 405d. |
| **Engine seal (405h)** | On the work branch since 35ed3f5edb. No environment runs a build with it before the seal column and the writer profile are live there (uac-r2, on the owner's go). Test rows of the engine must be sealed as production does it. |
| **Family move (DEF-52 item 1)** | ip-r1/family-move-completes (`C:\wt\ipfieldsec`), UNCOMMITTED: no request token to `ReparentAsync`, two tests. Then targeted tests, commit, complete run, one uac-r2 pass, merge. |
| **Exact next action** | 1. Check both agents' work, commit, complete runs (`/tmp/full2.sh` in `C:\wt\iphistory`), send R1a then R1b to uac-r2, merge. 2. The small server commit, then the form; DEF-52 item 1 (family move) before master. 3. DEV dry runs of `IpRenewalInstruction` and `IpRenewalRow`: uac-r2 runs them, the owner has the question in that session. rules-engine-r1 says so before 405h slices 2 to 4 land. Local ArchTests runs take turns on this PC: `/tmp/archgate.sh`. |
| **Open owner questions** | None now. Later: should a correction of the closed reason be refused when the renewals show a lapsed period by the preview's rule (before customers go live); is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal, an administrator corrects); are renewal rows imported at all (OQ-7). |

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
