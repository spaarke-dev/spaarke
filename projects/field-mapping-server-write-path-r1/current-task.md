# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-26 (context-handoff). Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md` (merge rule in §3). Older state: git history of this file.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1` (docs branch; reaches master with the next project-branch merge) |
| **Status** | Every task done (090 closed 2026-12-08). Owner 2026-12-23: "continue with next work items" (the project's open issues). In progress: #2625 (DI-020), PR #4715 open, review changes under way. |
| **Last finished** | #2485 (PR #4703, eb83671777, BFF; the Release coordinator has it), #2652 (PR #4698, 5e51fd3d6f, BFF; the Release coordinator has it), #4638 (PR #4697, e71cf61d31, 17 PCF lock files, no deploy), #4683 (PR #4694, 8729c3c13c; control plane, next deploy on the owner's go), #4682 (PR #4693, cbb43e0449), #4673 (PR #4692, 5825fb10d4), #4671 (PR #4689, 46dc6b0a68), #4657 (PR #4674, d7d73a5300) and #4672 (PR #4684, a28b41fc4c), all merged 2026-12-25; the Release coordinator has all six, #4693 also with web resource `sprk_fieldmapping_push.js`. |
| **Next action** | (1) #2625 (DI-020), PR #4715 (`C:\wt\fm-di020`, branch `fix/2625-inbound-mail-resume`), pushed head ee6fe66a98. messaging-r4 agrees with that head (needs a look at any later source change). uac-r2's pass: one required change and small ones; its reasoning stays out of public text (say only: the index parent is decided from the document's own row when the job runs). UNCOMMITTED in the worktree: index parent null in both enqueues; container checked again just before each document create; Warning on a retry that finds a row without markers; message-gone text; guide row for `Communication:OwnershipHoldAlertUserIds`; two ArchTest failures of CI fixed (`RecordOwnerResolution.OfStoredRowAsync` instead of `Owned(` in the processor; no Graph type on the nested records `InboundMail` and `PlannedAttachment`); new tests. Then: build, related tests in three parallel parts, format check, the two failed ArchTests plus the communication guards locally in turn (CI runs the full suite), commit, push, send uac-r2 and messaging-r4 the full head and the difference (tell uac-r2 about `OfStoredRowAsync`), update the PR text (publish size, tests), file the issue uac-r2 asked for (neutral: a failure before the row exists can be dead-lettered on the first delivery without telling an administrator), merge when green and uac-r2 AGREES on the final head; then the Release coordinator (BFF; say that inbound mail is retried and dead-lettered while the cache is down), intake-pipeline-r1 (PR and merge commit), DI-020 Done, remove the worktree with the safe script. (2) #4343 (DI-068) is closed: the owner decided on 2026-12-25 that the mapping rule stays as it is; do not reopen it without a new owner decision. (3) Then the next open issues (#2540 needs ebilling-r1, #2701 is a check per environment, #2633 is an accepted gap); read each Status in `notes/defer-issues.md` first. |

## Unread marks on dev: checked

- Passed 2026-12-25 in the owner's Browser pane: conversation page, Console (Messages), record panel 1.18.20 on Matter, Project and Work Assignment. Calls all 200, six at once at most. Release coordinator told. Not covered: the panel on a Project or Work Assignment that has messages.
- Left: the server-side part (bound the retry wait, stop when the caller has gone), after the cause is confirmed and the owner's NDA test.

## Dev

- BFF build 102 live on dev since 2026-12-26 02:55Z at e25dd1a715 (Release coordinator): has #4674, #4684, #4689, #4692, #4693, #4698; web resource `sprk_fieldmapping_push` published 03:35Z. Not checked by us. #4703 goes with the next build (probably with the IP module, no date).
- Only the Release coordinator deploys (`docs/procedures/release-coordination.md`).
- Later: the server side of the unread problem (bound the retry wait, stop when the caller has gone), after the owner's NDA test and once the cause is confirmed.

## Reviews owed

1. IP module (`spaarke-ip-module-r1`):
   - IP branch now 1454e86235 (= 52c47aee9a plus three notes files; their complete run is clean). At their next merge of master: keep their blank Purpose Key filter with our `ProfileOrder` and warning (#4672), and add `ProfileOrder` to their purpose read (told 2026-12-25). Merge of master into the IP branch, 3be5bbe089: no objection. "Right as mapping source" 52c47aee9a: mapping parts AGREED for the IP branch if their complete run is clean (uac-r2 agreed on the same head, they say).
   - Never-copied columns of a right (`sprk_accesspermission`, `sprk_issecure`), 5f594e6095: AGREED 2026-12-25 for the IP branch, mapping parts, if the complete run on the next head is clean. The other field-secured columns of rights and families follow the owner's rule of 2026-11-26/27 (owner's answer in the IP session, relayed).
   - Their merge of master, now with #4672, at 609611633d: AGREED 2026-12-25 for the IP branch, mapping parts, if their complete run is clean (carries over if only two texts change). The `sprk_familyvalues` gap and the CI `paths` list are fixed there. Next from them: the PR to master.
   - Before master: that change is in; `sprk_familyvalues` exists in each environment before the BFF that reads it, stated in the PR description. The AGREE for master is given on the head of the PR to master (difference from 3be5bbe089).
2. data-onboarding-r1: 4d-4 PR 1 to 3 agreed. Left for its task 034, before any load runs: name the Concat and Template rules that read an access-model column beside others. 4d-3/4e only if they touch this project's files.

## Other open issues

From the #4672 review: #4682 (DI-075, a table listed twice in the record-type table), #4683 (DI-076, the provisioning seeder finds a profile by name only; agree with provisioning-r1).

#4638 (DI-070, panel lock file), #4343 (DI-068, design with uac-r2; details in the side-session notes folder), #2540 (needs ebilling-r1), #2485, #2479 (known limit), #2652, #2701, #2444 and #3879 (shared labels). Quality alert #2866 belongs to the triage task.

## Peers

- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`; data-onboarding-r1 `local_88c89de6-2882-460f-aa55-f624cc20a6fd`; Release coordinator `local_3e41986c-c4c9-45e5-8384-395a824ad1c3`; IP module `local_81160a7a-39e8-4363-82bb-3c1491cfb17d`; mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`; word-add-in-r1 by name.

## Shared PC (System monitor, 2026-12-23)

- Take turns with full or filtered `Spaarke.ArchTests` runs: start only when no `testhost.exe` with `Spaarke.ArchTests` in its command line is running. After about 30 minutes of waiting, start if at least 12 GB of RAM is free. Skip no tests; never stop another session's run. Tell agents that run tests.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
- Test records kept on dev (owner 2026-12-08): MAT-000117–121, document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its file, and the sent-email record.
