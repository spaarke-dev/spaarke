# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-23. Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md` (merge rule in §3). Older state: git history of this file.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1` (docs branch; reaches master with the next project-branch merge) |
| **Status** | Every task ✅ (090 closed 2026-12-08). Owner 2026-12-23: "continue with next work items" (the project's open issues). |
| **#2936** | PR #4565, worktree `C:\wt2936`, head 02e8c50e2e (two client-lint suppressions pruned; local lint and 57 component tests pass). Independent review done, all findings fixed. Auto-fix is on. **Next:** when CI is green and no job log shows "Failed!", merge under the owner's rule, then `Remove-WorktreeSafe.ps1`. No access code touched, so no uac-r2 AGREE needed. |
| **#2539** | Worktree `C:\wt2539`, branch `fix/2539-index-node-real-index`, head ed087ba047, pushed, **no PR yet**. 947 related BFF tests pass. ArchTests, publish delta and vulnerable check run in the background. **Next:** correct the comment at `Workers/Office/IndexingWorkerHostedService.cs:40` (the resolver is now a singleton), open the PR (project label, "Fixes #2539"), one independent review with a named model, merge when green, remove the worktree. |
| **Review for mcp-r3** | PR #4566 (their PR, not ours to merge): shared create wizards and `ChildRecordEndpoints.cs`, requested 2026-12-23. |
| **Open owner questions** | None. Deploys of #2936 (Console, `CommunicationConversationPanel`) and #2539 (BFF) need the owner's go. |

## After those

1. `notes/defer-issues.md`: DI-014 (#2539) and DI-035 (#2936) say handed off; both are done here. Update them.
2. Check #2922 and #2923 against their scope; close if built.
3. Other open issues: #2540 (needs ebilling-r1's agreement), #2485, #2479, #2137, #2612.
4. Design #4343 (DI-068) with uac-r2. Details are in the side-session notes folder, not the repo.
5. When the IP branch merges: name `sprk_regardingipright` and `sprk_regardingipfamily` in `DirectMessageOwnerStepPrivateFilingTests`.
6. Review data-onboarding-r1's 4d-4 (mapping) PR; 4d-3/4e only if they touch this project's files.

## Peers

- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`; data-onboarding-r1 `local_88c89de6-2882-460f-aa55-f624cc20a6fd`; mcp-r3 `local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f`; word-add-in-r1 by name.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
- Test records kept on dev (owner 2026-12-08): MAT-000117–121, document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its file, and the sent-email record.
