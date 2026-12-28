# Specialist Legal Agents — Contracts (r2): Phase 1 design

> **Status:** Design v1.0, 2026-12-06. Phase 1 child of the umbrella program `specialist-legal-agents-r1` (OD-3; naming rule 2026-12-06).
> **Sources:**
> - Umbrella, on branch `work/specialist-legal-agents-r1`, folder `projects/specialist-legal-agents-r1/`:
>   - `design.md`: §0–§4, §3.10, §3.14, §3.15, §12;
>   - `notes/phase1-scope-draft.md`: the Phase 1 working draft, superseded by this document;
>   - `phase0/G1-decision.md`: the Phase 0 go/no-go and Phase 1 inputs 1–18;
>   - `notes/legal-for-cowork-off-protocol.md`: D-A13, binding;
>   - `notes/decisions.md`: 2026-12-04 to 2026-12-06.
> - `notes/reuse-scan.md` in this folder.
> **Owner:** the specialist-legal-agents program. Questions and changes to the protocol go to the umbrella project.

## 1. Purpose

An attorney opens the **Spaarke contracts agent** (in Copilot Chat, Cowork or Word) or a Spaarke direct path, and gets a contract review that the **Spaarke server** runs (D-A7):
- the attorney's own positions are applied, compiled from firm, role, person and matter layers under a ratchet that can only tighten authority;
- every position gets an outcome, including "clause absent";
- side effects pass the one confirmation gate;
- the run is recorded;
- the reply carries a server-issued review id and route code, so a reply without one is visibly not a Spaarke review.

Phase 1 finishes **NDA** end to end. It also delivers the functions that let a tenant switch **Microsoft's Legal for Cowork off** without users losing anything (D-A13):
- general contract review and redline summary (required before switch-off);
- key-term compare, obligations and deadlines, and document checks (owner 2026-12-06: also in Phase 1).

The **Word legal plugin stays on**. Phase 1 exports each attorney's positions to its four-column playbook.

## 2. Decisions this design rests on

| Id | Decision | Source |
|---|---|---|
| D-A7 | Functions run on the server; Copilot routes and renders and does not apply positions | G1 v2 |
| D-A12 | One agent per practice area, carried in the one Spaarke plugin, with a starter per function. Layers: review id, route code, instruction tuning, direct paths. Hard routing rules plus a measured call rate; **nothing switches off automatically**. *"One agent per practice area" was replaced on 2026-12-23 by one Spaarke agent (`docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §6.1); the rest stands* | owner 2026-12-05 |
| D-A13 | Legal for Cowork is off for Spaarke users (admin Block or group scope, applied per tenant once rows 23–24 ship). The Word legal plugin stays on. Recommend, never compose. Adapted texts keep their MIT/Apache notices; no Microsoft skill names or primary triggers. The collision gate stays | owner 2026-12-05; protocol |
| D-A3 / D-A18 | Profiles live in a new server-written `sprk_agentprofile` / `sprk_agentprofileversion` pair, anchored on `sprk_userprofile`; `sprk_aipersona` stays the template's voice | umbrella design v0.8 |
| D-A8 | No supervision protocol in Phase 1, but nothing may block agent chaining later (§3.15) | owner 2026-11-25 |
| D1–D4 | intake-r1 owns the NDA automated door and the FR-21 Copilot submit tool. We extend `IAgreementAi` additively and intake reviews. There is one Spaarke plugin | 2026-12-04 platform decisions |
| D7 | Accelerator content and deterministic engines are single-sourced in `src/accelerators`; the BFF reaches the engines through intake's engine job | 2026-12-04 |
| Q1 | Phase 1 = commercial contracts (NDA first); patents follow in `specialist-legal-agents-patents-r3` | owner 2026-12-06 |
| Profile | All three pieces in Phase 1: tables, layer compiler with ratchet, profile Code Page (OD-5) | owner 2026-12-06 |
| Rows 25–27 | Key-term compare, obligations into events and document checks are in Phase 1 | owner 2026-12-06 |
| Ownership | This project builds the contracts area agent (instructions, starters, its MCP action) and the `IAgreementAi` positions extension. mcp-r2's successor reviews the plugin change; intake-r1 reviews the facade and engine-job diffs | owner 2026-12-06 |
| Redline reader | The accelerator markup reader (`core/engines/markup_reader.py`, schema `markup-changes` 0.1.x) through intake's engine job, not Compose's `DocxAnnotationReader`. Under the owner's principle ("one component unless a second is technically or product-superior"), the markup reader is superior for this use: moves, format changes, replace pairing, offsets, clause numbering matching `segment_clauses`, original and accepted views, text markup, and golden-set tests. Compose keeps its reader for its editor round-trip, which is a different purpose | owner 2026-12-06; `notes/reuse-scan.md` §2 |

## 3. Architecture

### 3.1 Server functions (BFF)

Every function is either:
- a `prompted` Action behind a `PublicContracts` facade (single step); or
- a coded workflow (several steps, `ICodedWorkflow`).

No function calls the frozen node-graph engine (ADR-039 amendment 2026-11-25). MCP tools call facades only (#3664 ArchTest).

| Function | Shape | Reuses | New |
|---|---|---|---|
| NDA review and edit plan | `IAgreementAi.BuildEditPlanAsync` (prompted, `agreement-edit-plan` Action) | The intake facade and Action, the NDA standard as the firm default | Additive request members: contract type, party side, resolved positions, profile version. Additive result members: review id, per-position outcomes |
| General contract review (MSA, services, licence, DPA, and consulting via services) | The same facade path with a contract-type profile | `agreement-edit-plan` (generalised prompt), the accelerator per-type topics, seeds and golden sets, `sprk_agreementtype` rows | Missing `sprk_agreementtype` keys (`msa`, `dpa`) and the practice ↔ type mapping. A one-sided playbook used for the opposite side fails closed (`SIDE_MISMATCH`) |
| Redline summary | Coded workflow: engine-job `markup` operation → `agreement-redline-summary` Action (rates each change against the positions) | `markup_reader.py`, `segment_clauses`, the engine job (`IntakeEngineDispatcher`), MCP start-then-status (CAPABILITY-INDEX row 40) | The `markup` engine operation and the redline-summary Action |
| Key-term compare | Coded workflow: per-document extraction, then engine-job `library-grid` | `library_grid.py`, `key-term-columns.schema.json`, `practices/*/key-terms.yaml` | The `library-grid` operation and a per-document key-term Action. Personal-data columns are refused (accelerator rule) |
| Obligations and deadlines | Prompted extraction → Proposed rows → human confirm → `EventsCapability.CreateAsync` | The email-create-task pattern (`ICommunicationCreateTaskAi`, Proposed rows in `CommunicationEnrichmentService`), `EventsCapability` | An agreement-obligations Action and facade |
| Document checks (defined terms, cross-references, execution readiness) | Engine-job `doc-checks` operation; called by the review functions and on its own | The engine job, `segment_clauses` | Deterministic engines in `src/accelerators/core/engines` (the accelerator writes them; D7-2) |
| Four-column export | Engine-job `export-playbook` operation over the caller's compiled positions | `render_word_playbook.py` (`render_table`) | The `export-playbook` operation and an export endpoint or tool |

### 3.2 Profile runtime

- **Storage:** `sprk_agentprofile` / `sprk_agentprofileversion` (D-A3, D-A18). They are written only by the BFF write path (ADR-002 WP rules), never by clients. Each version holds one JSON body per layer: firm, role, person, matter.
- **Positions schema:** overrides on catalogue topic ids with an explicit "on behalf of". Each position is plain text (structured preferred/fallback can come later). It validates the accelerator's `## House positions` format (D7-3). This program owns it, shared with intake-r1.
- **Layer compiler with ratchet:** lower layers can only tighten. The output is the compiled profile plus its version. It is not the free `PromptSchemaOverrideMerger`.
- **Resolver:** the caller's profile always comes from the signed-in caller (`CallerSystemUserResolver`, `StatedProfileReader`), never from the agent. With no caller or no profile it refuses (`CALLER_UNRESOLVED`, `NO_PROFILE`).
- **Ratchet floor in the gate:** an escalate-only data input to `RiskTierResolver`. There is no second gate, and `adr-check` confirms the ADR-039 "declared in catalog data" reading.
- **Profile Code Page (OD-5):** its own code page, not inside SpaarkeAi. It:
  - shows the compiled profile and each layer, with a diff against the firm layer;
  - shows versions and rollback;
  - edits the person and matter layers through BFF endpoints (server-validated, ratchet-checked);
  - imports an accelerator `legal-profile.md`.

  It uses `@spaarke/ui-components` (ADR-012), Fluent v9 (ADR-021) and the modal shell (ADR-050), and registers the Navigator side pane.
- **MCP narrowing:** a deterministic pre-filter of the tool list per caller from the profile, at `McpModule.ConfigureSessionOptions` / `McpToolCatalog.ToolsFor`. It is never widened.

### 3.3 Provenance and records

- **Run record:** every run (interactive, system or scheduled) writes one `sprk_playbookrun` row through `PlaybookRunRecordStore`. New columns: profile version, gate decision, the keyed hashes of `X-Microsoft-AI-ConversationId` and `X-Microsoft-AI-AgentId` (a missing AgentId is recorded as absent), and the route code. mcp-r2 is told before any column change.
- **Review id and route code:** the server issues a short code with each result, for example `⟨SPK·C·7F2K⟩`. It is derived from the run id and checked by lookup. The agent's instructions tell Copilot to end the reply with it.
- **Telemetry:** reviews and no-calls are counted from server telemetry, never from reply text. `phase0/tools/Get-McpRouteReport.ps1` stays the diagnostic (assumption Q6).

### 3.4 Front door

- **The contracts area agent** is a declarative agent in the one Spaarke plugin (`src/solutions/CopilotPlugins/spaarke/`):
  - its own MCP action (G8: an agent cannot use the tenant connector; each user signs in once);
  - one conversation starter per function;
  - instructions that carry the route-code rule and recommend-never-compose (D-A13 rule 4).
- **Collision and name gate:** the packaged skills and descriptions pass the G6 shared-set collision gate and the Microsoft name and trigger gate. The latter reuses the accelerator `description-handoff` lint in `src/accelerators/build/gates.py`.
- **Direct paths:** no new ones in Phase 1 (assumption Q9). They stay intake's Console submit and Word's Run Review with the exported playbook.

### 3.5 Engine job operations (intake-owned contract)

The allowlist lives on both sides and changes together:
- `Services/Intake/Engine/IntakeEngineContract.cs` (`IntakeEngineOperations`);
- `Sprk.Intake.EngineJob/entrypoint/envelope.py` (`OPERATIONS`);
- the dispatch in `entrypoint/main.py`.

Phase 1 adds `markup`, `library-grid`, `doc-checks` and `export-playbook`. We write the change and intake-r1 reviews it. The engines are copied into the image unchanged (`Dockerfile`).

## 4. Scope

**In:**
- §3, all of it;
- the positions schema;
- the Phase 0 inputs 1, 3–12, 14 and 16–21 (G1-decision §3);
- D-A13 rows 23–28;
- the agreement-type mapping;
- the profile tables, compiler, resolver, page and narrowing;
- the contracts agent;
- the routing eval (hard rules plus the rate);
- the G6 shared set re-run with Legal for Cowork off.

**Out:**
- the patent archetype and `sprk_technologyarea` (go to `-patents-r3`);
- the frozen node engine and any new caller of it;
- the supervision protocol and agent chaining (D-A8; Phase 1 must not block them);
- autonomous runs and background identity;
- the NDA automated door and the FR-21 submit tool (intake-r1);
- Copilot Studio, SPFx and Outlook;
- one agent or package per function;
- automatic withdrawal of a front door;
- the standalone accelerator edition (D7);
- the admin diagnostic Copilot tool (Q6: the script stays);
- Word redlining in our own add-in (D-A14, open).

**Prerequisite:** Phase 0 task 031 (spike tools off dev, the `agreement-review-spike` row deleted) is done before any Phase 1 BFF code merges.

## 5. Coordination

| With | What |
|---|---|
| intake-r1 | Reviews the `IAgreementAi` additive diff and the engine-job operations. intake keeps writing its own run row (D3) |
| acclerator-r1 | Content: per-type positions seeds (one thing per position), more golden-set cases per type, the document-check engines, alignment to the positions schema (D7-3). Markup reader #3783 fix merged |
| mcp-r2 / its successor | Plugin change for the contracts agent; `sprk_playbookrun` columns; `spaarke_run_playbook` arguments; new MCP tools |
| Consolidation session | D7-3 check; register rows; #3660 (system runs write the run row); R4 rows before any upload or tenant toggle |
| uac-r2 | Every dev BFF deploy (owner per-SHA go) |
| customer-provisioning-orchestration-r1 | Per-tenant Legal for Cowork switch-off once rows 23–24 ship |

## 6. Hot-path declaration

<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>

- **BFF = Y:**
  - `IAgreementAi` and Actions, profile endpoints and compiler, gate input, run-record columns, route code, MCP narrowing, engine-job contract;
  - the §10 obligations apply: placement decision, `PublicContracts` facade, publish-size delta against a fresh master build per task (≤ 60 MB), no new HIGH CVE, tests;
  - `/conflict-check` before every BFF PR (intake-r1, mcp-r2 and consolidation share these files).
- **SpaarkeAi = N:** the profile page is its own code page. This becomes Y only if a Console entry is added (not planned).
- **skill-directives = N**, unless `adr-check` on the ratchet floor needs ADR-039 Path B wording. That would be a main-session `.claude/adr/` edit.

## 7. Risks

| Risk | Mitigation |
|---|---|
| Copilot skips calls (G5 72%) | Review id, route code, ask again, direct paths; measure, do not switch off |
| Phase 1 is large (profile runtime plus six functions plus the page) | Waves: (1) positions schema and profile store; (2) server core (facade, gate, run record, codes); (3) functions; (4) the page and the agent. Each function ships behind its own Action row |
| The engine job is queued, so latency is high for Copilot | The MCP start-then-status pattern; measure p50/p95 |
| Shared files with intake, mcp-r2 and consolidation | Additive-only changes; reviews before merge; `/conflict-check` |
| The positions schema settles late | It is the first step, agreed with intake and the accelerator |
| Accelerator content gaps (one golden case per type) | Acceptance needs more cases per type; ask acclerator-r1 early |
