# Current Task State — specialist-legal-agents-r1 (umbrella), Phase 0

> **Last Updated**: 2026-11-30 ~20:00Z (checkpoint: task 022 B3 done, pilot waits on the owner)
> **Worktree**: `C:\code_files\spaarke-wt-specialist-legal-agents-r1` · **Branch**: `work/specialist-legal-agents-r1` · **Board**: Issue #3002 under Epic #421
> **Recovery**: read this file, then `CLAUDE.md` (binding rules, §4 coordination, §6 gotchas), then `tasks/TASK-INDEX.md`. History is in git log and `notes/decisions.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Phase** | Phase 0 in execution. 001–015, 020, 021 ✅; 022, 025 🔄; 023, 024, 026, 030, 031, 090 🔲 |
| **Dev BFF** | `ab23e2aaec` = master `93dee771f2` + spike `78c5e7f545` (contains header hash `d987dc4c23`) + probe (LIVE 2026-11-30 19:01Z; gate PASSED: 183 requests, 0 SdapProblem, no spike or MCP faults, DLL matches; rollback `e3f9a78279`). Previous: `e3f9a78279` = master `b36dbbed3c` + spike `76eb26d35b` (uac-r2's re-merge of `53b985ca11`, spike unchanged) + mcp-r2 probe (uac-r2, LIVE 2026-11-30 16:42Z; gate PASSED ~17:12Z: 302 requests, 0 5xx, 0 SdapProblem, DLL matches; rollback `fe9df633b4`). Does NOT yet contain the header-hash commit `d987dc4c23` (uac-r2 review PASS, no F findings; goes into the next candidate after the owner's SHA go). Previous: `fe9df633b4` (LIVE ~14:35Z, gate PASSED 15:10Z). tools/list = 10 per uac-r2, spike + probe tools included (spike_get_profile, spike_review_nda, spike_review_agreement, spike_review_legal_hold, SpaarkeMCP_spike_return_file). **`Mcp__OriginCheck__Mode=Enforce` since this deploy:** an MCP call with no Origin header passes, one with any Origin header gets 403. A Copilot or Cowork run refused with 403 is an Origin-check result to record and report to uac-r2, not a spike failure. Previous: `7efc3135dc` (LIVE 13:39Z, gate PASSED 14:12Z). Spike branch `spike/specialist-agents-phase0` tip `53b985ca11` (= 9b920f6481 + master 94bf49ddc8; live in `fe9df633b4`) (worktree `C:\wt-sla-spike`). Any dev deploy from master removes the spike tools: merge master into the spike branch, check `git patch-id` equals the reviewed spike (48c5630a3f…; if a csproj context conflict changes it, compare the patch-id excluding the csproj, 0a30209559…, and the csproj +/- lines), send uac-r2 the tip; the owner gives the per-SHA go in uac-r2's session |
| **Uncommitted** | none after this checkpoint's commit |
| **In flight** | **Task 022 (STANDARD, sonnet/high, run on Opus) step 2 of 7, BLOCKED on the owner.** B3 done 2026-11-30: blind extraction matched the corpus key on all 50 values; nda-02 "Effective Date" defined; expected-outcome table per NDA and profile, scoring rules 1–5 (primary topic, silent clause, B2 fallback, settled values, no tool call = no score) in `phase0/g1-nda/corpus/README.md`; B1 (each pilot case twice, flip rate; 120 pilot runs), B4 (`documentChars` vs source length, table) and the corrected App Insights rules (no sampling) in `phase0/g1-nda/README.md`. NFR-02 forbidden-pattern check: 0 hits. |

## Next action (exact)

0. **Spike header-hash change:** live in `ab23e2aaec` (19:01Z); re-run done, see item 4.
1. **Accelerator findings (done 2026-11-28):** apply `phase0/accelerator-findings.md` Part A before every run; Part B (B1–B4) ACCEPTED by the owner 2026-11-30, binding for 022 and 023. New findings from acclerator-r1 (session `local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) go into that file.
2. **Task 020 ✅ (2026-11-30)** — demo load check PASSED for G1-a, G1-c, G5, G2-Q1 and Cowork on `fe9df633b4` (session ran it in the browser pane as demo; owner clicked each OAuth card). Results: `phase0/g1-nda/packages/UPLOAD.md` "Load check results". Notes for later: G2-Q1 still does not name its marker skill (023); Cowork named only skill (a) with plugins a–c added (022 picks the skill per run). Demo result sent to coordination.
3. **Task 025 🔄** — plugin `spaarke-legal-pat-cowork-test` (app id `55352aad-2e90-41b5-a571-1d0e783ed9fc`, v1.0.0) built under `phase0/patents/package/` (zip gitignored); R4 row recorded PLANNED by coordination (row PAT-cw, `3314d3c510`); the owner may now upload via admin center Tools > Registry (never Cowork first) and runs SP-1-A (owner), SP-2-B (demo), controls C1–C3 (`phase0/patents/README.md` "Spike package").
4. **Task 021 ✅ (closed 2026-11-30, owner "Yes, close 021")** — value-hash re-run on `ab23e2aaec` done: run key = `X-Microsoft-AI-ConversationId` (per chat), agent = `X-Microsoft-AI-AgentId` (per agent); Recommendation for Phase 1 written (`phase0/g3/README.md`). New A7 finding: only 4 of 16 sends reached the BFF, Copilot answered the rest from earlier results; task 022 must count a scored step with no server `tools/call` line as a no-call. Fail-closed accepted on the production-host tests (owner).
5. **Task 022 🔄 next action (exact):** owner chose 2026-11-30 "You, in the pane": the session runs the pilot in the browser pane. Before the first run the owner must (i) clear Copilot saved memories and custom instructions for owner and demo (A1; G3 showed Copilot answering from earlier results), (ii) leave only Cowork skill (a) on, and (iii) accept per-account blocks (all A runs of a cell as owner, then the pane switched to demo for the B runs) instead of the 10-minute alternation. Then switch on only the first variant under test for both users (run isolation, kit "Run isolation"); apply Part A first (A1 clean slate per tester, A2 new chat per run, A3 pin model/effort in Cowork). Then run the pilot P1–P5 x A/B x 2 for one variant and surface at a time, query the spike lines per run, score with `corpus/README.md` "Expected outcome per NDA", and stop any variant below 90%.

## Open items outside the task list

- **G8 removal CONFIRMED 2026-11-30** (coordination): Registry search "legal-g8" returns 0 of 463; all G8 rows are Removed (X7–X12). NDA runs are clear of G8.
- **PR #3213** (playbook-architecture docs + ADR-039 amendment, branch `docs/playbook-architecture`, worktree `C:\code_files\spaarke-wt-docs-playbook-architecture`): waiting on CI and the owner's merge; afterwards remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- **Owner:** Spaarke AI tenant removal (coordination runbook E1/E2).
- **design.md** (owner's document): lacks a `<hot-path-declaration>` block; §3.14/§12 D-A18 (7) and §3.15 stale.
- **Still open, not Phase 0 blockers:** D-A12, D-A13 (Microsoft-first: coordination proposed Microsoft-first plus a check-and-apply exception; on 2026-11-30 the owner chose the **full Word review edition** for the accelerator (its `<practice>-review-word` skill with its own Office.js applier, accelerator commit `6de4209d62`), so the accelerator no longer assumes Microsoft-first in Word. If Phase 1 needs Word redlines, reuse that skill. D-A13 itself is still the owner's call), D-A1, D-A7 (at task 030), D-A5, the R1 change.

## Decided (do not re-open)

- Run path = action model; node engine frozen; playbooks as a concept live. `sprk_playbookrun` is the one AI-run record (`PlaybookRunRecordStore`).
- OD-2: patent attorney first; NDA is a function. Phase 0 runs in this folder.
- Full log: design.md §12 and `notes/decisions.md`.
