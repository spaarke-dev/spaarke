# Resource discovery — project-pipeline Step 2 Part 1 (2026-12-08)

Source: code-mapper (sonnet) inventory, built on `reuse-scan.md` and `codebase-seams-inventory.md`. Read-only. Paths verified to exist unless marked.

## ADRs (concise, `.claude/adr/`)

| ADR | Why |
|---|---|
| ADR-001 minimal API | BFF endpoints |
| ADR-002 thin plugins | No plugins; one owner per invariant; WP-7 bulk entry (Path B, onboarding amendment) |
| ADR-003 authorization seams | Review queue + MCP authorization (not in spec list — add) |
| ADR-004 job contract | Evaluation `IJobHandler` |
| ADR-007 SpeFileStore | Listed in spec |
| ADR-008 endpoint filters | Endpoints |
| ADR-009 Redis caching | Compiled-index cache |
| ADR-010 DI minimalism | Registrations |
| ADR-012 shared components | SpaarkeAi UI + new shared project (add) |
| ADR-013 AI architecture | Interpreter |
| ADR-014 AI caching | Listed |
| ADR-015 AI data governance | Interpreter |
| ADR-016 AI rate limits | Interpreter |
| ADR-017 job status | Run status (add) |
| ADR-018 feature flags | Kill switches |
| ADR-019 ProblemDetails | Errors |
| ADR-021 Fluent | SpaarkeAi UI |
| ADR-024 polymorphic resolver | Listed |
| ADR-028 auth | MCP tools, pollers |
| ADR-029 publish hygiene | Publish size |
| ADR-032 Null-Object kill switch | AI facade |
| ADR-036 background jobs | `IScheduledJob` sweeps |
| ADR-038 testing | **Only at `docs/adr/ADR-038-testing-strategy.md`** |
| ADR-039 closed catalogs | Executor + Decide lane |
| ADR-040 session ledger | Decision Record append-only (add) |
| ADR-041 confirmation policy | Gates |
| ADR-043 AI execution spine | Interpreter |
| ADR-044 GUID canonicalization | Ids (add) |
| ADR-045 communication | Office-notice detector |
| ADR-047 notification spine | Outbox |
| ADR-048 participant index | Email asset match (add) |
| ADR-050 modal shell | Decision wizard |
| ADR-052 workload placement | Sweeps, build host |

## Skills

task-execute, adr-check, code-review (all tasks) · jps-action-create, jps-validate, jps-playbook-design (interpreter) · mcp-tool-handler (MCP tools) · widget-design, fluent-v9-component (SpaarkeAi UI) · dataverse-create-schema, dataverse-deploy, docs-data-model (schema) · bff-deploy (DEV BFF deploys go through the uac-r2 gate session — never run directly) · code-page-deploy · ci-cd (content CI) · test-diet (wrap-up) · docs-architecture · context-handoff · script-aware.

## Knowledge docs

- Constraints: `.claude/constraints/{bff-extensions,jobs,ai,api,data,auth,testing,config}.md`; `.claude/patterns/CAPABILITY-INDEX.md`, `.claude/patterns/INDEX.md` (ai, api, auth, caching, dataverse, testing, ui).
- Architecture: `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`, `SPAARKE-AI-SURFACES-AND-PACKAGING.md`, `SPAARKEAI-DASHBOARD-AND-WIDGET-MODEL.md`, `communication-service-architecture.md`, `communication-intelligence-architecture.md`, `LEGALWORKSPACE-EMBEDDED-MODE-CONTRACT.md` (only if embedding).
- Guides: `docs/guides/ai-guide-consumer-wiring.md`, `BUILD-A-NEW-NARRATIVE-OUTPUT-CONSUMER.md`, `BUILD-A-NEW-WORKSPACE-WIDGET.md`, `HOW-TO-ADD-AN-MCP-TOOL.md`, `HOW-TO-ADD-A-CONSUMER-ROUTING-TYPE.md`, `JPS-AUTHORING-GUIDE.md`, `BUILD-A-NEW-INSIGHT-CARD.md`.
- Standards: `docs/standards/MODAL-DECISION-CRITERIA.md`, `MODAL-DESIGN-SYSTEM.md`, `ASSISTANT-UI-ELEMENT-CRITERIA.md`, `TEST-ARCHITECTURE.md`.
- Data model: `docs/data-model/sprk_ruleset.md`, `docs/data-model/sprk_event-related-tables.md`.

## Canonical implementations to copy

| New surface | Reference |
|---|---|
| Evaluation `IJobHandler` | `Services/Communication/CommunicationPostSendJobHandler.cs:83`; AI-backed: `Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs` |
| `IScheduledJob` sweeps + lease | `Services/Access/SecureRootInheritanceJob.cs:59`; `Infrastructure/Scheduling/RedisScheduledJobLease.cs`; `src/server/shared/Spaarke.Scheduling/ScheduledJobRegistration.cs` (tests `tests/unit/Spaarke.Scheduling.Tests`) |
| Office-notice `IStructuralDetector` | `Services/Communication/Engine/Detectors/CourtEFilingDetector.cs:10`; registered in `Infrastructure/DI/CommunicationModule.cs` |
| AI PublicContracts facade + Null-Object | `Services/Ai/PublicContracts/BriefingAi.cs` + `NullBriefingAi.cs` (also `CommunicationClassificationAi` / `AgreementAi` pairs) |
| MCP tool | `Api/Mcp/LegalOperations/Tasks/CreateTaskTool.cs`, `Tasks/TaskToolSupport.cs`, `Decisions/CompleteDecisionTool.cs`; registration `Api/Mcp/McpToolCatalog.cs` |
| Decide-lane commit (U-01) | `Services/Signals/DecisionCommitService.cs:527` (`CommitAsync`), `DecisionRecordWriter.cs`, `DecisionCapability.Commit.cs`, `ActionSeam.cs`, `DecisionCommitFollowUps.cs` |
| Docketing rule domain | `Services/Signals/RuleDomain.cs:32` (Docketing reserved as 100000002 in a comment; no constant). A second list **does** exist: `PolicyRuleDomains.cs` (control-plane port, #2300). The mapping agent missed it (corrected by the planning pass, 2026-12-08); task 302 updates both lists and adds a parity test |
| Validate-then-save gate | `Services/Signals/PolicyVersionValidator.cs` |
| `sprk_event` write helper | `Api/Events/EventDueAssigneeWrite.cs` |
| New shared project | `src/server/shared/Spaarke.Scheduling/Spaarke.Scheduling.csproj` (+ `src/server/shared/CLAUDE.md`) |
| Connect-shaped poller | **None found** — FR-30 authors the first; follow the Connect contract in design |
| SpaarkeAi widget registration | **Not found by grep** — task must locate it via `docs/guides/BUILD-A-NEW-WORKSPACE-WIDGET.md` |

## Scripts

`scripts/Validate-TaskPoml.ps1` · `scripts/Deploy-BffApi.ps1` (via bff-deploy only) · `scripts/Deploy-CustomPage.ps1` · `scripts/Deploy-NotificationOutboxEntity.ps1` and `Add-*Column.ps1` (additive schema pattern) · `scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1` (closest analogue for policy-store columns) · `scripts/Check-SprkEventTodoFieldDeps.ps1`, `Check-SprkEventFormViewDeps.ps1` · `scripts/check-dataverse-columns.ps1` · `scripts/Test-Deployment.ps1`, `Test-BffDevDeployReadback.ps1` · CI: `.github/workflows/ci-tier1-blocking.yml` (content CI step), `scripts/ci/`.

## Schema gaps (→ schema tasks)

| Entity | Gap |
|---|---|
| `sprk_event` | No rule key, rule version, release, content hash, block id, member key, closure group, source Action, run id, completion outcome. `sprk_source` documented as 0–3; onboarding adds Migration = 4; **this project adds Engine = 5** (never reuse 4) |
| `sprk_eventtype_ref` | Has `sprk_eventtypecode`; no completion-outcome set, no Task-type granularity |
| `sprk_ruleset` | `sprk_scope` has Client / Firm / Record / Firm record; **no Official scope**; no release / version-label / content-hash columns |
| `sprk_policy.sprk_domain` / `RuleDomain` | Docketing (100000002) reserved, not defined; no docketing `RuleType` members |
| `sprk_eventset` | Existence unconfirmed (design §6.7 Phase 0 check) |
| `sprk_rulesimulation` | Does not exist — new table (FR-15) |

## Hot-path and overlap (Steps 1.5, 2 pre-step)

- Open PR #3907 (email filing safety net) edits `Services/Communication/CommunicationService.cs` — coordinate with FR-31.
- BFF / SpaarkeAi shared with: `spaarke-intake-pipeline-r1` (`Services/Communication/**`, `Api/Mcp/**`), `spaarkeai-mcp-bff-api-r1/r2` (`Api/Mcp/**`), `spaarke-ontology-platform-r1` (`Services/Signals/**`, policy store), `unified-access-control-r2` and `field-mapping-server-write-path-r1` (write path), `spaarke-data-onboarding-r1` (`Spaarke.Dataverse` bulk entry), `spaarke-ip-module-r1` (IP tables, fact contract). `/conflict-check` before every BFF PR.
