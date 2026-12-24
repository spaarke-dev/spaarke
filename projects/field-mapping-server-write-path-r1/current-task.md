# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-23. Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md` (merge rule in §3). Older state: git history of this file.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1` (docs branch; reaches master with the next project-branch merge) |
| **Status** | Every task ✅ (090 closed 2026-12-08). Owner 2026-12-23: "continue with next work items" (the project's open issues). |
| **Merged 2026-12-23** | #4565 (#2936, thread list lazy scroll) 668569bc6b; #4568 (#2539, index node) 1e60f7f28e. #2922 and #2923 closed (built in November). |
| **#4572 (#2137)** | To-do filter uses the shared caller-Read check. Worktree `C:\wt2539`, branch `fix/2137-todo-filter-shared-read-check`. uac-r2 AGREE at a7228cf04b; independent review: no defects. Size -41 bytes, no vulnerable packages. A second commit (fault test, doc lines, comment) is being tested in background. **Next:** confirm its tests passed, push, send uac-r2 (`local_94feedd9…`) the difference for AGREE on the new head, update the PR body's size line, wait for green CI and clean job logs, merge pinned to the head, send uac-r2 and the Release coordinator the merge commit, remove the worktree with `Remove-WorktreeSafe.ps1`. |
| **Panel 1.18.19** | messaging-r4 agreed 2026-12-23. Worktree `C:\wtpanel`, branch `chore/conversation-panel-1.18.19`; build script `panel.sh` in the session scratchpad runs in background (version in manifest, `index.ts`, `solution.xml`; then installs and `build:prod`). **Next:** size close to the committed bundle, copy `bundle.js` and `ControlManifest.xml` from `out/controls/*/` to `Solution/Controls/*/`, check the bundle contains 1.18.19, PR with only the 5 files of d865531dd6's pattern, merge when green, send the Release coordinator the commit. Recheck `src/client/shared` for newer master changes before merging. |
| **Dev deploys** | Owner rule 2026-12-23: the Release coordinator session decides dev deploys (`docs/procedures/release-coordination.md`); no other session deploys. #4568 is in the next BFF build (waits for #4397). #4565: live in the Console on dev; conversation page being built; panel waits for 1.18.19. Not yet tried in a browser with more than 50 threads. |
| **Review for mcp-r3** | PR #4566: AGREE sent at c4f21ed40c for the wizard and child-records parts (condition: BFF live before the new wizard bundles). |
| **Open owner questions** | None. |

## After those

3. Other open issues: #2540 (needs ebilling-r1), #2485, #2479, #2612, #2652, #2701. Also look at `RecordFamilyEndpoints.cs:149-170`: the same inline Read check (found by the #4572 review); move it to `CheckCallerReadOnSetAsync` or file it.
4. Design #4343 (DI-068) with uac-r2. Details are in the side-session notes folder, not the repo.
5. When the IP branch merges: name `sprk_regardingipright` and `sprk_regardingipfamily` in `DirectMessageOwnerStepPrivateFilingTests`.
6. Review data-onboarding-r1's 4d-4 (mapping) PR; 4d-3/4e only if they touch this project's files.

## Peers

- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`; data-onboarding-r1 `local_88c89de6-2882-460f-aa55-f624cc20a6fd`; mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`; word-add-in-r1 by name.

## Shared PC (System monitor, 2026-12-23)

- Take turns with full or filtered `Spaarke.ArchTests` runs: start only when no `testhost.exe` with `Spaarke.ArchTests` in its command line is running. After about 30 minutes of waiting, start if at least 12 GB of RAM is free. Skip no tests; never stop another session's run. Tell agents that run tests.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
- Test records kept on dev (owner 2026-12-08): MAT-000117–121, document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its file, and the sent-email record.
