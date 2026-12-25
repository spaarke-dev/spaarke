# Current Task State

> **Last Updated**: 2026-12-25 (merge of master prepared; hand close S3 + S4 being built)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`: 405d slices 1 and 2 landed as bb53c7bdcb (their complete run: 84,922 tests, none failed), then notes only. rules-engine lands here too: **never rebase or force-push**; fetch, then `git merge --ff-only origin/work/spaarke-ip-module-r1`. The renewal switch is off by default. |
| **Merge of master** | STARTED. IP side bb53c7bdcb plus notes; master 2700b36dac6377f819655e35eb3f77bced07b037. rules-engine-r1 pushes nothing here until told that the merge is on the branch. |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **Owner's go** | 2026-12-25 "Yes update from master": master into THIS branch, once, after 405d slices 1 and 2. Bringing the IP branch to master, deploys and live steps each still need a go. |

## Running (background agents; read each result before the next step)

1. **Hand close of a renewal period, S3 + S4** (DEF-47, #4475): `C:\wt\iplint`, branch `ip-r1/close-period`, on 7b0d342744. S1 (8bc5621110) and S2 (7b0d342744) are built and read: 91 new tests, affected set 3,286 passed, ArchTests selection 1,001 passed, +28 KB. Brief `ip-close-period-brief-s3-s4.md`; plan `ip-close-period-build-plan.md`, sections 8 to 11 binding.
   **Then:** read the diff; first Opus review on S1 to S4; uac-r2 takes the head (range, numbers by project, breaks); complete run; land. S5 to S7, S9 next; S8 (contract 1.10.0) only in the same build as 405ad.
2. **Points for the real merge:** `C:\wt\ipmerge`, branch `ip-r1/merge-rehearsal`, on d56c1dc3a5, one commit per point. Brief `ip-merge-followup-brief.md`, plus by message: field-mapping-r1's two tests and the reply copy; the review's two points (family stamp in `CoreRecordDenialAsync`, IP lookups in `FiledReadCheckAsync`; `EntitySetName` stays as it is). DEF-58 (#4661) is a commit of its own; it must be done before the IP branch goes to master.

## Exact next action: the real merge of master

Waits for the follow-up commits (agent 2) and rules-engine-r1's resolved files for the two SHAs, in a NEW folder of the shared notes (never the old `resolved/`). Everything is in `ip-merge-rehearsal-result.md` (section 14 wins), rules in `ip-merge-rules-uac-r2-2026-12-25.md`.
1. DONE: SHAs fixed and sent to rules-engine-r1 and uac-r2.
2. rules-engine-r1 sends its resolved files (`PlanExecutor.cs` and `MissWorld.cs` done again) and `ours-self-merged.patch`; the 405d fixtures come from master.
3. Merge: reuse the rehearsal's files where both heads are unchanged; then the follow-up commits; role file `spaarkemaster-1.6.0.0.json`.
4. Check by hand: `ReminderPlanner` reads with `EngineRowSeal.With`; `mappingPurpose`; `renewals` in `RecordUpdateService`; the guard fires for a release with the grant and without the secured columns; `DoNotRenewExecutionTests.IpUnavailableToTheEnd...` passes.
5. Complete run by project, whole ArchTests on the final head, integration tests, the six shared UI files with `@spaarke/auth` built, publish size, dependency audit.
6. Send uac-r2 only what differs from d56c1dc3a5, with the files where a newer master touches these parts; field-mapping-r1 its files; data-onboarding-r1 the taxonomy diff if it changed. **No push before uac-r2's AGREE.** Then tell rules-engine-r1 and the owner.

Early reads of d56c1dc3a5: uac-r2 (nothing lost), field-mapping-r1, data-onboarding-r1, provisioning-r1: no change of the resolutions. The independent Opus review is done: two points, being fixed. uac-r2 agreed both fixes, with tests, and wants before the real head: the SpaarkeMaster comparison (`ip-merge-xmlcmp.py`, clean for the rehearsal), the seeder tests by name, the TypeScript and C# lists compared.

## After the merge

- The held-back right as a mapping source (b582428a47); there `RepairMappingAsync` hands back the source it used.
- IP branch to master: `notes/release-order.md` is the PR text; tell provisioning-r1 first; say to the owner that it can publish the Console to DEV. Then at once the DEF-40 PR with the column security of stage and closed reason: no release is cut in between.
- Check what points at a `sprk_iprenewal` row and what a delete does to it (owed to rules-engine-r1 before draft 3 of lapse and reinstatement; 064f, 064g-2 and 405ah are on hold).
- DEF-55 + DEF-56 in one task; DEF-46 A to D with the statement on an abandoned period; grant dates; links; filing types; #4260; 064c-2 to 064c-5, 064b, 064d, 064e; DEF-57 (#4658).
- Reinstatement form: one run against a real BFF on dev; nobody uses it before 405d is in the same build.
- Live steps on DEV: each on the owner's go in uac-r2's session; list in defer-issues.md.

## Open owner questions

None now. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules

- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`. `*LiveTests` are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- Build with `-p:NuGetAudit=false` until master is in. Before a commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never `git stash`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`; finished ones and `C:\wt\ipzone` (unusable partial checkout) still to remove.
- **Never merge** `work/spaarke-rules-engine-r1-t405h` or `-script-member-ids` here.

## Peers

uac-r2 local_94feedd9-4df1-43b0-b64b-8f530ca3626a; rules-engine-r1 local_4d54f7e0-1205-4439-b10a-98168ef2752f; field-mapping-r1 local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; data-onboarding-r1 local_88c89de6-2882-460f-aa55-f624cc20a6fd; provisioning-r1 local_c07833dc-a83d-4b31-af51-ec9ad3fd594f; Release coordinator local_3e41986c-c4c9-45e5-8384-395a824ad1c3.
