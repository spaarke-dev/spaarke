# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-13 (task 041 done: dev build 83 = d05d1c3e10)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 043 🔄 Golden sets for two profiles, ratchet probes, document checks (tasks/043-golden-sets-and-probes*.poml). Started 2026-12-15 (owner "Start 043"). STANDARD; 9.5 gates mandatory (testing tags). |
| **Step** | Task 042: page on DEV and loads in Matter Management; plugin 1.4.0 built and handed to the owner, R4 row recorded (#4292). Open: owner decision on seeding the dev Firm-layer profile (now, or as 043's first step); owner uploads the plugin after #4292 merges. Dev baseline build 89 = `884d3aa147` (rollback 88 = `7ec14b022b`). |
| **Status** | 001, 002, 003, 010–014, 020, 021 ✅; 022, 023, 025 🔄 [wip] (portable parts built; rest waits for the shared runner); 030 ✅; 031 🔄 (built; live checks at 041/042); 032 ✅; 024, 033 🔲; 040 ✅ |
| **Next Action** | Waiting on owner decisions (asked 2026-12-15): (1) scope: run golden sets + ratchet probes now and leave doc checks (needs 024, engines undelivered) and Run Review (needs 025 export delivery, shared runner) open; (2) two attorney profiles = owner account with two Person-layer versions vs a second test user; (3) test documents = owner uploads the synthetic corpus docx (src/accelerators/practices/*/evals/corpus) to one dev test matter vs a script; (4) ratchet lock probe needs a firm v2 with some locked positions. Findings: no dev golden runner exists; az CLI token for api://1e40baad... carries scp user_impersonation (passes the MCP A10 rule); review = spaarke_review_agreement(practice, side, documentId, idempotencyKey) at /mcp/legal-operations, needs a sprk_document the caller can read. Local: accelerator build suite 174 OK; golden 18 OK. |

### Task 030 state
- Built: 1e620e0434. First-review fixes: 4c2de74c33 (merged 9da9bade70). Both Opus passes (auth-relevant, so two) found no auth or ratchet hole.
- Second-pass fixes b050e7060f: exact own-row version-fault kinds; `versionnumber` read first, then `Entity.RowVersion`. **Confirm on the first live second write after deploy.** AgentProfile filter 280/280.
- Documented known limits: a matter layer is ratchet-checked against firm only (role still applies at run time); import port has no catalogue (unknown ids stored, side applied to every topic); other attorneys see a matter edit within the 90 s cache.
- Open for 031 / ADR-028: who may write Firm and Role layers and who sets the role link.

### Blocked tasks (owner 2026-12-10: wait for the shared runner, consolidation task 063)
- **022** key-term compare: facade 865236b573 + cell rows c3de25421f built. Waits: job start, run plumbing, MCP start call.
- **023** obligations: facade 592d476334 + review fixes 27fafd6a03 (intake accepted both). Waits: extract/confirm tools, proposal storage, gated create.
- **025** Word playbook export: mapper and staging gate 6e284c302c + review fixes ac96b886f5. Waits: start method, completion (store docx, complete the run), file delivery. Topic titles: the BFF has no catalogue; titles come from a lookup or the id slug. Embedding `topics.yaml` is an open choice.

### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done; nothing under `Services/Intake/**` before intake's Phase 1 closes. Intake-approved facade changes still need the owner's merge go.
- **Master merged 2026-12-10 (92a921e35c, consolidation #4074).** Review rows serialise and read through `RunInputContext`. Our golden utterances are GU-158..161. Consolidation's schema test renamed `TheSolutionSchema_HasTheAgreedColumns` (Entity.xml specialist-column assertion dropped, agreed with them). Tell consolidation before adding any field to sprk_inputcontextjson.
- **Consolidation's task 031 PR** (after #4074; number to come): `GetOwnedRunAsync`, `GetOwnedRunLinkAsync` and `GetOwnedCodedRunAsync` take a `ClaimsPrincipal caller` instead of the oid string. On that master merge, update the 7 calls in `EngineNodeRunStoreTests`. Our review reads (`GetOwnedReviewRunAsync`, route-code and conversation finders) are untouched and stay starter-only.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Full-suite noise.** Failures in unrelated web-host classes during full unit runs pass in isolation (machine load).
- **#1576 guard.** Keep `"isdisabled"` a string literal in `PlaybookRunRecordStore.ReviewRunQuery`.

---

## Waiting on

| From | What | Since |
|---|---|---|
| consolidation-r1 (`local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`) | PR #4074 on master; notice when task 063 (shared runner) is done | 2026-12-10 |
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | check_quote parity (Python side #4051 merged) | 2026-12-10 |
| Owner | Task 040 remainder: the four Binding rows (`-Item Consumer`) after 041 puts our BFF on DEV; the Action rows for 021–023 are live (pass 2, 2026-12-11) | 2026-12-11 |
| Triage task | #3950 fix PR #4049 (re-run after #4050); left to the daily triage run | 2026-12-10 |

## Open owner questions

- None blocking. (#4049: left for triage unless the owner says otherwise.)

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Decisions**: `notes/decisions.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
