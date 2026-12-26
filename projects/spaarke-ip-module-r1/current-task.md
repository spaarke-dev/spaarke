# Current Task State

> **Last Updated**: 2026-12-26 (contract 1.10.0 landed on the work branch)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`: 769f34158c plus notes. rules-engine lands here too: **never rebase or force-push**; fetch, then `git merge --ff-only origin/work/spaarke-ip-module-r1`. The renewal switch is off by default. |
| **Merge of master** | DONE up to 2b99622153. The IP branch went to master as 85c236d745; the hand close and contract 1.10.0 are not on master. |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). Later merges to master, deploys and live steps each need a go. |

## In progress

2. **On master: PR #4702 merged as 85c236d745e0cea9a93b94a21038045ab4a29327** (2026-12-26 03:57Z). Nothing deployed. DEV conditions for the first build: shared notes `ip-dev-open-conditions.md`; next for us: `sprk_keychangebyid` (full dry-run output of `Set-IpRecordSchema.ps1` for an exact SHA to uac-r2, owner's go in its session), counts repeated when the Release coordinator plans the build. Master comes back into this branch with the hand close.
2a. **Hand close: on this branch (ee27ee050c), rules-engine-r1's slices on top (d0725e05f9).** Capabilities stay false. Fixes required before pass 2b (A to G in shared notes `ip-close-period-before-2b.md`): done at 327a8ac0b6 (`C:\wt\ipmerge`, on top of d0725e05f9, not pushed), uac-r2 AGREE on a clean complete run. H: 4ee15da870 (`C:\wt\ipstagecheck`), with uac-r2. **Next:** complete run, land 327a8ac0b6 here, then H after its read and ArchTests; head to rules-engine-r1; merge master (6 merges behind). Then S8 (contract 1.10.0) and pass 2b.
   **State 2026-12-26, afternoon.** Landed and pushed: 769f34158c = contract 1.10.0 (8cd2b5ebb6) with master 2b99622153; uac-r2 AGREE; complete run clean (one time-out, its class passed alone 18/18).
   **Next action:** the filing date of rights from the PCT (owner's rule, 2026-12-26: it is the PCT application's date): design in the shared notes, `ip-pct-filing-date-design.md`, with rules-engine-r1 and uac-r2; contract 1.11.0 text first, then code. Then slice A of the lapse design, contract text first (list at the end of `lapse-ip-answer-two-writes-2026-12-25.md`, private files `405ah-*`). uac-r2's seven conditions for DEF-61's read are in the shared notes (`def61-read-conditions.md`).
   **After that:** rules-engine-r1 joins slices 5 and 5b on this branch (it tells us first), then pass 2b with uac-r2 on the joined head. Slice A of the lapse design (contract text first). The hand close stays switched off and off master; ask the owner before it goes to master.
   **064c-4, inherited instruction in another count:** design AGREED by rules-engine-r1 and uac-r2 (2026-12-26); read the whole shared note `ip-064c4-instruction-other-count.md`, the last sections win, and keep its detail out of git until the code lands. Not built. Ours first: names and form of the renewal row's columns and the code of the waiting answer, to rules-engine-r1, then uac-r2 with the field-security list. The engine's three parts and 064c-4 are all in before 064c-4 goes live and before the renewal switch.
   **Owner decided 2026-12-26** (`notes/decisions.md`): the form that closes a right asks the day it ended, optional; empty = "not known", the earlier deadline. Goes into the lapse slices. rules-engine-r1 and uac-r2 are told.
   rre-408b's `Intake` kind: when it reaches master, the refusal in `EngineEventWriter.UpdateAsync` names both kinds.
   **SpaarkeMaster 1.6.0.0, PR #4723:** IP parts agreed at 92f746365c; on master as 6f4ae0abd7. Publishing and importing it is the owner's go in provisioning-r1.
2c. **PR #4711 is on master** (f23bfd2983); provisioning-r1 has it for SpaarkeMaster 1.6.0.0 and sends its PR, so I check the IP part of the log row.
2d. **Notes change** (list in shared notes `ip-next-master-merge.md`; it also holds what the next merge of master must keep: `EngineEventWriter.UpdateAsync` names both NoticeEnd and Intake; onboarding is on master as 9aad3e9ac4).
2e. **Lapse design 405ah: agreed by all three sessions** (2026-12-26). IP's binding notes: `405ah-ip-answer-2-2026-12-26.md`, `405ah-ip-answer-3-2026-12-26.md` (later sections win), uac-r2's `405ah-uac-r2-answer-2-2026-12-26.md` and `-3-`. IP's order: slice A ("Not paid" with every reader, all in one change; closed reason; lapse record kind; `LastPayableDateAsync` default), then the routine close and reopen by the writer identity (own slice, uac-r2 reads it before the chain), chain with `ClosingsAsync` and leases, delete entry with `IpClosingDeleteLimit`, raise, dialog, answer route.
   **OPEN, asked of the owner (2026-12-26, also in rules-engine-r1's session):** does the close form ask for the day the right ended? Options: ask, optional (recommended), or don't ask. Pass the words on to rules-engine-r1.
2f. **DEV:** first IP build planned at 2b99622153, no date. Our counts of 16:48Z are as expected; repeat them on request with `/tmp/devcount.py`. The IP screens after its END notice, with their order: end of `ip-dev-open-conditions.md`; ribbon dry run is ours, owner's go asked 2026-12-26. `sprk_keychangebyid` with its audit is there (uac-r2, 2026-12-26, owner's go; `-Verify` exit 0); conditions 4 to 6 of `ip-dev-open-conditions.md` are met. Ours: repeat the counts (reinstatement records, held items of planner 2 and 3, active mapping profiles from `sprk_ipright`) just before the build that the Release coordinator names, to it and uac-r2. Quiet time on DEV from its BEFORE to its END notice. The history on the right that shows this name: DEF-61 (#4728), not built; required before customers, after the renewal work (owner, 2026-12-26).
2g. **Contract:** 1.10.0 has the last Not payable period, the raises of a person's close and the office's period number; the field for an instruction in another count comes with 064c-4. Shared library `Spaarke.Rules.Data`: rre-t414 sends a complete list, after S8 and slice A.
2h. **To remove with the safe script:** finished worktrees under `C:\wt` (ipfieldsec, iplint, ipreinform, ipreinst, ipreinfact, iponto, iptrace, iprole, ipscope, ipstagefix, iprowstate, ipstanding, ipbasedate, ipbatch, iprowid, ipstagecheck).2b. **Lapse design agreed** (draft 3 plus shared notes `lapse-design-draft-3-uac-r2-answer-2026-12-25.md` and `lapse-ip-answer-two-writes-2026-12-25.md`): slice A is ours after 2a: outcome "Not paid", closed reason, lapse record kind, readers, `LastPayableDateAsync` with its default; contract text to uac-r2 and rules-engine-r1 before code.

**Landed 1454e86235:** the right as a mapping source (52c47aee9a; both AGREE; complete run clean).

**Landed 2026-12-25, 65d83d5f5b:** hand close S1 to S4 (no route calls it, capabilities false), DEF-59 (#4663), DEF-60 (#4666), DEF-40's source change (stage, lifecycle, closed reason secured in SpaarkeMaster; #4405). uac-r2 AGREE for all, provisioning-r1 for DEF-40. Complete run on 0a7190eb8c clean; 45.118 MB.

## Exact next action

1. Read each agent's report and diff. S5 to S7 and S9 stay on their own branch until uac-r2's pass 2a (S1 to S7 and S9, without 405ad; plan section 15), then land. Pass 2b is on the head joined with 405ad and S8. They do not hold up the IP branch. Mapping source: field-mapping-r1, complete run, land.
2. S7 (consumers, the `Settled` list), S9 (screens); S8 (contract 1.10.0) in the same build as the rules engine's 405ad.
3. Before the PR to master: ask the owner for a new master merge and for the PR (it can publish the Console to DEV); tell provisioning-r1 first; PR text = `notes/release-order.md`; field-mapping-r1 gets the head and its difference from 3be5bbe089; build the six shared UI files again.

## After that

- Right as a mapping source: there `RepairMappingAsync` hands back the source it used.
- IP branch to master: `notes/release-order.md` is the PR text; tell provisioning-r1 first; say to the owner that it can publish the Console to DEV. The column security of stage, lifecycle and closed reason is on the branch.
- Check what points at a `sprk_iprenewal` row and what a delete does to it (owed to rules-engine-r1 before draft 3 of lapse and reinstatement; 064f, 064g-2 and 405ah are on hold).
- DEF-55 + DEF-56 in one task; DEF-46 A to D with the statement on an abandoned period; grant dates; links; filing types; #4260; 064c-2 to 064c-5, 064b, 064d, 064e; DEF-57 (#4658).
- Reinstatement form: one run against a real BFF on dev; nobody uses it before 405d is in the same build.
- Live steps on DEV: each on the owner's go in uac-r2's session; list in defer-issues.md.

## Open owner questions

None now. Later: should a correction of the closed reason be refused when the renewals show a lapsed period; is the date required when a right moves to granted or registered (proposed: remind only); who is told when renewal history can't be read (proposed: the paralegal); are renewal rows imported at all (OQ-7).

## Working rules

- A complete run names every project: ArchTests, `Sprk.Bff.Api.Tests`, the five `tests/unit/Spaarke.*`, `Spe.Integration.Tests`, `Sprk.Bff.Api.IntegrationTests`. `*LiveTests` are left out; say so. A time-out whose class passes alone is accepted (#4512), nothing else.
- ArchTests: one run at a time on this PC, `bash /tmp/archgate.sh && dotnet test ...` in one background command. At most 4 agents at once.
- Before a commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never `git stash`. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`; finished ones and `C:\wt\ipzone` (unusable partial checkout) still to remove.
- **Never merge** `work/spaarke-rules-engine-r1-t405h` or `-script-member-ids` here.

## Peers

uac-r2 local_94feedd9-4df1-43b0-b64b-8f530ca3626a; rules-engine-r1 local_4d54f7e0-1205-4439-b10a-98168ef2752f; field-mapping-r1 local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; data-onboarding-r1 local_88c89de6-2882-460f-aa55-f624cc20a6fd; provisioning-r1 local_c07833dc-a83d-4b31-af51-ec9ad3fd594f; Release coordinator local_3e41986c-c4c9-45e5-8384-395a824ad1c3.
