# Task 037b slice b3b: the family wizard run's Decision Record (2026-12-15)

Rigor FULL. Branch `ip-r1/task-037b3b` (worktree `C:\wt\ip037`), cut from `work/spaarke-ip-module-r1` at `737ca2a7c8` (b3a merged). Slice b3b only. Not in this slice:
- the creating Actions and the `rules.evaluate` trigger (b4);
- the stalled-run sweep (DEF-26 #4278 item 2).

Nothing was deployed and nothing was written to Dataverse. No Dataverse column was added.

## Design

| Step | Where | What |
|---|---|---|
| Key | `IpFamilyWizardDecisionKey` (037a change) | `Of(runId, finalStatus)` = `ip-family-wizard-dr-{runId}-{completed\|failed}`; `IdOf(runId, finalStatus)` its SHA-256 GUID; the record id is `DecisionRecordIdOf` of it, as before. Any status but Completed or Failed throws. Records are append-only: a run written Failed and later re-driven to Completed holds two records. |
| Request | `IpFamilyWizardDecisionRecordRequest` (037a change) | Gains `FinalStatus` (`IpWizardRunStatus`, required, Completed or Failed only), `CompletedByUserId?` and `LinkDropCount`. `ConfirmedByUserId` stays the decider: the run's requester A. The request and the key class are now `internal` (they carry the run's internal status type; the writer entry was already internal; no other assembly used them). |
| Validation | `ValidateIpFamilyWizard` | Adds: a final status other than Completed/Failed (Unknown, Started, Completing, an undefined value) is refused; a Failed run with a completer is refused; an empty completer, or a completer equal to the decider, is refused; a negative drop count is refused. All ReviewInvalid, before any read. Kept: the empty-decider refusal (the "no person decider" pin), the allow-list refusal of any other code, the taken-id rules. |
| Hash | `IpFamilyWizardDecisionHash` | Adds the final status and the completer. The lists and the drop count stay outside it (the first record stands). |
| Where the completer is recorded | `IpFamilyWizardReview` facts (`sprk_factsnapshot.facts`) | `completedTheRunBy` (`DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact`): the systemuserid of the person who completed the run, or `null` (the starter completed it, or Failed). Also `finalStatus` (`completed`/`failed`) and `linkDrops` (a count). No column: `sprk_confirmedby` and `sprk_createdbyperson` stay the decider A; the completer is in no column. No new schema. |
| Job, Completed path | `IpWizardRunCompletionJobHandler.CompleteAsync` | After the Completed progress write, re-reads the run (`FindAsync`, app-only) and calls `RecordDecisionAsync` with that row. A record fault fails the delivery retryably; the redelivery finds the run Completed and makes the record-only pass. |
| Job, record-only pass (Q1 ruling (a)) | `CompleteAsync`, Completed branch | A delivery that reads a Completed run calls `RecordDecisionAsync` with the row it read and returns. No link write and no run-row write. The run-key, hash and requester refusals are applied by `RecordDecisionAsync` (moved ahead of the job's own hash check, so the record-only pass has one set of checks; the outcome for a mismatched Completed row is the same code as before, `run_not_bindable`). A second pass finds AlreadyRecorded and writes nothing. |
| Job, Failed path (Q2) | `FailAsync` -> `RecordFailedAsync` | In the existing best-effort final-delivery block, after Failed is written: re-read (`FindAsync`, in `FailAsync`, the pinned caller), then `RecordDecisionAsync`. Any refusal or fault logs `ip_wizard_decision.failed_record_not_written` (`FailedRecordNotWrittenCode`) with the run reference only. Not retried. |
| The one writer caller | `RecordDecisionAsync(Guid runId, IpWizardRunRow? run, CancellationToken ct)` | Refusals, before any write: no row (`run_not_found`); run key or inputs hash mismatch (`run_not_bindable`); not Completed/Failed (`ip_wizard_decision.run_not_final`); no systemuser requester (`ip_wizard_link.no_requester`); unreadable member list (`inputs_unreadable`). Builds the request from the row: created = member entries with a right id; refused = the other entries (index, member key, code; a code off `IpFamilyWizardStorableRefusalCodes`, or none, is stored as `ip_check_failed`); `LinkDropCount` = the sum of the entries' `linkDrops`; decider = `IpWizardLinkWriter.RequesterOf(run)`; completer = `run.CompletedBy` (the computed Completed-only view; never `StoredCompleter`). A writer ReviewInvalid refusal is permanent (`ip_wizard_decision.record_refused`, Poisoned); any other writer refusal or fault throws (retried). Then `ShareRecordAsync`. |
| Share | `ShareRecordAsync` | `SecureChildShareSynchronizer.SyncChildAsync("sprk_decisionrecord", recordId, CancellationToken.None)` after Written and after AlreadyRecorded. Never throws: Failed/Incomplete or a fault is logged (`ip_wizard_decision.share_incomplete`, run reference, status or exception type) and left to the reconcile. |
| Coded drops as counts | `CompleteAsync` | Each coded drop (member level: `listed_right_missing`, `run_key_right_mismatch`, `unlisted_not_adoptable`; link level: every `IpWizardLinkDrop`, by its member right) is counted on its member's entry in `sprk_members` as `linkDrops` (only when above 0), written by the Completed progress the job already makes. The record re-derives the total from the row, so the record-only pass gives the same count. No id. `docs/data-model/sprk_ipwizardrun.md` lists the property. |
| Logs | job | Run reference, job id, record id, codes and counts only (ADR-015). The `failed_record_not_written` line carries the run reference and the code only. |

DI: no new registration. The job resolves `DecisionRecordWriter` (singleton, SignalsModule) and `SecureChildShareSynchronizer` (scoped, ExternalAccessModule, unconditional) from its scope when a job runs, as it does its other writers.

## uac-r2 rulings

- **037a accepted (1)** written only when final, lists re-derived from the row: `RecordDecisionAsync` refuses a non-final row and builds every list from the row's members.
- **(2)** only server-recorded runs bound to family and caller reach the writer; the job method is the one allowed caller (pin below).
- **(3)** `SyncChildAsync` after Written and AlreadyRecorded.
- **(4)** no person decider refused: job (`no_requester`, before the writer) and writer (empty decider, the 037a pin).
- **(5)** stored codes from the allow-list only, `ip_check_failed` otherwise; no walled or hidden code; no other row's id (the refused member has no id field; pinned by the 037a writer test).
- **Run-binding item 5** decider stays A; the completer separately, "completed the run", from the Completed row only.
- **Q1 ruling (a), 2026-12-15.** Completed means only the record may be written. Conditions, each tested: no link write, no run-row write, `SyncChildAsync` allowed; the run re-read app-only with the run-key, hash and requester refusals; the completer only from a Completed row's `CompletedBy`; a second pass is AlreadyRecorded and writes nothing.
- **Q2, a known limit.** The Failed record is best effort after the Failed status. A fault logs `ip_wizard_decision.failed_record_not_written` with the run reference only; nothing retries it; the stalled-run sweep (DEF-26 #4278 item 2) covers it later through the same writer and refusals.

## Pins

- **`IpFamilyWizardDecisionCallSiteGuardTests` (changed, uac-r2 sign-off).** `AllowedCallers` = { `IpWizardRunCompletionJobHandler::RecordDecisionAsync(System.Guid, IpWizardRunRow, CancellationToken)` } with the reason in a comment. New must-fire control `ASecondCallerBesideTheJob_FailsTheRealPin`: the real assembly's references plus a fixture caller, under the real allowed set: the fixture fires, the job does not, and no "never references it". The existing controls are kept.
- **`IpWizardRunBindingGuardTests` (unchanged).** The first draft re-read the Failed run in a new method; the pin fired (`FindAsync` caller not allowed). The re-read was moved into `FailAsync`, an allowed caller, so the pin needs no change. `StoredCompleter` is read nowhere new.
- **`IpWizardRunJobWriterGuardTests` (unchanged).** The link writer's one caller is still `CompleteAsync`; the job still references only `RetrieveMultipleAsync` of `IGenericEntityService` (the record goes through `DecisionRecordWriter`, the share through the synchronizer).

## Tests

Placement: beside the existing tests, in `tests/integration/data-mutation/Ip/IpWizardRunCompletionJobTests.cs` (the job over the real run writer, the real `DecisionRecordWriter` over its harness via `DecisionRecordWriterIpFamilyWizardTests.World()`, now `internal`, and the real `SecureChildShareSynchronizer` over a read-counting double) and `tests/integration/data-mutation/Signals/DecisionRecordWriterIpFamilyWizardTests.cs`.

Must fire:

| Requirement | Test |
|---|---|
| Fault after the Completed write, then a redelivery: one record, no links | `AFaultAfterTheCompletedWrite_ThenARedelivery_WritesExactlyOneRecord_AndNoLinkOrRunRowWrite` (also: the row snapshot unchanged by the record-only pass) |
| A redelivery whose hash or run key disagrees: refused, no record | `ARedeliveryWhoseHashOrRunKeyDisagrees_IsRefused_AndNoRecordIsWritten` (hash; run key) |
| A Completed record names the completer from `CompletedBy`; a stored completer never appears | `ACompletedRecord_NamesTheCompleterFromCompletedBy_ApartFromTheDecider`; `AFailedRecord_NamesNoCompleter_AndAPendingCompletersIdNeverAppears` (the row stores B as pending; the record names nobody and B's id is in no attribute); writer `ACompletedRecord_NamesTheCompleterApartFromTheDecider_AsThePersonWhoCompletedTheRun` |
| A Failed record names no completer | job test above; writer `AFailedRecord_IsKeyedOnFailed_AndNamesNoCompleter`; `AnInvalidRun_IsRefused_BeforeAnyRead(failed-completer)` |
| A Failed-record write fault logs the code with the run reference only | `AFailedRecordWriteFault_LogsTheStableCode_WithTheRunReferenceOnly` (exactly one line with the code; it holds the run reference, no GUID in any form, none of the run's ids) |
| A second caller of the writer fails the pin | ArchTest `ASecondCallerBesideTheJob_FailsTheRealPin` |
| A run with no person decider is refused | `ACompletedRunWithNoPersonDecider_IsRefused_OnTheRecordOnlyPass_NoRecord`; b3a `ARunRowWithNoSystemUserRequester_…`; writer `AnInvalidRun_IsRefused_BeforeAnyRead(no-caller)` (the 037a pin) |
| A non-allow-listed code is stored as `ip_check_failed` | `ARefusalCodeOnTheRow_IsStoredOnlyFromTheAllowList` (walled code, free text, none -> `ip_check_failed`; an allow-listed code kept; the stored member has index, member key and code only) |
| A record cannot be created under another status's id | writer `ARecordCannotBeCreatedUnderAnotherStatussId` (ids differ; no other status has an id; a writer row at the Completed id holding the Failed decision is refused as other content, nothing created); `AnInvalidRun_IsRefused_BeforeAnyRead` (status unknown, started, completing, undefined) |

Must not fire:

| Requirement | Test |
|---|---|
| A second redelivery after the record exists writes nothing | `ASecondRedeliveryAfterTheRecordExists_WritesNothing_AndTheShareRunsOnWrittenAndAlreadyRecorded` |
| Failed then re-driven to Completed holds two records | job `AFailedRunReDrivenToCompleted_HoldsTwoRecords_TheFailedOneAndTheCompletedOne`; writer test of the same name |
| The starter completing their own run: no separate completer | job `TheStarterCompletingTheirOwnRun_GivesARecordWithNoSeparateCompleter`; writer `AStartersOwnCompletion_GivesARecordWithNoSeparateCompleter` |
| `SyncChildAsync` on Written and AlreadyRecorded | `ASecondRedeliveryAfterTheRecordExists_…` (1 after Written, 3 after two AlreadyRecorded passes); `ACompletedRun_IsRecorded_FromTheReReadRow_…` |

Also: `ACompletedRun_IsRecorded_FromTheReReadRow_TheDeciderTheRequester_AndTheShareRuns`, `TheRecordCarriesTheCodedDropsAsACount_ReDerivedFromTheRow_NoIds`, writer `TheHash_CoversTheFinalStatusAndTheCompleter`, `TheSameRunWithAnotherBasisActionOrPerson_IsRefused_AndWritesNothing(completer)`, and 8 new `AnInvalidRun_IsRefused_BeforeAnyRead` cases. Every b3a job test passes unchanged (they now also write a record).

Counts:
- `IpWizardRunCompletionJobTests` + `DecisionRecordWriterIpFamilyWizardTests`: 103 passed, 0 failed.
- `Sprk.Bff.Api.Tests` filtered `Ip|Wizard|Jobs|DecisionRecord|RecordCreation`: 11974 passed, 0 failed, 10 skipped (live Redis).
- IP guard ArchTests (`IpFamilyWizardDecisionCallSiteGuardTests`, `IpWizardRunJobWriterGuardTests`, `IpWizardRunBindingGuardTests`, `IpCloseWriterCallSiteGuardTests`): 70 passed, 0 failed.
- Full ArchTests: 3618 passed, 0 failed.
- BFF build (`--no-incremental`): 0 warnings, 0 errors. `dotnet format whitespace --verify-no-changes` on the five changed C# files: clean.

"Fails before": every new test references the new request fields, key signature, facts or job behaviour, so it fails on the base (b3a): the base job writes no record. The mutations below prove each guard individually.

## Mutations

Each mutation was applied alone, the test project rebuilt, and `IpWizardRunCompletionJobTests|DecisionRecordWriterIpFamilyWizardTests|IpFamilyWizardCommitTests|IpWizardRun*` run (329 tests); the source was then restored exactly and touched (scratchpad `mutate_b3b.py`). The diff was unchanged afterwards.

| Mutation | Failed (of 329) |
|---|---|
| M1 no hash check on the record-only pass | 1: `ARedeliveryWhoseHashOrRunKeyDisagrees_…` (hash) |
| M2 the record reads `StoredCompleter` | 1: `AFailedRecord_NamesNoCompleter_AndAPendingCompletersIdNeverAppears` |
| M3 keyed on the run only | 4: job and writer `AFailedRunReDrivenToCompleted_…`, `AFailedRecord_NamesNoCompleter_…`, writer `AFailedRecord_IsKeyedOnFailed_…` |
| M4 the Failed-record log skipped | 1: `AFailedRecordWriteFault_LogsTheStableCode_…` |
| M5a the record-only pass writes links | 3: `AFaultAfterTheCompletedWrite_…`, `ARedeliveryWhoseHashOrRunKeyDisagrees_…` (hash), `ACompletedRunWithNoPersonDecider_…` |
| M5b the record-only pass writes the run row | 6: `AFaultAfterTheCompletedWrite_…`, `ASecondRedeliveryAfterTheRecordExists_…`, `ACompletedRunWithNoPersonDecider_…`, `ARedeliveryWhoseHashOrRunKeyDisagrees_…` (hash), b3a `ARedeliveredJob_…`, `TwoDeliveriesInterleaved_…` |
| M6 no share after AlreadyRecorded | 1: `ASecondRedeliveryAfterTheRecordExists_…` |
| M7 row codes not mapped to the allow-list | 2: `ARefusalCodeOnTheRow_…` (walled code, free text) |
| M8 no Failed record | 3: `AFailedRecordWriteFault_…`, `AFailedRecord_NamesNoCompleter_…`, `AFailedRunReDrivenToCompleted_…` |
| M9 the hash omits the final status | 2: `ARecordCannotBeCreatedUnderAnotherStatussId`, `TheHash_CoversTheFinalStatusAndTheCompleter` |
| M10 a Failed record may name a completer | 1: `AnInvalidRun_IsRefused_BeforeAnyRead(failed-completer)` |
| M11 no requester check on the record pass | 1: `ACompletedRunWithNoPersonDecider_…` |
| M12 (ArchTests) a second BFF caller of the writer (added in `ShareRecordAsync`) | 1 of 12: `OnlyAnAllowedCallerReferencesTheEntry` |

## Section 11 answers

- **`RecordDecisionAsync`, `RecordFailedAsync`, `ShareRecordAsync`, `LogFailedRecordNotWritten`** (private methods in the existing job). (1) Existing: the job (b3a) and the writer entry (037a). (2) Extension: they are the extension of the job; no new type. (3) Cost of doing nothing: no wizard run has a Decision Record (uac-r2 037a condition 1 unmet).
- **Request fields `FinalStatus`, `CompletedByUserId`, `LinkDropCount`; facts `finalStatus`, `completedTheRunBy`, `linkDrops`** (fields of an existing record and keys inside an existing memo column). (1) Existing: the 037a request and its fact snapshot. (2) Extension: this is that extension; no column. (3) Cost of doing nothing: a Failed and a Completed record of one run would collide on one id, and the completer (run-binding item 5) could not be recorded apart from the decider.
- **`linkDrops` on a `sprk_members` entry** (a property inside an existing column). (1) Existing: the member list the job already writes at Completed. (2) Extension: the same progress write; no column. (3) Cost of doing nothing: the record-only pass could not re-derive the drop count from the row, so the record's count would depend on which delivery wrote it.
- **Codes** `ip_wizard_decision.run_not_final`, `.record_refused`, `.failed_record_not_written`, `.share_incomplete` (constants). Cost of doing nothing: the refusals and the Q2 log would have no stable code.

## Publish size (BFF hygiene section 10)

Measured 2026-12-15 against the b3a merge (`737ca2a7c8`, a detached worktree, since removed with `Remove-WorktreeSafe.ps1`): `dotnet publish src/server/api/Sprk.Bff.Api -c Release -o <scratch> -p:NuGetAudit=false`, uncompressed.

- Base 150,635,186 bytes (165 files); branch 150,648,862 bytes (165 files, the same set). Delta **+13.7 KB** (`Sprk.Bff.Api.dll` +11.8 KB). Far below the +5 MB trigger.
- No package, no file, no new CVE surface: IL only.

## Known limits

- **K1 (Q2)** A Failed run's record that faults is not retried; logged `ip_wizard_decision.failed_record_not_written`; the stalled-run sweep (DEF-26 #4278 item 2) writes it.
- **K2** A Completed run whose record write faults on all five deliveries has no record until the sweep. Each delivery logs `ip_wizard_job.fault`; the final delivery's outcome code is `ip_wizard_job.links_failed` (b3a's `ProcessAsync` code), although the run stays Completed (`FailAsync` writes nothing to a Completed run).
- **K3** A run the commit itself leaves Failed (a member create faulted) gets no record: the job never runs for it, and it is re-drivable by its starter. Its record is written when a re-drive reaches the job, or by the sweep.
- **K4** A Completed row written before this build (DEV, b3a) has no `linkDrops` entries: its record-only pass records 0 drops.
- **K5** The record names no deciding contact (`sprk_assignedtointernal`): the wizard kind has no contact lookup and the job has no caller. Unchanged from 037a, which left it to the caller.
- **K6** A refused entry whose member key is not of the wizard key's shape is refused by the writer (`record_refused`, Poisoned). The commit writes only well-shaped keys.

## Noticed, not changed

- `DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync` (037a) logs the raw run id in its Written, AlreadyRecorded and refusal lines, while the job logs the run reference. ADR-015 allows ids; noted for uac-r2 in case the run reference should be used there too.
