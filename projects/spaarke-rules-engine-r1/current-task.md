# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535, Board #2 fields set (Tasks Planned 109), label `spaarke-rules-engine-r1`.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5. **Wave 1 DONE** (9/9 committed, BFF 0/0, ArchTests 3103/3103, reviewed). **Wave 2 in progress** |
| Wave 1 review fixes in flight | purity guard gaps F2-1/2/3 (RulesPurityTests.cs) · notice validator graceEnd/period check (validate_corpus.py). Records fixed in 7817b79f1b. After both land: full ArchTests, commit, push |
| Wave 2 | Running: 004 (opus), 008. Then 101, 102, 103 (W02a; wait for the guard fix so new core code is checked by it), 009, 013, 300. 013's CU arm needs an owner-approved resource; 009 needs ontology owner sign-off (U-06) for its downstream tasks |
| Filed | #3933 (sprk_event status/due-date multi-owner writes, pre-existing) |
| Owner answers (2026-12-08) | Epic #535 · Start Wave 1 · "Run autonomous as much as you can unless you have an issue or dependency" |
| Dispatch rules | Concurrent agent cap on this machine = **4**. Agents run `task-execute` in this worktree, do NOT commit / edit TASK-INDEX / current-task; main session commits each task and updates TASK-INDEX. 003 and 100 both edit `Spaarke.sln` → never together |
| Next action | On each completion: review report + `git status`, commit that task's files, mark ✅ in TASK-INDEX (`check-task-status-drift.ps1`), fold hand-offs into later POMLs as constraints, launch next. After Wave 2: build BFF + ArchTests, one adversarial review of the wave, push, checkpoint |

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

From Wave 1: U-05 trust order (A recommended; 404 builds A behind a setting) · U-09 confirm `sprk_blockid` column over `sprk_EventSet` · confirm live `sprk_eventset` has 0 rows (MCP read not entitled) · SV-10 `authored-draft` assurance value · golden cases 011/012/017/030/031/032 (legal answers; runners skip) · volume Q1–Q6 (Large upper bound, jurisdiction mix, per-asset history, 200 MB index ceiling, 50% write window, mix) · IP G-2 right-level last paid period (sent to IP session). Earlier: U-02 extraction engine (D-DK-17) · U-03 build host (D-DK-19) · U-04..U-08 · U-10 Excel report · U-11 interpreter samples · U-12 USPTO terms/keys · U-13 historical dockets · U-14 contentious + domain scope · U-15 IP fact asks (IP owner) · U-17 ADR-038 KEEP path for `Spaarke.Rules.Tests` · U-19 OQ-2 · U-20 content CI required. Also tell owner: Helios tree has hard-coded credentials at six locations (locations only, in `notes/review-helios-docketing-2026-12.md` §6.6).

## Standing rules for this session

No `git stash`; no `python -` heredocs (Bash tool hangs here — use PowerShell + script files); live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model on every agent launch; legacy/Helios content is draft until verified.
