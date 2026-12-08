# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-07 ~late (checkpoint at 86% context). Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> Completion plan: [notes/status-report-2026-12-06.md](notes/status-report-2026-12-06.md). Track A results: [notes/track-a-results.md](notes/track-a-results.md). Latency fix: [notes/create-latency-design-2026-12-07.md](notes/create-latency-design-2026-12-07.md).
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Session / worktree** | `field-mapping-r1`, `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, branch `work/field-mapping-server-write-path-r1` (pushed through 73974fac8d; nothing uncommitted at checkpoint). |
| **Active work** | **Project close-out**, owner go 2026-12-07 (verbatim): "1. yes run through the 'left on this project' to clean these up 2. if 'waiting on others' has an impact on you completing any substantive tasks then check with those project to get what you need 3. … don't worry about deleting those [021 test matters MAT-000117–120 stay; no delete] · yes add coordination rule · yes go through the open issues as part of 090. Ensure you go through all /code-review and /test-diet and whatever hygiene including if there are local wt that you can remove". |
| **Close-out plan (in order)** | (1) Bookkeeping: set POML `<status>completed</status>` + TASK-INDEX ✅ for **021, 036, 053, 076** from track-a-results (all PASS: 076c 1a–1d; 036 2a, 2c–2g, 2b not runnable, 2h/2i not run by plan; 053 3a–3f; 021 4a–4d; NFR-02 verdict moved to UAT by owner 2026-11-08; the post-fix re-time is a follow-up after candidate 66). **In progress — nothing edited yet.** (2) Add the command-bar coordination rule (decisions.md 2026-12-06: theme r3 owns layout + walk-throughs; this project is the only writer of `sprk.NativeCreate.*` and Push Updates; NativeCreate imports need the owner's go in this session) to project `CLAUDE.md` §4 — owner said yes. (3) Ask peers what blocks substantive work: word-add-in-r1 #3907 merge (DI-062 / #3879 needs its `EmailDocumentFilingMirror.CreateFiling` helper) and uac-r2 candidate 66 (owner holds it until #3907 merges; carries 8489a2081b + 3c611e76a2 + e2be1b02a9) for the re-time and browser check. (4) Task 061 via task-execute (re-run census after 036). (5) Task 062 via task-execute (docs rewrite, root CLAUDE.md, `.claude/CHANGELOG.md` — main session only). (6) Task 090 via task-execute: `/code-review`, `/test-diet`, go through the 8 open defer-issues entries, lessons, portfolio sync. (7) Hygiene: remove merged local worktrees via `scripts/worktree/Remove-WorktreeSafe.ps1` (PowerShell tool); locked ones (agent pid 49912: agent-a00b02e6f694b44f2, agent-a3848847699d81d73, agent-acd0483119c4708c2) need `git worktree unlock` only if the pid is gone. agent-abb5b8d40ba06b9cb (#3912, merged) removable. |
| **Merged today** | #3869 (8ffab01acc, DI-061); #3900 wizard email files + banner + index-by-file (e2be1b02a9; DI-063/064 fixed, browser check waits on next Console deploy); #3905 ServiceBusSenderCache (3c611e76a2); #3912 create-latency access half (8489a2081b; uac-r2 PASS at dbbb62e647; rulings: creator share satisfies secure-root condition; 4e option a). |
| **Dev state** | Dev BFF = uac-r2 candidate 65 (b841ac0897). Candidate 66 carries today's merges; the owner holds it until #3907 merges; deploy needs the owner's go in uac-r2's session. Repair pass go-live `2026-12-07T06:13:58.7743309+00:00`. |
| **021 test rows** | MAT-000117–120 stay on dev (owner: don't delete). |

## Open owner questions

None (all three answered 2026-12-07).

## Linked sessions / peers

- bff-performance-assessment session `local_61b9bf0f-9fe9-4f2b-86ef-7130b0b33a23`: PR #3914 (assessment, docs) and #3916; waits on owner rulings. Not ours to merge.
- spaarke-data-onboarding-r1 (`local_84944a6a-…`): will extract row invariants into a Spaarke.Dataverse registry after us; I sent the constraints (fill-only, source order, copy gate, owner, stamp, repair-pass interaction, uac-r2 ownership); review its contract draft when sent.
- uac-r2 `local_54acf7b0-…` (pipe `…568d3fb43b5602972c48a1a466d88509`); word-add-in-r1 `local_62e28201-…` (pipe `…de400617ab606ecb11fecd3b70159a7a`); theme r3 `local_26cca126-…`.

## Next action

Step (1): edit the four POMLs' `<status>` to `completed` and their TASK-INDEX rows to ✅ with a one-line evidence pointer to track-a-results; commit; then step (2).

## Known limits carried

- 022: K2, K3, K4. 022b: K1–K6 (`notes/task-022b-notes.md`). 054: 054a L3, L6–L10; 054b K1–K5; 054c L11–L16; #2728; #2722.
- 045e K8: push never writes a pair, against the `PushMayWrite` / FR-23 comments — wording only; fix when next touched.
