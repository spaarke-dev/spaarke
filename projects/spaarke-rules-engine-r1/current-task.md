# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535, Board #2 fields set (Tasks Planned 109), label `spaarke-rules-engine-r1`.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` **Step 5 — Wave 1 execution** (pipeline Steps 0–4.2 done) |
| Owner answers (2026-12-08) | Epic #535 · Start Wave 1 · "Run autonomous as much as you can unless you have an issue or dependency" |
| Dispatch rules | Concurrent agent cap on this machine = **4**. Agents run `task-execute` in this worktree, do NOT commit / edit TASK-INDEX / current-task; main session commits each task and updates TASK-INDEX. 003 and 100 both edit `Spaarke.sln` → never together |
| In flight | Batch 1 background: 001 (opus), 002 (opus), 003 (sonnet xhigh), 010 (sonnet) |
| Queued | 011, 012, 007, 014 (start as slots free), then 100 after 003 is done |
| Next action | On each completion: review report + `git status`, commit that task's files ("feat/docs(rules-engine): task NNN …"), mark ✅ in TASK-INDEX, launch next queued. After all 9: `dotnet build src/server/api/Sprk.Bff.Api/` + new test projects, push, checkpoint, then Wave 2 |

## Artifacts (all committed and pushed)

- `spec.md` (FR-01..40, NFR-01..13, U-02..U-20 open; U-01, U-16, U-18 resolved), `design.md` v0.5.2 + §12.1 legacy review + §12.2 Helios docketing review.
- `README.md`, `plan.md`, `CLAUDE.md`, `tasks/TASK-INDEX.md` + 109 POMLs (lint clean), `notes/task-briefs.md`.
- `notes/discovery-2026-12-08.md`, `notes/review-*.md` (3 Fable reviews), `notes/reuse-scan.md`.
- Legacy decoded data (durable, outside repo): `C:\code_files\spaarke-rules-legacy-data\legacy-json\` (68 files; never open tblAppToken*, tblUserInfo*, Sessions*).

## Coordination state

- **Onboarding (`local_84944a6a-…`)**: invariant-registry contract rev. 2 has our conditions (scope covers engine runs; `EngineRun` principal); our conditional agreement recorded in its §9; still needs field-mapping-r1 review + owner approval. `sprk_source` Engine = 5 is ours. Future annuity terms: per-row "Projected, not loaded"; series key = (asset, Task type code, ruleKey/memberKey).
- **IP module (`local_0fe0494b-…`)**: fact contract 1.0.0/1.1.0/1.2.0 agreed both ways (IP e402f0ff05). U-18 ownership split agreed (IP ce82b5c236; folded into tasks 410/505/603). Still pending: OQ-2 (U-19, blocks 405) and contract 1.3.0 W5 (IP task 064; blocks the 603 pay-or-abandon path).
- Open PR #3907 (email filing) edits `CommunicationService.cs` — coordinate in FR-31 tasks.

## Open owner questions

U-02 extraction engine (D-DK-17) · U-03 build host (D-DK-19) · U-04..U-08 · U-10 Excel report · U-11 interpreter samples · U-12 USPTO terms/keys · U-13 historical dockets · U-14 contentious + domain scope · U-15 IP fact asks (IP owner) · U-17 ADR-038 KEEP path for `Spaarke.Rules.Tests` · U-19 OQ-2 · U-20 content CI required. Also tell owner: Helios tree has hard-coded credentials at six locations (locations only, in `notes/review-helios-docketing-2026-12.md` §6.6).

## Standing rules for this session

No `git stash`; no `python -` heredocs (Bash tool hangs here — use PowerShell + script files); live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model on every agent launch; legacy/Helios content is draft until verified.
