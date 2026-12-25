# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-23. Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md` (merge rule in §3). Older state: git history of this file.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1` (docs branch; reaches master with the next project-branch merge) |
| **Status** | Every task ✅ (090 closed 2026-12-08). Owner 2026-12-23: "continue with next work items" (the project's open issues). |
| **Merged 2026-12-23/24** | #4565 (#2936) 668569bc6b; #4568 (#2539) 1e60f7f28e; #4574 (panel PCF 1.18.19) 31c3b40c7d; #4572 (#2137) d10f535eb7. All sent to the Release coordinator. #4568 and #4572 are live on dev in build 98 (35ec5014ab), watch passed. |
| **#4575 (#2612)** | Merged 9ec0d094eb, #2612 closed: `scripts/Test-SignalWriterRoles.ps1`. No further run on dev is planned. |
| **#4578** | Merged 062ad7bfae (2026-12-24): the record family read uses the shared Read check. Live on dev since build 99 (d5723217e0), watch passed; build 100 (437893234b) is live too. |
| **Browser check on dev** | Done 2026-12-24 (read only), sent to the Release coordinator. Paging and opening a later thread work in the Console and on the conversation page; the record panel lists all 21. Not checked: page 2 under Messages and in the panel (too few threads on dev), rename. **Defect found:** unread marks on pages 2+ are missing or late: `ConversationWorkspace.tsx` (unread effect) waits with `Promise.allSettled` for all 50 `unread-count` calls and a few take 20 s or more (cause unknown). Release coordinator's server log: about 50 calls at once probably reach Dataverse's limit per user (not proven). Fix waits for the owner's yes: client first (a few calls at a time, show each count as it arrives; no BFF restart), server later (bound the retry wait, stop when the caller has gone). |
| **Both fixes merged 2026-12-24 (owner: "Yes, both")** | Unread marks: #4618 (3e7d9158e6), live on dev in the Console and the conversation page; record panel 1.18.20: #4629 (678c7c78b9) merged but NOT published, see the next row. Field-mapping clean-up: #4619 (be28ba564b), goes to dev with the next BFF build after the owner's NDA test; the IP module has the commit. **Open:** read-only check of the thread list on dev (both pages open, marks appear one by one, also after 50 threads); needs the owner's Microsoft sign-in in the browser pane; send the result to the Release coordinator. |
| **Record panel 1.18.20** | Merged 3a9fd07b69 (#4637, standard build, equal to the Release coordinator's); live on dev since 22:31Z, unread marks not checked yet. #4629's bundle is never published. Lock drift of the panel: #4638 (DI-070), open. |
| **Dev deploys** | Owner rule 2026-12-23: the Release coordinator session decides dev deploys (`docs/procedures/release-coordination.md`); no other session deploys. |
| **Review for mcp-r3** | PR #4566: AGREE sent at c4f21ed40c for the wizard and child-records parts (condition: BFF live before the new wizard bundles). |
| **#4657 (DI-071)** | PR #4674 open at b4ac68e856 (worktree `C:\wt\fm-di071`). Merge when green under the standing rule, then tell the Release coordinator (BFF) and data-onboarding-r1, close DI-071, remove the worktree. Older finds filed: #4671, #4672, #4673. |
| **Dev BFF build 101** | Live 2026-12-25 at 421a7378f5 (Release coordinator): has #4607, #4614, #4619, #4630. |
| **Open owner questions** | None. |

## After those

3. Other open issues: #2540 (needs ebilling-r1), #2485, #2479, #2652, #2701.
4. Design #4343 (DI-068) with uac-r2. 4d-4 PR 1 is merged (#4614, f4b7a5aa9a), so this can go on. Details are in the side-session notes folder, not the repo.
5. When the IP branch merges: name `sprk_regardingipright` and `sprk_regardingipfamily` in `DirectMessageOwnerStepPrivateFilingTests`.
6. data-onboarding-r1's 4d-4 (field mappings on a bulk load): design at c2cfcdb14f AGREED 2026-12-24 with conditions (F0 to F3, sent by message). PR 1 (#4614) agreed and merged. PR 2 (#4630) agreed at 9adeaaf5cc and merged 81fa8927f6 (`PlanFill` now requires `Conferring`). PR 3 (project branch) agreed at ed6a353049 for the mapping part; left for its task 034, before any load runs: name the Concat and Template rules that read an access-model column beside others. Ours: DI-071, the order of two rules with the same number. 4d-3/4e only if they touch this project's files.
7. IP module (`spaarke-ip-module-r1`), family-value fingerprints for `sprk_ipright` in push, create and Repair: design agreed 2026-12-24 with conditions (sent by message). Repair, push and create AGREED 2026-12-24 at 07c5150456 for the merge into the IP branch only. Before master: `sprk_familyvalues` exists in each environment before the BFF that reads it, stated in the PR description. Merge of master into the IP branch read 2026-12-25 at 3be5bbe089 (mapping files unchanged since the rehearsal d56c1dc3a5): no objection to the push to the IP branch; the count-rule test exists. The AGREE for master is given on the head of the PR to master (difference from 3be5bbe089). The "right as mapping source" change: mapping parts AGREED 2026-12-25 at 52c47aee9a for the IP branch, if their complete run is clean; their follow-up is a small separate change we review: only a right's `sprk_accesspermission` and `sprk_issecure` are never copied; the other field-secured columns of rights and families follow the owner's rule of 2026-11-26/27 (owner's answer in the IP session, 2026-12-25, relayed by it). DEV has no active profile from or to an IP table (their read, 2026-12-25). Also agreed 2026-12-24 (conditions sent): `sprk_ipfamily` as a mapping source for every reader, `sprk_ipright` only for the member create.
8. PR 4607 (provisioning-r1, two names added to `AccessModelSourceColumns`): agreed 2026-12-24 at head 0ab8e0a3e0, also for a doc-only or clean master-merge head. Asked them to add both names to `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`; if they decline, do it here.

## Peers

- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`; data-onboarding-r1 `local_88c89de6-2882-460f-aa55-f624cc20a6fd`; mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`; word-add-in-r1 by name.

## Shared PC (System monitor, 2026-12-23)

- Take turns with full or filtered `Spaarke.ArchTests` runs: start only when no `testhost.exe` with `Spaarke.ArchTests` in its command line is running. After about 30 minutes of waiting, start if at least 12 GB of RAM is free. Skip no tests; never stop another session's run. Tell agents that run tests.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
- Test records kept on dev (owner 2026-12-08): MAT-000117–121, document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its file, and the sent-email record.
