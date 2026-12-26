# Project Plan: Spaarke Data Onboarding R1

> **Last Updated**: 2026-12-07
> **Status**: Ready for Tasks
> **Spec**: `spec.md` (in the project folder)

---

## 1. Executive Summary

**Purpose**: Give Spaarke one repeatable, measured, reversible way to bring a new customer's existing records in at volume. Legacy docket naming is translated accurately, and nothing a migration loads fires as live work until the batch is released.

**Scope**:
- A staged pipeline (extract → profile → map → validate → approve → load → verify → signal → release) in a Container Apps Job, with Blob or customer SQL staging.
- A mapping and transformation layer with registries, lineage and Correction batches.
- The **legacy docket crosswalk** with its own customer sign-off gate, and the old docket import.
- A shared bulk write path in `Spaarke.Dataverse` with the write-path owners' invariants (WP-7 amendment), `MigrationGuard` and batch signals.
- Phase 0 research and a measured volume test that settle the defaults.

**Timeline**: 7 phases plus wrap-up | **Estimated Effort**: 70–95 days of task work (about 45–55 tasks at 2–4 h of agent time each, plus owner gates and live measurement windows)

---

## 2. Architecture Context

### Design Constraints

**From ADRs** (must comply):
- **ADR-002 / WP-7**: no plugins; one owner per invariant; the bulk path runs the same owner code. WP-7 is amended (T1, Path B) before or with the dependent code.
- **ADR-052**: the pipeline runs in a Container Apps Job; the job never references `Sprk.Bff.Api`; shared logic goes in `src/server/shared/*`; no hand-rolled timer `BackgroundService`.
- **ADR-004 (+A2)**: Job Contract envelope for batch signals; atomic receive-side idempotency (a conditional upsert on batch id plus signal type); correlation ids; ids only, no row data.
- **ADR-017 / ADR-019**: every batch status transition is persisted; stable error codes; ProblemDetails.
- **ADR-001 / ADR-008 / ADR-010**: Minimal API admin group with `.RequireAuthorization()` and endpoint filters; feature-module DI registering concretes; Options with `ValidateOnStart()`.
- **ADR-028**: managed identity and Entra-only SQL; no secrets; dedicated identities need approval (given, D-ON-05).
- **ADR-015**: AI crosswalk suggestions are opt-in and use labels only.
- **ADR-024**: polymorphic regarding stamps on migrated children. **ADR-044**: GUID canonicalisation. **ADR-036**: reconcile jobs run check-only in verify. **ADR-038**: testing strategy; the volume test is a recorded measurement, not CI.

**From Spec**:
- No Dataverse write before the batch is Approved (FR-01, FR-03).
- 100% of open docket tasks are Confirmed or Custom before a Main batch is Validated (FR-22, NFR-11).
- No table-name branching in the pipeline; descriptors only (FR-11).
- No customer data in the repository, dev environments, CI, logs, telemetry or AI prompts (NFR-07).
- BFF publish-size delta measured on each BFF-touching task (NFR-10; ≤ 60 MB).

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| Bulk-message primitives on `IGenericEntityService`; writer on top in `Spaarke.Dataverse` (assumed) | Extend over duplicate (§11) | Rate-card import moves later (follow-up) |
| New `sprk_importbatch`; stage runs as `sprk_processingjob` rows (assumed) | A batch outlives its runs and needs cutover, approvals and counts | `sprk_processingjob` gains a job type and a batch lookup |
| Invariant extraction only for the tables R1 writes (assumed) | Limits the T1 blast radius | Non-pure owners are reconcile-only |
| Crosswalk lives inside the mapping engine | It is a richer code list, not a separate tool | One versioning and lineage model |
| Staging behind `IStagingStore` (Blob + SQL) | Owner wants both (D-ON-06) | The parity test is a gate |
| Keys always; deterministic GUIDs only if faster in Phase 0 | D-ON-07 | Phase 0 settles it |

### Discovered Resources

**Applicable ADRs**: ADR-001, ADR-002, ADR-004, ADR-008, ADR-010, ADR-015, ADR-017, ADR-019, ADR-024, ADR-028, ADR-036, ADR-038, ADR-044, ADR-052 (concise versions in `.claude/adr/`).

**Applicable Skills**:
- `.claude/skills/dataverse-create-schema/`: `sprk_importbatch`, landing columns, alternate keys, choice values via the Web API.
- `.claude/skills/azure-deploy/`: Bicep modules for the job, staging and the SQL repository.
- `.claude/skills/bff-deploy/`: admin endpoints and guard checks to DEV (through the uac-r2 gate session; memory: never deploy directly).
- `.claude/skills/adr-check/`, `.claude/skills/code-review/`: the quality gates in task-execute.
- `.claude/skills/script-aware/`: reuse scripts before writing new ones.
- `.claude/skills/project-defer-issue-tracking/`: file deferred work in notes and on GitHub.

**Knowledge and guides**:
- `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`: WP-1 to WP-8; WP-7 amendment target.
- `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`, `docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md`: create-time derivations reused by the mapping engine.
- `docs/guides/DATAVERSE-HOW-TO-CREATE-UPDATE-SCHEMA.md`: schema changes (unmanaged solutions).
- `docs/guides/BACKGROUND-JOBS-ADMIN-GUIDE.md`: jobs, the reconcile jobs, check-only scoping.
- `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`: stamp provisioning, the opt-in flags.
- `.claude/constraints/bff-extensions.md`: Placement Justification and publish size.
- `.claude/constraints/provisioning.md`: Key Vault and identity lifecycle (the migration identity).
- `.claude/patterns/api/endpoint-definition.md`, `endpoint-filters.md`, `service-registration.md`, `background-workers.md`, `provisioning-pipeline.md`; `.claude/patterns/auth/managed-identity-resource-rbac.md`, `service-principal.md`.
- `docs/adr/ADR-038-testing-strategy.md`, `docs/standards/TEST-ARCHITECTURE.md`.
- `notes/research-dataverse-bulk-load-2026-12.md`: bulk messages, limits, DOP, keys, rollback.

**Reusable Code** (canonical implementations to copy):
- `src/server/services/Sprk.Intake.EngineJob/` (Dockerfile, Program, identity) + `infrastructure/bicep/modules/intake-engine-job.bicep` + `intake-staging-storage.bicep`, wired opt-in in `infrastructure/bicep/customer.bicep`.
- `src/server/api/Sprk.Bff.Api/Services/Intake/Engine/IntakeEngineContract.cs`, `IntakeEngineDispatcher.cs`, `IntakeEngineStaging.cs`.
- `src/server/shared/Spaarke.Dataverse/IGenericEntityService.cs`, `DataverseServiceClientImpl.cs` (`BulkUpdateAsync` about line 3338; `RetrieveByAlternateKeyAsync`).
- `src/server/api/Sprk.Bff.Api/Services/Finance/RateCardImportService.cs` (validate-then-chunk).
- `src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.cs`, `Services/Dataverse/CoreAncestorResolver.cs`, `Services/Dataverse/FieldMapping/CreateTimeFieldMapping.cs` (invariant owners).
- `src/server/api/Sprk.Bff.Api/Api/Admin/IntakeRunsAdminEndpoints.cs`, `Services/Signals/DecisionRecordWriter.cs`.
- `src/server/api/Sprk.Bff.Api/Services/Ai/Membership/IdentityNormalizationService.cs`.
- `scripts/seed-data/reference/packs/legal-standard/*.json` (descriptor row shape).
- `src/server/api/Sprk.Bff.Api/Services/Finance/Submission/ExtractionProvenance.cs` (provenance naming).

**Scripts**: `scripts/README.md` (seed and schema scripts, e.g. `Setup-InsightsEngineSchema.ps1` as the pattern for an idempotent schema script).

**Dataverse schema findings** (`spaarkedev1`, 2026-12-07):
- `sprk_importbatch` is **missing**: schema task.
- `sprk_processingjob` exists (`sprk_jobtype` 0–7, `sprk_stages`, `sprk_stagestatus`, `sprk_stagingblobprefix`, `sprk_idempotencykey`). It needs an "Onboarding stage" job type and a `sprk_importbatch` lookup.
- `sprk_event.sprk_source` exists (User = 0 in use); it needs a **Migration** value plus a legacy type label column.
- Landing columns and alternate keys are absent on every target table.

---

## 3. Implementation Approach

### Phase Structure

```
Phase 0: Research and measure
└─ Expectation research, Microsoft entitlement ask, reserved-char test, writer prototype, synthetic generator, volume test
Phase 1: Platform foundation
└─ Schema (importbatch, landing columns, keys, choice values), bulk primitives + writer, invariant registry (T1 + WP-7), MigrationGuard, job host + Bicep, IStagingStore
Phase 2: Mapping, validation and lineage
└─ Registries/descriptors, adapters + canonical format, mapping engine, code lists, validation report, approval gate, lineage + Correction batches
Phase 3: Legacy docket crosswalk
└─ Crosswalk model, profiling, suggestions, sign-off gate, legacy labels, template promotion, rules-engine handover
Phase 4: Cutover
└─ Users map, Pre-load/Main/Delta, verify, release/rollback, signals, retention, SQL repository access, rehearsal
Phase 5: IP records
└─ IP descriptors/invariants (after IP schema), IP docket load, ImportBatchLoaded → docket build contract test
Phase 6: Sources and operators
└─ Runbook + operator scripts + model-driven views; source templates (blocked by D-ON-04)
Wrap-up (090)
```

### Critical Path

**Blocking Dependencies:**
- Phase 1 schema (landing columns, keys on **empty** tables, `sprk_importbatch`) BLOCKS every load task.
- Bulk primitives on `IGenericEntityService` BLOCK the bulk writer, which BLOCKS the volume test (Phase 0 measurement) and every load stage.
- Invariant extraction (T1) is BLOCKED BY the WP-7 amendment agreement and by `field-mapping-server-write-path-r1`'s `RecordCreationService` work landing.
- The crosswalk sign-off gate (Phase 3) BLOCKS the Main batch (Phase 4).
- Phase 5 is BLOCKED BY the `spaarke-ip-module-r1` schema. The source templates in Phase 6 are BLOCKED BY D-ON-04.

**High-Risk Items:**
- Throughput below target. Mitigation: Phase 0 measurement before any commitment; pre-load plus delta.
- Crosswalk accuracy. Mitigation: profiling evidence, planted naming variants in the synthetic data, and a separate customer sign-off.
- T1 collision with the write-path project. Mitigation: sequence after it, and fall back to reconcile-only.

---

## 4. Phase Breakdown

### Phase 0: Research and measure

**Objectives:**
1. Learn what Dataverse throughput to expect, and get Microsoft's position on the request entitlement (FR-31).
2. Measure M-ON-1 to M-ON-12 on a customer-sized dev environment with source-shaped synthetic data (FR-32).

**Deliverables:**
- [ ] `notes/dataverse-throughput-expectations.md` and the Microsoft entitlement request drafted for the owner to send.
- [ ] A reserved-character test for alternate keys (SDK key attributes and `@odata.id` in `UpsertMultiple`).
- [ ] A source-shaped synthetic generator in `SPAARKE-DATA-CLI` (Small / Mid / Large; planted defects; docket naming variants).
- [ ] A bulk writer prototype on existing tables, then `notes/volume-test.md` with decisions (batch size, DOP, staging default, key strategy, second identity).

**Critical Tasks:** the expectation research MUST BE FIRST (owner: "we need to do research to understand dataverse expectations").

**Inputs**: research note, customer-sized dev environment (D-ON-09). **Outputs**: two notes files, the generator, measurements.

### Phase 1: Platform foundation

**Objectives:**
1. Land the schema and the shared bulk write path with the invariants.
2. Stand up the job host, staging and the suppression guard.

**Deliverables:**
- [ ] `sprk_importbatch` table; landing columns, alternate keys and the batch lookup on the R1 tables; `Migration` on `sprk_event.sprk_source`; a legacy label column on `sprk_event`; "content not migrated" on `sprk_document`; the `sprk_processingjob` job type and lookup; data-model docs (FR-02, FR-13, FR-17, FR-19, FR-23).
- [ ] Bulk-message primitives on `IGenericEntityService`, and the `IBulkRecordWriter` with ledger and resume (FR-14).
- [ ] The WP-7 amendment, the invariant registry, and extraction with parity tests (FR-15).
- [ ] `MigrationGuard` plus consumer checks plus the ArchTest with a ratchet baseline (FR-19).
- [ ] `Sprk.Onboarding.Job` skeleton, its Bicep module and identity, and the migration application user script (FR-29).
- [ ] `IStagingStore` Blob, plus the SQL implementation and Bicep module (FR-25, FR-26).

**Critical Tasks:** schema first (keys on empty tables); primitives before the writer; WP-7 before extraction.

### Phase 2: Mapping, validation and lineage

**Deliverables:**
- [ ] Registries and table descriptors, a descriptor-vs-metadata test, and a no-table-name ArchTest (FR-11).
- [ ] Source adapters (CSV, Excel, JSON, SQL) and the canonical import format generated from the descriptors, with a drift check (FR-12).
- [ ] The mapping definition schema, versioning and diff; the closed transform list; code lists; load order (FR-06 to FR-08).
- [ ] Validation checks and the report (FR-09); users and owners mapping (FR-10).
- [ ] Batch state machine and the approval endpoint with a Decision Record (FR-02, FR-03).
- [ ] The lineage store and Correction batches with user-edit conflicts (FR-27).

### Phase 3: Legacy docket crosswalk

**Deliverables:**
- [ ] The crosswalk model inside the mapping definition: key, context, target, status, confidence, evidence (FR-20).
- [ ] Profiling with counts, the open/completed split and date-offset distributions; deterministic and offset-based suggestions; opt-in AI suggestions (FR-21).
- [ ] The crosswalk sign-off endpoint, the coverage gate and Decision Record (FR-22, NFR-11).
- [ ] Legacy labels on migrated events, shown on the form and grid (FR-23).
- [ ] Template promotion; Correction on a crosswalk change; the crosswalk handed to the rules engine with `ImportBatchLoaded` (FR-24).

### Phase 4: Cutover

**Deliverables:**
- [ ] Pre-load, Main and Delta batches; delta by etag (FR-04).
- [ ] Verify: counts, read-back, check-only reconcile, search lag (FR-16).
- [ ] Release and rollback (permanent delete), and the batch signals with a contract test (FR-05, FR-18).
- [ ] Retention lifecycle (FR-28); the SQL repository access model (FR-26).
- [ ] An end-to-end rehearsal cutover on Mid synthetic data, measured against the NFRs.

### Phase 5: IP records

**Deliverables:**
- [ ] IP table descriptors and invariants, registered by or with the IP module, once its schema is stable.
- [ ] A Mid synthetic IP portfolio loaded; a cross-project contract test from `ImportBatchLoaded` to the docket build.

### Phase 6: Sources and operators

**Deliverables:**
- [ ] Operator runbook, scripts, model-driven views, and a second-person rehearsal (FR-30).
- [ ] Source templates and crosswalk templates for the first named source systems (blocked by D-ON-04).

### Wrap-up (090)

- [ ] `/test-diet`, docs (architecture doc for onboarding, data-model docs, the WP-7 text), lessons learned, and the project close.

---

## 5. Dependencies

### External Dependencies

| Dependency | Status | Risk | Mitigation |
|------------|--------|------|------------|
| Microsoft account team (entitlement position, reference figures) | Not started | Medium | Blocks only the first customer load |
| Customer-sized dev environment and capacity (D-ON-09) | Not started | Medium | Phase 0 can start the generator and prototype first |
| Azure SQL resource type approval (D-ON-06) | Pending | Low | Blob store runs everything; the SQL store waits |

### Internal Dependencies

| Dependency | Location | Status |
|------------|----------|--------|
| `field-mapping-server-write-path-r1` (`RecordCreationService`) | `projects/field-mapping-server-write-path-r1` | In progress; sequence T1 after it |
| `spaarke-rules-engine-r1` (vocabulary, docket build, D-DK-22) | its own worktree | Design |
| `spaarke-ip-module-r1` (IP schema) | its own worktree | Design |
| `spaarke-ontology-platform-r1` (landing contract ISS-007) | `projects/spaarke-ontology-platform-r1` | Initialized |
| `customer-provisioning-orchestration-r1` (stamp Bicep) | its own worktree | In progress |
| `unified-access-control-r2` (ownership rules) | its own worktree | Executing |
| `spaarke-intake-pipeline-r1` (job precedent; shares `Api/Admin`, `Services/Jobs`) | its own worktree | In progress |

---

## 6. Testing Strategy

**Unit tests**: transforms, code lists, descriptor validation, the crosswalk matcher, invariant parity, the batch state machine, `MigrationGuard`, the writer's chunk split, retry and resume (with a fake entity service).

**Integration tests**: the approval gates (report and crosswalk), Correction batches, delta by etag, rollback, the signal contract (ADR-004 envelope), Blob vs SQL store parity.

**Architecture tests**: the `MigrationGuard` consumer list (ratchet baseline); no table-name literals in `Sprk.Onboarding.Job`; the job does not reference `Sprk.Bff.Api`; the canonical format has not drifted.

**Measurements (not CI)**: M-ON-1 to M-ON-12 on the customer-sized dev environment, recorded in `notes/volume-test.md`.

**Acceptance**: a rehearsal cutover end to end; a second person runs the runbook.

---

## 7. Acceptance Criteria

### Technical Acceptance

**Phase 0:** both notes filed; every M-ON measure recorded against its NFR; the defaults decided with evidence.
**Phase 1:** parity tests green; writer resume shows no duplicates or gaps; the guard ArchTest green; the job deploys from Bicep with its own identity.
**Phase 2:** each planted defect is reported; a one-value change corrects exactly the affected rows.
**Phase 3:** every planted naming variant is grouped with evidence; a batch with one Unmapped open task is blocked.
**Phase 4:** a Mid rehearsal meets NFR-01 to NFR-05; rollback leaves no rows and nothing in the recycle bin.
**Phase 5:** the docket build starts from the signal and reads the crosswalk.

### Business Acceptance

- [ ] A mid-sized firm (about 2.4–2.8M rows) fits an overnight window; a large firm fits a weekend.
- [ ] The customer's docketing lead signs off a crosswalk covering 100% of open tasks.

---

## 8. Risk Register

| ID | Risk | Probability | Impact | Mitigation |
|----|------|------------|---------|------------|
| R1 | Throughput below target | Med | High | Phase 0 first; pre-load plus delta; tune size and DOP; a second identity with sign-off |
| R2 | Crosswalk mis-mapping of legacy docket names | High | High | Profiling with offset evidence; planted variants; separate sign-off; 100% open coverage |
| R3 | T1 collides with `field-mapping-server-write-path-r1` | High | Med | Sequence after it; reconcile-only fallback per owner |
| R4 | Request entitlement enforced | Low | High | Written Microsoft position before the first load |
| R5 | Imported history fires live work | Med | High | `MigrationGuard` plus an ArchTest |
| R6 | Customer data leaks to dev, logs or AI | Low | High | Stamp-only staging; ids-only logs; AI opt-in; retention deletion |
| R7 | Key index build on populated tables takes hours | Med | Med | Create keys while the tables are empty; check status before load |
| R8 | IP schema changes after mapping starts | Med | Med | IP work only in Phase 5 |
| R9 | Open PRs touch `Spaarke.Dataverse` (#3874, #3873, #3857) | Med | Low | Rebase before the primitives task; small additive changes |

---

## 9. Next Steps

1. Generate the task files (task-create, project-pipeline Step 3).
2. Register on GitHub (Step 4.2).
3. Begin Phase 0: expectation research and the synthetic generator.

---

**Status**: Ready for Tasks
**Next Action**: task-create

---

*For Claude Code: This plan provides implementation context. Load relevant sections when executing tasks.*
