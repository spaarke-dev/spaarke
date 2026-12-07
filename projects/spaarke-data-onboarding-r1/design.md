# Spaarke Data Onboarding R1 — Design (v0.1, draft for owner review)

> **Status**: Draft for owner review, 2026-12-07. Not yet through `/design-to-spec`.
> **Branch / worktree**: `work/spaarke-data-onboarding-r1` · `C:\code_files\spaarke-wt-spaarke-data-onboarding-r1`
> **Origin**: rules engine decision D-DK-26 (owner, 2026-12-07): importing customer records at onboarding is a separate, cross-domain project. The rules engine's docket build starts only after an import batch is loaded (`work/spaarke-rules-engine-r1`, `projects/spaarke-rules-engine-r1/design.md` §8.4, §15.1, D-DK-22, D-DK-26).
> **Supersedes**: Phase 3 "onboarding" of the Spaarke Data CLI (`spaarke-data-cli` repo, `projects/phase-3-onboarding-distribution/spec.md`; parent design `projects/spaarke-demo-data-setup-r1/design.md` §1.2). Owner decision 2026-12-07 (D-ON-01, §3).
> **Research**: [`notes/research-dataverse-bulk-load-2026-12.md`](notes/research-dataverse-bulk-load-2026-12.md): current Microsoft guidance on loading Dataverse at volume, 2026-12-07. Its section numbers are cited below as `[Research §n]`.
>
> **Tags**: `[Code]` verified in the repo on 2026-12-07 · `[Research]` from the research note (its own Learn citations apply) · `[Owner]` owner-supplied fact or decision · `[Judgment]` my recommendation · `[Open]` owner decision or missing input.

---

## 1. Problem

A new Spaarke customer arrives with years of records in another system: tens of thousands of matters or IP rights, their parties, their documents, and their history (filings, office actions, hearings, deadlines met and missed). The customer will not go live on an empty system. Today Spaarke has no way to bring that data in at volume:

- **No production import exists.** The demo-data scripts load one scenario of a few hundred rows through single creates `[Code]` (`SPAARKE-DATA-CLI/scripts/setup`). The Data CLI's planned `onboard` command was never built, and its loader (`pac data import`) is a tool Microsoft says is "not suitable for large volumes of data" `[Research §8]`.
- **No bulk write path exists.** Nothing in `src/` calls `CreateMultiple`, `UpdateMultiple` or `UpsertMultiple` `[Code]`. The write-path architecture sanctions bulk import (WP-7) but nothing implements it `[Code]` (`docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §7).
- **Nothing marks a record as migrated.** No table carries a source system, a source id or an import batch `[Code]`. So nothing can stop the platform reacting to imported history as if it were live work: tasks, reminders, notifications, AI processing and "missed deadline" alerts for every period that ended before cutover. The rules engine names this the onboarding storm (rules engine §8.4).
- **Volume is real.** The owner's mid-sized reference firm holds 138,000 IP assets and about 1.4 million history rows (§10). The target is overnight for a mid-sized firm and a weekend for a large one `[Owner]`.

## 2. Goals and non-goals

**Goals (R1)**

1. **One import pipeline for every customer kind.** Law firms and corporate legal departments; matters, projects, organisations and contacts, document metadata and content, events and history, and IP records. Not IP-only.
2. **Extract, transform, validate, then load.** Pull from the customer's exports or source system, map to Spaarke's Dataverse schema, check every row before writing, and produce a validation report the customer signs off.
3. **A batch contract.** Every migrated record carries its source key and import batch. Per-record triggers ignore migrated records. A batch is signalled as loaded and validated, and the rules engine's docket build starts only from that signal (rules engine §8.4, D-DK-26).
4. **A shared bulk write path** in `Spaarke.Dataverse`: validate, then bulk-write, under the same invariants as the BFF write path (ADR-002). Built once and shared with the rules engine's docket build (D-DK-22).
5. **Measured volume.** Meet the overnight and weekend targets, proven by a volume test on a dev environment with synthetic data, against measures and thresholds written down first (§10).
6. **Re-runnable and reversible.** Any batch can be re-run without duplicates and rolled back as a unit.

**Non-goals (R1)**

- **Docket build.** Creating the open deadlines at cutover is the rules engine's (§8.4 there). This project hands it a loaded, validated batch.
- **Continuous sync with a live external system.** That is Spaarke Connect (`spaarke-connect-integration-module-r1`). Onboarding is a one-off move plus deltas up to cutover. The two share the landing contract (§7.1) and the bulk write path.
- **The IP record model itself.** That is `spaarke-ip-module-r1`. This project imports into it once its schema is stable (IP module §12.4).
- **Customer self-service import UI.** R1 is operated by Spaarke's onboarding team (§9.6). A self-service screen for small loads is a later release.
- **Demo data.** It stays in the Data CLI (§3).
- **Exporting out of Spaarke**, and moving data between Spaarke environments.

## 3. Prior work and what this project supersedes (D-ON-01)

The owner asked for a repository search before starting, because an earlier project covered part of this ground. Findings `[Code]`:

| Prior work | What it planned | State on 2026-12-07 | Relation to this project |
|---|---|---|---|
| `projects/spaarke-demo-data-setup-r1/design.md` (Feb 2026; board issue #1218, open, registered only) | The **Spaarke Data CLI**, a separate Node.js repo serving four uses: internal demo, tailored demo, **customer onboarding**, environment refresh | Design only | Keeps demo data and environment refresh. Its onboarding use moves here |
| `spaarke-data-cli` repo, `projects/phase-3-onboarding-distribution/spec.md` | `onboard` command; CSV and Excel adapters; YAML mapping file (column to field, option-set value maps, lookups by name); auto-mapping; `--dry-run`; `schema diff`; loading through `pac data import` and the Web API from an operator's machine | **Not built.** `src/adapters`, `src/core` and `src/loaders` are empty; Phase 0 shows 0 of 10 tasks; last commit May 2026 | **Superseded** (owner, 2026-12-07) |
| `spaarke-data-cli` Phases 0–2 | Synthetic legal data generator and demo scenario loader (PowerShell scripts work today for scenario 1) | Partly built | **Reused** as the synthetic data generator for the volume test (§10.3) |
| `spaarke-ontology-platform-r1` | "Ingestion = Option A: our own worker on `UpsertMultiple`" (design §10 item 6); landing-contract columns `sourcesystem`, `sourceid`, `sourceetag`, `sourceasof` | Columns deferred by D-50; ISS-007, issue #1381, unscheduled | **Adopted**: this project builds the landing contract (§7.1) and so closes ISS-007 for the tables it touches |
| `spaarke-connect-integration-module-r1` | External documents as references (`sprk_externalref` stubs), a "migration on-ramp" that promotes a stub to a managed document, alternate key on matter | Design only | Shares the landing contract and the bulk write path; offers "reference, don't copy" as a document option (§8.3) |
| Provisioning H12b | Seeds the starter taxonomy; `referenceDataPack = none` for "a customer who brings its own taxonomy by data migration" (`docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`) | Built | This project is that data migration: a customer's own taxonomy is the first load stage (§6.2) |

**What carries over from the Data CLI's Phase 3:** the mapping-file idea and its YAML shape (`mappings/_template.yaml`), the dry run, the schema-diff check before a load, and the "preview the mapping" step. **What does not:** the CMT/`pac data` loader, writing from an operator's laptop with `az login`, the Node runtime for the load, the OpenClaw harvester, the Computer Use validator and npm distribution. The load needs the .NET invariants (§7), a governed identity (§9.4) and hours of unattended running (§9).

**Housekeeping:**
- **Done on this branch:** a superseded note pointing here, in `projects/spaarke-demo-data-setup-r1/design.md` §1.2.
- **Pending:** a superseded notice at the top of `spaarke-data-cli/projects/phase-3-onboarding-distribution/spec.md`. That file is in another repository whose working tree holds someone's uncommitted change, so the edit is left for the owner to approve. The spec is marked, not deleted, because its mapping-file idea carries over.

## 4. Design stance in one paragraph

Onboarding is a **pipeline of separate, re-runnable stages with a human gate before anything touches Dataverse**: extract the customer's data into a staging area outside Dataverse, map and transform it there, validate every row and produce a report, get the customer's sign-off, then bulk-load through **one validate-then-bulk-write entry point in `Spaarke.Dataverse`** that applies the same invariants as the BFF write path. Every migrated row carries a **source key** (the ontology's landing contract) and an **import batch**. That makes the load idempotent (upsert by key), reversible (delete by batch) and quiet: the platform's reactive consumers skip migrated rows. Staging and validation happen outside Dataverse because a standard-table bulk request rolls back entirely on one bad row and Dataverse API limits make every round trip expensive `[Research §1, §4]`. Writing uses `UpsertMultiple` / `CreateMultiple` at the server's recommended parallelism, as a dedicated migration identity, from a **Container Apps Job** in the customer's stamp, following the intake engine job's precedent. A **pre-load and delta** pattern keeps the cutover window short: closed matters, history and documents load days before cutover, and only the changes load on the night. Throughput, licensing and the document leg are measured in Phase 0 before anything is committed to a customer.

## 5. Pipeline

### 5.1 Stages

```
 Customer source system / exports
        │  (1) EXTRACT   source adapter → raw files in staging (Blob, the customer's stamp)
        ▼
 Staging (outside Dataverse)
        │  (2) PROFILE   row counts, columns, value lists, null rates → profile report
        │  (3) MAP       mapping definition (§6) applied: rename, translate codes, split/merge, derive keys
        │  (4) VALIDATE  invariants (§7.3), referential checks, dedupe, data-quality rules → validation report
        ▼
 ── HUMAN GATE: customer + Spaarke onboarding lead approve the validation report (Decision Record) ──
        │  (5) LOAD      bulk write path (§7): parents before children, UpsertMultiple by source key
        │  (6) VERIFY    counts and checksums per table, sample read-back, reconcile run (§7.4)
        ▼
 Batch "Loaded and validated" signal (§8.3)
        │
        ├──► rules engine docket build (its project; rules engine §8.4)
        └──► (7) RELEASE at cutover: batch released, migrated records become ordinary records
```

- Each stage reads the previous stage's output and writes its own. Any stage can be re-run without re-running the ones before it.
- Stages 1–4 never write to Dataverse, except reading reference data and existing rows for dedupe. A customer can iterate on the mapping as often as needed at no Dataverse cost `[Research §4]`.
- Stage 5 writes only rows that passed stage 4. Rows that fail stay in staging with a reason and appear in the report. They never become partial Dataverse rows. The IP module asks for this explicitly: "An import that produces one goes to the onboarding project's validation report, not into the table" (IP module §5.5.3).

### 5.2 Pre-load and delta (cutover pattern)

A single "big bang" overnight load is the riskiest way to meet the window. The pipeline supports several batches per customer:

| Batch | When | Content | Why |
|---|---|---|---|
| **Pre-load** | 1–3 weeks before cutover | Reference data, organisations, contacts, users map; **closed** matters and IP rights (31% of the reference firm) with their history; documents | Most rows and all documents move without time pressure. The customer checks them in a test view |
| **Main** | A few days before cutover | Active and in-force records and their history, as of an extract date | The load that the docket build needs |
| **Delta** | Cutover night | Rows created or changed in the source since the main extract, by source timestamp or a full re-extract compared by `sourceetag` | Small; upsert by source key makes it safe |
| **Corrections** | After go-live, rarely | Fixes the customer finds | Same pipeline, same gate |

The source system is frozen for the delta window. A batch's records are suppressed from reactive consumers until the batch is **released** at cutover (§8.4).

## 6. Mapping and transformation layer

### 6.1 Mapping definition

A **mapping definition** is a versioned file per customer and source system that says how source data becomes Spaarke rows. It starts from the Data CLI's YAML shape (`mappings/_template.yaml`: entity → column → field, value maps, lookups) and extends it:

| Part | Holds | Example |
|---|---|---|
| Source | Source system id, extract format, files or tables, encoding, date formats, time zone | `system: "legacy-ipms"`, `tz: "America/New_York"` |
| Entities | Per target table: source set, filter, primary source key, column → field rules | `sprk_ipright` from `CASES where CASE_TYPE in (...)` |
| Field rules | Copy, constant, concat, split, date parse, number parse, normalise (e.g. office numbers per WIPO ST.13), expression from a **closed** function list | `sprk_applicationnumbernormalised: normalise_st13(APP_NO, COUNTRY)` |
| Code lists | Source value → Spaarke reference row or choice value; default and "unmapped" handling | `STATUS: { "PEND": Pending, "REG": "In force", "ABN": Closed }` |
| Relationships | How a child finds its parent: by the parent's source key (preferred) or by a natural key | event → right by `CASE_ID` |
| Users | Source user → `systemuser` or contact; inactive and departed users; default owner | §6.4 |
| Quality rules | Required, ranges, cross-field rules, dedupe keys and survivorship | §6.3 |

- The format is JSON Schema–validated YAML, stored with the batch in staging and committed to a per-customer onboarding package. Customer data never goes into the Spaarke repository `[Judgment]`. Only templates per known source system are kept in the repo (§6.5).
- **Expressions are a closed set of named functions**, not free code. This follows the rules engine's "closed, typed JSON schema, no expression language" stance (rules engine §6.1). A transform the list cannot express becomes a new named function with a test, reviewed once and reused by every customer.

**Why not the Field Mapping Framework for this.** The framework maps one Dataverse record to another: it reads a source record by id and copies, defaults, concatenates or templates values into a child at create time `[Code]` (`docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`; `Services/Dataverse/FieldMapping/CreateTimeFieldMapping.cs`). It has no external-file source, no code-list translation and no staging, and its rules live as Dataverse rows. Extending it to read millions of staged rows would change what it is. **Where it does fit, it is reused, not copied**:
- Values the platform derives at create time (e.g. a right inheriting fields from its family, a document inheriting from its matter) are applied by the **same create-time mapping code** inside the bulk write path (§7.3), so a migrated row gets exactly what a user-created row would.
- The mapping definition maps only what the source holds. What the Field Mapping Framework would derive is not mapped twice.

### 6.2 Load order and reference data

The loader builds a dependency graph from the target tables' lookups and loads parents before children `[Research §5]`. Typical order:

1. **Reference data**: the customer's taxonomy (matter types, practice areas, document types, offices and jurisdictions, event types), merged with or replacing the H12b starter pack (`referenceDataPack = none`). Code-list mapping targets must exist before anything else maps to them.
2. **Users map**: source users to Entra users and `systemuser` rows (§6.4).
3. **Organisations, then contacts.**
4. **Core records**: matters and projects; IP families, then IP rights (parent rights before children, ordered by depth).
5. **Children**: party roles, trademark classes, design items, links between rights, external identifiers, renewals.
6. **History**: events (`sprk_event`) and communications metadata.
7. **Documents**: `sprk_document` rows, then content (§8.3).
8. **Old docket**: the source system's open deadlines as migrated tasks. The rules engine reconciles against them (rules engine §8.4 step 5).

Self-references (parent right) and cycles load in two passes: create without the reference, then update it.

### 6.3 Data quality, dedupe and the validation report

| Check | Examples | Outcome |
|---|---|---|
| Schema | Required fields, types, lengths, choice values exist | Row rejected with reason |
| Code lists | Every source value maps, or has an explicit default | Unmapped values listed with counts. The batch cannot pass while any remain unmapped without a default |
| Referential | Child's parent present in the batch or already in Dataverse | Orphans listed |
| Invariants | The same checks the write path runs: valid classification combination for an IP right (IP module D-IP-12), core-record regarding, ownership resolvable (§7.3) | Row rejected with the invariant's own message |
| Duplicates within the source | Same contact twice under different ids; same right entered twice | Merge by survivorship rule, or flag for a human |
| Duplicates against Dataverse | A contact or organisation that already exists (e.g. created during set-up); an IP right whose office + normalised number + type already exists (IP module §5.3) | Match to the existing row (update or skip, per rule) or flag |
| Plausibility | Dates in order (filing ≤ grant ≤ expiry); renewal dates against status; a closed right with open deadlines | Warnings, not rejections |
| Volume | Counts per table and per type against the profile; sums the customer can check (e.g. rights per country) | Reconciliation table in the report |

**The validation report** is the gate's evidence. It holds counts in and out per table, every rejected and warned row with its reason, unmapped code values, dedupe decisions, and the control totals. It is stored as a `sprk_storedfile` on the batch (§8.1) together with a row-level CSV in staging. The approval is a Decision Record entry naming the report's hash `[Judgment]`.

Dedupe of people and organisations is the part most likely to need judgment. R1 uses deterministic rules (normalised name + email or domain, configurable per customer) and lists borderline cases for a human. **AI-assisted matching is a later option**, gated by ADR-015 and customer consent, because it would send customer personal data to a model.

### 6.4 Users, owners and dates

- **Owners.** Every Spaarke record has an owning team resolved by the ownership rule (write-path doc §4.1, `RecordOwnershipResolver`). Migrated rows go through the same resolver; a source "responsible attorney" becomes a person field, not the Dataverse owner, unless the ownership rule says so.
- **People who left.** Departed users map to a contact (for history display) or to a named placeholder user, per customer choice. No disabled `systemuser` rows are created just to own history `[Judgment]`.
- **Original dates.** `createdon` can be set through `overriddencreatedon`, which needs `prvOverrideCreatedOnCreatedBy`. `modifiedon`, `createdby` and `modifiedby` cannot be set `[Research §8]`. Business dates (filing, grant, event date) are ordinary columns and carry the source values. R1 sets `overriddencreatedon` only where a view or rule depends on it `[Open]` (D-ON-12).

### 6.5 Source systems

R1 is **file-first**: the customer, or the onboarding team on the customer's behalf, delivers exports (CSV, Excel, JSON, XML, or a database backup restored to a staging database), and a **source adapter** reads them into staging.

- An adapter is per source *format*; a **source template** (a starter mapping definition plus known quirks) is per source *system*.
- The first templates follow the first design-partner customers `[Open]` (D-ON-04). Typical candidates are the IP management and practice management systems that mid-sized firms and corporate departments run, plus generic spreadsheet templates for smaller customers `[Judgment]`.
- **Direct API extraction** from a live source system is not in R1. When it comes, it uses the Connect contract rather than a second connector framework.
- The Helios (HIPC) inventory in the IP module (`notes/helios-ip-record-structure-inventory.md`) is the first worked example of a source schema to map `[Code]`.

## 7. Shared bulk write path (D-DK-22)

### 7.1 Landing contract: source key and batch on every migrated row

Every table that receives migrated rows gets the ontology's landing contract (ontology R1 spec §2.1, deferred there as ISS-007 / #1381) plus the batch:

| Column | Type | Purpose |
|---|---|---|
| `sprk_sourcesystem` | Text (50) | Registered source system id (e.g. `legacy-ipms-acme`) |
| `sprk_sourceid` | Text (100) | The row's id in that system, **URL-safe** (the source's internal key, or a hash of it; never an official number) `[Research §5]` |
| `sprk_sourceetag` | Text (100) | Hash of the source row's mapped content, for delta detection |
| `sprk_sourceasof` | DateTime | When the source row was extracted |
| `sprk_importbatch` | Lookup → `sprk_importbatch` | The batch that last wrote the row |
| Alternate key | `sprk_sourcesystem` + `sprk_sourceid` | Idempotent upsert and lookup binding |

- `sprk_sourceid` must not contain `/ < > * % & : \ ? +`, which break Web API access by key `[Research §5]`. IP official numbers such as `PCT/US2020/012345` can never be the key. They stay in their normalised columns (IP module §5.3).
- Keys are created **while the tables are empty** and confirmed `Active` before any load, because index builds on large tables take an undocumented, long time `[Research §5]`.
- Connect and any later feed reuse the same columns. One landing contract, not one per integration (closes ISS-007 for these tables) `[Judgment]`.
- **Alternative considered:** deterministic GUIDs (a name-based UUID from source system + id) as primary keys, with no extra columns. That makes upsert and lookup binding free of alternate-key lookups, but loses the visible provenance on the row, and Microsoft notes system-assigned GUIDs are better for the index `[Research §5]`. Phase 0 measures both (M-ON-5). Recommended: the landing columns (D-ON-07).

### 7.2 Entry point

```
Spaarke.Dataverse
  IBulkRecordWriter
    WriteAsync(BulkWriteRequest { table, rows, mode: Create | Upsert, batchId, source, identity profile, options }, ct)
      → BulkWriteResult { per-row outcome: Created | Updated | Rejected(reason) | Failed(error), metrics }
```

- **Validate, then write.** Each row first passes the table's registered invariant checks (§7.3), in memory, with any lookups it needs resolved in sets (one query per chunk, not per row). Rejected rows are returned, never sent.
- **Bulk messages.** `UpsertMultiple` keyed on the landing alternate key, or `CreateMultiple` for rows known to be new. 500 rows per request to start, configurable 100–1,000. Duplicate keys inside one payload are removed before sending `[Research §1]`.
- **Parallel at the server's hint.** A bounded worker pool capped at `RecommendedDegreesOfParallelism` / `x-ms-dop-hint`, read at start and re-read periodically. Affinity cookie off **for this client only**, so the BFF's interactive client is unchanged `[Research §2]`.
- **Throttling.** Honour `Retry-After`, ramp up gradually, never exceed the hint `[Research §3]`.
- **Failure handling.** A standard-table bulk request rolls back entirely on one bad row. On failure the writer splits the chunk in halves and retries, and the last failing chunk goes through `ExecuteMultiple` with continue-on-error so every bad row is named `[Research §1]`. Expected to be rare, because rows were validated first.
- **Ledger.** Every chunk's outcome is written to the run ledger in staging (not Dataverse), keyed by batch, table and chunk. A stopped run resumes from the ledger. A re-run upserts the same keys and changes nothing.
- **Stamps.** The writer sets the landing columns, the batch, and `sprk_source` where the table has one (§8.2). A caller cannot write a migrated row without them.
- **No bypass parameters by default.** With no plug-ins there is nothing for `BypassBusinessLogicExecution` to bypass. It stays a contingency for environments where a customer or another vendor has added synchronous logic `[Research §10]`.
- **Used by:** the onboarding loader (this project) and the rules engine's docket build (D-DK-22). Each caller passes its identity profile (§9.4).

### 7.3 Same invariants: where they live today and what must move

The write path's invariant owners live **in the BFF** today `[Code]`:

| Owner | Location today | Invariant it owns |
|---|---|---|
| `RecordCreationService` | `Sprk.Bff.Api/Services/RecordCreation/` | The one server create: payload checks, owner, `sprk_createdbyperson` |
| `CoreAncestorResolver` | `Sprk.Bff.Api/Services/Dataverse/CoreAncestorResolver.cs` | Core-record ancestry stamps (ADR-024 regarding) |
| `RecordOwnershipResolver`, `RecordContainerResolver` | Named in the write-path doc §4.1 (not re-verified here) | Owning team; SPE container |
| `CreateTimeFieldMapping` | `Sprk.Bff.Api/Services/Dataverse/FieldMapping/` (pure, `internal static`) | Values derived from the parent at create |
| Table-specific owners | Per-table registry, write-path doc §5.2 | E.g. IP right classification combinations (IP module D-IP-12), event deadline columns |

A writer in `Spaarke.Dataverse` cannot call BFF classes, and a job host must not reference `Sprk.Bff.Api` (ADR-052). There are three ways to apply "the same invariants":

| Option | How | For | Against |
|---|---|---|---|
| **A. Extract the pure checks** | Move each owner's **pure, row-level** check (no request context, no I/O beyond set lookups) into `Spaarke.Dataverse` behind an `IRecordInvariant<TRow>` registry. The BFF's single-record path and the bulk writer both call the same registry | One implementation, two callers; testable without a server | Touches the write path's owners; needs the write-path owners' agreement and a per-owner move |
| **B. Raw load + reconcile** | Load raw rows; run the existing L4 reconcile jobs (`CoreAncestorStampReconciliationJob` and others) over the batch before "Loaded" | Already sanctioned by WP-7 ("a raw load followed by a reconciliation run"); no extraction | Rows are briefly wrong; reconcile covers only the invariants that have a job; a reconcile pass over 2M rows is itself a load |
| **C. Load inside the BFF** | Run the loader as BFF `IJobHandler` chunks so it can call the owners directly | No extraction | Hours of heavy work and a shared identity inside the interactive host (§9.1); conflicts with the docket build's possible separate host |

**Recommended: A, with B's reconcile run as the verification step (§7.4).** Owners that need request context (caller identity for `sprk_createdbyperson`, OBO) take it as an explicit parameter: for migrated rows the "caller" is the migration identity plus the batch's approver (D-ON-08). An owner that cannot be made pure stays in the BFF and is covered by its reconcile job. Its check is listed in the spec as reconcile-only. This is ADR tension T1 (§14).

### 7.4 Verify

After stage 5 and before the batch is signalled:

- **Counts and control totals** per table, read back from Dataverse, against the validation report.
- **Sample read-back**: a random sample of rows per table compared field by field with staging.
- **Reconcile run**: the BFF's L4 reconcile jobs, scoped to the batch, in check-only mode. Any correction they would make is a defect in the bulk path and fails the batch `[Judgment]`.
- **Search and rollups**: Dataverse search lag and any rollup recalculation are measured, not assumed. The batch is not "ready for users" until a sampled row is findable `[Research §10]`.

## 8. Batch contract (with the rules engine)

### 8.1 `sprk_importbatch`

| Column | Purpose |
|---|---|
| Name, customer, source system | Identity |
| Kind | Pre-load · Main · Delta · Correction (§5.2) |
| Cutover date | The as-of date the docket build evaluates against (rules engine §8.4 step 2). Same value for every batch of one cutover |
| Extract as-of | Source snapshot time |
| Status | Draft → Staged → Validated → **Approved** → Loading → **Loaded** → **Verified** → **Released**, or Failed / Rolled back |
| Mapping definition version, report hash | What was approved |
| Approval | Decision Record entry (approver, time, report hash) |
| Counts | Per table: in, rejected, created, updated |
| Run metrics | Duration, rows/s, throttling totals (§10.4) |
| Validation report | `sprk_storedfile` |

One batch row per load, a few hundred per customer in a lifetime. Standard table.

### 8.2 "source = migration"

- `sprk_event.sprk_source` already exists, with User / System / Workflow / External `[Code]` (`EventsCapability.cs:874` writes User on create). Add **Migration**. The rules engine adds its own value (e.g. Docket build) for build output.
- On every other migrated table, `sprk_importbatch` not null **is** the migration marker. A separate `sprk_recordsource` column on every table would duplicate it `[Judgment]` (D-ON-08).

### 8.3 Signals

| Event | Emitted when | Consumer |
|---|---|---|
| `ImportBatchLoaded` | Status → Verified (load done, verify passed) | Rules engine docket build (rules engine §8.4) |
| `ImportBatchReleased` | Status → Released at cutover | All reactive consumers stop suppressing the batch's rows (§8.4) |
| `ImportBatchRolledBack` | Rollback finished | Rules engine discards any unapplied build for the batch |

- The status change is written to Dataverse first; the message on Service Bus carries **ids only** (batch id, customer, cutover date), per ADR-004. A consumer that misses the message can poll the batch status.
- **What the rules engine receives** (rules engine §8.4 "the contract between them"): batch id, cutover date, the record set (all rows with that batch), the fact contract fields populated (IP module §11), and the validation report. The docket build checks the report before it starts.

### 8.4 Trigger suppression

Spaarke has no plug-ins or flows, so "triggers" are **Spaarke's own reactive consumers**. Each one skips a migrated row whose batch is not yet Released. Historical events never fire after release either, because they are in the past and the docket build, not the live path, creates what is open.

| Consumer | Today | Change |
|---|---|---|
| Communication engine (filing, notifications) | No suppress flag `[Code]` | Skip rows with an unreleased batch |
| Rules engine evaluation jobs, Signals | Being built / owned by ontology | Ignore `sprk_source = Migration` events; evaluate only through the docket build (rules engine §8.4 step 1) |
| Notifications, reminders, To Do sync (`sprk_event` reminder and To Do columns) | — | Migrated events never generate reminders or To Do items |
| **Document create → profile → index pipeline** | Runs per new document | **Not run per migrated document.** See D-ON-10: AI profiling of tens of thousands of historical documents is a cost decision, not a side effect |
| Field-mapping update-time push | Pushes on parent change | Not triggered by migration writes; create-time values are applied in the writer (§6.1) |
| L4 reconcile jobs | Run on recent changes | Run in check-only mode for the batch (§7.4); their 2-minute recent-changes pass must not stampede on a 2M-row load (measured, M-ON-9) |

- One helper, `MigrationGuard.IsSuppressed(row)`, in `Spaarke.Dataverse`, so every consumer asks the same question. An unreleased batch read is cached.
- An ArchTest lists the reactive consumers and fails when a new one lacks the guard, with a ratchet baseline (enforcement ladder, root CLAUDE.md §16) `[Judgment]`.

### 8.5 Rollback

- A batch is rolled back by **permanent** bulk delete of the rows it created, children first. Deleted rows otherwise keep counting against storage while "Keep deleted records" is on `[Research §10]`.
- Rows the batch only updated cannot be restored from Dataverse. The pipeline keeps the pre-update values from staging for rows of an earlier batch, and the report lists them. In practice only Delta and Correction batches update.
- Rollback after Released needs the owner's approval and a Decision Record entry.

## 9. Hosting, identity and security

### 9.1 Host (ADR-052)

| Component | Host | Signals |
|---|---|---|
| Extract, profile, map, validate, load, verify (stages 1–6) | **Container Apps Job** `Sprk.Onboarding.Job`, one per customer stamp, started per stage by the onboarding operator | **F2** heavy, bursty CPU and memory for hours, then nothing for months · **F4** isolation: raw customer data, a dedicated identity and its own throttling budget, and no risk to interactive BFF traffic · no B signal: no user request, no caller token, and the domain code it needs is the extracted invariants (§7.3) |
| `IBulkRecordWriter`, invariant registry, `MigrationGuard` | `src/server/shared/Spaarke.Dataverse` | Shared library, used by the job, the BFF and the docket build |
| Approve batch, release batch, roll back batch | **BFF** admin endpoints | **B1**: needs the approver's identity for the Decision Record |
| Suppression checks | Inside each consumer (BFF) | **B2** |

- **Why a Container Apps Job, not Durable Task.** Each stage is one checkpointed run, and the human gate sits between stages, not inside one. The run ledger gives resume. Fan-out is inside the process, up to the DOP hint. This is fewer moving parts than a Durable Task Scheduler resource and a task hub per stamp. Durable Task stays the fallback if Phase 0 shows one process cannot reach the hint `[Judgment]`.
- **Precedent:** `Sprk.Intake.EngineJob` is already a Container Apps Job in each stamp, with its own user-assigned managed identity, a staging blob container and Service Bus queues `[Code]` (`src/server/services/Sprk.Intake.EngineJob/Dockerfile`; `infrastructure/bicep/modules/intake-engine-job.bicep`). This job follows the same template.
- **Why not the BFF.** A 1.9M-row load is hours of sustained work at the environment's full parallelism. Inside the BFF it would share the process, thread pool and Dataverse identity with interactive users, so the interference guard the rules engine set (BFF p95 rises ≤ 10%, no 429s on user calls) could not hold `[Research §2, §6]`.
- **Owner approval needed** (🔔, ADR-052): the new Container Apps Job per stamp, its managed identity, and the staging container (D-ON-05).

### 9.2 Staging

- **Blob storage in the customer's stamp**, a new container in the existing stamp storage account, not a new account. The intake pipeline already does this: `infrastructure/bicep/modules/intake-staging-storage.bicep` adds a stamp-private container with a lifecycle delete rule over the existing account `[Code]`, and this project copies that module's shape. The job processes staged files in memory or with an embedded columnar engine. 2–3M rows of mapped data is a few GB.
- **Alternative**: an Azure SQL Database per onboarding for set-based validation and dedupe. It is more capable for very large customers, but it is a new Azure resource per stamp (D-ON-06).
- Staging is in the customer's stamp, in the customer's region, in both tenancy models. Customer data never leaves the stamp, and never reaches dev or CI.
- **Retention:** staged data, the run ledger and row-level reports are deleted a fixed period after the final batch is Released (proposed 30 days). The summary report stays on the batch row. This follows the owner's rule to delete obsolete artifacts rather than keep copies (D-ON-13).

### 9.3 Documents

Documents are a separate leg, and probably the one that sets the overall window `[Research §9]`:

| Step | How |
|---|---|
| Metadata | `sprk_document` rows through the bulk writer, like any table |
| Content, small to medium sets | Graph upload into the record's SharePoint Embedded container. Simple `PUT` up to 250 MB, upload sessions above 10 MiB. A per-container limiter of about 20 uploads/s, about 80/s across the app (limits: 3,000 resource units/min per container, 12,000 per app per tenant, 2 per upload) `[Research §9]`. Night and weekend windows |
| Content, large sets | The **SharePoint Embedded migration API** (Graph v1.0): provisioned migration containers, manifests, migration jobs. Preserves created and modified dates and authors. Throughput and limits are undocumented, so it needs a Phase 0 spike `[Research §9]` |
| Reference, don't copy | For history documents the customer keeps in another DMS: a Connect `sprk_externalref` stub instead of a copy, promotable later through Connect's migration on-ramp. Saves storage and time; needs Connect's stub table built (D-ON-10) |
| AI processing | Not per document at load. Options: none, on first open, or a throttled backfill with a cost estimate the customer approves (D-ON-10) |

The document count and total size of the reference firm are **missing inputs** `[Open]`.

### 9.4 Identity

- **A dedicated migration identity**: its own user-assigned managed identity and Dataverse application user, separate from the BFF's. Its value is **isolation**: bulk work cannot consume the BFF's per-user throttling budget, and its role can be removed after cutover `[Research §6]`.
- Its role: create, read and update on the migrated tables, plus `prvOverrideCreatedOnCreatedBy` only if D-ON-12 says so. **Not** `prvBypassCustomBusinessLogic` by default.
- A second migration identity, to multiply the per-user limits, only if Phase 0 shows the per-user execution-time limit is the bottleneck while the DOP hint has headroom. It adds no server capacity and no request entitlement `[Research §6]`.
- **The rules engine's docket build** may run under the same identity profile or the BFF's (its D-DK-22, "a second application user for bulk work only with security sign-off"). Decide once for both projects (D-ON-05).
- Security sign-off (ADR-028) is needed for any new identity.

### 9.5 Customer data handling

- Customer exports are legally privileged and contain personal data. They are transferred to the stamp's staging container only, over an upload the onboarding operator controls (time-limited SAS or the operator's own access), never by email.
- No customer data in the Spaarke repository, dev environments, CI, logs or AI prompts. Mapping definitions in the repo are templates without data. Logs carry ids and counts, not values.
- An unpublished patent application is confidential (export control; the rules engine's ADR-015 row). It is staged and loaded like any record, with no AI processing unless the customer opts in.
- A data processing note for the customer's onboarding agreement lists what is staged, where, for how long, and who can read it `[Open]`.

### 9.6 Operator experience (R1)

- The onboarding operator runs the job's stages from a script or CLI against a customer stamp, reads the profile and validation reports, iterates on the mapping, and asks the customer to approve.
- Batch status, counts and reports are visible on `sprk_importbatch` views in the model-driven app.
- A Console screen and customer self-service come later.

## 10. Volume targets and the measured test

### 10.1 Reference workload (mid-sized firm)

From the owner's data (rules engine §15.1) plus multipliers to be measured:

| Rows | Estimate | Basis |
|---|---|---|
| IP rights | 138,000 (TM 90k, patents 40k, designs 8k; 31% closed) | `[Owner]` |
| IP families | ~60,000–90,000 | `[Open]` multiplier |
| Party roles, classes, design items, links, external ids | ~500,000–800,000 | `[Open]` multipliers (e.g. ~2.5 parties, ~1.5 classes per mark) |
| Renewals (next 1–2 periods, in-force rights) | ~100,000 | 72,500 in force × ~1.5 `[Judgment]` |
| **History events** (`sprk_event`) | **~1,400,000** | 138,000 × ~10 Actions `[Owner]` |
| Old docket (open source deadlines, as migrated tasks) | ~150,000–250,000 | Comparable to the rules engine's build output `[Open]` |
| Organisations and contacts | ~20,000–50,000 | `[Open]` |
| Matters (non-IP, or IP engagement matters) | `[Open]` | Customer-dependent |
| Document metadata | `[Open]` | Missing input; likely 100,000s |
| **Total Dataverse rows** | **~2.4–2.8 million** before documents | |
| Large firm | ~5× mid (to be confirmed) | `[Open]` |

### 10.2 Targets (proposed; owner to confirm, D-ON-03)

| Target | Proposed |
|---|---|
| Mid-sized: Main batch, approved → Verified | ≤ 8 h (overnight) |
| Large: Main batch, approved → Verified | ≤ 48 h (weekend) |
| Delta batch at cutover | ≤ 1 h for both profiles |
| Pre-load (closed records, history, documents) | No hard window; ≤ 5 days elapsed |
| Interference while loading | BFF interactive p95 rises ≤ 10%; no 429s on user-facing calls (the rules engine's guard) |
| Re-run of a loaded batch | Changes 0 rows; ≤ 25% of first-load time |
| Validation (stages 2–4) on staged data | ≤ 1 h for mid-sized, with no Dataverse writes |

**Arithmetic** `[Research §12]`: the binding Dataverse limit for bulk messages is execution time, 20 minutes per 5 minutes per user per web server, which is 4 server-seconds per second. A mid-sized Main batch of about 1.9M rows in 8 hours needs about 66 rows/s. That fits if the server spends ≤ ~54 ms per row on one web server, or ≤ ~108 ms on two. Published customer figures (millions of rows per hour) suggest wide margin, but Microsoft publishes neither the per-row cost nor the web-server count, so **only a measurement decides it**. The pre-load pattern (§5.2) moves the closed 31% and their history out of the window, which adds margin without changing the arithmetic.

### 10.3 Synthetic data (`SPAARKE-DATA-CLI`)

- Extend the Data CLI's generator to emit **source-shaped exports**, i.e. what a legacy system would hand over, not Spaarke rows. That tests the whole pipeline, including mapping, not just the writer `[Judgment]`.
- Profiles: Small (~15k assets), Mid (138k with the owner's type and lifecycle split), Large (Mid × 5, or extrapolated).
- **Planted defects** with known answers: unmapped code values, orphans, duplicate contacts, reserved characters in ids, impossible date orders, and an old docket with known misses and wrong dates. The last one serves the rules engine's reconciliation test too (rules engine §15.1 step 3), so the generator work is shared.
- Synthetic only. No customer data in dev or CI.

### 10.4 Measures

On a dev environment **sized and licensed like a customer production environment**, not a trial, which has one web server `[Research §3, §13]` (D-ON-09).

| # | Measure | How / pass |
|---|---|---|
| M-ON-1 | Environment facts | DOP hint at start and every 15 min; licences; audit and search settings |
| M-ON-2 | Write throughput per table | Rows/s by batch size (100, 250, 500, 1,000) × DOP (1, 2, 4, 8, hint, hint × 2); `CreateMultiple` vs `UpsertMultiple` |
| M-ON-3 | Throttling | 429 counts by limit type; `Retry-After` total and maximum; share of wall-clock time lost to waiting |
| M-ON-4 | Server cost | Server ms per row, derived; the key unknown in §10.2 |
| M-ON-5 | Keys and lookups | Alternate-key index build time; lookup binding by alternate key vs by GUID from the loader's key map; deterministic GUIDs vs landing columns (§7.1) |
| M-ON-6 | Validation cost | Stage 2–4 duration on staged data; invariant checks per second in memory |
| M-ON-7 | End-to-end | Main batch for Small and Mid, Large once or extrapolated; forced kill and resume mid-run; re-run changes 0 rows |
| M-ON-8 | Interference | Interactive p95 and 429s on user calls, measured with a scripted user session while M-ON-7 runs |
| M-ON-9 | Side effects | Audit rows and log capacity growth (audit on and off); database growth and bytes per row; Dataverse search lag to findable; system job backlog; reconcile jobs' behaviour during the load |
| M-ON-10 | Documents | Uploads/s per container and per app; 429/503 counts; simple vs session upload by size band; migration API spike: duration per GB and per 10,000 files |
| M-ON-11 | Entitlement | Total create and update operations issued, to compare with the tenant's request pool (§11) |
| M-ON-12 | Rollback | Time to permanently delete a Mid batch |

The deliverable is `notes/volume-test.md` with the measurements against §10.2 and the decisions they settle (host confirmation, batch size, DOP, key strategy, second identity or not). The numbers go into the spec's NFRs as tested values. The rules engine reuses M-ON-2 to M-ON-5 for its docket build and measures only the build (its M3/M4).

## 11. Licensing and capacity

- **Power Platform request entitlement.** Every row in a bulk request counts as one request. Application users share one tenant-level pool, which is **25,000 requests per 24 hours** on a tenant with only Power Apps licences. A 2.4M-row onboarding is about 100 times that. Microsoft documents this as not enforced for Dataverse calls today, but "reserves the right to enforce" and points to the account team for "a custom solution" `[Research §3]`. In the Model 1 hosting model every customer's application users may draw on one pool. **Get Microsoft's written position before the first customer load** (D-ON-11).
- **Storage.** Database capacity for 2.4M+ rows, log capacity for audit, and file capacity if any documents land in Dataverse. Bytes per row are measured in M-ON-9. Check capacity per customer before each load, because the coming storage validation blocks environment operations when over 100% `[Research §10]`.
- **Audit.** Auditing on migrated tables writes an audit row per create into log capacity. Whether to switch organisation-level audit off for a pre-go-live load window is a customer and compliance decision (D-ON-12) `[Research §10]`.

## 12. Component justification (root CLAUDE.md §11), first pass

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IBulkRecordWriter` in `Spaarke.Dataverse` | `IGenericEntityService` (single create/upsert, update-many via `ExecuteTransaction`, ≤1,000) `[Code]` | Extends `Spaarke.Dataverse`; a new interface because bulk messages, chunk ledger and DOP control are a different contract from single-row calls | 2M+ single creates miss the window, or a bypass of the invariants |
| Invariant registry (`IRecordInvariant<T>`) | Invariant owners in the BFF (`RecordCreationService`, `CoreAncestorResolver`, `CreateTimeFieldMapping`, …) | **Moves** their pure checks to the shared library; the BFF calls the same registry, so no second implementation | The bulk path either skips invariants or copies them (ADR-002 violation) |
| Landing columns + alternate key on migrated tables | Ontology landing contract (deferred, ISS-007); `sprk_externalidentifier` (typed ids, not upsert keys on the target row) `[Code]` | Builds the deferred ontology contract rather than a new one | Re-runs duplicate rows; no provenance; no delta detection |
| `sprk_importbatch` table | `sprk_processingjob` (job/run rows, incl. intake run type 7) `[Code]` | A processing-job type was considered: it lacks the cutover date, approval, per-table counts and the release state the rules engine depends on, and a batch outlives its runs (one batch, many stage runs, which *are* processing jobs) | No rollback scope, no signal for the docket build, no audit of what was loaded |
| `Migration` value on `sprk_event.sprk_source` | `sprk_source` choice `[Code]` | Extends an existing choice | Events can't be told apart from live ones |
| `MigrationGuard` + consumer checks | None; no suppress flag exists `[Code]` | Extends each consumer | The onboarding storm (rules engine §8.4) |
| `Sprk.Onboarding.Job` (Container Apps Job) | BFF `IJobHandler` / `IScheduledJob`; `Sprk.Intake.EngineJob` `[Code]` | Same template as the intake engine job; BFF jobs rejected in §9.1 | The load runs inside the interactive host and breaks the interference guard |
| Mapping engine + definition format | Field Mapping Framework (record → record); Data CLI mapping YAML (unbuilt) `[Code]` | Adopts the Data CLI format; reuses `CreateTimeFieldMapping` for derived values (§6.1) | Hand-coded transforms per customer |
| Staging container | Stamp storage account | A container, not an account | Validation inside Dataverse at API cost |
| Batch admin endpoints (approve, release, roll back) | Admin endpoint groups in the BFF | New endpoints in an existing admin group | No identity-bound approval; no Decision Record |
| Source-shaped synthetic generator | Data CLI generator (demo scenarios) | Extends it (other repo) | No volume test with known answers |

## 13. Hot-path declaration

```xml
<hot-path-declaration>
  <bff-api>YES — Spaarke.Dataverse: IBulkRecordWriter, invariant registry, MigrationGuard (shared with the rules engine, D-DK-22); extraction of pure checks from RecordCreationService / CoreAncestorResolver / FieldMapping (write-path owners); batch admin endpoints (approve, release, roll back); MigrationGuard checks in the Communication engine, notifications/reminders, document profile pipeline and reconcile jobs; Service Bus contract for ImportBatchLoaded/Released/RolledBack</bff-api>
  <spaarke-ai>NO — R1 has no Console surface (operator works from scripts and model-driven views)</spaarke-ai>
  <ci-workflows>YES — build, test and image publish for src/server/services/Sprk.Onboarding.Job (pattern of Sprk.Intake.EngineJob); ArchTest for the MigrationGuard consumer list</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

## 14. Placement Justification

- **Load pipeline (stages 1–6): Container Apps Job per stamp.** F2 and F4 are material (§9.1) and no B signal applies. Costs accepted: one deployable per stamp (image, job definition, identity, staging container, CI), the same costs the intake engine job already pays. Tie-breaker: a Container Apps Job is fewer moving parts than Durable Task.
- **Bulk writer, invariant registry, guard: shared library `Spaarke.Dataverse`.** They must run in the job, the BFF and possibly the docket build's host, none of which may reference another's assembly.
- **Approve, release, roll back: BFF.** B1: the approver's identity goes into the Decision Record.
- **Suppression checks: BFF, inside each consumer.** B2.
- **Publish-size delta:** no new BFF package expected; measured per task against a fresh master build (root CLAUDE.md §10).
- **Owner approval (🔔):** the Container Apps Job per stamp, its dedicated managed identity, the staging container (D-ON-05, D-ON-06). Durable Task Scheduler only if Phase 0 shows it is needed.

## 15. ADR tensions

| # | ADR / rule | Tension | Proposed path |
|---|---|---|---|
| T1 | ADR-002 / write-path architecture (one server-side owner per invariant; WP-7 "sanctioned imports go through a BFF batch path … or a raw load followed by a reconciliation run") | The bulk path runs outside the BFF and needs the BFF's invariant owners | **B (amendment)**: amend WP-7 to sanction "a validate-then-bulk-write entry point in `Spaarke.Dataverse` that runs the owners' extracted checks, followed by a check-only reconcile run", and move the pure checks into the shared library (§7.3). Agree with the write-path owners; shared with the rules engine (D-DK-22) |
| T2 | ADR-052 | A new Container Apps Job host and a dedicated identity | **C (comply)**: placement recorded (§14); owner approval requested (D-ON-05). Not a conflict, an approval gate |
| T3 | ADR-028 (identity) | A dedicated migration application user and managed identity, possibly `prvOverrideCreatedOnCreatedBy` | **C** with security sign-off; time-boxed role removed after cutover |
| T4 | ADR-004 (job contract: ids only, idempotent) | Batch signals and stage runs | **C**: ids-only messages; idempotency by batch + table + chunk |
| T5 | ADR-024 (regarding) | Migrated children need the core-record regarding stamps | **C**: applied by `CoreAncestorResolver`'s extracted check (T1); verified by its reconcile job |
| T6 | ADR-015 (AI data governance) | AI-assisted mapping or dedupe would send customer data to a model; AI profiling of migrated documents | **C**: R1 uses deterministic mapping and dedupe; AI only per customer opt-in (D-ON-10) |
| T7 | Ontology decision "Ingestion = Option A, our own worker on `UpsertMultiple`" (ontology design §10 item 6); ADR-002 (no flows) | Dataflows, ADF or Fabric copy as loaders | **C**: not used as the product path; they bypass the write path, and are slower or need Fabric capacity `[Research §7]`. A customer's own ETL tool may produce the export files the pipeline stages (§6.5) |
| T8 | ADR-038 (testing) | The volume test is a measurement on a dev environment, not a CI test | **C**: CI covers the writer and invariants with unit and integration tests; the volume test is a Phase 0 deliverable with recorded numbers |
| T9 | Root CLAUDE.md §11 / reuse governance (over-promotion of shared packages) | New shared surface | **C**: added to the existing `Spaarke.Dataverse`, no new shared package; justified by three consumers (job, BFF, docket build) |

## 16. Dependencies and coordination

| Project | What we need / they need |
|---|---|
| `spaarke-rules-engine-r1` | Joint owner of the bulk write path (D-DK-22) and the batch contract (§8); consumes `ImportBatchLoaded`; shares the synthetic generator and M-ON-2 to M-ON-5 |
| `spaarke-ip-module-r1` | The IP target schema; must be stable before IP mapping (its §12.4); office-number normalisation and identity (its §5.3); classification validator (D-IP-12) as an invariant in the registry |
| Write-path owners (`DATAVERSE-WRITE-PATH-ARCHITECTURE.md`) | Agreement to extract pure checks (§7.3) and to amend WP-7 (T1) |
| `spaarke-ontology-platform-r1` | Landing contract columns (ISS-007, #1381); Signals ignore migrated events; terminology for "import batch" and "landing contract" (component model §3) |
| `spaarke-connect-integration-module-r1` | Same landing contract and bulk writer; `sprk_externalref` for reference-don't-copy documents |
| `customer-provisioning-orchestration-r1` | The job, identity and staging container in each stamp's Bicep; H12b `referenceDataPack = none` for customers who bring their taxonomy |
| `unified-access-control-r2` | Ownership and secure-record rules applied to migrated rows |
| Document pipeline owners | Profile and index pipeline skips migrated documents (D-ON-10) |
| `spaarke-data-cli` (other repo) | Source-shaped synthetic generator (§10.3); Phase 3 marked superseded |
| `spaarke-demo-data-setup-r1` | Pointer to this project in §1.2 |

## 17. Phasing

| Phase | Content | Exit |
|---|---|---|
| **0 — Decide and measure** | Owner decisions (§18); Microsoft's position on request entitlement; reserved-character test for alternate keys; synthetic Mid profile; bulk writer prototype on existing tables (`sprk_event`, `sprk_matter`, contacts); M-ON-1 to M-ON-12; SPE migration API spike | `notes/volume-test.md`; host and identity confirmed |
| **1 — Platform** | Landing columns and alternate keys; `sprk_importbatch`; `IBulkRecordWriter`; invariant extraction (T1); `MigrationGuard` and consumer checks; the job with stages 1–6; mapping engine; validation report; approve, release and roll-back endpoints | A Mid synthetic batch of generic records (organisations, contacts, matters, events, document metadata) loads within target and re-runs cleanly |
| **2 — Documents and cutover** | Document content leg (Graph upload; migration API if the spike passes); users map; pre-load and delta batches; rollback; retention | A rehearsal cutover end to end |
| **3 — IP records** | IP mapping templates once the IP schema lands; the handover to the docket build (`ImportBatchLoaded`) | Mid synthetic IP portfolio loaded; rules engine docket build runs from the signal |
| **4 — Sources and operators** | Source templates for the first design partners; operator runbook; later a Console screen and self-service for small loads | First real customer onboarding |

Phases 0 and 1 can start before the IP module's schema lands, because the largest table, `sprk_event` history, already exists `[Code]`.

## 18. Decisions for the owner

**Bold** = needed before `/design-to-spec`.

| ID | Decision | Recommendation |
|---|---|---|
| D-ON-01 | Project name; relation to the earlier Data CLI onboarding plan | **Decided (owner, 2026-12-07):** `spaarke-data-onboarding-r1`; supersedes Data CLI Phase 3; the Data CLI keeps demo data and becomes the volume-test generator |
| **D-ON-02** | Scope of R1 | All customer kinds and generic records first (Phases 1–2); IP records when the IP schema lands (Phase 3). Direct API extraction and self-service later |
| **D-ON-03** | Targets | Confirm §10.2: Mid Main batch ≤ 8 h, Large ≤ 48 h, Delta ≤ 1 h, interference guard as in the rules engine; and adopt the pre-load and delta pattern (§5.2) |
| **D-ON-04** | First source systems | Name the first one or two source systems (design partners), so Phase 4 templates and the Phase 0 synthetic export shape match a real system |
| **D-ON-05** | Host and identity | Container Apps Job per stamp with its own managed identity and a dedicated migration application user (🔔 ADR-052, ADR-028); the same identity profile for the rules engine's docket build, or the BFF's — decide once for both |
| **D-ON-06** | Staging store | A container in the existing stamp storage account, processed in-job; Azure SQL per onboarding only if Phase 0 shows in-job processing can't handle the Large profile |
| **D-ON-07** | Key strategy | Ontology landing columns + alternate key on every migrated table (builds ISS-007); deterministic GUIDs measured as the alternative |
| **D-ON-08** | Migration marker | `sprk_importbatch` lookup on every migrated table + a `Migration` value on `sprk_event.sprk_source`; no extra `recordsource` column. For "caller" invariants, the migration identity + the batch approver |
| **D-ON-09** | Performance environment | A dev environment sized and licensed like a customer production environment for Phase 0 (capacity and cost; not a trial) |
| **D-ON-10** | Migrated documents | Copy content to SPE for active records; for closed history, choose copy or Connect reference stub per customer. No AI profiling at load; opt-in throttled backfill with a cost estimate |
| **D-ON-11** | Request entitlement | Ask the Microsoft account team for a written position on a 2–10M-row onboarding against the tenant request pool before the first customer load |
| D-ON-12 | Audit and original dates | Keep audit on unless capacity forbids, decided per customer and recorded; set `overriddencreatedon` only where a view or rule needs it |
| D-ON-13 | Retention of staged customer data | Delete 30 days after the final batch is Released; the summary report stays on the batch |
| **D-ON-14** | Write-path amendment (T1) | Amend WP-7 and extract the owners' pure checks to `Spaarke.Dataverse`, agreed with the write-path owners and the rules engine |
| D-ON-15 | Operator experience in R1 | Scripts or CLI plus model-driven views; Console screen later |

## 19. Risks

| Risk | Mitigation |
|---|---|
| Throughput falls short of the window | Phase 0 measures before any commitment; pre-load and delta; tune batch size and DOP; pre-resolve lookups to GUIDs; second identity with sign-off `[Research §12]` |
| Microsoft enforces the request entitlement during a load | Written position first (D-ON-11); add-on capacity in the commercial model; spread loads over days |
| Invariant extraction stalls (T1) | Reconcile-only fallback per owner (§7.3); start with the owners the first tables need |
| The document leg dominates the window | Pre-load documents weeks ahead; migration API spike; reference-don't-copy for history |
| IP schema changes after mapping starts | IP mapping only in Phase 3, after the IP schema is stable (IP module §12.4) |
| Imported history fires as live work | `MigrationGuard` in every consumer, ArchTest-enforced; batches stay suppressed until Released |
| Bad source data | Validation outside Dataverse; customer sign-off on the report; rows that fail never land |
| Customer data leaks to dev, logs or AI | Staging in the stamp only; ids-only logs and messages; no AI without opt-in; deletion after retention |
| Alternate-key index build on a populated table takes hours | Keys created on empty tables in Phase 1; status checked before load |
| A failed batch keeps consuming storage | Permanent bulk delete on rollback `[Research §10]` |
| Dataverse search or rollups lag behind the load | Measured (M-ON-9); "ready for users" only after search catches up |

## 20. Open questions

1. How many documents, and how many GB, does the reference firm have?
2. What are the multipliers in §10.1 (families, parties, classes, links, old docket) for a real portfolio? Counts only, from design partners.
3. How many web servers does a new customer production environment get (DOP hint)?
4. Does the reserved-character restriction apply to SDK key attributes and to `@odata.id` inside `UpsertMultiple`? `[Research open question 4]`
5. What are the SharePoint Embedded migration API's throughput and job limits, and is it generally available? `[Research open question 6]`
6. Which BFF invariant owners need request context and so cannot become pure checks? An inventory is the first Phase 1 task.
