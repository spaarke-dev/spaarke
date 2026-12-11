# Task briefs — spaarke-rules-engine-r1

> Written 2026-12-08 by project-pipeline Step 3 (decomposition half). There is one `## NNN — title` section per task in `../tasks/TASK-INDEX.md`. The POML stage writes each POML from its section. It copies the **Acceptance** list verbatim into `<acceptance-criteria>` and the **Steps** into `<steps>` in the stated mode.
>
> Sources: `../spec.md` (FR/NFR, ADR Tensions, U-list), `../design.md` v0.5.2, `../plan.md`, `../CLAUDE.md`, `discovery-2026-12-08.md`, `review-legacy-rules-2026-12.md` §4, `review-helios-docketing-2026-12.md` §10–§12, `research-rules-ai-ipdata-2026-12.md` §3.3, IP fact contract 1.2.0 (`spaarke-ip-module-r1/notes/ip-fact-contract-v1.md`), and onboarding `notes/invariant-registry-contract.md`.

## Shared defaults

Each brief names the bundles it uses. A bundle's items are part of that brief's constraints, escalation triggers and acceptance criteria, and the POML stage expands them inline.

### CORE-COMMON: pure core `src/server/shared/Spaarke.Rules`

- **Constraints**:
  - **Pure.** No reference to Dataverse SDK, `Spaarke.Dataverse`, ASP.NET, `HttpClient`, `System.IO.File`, `DateTime.Now`, `DateTimeOffset.UtcNow` or `Environment`. Time enters only as a NodaTime `LocalDate` or `Instant` argument. The purity ArchTest from 100 enforces this. Source: spec NFR-01, design §4.3. Scope: every file under `src/server/shared/Spaarke.Rules/**`.
  - **Dates.** Dates are NodaTime `LocalDate` with an explicit office time zone. There is no `DateTime` arithmetic. Source: FR-02. Scope: same.
  - **Determinism.** The same inputs give byte-identical output, with no dictionary-order or culture dependence. Use `CultureInfo.InvariantCulture` and ordinal comparers. Source: FR-01, FR-03. Scope: same.
  - **Packages.** NodaTime is the only new package unless an escalation approves another. Source: ADR-029 / root §10. Scope: `Spaarke.Rules.csproj`.
  - **Tests.** Tests go in `tests/unit/Spaarke.Rules.Tests/{Area}/`. Never put them under `tests/unit/domain/**`, which compiles into `Sprk.Bff.Api.Tests.csproj` (CLAUDE.md gotcha). Source: ADR-038, `docs/standards/TEST-ARCHITECTURE.md`. Scope: tests this task adds.
  - **Shared project.** The new shared project is sanctioned by ADR tension row 2, "Spaarke.Rules shared project, Path C". Do not add other projects to the shared set. Source: ADR-012. Scope: `src/server/shared/`.
- **Verify**:
  - `dotnet build src/server/shared/Spaarke.Rules` exits 0 with 0 warnings.
  - `dotnet test tests/unit/Spaarke.Rules.Tests` exits 0.
  - The purity ArchTest is green.
- **Escalate if**:
  - the task needs I/O, a clock or a Dataverse type inside the core;
  - it needs a package other than NodaTime;
  - a golden or edge-case expectation looks legally wrong (record it; never "fix" the expectation to match the code).
- **Knowledge**: `../design.md` §6, `../spec.md` FR-01..FR-09, `src/server/shared/CLAUDE.md`, `docs/standards/TEST-ARCHITECTURE.md`, `docs/adr/ADR-038-testing-strategy.md`.

### BFF-COMMON: anything under `src/server/api/Sprk.Bff.Api/**`

- **Constraints**:
  - **Hygiene.** Follow `.claude/constraints/bff-extensions.md` (root §10). Restate the Placement Justification in the task notes. Record the publish-size delta against a fresh master build: ≥ +5 MB needs written justification, ≥ 55 MB total triggers an architecture review, ≥ 60 MB is a hard stop. No new HIGH CVE (`dotnet list package --vulnerable`). Run `/conflict-check` before the PR. Scope: files the task creates or edits under the BFF.
  - **DI.** Registrations go only in the task's own `Infrastructure/DI/RulesModule.{Area}.cs`, the stub that 210 created. Source: ADR-010. Scope: DI.
  - **Endpoints.** Endpoints are minimal API in the task's own `Api/Rules/Rules{Area}Endpoints.cs`, with authorization through endpoint filters and errors as ProblemDetails. Every endpoint requires auth. Source: ADR-001, ADR-008, ADR-019, root §9. Scope: endpoints.
  - **Ids.** Ids are canonical GUIDs per ADR-044. Logs carry ids only, never rule text, document text or facts with client data (ADR-015).
  - **Background work.** Queue work is an ADR-004 `IJobHandler`; schedules are ADR-036 `IScheduledJob` with `RedisScheduledJobLease`. No hand-rolled `BackgroundService` (ADR-052). Scope: background work.
  - **Writes.** Writes to `sprk_event` go through the server-side write path that 305 extends. No plugins, and one owner per invariant (ADR-002, `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`). Scope: Dataverse writes.
  - **Tests.** Tests go under `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/{Area}/` and, for auth, `tests/integration/auth/Rules/` (ADR-038 KEEP paths).
- **Verify**:
  - `dotnet build src/server/api/Sprk.Bff.Api/` exits 0.
  - `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` exits 0.
  - The ArchTests are green.
  - The task notes record the publish-size delta and the CVE scan.
- **Escalate if**:
  - the publish delta is ≥ +5 MB, or the task needs a new package;
  - `/conflict-check` reports overlap with an open PR;
  - the task needs to edit another area's `RulesModule.*` or `Rules*Endpoints` file, or a file owned by another project (hot path, `projects/INDEX.md`);
  - a change touches auth, secrets or tenant isolation beyond what the brief names.
- **Knowledge**: `.claude/constraints/bff-extensions.md`, `.claude/rules/bff-hygiene.md` (auto-loads), `.claude/patterns/CAPABILITY-INDEX.md`, `.claude/constraints/{jobs,api,data,auth}.md`, `docs/standards/TEST-ARCHITECTURE.md`.
- **§11**: every brief that adds a service, interface, registration or endpoint states Existing / Extension / Cost below. Pure modification of existing surface needs none.

### CONTENT-COMMON: rule content, migration output, signal maps, calendars

- **Constraints**:
  - **Assurance.** Every migrated or Helios-derived artifact carries `assurance: "migrated-draft"` or `"helios-draft"` and renders "draft - not counsel-verified". Nothing is ever labelled `verified` in R1. Source: owner directive, spec A1. Scope: every file under `content/docketing/**`.
  - **Inferred closures.** A closure group inferred by migration ships in `confirm` mode until a reviewer marks it reviewed. Source: design §12.1. Scope: rule content.
  - **Legacy data.**
    - Raw legacy data stays outside the repo at `C:\code_files\spaarke-rules-legacy-data\legacy-json\`. Only generated draft rule JSON and reports go into the repo.
    - Never open, read, list the contents of, or load any file whose name starts with `tblAppToken`, `tblUserInfo` or `Sessions`, including the `*_dss_tracking.json` files present in that folder.
    - Source: owner directive, CLAUDE.md gotcha. Scope: every reader of legacy data.
  - **Clean content.** No client names, matter numbers or personal data in content, fixtures or reports. Source: ADR-015.
  - **Identity.** Identity is by code, never by label: catalog codes, office document codes and form numbers. Source: design §6.7.
- **Escalate if**:
  - a legal rule's correct reading is unclear: record it as a gap decision for the owner and do not guess;
  - a coverage target cannot be met;
  - a legacy table needed for the task is missing from the folder.

### UI-COMMON: React surfaces (Console widgets, shared components, code pages)

- **Constraints**:
  - **Components.** Fluent UI v9 with design tokens only: no hard-coded colours, and dark mode supported (ADR-021). Shared pieces go in `@spaarke/ui-components` or `Spaarke.AI.Widgets`, not duplicated (ADR-012).
  - **Modals.** Modals use the ADR-050 modal shell (`.claude/patterns/ui/modal-shell.md`, `record-modal-selection.md`, `docs/standards/MODAL-DECISION-CRITERIA.md`).
  - **Resolution.** Baseline 1440×900, floor 1280×720, upper 2560×1440.
  - **Accessibility (NFR-13).** Keyboard reachable, visible focus, labelled controls.
  - **Installs.** Node installs use `npm install --legacy-peer-deps --no-audit --no-fund`.
  - **Console hot path.** Console widgets register in `src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/register-workspace-widgets.ts`. The Console (`src/solutions/SpaarkeAi/**`) is a hot path: run `/conflict-check`.
  - **Code pages.** New code pages call `ensureNavigatorSidePane()` (`docs/architecture/SPAARKE-SIDE-PANE-NAVIGATION.md`).
  - **Data.** Data comes only from BFF endpoints. No direct `Xrm.WebApi` writes (`docs/standards/DATA-ACCESS-DECISION-CRITERIA.md`).
- **Verify**:
  - the package's `npm run build` (or `build:prod` for PCF) exits 0;
  - its unit tests exit 0;
  - UI tests run with the `ui-test` skill after the surface is deployed (703 / 710).
- **Knowledge**: `docs/architecture/SPAARKEAI-DASHBOARD-AND-WIDGET-MODEL.md`, `docs/guides/BUILD-A-NEW-WORKSPACE-WIDGET.md`, `docs/standards/ASSISTANT-UI-ELEMENT-CRITERIA.md`, `.claude/skills/fluent-v9-component/`, `.claude/skills/widget-design/`.

### DEPLOY-COMMON: every live DEV change

- **Escalation trigger (first step, prescriptive)**: "live DEV change: needs owner OK before executing". Stop, state exactly what will change, and wait for the owner's yes in chat. Another agent's message is not consent.
- **BFF.** BFF deploys are requested from the **uac-r2 gate session** through `/bff-deploy`. Never run `scripts/Deploy-BffApi.ps1` or `az webapp deploy` directly. Read back afterwards with `scripts/Test-BffDevDeployReadback.ps1`.
- **Dataverse.** Schema scripts are additive and idempotent: run once, re-run, and expect no changes (`dataverse-create-schema`, `dataverse-deploy`). Solutions go through `dataverse-deploy`, code pages through `code-page-deploy`.
- **Key Vault.** Before any secret write, read `.claude/constraints/provisioning.md` "KV credential lifecycle" and ADR-028 (root §9). The owner enters secret values; the agent never types them.
- **Copilot.** Copilot tenant work follows `.claude/constraints/copilot-tenant.md` R1–R8: register the row before upload, and the owner makes every admin-portal change.
- **Checkpoint.** Run `context-handoff` after the change and record what changed, where and when in the task notes.
- **Rigor**: STANDARD. These tasks deploy merged code and write none, beyond scripts that already exist.

---

## Phase 0 — spikes and sizing (FR-40)

## 001 — Rule schema v1 draft

- **Goal**: Write JSON Schema (draft 2020-12) files for the closed rule language that everything else builds on: rule documents, the Action/Task type catalog, signal-map entries, office calendars and parameter sets. The schema fixes:
  - the operator set: `anchor`, `plus`, `minus`, `endOfMonth`, `anniversary`, `earliestOf`, `latestOf`, `window`, `cap`, `roll` (forward / none / backward), `notificationFiction`, `graceAfter` and `shiftDays`; `plusBusinessDays`, `nextFixedDate`, `statedPeriod` and `actionFactDate` are reserved and rejected in v1;
  - the hit policies Unique, Priority and Collect;
  - the rule types `DeadlineFamily`, `Watch`, `CycleSchedule` (the 14 Helios parameters), `FieldDerivation` and `Notice`;
  - task blocks with closure groups `firstCompletes`, `each` and `closedByAction`;
  - completion Actions per Task-type outcome.
- **FR/NFR**: FR-01, FR-04, FR-05, FR-06, FR-07, FR-40.
- **Files**:
  - create `content/docketing/schema/rule.schema.json`, `catalog.schema.json`, `signal-map.schema.json`, `calendar.schema.json` and `parameters.schema.json`;
  - create `content/docketing/schema/examples/` with one valid and one invalid example per schema;
  - create `content/docketing/README.md`, the folder map, which only this task writes;
  - create `notes/schema-v1.md`, the rationale and the open gaps for 005.
- **Reference**: `../design.md` §6.1–§6.8 and §8.1; `review-helios-docketing-2026-12.md` §10–§12 (the 14 CycleSchedule parameters); `review-legacy-rules-2026-12.md` §4 step 4 (block shapes).
- **Constraints**:
  - CONTENT-COMMON.
  - The schema is closed: `additionalProperties: false` everywhere, and there is no expression language (design §6.1). Scope: `content/docketing/schema/**`.
  - Codes, not labels, are the keys (§6.7).
- **Knowledge**: design §6, §7.1, §8.1; spec FR-01..FR-07.
- **Steps** (directional):
  1. Draft the operator and rule-type grammar from design §6.
  2. Encode the block and closure model, and the completion Actions.
  3. Encode the catalog, signal map, calendar and parameter shapes.
  4. Write the valid and invalid examples.
  5. Validate every example with a schema validator (for example `npx ajv-cli validate --spec=draft2020`) and record the command in the notes.
  6. Write `notes/schema-v1.md` with the open gaps for 005.
- **Escalate if**:
  - a design-required construct cannot be expressed without an expression language;
  - design and spec disagree on an operator or rule type.
- **§11**: n/a (content schema; no code surface).
- **Outputs**: the five schemas (JSON Schema), the examples, `content/docketing/README.md`, `notes/schema-v1.md`.
- **Acceptance**:
  1. All five schema files parse and validate as draft 2020-12.
  2. Every valid example passes and every invalid example fails, with the failing keyword recorded.
  3. A rule using a reserved operator (`plusBusinessDays`) fails validation.
  4. A rule with an unknown property fails validation.
  5. The rule schema expresses all five rule types, all three hit policies and all three closure kinds. Each has at least one valid example.
  6. `notes/schema-v1.md` lists every open gap with an id, ready for 005.
- **Tier**: opus/high. The schema is the contract for the whole project, and mistakes propagate. **Rigor**: STANDARD (content and schema; no runtime code). **Group**: W01a; parallel-safe true. **Deps**: none.

## 002 — Date edge-case golden corpus

- **Goal**: Turn the 38 date edge cases in `research-rules-ai-ipdata-2026-12.md` §3.3, plus the R5/R6 extensions from the legacy review, into machine-readable golden cases. Each case states its inputs, its expected computed date and rolled date, and its legal source. The cases are the contract for 103, 104 and 113.
- **FR/NFR**: FR-02, FR-40.
- **Files**:
  - create `content/docketing/golden/golden-case-v1.schema.json`, which this task owns;
  - create `content/docketing/golden/date-edge-cases/case-NNN.json`, one file per case;
  - create `content/docketing/golden/date-edge-cases/calendars/*.json`, the minimal fixture calendars the cases need;
  - create `content/docketing/golden/date-edge-cases/README.md`.
- **Reference**: research §3.3 (cases 1–38, including 17–18 EUIPO and 38, the org-rule scope clash); review-legacy §4 step 10 (the 2020-10-02 regression) and the R5/R6 gap ids.
- **Constraints**:
  - CONTENT-COMMON.
  - Each case carries `source` (statute, rule or MPEP/TMEP section) and `expected.computed` plus `expected.rolled`.
  - Cases that need a construct reserved in v1 are marked `status: "reserved"`, not dropped.
  - Case 38 is an R2 org-rule case: mark it `phase: 3` and keep it.
- **Knowledge**: research §3.3; design §6.4.
- **Steps** (prescriptive for the format, directional for the content):
  1. Write `golden-case-v1.schema.json` with the fields id, title, jurisdiction, operatorChain, inputs, calendarRefs, expected, source, status and phase.
  2. Transcribe the 38 cases.
  3. Add the R5/R6 extensions and the 2020-10-02 regression case.
  4. Add fixture calendars.
  5. Validate every case against the schema.
- **Escalate if**: a case's expected date cannot be confirmed from the cited source. Mark it `status: "unconfirmed"` and list it for the owner.
- **§11**: n/a.
- **Outputs**: the golden-case schema, ≥ 41 case files, the fixture calendars, the README.
- **Acceptance**:
  1. ≥ 41 case files exist: the 38 cases, the R5/R6 extensions and the regression case.
  2. Every case validates against `golden-case-v1.schema.json`.
  3. Every case has a non-empty `source`.
  4. Every case has both `expected.computed` and `expected.rolled`, or `status: "reserved"`.
  5. Cases 17, 18 and 38 are present with their phase or status set, not omitted.
  6. No case references a calendar that does not exist under `calendars/`.
- **Tier**: opus/high (date edge cases are high-judgment legal content). **Rigor**: STANDARD. **Group**: W01a; parallel-safe true. **Deps**: none.

## 003 — Migration spike steps 0–3: freeze, normalise, classify, vocabulary

- **Goal**: Build the spike migration tool as a C# console that reads the decoded legacy tables and performs plan steps 0–3: freeze, normalise, classify and vocabulary.
  - **Freeze**: a hash manifest of the input files.
  - **Normalise**: a typed model of rules, outcomes and links.
  - **Classify**: by jurisdiction, IP type, stage and rule kind.
  - **Vocabulary**: the distinct subjects, event codes and document codes, as candidate catalog codes.

  The tool reads `C:\code_files\spaarke-rules-legacy-data\legacy-json\` in place. There is no copy step.
- **FR/NFR**: FR-11, FR-40.
- **Files**:
  - create `src/server/tools/Spaarke.Rules.Migration/Spaarke.Rules.Migration.csproj` (net10.0, console), `Program.cs`, `Input/LegacyTableReader.cs`, `Input/ForbiddenTables.cs`, `Normalise/`, `Classify/` and `Vocabulary/`;
  - create `tests/unit/Spaarke.Rules.Migration.Tests/` (xUnit);
  - create `content/docketing/migration/reports/freeze-manifest.json`, `classification.json`, `vocabulary.json` and `counts.md`;
  - create `notes/migration-spike.md`, with the steps 0–3 section.
  - Do NOT add either project to `Spaarke.sln`; 203 does that.
- **Reference**: `review-legacy-rules-2026-12.md` §4 steps 0–3 and its table descriptions; `notes/legacy-ip-rules-inventory.md`. Console pattern: any `src/server/tools/*` absent, so follow the `Spaarke.Scheduling` csproj conventions (`src/server/shared/Spaarke.Scheduling/Spaarke.Scheduling.csproj`).
- **Constraints**:
  - CONTENT-COMMON (legacy-data rules are binding).
  - The legacy folder path is a command-line argument, defaulting to the path above. Nothing from the folder is copied into the repo.
  - `ForbiddenTables` refuses any file whose name starts with `tblAppToken`, `tblUserInfo` or `Sessions` (case-insensitive) before opening it, and exits non-zero if asked to read one. This is enforcement-ladder rung "guard", with must-fire and must-not-fire tests.
  - The tool enumerates only an explicit allow-list of rule tables; it never globs and reads everything.
- **Knowledge**: review-legacy §2–§4; legacy inventory note.
- **Steps** (directional):
  1. Write `ForbiddenTables` and its tests first.
  2. Write the allow-listed reader and the freeze manifest (SHA-256 per file, row counts).
  3. Normalise into typed records.
  4. Classify.
  5. Extract the vocabulary.
  6. Self-check the counts: 3,415 rules, and per-table row counts equal to the manifest.
  7. Write the reports and the note.
- **Escalate if**:
  - the rule count differs from 3,415;
  - a needed table is missing from the folder;
  - any step would require reading a forbidden table.
- **§11**:
  - Existing: none. There is no migration tool in the repo (Grep `Rules.Migration` returns nothing).
  - Extension: there is no host to extend, and it must stay outside the BFF and the core because it reads raw legacy data.
  - Cost: without it, FR-11 and the Phase 0 spike cannot run.
- **Outputs**: the tool project and its tests, the four report files under `content/docketing/migration/reports/`, the note section.
- **Acceptance**:
  1. `dotnet run --project src/server/tools/Spaarke.Rules.Migration -- freeze classify vocabulary` exits 0 and writes the four reports.
  2. `counts.md` shows 3,415 rules, and every table's row count matches `freeze-manifest.json`.
  3. Running twice produces byte-identical reports.
  4. A unit test proves `ForbiddenTables` rejects `tblAppToken.json`, `tblUserInfo_dss_tracking.json` and `Sessions_dss_tracking.json` (must-fire) and accepts an allow-listed rule table (must-not-fire).
  5. The tool exits non-zero when pointed at a forbidden file name.
  6. No file under `content/docketing/migration/` contains a raw legacy row, only aggregates, codes and ids.
  7. Neither project appears in `Spaarke.sln`.
- **Tier**: sonnet/xhigh. This is mechanical reading with strict self-checks; the judgment comes in 004. **Rigor**: FULL (new code reading sensitive data, with a guard). **Group**: W01a; parallel-safe true. **Deps**: none.

## 004 — Migration spike steps 4–7: US blocks, cycles, US signal map, EP/PCT slice

- **Goal**: Using schema v1, assemble draft rule content from the normalised legacy model.
  - **Step 4, five US blocks**:
    - non-final rejection (legacy 88, 67, 68, 69, 544, 633);
    - final rejection;
    - missing parts (86);
    - allowance and issue fee (104, 206, 207);
    - 371 national stage (3370, 3366–3369, 3371, 546).
  - **Step 5, cycles**: 1033 + 1211; 1234 + 1869.
  - **Step 6**: a US signal-map draft.
  - **Step 7**: the EP/PCT slice (203, 3919–3922).
- **FR/NFR**: FR-05, FR-11, FR-29, FR-40.
- **Files**:
  - create `src/server/tools/Spaarke.Rules.Migration/Assemble/` (block, cycle and signal-map assemblers) with tests in `tests/unit/Spaarke.Rules.Migration.Tests/Assemble/`;
  - create `content/docketing/drafts/spike/US/*.json`, `drafts/spike/EP-PCT/*.json` and `drafts/spike/signal-map/US.json`;
  - extend `notes/migration-spike.md` with the steps 4–7 section.
- **Reference**: review-legacy §4 steps 4–7; design §6.2 (families: tiers and remedies) and §12.1.
- **Constraints**:
  - CONTENT-COMMON.
  - Every inferred closure group is in `confirm` mode.
  - Every output validates against the 001 schemas.
  - Every output keeps a `migratedFrom` array of legacy rule ids, for traceability.
- **Knowledge**: review-legacy §3–§4; `notes/schema-v1.md`.
- **Steps** (directional):
  1. Assemble the five blocks.
  2. Assemble the two cycle pairs.
  3. Draft the US signal map from the vocabulary.
  4. Assemble the EP/PCT slice.
  5. Validate everything against the schemas.
  6. List every legacy construct that did not fit, with a gap id.
- **Escalate if**:
  - a block cannot be expressed in schema v1: record a gap for 005; do not extend the schema silently;
  - legacy outcomes contradict each other.
- **§11**: extends the 003 tool (new `Assemble/` area in the same project). Existing: the 003 tool. Extension: yes, this extends it. Cost: no draft content to test the schema against.
- **Outputs**: draft JSON under `content/docketing/drafts/spike/`, the assembler code and tests, the note section.
- **Acceptance**:
  1. Five US block files exist, each validating against `rule.schema.json`.
  2. Each lists every legacy id named above in `migratedFrom`.
  3. Two cycle files exist, for 1033 + 1211 and 1234 + 1869, and validate.
  4. `drafts/spike/signal-map/US.json` validates against `signal-map.schema.json`.
  5. The EP/PCT slice references 203 and 3919–3922 and validates.
  6. Every closure group in the drafts has mode `confirm`.
  7. Every draft carries `assurance: "migrated-draft"`.
  8. The note lists every unfit construct with a gap id. Zero unfit constructs is acceptable only if stated.
- **Tier**: opus/high (legal-structure judgment). **Rigor**: FULL (code plus content that later becomes product content). **Group**: W02b; parallel-safe true. **Deps**: 001, 003.

## 005 — Migration spike steps 8–10: gap decisions, coverage, regression, note

- **Goal**: Close the spike. This task:
  - proposes decisions for gaps G1, G2, G9, G10, G11, R4 and R5 (step 8);
  - measures coverage and shows it is within ±5% of review §Q10 (step 9);
  - runs the 2020-10-02 regression case (step 10);
  - finishes `notes/migration-spike.md` with a schema v1 acceptance request to the owner.
- **FR/NFR**: FR-11, FR-40.
- **Files**:
  - create `src/server/tools/Spaarke.Rules.Migration/Reports/CoverageReport.cs` with tests;
  - create `content/docketing/migration/reports/coverage.json` and `regression-2020-10-02.json`;
  - modify `notes/migration-spike.md` (final), `notes/schema-v1.md` (gap decisions) and, if decisions require it, `content/docketing/schema/*.json`.
- **Reference**: review-legacy §4 steps 8–10 and §Q10; 002 regression case.
- **Constraints**:
  - CONTENT-COMMON.
  - Gap decisions are proposals until the owner accepts them. Mark them `proposed` and turn them to `accepted` only after the owner's yes.
- **Knowledge**: review-legacy §4, §Q10; schema-v1 note.
- **Steps**:
  1. (directional) Draft each gap decision with the options and a recommendation.
  2. (directional) Compute coverage by jurisdiction, IP type and rule kind.
  3. (prescriptive) Compare it with §Q10 and flag any bucket outside ±5%.
  4. (prescriptive) Run the regression case through the assembled drafts by hand-trace or a scripted check, and record the result.
  5. (prescriptive) Write the owner acceptance request at the end of the note as 🔔 Human Input Required.
- **Escalate if**:
  - coverage is outside ±5% in any bucket;
  - the regression fails.

  This is the schema v1 gate: the owner accepts or amends.
- **§11**: extends the 003 tool (Reports area). Cost: without it, FR-11 coverage targets are unmeasured.
- **Outputs**: the coverage and regression reports, the final note, the gap decisions in the schema note.
- **Acceptance**:
  1. All seven gap ids have a decision entry with options and a recommendation.
  2. `coverage.json` exists, and every bucket is either within ±5% of §Q10 or flagged with a reason.
  3. `regression-2020-10-02.json` records the expected and actual dates and a pass or fail.
  4. The note ends with the owner acceptance request.
  5. No schema file changed without a matching gap decision.
  6. The 003 and 004 acceptance commands still pass.
- **Tier**: opus/high (gap decisions are legal and design judgment). **Rigor**: STANDARD (mostly analysis). **Group**: W03c; parallel-safe true. **Deps**: 002, 004.

## 006 — Migration spike step 11: Excel report reconciliation

- **Goal**: Reconcile the owner's Excel rules report against the normalised legacy model. Counts and rule identities must match, and every difference is explained.
- **FR/NFR**: FR-11.
- **Files**:
  - create `src/server/tools/Spaarke.Rules.Migration/Reconcile/ExcelReconciler.cs` with tests;
  - create `content/docketing/migration/reports/excel-reconciliation.md`;
  - extend `notes/migration-spike.md`.
- **Reference**: review-legacy §4 step 11.
- **Constraints**:
  - CONTENT-COMMON.
  - The Excel file stays outside the repo. Its path is an argument.
  - Use an existing .NET xlsx reader only if one is already in `Directory.Packages.props`. Otherwise escalate before adding one.
- **Knowledge**: review-legacy §4.
- **Steps** (directional): read the report; match by legacy rule id; list the differences; explain each.
- **Escalate if**:
  - **blocked**: the owner has not supplied the report (U-10);
  - a new package is needed.
- **§11**: extends the 003 tool. Cost: U-10 stays unresolved.
- **Outputs**: the reconciler and its tests, the report.
- **Acceptance**:
  1. The reconciliation lists matched, missing-in-Excel and missing-in-legacy counts.
  2. Every difference has an explanation or an owner question.
  3. No Excel content is committed.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: blocked (U-10); parallel-safe true. **Deps**: 003; owner supplies the report.

## 007 — NodaTime on .NET 10 check

- **Goal**: Confirm that NodaTime works on the .NET 10 baseline:
  - the package version, the TZDB version and how to pin it, and `LocalDate` arithmetic;
  - serialisation via `NodaTime.Serialization.SystemTextJson`, if needed;
  - the publish-size cost in the BFF.

  Recommend the exact package versions and the TZDB policy.
- **FR/NFR**: FR-02, NFR-11.
- **Files**: create `notes/nodatime-net10.md`. A throwaway probe goes in the scratchpad only, never in the repo.
- **Reference**: `Directory.Packages.props` (central package management); `.claude/constraints/bff-extensions.md` (publish size).
- **Constraints**:
  - Probe outside the repo.
  - Use the `researcher` agent for platform facts (root §15).
  - Do not edit `Directory.Packages.props`; 100 does.
- **Knowledge**: `knowledge/` (researcher checks it first), NodaTime docs.
- **Steps** (directional):
  1. Check the latest stable NodaTime and serialisation packages and their CVEs.
  2. Build a probe on net10.0 that computes ten sample dates with a pinned TZDB.
  3. Measure the publish-size delta of adding the package to a BFF publish.
  4. Write the recommendation.
- **Escalate if**:
  - there is a HIGH CVE;
  - the delta is ≥ +5 MB;
  - NodaTime does not support net10.0.
- **§11**: n/a (note only).
- **Outputs**: `notes/nodatime-net10.md`.
- **Acceptance**:
  1. The note names the exact package ids and versions and their CVE status.
  2. It states a TZDB pin and update policy.
  3. It records a measured publish-size delta in MB.
  4. It records the probe's net10.0 build result.
  5. Nothing is added to the repo except the note.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W01a; parallel-safe true. **Deps**: none.

## 008 — Todo-rules schema fit check

- **Goal**: Check that the existing to-do and task-generation rules in Spaarke can be expressed in schema v1, so that one rule language can later serve them. Record the fit, the misfits and the recommendation.
- **FR/NFR**: FR-40.
- **Files**: create `notes/todo-rules-fit.md`.
- **Reference**: `scripts/Check-SprkEventTodoFieldDeps.ps1`; `docs/data-model/sprk_event-related-tables.md`; any to-do rule code found by Grep (`Todo` in `Services/Events/`).
- **Constraints**: analysis only, no code changes.
- **Knowledge**: design §4.2; schema-v1 note.
- **Steps** (directional): inventory the current to-do rules; map each to schema v1; list the misfits.
- **Escalate if**: a misfit needs a new rule type in v1.
- **§11**: n/a.
- **Outputs**: the note.
- **Acceptance**:
  1. The note lists every to-do rule source found, with file paths.
  2. Each source is marked fit or misfit, and each misfit has a proposed handling.
  3. It recommends whether R1 changes anything (expected: no).
- **Tier**: sonnet/high. **Rigor**: MINIMAL (analysis note). **Group**: W02b; parallel-safe true. **Deps**: 001.

## 009 — Policy-store fit and ontology agreement

- **Goal**: Show how docketing fits the policy store and get the ontology owner's sign-off (U-06). The note covers:
  - `RuleDomain.Docketing` = 100000002 in **both** lists: `Services/Signals/RuleDomain.cs` and the control-plane port `Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs`;
  - the `sprk_ruleset` Official scope;
  - the release, version-label and content-hash columns;
  - docketing `RuleType` options;
  - reader isolation, so that Signals and Billing never load Docketing rows;
  - `sprk_rulesimulation`;
  - the D-27/D-63 Path A exception for `sprk_finalduedate`.
- **FR/NFR**: FR-13, FR-14, FR-15, FR-40.
- **Files**: create `notes/policy-store-fit.md`.
- **Reference**: `docs/data-model/sprk_ruleset.md`; `Services/Signals/PolicyScopeResolver.cs`, `PolicyVersionValidator.cs`, `RuleBodySchemaValidator.cs`; `scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1`; `projects/spaarke-ontology-platform-r1/notes/ontology-component-model.md`.
- **Constraints**:
  - Analysis only.
  - The ontology terminology source is ontology-component-model §3 (root §1.1).
  - Do not edit the ontology project's files.
- **Knowledge**: design §5.1, §5.4; spec ADR Tensions rows 3 and 5.
- **Steps**:
  1. (directional) Read the current readers and scope resolution, and show where Docketing rows would leak.
  2. (directional) Propose the column and option additions with exact names.
  3. (prescriptive) Write the sign-off request listing each agreement (U-06 items, D-27/D-63) as a checklist for the ontology owner.
- **Escalate if**:
  - reader isolation needs a change to Signals or Billing reader code beyond a domain filter;
  - the ontology owner rejects Official scope.
- **§11**: n/a (note).
- **Outputs**: the note with the sign-off checklist.
- **Acceptance**:
  1. The note names both RuleDomain lists by path.
  2. It lists every proposed column, option value and option set.
  3. It identifies every reader of `sprk_policy` / `sprk_ruleset` by file:line, with its isolation status.
  4. It holds a sign-off checklist with one line per U-06 item and D-27/D-63.
  5. It records the sign-off result, or "pending" with the date it was requested.
- **Tier**: opus/high (cross-project contract and security-relevant isolation). **Rigor**: STANDARD. **Group**: W02b; parallel-safe true. **Deps**: 001; ontology owner.

## 010 — Block-id decision and field-write inventory

- **Goal**:
  - **Block id (U-09)**: decide between the existing `sprk_EventSet` (it exists in the solution) and a block-id column on `sprk_event`.
  - **Field writes (U-05)**: inventory every field an engine outcome may write (`UpdateField`), with its current writers and a proposed allow-list and trust order (manual values win). The owner decides the trust order.
- **FR/NFR**: FR-05, FR-17, FR-40.
- **Files**: create `notes/block-id-and-field-writes.md`.
- **Reference**:
  - `src/solutions/*/Entities/sprk_EventSet/`, found with Glob;
  - `docs/data-model/sprk_event-related-tables.md`;
  - `Services/Dataverse/CoreAncestorResolver.cs`, `RecordCreationService.Mapping`, `FieldMapping/CreateTimeFieldMapping`, `Api/Events/EventDueAssigneeWrite.cs`.
- **Constraints**:
  - Analysis only.
  - Field writers must be found in code (Grep for each attribute name), not assumed.
- **Knowledge**: design §5.2, §8.1, §14.1.
- **Steps** (directional):
  1. Compare the `sprk_EventSet` shape with the block needs.
  2. List the candidate fields and grep each one's writers.
  3. Propose an allow-list and trust order.
  4. Write the owner question for the trust order.
- **Escalate if**: a field has more than one server-side owner today (an ADR-002 one-owner violation). Report it as a pre-existing defect.
- **§11**: n/a.
- **Outputs**: the note.
- **Acceptance**:
  1. The note makes a block-id recommendation with reasons, and the U-09 status.
  2. It holds a field table: field, entity, current writers (file:line), proposed allowed (yes/no) and trust rank.
  3. It holds an owner question for U-05.
  4. Any multi-owner field is listed as a defect.
- **Tier**: sonnet/high. **Rigor**: MINIMAL. **Group**: W01a; parallel-safe true. **Deps**: none.

## 011 — IP fact fixtures (contract 1.2.0) and alignment note

- **Goal**: Turn the IP module's fixtures into engine fact fixtures in IP fact contract 1.2.0 shape, so that the evaluator and executor can be tested before the IP module ships 061. Write the alignment note, which covers:
  - the W1–W4 seams;
  - OQ-1..OQ-9 and U-15, each mapped to the task it affects;
  - `IpRenewalCompletion` (idempotency `{renewalId}:{outcomeKind}`).
- **FR/NFR**: FR-03, FR-04, FR-40.
- **Files**:
  - create `content/docketing/golden/facts/*.json` (≥ 1 patent, trademark, design, PCT family and renewal-due case);
  - create `content/docketing/golden/facts/README.md`;
  - create `notes/ip-contract-alignment.md`.
- **Reference**: `C:\code_files\spaarke-wt-spaarke-ip-module-r1\projects\spaarke-ip-module-r1\notes\ip-fact-contract-v1.md` §2–§8; IP fixtures `tests/fixtures/ip-module/*.json` on master or the IP branch.
- **Constraints**:
  - Do not edit any file in the IP worktree or under `tests/fixtures/ip-module/`.
  - Fixture facts are synthetic.
  - Null semantics follow contract §-on-nulls. Where it is silent, record the gap under U-15.
- **Knowledge**: contract §2–§8; design §5.3.
- **Steps**:
  1. (directional) Map the contract fields to engine fact names.
  2. (prescriptive) Write the fixtures with `contractVersion: "1.2.0"`.
  3. (directional) Write the alignment note with an OQ table: question, affected tasks, owner.
- **Escalate if**:
  - the contract version on the IP branch is not 1.2.0;
  - a required fact is missing from the contract.
- **§11**: n/a (fixtures and note).
- **Outputs**: the fixtures, the README, the note.
- **Acceptance**:
  1. ≥ 5 fixture files exist, each with `contractVersion: "1.2.0"`.
  2. They cover the patent, trademark, design, PCT family and renewal-due cases.
  3. The note has rows for OQ-1..OQ-9 and U-15, with affected task ids.
  4. No file outside this project's paths changed.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W01a; parallel-safe true. **Deps**: none.

## 012 — Labelled synthetic notice corpus

- **Goal**: Build a labelled, fully synthetic corpus of office notices and look-alikes, as emails and PDFs-as-text. It feeds:
  - signal-map fixtures (209);
  - the extraction probe (013);
  - interpreter calibration (509).

  Each item is labelled with its expected Action type code, its key fields with source spans, and its expected asset-match number.
- **FR/NFR**: FR-29, FR-32, FR-33.
- **Files**:
  - create `tests/fixtures/docketing/notices/{actionType}/*.json` (item plus label) and `tests/fixtures/docketing/notices/labels.schema.json`;
  - create `tests/fixtures/docketing/notices/README.md` (provenance: synthetic).
- **Reference**: design §9.0, §9.0a, §9.1; USPTO public document code lists (CTNF, CTFR, NOA and so on) via the `researcher` agent.
- **Constraints**:
  - Fully synthetic: no real client, applicant, attorney or matter data, and no copied office letters beyond public form structure (copyright rule).
  - ≥ 20% negatives: associate reports, client instructions, marketing, other courts.
- **Knowledge**: design §9; spec FR-29..FR-33.
- **Steps** (directional):
  1. Pick ≥ 15 US Action types (patent and trademark).
  2. Generate ≥ 8 items each, plus negatives.
  3. Label the code, fields and spans.
  4. Validate against the label schema.
- **Escalate if**: a realistic item would need real third-party text.
- **§11**: n/a.
- **Outputs**: the corpus, the schema, the README.
- **Acceptance**:
  1. ≥ 15 Action types × ≥ 8 items, plus ≥ 20% negatives.
  2. Every item validates against `labels.schema.json`.
  3. Every positive item has its code, at least one field with a source span, and a number.
  4. Every negative item has the expected route (`intake`, `ignore`).
  5. The README states that the data is synthetic.
- **Tier**: sonnet/high. **Rigor**: STANDARD (test fixtures). **Group**: W01a; parallel-safe true. **Deps**: none.

## 013 — Extraction probe (D-DK-17)

- **Goal**: Compare Azure AI Content Understanding with JPS structured outputs over Azure OpenAI on the 012 corpus. Measure field accuracy, span-grounding rate, cost per item and latency. Propose D-DK-17 and the interpreter minimum sample and thresholds (U-11, U-02).
- **FR/NFR**: FR-32, FR-40.
- **Files**:
  - create `tests/eval/docketing-extraction/` (harness, config, results JSON);
  - create `notes/extraction-probe.md`;
  - after the owner decides, modify `design.md` §17 D-DK-17. This is the only design edit, and the main session may apply it.
- **Reference**: `Services/Ai/PublicContracts/BriefingAi.cs` (facade shape); `docs/guides/JPS-AUTHORING-GUIDE.md`; `notes/research-microsoft-platform-2026-12.md`.
- **Constraints**:
  - ADR-013, ADR-015: synthetic data only, no logging of document text outside the eval results.
  - The CU arm needs an owner-approved resource; if none is approved, run the JPS arm only and say so.
  - Use the `researcher` agent for CU platform facts.
- **Knowledge**: `.claude/constraints/ai.md`, `.claude/catalogs/`.
- **Steps**:
  1. (directional) Build the harness.
  2. (prescriptive) Run the JPS arm.
  3. (prescriptive) Run the CU arm only with the owner's OK.
  4. (directional) Analyse and propose D-DK-17, U-11 and U-02.
- **Escalate if**:
  - creating a CU resource: needs owner OK;
  - spend above the AI budget in `.claude/constraints/ai.md`;
  - accuracy so low on both arms that FR-32 is doubtful.
- **§11**: n/a (eval harness).
- **Outputs**: the harness, the results, the note.
- **Acceptance**:
  1. Results JSON exists per arm run, with per-field accuracy, span-grounding rate, cost per item, and p50/p95 latency.
  2. The note proposes D-DK-17 with reasons, a U-11 minimum sample and thresholds, and a U-02 status.
  3. If the CU arm did not run, the note says so and why.
  4. No real data was used.
- **Tier**: opus/high (AI evaluation design and judgment). **Rigor**: STANDARD. **Group**: W02b; parallel-safe true. **Deps**: 012.

## 014 — Volume workload model with Helios multipliers

- **Goal**: Write the volume model for design §15.1:
  - the owner's reference firm: TM 90k/10k/50k/30k, patents 40k/10k/20k/10k, designs 8k/2.5k/2.5k/3k;
  - Helios multipliers, meaning Actions and Tasks per asset per year by lifecycle stage;
  - the Small (~15k), Mid (~140k) and Large (300k+) profiles;
  - the derived targets for M1–M9.
- **FR/NFR**: FR-40, NFR-03.
- **Files**: create `notes/volume-model.md`.
- **Reference**: design §15.1 (M1–M9 table); `review-helios-docketing-2026-12.md`.
- **Constraints**: analysis only. Numbers derived from Helios are marked "derived", never "measured".
- **Knowledge**: design §8.4, §8.5, §15.1.
- **Steps** (directional): build the per-profile row counts (assets, Actions, Tasks, reminders); derive write volumes for a docket build and a release recalculation; set the M targets.
- **Escalate if**: the profiles imply > 60 M `sprk_event` rows (a storage question for the owner).
- **§11**: n/a.
- **Outputs**: the note.
- **Acceptance**:
  1. Per-profile tables for assets, Actions, open Tasks, closed Tasks and reminder-override rows.
  2. Docket-build and recalculation write counts per profile.
  3. A target for each of M1–M9, tied to an NFR or design line.
  4. Every multiplier cites its Helios source.
- **Tier**: sonnet/high. **Rigor**: MINIMAL. **Group**: W01a; parallel-safe true. **Deps**: none.

## 015 — Synthetic IP portfolio with planted old-docket discrepancies

- **Goal**: In `C:\code_files\SPAARKE-DATA-CLI`, extend the onboarding synthetic generator (onboarding task 002) with:
  - an IP portfolio at the Small and Mid profiles from 014;
  - an "old docket" export containing planted discrepancies (missing Task, wrong date, extra Task, closed-but-open, wrong responsible attorney), with a manifest of every plant.

  These are the data for M2–M7 and for the 416 reconciliation test.
- **FR/NFR**: FR-25, FR-40.
- **Files**: in SPAARKE-DATA-CLI (a separate repo):
  - a generator profile `profiles/ip-portfolio-{small,mid}.json`;
  - a generator module for old-docket plants;
  - `plants-manifest.json` output.

  In this repo: `notes/synthetic-portfolio.md`.
- **Reference**: onboarding task 002 generator (read its POML first); 014 model; 011 fact shapes.
- **Constraints**:
  - Synthetic only.
  - Pushing a branch or opening a PR in SPAARKE-DATA-CLI needs owner OK.
  - Do not change the onboarding generator's existing profiles.
- **Knowledge**: SPAARKE-DATA-CLI README; onboarding 002 brief.
- **Steps**:
  1. (prescriptive) Confirm that onboarding 002 is merged; if not, stop: blocked.
  2. (directional) Add the profiles and the plant module, then generate Small.
  3. (prescriptive) Verify the plant manifest against the output.
- **Escalate if**:
  - onboarding 002 is not merged;
  - pushing or opening a PR (owner OK).
- **§11**:
  - Existing: the onboarding generator.
  - Extension: yes, new profiles and a plant module only.
  - Cost: there is no data to measure M2–M7 or to test FR-25 reconciliation.
- **Outputs**: the generator additions, the Small dataset, the manifest, the note.
- **Acceptance**:
  1. Small generates with asset counts within ±2% of 014.
  2. The plant manifest lists every plant with its type, and each type has ≥ 10 plants.
  3. Regenerating with the same seed is byte-identical.
  4. The existing onboarding profiles are unchanged (their tests pass).
  5. No push without recorded owner OK.
- **Tier**: sonnet/high. **Rigor**: FULL (generator code in another repo). **Group**: gated; parallel-safe true. **Deps**: 014; onboarding 002.

## 016 — Volume measurements M2, M3, M6, M8

- **Goal**: On the owner's performance environment, measure the following as defined in design §15.1:
  - **M2**: fact reads per second at parallelism 1–16;
  - **M3**: `sprk_event` write throughput across the single-create, `ExecuteMultiple`/`$batch` and `CreateMultiple`/`UpsertMultiple` paths, at batch sizes 100–1,000 and parallelism 1–32, counting 429s;
  - **M6**: sweep queries over 100k–500k events;
  - **M8**: elastic vs standard tables for the reminder delivery log and import staging.

  Reuse the onboarding 003/004 results where they already measured the same thing.
- **FR/NFR**: FR-40, NFR-03.
- **Files**:
  - create `tests/perf/docketing/` (BenchmarkDotNet or console harness, config, results);
  - create `notes/volume-measurements.md` (the M2/M3/M6/M8 sections).
- **Reference**: design §15.1; onboarding 003/004 notes; `scripts/check-dataverse-columns.ps1`.
- **Constraints**:
  - Run only against the owner-designated perf environment, never DEV and never a customer environment.
  - Loading data into it is a live change: owner OK.
  - Results record the environment, date and capacity.
- **Knowledge**: design §15.1; Dataverse service protection limits (via `researcher`).
- **Steps**:
  1. (prescriptive) Get the owner's environment and OK.
  2. (directional) Load the Small profile, then run M2, M3, M6 and M8.
  3. (directional) Write the results and recommendations: write path and batch size; elastic or standard for M8, which feeds 306.
- **Escalate if**:
  - no perf environment is available (A7);
  - the load needs a capacity add-on;
  - 429s make M3 unbounded.
- **§11**: n/a (perf harness).
- **Outputs**: the harness, the results, the note.
- **Acceptance**:
  1. The note has measured values for M2, M3 (each path × batch size × parallelism), M6 and M8, with environment metadata.
  2. It holds a write-path recommendation and an M8 table-type recommendation.
  3. No run touched DEV.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: gated; parallel-safe **false** (shared perf environment). **Deps**: 015; owner perf env; onboarding 003/004.

## 017 — Volume measurements M1, M4, M5, M7 and the D-DK-19 decision

- **Goal**:
  - **M1**: measure engine compute, evaluations per second and compiled-index memory for about 5,000 rules, with BenchmarkDotNet on the pure core using the migrated rules.
  - **M4**: measure an end-to-end docket build at Small and Mid, including a forced kill and resume.
  - **M5**: measure interference, meaning interactive p95 and 429s while M4 runs.
  - **M7**: measure impact preview over Mid.
  - Propose D-DK-19, the build host: BFF chunked jobs, Durable Task worker or Container Apps Job (U-03).
- **FR/NFR**: FR-24, FR-25, FR-40, NFR-03, NFR-04.
- **Files**:
  - create `tests/perf/docketing/Benchmarks/` (M1) and the M4/M5/M7 harnesses;
  - extend `notes/volume-measurements.md`;
  - after the owner decides, modify `design.md` §17 D-DK-19 (owner-decided; the main session may apply it).
- **Reference**: design §8.4, §15.1, §11.2; `.claude/adr/ADR-052-workload-placement.md`; the onboarding 014 `IBulkRecordWriter`.
- **Constraints**:
  - Same environment rules as 016.
  - A build host outside the BFF is an ADR-052 decision. Output 🔔 and wait for the owner (ADR tension row 1, Path C, assumes the BFF).
- **Knowledge**: ADR-052, ADR-004, ADR-036.
- **Steps**:
  1. (directional) M1 benchmarks.
  2. (prescriptive) M4 Small, then Mid, with a kill at 50% and a resume.
  3. (prescriptive) M5 with a load test on the interactive endpoints. Until 408 exists, use the `EventDueAssigneeWrite` path as the proxy, and note it.
  4. (directional) M7.
  5. (directional) Write the D-DK-19 proposal.
- **Escalate if**:
  - Mid exceeds 8 h (NFR-04);
  - interference is > +10% p95;
  - the proposal is a non-BFF host.
- **§11**: n/a (perf).
- **Outputs**: the benchmarks, the harnesses, the results, the D-DK-19 proposal.
- **Acceptance**:
  1. M1 has evaluations/s and index memory with BenchmarkDotNet output.
  2. M4 records Small and Mid durations and a successful resume after the kill, with no duplicate rows (count check).
  3. M5 has p95 with and without the build, and 429 counts.
  4. M7 has the duration over Mid.
  5. A D-DK-19 proposal with numbers is recorded, with the owner decision or "pending".
- **Tier**: opus/high (decides the build architecture). **Rigor**: STANDARD. **Group**: gated; parallel-safe **false**. **Deps**: 016, 107, 109, 203; onboarding 014.

## 018 — M9 interactive latency and write identity (U-04)

- **Goal**: On DEV with the Phase 1 BFF deployed, measure:
  - single-Action preview and commit at p50/p95;
  - a 30-member PCT national-entry family (records, field copy and Tasks);
  - both of the above while an M4 build runs.

  Confirm which identity the events write path uses, the calling user or the application user, and close U-04.
- **FR/NFR**: FR-16, FR-40, NFR-02.
- **Files**: create `tests/perf/docketing/M9/`; extend `notes/volume-measurements.md`.
- **Reference**: design §8.5; 408 endpoints; 406 family path.
- **Constraints**:
  - Running load against DEV is a live change: "live DEV change: needs owner OK before executing".
  - Use only synthetic records, created and deleted by the harness.
- **Knowledge**: design §8.5, §15.1.
- **Steps**:
  1. (prescriptive) Get the owner's OK.
  2. (directional) Run the single-Action and family scenarios, with and without the build.
  3. (prescriptive) Trace the write identity in App Insights. Use PowerShell with single-quoted KQL and `--offset` (memory note).
- **Escalate if**:
  - p95 exceeds 1 s for a single Action (NFR-02);
  - the write identity differs from the design assumption.
- **§11**: n/a.
- **Outputs**: the harness, the results, U-04 closed in the note.
- **Acceptance**:
  1. p50/p95 recorded for single-Action preview, commit, and the 30-member family, with and without the build.
  2. The write identity is confirmed with telemetry evidence.
  3. All test records were removed (count check).
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W15; parallel-safe **false**. **Deps**: 017, 406, 408, 707.

---

## Workstream A: pure core `Spaarke.Rules` (100–115)

All A tasks use **CORE-COMMON**. They are `parallel-safe: true` because each owns its own sub-folder.

## 100 — `Spaarke.Rules` and test project scaffold with purity guard

- **Goal**: Create the shared project `src/server/shared/Spaarke.Rules` (net10.0) and its test project `tests/unit/Spaarke.Rules.Tests`, add both to `Spaarke.sln`, and add NodaTime at the version recommended by 007, or at the latest stable if 007 has not finished. Add an ArchTest that fails if `Spaarke.Rules` references a forbidden assembly or API. This purity guard is the enforcement-ladder rung for NFR-01.
- **FR/NFR**: NFR-01; it hosts FR-01..FR-09.
- **Files**:
  - create `src/server/shared/Spaarke.Rules/Spaarke.Rules.csproj` and `README.md`, plus placeholder namespace files for `Model/`, `Canonical/`, `Dates/`, `Calendars/`, `Validation/`, `Plans/`, `Evaluation/`, `Analysis/`, `Explanation/`, `Timeline/` and `SignalMap/`;
  - create `tests/unit/Spaarke.Rules.Tests/Spaarke.Rules.Tests.csproj` and `ScaffoldTests.cs`;
  - create `tests/Spaarke.ArchTests/RulesPurityTests.cs`;
  - modify `Spaarke.sln` and `Directory.Packages.props` (NodaTime).
- **Reference**: `src/server/shared/Spaarke.Scheduling/Spaarke.Scheduling.csproj` and `tests/unit/Spaarke.Scheduling.Tests/` (precedent); existing ArchTests in `tests/Spaarke.ArchTests/` for the NetArchTest pattern.
- **Constraints**:
  - CORE-COMMON.
  - The purity test forbids references to `Microsoft.PowerPlatform.Dataverse.*`, `Microsoft.Xrm.*`, `Spaarke.Dataverse`, `Microsoft.AspNetCore.*` and `System.Net.Http`, and uses of `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.Now` and `DateTimeOffset.UtcNow`.
  - **ADR-038 KEEP path**: `tests/unit/Spaarke.Rules.Tests` is not on the KEEP list. Record a Path A request in the task notes, citing the `Spaarke.Scheduling.Tests` precedent, and raise it to the owner. Do not block on it.
- **Knowledge**: `src/server/shared/CLAUDE.md`; ADR-012; ADR-038.
- **Steps** (prescriptive):
  1. Create the csproj files following the Scheduling precedent and add them to the sln.
  2. Write the purity ArchTest with a must-fire control. The control is a test-only fixture type that references `DateTime.Now`. Prove the guard fires on it, then confirm the guard passes on the clean product assembly.
  3. Build and test.
- **Escalate if**:
  - NodaTime has a HIGH CVE;
  - the ArchTests project cannot reference the new assembly without a cycle;
  - the owner rejects the KEEP-path exception.
- **§11**:
  - **Existing**: there is no date or rule code (spec §1). The closest project is `Spaarke.Scheduling`, which does cron only.
  - **Extension**: `Spaarke.Scheduling` is job scheduling, so adding legal date rules would break its single responsibility. The BFF cannot host a pure core that the CLI and tools share.
  - **Cost of doing nothing**: no host for FR-01..FR-09, and the CLI (200) and migration tool (203) cannot share the core.
- **Outputs**: the two projects, the ArchTest, the sln and package edits.
- **Acceptance**:
  1. `dotnet build src/server/shared/Spaarke.Rules` exits 0 with 0 warnings.
  2. `dotnet test tests/unit/Spaarke.Rules.Tests` exits 0.
  3. `dotnet test tests/Spaarke.ArchTests --filter RulesPurity` exits 0.
  4. The must-fire control proves the guard detects a `DateTime.Now` reference.
  5. Both projects are in `Spaarke.sln`.
  6. NodaTime is referenced through central package management.
  7. The task notes contain the KEEP-path Path A request.
- **Tier**: sonnet/high. **Rigor**: FULL (new project and ArchTest; touches tests). **Group**: W01b; parallel-safe true. **Deps**: none.

## 101 — Rule-body model, canonical JSON and content hash

- **Goal**: Implement three things:
  - the typed C# model of a schema v1 rule document and its five rule types;
  - a canonical JSON serializer: sorted keys, normalised numbers, no insignificant whitespace, UTF-8;
  - a SHA-256 content hash over the canonical form. The hash identifies a rule version in every stamp.
- **FR/NFR**: FR-01.
- **Files**:
  - create `src/server/shared/Spaarke.Rules/Model/Rule*.cs` (RuleDocument, RuleType, Operators, TaskBlock, ClosureGroup, CompletionAction);
  - create `Canonical/CanonicalJson.cs` and `Canonical/ContentHash.cs`;
  - create tests in `tests/unit/Spaarke.Rules.Tests/Model/` and `Canonical/`.
- **Reference**: `content/docketing/schema/rule.schema.json` (001); RFC 8785 (JCS) as the canonicalisation model.
- **Constraints**:
  - CORE-COMMON.
  - Use System.Text.Json only.
  - The model mirrors the schema one to one. Reserved operators deserialise to a "reserved" marker, which 105 rejects.
- **Knowledge**: schema-v1 note; design §6.1, §7.1.
- **Steps** (directional): model types; round-trip deserialisation; canonical writer; hash; tests.
- **Escalate if**: the schema and the model cannot match one to one.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: no rule can be loaded, hashed or stamped (FR-01).
- **Outputs**: the model, canonical JSON, the hash, tests.
- **Acceptance**:
  1. Every valid 001 example round-trips (deserialise, then canonical serialise) to the same canonical bytes on two runs.
  2. Documents that differ only in key order or whitespace have the same hash.
  3. Documents that differ in any value have different hashes.
  4. A pinned hash test vector exists.
  5. A document with an unknown property fails deserialisation.
  6. CORE-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W02a; parallel-safe true. **Deps**: 001, 100.

## 102 — Action/Task type catalog, signal-map entry and parameter models

- **Goal**: Implement typed models and loaders for three things:
  - the Action/Task type catalog: codes, completion outcomes, IP stage and closed-reason codes;
  - signal-map entries: office, code, form, title phrase, number pattern, and the target Action code with its precedence;
  - parameter sets: office fees, period tables, and the 14 CycleSchedule parameters.
- **FR/NFR**: FR-06, FR-07, FR-29.
- **Files**:
  - create `src/server/shared/Spaarke.Rules/Model/Catalog*.cs`, `Model/SignalMap*.cs` and `Model/Parameters*.cs`;
  - create matching tests under `tests/unit/Spaarke.Rules.Tests/Model/`.
- **Reference**: `catalog.schema.json`, `signal-map.schema.json` and `parameters.schema.json` (001); design §6.5, §6.7, §8.1, §9.0.
- **Constraints**: CORE-COMMON. Codes are case-sensitive ordinal strings, and a duplicate code is a load error.
- **Steps** (directional): models; loaders with diagnostics; tests.
- **Escalate if**: the catalog needs a code namespace the schema lacks.
- **§11**:
  - **Existing**: `Services/Signals/Actions/DecisionActionCatalog.cs` is the Decide-lane catalog of decision actions. It is a different concept, and 410 reuses it.
  - **Extension**: the core must be pure and cannot reference the BFF.
  - **Cost of doing nothing**: no identity by code (FR-06).
- **Outputs**: the models, the loaders, tests.
- **Acceptance**:
  1. Every valid 001 catalog, signal-map and parameter example loads.
  2. A duplicate code yields a diagnostic with the code and its location.
  3. An unknown precedence kind fails to load.
  4. All 14 CycleSchedule parameters are typed members.
  5. CORE-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W02a; parallel-safe true. **Deps**: 001, 100.

## 103 — Date library: periods, anchors, operators, computed/rolled pair

- **Goal**: Implement the date library:
  - periods in days, weeks, months and years;
  - anchors from facts;
  - the operators `plus`, `minus`, `endOfMonth`, `anniversary`, `earliestOf`, `latestOf`, `window`, `cap`, `graceAfter` and `shiftDays`.

  Every computation returns a **computed/rolled pair** plus a step trace; 104 completes the roll. Month-end and anniversary semantics follow the 002 corpus.
- **FR/NFR**: FR-02.
- **Files**:
  - create `src/server/shared/Spaarke.Rules/Dates/*.cs` (Period, Anchor, DateOperators, DateResult);
  - create `tests/unit/Spaarke.Rules.Tests/Dates/`;
  - create a golden runner, `Dates/EdgeCaseCorpusTests.cs`, that loads `content/docketing/golden/date-edge-cases/*.json`.
- **Reference**: 002 corpus; NodaTime `Period` and `LocalDate.PlusMonths`; design §6.4.
- **Constraints**:
  - CORE-COMMON.
  - Reserved operators throw a typed `ReservedOperatorException`.
  - The runner skips only cases marked `reserved`, `unconfirmed` or `phase: 3`, and prints the skip count.
- **Knowledge**: design §6.4; research §3.3.
- **Steps** (directional):
  1. Periods and anchors.
  2. Each operator, with its tests.
  3. DateResult and the trace.
  4. The golden runner over the cases that need no roll.
- **Escalate if**:
  - two corpus cases contradict each other;
  - NodaTime semantics differ from the legal rule. Record it, and never bend the expectation.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: FR-02 cannot be met.
- **Outputs**: the date library, tests.
- **Acceptance**:
  1. Every 002 case with no roll or calendar in its chain passes on `computed`.
  2. The skip count is printed, and every skipped case is reserved, unconfirmed or phase 3.
  3. `plusBusinessDays` throws `ReservedOperatorException`.
  4. Every result has a non-empty trace.
  5. A property test shows that `plus(n)` followed by `minus(n)` returns the original date for day periods.
  6. CORE-COMMON verify passes, including the purity test.
- **Tier**: opus/high (legal-date correctness is the top risk). **Rigor**: FULL. **Group**: W02a; parallel-safe true. **Deps**: 002, 100.

## 104 — Calendars, roll and notification fictions

- **Goal**: Implement the following:
  - **Office calendars**: bitemporal, with non-working days valid from a date and recorded at a time.
  - **Union calendars**: for EPO, the union of its offices.
  - **Roll**: forward, none or backward, in the office's IANA time zone.
  - **`notificationFiction`**: as data.
  - **The pair**: completion of the computed/rolled pair from 103.
- **FR/NFR**: FR-02, NFR-05.
- **Files**:
  - create `src/server/shared/Spaarke.Rules/Calendars/*.cs` and `tests/unit/Spaarke.Rules.Tests/Calendars/`;
  - extend the golden runner to all non-reserved cases.
- **Reference**: `calendar.schema.json` (001); 002 fixture calendars; design §6.4.
- **Constraints**:
  - CORE-COMMON.
  - The time zone always comes from the calendar data, never from the server.
  - A bitemporal lookup needs an explicit as-of instant.
- **Steps** (directional): calendar model and loader; bitemporal lookup; roll; union; fiction; the full corpus.
- **Escalate if**: a case needs a roll mode outside the closed set.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: no rolled dates (FR-02).
- **Outputs**: the calendar code, tests.
- **Acceptance**:
  1. Every non-reserved, confirmed, phase ≤ 2 case passes on both computed and rolled.
  2. A day recorded after the as-of instant does not affect the result.
  3. A union calendar treats a day closed at any member office as closed.
  4. Roll `none` returns the computed date unchanged.
  5. A calendar with no time zone fails to load.
  6. CORE-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W03a; parallel-safe true. **Deps**: 103.

## 105 — Validator

- **Goal**: Implement the load and publish validator. It runs these checks:
  - JSON Schema conformance;
  - the reserved-operator ban;
  - closed-set membership;
  - that every referenced code, fact and parameter exists;
  - the required parts for each rule type.

  It returns structured diagnostics: code (`RV001`…), severity, rule key and JSON pointer.
- **FR/NFR**: FR-01.
- **Files**: create `src/server/shared/Spaarke.Rules/Validation/*.cs` and `tests/unit/Spaarke.Rules.Tests/Validation/`.
- **Reference**: `Services/Signals/RuleBodySchemaValidator.cs` (diagnostic style) and `PolicyVersionValidator.cs` (validate-then-save).
- **Constraints**:
  - CORE-COMMON.
  - Diagnostic codes are stable and listed in `Validation/DiagnosticCodes.cs`.
  - Use a JSON Schema library already in `Directory.Packages.props`. If there is none, escalate.
- **Steps** (directional): diagnostics model; schema pass; semantic passes; a must-fire and a must-not-fire test per code.
- **Escalate if**: a schema package must be added.
- **§11**:
  - **Existing**: `RuleBodySchemaValidator`, which is BFF-bound and Signals-shaped.
  - **Extension**: not possible, because the core is pure and shared with the CLI.
  - **Cost of doing nothing**: invalid rules load (FR-01).
- **Outputs**: the validator, tests.
- **Acceptance**:
  1. Every diagnostic code has must-fire and must-not-fire tests.
  2. Valid 001 examples give no errors.
  3. Invalid examples give their expected code.
  4. An unknown catalog code gives the unknown-code diagnostic with its pointer.
  5. CORE-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W03a; parallel-safe true. **Deps**: 101, 102.

## 106 — Plan model and derivation trace

- **Goal**: Implement the evaluator's output contract: an outcome plan of intents.
  - **Intent kinds**: CreateTask, CloseTask, UpdateField, CreateRecord, CreateFamilyMembers, Notify, EmailDraft, RaiseRenewal and HoldChange.
  - **`intentId`**: deterministic, a hash of (source Action, ruleKey, version, member key).
  - **Gate**: Auto, Confirm, Draft or Manual.
  - **Derivation trace**: the rule, the operator steps and the facts used.
- **FR/NFR**: FR-03, FR-09.
- **Files**: create `src/server/shared/Spaarke.Rules/Plans/*.cs` and `tests/unit/Spaarke.Rules.Tests/Plans/`.
- **Reference**: design §8.1, §7.3; `Services/Ai/PublicContracts/IActionSeam.cs` (read only; 402 maps onto it).
- **Constraints**:
  - CORE-COMMON.
  - The intent kinds are a closed set (ADR-039).
  - `intentId` uses no timestamps and no new GUIDs.
- **Steps** (directional): model; intentId; canonical serialisation; tests.
- **Escalate if**: an outcome in §8.1 has no intent kind.
- **§11**:
  - **Existing**: `IActionSeam` intents, which belong to the BFF executor.
  - **Extension**: the core cannot reference the BFF, so 402 maps one onto the other.
  - **Cost of doing nothing**: no pure output contract (FR-03).
- **Outputs**: the plan model, tests.
- **Acceptance**:
  1. The same inputs give the same `intentId` across two fresh instances.
  2. Different member keys give different ids.
  3. The canonical JSON is stable.
  4. A table-driven test shows every §8.1 outcome maps to a kind.
  5. An unknown kind fails to deserialise.
  6. CORE-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W03a; parallel-safe true. **Deps**: 101.

## 107 — Evaluator core, `DeadlineFamily` and task blocks

- **Goal**: Implement the pure evaluator. It takes facts, the Action, the compiled rules, calendars, a settings snapshot and an as-of date, and returns a plan. It covers:
  - the hit policies Unique, Priority and Collect;
  - `DeadlineFamily`, including tiers and remedies (§6.2);
  - task blocks with the closure groups `firstCompletes`, `each` and `closedByAction`.

  It also creates per-rule-type **stub files** so that 108 and 109 each edit only their own file.
- **FR/NFR**: FR-03, FR-04, FR-05.
- **Files**:
  - create `Evaluation/Evaluator.cs`, `EvaluationContext.cs`, `HitPolicies.cs` and `RuleTypes/DeadlineFamilyEvaluator.cs`;
  - create the stubs `RuleTypes/WatchEvaluator.cs`, `FieldDerivationEvaluator.cs`, `NoticeEvaluator.cs` and `CycleScheduleEvaluator.cs`, each throwing `NotImplementedException("owned by task 108/109")`;
  - create `tests/unit/Spaarke.Rules.Tests/Evaluation/` with fixtures in `Evaluation/Fixtures/` and a golden runner over `content/docketing/golden/facts/` (011).
- **Reference**: design §6.1–§6.2, §8.2; the 004 non-final rejection block as the first fixture.
- **Constraints**:
  - CORE-COMMON.
  - Where null-fact semantics are undefined (U-15), the evaluator emits a missing-fact diagnostic and no intent. It never guesses and never throws.
- **Steps** (directional): context and dispatch; hit policies; DeadlineFamily; blocks and closures; golden tests.
- **Escalate if**:
  - U-15 blocks a required case;
  - a hit-policy conflict has no defined resolution.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: no deadlines (FR-03..FR-05).
- **Outputs**: the evaluator, the stubs, tests.
- **Acceptance**:
  1. The non-final rejection fixture yields the expected block of CreateTask intents, with dates and closure groups.
  2. A Unique policy with two hits yields a conflict diagnostic and no intents.
  3. Priority picks the highest-priority hit.
  4. Collect returns all hits in a stable order.
  5. A missing anchor yields a missing-fact diagnostic and no intent.
  6. Identical inputs give byte-identical plans.
  7. The stubs exist and name their owning task.
  8. CORE-COMMON verify passes.
- **Tier**: opus/high (evaluator correctness). **Rigor**: FULL. **Group**: W04a; parallel-safe true. **Deps**: 011, 104, 105, 106.

## 108 — `Watch`, `FieldDerivation`, `Notice`, milestones and completion Actions

- **Goal**: Replace the 107 stubs for:
  - `Watch` (§6.3);
  - `FieldDerivation`, which emits UpdateField intents;
  - `Notice`, which emits Notify and EmailDraft intents.

  Also implement milestone anchors and completion Actions. A recorded Task-type outcome re-enters evaluation; for example, a completed renewal creates the next one.
- **FR/NFR**: FR-04, FR-07.
- **Files**:
  - modify the three stub files;
  - create `Evaluation/CompletionActions.cs`;
  - create tests in `tests/unit/Spaarke.Rules.Tests/Evaluation/RuleTypes/` and `CompletionActions/`.
- **Reference**: design §6.3, §8.1, §8.8; IP contract (milestones, U-15).
- **Constraints**:
  - CORE-COMMON.
  - Do not change the `Evaluator.cs` dispatch, other than removing the stub throws.
  - Until U-15 settles, test milestone facts against the 011 fixtures and record the live acceptance as pending.
- **Steps** (directional): one rule type at a time; then completion Actions; then tests.
- **Escalate if**: a completion Action can loop back to itself. Add a fixture for 111.
- **§11**: this task fills the 107 stubs and adds no new surface. Without it, FR-04 and FR-07 behaviour is missing.
- **Outputs**: the three evaluators, completion Actions, tests.
- **Acceptance**:
  1. A Watch rule emits its watch intent at the stated offset.
  2. FieldDerivation emits UpdateField with the derived value and a trace.
  3. Notice emits Notify and EmailDraft with a template id.
  4. A renewal Task completed with outcome `Completed` yields a next-renewal intent from the new expiry date.
  5. The outcome `NotApplicable` yields none.
  6. No `NotImplementedException` remains in the three files.
  7. CORE-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W05a; parallel-safe true. **Deps**: 107.

## 109 — `CycleSchedule`

- **Goal**: Implement the CycleSchedule evaluator over the 14 Helios parameters (review-helios §10–§12). It covers:
  - maintenance-fee windows and renewal cycles;
  - grace periods and surcharges, as data;
  - entity-size variance and first-cycle offsets.

  It emits CreateTask intents for the next cycle and RaiseRenewal intents for the W3 seam (405).
- **FR/NFR**: FR-04, FR-07.
- **Files**:
  - modify `Evaluation/RuleTypes/CycleScheduleEvaluator.cs`;
  - create `Evaluation/Cycles/*.cs`;
  - create `tests/unit/Spaarke.Rules.Tests/Evaluation/Cycles/`.
- **Reference**: review-helios §10–§12; the 004 cycle drafts (1033 + 1211, 1234 + 1869); IP contract W3 (renewal instruction 1.2.0).
- **Constraints**: CORE-COMMON. Do not reproduce Helios defects: every cycle date goes through the 103/104 library, so it is rolled and month-end safe.
- **Steps** (directional): parameter binding; cycles; grace and surcharge windows; renewal raises; tests.
- **Escalate if**: a Helios parameter has no meaning in schema v1.
- **§11**: this task fills a stub and adds no new surface. Without it, there are no maintenance fees or renewals (FR-04).
- **Outputs**: the evaluator, tests.
- **Acceptance**:
  1. A US utility patent fixture yields the 3.5-, 7.5- and 11.5-year fee windows with grace ends, all rolled.
  2. A US trademark yields its §8/§15 and §9 cycle Tasks.
  3. The RaiseRenewal intent has the contract 1.2.0 shape.
  4. Each of the 14 parameters is exercised by at least one test.
  5. No stub throw remains.
  6. CORE-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W05a; parallel-safe true. **Deps**: 107.

## 110 — Static analysis I: structural, code and reference checks

- **Goal**: Add checks for:
  - unreachable rules;
  - unknown and unused catalog codes;
  - signal-map entries that point at unknown Action codes;
  - Tasks with no closure path;
  - IP stage and closed-reason codes missing from the catalog (IP OQ-9 extends FR-08 to these).
- **FR/NFR**: FR-06, FR-08.
- **Files**:
  - create `src/server/shared/Spaarke.Rules/Analysis/StructuralChecks*.cs` and `Analysis/AnalysisReport.cs`;
  - create `tests/unit/Spaarke.Rules.Tests/Analysis/Structural/`.
- **Reference**: design §13.3.
- **Constraints**:
  - CORE-COMMON.
  - Check ids are stable (`SA1xx`).
  - Each check has a default severity, which settings can override.
- **Steps** (directional): one check at a time, each with its fixtures.
- **Escalate if**: the IP stage code list is unpublished (OQ-9). Use the 011 fixture list and note it.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: FR-08 is unmet.
- **Outputs**: the checks, tests.
- **Acceptance**:
  1. Every check has at least one must-fire and one must-not-fire fixture.
  2. The report gives the check id, severity, rule key and pointer.
  3. A clean set produces an empty report.
  4. CORE-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W04a; parallel-safe true. **Deps**: 102, 105.

## 111 — Static analysis II: overlap, gap, cycles, field-write conflicts

- **Goal**: Add these checks:
  - **Unique-policy overlap**: exact, over the closed condition language;
  - **Coverage gaps**: an Action type has no rule for a jurisdiction and type that claims coverage;
  - **Completion-Action cycles**;
  - **Field-write conflicts**: two rules write the same field on the same trigger;
  - **Unclosable closure groups**.
- **FR/NFR**: FR-08.
- **Files**: create `Analysis/Overlap*.cs`, `Gaps*.cs`, `Cycles*.cs` and `FieldWriteConflicts*.cs`, with tests in `tests/unit/Spaarke.Rules.Tests/Analysis/Deep/`.
- **Reference**: design §13.3; the loop fixture from 108.
- **Constraints**: CORE-COMMON. Overlap detection is exact, not sampled.
- **Steps** (directional): condition normal form; overlap; then the remaining checks, each with fixtures.
- **Escalate if**: exact overlap is intractable for some condition shape. Propose a bounded approach.
- **§11**: a new check family inside the existing Analysis area. Without it, FR-08 is incomplete.
- **Outputs**: the checks, tests.
- **Acceptance**:
  1. Every check has must-fire and must-not-fire fixtures.
  2. The 108 loop is reported as a cycle.
  3. Two Unique rules with disjoint jurisdictions are not reported as overlapping.
  4. A run over the 004 drafts completes and its findings appear in the test output.
  5. CORE-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W05a; parallel-safe true. **Deps**: 105, 107.

## 112 — Explanation renderer

- **Goal**: Render rules and derivation traces in controlled English. For example: "Due 3 months from the mailing date of the non-final rejection (12 Mar 2027) … rolled to Monday 15 Mar 2027 because 13–14 Mar are a weekend at the USPTO." Every rendering cites the rule key, version, release and sources, and shows the assurance tier ("draft - not counsel-verified").
- **FR/NFR**: FR-09.
- **Files**: create `src/server/shared/Spaarke.Rules/Explanation/*.cs` and `tests/unit/Spaarke.Rules.Tests/Explanation/` (snapshot tests).
- **Reference**: design §7.3; the 106 trace model.
- **Constraints**:
  - CORE-COMMON.
  - Output is deterministic: invariant culture and a fixed date format.
  - No AI.
- **Steps** (directional): a template per operator; composition; snapshots.
- **Escalate if**: an operator has no clear English form.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: FR-09 and FR-27 have no explanation.
- **Outputs**: the renderer, snapshot tests.
- **Acceptance**:
  1. Every operator and rule type has a snapshot test.
  2. Every rendering includes the key, version, release, sources and tier.
  3. A migrated-draft rule renders "draft - not counsel-verified".
  4. Output is byte-identical across runs.
  5. CORE-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W04a; parallel-safe true. **Deps**: 101, 106.

## 113 — Property, metamorphic and mutation test suites

- **Goal**: Add three suites:
  - **Property tests**: anchor monotonicity, roll idempotence, earliestOf ≤ latestOf, and similar.
  - **Metamorphic tests**: shifting all facts shifts the outputs; adding an unrelated rule changes nothing.
  - **Content-mutation tests**: every one-unit offset mutation is caught.

  Make them runnable by 202's CI.
- **FR/NFR**: FR-03, NFR-10.
- **Files**:
  - create `tests/unit/Spaarke.Rules.Tests/Properties/` and `Metamorphic/`. Use FsCheck or CsCheck if already in `Directory.Packages.props`; otherwise escalate.
  - create `tests/unit/Spaarke.Rules.Tests/Mutation/ContentMutationTests.cs`;
  - create `tests/unit/Spaarke.Rules.Tests/stryker-config.json`, with Stryker.NET as a dotnet tool.
- **Reference**: design §13.2; the 002 corpus.
- **Constraints**: CORE-COMMON. Mutation is in-memory only and never writes to `content/`.
- **Steps** (directional): properties; metamorphic; content mutation; Stryker baseline.
- **Escalate if**:
  - a test library must be added;
  - a surviving mutation shows a missing golden case. Add it to the corpus with a source, or list it for the owner.
- **§11**: n/a (tests).
- **Outputs**: the suites, the config, the baseline score in the task notes.
- **Acceptance**:
  1. At least 10 properties and 5 metamorphic relations pass.
  2. The content-mutation test reports 0 survivors over the golden-covered rules.
  3. The Stryker baseline score is recorded.
  4. CORE-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W06a; parallel-safe true. **Deps**: 107, 109.

## 114 — Projected timeline and possible next steps (pure)

- **Goal**: Compute two things from facts, rules and calendars:
  - the projected future timeline: the Tasks that would arise if the expected Actions happen on their expected dates;
  - the possible next steps for the current state.

  Both are computed on read, with no table (§8.8).
- **FR/NFR**: FR-20, FR-37.
- **Files**: create `src/server/shared/Spaarke.Rules/Timeline/*.cs` and `tests/unit/Spaarke.Rules.Tests/Timeline/`.
- **Reference**: design §8.8; the 107–109 evaluators.
- **Constraints**:
  - CORE-COMMON.
  - Projection is bounded by a horizon and a maximum step count from settings.
  - Projected items are typed `Projected` and can never be written.
- **Steps** (directional): simulate the expected Actions; apply the bounds; compute the next steps; tests.
- **Escalate if**: the expected dates need facts the IP contract lacks.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: FR-20 and FR-37 have no projection.
- **Outputs**: the projection code, tests.
- **Acceptance**:
  1. A filed US utility application projects its first office action window and later fee cycles up to the horizon.
  2. A cycle stops at the maximum step count.
  3. Every projected item is typed `Projected`.
  4. A non-final rejection state lists the response, extension and abandonment paths as next steps.
  5. Output is deterministic.
  6. CORE-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W06a; parallel-safe true. **Deps**: 108, 109.

## 115 — Signal-map resolver (pure)

- **Goal**: Map a signal to an Action code. A signal is any of: office, document code, form number, title, number pattern, or feed event code. Matching follows the precedence code → form → title. The AI layer is outside the core, so anything left over returns `Unresolved`. The result carries a confidence (`exact` or `pattern`) and the matched entry. The pollers, the detector and the interpreter checks all share this resolver.
- **FR/NFR**: FR-29.
- **Files**: create `src/server/shared/Spaarke.Rules/SignalMap/*.cs` and `tests/unit/Spaarke.Rules.Tests/SignalMap/`.
- **Reference**: design §9.0; the 102 model; the 004 draft US map as a fixture.
- **Constraints**:
  - CORE-COMMON.
  - Regexes are compiled with a match timeout (ReDoS guard).
  - Titles use a normalised phrase match, never fuzzy matching.
- **Steps** (directional): the precedence chain; the matchers; tests.
- **Escalate if**: an entry needs fuzzy matching, which belongs to the AI layer.
- **§11**:
  - **Existing**: `CourtEFilingDetector`, which is court-specific and BFF-bound.
  - **Extension**: not possible, because D-DK-29 needs one pure resolver shared by every channel.
  - **Cost of doing nothing**: each channel maps signals differently.
- **Outputs**: the resolver, tests.
- **Acceptance**:
  1. A code match beats a title match.
  2. A form match beats a title match.
  3. An unmatched signal returns `Unresolved`.
  4. A catastrophic pattern times out to `Unresolved` with a diagnostic.
  5. Precedence is table-tested over the 004 map.
  6. CORE-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W03a; parallel-safe true. **Deps**: 102.

---

## Workstream B: content, migration and release (200–212)

## 200 — Content layout and `Spaarke.Rules.Cli` (validate, analyze, golden)

- **Goal**: Fix the `content/docketing/` layout and build a CLI over the core that validates content, runs static analysis and runs the golden suites. The CLI exits non-zero on any error, which makes it the gate that 202's CI calls.
- **Layout**:
  - `schema/`;
  - `rules/{JUR}/{AREA}/*.json`;
  - `catalog/{JUR}-{AREA}.json` and `catalog/GENERIC.json`;
  - `signal-map/{JUR}-{AREA}.json`;
  - `calendars/`, `parameters/`, `golden/`, `releases/`, `drafts/`, `migration/`.
- **FR/NFR**: FR-10.
- **Files**:
  - create `src/server/tools/Spaarke.Rules.Cli/Spaarke.Rules.Cli.csproj`, `Program.cs` and `Commands/{Validate,Analyze,Golden}Command.cs`;
  - create `tests/unit/Spaarke.Rules.Cli.Tests/`;
  - create `content/docketing/catalog/GENERIC.json` (seed) and the empty area folders;
  - modify `content/docketing/README.md` (add the layout section; 001 created it) and `Spaarke.sln`.
- **Reference**: `System.CommandLine` if it is already in `Directory.Packages.props`; otherwise hand-parse the arguments, with no new package. The 003 tool's console structure.
- **Constraints**:
  - The CLI may do file I/O; the core may not (CORE-COMMON purity).
  - Each area's catalog and signal-map files are separate, so content tasks never edit the same file.
  - Exit codes: 0 clean, 1 errors, 2 usage.
- **Knowledge**: design §13.1; the 001 README.
- **Steps** (prescriptive): write the layout and README section, then the three commands, then the tests, then add the project to the sln.
- **Escalate if**: a package is needed for argument parsing.
- **§11**:
  - **Existing**: the 003 migration tool, which converts legacy data.
  - **Extension**: not possible. Merging would bundle raw-legacy readers into a CI tool.
  - **Cost of doing nothing**: CI cannot gate content (FR-10).
- **Outputs**: the CLI project and tests, the layout.
- **Acceptance**:
  1. `dotnet run --project src/server/tools/Spaarke.Rules.Cli -- validate content/docketing` exits 0 on the seed.
  2. It exits 1 when an invalid fixture is added under a temp copy.
  3. `analyze` prints the 110/111 findings with check ids.
  4. `golden` runs the date and fact golden suites and exits 0.
  5. The exit code is 2 on an unknown command.
  6. The CLI test project passes.
  7. The README layout section matches the folders.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W05b; parallel-safe true. **Deps**: 105, 107.

## 201 — Release bundle builder

- **Goal**: Add a CLI `build-bundle` command. It produces a deterministic release bundle from `content/docketing/`:
  - one canonical JSON document holding every rule, catalog, signal map, calendar and parameter set in the release;
  - a manifest giving the release id, version label, per-artifact content hashes, the bundle hash, the schema, engine, date-library and calendar versions, and the assurance tier counts.

  210 imports the bundle into `sprk_storedfile`, with a `sprk_ruleset` manifest row.
- **FR/NFR**: FR-10, FR-13.
- **Files**:
  - create `src/server/tools/Spaarke.Rules.Cli/Commands/BuildBundleCommand.cs` and `Bundle/*.cs`;
  - create `src/server/shared/Spaarke.Rules/Model/ReleaseManifest.cs`, which the importer shares;
  - add tests.
- **Reference**: 101 canonical JSON and hash; design §5.1.
- **Constraints**:
  - Determinism: the same content gives the same bundle bytes.
  - No timestamps inside the hashed part. A build time, if recorded, sits outside the hash.
  - No signing in R1; a content hash only.
- **Steps** (directional): manifest model; collector; canonical writer; command; tests.
- **Escalate if**: the bundle size exceeds the `sprk_storedfile` limit, which you check from its data-model doc.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: nothing can be imported (FR-13).
- **Outputs**: the command, the shared manifest model, tests.
- **Acceptance**:
  1. Two runs give byte-identical bundles and the same bundle hash.
  2. Changing any rule value changes the bundle hash.
  3. The manifest lists every artifact with its hash and the assurance tier counts.
  4. A release containing an invalid rule fails to build (exit 1).
  5. CORE-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W06a; parallel-safe true. **Deps**: 200.

## 202 — Content CI workflow

- **Goal**: Add a GitHub Actions workflow that runs on changes to `content/docketing/**`, `src/server/shared/Spaarke.Rules/**`, `src/server/tools/Spaarke.Rules.*/**` and `tests/unit/Spaarke.Rules*/**`. It runs, in order:
  1. CLI `validate`, `analyze` and `golden`;
  2. `dotnet test tests/unit/Spaarke.Rules.Tests`, including the property and content-mutation suites;
  3. `build-bundle` (determinism check: build twice and compare hashes).
- **FR/NFR**: FR-10, NFR-10.
- **Files**: create `.github/workflows/rules-content-ci.yml` and `scripts/ci/rules-content-check.ps1` (the same steps, runnable locally).
- **Reference**: `.github/workflows/ci-tier1-blocking.yml` (structure, runners, caching); the `ci-cd` skill.
- **Constraints**:
  - CI workflows are a hot path: run `/conflict-check`.
  - The owner's CI policy is "PR + advisory CI". Ship the workflow as **advisory** (not a required check) and ask the owner before making it required. Do not re-tighten CI without asking (memory note).
  - Stryker's full run is too slow for every PR: run it nightly or on `workflow_dispatch` only.
- **Knowledge**: `.claude/skills/ci-cd/`; `docs/procedures/testing-and-code-quality.md`.
- **Steps** (prescriptive): local script; workflow; a dry run with `act`, or a draft PR run; record the run URL.
- **Escalate if**:
  - the owner wants it required;
  - the workflow needs secrets (it should not).
- **§11**:
  - **Existing**: `ci-tier1-blocking.yml`.
  - **Extension**: a step inside tier-1 would run on every PR and slow unrelated work. A path-filtered workflow is cheaper.
  - **Cost of doing nothing**: content merges unvalidated (FR-10).
- **Outputs**: the workflow, the script.
- **Acceptance**:
  1. The workflow runs on a PR touching `content/docketing/**` and passes on clean content.
  2. A PR with a deliberately invalid rule fails the workflow (shown on a throwaway branch, which is then deleted).
  3. The determinism step compares two bundle hashes.
  4. Stryker runs only on schedule or dispatch.
  5. The script reproduces the CI result locally.
  6. The workflow is not marked required.
- **Tier**: sonnet/high. **Rigor**: FULL (CI touches tests). **Group**: W07a; parallel-safe true. **Deps**: 113, 201.

## 203 — Migration tool: all jurisdictions and taxonomy mapping

- **Goal**: Extend the spike tool to the full FR-11 migration:
  - every legacy jurisdiction;
  - mapping the legacy subjects and codes onto the catalog taxonomy (Action and Task type codes);
  - producing draft rule JSON per jurisdiction and area under `content/docketing/drafts/{JUR}/`;
  - a coverage report against the targets.

  Switch the tool onto the core's model and validator, and add the tool and its tests to `Spaarke.sln`.
- **FR/NFR**: FR-06, FR-11, FR-12.
- **Files**:
  - modify `src/server/tools/Spaarke.Rules.Migration/**`: add `Taxonomy/` and `Emit/`, and reference `Spaarke.Rules`;
  - modify `tests/unit/Spaarke.Rules.Migration.Tests/**` and `Spaarke.sln`;
  - create `content/docketing/drafts/{JUR}/**` and `content/docketing/migration/reports/coverage-full.json`.
- **Reference**: 004/005 assemblers and gap decisions; design §12, §12.1; review-legacy §Q10.
- **Constraints**:
  - CONTENT-COMMON. The legacy-data rules and the `ForbiddenTables` guard stay.
  - Every draft passes the core validator.
  - Contentious proceedings (55 rules) and domain names (59) are included or excluded per **U-14**. Until the owner answers, emit them under `drafts/_deferred/` and exclude them from the coverage targets.
- **Steps** (directional): reference the core; taxonomy mapping; emit per jurisdiction; validate; coverage report; add to the sln.
- **Escalate if**:
  - U-14 is unanswered at the end. Report it; do not block.
  - any jurisdiction's coverage is below the 005 target.
- **§11**: extends the existing 003 tool. Without it, FR-11 is incomplete.
- **Outputs**: drafts for all jurisdictions, the full coverage report, the tool and tests in the sln.
- **Acceptance**:
  1. Every emitted draft validates with no errors (`Spaarke.Rules.Cli validate content/docketing/drafts`).
  2. `coverage-full.json` covers every jurisdiction, with each bucket meeting its 005 target or flagged.
  3. Every draft carries `assurance: "migrated-draft"` and `migratedFrom`.
  4. The `ForbiddenTables` tests still pass.
  5. The tool and its tests are in `Spaarke.sln`, and the solution builds.
  6. The U-14 handling is stated in the report.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W04b; parallel-safe true. **Deps**: 005, 101, 102.

## 204 — Office calendars USPTO, EPO, WIPO (content)

- **Goal**: Author the bitemporal office calendars for USPTO, EPO (as the union of its offices) and WIPO for 2015–2028. Each closed day cites a source: an official notice or holiday list. Each calendar carries its IANA time zone and a `recordedAt`.
- **FR/NFR**: FR-02.
- **Files**: create `content/docketing/calendars/USPTO.json`, `EPO.json`, `EPO-offices/*.json` and `WIPO.json`, plus `content/docketing/calendars/SOURCES.md`.
- **Reference**: `calendar.schema.json`; the 002 fixture calendars; official office holiday notices, found with the `researcher` agent.
- **Constraints**:
  - CONTENT-COMMON.
  - Unscheduled closures (weather, outages) are included where a notice exists, and cited.
  - Future years are marked `provisional: true` where the office has not yet published.
- **Steps** (directional): research the sources; author; validate; run the 104 golden suite against the real calendars where the cases name them.
- **Escalate if**: an office's historical closures cannot be sourced.
- **§11**: n/a (content).
- **Outputs**: the calendars and the sources list.
- **Acceptance**:
  1. All the calendars validate.
  2. Every closed day has a source reference.
  3. 2027–2028 entries that are not yet published are marked provisional.
  4. The 104 golden cases that reference the USPTO, EPO or WIPO calendars pass with the real files.
  5. `SOURCES.md` lists every source URL.
- **Tier**: sonnet/high. **Rigor**: STANDARD (content). **Group**: W04b; parallel-safe true. **Deps**: 104.

## 205 — US pack: patent prosecution, Paris and PCT routes

- **Goal**: Promote and complete the US patent prosecution rules from the drafts:
  - office actions, the non-final and final blocks, missing parts, allowance and issue fee, RCE, appeal and IDS windows;
  - Paris priority and the PCT routes into the US: 371, the bypass continuation, the 30-month deadline;
  - golden cases for every rule.

  Content stays `migrated-draft`.
- **FR/NFR**: FR-05, FR-12.
- **Files**: create `content/docketing/rules/US/PAT/*.json`, `content/docketing/catalog/US-PAT.json` and `content/docketing/golden/US/PAT/*.json`.
- **Reference**: `drafts/US/` (203); 004 blocks; MPEP sections cited per rule.
- **Constraints**:
  - CONTENT-COMMON.
  - Edit only the area files listed. Do not touch `catalog/GENERIC.json` or other areas' files.
  - Golden cases cite their source and rule key.
- **Steps** (directional): promote the drafts; fill the gaps; write the golden cases; run `validate`, `analyze` and `golden`.
- **Escalate if**:
  - a rule's reading is unclear (record it as a gap);
  - U-14 affects this area.
- **§11**: n/a.
- **Outputs**: the rules, the catalog and the golden cases.
- **Acceptance**:
  1. CLI `validate` reports no errors.
  2. CLI `golden` passes 100% for `US/PAT`.
  3. `analyze` reports no error-severity findings for the area. Warnings are listed in the task notes.
  4. Every rule has at least one golden case.
  5. Every rule shows "draft - not counsel-verified" in the explanation snapshot.
  6. All five 004 blocks are present.
- **Tier**: opus/high (legal content). **Rigor**: FULL. **Group**: W06b; parallel-safe true. **Deps**: 107, 108, 203, 204.

## 206 — US pack: patent maintenance fees, term and entity size

- **Goal**: Author the US maintenance-fee CycleSchedule rules: 3.5, 7.5 and 11.5 years, grace with surcharge, expiry, and entity-size variants. Include the patent-term facts used as anchors, and golden cases.
- **FR/NFR**: FR-04, FR-12.
- **Files**: create `content/docketing/rules/US/PAT-MAINT/*.json`, `catalog/US-PAT-MAINT.json`, `parameters/US-PAT-MAINT.json` and `golden/US/PAT-MAINT/*.json`.
- **Reference**: 109; the 1033 + 1211 cycle draft; 35 U.S.C. 41(b), 37 CFR 1.362.
- **Constraints**: CONTENT-COMMON. Fee amounts are parameters, for reference only. There is no fee calculation (out of scope).
- **Steps** (directional): cycle rules; parameters; golden cases; CLI checks.
- **Escalate if**: a term adjustment needs a fact that the IP contract lacks.
- **§11**: n/a.
- **Outputs**: the rules, the catalog, the parameters, the golden cases.
- **Acceptance**:
  1. The CLI checks are clean, and golden passes 100% for the area.
  2. Each cycle has a golden case with the window open date, due date and grace end, rolled.
  3. Entity-size variants are covered by golden cases.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W06b; parallel-safe true. **Deps**: 109, 203, 204.

## 207 — US pack: trademarks and Madrid into the US

- **Goal**: Author the US trademark rules:
  - office actions, Statements of Use and their extensions, opposition windows;
  - the §8, §15 and §9 maintenance and renewal cycles;
  - Madrid designations into the US (§71);
  - golden cases.

  Renewal completion uses the completion Action, so the next renewal comes from the new expiry date.
- **FR/NFR**: FR-07, FR-12.
- **Files**: create `content/docketing/rules/US/TM/*.json`, `catalog/US-TM.json`, `parameters/US-TM.json` and `golden/US/TM/*.json`.
- **Reference**: the 1234 + 1869 cycle draft; TMEP sections; IP OQ-3 (who writes `dates.expiry`).
- **Constraints**: CONTENT-COMMON. Until OQ-3 is settled, the next-renewal anchor reads the expiry from the completion outcome facts, as the contract 1.2.0 renewal instruction states.
- **Steps** (directional): rules; cycles; Madrid; golden cases; CLI checks.
- **Escalate if**:
  - OQ-3 contradicts the contract text;
  - U-14 applies.
- **§11**: n/a.
- **Outputs**: the rules, the catalog, the parameters, the golden cases.
- **Acceptance**:
  1. The CLI checks are clean, and golden passes 100% for the area.
  2. A golden case shows a completed renewal producing the next renewal from the new expiry.
  3. A golden case shows "not applicable" producing nothing.
  4. A §71 case covers a Madrid designation.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W06b; parallel-safe true. **Deps**: 108, 109, 203, 204.

## 208 — US pack: designs and Hague into the US

- **Goal**: Author the US design rules: the prosecution blocks that differ from utility, the 15-year term with no maintenance fees, and Hague designations into the US. Include golden cases. Design §6.6 lists the structural differences.
- **FR/NFR**: FR-12.
- **Files**: create `content/docketing/rules/US/DES/*.json`, `catalog/US-DES.json` and `golden/US/DES/*.json`.
- **Reference**: design §6.6; the drafts.
- **Constraints**: CONTENT-COMMON.
- **Steps** (directional): rules; Hague; golden cases; CLI checks.
- **Escalate if**: a design-specific construct needs a new rule type.
- **§11**: n/a.
- **Outputs**: the rules, the catalog, the golden cases.
- **Acceptance**:
  1. The CLI checks are clean, and golden passes 100%.
  2. A golden case proves that no maintenance-fee Task is created for a US design.
  3. A Hague designation case is covered.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W05c; parallel-safe true. **Deps**: 107, 203, 204.

## 209 — US signal map and catalog curation with fixtures

- **Goal**: Curate the US signal map, with one file per area: `signal-map/US-PAT.json` and `signal-map/US-TM.json`. Entries cover USPTO document codes (CTNF, CTFR, NOA and so on), form numbers, title phrases, number patterns, and the ODP and TSDR event codes. Every entry maps to a catalog Action code. Signal fixtures are derived from the 012 corpus plus sample feed events.
- **FR/NFR**: FR-06, FR-29.
- **Files**: create `content/docketing/signal-map/US-PAT.json` and `US-TM.json`, and `tests/fixtures/docketing/signals/{odp,tsdr,email}/*.json` with their expected codes.
- **Reference**: the 004 draft map; 115 resolver; USPTO ODP and TSDR public documentation (via `researcher`).
- **Constraints**:
  - CONTENT-COMMON.
  - Every signal-map code must exist in the US catalogs; 110 checks this.
  - Feed samples are synthetic, shaped like the public API.
- **Steps** (directional): curate; build the fixtures; add a resolver golden test over the fixtures (in `tests/unit/Spaarke.Rules.Tests/SignalMap/UsFixtureTests.cs`).
- **Escalate if**: an ODP or TSDR event has no catalog Action.
- **§11**: n/a.
- **Outputs**: the maps, the fixtures, the fixture test.
- **Acceptance**:
  1. Every 012 positive US item and every feed fixture resolves to its labelled code with `exact` or `pattern` confidence, or is listed as needing AI.
  2. Every 012 negative item resolves to `Unresolved`.
  3. `analyze` reports no unknown-code findings.
  4. The fixture test passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W07b; parallel-safe true. **Deps**: 012, 115, 205, 207, 208.

## 210 — Release import, rule store adapter, compiled index, and module/endpoint skeleton

- **Goal**:
  - **Import**: add a BFF release-import path that:
    - validates the bundle hash and manifest;
    - stores the bundle in `sprk_storedfile`;
    - writes a `sprk_ruleset` manifest row (scope Official, domain Docketing, release id, version label, content hash);
    - marks the release as applied for the tenant.
  - **Store adapter**: implement it.
  - **Compiled index**: an in-memory index per (tenant, release, settings version), built once and invalidated on a version change.
  - **Skeleton**: create the DI and endpoint skeleton that every later BFF task fills: `Infrastructure/DI/RulesModule.cs` with one `static partial void Add{Area}(IServiceCollection)` per area, and `Api/Rules/RulesEndpoints.cs` with one `static partial void Map{Area}(RouteGroupBuilder)` per area.
- **FR/NFR**: FR-13.
- **Files**:
  - create `src/server/api/Sprk.Bff.Api/Services/Rules/Store/*.cs` (ReleaseImporter, RuleStore, CompiledIndexCache);
  - create `Infrastructure/DI/RulesModule.cs` and `RulesModule.Store.cs`;
  - create `Api/Rules/RulesEndpoints.cs` and `RulesStoreEndpoints.cs`, which add `POST /api/rules/releases` for administrators and `GET /api/rules/releases/current`;
  - modify `Program.cs` (one line: `AddRulesModule()` and `MapRulesEndpoints()`);
  - create tests in `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Store/` and `tests/integration/auth/Rules/ReleaseImportAuthTests.cs`.
- **Areas declared**: Store, Catalog, Evaluation, Executor, EventOutcomes, FieldOutcomes, NotifyOutcomes, IpIntegration, Family, Interactive, Closures, Decisions, MissSweep, ReminderSweep, Recalculation, ImpactPreview, DocketBuild, Admin, Provenance, Timeline, Intake, ReviewQueue, Connectors, Reconciliation, OfficeNotice, Extraction, Interpreter, DualPath, IntakeHarness, IntakeMetrics.
- **Reference**:
  - `Services/Signals/PolicyScopeResolver.cs` and `PolicyVersionValidator.cs` (policy-store reads and the validate-then-save gate);
  - `docs/data-model/sprk_ruleset.md`;
  - an existing `*Module.cs` in `Infrastructure/DI/` (for example `CommunicationModule.cs`) for the module shape;
  - ADR-009 for any distributed cache, though R1 uses the in-memory index only.
- **Constraints**:
  - BFF-COMMON.
  - Import authorization uses the existing administrator authorization policy, found in `AuthorizationModule.cs`. 418 later adds the docketing-admin marker.
  - Import is idempotent: the same bundle hash means no new rows.
  - Docketing rows are read only by the rules store: reader isolation from 302.
  - The Official scope comes from 302, so this task needs 302 merged.
- **Knowledge**: design §5.1; ADR-009, ADR-010; spec U-06.
- **Steps**:
  1. (prescriptive) Write the skeleton files with every area declared.
  2. (directional) Importer with validation.
  3. (directional) Store and compiled index.
  4. (prescriptive) Endpoints and auth tests.
  5. (prescriptive) Placement Justification, publish delta and `/conflict-check`.
- **Escalate if**:
  - the bundle exceeds the file size limits;
  - there is no suitable admin policy;
  - BFF-COMMON triggers.
- **Placement**: in the BFF (design §16.3). Import needs Dataverse, file storage and the auth stack; the pure compile is in `Spaarke.Rules`.
- **§11**:
  - **Existing**: the policy-store readers (`PolicyScopeResolver`).
  - **Extension**: the reader is extended through Official scope (302). The bundle file path and the compiled index are new because releases are file-backed (D-DK-14).
  - **Cost of doing nothing**: the engine has no rules at runtime (FR-13).
- **Outputs**: the store, the importer, the index, the skeleton, the endpoints, tests.
- **Acceptance**:
  1. Importing the 201 bundle creates one `sprk_storedfile` and one `sprk_ruleset` row with scope Official, domain Docketing and the matching hash. This is a unit test against the fake Dataverse used by existing Signals tests.
  2. Re-importing the same bundle creates no rows.
  3. A bundle with a tampered artifact fails with 422 ProblemDetails.
  4. A non-admin caller gets 403 and an anonymous caller 401 (`tests/integration/auth/Rules/`).
  5. The compiled index is rebuilt after a settings-version change and reused otherwise (test with a counter).
  6. Every declared area has a stub partial file, and the BFF builds with all of them empty.
  7. BFF-COMMON verify passes, with the delta recorded.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W07a; parallel-safe true. **Deps**: 107, 201, 302.

## 211 — Differential test against historical US dockets

- **Goal**: Run the US pack over historical docket data (Actions and the Tasks that the firm actually docketed) and report each difference: missing, extra or wrong date, each with a cause (rule gap, data gap or the firm's practice).
- **FR/NFR**: FR-12.
- **Files**: create `src/server/tools/Spaarke.Rules.Cli/Commands/DiffCommand.cs` with tests, and `content/docketing/migration/reports/differential-US.md` (aggregates only).
- **Reference**: the 200 CLI.
- **Constraints**: CONTENT-COMMON. Historical data stays outside the repo, and the report holds no client identifiers.
- **Steps** (directional): input adapter; run; classify the differences; report.
- **Escalate if**: **blocked** until the owner or a design partner supplies historical dockets (U-13).
- **§11**: extends the existing CLI. Without it, FR-12 is not validated against the real world.
- **Outputs**: the command and the report.
- **Acceptance**:
  1. The report gives match, missing, extra and wrong-date counts by rule family.
  2. Each difference class has a cause.
  3. No raw historical data is committed.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: blocked (U-13); parallel-safe true. **Deps**: 205; U-13.

## 212 — First US draft release bundle (2027.Q1-draft)

- **Goal**: Build and record the first US release, `2027.Q1-draft`, from the US pack and calendars, with:
  - a clean static analysis (no errors);
  - golden 100%;
  - release notes giving the rule counts by area and assurance tier, the known gaps and the warnings.
- **FR/NFR**: FR-10, FR-12.
- **Files**: create `content/docketing/releases/2027.Q1-draft/manifest.json`, `bundle.json` and `RELEASE-NOTES.md`.
- **Reference**: the 201 builder.
- **Constraints**:
  - CONTENT-COMMON.
  - The release label contains `draft`. Every rule is `migrated-draft`.
- **Steps** (prescriptive): run validate, analyze and golden; build the bundle; build it a second time and compare hashes; write the release notes.
- **Escalate if**: any error-severity finding remains.
- **§11**: n/a.
- **Outputs**: the release folder.
- **Acceptance**:
  1. The bundle hash is identical across two builds.
  2. The manifest shows zero `verified` artifacts.
  3. `RELEASE-NOTES.md` lists the counts by area and tier, every analysis warning and every open gap.
  4. The 202 CI passes on the PR.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W08b; parallel-safe true. **Deps**: 110, 111, 202, 205, 206, 207, 208, 209.

---

## Workstream C: data and schema (300–306)

Schema scripts are additive and idempotent, and they follow `scripts/Add-*Column.ps1` and `scripts/Deploy-NotificationOutboxEntity.ps1`. Live application is a deploy task (700 / 701), never these tasks.

## 300 — `sprk_event` columns script

- **Goal**: Write the idempotent script that adds the engine columns to `sprk_event`:
  - `sprk_rulekey`, `sprk_ruleversion`, `sprk_releaseid`, `sprk_contenthash`;
  - the block id (per the 010 decision: an `sprk_eventset` lookup or a column), `sprk_memberkey`, `sprk_closuregroup`;
  - `sprk_sourceaction` (self-lookup), `sprk_runid`, `sprk_completionoutcome`, `sprk_intentkey` (an alternate key over the 106 `intentId`; it is the atomic claim that 402 uses);
  - the intake columns: channel, confidence band, candidate id;
  - `sprk_source` option **Engine = 5**.

  Update the data-model doc.
- **FR/NFR**: FR-14.
- **Files**: create `scripts/rules/Deploy-RulesEventSchema.ps1`; modify `docs/data-model/sprk_event-related-tables.md`.
- **Reference**: `scripts/Add-*Column.ps1`, `scripts/Deploy-NotificationOutboxEntity.ps1`; the `dataverse-create-schema` skill; `scripts/Check-SprkEventTodoFieldDeps.ps1` and `Check-SprkEventFormViewDeps.ps1` (run them to confirm no form or view breaks).
- **Constraints**:
  - Additive only.
  - Never reuse `sprk_source` = 4, which is onboarding's Migration value. If 4 is not yet defined, do not define it either: leave it to onboarding.
  - The script takes the environment URL as a parameter and has a `-WhatIf` mode.
- **Knowledge**: `.claude/skills/dataverse-create-schema/`; `docs/data-model/`; `notes/block-id-and-field-writes.md`.
- **Steps** (prescriptive): write the script with `-WhatIf`; review the column list against design §5.2 and 010; update the doc; run the dependency check scripts in read-only mode if they support it.
- **Escalate if**:
  - Engine = 5 collides with an existing value;
  - 010 has not decided the block id.
- **§11** (Dataverse columns):
  - **Existing**: the `sprk_event` columns. None carry rule provenance (discovery schema gaps).
  - **Extension**: yes, `sprk_event` is extended. No new table.
  - **Cost of doing nothing**: outcomes cannot be stamped (FR-14, NFR-07).
- **Outputs**: the script and the doc update.
- **Acceptance**:
  1. `-WhatIf` lists every column above with its type, and lists the `sprk_intentkey` alternate key.
  2. The script is idempotent: the second run reports no changes. Prove this against a scratch environment only with owner OK, otherwise by a code review of the existence checks.
  3. `sprk_source` adds only value 5.
  4. The doc lists every new column.
  5. No live environment is changed by this task.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W02c; parallel-safe true. **Deps**: 010.

## 301 — `sprk_eventtype_ref` codes, completion outcomes and catalog sync

- **Goal**:
  - **Schema script**: add Task-type granularity and the completion-outcome set to `sprk_eventtype_ref`.
  - **Sync service**: a BFF service that upserts `sprk_eventtype_ref` rows from a release's catalog on import. It is keyed by code and never by label (§6.7), so labels can be edited without breaking identity.
- **FR/NFR**: FR-06, FR-15.
- **Files**:
  - create `scripts/rules/Deploy-RulesEventTypeSchema.ps1`;
  - create `Services/Rules/Catalog/EventTypeCatalogSync.cs` and `Infrastructure/DI/RulesModule.Catalog.cs` (fill the 210 stub);
  - create tests in `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Catalog/`;
  - modify `docs/data-model/sprk_event-related-tables.md` (the eventtype_ref section).
- **Reference**: `sprk_eventtypecode` usage (Grep); 210 importer (it calls the sync after import through an `IReleaseImportedHandler` hook that 210 declares, or as a direct call if 210 did not declare one: check first).
- **Constraints**:
  - BFF-COMMON.
  - Codes are immutable once created. The sync updates labels and outcomes but never codes, and it never deletes (it deactivates).
- **Steps** (directional): schema script; sync service; wiring through the 210 hook; tests.
- **Escalate if**: 210 exposes no post-import hook. Do not edit `RulesModule.Store.cs`; ask.
- **Placement**: BFF. The sync writes Dataverse at import time.
- **§11**:
  - **Existing**: `sprk_eventtype_ref`, maintained by hand.
  - **Extension**: yes, extended with columns plus a sync.
  - **Cost of doing nothing**: catalog codes and the Task types in Dataverse drift apart (FR-06).
- **Outputs**: the script, the service, tests, the doc.
- **Acceptance**:
  1. Syncing a catalog creates the missing codes and updates the changed labels and outcomes.
  2. Removing a code deactivates its row and never deletes it.
  3. A label change keeps the code and row id.
  4. Re-syncing is a no-op.
  5. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W08a; parallel-safe true. **Deps**: 102, 210, 300.

## 302 — Policy-store extensions: Docketing domain, Official scope, release columns, reader isolation

- **Goal**: Implement the 009 agreements:
  - add `RuleDomain.Docketing = 100000002` to **both** `Services/Signals/RuleDomain.cs` and the control-plane `PolicyRuleDomains.cs`, keeping them in step (#2300);
  - add the `sprk_ruleset` Official scope, and the release id, version label and content hash columns;
  - add the docketing `RuleType` options;
  - prove **reader isolation**: Signals and Billing readers never load Docketing rows.
- **FR/NFR**: FR-13, FR-15.
- **Files**:
  - create `scripts/rules/Deploy-RulesPolicyStoreSchema.ps1`, modelled on `scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1`;
  - modify `Services/Signals/RuleDomain.cs`;
  - modify `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs`;
  - modify `Services/Signals/PolicyScopeResolver.cs` and each Signals or Billing reader found by 009 (domain filter only);
  - modify `docs/data-model/sprk_ruleset.md`;
  - create tests in `tests/unit/Sprk.Bff.Api.Tests/Services/Signals/ReaderIsolationTests.cs` and a parity test asserting that the two RuleDomain lists match.
- **Reference**: `notes/policy-store-fit.md` (009); the ebilling schema script.
- **Constraints**:
  - BFF-COMMON.
  - `Services/Signals/**` is shared with spaarke-ontology-platform-r1: run `/conflict-check`, and do not merge before the ontology sign-off (U-06).
  - Reader changes are filter-only. The isolation test includes a **seeding proof**: with the filter removed it fails, which shows that it tests something.
- **Knowledge**: ADR tension rows 3 (D-27/D-63) and 5 (policy store, Path C).
- **Steps**:
  1. (prescriptive) Confirm the sign-off is recorded in 009.
  2. (prescriptive) Add the domain to both lists, with the parity test.
  3. (directional) Write the schema script.
  4. (directional) Add the reader filters, each with its isolation test and seeding proof.
  5. (directional) Update the doc.
- **Escalate if**:
  - there is no sign-off;
  - a reader needs more than a filter;
  - `/conflict-check` reports overlap with ontology work.
- **§11**:
  - **Existing**: the policy store, the domains and the scopes.
  - **Extension**: yes, by a domain, a scope and columns. No new store (tension row 5, Path C).
  - **Cost of doing nothing**: there is no place for the Official release, and Docketing rows would leak into Signals and Billing.
- **Outputs**: the script, the code edits, the tests, the doc.
- **Acceptance**:
  1. Both lists define Docketing = 100000002, and the parity test passes.
  2. Removing it from one list fails the parity test (seeding proof recorded).
  3. Each Signals and Billing reader returns no Docketing rows when they are seeded.
  4. Each isolation test fails when its filter is removed (seeding proof recorded).
  5. The schema script's `-WhatIf` lists the scope option and the three columns.
  6. The existing Signals and Billing tests still pass.
  7. BFF-COMMON verify passes.
- **Tier**: opus/high (cross-domain coupling and isolation). **Rigor**: FULL. **Group**: W03b; parallel-safe true. **Deps**: 009; ontology sign-off.

## 303 — `sprk_rulesimulation` and docketing settings rows

- **Goal**: Write the schema script for the new `sprk_rulesimulation` table, which holds impact preview and simulation runs: run id, kind, release from/to, settings version, status, counts, a report file reference, created by. Define the docketing settings as Docketing-domain policy rows, per the 009 note, covering the FR-26 controls, gate overrides, horizon, reminder defaults and kill switches.
- **FR/NFR**: FR-15, FR-24, FR-26.
- **Files**: create `scripts/rules/Deploy-RulesSimulationTable.ps1`, `docs/data-model/sprk_rulesimulation.md` and `content/docketing/settings/default-settings.json`. 418 seeds the settings rows from that file.
- **Reference**: `Deploy-NotificationOutboxEntity.ps1` (new table); the `docs-data-model` skill.
- **Constraints**:
  - Additive.
  - The table has user-owned rows with org-level read only for administrators. The security role change is part of 700's deploy and is listed here.
- **Steps** (prescriptive): script with `-WhatIf`; data-model doc; default settings file.
- **Escalate if**: 009 put settings somewhere other than the policy store.
- **§11** (new table):
  - **Existing**: `sprk_processingjob` (job tracking).
  - **Extension**: it holds job status, not reports with before and after counts per release. Extending it would overload a shared table.
  - **Cost of doing nothing**: the impact preview and simulate results have nowhere to live (FR-24).
- **Outputs**: the script, the doc, the settings file.
- **Acceptance**:
  1. `-WhatIf` lists the table and columns.
  2. The doc covers every column and its security.
  3. The settings file validates against a schema in `content/docketing/schema/settings.schema.json` (created here).
  4. No live change is made.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W03b; parallel-safe true. **Deps**: 009; ontology sign-off.

## 304 — Provisioning seeders include Docketing

- **Goal**: Make the control-plane app-config seed include the Docketing domain and the default docketing settings, so that a newly provisioned customer environment gets them.
- **FR/NFR**: FR-15.
- **Files**: modify `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/*` (the seed handler that consumes `PolicyRuleDomains`) and its tests.
- **Reference**: the existing seeds for Ontology and Billing in the same folder.
- **Constraints**: there is no live provisioning run. Coordinate with customer-provisioning-orchestration-r1 through `/conflict-check`.
- **Steps** (directional): add the seed entries and tests.
- **Escalate if**: the seed handler is owned by an active provisioning task.
- **§11**: extends the existing seed; it adds no new surface.
- **Outputs**: the code and tests.
- **Acceptance**:
  1. The seed tests show the Docketing domain and default settings are seeded.
  2. Seeding twice is idempotent.
  3. The control-plane tests pass.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W04c; parallel-safe true. **Deps**: 302.

## 305 — Engine write invariants on `sprk_event`

- **Goal**: Extend the server-side `sprk_event` write path with the engine invariants:
  - the stamp columns (rule key, version, release, hash, run id, `sprk_source` = Engine) are writable only by the engine path;
  - engine-created Tasks keep their stamps when users edit other fields;
  - the **D-27/D-63 Path A** exception: the engine may set `sprk_finalduedate` through its route, while the existing user route still refuses (its test stays green);
  - manual-value protection hooks for 404.
- **FR/NFR**: FR-14.
- **Files**:
  - modify the events write path: `Api/Events/EventDueAssigneeWrite.cs` and the `Services/Events/` write owner (identify it from `DATAVERSE-WRITE-PATH-ARCHITECTURE.md`);
  - create `Services/Rules/Execution/EngineEventWriter.cs` (the engine route);
  - create tests in `tests/unit/Sprk.Bff.Api.Tests/Services/Events/EngineInvariantTests.cs`.
- **Reference**: `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`; `CoreAncestorResolver.cs`; ADR tension row 3.
- **Constraints**:
  - BFF-COMMON.
  - One owner per invariant (ADR-002). Security fails closed.
  - The write path is shared with unified-access-control-r2 and field-mapping-server-write-path-r1: run `/conflict-check`.
  - Do not weaken the existing user-route refusal of `sprk_finalduedate`.
- **Steps**:
  1. (directional) Locate the owner of each invariant.
  2. (prescriptive) Add a stamp guard and its tests, including a seeding proof.
  3. (prescriptive) Add the engine route for the final due date, keeping the user-route refusal test.
  4. (directional) Add the manual-value hook interface for 404.
- **Escalate if**:
  - an invariant has two owners today;
  - the Path A text in the spec ADR Tensions is not agreed in 009.
- **Placement**: BFF write path (ADR-002 Path B context; this is not bulk).
- **§11**:
  - **Existing**: the events write path.
  - **Extension**: yes, extended with guards. One new writer class gives the engine route a single owner.
  - **Cost of doing nothing**: users could overwrite stamps, and the engine could not set the final due date (FR-14).
- **Outputs**: the guards, the engine writer, tests.
- **Acceptance**:
  1. A user-route update that changes `sprk_rulekey` is rejected.
  2. An engine-route write sets the stamps.
  3. A user-route update of `sprk_finalduedate` is still refused, and the existing test is green.
  4. An engine-route update of `sprk_finalduedate` succeeds.
  5. Each guard test fails when its guard is removed (seeding proof recorded).
  6. BFF-COMMON verify passes.
- **Tier**: opus/high (invariants; security fails closed). **Rigor**: FULL. **Group**: W03b; parallel-safe true. **Deps**: 300.

## 306 — Reminder override, snooze and delivery-log table

- **Goal**: Per FR-22, reminders are computed rather than stored. Rows exist only for overrides, snoozes and the delivery log. Create the table that M8 (016) chose, elastic or standard, keyed by (task, offset, due date). It holds the override kind (override, snooze or suppress), the snooze-until date, delivered-at, the delivery job id and the channel. This fills a schema gap that FR-15 does not list.
- **FR/NFR**: FR-22.
- **Files**: create `scripts/rules/Deploy-RulesReminderTable.ps1` and `docs/data-model/sprk_docketreminder.md`.
- **Reference**: the 016 M8 result; `Deploy-NotificationOutboxEntity.ps1`; `Services/Notifications/OutboxService.cs` (delivery is via the outbox, not this table).
- **Constraints**:
  - Additive.
  - Elastic or standard per M8.
  - A unique key on (task, offset, due date) makes delivery idempotent.
- **Steps** (prescriptive): script with `-WhatIf`; doc.
- **Escalate if**: M8 is inconclusive.
- **§11** (new table):
  - **Existing**: the notification outbox. It holds deliveries, not per-task reminder overrides.
  - **Extension**: adding override state to the outbox would mix concerns and break its retention.
  - **Cost of doing nothing**: overrides and snoozes have no home, and duplicate-send protection fails (FR-22).
- **Outputs**: the script and doc.
- **Acceptance**:
  1. `-WhatIf` lists the table and its alternate key.
  2. The doc records the M8 choice with its numbers.
  3. No live change is made.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: gated (after 016); parallel-safe true. **Deps**: 016.

---

## Workstream D: execution in the BFF (400–420)

Every D task uses **BFF-COMMON** and runs at rigor **FULL**.

**Placement** (it applies to all D tasks; restate it in each task's notes): the BFF, per design §16.3. Execution needs the Dataverse write path, OBO and app identities, the ADR-004 and ADR-036 job infrastructure, and the U-01 seams (`IActionSeam`, `IEventsCapability`, `DecisionCommitService`), all of which live in the BFF. The pure logic stays in `Spaarke.Rules`. The docket-build host is per D-DK-19 (017).

**DI**: each task fills its own `RulesModule.{Area}.cs` stub from 210. Tasks that come before 210 add no registration and name the task that registers them.

## 400 — Fact resolver (IP read-model adapter and fixture reader)

- **Goal**: Implement `IFactResolver`. It returns the engine facts for a right, an Action and a family in contract 1.2.0 shape, through two implementations:
  - an IP read-model adapter over the IP module's facts service, in-process behind the seam that IP 061 exposes for `GET /api/ip/rights/{id}/facts`;
  - a fixture reader over `content/docketing/golden/facts/`, for tests and for environments without the IP module.

  Facts are snapshotted per evaluation. Null semantics follow the contract, and unknown nulls are reported, never defaulted.
- **FR/NFR**: FR-03, FR-18.
- **Files**: create `src/server/api/Sprk.Bff.Api/Services/Rules/Facts/*.cs` (IFactResolver, IpFactResolver, FixtureFactResolver, FactSnapshot) and tests in `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Facts/`. There is no DI registration here; 401 registers the resolver in `RulesModule.Evaluation.cs`.
- **Reference**: IP contract §2–§8 (W1); `notes/ip-contract-alignment.md`; `Services/Ai/PublicContracts/` (seam style).
- **Constraints**:
  - BFF-COMMON.
  - Transport follows IP OQ-1. Until it is decided, code against an interface and keep the IP adapter behind a feature flag (ADR-018) that defaults to the fixture reader.
  - Facts are read with the caller's identity, so the IP module's record security applies (ADR-003).
- **Steps** (directional): the interface; the fixture reader; the IP adapter behind the flag; tests.
- **Escalate if**:
  - IP 061 ships a shape other than 1.2.0;
  - OQ-1 picks HTTP self-calls (a placement question).
- **§11**:
  - **Existing**: IP 061 owns the facts read.
  - **Extension**: yes, the engine consumes it and does not re-implement it. The adapter is the only new piece.
  - **Cost of doing nothing**: the evaluator has no input (FR-03).
- **Outputs**: the resolver and tests.
- **Acceptance**:
  1. The fixture reader returns each 011 fixture as a snapshot.
  2. A null field that the contract marks unknown is reported as unknown, not as a default.
  3. With the flag off, the IP adapter is never called (test).
  4. A facts request for a right the caller cannot read returns "not found" and leaks nothing, which is a security test with a fake IP service that denies the caller.
  5. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W05b; parallel-safe true. **Deps**: 011, 107; live adapter after IP 061.

## 401 — Evaluation job and run record

- **Goal**: Implement the `rules.evaluate` `IJobHandler`. For a source Action it:
  1. loads the facts (400) and the compiled index (210);
  2. evaluates;
  3. writes a run record (run id, release, settings version, plan hash, status) as an `sprk_processingjob` row of kind RulesEvaluation (ADR-017);
  4. hands the plan to the executor (402) through an interface whose null implementation records "not executed".
- **FR/NFR**: FR-17.
- **Files**: create `Services/Rules/Evaluation/*.cs` (EvaluateActionJobHandler, RunRecorder, IPlanExecutor and NullPlanExecutor); modify `Infrastructure/DI/RulesModule.Evaluation.cs`; create tests.
- **Reference**: `Services/Communication/CommunicationPostSendJobHandler.cs:83`; `Services/Jobs/IJobHandler.cs`; `Services/Jobs/ServiceBusJobProcessor.cs`.
- **Constraints**:
  - BFF-COMMON.
  - Job payloads carry ids only.
  - A retry of the same job reuses its run id; it never creates a second run.
- **Steps** (directional): handler; run recorder; null executor; registration; tests.
- **Escalate if**: `sprk_processingjob` lacks a field that the run record needs.
- **§11**:
  - **Existing**: `IJobHandler` and `sprk_processingjob`. Both are reused.
  - **Extension**: a new handler type is required by the job contract. No new table.
  - **Cost of doing nothing**: Actions are never evaluated (FR-17).
- **Outputs**: the handler, the recorder, tests.
- **Acceptance**:
  1. A job for a fixture Action produces a run record with the plan hash and status Completed.
  2. A retry produces no second run record.
  3. Missing facts produce status CompletedWithDiagnostics, with the diagnostics stored, and no exception.
  4. The payload contains no fact values (test that inspects the serialized payload).
  5. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W08a; parallel-safe true. **Deps**: 106, 210, 400.

## 402 — Executor core: intent loop, atomic claims, gates, partial state, compensation

- **Goal**: Replace the null executor. For each intent in a plan, the executor:
  - takes an **atomic claim** by creating with the `sprk_intentkey` alternate key from 300. A duplicate claim is a no-op, not an error, and there is no `IIdempotencyService`.
  - applies the gate:
    - Auto executes;
    - Confirm creates a confirmation through `IActionSeam` (ADR-041);
    - Draft creates a draft;
    - Manual creates a review item.
  - dispatches to the outcome handlers (403, 404, 405, 406, 407) through a closed handler registry (ADR-039).
  - records partial state on the run;
  - compensates what it can when a later intent fails;
  - resumes from the claims on retry.
- **FR/NFR**: FR-17, NFR-06.
- **Files**: create `Services/Rules/Execution/Core/*.cs` (PlanExecutor, IntentClaim, GatePolicy, IOutcomeHandler, OutcomeHandlerRegistry, PartialState, Compensation); modify `RulesModule.Executor.cs`; create tests.
- **Reference**: `Services/Ai/PublicContracts/IActionSeam.cs` and `ActionSeam.cs`; `Services/Events/EventsCapability`; ADR-041; `Services/Signals/DecisionCommitService.cs` (U-01; for the decision intents that 410 adds).
- **Constraints**:
  - BFF-COMMON.
  - The handler registry is closed: an unknown intent kind fails the run.
  - Gates come from the rule, overridden by the settings snapshot, never raised by the caller.
  - Every write goes through the engine route (305).
- **Steps** (directional):
  1. The claim, with a concurrency test of two parallel executors on the same plan.
  2. The gate policy.
  3. The registry.
  4. Partial state.
  5. Compensation.
  6. Retry and resume.
- **Escalate if**:
  - the alternate-key claim is not atomic under Dataverse concurrency, which the M3 or onboarding results would show;
  - `IActionSeam` cannot express a Draft.
- **§11**:
  - **Existing**: `IActionSeam` and `IEventsCapability`, reused for writes; `IIdempotencyService`, rejected because its cache is not atomic with the write.
  - **Extension**: the executor composes the existing seams. Only the loop, the claim and the registry are new.
  - **Cost of doing nothing**: plans cannot be applied safely, so duplicates appear on retry (NFR-06).
- **Outputs**: the executor and tests.
- **Acceptance**:
  1. Two executors running the same plan concurrently create each Task exactly once (count check).
  2. A retry after a failure in the middle of a plan completes the remaining intents and creates no duplicates.
  3. A Confirm-gated intent creates a confirmation and no Task until confirmed.
  4. A Manual-gated intent creates a review item only.
  5. A settings override can lower a gate from Auto to Confirm, but a caller cannot raise it from Confirm to Auto (negative).
  6. An unknown intent kind fails the run with a diagnostic.
  7. Partial state lists the completed and pending intents.
  8. The claim guard's seeding proof is recorded: with the claim removed, the duplicate test fails.
  9. BFF-COMMON verify passes.
- **Tier**: opus/high (concurrency and safety). **Group**: W09; parallel-safe true. **Deps**: 401.

## 403 — Event outcomes, task blocks, completion Actions, undo

- **Goal**: Implement the outcome handlers for CreateTask and CloseTask through the engine route (305). They cover:
  - task blocks, through the 010 block decision, and closure groups: closing one Task of a `firstCompletes` group closes its siblings;
  - completion Actions: recording a Task-type outcome enqueues `rules.evaluate` for the completion Action;
  - **undo**, which cancels what a completion created.

  This task registers `EngineEventWriter` (from 305) and the handlers.
- **FR/NFR**: FR-05, FR-07, FR-18; NFR-07.
- **Files**: create `Services/Rules/Execution/Outcomes/Events/*.cs`; modify `RulesModule.EventOutcomes.cs`; create tests.
- **Reference**: 305 writer; `Api/Events/EventDueAssigneeWrite.cs`; design §8.1, §8.7.
- **Constraints**:
  - BFF-COMMON.
  - Every created Task carries all the stamps.
  - Closures record the outcome code from the catalog.
  - Undo is limited to engine-created items that have not been touched since.
- **Steps** (directional): create; close; block and closure; completion; undo; tests.
- **Escalate if**: undo would remove a Task a user has since edited. In that case refuse and report; never force it.
- **§11**:
  - **Existing**: `IEventsCapability` and `EventDueAssigneeWrite`.
  - **Extension**: the handlers call them. The handlers are new because the outcome semantics (blocks, closure groups) do not exist yet.
  - **Cost of doing nothing**: no Tasks are created or closed (FR-05, FR-18).
- **Outputs**: the handlers and tests.
- **Acceptance**:
  1. A non-final rejection plan creates its block, with every stamp and the same block id.
  2. Closing one member of a `firstCompletes` group closes its siblings with outcome `ClosedByGroup`.
  3. An `each` group leaves its siblings open.
  4. Completing a renewal enqueues a completion evaluation exactly once.
  5. Undo cancels the next renewal created by the completion.
  6. Undo refuses when that renewal has been edited.
  7. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: W10a; parallel-safe true. **Deps**: 300, 305, 402.

## 404 — `UpdateField` allow-list, trust order and held changes

- **Goal**: Implement the UpdateField handler with:
  - the allow-list and trust order from 010 and the owner (U-05). Manual values win: if a field's current value was set manually, the engine never overwrites it silently and writes a **held change** instead;
  - held changes stored as `sprk_event` Tasks of catalog type `HeldFieldChange`, assigned to the responsible user, carrying the proposed value and its derivation. Accepting one applies the change through the same handler, with a recorded override.
- **FR/NFR**: FR-17, FR-18.
- **Files**: create `Services/Rules/Execution/Outcomes/Fields/*.cs`; modify `RulesModule.FieldOutcomes.cs`; create tests.
- **Reference**: `notes/block-id-and-field-writes.md`; `Services/Dataverse/FieldMapping/CreateTimeFieldMapping`; design §14.1.
- **Constraints**:
  - BFF-COMMON.
  - Fields that are not on the allow-list fail closed.
  - "Manual" is decided from the field's provenance (the stamp or the last-writer source), never from the value alone.
- **Steps** (directional): allow-list; provenance check; held change; accept path; tests.
- **Escalate if**:
  - U-05 is unanswered: implement the 010 proposal behind a setting and flag it;
  - provenance cannot be determined for a field.
- **§11**:
  - **Existing**: the field mapping writers.
  - **Extension**: not suitable, because they copy at create time and have no trust order. Held changes reuse `sprk_event`, so there is no new table.
  - **Cost of doing nothing**: silent overwrites (design §14.1).
- **Outputs**: the handler, the held-change flow, tests.
- **Acceptance**:
  1. An allow-listed field with an engine-sourced value is updated.
  2. The same field with a manual value is not updated, and a HeldFieldChange Task exists with the proposed value.
  3. A non-allow-listed field is refused, with a diagnostic.
  4. Accepting a held change applies the value and records the override.
  5. The seeding proof is recorded: with the trust check removed, the manual-value test fails.
  6. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: W10a; parallel-safe true. **Deps**: 010, 402.

## 405 — IP integration: gateway, renewal raises, renewal and stage writes

- **Goal**: Integrate with the IP module through its seams:
  - consume `IIpRulesEngineGateway` (IP 062);
  - raise renewals through the W3 seam (`POST /api/ip/engine/renewals`, IP 063), in process through the gateway, with the contract 1.2.0 renewal instruction;
  - write IP stage changes through W2;
  - handle `IpRenewalCompletion` with idempotency `{renewalId}:{outcomeKind}`, which feeds completion Actions (403).
- **FR/NFR**: FR-04, FR-07, FR-18.
- **Files**: create `Services/Rules/Execution/Outcomes/Ip/*.cs`; modify `RulesModule.IpIntegration.cs`; create tests.
- **Reference**: IP contract §2–§8 (W2, W3, W4); IP 062 and 063 code once merged.
- **Constraints**:
  - BFF-COMMON.
  - The engine's caller identity toward IP follows **OQ-2**. This is security: do not invent an identity; escalate.
  - Monitor-only rights (OQ-6) get no writes.
  - Undo state follows OQ-8.
- **Steps**:
  1. (prescriptive) Confirm that IP 062 and 063 are on master and OQ-1, OQ-2 and OQ-3 are answered; if not, stop: blocked.
  2. (directional) Gateway adapter; renewal raise; stage write; completion intake; tests.
- **Escalate if**:
  - any of the IP gates above is not met;
  - OQ-2 is unresolved (🔔: auth);
  - the contract version differs.
- **§11**:
  - **Existing**: the IP module's gateway, which it owns.
  - **Extension**: yes, the engine consumes it. Only an adapter and handlers are new.
  - **Cost of doing nothing**: renewals and stage changes never reach the IP record (FR-04, FR-18).
- **Outputs**: the handlers and tests.
- **Acceptance**:
  1. A RaiseRenewal intent calls the gateway once with the 1.2.0 instruction.
  2. A retry does not raise twice.
  3. Receiving `IpRenewalCompletion` twice with the same `{renewalId}:{outcomeKind}` triggers one completion evaluation.
  4. A monitor-only right receives no writes.
  5. A gateway call made without the agreed engine identity is rejected, which is a negative test with a fake gateway.
  6. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: gated; parallel-safe true. **Deps**: 109, 403; IP 062, 063; OQ-1, OQ-2, OQ-3.

## 406 — `CreateFamilyMembers` and `CreateRecord` through the IP family wizard

- **Goal**: Implement family creation, for example a 20-country PCT national phase:
  - call `IpFamilyWizardService.PreviewAsync` and then `CommitAsync` (IP 036/037), using the purpose key (IP 034, U-08) so the right field-mapping profile copies parent fields to the children;
  - evaluate the new members' Tasks in the same previewed change set.

  The result is one preview, one commit and no duplicates on retry: each member is claimed by its member key.
- **FR/NFR**: FR-18.
- **Files**: create `Services/Rules/Execution/Outcomes/Family/*.cs`; modify `RulesModule.Family.cs`; create tests.
- **Reference**: IP 034, 036 and 037 code; design §8.6; `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`.
- **Constraints**:
  - BFF-COMMON.
  - Do not re-implement field copying: use the IP wizard and the Field Mapping Framework only.
  - The change set previews before commit, every time.
- **Steps**:
  1. (prescriptive) Confirm IP 034, 036 and 037 are merged; if not, stop: blocked.
  2. (directional) Preview mapping; commit; member claims; member Task evaluation; tests.
- **Escalate if**:
  - the IP wizard cannot accept engine-originated requests;
  - the ownership split with IP 043/064 is unclear (see 410).
- **§11**:
  - **Existing**: the IP family wizard.
  - **Extension**: yes, the engine calls it. The adapter is the only new piece.
  - **Cost of doing nothing**: the PCT national phase cannot be automated (FR-18; README graduation criterion).
- **Outputs**: the handler and tests.
- **Acceptance**:
  1. A 20-member fixture yields one preview with 20 rights and their Tasks.
  2. Commit creates exactly 20 rights.
  3. A retry after commit creates none.
  4. A failure at member 11 followed by a retry ends with 20 rights.
  5. The purpose key is passed to the wizard.
  6. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: gated; parallel-safe true. **Deps**: 405; IP 034, 036, 037.

## 407 — `Notify` and `Email`-draft outcomes

- **Goal**: Implement two handlers:
  - Notify, through the notification outbox (`Services/Notifications/OutboxService.cs`, ADR-047);
  - EmailDraft, which creates an email draft for a person to review and send through the existing Communication draft capability. R1 never sends external email.
- **FR/NFR**: FR-18.
- **Files**: create `Services/Rules/Execution/Outcomes/Notify/*.cs`; modify `RulesModule.NotifyOutcomes.cs`; create tests.
- **Reference**: `OutboxService.cs`; the Communication engine's draft creation (Grep `CreateDraft` in `Services/Communication/`).
- **Constraints**:
  - BFF-COMMON.
  - Drafts only. Recipients resolve from roles on the record.
  - No template text in logs.
- **Steps** (directional): Notify; EmailDraft; tests.
- **Escalate if**: no draft-only capability exists. Do not send.
- **§11**:
  - **Existing**: the outbox and the communication drafts, both reused.
  - **Extension**: yes, through thin handlers.
  - **Cost of doing nothing**: Notice rules have no effect (FR-18).
- **Outputs**: the handlers and tests.
- **Acceptance**:
  1. A Notify intent creates one outbox item.
  2. A retry creates no second item.
  3. An EmailDraft intent creates a draft and sends nothing (the test asserts that send was never called).
  4. An unresolved recipient role produces a diagnostic and no draft.
  5. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W10a; parallel-safe true. **Deps**: 402.

## 408 — Interactive preview and commit endpoints

- **Goal**: Add the in-request path (design §8.5). It has two endpoints, both under 1 s p95 (NFR-02):
  - `POST /api/rules/actions/{actionId}/preview` evaluates synchronously and returns the plan with explanations;
  - `POST /api/rules/actions/{actionId}/commit` executes the previewed plan, keyed by its plan hash, so a stale preview is refused with 409.
- **FR/NFR**: FR-16, NFR-02.
- **Files**: create `Services/Rules/Interactive/*.cs` and `Api/Rules/RulesInteractiveEndpoints.cs`; modify `RulesModule.Interactive.cs`; create tests and `tests/integration/auth/Rules/InteractiveAuthTests.cs`.
- **Reference**: `Api/Events/EventDueAssigneeWrite.cs` (an existing sprk_event endpoint); `Api/Mcp/LegalOperations/Tasks/CreateTaskTool.cs` (task creation semantics).
- **Constraints**:
  - BFF-COMMON.
  - The caller must have write access to the source Action's record (ADR-003). The check fails closed.
  - The write identity follows **U-04**. Until 017 and 018 decide, use the calling user (OBO) and record the choice in the task notes.
- **Steps** (directional): preview; commit with the hash check; authorization; tests; a local latency smoke test.
- **Escalate if**:
  - U-04 forces the application user;
  - local p95 is far above 1 s.
- **§11**:
  - **Existing**: `EventDueAssigneeWrite`, a single-field write.
  - **Extension**: it cannot evaluate rules. New endpoints are needed for preview and commit.
  - **Cost of doing nothing**: users wait on a background job (FR-16).
- **Outputs**: the endpoints, the service, tests.
- **Acceptance**:
  1. Preview returns the plan with an explanation for each intent.
  2. Commit with the matching hash executes it.
  3. Commit with a stale hash returns 409 ProblemDetails.
  4. A caller without write access gets 403.
  5. An anonymous caller gets 401.
  6. A cross-tenant Action id returns 404 (tenant isolation).
  7. A double commit creates nothing new.
  8. BFF-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Group**: W11a; parallel-safe true. **Deps**: 400, 403.

## 409 — Closure endpoints: quick, bulk quick, confirm

- **Goal**: Add three closure endpoints:
  - `POST /api/rules/tasks/{id}/close` (quick close, with an outcome code);
  - `POST /api/rules/tasks/close-bulk` (up to N tasks, each authorised separately, returning a per-item result);
  - `POST /api/rules/tasks/{id}/confirm`, which confirms a Confirm-gated intent.

  Closing records the outcome and triggers the completion Actions (403).
- **FR/NFR**: FR-19, FR-23.
- **Files**: create `Services/Rules/Closures/*.cs` and `Api/Rules/RulesClosureEndpoints.cs`; modify `RulesModule.Closures.cs`; create tests and `tests/integration/auth/Rules/ClosureAuthTests.cs`.
- **Reference**: 403 handlers; ADR-041 (confirmation).
- **Constraints**:
  - BFF-COMMON.
  - Bulk is capped by a setting (default 200).
  - Each item is authorised and reported individually, with no all-or-nothing behaviour.
  - Outcome codes must be valid for the Task type.
- **Steps** (directional): quick; bulk; confirm; tests.
- **Escalate if**: a Task type has no outcome set in the catalog.
- **§11**:
  - **Existing**: generic `sprk_event` status updates.
  - **Extension**: they lack outcome codes and completion Actions, so the endpoints are new.
  - **Cost of doing nothing**: closing a Task cannot drive the next steps (FR-19).
- **Outputs**: the endpoints and tests.
- **Acceptance**:
  1. A quick close with a valid outcome closes the Task and enqueues its completion.
  2. An invalid outcome code returns 400.
  3. A bulk close of 3 items, one unauthorised, returns 2 succeeded and 1 forbidden.
  4. A bulk request over the cap returns 400.
  5. Confirm creates the confirmed Task.
  6. Anonymous requests get 401.
  7. BFF-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Group**: W11b; parallel-safe true. **Deps**: 401, 403.

## 410 — Decision closures on the Decide lane

- **Goal**: Add two decision flows as Decide-lane decisions (U-01):
  - **PCT national phase**: choose the countries, which yields CreateFamilyMembers through 406;
  - **pay or abandon** a maintenance fee or renewal: pay closes the Task and raises the renewal through 405; abandon closes the Task and writes the IP stage.

  Each decision is registered in `DecisionActionCatalog` and committed through `DecisionCommitService`, with engine follow-ups in `DecisionCommitFollowUps`. Each decision is recorded in the Decision Record (`DecisionRecordWriter`, append-only, ADR-040).
- **FR/NFR**: FR-19, FR-23.
- **Files**:
  - create `Services/Rules/Decisions/*.cs`;
  - modify `Services/Signals/Actions/DecisionActionCatalog.cs` (add entries) and `Services/Signals/DecisionCommitFollowUps.cs` (add engine follow-ups);
  - modify `RulesModule.Decisions.cs`;
  - create tests.
- **Reference**: `DecisionCommitService.cs:527`; `DecisionCapability.Commit.cs`; `DecisionRecordWriter.cs`; ADR-039 (closed catalogs).
- **Constraints**:
  - BFF-COMMON.
  - **Ownership**: IP tasks 036, 037, 043 and 064 also define family and decision flows. Before coding, agree the split with the IP module session and record it in the task notes. The proposed split: IP owns the wizard UI and record creation; the engine owns the decision definition, the Task closures and the follow-up evaluation.
  - `Services/Signals/**` is shared with ontology-platform-r1: run `/conflict-check`.
- **Steps**:
  1. (prescriptive) Agree the ownership split; stop if it is not agreed.
  2. (prescriptive) Confirm IP 064 is merged.
  3. (directional) Add the catalog entries; follow-ups; the Decision Record entries; tests.
- **Escalate if**:
  - there is no ownership agreement;
  - IP 064 is not merged;
  - the catalog change conflicts with ontology work.
- **§11**:
  - **Existing**: the Decide lane, reused through its existing extension points.
  - **Extension**: yes, by catalog entries and follow-ups. No new commit path.
  - **Cost of doing nothing**: there is no guided decision for the PCT national phase or for pay or abandon (FR-19; graduation criterion).
- **Outputs**: the decision definitions and follow-ups, tests.
- **Acceptance**:
  1. Committing a PCT national-phase decision with 3 countries invokes the 406 handler once with 3 members.
  2. "Pay" closes the fee Task and raises the renewal.
  3. "Abandon" closes the Task with outcome `Abandoned` and writes the stage.
  4. Each commit appends one Decision Record entry, and a retry appends none.
  5. An unknown decision code is refused by the closed catalog.
  6. The ownership agreement is in the task notes.
  7. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: gated; parallel-safe true. **Deps**: 405, 406, 409; IP 064.

## 411 — Miss sweep

- **Goal**: Add an `IScheduledJob` that runs per office time zone just after office-local midnight (NFR-05). It finds open Tasks whose rolled due date has passed, marks them missed (status plus outcome), and notifies the responsible person and the docketing owner through the outbox. It is idempotent per (task, due date).
- **FR/NFR**: FR-21, NFR-05.
- **Files**: create `Services/Rules/Sweeps/Miss/*.cs`; modify `RulesModule.MissSweep.cs`; create tests.
- **Reference**: `Services/Access/SecureRootInheritanceJob.cs:59`; `Infrastructure/Scheduling/RedisScheduledJobLease.cs`; `src/server/shared/Spaarke.Scheduling/ScheduledJobRegistration.cs`.
- **Constraints**:
  - BFF-COMMON.
  - Queries are paged and use the M6 query shape.
  - A held lease prevents double runs.
  - Time comes from an injected clock.
- **Steps** (directional): schedule per zone; query; mark; notify; tests with a fake clock.
- **Escalate if**: the M6 query plan exceeds its budget.
- **§11**:
  - **Existing**: the `IScheduledJob` infrastructure, which is reused.
  - **Extension**: yes, a new job type.
  - **Cost of doing nothing**: missed deadlines go unnoticed (FR-21).
- **Outputs**: the job and tests.
- **Acceptance**:
  1. With the fake clock at 00:05 office-local, a Task due the previous day is marked missed and notified.
  2. A Task due today is not marked.
  3. A Task in another time zone that has not yet passed is not marked.
  4. Running twice does not notify twice.
  5. Two instances with one lease give a single run.
  6. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W11b; parallel-safe true. **Deps**: 403.

## 412 — Reminder dispatch sweep

- **Goal**: Add an `IScheduledJob` that computes due reminders from the open Tasks in the horizon. Templates resolve rule → profile → Task override (306). The sweep enqueues ADR-004 delivery jobs keyed (task, offset, due date), applies snoozes and suppressions, and sends low-urgency reminders to the Daily Briefing digest. When a due date moves, the next reminders are recomputed for the new date and no stale ones are sent. Mandatory rules always keep their minimum reminder set.
- **FR/NFR**: FR-22.
- **Files**: create `Services/Rules/Sweeps/Reminder/*.cs` (the sweep and the delivery job handler); modify `RulesModule.ReminderSweep.cs`; create tests.
- **Reference**: 411 sweep; `OutboxService.cs`; the Daily Briefing digest input (Grep `DailyBriefing` in Services); 306 table.
- **Constraints**:
  - BFF-COMMON.
  - Reminders are not materialised as rows, except overrides, snoozes and the delivery log.
  - The delivery key is unique (the 306 alternate key).
  - The minimum set cannot be suppressed by settings (418 enforces this, and 412 checks it as well).
- **Steps** (directional): resolution; computation; dedupe; delivery; digest routing; tests.
- **Escalate if**: the Daily Briefing has no digest input seam.
- **§11**:
  - **Existing**: the outbox, scheduled jobs and the Daily Briefing, all reused.
  - **Extension**: yes. The new pieces are the computation and the delivery handler.
  - **Cost of doing nothing**: no reminders (FR-22).
- **Outputs**: the sweep, the handler, tests.
- **Acceptance**:
  1. A Task due in 10 days with a 7-day reminder produces one delivery on day 3 (fake clock).
  2. After the due date moves by 5 days, the old reminder is not sent and a new one is computed.
  3. A snoozed reminder is delivered at its snooze-until time.
  4. A Mandatory rule's minimum reminder is sent even when a setting tries to suppress it.
  5. A low-urgency reminder goes to the digest, not as an individual notification.
  6. A duplicate run delivers nothing twice.
  7. BFF-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Group**: W11b; parallel-safe true. **Deps**: 306, 402, 418.

## 413 — Recalculation change sets, rollback and anchor-date recalculation

- **Goal**: When an anchor fact changes (for example a corrected mailing date) or a new release is applied, recompute the affected Tasks as a **change set** of before and after values per Task. The change set is applied through the executor, with manual values held (404). It can be **rolled back**, which restores the before-values. Each change set is recorded with a run id, and in the Decision Record when a person approves it.
- **FR/NFR**: FR-04, FR-17, FR-24.
- **Files**: create `Services/Rules/Recalculation/*.cs`; modify `RulesModule.Recalculation.cs`; create tests.
- **Reference**: 402 executor; 404 held changes; design §13.4; IP OQ-8 (undo state).
- **Constraints**:
  - BFF-COMMON.
  - Change sets are stored in `sprk_rulesimulation` (303), with kind Recalculation, and a file for large diffs.
  - Rollback only restores fields that have not been changed since. Anything else becomes a held change.
- **Steps** (directional): change-set model; compute; apply; rollback; tests.
- **Escalate if**:
  - U-15 or OQ-8 leaves the undo semantics unclear;
  - a change set would exceed the size limit.
- **§11**:
  - **Existing**: the `sprk_rulesimulation` table (303) is reused.
  - **Extension**: n/a. This is new behaviour.
  - **Cost of doing nothing**: a corrected date leaves wrong deadlines in place (FR-04).
- **Outputs**: the recalculation service and tests.
- **Acceptance**:
  1. Changing a mailing date fixture moves the dependent due dates in a change set with the before and after values.
  2. Applying it updates the Tasks.
  3. Rolling back restores the before-values.
  4. A Task edited after the apply is not rolled back, and a held change is created instead.
  5. A manual due date is not overwritten.
  6. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: W11b; parallel-safe true. **Deps**: 403, 404.

## 414 — Impact preview job

- **Goal**: Add a job that evaluates a candidate release, or a rule disable, against the tenant's data without writing Tasks. It produces a report of the Tasks that would be created, changed or closed, by rule and by version. The report is stored in `sprk_rulesimulation` with a report file. It runs on the host chosen by D-DK-19 and must take ≤ 15 min over Mid (graduation criterion).
- **FR/NFR**: FR-24.
- **Files**: create `Services/Rules/ImpactPreview/*.cs`; modify `RulesModule.ImpactPreview.cs`; create tests.
- **Reference**: 413 change-set model; the 017 M7 results; design §13.4.
- **Constraints**:
  - BFF-COMMON.
  - Never writes Tasks.
  - Chunked and resumable.
  - Admin-only trigger (through 418's authorization).
- **Steps** (directional): enumerate the rights (paged); evaluate old and new; diff; write the report; resume; tests.
- **Escalate if**:
  - D-DK-19 chose a non-BFF host, in which case this task targets that host and the placement changes;
  - M7 already exceeds 15 min.
- **§11**:
  - **Existing**: 413 change sets, reused for the diff model.
  - **Extension**: yes.
  - **Cost of doing nothing**: release changes are blind (FR-24).
- **Outputs**: the job and tests.
- **Acceptance**:
  1. A preview over the fixture tenant lists the created, changed and closed counts by rule.
  2. No `sprk_event` row is written: the test asserts no writes.
  3. A kill and resume completes with the same report hash.
  4. A non-admin trigger is refused.
  5. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: W12a; parallel-safe true. **Deps**: 017, 303, 413.

## 415 — Docket build I: batch consumer and as-of-cutover evaluation

- **Goal**: Consume `ImportBatchSignalContract` messages from the `onboarding-batch-signals` queue (onboarding 063). For each imported batch of rights and Actions, evaluate the rules **as of the cutover date** to compute the expected docket: open Tasks only, with no history. The work is chunked and resumable, and each run is recorded. This is the first half of the docket build; 416 diffs and applies.
- **FR/NFR**: FR-25, NFR-06.
- **Files**: create `Services/Rules/DocketBuild/Evaluate/*.cs`; modify `RulesModule.DocketBuild.cs`; create tests.
- **Reference**: `src/server/shared/Contracts/ImportBatchSignalContract.cs` (onboarding 063); onboarding 056; design §8.4; the 017 D-DK-19 decision.
- **Constraints**:
  - BFF-COMMON.
  - Expected-docket results are staged, not written to `sprk_event`. Staging goes to the M8-chosen staging store, or to the report file if none is chosen.
  - Throttling budget per U-04 and M5.
- **Steps**:
  1. (prescriptive) Confirm onboarding 056 and 063 are on master and D-DK-19 is recorded; if not, stop.
  2. (directional) Consumer; chunking; as-of evaluation; staging; resume; tests.
- **Escalate if**:
  - the gates above are not met;
  - D-DK-19 chose a separate host.
- **§11**:
  - **Existing**: the onboarding batch signal, reused.
  - **Extension**: the engine adds a consumer, and onboarding 071 waits for it.
  - **Cost of doing nothing**: imports arrive with no docket (FR-25).
- **Outputs**: the consumer, the evaluator, tests.
- **Acceptance**:
  1. A fixture batch of 1,000 rights produces a staged expected docket.
  2. A kill at chunk 3 followed by a resume produces the same staged result hash.
  3. No `sprk_event` writes occur.
  4. A malformed signal is dead-lettered with a diagnostic.
  5. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: gated; parallel-safe true. **Deps**: 017, 109, 400, 402; onboarding 056, 063.

## 416 — Docket build II: reconciliation diff and bulk apply

- **Goal**: Diff the expected docket (415) against the imported old docket using `DocketCrosswalkSnapshot.ClassifyForReconciliation` (onboarding). The diff classes are match, missing, extra, wrong date, and closed-but-open. Present the result for review (608), then apply the approved items through `IBulkRecordWriter` (onboarding 014) under the **EngineRun** principal (417). The ADR-002 bulk path is Path B, and the WP-7 amendment must be merged first.
- **FR/NFR**: FR-23, FR-25, NFR-04.
- **Files**: create `Services/Rules/DocketBuild/Reconcile/*.cs` and `Api/Rules/RulesDocketBuildEndpoints.cs` (the review and apply endpoints, admin only); modify `RulesModule.DocketBuild.cs`, which 415 created (sequential dependency, no conflict); create tests.
- **Reference**: onboarding 014 (`Spaarke.Dataverse/Bulk/`), 015 (`RecordInvariantRegistry`) and 016 (`MigrationGuard`); `notes/invariant-registry-contract.md` §2.1 and §2.5, and rows 6 and 16; the 015 plants manifest.
- **Constraints**:
  - BFF-COMMON.
  - **Hard gate**: WP-7 merged (U-07).
  - Secure records get a second pass through the single-record path (row 6, secure refusal).
  - Only approved items are applied.
- **Steps**:
  1. (prescriptive) Verify that WP-7 and onboarding 014–016 are merged; if not, stop.
  2. (directional) Diff; review endpoints; apply; secure second pass; tests against the 015 plants.
- **Escalate if**:
  - the gate is not met;
  - any planted discrepancy is not found.
- **§11**:
  - **Existing**: the onboarding crosswalk and bulk writer, both reused.
  - **Extension**: yes. The diff policy and the endpoints are new.
  - **Cost of doing nothing**: an onboarded firm keeps a wrong docket (FR-25).
- **Outputs**: the reconciliation, the apply, the endpoints, tests.
- **Acceptance**:
  1. Every plant in the 015 manifest is found in its correct class: 100%.
  2. Only the approved items are written.
  3. Writes carry the EngineRun principal.
  4. A secure record is applied through the single path, and a secure record the principal cannot write is refused and reported.
  5. A non-admin caller gets 403 on review and apply.
  6. A re-run of apply writes nothing new.
  7. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: gated; parallel-safe true. **Deps**: 415, 417; WP-7; onboarding 014, 015, 016.

## 417 — Bulk-entry contribution: `EngineRun` principal, parity corpus rows, MigrationGuard kind

- **Goal**: Contribute to the onboarding bulk-entry seam:
  - the **EngineRun** principal shape (§2.1);
  - the engine's rows in the invariant parity corpus (§2.5), so that bulk and single-path writes of engine Tasks enforce the same invariants (the 305 invariants);
  - the MigrationGuard principal-kind entry for EngineRun (row 16);
  - the row-6 secure-refusal behaviour for engine writes.
- **FR/NFR**: FR-25.
- **Files**: modify onboarding-owned files under `src/server/shared/Spaarke.Dataverse/Onboarding/` and `Bulk/`, plus their parity corpus fixture, after agreeing with the onboarding session; create tests in onboarding's test location.
- **Reference**: `notes/invariant-registry-contract.md` (onboarding) §2.1, §2.5, rows 6 and 16; onboarding POMLs 015 and 016.
- **Constraints**:
  - BFF-COMMON (Spaarke.Dataverse is covered by root §10).
  - These are another project's files: coordinate first, run `/conflict-check`, and keep the edits to engine rows and entries only.
  - `sprk_source` = Engine (5).
- **Steps**:
  1. (prescriptive) Confirm onboarding 015 and 016 are merged, and agree the edit list with the onboarding session.
  2. (directional) Principal; corpus rows; guard entry; tests.
- **Escalate if**:
  - the onboarding session disagrees;
  - the corpus shows that an engine invariant is missing from the bulk path.
- **§11**:
  - **Existing**: the onboarding registry and guard.
  - **Extension**: yes, by entries only.
  - **Cost of doing nothing**: engine bulk writes bypass invariants, or cannot run at all (FR-25).
- **Outputs**: the entries and tests.
- **Acceptance**:
  1. The parity corpus passes for every engine row, so bulk and single paths give the same result.
  2. MigrationGuard classifies the EngineRun kind correctly, with a test.
  3. Row 6: a secure record is refused on bulk and routed to the single path.
  4. Onboarding's existing tests still pass.
  5. The onboarding session's agreement is recorded in the notes.
- **Tier**: sonnet/xhigh. **Group**: gated; parallel-safe true. **Deps**: 300, 305; onboarding 015, 016.

## 418 — Administrator settings service and admin endpoints

- **Goal**: Implement the FR-26 administrator controls:
  - disable or enable a rule, with an impact preview (414) before it takes effect;
  - gate overrides (lowering only);
  - profile toggles, horizon and reminder defaults, and kill switches.

  Settings are Docketing-domain policy rows (303). Each change bumps the settings version, which invalidates the compiled index (210). Authorization uses a **docketing-admin marker** in the policy store, on top of the platform admin role. Every change is audited.
- **FR/NFR**: FR-26, NFR-12.
- **Files**: create `Services/Rules/Admin/*.cs` and `Api/Rules/RulesAdminEndpoints.cs`; modify `RulesModule.Admin.cs`; create tests and `tests/integration/auth/Rules/AdminAuthTests.cs`.
- **Reference**: `Services/Signals/PolicyVersionValidator.cs` (validate then save); `Infrastructure/Authorization` (`AuthorizationModule.cs`); `content/docketing/settings/default-settings.json` (seeded here, idempotently).
- **Constraints**:
  - BFF-COMMON.
  - Authorization fails closed.
  - Mandatory rules cannot be disabled, and their minimum reminders cannot be suppressed.
  - A gate can be lowered but never raised above the rule's gate (from Confirm to Auto).
  - This is auth work: two adversarial-review passes (root §8.5).
- **Steps** (directional): settings model and validation; versioning; endpoints; auth marker; audit; tests.
- **Escalate if**:
  - the admin marker requires a security role change. List it for 700/701;
  - ADR-028 questions arise.
- **§11**:
  - **Existing**: the policy-store validate-then-save, reused.
  - **Extension**: yes. The settings are policy rows, not a new table.
  - **Cost of doing nothing**: administrators cannot control the engine (FR-26).
- **Outputs**: the service, the endpoints, tests.
- **Acceptance**:
  1. Disabling a rule requires a preview id from 414 that is less than N minutes old.
  2. Disabling a Mandatory rule returns 400.
  3. Raising a gate from Confirm to Auto returns 400.
  4. Each change bumps the settings version and invalidates the index (counter test).
  5. A non-admin caller gets 403 on every admin endpoint.
  6. An anonymous caller gets 401.
  7. A cross-tenant settings id returns 404.
  8. Every change writes an audit entry.
  9. BFF-COMMON verify passes.
- **Tier**: opus/high (auth and safety controls). **Group**: W10b; parallel-safe true. **Deps**: 303, 402.

## 419 — Provenance and reporting-by-version endpoints

- **Goal**: Add two endpoints:
  - `GET /api/rules/tasks/{id}/provenance`, which returns the stamp (rule key, version, release, hash, run), the controlled-English explanation (112), the sources and the assurance tier;
  - `GET /api/rules/reports/by-version`, which returns, per rule version, how many Tasks it created and how many are still open (FR-27, FR-39).
- **FR/NFR**: FR-27, NFR-07.
- **Files**: create `Services/Rules/Provenance/*.cs` and `Api/Rules/RulesProvenanceEndpoints.cs`; modify `RulesModule.Provenance.cs`; create tests.
- **Reference**: 112 renderer; 210 store (to resolve the version to its rule text).
- **Constraints**:
  - BFF-COMMON.
  - The caller must be able to read the Task.
  - Reports are aggregate-only and admin-or-docketing-role.
- **Steps** (directional): provenance; report; tests.
- **Escalate if**: the release referenced by a stamp is no longer stored. Keep every applied release; never delete one.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: "where did this come from" has no answer (FR-27).
- **Outputs**: the endpoints and tests.
- **Acceptance**:
  1. The provenance of an engine Task returns all the stamp fields and an explanation containing "draft - not counsel-verified".
  2. A manual Task returns `source: manual` with no explanation.
  3. An unreadable Task returns 404.
  4. The report counts match the fixture.
  5. A non-admin caller gets 403 on the report.
  6. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W11a; parallel-safe true. **Deps**: 112, 403.

## 420 — Timeline endpoint (projected on read)

- **Goal**: Add `GET /api/rules/rights/{id}/timeline?includeProjected=true`. It returns the actual Actions and Tasks, plus the projected items (114) computed on read within the horizon and step limits from settings (418), plus the possible next steps. For families, `GET /api/rules/families/{id}/timeline` merges the members' timelines.
- **FR/NFR**: FR-20, FR-37.
- **Files**: create `Services/Rules/Timeline/*.cs` and `Api/Rules/RulesTimelineEndpoints.cs`; modify `RulesModule.Timeline.cs`; create tests.
- **Reference**: 114 projection; 400 facts.
- **Constraints**:
  - BFF-COMMON.
  - Projected items are never persisted.
  - The response time budget is the M9 or NFR-02 interactive budget, and the brief allows a cache per right only if M9 shows it is needed.
- **Steps** (directional): actual; projected; merge; family; tests.
- **Escalate if**: family timelines exceed the budget.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: no timeline (FR-20, FR-37).
- **Outputs**: the endpoints and tests.
- **Acceptance**:
  1. The timeline for the fixture right contains its actual Tasks and projected items, with the projected ones marked.
  2. The projection respects the horizon setting.
  3. An unreadable right returns 404.
  4. The family timeline merges members in date order.
  5. No write occurs (test).
  6. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W11a; parallel-safe true. **Deps**: 114, 400, 418.

---

## Workstream E: intake and auto docketing (500–513)

Tasks 500–504 are Phase 1 (USPTO feeds) and 505–513 are Phase 2. BFF tasks use **BFF-COMMON** and the D-workstream Placement paragraph.

**AI rules**, which apply to every AI task:
- AI never produces a green result in R1; a person always confirms.
- Quotes are verified against the source.
- Post-checks force red.
- Logs carry ids only (ADR-015).
- There is a Null-Object kill switch (ADR-032) behind a feature flag (ADR-018).
- AI follows the rate limits (ADR-016) and the AI execution spine (ADR-043).

## 500 — Candidate Action contract, confirmation gate and dispositions

- **Goal**: Define the **docket candidate**, the one contract every channel produces. It holds:
  - the channel, the raw signal reference, the resolved Action code and how it was resolved (code, form, title or AI);
  - the confidence band (green, yellow or red), the extracted facts with grounding spans, the matched right, and the proposed plan from a dry-run evaluation.

  Also implement:
  - **the gate**: in R1 the feed and email paths produce at most yellow; AI-only resolution is yellow at the high threshold and red otherwise; there is never green;
  - **dedupe across channels**: the key is right + Action code + office date;
  - **the dispositions**: confirm (executes the plan through 402), correct, reassign and dismiss.

  Candidates are stored as `sprk_event` rows of catalog type `DocketCandidate`, using the 300 intake columns and a JSON payload. There is no new table.
- **FR/NFR**: FR-28, FR-29.
- **Files**: create `Services/Rules/Intake/Gate/*.cs` (DocketCandidate, CandidateGate, CandidateDeduper, Dispositions); modify `RulesModule.Intake.cs`; create tests.
- **Reference**: 115 resolver; 402 executor; design §9.0 and §9.0a; ADR-041.
- **Constraints**:
  - BFF-COMMON and the AI rules.
  - No code path can set the band to green. Enforce this with a type: the R1 band enum has no Green member, and a test asserts that.
  - A correction is stored with the original, to be used as a labelled example (501).
- **Steps** (directional): contract; gate; dedupe; dispositions; tests.
- **Escalate if**:
  - the payload exceeds the `sprk_event` column limits;
  - the design requires green in R1 (it must not).
- **§11**:
  - **Existing**: `sprk_event` and the 402 executor, both reused.
  - **Extension**: yes. Candidates are an event type, not a new table.
  - **Cost of doing nothing**: each channel invents its own review flow (FR-28).
- **Outputs**: the contract, the gate, tests.
- **Acceptance**:
  1. A feed candidate and an email candidate for the same right, code and date merge into one candidate that cites both sources.
  2. No band value Green exists: compile-time enum, with a test that reflects over it.
  3. Confirm executes the plan once, and a double confirm creates nothing new.
  4. Correct stores the original and the correction.
  5. Dismiss creates no Tasks.
  6. A caller who cannot read the matched right cannot see the candidate.
  7. BFF-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W09; parallel-safe true. **Deps**: 115, 401.

## 501 — Review-queue backend and labelled examples

- **Goal**: Add the review-queue endpoints:
  - `GET /api/rules/review-queue`: yellow and red candidates, with filters by owner, band, office and age;
  - `GET /api/rules/review-queue/{id}`: the three-part card data, made of the source with evidence spans, the extracted facts with grounding, and the plan preview;
  - `POST /{id}/confirm`, `/correct`, `/reassign` and `/dismiss`.

  Every red item has an owner. Corrections are recorded as **labelled examples**, which can be exported for 509.
- **FR/NFR**: FR-33, FR-36.
- **Files**: create `Services/Rules/Intake/ReviewQueue/*.cs` and `Api/Rules/RulesReviewQueueEndpoints.cs`; modify `RulesModule.ReviewQueue.cs`; create tests and `tests/integration/auth/Rules/ReviewQueueAuthTests.cs`.
- **Reference**: 500 dispositions; 408 preview; ADR-003 (authorization seams).
- **Constraints**:
  - BFF-COMMON.
  - Evidence text is returned only to callers who can read the source email or document.
  - The labelled-example export carries no client identifiers.
- **Steps** (directional): queries; the card; actions; owner assignment for red; example export; tests.
- **Escalate if**: the source-document access check has no seam.
- **§11**:
  - **Existing**: `ReconciliationWorkspaceWidget` has a review list, but for finance reconciliation.
  - **Extension**: its backend is finance-specific. The UI pattern is reused in 600.
  - **Cost of doing nothing**: candidates cannot be reviewed (FR-36).
- **Outputs**: the endpoints and tests.
- **Acceptance**:
  1. The queue returns only yellow and red candidates the caller can read.
  2. The card returns the evidence spans, facts and plan.
  3. Confirm, in one call, executes and returns the created Task ids.
  4. Correct stores a labelled example.
  5. Every red item has an owner after triage.
  6. An unauthorised caller gets 403 and an anonymous one 401.
  7. Evidence for a document the caller cannot read is withheld.
  8. BFF-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: W12a; parallel-safe true. **Deps**: 408, 500.

## 502 — USPTO ODP poller

- **Goal**: Add an `IScheduledJob` that polls the USPTO Open Data Portal for the patent application events of watched US rights. Application numbers are normalised with `IpNumberNormalizer`. Events map through the signal map (209 and 115) to yellow candidates (500). This is the first Connect-shaped poller (design §9.3): a cursor per right, rate-limit-aware backoff, and an API key from Key Vault (704).
- **FR/NFR**: FR-30.
- **Files**: create `Services/Rules/Connectors/Odp/*.cs` and `Services/Rules/Connectors/ConnectorCursor.cs`; modify `RulesModule.Connectors.cs`; create tests with recorded synthetic responses under `tests/fixtures/docketing/signals/odp/`.
- **Reference**: design §9.3 (Connect contract); `SecureRootInheritanceJob.cs` (scheduled job); `IpNumberNormalizer` (IP module); USPTO ODP API documentation (via `researcher`).
- **Constraints**:
  - BFF-COMMON.
  - The schedule and rate limits come from configuration, with defaults conservative until **U-12** is answered.
  - The poller ships disabled behind a feature flag. 704 enables it.
  - The key is read from Key Vault and never logged.
- **Steps** (directional): client; cursor; mapping; candidate creation; backoff; tests with fixtures.
- **Escalate if**:
  - the terms forbid commercial polling (U-12);
  - no Connect contract exists in the code.
- **§11**:
  - **Existing**: none (discovery found no Connect-shaped poller).
  - **Extension**: n/a.
  - **Cost of doing nothing**: US patent events are not docketed automatically (FR-30).
- **Outputs**: the poller and tests.
- **Acceptance**:
  1. A fixture event for a watched right produces one yellow candidate with the resolved code.
  2. Re-polling the same event produces nothing new (cursor).
  3. A 429 response backs off and retries later.
  4. An event for an unwatched number is ignored.
  5. With the flag off, the job does nothing.
  6. The key value never appears in logs (test with a log sink).
  7. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W10c; parallel-safe true. **Deps**: 209, 500.

## 503 — TSDR poller

- **Goal**: Add the trademark equivalent of 502: poll USPTO TSDR status for watched US trademarks and map status changes to candidates. It reuses the 502 connector cursor and backoff.
- **FR/NFR**: FR-30.
- **Files**: create `Services/Rules/Connectors/Tsdr/*.cs`; modify `RulesModule.Connectors.cs` (the same area as 502, sequential dependency); create tests and fixtures under `tests/fixtures/docketing/signals/tsdr/`.
- **Reference**: 502; TSDR API documentation (via `researcher`).
- **Constraints**: as for 502, including U-12.
- **Steps** (directional): client; mapping; tests.
- **Escalate if**: as for 502.
- **§11**:
  - **Existing**: the 502 connector base, reused.
  - **Extension**: yes.
  - **Cost of doing nothing**: no trademark feed (FR-30).
- **Outputs**: the poller and tests.
- **Acceptance**:
  1. A status-change fixture produces a yellow candidate.
  2. There are no duplicates on re-poll.
  3. With the flag off, the job does nothing.
  4. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W11c; parallel-safe true. **Deps**: 502.

## 504 — Reconciliation sweep against office status

- **Goal**: Add a scheduled sweep that compares the office status from ODP and TSDR with the docket. Examples:
  - the office says abandoned but open Tasks remain;
  - a registration is shown at the office but no renewal cycle exists;
  - an office due date differs from the computed date.

  Each discrepancy becomes a red candidate with an owner.
- **FR/NFR**: FR-30.
- **Files**: create `Services/Rules/Sweeps/Reconciliation/*.cs`; modify `RulesModule.Reconciliation.cs`; create tests.
- **Reference**: 411 sweep pattern; 502/503 clients.
- **Constraints**: BFF-COMMON. The sweep is read-only toward the office and the docket: it only creates candidates.
- **Steps** (directional): compare rules; candidates; tests.
- **Escalate if**: the office status vocabulary does not map to IP stage codes.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: drift between the office and the docket goes unseen (FR-30).
- **Outputs**: the sweep and tests.
- **Acceptance**:
  1. An abandoned-at-office fixture with open Tasks yields a red candidate with an owner.
  2. A matching status yields nothing.
  3. A re-run creates no duplicate candidate.
  4. The sweep writes no Tasks.
  5. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W12a; parallel-safe true. **Deps**: 411, 503.

## 505 — Office-notice detector and asset match

- **Goal**: Add an `IStructuralDetector` in the Communication engine that recognises office notices from the signal map: sender domains, document codes, form numbers, title phrases, template fingerprints and number patterns. It then matches the asset in this order:
  1. the normalised office number, through **IP 033's office-mail rung**, which is reused rather than duplicated (spec gap 4);
  2. `IdentifierReverseLookupRung` on `sprk_externalidentifier`;
  3. thread continuity;
  4. participant correlation;
  5. AI last, as a suggestion only.

  Foreign-associate reports and client instructions are routed to the docketing harness (511), not treated as office events.
- **FR/NFR**: FR-31.
- **Files**: create `Services/Rules/Intake/OfficeNotice/*.cs` (OfficeNoticeDetector, AssetMatcher); modify `Infrastructure/DI/CommunicationModule.cs` (one registration line) and `RulesModule.OfficeNotice.cs`; create tests using the 012 corpus.
- **Reference**: `Services/Communication/Engine/Detectors/CourtEFilingDetector.cs:10`; `IncomingAssociationResolver`; `Rungs/IdentifierReverseLookupRung` and `AiClassificationRung`; `AffinityConfirmationRecorder`; IP 033.
- **Constraints**:
  - BFF-COMMON and the AI rules.
  - **PR #3907** edits `CommunicationService.cs`: do not touch that file. Register only in `CommunicationModule.cs`, run `/conflict-check`, and rebase after #3907 merges.
  - `Services/Communication/**` is shared with intake-pipeline-r1.
- **Steps**:
  1. (prescriptive) Confirm IP 033 is merged and #3907 is settled.
  2. (directional) Detector; matcher; routing; tests over the 012 corpus.
- **Escalate if**:
  - IP 033 is not merged;
  - #3907 is still open;
  - asset matching needs a new rung type.
- **§11**:
  - **Existing**: `IStructuralDetector` and the association rungs, both reused.
  - **Extension**: yes. One new detector; the asset match reuses IP 033.
  - **Cost of doing nothing**: office emails are not docketed (FR-31).
- **Outputs**: the detector, the matcher, tests.
- **Acceptance**:
  1. A USPTO non-final rejection email with code CTNF becomes a yellow candidate matched to its right.
  2. An associate's report is routed to intake, not treated as an office event.
  3. Every 012 negative is not detected as an office notice.
  4. Detection precision on the 012 positives is ≥ the threshold set in 013 (recorded).
  5. `CommunicationService.cs` is unchanged.
  6. BFF-COMMON verify passes.
- **Tier**: sonnet/xhigh. **Rigor**: FULL. **Group**: gated; parallel-safe true. **Deps**: 209, 500; IP 033; PR #3907.

## 506 — Field extraction service

- **Goal**: Implement the extraction engine that D-DK-17 chose (013). It extracts docketing fields from notices and documents (dates, numbers, document codes, deadlines stated in the text), each with a source span. It sits behind a PublicContracts facade, `IDocketExtractionAi`, with `NullDocketExtractionAi` as the kill switch.
- **FR/NFR**: FR-32, NFR-08, NFR-09.
- **Files**: create `Services/Ai/PublicContracts/IDocketExtractionAi.cs`, `DocketExtractionAi.cs` and `NullDocketExtractionAi.cs`, and `Services/Rules/Intake/Extraction/*.cs`; modify `RulesModule.Extraction.cs`; create tests.
- **Reference**: `Services/Ai/PublicContracts/BriefingAi.cs` and `NullBriefingAi.cs`; `docs/guides/ai-guide-consumer-wiring.md`; the 013 results.
- **Constraints**:
  - BFF-COMMON and the AI rules.
  - If CU was chosen, its resource exists only after the owner approves it in 710.
  - Every extracted value must have a verifiable span: values without one are dropped.
- **Steps** (directional): facade; implementation; span verification; tests with a fake model.
- **Escalate if**:
  - D-DK-17 is not recorded (U-02);
  - the CU SDK adds ≥ +5 MB.
- **§11**:
  - **Existing**: the AI facade pattern, and `ICommunicationTriageAi` (classification, not field extraction).
  - **Extension**: triage returns labels, not grounded fields. A new facade follows the PublicContracts pattern.
  - **Cost of doing nothing**: documents cannot become candidates (FR-32).
- **Outputs**: the facade, the service, tests.
- **Acceptance**:
  1. On the fake model, a field whose span is absent from the text is dropped.
  2. The Null implementation returns "no extraction" and never throws.
  3. Logs contain no document text (log sink test).
  4. A flag-off run uses the Null implementation.
  5. BFF-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W08c; parallel-safe true. **Deps**: 013, 210.

## 507 — `DOCKET-INTERPRET` JPS Action and Binding definitions

- **Goal**: Author the JPS Action `DOCKET-INTERPRET` and its Binding. Given a notice's extracted fields and text, it proposes an Action code from the **closed catalog list passed in the prompt**, with grounding quotes and a confidence. Output is structured, and the instruction forbids inventing codes or dates.
- **FR/NFR**: FR-33.
- **Files**: create the Action and Binding JSON at the location the JPS authoring guide prescribes (find existing `*.jps.json` or Action definitions with Glob and follow their folder), plus their examples.
- **Reference**: `docs/guides/JPS-AUTHORING-GUIDE.md`; the `jps-action-create` and `jps-validate` skills; `.claude/catalogs/` (scope and model catalog).
- **Constraints**:
  - ADR-013, ADR-015, the AI rules.
  - The catalog codes are passed as input, never hard-coded.
  - Dataverse rows are deployed in 710, not here.
- **Steps** (prescriptive): `jps-action-create`; then `jps-validate`; add examples, including negatives (an associate report, which should give no office code).
- **Escalate if**: JPS cannot express a closed enum passed at runtime.
- **§11**:
  - **Existing**: the JPS Action catalog.
  - **Extension**: yes, a new Action within it.
  - **Cost of doing nothing**: there is no AI layer for unresolved signals (FR-33).
- **Outputs**: the JPS definitions.
- **Acceptance**:
  1. `jps-validate` passes.
  2. The examples include ≥ 3 positives and ≥ 2 negatives.
  3. The output schema requires a quote for every field.
  4. No catalog code is hard-coded in the instruction.
- **Tier**: sonnet/high. **Rigor**: STANDARD. **Group**: W08c; parallel-safe true. **Deps**: 013, 209.

## 508 — AI signal interpreter facade and deterministic checks

- **Goal**: Implement `IDocketSignalInterpreter` as a PublicContracts facade with a Null kill switch. It calls `DOCKET-INTERPRET` through the AI execution spine for signals that the deterministic map leaves unresolved, then runs deterministic post-checks:
  - every quote exists verbatim in the source;
  - the code is in the catalog;
  - dates parse and fall in plausible ranges;
  - the matched right is consistent with the extracted number;
  - the projected plan (114) is non-empty.

  Any failed check forces red. The result is never green.
- **FR/NFR**: FR-33, NFR-09.
- **Files**: create `Services/Ai/PublicContracts/IDocketSignalInterpreter.cs`, `DocketSignalInterpreter.cs` and `NullDocketSignalInterpreter.cs`, and `Services/Rules/Intake/Interpreter/PostChecks*.cs`; modify `RulesModule.Interpreter.cs`; create tests.
- **Reference**: `BriefingAi.cs` and `NullBriefingAi.cs`; `AnalysisOrchestrationService.cs` (the spine); ADR-032, ADR-043.
- **Constraints**:
  - BFF-COMMON and the AI rules.
  - Post-checks are pure and fully unit-tested.
  - The prompt carries no client identifiers beyond what the notice itself contains.
- **Steps** (directional): facade; spine call; post-checks; band mapping; tests.
- **Escalate if**: the spine cannot pass a runtime enum.
- **§11**:
  - **Existing**: the AI facades and `AiClassificationRung`, which classifies communications, not docket Actions.
  - **Extension**: not possible: a different output contract with mandatory grounding.
  - **Cost of doing nothing**: unresolved signals stay manual (FR-33).
- **Outputs**: the interpreter, the checks, tests.
- **Acceptance**:
  1. A fake model returning a quote that is absent from the source gives red.
  2. A code that is not in the catalog gives red.
  3. A valid result at the high threshold gives yellow, never green.
  4. The Null implementation returns `Unresolved`.
  5. With the flag off, nothing is called.
  6. Logs carry ids only.
  7. BFF-COMMON verify passes.
- **Tier**: opus/high. **Rigor**: FULL. **Group**: W10d; parallel-safe true. **Deps**: 114, 500, 506, 507.

## 509 — Interpreter calibration and eval gate

- **Goal**: Calibrate the thresholds per Action type on the labelled corpus (012 plus the 501 corrections) so that the high threshold reaches **≥ 99% precision** for each Action type that meets the U-11 minimum sample. Build an eval harness and a ratchet, so that the CI eval fails if precision drops.
- **FR/NFR**: FR-32, FR-33, NFR-08.
- **Files**: create `tests/eval/docketing-interpreter/` (harness, thresholds JSON, baseline results) and `content/docketing/settings/interpreter-thresholds.json`; add the workflow step as an advisory, nightly job in `.github/workflows/rules-content-ci.yml`.
- **Reference**: 013 harness; the U-11 values.
- **Constraints**:
  - The AI rules.
  - Types below the minimum sample get no high threshold: they always stay red.
  - Eval spend stays within `.claude/constraints/ai.md`.
- **Steps** (directional): run; calibrate per type; write the thresholds; set the ratchet baseline.
- **Escalate if**:
  - no type reaches 99%;
  - U-11 is not set.
- **§11**: n/a (eval).
- **Outputs**: the harness, the thresholds, the baseline.
- **Acceptance**:
  1. Every type with a high threshold shows ≥ 99% precision at it on the held-out set.
  2. Types below the minimum sample are listed as red-only.
  3. The eval never reports a green outcome.
  4. The ratchet fails a run whose precision is below the baseline (shown with a deliberately degraded fake).
- **Tier**: opus/high. **Rigor**: STANDARD (eval). **Group**: W11c; parallel-safe true. **Deps**: 012, 508.

## 510 — Dual-path verification

- **Goal**: When two independent paths produce a candidate for the same Action (feed and email, or email and document), compare the computed plans and the extracted dates. If they agree, the evidence is strengthened (still yellow). If they disagree, the result is red with both shown. Also verify deterministic-map results against the AI interpreter's reading when both exist.
- **FR/NFR**: FR-34.
- **Files**: create `Services/Rules/Intake/DualPath/*.cs`; modify `RulesModule.DualPath.cs`; create tests.
- **Reference**: 500 dedupe; 107 evaluator.
- **Constraints**: BFF-COMMON and the AI rules. Agreement can never upgrade a candidate to green.
- **Steps** (directional): compare; band; tests.
- **Escalate if**: the paths disagree about the right itself. That is red plus an escalation note.
- **§11**:
  - **Existing**: the 500 dedupe.
  - **Extension**: yes, by a comparison step.
  - **Cost of doing nothing**: conflicting sources pass silently (FR-34).
- **Outputs**: the verifier and tests.
- **Acceptance**:
  1. Agreeing feed and email yield one yellow candidate marked "dual-path agreed".
  2. A 1-day date difference yields red with both values.
  3. No path yields green.
  4. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W10c; parallel-safe true. **Deps**: 107, 500.

## 511 — Docketing intake harness

- **Goal**: Add a docketing harness to the intake pipeline (spaarke-intake-pipeline-r1). Foreign-associate reports and client instructions become intake runs that produce candidates (500), using extraction (506) where it is available.
- **FR/NFR**: FR-35.
- **Files**: create `src/server/api/Sprk.Bff.Api/Services/Intake/Harnesses/Docketing/*.cs`; register it in `IntakeHarnessRegistry` (one line); modify `RulesModule.IntakeHarness.cs`; create tests.
- **Reference**: `Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs`; `IntakeHarnessRegistry`; `IntakeRunStore`.
- **Constraints**:
  - BFF-COMMON.
  - `Services/Intake/**` belongs to intake-pipeline-r1: run `/conflict-check` and confine the edit to the harness folder plus the one registry line.
- **Steps** (directional): harness; mapping to candidates; tests.
- **Escalate if**: the registry needs a change beyond one line.
- **§11**:
  - **Existing**: the intake harness framework, reused.
  - **Extension**: yes, a new harness.
  - **Cost of doing nothing**: associate reports are not captured (FR-35).
- **Outputs**: the harness and tests.
- **Acceptance**:
  1. A fixture associate report produces an intake run and a yellow candidate.
  2. A client instruction routes to the harness.
  3. The NDA harness tests still pass.
  4. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W12a; parallel-safe true. **Deps**: 409, 500.

## 512 — Top-10 jurisdiction signal-map coverage (draft content)

- **Goal**: Author draft signal maps and the catalog code mappings for the top-10 jurisdictions after the US. The default set, unless the owner names others, is EP, WO, CN, JP, KR, DE, GB, CA, AU and EUIPO. Each map covers each office's main notice codes and forms, mapped to catalog codes from the 203 drafts. This lets email notices be classified even before those jurisdictions' rule packs ship.
- **FR/NFR**: FR-29.
- **Files**: create `content/docketing/signal-map/{JUR}-*.json` for the ten jurisdictions, `catalog/{JUR}-*.json` only where 203 produced none, and fixtures in `tests/fixtures/docketing/signals/email/{JUR}/`.
- **Reference**: 209 (the US pattern); 203 drafts; office public code lists (via `researcher`).
- **Constraints**:
  - CONTENT-COMMON. Everything is draft.
  - One file per jurisdiction and area; do not touch the US files.
- **Steps** (directional): per jurisdiction: codes; map; fixtures; CLI checks.
- **Escalate if**: the owner's top-10 list differs.
- **§11**: n/a.
- **Outputs**: the maps and fixtures.
- **Acceptance**:
  1. Ten jurisdictions have maps that validate.
  2. `analyze` reports no unknown codes.
  3. Each jurisdiction has ≥ 5 fixture signals resolving to their codes.
  4. Every map is marked draft.
- **Tier**: sonnet/xhigh. **Rigor**: STANDARD. **Group**: W08b; parallel-safe true. **Deps**: 203, 209.

## 513 — Intake coverage and KPI reporting

- **Goal**: Add `GET /api/rules/intake/metrics` (admin), which reports:
  - the share of Actions arriving by each channel;
  - the auto-candidate rate;
  - the confirm, correct and dismiss rates per Action type and band;
  - time-to-docket;
  - interpreter precision from the corrections.
- **FR/NFR**: FR-29, FR-33.
- **Files**: create `Services/Rules/Intake/Metrics/*.cs` and `Api/Rules/RulesIntakeMetricsEndpoints.cs`; modify `RulesModule.IntakeMetrics.cs`; create tests.
- **Reference**: 419 report pattern.
- **Constraints**: BFF-COMMON. Aggregates only; admin auth.
- **Steps** (directional): queries; endpoint; tests.
- **Escalate if**: the queries exceed the M6 budget.
- **§11**:
  - **Existing**: none.
  - **Cost of doing nothing**: the KPIs in the spec cannot be measured.
- **Outputs**: the endpoint and tests.
- **Acceptance**:
  1. The fixture counts match.
  2. A non-admin caller gets 403.
  3. No candidate content is returned.
  4. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Rigor**: FULL. **Group**: W13b; parallel-safe true. **Deps**: 501, 509.

---

## Workstream F: surfaces (600–608)

Every F task uses **UI-COMMON** and runs at rigor **FULL**. Each has local unit and component tests; the live UI tests run after deployment (703 or 710).

## 600 — Console docket review queue and three-part review card

- **Goal**: Add a Console workspace widget, `DocketReviewQueueWidget`, showing the yellow and red queue with its filters, and a **three-part review card**:
  1. the source, with the evidence highlighted;
  2. the extracted facts, with their grounding;
  3. the rules and Tasks the engine would create.

  Its actions are confirm (one click), correct, reassign and dismiss.
- **FR/NFR**: FR-36, NFR-13.
- **Files**: create `src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/DocketReviewQueueWidget*.tsx` and `DocketReviewCard*.tsx`, plus tests; modify `register-workspace-widgets.ts` (one entry).
- **Reference**: `ReconciliationWorkspaceWidget.tsx` (a review-list widget); `docs/guides/BUILD-A-NEW-WORKSPACE-WIDGET.md`; 501 endpoints.
- **Constraints**:
  - UI-COMMON.
  - Evidence spans are highlighted with tokens, not colours.
  - A disposition updates the queue optimistically and reverts on error.
- **Steps** (directional): data hooks; list; card; actions; registration; tests.
- **Escalate if**: `/conflict-check` shows another project editing the registration file.
- **§11**:
  - **Existing**: `ReconciliationWorkspaceWidget`.
  - **Extension**: its list and card patterns are reused; its finance data model is not.
  - **Cost of doing nothing**: there is no review surface (FR-36).
- **Outputs**: the widget and card, tests.
- **Acceptance**:
  1. Component tests show the three parts rendered from fixture data.
  2. Confirm calls the endpoint once and shows the created Tasks.
  3. A correction opens an edit form and posts the correction.
  4. Red items show their owner.
  5. Keyboard navigation reaches every action.
  6. The build and tests pass.
- **UI tests** (after 703): open the Console, then the review queue; confirm a yellow item and see its Tasks; correct an item; check dark mode and 1280×720.
- **Tier**: sonnet/high. **Group**: W13a; parallel-safe true. **Deps**: 501.

## 601 — Right and family timeline with provenance panel

- **Goal**: Add a timeline widget for a right or a family. It shows the actual Tasks and projected items (marked as such) and the possible next steps. A **provenance panel** opens from any Task and shows its rule key, version, release, the controlled-English explanation, the sources and the "draft - not counsel-verified" tier.
- **FR/NFR**: FR-12, FR-27, FR-37, NFR-13.
- **Files**: create `src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/DocketTimelineWidget*.tsx` and `src/client/shared/Spaarke.UI.Components/src/components/RuleProvenancePanel/*`, plus tests; modify `register-workspace-widgets.ts` (one entry).
- **Reference**: 419 and 420 endpoints; IP 041 (where IP right views host widgets).
- **Constraints**:
  - UI-COMMON.
  - Agree the host placement with IP 041 before building the host-specific parts.
  - The provenance panel is a side panel, not a modal (`MODAL-DECISION-CRITERIA.md`).
- **Steps** (directional): agree the placement; timeline; panel; tests.
- **Escalate if**: IP 041 places the right view somewhere that cannot host the widget.
- **§11**:
  - **Existing**: none for docket timelines. The `Spaarke.Events.Components` calendar shows events, not a rule timeline.
  - **Extension**: event card styles are reused.
  - **Cost of doing nothing**: no timeline and no "where did this come from" (FR-27, FR-37).
- **Outputs**: the widget, the panel, tests.
- **Acceptance**:
  1. Projected items are visually distinct and labelled.
  2. The panel shows every stamp field and the draft label.
  3. A manual Task's panel says "manual".
  4. The family view merges members.
  5. The build and tests pass.
- **UI tests** (after 703): open a fixture right's timeline; open the provenance panel on an engine Task; see the draft label; toggle projected items.
- **Tier**: sonnet/high. **Group**: W12b; parallel-safe true. **Deps**: 419, 420.

## 602 — Closing UI: quick, bulk and confirm

- **Goal**: Add shared components for closing Tasks:
  - quick close, with an outcome picker limited to the Task type's outcomes;
  - bulk quick close, with per-item results;
  - confirm, for Confirm-gated items.

  The timeline (601) and the review queue use them.
- **FR/NFR**: FR-19, NFR-13.
- **Files**: create `src/client/shared/Spaarke.UI.Components/src/components/DocketClosing/*` and tests; export them from `src/index.ts`.
- **Reference**: 409 endpoints; the existing Task action components in `Spaarke.UI.Components` (Grep `TaskAction`).
- **Constraints**: UI-COMMON. Bulk results show each failure with its reason.
- **Steps** (directional): components; exports; tests.
- **Escalate if**: the React version tension appears (memory note: PCF React 16/17 vs code pages React 19). Use the per-import cast workaround, and record it.
- **§11**:
  - **Existing**: the generic Task actions.
  - **Extension**: they have no outcome codes, so these components wrap them where possible.
  - **Cost of doing nothing**: no outcome-based closing (FR-19).
- **Outputs**: the components and tests.
- **Acceptance**:
  1. The outcome picker lists only valid outcomes.
  2. Bulk with one failure shows 2 succeeded and 1 failed with its reason.
  3. Confirm shows the created Task.
  4. Every control is keyboard accessible.
  5. The build and tests pass.
- **UI tests** (after 703): quick-close a Task; bulk-close three Tasks; confirm a Confirm-gated item.
- **Tier**: sonnet/high. **Group**: W12b; parallel-safe true. **Deps**: 409.

## 603 — Decision wizard flows (PCT national phase, pay-or-abandon)

- **Goal**: Build the PCT national-phase and pay-or-abandon flows on the existing `DecisionWizard` component, inside the ADR-050 modal shell.
  - **PCT national phase**: choose the countries, preview the change set (rights and Tasks), commit.
  - **Pay or abandon**: choose, see the consequence, commit.
- **FR/NFR**: FR-19, NFR-13.
- **Files**: create `src/client/shared/Spaarke.UI.Components/src/components/DecisionWizard/flows/DocketPctNationalPhase*` and `DocketPayOrAbandon*`, plus tests.
- **Reference**: `src/client/shared/Spaarke.UI.Components/src/components/DecisionWizard/`; `.claude/patterns/ui/modal-shell.md`; 410 endpoints.
- **Constraints**:
  - UI-COMMON.
  - Apply the 410 ownership agreement with IP 043: if IP owns the wizard UI, this task reduces to wiring the engine preview into IP's wizard.
  - Commit is disabled until the preview has loaded.
- **Steps** (directional): flows; preview; commit; tests.
- **Escalate if**: the IP 043 overlap is unresolved.
- **§11**:
  - **Existing**: `DecisionWizard`.
  - **Extension**: yes, new flows on it. No new wizard.
  - **Cost of doing nothing**: no guided decisions (FR-19).
- **Outputs**: the flows and tests.
- **Acceptance**:
  1. Choosing 20 countries previews 20 rights with their Tasks.
  2. Commit is disabled before the preview.
  3. A commit error keeps the selections.
  4. Pay or abandon shows the consequence text.
  5. The modal follows the modal shell (test for the header, footer and focus trap).
  6. The build and tests pass.
- **UI tests** (after 703): run the PCT flow with 3 countries; run pay or abandon on a fee Task; check keyboard and focus.
- **Tier**: sonnet/xhigh. **Group**: W14; parallel-safe true. **Deps**: 406, 410.

## 604 — MCP read-only rules tools

- **Goal**: Add three read-only MCP tools on `/mcp/legal-operations`:
  - `spaarke_compute_deadlines`, which computes the plan for a right and Action without writing;
  - `spaarke_explain_deadline`, which explains a Task (provenance);
  - `spaarke_list_applicable_rules`.

  There are no writes through MCP. The tests follow the existing MCP test-world pattern.
- **FR/NFR**: FR-38.
- **Files**: create `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Rules/*Tool.cs` and `RulesToolSupport.cs`; modify `Api/Mcp/McpToolCatalog.cs` (registration); create tests in the MCP test location.
- **Reference**: `Api/Mcp/LegalOperations/Tasks/CreateTaskTool.cs` and `TaskToolSupport.cs`; `Finance/GetMatterFinanceTool.cs` (a read tool); the `mcp-tool-handler` skill; `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md`.
- **Constraints**:
  - BFF-COMMON.
  - `Api/Mcp/**` is shared with spaarkeai-mcp-bff-api-r1/r2 and intake: run `/conflict-check`.
  - The tools call the 408 preview and 419 services; they never write.
  - Tool output includes the dates in canonical ISO form, ready for the 605 echo check.
- **Steps** (directional): tools; registration; tests.
- **Escalate if**: the catalog registration conflicts with another open PR.
- **§11**:
  - **Existing**: the MCP tool catalog.
  - **Extension**: yes, three tools.
  - **Cost of doing nothing**: agents cannot ask about deadlines (FR-38).
- **Outputs**: the tools and tests.
- **Acceptance**:
  1. Each tool returns its result for the fixture data.
  2. Compute performs no write (asserted).
  3. A caller who cannot read the right gets a tool error, not data.
  4. The tools appear in the catalog listing test.
  5. BFF-COMMON verify passes.
- **Tier**: sonnet/high. **Group**: W12c; parallel-safe true. **Deps**: 210, 408, 419.

## 605 — MCP simulate tool and date echo check

- **Goal**: Add `spaarke_simulate_rule_change`, for administrators only, which runs an impact preview (414) and returns a summary. Also add the **deterministic date echo check**: it rejects any date in an answer that does not appear in a tool result from the same turn, with must-fire and must-not-fire fixtures.
- **FR/NFR**: FR-38, NFR-12.
- **Files**: create `Api/Mcp/LegalOperations/Rules/SimulateRuleChangeTool.cs`, the echo check (its location is decided in step 1), and tests; modify `McpToolCatalog.cs`.
- **Reference**: 604; 414; 418 admin authorization.
- **Constraints**:
  - BFF-COMMON.
  - This is auth work: two adversarial passes.
  - **Spec gap**: the MCP server never sees the agent's final answer, so FR-38 does not say where the echo check can run.
- **Steps**:
  1. (prescriptive) Output 🔔 Human Input Required with these options:
     - **A**: a server-side `spaarke_verify_dates` tool, which the agent instructions require it to call with the dates it will state. Needs §11.
     - **B**: dates rendered only through the decisions widget (`ui://spaarke/decisions.html`), so the model never restates them.
     - **C**: run the check in the Console's chat surface, which does see the answer, and defer it for Copilot.

     Recommend A plus C. Wait for the owner's choice.
  2. (directional) Simulate tool with admin authorization.
  3. (directional) The echo check per the chosen option, with fixtures.
- **Escalate if**:
  - step 1 (always);
  - admin authorization through MCP has no seam.
- **§11**:
  - **Existing**: the 604 tools and 414.
  - **Extension**: yes for simulate. For the echo check, it depends on the chosen option.
  - **Cost of doing nothing**: agents could state invented dates (FR-38).
- **Outputs**: the tool, the echo check, tests.
- **Acceptance**:
  1. A non-admin caller of simulate gets a tool authorization error.
  2. An admin gets the summary, and no write occurs.
  3. Echo check must-fire: an answer containing a date absent from the turn's tool results is rejected.
  4. Echo check must-not-fire: an answer whose dates all appear in the results passes.
  5. The owner's option choice is recorded.
  6. BFF-COMMON verify passes.
- **Tier**: opus/high. **Group**: W13b; parallel-safe true. **Deps**: 414, 418, 604.

## 606 — Rules browser code page

- **Goal**: Add a code page that browses the applied release by jurisdiction, IP type, stage and rule family. It renders each rule in controlled English with its sources, shows its assurance tier, and shows how many open Tasks each version created (419 report).
- **FR/NFR**: FR-39, NFR-13.
- **Files**: create `src/solutions/RulesBrowser/` (from the code-page template: `src/main.tsx`, components, tests, deploy config) and the BFF read endpoints it needs, if they are not covered by 210 and 419. If any are needed, add them in `Api/Rules/RulesStoreEndpoints.cs`, which is 210's area, through a request to 210's owner, or escalate.
- **Reference**: an existing code page in `src/solutions/*/src/main.tsx`; the `code-page-deploy` skill; `ensureNavigatorSidePane()`.
- **Constraints**: UI-COMMON. Read-only.
- **Steps** (directional): scaffold; navigation; rule view; counts; tests.
- **Escalate if**: a needed read endpoint does not exist.
- **§11**:
  - **Existing**: `src/solutions/RuleReview/`, which reviews Signals rules.
  - **Extension**: check whether it can host docketing rules, and record the answer. If its model is Signals-only, a separate page avoids coupling.
  - **Cost of doing nothing**: rules cannot be inspected (FR-39).
- **Outputs**: the code page and tests.
- **Acceptance**:
  1. Filtering by jurisdiction, type, stage and family works on the fixture release.
  2. The rule view shows the English rendering, sources and tier.
  3. The per-version counts appear.
  4. The Navigator side pane is registered.
  5. The build and tests pass.
  6. The `RuleReview` reuse decision is recorded.
- **UI tests** (after 703): find a US non-final rejection rule; read its English text and sources; see the draft tier and counts.
- **Tier**: sonnet/high. **Group**: W12b; parallel-safe true. **Deps**: 112, 210, 419.

## 607 — Docketing administration code page

- **Goal**: Add a code page for the FR-26 controls:
  - disable or enable a rule with its impact preview, then confirm;
  - gate overrides, profile toggles, horizon and reminder defaults, and kill switches;
  - release apply, with the impact report.
- **FR/NFR**: FR-26, FR-39, NFR-13.
- **Files**: create `src/solutions/DocketingAdmin/` (scaffold, components, tests).
- **Reference**: 418 endpoints; 414 preview; an existing admin code page (Grep `Admin` in `src/solutions/`).
- **Constraints**:
  - UI-COMMON.
  - Disabling a rule always shows the preview first.
  - Mandatory rules show as locked.
  - The UI hides controls for non-admins, but the server enforces access (418).
- **Steps** (directional): scaffold; settings; rule toggle with preview; release apply; tests.
- **Escalate if**: the release apply flow needs an endpoint 418 lacks.
- **§11**:
  - **Existing**: none for docketing administration.
  - **Cost of doing nothing**: administrators have no UI (FR-26).
- **Outputs**: the code page and tests.
- **Acceptance**:
  1. Disabling a rule shows the preview counts before the confirm button is enabled.
  2. The Mandatory rule toggle is disabled.
  3. A gate cannot be set higher than the rule's gate.
  4. A non-admin sees no controls, and a forced call gets 403 (shown by the server tests in 418).
  5. The build and tests pass.
- **UI tests** (after 703): disable a non-mandatory rule, check the preview, and re-enable it; try a Mandatory rule; change the horizon.
- **Tier**: sonnet/high. **Group**: W13a; parallel-safe true. **Deps**: 414, 418.

## 608 — Docket build review and apply UI

- **Goal**: Add a section to the administration page for docket builds. It lists the builds, shows the reconciliation diff by class (match, missing, extra, wrong date, closed-but-open) with drill-down, lets the reviewer approve all or part, and applies through 416.
- **FR/NFR**: FR-25, FR-39, NFR-13.
- **Files**: modify `src/solutions/DocketingAdmin/` (a new `DocketBuild/` section; sequential after 607); create tests.
- **Reference**: 416 endpoints.
- **Constraints**: UI-COMMON. Apply needs an explicit confirmation showing the item count.
- **Steps** (directional): list; diff view; approve; apply; tests.
- **Escalate if**: diff sizes need server paging that 416 lacks.
- **§11**: it extends the 607 page. Without it, the FR-25 review has no UI.
- **Outputs**: the section and tests.
- **Acceptance**:
  1. The diff classes are shown with counts.
  2. Approving a subset applies only that subset (verified by a mocked call).
  3. The confirmation shows the count.
  4. The build and tests pass.
- **UI tests** (after 703 or 707): open a fixture build, approve the missing items and apply them.
- **Tier**: sonnet/high. **Group**: W14; parallel-safe true. **Deps**: 416, 607.

---

## Deploy and verify (700–711)

Every deploy task uses **DEPLOY-COMMON**. Each is parallel-safe **false** (a live environment) and runs at rigor STANDARD. Every one begins with the prescriptive step "live DEV change: needs owner OK before executing".

## 700 — Deploy the Phase 1 schema and seeders to DEV

- **Goal**: Apply to DEV:
  - the 300, 301, 302 and 303 schema scripts;
  - the security-role changes for `sprk_rulesimulation` and the docketing-admin marker (303, 418);
  - the docketing settings seed.

  Export the changed entities into the solution source per the `dataverse-deploy` skill so that the repo matches DEV.
- **FR/NFR**: FR-14, FR-15.
- **Files**: no new code. The solution source export updates `src/solutions/*/Entities/...` for the changed entities. The task notes record the deploy.
- **Reference**: `dataverse-create-schema` and `dataverse-deploy` skills; `scripts/check-dataverse-columns.ps1`; `Check-SprkEventTodoFieldDeps.ps1`; `Check-SprkEventFormViewDeps.ps1`.
- **Steps**:
  1. (prescriptive) Get the owner OK.
  2. (prescriptive) Run each script with `-WhatIf`, then for real, then a second time to show idempotence.
  3. (prescriptive) Read back with `check-dataverse-columns.ps1`.
  4. (prescriptive) Export the solution source.
  5. (prescriptive) Run `context-handoff`.
- **Escalate if**:
  - any script reports an unexpected change on the second run;
  - a form or view dependency check fails.
- **Acceptance**:
  1. The owner OK is recorded.
  2. The read-back shows every new column, option and table.
  3. The second runs report no changes.
  4. The form and view dependency checks pass.
  5. The solution source is updated.
- **Tier**: sonnet/high. **Group**: W09b. **Deps**: 300, 301, 302, 303, 304.

## 701 — Deploy the Phase 1 BFF spine to DEV (uac-r2 gate)

- **Goal**: Apply the 306 table script. Then request the BFF deploy of the Phase 1 spine through the uac-r2 gate session, using `/bff-deploy`. The spine covers:
  - store and import;
  - catalog sync;
  - evaluation and executor;
  - outcomes, interactive, closures, sweeps and recalculation;
  - admin, provenance and timeline;
  - candidates, review queue, pollers (flag off) and reconciliation;
  - MCP read tools.

  Read the deployment back afterwards.
- **FR/NFR**: FR-13, FR-16–FR-24, FR-26–FR-30.
- **Files**: none.
- **Reference**: DEPLOY-COMMON; `scripts/Test-BffDevDeployReadback.ps1`; memory: send DEV BFF deploys straight to the uac-r2 gate session.
- **Steps**:
  1. (prescriptive) Get the owner OK.
  2. (prescriptive) Apply the 306 table and read it back.
  3. (prescriptive) Confirm the publish size is ≤ 60 MB and record it.
  4. (prescriptive) Send the deploy request to the uac-r2 gate session.
  5. (prescriptive) After the deploy, read back and smoke test: `GET /api/rules/releases/current` returns 200 for an admin and 401 anonymously.
  6. (prescriptive) Run `context-handoff`.
- **Escalate if**:
  - the uac-r2 gate rejects the deploy;
  - the read-back fails;
  - the publish size is > 55 MB.
- **Acceptance**:
  1. The owner OK is recorded.
  2. The deploy was performed by the gate session, with its reference recorded.
  3. The read-back and smoke test pass.
  4. The publish size is recorded.
  5. The pollers' flags are off.
- **Tier**: sonnet/high. **Group**: W13c. **Deps**: 700, 306, 210, 301, 302, 305, 400–404, 407–409, 411–413, 418–420, 500–504, 604, 606.

## 702 — Import the first US draft release into DEV

- **Goal**: Import `2027.Q1-draft` (212) into DEV through `POST /api/rules/releases` as an administrator. Verify the `sprk_ruleset` row, the stored file and the catalog sync (301).
- **FR/NFR**: FR-12, FR-13.
- **Files**: the task notes only.
- **Steps**:
  1. (prescriptive) Get the owner OK.
  2. (prescriptive) Import.
  3. (prescriptive) Re-import to show idempotence.
  4. (prescriptive) Verify the rows and the `sprk_eventtype_ref` codes.
- **Escalate if**: the hash is rejected, or the catalog sync differs from the bundle.
- **Acceptance**:
  1. One `sprk_ruleset` row exists, with scope Official, domain Docketing and the bundle hash.
  2. The re-import created no rows.
  3. The `sprk_eventtype_ref` codes match the catalog.
  4. `GET /api/rules/releases/current` returns `2027.Q1-draft`.
- **Tier**: sonnet/high. **Group**: W14. **Deps**: 212, 701.

## 703 — Deploy the Phase 1 client surfaces

- **Goal**: Deploy:
  - the Console widgets (600, 601, 602, 603) through the SpaarkeAi deploy path (`scripts/Deploy-SpaarkeAi.ps1` or `deploy-spaarke-ai.yml`, whichever the SpaarkeAi guide says);
  - the code pages (606, 607, 608) through `code-page-deploy`.

  Then run the UI tests from the 600–608 briefs.
- **FR/NFR**: FR-19, FR-36, FR-37, FR-39, NFR-13.
- **Files**: the task notes only (UI test results).
- **Steps**:
  1. (prescriptive) Get the owner OK.
  2. (prescriptive) Deploy the Console.
  3. (prescriptive) Deploy the code pages.
  4. (prescriptive) Run each brief's UI tests with the `ui-test` skill and record pass or fail per test.
  5. (prescriptive) Run `context-handoff`.
- **Escalate if**:
  - any UI test fails: file it and fix it in its task scope before 705;
  - the ribbon or app feed is stale (memory: the owner regenerates the ribbon metadata).
- **Acceptance**:
  1. The owner OK is recorded.
  2. Every UI test from 600–608 is recorded, all passing, or failing with a filed issue and a fix task.
  3. The Navigator is registered on both code pages.
- **Tier**: sonnet/high. **Group**: W15. **Deps**: 600, 601, 602, 603, 606, 607, 608, 707.

## 704 — USPTO credentials in Key Vault and poller enablement

- **Goal**: The owner obtains the USPTO ODP and TSDR API keys and stores them in the DEV Key Vault. The agent prepares the secret names and configuration, never the values. Then turn on the 502 and 503 feature flags in DEV and observe a first poll cycle.
- **FR/NFR**: FR-30.
- **Files**: configuration references only. The task notes record the secret **names**, never values.
- **Reference**: `.claude/constraints/provisioning.md` "KV credential lifecycle"; ADR-028; root §9.
- **Steps**:
  1. (prescriptive) Confirm the U-12 terms with the owner.
  2. (prescriptive) Give the owner the exact secret names. **The owner enters the values.**
  3. (prescriptive) With the owner OK, turn on the flags.
  4. (prescriptive) Observe one cycle in telemetry (PowerShell, single-quoted KQL, `--offset`).
- **Escalate if**:
  - the terms forbid the use;
  - the first cycle shows 4xx responses.
- **Acceptance**:
  1. The secrets exist (checked by name only).
  2. The flags are on.
  3. One cycle completed with no errors.
  4. A candidate appears for a watched fixture right, or the note says that no events occurred.
  5. No secret value appears anywhere in the transcript or notes.
- **Tier**: sonnet/high. **Group**: W14. **Deps**: 502, 503, 701; U-12; the owner.

## 705 — Phase 1 DEV verification and demo

- **Goal**: Verify Phase 1 end to end on DEV against the graduation criteria:
  - a non-final rejection block in ≤ 1 s with provenance;
  - trademark renewal completion, not-applicable and undo;
  - a 20-country PCT national phase with no duplicates on retry;
  - a USPTO feed candidate;
  - miss and reminder behaviour;
  - disabling a rule with its preview;
  - manual values never overwritten;
  - reader isolation.

  The owner runs the demo.
- **FR/NFR**: FR-16–FR-27, FR-30; NFR-02, NFR-05, NFR-06.
- **Files**: create `notes/phase1-verification.md`.
- **Steps**:
  1. (prescriptive) Get the owner OK to create the demo data.
  2. (prescriptive) Run each scenario and record its evidence.
  3. (prescriptive) Read the 018 M9 results.
  4. (prescriptive) Hold the owner's demo.
  5. (prescriptive) Clean up the demo data, or keep it if the owner asks.
- **Escalate if**: any scenario fails. File it and fix it in scope; never waive it.
- **Acceptance**:
  1. Every scenario above is recorded as passing with evidence.
  2. The owner has run the demo.
  3. Every defect found is fixed or filed.
- **Tier**: sonnet/high. **Group**: W16. **Deps**: 018, 702, 703, 704, 707.

## 706 — Expose the rules MCP tools in the Copilot connector

- **Goal**: Make the 604 and 605 tools available through the "Spaarke MCP" Copilot connector. Update the package in `src/solutions/CopilotPlugins/spaarke/`, if its tool list is enumerated there, and follow `.claude/constraints/copilot-tenant.md` R1–R8: register the row before upload, and the owner makes the admin-portal changes.
- **FR/NFR**: FR-38.
- **Files**: `src/solutions/CopilotPlugins/spaarke/**` (only if the tools are enumerated there); the tenant register row per R1.
- **Reference**: `.claude/constraints/copilot-tenant.md`; `docs/architecture/SPAARKE-AI-SURFACES-AND-PACKAGING.md`; memory: the Copilot plugin build runs a package guard.
- **Steps**:
  1. (prescriptive) Get the owner OK.
  2. (prescriptive) Register the row.
  3. (prescriptive) Build the package, letting the guard pass.
  4. (prescriptive) The owner uploads it.
  5. (prescriptive) Verify that a Copilot chat can call `spaarke_compute_deadlines`.
- **Escalate if**: the package guard fails, or the tenant rules need a portal change.
- **Acceptance**:
  1. The register row exists before upload.
  2. The package build and its guard pass.
  3. The owner confirms the upload.
  4. A Copilot test call returns a computed deadline.
  5. The simulate tool is refused for a non-admin.
- **Tier**: sonnet/high. **Group**: W15. **Deps**: 604, 605, 707.

## 707 — Deploy the Phase 1 BFF drop 2

- **Goal**: Request the second BFF deploy through the uac-r2 gate. It adds IP integration (405), families (406), decisions (410), impact preview (414), docket build (415, 416), the EngineRun entries (417) and simulate (605).
- **FR/NFR**: FR-18, FR-19, FR-24, FR-25, FR-38.
- **Files**: none.
- **Steps**: as for 701.
  1. (prescriptive) Get the owner OK.
  2. (prescriptive) Check the size.
  3. (prescriptive) Send the request to the gate.
  4. (prescriptive) Read back and smoke test an admin preview call and a 401 check.
  5. (prescriptive) Run `context-handoff`.
- **Escalate if**:
  - the IP module or onboarding code that these tasks depend on is not deployed on DEV;
  - the gate rejects the deploy.
- **Acceptance**:
  1. The owner OK is recorded.
  2. The gate deploy reference is recorded.
  3. The read-back passes.
  4. The publish size is recorded.
- **Tier**: sonnet/high. **Group**: W14. **Deps**: 701, 405, 406, 410, 414, 415, 416, 417, 605.

## 710 — Deploy Phase 2 to DEV

- **Goal**: Deploy Phase 2:
  - the `DOCKET-INTERPRET` JPS rows (507) via the JPS deploy path;
  - the Content Understanding resource, if D-DK-17 chose it (`azure-deploy`, owner approval);
  - the Phase 2 BFF (505, 506, 508, 510, 511, 513) through the uac-r2 gate;
  - the interpreter thresholds (509), with the feature flags initially **off**;
  - the Console updates.

  Then turn the flags on in order: extraction, interpreter, detector.
- **FR/NFR**: FR-31–FR-36.
- **Files**: the task notes only.
- **Steps**:
  1. (prescriptive) Get the owner OK for each part: the resource, the JPS rows, the BFF and the flags.
  2. (prescriptive) Deploy each part in order and read it back.
  3. (prescriptive) Turn on the flags one at a time, and observe the kill switch by turning one off and back on.
- **Escalate if**:
  - the CU resource cost is above budget;
  - any read-back fails.
- **Acceptance**:
  1. Each part's owner OK is recorded.
  2. The JPS rows are present.
  3. The BFF read-back passes.
  4. The flag toggles take effect: flag off falls back to the Null implementation.
  5. No green candidate exists after the deployment.
- **Tier**: sonnet/high. **Group**: W17. **Deps**: 505, 506, 507, 508, 509, 510, 511, 512, 513, 705.

## 711 — Phase 2 DEV verification

- **Goal**: Verify on DEV:
  - a USPTO notice email becomes a yellow candidate matched to its right, de-duplicated against the feed;
  - an associate report goes to intake;
  - the interpreter never produces green;
  - the three-part card shows the evidence;
  - the KPIs report.

  The owner runs the demo.
- **FR/NFR**: FR-28–FR-36.
- **Files**: create `notes/phase2-verification.md`.
- **Steps** (prescriptive): get the owner OK; run the scenarios with evidence; hold the demo; clean up.
- **Escalate if**: any scenario fails.
- **Acceptance**:
  1. Every scenario is recorded as passing.
  2. The owner has run the demo.
  3. Defects are fixed or filed.
- **Tier**: sonnet/high. **Group**: W18. **Deps**: 710.

---

## 090 — Project wrap-up

- **Goal**: Close R1:
  - run the final code-review and adr-check over the whole branch diff;
  - run `/test-diet`, classifying every test the project added as KEEP or scaffolding per ADR-038, including the decision on the `tests/unit/Spaarke.Rules.Tests` KEEP path;
  - run `doc-drift-audit`;
  - update the architecture and data-model docs: `docs/architecture/` gets a docketing rules engine document via `docs-architecture`, and the data-model docs come from 300–306;
  - update the README graduation criteria;
  - record the lessons;
  - archive the project via `devops-project-archive`.
- **FR/NFR**: all (closure).
- **Files**:
  - `docs/architecture/DOCKETING-RULES-ENGINE.md` (new; justified as the architecture record of a new subsystem);
  - `docs/data-model/*` (check);
  - `projects/spaarke-rules-engine-r1/README.md`;
  - `notes/lessons-learned.md`;
  - `tasks/TASK-INDEX.md`.
- **Reference**: the `test-diet`, `code-review`, `adr-check`, `doc-drift-audit`, `docs-architecture` and `devops-project-archive` skills.
- **Constraints**:
  - Delete scaffolding tests to the recycle bin, never by archiving them (memory note).
  - Delete the spike test data and branches that are no longer used.
  - Never delete the content or golden corpus.
- **Steps** (prescriptive): the reviews; test-diet; drift audit; docs; README; lessons; archive.
- **Escalate if**:
  - any F-class finding remains;
  - test-diet wants to delete a golden or edge-case test.
- **Acceptance**:
  1. The code-review and adr-check findings are surfaced, and no F-class finding remains.
  2. The test-diet classification is recorded for every added test.
  3. The KEEP-path decision is recorded.
  4. The drift audit is clean, or its findings are fixed.
  5. The architecture document exists.
  6. The README graduation criteria are ticked with evidence links.
  7. The project is archived.
- **Tier**: opus/high. **Rigor**: STANDARD (wrap-up; its tests-touching parts run code-review and adr-check by rule). **Group**: W19; parallel-safe false. **Deps**: all.
