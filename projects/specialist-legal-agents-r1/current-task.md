# Current Task State — specialist-legal-agents-r1 (umbrella), Phase 0

> **Last Updated**: 2026-12-05 (task 023 closed; D-A12 decided; G6 run, task 024 in progress)
> **Worktree**: `C:\code_files\spaarke-wt-specialist-legal-agents-r1` · **Branch**: `work/specialist-legal-agents-r1` · **Board**: Issue #3002 under Epic #421
> **Recovery**: read this file, then `CLAUDE.md` (binding rules, §4 coordination, §6 gotchas), then `tasks/TASK-INDEX.md`. History: git log, `notes/decisions.md`, `notes/handoff-history/` (previous state: `2026-12-05-pre-023-run.md`, which also holds the full dev-BFF deploy history).

## Quick Recovery

| Field | Value |
|---|---|
| **Phase** | Phase 0 in execution. 001–015, 020–024, 026 ✅; 025, 030 🔄; 031, 090 🔲 |
| **Dev BFF** | Spike live on dev by owner decision: `4890f7f3fb` since 2026-12-05T22:01Z (spike `82100e5dfb` + master `582fa06fa7`; spike tools kept; uac-r2 30-minute gate PASSED (0 5xx, 0 exceptions); rollback `82100e5dfb`). G5 and G6 ran on `82100e5dfb`. Any dev deploy from master removes the spike tools: merge master into `spike/specialist-agents-phase0`, check the patch-id, send uac-r2 the tip; the owner gives the per-SHA go in uac-r2's session |
| **Uncommitted** | none after the 2026-12-05 commit |
| **In flight** | Nothing running. Owner steps: 024 probe P2 (or waive) and optional Microsoft-side Config 2; 025 patent package upload; D-A13 decision |

## Task 023 result (2026-12-05)

- **G5 main run** (demo@, browser pane, area agent, 48 prompts): **FAIL on routing, 26 of 36 = 72.2%** (bar ≥95%). **Controls pass, 0 of 12.** **0 wrong-tool calls.** Misses: 6 skips (N-01, N-02, N-04, N-08, A-06, H-06) and 4 refusals with no server contact (A-01, H-03, A-09, A-12). Table and verdict: `phase0/g5/README.md` "Main run", "Verdict".
- **G2:** Q1 yes with a qualifier (skill is Chat-level: plain Chat returned `G2-SKILL-OK`, the agent did not); Q2 no (schema); Q3 proposed moot. `phase0/g2/README.md`.
- **Deviation:** G1 chats were not deleted before the run (deleting chats needs the owner's permission). NDA skip replies quoted G1 positions.
- **D-A12 DECIDED 2026-12-05 (owner):** both, in layers; one agent per practice area with starters (Phase 1 = the one plugin, D4); route tracking code (Phase 1 input 14); no automatic switch-off; admin diagnostic tool in Phase 1 (input 15), Phase 0 stand-in `phase0/tools/Get-McpRouteReport.ps1` (validated on the G5 window). Baseline skipped; Q3 moot; clean-slate re-run not scheduled. Record: `phase0/G1-decision.md` §2, design.md §12.

## Next action (exact)

0. **Q1 / OD-2 decided 2026-12-06 (owner): Phase 1 finishes NDA (commercial-contracts area) first, then patents.** Phase 1 = child `specialist-legal-agents-contracts-r2` (owner 2026-12-06: all profile pieces, rows 23–28, we own agent and facade extension; redline via the markup reader). Its design, reuse scan and spec are on `work/specialist-legal-agents-contracts-r2` (worktree `C:\code_files\spaarke-wt-specialist-legal-agents-contracts-r2`); next there is `/project-pipeline`. **Task 030 ✅ 2026-12-06** (G1-decision v3 final); **025 ⏸️ deferred** to `-patents-r3`. **Task 031 🔄 (brought forward 2026-12-06 at acclerator-r1's request: our test agents and `spike_*` interfere with its v1.0-rc1 UAT):** owner checklist in `phase0/README.md` §4 (inventory updated: G8 removed 2026-11-30, G1c2 rows added, PAT-cw withdrawn). Waiting on: (a) the owner, steps 1–2 (6 Chat agents, 4 Cowork plugins) and optional step 4 (old chats, X6 draft); (b) the owner's go to delete `agreement-review-spike` (step 5); (c) uac-r2 master deploy without the spike, requested 2026-12-06, owner per-SHA go there (step 6); (d) M1 Legal for Cowork off for demo@ is HELD until acclerator-r1 confirms UAT does not need it. Consolidation register update sent 2026-12-06 (delivery unconfirmed). Then 090 (`notes/phase1-scope-draft.md` §9). Markup reader PR #3781 merged (f8b8764cc7); accelerator-r1 is fixing #3783 and sends the PR number.

1. **Task 023 ✅ closed 2026-12-05.** Nothing owed on it.
2. **Task 024 ✅ closed 2026-12-05.** G6 fails both directions, which led to D-A13 (Legal for Cowork off). P2 is settled by accelerator W-1 for Word, and the Cowork half is moot. X6 left a draft in demo@'s Outlook Drafts; deleting it needs the owner's go.
3. **Task 025** waits on the owner's upload of `phase0/patents/spaarke-legal-pat-cowork-test-1.0.0.zip` (admin center › Agents › Tools › Registry; never Cowork first; R4 row PAT-cw already PLANNED). Then SP-1-A (owner), SP-2-B (demo), controls C1–C3 (`phase0/patents/README.md`).
4. **Task 030** stays 🔄 until 025 is folded in. **D-A13 DECIDED 2026-12-05:** Legal for Cowork off for Spaarke users, Word legal plugin kept (`notes/legal-for-cowork-off-protocol.md`; design.md §12; Phase 1 rows 23–28). Tracking issue #3737; 8 live sessions notified (accelerator-r1, accelerator-claude-r2, provisioning-r1, consolidation, mcp-r2, intake-r1, word-add-in-r1, mcp-r1); #438, #945 and #1211 commented. Open: D-A14 (Word redlining in our add-in); the owner decides the sales story for ms-legal-enablement-program and the website setup series.
5. **Task 031**: remove the test agents and the `spike_*` tools; report removals to consolidation.

## Coordination owed

- **Before any owner Block or toggle of Legal for Cowork (register M1):** send the planned change to the consolidation session first, so the R4 row is updated before the click. D-A13 adoption so far: consolidation (register, PR #3738, ticked on #3737), intake-r1 and word-add-in-r1 (adopted; waiting for their owner's go to tick #3737).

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
