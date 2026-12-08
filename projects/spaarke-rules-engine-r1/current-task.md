# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08 (context 86%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, master merged at 445b982d49 (BFF builds 0/0). Nothing pushed yet.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline projects/spaarke-rules-engine-r1`, **Step 3 (POML generation)** |
| Owner answers (2026-12-08) | Merge master: done · Push + register: YES · Epic **#535** (Entity Functionality, same as IP module #3910) · **Start Wave 1 after registration** · "Run autonomous as much as you can unless you have an issue or dependency" |
| In flight | 4 background Sonnet agents writing POMLs from `notes/task-briefs.md`: slice 1 = 001–018,100–108; slice 2 = 109–115,200–212,300–306; slice 3 = 400–420,500–505; slice 4 = 506–513,600–608,700–711,090. Each runs the lint for its own ids |
| Next action | When all 4 report: (1) `pwsh -NoProfile -File scripts/Validate-TaskPoml.ps1 projects/spaarke-rules-engine-r1/tasks` must be clean for all 109; fix stragglers. (2) Fix TASK-INDEX tallies line (STANDARD 31, not 29). (3) Step 4: append row to `projects/INDEX.md` (BFF Y, SpaarkeAi Y, CI Y, Skill N — check design hot-path block line ~1226), commit "feat(rules-engine): initialize spaarke-rules-engine-r1 project", `git push -u origin work/spaarke-rules-engine-r1`. (4) Step 4.2: `/devops-project-register --epic 535`, `gh label create spaarke-rules-engine-r1 --force`, backfill-tasks-planned, verify board fields. (5) Step 5: dispatch Wave 1 (W01a: 001 002 003 007 010 011 012 014; W01b: 100) — max 6 agents per wave, model per POML; build check after the wave |

## Artifacts (all committed except the POMLs in flight)

- `spec.md` (FR-01..40, NFR-01..13, U-02..U-20 open; U-01 and U-16 resolved), `design.md` v0.5.2 + §12.1 legacy review + §12.2 Helios docketing review.
- `README.md`, `plan.md`, `CLAUDE.md`, `tasks/TASK-INDEX.md` (109 tasks, 19 waves, FR coverage: none unmapped), `notes/task-briefs.md` — written by the planning agent; **not yet committed**.
- `notes/discovery-2026-12-08.md`, `notes/review-*.md` (3 Fable reviews), `notes/reuse-scan.md`.
- Legacy decoded data (durable, outside repo): `C:\code_files\spaarke-rules-legacy-data\legacy-json\` (68 files; never open tblAppToken*, tblUserInfo*, Sessions*).

## Coordination state

- **Onboarding (`local_84944a6a-…`)**: invariant-registry contract rev. 2 has our conditions (scope covers engine runs; `EngineRun` principal); our conditional agreement recorded in its §9; still needs field-mapping-r1 review + owner approval. `sprk_source` Engine = 5 is ours. Future annuity terms: per-row "Projected, not loaded"; series key = (asset, Task type code, ruleKey/memberKey).
- **IP module (`local_0fe0494b-…`)**: fact contract 1.0.0/1.1.0/1.2.0 agreed both ways (IP e402f0ff05). Pending reply on **U-18** ownership split (decision wizards, `CreateFamilyMembers`, office-mail rung from IP 033) and OQ-2 (U-19). Tasks 410 and 603 wait on it.
- Open PR #3907 (email filing) edits `CommunicationService.cs` — coordinate in FR-31 tasks.

## Open owner questions

U-02 extraction engine (D-DK-17) · U-03 build host (D-DK-19) · U-04..U-08 · U-10 Excel report · U-11 interpreter samples · U-12 USPTO terms/keys · U-13 historical dockets · U-14 contentious + domain scope · U-15 IP fact asks (IP owner) · U-17 ADR-038 KEEP path for `Spaarke.Rules.Tests` · U-19 OQ-2 · U-20 content CI required. Also tell owner: Helios tree has hard-coded credentials at six locations (locations only, in `notes/review-helios-docketing-2026-12.md` §6.6).

## Standing rules for this session

No `git stash`; no `python -` heredocs (Bash tool hangs here — use PowerShell + script files); live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model on every agent launch; legacy/Helios content is draft until verified.
