# Spaarke Data Onboarding R1 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-07
> **Source**: design.md (v0.2 + decisions of 2026-12-07; commit 6c78219f76)
> **Research**: `notes/research-dataverse-bulk-load-2026-12.md` (cited as `[Research §n]`) · Reuse scan: `notes/reuse-scan.md`

## Executive Summary

Spaarke has no way to bring a new customer's existing records in at volume. This project builds one onboarding pipeline for every customer kind (law firms and corporate legal departments; matters, contacts, organisations, document records, events and history, the old docket, IP records):
- extract into staging outside Dataverse;
- map, translate and validate there, and produce a report the customer signs off;
- bulk-load through a shared validate-then-bulk-write path in `Spaarke.Dataverse` that applies the same invariants as the BFF write path.

Every migrated row carries a source key, a batch and full lineage, so loads are re-runnable, reversible, quiet towards reactive consumers and easy to correct. A verified batch is the signal that starts the rules engine's docket build. Translating the legacy docket's action and task naming into Spaarke's vocabulary is a first-class workstream, because it is the hardest part of every migration.

## Scope

### In Scope
- **Staged pipeline**: extract → profile → map → validate → **customer approval gate** → load → verify → signal → release. Stages are separate, re-runnable runs, and nothing writes to Dataverse before approval (design §5.1).
- **Batch kinds** Pre-load, Main, Delta and Correction, for the pre-load-and-delta cutover pattern (design §5.2).
- **Mapping and transformation layer**:
  - versioned mapping definitions;
  - a closed set of transform functions;
  - code-list translation;
  - load order from lookups;
  - data-quality and dedupe rules;
  - users and owners mapping;
  - a validation report (design §6).
- **Legacy docket crosswalk**: mapping the source system's docket action and task names and codes onto Spaarke event types and the rules engine's vocabulary, with profiling, suggestions, a customer sign-off gate and preserved legacy labels (owner, 2026-12-07; FR-20 to FR-24).
- **Old docket import**: the source's open and historical deadlines as migrated `sprk_event` rows in this project. The rules engine only reads them for its reconciliation diff (owner, 2026-12-07).
- **Extensibility registries**: table descriptors, source adapters, transform functions, quality rules and invariants. A new domain or table is a registration, not a pipeline change (design §6.6; owner requirement).
- **Source side, generic only**: format adapters for CSV, Excel, JSON and a restored SQL database, a Spaarke canonical import format generated from the descriptors, and the source-template mechanism (design §6.5).
- **Landing contract** (`sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag`, `sprk_sourceasof`) plus `sprk_importbatch` and an alternate key on every migrated table. This builds ontology ISS-007 / #1381 for those tables (design §7.1).
- **Shared bulk write path** in `Spaarke.Dataverse` (D-DK-22, shared with the rules engine docket build), the extraction of invariant checks for the tables R1 loads, and the WP-7 amendment (design §7.2–7.4).
- **Lineage**: mapping versions, per-row and per-field provenance, Correction batches that change only the affected rows and never overwrite user edits (design §7.5).
- **Batch contract**: `sprk_importbatch`, a `Migration` value on `sprk_event.sprk_source`, the `ImportBatchLoaded` / `ImportBatchReleased` / `ImportBatchRolledBack` signals, the `MigrationGuard` in reactive consumers, and rollback (design §8).
- **Staging store, both kinds**, behind `IStagingStore`: Blob processed in the job (the default), and a per-customer **Azure SQL repository** that the customer can keep using read-only after go-live (design §9.2).
- **Host**: the `Sprk.Onboarding.Job` Container Apps Job per stamp, its own managed identity, and a dedicated migration application user (design §9.1, §9.4).
- **Document records only**: metadata, links and external references the source database holds, marked "content not migrated" (design §9.3).
- **Phase 0**: Dataverse expectation research, Microsoft's position on the request entitlement, and a measured volume test with source-shaped synthetic data (design §10, §11).

### Out of Scope
- **Document and file content.** Moving files into SharePoint Embedded, reading from a DMS, file shares or archives, and AI profiling of migrated files are **r2** (D-ON-10).
- **The docket build**, i.e. creating open deadlines at cutover from rules. That belongs to the rules engine project; this project hands it a verified batch.
- Continuous sync with a live external system (Spaarke Connect).
- Direct API extraction from a source system.
- Named source-system templates. The source systems are not defined yet (D-ON-04); templates come in Phase 4.
- The IP record model itself, which is `spaarke-ip-module-r1`.
- A customer self-service import UI and a Console screen. R1 is operated by Spaarke's onboarding team.
- Demo data, which stays in `spaarke-data-cli`.
- Export out of Spaarke, and environment-to-environment copy.
- Analytics across the SQL repository and Dataverse.
- AI-assisted dedupe of people and organisations.

### Affected Areas
- `src/server/shared/Spaarke.Dataverse/`:
  - bulk-message primitives on the entity service;
  - the bulk writer;
  - the invariant registry;
  - `MigrationGuard`;
  - the staging and lineage contracts, where shared.
- `src/server/api/Sprk.Bff.Api/Services/RecordCreation/`, `Services/Dataverse/CoreAncestorResolver.cs`, `Services/Dataverse/FieldMapping/`: their pure checks move into the registry, and the BFF calls the registry.
- `src/server/api/Sprk.Bff.Api/Api/Admin/`: a new onboarding admin group (approve, release, roll back, crosswalk sign-off), following `IntakeRunsAdminEndpoints.cs`.
- Reactive consumers that get the guard:
  - the Communication engine;
  - notifications, reminders and To Do sync;
  - the document profile and index pipeline;
  - the L4 reconcile jobs (e.g. `Services/Communication/Membership/MembershipReconcileJob.cs`);
  - the Signals readers.
- `src/server/services/Sprk.Onboarding.Job/` (new), following `src/server/services/Sprk.Intake.EngineJob/`.
- `infrastructure/bicep/modules/`: an onboarding job module (following `intake-engine-job.bicep`), a staging container module (following `intake-staging-storage.bicep`), and an optional Azure SQL repository module, wired into `customer.bicep` behind opt-in flags.
- Dataverse schema:
  - the `sprk_importbatch` table;
  - the landing columns, alternate key and `sprk_importbatch` lookup on migrated tables;
  - `Migration` on `sprk_event.sprk_source`;
  - a legacy type label column on `sprk_event`;
  - a "content not migrated" state on `sprk_document`;
  - and the data-model docs for all of these (`docs/data-model/`).
- `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §7: the WP-7 amendment.
- `tests/`: unit and integration tests for the writer, invariants, descriptors, mapping, crosswalk and guard; ArchTests for the guard list and for no table-name branching.
- `C:\code_files\SPAARKE-DATA-CLI` (other repo): the source-shaped synthetic generator, with planted defects and docket-naming variants.

## Requirements

### Functional Requirements

**Pipeline and batches**

1. **FR-01**: The pipeline runs as separate stages (extract, profile, map, validate, load, verify), each reading the previous stage's output from the staging store and re-runnable alone. Stages before approval never write to Dataverse. They may only read reference data and existing rows for dedupe. - Acceptance:
   - Re-running map or validate after a mapping change does not need a re-extract.
   - A Dataverse write trace for stages 1–4 shows zero create, update or delete calls.
2. **FR-02**: A `sprk_importbatch` record tracks each batch, with these fields: customer, source system, kind (Pre-load / Main / Delta / Correction), cutover date, extract as-of, status (Draft → Staged → Validated → Approved → Loading → Loaded → Verified → Released, or Failed / Rolled back), mapping definition version, report hash, approval reference, per-table counts (in, rejected, created, updated) and run metrics. Each stage run is a `sprk_processingjob` row linked to the batch. - Acceptance:
   - Every status transition is persisted (ADR-017).
   - An illegal transition (e.g. Loading without Approved) is refused with a stable error code.
3. **FR-03**: Approval gate. A BFF admin endpoint approves a Validated batch. It records a Decision Record entry with the approver, time, report hash and mapping version. The load stage refuses a batch that is not Approved, or whose current mapping version or report hash differs from the approved ones. - Acceptance: an integration test shows a load on an unapproved batch and a load after a mapping edit following approval are both refused.
4. **FR-04**: Delta batches load only rows that are new or whose `sprk_sourceetag` changed since the last loaded batch for the same source system. - Acceptance: a delta over an unchanged extract writes 0 rows; one changed source row writes exactly 1 row.
5. **FR-05**: Release and rollback.
   - **Release** marks the batch Released, which ends suppression for its rows.
   - **Rollback** permanently deletes the rows the batch created, children first, and lists the rows it only updated together with their pre-update values from lineage. Rollback after Released needs a Decision Record entry.
   - Acceptance:
     - After a rollback of a test batch, zero rows carry its `sprk_importbatch`.
     - Deleted rows do not remain in the recycle bin.

**Mapping and transformation**

6. **FR-06**: A mapping definition is a versioned, JSON-Schema-validated YAML file per customer and source system. It holds the source description, per-table field rules, code lists, relationship resolution, users map and quality rules (design §6.1). Field rules use only the **closed list of named transform functions**. Every saved change creates a new version, with a diff. - Acceptance:
   - An invalid definition, or an unknown function, fails at load time with the line and reason.
   - Two versions produce a readable diff.
7. **FR-07**: Code-list translation maps source values to Spaarke reference rows or choice values, with an explicit default or "unmapped" for each list. - Acceptance:
   - The validation report lists every unmapped value with its count.
   - A batch with unmapped values and no default cannot reach Validated.
8. **FR-08**: Load order is derived from the table descriptors' parent lookups: reference data → users map → organisations → contacts → core records → children → history → document records → old docket. Self-references and cycles load in two passes. - Acceptance: a synthetic data set with parent rights, child rights and cross-links loads with no unresolved lookups.
9. **FR-09**: Validation and the validation report. Stage 4 runs schema, code-list, referential, invariant, dedupe (within the source and against Dataverse), plausibility and volume checks (design §6.3). The report holds:
   - counts in and out per table;
   - each rejected and warned row with its reason;
   - unmapped values;
   - dedupe decisions;
   - control totals.

   It is stored as a `sprk_storedfile` on the batch, and a row-level CSV is kept in staging. Rejected rows never reach Dataverse. - Acceptance: each planted defect in the synthetic data set appears in the report under the expected check.
10. **FR-10**: Users and owners. Source users map to Entra users and `systemuser`, or to contacts, under a per-customer policy for departed users. Record ownership is set by the existing ownership rule, not copied from the source. `overriddencreatedon` is set only for tables whose descriptor asks for it (D-ON-12). - Acceptance: no migrated row has an owner that differs from what the ownership resolver returns for the same input, with one exception (owner decision A2, `notes/import-staging-plan.md` §D2; conditions in `notes/035-users-owners.md` §9 and §10): a new row that names no record and has no creator who may own it is owned by the batch's approved fallback team, and is counted by reason.

**Extensibility (owner requirement)**

11. **FR-11**: Registries. Table descriptors, source adapters (`ISourceAdapter`), transform functions, quality rules and record invariants are registered. The pipeline contains no branch on a table logical name or a domain name. - Acceptance:
    - A unit test validates every registered descriptor against the solution's table metadata (columns, alternate key, lookups).
    - An ArchTest fails on any table logical name literal in `Sprk.Onboarding.Job` outside descriptors.
    - Adding a new test table needs only a descriptor and its invariants (demonstrated in a test).
12. **FR-12**: Generic source side.
    - Adapters for CSV (configurable delimiter, encoding, header), Excel (multi-sheet, serial dates), JSON, and a restored SQL database.
    - A **Spaarke canonical import format**: one documented file layout per target table, **generated from the descriptors**.
    - A source-template mechanism: a starter mapping definition and code lists per source system.
    - Acceptance:
      - The canonical format document regenerates from the descriptors, and a CI check fails on drift.
      - A synthetic export in the canonical format loads with an empty mapping beyond the identity rules.

**Shared bulk write path**

13. **FR-13**: Landing contract. Every migrated table gets `sprk_sourcesystem` (text 50), `sprk_sourceid` (text 100, URL-safe), `sprk_sourceetag` (text 100), `sprk_sourceasof` (date-time), a `sprk_importbatch` lookup, and an alternate key on `sprk_sourcesystem` + `sprk_sourceid`. Keys are created while the tables are empty and confirmed Active before the first load. - Acceptance:
    - The writer refuses a `sprk_sourceid` containing `/ < > * % & : \ ? +`.
    - A pre-load check refuses to load into a table whose key is not Active.
14. **FR-14**: Bulk writer.
    - Validates every row through the invariant registry before sending.
    - Sends `UpsertMultiple` keyed on the landing key, or `CreateMultiple` for rows known to be new, at a configurable 100–1,000 rows per request (default 500), with duplicate keys removed within a payload.
    - Runs parallel up to the server's recommended degree of parallelism, re-read periodically, with the affinity cookie off for this client only.
    - Honours `Retry-After`.
    - Splits a failed request and retries, ending in `ExecuteMultiple` with continue-on-error for the last failing chunk.
    - Records every chunk outcome in the run ledger. A stopped run resumes from the ledger.
    - Sets the landing columns, batch and `sprk_source` itself. A caller cannot omit them.
    - Acceptance:
      - Killed mid-run and restarted, the run completes with no duplicates and no gaps.
      - A re-run of a loaded batch changes 0 rows.
      - One invalid row in a chunk is reported by name and the chunk's other rows load.
      - The BFF's interactive client keeps its affinity cookie.
15. **FR-15**: Invariant extraction. For every table R1 writes, the write-path owners' pure row-level checks move into an invariant registry in `Spaarke.Dataverse`, and the BFF's single-record path calls the same registry. Checks that need request context take it as an explicit parameter: for migrated rows, the migration identity plus the batch approver. An owner that cannot be made pure is listed as reconcile-only. `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` WP-7 is amended (T1). - Acceptance:
    - The existing BFF write-path tests pass unchanged after the extraction.
    - For each extracted check, a parity test shows the single and bulk paths accept and reject the same rows.
16. **FR-16**: Verify. After load: counts and control totals per table against the report; a field-by-field sample read-back; the BFF reconcile jobs scoped to the batch in **check-only** mode, where any correction they would make fails the batch; and Dataverse search lag measured before "ready for users". - Acceptance: a deliberately corrupted row in a test batch makes verify fail.

**Batch contract**

17. **FR-17**: Migration marker. Migrated rows carry `sprk_importbatch`, and `sprk_event.sprk_source` gains the value **Migration**. - Acceptance: every row written by the writer for a batch has the lookup set; every migrated event has source Migration.
18. **FR-18**: Signals. On Verified, Released and Rolled back, the batch emits `ImportBatchLoaded`, `ImportBatchReleased` and `ImportBatchRolledBack` as ADR-004 Job Contract messages carrying ids only (batch id, customer, cutover date) with a correlation id. The status is written to Dataverse first, so a consumer can also poll it. - Acceptance:
    - A contract test validates the envelope.
    - No message carries row data.
19. **FR-19**: `MigrationGuard`. A single helper in `Spaarke.Dataverse` answers "is this row suppressed?": it belongs to a batch that is not Released, or it is a migrated history event. The listed reactive consumers call it and skip such rows: the Communication engine, notifications and reminders, To Do sync, the document profile and index pipeline, reconcile jobs (except check-only verify), and Signals and rules engine evaluation. Migrated document records carry a "content not migrated" state, so no UI or job tries to open or profile a missing file. - Acceptance:
    - An ArchTest lists the reactive consumers, fails when one lacks the guard, and carries a ratchet baseline.
    - Loading a Mid synthetic batch produces zero notifications, reminders, To Do items or profile jobs.

**Legacy docket crosswalk (owner, 2026-12-07: "always a very significant challenge, so let's anticipate it")**

20. **FR-20**: A **docket crosswalk** is a first-class, versioned part of the mapping definition:
    - **Key:** the legacy action or task code and its label, plus the context that changes meaning (office or jurisdiction, IP type, matter type, and where it exists the legacy rule or trigger reference).
    - **Target:** one of three.
      - A **Spaarke event type** (`sprk_eventtype_ref`), plus, where the rules engine vocabulary exists, its deadline family, outcome and task kind and closure group.
      - **Custom**: kept as a custom migrated task with its legacy label.
      - **History only**: a past action with no live meaning.
    - **Each entry carries** a status (Proposed / Confirmed / Custom / Unmapped), confidence and evidence.
    - Acceptance: every distinct legacy code and context in a staged source appears in the crosswalk with a status.
21. **FR-21**: Crosswalk profiling and suggestions. Stage 2 lists every distinct legacy code and label with counts, open versus completed split, examples and **date-offset patterns**, i.e. the distribution of due date minus trigger date. Stage 3 proposes targets by these methods, in order:
    1. an exact or normalised match of label and synonyms against the target vocabulary and its aliases;
    2. offset patterns matched to the periods the rules engine computes for a candidate rule, where available;
    3. a source-template entry from an earlier customer on the same system.

    Every suggestion is labelled Proposed with its evidence. AI-assisted suggestions run only with the customer's opt-in, on code labels and context only, never on client data (ADR-015). - Acceptance: on synthetic data with planted naming variants (abbreviations, typos, per-office variants, merged and split codes), the report shows every variant grouped with its proposed target and evidence.
22. **FR-22**: The crosswalk sign-off gate is **separate from the batch approval**.
    - The customer's docketing lead signs off the crosswalk through a BFF admin endpoint, recorded as a Decision Record entry.
    - Coverage rule: **100% of open tasks** must map to Confirmed or Custom targets. History may be History only.
    - A Main or Delta batch containing docket rows cannot reach Validated while the crosswalk version is unsigned or below coverage.
    - Acceptance: a batch with one open task on an Unmapped code is blocked, and the report names it.
23. **FR-23**: Legacy labels are preserved. Every migrated docket event keeps the legacy code and label, visible to users on the record (a legacy type label column on `sprk_event`), and in lineage. Users recognise their old names in week one, and the rules engine's reconciliation can explain each match. - Acceptance: a migrated event shows its legacy label in the event form and grid.
24. **FR-24**: Crosswalk reuse and change.
    - Confirmed entries can be promoted into the **source template** for that source system, so the next customer starts from them. Customer-specific entries stay with the customer.
    - Changing a crosswalk entry after load produces a Correction batch through lineage (FR-27).
    - The crosswalk is passed to the rules engine with `ImportBatchLoaded`, so its reconciliation diff can classify Custom and History-only rows ("old-system-only") and explain matches.
    - Acceptance: changing one confirmed entry re-maps exactly the affected events in a Correction batch, and the rules engine's contract test reads the crosswalk.

**Staging, repository and lineage**

25. **FR-25**: `IStagingStore` has two implementations running the same pipeline code:
    - **Blob**: a container in the existing stamp storage account, processed in the job.
    - **Azure SQL repository**: per customer, opt-in.

    The store is chosen per customer. - Acceptance: the Mid synthetic batch produces identical validation reports and Dataverse results on both stores.
26. **FR-26**: The customer SQL repository holds raw extracts (including unmapped columns), mapped rows, lineage, the ledger and reports, in separate schemas.
    - Entra-only authentication: no SQL logins or secrets.
    - The customer gets read-only access through an Entra group that the customer's named administrator manages.
    - It is documented as not a system of record.
    - It is retained until the customer offboards (D-ON-13, D-ON-16).
    - Acceptance: the customer group can read and cannot write; SQL authentication is disabled.
27. **FR-27**: Lineage and corrections.
    - **Recorded per loaded row:** target table and key, batch, mapping version, source row hash, the values sent, and per field the rule and source columns.
    - **A mapping or source change** re-runs stages 3–4 on staged data and diffs against lineage. It produces a **Correction batch** of only the changed rows.
    - **A field a user changed since load** is listed as a conflict and not overwritten, unless the operator forces it with a reason.
    - **An operator query** answers "where did this value come from" for any record.
    - Acceptance:
      - Changing one code-list value that touches about 5% of rows corrects exactly those rows.
      - A user-edited field on one of them is reported, not overwritten.
28. **FR-28**: Retention. Blob staging, the ledger and row-level reports are deleted 30 days after the customer's final batch is Released, through a lifecycle rule. The summary report stays on the batch. - Acceptance: the Bicep lifecycle rule is present and tested on the container prefix.

**Host, identity, operations**

29. **FR-29**: Host and identity.
    - `Sprk.Onboarding.Job` is a Container Apps Job per stamp, provisioned through the stamp Bicep behind an opt-in flag. It has its own user-assigned managed identity, used app-only.
    - Dataverse access is through a dedicated migration application user. Its role is limited to the migrated tables, plus `prvOverrideCreatedOnCreatedBy` only where descriptors need it, and **no** bypass privilege. The role is removed after the customer's final batch is Released.
    - The job never references `Sprk.Bff.Api`.
    - Acceptance:
      - The ArchTests for `src/server/**` pass.
      - The role assignment and its removal are scripted.
30. **FR-30**: Operations. A runbook and scripts let the onboarding operator start each stage for a batch, read the reports, iterate on the mapping and crosswalk, and request approvals. Model-driven views list batches, status and counts. - Acceptance: a rehearsal by someone other than the author follows the runbook end to end on synthetic data.

**Phase 0 (decide and measure)**

31. **FR-31**: `notes/dataverse-throughput-expectations.md` gathers documented limits, Microsoft-supplied reference figures (asked through the account team together with the request-entitlement question, D-ON-11) and published cases. Microsoft's written position on the request entitlement is filed before the first customer load. - Acceptance: both are filed; targets are reconfirmed with the owner if the evidence disagrees.
32. **FR-32**: Volume test on a customer-sized dev environment (D-ON-09) with source-shaped synthetic data from the Data CLI. The data has Small / Mid / Large profiles, planted data defects, and planted docket naming variants for FR-21. The test measures M-ON-1 to M-ON-12 (design §10.4). Results go to `notes/volume-test.md` and settle the default staging store, batch size, DOP, the key strategy (deterministic GUIDs or not) and whether a second identity is needed. - Acceptance: every measure is recorded against its NFR target, and each decision states the evidence.

### Non-Functional Requirements
- **NFR-01**: Main batch, approved → Verified: Mid (~2.4–2.8M rows) ≤ 8 h; Large (~5× Mid) ≤ 48 h. Conditional on FR-31 and FR-32: if the evidence disagrees, the targets are revisited with the owner before implementation passes Phase 0.
- **NFR-02**: Delta batch at cutover ≤ 1 h. Pre-load ≤ 5 days elapsed.
- **NFR-03**: Validation (stages 2–4) on staged data ≤ 1 h for Mid, with zero Dataverse writes.
- **NFR-04**: Interference: while a load runs, BFF interactive p95 latency rises ≤ 10%, with no 429s on user-facing calls.
- **NFR-05**: Idempotency: re-running a loaded batch changes 0 rows and takes ≤ 25% of the first-load time.
- **NFR-06**: Correction: re-map and diff ≤ 1 h for Mid. Load time is proportional to the changed rows.
- **NFR-07**: Data protection:
  - No customer data in the repository, dev environments, CI, logs, telemetry or AI prompts.
  - Logs and messages carry ids and counts only.
  - Staging stays in the customer's stamp and region.
  - Customer uploads go only to the stamp's staging store.
- **NFR-08**: Security: no secrets anywhere (managed identity, Entra-only SQL); the least-privilege migration role is time-boxed; every admin endpoint is authorised with endpoint filters (ADR-008).
- **NFR-09**: Observability: per batch and table, rows/s, 429 counts, Retry-After totals, DOP hint and chunk failures are recorded on the batch and in App Insights, with correlation ids.
- **NFR-10**: BFF publish-size delta measured per BFF-touching task (≤ +5 MB without justification; 60 MB ceiling). No new BFF package is expected.
- **NFR-11**: Crosswalk quality: 100% of open tasks are mapped to Confirmed or Custom before any Main batch is Validated (FR-22).

## Technical Constraints

### Applicable ADRs
- **ADR-002 / write-path architecture**: no plugins; one server-side owner per invariant; WP-7 bulk import (amended by this project, T1).
- **ADR-052**: workload placement. Container Apps Job for the pipeline; owner approval recorded (D-ON-05).
- **ADR-004**: Job Contract envelope; atomic idempotency per message; deterministic keys; correlation id. This also applies to consumers outside the BFF (A2).
- **ADR-017**: persisted job and batch status transitions; idempotent status updates.
- **ADR-028**: identity. Managed identity, no secrets, a dedicated identity only with approval.
- **ADR-024**: polymorphic regarding stamps on migrated children.
- **ADR-001 / ADR-008 / ADR-010 / ADR-019**: Minimal API admin endpoints; endpoint-filter authorisation; feature-module DI registering concretes; ProblemDetails with stable error codes.
- **ADR-015**: AI data governance. AI suggestions are opt-in and use labels only.
- **ADR-036**: reconcile jobs (check-only scoping in verify).
- **ADR-044**: GUID canonicalisation for keys and lookups.
- **ADR-038**: testing strategy. The volume test is a recorded measurement, not CI.

### MUST Rules (from ADRs)
- ✅ MUST apply each table's invariants through the same owner code in the single and bulk paths. No second implementation, no bypass (ADR-002, T1).
- ✅ MUST record the host decision with its signals and costs; the job MUST NOT reference `Sprk.Bff.Api`; shared logic goes in `src/server/shared/*` (ADR-052).
- ✅ MUST make every stage run and message handler idempotent per unit of work, with atomic receive-side idempotency for queue consumers (ADR-004, ADR-052).
- ✅ MUST use the Job Contract envelope with correlation ids for batch signals; no document content or row data in payloads (ADR-004).
- ✅ MUST persist every batch status transition and outcome with stable error codes (ADR-017, ADR-019).
- ✅ MUST call `.RequireAuthorization()` on the admin group and authorise the batch resource with an endpoint filter (ADR-008).
- ✅ MUST register concretes in a feature module, with Options validated at start (ADR-010).
- ✅ MUST use managed identity and Entra-only authentication. No secrets, no SQL logins (ADR-028).
- ❌ MUST NOT create Dataverse plugins or flows, or send bypass parameters by default (ADR-002).
- ❌ MUST NOT host Durable Task in `Sprk.Bff.Api`; Durable Task Scheduler only with owner approval if Phase 0 shows it is needed (ADR-052).
- ❌ MUST NOT add a hand-rolled timer `BackgroundService` (ADR-052).
- ❌ MUST NOT send customer data to an AI model without the customer's opt-in (ADR-015).

### Existing Patterns to Follow
- **Container Apps Job, identity, staging, Bicep**: `src/server/services/Sprk.Intake.EngineJob/`, `infrastructure/bicep/modules/intake-engine-job.bicep`, `infrastructure/bicep/modules/intake-staging-storage.bicep`, and their wiring in `customer.bicep`.
- **Job-side message contract**: `src/server/api/Sprk.Bff.Api/Services/Intake/Engine/IntakeEngineContract.cs`, `IntakeEngineDispatcher.cs`.
- **Validate-then-chunk import precedent**: `src/server/api/Sprk.Bff.Api/Services/Finance/RateCardImportService.cs`.
- **Entity service and keyed reads**: `src/server/shared/Spaarke.Dataverse/IGenericEntityService.cs`, `DataverseServiceClientImpl.cs` (`BulkUpdateAsync`, `RetrieveByAlternateKeyAsync`).
- **Write-path owners**: `Services/RecordCreation/RecordCreationService.cs`, `Services/Dataverse/CoreAncestorResolver.cs`, `Services/Dataverse/FieldMapping/CreateTimeFieldMapping.cs`; `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`.
- **Admin endpoints and Decision Record**: `Api/Admin/IntakeRunsAdminEndpoints.cs`, `Services/Signals/DecisionRecordWriter.cs`.
- **Identifier normalisation**: `Services/Ai/Membership/IdentityNormalizationService.cs`; `docs/data-model/sprk_externalidentifier.md` (normalisation rule, alternate-key addressing).
- **Reference-pack row shape** (for table descriptors): `scripts/seed-data/reference/packs/legal-standard/*.json`, `DataverseWebApiReferenceDataSeeder.cs`.
- **Provenance naming**: `Services/Finance/Submission/ExtractionProvenance.cs`.
- **Bulk-load practice**: `notes/research-dataverse-bulk-load-2026-12.md` §1–§5, §10, §12–§13.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Copied from design.md §13, which holds the canonical copy:

```xml
<hot-path-declaration>
  <bff-api>YES — Spaarke.Dataverse: IBulkRecordWriter, invariant registry, MigrationGuard (shared with the rules engine, D-DK-22); extraction of pure checks from RecordCreationService / CoreAncestorResolver / FieldMapping (write-path owners); batch admin endpoints (approve, release, roll back); MigrationGuard checks in the Communication engine, notifications/reminders, document profile pipeline (records without files) and reconcile jobs; Service Bus contract for ImportBatchLoaded/Released/RolledBack</bff-api>
  <spaarke-ai>NO — R1 has no Console surface (operator works from scripts and model-driven views)</spaarke-ai>
  <ci-workflows>YES — build, test and image publish for src/server/services/Sprk.Onboarding.Job (pattern of Sprk.Intake.EngineJob); ArchTest for the MigrationGuard consumer list</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

The spec adds the crosswalk sign-off endpoint to the admin group and a legacy-label column on `sprk_event`. Both are within the `bff-api` line above. The design.md block should name the crosswalk endpoint at the next design revision.

**Placement Justification** (`.claude/constraints/bff-extensions.md`; ≤ 60 MB publish-size ceiling per task):
- **Pipeline stages 1–6**: a Container Apps Job per stamp. F2 (hours of heavy work, then idle) and F4 (raw customer data, a dedicated identity and throttle budget, isolation from interactive traffic) are material. No B signal applies. The costs (image, job, identity, CI) are the same as for the intake engine job.
- **Bulk writer, invariant registry, `MigrationGuard`**: `Spaarke.Dataverse`. They are needed by the job, the BFF and the docket build host.
- **Approve / release / roll back / crosswalk sign-off**: BFF admin endpoints. B1: the approver's identity goes into the Decision Record.
- **Suppression checks**: inside each BFF consumer (B2).
- **Staging**: Blob container (default) or customer Azure SQL (opt-in). These are stamp resources, not hosts.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| Bulk-message primitives (`CreateMultiple` / `UpsertMultiple` / `ExecuteMultiple` continue-on-error) | `IGenericEntityService.BulkUpdateAsync` (`DataverseServiceClientImpl.cs:3338`) | **Yes → extend** the entity service with the primitives | Only transactional ≤1,000-row updates exist; creates at volume are impossible |
| Bulk writer (validation, chunking, DOP, Retry-After, split, ledger) | `RateCardImportService.cs:129` (BFF, rate-card specific) | No: rate-card import is domain-specific, inside the BFF, and serial. The writer is built on the extended entity service; rate cards move to it later (assumed) | 2M+ rows miss the overnight window, or invariants are bypassed |
| Invariant registry | Write-path owners (`RecordCreationService.cs:67`, `CoreAncestorResolver`) | **Yes → extend**: move the owners' pure checks; the BFF calls the same registry | The bulk path skips or copies invariants (ADR-002 violation) |
| Landing columns + alternate keys on migrated tables | Ontology landing contract (ISS-007, unbuilt); `sprk_externalidentifier` | Builds the ontology contract; `sprk_externalidentifier` can't be an upsert key on the target row | Re-runs duplicate rows; no provenance; no delta detection |
| `sprk_importbatch` table | `sprk_processingjob`, `IntakeRunStore`, `PlaybookRunRecordStore` | No, assumed (owner question unanswered): a batch needs a cutover date, approvals, per-table counts and a Released state, and outlives its runs. Its stage runs **are** `sprk_processingjob` rows | No rollback scope, no docket-build signal, no record of what was loaded |
| `Migration` on `sprk_event.sprk_source`; legacy type label column on `sprk_event`; "content not migrated" state on `sprk_document` | Existing `sprk_source` choice; no legacy label column | Extends the existing choice; the label column and state are new | Migrated events look live; users can't recognise old docket names (FR-23); UI opens files that don't exist |
| `MigrationGuard` + consumer checks | None found (`EventRulesService.cs:274` local flag; Signals suppression is per policy) | No reusable guard; the consumers are extended | The onboarding storm of tasks, notifications and AI jobs |
| `Sprk.Onboarding.Job` + Bicep module | `Sprk.Intake.EngineJob`, `intake-engine-job.bicep` | **Yes → copy the template** (another job image is needed: different runtime and identity) | The load runs in the interactive host and breaks NFR-04 |
| `IStagingStore` (Blob) + staging container module | `intake-staging-storage.bicep`, `IntakeEngineStaging.cs` | **Yes → extend** the module shape | Validation at Dataverse API cost |
| Customer Azure SQL repository (`IStagingStore` SQL) + Bicep module | None (0 SQL uses in `src/server`) | No existing store holds customer legacy data and lineage for them | Owner requirement D-ON-06 unmet: no ongoing customer repository; slow set-based work for Large |
| Mapping engine, definition schema, closed function list | Field Mapping Framework (record → record), reference-pack loaders | Partly: create-time derivations through the framework; the reference-pack row shape for descriptors. The external-column engine is new | Hand-coded transforms per customer |
| Docket crosswalk (profiling, suggestions, sign-off) | Code-list translation (this project) | Built inside the mapping engine as a richer code list, not a separate tool | Legacy docket names are mis-mapped; reconciliation is wrong; users lose trust in week one |
| Registries (descriptors, adapters, transforms, quality rules) | Reference packs (`table`, `entitySet`, `match`) | Descriptors borrow that shape | Owner requirement D-ON-02 unmet: every new domain changes the pipeline |
| Lineage store and mapping versions | `ExtractionProvenance.cs`, `RungProvenanceFormat.cs` (per-feature stamps) | No: those are stamps on one value, not row lineage. Naming follows them | Owner requirement D-ON-07 unmet: values can't be traced; corrections mean full reloads |
| Onboarding admin endpoint group | `IntakeRunsAdminEndpoints.cs:151`, `DecisionRecordWriter.cs:576` | **Yes → follow the pattern**; new group, existing writer | No identity-bound approvals |
| Source-shaped synthetic generator | Data CLI demo generator | **Yes → extend** (other repo) | No volume or crosswalk test with known answers |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-002 / write-path WP-7 | "Sanctioned imports go through a BFF batch path … or a raw load followed by a reconciliation run" | The bulk path runs in a job outside the BFF, and the invariant owners live in the BFF | **B** (owner-approved D-ON-14) | Amend WP-7 to sanction a validate-then-bulk-write entry in `Spaarke.Dataverse` running the owners' extracted checks plus a check-only reconcile; shared with the rules engine (D-DK-22). The amendment merges before or with the dependent code |
| ADR-052 | "Owner approval for … any dedicated identity"; new hosts recorded | New Container Apps Job and dedicated identity | **C** | Approval given (D-ON-05); placement recorded above |
| ADR-028 / provisioning | No secrets; new Azure resources need approval | Per-customer Azure SQL repository, the first Azure SQL in the estate | **C** | Entra-only, no secrets; the resource type needs owner approval at spec acceptance (D-ON-06) |
| ADR-015 | No customer data to AI without governance | AI-assisted crosswalk suggestions | **C** | Opt-in per customer, code labels and context only, never client data |
| ADR-004 | Atomic receive-side idempotency; `IIdempotencyService` is check-then-set | Batch signal consumers | **C** | Conditional upsert on batch id + signal type as the natural key |

## Success Criteria
1. [ ] A Mid synthetic batch (generic records, history, old docket) goes extract → Verified within NFR-01, with NFR-04 held - Verify by: `notes/volume-test.md` measurements.
2. [ ] A re-run changes 0 rows; a forced kill resumes without duplicates or gaps - Verify by: an M-ON-7 run and row counts.
3. [ ] Every planted data defect and docket naming variant appears in the validation report and crosswalk profile - Verify by: a known-answer comparison script.
4. [ ] A Main batch is blocked by an unsigned or incomplete crosswalk and by an unapproved report - Verify by: integration tests.
5. [ ] Zero notifications, reminders, To Do items or AI profile jobs during and after a Mid load until Released - Verify by: telemetry and table counts; ArchTest green.
6. [ ] A one-value mapping change corrects exactly the affected rows and leaves user-edited fields alone - Verify by: an M-ON-10 run.
7. [ ] Single and bulk paths accept and reject the same rows for every extracted invariant - Verify by: parity tests.
8. [ ] The same batch gives identical results on Blob and SQL staging - Verify by: a report and Dataverse diff.
9. [ ] Rollback leaves no rows with the batch id and nothing in the recycle bin - Verify by: an M-ON-12 run and queries.
10. [ ] The rules engine docket build starts from `ImportBatchLoaded` and reads the crosswalk - Verify by: a cross-project contract test.
11. [ ] Microsoft's position on the request entitlement and the throughput expectation note are filed - Verify by: the documents in `notes/`.
12. [ ] A runbook rehearsal by a second person succeeds - Verify by: the rehearsal log.

## Dependencies

### Prerequisites
- WP-7 amendment agreed with the write-path owners and the rules engine (D-ON-14, D-DK-22).
- Customer-sized dev environment and capacity (D-ON-09).
- Owner approval of the Azure SQL resource type (D-ON-06) before the SQL store is provisioned.
- `spaarke-ip-module-r1` schema stable before Phase 3 (IP descriptors and invariants).
- Rules engine target vocabulary (event types, deadline families, outcomes) stable enough for the crosswalk targets. Generic event types suffice until then.

### Blocking entry condition for a release that loads invoices or budgets

R1 loads none of these. No release that loads `sprk_invoice`, `sprk_budget` or `sprk_budgetrevision` ships before both points are decided (ebilling-r1, 2026-12-31):

1. **Rows of a batch that is not Released.** Whether they count in spend, pending spend and budget. One rule inside `FinanceBaseValues` for every reader; it needs `sprk_importbatch` on `sprk_budget` and `sprk_budgetrevision`.
2. **Migrated invoices after the release.** Whether they ever count as spend. The owner decides, on options that ebilling and this project prepare together. The importer never writes approve Decision Records to make an invoice count.

### External Dependencies
- Microsoft account team or FastTrack: the request-entitlement position and reference throughput figures (D-ON-11).
- `customer-provisioning-orchestration-r1`: Bicep wiring of the job, identity, staging container and SQL module per stamp.
- `spaarke-ontology-platform-r1`: agreement on landing-column names (ISS-007) and Signals ignoring migrated events.
- `spaarke-rules-engine-r1`: consumer of `ImportBatchLoaded` and the crosswalk; identity profile for its docket build.
- `spaarke-data-cli` repo: the source-shaped generator; a superseded notice on its Phase 3 spec (needs owner OK).
- `unified-access-control-r2`: ownership and secure-record rules for migrated rows.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Project and prior work (D-ON-01) | Relation to Data CLI Phase 3 | New project supersedes it; the Data CLI keeps demo data and generates test data | Server-side pipeline; Data CLI extended only for synthetic exports |
| Scope (D-ON-02) | R1 scope | Yes; "let's ensure that we have flexibility to easily extend; this is important" | FR-11, FR-12 registries and generated canonical format |
| Targets (D-ON-03) | 8 h / 48 h / 1 h | Yes, "but we need to do research to understand dataverse expectations" | FR-31 before FR-32; NFR-01 conditional |
| Source systems (D-ON-04) | First systems | Not defined yet | Generic source side; templates in Phase 4 |
| Host and identity (D-ON-05) | Container Apps Job, own identity, migration app user | Yes | FR-29 |
| Staging (D-ON-06) | Blob or SQL | "Whichever is the most efficient; we probably need to support both"; SQL gives the customer a repository used directly and ongoing | FR-25, FR-26 |
| Keys and lineage (D-ON-07) | Keys strategy | "Probably keys; maybe both"; "IMPORTANT that we can track the data mapping and transformation and easily update records" | FR-13, FR-27; deterministic GUIDs decided by FR-32 |
| Documents (D-ON-10) | Files in R1 | "A project in itself … migrate whatever the database holds … defer to r2" | Document records only; FR-19 "content not migrated" |
| Entitlement (D-ON-11) | Ask Microsoft | OK | FR-31 |
| Other decisions (D-ON-08, -09, -12, -13, -14, -15, -16) | Per recommendations | Accepted | As in design §18 |
| Old docket | In onboarding R1 or the rules engine? | **Onboarding R1.** "The one challenge is the transitioning from the legacy system docket action/tasks naming to our new system so that these are accurately mapped; this is always a very significant challenge so let's anticipate it" | Old docket in FR-08; crosswalk workstream FR-20 to FR-24; NFR-11 |

## Assumptions

The owner answered the old-docket question and did not answer the three below, and asked earlier that open items follow the recommendations:
- **Reuse: bulk writer**: Assuming bulk-message primitives are added to the existing entity service, the writer is built on top in `Spaarke.Dataverse`, and `RateCardImportService` moves onto it as a separate follow-up - affects the `Spaarke.Dataverse` API surface.
- **Reuse: batch record**: Assuming a new `sprk_importbatch` table, with stage runs as `sprk_processingjob` rows - affects the schema.
- **Invariant extraction scope**: Assuming extraction covers the tables R1 writes, with non-pure owners listed as reconcile-only - affects T1 effort and the write-path owners.
- **Crosswalk storage**: Assuming the crosswalk is part of the versioned mapping definition, with its working state in the staging store and its sign-off as a Decision Record - affects the mapping engine.
- **Legacy label column**: Assuming one text column on `sprk_event` holds "legacy code - label" - affects the schema and the event form and grid.
- **User-edit conflicts**: Assuming corrections skip user-changed fields by default and list them - affects FR-27.
- **Operator tooling**: Assuming PowerShell scripts start job executions with stage arguments, plus model-driven views; no new CLI package - affects FR-30.
- **Canonical import format**: Assuming UTF-8 CSV per table plus a JSON manifest, generated from the descriptors - affects FR-12.
- **Docket build identity**: Assuming the rules engine uses the same migration identity profile for its docket build, to be confirmed with that project - affects role scope.

## Unresolved Questions
- [ ] Which source systems come first (D-ON-04)? - Blocks: Phase 4 templates and real-system crosswalk templates.
- [ ] Microsoft's written position on the request entitlement, and who contacts the account team? - Blocks: the first customer load (not development).
- [ ] When will the rules engine's target vocabulary (deadline families, outcome and task ids) be stable? - Blocks: crosswalk targets beyond generic event types (Phase 3 IP docket).
- [ ] Does the docket build share the migration identity profile (rules engine D-DK-22)? - Blocks: the final role definition.
- [ ] Approval of the Azure SQL resource type for the repository option (D-ON-06)? - Blocks: provisioning the SQL store.
- [ ] Does the reserved-character restriction apply to SDK key attributes and `@odata.id` in `UpsertMultiple`? - Blocks: the final `sprk_sourceid` rule (tested in Phase 0).
- [ ] OK to add the superseded notice to `spaarke-data-cli` Phase 3 spec (another repo with uncommitted work)? - Blocks: nothing in this repo.

---

*AI-optimized specification. Original design: design.md*
