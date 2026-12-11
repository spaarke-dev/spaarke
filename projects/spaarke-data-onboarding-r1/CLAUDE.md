# Spaarke Data Onboarding R1 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

**Delivers.** One onboarding pipeline for every customer kind, bringing in matters, contacts, organisations, document records, events and history, the old docket, and IP records:
- staged extract, profile, map and validate, outside Dataverse;
- a customer approval gate;
- a bulk load through a shared validate-then-bulk-write path in `Spaarke.Dataverse`;
- verify, signal, release or roll back.

It also delivers the **legacy docket crosswalk** (legacy action and task names translated to Spaarke's vocabulary, with its own sign-off), lineage and Correction batches, `MigrationGuard`, Blob or customer-SQL staging, and the `Sprk.Onboarding.Job` host.

**Out of scope:**
- document and file content (r2);
- the docket build (rules engine);
- continuous sync;
- named source templates until D-ON-04 is answered;
- the IP model (ip-module);
- a self-service UI;
- demo data;
- export.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md`. Plan: `plan.md`.

## 2. Binding rules for this project

- Nothing writes to Dataverse before a batch is Approved; stages 1–4 may only read (FR-01, FR-03).
- The load refuses a batch whose mapping version or report hash differs from the approved ones (FR-03).
- The single and bulk paths run the **same** invariant code from the registry; no copies, no bypass parameters (FR-15, ADR-002).
- The writer sets the landing columns, `sprk_importbatch` and `sprk_source` itself; callers cannot omit them (FR-14, FR-17).
- `sprk_sourceid` never contains `/ < > * % & : \ ? +`; keys are created on empty tables and checked Active before load (FR-13).
- Every reactive consumer calls `MigrationGuard`; the ArchTest consumer list is the enforcement (FR-19).
- No branch on a table logical name or domain name in the pipeline; descriptors only (FR-11).
- 100% of open docket tasks are Confirmed or Custom, and the crosswalk is signed off, before a Main or Delta batch with docket rows reaches Validated (FR-22, NFR-11).
- The legacy code and label are kept on every migrated docket event (FR-23).
- Corrections never overwrite a field a user changed since load, unless the operator forces it with a reason (FR-27).
- Signals carry ids only, in the Job Contract envelope, with atomic idempotency on batch id plus signal type (FR-18, ADR-004).
- No customer data in the repository, dev environments, CI, logs, telemetry or AI prompts. AI crosswalk suggestions are opt-in and use labels only (NFR-07, ADR-015).
- The job never references `Sprk.Bff.Api`; shared code goes in `src/server/shared/*` (ADR-052).
- BFF-touching tasks state the Placement Justification in the PR and measure the publish-size delta (≤ 60 MB; `.claude/constraints/bff-extensions.md`).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5):
- ADR-002 / WP-7 — **Path B** amendment: a validate-then-bulk-write entry in `Spaarke.Dataverse` running the owners' extracted checks, plus a check-only reconcile. It merges **before or with** the extraction code (spec "ADR Tensions"; design §15 T1).
- ADR-052 — Path C: Container Apps Job and dedicated identity, approved (D-ON-05).
- ADR-028 / provisioning — Path C: Entra-only Azure SQL. The **resource type still needs owner approval** before it is provisioned (D-ON-06).
- ADR-015 — Path C: AI crosswalk suggestions are opt-in and use labels only.
- ADR-004 — Path C: conditional upsert on batch id plus signal type for atomic idempotency.

## 3. Owner directives and standing decisions

- 2026-12-07 — This project supersedes Data CLI Phase 3; the CLI keeps demo data and generates test data (D-ON-01).
- 2026-12-07 — "Ensure that we have flexibility to easily extend; this is important" → registries and descriptors (D-ON-02).
- 2026-12-07 — The targets (Mid ≤ 8 h, Large ≤ 48 h, Delta ≤ 1 h) hold only after Dataverse expectation research and then measurement (D-ON-03).
- 2026-12-07 — Both staging stores; the SQL repository is customer-usable on an ongoing basis, read-only, billed to the customer in Model 1 (D-ON-06, D-ON-16).
- 2026-12-07 — "IMPORTANT that we can track the data mapping and transformation and easily update records" → lineage and Correction batches (D-ON-07).
- 2026-12-07 — Files are r2; R1 migrates whatever the database holds (records, links, references) (D-ON-10).
- 2026-12-07 — **The old docket import is in R1.** Legacy docket action and task naming translation "is always a very significant challenge so let's anticipate it" → crosswalk workstream FR-20 to FR-24.
- 2026-12-07 — Open items follow the session's recommendations: three reuse and scope assumptions are listed in spec "Assumptions"; the owner may change them.
- 2026-12-11 — **No owner, access or trigger blocker may stop the import.** "It's important that we do not have owner/access blockers or other triggers that block the import; if we have to stage certain steps in the import process that's fine; we just need to ensure we have it documented and the automation process supports it." So every refusal on the bulk path needs a documented, automated follow-on stage, never a dead end and never a manual workaround. Map: `notes/import-staging-plan.md` (owner approved its five decisions 2026-12-11).
- 2026-12-11 — **The biggest past failure: misaligned access on lookup tables and when setting families.** Before any row is sent, the automation proves the migration identity can Read and AppendTo every lookup target (reference and code tables included), can Append on every table it writes, and has Write for the family-linking second pass. The proof comes from the descriptors' lookup columns, run as a preflight before load, so a load never fails mid-batch on a privilege (`notes/import-staging-plan.md` A1).
- 2026-12-11 — **The other past failure: creating a record sets off automation that severely slows, blocks or times out the import.** Every target environment gets an automation inventory before Load: plug-in steps, webhooks and service endpoints, classic workflows, cloud flows, duplicate detection, audit, rollups. Each non-Microsoft item gets a recorded disposition: suppressed, deferred to a post-load pass, or measured harmless (`notes/import-staging-plan.md` A7, A8, B7).
- Full log: `notes/decisions.md`; design §18 has D-ON-01 to D-ON-16.

## 4. Coordination

- `field-mapping-server-write-path-r1` — owns the `RecordCreationService` unification. **T1 invariant extraction is sequenced after its changes land**; agree the registry shape with it, and with the rules engine (D-DK-22), before writing the extraction.
- `spaarke-rules-engine-r1` — owns the target docket vocabulary and the docket build. It consumes `ImportBatchLoaded` and the crosswalk, and no longer imports the old docket. The docket-build identity is still open.
- `spaarke-ip-module-r1` — owns the IP schema; IP descriptors and invariants come only after it is stable (Phase 5).
- `spaarke-ontology-platform-r1` — the landing contract (ISS-007 / #1381). Agree the column names; Signals ignore migrated events.
- `customer-provisioning-orchestration-r1` — stamp Bicep wiring (job, identity, staging container, SQL module) behind opt-in flags.
- `spaarke-intake-pipeline-r1` — the Container Apps Job precedent; shares `Api/Admin/**` and `Services/Jobs/**`. Check for open PRs before editing those.
- `ebilling-r1` — owns `sprk_storedfile`. Task 011 adds an onboarding change to it (the report file on the batch); agree the change with ebilling-r1 before applying it.
- `unified-access-control-r2` — ownership and secure-record rules for migrated rows; holds the DEV BFF deploy gate (send deploy requests there).
- `SPAARKE-DATA-CLI` repo — the source-shaped synthetic generator. Its Phase 3 spec needs a superseded notice (owner OK pending; that repo has someone's uncommitted work).

## 5. Environment and live actions

- DEV Dataverse `spaarkedev1`: schema changes go through `dataverse-create-schema` with the owner's OK for each live change.
- DEV BFF deploys: through the uac-r2 gate session, never directly (memory: `feedback_bff-deployment-safety`).
- The volume test needs a customer-sized dev environment and capacity (D-ON-09), with the owner's OK before any load there.
- Bulk delete in rollback is permanent: run it only on synthetic batches in dev unless the owner approves.
- The migration application user and its role are created and removed by script, each with the owner's OK. No bypass privilege.
- Customer data never enters this repository or dev; tests use synthetic data only.

## 6. Gotchas — do not re-learn

- 2026-12-07 — `sprk_processingjob` exists in `spaarkedev1` but has no batch lookup or onboarding job type. Add both; don't create a parallel run table.
- 2026-12-07 — An alternate-key index built on a populated table can take hours. Create keys while the tables are empty, and check the key status before load.
- 2026-12-07 — Dataverse execution time (20 min per 5 min per user per web server) is the binding limit, not request count. Measure server time per row, not only rows per second.
- 2026-12-07 — Code facts the spec got loose:
  - Organisations are `sprk_organization`, not `account`.
  - `sprk_event.sprk_source` already holds 0–3, so Migration is **4**.
  - WP-7 is also stated in the full `docs/adr/ADR-002-no-heavy-plugins.md` and in `.claude/skills/code-review/references/technology-checks.md`, so task 010 updates all of them, and checks whether WP-1 and WP-3 also need amending.
- 2026-12-07 — `Sprk.Intake.EngineJob` is **Python**. `Sprk.Onboarding.Job` is .NET, because it needs `Spaarke.Dataverse`. Copy only the intake job's hosting shape (Dockerfile pattern, identity, Bicep, CI image workflow), not its code.
- 2026-12-07 — `sprk_storedfile` is written only by the BFF, so the job never writes it. `RecordOwnershipResolver` depends on the BFF's request context. `IdentityNormalizationService` normalises identifiers, not names. There is no CSV package in the repo.
- 2026-12-07 — The `IIdempotencyService` as built is check-then-set (ADR-004). Use a conditional upsert on a natural key for batch signals.
- 2026-12-09 — **Next master merge (uac-r2):** rules-engine commit 1cf9e2560e makes `sprk_processingjob` whole-table writer-only in `RecordTableRules.cs` (`CreatedOnlyByItsWriter = true`). Generic create, update and delete paths refuse it, and only typed writers listed in the IL guard `ProcessingJobWriters` may write it. When merging, add our writers to that list: `OnboardingStageRunCreator` (BFF, create via `IGenericEntityService`) and, if the guard scans `Spaarke.Dataverse` or the job, `ImportBatchStageRuns` (adopt and complete). Both already use typed paths; never route a run-row write through a generic record route. The Office add-in Write, Delete and Share removal on that table (our K3) is uac-r2's PR #4025.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `notes/decisions.md` · `notes/defer-issues.md` · `notes/reuse-scan.md` · `notes/research-dataverse-bulk-load-2026-12.md`
- Applicable ADRs: ADR-001, ADR-002, ADR-004, ADR-008, ADR-010, ADR-015, ADR-017, ADR-019, ADR-024, ADR-028, ADR-036, ADR-038, ADR-044, ADR-052
- Architecture: `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`, `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`
- Related projects: field-mapping-server-write-path-r1, spaarke-rules-engine-r1, spaarke-ip-module-r1, spaarke-ontology-platform-r1, customer-provisioning-orchestration-r1, spaarke-intake-pipeline-r1, unified-access-control-r2
