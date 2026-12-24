# Task Index — specialist-legal-agents-contracts-r2 (Phase 1)

> **Project**: Specialist Legal Agents — Contracts (r2), Phase 1 of the program
> **Created**: 2026-12-06 (task-create, project-pipeline Step 3)
> **Total tasks**: 24 (18 build tasks + 5 deploy/verify tasks + 1 wrap-up)
> **Status tokens** (task-create Step 5): 🔲 `[open]` · 🔄 `[wip]` · ✅ `[done]` · ⚠️ `[escalated]` · 🟡 `[blocked]` · 🚫 `[cancelled]` · ⏸️ `[deferred]`. The bracketed token is mandatory in every status cell (FAILURE-MODES G-16). After any status change run `pwsh scripts/check-task-status-drift.ps1`.

## Task Registry

| ID | Title | Phase | Status | Dependencies | Parallel | Model / effort | Rigor |
|-----|-------|-------|--------|--------------|----------|----------------|-------|
| 001 | Positions schema, validator and seed lint | 1 | ✅ [done] | none | W1 | sonnet / high | FULL |
| 002 | Dataverse schema: profile tables, run columns, agreement types | 1 | ✅ [done] | none | W1 | sonnet / high | STANDARD |
| 003 | Profile layer compiler with the escalate-only ratchet | 1 | ✅ [done] | none | W1 | opus / high | FULL |
| 010 | IAgreementAi additive extension: type, side, positions, outcomes, tier | 2 | ✅ [done] | 001, 003 | W2a | opus / high | FULL |
| 011 | Caller profile resolution (fail-closed) and per-caller MCP narrowing | 2 | ✅ [done] | 002, 003 | W2a | sonnet / xhigh | FULL |
| 013 | Ratchet input to RiskTierResolver; grounding trim and caller-Read loading | 2 | ✅ [done] | 003 | W2a | opus / high | FULL |
| 014 | Engine-job operations markup, library-grid, export-playbook (both sides) | 2 | ✅ [done] | none (intake-r1 agreement) | W2a | sonnet / high | FULL |
| 012 | Run record, review id, route code and header hashes | 2 | ✅ [done] | 002, 011 | W2b | opus / high | FULL |
| 020 | General contract review with SIDE_MISMATCH (start-then-status) | 3 | ✅ [done] | 002, 010, 011, 012, 013, 014 | W3a | sonnet / xhigh | FULL |
| 021 | Redline summary through the markup operation (start-then-status) | 3 | ✅ [done] | 010, 012, 014, 020 | W3b | sonnet / xhigh | FULL |
| 022 | Key-term compare across agreements (part A facade built 865236b573; rest blocked: owner 2026-12-10, runs as a workflow on consolidation task 063) | 3 | 🔄 [wip] portable parts built; rest waits for the shared runner (owner 2026-12-10) — | 012, 014, 020; consolidation 063 | W3b | sonnet / high | FULL |
| 023 | Obligations and deadlines into events after confirmation (portable part may proceed: Action, facade, quote check; the extract/confirm tools wait: owner 2026-12-10) | 3 | 🔄 [wip] portable parts built; rest waits for the shared runner (owner 2026-12-10) — | 012, 013, 020; consolidation 063 | W3b | sonnet / xhigh | FULL |
| 024 | Document checks: doc-checks operation and wiring | 3 | 🔲 [open] | 014, 020 (+ accelerator engines) | W3b | sonnet / high | FULL |
| 025 | Four-column Word playbook export (portable part proceeds: profile-to-playbook mapper and validation; start, completion, tool and file delivery wait: owner 2026-12-10) | 3 | 🔄 [wip] portable parts built; rest waits for the shared runner (owner 2026-12-10) — | 011, 014; consolidation 063 | W3b | sonnet / high | FULL |
| 030 | Profile endpoints: view, edit person/matter layers, rollback, import | 4 | ✅ [done] 2026-12-10 (1e620e0434 + review fixes 4c2de74c33, b050e7060f; two Opus passes, no auth hole) | 003, 011, 012 | W4 | sonnet / xhigh | FULL |
| 032 | Contracts area agent in the plugin, plus package gates | 4 | ✅ [done] 2026-12-10 (1186d86092 … d34bf85f54; Opus review + consolidation-r1 plugin review APPROVED); starters for 022–025 when their tools land; tenant checks at 042 | 020–025 | W4 | sonnet / high | FULL |
| 031 | Profile Code Page | 4 | 🔄 [in-progress] built and reviewed 2026-12-10 (cb21b60d88, 6f547f5556); SSO load and end-to-end checks wait for the 041 BFF deploy and the 042 page deploy | 030 | W4b | sonnet / high | FULL |
| 033 | Routing eval: three hard rules plus the call rate | 4 | ✅ [done] 2026-12-10 — scripts/legal-agents/Invoke-RoutingEval.ps1, 97 Pester tests; -Live first runs at 044 | 012, 032 | W4b | sonnet / high | STANDARD |
| 040 | Dataverse deploy to DEV: tables, columns, rows, Actions | 5 | ✅ [done] 2026-12-13: Binding rows on DEV | 002, 010, 021, 022, 023 | alone (owner go) | sonnet / high | STANDARD |
| 041 | BFF and engine-job dev deploy through uac-r2 | 5 | ✅ [done] 2026-12-13: dev build 83 = d05d1c3e10, GATE PASS (engine image waits for the master merge) | 020–025, 030, 040; umbrella 031 | alone (owner per-SHA go) | sonnet / high | STANDARD |
| 042 | Profile Code Page deploy and plugin package | 5 | ✅ [done] 2026-12-15 (page on DEV and loads in-app; firm profile seeded and shown; plugin 1.4.0 to owner, R4 #4292) | 031, 032, 041 | alone (owner go) | sonnet / high | STANDARD |
| 043 | Golden sets for two profiles, ratchet probes, document checks | 5 | 🔲 [open] | 040, 041, 042 | alone | sonnet / high | STANDARD |
| 044 | G6 re-run with Legal for Cowork off | 5 | 🔲 [open] | 043 | alone (owner tenant step) | sonnet / high | STANDARD |
| 090 | Project wrap-up | Wrap-up | 🔲 [open] | all | alone | sonnet / high | MINIMAL |

## Parallel Execution Groups

| Group | Tasks | Prerequisite | Files touched | goal-eligible | goal-condition |
|---|---|---|---|---|---|
| W1 | 001, 002, 003 | none | scripts/legal-agents + accelerator schema (001); solution XML (002); Services/Ai/AgentProfiles (003) | yes | all three POMLs completed; `dotnet build` green; 001 and 003 tests pass |
| W2a | 010, 011, 013, 014 | W1 done; intake-r1 agreement for 010 and 014 | PublicContracts agreement files; AgentProfiles store + McpToolCatalog; Gate; intake engine contract + job | no | — (external reviews) |
| W2b | 012 | 011 | PlaybookRuns | no | — |
| W3a | 020 | W2 done, incl. 014 (review-segment) | first MCP agreement tool | no | — |
| W3b | 021, 022, 023, 024, 025 | 020 | one tool and one Action each; one-line additive catalogue registration each | no | — (024 waits on accelerator engines) |
| W4 | 030, 032 | W3 done | endpoints; plugin folder | no | — |
| W4b | 031, 033 | 030; 032 | code page; eval script | no | — |
| Deploy | 040 → 041 → 042 → 043 → 044 | owner gates | live | no | — |

**Critical path:** 001 → 010 → 014 → 020 → 021 → 040 → 041 → 043 → 044 → 090.

## Gates and external conditions

- **Merge gate:** no BFF code from this project merges to master before umbrella task 031 is done.
- **Shared-change notice before merge** (owner rule 2026-12-06, project `CLAUDE.md` §2): tasks 001, 002, 010–014, 020–025 and 032 send a notice to consolidation and the consumers, and wait for the affected owners' replies.
- **Reviews before merge:**
  - intake-r1 reviews 010, 014, 023 and 024 (engine side);
  - mcp-r2's successor reviews 011, 012, 020–025 (MCP) and 032.
- **Owner steps** (the task stops and asks; it never performs or simulates them):
  - 040: DEV writes;
  - 041: the per-SHA deploy go, run through uac-r2;
  - 042: tenant upload or toggle, after the R4 row goes to consolidation;
  - 043: test-profile rows and the Word Run Review check;
  - 044: the Legal for Cowork toggle.
- **Content from acclerator-r1:**
  - 024 needs the document-check engines on master;
  - 043 wants more golden cases per type.

## High-risk items

- **010:** the shared facade; NDA byte-identity.
- **003, 013:** the ratchet and the single gate (security).
- **012:** the fail-closed run row.
- **014:** the three-place engine allowlist, owned by intake.
