# Project Plan: Spaarke MCP r3 — create, view and update records from Copilot

> **Last Updated**: 2026-12-30
> **Status**: Complete
> **Spec**: `spec.md` (in the project folder)

---

## 1. Executive Summary

**Purpose**: Let Copilot Chat and Cowork create, view and update Spaarke matters and projects, with every write made by the user pressing a button in a widget, as the signed-in user, through the Console's own server services.

**Scope**:
- Three model-visible tools (`spaarke_create_record`, `spaarke_show_record`, `spaarke_update_record`) and five app-only tools.
- Two widgets: the Create wizard (`spaarke-record-create`) and the record card (`spaarke-record-card`, summary and confirm modes).
- Supporting services: `RecordFieldSets`, the draft store, the pre-fill job, `RecordUpdateService`, a staged-file persist service; the MCP request-body limit raise; wizard seam fixes and a hide-Next-Steps prop.

**Timeline**: about 5–7 weeks | **Estimated Effort**: 25–35 days (26 tasks)

---

## 2. Architecture Context

### Design Constraints

**From ADRs** (must comply):
- **ADR-001 / ADR-008**: minimal API; the MCP route keeps its endpoint filters (auth, connector token, Origin check, rate limit).
- **ADR-002**: no plugins; one server-side owner per write invariant; wizards preview only; no product-code client write of a registered-invariant table (WP-3).
- **ADR-004 / ADR-017**: pre-fill as an `IJobHandler` on `sdap-jobs`; idempotent; status visible.
- **ADR-007**: SPE writes only through `SpeFileStore`.
- **ADR-009**: Redis via `ITenantCache`; versioned keys; no cached authorization decisions.
- **ADR-010**: concrete registrations in an existing module; MCP tools are found by attribute scan (`McpModule`).
- **ADR-012 / ADR-021**: shared components host-agnostic; Fluent v9; dark and high-contrast.
- **ADR-013**: AI only through `Services/Ai/PublicContracts/` (`IWorkspacePrefillAi`).
- **ADR-015**: minimum text to the model; no bytes in Service Bus; log ids, sizes, timings only; cache approval given (4 h).
- **ADR-019**: `isError` results with stable reason codes.
- **ADR-028 (A10)**: tools run as the caller; `UserContextRequired`; no app-only fallback.
- **ADR-032**: `Mcp:Enabled` kill switch; Null-Objects.
- **ADR-044**: bare lowercase GUIDs.
- **ADR-052**: no hand-rolled `BackgroundService`; no user token leaves its request.

**From Spec**:
- Model-visible tools stage only; writes are app-only and need a widget press (NFR-04).
- Every tool call answers within 30 s; results under 64 KiB (NFR-01, NFR-02).
- No field values, file names or file text in logs or model text; a sentinel test pins it (NFR-05).
- Console wizard and Console chat update behaviour unchanged (FR-13, FR-16).

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| Update tools call `RecordUpdateService` directly (path A, D-003) | One owner of the update rules; no new REST route | `DataverseUpdateRecordHandler` moves onto the service |
| Pre-fill as an `sdap-jobs` job carrying only the draft id (D-004) | 30 s tool limit; restart-safe | New `IJobHandler`; pre-fill overload without `HttpContext` |
| Draft store in Redis, 4 h, caller-bound (D-004) | Files move between model call, job and widget | ADR-015 approval recorded |
| Route body limit raised to 48 MiB (D-004) | 30 MB of files after base64 | `McpEndpoints.MaxRequestBodyBytes`, agreed with mcp-r2 |
| Assigned To = `sprk_assignedtointernal` (D-005) | No plain Assigned To on matter/project | Field set and lookup search |
| Copilot save uses versioned PATCH; chat keeps `If-Match: *` | Concurrency refusal for Copilot without changing chat | `record.changed` reason code |

### Discovered Resources

**Applicable Skills**:
- `.claude/skills/mcp-tool-handler/` — add a tool to `/mcp/legal-operations`
- `.claude/skills/widget-design/` — MCP App widget constraints
- `.claude/skills/fluent-v9-component/` — Fluent v9 components (widgets, wizard prop)
- `.claude/skills/declarative-agent/` — Copilot package skill if routing needs one
- `.claude/skills/task-execute/`, `code-review/`, `adr-check/`, `conflict-check/` — execution and gates
- `.claude/skills/bff-deploy/`, `ui-test/` — deploy (through uac-r2) and widget checks

**Knowledge Articles**:
- `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md` — tool recipe (shape, class, ledger, tests, guards)
- `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md` — route, A10 auth, widgets, kill switch, limits
- `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` — create/update write path
- `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md` — field mapping on creates
- `.claude/constraints/bff-extensions.md` — placement, publish size, CVEs
- `.claude/constraints/copilot-tenant.md` — Copilot package upload rules R1–R8
- `docs/standards/TEST-ARCHITECTURE.md`, `docs/adr/ADR-038-testing-strategy.md` — tests
- `notes/reuse-scan.md` — the reuse scan behind spec §11

**Reusable Code** (BFF = `src/server/api/Sprk.Bff.Api/`):
- `BFF/Api/Mcp/LegalOperations/Tasks/CreateTaskTool.cs`, `Decisions/CompleteDecisionTool.cs` — write tool + idempotency
- `BFF/Api/Mcp/LegalOperations/Email/ComposeEmailTool.cs` → `SendEmailTool.cs` — stage → app-only commit (`Meta.ui.visibility=["app"]`, `:240`)
- `BFF/Api/Mcp/LegalOperations/Email/EmailComposeWidgetResource.cs` + `Sprk.Bff.Api.csproj:328-329` — widget resource and embed
- `BFF/Api/Mcp/LegalOperations/Decisions/SearchDecisionLookupTool.cs` — lookup tool
- `BFF/Api/Mcp/McpIdempotency.cs` — idempotency keys
- `BFF/Services/RecordCreation/RecordCreationService.cs:147`, `RecordTableRules.cs:190/:223`, `Api/ChildRecordEndpoints.cs:485-563` — create path and refusals
- `BFF/Services/Ai/Handlers/DataverseUpdateRecordHandler.cs:195/:232/:514` + `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/DataverseUpdateRecordHandlerTests.cs` — update rules to extract
- `BFF/Infrastructure/Dataverse/IDataverseUserClient.cs:128` — versioned PATCH
- `BFF/Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs`, `Services/Office/OfficeProfileQueue.cs`, `Infrastructure/DI/JobProcessingModule.cs:50` — job handler, producer, registration
- `BFF/Api/Ai/ChatDocumentEndpoints.cs:91/:1118` — Redis file staging pattern; `Api/OBOEndpoints.cs:102`, `DocumentContainerRelocator.AttachFileAsync` — the wizard's file save pipeline (task 022 composes it)
- `BFF/Services/Workspace/MatterPreFillService.cs:155`, `ProjectPreFillService.cs:148` — pre-fill (needs an overload)
- `src/client/widgets/spaarke-email-compose/`, `spaarke-playbook-run/` (`run/useRunController.ts:63`), `widgets/shared/mcp/` — widget template, polling, transport
- UIC `components/CreateMatterWizard/`, `CreateProjectWizard/`, `CreateRecordWizard/` (`types.ts:278` `hideFilesStep`), `components/RecordCardShell/`, `types/serviceInterfaces.ts:56/:171`
- `.github/workflows/publish-bff-artifact.yml:80-85,:253-340`, `ci-tier1-blocking.yml:221-226,:1232-1283` — widget CI
- `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Mcp.*.cs`, `McpWidgetEmbedListGuardTests.cs`, `tests/integration/Mcp.Conformance.Host/`

---

## 3. Implementation Approach

### Phase Structure

```
Phase 0: Foundation and proofs
└─ Spikes and the pre-fill baseline reported to the owner
└─ RecordFieldSets, draft store, show_record + get_record_card, record-card widget (summary) live on dev

Phase 1: Create
└─ Route limit, pre-fill overload + job, persist service, create/draft/lookup/commit tools
└─ Wizard seam fixes + hide-Next-Steps, create widget, dev E2E + routing eval

Phase 2: Update
└─ Frozen-bytes tests, RecordUpdateService extraction
└─ update_record, save_record_changes, card confirm mode, dev E2E + routing eval

Wrap-up: docs, user guidance, test diet
```

### Critical Path

**Blocking Dependencies:**
- 010 RecordFieldSets and 011 draft store BLOCK every tool task.
- 021 pre-fill overload (consolidation-r1) BLOCKS 023 job handler, which BLOCKS 024 create_record and 042 update_record.
- 022 persist service BLOCKS 026 commit and 043 save.
- 027 wizard seam (uac-r2 `$ref` decision) BLOCKS 029 create widget.
- 040 frozen-bytes tests BLOCK 041 extraction, which BLOCKS 042/043.

**High-Risk Items:**
- Create widget bundle size and seam gaps — measured first in 029; escalation if over 3 MB.
- `RecordUpdateService` extraction — frozen-bytes tests before the move.
- Pre-fill speed vs the 15 s goal — baseline in 002; levers with consolidation-r1.

---

## 4. Phase Breakdown

### Phase 0: Foundation and proofs

**Objectives:**
1. Answer the open host questions and measure today's pre-fill.
2. Ship the read path: field sets, draft store, show/get card tools and the summary card.

**Deliverables:**
- [x] 001 Copilot host file spikes (a, b, d) researched; live checks defined for the deploy tasks
- [x] 002 Pre-fill baseline (p50/p95, extraction vs AI, queue delay) reported to the owner
- [x] 003 Field-set columns re-checked on DEV
- [x] 010 `RecordFieldSets` (FR-14) tested against `RecordTableRules`
- [x] 011 Draft store (FR-15)
- [x] 012 `spaarke_show_record` + `spaarke_get_record_card` (FR-07, FR-08) with ledger file
- [x] 013 Record-card widget, summary mode (FR-09), embedded and in CI
- [x] 019 Phase 0 dev deploy, E2E in Chat and Cowork, routing eval

**Inputs**: spec.md, D-005 columns. **Outputs**: `Services/Records/*`, `Api/Mcp/LegalOperations/Records/*`, `src/client/widgets/spaarke-record-card/`, notes.

### Phase 1: Create

**Objectives:**
1. Create a matter or project from Copilot with pre-fill and file save.

**Deliverables:**
- [x] 020 Route body limit 48 MiB (FR-17), agreed with mcp-r2
- [x] 021 Pre-fill overload taking tenant + staged files (consolidation-r1)
- [x] 022 Server-side staged-file save to a record (`StagedDocumentPersistService`, composing the wizard's server file pipeline)
- [x] 023 Pre-fill job handler (FR-03)
- [x] 024 `spaarke_create_record` + `spaarke_get_record_draft` (FR-01, FR-02)
- [x] 025 `spaarke_search_record_lookup` (FR-05)
- [x] 026 `spaarke_commit_record_create` (FR-06)
- [x] 027 Wizard seam fixes + hide-Next-Steps (FR-16)
- [x] 028 Project-matter link route in the BFF; the wizards' `$ref` writes moved onto it (FR-16, part 2)
- [x] 030 Host-staged files and discovery fetch seam in the Create wizards (FR-04, FR-16)
- [x] 029 Create widget (FR-04)
- [x] 039 Phase 1 dev deploy, E2E, spike (d), routing eval, `spaarke-records` skill if needed

**Critical Tasks:** 021 and 027 depend on other projects' decisions — start their coordination first.

### Phase 2: Update

**Deliverables:**
- [x] 040 Frozen-bytes tests of `DataverseUpdateRecordHandler`
- [x] 041 `RecordUpdateService` extraction (FR-13)
- [x] 042 `spaarke_update_record` (FR-10)
- [x] 043 `spaarke_save_record_changes` (FR-12)
- [x] 044 Card confirm mode (FR-11)
- [x] 049 Phase 2 dev deploy, E2E, routing eval

### Wrap-up

- [x] 080 Docs and user guidance (FR-19)
- [x] 090 Project wrap-up (`/test-diet`, lessons, close-out)

---

## 5. Dependencies

### External Dependencies

| Dependency | Status | Risk | Mitigation |
|------------|--------|------|------------|
| Copilot Chat / Cowork file and widget behaviour | Done (`notes/spikes/host-file-spikes.md`) | Medium | Spikes; Chat is text only by decision |
| Azure Service Bus `sdap-jobs`, Redis, Azure OpenAI (dev) | Production | Low | Existing |
| 48 MiB request accepted by hosts and App Service | Done: about 30 MB of files accepted, more refused | Medium | Spike (d) |

### Internal Dependencies

| Dependency | Location | Status |
|------------|----------|--------|
| mcp-r2 ownership of `Api/Mcp/**` | `projects/spaarkeai-mcp-bff-api-r2` | Done |
| consolidation-r1 pre-fill services | `Services/Workspace/*PreFillService.cs` | Done |
| uac-r2 caller-path review, `$ref` decision, dev deploys | `projects/unified-access-control-r2` | Done; deploys moved to the release coordinator |

---

## 6. Testing Strategy

**Unit tests**: each tool (caller/no caller, privilege refusal, reason codes, idempotency, size), `RecordFieldSets` vs `RecordTableRules`, draft store isolation and TTL, job handler idempotency and stage transitions, `RecordUpdateService` frozen bytes, NFR-05 sentinel.

**Integration tests**: ledger ArchTest per tool (`RouteAuthorizationGuardTests.Mcp.Records.cs`), `McpWidgetEmbedListGuardTests`, MCP conformance host, kill switch.

**Widget tests**: jest per widget (`widgetSurface`, progress, confirm rules), bundle-size gate, the 43 existing wizard jest files unchanged.

**E2E**: dev in Chat and Cowork at each phase deploy, with App Insights tool lines; routing eval written up in `notes/`.

---

## 7. Acceptance Criteria

### Technical Acceptance
- **Phase 0:** summary card live on dev in Chat and Cowork; spikes and baseline reported; DEV columns confirmed.
- **Phase 1:** matter and project created from Cowork with a file (pre-filled, progress shown, file saved) and from Chat with text; routing bar met; uac-r2 review done.
- **Phase 2:** title and Assigned To updates saved; not-editable refusal; `record.changed` refusal; update from a file; routing bar met.

### Business Acceptance
- Pre-fill p95 ≤ 15 s, or the owner accepts the measured gap.
- The README graduation criteria all hold.

---

## 8. Risk Register

| ID | Risk | Probability | Impact | Mitigation |
|----|------|------------|---------|------------|
| R1 | Chat gives no file to the tool | High | Low | Text-only pre-fill in Chat (Q9); user guidance |
| R2 | Wizard bundle > 3 MB | Med | High | Measure first in 029; lazy-load steps; escalate |
| R3 | Wizard seam gaps | Med | Med | Fake `IDataService` harness in 027/029 |
| R5 | mcp-r2 owns `Api/Mcp/**` | High | Med | Per-task agreement |
| R6 | Extraction changes chat behaviour | Low | High | 040 frozen-bytes tests first |
| R7 | Routing overlap | Med | Med | Eval each phase; skill if needed |
| R8 | Pre-fill speed | Med | Med | 002 baseline; consolidation-r1 levers |
| R9 | Users ask to change Assigned Attorney | Med | Low | Refusal names the editable fields |
| R11 | 48 MiB request refused by host or App Service | Med | Med | Spike (d); a lower limit and clear guidance |

---

## 9. Next Steps

None. The project is complete.

---

**Status**: Complete
**Next Action**: none; follow-ups in `notes/defer-issues.md`

---

*For Claude Code: This plan provides implementation context. Load relevant sections when executing tasks.*
