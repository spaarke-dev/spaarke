# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-08 ~04:30Z (checkpoint at 85% context). Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1` (master 84a331bb24 merged in 703d08d462). |
| **Owner go (2026-12-07, verbatim)** | "1. yes run through the 'left on this project' to clean these up 2. if 'waiting on others' has an impact on you completing any substantive tasks then check with those project to get what you need 3. … don't worry about deleting those · yes add coordination rule · yes go through the open issues as part of 090. Ensure you go through all /code-review and /test-diet and whatever hygiene including if there are local wt that you can remove" |
| **Done this run** | 021/036/053/076 ✅ (b52e71e65f); coordination rule (1391678907); **061 ✅** (census 83/83, client guards 20/20; e142a854f6); **062 ✅** docs → **PR #3917** (green, MERGEABLE; also DI-023 I-18 row af8577afd3 and DI-028 guide fix d7019fa5a4; "Fixes #2636, #2771"); needs owner go to merge. |
| **Task 090 in progress** | Test diet: `notes/test-diet-report.md` written (0 DELETE, 5 PATH-MOVE, 5 AMBIGUOUS kept; reviewer decisions appended). Lessons: `notes/lessons-learned.md` written. Defer issues: close-out table added at the top of `notes/defer-issues.md`; issues #3258, #2919, #2874, #2480 closed with evidence. **Remaining 090 steps:** (a) implementer agent on branch `fix/fm-090-defer-fixes` (DI-039 eventService `sprk_assignedto`, DI-044 drop `_cascadeDefaults`/resolveUserBuDefaults wiring, DI-052 "source column not found" reason; plus move `PushSourceValueShapeTests.cs` to `tests/unit/domain/Dataverse/FieldMapping/`): wait for its report, then `/code-review` its diff, publish delta + CVE (BFF touched), open the PR (replace FIXPR in the defer table). (b) `/code-review` over the project's close-out diffs. (c) README status Complete + `projects/INDEX.md` row. (d) devops-project-sync. (e) POML 090 + TASK-INDEX ✅ + drift check. |
| **Worktree hygiene** | First batch removing 15 merged fm worktrees (bg task; check output). Next batch to remove (merged, clean): agent-ab1c53b963bae9d85, ac00cd6b8c9aca0fa, ae21fe6ad321588d5, aea779c226fe6f78f, af6d80355dee81c31, af987c2fe2c636f08, af9da5e52877af1a4, a65b951d89a0d328c (#3869 merged at its head). Locked by pid 49912 (this app's process; agents done): a00b02e6f694b44f2, a3848847699d81d73, acd0483119c4708c2, abb5b8d40ba06b9cb → `git worktree unlock` then Remove-WorktreeSafe. Leave fm-062-docs until #3917 merges. Never touch other projects' worktrees. |
| **Dev state** | Candidate 66 (5e9f2c610c) LIVE + GATE PASS since ~03:01:40Z 2026-12-08 (uac-r2). Rollback b841ac0897. |

## Open owner questions (ask at end of turn)

1. Merge PR #3917 (docs, green)?
2. Go for one matter create on dev to re-time (expect PostCreate < ~1.5 s, `MakerGrantSkipped` log)?
3. Go for the Console `sprk_spaarkeai` deploy (code-page-deploy, Deploy-SpaarkeAi.ps1; carries #3900), then browser check DI-063/064?
4. DI-013: delete the two `scripts/backfill-multi-container-multi-index/` scripts (contradict FR-40) or keep with a warning?

## Peers

- uac-r2 `local_54acf7b0-…` pipe `…568d3fb43b5602972c48a1a466d88509`. word-add-in-r1 by name `word-add-in-r1`. theme r3 pipe `…8fd73ffee6160bf90797e5aaf7aa6cca` (PR #3920 ribbon re-export; will send merge commit). data-onboarding-r1 pipe `…3f373ecca1cdbd755ea19b872ebdc6d7`: Q-F1–F7 answered and recorded in its contract §9; nothing pending from us.

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording.
