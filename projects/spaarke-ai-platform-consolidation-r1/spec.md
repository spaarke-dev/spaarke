# Spaarke AI Platform Consolidation R1 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-07
> **Source**: `design.md` (owner-reviewed 2026-12-04; durable host decided 2026-12-06; aligned in `09f28472f8`)

## Executive Summary

Spaarke has one AI platform with several orchestrators (Copilot, the Spaarke engine, the Assistant), and one set of components below them (owner, 2026-12-04). The 2026-12-04 review found that shared layer split and partly broken, and no project owned it. This project fixes the user-visible defects first, adds build guards so the layer cannot split again, gives every AI run one run record, fills the indexes D6 needs, converges the duplicate component pairs, and sets up the durable-workflow model: one host-neutral contract, two hosts (intake's BFF runner for light durable work, Azure Durable Task in the rules engine project for the rest).

## Scope

### In Scope

- **Phase 1, user-visible defects**: #3650 (Console playbook picker), #3651 (Send to Index), #3655 (one records-index writer), #3658 (cancel), #3662 (three docs). #3615 (failure category) shipped before this spec and is recorded as done (FR-05).
- **Phase 2, ratchets**: no new node-engine caller (#3663 guard part); MCP tools and Assistant handlers call facades only (#3664 guard part); no third durable host.
- **Phase 2b, D7 shared-source checks** (decision D7): D7-1 one NDA standard (**done**, PR #3851, `55819dfa64`); D7-2 intake's engine image built from `src/accelerators`; D7-3 the accelerator profile validates against the server positions schema (after specialist's schema); D7-4 one review-rule list for the skill text and the `agreement-edit-plan` prompt.
- **Phase 3, run record**: #3660 System and scheduled runs write `sprk_playbookrun`; who can read those rows; #3652 empty analysis row; #3653 dead code (same PR, same files); #3654 the two unread settings.
- **Phase 4, decision D6**: similar documents as the caller; party data on the files index; records index fills organizations and people; one indexing retry path; `RecordSync` and catch-up on in dev (#3656, #3657).
- **Phase 5, convergence pairs** (#3664): document search, record lookup, briefing.
- **Phase 6, the engine and durable workflows**: the host-neutral durable-workflow contract; intake's runner core extracted behind it (with intake-r1); the routing rule; scheduled runs as the first non-intake user; the pre-fill and profile-fallback caller moves; #3659 and #3661 with the moves they affect.
- **Phase 0b, docs pair**: rebase PR #3213 and merge it with PR #3665 once the owner approves #3665.
- **Second role, cross-project AI coordination**: the tenant register, rules R1–R8, the coordination map and shared-change notices (`coordination/`, design §10). Ongoing; not phase-gated.

### Out of Scope

- The Durable Task host itself: worker, task hubs, pipeline, identity. Owned by the rules engine project (not spec'd yet).
- Node-engine caller moves other than pre-fill and the profile fallback (REST and analysis endpoints, `spaarke_run_playbook`, Insights pipelines) and the node engine's deletion: r2.
- NDA review convergence (D1) and the NDA standard's content (D2): intake-r1, specialist-legal-agents-r1.
- Intake's own `sprk_playbookrun` row (D3) and the FR-21 Copilot tool (D4): intake-r1. This project supplies the writer.
- D5, app-only retrieval for email-triggered work (ADR-028 review): intake-r1.
- The content behind the D7 checks: the standard and the prompt (intake-r1), the engines and skill text (accelerator-r1), the positions schema (specialist-legal-agents-r1).
- The #3536 fallback rule and house positions in the server prompt: owner decision C2 (made 2026-12-25: the server accepts a clause at the Fallback; intake changes the prompt), and intake r2 scope for house positions.
- Plugin skills, tool descriptions and routing evals: mcp-r2.
- The `ContextBinder` vs empty-envelope split: whoever next changes each facade.
- Any production action. Dev changes go through uac-r2 with the owner's go per SHA.

### Affected Areas

Paths are relative to `src/server/api/Sprk.Bff.Api/` unless they start with another root.
- `Services/Ai/PublicContracts/IPlaybookRunAi.cs`, `Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs`, `PlaybookRunRecordStore.cs`: cancel, failure category, System-run writer, run-row visibility.
- `Services/Ai/PlaybookOrchestrationService.cs`, `Api/Ai/PlaybookRunEndpoints.cs`, `Api/Ai/AnalysisEndpoints.cs`: the broken REST cancel; node-engine callers.
- `Services/Ai/AppOnlyAnalysisService.cs`, `Services/Ai/PublicContracts/WorkspacePrefillAi.cs`: the first caller moves; #3652, #3653.
- `Services/Intake/Harnesses/IIntakeHarness.cs`, `IntakeRunJobHandler.cs`, `IntakeRunStore.cs`, `IntakeRunContracts.cs`: the contract and runner extraction (intake-r1 agrees every change).
- `Services/Ai/ICodedWorkflow.cs`, `PlaybookSchedulerJob` (scheduled runs).
- `Services/Jobs/RecordSyncJob.cs`, `Services/Ai/FileIndexingService.cs`, `infrastructure/ai-search/spaarke-files-index.json`, `spaarke-records-index.json`: D6, #3655, #3656, #3657.
- `Api/Filters/VisualizationAuthorizationFilter.cs`, `Services/Ai/Visualization/`: similar documents as the caller.
- `Services/Ai/PublicContracts/IRelocatedFileIndexing.cs`, `Services/Jobs/Handlers/RagIndexingJobHandler.cs`: one indexing retry path.
- `Api/Ai/ChatEndpoints.cs` and the chat dispatch path: #3650.
- `Infrastructure/DI/AnalysisServicesModule.cs`, `JobProcessingModule.cs`.
- `src/solutions/SpaarkeAi/src/components/conversation/usePlaybookOptions.ts` and test (#3650).
- `src/client/shared/Spaarke.UI.Components/src/hooks/useDocumentActions.ts` (#3651).
- `tests/Spaarke.ArchTests/**`: ratchets and D7 checks.
- `src/server/services/Sprk.Intake.EngineJob/Dockerfile` (read by D7-2), `src/accelerators/core/**` and `infra/dataverse/actions/agreement-edit-plan.action.json` (read by D7-4).
- `docs/guides/**`, `docs/architecture/**`, `.claude/adr/ADR-052*`, ADR-039 (with PR #3213), `scripts/seed-data/**` (#3661).

## Requirements

### Functional Requirements

**Phase 1: user-visible defects**

1. **FR-01** (#3650): Picking a playbook in the Console runs it through the current chat dispatch path, as a Binding run in the conversation. Nothing calls `/api/ai/playbook-dispatch/execute`. The server route is already deleted (`Api/Ai/ChatEndpoints.cs:404-408`), so the fix is client-side: `usePlaybookOptions.ts` sends through `POST /api/ai/chat/sessions/{sessionId}/messages` (`SessionDispatchOrchestrator`), and comments naming the old route are corrected. Coordinate with `chatendpoints-decomposition-r1` if it has started. - Acceptance: picking a seeded playbook in the Console produces its output in the conversation; a unit test of `usePlaybookOptions` asserts the dispatch request; a grep finds no reference to the removed route.
2. **FR-02** (#3651): "Send to Index" indexes the document without re-profiling it. When nothing can be indexed, or indexing fails, the user sees a message saying so. The 7-day silent no-op is gone. - Acceptance: a test proves a document profiled within the last 7 days is indexed; a failure path test shows the message; no call to re-profile from this action.
3. **FR-03** (#3655): One writer produces records-index documents, with one set of field names. Admin re-sync uses it. - Acceptance: a test proves admin re-sync and the scheduled sync emit identical field names for the same record; record search matches a re-synced row in dev.
4. **FR-04** (#3658): A person or Copilot can cancel a run they started, through `IPlaybookRunAi` and the REST route, from any BFF instance. Cancel takes effect between steps: a running AI call finishes and its result is dropped. The run ends Cancelled. The REST route checks the caller owns the run. - Acceptance: a test cancels a run started on another instance (shared state, not the per-instance map); a test proves a non-owner gets 403/404; the run row shows Cancelled.
5. **FR-05** (#3615, **done**: issue closed before this spec): every failed run already carries a failure category from `PublicContracts/PlaybookFailureCategories.cs` (`configuration`, `transient`, `access`, `input`, `unknown`), stored in `sprk_errorcode` and returned by `GetOwnedRunAsync` and `spaarke_get_playbook_run`. This project keeps that vocabulary and adds no task. Any new run kind (FR-14) and the BFF runner (FR-25) map their failures into it. - Acceptance: `tests/integration/regression/Issue3615_PlaybookRunFailureCategoryTests.cs` keeps passing; new run kinds are covered by FR-14's tests.
6. **FR-06** (#3662): Deployment guide §7.12, the wiring guide and the canonical AI architecture doc describe the code as it is: no retired per-customer agent, current runtimes. - Acceptance: `Test-InstructionPaths.ps1` passes; each doc cites the files it describes.

**Phase 2: ratchets**

7. **FR-07** (#3663): A blocking ArchTest fails when code outside today's baseline calls the node engine (`PlaybookOrchestrationService` execution entry points). The baseline lists today's callers by name with a reason, and a stale entry fails. - Acceptance: must-fire and must-not-fire controls; the baseline equals the §4 caller list.
8. **FR-08** (#3664): A blocking ArchTest fails when an MCP tool or Assistant handler reaches below the `PublicContracts` facades. Same baseline rules. - Acceptance: must-fire and must-not-fire controls; mcp-r2 and intake-r1 are told before merge.
9. **FR-09**: A blocking ArchTest fails when a third durable runtime appears in the BFF, i.e. a new type that stores multi-step run state and re-enqueues itself outside the contract's runner. - Acceptance: must-fire control with a planted runner; must-not-fire on the extracted runner.

**Phase 2b: D7 shared-source checks** (each content owner agrees its check before merge)

10. **FR-10** (D7-1, done): the blocking ArchTest `D7SharedNdaStandardGuardTests` compares the BFF pin with the accelerator's declared shipped standard. Recorded only. - Acceptance: merged as `55819dfa64`; baseline empty.
11. **FR-11** (D7-2): A blocking test fails if intake's engine image takes its engines from anywhere but `src/accelerators/core/engines`, or if a copy of those engines exists elsewhere in the repo. No CI workflow change. intake-r1 agrees. - Acceptance: must-fire controls (a planted engine copy, a Dockerfile `COPY` from another path); must-not-fire on master.
12. **FR-12** (D7-3): A test validates the accelerator profile file format against the server positions schema and topic ids. Starts when specialist's Phase 1 schema has merged. - Acceptance: must-fire (unknown topic id, invalid position) and must-not-fire controls.
13. **FR-13** (D7-4): One machine-readable list of the shared NDA review rules, built on the accelerator's playbook format and parser (`playbook_parse.py`, `legal-playbook.schema.json`). A blocking test fails when the skill text or the `agreement-edit-plan` prompt lacks a rule on the list, or states one the list does not have. Rules known to differ (the #3536 fallback rule, house positions) are a shrink-only baseline until the owner's C2 decision. intake-r1 and accelerator-r1 agree the list. - Acceptance: must-fire (a rule removed from the prompt) and must-not-fire controls; baseline entries carry reasons.

**Phase 3: run record**

14. **FR-14** (#3660): Every run kind writes a `sprk_playbookrun` row through `PlaybookRunRecordStore`, including System, scheduled and app-only runs, with the run's trigger source. `sprk_triggeredby` is `RequiredLevel=required` in the solution (`sprk_playbookrun/Entity.xml:1111`) and no trigger-source column exists, so this changes the schema: agreed with mcp-r2 (owner of the run columns) before the PR. A write failure never fails the run. intake-r1 and specialist-legal-agents-r1 are told when this merges (D3, D-A7). - Acceptance: a test per run kind; a test that a failed write leaves the run succeeding.
15. **FR-15**: Run rows are readable by admins (all runs), by the person who started a run or on whose behalf it ran, and, for System runs, by anyone who can open the document or matter the run worked on, who sees its status and failure reason. - Acceptance: tests for each reader and for a user without document access (denied).
16. **FR-16** (#3652, #3653): Profiling a document app-only leaves no empty `sprk_analysis` row. `AnalyzeEmailAsync`, `AnalyzeDocumentFromStreamAsync` and `AttachmentClassificationJobHandler` are deleted in the same PR. The handler is registered in `FinanceModule.cs:432` and referenced by finance options, `InvoiceAiContracts`, `RecordMatchService` and several ArchTests: confirm no finance path enqueues it before deleting, and escalate if one does. - Acceptance: a test proves no row is created; the build has no references to the deleted members.
17. **FR-17** (#3654): `AutoEnqueueAi` and `AutoIndexToRag` and their deployment settings are deleted, unless a customer stamp sets either to false, which is checked before the PR. - Acceptance: the stamp check is recorded in the PR; no references remain.

**Phase 4: D6**

18. **FR-18**: Server code can ask for documents similar to a given document as the caller, through a shared `...AsCallerAsync` check on the existing visualization filter, modelled on `SearchDocumentsAsCallerAsync`. - Acceptance: a test proves the caller sees only documents they can read; the endpoint and the server path share one check.
19. **FR-19**: The files index carries the organization and people names the profile extracted (`sprk_extractorganization`, `sprk_extractpeople`) as filterable text. - Acceptance: an indexed profiled document is filterable by organization in dev.
20. **FR-20** (#3656): The records index fills `organizations` and `people` from the record's lookups. - Acceptance: a test of the sync mapping; organization and person filters match in dev.
21. **FR-21** (#3657): A failed post-upload index attempt is retried through the existing single-file index job handler (`RagIndexingJobHandler`) and never swallowed; a catch-up pass, an `IScheduledJob` built like `DeletedDocumentIndexSweepJob`, picks up documents that were never indexed. `ScheduledRagIndexingService` is not extended. Builds on intake's facade method `IndexBffUploadedDocumentAsync` (#3846). - Acceptance: a test proves a failure is retried and logged with identifiers only; a test of the catch-up selection.
22. **FR-22**: `RecordSync` and the catch-up job are on in dev, through uac-r2 with the owner's go per SHA, with the observed run time recorded. - Acceptance: the run time and row counts are recorded in the project notes.

**Phase 5: convergence pairs**

23. **FR-23** (#3664): Document search, record lookup and briefing each reach one component from every surface. For each pair: a parity test on recorded inputs, then the Assistant handler switch, then deletion of the duplicate. - Acceptance: the parity test per pair passes before its switch; the duplicate is gone; FR-08's baseline shrinks.

**Phase 6: durable workflows and the engine**

24. **FR-24**: A host-neutral durable-workflow contract, taken from `IIntakeHarness`, defines a workflow's named steps, its inputs (typed arguments including an explicit "on behalf of" user), its waits (an external job, a person's decision), cancel, per-step results as references (ADR-015), and its declared host. The authoring shape stays the coded workflow (`ICodedWorkflow`). - Acceptance: NDA intake is expressed in the contract with no behaviour change; intake's ~450 tests pass unchanged as the parity suite.
24a. **FR-24a** (run arguments, owner 2026-12-07): One argument shape for every run kind and both hosts.
   - Each workflow and Binding **declares its arguments** (name, type, required). Starting a run validates the arguments against that declaration and refuses a mismatch before any step runs (this is the start-time validation of #3659).
   - Arguments travel through the one run-start API, `IPlaybookRunAi.StartAsCallerAsync` (replacing its untyped string map), and are **stored on the run row** in `sprk_inputcontextjson` as a versioned document of references and small values only, never document content (ADR-015, ADR-052). Existing rows read as version 0 (document ids only).
   - **"On behalf of" is a separate identity field, not an argument.** The server sets it from a verified source (the schedule's owner, the attorney who submitted the intake request, the caller for a person-started run); a caller can never supply it. The run row records both "started by" (`sprk_triggeredby`) and "on behalf of" (a new column, named with mcp-r2). It grants no token and no data access by itself; what an automated run may read on that person's behalf waits on intake's D5 / ADR-028 review.
   - Intake's request record stays intake's; its front door maps the request into the standard arguments.
   - mcp-r2 is told before the `spaarke_run_playbook` argument change and agrees the new column and the `sprk_inputcontextjson` change (it owns `sprk_playbookrun` columns). The plan fits beside specialist-legal-agents-contracts-r2's six new optional columns (`sprk_profileversion`, `sprk_gatedecision`, `sprk_routecode`, `sprk_reviewref`, `sprk_conversationhash`, `sprk_agenthash`, confirmed by mcp-r2 2026-12-07); no name overlaps. intake-r1 agrees the front-door mapping.
   - Acceptance: a test refuses a run with a missing required argument before any step; a test proves a caller-supplied "on behalf of" is ignored; a version-0 row still reads; the same argument document starts a run in request and on the BFF runner.
25. **FR-25**: Intake's runner core (run row and claim, stored step results, waits, re-enqueue, timeout, redrive) is extracted behind the contract, with intake-r1, after intake's Phase 1 closes. It adds arguments, cancel and the run record (FR-14), and nothing beyond the contract: no fan-out, no durable timers, no new kinds of wait. Generic runs reuse job type 7 with the existing harness-key column as discriminator, and the core does not require `sprk_servicerequest`. - Acceptance: intake's tests pass; a non-intake workflow runs end to end in a test; no new `sprk_processingjob` JobType value.
26. **FR-26**: A written routing rule decides each workflow's host. BFF runner: steps run one after another, no fan-out, no durable timers, under a volume cap; waits of any length are allowed. Anything else: Durable Task in the rules engine project's host. The rule goes into ADR-052 as an amendment, and the cap comes from a dev measurement of Dataverse writes per run. - Acceptance: the ADR-052 amendment merged; each workflow declares its host; a test fails a BFF-hosted workflow that declares fan-out or a timer.
27. **FR-27**: Scheduled playbook runs (`PlaybookSchedulerJob`) run on the BFF runner through the contract, writing run rows, with a parity test on recorded inputs before the switch. - Acceptance: the parity test; a scheduled run survives a restart mid-run in a test.
28. **FR-28**: The pre-fill caller (`WorkspacePrefillAi`) moves off the node engine to a prompted Action in request, and the profile engine branch in `AppOnlyAnalysisService` is removed after a dev check that no Binding routes profile to another playbook name. Each behind a parity test; FR-07's baseline shrinks. #3659 and #3661 go with the moves they affect. - Acceptance: parity tests; the dev check recorded; baseline entries removed.

**Ongoing: coordination role**

29. **FR-29**: The tenant register, rules R1–R8, the removal runbook and the coordination map are kept current in `coordination/`. Shared-change notices are logged. Owed notices are sent: intake-r1 and specialist-legal-agents-r1 when FR-14 merges; mcp-r2 before any `spaarke_run_playbook` argument or `sprk_playbookrun` column change; content owners before each D7 check merges. - Acceptance: each notice is logged in `coordination/coordination-map.md`.

### Non-Functional Requirements

- **NFR-01**: BFF publish size: each task measures its delta against a fresh master build; net zero or smaller over the project (node-engine retirement and dead code shrink it). No new packages planned; no Functions or Durable Task packages in `Sprk.Bff.Api`.
- **NFR-02**: System-run row writes are fail-safe and must not throttle bulk upload. Measured on dev with a bulk upload before enabling, with a per-kind switch.
- **NFR-03**: Every background handler is idempotent per unit of work under at-least-once delivery (ADR-004, ADR-052).
- **NFR-04**: Logs carry identifiers, sizes, timings and outcome codes only; no document content, prompts or responses (ADR-015).
- **NFR-05**: Every new or changed guard ships with must-fire and must-not-fire controls and runs in the blocking CI tier (root `CLAUDE.md` enforcement ladder).
- **NFR-06**: Nothing is switched off before its replacement is proven by a parity test on recorded inputs.
- **NFR-07**: The BFF runner's volume cap is set from a dev measurement (Dataverse writes per run, throughput at about 1,000 runs) and recorded with the ADR-052 amendment.

## Technical Constraints

### Applicable ADRs

- **ADR-052**: Workload placement. Durable Task only in its own host, never in `Sprk.Bff.Api`; a hand-rolled state machine needs a written reason.
- **ADR-039**: Grounded execution, closed catalogues; the node-graph engine is frozen; composites are `coded` workflows (with the 2026-11-25 amendment in PR #3213).
- **ADR-013**: AI architecture; facades; `invoke(bindingId, args)`.
- **ADR-043**: One input model for completions.
- **ADR-015**: AI data governance.
- **ADR-004**: Async job contract.
- **ADR-036**: Background-job infrastructure (`IScheduledJob`).
- **ADR-017**: Async job status and stable error codes.
- **ADR-010**: DI minimalism.
- **ADR-008**: Endpoint filters for authorization (A1 service-side check).
- **ADR-001**: Minimal API BFF runtime.
- **ADR-014**, **ADR-016**: Caching; cost, rate limits and backpressure.
- **ADR-028**: Auth (D5 is out of scope; no user token leaves a request).

### MUST Rules (from ADRs)

- ✅ MUST record each background component's host decision in its Placement Justification, citing ADR-052 signals and costs (ADR-052).
- ✅ MUST make every background handler idempotent per unit of work (ADR-052, ADR-004).
- ✅ MUST route AI through facades and `ActionRunner`; `invoke(bindingId, args)` is the canonical verb (ADR-013, ADR-039).
- ✅ MUST author new composite capabilities as `coded` workflows (ADR-039).
- ✅ MUST persist run status and the final outcome with stable error codes; authorize status reads (ADR-017).
- ✅ MUST use `IScheduledJob` with one dispatch per schedule for schedule-driven BFF work (ADR-036).
- ✅ MUST use feature-module DI and the Options pattern with `ValidateOnStart()` (ADR-010).
- ✅ MUST use endpoint filters for resource authorization of resources the request names (ADR-008).
- ❌ MUST NOT put Durable Task or Functions packages in `Sprk.Bff.Api` (ADR-001, ADR-052).
- ❌ MUST NOT let a caller's token leave the request that holds it, except the detached caller run (ADR-052).
- ❌ MUST NOT add new capability on the frozen node-graph engine (ADR-039).
- ❌ MUST NOT extend `sprk_processingjob` with new `JobType` values to track scheduled jobs (ADR-036).
- ❌ MUST NOT add a hand-rolled timer `BackgroundService` or a new WebJob (ADR-052).
- ❌ MUST NOT put document bytes in Service Bus payloads, or log document content, prompts or responses (ADR-015, ADR-004).
- ❌ MUST NOT add new direct CRUD-to-AI dependencies (ADR-013).
- ❌ MUST NOT retry without bounds or run unbounded `Task.WhenAll` against throttled services (ADR-016).

### Existing Patterns to Follow

- Durable runs: `Services/Intake/IntakeRunJobHandler.cs`, `IntakeRunStore.cs` (row-version claim, stored step results, waits).
- Caller-scoped checks: `Api/Filters/SemanticSearchAuthorizationFilter.cs` (`SearchDocumentsAsCallerAsync`).
- Run record: `Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs` (`WriteRunAsync`, fail-safe).
- Shrink-only ratchets: `tests/Spaarke.ArchTests/NavPropDiscoveryRatchetTests.cs`, `CurrentVersionReaderRatchetTests.cs`, `D7SharedNdaStandardGuardTests.cs`.
- Agreement checks between components: `tests/Spaarke.ArchTests/IntakeEngineTimeoutFloorAgreementTests.cs`.
- Scheduled catch-up: `Services/Ai/Jobs/DeletedDocumentIndexSweepJob.cs` (`IScheduledJob`).
- Facades: `Services/Ai/PublicContracts/` (see `.claude/patterns/CAPABILITY-INDEX.md`).

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Canonical copy in `design.md` (unchanged here):

```xml
<hot-path-declaration>
  <bff-api>YES: Services/Ai/** (PlaybookOrchestrationService and node executors, DetachedPlaybookRunner, PlaybookRunRecordStore, AppOnlyAnalysisService, RagService, VisualizationService, Narrators/**), Services/Jobs/RecordSyncJob.cs, Services/RecordMatching/**, Services/Workspace/BriefingService.cs, Api/Ai/PlaybookRunEndpoints.cs, Api/Ai/ChatEndpoints.cs (dead playbook-dispatch remnants), Api/DocumentOperationsEndpoints.cs, Infrastructure/DI/AnalysisServicesModule.cs and JobProcessingModule.cs. Engine work (§5) also touches Services/Intake/** after intake-pipeline-r1 agrees. Api/Mcp/** only for #3615, after mcp-r2 agrees.</bff-api>
  <spaarke-ai>YES: src/solutions/SpaarkeAi/src/components/conversation/usePlaybookOptions.ts and its test (#3650), plus SprkChat types. Narrow.</spaarke-ai>
  <ci-workflows>NO for the two ratchet guards: they are ArchTests in tests/Spaarke.ArchTests, which the existing test workflows already run. TO DECIDE IN THE SPEC for the D7 checks (Phase 2b): D7-1 and D7-4 can be tests the existing workflows run, but D7-2 (intake's engine image built from src/accelerators) may need a workflow or Dockerfile change, which would make this YES.</ci-workflows>
  <skill-directives>YES: .claude/constraints/copilot-tenant.md (register paths and the coordination session, §10.2). No .claude/skills edits. PR #3213 also edits .claude/adr, .claude/patterns/CAPABILITY-INDEX.md and .claude/FAILURE-MODES.md.</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

**Decided in this spec**: ci-workflows is **NO**. D7-2 is a test over the existing Dockerfile and repo tree (FR-11); the image build workflow already rebuilds on accelerator engine changes. The ADR-052 amendment (FR-26) adds an `.claude/adr` edit to skill-directives.

**Placement Justification** (`.claude/constraints/bff-extensions.md`; ≤ 60 MB publish ceiling, delta per task):
- Defect fixes, run record, D6 seams and index fills: BFF, where the code already is; no ADR-052 F-signal.
- ArchTests: `tests/Spaarke.ArchTests`; not shipped.
- BFF durable runner (FR-25): BFF. Signals B2 (uses BFF facades, `ActionRunner`, Dataverse, SPE) and B3 (light, low-volume work) outweigh F5 for work that meets the routing rule. The written reason for a hand-rolled state machine is the ADR-052 amendment (FR-26).
- Heavy durable work: Durable Task in the rules engine project's own host (F2, F5), activities executed by BFF job handlers. Not built here.

### New Components (§11 three-question gate)

Searches and candidates: `notes/reuse-scan.md`.

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `IPlaybookRunAi` cancel member (FR-04) | `PlaybookOrchestrationService.CancelAsync:477` (per-instance), `DetachedPlaybookRunner` | Yes: extend the facade and the runner, which holds live runs | A user or Copilot cannot stop a 50-minute run, which also holds one of the caller's three run slots |
| Failure category on the run read (FR-05, done) | `PlaybookFailureCategories.cs`, `sprk_errorcode` | Already built under #3615; nothing new | Copilot offers retries for configuration faults |
| System-run read rule (FR-15) | `PlaybookRunRecordStore.GetOwnedRunAsync` (owner only) | Yes: extend the read with admin and document-access branches | System run rows are unreadable by anyone |
| Similar-documents caller check (FR-18) | `VisualizationAuthorizationFilter`, `SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync` | Yes: lift the filter's check into an `...AsCallerAsync` method | NDA review and intake cannot find precedent, or copy the check |
| Party fields on the files index (FR-19) | `spaarke-files-index.json` (parent-entity fields only), `DocumentProfileOutputMapper.cs:70` | Yes: extend the index schema and `FileIndexingService` | No counterparty filter for precedent search |
| Three ArchTests (FR-07, FR-08, FR-09) | `ADR013_AiBoundaryTests` (a different boundary), the ratchet tests above | Partly: same project and pattern; a different rule each | The node engine gains callers, MCP and Assistant bypass facades, a third runner appears |
| D7-2, D7-4 checks (FR-11, FR-13) | `Sprk.Intake.EngineJob/Dockerfile:74`, `playbook_parse.py`, `legal-playbook.schema.json` | Yes: build on the existing parser and schema | The two editions drift in redlines and review rules without any build failing |
| Durable-workflow contract and runner core (FR-24, FR-25) | `IIntakeHarness`, `IntakeRunStore`, `IntakeRunJobHandler`; `ICodedWorkflow` | Yes: extract and reuse; no new table, store or runtime | Scheduled work and the specialist agents' automated door stay on the node engine (no waits, lost on restart, no run record), or each builds its own runner |
| Typed run arguments and "on behalf of" (FR-24a) | `IPlaybookRunAi.StartAsCallerAsync` parameters + `sprk_inputcontextjson`; intake's `initiatedBy` and seed | Yes: extend the run-start parameters and `sprk_inputcontextjson`; intake maps into them (owner, 2026-12-07). One new column for "on behalf of", agreed with mcp-r2 | Automated runs cannot say whose behalf they act on; Binding runs keep `"{}"` |
| Indexing retry path (FR-21) | `RagIndexingJobHandler`; `DeletedDocumentIndexSweepJob` pattern; `ScheduledRagIndexingService` (hand-rolled timer) | Yes: retries through `RagIndexingJobHandler`, catch-up as an `IScheduledJob` (owner, 2026-12-07) | A document can stay out of search indefinitely |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-052 | "Hand-rolled Service Bus + state machine needs a written reason"; no rule says which durable work stays in the BFF | The BFF runner becomes a sanctioned durable host beside Durable Task | B | Amend ADR-052 with the two-host routing rule (FR-26). The amendment is the written reason; it merges with or before the first runner PR |
| ADR-039 (2026-11-25 amendment, PR #3213) | A multi-step playbook is "a `coded` workflow"; "MUST NOT introduce a second AI-run store" | Durable coded workflows keep job state on `sprk_processingjob` beside the run record | B | Amend to name both durable hosts, with `sprk_processingjob` as the BFF runner's job state and `sprk_playbookrun` as the one run record; with the first runner PR |
| ADR-036 | "MUST NOT extend `sprk_processingjob` with new `JobType` values to track scheduled jobs" | Generic durable runs, including those a schedule starts, live on `sprk_processingjob` | C | Reuse job type 7 with the existing harness-key column as discriminator; no new value. The scheduled job itself stays an `IScheduledJob` and is not a playbook |
| ADR-013 | "`invoke(bindingId, args)` is the canonical facade verb" | Binding runs take no arguments today (`ArgumentsJson = "{}"`) | C | Typed arguments are added (FR-24); this complies, no amendment |
| ADR-043 | Converge `ActionRunner` and `AiCompletionNodeExecutor` on one input model | The node executor calls `IOpenAiClient` directly | C | Resolved by moving callers off the node engine and retiring it (FR-28, r2); no new node capability |
| ADR-008 | Endpoint filters authorize the resources a request names | Reading a System run by document access checks documents the run row names, not the request | C | Service-side check under A1's conditions, reusing the existing document access checks (FR-15) |

## Success Criteria

1. [ ] Every in-scope issue is closed by a merged PR, the user-visible six first. - Verify by: the issue list on Issue #3667.
2. [ ] The node-engine, facade and no-third-host ratchets fail the build on a new violation, with today's violations as named baselines. - Verify by: their must-fire controls in blocking CI.
3. [ ] D7 checks 1, 2 and 4 are blocking; check 3 is blocking once the schema exists. - Verify by: must-fire controls; content owners' agreement logged.
4. [ ] Every AI run kind writes a `sprk_playbookrun` row, and a status read returns the failure category to the readers FR-15 names. - Verify by: per-kind and per-reader tests; a dev check after deploy.
5. [ ] A server capability can ask for similar documents as the caller, and filter documents and records by party. - Verify by: FR-18 to FR-20 tests and a dev filter check.
6. [ ] Each convergence pair runs on one component, proven by a parity test before the switch. - Verify by: the three parity tests; duplicates deleted.
7. [ ] The durable-workflow contract exists, intake runs on it unchanged, and scheduled runs are its first non-intake user. - Verify by: intake's test suite; FR-27's parity and restart tests.
8. [ ] The routing rule is in ADR-052, with a measured volume cap. - Verify by: the merged amendment and the recorded measurement.
9. [ ] Pre-fill and the profile fallback are off the node engine. - Verify by: parity tests; the FR-07 baseline shrinks by those entries.

## Dependencies

### Prerequisites

- Owner approval of PR #3665 (Phase 0b; PR #3213 merges with it).
- intake-r1's Phase 1 closed before the runner extraction (FR-25).
- specialist-legal-agents-r1's Phase 1 positions schema before D7-3 (FR-12).
- #3615 (done); #3655 merged before Phase 4; Phase 2 guards before Phase 5.

### External Dependencies

- intake-r1: agrees every `Services/Intake/**` change, D7-2 and D7-4.
- mcp-r2: agrees the `sprk_playbookrun` schema changes (FR-14 trigger source and `sprk_triggeredby`, FR-24a "on behalf of"); told before any `spaarke_run_playbook` or `sprk_playbookrun` change.
- accelerator-r1: agrees D7-2 and D7-4.
- uac-r2: dev deploys and dev setting changes, with the owner's go per SHA.
- The rules engine project: the Durable Task host for heavy durable work (not spec'd yet). Nothing in r1 waits on it.
- Owner decision C2 (the #3536 fallback rule) shrinks the D7-4 baseline when made.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Engine | Which runtime is the Spaarke engine for automated multi-step work? | (b), intake's stage runner, generalised; "proceed as per recommendations" (2026-12-04) | One multi-step model: coded workflows whose steps are Actions |
| Durable host | Where do durable runs execute? | Two hosts, one contract (2026-12-06): BFF runner for light durable work, Azure Durable Task in the rules engine project for the rest | FR-24 to FR-26; ADR-052 amendment |
| BFF runner in r1 | Does r1 make the runner usable by workflows other than NDA intake? | Yes, in r1, with intake-r1 after its Phase 1; scheduled runs first | FR-25, FR-27 |
| Routing rule | What decides the host? | By shape: sequential steps, no fan-out, no durable timers, under a volume cap; waits of any length allowed | FR-26; intake's approval wait stays on the BFF runner |
| #3650 | How is the Console picker fixed? | Route via chat dispatch | FR-01 |
| Run-row readers | Who can read rows of System runs? | Admins, plus anyone who can open the document or matter the run worked on | FR-15 |
| #3654 | The two unread settings? | Delete, unless a customer stamp sets either to false | FR-17 |
| D7 | Who builds the D7 checks? | This project builds checks 1–4; content stays with its owners ("Yes, consolidation", 2026-12-04) | FR-10 to FR-13 |
| Coordination | Fold in copilot-platform-coordination? | Yes (2026-12-04); register-only PRs merge when CI is green | FR-29 |
| Reuse: run arguments | Which existing piece carries typed run arguments and "on behalf of"? | The run-start parameters and `sprk_inputcontextjson`, declared per workflow, versioned, references only; "on behalf of" a separate server-set identity field; intake maps its request into it (2026-12-07) | FR-24a; one input model for every orchestrator |
| Reuse: indexing retry | Which existing piece carries #3657's retry and catch-up? | Job retry through `RagIndexingJobHandler` plus a scheduled sweep like `DeletedDocumentIndexSweepJob` (2026-12-07) | FR-21; no hand-rolled timer |

## Assumptions

- **Failure categories**: Withdrawn 2026-12-07. The owner accepted `invalid-configuration`/`transient`/`internal` on 2026-12-06, but #3615 had already shipped `configuration`/`transient`/`access`/`input`/`unknown`; renaming would change mcp-r2's tool contract for no gain, so the shipped vocabulary stays (pipeline discovery).
- **Send to Index**: Assuming index without re-profile, with a message when it cannot - affects FR-02. (Accepted.)
- **Cancel timing**: Assuming cancel between steps; a running AI call finishes and its result is dropped - affects FR-04, FR-25. (Accepted.)
- **Party data**: Assuming the profile's extracted names as text, not linked records - affects FR-19. (Accepted.)
- **D7-2 form**: Assuming a blocking test over the Dockerfile and repo tree, no CI workflow change - affects FR-11 and the hot-path ci-workflows value. (Accepted.)
- **D7-4 form**: Assuming the rule list builds on the accelerator's playbook format and parser - affects FR-13. (Accepted.)
- **r1 close**: Assuming r1 closes after Phases 1–5, the runner extraction with scheduled runs, and the pre-fill and profile-fallback moves; other node-engine moves in r2 - affects Phase 6 scope. (Accepted.)
- **Volume cap**: Assuming the BFF runner's cap comes from a dev measurement - affects FR-26, NFR-07. (Accepted.)

## Unresolved Questions

- [x] Owner decision C2 (the #3536 fallback rule): made 2026-12-25, the server accepts a clause at the Fallback. FR-13's baseline shrinks when intake's prompt PR lands.
- [ ] PR #3665 approval - Blocks: Phase 0b.

---

*AI-optimized specification. Original design: design.md*
