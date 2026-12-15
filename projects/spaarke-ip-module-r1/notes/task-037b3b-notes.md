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
| Job, final outcome (pass-1 ruling 3) | `ProcessAsync`, `FailAsync` | `FailAsync` answers whether it found the run Completed. If so, only the record failed: the final delivery's outcome is `ip_wizard_decision.record_not_written` (`RecordNotWrittenCode`), logged with the run reference and job id. Otherwise it stays `ip_wizard_job.links_failed`. |
| Commit, Failed path (pass-1 ruling 2) | `IpFamilyWizardService.CommitAsync` -> `RecordFailedAsync` | When this commit's `UpdateProgressAsync` wrote the run Failed (a member create faulted; a completion never writes Failed), the commit writes the Failed record, best effort, through the same recorder. The row is the one `StartAsync` read as the application (its requester, A, is the decider; the caller's claim is never used) with the written progress applied (status, members, counts, reason, attempts). The write succeeded only against that row's version, so this is the row as written. No `FindAsync`, so the binding pin is unchanged. A Failed progress names no completer, and `CompletedBy` is null on a Failed row. `SyncChildAsync` follows Written and AlreadyRecorded. Any refusal or fault logs `ip_wizard_decision.failed_record_not_written` with the run reference only and never reaches the answer. A Failed progress not written by this call (a lost race, a progress fault, an unchanged Failed row) writes no record. A later Failed commit of the same run finds AlreadyRecorded, because the lists are outside the hash. |
| The one writer caller | `IpWizardDecisionRecorder.RecordAsync(Guid runId, IpWizardRunRow? run, DecisionRecordWriter, SecureChildShareSynchronizer, ILogger, CancellationToken)` (pass-1 ruling 2: the job's former `RecordDecisionAsync` body, moved unchanged to a static helper; the job's `RecordDecisionAsync` now resolves the writer and synchronizer and calls it) | Refusals, before any write: no row (`run_not_found`); run key or inputs hash mismatch (`run_not_bindable`); not Completed/Failed (`ip_wizard_decision.run_not_final`); no systemuser requester (`ip_wizard_link.no_requester`); unreadable member list (`inputs_unreadable`). Builds the request from the row: created = member entries with a right id; refused = the other entries (index, member key, code; a code off `IpFamilyWizardStorableRefusalCodes`, or none, is stored as `ip_check_failed`); `LinkDropCount` = the sum of the entries' `linkDrops`; decider = `IpWizardLinkWriter.RequesterOf(run)`; completer = `run.CompletedBy` (the computed Completed-only view; never `StoredCompleter`). A writer ReviewInvalid refusal is permanent (`ip_wizard_decision.record_refused`, Poisoned); any other writer refusal or fault throws (retried). Then `ShareAsync`. |
| Share | `IpWizardDecisionRecorder.ShareAsync` | `SecureChildShareSynchronizer.SyncChildAsync("sprk_decisionrecord", recordId, CancellationToken.None)` after Written and after AlreadyRecorded. Never throws: Failed/Incomplete or a fault is logged (`ip_wizard_decision.share_incomplete`, run reference, status or exception type) and left to the reconcile. |
| Coded drops as counts | `CompleteAsync` | Each coded drop (member level: `listed_right_missing`, `run_key_right_mismatch`, `unlisted_not_adoptable`; link level: every `IpWizardLinkDrop`, by its member right) is counted on its member's entry in `sprk_members` as `linkDrops` (only when above 0), written by the Completed progress the job already makes. The record re-derives the total from the row, so the record-only pass gives the same count. No id. `docs/data-model/sprk_ipwizardrun.md` lists the property. |
| Logs | job, recorder, commit | Run reference, job id, record id, codes and counts only (ADR-015). Every `failed_record_not_written` line carries only the run reference and the code. The recorder's lines are prefixed `[IP-WIZARD-DECISION]`. |

DI: no new registration.
- The job resolves `DecisionRecordWriter` (singleton, SignalsModule) and `SecureChildShareSynchronizer` (scoped, ExternalAccessModule, unconditional) from its scope when a job runs, as it does its other writers.
- The commit service (scoped) takes both through its constructor: two new constructor parameters, both already registered unconditionally.

## uac-r2 rulings

- **037a accepted (1)** written only when final, lists re-derived from the row: `RecordDecisionAsync` refuses a non-final row and builds every list from the row's members.
- **(2)** only server-recorded runs bound to family and caller reach the writer; the job method is the one allowed caller (pin below).
- **(3)** `SyncChildAsync` after Written and AlreadyRecorded.
- **(4)** no person decider refused: job (`no_requester`, before the writer) and writer (empty decider, the 037a pin).
- **(5)** stored codes from the allow-list only, `ip_check_failed` otherwise; no walled or hidden code; no other row's id (the refused member has no id field; pinned by the 037a writer test).
- **Run-binding item 5** decider stays A; the completer separately, "completed the run", from the Completed row only.
- **Q1 ruling (a), 2026-12-15.** Completed means only the record may be written. Conditions, each tested: no link write, no run-row write, `SyncChildAsync` allowed; the run re-read app-only with the run-key, hash and requester refusals; the completer only from a Completed row's `CompletedBy`; a second pass is AlreadyRecorded and writes nothing.
- **Pass-1 pre-review ruling 1, 2026-12-15.** The code mapping stays in the job (now the shared recorder). The writer keeps its strict 037a refusal. No change.
- **Pass-1 pre-review ruling 2, 2026-12-15.** K3 was not accepted. A run the commit writes Failed gets its Failed record from the commit, best effort, through one shared recorder (see Design). The recorder has exactly two callers, pinned.
- **Pass-1 pre-review ruling 3, 2026-12-15.** The new code `ip_wizard_decision.record_not_written` is the final outcome of a Completed run whose record write failed on every delivery. `links_failed` is kept for link failures only.
- **Q2, a known limit.** The Failed record is best effort after the Failed status. A fault logs `ip_wizard_decision.failed_record_not_written` with the run reference only; nothing retries it; the stalled-run sweep (DEF-26 #4278 item 2) covers it later through the same writer and refusals.

## Pins

- **`IpFamilyWizardDecisionCallSiteGuardTests` (changed, uac-r2 sign-off; pass-1 pre-review ruling 2).**
  - `AllowedCallers` (of the writer entry) = { `IpWizardDecisionRecorder::RecordAsync(Guid, IpWizardRunRow, DecisionRecordWriter, SecureChildShareSynchronizer, ILogger, CancellationToken)` }.
  - New `AllowedRecorderCallers` = exactly { `IpWizardRunCompletionJobHandler::RecordDecisionAsync(Guid, IpWizardRunRow, CancellationToken)`, `IpFamilyWizardService::RecordFailedAsync(Guid, IpWizardRunRow, CancellationToken)` }, citing "uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15".
  - New fact `OnlyTheTwoAllowedCallersReferenceTheRecorder` checks: the recorder is declared once; only the two callers reference it; each of them does; the set has two entries.
  - New must-fire control `AThirdRecorderCaller_FailsTheRealPin`. It takes the real assembly plus the fixture `ThirdRecorderCaller` under the real two-caller set. The fixture fires; the job and commit callers do not; and no "never references it" appears.
  - `ASecondCallerBesideTheJob_FailsTheRealPin` is renamed `ASecondCallerBesideTheRecorder_FailsTheRealPin` (same control, against the recorder). The existing controls are kept.
- **`IpWizardRunBindingGuardTests` (unchanged, rechecked for ruling 2).** The commit path reads no run: it reuses the row `StartAsync` returned, with its written progress, so `FindAsync`'s callers are unchanged. The `with` copy does not read `StoredCompleter`, and the `StoredCompleter` pin passes. The first draft re-read the Failed run in a new method; the pin fired (`FindAsync` caller not allowed). The re-read was moved into `FailAsync`, an allowed caller, so the pin needs no change. `StoredCompleter` is read nowhere new.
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
| A second caller of the writer fails the pin | ArchTest `ASecondCallerBesideTheRecorder_FailsTheRealPin` |
| A third caller of the recorder fails the pin (ruling 2) | ArchTest `AThirdRecorderCaller_FailsTheRealPin` |
| A member create faults: run Failed, exactly one Failed record, A decides, no completer (ruling 2) | commit `DecisionRecord_AMemberCreateFault_FailsTheRun_AndWritesExactlyOneFailedRecord_ADecides_NoCompleter` (also: one share) |
| The commit's record write faults: the code is logged with the run reference only; outcome and answer unchanged (ruling 2) | commit `DecisionRecord_ARecordWriteFault_IsLoggedWithTheRunReferenceOnly_AndTheCommitsOutcomeAndAnswerAreUnchanged` (no failure, job Failed, member statuses and codes as without the fault, row Failed with `member_create_failed`; one line, no GUID, no exception text) |
| A Completed run's record fault on the final delivery ends `record_not_written` (ruling 3) | job `ACompletedRunsRecordFaultOnTheFinalDelivery_EndsRecordNotWritten` (the delivery that writes Completed; the record-only pass of a Completed run) |
| A run with no person decider is refused | `ACompletedRunWithNoPersonDecider_IsRefused_OnTheRecordOnlyPass_NoRecord`; b3a `ARunRowWithNoSystemUserRequester_…`; writer `AnInvalidRun_IsRefused_BeforeAnyRead(no-caller)` (the 037a pin) |
| A non-allow-listed code is stored as `ip_check_failed` | `ARefusalCodeOnTheRow_IsStoredOnlyFromTheAllowList` (walled code, free text, none -> `ip_check_failed`; an allow-listed code kept; the stored member has index, member key and code only) |
| A record cannot be created under another status's id | writer `ARecordCannotBeCreatedUnderAnotherStatussId` (ids differ; no other status has an id; a writer row at the Completed id holding the Failed decision is refused as other content, nothing created); `AnInvalidRun_IsRefused_BeforeAnyRead` (status unknown, started, completing, undefined) |

Must not fire:

| Requirement | Test |
|---|---|
| A second redelivery after the record exists writes nothing | `ASecondRedeliveryAfterTheRecordExists_WritesNothing_AndTheShareRunsOnWrittenAndAlreadyRecorded` |
| Failed then re-driven to Completed holds two records | job `AFailedRunReDrivenToCompleted_HoldsTwoRecords_TheFailedOneAndTheCompletedOne`; writer test of the same name |
| The starter completing their own run: no separate completer | job `TheStarterCompletingTheirOwnRun_GivesARecordWithNoSeparateCompleter`; writer `AStartersOwnCompletion_GivesARecordWithNoSeparateCompleter` |
| A re-drive after the commit's Failed record that reaches Completed adds the Completed record: two records (ruling 2) | commit `DecisionRecord_ALaterReDriveThatReachesCompleted_AddsTheCompletedRecord_TwoRecords`: the re-drive writes no second Failed record. The job's links step is stood in for by setting the row Completed; the real job's delivery, a record-only pass, then writes the Completed record. Both records have A as decider. |
| A links fault on the final delivery keeps `links_failed` (ruling 3) | job `ALinksFaultOnTheFinalDelivery_KeepsLinksFailed_NotRecordNotWritten` |
| `SyncChildAsync` on Written and AlreadyRecorded | `ASecondRedeliveryAfterTheRecordExists_…` (1 after Written, 3 after two AlreadyRecorded passes); `ACompletedRun_IsRecorded_FromTheReReadRow_…` |

Also: `ACompletedRun_IsRecorded_FromTheReReadRow_TheDeciderTheRequester_AndTheShareRuns`, `TheRecordCarriesTheCodedDropsAsACount_ReDerivedFromTheRow_NoIds`, writer `TheHash_CoversTheFinalStatusAndTheCompleter`, `TheSameRunWithAnotherBasisActionOrPerson_IsRefused_AndWritesNothing(completer)`, and 8 new `AnInvalidRun_IsRefused_BeforeAnyRead` cases. Every b3a job test passes unchanged (they now also write a record).

Counts after the pass-1 pre-review rulings (2026-12-15):
- Wizard, job and writer tests (`IpWizardRunCompletionJobTests`, `DecisionRecordWriterIpFamilyWizardTests`, `IpWizardRun*`, `IpFamilyWizard*`): 373 passed, 0 failed.
- `Sprk.Bff.Api.Tests` filtered `Ip|Wizard|Jobs|DecisionRecord|RecordCreation`: 11980 passed, 0 failed, 10 skipped (live Redis).
- IP guard ArchTests (`IpFamilyWizard*|IpWizardRun*|IpClose*`): 100 passed, 0 failed.
- Full ArchTests: 3620 passed, 0 failed.
- BFF build (`--no-incremental`): 0 warnings, 0 errors. The whitespace format check on the ten changed C# files: clean. CRLF: no bare LF.

Counts at the first b3b commit:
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

For the pass-1 pre-review rulings, each mutation was applied alone, then `IpWizardRunCompletionJobTests|IpFamilyWizardCommitTests|DecisionRecordWriterIpFamilyWizardTests` were run (197 tests). The source was restored byte for byte (scratchpad `mutate_r2.py`).

| Mutation | Failed |
|---|---|
| M13 skip the commit's Failed record (`if (false && failedWritten)`) | 3 of 197: `DecisionRecord_AMemberCreateFault_…`, `DecisionRecord_ARecordWriteFault_…` (no log line), `DecisionRecord_ALaterReDrive…` |
| M14 let the record fault change the commit's outcome (`throw;` in the commit's catch) | 1 of 197: `DecisionRecord_ARecordWriteFault_…` |
| M15 a Completed run's final record fault ends `links_failed` again | 2 of 197: `ACompletedRunsRecordFaultOnTheFinalDelivery_…` (both cases) |
| M16 (ArchTests) a third BFF caller of the recorder (the job's `RecordFailedAsync` calls it directly) | 1 of 14: `OnlyTheTwoAllowedCallersReferenceTheRecorder` |

## Section 11 answers

- **`RecordDecisionAsync`, `RecordFailedAsync`, `ShareRecordAsync`, `LogFailedRecordNotWritten`** (private methods in the existing job). (1) Existing: the job (b3a) and the writer entry (037a). (2) Extension: they are the extension of the job; no new type. (3) Cost of doing nothing: no wizard run has a Decision Record (uac-r2 037a condition 1 unmet).
- **Request fields `FinalStatus`, `CompletedByUserId`, `LinkDropCount`; facts `finalStatus`, `completedTheRunBy`, `linkDrops`** (fields of an existing record and keys inside an existing memo column). (1) Existing: the 037a request and its fact snapshot. (2) Extension: this is that extension; no column. (3) Cost of doing nothing: a Failed and a Completed record of one run would collide on one id, and the completer (run-binding item 5) could not be recorded apart from the decider.
- **`linkDrops` on a `sprk_members` entry** (a property inside an existing column). (1) Existing: the member list the job already writes at Completed. (2) Extension: the same progress write; no column. (3) Cost of doing nothing: the record-only pass could not re-derive the drop count from the row, so the record's count would depend on which delivery wrote it.
- **Codes** `ip_wizard_decision.run_not_final`, `.record_refused`, `.failed_record_not_written`, `.share_incomplete` (constants). Cost of doing nothing: the refusals and the Q2 log would have no stable code.

- **`IpWizardDecisionRecorder`** (a new internal static class; no DI registration).
  - (1) Existing: the job's `RecordDecisionAsync` and `ShareRecordAsync`, whose bodies it is, moved unchanged.
  - (2) Extension: the commit has no service provider and is not the job, so the job's private method cannot serve it. Moving the code, rather than copying it, keeps one place that builds the record and one set of refusals (ruling 2: "reuse one shared helper").
  - (3) Cost of doing nothing: a run the commit writes Failed gets no Decision Record (K3, not accepted by ruling 2), or the builder is duplicated and drifts.
- **`IpFamilyWizardService.RecordFailedAsync`** and two new constructor parameters (`DecisionRecordWriter`, `SecureChildShareSynchronizer`, both already registered unconditionally).
  - (1) Existing: the job's `RecordFailedAsync`.
  - (2) Extension: it is the commit-side twin, best effort, around the shared recorder.
  - (3) Cost of doing nothing: as above.
- **Code `ip_wizard_decision.record_not_written`** (a constant). Cost of doing nothing: a Completed run whose record never got written would end with `links_failed`, which says its links failed when they did not (ruling 3).

## Publish size (BFF hygiene section 10)

Measured 2026-12-15 against the b3a merge (`737ca2a7c8`, a detached worktree, since removed with `Remove-WorktreeSafe.ps1`): `dotnet publish src/server/api/Sprk.Bff.Api -c Release -o <scratch> -p:NuGetAudit=false`, uncompressed.

- Base 150,635,186 bytes (165 files); branch 150,648,862 bytes (165 files, the same set). Delta **+13.7 KB** (`Sprk.Bff.Api.dll` +11.8 KB). Far below the +5 MB trigger.
- No package, no file, no new CVE surface: IL only.
- The pass-1 pre-review changes were not re-measured. They are IL only: one static class holding code moved from the job, one commit method, one constant and two constructor parameters. There is no package and no file outside `Sprk.Bff.Api.dll`, so the delta stays in the kilobytes.

## Known limits

K3 was removed by uac-r2 b3b pass-1 pre-review ruling 2 (2026-12-15): the commit-path Failed record replaces it. The other numbers are unchanged.


- **K1 (Q2)** A Failed run's record that faults is not retried; logged `ip_wizard_decision.failed_record_not_written`; the stalled-run sweep (DEF-26 #4278 item 2) writes it.
- **K2** A Completed run whose record write faults on all five deliveries has no record until the sweep.
  - Each earlier delivery logs `ip_wizard_job.fault`.
  - The final delivery's outcome code is `ip_wizard_decision.record_not_written` (`RecordNotWrittenCode`, pass-1 ruling 3), logged with the run reference. The run stays Completed (`FailAsync` writes nothing to a Completed run).
  - `ip_wizard_job.links_failed` is now only for a run whose links failed.
- **K4** A Completed row written before this build (DEV, b3a) has no `linkDrops` entries: its record-only pass records 0 drops.
- **K5** The record names no deciding contact (`sprk_assignedtointernal`): the wizard kind has no contact lookup and the job has no caller. Unchanged from 037a, which left it to the caller.
- **K6** A refused entry whose member key is not of the wizard key's shape is refused by the writer (`record_refused`, Poisoned). The commit writes only well-shaped keys.

## Follow-ups

- When `DecisionRecordWriter.cs` is next touched, switch the raw run id in the wizard entry's log lines to the run reference (`IpWizardRunTokenProtector.RunReference`). uac-r2 says this is not needed for this slice.

## Noticed, not changed

- `DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync` (037a) logs the raw run id in its Written, AlreadyRecorded and refusal lines, while the job, the recorder and the commit log the run reference. This is now a follow-up (above). This slice changed only that file's doc comments, which now name the shared recorder as the one caller.
