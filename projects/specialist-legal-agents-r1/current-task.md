# Current Task State — specialist-legal-agents-r1 (umbrella), Phase 0

> **Last Updated**: 2026-11-28 (tasks 021 and 025 prepared and waiting on the owner; accelerator findings applied in `phase0/accelerator-findings.md`)
> **Worktree**: `C:\code_files\spaarke-wt-specialist-legal-agents-r1` · **Branch**: `work/specialist-legal-agents-r1` · **Board**: Issue #3002 under Epic #421
> **Recovery**: read this file, then `CLAUDE.md` (binding rules, §4 coordination, §6 gotchas), then `tasks/TASK-INDEX.md`. History is in git log and `notes/decisions.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Phase** | Phase 0 in execution. 001–015 ✅; 020, 021, 025 🔄; 022–024, 026, 030, 031, 090 🔲 |
| **Dev BFF** | `fe9df633b4` = master `94bf49ddc8` (#3389) + spike tip `53b985ca11` + mcp-r2 probe (uac-r2, LIVE 2026-11-30 ~14:35Z; gate PASSED 15:10Z; rollback `7efc3135dc`). tools/list = 10 per uac-r2, spike + probe tools included (spike_get_profile, spike_review_nda, spike_review_agreement, spike_review_legal_hold, SpaarkeMCP_spike_return_file). **`Mcp__OriginCheck__Mode=Enforce` since this deploy:** an MCP call with no Origin header passes, one with any Origin header gets 403. A Copilot or Cowork run refused with 403 is an Origin-check result to record and report to uac-r2, not a spike failure. Previous: `7efc3135dc` (LIVE 13:39Z, gate PASSED 14:12Z). Spike branch `spike/specialist-agents-phase0` tip `53b985ca11` (= 9b920f6481 + master 94bf49ddc8; live in `fe9df633b4`) (worktree `C:\wt-sla-spike`). Any dev deploy from master removes the spike tools: merge master into the spike branch, check `git patch-id` equals the reviewed spike (48c5630a3f…; if a csproj context conflict changes it, compare the patch-id excluding the csproj, 0a30209559…, and the csproj +/- lines), send uac-r2 the tip; the owner gives the per-SHA go in uac-r2's session |
| **Uncommitted** | none at checkpoint (last commit `458ad23e23`) |
| **In flight** | none. Accelerator findings applied: `phase0/accelerator-findings.md` (Part A binding run prep; Part B scoring proposals wait for the owner before task 022) |

. **IN PROGRESS 2026-11-30 (owner go "Yes, add the hash"):** spike change in `C:wt-sla-spike` (branch `spike/specialist-agents-phase0`, tip `53b985ca11`, clean): in `Spike/SpikeToolCall.cs` `LogHeaderNames`, also log a short salted hash (HMAC-SHA256, per-process random salt generated at startup, never logged; first 12 hex chars; "absent" when missing) of the VALUES of `X-Microsoft-AI-ConversationId` and `X-Microsoft-AI-AgentId` only, so G3 can tell same-chat vs new-chat and g1a vs g1b. Keep the "request header names" prefix (tests at `tests/integration/auth/Mcp/Spike/SpikeProfileToolsTests.cs:365,394` and `SpikeRoutingStubToolsTests.cs:165`). Add tests (same value → same hash, different → different, absent → "absent", raw value never in the log). Build + spike tests (106 + new), commit, push, then send uac-r2 the tip AND the diff: this is a spike CODE change, so the patch-id changes and uac-r2 needs an access review before the owner names a SHA. Then re-run G3-1/G3-2/G3-3/G3-4 in the browser pane (owner signed in) and fill the G3 "Answers" + "Recommendation for Phase 1", close 021.
1. **Accelerator findings (done 2026-11-28):** apply `phase0/accelerator-findings.md` Part A before every run; ask the owner to decide Part B (B1–B4) before the first task 022 run. New findings from acclerator-r1 (session `local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) go into that file.
2. **Task 020 ✅ (2026-11-30)** — demo load check PASSED for G1-a, G1-c, G5, G2-Q1 and Cowork on `fe9df633b4` (session ran it in the browser pane as demo; owner clicked each OAuth card). Results: `phase0/g1-nda/packages/UPLOAD.md` "Load check results". Notes for later: G2-Q1 still does not name its marker skill (023); Cowork named only skill (a) with plugins a–c added (022 picks the skill per run). Demo result sent to coordination.
3. **Task 025 🔄** — plugin `spaarke-legal-pat-cowork-test` (app id `55352aad-2e90-41b5-a571-1d0e783ed9fc`, v1.0.0) built under `phase0/patents/package/` (zip gitignored); R4 row recorded PLANNED by coordination (row PAT-cw, `3314d3c510`); the owner may now upload via admin center Tools > Registry (never Cowork first) and runs SP-1-A (owner), SP-2-B (demo), controls C1–C3 (`phase0/patents/README.md` "Spike package").
4. **Task 021 🔄** — all required rows PASSED 2026-11-30 (session in the browser pane: G3-5 as demo, G3-1..G3-4 and G3-6 as owner; G3-7/8 optional, not run). Every call returned the caller's own profile, 1–9 ms. Header findings: `X-Microsoft-AI-ConversationId` on every surface (run-key candidate); `X-Microsoft-AI-AgentId` only on agent calls (agent vs no-agent known). Open: whether the values are per-chat / per-agent needs a salted-hash log line in the spike (spike change + redeploy via uac-r2, owner's call). Then write "Recommendation for Phase 1" and close 021.
5. **Task 022** waits on the owner removing the G8 artifacts (due 2026-11-30) and the Part B (B1–B4) decisions; 020 is done.

## Open items outside the task list

- **Owner, by 2026-11-30 (admin center):** remove G8-a agent + 2 skills, G8-p2 `802fd9cc`, G8-p2-sl `d38f8df8`, G8-p2-org-learn `0421c980`, G8-p2-dd `cb5afd1c`; then tell COPILOT-PLATFORM-COORDINATION to close the rows. Precedes task 022.
- **PR #3213** (playbook-architecture docs + ADR-039 amendment, branch `docs/playbook-architecture`, worktree `C:\code_files\spaarke-wt-docs-playbook-architecture`): waiting on CI and the owner's merge; afterwards remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`.
- **Owner:** Spaarke AI tenant removal (coordination runbook E1/E2).
- **design.md** (owner's document): lacks a `<hot-path-declaration>` block; §3.14/§12 D-A18 (7) and §3.15 stale.
- **Still open, not Phase 0 blockers:** D-A12, D-A13 (Microsoft-first), D-A1, D-A7 (at task 030), D-A5, the R1 change.

## Decided (do not re-open)

- Run path = action model; node engine frozen; playbooks as a concept live. `sprk_playbookrun` is the one AI-run record (`PlaybookRunRecordStore`).
- OD-2: patent attorney first; NDA is a function. Phase 0 runs in this folder.
- Full log: design.md §12 and `notes/decisions.md`.
