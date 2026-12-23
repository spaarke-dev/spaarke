# Project Plan: Spaarke Rules Engine R1

> **Last Updated**: 2026-12-08
> **Status**: Ready for Tasks
> **Spec**: `spec.md` · **Design**: `design.md` (v0.5.2) · **Tasks**: `tasks/TASK-INDEX.md` · **Briefs**: `notes/task-briefs.md`

## 1. Executive Summary

**Purpose.** Build a deterministic, versioned and explainable rules engine, and apply it first to US IP docketing. Every deadline must be reproducible from the Action, the asset facts, the rule version and the office calendar. Every outcome carries its stamps and derivation trace.

**Scope.** R1 is design Phases 0–2 (owner, 2026-12-07):
- **Phase 0**: spikes and sizing;
- **Phase 1**: the official-rule spine, US content, executor, sweeps, docket build, USPTO public-API auto docketing and surfaces;
- **Phase 2**: email and document auto docketing with the AI signal interpreter.

Organization rules and AI authoring are R2.

**Timeline estimate.** About 108 tasks of 2–4 hours each, or roughly 55–75 agent-days of execution. Throughput depends on:
- the external gates: IP module tables and engine seam, onboarding's bulk entry and the WP-7 amendment, ontology sign-off, owner environments and keys;
- the review cadence.

The owner's priority is dev and demo as soon as possible. There are no counsel gates.

## 2. Architecture Context

### Design Constraints

- **Purity.** `Spaarke.Rules` has no Dataverse, HTTP, clock or `Sprk.Bff.Api` reference (spec MUST). Time is an input, and outputs are byte-identical for identical inputs (NFR-01).
- **No AI judgment.** AI never computes a date, chooses rules, plans outcomes or detects misses. In R1 an AI result is never green (spec MUST NOT, FR-33).
- **One write path.** Every Dataverse write goes through the BFF write path. Bulk writes use the validate-then-bulk-write entry in `Spaarke.Dataverse` (ADR-002 WP-7, Path B). No plugins, no flows.
- **Placement.** Interactive preview and commit run in the BFF request. The evaluation job, executor, sweeps, pollers and MCP tools run in the BFF. Docket build and impact preview run in a separate Container Apps Job, outside the BFF (D-DK-19, owner 2026-12-23).
- **Identity by code.** Rules, triggers, blocks, closure groups and reporting use codes. Labels are display-only (FR-06, D-DK-28).
- **BFF hygiene.** Every BFF-touching task records its publish-size delta against a fresh master build: ≥ +5 MB needs justification, and 60 MB total is the hard stop. It adds no new HIGH CVE and runs `/conflict-check` before its PR (root CLAUDE.md §10). NodaTime is the only new runtime package expected (NFR-11).

### Key Technical Decisions

| Decision | Choice | Source |
|---|---|---|
| Official rule storage | Content-hashed release bundle in `sprk_storedfile` plus one `sprk_ruleset` manifest row (scope Official). Compiled in-memory index per (tenant, release, settings version) | D-DK-14, FR-13 |
| Rule representation | Closed typed JSON, flat date step list, DMN hit policies; no expression language | design §6.1, FR-01 |
| Date library | NodaTime `LocalDate` in the office time zone (BCL `DateOnly` fallback if Phase 0 fails) | FR-02 |
| Executor seams | `IActionSeam` + `IEventsCapability` for Auto, Confirm and Draft; `DecisionCommitService` + `DecisionActionCatalog` for `decision` closes | U-01 (owner, 2026-12-08) |
| When Tasks exist | Category 1 now; category 2 as a projected timeline computed on read; category 3 only when an Action records the branch; completion Actions declared per Task type outcome | D-DK-27, FR-07, FR-20 |
| Auto docketing | One signal map in the bundle; precedence code → form → title → AI; R1 yellow at best for every channel except manual entry | D-DK-29, D-DK-30 |
| Bulk writes | Onboarding's `IBulkRecordWriter` in `Spaarke.Dataverse` with the `EngineRun` principal; `sprk_source` Engine = 5 (this project's schema task) | ADR-002 WP-7 Path B, U-07 |
| Content home | This repository, `content/docketing/`; migrated and Helios content is DRAFT until verified | owner 2026-12-07 |

### Discovered Resources

From `notes/discovery-2026-12-08.md`, with one correction verified against code on 2026-12-08: `PolicyRuleDomains.cs` **does exist**, at `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs`. It is a port of the BFF allowlist (#2300). FR-15's "both lists" is right.

**Applicable ADRs** (concise copies in `.claude/adr/`; ADR-038 only in `docs/adr/`):

| ADR | One-line summary for this project |
|---|---|
| ADR-001 | Minimal API endpoints; no Functions or Durable Task packages inside `Sprk.Bff.Api`; no Power Platform connector |
| ADR-002 | No Dataverse plugins; one server-side owner per invariant; clients preview only; WP-7 bulk entry (Path B) |
| ADR-003 | Authorization seams for the review queue, admin and MCP endpoints |
| ADR-004 | Job Contract: `IJobHandler`, ids-only payloads, deterministic keys, atomic receive-side claims |
| ADR-007 | Document reads for extraction go through SpeFileStore |
| ADR-008 | Endpoint filters for resource authorization; `.RequireAuthorization()` on groups |
| ADR-009 / ADR-014 | Redis caching (compiled index metadata, expensive AI results) |
| ADR-010 | Concrete registrations, feature modules, Options with `ValidateOnStart()` |
| ADR-012 | Shared UI components for SpaarkeAi widgets and code pages; the shared-project rule (§11 tension) |
| ADR-013 | AI only through BFF PublicContracts facades; rate limits |
| ADR-015 | AI data governance: ids-only queues and logs, no document text in errors |
| ADR-016 | AI rate limits |
| ADR-017 | Job status for evaluation, preview and build runs |
| ADR-018 / ADR-032 | Feature flags and Null-Object kill switches for the AI services |
| ADR-019 | ProblemDetails with a stable `errorCode` on every failure |
| ADR-021 | Fluent UI v9, tokens only, dark mode |
| ADR-024 | Polymorphic regarding: Tasks regard the right; the family stamp comes from `CoreAncestorResolver` |
| ADR-028 | Auth architecture; USPTO keys in Key Vault |
| ADR-029 | BFF publish hygiene and size thresholds |
| ADR-036 | `IScheduledJob` sweeps under the distributed lease, with slots, claims and heartbeats |
| ADR-038 | Testing strategy, KEEP paths and test-diet |
| ADR-039 / ADR-043 | Closed catalogs; the AI capability execution spine (catalog Action + Binding) |
| ADR-040 | The Decision Record is append-only |
| ADR-041 | Confirmation policy for gated writes; fail closed |
| ADR-044 | GUID canonicalization for ids in keys and payloads |
| ADR-045 / ADR-048 | Communication architecture (detector rung, provenance); participant index for asset match |
| ADR-047 | Notification outbox row before any SignalR ping |
| ADR-050 | Canonical modal shell for closing and decision dialogs |
| ADR-052 | Workload placement; the host decision is recorded with signals |

**Skills**:
- `task-execute`, `adr-check`, `code-review`: every task.
- `context-handoff`: checkpoints.
- `script-aware`: before writing any script.
- `jps-action-create`, `jps-validate`, `jps-playbook-design`: the AI signal interpreter Action and Binding.
- `mcp-tool-handler`: the MCP tools.
- `widget-design`, `fluent-v9-component`: SpaarkeAi review queue, timeline, closing UI and decision wizard.
- `dataverse-create-schema`, `dataverse-deploy`, `docs-data-model`: schema tasks.
- `bff-deploy`: DEV BFF deploys, requested from the uac-r2 gate session, never run directly.
- `code-page-deploy`: rules browser and admin pages.
- `ci-cd`: content CI.
- `test-diet`: the 090 wrap-up.
- `docs-architecture`: the engine architecture doc at wrap-up.
- `conflict-check`: before every BFF, SpaarkeAi or CI PR.

**Knowledge docs**:
- Constraints: `.claude/constraints/{bff-extensions,jobs,ai,api,data,auth,testing,config,provisioning,copilot-tenant}.md`, `.claude/rules/bff-hygiene.md`.
- Patterns: `.claude/patterns/CAPABILITY-INDEX.md`, `.claude/patterns/api/{endpoint-definition,endpoint-filters,background-workers,scheduled-jobs,error-handling,service-registration}.md`, `.claude/patterns/ui/{modal-shell,record-modal-selection}.md`.
- Architecture: `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`, `SPAARKE-AI-SURFACES-AND-PACKAGING.md`, `SPAARKEAI-DASHBOARD-AND-WIDGET-MODEL.md`, `communication-service-architecture.md`, `communication-intelligence-architecture.md`, `SPAARKE-FIELD-MAPPING-FRAMEWORK.md`, `SPAARKE-SIDE-PANE-NAVIGATION.md`.
- Guides: `docs/guides/ai-guide-consumer-wiring.md`, `BUILD-A-NEW-NARRATIVE-OUTPUT-CONSUMER.md`, `BUILD-A-NEW-WORKSPACE-WIDGET.md`, `HOW-TO-ADD-AN-MCP-TOOL.md`, `JPS-AUTHORING-GUIDE.md`.
- Standards: `docs/standards/MODAL-DECISION-CRITERIA.md`, `MODAL-DESIGN-SYSTEM.md`, `ASSISTANT-UI-ELEMENT-CRITERIA.md`, `TEST-ARCHITECTURE.md`.
- Data model: `docs/data-model/sprk_ruleset.md`, `docs/data-model/sprk_event-related-tables.md`.

**Reusable code (canonical implementations to copy)**:

| New surface | Copy from |
|---|---|
| Evaluation `IJobHandler` | `Services/Communication/CommunicationPostSendJobHandler.cs`; AI-backed: `Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs` |
| `IScheduledJob` sweeps + lease | `Services/Access/SecureRootInheritanceJob.cs`; `Infrastructure/Scheduling/RedisScheduledJobLease.cs`; `src/server/shared/Spaarke.Scheduling/ScheduledJobRegistration.cs`; sweep shape `Services/Signals/SignalReevaluationJob.cs` |
| Office-notice detector | `Services/Communication/Engine/Detectors/CourtEFilingDetector.cs` + `IStructuralDetector.cs`; registered in `Infrastructure/DI/CommunicationModule.cs` |
| AI facade + Null-Object | `Services/Ai/PublicContracts/BriefingAi.cs` + `NullBriefingAi.cs`; `ICommunicationTriageAi.cs`; thresholds `Configuration/IntakePipelineOptions.cs` (`TriageConfidenceThreshold`; AttachmentClassificationJobHandler deleted by consolidation-r1 task 032); human-only learning `Services/Communication/Engine/AffinityConfirmationRecorder.cs` |
| MCP tool | `Api/Mcp/LegalOperations/Finance/GetMatterFinanceTool.cs`, `Tasks/CreateTaskTool.cs`, `Tasks/TaskToolSupport.cs`, `Decisions/CompleteDecisionTool.cs`; `Api/Mcp/McpToolCatalog.cs` |
| Decide-lane commit (U-01) | `Services/Signals/DecisionCommitService.cs` (`CommitAsync`), `Services/Signals/Actions/DecisionActionCatalog.cs`, `Services/Signals/DecisionRecordWriter.cs` |
| Field writes / events | `Services/Ai/PublicContracts/IActionSeam.cs`; `Services/Events/EventsCapability.cs`; `Api/Events/EventDueAssigneeWrite.cs` |
| Policy store + validation | `Services/Signals/RuleDomain.cs`, `RuleBodySchemaValidator.cs`, `PolicyVersionValidator.cs`, `PolicyScopeResolver.cs`; control-plane copy `PolicyRuleDomains.cs` |
| Dry-run counting | `Services/Finance/Procedures/AffectedInvoiceCounter.cs` |
| Intake harness | `Services/Intake/Harnesses/IntakeHarnessRegistry.cs`, `Nda/NdaIntakeHarness.cs` |
| Asset match rungs | `Services/Communication/IncomingAssociationResolver.cs`, `Engine/Rungs/IdentifierReverseLookupRung.cs`, `Engine/Rungs/AiClassificationRung.cs` (and IP module task 033's office-number rung) |
| New shared project + test project | `src/server/shared/Spaarke.Scheduling/` + `tests/unit/Spaarke.Scheduling.Tests/` |
| Additive schema script | `scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1`; `scripts/Deploy-NotificationOutboxEntity.ps1`; `scripts/Add-*Column.ps1` |
| Console widget | `src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/register-workspace-widgets.ts`; queue shape `ReconciliationWorkspaceWidget.tsx` |
| Decision wizard | `src/client/shared/Spaarke.UI.Components/src/components/DecisionWizard/` (`DecisionWizard.tsx`, `DecisionWizardHost.tsx`, `decisionWizardLauncher.ts`) |
| Rules browser shape | `src/solutions/RuleReview/` (eBilling rule review code page) |
| Connect-shaped poller | None exists; FR-30 authors the first one (design §9.3) |

**Scripts**: `scripts/Validate-TaskPoml.ps1`, `scripts/check-task-status-drift.ps1`, `scripts/Deploy-BffApi.ps1` (only via `/bff-deploy` through the uac-r2 gate), `scripts/Deploy-CustomPage.ps1`, `scripts/Deploy-SpaarkeAi.ps1`, `scripts/check-dataverse-columns.ps1`, `scripts/Check-SprkEventTodoFieldDeps.ps1`, `scripts/Check-SprkEventFormViewDeps.ps1`, `scripts/Test-Deployment.ps1`, `scripts/Test-BffDevDeployReadback.ps1`. CI: `.github/workflows/ci-tier1-blocking.yml`, `scripts/ci/`.

## 3. Implementation Approach

### Phase Structure

| Phase | Tasks | Goal | Gate |
|---|---|---|---|
| 0 — Spikes and sizing | 001–018, plus the Phase 0 scope items 100, 103, 104, 204 | Schema v1, edge cases green, migration coverage known, policy-store and IP alignment, extraction (D-DK-17) and volume (D-DK-19) decided | Owner + ontology accept schema v1; 38 edge cases green; notes of FR-40 present |
| 1 — Official-rule spine | Workstreams A (100–115), B (200–212), C (300–306), D (400–420), E Phase 1 (500–504), F (600–608), deploys 700–707 | Engine running in DEV with the US draft pack, executor, sweeps, docket build, USPTO yellow auto docketing, surfaces | US golden 100%; DEV demo of criteria 3, 4, 5, 9, 10, 11 |
| 2 — Email and documents | E Phase 2 (505–513), deploys 710–711 | Office-notice emails and documents become yellow candidates; AI interpreter calibrated, never green | Criteria 6 and 7; extraction and interpreter evals CI-gated |
| Wrap-up | 090 | Quality gates, test-diet, docs, archive | All tasks done |

Workstream numbering: A core `Spaarke.Rules` 100s · B content, migration and release 200s · C data and schema 300s · D execution 400s · E intake 500s · F surfaces 600s · deploy and verify 700s · wrap-up 090.

### Critical Path

```
100 → 103 → 104 → 107 → 200 → 201 → 210 → 401 → 402 → 403 → 405 → 406 → 410 → 603 → 703 → 705 → 710 → 711 → 090
```

External gates on this path:
- 405, 406 and 410 wait for IP module tasks 062, 063, 034, 036, 037 and 064;
- 210 waits for ontology sign-off through 302.

Off-path but long:
- **Content chain**: 003 → 004 → 005 → 203 → 205/207/208 → 209 → 212 → 702.
- **Volume chain**: 014 → 015 → 016 → 017 (D-DK-19) → 414/415 → 416. It also waits on onboarding 002, 003, 014, 015, 016 and the WP-7 merge.

## 4. Phase Breakdown

### Phase 0: Spikes and sizing (FR-40)

**Objectives**:
- freeze schema v1;
- prove the date arithmetic against the 38 edge cases plus the R5 and R6 extensions;
- measure migration coverage on US, EP and PCT;
- settle the policy-store fit and the IP fact fixtures;
- decide the extraction engine (D-DK-17) and the build host (D-DK-19).

| Deliverable | Task | Output |
|---|---|---|
| Rule schema v1 (rules, catalog, signal map, calendars, parameters) | 001 | `content/docketing/schema/*.schema.json`, `notes/schema-v1.md` |
| Date edge-case golden corpus (38 + R5/R6 extensions) | 002 | `content/docketing/golden/date-edge-cases/` |
| Migration spike steps 0–3, 4–7, 8–10, 11 | 003, 004, 005, 006 | `src/server/tools/Spaarke.Rules.Migration/`, `content/docketing/migration/reports/`, `content/docketing/drafts/spike/`, `notes/migration-spike.md` |
| NodaTime on .NET 10 | 007 | `notes/nodatime-net10.md` |
| Todo-rules fit | 008 | `notes/todo-rules-fit.md` |
| Policy-store fit with ontology sign-off | 009 | `notes/policy-store-fit.md` |
| Block id (`sprk_EventSet` vs column) and field-write inventory | 010 | `notes/block-id-and-field-writes.md` |
| IP fact fixtures (contract 1.2.0) and open-question alignment | 011 | `content/docketing/golden/facts/`, `notes/ip-contract-alignment.md` |
| Labelled synthetic notice corpus | 012 | `tests/fixtures/docketing/notices/` |
| Extraction probe (D-DK-17) | 013 | `notes/extraction-probe.md` |
| Volume model, synthetic portfolio, M1–M9, D-DK-19 | 014–018 | `notes/volume-sizing.md`, SPAARKE-DATA-CLI scenario |
| Date library and calendars (spec Phase 0 scope) | 100, 103, 104, 204 | `src/server/shared/Spaarke.Rules/`, `content/docketing/calendars/` |

**Inputs**:
- the decoded legacy tables at `C:\code_files\spaarke-rules-legacy-data\legacy-json\` (outside the repo; never open any `tblAppToken*`, `tblUserInfo*` or `Sessions*` file);
- the Helios files at `C:\code_files\helios ip platform`;
- IP fact contract 1.2.0;
- the onboarding Phase 0 harness and generator.

**Outputs**: the FR-40 notes, with D-DK-17 and D-DK-19 recorded in design §17 before tasks 414, 415, 416, 506 and 508 start.

**Dependencies**:
- owner: perf environment (A7), Excel report (U-10), Content Understanding resource if chosen;
- ontology owner: sign-off for 009;
- onboarding: 002, 003, 004 and 014.

### Phase 1: Official-rule spine

**Objectives**: run the engine in DEV with the US draft pack, end to end. Recorded and auto-docketed Actions become stamped Tasks. Closures, decisions, sweeps, recalculation, impact preview, docket build and admin controls work. USPTO ODP and TSDR events reach the review queue as yellow candidates.

| Workstream | Tasks | Key deliverables |
|---|---|---|
| A — core | 100–115 | Model + canonical hash, catalog model, validator, plan + trace, evaluator, rule types, CycleSchedule, static analysis (two parts), explanation, property/mutation suites, projected timeline, signal-map resolver |
| B — content | 200–212 | Content CLI, bundle builder, content CI, migration tool (all jurisdictions), calendars, US pack (patents, maintenance fees, trademarks, designs), US signal map and catalog, release import and compiled index, first US draft release |
| C — data | 300–306 | `sprk_event` columns, `sprk_eventtype_ref` codes, policy-store extensions + reader isolation, `sprk_rulesimulation` + settings rows, provisioning seeders, engine write invariants, reminder override table |
| D — execution | 400–420 | Fact resolver, evaluation job, executor core, outcomes, IP integration, family creation, interactive path, closures, decisions, sweeps, recalculation, impact preview, docket build, admin, provenance, timeline |
| E — intake (Phase 1 part) | 500–504 | Candidate Action contract and gate, review-queue backend, ODP and TSDR pollers, reconciliation sweep |
| F — surfaces | 600–608 | Review queue + card, timeline + provenance, closing UI, decision wizards, MCP tools, rules browser, admin page, docket build UI |
| Deploy | 700–707 | Schema, BFF (two drops), bundle import, client surfaces, USPTO keys, Copilot connector exposure, DEV verification |

**Inputs**: Phase 0 notes, the IP module tables and engine seam, onboarding's bulk entry and contracts, and the ontology agreements.

**Outputs**: a running DEV engine and the US draft release `2027.Q1-draft`.

**Dependencies**:
- IP module tasks 033, 034, 036, 037, 041, 061, 062, 063, 064;
- onboarding tasks 010 (WP-7 merged), 014, 015, 016, 056, 063;
- the uac-r2 deploy gate;
- owner OK for every live change.

### Phase 2: Auto docketing from email and documents

**Objectives**: office-notice emails, attachments, associate reports and client instructions become yellow or red candidates through the signal map and the AI signal interpreter. Dual-path verification and calibrated per-Action-type thresholds apply.

| Deliverable | Tasks |
|---|---|
| Office-notice detector + asset match | 505 |
| Field extraction (engine from D-DK-17) | 506 |
| Interpreter JPS Action + Binding, facade, checks, calibration and eval gate | 507, 508, 509 |
| Dual-path verification | 510 |
| Docketing intake harness | 511 |
| Top-10 signal-map coverage (draft content) | 512 |
| Coverage and KPI reporting | 513 |
| Deploy and verify | 710, 711 |

**Dependencies**:
- D-DK-17 decision (013);
- PR #3907 on `CommunicationService.cs`;
- IP module task 033;
- `spaarke-intake-pipeline-r1` (harness only);
- owner OK for JPS rows, flags and any Content Understanding resource.

### Wrap-up

Task 090: code-review and adr-check over all project code, `/test-diet`, `/repo-cleanup`, README and plan to Complete, lessons learned, the engine architecture doc (`docs-architecture`), and `/devops-project-archive`.

## 5. Dependencies

### External Dependencies

| Dependency | Needed by | Status |
|---|---|---|
| `spaarke-ip-module-r1`: tables, fact read model (061), engine seam (062), renewal endpoint (063), pay/abandon (064), family wizard (036/037), purpose key (034), office-mail rung (033), Console IP section (041) | 400 (live reader), 405, 406, 410, 505, 601 | IP Phase 1 in progress; seam tasks in its Phase 3. Core runs on fact fixtures until then (A8) |
| `spaarke-data-onboarding-r1`: WP-7 amendment (010), `IBulkRecordWriter` (014), invariant registry (015), `MigrationGuard` (016), crosswalk snapshot (056), batch signals (063), generator (002), throughput harness (003, 004) | 015–017, 415–417 | WP-7 awaiting field-mapping-r1 review + owner approval |
| `spaarke-ontology-platform-r1`: Docketing domain, Official scope, record-time columns, domain-conditional required columns, D-27 / D-63 | 009, 302, 303, 305 | Agreement to obtain (U-06) |
| `spaarke-intake-pipeline-r1` | 511 (harness only) | No other `Services/Intake/**` change until its Phase 1 closes |
| Owner | Perf environment (A7, 016–018), Excel report (U-10, 006), USPTO ODP account + TSDR key (704), Content Understanding approval (013/710), every live DEV change | Open |
| USPTO ODP / TSDR terms and rate limits (U-12) | 502, 503, 704 | Open |
| Historical US dockets (U-13) | 211 | Open |

### Internal Dependencies

- `Spaarke.Rules` is consumed by the BFF, the content CLI and CI, and the migration tool. A separate build host may consume it too.
- The release bundle feeds the rule store adapter (210). The compiled index feeds the interactive path, jobs, sweeps, MCP tools and surfaces.
- Task 210 creates `Infrastructure/DI/RulesModule.cs` and `Api/Rules/RulesEndpoints.cs`. Each later task owns only its own area file.

## 6. Testing Strategy

- **Core** (`tests/unit/Spaarke.Rules.Tests/`, precedent `Spaarke.Scheduling.Tests`; KEEP-path question in CLAUDE.md §6):
  - golden cases from `content/docketing/golden/`;
  - property and metamorphic tests (CsCheck or FsCheck) and offset mutation tests;
  - static-analysis fixtures, each with a must-fire and a must-not-fire case;
  - explanation snapshot tests.
- **Content CI**: the content CLI runs validate → analyze → golden → mutation → bundle build on every PR touching `content/docketing/**` or `src/server/shared/Spaarke.Rules/**`. Two builds of the same commit produce the same hash.
- **BFF** (ADR-038 KEEP paths):
  - endpoints in `tests/integration/contract/Rules/`;
  - write paths and rollback in `tests/integration/data-mutation/Rules/`;
  - tenant and reader isolation in `tests/integration/tenant/Rules/`;
  - dispatch spine in `tests/integration/seam/Rules/`;
  - pure BFF logic in `tests/unit/domain/Rules/`;
  - guards in `tests/Spaarke.ArchTests/`.
- **AI**: the labelled corpus eval (extraction and interpreter) is CI-gated with a ratchet and re-run on any model, prompt or analyzer change (NFR-08).
- **Volume**: M1–M9 in `notes/volume-sizing.md`. M9 is re-measured after the interactive path ships (018).
- **UI**: jest and testing-library per component, plus `<ui-tests>` (dark mode and console errors) run by `task-execute` Step 9.7.

## 7. Acceptance Criteria

### Technical Acceptance

Spec success criteria 1–15 (README "Graduation Criteria"), verified as follows:

| # | Verified by |
|---|---|
| 1, 2, 13 | Content CI run (202, 212) |
| 3, 4, 5, 9, 10, 11 | Integration tests + DEV demo (705) |
| 6, 7 | Recorded-fixture integration tests + eval report (509, 711) |
| 8 | `notes/volume-sizing.md` (016–018) and the docket build run on the Mid profile (416) |
| 12 | Reader isolation test (302) |
| 14 | Phase 0 notes + design §17 (013, 017) |
| 15 | Task notes of every BFF task |

### Business Acceptance

- A docketer records a US office action and sees its block of Tasks, each with a "show me where this came from" view and a "draft — not counsel-verified" label.
- An administrator previews the impact of a release or toggle before applying it.
- A USPTO event and a notice email reach the review queue as one de-duplicated yellow item with the Tasks it will create.

## 8. Risk Register

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Date-arithmetic defect produces wrong legal dates | Medium | High | Opus on 103, 104, 107, 109, 113; 38+ edge cases; property and mutation tests; engine/date/calendar versions stamped |
| Inferred closure groups close a live deadline | Medium | High | Inferred closures run in `confirm` mode until reviewed; `firstCompletes` authored new; verify list on reopen |
| Migrated content mistaken for verified | Medium | High | Assurance tier in the bundle and on every surface; never label migrated or Helios content verified |
| IP module seam late | High | Medium | Fact fixtures and a fixture reader; integration tasks gated; IP stub engine contract followed |
| WP-7 amendment not merged before docket build | Medium | Medium | 416 hard-gated on the merge; 415 builds the evaluation half first |
| Docket build or impact preview slows daily use or misses its target | Low–Medium | Medium | D-DK-19 (2026-12-23): both run in a separate Container Apps Job; Dataverse load is throttled, and both are re-measured on a customer-sized environment before go-live |
| Policy-store coupling breaks Signals or Billing | Low | High | Reader isolation test with seeding proof; additive changes under ontology review |
| AI interpreter misclassifies the trigger event | Medium | High | Deterministic rungs first; closed candidate set; quote verification; post-checks force red; never green; calibrated thresholds |
| Hot-path collisions (Communication, MCP, Signals, `Spaarke.Dataverse`, SpaarkeAi) | High | Medium | `/conflict-check` before every PR; PR #3907 coordination for 505; per-area DI and endpoint files |
| Office API churn (USPTO) | Medium | Medium | One connector per API, contract tests with recorded fixtures, reconciliation sweep |
| Publish-size growth | Low | Medium | NodaTime only; delta per task; 60 MB hard stop |

## 9. Next Steps

1. Commit the generated artifacts (main session), then write the POMLs from `notes/task-briefs.md` and run `scripts/Validate-TaskPoml.ps1`.
2. Start Wave 1 (001, 002, 003, 007, 010, 011, 012, 014, 100). None of it needs owner input or a live change.
3. Send the ontology owner the policy-store-fit request when 009 is drafted. Send the IP module session the alignment note from 011.

## 10. References

- Spec: `spec.md` · Design: `design.md` · Discovery: `notes/discovery-2026-12-08.md` · Reuse scan: `notes/reuse-scan.md` · Seams inventory: `notes/codebase-seams-inventory.md`
- Reviews: `notes/review-legacy-rules-2026-12.md` (§4 migration spike plan), `notes/review-helios-docketing-2026-12.md` (§10, §11), `notes/legacy-ip-rules-inventory.md`
- Research: `notes/research-rules-ai-ipdata-2026-12.md` (§3.3 edge cases), `notes/research-microsoft-platform-2026-12.md`
- Sister projects: `C:\code_files\spaarke-wt-spaarke-ip-module-r1\projects\spaarke-ip-module-r1\notes\ip-fact-contract-v1.md` (1.2.0); `C:\code_files\spaarke-wt-spaarke-data-onboarding-r1\projects\spaarke-data-onboarding-r1\notes\invariant-registry-contract.md` (rev. 2)
