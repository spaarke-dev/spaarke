# sprk_importbatch (Import Batch)

> **Project**: spaarke-data-onboarding-r1, task 011 (FR-02, FR-03, FR-09, FR-22, NFR-09)
> **Last Updated**: 2026-12-27
> **Status**: Current. Applied on DEV (spaarkedev1) on 2026-12-08 with the owner's OK. `-VerifyOnly` passes and a second run changes nothing. The table, its columns and relationships ship in SpaarkeMaster from the DEV export: they first appear in the first release after 1.3.8.0. Customer environments import the solution, then run the script with `-VerifyOnly`.
> **Script**: [`scripts/dataverse/Setup-OnboardingBatchSchema.ps1`](../../scripts/dataverse/Setup-OnboardingBatchSchema.ps1) (idempotent, a dry run unless `-Apply`, DEV only; `-IncludeStoredFile` adds the `sprk_storedfile` section). [`scripts/dataverse/Setup-OnboardingBatchSecurity.ps1`](../../scripts/dataverse/Setup-OnboardingBatchSecurity.ps1) (tasks 049 and 035) creates `sprk_loadedby` and the three fallback team columns and secures them with the status and approval columns, per environment and on the owner's OK; see [Field security](#field-security).
> **Spec**: `projects/spaarke-data-onboarding-r1/spec.md`. Design: `design.md`.

## Purpose

One row per onboarding batch for one customer: a pre-load, a main load, a delta at cutover, or a correction. The row holds the batch's status, what the customer approved, the crosswalk sign-off, per-table counts and run metrics. It outlives its stage runs.

- **Stage runs are `sprk_processingjob` rows** (job type 8, "Onboarding stage") linked by `sprk_processingjob.sprk_importbatch`. There is no second run table (project gotcha 1). See [`sprk_processingjob.md`](sprk_processingjob.md).
- **The validation report is a `sprk_storedfile` row** (purpose "Import report", 100000004) whose parent lookup `sprk_importbatch` names the batch (FR-09). See [`sprk_storedfile.md`](sprk_storedfile.md).
- Every row the batch loads carries `sprk_importbatch` on its own table (landing columns, task 012). Rollback and suppression work from that.

User-owned (like `sprk_processingjob`), primary name `sprk_name` (text 200), auditing on for the table and every column, every lookup included. Expected entity set `sprk_importbatches`; the script's verify step fails if the live name differs, because the C# `StoredFileSchema.ImportBatchEntitySet` pins it. The script creates no form, view, plugin, business rule, workflow or calculated column (ADR-002); the Dataverse default forms and views ship as exported. The BFF treats the table as writer-only (`RecordTableRules`, `CreatedOnlyByItsWriter`): generic create, update and delete paths, playbook nodes included, refuse it.

## Fields

Standard audit fields (`createdon`, `createdby`, `modifiedon`, `modifiedby`, `ownerid`, `statecode`, `statuscode`, `versionnumber`) are added by Dataverse and not listed. **Owner (owner D-ON-24, task 048):** a batch is created by the BFF only (`POST /api/admin/onboarding/batches`) and owned by the configured batch approver team, bound by its id (`OnboardingAdmin:BatchApproverTeamId`); `RecordOwnershipResolver` decides it, and no caller chooses it. **Writer** is the only code that writes the column, always through the server write path (BFF or onboarding job).

| Display name | Logical name | Type | Writer | Description |
|---|---|---|---|---|
| Name | `sprk_name` | Text (200), primary name | BFF | The operator's batch label (task 048: 1–200 characters; letters, digits, space, `.`, `_`, `-`). The batch id is derived from customer id + name. Never a source label, a file name or a customer record value. |
| Customer Id | `sprk_customerid` | Text (8) | BFF at creation | The customerId (`docs/architecture/AZURE-RESOURCE-NAMING-CONVENTION.md`). |
| Source System | `sprk_sourcesystem` | Text (50) | BFF at creation | Short code of the source system; same meaning as the landing column of the same name. |
| Batch Kind | `sprk_batchkind` | Choice (local) | BFF at creation | 100000000 Pre-load, 100000001 Main, 100000002 Delta, 100000003 Correction. |
| Batch Status | `sprk_batchstatus` | Choice (local) | BFF (approve, release, rollback) and job (stage, validate, load, verify, fail) | 100000000 Draft, 100000001 Staged, 100000002 Validated, 100000003 Approved, 100000004 Loading, 100000005 Loaded, 100000006 Verified, 100000007 Released, 100000008 Failed, 100000009 Rolled back, 100000010 Baselining (appended by D-ON-23; the first ten never change). See [Status transitions](#status-transitions). |
| Status Changed On | `sprk_statuschangedon` | Date and time (user local) | Whoever writes the status | When `sprk_batchstatus` last changed. Written in the same update as the status. |
| Failure Code | `sprk_failurecode` | Text (100) | Job | Stable failure code of a Failed batch (ADR-019). A code, never a message. |
| Cutover Date | `sprk_cutoverdate` | Date only | BFF | The customer's planned cutover date. |
| Extract As Of | `sprk_extractasof` | Date and time (user local) | Job at stage | When the source extract was taken. DateTimeBehavior is set explicitly (UserLocal). |
| Mapping Version | `sprk_mappingversion` | Whole number | Job at validate | Mapping definition version the validation ran with. |
| Report Hash | `sprk_reporthash` | Text (64) | Job at validate | SHA-256 (hex) of the validation report. |
| Approved Mapping Version | `sprk_approvedmappingversion` | Whole number | BFF at approve | The mapping version the customer approved. The load refuses a batch whose `sprk_mappingversion` differs (FR-03). |
| Approved Report Hash | `sprk_approvedreporthash` | Text (64) | BFF at approve | The report hash the customer approved. The load refuses a batch whose `sprk_reporthash` differs (FR-03). |
| Approval | `sprk_approval` | Lookup -> `sprk_decisionrecord` | BFF at approve | The Decision Record of the approval (approver, time, hash, mapping version). RemoveLink. |
| Crosswalk Version | `sprk_crosswalkversion` | Whole number | Job at validate | Docket crosswalk version used (FR-20). |
| Crosswalk Hash | `sprk_crosswalkhash` | Text (64) | Job at validate | SHA-256 (hex) of the crosswalk at validate. |
| Crosswalk Signed Hash | `sprk_crosswalksignedhash` | Text (64) | BFF at sign-off | The crosswalk hash the sign-off covered (FR-22). The load refuses a batch whose current hash differs. |
| Crosswalk Sign-off | `sprk_crosswalksignoff` | Lookup -> `sprk_decisionrecord` | BFF at sign-off | The Decision Record of the crosswalk sign-off, separate from the batch approval (FR-22). RemoveLink. |
| Crosswalk Open Uncovered | `sprk_crosswalkopenuncovered` | Whole number | Job at validate | Open docket rows that are not Confirmed or Custom. Null means the batch has no docket rows. Above 0 blocks Validated on a Main or Delta batch (FR-22, NFR-11). |
| Table Counts | `sprk_tablecounts` | Multiline text (100,000) | Job | JSON per table: in, rejected, created, updated. Counts only. |
| Run Metrics | `sprk_runmetrics` | Multiline text (100,000) | Job | JSON: rows per second, 429 count, Retry-After total, DOP hint, chunk failures (NFR-09). Metrics only. |
| Trigger Policy Request | `sprk_triggerpolicyrequest` | Multiline text (100,000) | BFF (task 048: the create, and `PUT .../trigger-policy` while Draft or Staged) | The operator's request (a preset or a custom document) as canonical JSON (D-ON-23); predicates and codes only. A PUT replaces it whole. Every write records its author in `sprk_triggerpolicyrequestedby` in the same conditional update. While Draft, only the batch's creator may change it. Validated and later states are refused: re-stage the batch first (uac-r2 ruling F1(A), 2026-12-09). |
| Trigger Policy | `sprk_triggerpolicy` | Multiline text (100,000) | Job at validate (task 034) | The canonical expanded per-table policy: status in, date on or after the cutoff, type in or not in. |
| Trigger Policy Hash | `sprk_triggerpolicyhash` | Text (64) | BFF at approve (task 036c); cleared by a re-map | SHA-256 (hex) of the policy the approval covered. |
| Flagged Row Count | `sprk_flaggedrowcount` | Whole number | Job at load (tasks 044, 037) | Rows stamped Don't Monitor. |
| Baselined Count | `sprk_baselinedcount` | Whole number | BFF baseline pass (task 045) | N: rows the pass baselined. Cleared when a new pass starts. |
| Will Raise Count | `sprk_willraisecount` | Whole number | BFF baseline pass (task 045) | M: rows that will raise after release. Cleared when a new pass starts. |
| Baseline Pass Completed On | `sprk_baselinepasscompletedon` | Date and time (user local) | BFF baseline pass (task 045) | When the pass finished; empty until it has. |
| Created By (Person) | `sprk_createdbyperson` | Lookup -> `systemuser`, field-secured | BFF at batch creation (task 048) | The person who asked for the batch; the four-eyes check reads it (config `OnboardingAdminOptions.RequireFourEyes`, no column). RemoveLink. |
| Staged By | `sprk_stagedby` | Lookup -> `systemuser`, field-secured | BFF at stage start (task 042) only | The authenticated caller of the last stage start (extract, profile, map or validate); each start overwrites it, so four-eyes also reads every stage run's person. Never taken from a request body. RemoveLink. |
| Trigger Policy Requested By | `sprk_triggerpolicyrequestedby` | Lookup -> `systemuser`, field-secured | BFF only: the batch create and `PUT .../trigger-policy` (task 048), with the request in one write | The person who wrote the trigger policy request in force. No stage start writes it, so a later validate start cannot hide the request's author; four-eyes at approval bars this person (uac-r2 ruling F1(A), 2026-12-09). Only the last writer is kept, which is sound because each request replaces the stored one whole. Never taken from a request body. RemoveLink. |
| Released By | `sprk_releasedby` | Lookup -> `systemuser`, field-secured | BFF at release (task 062) | RemoveLink. |
| Rolled Back By | `sprk_rolledbackby` | Lookup -> `systemuser`, field-secured | BFF at rollback (task 062) | RemoveLink. |
| Fallback Team | `sprk_fallbackteam` | Lookup -> `team`, field-secured, audited | BFF only, `PUT /api/admin/onboarding/batches/{batchId}/fallback-team` while Staged, together with Fallback Team Chosen By | The fallback team chosen for the batch; empty means none. It owns the rows of the load that name no record and have no creator who may own them (never a contact or a communication). A non-default Owner team in the customer's business units; which teams are allowed: deployment guide, section 7.6. Kept by a re-map. Restrict on delete. Created by `Setup-OnboardingBatchSecurity.ps1`. |
| Fallback Team Chosen By | `sprk_fallbackteamby` | Lookup -> `systemuser`, field-secured, audited | BFF only, in the same update as Fallback Team | The person who last chose or cleared the team, always the caller of that route; storing the same team again keeps the person. Four-eyes at approval bars this person, also when the team is empty, and the approval's Decision Record states them. Kept by a re-map. Restrict on delete (RemoveLink where Dataverse refuses Restrict; the user record is then never deleted). Created by `Setup-OnboardingBatchSecurity.ps1`. |
| Approved Fallback Team | `sprk_approvedfallbackteam` | Lookup -> `team`, field-secured, audited | BFF at approve, always (the team or empty); cleared by a re-map | The team the approval covers; the approval's Decision Record states the same id, or none. The load refuses a batch whose `sprk_fallbackteam` differs. Restrict on delete. Created by `Setup-OnboardingBatchSecurity.ps1`. |
| Loaded By | `sprk_loadedby` | Lookup -> `systemuser`, field-secured, audited | BFF at load start (task 042), once; no route changes it | The identity that loads the batch. The job compares it with its own identity before the first write and on every resume. Restrict on delete (RemoveLink where Dataverse refuses Restrict; the user record is then never deleted). Created by `Setup-OnboardingBatchSecurity.ps1`. |

### Field security

| Columns | Read, create and update | Read only | Secured by |
|---|---|---|---|
| Approval columns: `sprk_approval`, `sprk_approvedmappingversion`, `sprk_approvedreporthash`, `sprk_triggerpolicyhash`, `sprk_triggerpolicyrequest`; `sprk_loadedby`; and the fallback team columns: `sprk_fallbackteam`, `sprk_fallbackteamby`, `sprk_approvedfallbackteam` | BFF writers | Readers; migration readers | `Setup-OnboardingBatchSecurity.ps1` |
| Shared columns: `sprk_batchstatus`, `sprk_statuschangedon`, `sprk_reporthash`, `sprk_mappingversion`, `sprk_triggerpolicy` | Shared writers | Readers | `Setup-OnboardingBatchSecurity.ps1` |
| `sprk_stagedby`, `sprk_rolledbackby` | BFF writers | Readers; migration readers (that permission is given by `Setup-OnboardingBatchSecurity.ps1`) | `Setup-OnboardingBatchSchema.ps1` |
| `sprk_createdbyperson`, `sprk_triggerpolicyrequestedby`, `sprk_releasedby` | BFF writers | Readers; never the migration readers | `Setup-OnboardingBatchSchema.ps1` |
| The stage run's person: `sprk_processingjob.sprk_createdbyperson` | BFF writers | Readers; migration readers (that permission is given by `Setup-OnboardingBatchSecurity.ps1`) | `scripts/Set-ChildRecordCreatorPersonSchema.ps1` |

`sprk_triggerpolicyrequest` is in the approval group because it must have the same single writer as `sprk_triggerpolicyrequestedby`, which names its author.

| Profile | Members |
|---|---|
| BFF writers: "Spaarke BFF-Managed Field Writers" | The BFF application users only |
| Readers: "Spaarke BFF-Managed Field Readers" | The people who use the screens, through their teams (the approver side) |
| Shared writers: "Spaarke Import Batch Shared Field Writers" | The BFF application users and the migration identity only |
| Migration readers: "Spaarke Onboarding Migration Field Readers" | The migration identity only |

**The migration identity and the two BFF profiles** (uac-r2, 2026-12-25). One rule, in `scripts/dataverse/OnboardingFieldSecurity.psm1`, used by both scripts:

- The writer profile is refused on every path.
- The reader profile is refused, with one exception: the identity holds it through one team only, that team is the default (Owner) team of the business unit the identity is in now, and the profile, read live, gives no create and no update on any column.
- Whatever cannot be read is refused.

`Setup-OnboardingBatchSecurity.ps1` also refuses the migration identity in the platform's System Administrator field security profile and in the System Administrator role. Its `-Verify` requires that no single column of the approval group, the shared group, `sprk_loadedby`, the fallback team columns, the five person columns or the stage run's person is shared on a record, asks the platform what the migration identity and one ordinary user may write, and requires that the migration identity reads `sprk_stagedby`, `sprk_rolledbackby` and the stage run's person and that its reader profile holds no permission on the other three.

**Order in every environment, DEV included:** first the BFF whose stage-start route voids an approval (task 042), then the job that refuses to extract a batch with an approval (task 031), then `Setup-OnboardingBatchSecurity.ps1 -Apply`, then the BFF build and the job build that read the fallback team columns (task 035). Where the script ran before it knew these three columns, run `-Apply` again before those builds: a BFF or a job that reads them does not work without them (deployment guide, section 7.6).

**Signal evaluation reads this table** (task 041). A row of a batch counts once the batch is Released or Rolled back and names the person for it. Before each run and before its first write, evaluation proves Read through a field security profile on `sprk_releasedby` and `sprk_rolledbackby`, which must be field-secured, and on `sprk_batchstatus` while that column is field-secured; otherwise it refuses, writes nothing and raises its alert. `Setup-OnboardingBatchSecurity.ps1 -Apply` secures the status before it grants the profiles, so run it when no nightly evaluation is due; the next run recovers by itself. The order for that BFF build, in every environment, is in the deployment guide, section 7.6: flag columns, profiles, memberships and the option value 100000005, then `-Verify` exit 0, then the BFF, then the worklist configuration row again.

There is no four-eyes column: four-eyes is per-environment server config.

Whole-number columns have no schema default (Dataverse allows none): the BFF reads null as "not set", never as 0.

### Status transitions

The forward chain is Draft -> Staged -> Validated -> Approved -> Loading -> Loaded -> Verified -> Baselining -> Released (FR-02, D-ON-23). Failed and Rolled back are the two other end states. Rollback after Released needs a Decision Record entry (FR-05). Every transition is persisted (ADR-017). An illegal transition (for example Loading without Approved) is refused with a stable error code.

**The schema does not enforce any of this.** The state machine, its exact allowed edges (which states may move to Failed or Rolled back) and its error codes are code, owned by task 036 (`Spaarke.Dataverse/Onboarding`); this page lists the values, not the edges. A form or wizard may preview a transition but never enforces it (ADR-002).

## Relationships

| Related table | Type | Lookup field | Delete behaviour | Notes |
|---|---|---|---|---|
| `sprk_decisionrecord` | N:1 | `sprk_approval` (`sprk_importbatch_approval_decisionrecord`) | RemoveLink | Approval of the batch. |
| `sprk_decisionrecord` | N:1 | `sprk_crosswalksignoff` (`sprk_importbatch_crosswalksignoff_decisionrecord`) | RemoveLink | Crosswalk sign-off. |
| `sprk_processingjob` | 1:N | `sprk_processingjob.sprk_importbatch` (`sprk_processingjob_importbatch_importbatch`) | RemoveLink | Stage runs of the batch (job type 8). |
| `sprk_storedfile` | 1:N | `sprk_storedfile.sprk_importbatch` (`sprk_storedfile_importbatch_importbatch`) | RemoveLink | The validation report (purpose Import report). Added with ebilling-r1's agreement; field-secured like the other parents. The orphan reconcile reads this parent too. |
| every loaded table | 1:N | `{table}.sprk_importbatch` | task 012 | Landing column on each target table. |

All cascades other than delete are NoCascade; no relationship is parental. Related-menu entries on the target tables are not shown.

## Added to other tables

| Table | Addition | Detail |
|---|---|---|
| `sprk_processingjob` | `sprk_jobtype` option 8 "Onboarding stage"; lookup `sprk_importbatch` | Options 0 to 7 are not touched. The script refuses (exit 2) if 8 exists with another label or the label exists at another value. The C# mirror `ProcessingJobType` is edited by task 036, not by the script. |
| `sprk_storedfile` | Global choice `sprk_storedfilepurpose` value 100000004 "Import report"; parent lookup `sprk_importbatch` | Only with `-IncludeStoredFile`. Container `onboarding-reports`; never firm-visible. The script refuses (exit 2) if 100000004 is taken by another label. The BFF code (`StoredFileSchema` and the reconcile job) changes in the same release. |

## Writers and the server-only rule (ADR-002)

- No plugin, business rule, workflow or calculated column is created for this table, and the script adds no form or view. Every column is written only by the BFF or the onboarding job through the server write path: the job writes kind-specific facts (counts, metrics, hashes, versions at validate, `sprk_failurecode`); the BFF writes `sprk_approval`, the sign-off, the signed hash, the approved version and hash, and the status at approve, release and rollback.
- Invariants (illegal transitions, approval hash match, crosswalk gate) have one owner each in that code. A wizard may preview them.
- `sprk_importbatch.sprk_approval` and `sprk_crosswalksignoff` are the batch's references into the append-only Decision Record; the batch holds no copy of the decision.

## No content (ADR-015)

Every text and multiline column on this table holds **ids, codes, hashes, counts and metrics only**. Never customer row data, labels taken from the source system, source file names, or any text the customer supplied. `sprk_name` is an operator label (letters, digits, space, `.`, `_`, `-`), never a source label, a file name or a customer record value. `sprk_tablecounts` and `sprk_runmetrics` hold numbers keyed by table logical name. The same rule applies to the report file's `sprk_name` on the stored-file row (the BFF names it from ids).

## Verification (after the live run)

1. Run the script with `-Apply`, then run it again: the second run must report "Nothing to create or change" and exit 0.
2. The script's own verify step reads back every column type, both choice value sets, the 0 to 7 job type options plus 8, `RemoveLink` on each new lookup, auditing, the entity set name, and (with `-IncludeStoredFile`) the five purpose values and `IsSecured` on `sprk_storedfile.sprk_importbatch`.
3. Dry run against DEV (no write call): `pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile`.
4. **After the SpaarkeMaster export merges (D-242)**, a customer stamp imports the solution and runs `pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -VerifyOnly -DataverseUrl https://<env>.crm.dynamics.com -IncludeStoredFile -IncludeDecisionRecordLookup`: read calls only, exit 0 when every item exists as planned, exit 1 with every missing item listed, exit 2 for a conflicting one. It also checks that the five person lookups are secured with their profile rows, and (with `-MigrationClientId`) the migration identity against the rule in [Field security](#field-security). The create path is for DEV only.

## Related

- [`sprk_processingjob.md`](sprk_processingjob.md), [`sprk_storedfile.md`](sprk_storedfile.md).
- Spec FR-02, FR-03, FR-05, FR-09, FR-22, NFR-09: `projects/spaarke-data-onboarding-r1/spec.md`. ADR-002, ADR-015, ADR-017, ADR-019.
- Task notes and the dry-run output: `projects/spaarke-data-onboarding-r1/notes/011-batch-schema.md`.
