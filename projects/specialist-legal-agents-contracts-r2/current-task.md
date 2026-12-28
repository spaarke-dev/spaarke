# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-28 (PR #4397 on master; 043 waits for the engine image switch)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 043 🔄 Golden sets for two profiles, ratchet probes, document checks (`tasks/043-*.poml`). STANDARD; Step 9.5 gates mandatory (testing tags). |
| **Step** | Ratchet probes done (0 escapes). Golden sets not run: every review on dev returns `contract.engine_disabled`. |
| **Status** | 001, 002, 003, 010–014, 020, 021, 030, 032, 033, 040–042 ✅; 022, 023, 025 🔄 (portable parts built; rest waits for the shared runner); 031 🔄 (built, page on dev; full end-to-end checks not done); 043 🔄; 024, 044, 090 🔲 |
| **Next Action** | Wait for the release coordinator's LIVE notice for the engine image. Then, in order: (1) the owner's separate go for `ContractAgents__EngineOperations__Enabled=true` on dev; (2) rerun `scripts/specialist-legal-agents/Invoke-ContractsGoldenDev.ps1 -Apply`; (3) the "which document" end-to-end check (mcp-r2 N2); (4) update `notes/verification.md`; (5) Step 9.5 on the new scripts. |

### Engine image switch (owner approved 2026-12-24)
- The release coordinator does it, not us. It waits for intake-pipeline-r1 to report that the owner's Front Door NDA test passed, and for no engine run in flight.
- Job `spaarke-intake-job-dev`. Now, and the rollback: `sha256:81b77e8ec6943f2dd352b1ce590fe67890d8d13d893d451d840df2db248822f5`. New: `sha256:f2e7beffb2eca63a7689f370429652891b2f840d94de336fee2a3f009688219f`.

### Blocked tasks (owner 2026-12-10: wait for the shared runner, consolidation task 063; still open on 2026-12-28)
- **022** key-term compare: facade 865236b573 + cell rows c3de25421f built. Waits: job start, run plumbing, MCP start call.
- **023** obligations: facade 592d476334 + review fixes 27fafd6a03 (intake accepted both). Waits: extract/confirm tools, proposal storage, gated create.
- **025** Word playbook export: mapper and staging gate 6e284c302c + review fixes ac96b886f5. Waits: start method, completion (store docx, complete the run), file delivery. Topic titles: the BFF has no catalogue; titles come from a lookup or the id slug. Embedding `topics.yaml` is an open choice.
- Document checks in 043 wait for 024; Word Run Review waits for 025.

### Next plugin version (owner decides and uploads)
- Name it "Spaarke"; scope "never draft contract text" to contract review; add instructions for a plain list request and for Word agreements first. Measure routing before the agent becomes the general one. Decision row: 2026-12-23.

### Critical Context
- **Owner gates.** Every DEV Dataverse write needs the owner's go. Deploys go only through the release coordinator.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Consolidation.** Tell them before adding any field to `sprk_inputcontextjson`.
- **#1576 guard.** Keep `"isdisabled"` a string literal in `PlaybookRunRecordStore.ReviewRunQuery`.
- **Task 030, still to confirm on a live second profile write:** exact own-row version-fault kinds (b050e7060f). Known limits: a matter layer is ratchet-checked against firm only (role still applies at run time); the import port has no catalogue; other attorneys see a matter edit within the 90 s cache.
- **Open for ADR-028:** who may write Firm and Role layers, and who sets the role link.

---

## Waiting on

| From | What | Since |
|---|---|---|
| intake-pipeline-r1, then the release coordinator | NDA test result, then the engine image switch | 2026-12-24 |
| consolidation-r1 | Task 063 (shared runner); 063c waits for intake's "Phase 1 closed" | 2026-12-10 |
| Owner | The review switch on dev, after the image is live | — |

## Open owner questions

- None now.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Decisions**: `notes/decisions.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
