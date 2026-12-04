# Spaarke AI projects: where each stands and what it does next (2026-12-04)

> **Why:** the owner asked how to use and continue accelerator-r1, mcp-r1, mcp-r2, intake-pipeline-r1 and specialist-legal-agents-r1, given that most are complete or nearly complete, under the platform rules recorded the same day (`docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md`, PR #3665; `notes/decisions.md` 2026-12-04).
> **Evidence:** each project's `current-task.md` and `tasks/TASK-INDEX.md` read on 2026-12-04 (mcp-r1 from origin/master); the four-part review in `notes/ai-component-assessment-2026-12-04/`. Owner approval of this plan is pending.

## 1. Where each project stands

| Project | Tasks | State | Open owner items |
|---|---|---|---|
| **spaarkeai-mcp-bff-api-r1** (mcp-r1) | 58 done, 1 in progress, 1 open | **Complete**; 090 wrap-up done 2026-12-02; worktree removed. Owner (2026-12-01): fix #3240 and #3261 before archive, don't defer | Deleting its spike and merged branches (unanswered). #3240, #3261 and #3509 are closed |
| **spaarkeai-mcp-bff-api-r2** (mcp-r2) | 39 done, 2 in progress, 2 blocked, 8 open | Phases 0–3 on master and dev. 041 routing eval in progress; 042 latency, 043 dev E2E, 012, #3206 and 090 left | Merge go for PR #3649; runs A/B covered by C; re-run setup |
| **spaarke-intake-pipeline-r1** (intake-r1) | 31 done, 2 in progress, 11 open | Phase 1. NDA harness merged; **Front Door door switched on on dev 2026-12-04 15:46Z**. Task 022 (Console submit) is stopped on an ADR-034 question. Copilot door (FR-21) is Phase 2, not started | 022 escalation (copy a chat upload into SPE?); dev e2e steps; approval policies |
| **spaarke-legal-ai-accelerator-r1** | no task index (lane-driven) | Draft PR #2528 unmerged. Cowork skills v0.2 renamed (#3592). Word probe WP-7 waiting on owner runs; Word edition decided (full review). Skills call no Spaarke service | WP-7 runs; app-id scheme; turning off old-name skills in Cowork |
| **specialist-legal-agents-r1** | Phase 0, 20 tasks | G1 decided (c), pilot stopped. G3 done. 023, 024, 025, 030, 031, 090 left | ND scoring, nda-04 term (both moot unless G1 resumes) |
| *spaarke-legal-ai-accelerator-claude-r2* | — | Design notes only (2026-11-07/09); not started | Decided 2026-12-04: stays a separate project (D7 standalone edition) |

## 2. Role of each project under the platform model

| Layer (platform model §1) | Owner going forward |
|---|---|
| Copilot surface: the MCP host, the one Spaarke plugin, MCP visuals, tool descriptions and routing | **mcp-r2**, then its successor. Every project that adds a tool or skill brings it to this owner |
| NDA review service and the automated door (email, Front Door, Console submit) | **intake-r1** (D1) |
| Specialist agents: positions, the layered profile (firm → role → person → matter), role skills | **specialist-legal-agents-r1** |
| Cowork and Word packaging, legal content (playbook formats, standards text), Word add-in review | **accelerator-r1**; its skills become thin clients of the server capability (platform model §5) |
| Below-the-line consolidation: #3650–#3664, node-engine retirement, D6 (similar documents, party data, record sync) | **Not owned today.** Recommended: a new project, `spaarke-ai-platform-consolidation-r1` (§4) |

## 3. Plan

### Wave A — finish what is in flight (now)

| Project | Work | Done when |
|---|---|---|
| mcp-r1 | Nothing left to build (#3240, #3261, #3509 closed). Owner decides the spike-branch deletion; archive the session | Session archived |
| mcp-r2 | 041 routing re-run, 042, 043, 012, #3206, then 090 | 090 done; the Copilot surface handed to its successor with an owner list |
| intake-r1 | Phase 1: Front Door e2e on dev, the 022 decision, 018 and 008, then Phase 1 close | Phase 1 tasks ✅ |
| accelerator-r1 | WP-7; decide PR #2528 (merge the packaging that stays, close the rest) | WP-7 recorded; #2528 merged or closed |
| specialist-legal-agents-r1 | Close Phase 0: the G1 verdict section, 030 (go/no-go), 023 re-scoped to "Copilot routes to the right role skill in the one plugin", 024, 025, 031 (spike off dev), 090 | `phase0/G1-decision.md` written; spike removed from dev |

### Wave B — the shared layer (after Wave A, overlapping where files don't collide)

The consolidation project, user-visible fixes first and nothing switched off before its replacement is proven:
1. **User-visible defects:** #3650 (dead Console endpoint), #3651 (Send to Index), #3655 (records-index writers), #3658 (cancel), #3615 (failure reason), #3662 (deployment guide).
2. **Guards:** ArchTest ratchets: no new node-engine caller (#3663) and facades-only for MCP and Assistant (#3664).
3. **Run record:** System and scheduled runs write `sprk_playbookrun` (#3660), which D3 needs.
4. **D6:** a similar-documents caller seam, party data on the files index, record sync on and filled (#3656, #3657).
5. **Node-engine retirement**, caller by caller behind parity tests, profile on upload last (#3663). Binding runs take arguments first, so `spaarke_run_playbook` can move.
6. **Convergence pairs** (#3664): search, record lookup, briefing; the NDA standard (D2).

### Wave C — specialist agents on the shared layer

| Project | Work |
|---|---|
| intake-r1 Phase 2 | Server-resolved positions as an input to the edit plan (with explicit "on behalf of"); the FR-21 Copilot submit tool (reviewed by the Copilot-surface owner); the `sprk_playbookrun` row (D3); D5 retrieval after the ADR-028 review |
| specialist-legal-agents-r1 Phase 1 | Re-plan with the platform model: the positions reader and override schema, the layered profile, role skills in the one plugin, personal agents as data |
| accelerator-r1 (or its successor) | Re-point the Cowork and Word review skills at the server capability |

## 4. Recommendation and decisions needed

1. **Start a consolidation project** rather than spreading Wave B across five projects. The defects cross mcp, intake, profiling and search code, and none of the current projects owns that layer. The alternative the owner raised is to fold the node-engine work into specialist-legal-agents-r1; that turns a product project into a platform one and delays Phase 1.
2. **Name the Copilot-surface owner after mcp-r2's 090** (an r3, or the consolidation project).
3. **accelerator-claude-r2:** decided 2026-12-04, it stays a separate project (owner "Keep it separate"), inside the D7 standalone edition.
4. **Archive mcp-r1's session** (its issues are closed) and decide whether its spike branch is deleted.
