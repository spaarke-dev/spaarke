# sprk_processingjob — Processing Job (run record)

> **Last updated**: 2026-12-30
> **Projects**: SDAP Office integration (the Office save job); spaarke-intake-pipeline-r1 task 011 (intake pipeline runs, FR-06)
> **Schema scripts**: the Office columns were created in the maker portal and are in the solution XML (`src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ProcessingJob/Entity.xml`). The intake-run extension is [`scripts/Add-ProcessingJobIntakeRunColumns.ps1`](../../scripts/Add-ProcessingJobIntakeRunColumns.ps1) (idempotent, `-WhatIf`).
> **Ownership**: user-owned. Primary name `sprk_name`.
> **Status of the intake columns**: created on dev 2026-11-26 by `scripts/Add-ProcessingJobIntakeRunColumns.ps1` (owner-approved; a second run skipped every column and the option). They reach `src/dataverse/solutions/SpaarkeMaster` with the next release export (`scripts/solution-authoring/Export-SpaarkeMasterSource.ps1`): `sprk_processingjob` is in SpaarkeMaster with all subcomponents, so no hand edit of `Entity.xml` is made. The FR-06b read exclusion is in the BFF code.
> **Not to be confused with** [`sprk_backgroundjob`](sprk_backgroundjob.md) (the scheduled-job *definition* catalog) and `sprk_backgroundjobrun`.

## Purpose

One row per job **run**. The kinds that share the table are told apart by `sprk_jobtype` ([Job types](#job-types) lists all of them). The first two:

| Kind | `sprk_jobtype` | Written by | Read by |
|---|---|---|---|
| Office save and its follow-on work | 0 to 6 (see below) | `OfficeJobStatusService`, the Office workers | `OfficeJobStatusService` (`GET /api/office/jobs/{id}`, `/stream`, the save idempotency check) |
| Intake pipeline run (one pass of one request) | 7, **Intake run** | the intake orchestrator and the admin re-drive (BFF only) | the intake run status and admin surfaces (spaarke-intake-pipeline-r1 tasks 023, 024) |

**The two readers never see each other's rows (FR-06b).** `OfficeJobStatusService.GetAsync` and `FindExistingAsync` treat an Intake run row as not found, even for the user who started the request, and the intake reads select job type 7 only. Test: `tests/integration/contract/Api/Office/OfficeJobStatusIntakeRunContractTests.cs`.

## One request, many runs

`sprk_servicerequest` is the request; each processing of it is a **run**. A request has many runs: a re-drive, or a re-run after a harness fix, creates a **new** run row and the request's current-run pointer moves (spaarke-intake-pipeline-r1 task 010). The relationship is 1:N through the `sprk_servicerequest` lookup below. Deleting a request that has runs is refused (Delete = Restrict): runs are audit records.

## Columns

Standard audit fields (`createdon`, `createdby`, `modifiedon`, `modifiedby`, `ownerid`, `statecode`, `statuscode`, `versionnumber`) are added by Dataverse and not listed.

### Columns shared by both kinds of run

| Column | Type | Required | Length / values | Purpose |
|---|---|---|---|---|
| `sprk_processingjobid` | Uniqueidentifier | system | — | Primary key. The Office job id the pane polls; the intake run id. |
| `sprk_name` | Text | **Required** | 850 | Primary name. Office: a `"Document Save - ..."`-style label. Intake: a label the orchestrator sets from ids (never from a document's file name). |
| `sprk_jobtype` | Choice | Optional | local option set `new_sprk_processingjob_sprk_jobtype` | See [Job types](#job-types). |
| `sprk_status` | Choice | **Required** | 0 Pending, 1 In Progress, 2 Completed, 3 Failed, 4 Cancelled | The pipeline status. Terminal state is written **last** (FR-07). |
| `sprk_progress` | Whole number | Optional | — | Percent, 0 to 100. |
| `sprk_currentstage` | Text | Optional | 100 | The stage now running. **Intake runs store the stage name here** (Receive, Store, Classify, Route, Analyse, Build, Persist, Approve, Return, Record; spec FR-07). |
| `sprk_stages` | Multiline text | Optional | 10 000 | JSON array of the run's stage definitions. Intake runs store the ten stages here. |
| `sprk_stagestatus` | Multiline text | Optional | 20 000 | JSON object of per-stage completion. Resume reads it to continue at the failed stage without re-running a persisted AI stage. 20 000 (was 10 000) so a three-subject intake run fits with room; the intake run's stored form still fits 10 000 at its worst case (`IntakeRunStore.MaxStateLength`). |
| `sprk_starteddate` | Date and time | Optional | — | When processing began. |
| `sprk_completeddate` | Date and time | Optional | — | When the run reached a terminal state. |
| `sprk_errorcode` | Text | Optional | 50 | Error code (Office: `OFFICE_xxx`). |
| `sprk_errormessage` | Multiline text | Optional | 2 000 | Error message. No document content. |
| `sprk_retrycount` | Whole number | Optional | — | Automatic retry attempts. Not the operator re-drive count (see `sprk_redrivecount`). |
| `sprk_idempotencykey` | Text | Optional | 64 | Duplicate-prevention key. Office: the save key. Intake: a deterministic key per request and pass. |
| `sprk_correlationid` | Text | Optional | 36 | Distributed-trace id, carried end to end (NFR-06). |
| `sprk_initiatedby` | Lookup → `systemuser` | Optional | — | Who asked. Office ownership checks resolve it to an Entra object id. |
| `sprk_document` | Lookup → `sprk_document` | Optional | — | The Office save's target document. Not used by intake runs (see `sprk_outputdocument`). |
| `sprk_payload` | Multiline text | Optional | 50 000 | Request **metadata** for diagnostics. On an onboarding extract that voided an approval: `voidedApproval` with `decisionRecordId`, `reportHash`, `triggerPolicyHash` and `mappingVersion`. Never content (see [No content](#no-content-adr-015)). |
| `sprk_result` | Multiline text | Optional | 50 000 | The run's outcome as JSON; the schema belongs to the writer. Office: the save's `JobStatusResponse` view. |

### Columns added for intake runs (task 011)

Created by [`Add-ProcessingJobIntakeRunColumns.ps1`](../../scripts/Add-ProcessingJobIntakeRunColumns.ps1). Written **only by the BFF**.

| Column | Type | Required | Length / values | Purpose |
|---|---|---|---|---|
| `sprk_servicerequest` | Lookup → `sprk_servicerequest` | Optional | Delete = Restrict | The request this run belongs to. One request, many runs. Web API bind name `sprk_ServiceRequest@odata.bind`. |
| `sprk_outputdocument` | Lookup → `sprk_document` | Optional | Delete = RemoveLink | The document the run produced (the redline or the clause table), set by the Record stage. Bind name `sprk_OutputDocument@odata.bind`. |
| `sprk_harnesskey` | Text | Optional | 100 | The harness the run was routed to, as its routing key (for example `nda-review`). A key only. |
| `sprk_engineexecutionid` | Text | Optional | 200 | The Container Apps Job execution id, so a resumed run re-attaches to its engine execution instead of starting a second one. An id only. |
| `sprk_stagingblobprefix` | Text | Optional | 500 | The run's claim-check prefix in the stamp-private staging container. Built from ids, never from document file names. |
| `sprk_redrivecount` | Whole number | Optional | 0 to 2 147 483 647 | How many times an operator re-drove the run. Dataverse whole-number columns take no schema default, so **null means 0**; the admin re-drive writes the incremented value. |
| `sprk_lastredriveon` | Date and time (user local) | Optional | — | When the run was last re-driven. |

### Column added for onboarding stage runs (data-onboarding task 011)

Created by [`Setup-OnboardingBatchSchema.ps1 -Apply`](../../scripts/dataverse/Setup-OnboardingBatchSchema.ps1). Written **only by the BFF and the onboarding job**.

| Column | Type | Required | Length / values | Purpose |
|---|---|---|---|---|
| `sprk_importbatch` | Lookup → `sprk_importbatch` | Optional | Delete = RemoveLink | The onboarding batch this stage run belongs to (job type 8). One batch, many stage runs; stage names go in `sprk_currentstage` / `sprk_stages` as for intake runs. Web API bind name `sprk_ImportBatch@odata.bind`. See [`sprk_importbatch.md`](sprk_importbatch.md). |

### Column added for the reasons of Tasks left out (rules engine task 408b-2)

Created by [`Deploy-RulesTaskChoiceReasonColumn.ps1`](../../scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1), which only the release coordinator runs. Written **only by the BFF as the application**. Not applied in any environment yet.

| Column | Type | Required | Length / values | Purpose |
|---|---|---|---|---|
| `sprk_taskchoicereasons` | Multiline text, **field-secured**, not audited | Optional | 50 000 | The reasons a person gave for leaving out Tasks when recording an Action (job type 9): JSON with the rule key, the member key, the right and the reason of each such Task. Written in the same create as the choice and never changed. `sprk_result` of the same row says only whether a reason was given. |

- **Security.** Only the profile `Spaarke Rules Engine Field Writers` holds a permission on it (Read, Create, Update), and its only members are the BFF application users. A person gets a reason only from the BFF, which asks first whether that person can read the Action and the right (`LeftOutTaskVisibility`).
- **Order.** The switch for leaving out Tasks is a constant of the build. In **every** environment the script is applied and its `-Verify` ends with exit code 0 before a server with the switch on is deployed there. Without the column, or when it is not field-secured, the server accepts no list of Tasks to leave out.
- **Clean-up.** The text is in no other row, so it goes when the row is deleted. It reaches `src/dataverse/solutions/SpaarkeMaster` with the next release export after the script ran.

## Job types

`sprk_jobtype` is a local choice (`new_sprk_processingjob_sprk_jobtype`).

| Value | Label | Kind |
|---|---|---|
| 0 | Document Save | Office |
| 1 | Email Save | Office |
| 2 | Share Links | Office |
| 3 | Quick Create | Office |
| 4 | Profile Summary | Office |
| 5 | Indexing | Office |
| 6 | Deep Analysis | Office |
| **7** | **Intake run** | Intake pipeline (spaarke-intake-pipeline-r1) |
| **8** | **Onboarding stage** | Data onboarding (spaarke-data-onboarding-r1; one run of one stage of one import batch) |
| **9** | **Rules evaluation** | Rules engine (spaarke-rules-engine-r1; one evaluation of one Action) |
| **10** | **IP facts changed** | IP module (spaarke-ip-module-r1; one change of a right's dates, parent, family or filing type). See [IP change requests](#ip-change-requests-job-type-10) |

C# mirror: `Sprk.Bff.Api.Models.ProcessingJobType` (`IntakeRun = 7`; `OnboardingStage = 8` is added by data-onboarding task 036, not by the schema script). Office writes `(int)Models.Office.JobType` (0 to 4), which does not match the labels above; that mismatch pre-dates this project and is why the Office read takes the job type from the stored view (see the remark on `OfficeJobStatusService.MapDataverseJobTypeToJobType`). It never writes 7.

## IP change requests (job type 10)

One row per change of a right's filing date, national-phase entry date, parent, family or filing type, or of the base date of its creating Action alone, on every filing type; one request makes one row. Created with the change or before it: a change whose row can't be stored is refused. A new right makes none. Written and read only by `IpProcessingJobStore` (`src/server/api/Sprk.Bff.Api/Services/Ip/`); followed by the scheduled job `ip-facts-changed` (`IpFactsChangedJob`, every 5 minutes, registered disabled; a run works while `Ip:PctFilingDateCorrection:Enabled` or `Rules:IpRenewals:Enabled` is on, and copies dates only under the first). The option is added by [`Set-IpFactsChangedJobType.ps1`](../../scripts/Set-IpFactsChangedJobType.ps1), before the first BFF build that writes such rows runs in the environment.

| Column | Value |
|---|---|
| `sprk_processingjobid` | The change id, made by the server |
| `sprk_name` | "IP facts changed" and the change id |
| `ownerid` | The Secure Record owner team. No team or several: the change is refused |
| `sprk_status` | Pending until the follow-up of the change is complete. Then Completed, or Failed when the engine refused at least one right (`refused`). No other status is used |
| `sprk_payload` | JSON: `rightId`, `kinds` (each once: `DATE`, `PARENT`, `FILING_TYPE`, `ENTRY_DATE`, `FAMILY`, and `ACTION_DATE` when only the creating Action's base date moved), `personId` (the systemuser of the request), `replacedDate` (the filing date before the change, `DATE` only; left out when the right held none; removed on closing), `place` (`startedOn`: when the pass began; `after`: the last right it came to; `notAllCopied`: true when a right is left without the date, a right that others take it from got it too short a time before, a younger correction of the same right was or may have been open, or the setting of the copy was off and a right waits for the date; `notAllAnswered`: true when the pass went past a right the engine did not answer for; removed on closing), `refused` (right id and code of each right the engine refused in the last pass, at most 100), `moreRefused` (true when there are more), `notCopied` (right id and code, `ip_date_copy.…`, of each right that could not get the date in the last copy that was kept, at most 100; `ip_date_copy.setting_off` only when nothing but the setting holds the copy back; removed on closing; rows stored before it existed do not have it), `lastPassOn` (when the last complete pass that could not close the row began, where the next one waits: 24 hours after it in a row older than 24 hours or in one that only the setting of the copy holds back, one hour after it when the engine did not answer for every right). Ids, codes, that one date and those times; nothing else |

- **The follow-up** goes through the open rows, oldest first. A pass copies the date a PCT application or a European patent has now to the rights below it that take it and hold the replaced date or none (`DATE` only): the phase rights of a PCT application, the validations and the unitary patent of a European patent, and, where a phase right is itself a European patent that holds the new date, its validations and unitary patent too. A validation and its creating Action's base date are written together or not at all. The pass then tells the rules engine about the changed right and, with `DATE`, `PARENT` or `FILING_TYPE`, every right that descends from it, with the row's id as the change id. The place is kept on the row's version.
- **Closing.** Only a complete pass that started at least 30 minutes after the row was created, left no right without the date on any level and found every European patent on the way unchanged for 13 minutes, closes the row. That holds for a change that did not happen, too. A `DATE` row also stays open while a younger open `DATE` row of the same right is there, and is closed by a pass that starts after that one is closed. A row that is still open 24 hours after its creation starts a new pass once in 24 hours; it stays open, and on the administrators' list, until a pass closes it.
- **While `Ip:PctFilingDateCorrection:Enabled` is off** no date is copied and no Action is moved. A `DATE` row with a right below that waits for the date stays open, for as long as it takes; with `Rules:IpRenewals:Enabled` on the rules engine is told all the same, and rows that owe no copy close as usual. With both settings off no row is followed. After the setting goes on, a row that only it held back is copied and closed by its next daily pass. No other job, retention or cleanup step ends, changes or deletes one. For a PCT application or a European patent, only a first filing date is saved then (a `DATE` row without `replacedDate`); replacing or clearing a stored one is refused and has no row. The date that is copied later is the one the right holds at that time.
- A row is used only when the application created it and last modified it. Any other row is left as it is and reported by code.
- `sprk_initiatedby`, `sprk_createdbyperson`, `sprk_idempotencykey` and the lookups stay empty. Every route and job that reads another job type leaves these rows out or answers "not found".

## Writers and the BFF-only rule (ADR-002)

- **Every column above is written only by the BFF.** The Office save and its workers write the shared columns; the intake orchestrator (task 013), engine dispatch and completion (task 014) and the admin re-drive (task 023) write the intake columns. No Dataverse plugin and no client write path (a form, the Office add-in or the Console never writes a run row).
- The run's invariants (terminal status last, one current run per request, re-drive counters) have one owner: the BFF write path. A wizard or form may preview them but never enforces them.
- `CreateProcessingJobAsync` / `UpdateProcessingJobAsync` (`DataverseServiceClientImpl`) map properties to `sprk_{name}` columns and wrap `sprk_status`, `sprk_jobtype` and (create only) `sprk_initiatedby`. **They do not yet wrap the new lookups**: a bare `Guid` assigned to `sprk_servicerequest` or `sprk_outputdocument` is rejected by Dataverse. The intake write path must send an `EntityReference` (`sprk_servicerequest`, `sprk_document`), and the typed read (`ProcessingJobRecord`, `ProcessingJobColumns`) does not yet return the new columns.

## No content (ADR-015)

`sprk_payload`, `sprk_result`, `sprk_harnesskey`, `sprk_engineexecutionid`, `sprk_stagingblobprefix`, `sprk_errormessage` and `sprk_name` carry **ids, keys, prefixes, stage names and metadata only**: never document text, file names taken from a document, redline or clause content, or playbook/prompt text. Document bytes travel by blob staging; queue messages carry ids (NFR-03).

One column is an exception and is field-secured for that reason: `sprk_taskchoicereasons` holds text a person typed.

## Related

- [`sprk_servicerequest.md`](sprk_servicerequest.md): the request a run belongs to.
- [`sprk_backgroundjob.md`](sprk_backgroundjob.md): why the job-definition catalog is a separate entity.
- Spec FR-06, FR-06b, FR-07: `projects/spaarke-intake-pipeline-r1/spec.md`. ADR-017 (job status persisted and authorized), ADR-015 (no content), ADR-002 (BFF write path).
