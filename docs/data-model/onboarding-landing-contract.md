# Onboarding landing contract (source key and batch on every migrated row)

> **Project**: spaarke-data-onboarding-r1, task 012 (FR-13, FR-17, FR-19, FR-23; closes the ontology landing-contract defer ISS-007 / #1381 for these tables)
> **Last Updated**: 2026-12-15 (owner decisions Q-O5: no `sprk_externalidentifier`; E-4: the lookup only on `sprk_invoice`)
> **Status**: Current. Applied on DEV on 2026-12-25 and read back as planned by the script's verify step; all seven source keys are Active, and a second run changed nothing. No other environment has it yet.
> **Script**: [`scripts/dataverse/Setup-OnboardingLandingSchema.ps1`](../../scripts/dataverse/Setup-OnboardingLandingSchema.ps1) (idempotent, a dry run unless `-Apply`, DEV only, unmanaged solution `SpaarkeMaster`, entity-scoped publish).
> **Design**: `projects/spaarke-data-onboarding-r1/design.md` section 7.1. **Batch table**: [`sprk_importbatch.md`](sprk_importbatch.md).

## Purpose

Every table that receives migrated (or later fed) rows carries the same five columns and one alternate key, so one loader, one rollback and one lookup path serve every source. It is **one landing contract, not one per integration**: Spaarke Connect and any later feed reuse these columns.

## The columns (each of the seven source-key tables)

| Logical name | Type | Purpose |
|---|---|---|
| `sprk_sourcesystem` | Text (50) | Registered source system id (for example `legacy-ipms-acme`). A code only, never a customer label. |
| `sprk_sourceid` | Text (100) | The row's id in that system: its internal key or a hash of it, URL-safe. Never an official number or a name (ADR-015). |
| `sprk_sourceetag` | Text (100) | Hash of the source row's mapped content, for delta detection. |
| `sprk_sourceasof` | Date and time, **DateTimeBehavior UserLocal set explicitly** | When the source row was extracted. |
| `sprk_importbatch` | Lookup to [`sprk_importbatch`](sprk_importbatch.md), delete behaviour **RemoveLink**, no Related-menu entry | The batch that created the row; an update never writes it. Rollback and suppression find a batch's rows through it. |
| alternate key `sprk_{table}_sourcekey` | Key on `sprk_sourcesystem` + `sprk_sourceid` | Idempotent upsert and lookup binding. For `contact` the key is `sprk_contact_sourcekey`. |

`sprk_sourceasof` sets `DateTimeBehavior` explicitly because omitting it broke filtered-view generation and every later relationship on the table in ontology-r1's experience (coordination, 2026-12-07). The script creates it as UserLocal, refuses (exit 2) an existing column with another behaviour, and its Verify step reads the behaviour back on all seven source-key tables.

Dataverse lists a key's attributes alphabetically (`sprk_sourceid`, `sprk_sourcesystem`); the order in the key definition does not matter for addressing by name.

### Tables

In design section 6.2 order, so parents get their key first:

| # | Table | Key | Notes |
|---|---|---|---|
| 1 | `sprk_organization` | `sprk_organization_sourcekey` | The Spaarke organisation table (`CoreAncestorResolver.cs:318`). |
| 2 | `contact` | `sprk_contact_sourcekey` | Already holds `sprk_ExternalObjectIdUniqueKey`; the key count stays far below Dataverse's 10 per table. |
| 3 | `sprk_matter` | `sprk_matter_sourcekey` | |
| 4 | `sprk_project` | `sprk_project_sourcekey` | |
| 5 | `sprk_event` | `sprk_event_sourcekey` | History and the old docket. Also the two additions below. |
| 6 | `sprk_communication` | `sprk_communication_sourcekey` | Communications metadata. |
| 7 | `sprk_document` | `sprk_document_sourcekey` | Records only; no file content in R1. Also the flag below. |

### Lookup-only table (owner decision E-4, 2026-12-14)

| Table | Added | Notes |
|---|---|---|
| `sprk_invoice` | The `sprk_importbatch` lookup only (RemoveLink, no Related-menu entry; relationship `sprk_invoice_importbatch_importbatch`) | No source-key columns and no alternate key: R1 loads no invoice by source key. The lookup lets MigrationGuard suppress the invoice readers (to-do Rule 4, the eligible-approver refresh, the records index sync) for an invoice of an unreleased batch. Created, dry-run listed and read back by Verify like every other lookup. See [`sprk_invoice.md`](sprk_invoice.md). |

**Not touched:** `sprk_externalidentifier` (owner decision Q-O5, 2026-12-10: identifiers are derived by the writer from the migrated rows, not loaded by source key),  the IP tables (task 070, after `spaarke-ip-module-r1`'s schema), the `_ref` reference tables (loaded by the reference-pack seeder by natural key), and `account` (a chat-platform table, `RecordTableRules.cs:489`; the Spaarke organisation table is `sprk_organization`).

## Additions on two tables

| Table | Column or option | Detail | Why |
|---|---|---|---|
| `sprk_event` | `sprk_source` option **4 "Migration"** | Values 0 User, 1 System, 2 Workflow, 3 External are unchanged ([`sprk_event-related-tables.md`](sprk_event-related-tables.md)). The script exits 2, before any write, if 4 exists with another label or the label exists at another value. | Migrated events must not look live (FR-17). |
| `sprk_event` | `sprk_legacytypelabel`, text 250 | One text, `legacy code - label` (for example `DEADLINE-12 - Response to office action`). | Users recognise the legacy docket names (FR-23). Task 055 adds it to the form and grid; no form or view changes here. |
| `sprk_document` | `sprk_contentnotmigrated`, two options, default **No** | Yes when the record was migrated without its file. | The document pipeline must not try to open a file that was never migrated (FR-19). |

## The Don't Monitor flag (`-IncludeDontMonitorFlag`, task 041)

One column on ten tables, in a section of the same script that runs **alone**: with the switch the landing contract above is neither read nor written, and without it nothing of the flag is. Not applied in any environment yet.

| Item | Value |
|---|---|
| Column | `sprk_dontmonitor` (`sprk_DontMonitor`), Yes/No, default **No**, display "Don't Monitor", field-secured in the create call itself |
| Tables | `sprk_matter`, `sprk_project`, `sprk_communication`, `sprk_event`, `sprk_todo`, `sprk_workassignment`, `sprk_invoice`, `sprk_servicerequest`, `sprk_budget`, `sprk_budgetrevision`. Not `sprk_billingevent` and not `sprk_memo` |
| Profile "Spaarke Monitoring Flag Reader" | Read on all ten. Members: the BFF's and the ontology writer's application users |
| Profile "Spaarke Monitoring Flag Writer" | Read, Create and Update on all ten. Members: the BFF's application users |
| Profile "Spaarke Onboarding Monitoring Flag Stamp" | Read and Create, **no Update**, on `sprk_matter`, `sprk_project`, `sprk_communication` and `sprk_event` only. Member: the migration application user, during an import window only; otherwise empty |

- **Members** are application users, never a person and never a team. The script prints the expected ones, by application id, and never adds or removes one.
- **Table by table.** `-FlagTables` limits an apply to the tables the owner approved. The script reads all ten and the three profiles first and stops before any write (exit 2) on a column of another type, another default or not secured, on a permission that differs from the table above or is not in it, and on an unexpected member.
- **A stopped run is completed by the next one.** Each table is published after its column reads back and before its permissions, and again whenever one of its permissions is missing. A call that fails is reported by its step, status and error code only.
- **`-Verify`** makes read calls only, on all ten tables and in any environment: the column, that it is shared on no single record, the permissions, the members, and the platform's own answer whether each evaluating identity (the Reader's members) can read the column. Exit 1 is a finding. Exit 3 means that a question could not be asked or was not answered; it is not a pass. It is run by an account with the System Administrator role, in every environment.
- **Order, per environment:** the column and its profiles, the members by hand, then `-Verify` passes. Only then is a BFF build that reads the column active there, and only then is a record flagged.
- **Generic writers.** On all ten tables the column is refused in a create's payload, in every generic update, as the application or as the person, and as a field-mapping target (`RecordColumnSets.MonitoringFlagColumn`, in each table's `TableServerOwnedColumns` and `WriterOnlyColumns` in `RecordTableRules`; tests: `MonitoringFlagWriteRefusalTests`).

## Writers (ADR-002)

Every landing column (the four source columns, the `sprk_importbatch` lookup and the additions on two tables) is written **only by the onboarding writer** (task 014) and later Connect feeds, through the server write path. `sprk_dontmonitor` is written by the set and clear route (task 046) and, at create, by the onboarding writer. No plugin, business rule, workflow, calculated or rollup column exists on any of them, and the script creates no form or view. The writer accepts a bulk request only with the batch, the source system and the source id present for each row (FR-14): callers cannot omit the landing columns. A native row (created in the app) leaves `sprk_sourcesystem` and `sprk_sourceid` empty.

**Store null, never an empty string.** A row with the pair absent must carry null. The key does not cover a row with an empty column (see "The empty pair" below), but two rows holding the **same non-null string**, including two empty strings if the platform stored them, would collide. The writer omits an absent value from the payload: a caller value that is null, empty or white space is never sent, on a create or an update (task 014), so it can never overwrite a stored value with an empty one.

**Ownership columns are never written.** A row that names `owningbusinessunit`, `owningteam`, `owninguser` or `sprk_securitybu` (in any letter case), whether the caller supplied it or the invariant registry derived it, is rejected `onboarding.ownership_column_refused` and never sent, on a create or an update. The owner travels only in `ownerid`: bound on a create, never sent on an update (task 014; registry contract sections 2.7 and 2.8).

**The origin is the writer's.** A row that names `sprk_source` (in any letter case, a null or blank value too), whether the caller supplied it or the invariant registry derived it, is rejected `onboarding.origin_column_refused` and never sent, on any table. Where the table takes the stamp, the writer sets 4 (Migration) **on a create only** and never writes the column on an update. Instead it compares the stored value, read by the same keyed read whose row version makes the update conditional: another origin, or none, rejects the row `onboarding.stored_origin_differs` and nothing of it is written (the origin is not filled in). An origin the writer's identity cannot read is not taken as none; the row is rejected `invariant-derivation-conflict`, as for any unread column, or, when the record was found after an ambiguous create, reported as failed with an unknown outcome. None of these is lasting: the next run judges the row again (rules-engine-r1 task 417).

## Reserved characters (ADR-015, design 7.1)

`sprk_sourceid` must not contain any of the 11 characters `/ # < > * % & : \ ? +`, which break Web API access by key (`#` ends the URL path). Official numbers such as `PCT/US2020/012345` can never be the key: they stay in their normalised columns (IP module section 5.3). The source id is the source's internal key or a hash of it. The writer refuses a value containing a reserved character (task 014). The measured reserved-character matrix is task 003's (`projects/spaarke-data-onboarding-r1/notes/003-throughput-spike.md` section 5.1; pending its live step).

`sprk_sourcesystem` is a registered code of lower-case letters, digits and hyphens (`[a-z0-9-]`, 1 to 50 characters). The writer refuses any other value before any I/O (`sourcesystem-invalid`; a reserved character is `sourcesystem-reserved-character`); `sprk_legacytypelabel` is a display text and is not part of any key.

## The alternate keys

- Keys are created **while the tables are small** and must be **Active** before the first load; an index build on a populated table takes an undocumented, long time. The script creates every key, then polls `EntityKeyIndexStatus` until each is Active, printing each table's elapsed time and row count (evidence for M-ON-5). `-KeyWaitMinutes` (default 180) bounds the wait.
- A key that is Pending or InProgress is **never dropped or recreated**; a re-run with `-Apply` just keeps waiting (exit 4 when the bound is reached).
- A key reported **Failed** stops the script with exit 3 naming the table. Nothing is deleted. The usual cause is duplicate non-empty values already in the two columns.
- Addressing a row by key: `sprk_matters(sprk_sourcesystem='legacy-ipms-acme',sprk_sourceid='9f2c...')`. The 011 loader binds lookups through this key. The 014 writer reads each chunk by this key before it writes: a new row is created (`CreateMultiple`), a row its own batch already landed is updated by id with a row-version check (`ExecuteMultiple` of `UpdateRequest`, `IfRowVersionMatches`), and a row of another batch is refused (registry contract rev. 4.1).

### The empty pair (ontology-r1 constraint)

Native rows leave both key columns empty. Dataverse covers a row with a key only when **all** the key columns hold a value; the same behaviour was checked live on `sprk_externalidentifier` (two rows with an empty key column were both accepted; see that page). The script does not rely on that statement alone: after every key is Active, its Verify step counts, per table, the rows with **both** columns empty (`$filter=sprk_sourcesystem eq null and sprk_sourceid eq null`) and reports the result:

- **PROVEN**: two or more rows have the empty pair and the key reads Active. The index built over them, so they do not collide.
- **NOT PROVABLE here**: fewer than two such rows (for example a table that is still empty); the notes record it and the check is re-run when the table holds more rows (a second run with `-Apply` repeats it).

The result per table is recorded in `projects/spaarke-data-onboarding-r1/notes/012-landing-schema.md` after the live run.

## Reuse

The columns are the ontology landing contract (ISS-007 / #1381, `projects/spaarke-ontology-platform-r1/notes/defer-issues.md`); `spaarke-ontology-platform-r1` confirmed the four names and types on 2026-12-07 (`projects/spaarke-data-onboarding-r1/notes/coordination-log.md`, reply from ontology-r1); the main session records that answer in `notes/decisions.md` before the DEV apply. The legacy label name was agreed with task 055's author on 2026-12-07.

## Related

- [`sprk_importbatch.md`](sprk_importbatch.md): the batch table the lookups point to.
- [`schema-additions-alternate-keys.md`](schema-additions-alternate-keys.md): one row per key.
- [`sprk_event-related-tables.md`](sprk_event-related-tables.md), [`sprk_invoice.md`](sprk_invoice.md) (lookup only).
- Research: `projects/spaarke-data-onboarding-r1/notes/research-dataverse-bulk-load-2026-12.md` section 5 (alternate keys).
