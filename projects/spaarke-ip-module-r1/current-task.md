# Current Task State

> **Last Updated**: 2026-12-25 (candidate for master landed on the work branch; owner asked; hand close being joined)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`; history is in git.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1`: 69441114550e plus notes. rules-engine lands here too: **never rebase or force-push**; fetch, then `git merge --ff-only origin/work/spaarke-ip-module-r1`. The renewal switch is off by default. |
| **Merge of master** | DONE up to e71cf61d31. The IP branch goes TO master after build 102 (owner, 2026-12-25). |
| **Public repo rule** | Say what is REQUIRED, not what is missing. Detail goes in the shared notes folder `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7`. |
| **Owner's go** | Finished pieces land on this branch without asking (2026-12-23). The IP branch to master: after build 102 (2026-12-25). Deploys and live steps each need a go. |

## In progress

2. **To master: PR #4702** (`ip-r1/to-master`, head 6634842c35a64f00415747a47815b01e7df440e5). Owner: "After build 102"; 102 (e25dd1a715) is live on DEV, watch clean. uac-r2, field-mapping-r1, provisioning-r1 agree on this head; master 6dfc10772c on top was built and tested locally (265 tests, tree fbff5b7002). **Next action:** when `Arch Tests (full suite, blocking)` and the Router have passed: `gh pr merge 4702 --merge --match-head-commit 6634842c35a64f00415747a47815b01e7df440e5`. If master moved past 6dfc10772c, look at the overlap first; a conflict goes to uac-r2. Then send the merge SHA to: Release coordinator (with shared notes `ip-dev-open-conditions.md`), uac-r2, rules-engine-r1, onboarding (local_88c89de6-2882-460f-aa55-f624cc20a6fd, PR 4695 waits), field-mapping-r1 (#2625 waits), provisioning-r1. Then merge master back into this branch.
2a. **Hand close, S1 to S9**: `C:\wt\ipmerge`, `ip-r1/close-period-2a`, head e8acc82a00 (074d9c505f joined with the PR head 073cbfbc7a, plus `OutcomeNotPaid`). Complete run under way (task bn27l7eiz, `/tmp/run9.sh`, logs `/tmp/m9-*`, `/tmp/mv9-*`, `/tmp/mi9-*`, `/tmp/mc9-*`); then UI tests with the lock file's versions; then uac-r2 pass 2a (review with its two F1 and two F2, fixes 66a0f4e81e and 074d9c505f); land; head to rules-engine-r1.
2c. **Notes change after the merge** (list in shared notes `ip-next-master-merge.md`): release-order (SpaarkeMaster 1.5.0.0 for the control plane, version 19 floor, role entries step), probe evidence and the outdated PENDING words in `config/secure-record-owner-role.json`, seeder header, whether people without an IP role see the new record types and grid (before the first customer run), DEF-58 to DEF-60 closed.
2d. **Owed to rules-engine-r1 after the hand close:** one answer on 405ah (`lapse-ip-answer-two-writes-2026-12-25.md`, end).
2b. **Lapse design agreed** (draft 3 plus shared notes `lapse-design-draft-3-uac-r2-answer-2026-12-25.md` and `lapse-ip-answer-two-writes-2026-12-25.md`): slice A is ours after 2a: outcome "Not paid", closed reason, lapse record kind, readers, `LastPayableDateAsync` with its default; contract text to uac-r2 and rules-engine-r1 before code.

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
