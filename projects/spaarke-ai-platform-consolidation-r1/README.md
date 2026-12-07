# Spaarke AI Platform Consolidation R1 (`spaarke-ai-platform-consolidation-r1`)

> **Portfolio**: [Project #2 · Issue #3667](https://github.com/spaarke-dev/spaarke/issues/3667) under [Epic #421](https://github.com/spaarke-dev/spaarke/issues/421) `[Epic]: SPAARKE AI AND AUTOMATION` · [Board #2](https://github.com/users/spaarke-dev/projects/2)
> **Status**: Spec written ([`spec.md`](spec.md), 2026-12-07), awaiting owner review before `/project-pipeline`. **Start**: 2026-12-04
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` · **Label**: `spaarke-ai-platform-consolidation-r1`

The shared Spaarke AI layer below the orchestrators. The owner's rule (2026-12-04) is one AI platform with several orchestrators: Copilot, the Spaarke engine and the Assistant. Below them there is one set of components. This project reconciles the duplicates the 2026-12-04 review found without breaking anything, and fixes the defects in that layer.

| Document | What it is |
|---|---|
| [design.md](design.md) | Scope, the engine evaluation and recommendation, sequencing, risks, placement and §11 answers |
| [spec.md](spec.md) | The AI implementation spec: 29 FRs by phase, ADR constraints and tensions, owner clarifications |
| [current-task.md](current-task.md) | Where the project stands and what happens next |

**In scope**: the `ai-platform-consolidation` issues #3650–#3664 and #3615, decision D6, the convergence pairs in #3664, the D7 shared-source checks 1–4 (owner, 2026-12-04; design Phase 2b), and PR #3213 (to merge with PR #3665).
**Second role** (owner, confirmed 2026-12-04): cross-project AI coordination. The tenant inventory, rules R1–R8, R4 rows and the coordination map move here from `projects/copilot-platform-coordination/` (design §10). Until that move merges, R4 rows still go to the copilot-platform-coordination session.
**Not in scope**: product work owned by mcp-r2 (MCP host, plugin), intake-pipeline-r1 (NDA harness, doors), specialist-legal-agents-r1 (profiles, agents) and accelerator-r1 (Cowork and Word packaging). See design §1.

**Origin**: `projects/specialist-legal-agents-r1/notes/ai-platform-plan-2026-12-04.md`, Wave B; the four-part review in `projects/specialist-legal-agents-r1/notes/ai-component-assessment-2026-12-04/` (both on branch `work/specialist-legal-agents-r1`).
