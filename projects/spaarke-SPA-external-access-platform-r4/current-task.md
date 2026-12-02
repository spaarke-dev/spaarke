# Current Task State

> **Last Updated**: 2026-12-02 ~23:10Z (task 090 in progress, checkpoint)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 090 — project wrap-up (`tasks/090-wrapup-project.poml`), FULL rigor, owner go "Start 090" 2026-12-02 |
| **Branch** | `work/spaarke-SPA-external-access-platform-r4-wrapup`, cut from `origin/master` `1f8d474460`. The old `work/spaarke-SPA-external-access-platform-r4` branch is 1410 commits behind and not used. All R4 code is already on master through 27 code PRs. |
| **Status** | in-progress: POML step 1 (reviews running), step 2 done, step 3 (test-diet) running, step 4 done, step 5 mostly done |
| **Next action** | Wait for the 4 background agents (below). Triage their findings F1–F4 / K1–K4 and fix every F with the implementer. Act on `notes/test-diet-report.md`. Then: repo-cleanup removals, README/plan Complete, lessons-learned, drift check, TASK-INDEX 016 token + 090 ✅, `/devops-project-archive`, final suites, wrap-up PR. |

## Review scope
- R4 code PRs: 2681 2818 2837 2840 2886 2894 2900 2929 2941 2971 2976 3000 3033 3048 3055 3113 3160 3180 3203 3267 3311 3322 3333 3397 3437 3484 3565 (docs PRs 3395 3407 3411 3470 3485 3567 are out of scope).
- File list (271 existing product files, via `gh api --paginate`): scratchpad `r4-files.txt`; .NET tests (41): `r4-dotnet-tests.txt`. NOTE: `gh pr view --json files` caps at 100 files per PR. Use the paginated API.

## Background agents (launched 2026-12-02 ~22:40Z; all read-only except the test-diet report)
- Adversarial pass A (opus): auth/access files + DocumentOperationsEndpoints delete-409 (FR-06/07/08/09/18/24–28/30).
- Adversarial pass B (opus): the full change set + FR requirements trace.
- Code-review + adr-check (sonnet): over the 271 files.
- Test-diet (sonnet): writes `notes/test-diet-report.md` for the 41 .NET test files + a sweep of the client tests.

## Done in 090 so far
- **Step 2 (SC-7):** `notes/sc7-issue-checklist.md` written (uncommitted). Closed with evidence today: #2271 (PR #2681), #2275 (PR #3311), #2499 (PR #3322, R4 label added). Every other SC-7 issue was already closed; #2163 is closed as a duplicate of #2578. Hand-off table lists #2270/#2278 (uac-r2), #1840/#1737 (deferred), #2534 (auth-sor-r1), plus 28 open R4-labelled defer issues.
- **Step 4 (BFF hygiene):** master `1f8d474460` publish (Release, `Compress-Archive` Optimal): 186 files, **43,872,857 B (43.9 MB)**, ≤ 55 MB; `dotnet list package --vulnerable --include-transitive`: none. Per-task deltas are recorded in each task's notes (e.g. 002 +2.5 KB, 008 +4.9 KB, 014 +10.7 KB).
- **Step 5 (repo-cleanup):** `notes/debug|drafts|handoffs|spikes` hold only `.gitkeep`, so remove them. Keep `notes/task-030-raw/` (FR-18a evidence). No untracked source files, no conflict markers, no large files, no spaces in names.
- **TASK-INDEX:** row 016 shows "✅" without `[done]`; fix it to `✅ [done]`.

## Owner questions to batch at the end
- Homes for the 28 open R4-labelled defer issues after the archive (proposal goes in `notes/task-090-notes.md`). Likely groups: shared DataGrid items (#2823 #2961 #3008 #3046 #3050 #3129 #2960) → the dataset-grid framework owners; SprkModal (#2704 #2707) → the modal-system project; external SPA/BFF items → an External Access follow-up (R5) or uac-r2; #3159 → ebilling-r1; #3426 → customer-provisioning-orchestration-r1.
- Older open questions: filing-reference footer; export-hardening gaps (private); docx preview as an Idea; "client is reviewing" text; `useHostRowSource` CAPABILITY-INDEX row (`.claude` edit).

## Live on dev
- SPA `b3968a45eb` (2026-12-02, run 46966044814). Rollback `e767345bdc`. Dev check passed (partner, 20:46–20:51Z).
- BFF `37c0881fae` (uac-r2, live ~22:16Z; gate result was due ~22:48Z). uac-r2 owns dev BFF deploys.

## Merge trap
Master holds older squashes of this project's notes. This wrap-up branch is cut from master, so no conflict is expected. On any later master merge, keep this branch's `projects/spaarke-SPA-external-access-platform-r4/**` after checking.
