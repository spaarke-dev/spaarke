# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-25 (context-handoff). Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md` (merge rule in §3). Older state: git history of this file.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1` (docs branch; reaches master with the next project-branch merge) |
| **Status** | Every task done (090 closed 2026-12-08). Owner 2026-12-23: "continue with next work items" (the project's open issues). No open PR, no temporary worktree, no uncommitted change. |
| **Last finished** | #4657 (DI-071): PR #4674 merged d7d73a5300 (2026-12-25), goes to dev with the next BFF build; Release coordinator and data-onboarding-r1 told. |
| **Next action** | On "Chrome is ready": the unread marks check below. Otherwise take the next open issue: #4672 (two active profiles for one table pair), then #4671 (preview and push can differ; uac-r2 reviews), then #4673. |

## Waiting: read-only check of the unread marks on dev

- Owner 2026-12-25: use Google Chrome; if it is not connected, go on with other tasks and come back to it. Chrome's Claude extension was not connected (four tries). Question open with the owner: "Chrome is ready" or "Skip the check".
- Pages: the Console, the conversation page, and record panel 1.18.20 on a Matter form (Overview tab). Reload twice. No unexpected sign-in prompt or blank page; marks appear one by one, also after the first 50 threads.
- Result to the Release coordinator. A broken page: tell them at once (roll back; panel to 1.18.19). Not checked either: the panel on Project and Work Assignment forms.

## Dev

- BFF build 101 live 2026-12-25 at 421a7378f5 (Release coordinator): has #4607, #4614, #4619, #4630. Not checked by us. #4674 is not in it.
- Only the Release coordinator deploys (`docs/procedures/release-coordination.md`).
- Later: the server side of the unread problem (bound the retry wait, stop when the caller has gone), after the owner's NDA test and once the cause is confirmed.

## Reviews owed

1. IP module (`spaarke-ip-module-r1`):
   - Merge of master into the IP branch, 3be5bbe089: no objection. "Right as mapping source" 52c47aee9a: mapping parts AGREED for the IP branch if their complete run is clean (uac-r2 agreed on the same head, they say).
   - To come: a small change, only a right's `sprk_accesspermission` and `sprk_issecure` are never a mapping source; the other field-secured columns of rights and families follow the owner's rule of 2026-11-26/27 (owner's answer in the IP session, 2026-12-25, relayed by it).
   - Before master: that change is in; `sprk_familyvalues` exists in each environment before the BFF that reads it, stated in the PR description. The AGREE for master is given on the head of the PR to master (difference from 3be5bbe089).
2. data-onboarding-r1: 4d-4 PR 1 to 3 agreed. Left for its task 034, before any load runs: name the Concat and Template rules that read an access-model column beside others. 4d-3/4e only if they touch this project's files.

## Other open issues

Small, ours: add the two names #4607 put on `AccessModelSourceColumns` to `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md` (#4607 did not touch the doc); put it in the next PR.

#4638 (DI-070, panel lock file), #4343 (DI-068, design with uac-r2; details in the side-session notes folder), #2540 (needs ebilling-r1), #2485, #2479 (known limit), #2652, #2701, #2444 and #3879 (shared labels). Quality alert #2866 belongs to the triage task.

## Peers

- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`; data-onboarding-r1 `local_88c89de6-2882-460f-aa55-f624cc20a6fd`; Release coordinator `local_3e41986c-c4c9-45e5-8384-395a824ad1c3`; IP module `local_81160a7a-39e8-4363-82bb-3c1491cfb17d`; mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`; word-add-in-r1 by name.

## Shared PC (System monitor, 2026-12-23)

- Take turns with full or filtered `Spaarke.ArchTests` runs: start only when no `testhost.exe` with `Spaarke.ArchTests` in its command line is running. After about 30 minutes of waiting, start if at least 12 GB of RAM is free. Skip no tests; never stop another session's run. Tell agents that run tests.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
- Test records kept on dev (owner 2026-12-08): MAT-000117–121, document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its file, and the sent-email record.
