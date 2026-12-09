# Project Plan: Spaarke AI Platform Consolidation R1

> **Last Updated**: 2026-12-07
> **Status**: Ready for Tasks
> **Spec**: `spec.md` (in the project folder) · **Design**: `design.md` · **Reuse scan**: `notes/reuse-scan.md`

---

## 1. Executive Summary

**Purpose**: Make the shared AI layer below the orchestrators one set of components (owner rule, 2026-12-04): fix its user-visible defects, guard it against splitting again, give every AI run one run record, fill the indexes D6 needs, converge duplicate pairs, and establish the durable-workflow model (one host-neutral contract; intake's BFF runner for light durable work, Azure Durable Task in the rules engine project for the rest).

**Scope**:
- Phase 1 user-visible defects (#3650, #3651, #3655, #3658, #3662; #3615 already shipped)
- Phase 2 ratchets and Phase 2b D7 shared-source checks
- Phase 3 run record (#3660, run-row readers, #3652/#3653, #3654)
- Phase 4 D6 (similar documents as the caller, party data, records index, indexing retry)
- Phase 5 convergence pairs (#3664)
- Phase 6 durable-workflow contract, run arguments, runner extraction, routing rule, first caller moves
- Ongoing: cross-project AI coordination (FR-29)

**Timeline**: no dates (owner sets them). **Estimated Effort**: 90–130 hours across ~33 tasks; Phase 6 is the largest (about a third).

---

## 2. Architecture Context

### Design Constraints

**From ADRs** (must comply; concise copies in `.claude/adr/`):
- **ADR-052**: Durable Task only in its own host; a hand-rolled durable state machine in the BFF needs a written reason (this project's ADR-052 amendment supplies it); Placement Justification per background component.
- **ADR-039**: closed catalogues; node-graph engine frozen; composites as `coded` workflows.
- **ADR-013 / ADR-043**: facades (`PublicContracts/`), `invoke(bindingId, args)`, one input model.
- **ADR-015**: identifiers only in logs; no content in payloads.
- **ADR-004 / ADR-036 / ADR-017**: idempotent `IJobHandler`; `IScheduledJob`; no new `sprk_processingjob` JobType for scheduled work; stable error codes.
- **ADR-008 / ADR-010 / ADR-001**: endpoint filters (A1 service-side checks), feature-module DI, Minimal API; no Functions/Durable packages in `Sprk.Bff.Api`.
- **ADR-012 / ADR-021**: shared hook rules for `useDocumentActions`; Fluent v9 tokens if any UI changes.

**From Spec**: NFR-01 publish size ≤ 60 MB, delta per task; NFR-05 every guard ships must-fire/must-not-fire controls in the blocking tier (`tests/Spaarke.ArchTests`); NFR-06 parity test before any switch-off.

### Key Technical Decisions

| Decision | Rationale | Impact |
|----------|-----------|--------|
| Engine model (b): a playbook is a coded workflow whose steps are Actions (owner 2026-12-04) | Only intake's runner already meets durability, waits and no-user needs | Phase 6 extracts intake's runner core behind a contract |
| Two durable hosts, one contract (owner 2026-12-06) | BFF runner is efficient for sequential light work; Durable Task for fan-out, timers, volume | FR-24–FR-26; ADR-052 amendment |
| Routing by shape; waits of any length on the BFF runner | A waiting run costs one stored row | Intake's approval wait stays on the BFF |
| Run arguments on the run-start API and `sprk_inputcontextjson`; "on behalf of" a server-set column (owner 2026-12-07) | One input model for every orchestrator | FR-24a; mcp-r2 agrees the column |
| Run rows readable by admins + document access (owner 2026-12-06) | System runs are otherwise unreadable | FR-15 |
| Index retry via `RagIndexingJobHandler` + `IScheduledJob` sweep (owner 2026-12-07) | Complies with ADR-036/052 | FR-21 |
| Keep the shipped failure-category vocabulary (#3615) | Renaming changes mcp-r2's contract for no gain | FR-05 done |

### Discovered Resources

**Applicable Skills**:
- `.claude/skills/task-execute/` — task runner (knowledge loading, Placement Justification, reuse checks)
- `.claude/skills/adr-aware/`, `.claude/skills/adr-check/` — ADR loading and validation
- `.claude/skills/script-aware/` — find existing scripts first
- `.claude/skills/mcp-tool-handler/` — MCP tool contract changes and the facades-only rule (FR-08)
- `.claude/skills/dataverse-create-schema/` — `sprk_playbookrun` column changes (FR-14, FR-24a)
- `.claude/skills/jps-playbook-design/`, `jps-action-create/`, `jps-validate/` — FR-01, FR-27, FR-28, D7-4 action JSON
- `.claude/skills/bff-deploy/` — dev deploys (only via uac-r2 with the owner's go per SHA)
- `.claude/skills/docs-guide/`, `doc-drift-audit/` — FR-06 docs and drift after deletions
- `.claude/skills/ai-procedure-maintenance/` — ADR amendments update INDEX, constraints, CAPABILITY-INDEX
- `.claude/skills/code-review/`, `.claude/skills/test-diet/` — pre-merge review; wrap-up test diet

**Knowledge Articles**:
- `.claude/patterns/CAPABILITY-INDEX.md` rows 6, 7, 15, 16, 17, 29, 36, 40, 42, 43, 49, 51, 55 — components extended here
- `docs/architecture/ai-architecture-playbook-runtime.md`, `ai-architecture-playbook-consumer-routing.md`, `SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md` — run lifecycle; FR-06 targets
- `docs/architecture/AI-SEARCH-INDEX-CATALOG.md`, `docs/guides/ai-search-azure-setup.md` — FR-19, FR-20
- `docs/architecture/background-workers-architecture.md`, `docs/guides/BACKGROUND-JOBS-ADMIN-GUIDE.md` — runner, scheduled jobs
- `docs/guides/AI-DEPLOYMENT-GUIDE.md` §7.12, `ai-guide-consumer-wiring.md`, `ai-guide-playbook-deploy-recipe.md` — FR-06
- `docs/guides/DATAVERSE-HOW-TO-CREATE-UPDATE-SCHEMA.md` — run-row columns
- `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md` — MCP tool tests
- `.claude/constraints/azure-deployment.md` — publish-size per-task rule

**Patterns**: `.claude/patterns/api/scheduled-jobs.md`, `api/background-workers.md`, `ai/public-contracts-facade.md`, `ai/indexing-pipeline.md`, `ai/endpoint-di-symmetry.md`, `api/endpoint-definition.md`, `api/endpoint-filters.md`, `api/service-registration.md`, `dataverse/entity-operations.md`, `testing/unit-test-structure.md`, `testing/mocking-patterns.md`, `testing/integration-tests.md`.

**Reusable Code** (canonical references):
- `src/server/api/Sprk.Bff.Api/Services/Intake/IntakeRunJobHandler.cs`, `IntakeRunStore.cs`, `Harnesses/IIntakeHarness.cs` — durable runner to extract
- `src/server/api/Sprk.Bff.Api/Api/Filters/SemanticSearchAuthorizationFilter.cs` (`SearchDocumentsAsCallerAsync`) — caller-scoped check model
- `src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs` — the one run-row writer
- `src/server/api/Sprk.Bff.Api/Services/Ai/Jobs/DeletedDocumentIndexSweepJob.cs` — `IScheduledJob` sweep model
- `tests/Spaarke.ArchTests/NavPropDiscoveryRatchetTests.cs`, `D7SharedNdaStandardGuardTests.cs`, `IntakeEngineTimeoutFloorAgreementTests.cs` — ratchet and agreement-check models

**Scripts**: `scripts/dataverse/Add-PlaybookRunColumns.ps1`, `scripts/check-dataverse-columns.ps1`, `scripts/ai-search/Deploy-AllIndexes.ps1`, `scripts/ai-search/Sync-RecordsToIndex.ps1`, `scripts/seed-data/Deploy-Playbooks.ps1`, `scripts/Deploy-BffApi.ps1` (uac-r2 only), `scripts/quality/Test-InstructionPaths.ps1`, `scripts/validate-markdown-links.ps1`, `scripts/Validate-TaskPoml.ps1`, `scripts/check-task-status-drift.ps1`.

---

## 3. Implementation Approach

### Phase Structure

```
Phase 0b: Docs pair          └─ PR #3213 rebased and merged with PR #3665 (owner approval gate)
Phase 1:  Defects            └─ #3650, #3651, #3655, #3658, #3662; dev deploy
Phase 2:  Ratchets           └─ node-engine callers, facades-only, no third durable host
Phase 2b: D7 checks          └─ engine image source, review-rule list, profile schema (after specialist)
Phase 3:  Run record         └─ run rows for every run kind, readers, empty analysis row, settings
Phase 4:  D6                 └─ similar documents, party fields, records index, index retry; dev enable
Phase 5:  Convergence pairs  └─ document search, record lookup, briefing
Phase 6:  Durable + engine   └─ ADR-052 amendment, contract + arguments, run-row column, runner extraction,
                                scheduled runs, pre-fill and profile-fallback moves, volume measurement
Ongoing:  Coordination (FR-29); Wrap-up 090
```

### Critical Path

**Blocking Dependencies:**
- Phase 3 run-row work BLOCKED BY mcp-r2 agreeing the `sprk_playbookrun` schema changes (`sprk_triggeredby` required level, trigger source).
- Phase 4 records-index fill BLOCKED BY #3655 (one writer, task 012).
- Phase 5 BLOCKED BY Phase 2 facades ratchet (021).
- Phase 6 runner extraction BLOCKED BY intake-r1 Phase 1 closing, PR #3857 merging, the ADR-052 amendment (060) and the contract (061).
- D7-3 (027) BLOCKED BY specialist's Phase 1 positions schema. D7-4 (026) BLOCKED BY PR #3857.
- 015 (docs) after Phase 0b (shared architecture doc).

**High-Risk Items:**
- Runner extraction collides with intake's live code — Mitigation: with intake-r1, after its Phase 1; intake's tests as the parity suite.
- System-run row writes throttle bulk upload — Mitigation: fail-safe writes, dev bulk-upload measurement (034), per-kind switch.
- Ratchets turn peers' branches red — Mitigation: named baselines; notices to mcp-r2 and intake-r1 before merge.
- Deleting `AttachmentClassificationJobHandler` breaks a finance path — Mitigation: 032 confirms no producer first and escalates.

---

## 4. Phase Breakdown

### Phase 0b: Docs pair
**Objectives:** land the ADR-039 amendment text and the platform model. **Deliverables:** [ ] PR #3213 rebased, re-checked, merged with PR #3665. **Inputs**: owner approval of #3665. **Outputs**: merged docs.

### Phase 1: User-visible defects
**Objectives:** remove the defects users see. **Deliverables:**
- [ ] Console picker runs via chat dispatch (FR-01)
- [ ] Send to Index indexes without re-profile, with a message (FR-02)
- [ ] One records-index writer (FR-03)
- [ ] Cancel works across instances with an owner check (FR-04)
- [ ] Three docs match the code (FR-06)
- [ ] Dev deploy (uac-r2, owner go)

### Phase 2: Ratchets
**Deliverables:** [ ] node-engine caller ratchet (FR-07) [ ] facades-only ratchet (FR-08) [ ] no-third-durable-host guard (FR-09). Tell mcp-r2 and intake-r1 before merge.

### Phase 2b: D7 shared-source checks
**Deliverables:** [ ] D7-2 engine image source test (FR-11) [ ] D7-4 rule list + drift check with baseline (FR-13) [ ] D7-3 profile schema test (FR-12, after the schema). Content owners agree each before merge.

### Phase 3: Run record
**Deliverables:** [ ] run rows for every run kind with trigger source (FR-14) [ ] run-row readers (FR-15) [ ] no empty analysis row + dead code out (FR-16) [ ] #3654 settings (FR-17) [ ] dev deploy + bulk-upload measurement (NFR-02). Tell intake-r1 and specialist when FR-14 merges.

### Phase 4: D6
**Deliverables:** [ ] similar documents as the caller (FR-18) [ ] party fields on the files index (FR-19) [ ] records index organizations/people (FR-20) [ ] index retry + catch-up job (FR-21) [ ] RecordSync and catch-up on in dev (FR-22).

### Phase 5: Convergence pairs
**Deliverables:** [ ] document search [ ] record lookup [ ] briefing — each parity test → switch → delete (FR-23).

### Phase 6: Durable workflows and the engine
**Deliverables:** [ ] ADR-052 amendment with the routing rule + ADR-039 text (FR-26) [ ] contract + run arguments + start-time validation (FR-24, FR-24a, #3659) [ ] "on behalf of" and trigger-source columns (FR-24a, with mcp-r2) [ ] runner core extraction (FR-25) [ ] scheduled runs on the BFF runner (FR-27) [ ] pre-fill move and profile-fallback removal + #3661 (FR-28) [ ] volume cap measurement (NFR-07).

---

## 5. Dependencies

### External Dependencies

| Dependency | Status | Risk | Mitigation |
|------------|--------|------|------------|
| Owner approval of PR #3665 | Open | Low | Phase 0b only; nothing else waits |
| intake-r1 Phase 1 close; PR #3857 merge | In progress | Medium | 026 and 063 gated; other phases proceed |
| specialist Phase 1 positions schema | Not started | Low | 027 gated |
| mcp-r2 agreement on run-row schema and run-tool arguments | To ask | Medium | Notices sent before 030 and 062 |
| uac-r2 dev deploys with owner go per SHA | Standing | Low | Deploy tasks prescriptive |
| Rules engine project's Durable Task host | Not spec'd | Low | Nothing in r1 waits on it |

### Internal Dependencies

| Dependency | Location | Status |
|------------|----------|--------|
| `PlaybookRunRecordStore` | `Services/Ai/PlaybookRuns/` | Production |
| Intake runner | `Services/Intake/` | Production (dev) |
| `PlaybookFailureCategories` (#3615) | `Services/Ai/PublicContracts/` | Production |
| `IScheduledJob` host | `src/server/shared/Spaarke.Scheduling/` | Production |

---

## 6. Testing Strategy

**Guards (blocking)**: every ratchet and D7 check lives in `tests/Spaarke.ArchTests` (blocking Tier 1) with must-fire and must-not-fire controls and a named, shrink-only baseline.

**Behaviour tests**: in the linked `tests/integration/{seam,contract,regression,auth,data-mutation}` folders compiled into `Sprk.Bff.Api.Tests` (advisory Tier 2), plus `tests/unit/Sprk.Bff.Api.Tests` and the SpaarkeAi / Spaarke.UI.Components jest suites for FR-01/FR-02. Test scope per task is its stated contract plus named edge cases (ADR-038).

**Parity tests**: every switch (Phase 5 pairs, Phase 6 caller moves, runner extraction) has a parity test on recorded inputs first; intake's existing suite is the runner's parity suite.

**Dev checks**: after each deploy task, the dev measurements named in the spec (bulk upload, RecordSync run time, runner volume).

---

## 7. Acceptance Criteria

The spec's Success Criteria 1–9 are the graduation criteria (README). Per phase:
- **Phase 1**: each defect's FR acceptance passes; dev deploy verified.
- **Phase 2/2b**: guards fire on planted violations and pass on master.
- **Phase 3**: a row per run kind; reader tests pass; no empty analysis rows.
- **Phase 4**: party filters match in dev; retry and catch-up tests pass.
- **Phase 5**: three parity tests pass; duplicates deleted.
- **Phase 6**: intake runs unchanged on the contract; scheduled runs survive restart; ADR-052 amendment merged with the measured cap.

---

## 8. Risk Register

| ID | Risk | Probability | Impact | Mitigation |
|----|------|------------|---------|------------|
| R1 | Node-engine caller move changes output | Medium | High | Parity test per caller; old path kept until dev parity |
| R2 | Ratchets break peers' branches | Medium | Medium | Named baselines; notices before merge |
| R3 | System-run writes throttle Dataverse | Medium | Medium | Fail-safe writes; dev measurement; per-kind switch |
| R4 | Runner extraction blocks intake | Medium | High | With intake-r1 after its Phase 1; intake tests as parity |
| R5 | Peer edits to `AnalysisServicesModule.cs` (#1507), architecture doc (#3665/#3213), `ChatEndpoints.cs` (chatendpoints-decomposition-r1) | Medium | Medium | `/conflict-check` before each PR; sequence after those PRs |
| R6 | Dead-code delete hits a live finance path | Low | High | 032 escalates if a producer exists |

---

## 9. Next Steps

1. Send the owed notices (mcp-r2: run-row schema and run arguments; intake-r1: runner extraction, D7-2, D7-4).
2. Start Phase 1 Wave 1 (`tasks/TASK-INDEX.md`) on the owner's go.

---

## References

- `spec.md`, `design.md`, `notes/reuse-scan.md`, `notes/decisions.md`
- `coordination/` (second role)
- `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` (PR #3665)
