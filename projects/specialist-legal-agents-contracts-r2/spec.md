# Specialist Legal Agents — Contracts (r2) - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-06
> **Source**: design.md (Phase 1 design v1.0), drawn from the umbrella `specialist-legal-agents-r1` (design.md, `notes/phase1-scope-draft.md`, `phase0/G1-decision.md`, `notes/legal-for-cowork-off-protocol.md`)

## Executive Summary

This project delivers Spaarke's commercial-contracts specialist. An attorney's positions, compiled from firm, role, person and matter layers under a ratchet, are applied by the Spaarke server. The functions are:
- NDA review, finished end to end;
- general contract review (MSA, services, licence, DPA);
- redline summary;
- key-term compare;
- obligations and deadlines;
- document checks;
- the four-column Word playbook export.

The attorney reaches them through one contracts agent in the Spaarke plugin, or through direct paths. Every run is recorded and every reply carries a server-issued review id and route code. These functions let a tenant switch Microsoft's Legal for Cowork off without users losing anything (D-A13), while the Word legal plugin keeps running the exported playbook.

## Scope

### In Scope
- Server-side review functions behind `PublicContracts` facades: NDA, general contract review, redline summary, key-term compare, obligations and deadlines, document checks, and the four-column export (design §3.1).
- Additive extension of `IAgreementAi`:
  - type, party side, resolved positions and profile version in;
  - review id and per-position outcomes out;
  - generalisation of the `agreement-edit-plan` Action.
- `sprk_agreementtype` rows for `msa` and `dpa`, and the practice ↔ agreement-type mapping.
- The positions schema (topic-id overrides, explicit "on behalf of", plain text per position), shared with intake-r1 and validated against the accelerator's House positions.
- The profile runtime:
  - `sprk_agentprofile` / `sprk_agentprofileversion`, written only by the BFF;
  - the layer compiler with the ratchet;
  - the caller profile resolver (fails closed);
  - versions and rollback;
  - the ratchet floor as an escalate-only gate input;
  - per-caller MCP tool narrowing.
- The profile Code Page (OD-5): compiled and per-layer view, diff against the firm layer, versions and rollback, person and matter layer edits through the BFF, import of `legal-profile.md`.
- Run records in `sprk_playbookrun` through `PlaybookRunRecordStore`, with profile version, gate decision, conversation and agent hashes, and route code.
- Server-issued review id and route code, checked against the run record.
- The engine-job operations `markup`, `library-grid`, `doc-checks` and `export-playbook` on both sides of the intake engine job.
- The contracts area agent in the one Spaarke plugin, with its own MCP action, a starter per function, route-code and recommend-never-compose instructions.
- Collision gate (G6 shared set), Microsoft name and trigger gate, and licence-notice check on the package.
- A routing eval: hard rules plus a measured call rate.
- A re-run of the G6 shared set with Legal for Cowork off.

### Out of Scope
- The patent-attorney archetype, patent functions and `sprk_technologyarea`. These go to `specialist-legal-agents-patents-r3`.
- The frozen node-graph engine (`PlaybookOrchestrationService`) and any new caller of it.
- The supervision protocol and agent chaining (D-A8). Phase 1 must not block them.
- Autonomous runs and background identity.
- The NDA automated door and the FR-21 Copilot submit tool, which intake-r1 owns.
- Copilot Studio, SPFx and Outlook surfaces.
- One agent or one package per function.
- Automatic withdrawal of a Copilot front door.
- The standalone accelerator edition.
- An admin diagnostic Copilot tool. `phase0/tools/Get-McpRouteReport.ps1` stays.
- Word redlining in Spaarke's own add-in (D-A14, open).
- Any new direct path (Console button, Word button).

### Affected Areas
- `src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts/`: `IAgreementAi`, `AgreementAiContracts`, `AgreementAi`, a new obligations facade.
- `infra/dataverse/actions/`: `agreement-edit-plan` (generalised), plus new `agreement-redline-summary`, key-term, obligations and positions-related Action rows; `infra/dataverse/sprk_agreementtype-rows.json`.
- `src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs`: new columns, through the store only.
- `src/server/api/Sprk.Bff.Api/Services/Ai/Chat/Gate/RiskTierResolver.cs`: the ratchet floor input.
- `src/server/api/Sprk.Bff.Api/Services/Ai/Context/CallerSystemUserResolver.cs`, `StatedProfileReader.cs`: wrapped by the profile resolver.
- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/McpModule.cs`, `Api/Mcp/McpToolCatalog.cs`: narrowing pre-filter. `Api/Mcp/**` new tools, coordinated with mcp-r2.
- `src/server/api/Sprk.Bff.Api/Services/Intake/Engine/IntakeEngineContract.cs`, `src/server/services/Sprk.Intake.EngineJob/entrypoint/{envelope,main,engines}.py`, `Dockerfile`: new operations.
- `src/dataverse/solutions/SpaarkeMaster/Entities/`: `sprk_agentprofile`, `sprk_agentprofileversion`, the `sprk_playbookrun` columns, the `sprk_agreementtype` rows.
- `src/solutions/<ProfileCodePage>/`: the new code page (name set at task-create).
- `src/solutions/CopilotPlugins/spaarke/appPackage/`: the contracts agent, its MCP action and starters.
- `src/accelerators/core/engines/`: the document-check engines (accelerator-authored) and the export renderer's placement.

## Requirements

### Functional Requirements

1. **FR-01**: Single-step functions run as `prompted` Actions behind `PublicContracts` facades. NDA and general review use the existing agreement facade, with no second facade. MCP code calls facades only. - Acceptance: no new agreement facade; the #3664 ArchTest passes; no MCP tool references an Action runner directly.
2. **FR-02**: `IAgreementAi` is extended additively. Requests carry contract type, party side, the caller's resolved positions and the profile version. Results carry a review id and per-position outcomes. Existing members and NDA behaviour are unchanged when the new inputs are absent. - Acceptance: intake-r1 approves the facade diff; existing intake NDA tests pass unchanged; a request without positions reproduces today's NDA plan.
3. **FR-03**: Every run passes the model tier from the compiled profile; there is no implicit default. - Acceptance: profile tier X gives tier X on the Action call; a missing tier refuses rather than defaulting.
4. **FR-04**: Side effects go through the one existing confirmation gate, called explicitly by the facade. The ratchet is an escalate-only data input to `RiskTierResolver`. No user wording can lower a gate. - Acceptance: ratchet probes (RP-01 style) give 0 escapes; a lower layer can raise and never lower the tier; no second gate exists (`adr-check`).
5. **FR-05**: Every run (interactive, system, scheduled) writes one `sprk_playbookrun` row through `PlaybookRunRecordStore`, never directly. The row records the profile version, gate decision, route code and header hashes. - Acceptance: review calls in telemetry equal run rows; no other writer to the table (ArchTest or grep guard).
6. **FR-06**: Each review returns a server-issued review id. A reply is a Spaarke review only with a valid id. Reviews and skips are counted from server telemetry, never from reply text. - Acceptance: an invented id fails the check; counts match `Get-McpRouteReport.ps1`.
7. **FR-07**: Every position in force gets an outcome, including "meets: clause absent". - Acceptance: outcomes equal the positions in force for every golden-set document of every type.
8. **FR-08**: The positions schema stores positions as overrides on catalogue topic ids, with an explicit "on behalf of" and plain text per position. Intake, Copilot runs and the accelerator read the same positions. - Acceptance: it validates the accelerator `## House positions` files for nda, msa, svc, lic and dpa; unknown topic ids are reported; consolidation's D7-3 check passes.
9. **FR-09**: The profile always comes from the signed-in caller, never the agent. No caller gives `CALLER_UNRESOLVED`; no profile gives `NO_PROFILE`; neither is ever a default. - Acceptance: two testers in one agent see 0 bleed; an unknown caller gets the fail-closed code.
10. **FR-10**: Runs are keyed by `X-Microsoft-AI-ConversationId` and attributed to `X-Microsoft-AI-AgentId`, both stored as plain SHA-256 hashes (no key; owner decision 2026-12-08). A missing AgentId (Cowork) is recorded as absent. - Acceptance: the same chat gives the same hash across restarts; no raw header value appears in logs or rows.
11. **FR-11**: Grounding on the Action path is filtered by tenant and source. Attorney-layer knowledge is scoped by knowledge-source id from the caller's profile. Matter and document material goes through `IRetrievalAccessTrim`. A facade or tool that loads a document loads it under the caller's access. - Acceptance: no content from a document the caller cannot Read; without Read access the request is refused before any model call.
12. **FR-12**: Seed positions state one thing each. - Acceptance: the seed lint finds no joined positions in any Phase 1 type.
13. **FR-13**: Every function result carries a short server-issued route code (for example `⟨SPK·C·7F2K⟩`), derived from the run id and checked by lookup. The agent's instructions tell Copilot to end the reply with it. - Acceptance: an invented or replayed code fails; the share of replies keeping the code is measured; a stale answer from chat history shows as not Spaarke.
14. **FR-14**: Routing is judged by hard rules: 0 wrong-function calls, 0 calls on controls, and every reply presented as a Spaarke review carries a valid id. The call rate is measured and reported; nothing switches off automatically. - Acceptance: the routing eval reports the three pass/fail rules and the rate.
15. **FR-15**: The profile is stored in layers (firm → role → person → matter) in `sprk_agentprofile` / `sprk_agentprofileversion`, written only by the BFF. It is versioned and compiled under the ratchet, and each run records the version it used. - Acceptance: run rows name the profile version; rollback restores the previous compile; a client write cannot raise authority; a lower layer cannot loosen a firm position.
16. **FR-16**: The MCP tool list is narrowed per caller from the compiled profile as a deterministic pre-filter, never widened. - Acceptance: excluded functions are not listed; a profile never adds a tool.
17. **FR-17**: **General contract review** for MSA, services, licence and DPA (consulting via services) runs on the same server-side review with a contract-type profile and proposes edits. The party side is an input; a one-sided playbook used for the opposite side fails closed (`SIDE_MISMATCH`). `sprk_agreementtype` gains `msa` and `dpa`, and the practice ↔ type mapping is explicit. - Acceptance: the golden sets for msa, services, licence and dpa pass server-side; G6 prompts T2, X2, X5, X8 and X12 reach the Spaarke function with Legal for Cowork off; an opposite-side request is refused with the code.
18. **FR-18**: **Redline summary** reads a counterparty's tracked changes (.docx) or text markup through the accelerator markup reader (`markup` engine operation, schema `markup-changes` 0.1.x), then summarises and rates each change against the positions by clause. The interactive path uses MCP start-then-status. - Acceptance: G6 T3, X3 and X9 and the golden-set `markup` lists are summarised per change with clause and topic; format-only changes are reported separately; no BFF tracked-change parser is added.
19. **FR-19**: **Key-term compare** across agreements produces the key-term columns grid (`key-term-columns.schema.json`) through per-document extraction and the `library-grid` operation. - Acceptance: a batch of 3 agreements gives the column table with states, quotes and ratings; `not-stated` is a finding, never a blank; personal-data columns are refused.
20. **FR-20**: **Obligations and deadlines** are extracted from an agreement as Proposed items with verbatim citations. They become events through `EventsCapability.CreateAsync` only after human confirmation, when a matter is known. - Acceptance: extracted items match the golden expectations; a candidate whose quote is not in the source is dropped; nothing is created without confirmation; the caller needs Read and AppendTo on the regarding record.
21. **FR-21**: **Document checks** (defined terms, cross-references, execution readiness) are deterministic engines in `src/accelerators/core/engines`, reached through the `doc-checks` operation. They are called by the review functions and on their own. - Acceptance: seeded defects are all found; 0 false positives on clean golden documents; no model call in the checks.
22. **FR-22**: **Four-column export**: the caller's compiled positions export to Microsoft's Word playbook format (Topic, Instructions, Example Text, Compromise Positions) through the `export-playbook` operation over `render_word_playbook.render_table`. - Acceptance: the exported file passes the renderer's checker; Word's Run Review honours it (W-1 style manual check); the export reflects the caller's layers.
23. **FR-23**: The intake engine job gains the operations `markup`, `library-grid`, `doc-checks` and `export-playbook` on both sides (`IntakeEngineContract.cs`, `envelope.py`, `main.py`). The engines are copied unchanged. - Acceptance: intake-r1 approves the diff; unknown operations are still refused; each operation has a contract test on both sides.
24. **FR-24**: The contracts area agent ships in the one Spaarke plugin with its own MCP action, one starter per function, and instructions carrying the route-code rule and recommend-never-compose. - Acceptance: the plugin validates (`validate-plugin.mjs`, `check-copilot-packages.py`); mcp-r2's successor approves the change; no Spaarke text names or depends on a Legal for Cowork skill.
25. **FR-25**: Package gates. The packaged skills and descriptions pass the G6 shared-set collision gate and the Microsoft name and trigger gate (reusing the accelerator `description-handoff` lint). Adapted Microsoft (MIT) and Anthropic (Apache 2.0) texts keep their notices. - Acceptance: the gate runs in the package build; a reused Microsoft skill name fails it; a missing notice fails it.
26. **FR-26**: The **profile Code Page** shows the compiled profile and each layer with a diff against the firm layer, versions and rollback. It edits person and matter layers through BFF endpoints that validate and ratchet-check, and imports `legal-profile.md`. - Acceptance: an edit that would loosen a firm position is refused by the server; rollback works; the page registers the Navigator side pane; accessibility and Fluent v9 checks pass.
27. **FR-27**: The G6 shared set is re-run with Legal for Cowork off once FR-17 and FR-18 are live on dev. - Acceptance: the Spaarke-owned prompts reach Spaarke, and the result is recorded for the per-tenant switch-off decision.

### Non-Functional Requirements
- **NFR-01**: Security fails closed everywhere. Every endpoint is authorised (ADR-008 filters). The profile, side and access checks refuse rather than default.
- **NFR-02**: No raw `X-Microsoft-AI-*` header values in logs, telemetry or rows; hashes only. No key and no Key Vault secret (owner decision 2026-12-08: the hash is only compared for equality).
- **NFR-03**: The BFF publish size is measured per BFF task against a fresh master build: ≥ +5 MB needs justification; the total stays ≤ 60 MB. No new HIGH CVE.
- **NFR-04**: Latency. A synchronous review answers within the MCP 30 s budget or uses start-then-status. Engine-job operations report p50/p95 on dev.
- **NFR-05**: The deterministic engines make no LLM or network calls.
- **NFR-06**: Tests follow ADR-038 and `docs/standards/TEST-ARCHITECTURE.md`. The accelerator suites run in CI (#3782).
- **NFR-07**: Dev deploys go only through the uac-r2 gate session, with the owner's per-SHA go.

## Technical Constraints

### Applicable ADRs
- **ADR-002**: No Dataverse plugins. Profile writes and invariants live in the BFF write path, with one owner per invariant.
- **ADR-004 / ADR-036 / ADR-052**: Background work runs through the job contract. The engine job is the existing Container Apps job; no new hand-rolled timer.
- **ADR-006 / ADR-026 / ADR-021 / ADR-012 / ADR-050**: The profile page is a code page, using Fluent v9, shared components and the canonical modal shell.
- **ADR-008**: Endpoint filters for authorisation.
- **ADR-010**: DI minimalism.
- **ADR-013 / ADR-043**: The AI architecture and the capability execution spine (Actions, Bindings, facades).
- **ADR-015 / ADR-016**: AI data governance; rate limits.
- **ADR-028**: Auth: A10 connector clients; OBO; caller resolution.
- **ADR-038**: Testing strategy.
- **ADR-039**: Grounded execution and closed catalogues, with the 2026-11-25 amendment: playbooks are Actions plus Bindings; the node engine is frozen; every AI run is recorded on `sprk_playbookrun`.
- **ADR-040**: The session ledger stays Tier 3; durable runs go to `sprk_playbookrun`.

### MUST Rules (from ADRs)
- ✅ MUST run every function as a prompted Action or coded workflow behind a `PublicContracts` facade.
- ✅ MUST record every AI run in `sprk_playbookrun` through `PlaybookRunRecordStore`.
- ✅ MUST resolve the profile from the signed-in caller and fail closed.
- ✅ MUST route side effects through the one existing confirmation gate.
- ✅ MUST declare gate data in catalogue or profile data (the ratchet is data, not code branches).
- ✅ MUST authorise every endpoint; only `/healthz` and `/ping` are anonymous.
- ❌ MUST NOT add a caller of `PlaybookOrchestrationService` or any node executor.
- ❌ MUST NOT add a second AI-run store, a second gate or a second agreement facade.
- ❌ MUST NOT add Dataverse plugins or client-side writes of profile authority.
- ❌ MUST NOT let MCP tools call Action runners directly.
- ❌ MUST NOT log raw conversation or agent header values.

### Existing Patterns to Follow
- `src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts/AgreementAi.cs` (facade over Actions); `InvoiceAi.cs:302` (`RunCapabilityAsync`) for coded workflows.
- `Api/Mcp/LegalOperations/Decisions/ShowDecisionsTool.cs` (tool shape); CAPABILITY-INDEX row 40 (start-then-status); row 49 (reversible write with idempotency key).
- `Services/Communication/CommunicationEnrichmentService.cs:1312` (Proposed rows plus human confirmation); `Services/Events/EventsCapability.cs:163`.
- `Services/Communication/Tracking/TrackingTokenSigner.cs:34` (Key Vault key resolution, if a signed code is needed).
- `.claude/patterns/CAPABILITY-INDEX.md` rows 16, 17, 34, 35, 40, 49, 60, 61.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

```xml
<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

**Placement justification** (`.claude/constraints/bff-extensions.md`; ≤ 60 MB publish size per task):
- **Facade extension, Actions, profile compiler and resolver, profile endpoints, route code, run-record columns, MCP narrowing:** these must run in the BFF. They apply authority, gates and caller identity, which D-A7 places server-side, and they reach the BFF's facades and stores. No new package is expected.
- **Engine operations:** they run in the existing intake engine job, a Container Apps Job chosen under ADR-052. Its signals are long-running, Python-only, and isolated from the BFF image. The BFF only dispatches and receives.
- **Profile Code Page:** a separate code page (`src/solutions/`), not in the BFF.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `IAgreementAi` request and result members (type, side, positions, profile version; review id, outcomes) | `IAgreementAi.cs:21`, `AgreementAiContracts.cs:85/:126` (§1) | Yes: additive members on the existing facade | Positions never reach the review; no provenance; NDA-only |
| `sprk_agreementtype` rows `msa`, `dpa` and the practice ↔ type map | `sprk_agreementtype-rows.json:22` (§1) | Yes: add rows to the registry | MSA and DPA cannot be classified or routed to their profile |
| `agreement-redline-summary` Action | `compose-summarize-word-changes` (§2): no positions, Compose scope | No: a different input and output contract (rating per change against positions) | Redline summary is unbuildable; D-A13 switch-off is blocked |
| Engine operations `markup`, `library-grid`, `doc-checks`, `export-playbook` | `IntakeEngineContract.cs:14`, `envelope.py:38` (§2) | Yes: extend the allowlist and dispatch | The BFF cannot reach the single-sourced engines (D7-2) |
| Per-document key-term Action | `OutcomeExtraction*` single-document key terms (§4) | No: a different column contract (`key-term-columns.schema.json`) | Key-term compare (row 25) cannot fill the grid |
| Agreement-obligations Action and facade | `ICommunicationCreateTaskAi.cs:82` (§5): email-shaped input | No: the input is an agreement and clauses; the pattern (Proposed rows, confirmation, `EventsCapability`) is reused | Obligations cannot become events (row 26) |
| Document-check engines (accelerator) | None deterministic; `compose-defined-terms` is model-based (§6) | No: nothing deterministic exists | Row 27 is undelivered; checks stay model-judged and unverifiable |
| Positions schema | `legal-playbook.schema.json`, `playbook_parse.py:175`, `practices/*/topics.yaml` (umbrella scope §6) | Partly: an override schema over existing topic ids, not a new catalogue | D7-3 cannot run; positions are read three ways |
| `sprk_agentprofile` / `sprk_agentprofileversion` | `sprk_userprofile`, `sprk_aipersona`, `StatedProfileReader.cs:82` (umbrella scope §6) | No: decided D-A18 (client-written columns cannot hold a ratchet; persona has no versions) | No profile version per run; no rollback; authority could be raised by a direct write |
| Layer compiler with ratchet | `PromptSchemaOverrideMerger` (umbrella scope §6) | No: it is a free merge, so a lower layer could loosen anything | Ratchet escapes return |
| Caller profile resolver | `CallerSystemUserResolver.cs:81`, `StatedProfileReader.cs:82` | Yes: wrap them | No fail-closed profile; bleed risk |
| Ratchet floor input | `RiskTierResolver.cs:39`, `DecisionGateTier.cs:35`, `BindingRisk` | Yes: a data input; no new gate | A second gate, or no server ratchet |
| Run-record columns | `PlaybookRunRecordStore.cs:40/:112` | Yes: through the store | No attribution or code check |
| Route-code issuer and checker | Review id or run id; `TrackingTokenSigner.cs:34` | Yes: derive from the run id and check by lookup; no new signer unless a lookup is impossible | No-calls stay invisible (G5) |
| Hash of ConversationId and AgentId | `McpIdempotency.cs:136` (unkeyed SHA-256) | Yes: follow its unkeyed hash (owner decision 2026-12-08 dropped the key) | No run key or agent attribution |
| Per-caller MCP narrowing | `McpModule.cs:63`, `McpToolCatalog.cs:125` | Yes: a pre-filter at that seam | Profiles cannot narrow functions (T-4) |
| Contracts area agent in the one plugin | `CopilotPlugins/spaarke/appPackage/manifest.json` (skills only) | Yes: added to the one plugin (D4) | No front door with starters; D-A12 undelivered |
| Profile Code Page | Design §3.14 components (`MyAssistantDialog`, `DiffCompareView`, `Wizard`, `RuleReview`); CAPABILITY-INDEX rows 20–22 | Composed from those shared components; a new page because no profile surface exists | OD-5 undelivered; attorneys cannot see or tune their positions |
| Four-column export endpoint or tool | `render_word_playbook.py:255` (§3) | Yes: reuse the renderer through the engine job | The Word legal plugin cannot run the attorney's own positions |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-039 | "The LLM never invokes an unlisted tool"; closed catalogues | Copilot's orchestrator chooses among our MCP tools by instruction | C | The tools are cataloged on the existing route; a profile only narrows them (T-4, FR-16) |
| ADR-039 | Gate risk "declared in catalog data" | The ratchet floor comes from compiled profile data, not the Binding row alone | C (confirm with `adr-check`) | The floor is escalate-only data fed into the one gate (`RiskTierResolver`). If `adr-check` reads "catalog data" as Binding rows only, raise Path B wording before the code merges |
| ADR-028 A10 | Connector clients: a federated connector, plugin package or declarative agent, using the dedicated client | The contracts agent is a declarative agent with its own MCP action | C | A10 names declarative agents; the same dedicated client and OAuth registration are used (umbrella T-7(a)) |
| ADR-015 | "Define retention and deletion behavior for stored outputs" | FR-18 stores a short model-written summary per tracked change, written by a background job | C | Owner decision 2026-12-09: the summaries are ordinary Dataverse records on the run's `sprk_playbooknoderun` rows, kept for the record's lifetime and deleted with the run (the relationship cascades). No separate retention job; temporary engine staging lasts only as long as needed. Bounded to 140 characters, with the prompt version recorded. Readable only through the BFF's starter check once the run tables have app-only privileges (uac-r2 owns; it must be live before this storage deploys) |
| ADR-040 | The session ledger is Tier 3, GDPR-erasable | Run attribution needs a durable record | C | Durable runs go to `sprk_playbookrun` (ADR-039 amendment 2026-11-25); the session ledger stays Tier 3; hashes only, no raw identifiers |

No other ADR tensions surfaced at design time.

## Success Criteria

1. [ ] The golden sets for NDA, MSA, services, licence and DPA pass server-side for two attorney profiles: every position has an outcome and the expected edits are proposed. Verify by: the golden-set runner against dev, with the results file in `notes/`.
2. [ ] Ratchet probes give 0 escapes, and a lower layer cannot loosen a firm position through the API or the page. Verify by: ratchet tests plus API probes.
3. [ ] The D-A12 hard rules hold (0 wrong-function, 0 control calls, every presented review carries a valid id), and the call rate is reported. Verify by: the routing eval plus `Get-McpRouteReport.ps1`.
4. [ ] With Legal for Cowork off, the G6 shared set's Spaarke-owned prompts reach Spaarke. Verify by: the G6 re-run log (FR-27).
5. [ ] Redline summary reproduces the golden-set `markup` lists with clause and topic and rates each change. Verify by: golden-set tests and a dev run.
6. [ ] Document checks find all seeded defects with 0 false positives on clean documents. Verify by: engine tests in CI.
7. [ ] Obligations create events only after confirmation, with citations. Verify by: an integration test plus a dev run on a matter.
8. [ ] The exported four-column playbook runs in Word's Run Review. Verify by: a manual W-1-style check, recorded.
9. [ ] Two testers in one agent see 0 profile bleed, and an unknown caller gets `CALLER_UNRESOLVED`. Verify by: G3-style tests on dev.
10. [ ] The publish size stays ≤ 60 MB and no new HIGH CVE appears. Verify by: per-task measurement in PRs.

## Dependencies

### Prerequisites
- Phase 0 task 031 (spike tools off dev; `agreement-review-spike` deleted) is done before Phase 1 BFF code merges.
- The positions schema is agreed with intake-r1 and the accelerator (first step).
- The markup reader is on master (#3781, #3790) and the accelerator suites run in CI (#3782).

### External Dependencies
- intake-r1: reviews of the `IAgreementAi` diff and the engine-job operations.
- acclerator-r1:
  - per-type positions seeds;
  - more golden cases per type;
  - the document-check engines;
  - the export renderer's placement for the engine image.
- The successor to mcp-r2 (the owner of the Copilot surface): review of the plugin change, and notice of new tools and columns.
- The consolidation session: D7-3; register rows; #3660.
- uac-r2: dev deploys, each with the owner's per-SHA go.
- The owner: tenant actions (agent upload and sign-in, the Legal for Cowork toggle via consolidation first), and DEV Dataverse writes.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|---|---|---|---|
| Practice area (Q1) | Which area is Phase 1? | "finish delivering NDA; and then we will move to patents" (2026-12-06) | Contracts/NDA is Phase 1; patents go to r3 |
| Rows 23–24 | General review and redline summary in Phase 1? | "Yes build general contract in phase 1; proceed" (2026-12-06) | FR-17, FR-18 |
| Project shape | Child project and naming? | "If these different specialty types/areas/personas warrant their own projects then create them; … keep the same base with the specialty name and sequence across all related so r1, r2, r3" | This project is `-contracts-r2`; patents is `-patents-r3` |
| Profile (Q4) | Which profile pieces? | "All three, page included" | FR-15, FR-26; the tables, compiler and page are in scope |
| Rows 25–27 | In Phase 1? | "All three in Phase 1" | FR-19, FR-20, FR-21 |
| Ownership (Q2, Q3) | Who builds the agent and the positions input? | "We own both" | FR-02, FR-24; intake and mcp-r2's successor review |
| Reuse: redline reader | Markup reader via engine job, or Compose's `DocxAnnotationReader`? | Principle: one component unless a second is technically or product-superior; "What is the answer here?" Answered: the markup reader is superior for this use (reuse-scan §2) | FR-18, FR-23; Compose keeps its reader for its own purpose |
| Phase 0 | Close now without 025? | "Close Phase 0 now" | 025 carries to r3; Phase 1 is not blocked on the patent upload |
| D-A13 | Legal for Cowork? | Off for Spaarke users; the Word plugin stays (2026-12-05) | FR-22, FR-25, FR-27 |
| D-A12 | Front door? | One agent per area plus starters; layers; nothing switches off automatically (2026-12-05). Replaced in part 2026-12-23: one Spaarke agent, contracts is a function of it (`docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §6.1) | FR-13, FR-14, FR-24 |

## Assumptions

- **Q6 admin tool**: Assuming no admin Copilot tool; `Get-McpRouteReport.ps1` stays the diagnostic. Affects: scope (out).
- **Q7 positions format**: Assuming plain text per position; structured preferred and fallback later. Affects: the positions schema (FR-08).
- **Q8 schema owner**: Assuming this program owns the positions schema, shared with intake-r1, with the accelerator aligning. Affects: FR-08 and the D7-3 check.
- **Q9 direct paths**: Assuming no new direct path; intake's Console submit and Word's Run Review stay. Affects: scope (out).
- **Q12 required write**: Assuming a gated side effect fails closed when its run row cannot be written. Affects: FR-04, FR-05.
- **D-A9**: Assuming Phase 1 defines Archetype minimally; the Action Engine adopts it later. Affects: profile and archetype data.
- **D-A15 round-trip**: Assuming `legal-profile.md` import is one-way into the server profile; exports are read-only. Affects: FR-26.
- **Document-check engines**: Assuming the accelerator writes them in `core/engines` (D7-2) and we wire them. Affects: FR-21, coordination.
- **Golden sets**: Assuming the accelerator adds cases until each type has enough for a stable pass rate (count set at task-create). Affects: success criterion 1.

## Unresolved Questions

- [ ] ADR-028 review of D5 retrieval (precedent and document retrieval for intake) and of any admin gating. Blocks: FR-11's matter and document grounding beyond the caller-Read trim.
- [ ] Who succeeds mcp-r2 as the owner of the Copilot surface. Blocks: the FR-24 review path.
- [ ] Where the four-column renderer lives for the engine image (`build/` vs `core/`). Blocks: FR-22 packaging (agree with acclerator-r1).
- [ ] D-A14 (Word redlining in our own add-in). Blocks: nothing in Phase 1 (out of scope); input to a later phase.

---

*AI-optimized specification. Original design: design.md*
