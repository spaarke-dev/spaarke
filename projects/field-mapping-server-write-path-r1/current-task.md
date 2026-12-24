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
| **Active: rebuild the panel bundle** | #4629's bundle was built without the lock files (webpack 5.114.3 instead of 5.108.4). Standard rebuild: worktree `C:\wt\fmp20`, branch `fm-r1/panel-1.18.20-standard-build` at 678c7c78b9, script `C:\tmp\panel-std.sh`, build log `C:\tmp\panel-std.log` (nothing committed yet). Expected: 809,475 bytes, sha256 without CR starts e5ae0b21f8fbd2552fbf (the Release coordinator's build, which used `--prefer-offline`). **Equal:** copy only `bundle.js` into `Solution/Controls/...`, keep 1.18.20, leave package-lock.json out, new PR with the build's warnings, merge when green, send the commit to the Release coordinator. **Different:** stop and tell them; do not copy their file. File a lock-drift issue only if the panel's lock moves in this build too. Commit needs prettier on PATH only when a .ts file changes (main checkout's `node_modules/.bin`). Afterwards remove the worktree with `Remove-WorktreeSafe.ps1`. |
| **Dev deploys** | Owner rule 2026-12-23: the Release coordinator session decides dev deploys (`docs/procedures/release-coordination.md`); no other session deploys. |
| **Review for mcp-r3** | PR #4566: AGREE sent at c4f21ed40c for the wizard and child-records parts (condition: BFF live before the new wizard bundles). |
| **Open owner questions** | None. |

## After those

3. Other open issues: #2540 (needs ebilling-r1), #2485, #2479, #2652, #2701.
4. Design #4343 (DI-068) with uac-r2. 4d-4 PR 1 is merged (#4614, f4b7a5aa9a), so this can go on. Details are in the side-session notes folder, not the repo.
5. When the IP branch merges: name `sprk_regardingipright` and `sprk_regardingipfamily` in `DirectMessageOwnerStepPrivateFilingTests`.
6. data-onboarding-r1's 4d-4 (field mappings on a bulk load): design at c2cfcdb14f AGREED 2026-12-24 with conditions (F0 to F3, sent by message). PR 1 (#4614) agreed and merged. PR 2 (#4630) agreed at 8eeadec4b8. Condition for its PR 3, before any load runs: a load reports `SecuredCopies` and names the rules that read an access-model column. 4d-3/4e only if they touch this project's files.
7. IP module (`spaarke-ip-module-r1`), family-value fingerprints for `sprk_ipright` in push, create and Repair: design agreed 2026-12-24 with conditions (sent by message). Its Repair commit needs our agreement on the diff before it merges to the IP branch; read the push and create diffs too. Also agreed 2026-12-24 (conditions sent): `sprk_ipfamily` as a mapping source for every reader, `sprk_ipright` only for the member create.
8. PR 4607 (provisioning-r1, two names added to `AccessModelSourceColumns`): agreed 2026-12-24 at head 0ab8e0a3e0, also for a doc-only or clean master-merge head. Asked them to add both names to `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`; if they decline, do it here.

## Peers

- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`; data-onboarding-r1 `local_88c89de6-2882-460f-aa55-f624cc20a6fd`; mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`; word-add-in-r1 by name.

## Shared PC (System monitor, 2026-12-23)

- Take turns with full or filtered `Spaarke.ArchTests` runs: start only when no `testhost.exe` with `Spaarke.ArchTests` in its command line is running. After about 30 minutes of waiting, start if at least 12 GB of RAM is free. Skip no tests; never stop another session's run. Tell agents that run tests.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
- Test records kept on dev (owner 2026-12-08): MAT-000117–121, document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its file, and the sent-email record.
