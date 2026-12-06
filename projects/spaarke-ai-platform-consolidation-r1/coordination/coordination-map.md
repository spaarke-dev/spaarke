# Coordination map — who owns what in Microsoft 365 Copilot

> Kept by copilot-platform-coordination. Last updated 2026-11-23. Peer messages are information, not owner approval.
> **Stale as of 2026-12-04:** this project was folded into spaarke-ai-platform-consolidation-r1. Current ownership and corrections: `handover-2026-12-04.md` §6.

| Project | Session | Owns (Copilot) | Inventory rows | Status / next Copilot milestone |
|---|---|---|---|---|
| spaarkeai-mcp-bff-api-r1 | `mcp-r1` | The BFF MCP server (`/mcp/{area}`), its **single** tenant registration ("Spaarke MCP"), the OAuth registration and Entra client, the plugin package (task 040), the `spaarke-decisions` skill and widgets | C1, C2, A1, A2 | Phase 0 T10 (skill naming a connector tool) still open; task 040 (package) decides R2. C2 removed after 040 |
| spaarke-legal-ai-accelerator-r1 | `acclerator-r1` | NDA, Legal Hold and Legal Review agents and skills; the four-tier package; T0/T1 practice content | D2, D3, D4, S1–S6, X1 | Renames skills to `spaarke-*` at next plugin build; owner W-tests pending. **2026-12-04 (specialist report, raised by mcp-r1):** its Cowork skills `spaarke-nda-review`, `spaarke-nda-library-review` and `spaarke-legal-hold-review` (draft PR #2528) review inside the skill and call no Spaarke service. The project was told about D1, D2 and PR #3665 on 2026-12-04. **Decision D7 (owner, 2026-12-04; platform model §5.1):** this is the sanctioned **standalone edition**, not a convergence target and not a thin client. Its five single-sourced items are tracked below |
| spaarke-legal-ai-accelerator-claude-r2 | live since 2026-12-04 (`local_ff40c702-3e3d-41b7-b026-ee92b12ffe8e`) | The Claude edition of the accelerator. Pre-design: notes from 2026-11-07/09; branch `work/spaarke-legal-ai-accelerator-claude-r2`; worktree `C:\code_files\spaarke-wt-spaarke-legal-ai-accelerator-claude-r2` | none | Added 2026-12-04 (specialist report, raised by mcp-r1). **Its position (received from the session 2026-12-04; `research.md` §9, commit `a49a5e7ab4`, not pushed yet):** v2, "connected mode", makes the `spaarke-legal` Claude plugin's review skills thin clients of the server capability. NDA review is intake's `IAgreementAi`, reached through intake's submit tool in the one Spaarke plugin (D1/D4). Skill names match the M365 manifest. The connector uses OAuth with the signed-in user's identity, never an AgentId header, and the server writes `sprk_playbookrun` (D3). v1, "email a zip", is the owner-scoped get-started kit with no Spaarke server, tenant or identity. It reviews in Claude's sandbox with r1's deterministic engines and the user's own profile file, and writes no Spaarke record. It is claimed as the offline variant under PR #3665 §5. There is no firm-floor claim (its "not verified by Spaarke" output label is superseded: D7 as amended puts no disclaimer on outputs), and the positions seed comes from the one NDA standard (D2, Mutual v1.2). specialist-legal-agents-r1 sees no conflict. **D7 (owner, 2026-12-04)** sanctions v1 as part of the standalone edition (recorded by r2 in `research.md` §9; latest commit `f79ca34080`, local, not pushed). **Owner 2026-12-04, "Keep it separate"** (relayed by specialist-legal-agents-r1; its `decisions.md`, `b4534306ba`): it stays a separate project, not folded into accelerator-r1. Its v1 kit stays under D7's single-source rules and checks D7-1 to D7-4. No tenant artifact, Dataverse row or BFF change. Any future one goes through R4, including any OAuth client or Entra registration that v2's connector needs |
| specialist-legal-agents-r1 (#3002) | setup session (`set-up-the-specialist-le`) | Persona (archetype) agents per practice area, T2/T3 runtime | none yet | Design phase (v0.5); D-A11 NDA ownership open. Its first tenant artifact goes through R4 |
| ai-m365-copilot-integration | none live | The April "Spaarke AI" declarative agent and bot | D1, A3 | Owner decision on D1 |
| customer-provisioning-orchestration-r1 | `provisioning-r1` | Per-customer "Spaarke AI" Copilot agent template and render (task 257, `publish-copilot-agent-template.yml`); customer IT uploads it in customer tenants | none in dev (confirmed 2026-11-23: neither D1 row is theirs) | Added 2026-11-23: a Copilot publisher for customer tenants only (customer IT uploads; test upload planned in the Dewey tenant). Agreed to send an R4 row before any dev-tenant upload |
| unknown | — | "Spaarke Dataverse MCP" Copilot Studio agent (one copy); "Copilot in Power Apps" drafts | D5, D6, D7 | Owner to name an owner |
| copilot-platform-coordination | this session | The inventory, the registration rules, the removal list, telling projects when a removal trigger passes | all (register only) | Owner approval of rules + removal list |

## Cross-project decisions this project tracks

| Decision | Owner of the decision | Depends on |
|---|---|---|
| Package shape: skills only vs package carries the one connector (R2) | mcp-r1 task 040, owner | mcp-r1 T10 |
| ~~D-A7: specialist NDA review client-side or server-side~~ Decided 2026-12-04, server-side (G1 variant c), extending intake's `IAgreementAi`; runs write `sprk_playbookrun` through `PlaybookRunRecordStore` | owner (specialist `phase0/G1-decision.md`) | consolidation #3660 writer |
| ~~D-A13: Microsoft Legal for Cowork for Spaarke users~~ Decided 2026-12-05: off (admin Block or group scope); the Word legal plugin stays on. Register §6 M1/M2; #3737 | owner (specialist `notes/legal-for-cowork-off-protocol.md`) | Spaarke general contract review and redline summary live in the tenant |
| Who owns the NDA agent in the tenant (one Spaarke NDA agent per tenant?) | owner (specialist-legal-agents-r1 D-A11) | accelerator R1 close |
| Whether "Spaarke AI" (D1) stays | owner | — |
| ~~Park accelerator-claude-r2, or fold it into accelerator-r1~~ Decided 2026-12-04: kept separate | owner | — |

## D7: what the standalone edition single-sources (owner, 2026-12-04)

The Legal AI Accelerator (accelerator-r1, and accelerator-claude-r2's v1 kit) is a sanctioned standalone edition covering **all four accelerator tiers** (owner "Yes, all tiers", 2026-12-04, relayed by acclerator-r1; §5.1 commit `b8d35d3b55`):
- an individual's base and advanced tiers: a zip and instructions, with a Cowork or Claude licence;
- a team without IT: shared Agent Builder agents;
- a team with IT: packaged agents an admin deploys.

None of the tiers uses a Spaarke server, and the review runs inside the skill. Uploads to the dev tenant still follow R1–R8 and need a register row first. It may own its orchestration, storage and packaging. It must not own a copy of these five things; source: `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §5.1, PR #3665, commit `ca14c5af89`. Firm floors are not enforced in this edition. That describes the edition; its outputs carry **no disclaimer**, only the accelerator's existing provenance line naming the playbook applied (owner amendment 2026-12-04, as relayed by acclerator-r1; §5.1 commit `64914bb264`).

| # | Single-sourced item | Status (2026-12-04) |
|---|---|---|
| 1 | The NDA standard (D2, Mutual v1.2), one file both editions build from | Check to build: consolidation-r1, Phase 2b (D7-1). Content: intake-r1 |
| 2 | The deterministic engines: `src/accelerators` is the one source, and intake's engine job is built from it | Check to build: consolidation-r1, Phase 2b (D7-2). Content: accelerator-r1; intake-r1 agrees its image build |
| 3 | The positions schema and topic ids, so a profile file imports into Spaarke (the upgrade path) | Check to build: consolidation-r1, Phase 2b (D7-3), **after** the positions schema from specialist Phase 1. Content: specialist-legal-agents-r1 |
| 4 | The review rules: skill review text and the `agreement-edit-plan` Action prompt come from one source, or a drift check fails | Check to build: consolidation-r1, Phase 2b (D7-4). Content: intake-r1 (the prompt), accelerator-r1 (the skill text) |
| 5 | The package rules: same skill names, `scripts/quality/check-copilot-packages.py` on every build | **Enforced** since #3592 |

**Checks 1–4: built by spaarke-ai-platform-consolidation-r1** (owner, "Yes, consolidation", 2026-12-04, relayed by specialist-legal-agents-r1). Each ships with must-fire and must-not-fire controls. The content stays with its owners. This project reports drift it sees to the owning sessions and the owner.

## Notified (2026-11-23)

| Session | Sent | Reply |
|---|---|---|
| mcp-r1 | 2026-11-23 | **Ack 2026-11-23:** rows C1/C2/A1/A2 correct. Order: #2587 → master; uac-r2 dev deploy from master without the spike, `Mcp:Enabled` on (task 041, owner per-SHA go); 040 builds the skills-only package (slug `spaarke`, skill `spaarke-decisions`, no `agentConnectors`, owner + test user, KEEP); T10 runs on it. Inventory row comes before upload |
| acclerator-r1 | 2026-11-23 | **Reply 2026-11-23:** skills are OneDrive per-user folders, not tenant uploads; no plugin upload since X1. D2–D4 are the owner's Copilot Studio agents (instruction version unconfirmed); the D4 zip was never uploaded. S4 still needed. S5 remove agreed. Skill renaming is an open owner decision on their side (OD-20/OD-42). First R4 row: P1 "Spaarke Word Probe" plugin. Agrees to R4/R5/R7 as working practice |
| specialist-legal-agents-r1 setup session | 2026-11-23 | **Ack 2026-11-23:** adopts R1–R5 (design.md §10, commit `c88ef768e5`; standing directive in its current-task.md). No tenant artifacts yet. First will be a Phase 0 G1 test agent, which waits on gate A0 and D-A11; its row comes before creation. Will report when the owner decides D-A11 (drives D2–D4) |
