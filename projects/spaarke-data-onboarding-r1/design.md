# Spaarke Data Onboarding R1 — Design (v0.2, owner decisions folded in)

> **Status**: Owner decisions folded in, 2026-12-07. Not yet through `/design-to-spec`.
> **Change log**:
> - v0.1 (2026-12-07): initial draft.
> - v0.2 (2026-12-07, owner answers to §18):
>   - Scope confirmed, with **easy extension** as a design requirement (§6.6).
>   - Targets confirmed, pending research into what Dataverse throughput to expect (§10.2).
>   - Source systems not yet defined, so the source side stays generic (§6.5).
>   - Host and identity approved.
>   - **Staging supports both** Blob in-job and a **dedicated customer SQL repository** that the customer can keep using (§9.2, D-ON-06).
>   - **Keys plus mapping and transformation lineage**, so records can be traced and updated easily (§7.5, D-ON-07).
>   - **Document and file content moved out to r2.** R1 migrates only what the source database holds about documents (§9.3, D-ON-10).
>   - D-ON-08, D-ON-09, D-ON-11 and D-ON-14 accepted.
>   - The other open items follow the recommendations: D-ON-12, D-ON-13, D-ON-15 and the new D-ON-16. D-ON-04 (first source systems) stays open until Phase 4.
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

1. **One import pipeline for every customer kind.** Law firms and corporate legal departments; matters, projects, organisations and contacts, document records as the source database holds them (metadata, links, references), events and history, and IP records. Not IP-only.
2. **Easy to extend** (owner, 2026-12-07: "this is important"). A new target table, record domain, source format or transform is added by **registering** it, without changing the pipeline (§6.6).
3. **Traceable and easy to update.** Every loaded value can be traced to its source row, its mapping version and the rule that produced it. A corrected mapping or source value updates exactly the affected records (§7.5).
4. **Extract, transform, validate, then load.** Pull from the customer's exports or source system, map to Spaarke's Dataverse schema, check every row before writing, and produce a validation report the customer signs off.
5. **A batch contract.** Every migrated record carries its source key and import batch. Per-record triggers ignore migrated records. A batch is signalled as loaded and validated, and the rules engine's docket build starts only from that signal (rules engine §8.4, D-DK-26).
6. **A shared bulk write path** in `Spaarke.Dataverse`: validate, then bulk-write, under the same invariants as the BFF write path (ADR-002). Built once and shared with the rules engine's docket build (D-DK-22).
7. **Measured volume.** Meet the overnight and weekend targets, proven by a volume test on a dev environment with synthetic data, against measures and thresholds written down first (§10).
8. **Re-runnable and reversible.** Any batch can be re-run without duplicates and rolled back as a unit.

**Non-goals (R1)**

- **Docket build.** Creating the open deadlines at cutover is the rules engine's (§8.4 there). This project hands it a loaded, validated batch.
- **Continuous sync with a live external system.** That is Spaarke Connect (`spaarke-connect-integration-module-r1`). Onboarding is a one-off move plus deltas up to cutover. The two share the landing contract (§7.1) and the bulk write path.
- **The IP record model itself.** That is `spaarke-ip-module-r1`. This project imports into it once its schema is stable (IP module §12.4).
- **Customer self-service import UI.** R1 is operated by Spaarke's onboarding team (§9.6). A self-service screen for small loads is a later release.
- **Demo data.** It stays in the Data CLI (§3).
- **Document and file content** (owner, 2026-12-07, D-ON-10). Moving the files themselves into SharePoint Embedded is a project of its own and goes to **r2**, because files usually come from a different source than the system of record (a DMS, file shares, email archives). R1 migrates whatever the source database holds about documents: metadata rows, links, external references and reference data (§9.3).
- **Exporting out of Spaarke**, and moving data between Spaarke environments.

## 3. Prior work and what this project supersedes (D-ON-01)

The owner asked for a repository search before starting, because an earlier project covered part of this ground. Findings `[Code]`:

| Prior work | What it planned | State on 2026-12-07 | Relation to this project |
|---|---|---|---|
| `projects/spaarke-demo-data-setup-r1/design.md` (Feb 2026; board issue #1218, open, registered only) | The **Spaarke Data CLI**, a separate Node.js repo serving four uses: internal demo, tailored demo, **customer onboarding**, environment refresh | Design only | Keeps demo data and environment refresh. Its onboarding use moves here |
| `spaarke-data-cli` repo, `projects/phase-3-onboarding-distribution/spec.md` | `onboard` command; CSV and Excel adapters; YAML mapping file (column to field, option-set value maps, lookups by name); auto-mapping; `--dry-run`; `schema diff`; loading through `pac data import` and the Web API from an operator's machine | **Not built.** `src/adapters`, `src/core` and `src/loaders` are empty; Phase 0 shows 0 of 10 tasks; last commit May 2026 | **Superseded** (owner, 2026-12-07) |
| `spaarke-data-cli` Phases 0–2 | Synthetic legal data generator and demo scenario loader (PowerShell scripts work today for scenario 1) | Partly built | **Reused** as the synthetic data generator for the volume test (§10.3) |
| `spaarke-ontology-platform-r1` | "Ingestion = Option A: our own worker on `UpsertMultiple`" (design §10 item 6); landing-contract columns `sourcesystem`, `sourceid`, `sourceetag`, `sourceasof` | Columns deferred by D-50; ISS-007, issue #1381, unscheduled | **Adopted**: this project builds the landing contract (§7.1) and so closes ISS-007 for the tables it touches |
| `spaarke-connect-integration-module-r1` | External documents as references (`sprk_externalref` stubs), a "migration on-ramp" that promotes a stub to a managed document, alternate key on matter | Design only | Shares the landing contract and the bulk write path; its `sprk_externalref` stubs are a candidate target for the document links R1 migrates, and the r2 file project builds on its migration on-ramp (§9.3) |
| Provisioning H12b | Seeds the starter taxonomy; `referenceDataPack = none` for "a customer who brings its own taxonomy by data migration" (`docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`) | Built | This project is that data migration: a customer's own taxonomy is the first load stage (§6.2) |

**What carries over from the Data CLI's Phase 3:** the mapping-file idea and its YAML shape (`mappings/_template.yaml`), the dry run, the schema-diff check before a load, and the "preview the mapping" step. **What does not:** the CMT/`pac data` loader, writing from an operator's laptop with `az login`, the Node runtime for the load, the OpenClaw harvester, the Computer Use validator and npm distribution. The load needs the .NET invariants (§7), a governed identity (§9.4) and hours of unattended running (§9).

**Housekeeping:**
- **Done on this branch:** a superseded note pointing here, in `projects/spaarke-demo-data-setup-r1/design.md` §1.2.
- **Pending:** a superseded notice at the top of `spaarke-data-cli/projects/phase-3-onboarding-distribution/spec.md`. That file is in another repository whose working tree holds someone's uncommitted change, so the edit is left for the owner to approve. The spec is marked, not deleted, because its mapping-file idea carries over.

## 4. Design stance in one paragraph

Onboarding is a **pipeline of separate, re-runnable stages with a human gate before anything touches Dataverse**: extract the customer's data into a staging area outside Dataverse, map and transform it there, validate every row and produce a report, get the customer's sign-off, then bulk-load through **one validate-then-bulk-write entry point in `Spaarke.Dataverse`** that applies the same invariants as the BFF write path. Every migrated row carries a **source key** (the ontology's landing contract) and an **import batch**. That makes the load idempotent (upsert by key), reversible (delete by batch) and quiet: the platform's reactive consumers skip migrated rows. A **lineage record** ties every loaded row to its source row, its mapping version and the rules applied, so a fix to the mapping or the source updates exactly the affected records. Every part that varies (source formats, target tables, transform functions, quality rules) is **registered, not coded into the pipeline**, so a new domain is an addition. Staging and validation happen outside Dataverse because a standard-table bulk request rolls back entirely on one bad row and Dataverse API limits make every round trip expensive `[Research §1, §4]`. Writing uses `UpsertMultiple` / `CreateMultiple` at the server's recommended parallelism, as a dedicated migration identity, from a **Container Apps Job** in the customer's stamp, following the intake engine job's precedent. Staging is either Blob storage processed in the job or a **dedicated SQL repository** per customer, which the customer can keep using after go-live. A **pre-load and delta** pattern keeps the cutover window short: closed matters and their history load days before cutover, and only the changes load on the night. Throughput and licensing are measured in Phase 0 before anything is committed to a customer. File content is r2.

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
| **Pre-load** | 1–3 weeks before cutover | Reference data, organisations, contacts, users map; **closed** matters and IP rights (31% of the reference firm) with their history and document records | Most rows move without time pressure. The customer checks them in a test view |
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
7. **Document records**: `sprk_document` rows with what the source holds (metadata, links, external references). No file content in R1 (§9.3).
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
- **No source system is named yet** (owner, 2026-12-07, D-ON-04 open). So R1 builds the generic side only:
  - format adapters for CSV, Excel, JSON and a restored SQL database;
  - a **Spaarke canonical import format**: one documented file layout per target table, which any customer or partner tool can produce;
  - the template mechanism, empty until a source is chosen.
- The first named source system adds a template, not code, unless its export format is new (§6.6). Typical candidates are the IP management and practice management systems that mid-sized firms and corporate departments run `[Judgment]`.
- **Direct API extraction** from a live source system is not in R1. When it comes, it uses the Connect contract rather than a second connector framework.
- The Helios (HIPC) inventory in the IP module (`notes/helios-ip-record-structure-inventory.md`) is a worked example of a source schema. Phase 0 uses it to check that the mapping definition can express a real IP system `[Code]`.

### 6.6 Extensibility (owner requirement)

The owner's test for this design is that adding a domain, a table, a source or a rule is **easy**. So nothing that varies by customer or domain is written into the pipeline itself. Each kind of variation has a registry and a contract:

| To add… | You register… | The pipeline does the rest |
|---|---|---|
| **A target table** (e.g. a new IP child table, `sprk_invoice` history, a future domain) | A **table descriptor**: logical name, landing columns present, alternate key, parent lookups (for load order), create-time derivations, and the invariants that apply | Load ordering (§6.2), key handling, chunking, lineage, verify, rollback, suppression |
| **A domain** (IP, eBilling, contracts, …) | A set of table descriptors, plus its invariants in the registry (§7.3), plus a canonical-format section | Same pipeline, same report, same batch contract. The IP module is the first domain added this way (Phase 3) |
| **A source format** | A **source adapter** (`ISourceAdapter`: read schema, stream rows into staging) | Profiling, mapping, validation |
| **A source system** | A **source template**: a starter mapping definition and its code lists | Reused for every customer on that system |
| **A transform** | A **named function** in the closed function list, with a test | Available to every mapping definition |
| **A quality rule** | A rule in the quality-rule set (declarative: required, range, cross-field, dedupe key, survivorship) | Applied in stage 4 and shown in the report |
| **An invariant** | An `IRecordInvariant<TRow>` owned by the table's write-path owner | Applied identically by the BFF single-record path and the bulk writer |

Rules that keep it easy:

- **Descriptors are data, checked by tests.** A unit test loads every registered descriptor against the solution's table metadata. A missing column, key or lookup fails CI, not a customer load.
- **The pipeline never branches on a table or domain name.** An ArchTest scans the job project for table logical names outside descriptors `[Judgment]`.
- **The canonical format is generated** from the descriptors, so it cannot drift from what the loader accepts.
- **Ownership:** a domain project (IP module, eBilling, …) owns its descriptors and invariants. This project owns the pipeline, the registries and their contracts.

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
- **Keys, and possibly deterministic GUIDs as well** (owner, 2026-12-07: "probably keys; but maybe both"). The landing columns and alternate key are **always** present, because tracing and updating records depends on them (§7.5). On top of that, the loader *may* set each new row's primary key to a deterministic GUID derived from source system + source id. Then a child can bind to its parent without an alternate-key lookup. The catch is that Microsoft notes system-assigned GUIDs suit the index better `[Research §5]`. Phase 0 measures load speed with and without deterministic GUIDs (M-ON-5) and keeps them only if they are measurably faster (D-ON-07).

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

### 7.5 Lineage: tracing the mapping and updating records (owner requirement)

The owner's requirement: "IMPORTANT that we can track the data mapping and transformation and easily update records."

**What is recorded**

| Item | Where | Holds |
|---|---|---|
| Mapping definition version | Staging store and the batch row | Every mapping definition is versioned and hashed. A batch pins one version, and a change makes a new version with a diff |
| **Lineage record**, one per loaded row | Staging store (the SQL repository when present, §9.2), **not Dataverse** | Target table and key (`sprk_sourcesystem` + `sprk_sourceid`), batch, mapping version, source row hash, **the values sent**, and for each field the rule that produced it and the source columns it read |
| Landing columns and batch | On the Dataverse row (§7.1) | The join from any Spaarke record back to its lineage |
| Report and approval | Batch row (§8.1) | What was approved, and by whom |

At about 2.5M rows the lineage is a few GB, which is why it lives in staging and not in Dataverse, where it would double the load `[Judgment]`.

**How records are updated**

| Situation | What happens |
|---|---|
| **The mapping was wrong** (a code list value, a transform) | Edit the mapping, which makes a new version. Stages 3–4 re-run on the staged data, which costs no Dataverse writes. Comparing against lineage finds exactly the rows whose mapped values change. A **Correction batch** upserts only those rows by key. The report shows field-level before and after |
| **A source value was wrong** | Re-extract, or patch the staged row with a recorded reason. Then the same as above |
| **A targeted fix** ("every right whose status came from source code `ABN`") | Select through lineage (by rule, source column or value), then a Correction batch |
| **Users have edited the record since it loaded** | Before writing, the correction compares the current Dataverse value with the value lineage says was loaded. A field a user has changed is **not overwritten**. It is listed as a conflict for a human, unless the operator forces it with a reason |
| **Where did this value come from?** | Look up the record's source key in lineage: source row, rule and mapping version. In R1 the operator does this. With a SQL repository the customer can query it directly. A "data origin" panel on the record is a later option |

- Every update goes through the same pipeline, gate and bulk writer as the first load. There is no separate "fix-up script" path.
- Lineage is kept for as long as the staging store is (§9.2). With the customer SQL repository it lasts as long as the customer keeps the repository.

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
| **Document create → profile → index pipeline** | Runs per new document | **Not run for migrated document records.** They have no file in R1 (§9.3). When r2 adds files, AI profiling of tens of thousands of historical documents is a cost decision, not a side effect |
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

**Both kinds of store are supported** behind one interface, `IStagingStore` (owner, 2026-12-07, D-ON-06): "we probably need to support both; the 'SQL per onboarding' allows a dedicated customer repository that can be used more directly and on an ongoing basis by the customer".

| | **Blob, processed in the job** | **Customer SQL repository** |
|---|---|---|
| What | A container in the existing stamp storage account. Staged data as columnar files; the job processes them in memory or with an embedded columnar engine | An Azure SQL Database per customer in the customer's stamp, holding raw extracts, mapped rows, lineage (§7.5), the run ledger and reports in separate schemas |
| Precedent | `infrastructure/bicep/modules/intake-staging-storage.bicep`: a stamp-private container with a lifecycle delete rule over the existing account `[Code]` | None in Spaarke. A new Azure resource type per stamp |
| Best for | Small and mid-sized loads with no need to keep the data; fewest moving parts | Large loads (set-based validation, dedupe and lineage queries in SQL); customers who want to **keep and use** their migrated data |
| After go-live | Deleted after retention (D-ON-13) | **Kept as the customer's own repository** for as long as they choose |
| Approval | None beyond the container | 🔔 New Azure resource per stamp; provisioning Bicep in `customer-provisioning-orchestration-r1` |

**The customer SQL repository, used after go-live:**
- **Lineage and "where did this come from"** (§7.5), queryable by the customer's own staff.
- **The legacy data in full**, including source columns that were never mapped into Spaarke. A later mapping can bring them in without a fresh export.
- **Reconciliation and audit**: proof of what moved, and when.
- **Corrections and later loads** (Correction batches, a second source system) without re-staging.
- **Reporting** on legacy history alongside Spaarke data. Analytics across both is a later option, outside this project.

**Rules for the repository:**
- It is **not a system of record**. Dataverse is. The customer has read-only access; changes to Spaarke data still go through the pipeline and its gate.
- Entra-only authentication: no SQL logins, and no secrets (ADR-028). Customer access is through an Entra group the customer administers.
- It lives in the customer's stamp and region. It fits Model 2 (the customer's own subscription) naturally. In Model 1 it sits in Spaarke's subscription, per customer, and is billed to that customer (D-ON-16).
- It is deleted when the customer offboards, or earlier at their request.

**Common rules:**
- Staging is in the customer's stamp, in the customer's region, in both tenancy models. Customer data never leaves the stamp, and never reaches dev or CI.
- Which store is the default for a customer who doesn't ask for a repository is decided by measurement. Phase 0 runs the Mid profile through both (M-ON-6). The pipeline code is the same; only the `IStagingStore` implementation differs.
- **Retention (D-ON-13):** Blob staging is deleted 30 days after the final batch is Released, with the summary report kept on the batch row. The SQL repository follows the customer's choice. Both follow the owner's rule to delete obsolete artifacts rather than keep copies.

### 9.3 Documents: records in R1, files in r2 (D-ON-10)

**Decided (owner, 2026-12-07):** moving files is "a project in itself", usually from different sources than the system of record. R1 migrates **whatever the source database holds** about documents, and nothing more:

| In R1 | Out of R1 (r2) |
|---|---|
| Document records as rows: title, type, dates, author as recorded, the matter or right they belong to | File content into SharePoint Embedded |
| Links and references the database holds: a DMS document id, a file path, a URL. Stored as data on the record, or as a Connect `sprk_externalref` stub if that table exists by then | Reading files from a DMS, file shares or email archives |
| Reference data: document types, categories | AI profiling or indexing of migrated files |
| | Matching file content to the records R1 loaded |

- A migrated document record has **no SPE file**. It must be marked so (its `sprk_importbatch`, and a "content not migrated" state, D-ON-10), so that no UI or job tries to open, profile or index a file that is not there. This is one of the `MigrationGuard` consumers (§8.4).
- **What r2 inherits from R1:** the landing keys on document records, so r2 can attach each file to the right record by source id; the lineage (§7.5); the batch contract; and the research already done on the SPE side `[Research §9]`. That covers Graph upload limits (3,000 resource units per minute per container, 12,000 per app per tenant), upload sessions, the SharePoint Embedded migration API, and "reference, don't copy" through Connect.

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
| Document records (metadata and links only; no files in R1) | `[Open]` | Missing input; likely 100,000s |
| **Total Dataverse rows** | **~2.4–2.8 million** plus document records | |
| Large firm | ~5× mid (to be confirmed) | `[Open]` |

### 10.2 Targets (owner-confirmed 2026-12-07, D-ON-03)

The owner confirmed these targets, adding: "we need to do research to understand Dataverse expectations". The targets are what the customer is promised. **What Dataverse can actually deliver for Spaarke's tables is the open question.** Phase 0 answers it in two steps before any customer commitment:

1. **Expectation research.** The research note already gives the documented limits and arithmetic `[Research §3, §12]`. What it could not find is a realistic per-row cost and a web-server count for an environment like a customer's. Phase 0 asks Microsoft for reference throughput figures for bulk messages on custom tables, through the account team or FastTrack, in the same conversation as D-ON-11. It also collects published case figures and partner experience, and records them in `notes/dataverse-throughput-expectations.md`.
2. **Measurement.** The volume test (§10.4) measures the real numbers on a customer-sized environment. Where research and measurement disagree, the measurement wins, and the targets are revisited with the owner before the spec.

| Target | Proposed |
|---|---|
| Mid-sized: Main batch, approved → Verified | ≤ 8 h (overnight) |
| Large: Main batch, approved → Verified | ≤ 48 h (weekend) |
| Delta batch at cutover | ≤ 1 h for both profiles |
| Pre-load (closed records, their history, document records) | No hard window; ≤ 5 days elapsed |
| Correction batch from a mapping change (§7.5) | Re-map and diff ≤ 1 h for mid-sized; load time in proportion to changed rows only |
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
| M-ON-6 | Validation cost and staging store | Stage 2–4 duration on staged data for **both** stores (Blob in-job and the SQL repository); invariant checks per second in memory; lineage size per row |
| M-ON-7 | End-to-end | Main batch for Small and Mid, Large once or extrapolated; forced kill and resume mid-run; re-run changes 0 rows |
| M-ON-8 | Interference | Interactive p95 and 429s on user calls, measured with a scripted user session while M-ON-7 runs |
| M-ON-9 | Side effects | Audit rows and log capacity growth (audit on and off); database growth and bytes per row; Dataverse search lag to findable; system job backlog; reconcile jobs' behaviour during the load |
| M-ON-10 | Correction batch | Change one code-list value that touches ~5% of rows; time to re-map, diff against lineage and upsert only the changed rows; user-edited fields detected and left alone (§7.5) |
| M-ON-11 | Entitlement | Total create and update operations issued, to compare with the tenant's request pool (§11) |
| M-ON-12 | Rollback | Time to permanently delete a Mid batch |

The deliverable is `notes/volume-test.md` with the measurements against §10.2 and the decisions they settle (host confirmation, batch size, DOP, key strategy, second identity or not). The numbers go into the spec's NFRs as tested values. The rules engine reuses M-ON-2 to M-ON-5 for its docket build and measures only the build (its M3/M4).

## 11. Licensing and capacity

- **Power Platform request entitlement, in plain terms.** There are two kinds of limit:
  - **Speed limits (service protection).** Dataverse slows a caller down if it sends too much too fast. These are enforced today, and the bulk writer is built around them (§7.2).
  - **Daily allowance (request entitlement).** Each licence comes with a number of Dataverse requests per 24 hours. For background identities such as our migration identity, the whole tenant shares one allowance. This is a licensing quota, not a speed limit.

  Microsoft currently does not enforce the daily allowance for Dataverse calls, but says it may. An onboarding uses far more than the allowance in one night. So before the first real load we want Microsoft's written confirmation that a one-off onboarding at this scale is acceptable, or what capacity to buy. The details: every row in a bulk request counts as one request, and application users share one tenant-level pool, which is **25,000 requests per 24 hours** on a tenant with only Power Apps licences. A 2.4M-row onboarding is about 100 times that. Microsoft documents this as not enforced for Dataverse calls today, but "reserves the right to enforce" and points to the account team for "a custom solution" `[Research §3]`. In the Model 1 hosting model every customer's application users may draw on one pool. **Get Microsoft's written position before the first customer load** (D-ON-11).
- **Storage.** Database capacity for 2.4M+ rows, and log capacity for audit. No Dataverse file capacity, since no files move in R1. Bytes per row are measured in M-ON-9. Check capacity per customer before each load, because the coming storage validation blocks environment operations when over 100% `[Research §10]`.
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
| `IStagingStore` with a Blob implementation (a container) | Stamp storage account; intake staging container module `[Code]` | A container, not an account; copies the intake module | Validation inside Dataverse at API cost |
| `IStagingStore` SQL implementation: **customer SQL repository** (Azure SQL Database per customer) | None | No existing Spaarke store holds a customer's legacy data and lineage for them to query | Owner requirement (D-ON-06): no dedicated repository the customer can use after go-live; large-customer validation and lineage queries without set-based processing |
| Lineage records and mapping versions (§7.5) | Run ledger (this project); `sprk_storedfile` for reports | Lives in the staging store with the ledger; nothing new in Dataverse | Owner requirement (D-ON-07): values can't be traced to their source and rule; a mapping fix means a full reload or hand edits |
| Registries: table descriptors, source adapters, transform functions, quality rules (§6.6) | Field Mapping Framework profiles (record → record); provisioning reference packs (`table`, `entitySet`, `match: naturalKey`) `[Code]` | Table descriptors borrow the reference-pack row shape; a registry per kind of variation | Owner requirement (D-ON-02): every new domain or table changes the pipeline |
| Batch admin endpoints (approve, release, roll back) | Admin endpoint groups in the BFF | New endpoints in an existing admin group | No identity-bound approval; no Decision Record |
| Source-shaped synthetic generator | Data CLI generator (demo scenarios) | Extends it (other repo) | No volume test with known answers |

## 13. Hot-path declaration

```xml
<hot-path-declaration>
  <bff-api>YES — Spaarke.Dataverse: IBulkRecordWriter, invariant registry, MigrationGuard (shared with the rules engine, D-DK-22); extraction of pure checks from RecordCreationService / CoreAncestorResolver / FieldMapping (write-path owners); batch admin endpoints (approve, release, roll back); MigrationGuard checks in the Communication engine, notifications/reminders, document profile pipeline (records without files) and reconcile jobs; Service Bus contract for ImportBatchLoaded/Released/RolledBack</bff-api>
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
- **Staging: Blob container (default) or customer SQL repository (per customer).** The same pipeline code runs against either through `IStagingStore` (§9.2). The SQL repository is a stamp resource, not a host: it runs no code and holds staging, lineage and the customer's legacy data.
- **Owner approval (🔔):**
  - **Approved 2026-12-07 (D-ON-05):** the Container Apps Job per stamp, its dedicated managed identity and the dedicated migration application user. ADR-028 security sign-off is still recorded at spec time.
  - **Requested:** the Azure SQL Database per customer for the repository option (D-ON-06). Durable Task Scheduler only if Phase 0 shows it is needed.

## 15. ADR tensions

| # | ADR / rule | Tension | Proposed path |
|---|---|---|---|
| T1 | ADR-002 / write-path architecture (one server-side owner per invariant; WP-7 "sanctioned imports go through a BFF batch path … or a raw load followed by a reconciliation run") | The bulk path runs outside the BFF and needs the BFF's invariant owners | **B (amendment)**: amend WP-7 to sanction "a validate-then-bulk-write entry point in `Spaarke.Dataverse` that runs the owners' extracted checks, followed by a check-only reconcile run", and move the pure checks into the shared library (§7.3). Agree with the write-path owners; shared with the rules engine (D-DK-22) |
| T2 | ADR-052 | A new Container Apps Job host and a dedicated identity | **C (comply)**: placement recorded (§14); owner approved 2026-12-07 (D-ON-05). Not a conflict, an approval gate |
| T2a | ADR-028 (no secrets) and the provisioning constraints | A new per-customer Azure SQL Database (the repository option) | **C**: Entra-only authentication, no SQL logins or secrets; provisioned through the stamp's Bicep by `customer-provisioning-orchestration-r1`; owner approval for the new resource type (D-ON-06) |
| T3 | ADR-028 (identity) | A dedicated migration application user and managed identity, possibly `prvOverrideCreatedOnCreatedBy` | **C** with security sign-off; time-boxed role removed after cutover |
| T4 | ADR-004 (job contract: ids only, idempotent) | Batch signals and stage runs | **C**: ids-only messages; idempotency by batch + table + chunk |
| T5 | ADR-024 (regarding) | Migrated children need the core-record regarding stamps | **C**: applied by `CoreAncestorResolver`'s extracted check (T1); verified by its reconcile job |
| T6 | ADR-015 (AI data governance) | AI-assisted mapping or dedupe would send customer data to a model | **C**: R1 uses deterministic mapping and dedupe; AI only per customer opt-in. No files move in R1, so no AI profiling of migrated files (r2) |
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
| `spaarke-connect-integration-module-r1` | Same landing contract and bulk writer; `sprk_externalref` as a possible target for migrated document links |
| `customer-provisioning-orchestration-r1` | The job, identity, staging container and (per customer) the SQL repository in each stamp's Bicep; H12b `referenceDataPack = none` for customers who bring their taxonomy |
| `unified-access-control-r2` | Ownership and secure-record rules applied to migrated rows |
| Document pipeline owners | Profile and index pipeline skips migrated document records, which have no file (§9.3) |
| **`spaarke-data-onboarding-r2`** (future: document and file migration) | Files from DMS, file shares or archives into SPE, attached to R1's document records by source key; builds on R1's lineage and batch contract and the SPE research `[Research §9]` |
| Domain projects (IP module, eBilling, …) | Own their table descriptors and invariants in this project's registries (§6.6) |
| `spaarke-data-cli` (other repo) | Source-shaped synthetic generator (§10.3); Phase 3 marked superseded |
| `spaarke-demo-data-setup-r1` | Pointer to this project in §1.2 |

## 17. Phasing

| Phase | Content | Exit |
|---|---|---|
| **0 — Research and measure** | Dataverse expectation research (§10.2); Microsoft's position on the request entitlement (D-ON-11); reserved-character test for alternate keys; synthetic Mid profile in the canonical format; bulk writer prototype on existing tables (`sprk_event`, `sprk_matter`, contacts); both staging stores; M-ON-1 to M-ON-12 | `notes/dataverse-throughput-expectations.md` and `notes/volume-test.md`; targets reconfirmed; default staging store and key strategy settled |
| **1 — Platform** | Landing columns and alternate keys; `sprk_importbatch`; `IBulkRecordWriter`; invariant extraction (T1); `MigrationGuard` and consumer checks; registries and table descriptors (§6.6); the job with stages 1–6; `IStagingStore` (Blob and SQL); mapping engine with versioning; lineage (§7.5); validation report; approve, release and roll-back endpoints | A Mid synthetic batch of generic records (organisations, contacts, matters, events, document records) loads within target, re-runs cleanly, and a mapping change produces a correct Correction batch |
| **2 — Cutover** | Users map; pre-load, main and delta batches; rollback; user-edit conflict detection; retention; the customer repository's access model | A rehearsal cutover end to end |
| **3 — IP records** | IP table descriptors and invariants (registered by the IP module, §6.6) once its schema lands; the handover to the docket build (`ImportBatchLoaded`) | Mid synthetic IP portfolio loaded; rules engine docket build runs from the signal |
| **4 — Sources and operators** | Source templates for the first named source systems (D-ON-04); operator runbook; later a Console screen and self-service for small loads | First real customer onboarding |
| **r2** | Document and file migration (§9.3) | Separate design |

Phases 0 and 1 can start before the IP module's schema lands, because the largest table, `sprk_event` history, already exists `[Code]`.

## 18. Decisions for the owner

**Bold** = needed before `/design-to-spec`.

| ID | Decision | Recommendation |
|---|---|---|
| D-ON-01 | Project name; relation to the earlier Data CLI onboarding plan | **Decided (owner, 2026-12-07):** `spaarke-data-onboarding-r1`; supersedes Data CLI Phase 3; the Data CLI keeps demo data and becomes the volume-test generator |
| D-ON-02 | Scope of R1 | **Decided (owner, 2026-12-07):** all customer kinds and generic records first; IP records when the IP schema lands. **Easy extension is a requirement**, met by registries (§6.6). Direct API extraction and self-service later |
| D-ON-03 | Targets | **Decided (owner, 2026-12-07):** Mid Main batch ≤ 8 h, Large ≤ 48 h, Delta ≤ 1 h, the rules engine's interference guard, and the pre-load and delta pattern. **Condition:** research what Dataverse can be expected to deliver, then measure; targets are revisited if the evidence disagrees (§10.2) |
| D-ON-04 | First source systems | **Open (owner, 2026-12-07: not defined yet).** R1 builds the generic side (format adapters, the canonical import format, the template mechanism); the first named system adds a template (§6.5). Needed before Phase 4, not before the spec |
| D-ON-05 | Host and identity | **Decided (owner, 2026-12-07):** Container Apps Job per stamp with its own managed identity and a dedicated migration application user. Still to align with the rules engine: whether its docket build uses the same identity profile (its D-DK-22) |
| D-ON-06 | Staging store | **Decided (owner, 2026-12-07): support both** behind `IStagingStore`. Blob in-job is the low-cost default; a **customer SQL repository** is offered per customer and can stay in use after go-live (§9.2). Phase 0 measures which is faster. 🔔 The Azure SQL resource type needs owner approval when the spec lands |
| D-ON-07 | Keys and lineage | **Decided (owner, 2026-12-07):** landing columns + alternate key on every migrated table (builds ISS-007), **plus lineage** of mapping and transformation so records can be traced and updated easily (§7.5). Deterministic GUIDs may be used as well if M-ON-5 shows a gain |
| D-ON-08 | Migration marker | **Decided (owner, 2026-12-07):** `sprk_importbatch` lookup on every migrated table + a `Migration` value on `sprk_event.sprk_source`; for "caller" invariants, the migration identity + the batch approver |
| D-ON-09 | Performance environment | **Decided (owner, 2026-12-07):** a dev environment sized and licensed like a customer production environment for Phase 0 |
| D-ON-10 | Documents | **Decided (owner, 2026-12-07):** files and their content are **r2**. R1 migrates what the source database holds about documents: records, links, references, reference data (§9.3) |
| D-ON-11 | Request entitlement | **Decided (owner, 2026-12-07):** ask Microsoft for a written position before the first customer load (explained in §11). Who contacts the account team is to be named |
| D-ON-12 | Audit and original dates | **Decided (owner, 2026-12-07, per recommendation):** keep audit on unless capacity forbids, decided per customer and recorded; set `overriddencreatedon` only where a view or rule needs it |
| D-ON-13 | Retention of staged customer data | **Decided (owner, 2026-12-07, per recommendation):** Blob staging deleted 30 days after the final batch is Released, keeping the summary report on the batch; the SQL repository kept for as long as the customer chooses and deleted at offboarding |
| D-ON-16 | Customer SQL repository in Model 1 | **Decided (owner, 2026-12-07, per recommendation):** in Model 1 the repository is per customer in Spaarke's subscription, billed to that customer; access through an Entra group the customer's named administrator manages |
| D-ON-14 | Write-path amendment (T1) | **Decided (owner, 2026-12-07):** amend WP-7 and extract the owners' pure checks to `Spaarke.Dataverse`, agreed with the write-path owners and the rules engine |
| D-ON-15 | Operator experience in R1 | **Decided (owner, 2026-12-07, per recommendation):** scripts or CLI plus model-driven views; Console screen later |

## 19. Risks

| Risk | Mitigation |
|---|---|
| Throughput falls short of the window | Phase 0 measures before any commitment; pre-load and delta; tune batch size and DOP; pre-resolve lookups to GUIDs; second identity with sign-off `[Research §12]` |
| Microsoft enforces the request entitlement during a load | Written position first (D-ON-11); add-on capacity in the commercial model; spread loads over days |
| Invariant extraction stalls (T1) | Reconcile-only fallback per owner (§7.3); start with the owners the first tables need |
| Document records without files confuse users or jobs | "Content not migrated" state; `MigrationGuard` in the document pipeline and viewers (§9.3); r2 fills them in by source key |
| A correction overwrites a user's later edit | Lineage comparison before every correction; user-changed fields are listed, not overwritten (§7.5) |
| The customer treats the SQL repository as a second system of record | Read-only access; documented as not authoritative; changes only through the pipeline (§9.2) |
| Extensibility erodes (domain-specific branches in the pipeline) | Registries and descriptors; descriptor test against solution metadata; ArchTest against table names in the pipeline (§6.6) |
| IP schema changes after mapping starts | IP mapping only in Phase 3, after the IP schema is stable (IP module §12.4) |
| Imported history fires as live work | `MigrationGuard` in every consumer, ArchTest-enforced; batches stay suppressed until Released |
| Bad source data | Validation outside Dataverse; customer sign-off on the report; rows that fail never land |
| Customer data leaks to dev, logs or AI | Staging in the stamp only; ids-only logs and messages; no AI without opt-in; deletion after retention |
| Alternate-key index build on a populated table takes hours | Keys created on empty tables in Phase 1; status checked before load |
| A failed batch keeps consuming storage | Permanent bulk delete on rollback `[Research §10]` |
| Dataverse search or rollups lag behind the load | Measured (M-ON-9); "ready for users" only after search catches up |

## 20. Open questions

1. How many document records does the reference firm's source database hold? Files and their size are r2's question.
2. What are the multipliers in §10.1 (families, parties, classes, links, old docket) for a real portfolio? Counts only, from design partners.
3. How many web servers does a new customer production environment get (DOP hint)?
4. Does the reserved-character restriction apply to SDK key attributes and to `@odata.id` inside `UpsertMultiple`? `[Research open question 4]`
5. Which BFF invariant owners need request context and so cannot become pure checks? An inventory is the first Phase 1 task.
6. Who in each customer's organisation is the named administrator of its SQL repository access group (D-ON-16)? Asked per customer at onboarding.
7. Who contacts the Microsoft account team about the request entitlement and throughput expectations (D-ON-11, §10.2)?
8. For r2: what are the SharePoint Embedded migration API's throughput and job limits, and is it generally available? `[Research open question 6]`
