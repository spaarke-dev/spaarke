# Project Plan: Spaarke IP Module R1

> **Last Updated**: 2026-12-07
> **Status**: Ready for Tasks
> **Spec**: `spec.md` (in the project folder); design `design.md` v0.4

---

## 1. Executive Summary

**Purpose**: Give Spaarke IP records (patents, utility models, SPCs, trademarks, designs) on its write path, access model, regarding pattern and Console, as the record base the rules engine computes on.

**Scope**: R1 = design phases 0–3 (owner, 2026-12-07).
- Phase 0 spike proving hierarchy, alternate keys, the family stamp and per-filing-type forms
- IP schema, office data and reference content (47 filing types, link types, stages)
- BFF write path with classification validation, identity, numbering, access and regarding wiring
- Family wizard (a `decision` closure) with Field Mapping purpose keys and propagation
- Trademark classes, design items, Madrid/Hague, single-class offices
- Renewal records written only from rules engine output; pay/abandon decisions; stub engine
- MDA areas in Matter Management, Console IP section and create wizard, family-wizard code page, admin surfaces

**Timeline**: about 9–12 weeks of task work | **Estimated Effort**: 45–60 task-days (2–4 hour tasks; about 45–50 tasks)

---

## 2. Architecture Context

### Design Constraints

**From ADRs** (must comply):
- **ADR-002**: no plugins (assembly, plugin-backed Custom API or low-code); every record invariant has one BFF owner; clients only preview; security fails closed.
- **ADR-024**: typed lookups per parent, the 5 resolver fields and `sprk_recordtype_ref` rows; resolver fields are populated through `IncomingAssociationResolver`.
- **ADR-034**: access derivation is one hop. The right carries `sprk_regardingipfamily`, so its children are stamped in one hop.
- **ADR-001 / ADR-008 / ADR-019 / ADR-010**:
  - Minimal API with `.RequireAuthorization()`;
  - endpoint filters for resource checks;
  - ProblemDetails with a stable `errorCode`;
  - DI through feature modules.
- **ADR-044**: GUIDs are bare and lowercase at every boundary.
- **ADR-027**: schema ships in SpaarkeMaster (unpacked source, version bump, no ZIPs in git).
- **ADR-050 / ADR-021**: modals are `SprkModal` configs; Fluent v9 semantic tokens only; Cancel on the left.
- **ADR-015**: IP content is confidential; logs carry identifiers, sizes, timings and outcome codes only.
- **ADR-052 / ADR-004**: no new background host; restamping reuses `CoreAncestorRestampJobHandler`.
- **ADR-028**: standard OBO auth on every BFF endpoint.

**From Spec**:
- The module holds **no renewal or annuity rules** (FR-21). Renewal rows and dates come only from the engine's `CycleSchedule`.
- A number never changes automatically. Only an audited admin renumber changes it, and it keeps an alias (FR-15).
- Filing types are Spaarke-maintained. A firm may rename, hide or change the suffix only (FR-04).
- Seed content ships without a counsel gate, with a source note and a content version per row (NFR-08).

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| One `sprk_ipright` table with a type (D-IP-01) | One write path, one regarding wiring, one portfolio view | About 95 custom columns; sections switched by filing type |
| Family as core record (D-IP-05) | Access anchor shared by every right of the family | Changes to `CoreAncestorResolver` + `CORE_RECORD_ENTITIES`; restamp on family move |
| One filing type per right (D-IP-12) | Removes free combinations of route/kind/subtype | `sprk_ipfilingtype_ref` drives validation, forms, wizard and engine facts |
| Computed allocator for numbers (D-IP-13) | Platform autonumber cannot count per scope | Extends the `RecordCreationService` numbered create on the `TrackingNumberAllocator` pattern |
| One right per class at single-class offices (D-IP-14) | Each class is its own office record there | Member key office + class; "filed together" link |
| Stub rules engine (FR-23) | Engine may not be live | The seam is testable now; end to end is a joint milestone |

### Discovered Resources

**Applicable ADRs** (concise versions in `.claude/adr/`): ADR-001, 002, 004, 008, 010, 015, 019, 021, 024, 027, 028, 034, 038 (testing), 044, 050, 052.

**Applicable Skills**:
- `.claude/skills/task-execute/`: runs every task
- `.claude/skills/dataverse-create-schema/`: tables, columns, relationships and option sets through the Web API + PowerShell
- `.claude/skills/dataverse-deploy/`: solution import to dev
- `.claude/skills/bff-deploy/`: BFF deploys. Dev deploys are requested through the uac-r2 gate session; never run directly
- `.claude/skills/code-page-deploy/`: family-wizard code page
- `.claude/skills/fluent-v9-component/`: Console section, wizards
- `.claude/skills/adr-aware/`, `adr-check/`, `code-review/`, `conflict-check/`: quality gates; conflict-check before every BFF PR
- `.claude/skills/ui-test/`: UI tests on dev (FR-24–FR-26)
- `.claude/skills/docs-data-model/`, `docs-architecture/`: per-table docs and the IP records architecture doc
- `.claude/skills/script-aware/`: reuse schema/seed scripts
- `.claude/skills/project-defer-issue-tracking/`: deferred items → notes + GitHub issue

**Knowledge Articles**:
- `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`: write path, refusals, one owner per invariant
- `docs/guides/DATAVERSE-HOW-TO-CREATE-UPDATE-SCHEMA.md`: schema procedure
- `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`, `docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md`: field copy, propagation, purpose key
- `docs/guides/UAC-ACCESS-MODEL-GUIDE.md`, `docs/guides/MEMBERSHIP-RESOLUTION-GUIDE.md`: access, core ancestor, external grants
- `docs/data-model/sprk_servicerequest.md` §4: worked example of a new regarding target
- `docs/standards/MODAL-DECISION-CRITERIA.md`, `MODAL-DESIGN-SYSTEM.md`, `.claude/patterns/ui/record-modal-selection.md`: modals
- `docs/architecture/SPAARKE-DATAGRID-FRAMEWORK-ARCHITECTURE.md`, `docs/guides/BUILD-A-NEW-WORKSPACE-WIDGET.md`: Console section and grid
- `docs/architecture/SPAARKE-SIDE-PANE-NAVIGATION.md`: Navigator registration for the new code page
- `docs/standards/DATA-ACCESS-DECISION-CRITERIA.md`: `Xrm.WebApi` vs the BFF
- `docs/standards/TEST-ARCHITECTURE.md`, `docs/adr/ADR-038-testing-strategy.md`: tests
- `.claude/patterns/dataverse/polymorphic-resolver.md`, `relationship-navigation.md`, `entity-operations.md`
- `.claude/patterns/webresource/code-page-wizard-wrapper.md`

**Reusable Code** (from `notes/reuse-scan.md`; each new surface cites its row):
- `src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.cs`, `RecordTableRules.cs` (`sprk_matter` rule about line 190, numbered create about line 226): extend with IP table rules (#1, #4)
- `src/server/api/Sprk.Bff.Api/Services/Finance/Submission/TrackingNumberAllocator.cs`: allocator pattern to copy (#4)
- `src/server/api/Sprk.Bff.Api/Services/Dataverse/CoreAncestorResolver.cs`, `CoreAncestorRestamper.cs`, `CoreAncestorRestampJobHandler.cs`; `src/client/shared/Spaarke.UI.Components/src/services/PolymorphicResolverService.ts` (about line 880) + `PolymorphicResolverService.coreAncestor.test.ts` (#10)
- `src/server/api/Sprk.Bff.Api/Services/Communication/IncomingAssociationResolver.cs`, `CommunicationService.cs` (`RegardingLookupMap` about line 3688), `EmailDraftToolHandler.cs` (about line 137) (#13, #14)
- `src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingPushFamily.cs` (+ `PushLookups`, `PushSourceGate`, `PushValues`) (#7)
- `src/server/api/Sprk.Bff.Api/Services/Signals/DecisionCommitService.cs`, `DecisionRecordWriter.cs` (#6, #9)
- `src/server/api/Sprk.Bff.Api/Services/Finance/Resolution/TimekeeperMatcher.cs`: name-match pattern for inventors (#5)
- `src/server/api/Sprk.Bff.Api/Services/Events/EventsCapability.cs`: refusal / reason-code shape
- `src/solutions/LegalWorkspace/src/sectionRegistry.ts`; `src/client/shared/Spaarke.UI.Components/src/components/CreateRecordWizard/`; `src/solutions/vite.wizard.shared.ts` (#11)
- `Sprk.Provisioning.ControlPlane.Core/.../DataverseWebApiRecordTypeSeeder.cs`: `sprk_RecordType_Ref` rows

**Scripts**:
- `scripts/Set-*Schema.ps1` / `scripts/Deploy-*Entity.ps1` (e.g. `Deploy-PrecedentEntity.ps1`, `Set-AccessInheritanceSchema.ps1`): schema pattern
- `scripts/Set-RecordNumberingSchema.ps1`: numbering columns and keys
- `scripts/Set-ChildRecordCreatorPersonSchema.ps1 -Verify`: before BFF-stamped tables
- `scripts/seed-data/reference/Export-ReferenceData.ps1` → `scripts/seed-data/reference/<table>.json` (kept primary keys; provisioning `ReferenceDataSeeder`)
- `scripts/Deploy-CustomPage.ps1`: code page deploy

**Schema findings (Dataverse dev, read-only, 2026-12-07)**:
- No `sprk_ip*` table exists, so every IP table needs a schema task.
- `sprk_countryregion_ref` exists with **only** `sprk_countryregionname` and no custom relationships. Every office column (ST.3 code, kind, treaty flags, filing limits, regional parent, default agent) is new, and nothing else reads the table.

---

## 3. Implementation Approach

### Phase Structure

```
Phase 0: Prove (week 1)
└─ Dataverse spike: hierarchy, alternate keys with '/', family stamp via the intermediate right, filing-type sections
└─ Worked-example fixtures; notes/phase0-spike.md; fact contract v1 drafted with the rules engine

Phase 1: Patents end to end (weeks 2–6)
└─ Schema + office data + filing types/link types/stages seeded
└─ BFF write path, validations, identity, numbering, access, regarding, inbound mail match
└─ Family wizard + purpose keys + propagation; MDA areas, Console section, create wizard, admin surfaces

Phase 2: Trademarks and designs (weeks 6–8, may overlap Phase 1 UI)
└─ Class rows with filing basis, Madrid IR/designations, design items, Hague, EU multi-design
└─ Single-class offices and "filed together"; trademark/design forms and wizard actions

Phase 3: Renewals and the engine seam (weeks 8–10)
└─ sprk_iprenewal, engine-output endpoint, pay/abandon decisions, provider-managed scope
└─ Fact read model, creating Action, stub engine tests

Wrap-up (week 11)
└─ Deploys verified, docs, test-diet, lessons learned
```

### Critical Path

**Blocking Dependencies:**
- Phase 1 schema tasks are BLOCKED BY the Phase 0 spike (FR-01: any fail is escalated before schema continues).
- Write path, numbering, access and regarding are BLOCKED BY the schema + reference data.
- The family wizard is BLOCKED BY the write path, numbering and the Field Mapping purpose key.
- Phase 2 child rows are BLOCKED BY the Phase 1 write path. Phase 3 renewals are BLOCKED BY the write path and the fact read model.

**High-Risk Items:**
- Access changes (`CoreAncestorResolver`, `CORE_RECORD_ENTITIES`, ethical-wall roots) overlap unified-access-control-r2. Mitigation: coordinate before the PR and run its access harness.
- BFF contention. Mitigation: `/conflict-check` before every BFF PR; the publish-size delta is measured per task.
- The purpose key needs agreement from the framework owners and the rules engine (D-DK-23). Mitigation: escalate early in Phase 1; the wizard task waits on it.
- The office status mapping is unresolved (Fable research). Mitigation: manual stage entry works; the mapping content is a later reference-data release.

---

## 4. Phase Breakdown

### Phase 0: Prove

**Objectives:**
1. Prove the Dataverse mechanics the design depends on (FR-01 a–e).
2. Draft fact contract v1 with the rules engine (FR-23).

**Deliverables:**
- [ ] Spike tables in dev (throwaway, removed after the report) and the results in `notes/phase0-spike.md`
- [ ] Worked-example fixture files (patent family, trademark with Madrid, design with Hague and EU multi-design, a single-class office)
- [ ] Fact contract v1 document in `notes/` (shared with the rules engine session)

**Critical Tasks:** the spike MUST BE FIRST; its report gates the Phase 1 schema.

**Inputs**: design §5–§6, §10.2, §11; Helios inventory notes. **Outputs**: spike report, fixtures, contract v1.

### Phase 1: Patents end to end

**Objectives:**
1. Schema, office data and reference content (FR-02–FR-06).
2. BFF write path with validations, identity, family invariant, links, inventors and ownership, status, numbering (FR-07–FR-11, FR-13–FR-15).
3. Access, regarding and the inbound mail match (FR-16–FR-18).
4. Family wizard and field ownership (FR-19, FR-20).
5. UI: MDA areas, Console section and create wizard, family-wizard code page, admin surfaces, matter lookup (FR-24–FR-28).

**Deliverables:**
- [ ] SpaarkeMaster entities + relationships, version bump; `docs/data-model/` doc per table
- [ ] Reference JSON for filing types, link types, stages, offices with source notes
- [ ] IP table rules and validators in `RecordCreationService`; normalisation function; number allocator
- [ ] Core-record and regarding wiring (BFF + `PolymorphicResolverService`), `IncomingAssociationResolver` rung
- [ ] Family wizard preview/commit endpoints + code page; purpose key
- [ ] MDA areas, forms, views; Console `sections/ip.registration.ts`; IP create wizard; admin surfaces
- [ ] Deploy to dev (schema, BFF through the uac-r2 gate, code pages)

**Inputs**: Phase 0 report. **Outputs**: working patent flow on dev.

### Phase 2: Trademarks and designs

**Objectives:** FR-12 and the trademark/design parts of FR-04, FR-19, FR-24.

**Deliverables:**
- [ ] `sprk_iptrademarkclass` with filing basis and use dates; `sprk_ipdesignitem` with Locarno class and number
- [ ] Single-class / single-design refusal; "filed together" link; member key office + class in the wizard
- [ ] Madrid and Hague designation actions in the wizard; 100-designation and 50-design fixtures
- [ ] Trademark and design forms and views; deploy to dev

### Phase 3: Renewals and the engine seam

**Objectives:** FR-21–FR-23.

**Deliverables:**
- [ ] `sprk_iprenewal` (no rule columns) and its pipeline fields
- [ ] Engine-output endpoint writing renewals + `sprk_event` tasks + the next renewal date in one operation
- [ ] Pay/abandon `decision` closure through `DecisionRecordWriter`; provider-managed scope
- [ ] IP fact read model, creating Action raise, stub engine; end-to-end tests against the stub
- [ ] Deploy to dev

### Wrap-up

- [ ] Final dev deploy verified; architecture doc `docs/architecture/` for IP records; `/test-diet`; lessons learned; README graduation criteria checked

---

## 5. Dependencies

### External Dependencies

| Dependency | Status | Risk | Mitigation |
|------------|--------|------|------------|
| `spaarke-rules-engine-r1` (`CreateFamilyMembers`, `CycleSchedule`, closure modes) | Design v0.4 | High | Stub engine; contract versioned in both projects |
| `unified-access-control-r2` (core record, ethical-wall root, access harness) | In progress | Medium | Coordinate PRs; owner said yes to the family as an ethical-wall root |
| Field Mapping Framework owners (purpose key) | To agree | Medium | Escalate in Phase 1; shared with rules engine D-DK-23 |
| Email / communication owners (match rung) | Ready | Low | Small, scoped change to `IncomingAssociationResolver` |
| Office-status mapping research | In progress | Low | Manual stage entry works without it |

### Internal Dependencies

| Dependency | Location | Status |
|------------|----------|--------|
| Write path | `Services/RecordCreation/` | Production |
| Core-ancestor resolver + restamp | `Services/Dataverse/` | Production |
| Field Mapping Framework | `Api/FieldMappings/` | Production |
| Decision pipeline | `Services/Signals/` | Production |
| Console registries, CreateRecordWizard | `src/solutions/LegalWorkspace/`, `Spaarke.UI.Components` | Production |

---

## 6. Testing Strategy

**Unit Tests**: number normalisation (US, PCT, EP, Madrid, Hague formats); the allocator (sequence, scope, retry on duplicate key only); filing-type validation (one positive and at least one negative per rule); lifecycle-from-stage; single-class refusal; field ownership and propagation decisions.

**Integration Tests** (BFF against dev or the test host):
- the worked-example fixtures created end to end;
- 10 parallel creates in one scope;
- family move restamp;
- the access matrix (uac-r2 harness);
- the inbound email match;
- wizard idempotent retry;
- stub-engine renewal and pay/abandon.

**E2E / UI Tests** (`ui-test`): Trademarks area shows no patent sections; All IP lists every type; the Console create wizard filters filing types and parents; family wizard modal standards.

**Performance**: NFR-01 (≤ 1 s p95 single create) and NFR-02 (20-member preview ≤ 3 s, commit ≤ 5 s) timed on dev.

---

## 7. Acceptance Criteria

### Technical Acceptance

**Phase 0:** every FR-01 item passes, recorded in `notes/phase0-spike.md`.

**Phase 1:**
- FR-02–FR-11 and FR-13–FR-20 acceptance tests pass;
- the core-record pin test passes;
- no plugin is added;
- the publish-size delta is recorded per BFF task.

**Phase 2:** FR-12 tests pass; the 100-designation and 50-design fixtures complete without timeout.

**Phase 3:** FR-21–FR-23 tests pass against the stub; the schema review finds no renewal rule columns.

### Business Acceptance

- [ ] The worked examples can be entered by a docketing user with no free-text classification
- [ ] A 20-office national phase is one wizard action with a Decision Record

---

## 8. Risk Register

| ID | Risk | Probability | Impact | Mitigation |
|----|------|------------|---------|------------|
| R1 | Rules engine not live by Phase 3 | High | Medium | Stub engine; joint end-to-end milestone later |
| R2 | BFF merge contention | High | Medium | `/conflict-check` per PR; small PRs |
| R3 | Access changes collide with uac-r2 | Medium | High | Coordinate; run its harness; escalate on conflict |
| R4 | Phase 0 spike fails an item | Low | High | Escalate before schema; design fallback in §15 of design |
| R5 | Purpose key not agreed in time | Medium | Medium | Wizard task waits; other Phase 1 work continues |
| R6 | Legacy number collisions on import | Medium | Low | Alternate key refuses; validation report |
| R7 | Seed content errors (no counsel gate) | Medium | Low | Source note per row; fixes are reference-data releases |

---

## 9. Next Steps

1. Review `tasks/TASK-INDEX.md` (owner asked to stop after task creation).
2. Owner reviews the office-status mapping research when it lands.
3. Start Phase 0 with task 001 through `task-execute`.

---

**Status**: Ready for Tasks
**Next Action**: Owner review of TASK-INDEX.md, then Phase 0

---

*For Claude Code: This plan provides implementation context. Load relevant sections when executing tasks.*
