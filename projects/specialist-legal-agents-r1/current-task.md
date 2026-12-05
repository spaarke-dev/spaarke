# Current Task State — specialist-legal-agents-r1 (umbrella), Phase 0

> **Last Updated**: 2026-12-05 (task 023 main run and G2 Q1 done; owner decisions open)
> **Worktree**: `C:\code_files\spaarke-wt-specialist-legal-agents-r1` · **Branch**: `work/specialist-legal-agents-r1` · **Board**: Issue #3002 under Epic #421
> **Recovery**: read this file, then `CLAUDE.md` (binding rules, §4 coordination, §6 gotchas), then `tasks/TASK-INDEX.md`. History: git log, `notes/decisions.md`, `notes/handoff-history/` (previous state: `2026-12-05-pre-023-run.md`, which also holds the full dev-BFF deploy history).

## Quick Recovery

| Field | Value |
|---|---|
| **Phase** | Phase 0 in execution. 001–015, 020, 021, 022, 026 ✅; 023, 025, 030 🔄; 024, 031, 090 🔲 |
| **Dev BFF** | Spike live on dev by owner decision: `82100e5dfb` since 2026-12-04T21:27Z (30 MCP tools; uac-r2 gate passed 22:03Z). G5 ran on it. Any dev deploy from master removes the spike tools: merge master into `spike/specialist-agents-phase0`, check the patch-id, send uac-r2 the tip; the owner gives the per-SHA go in uac-r2's session |
| **Uncommitted** | none after the 2026-12-05 commit |
| **In flight** | **Task 023 (STANDARD), main run done, waiting on the owner.** Not ✅: acceptance needs the baseline result (or the owner's skip) and a Q3 answer (or the owner's "moot") |

## Task 023 result (2026-12-05)

- **G5 main run** (demo@, browser pane, area agent, 48 prompts): **FAIL on routing, 26 of 36 = 72.2%** (bar ≥95%). **Controls pass, 0 of 12.** **0 wrong-tool calls.** Misses: 6 skips (N-01, N-02, N-04, N-08, A-06, H-06) and 4 refusals with no server contact (A-01, H-03, A-09, A-12). Table and verdict: `phase0/g5/README.md` "Main run", "Verdict".
- **G2:** Q1 yes with a qualifier (skill is Chat-level: plain Chat returned `G2-SKILL-OK`, the agent did not); Q2 no (schema); Q3 proposed moot. `phase0/g2/README.md`.
- **Deviation:** G1 chats were not deleted before the run (deleting chats needs the owner's permission). NDA skip replies quoted G1 positions.
- **`phase0/G1-decision.md` v2** carries the G5/G2 rows and the D-A12 recommendation.

## Next action (exact)

1. **Owner decisions** (G1-decision.md §4 items 3–5): D-A12 (keep one plugin, recommended, vs the pre-run fallback of one agent per function); run the baseline or not; clean-slate G5 re-run or not (needs a go to delete demo@'s G1 chats); G2 Q3 moot. Then close 023 (POML `<status>`, TASK-INDEX `✅ [done]`, `pwsh scripts/check-task-status-drift.ps1 specialist-legal-agents-r1`).
2. **Task 024** blocked until the owner switches on Legal for Cowork (owner and demo@).
3. **Task 025** waits on the owner's upload of `phase0/patents/spaarke-legal-pat-cowork-test-1.0.0.zip` (admin center › Agents › Tools › Registry; never Cowork first; R4 row PAT-cw already PLANNED). Then SP-1-A (owner), SP-2-B (demo), controls C1–C3 (`phase0/patents/README.md`).
4. **Task 030** stays 🔄: fold in 024 and 025, then the owner records D-A12/D-A13 in design.md §12.
5. **Task 031**: remove the test agents and the `spike_*` tools; report removals to consolidation.

## Coordination owed

- Consolidation session `local_eb6b8a72-956c-4807-9ba2-543f707c39e9`: PAT-cw install and removal; G1c2 upload times; removals at 031 (T1, the spike tools); **tell it when the positions schema is ready** (Phase 1 Wave C step 1; its check D7-3 waits on it).
- intake-r1: send the proposed `IAgreementAi` extension shape (review id, per-position outcome, ratchet input) at Wave C start; we write, intake reviews.
- acclerator-r1: when our positions schema settles, send the differences from its `## House positions` format (PR #3694).
- mcp-r2: tell it before changing `spaarke_run_playbook` arguments or `sprk_playbookrun` columns.

## Open items outside the task list

- **PR #3665** (platform model doc, worktree `C:\code_files\spaarke-wt-ai-platform-doc`): owner review and merge; then remove the worktree with `Remove-WorktreeSafe.ps1`.
- **PR #3213** (playbook-architecture docs + ADR-039 amendment): CI and the owner's merge; then remove its worktree the same way.
- design.md (owner's document) lacks a `<hot-path-declaration>` block.

## Decided (do not re-open)

- D-A7 = server-side (variant c), owner 2026-12-04. D1–D6 platform decisions, 2026-12-04. Engine: intake's stage runner, generalised. Run path = action model; `sprk_playbookrun` is the one AI-run record (`PlaybookRunRecordStore`). 026 closed as not needed. Full log: design.md §12 and `notes/decisions.md`.
